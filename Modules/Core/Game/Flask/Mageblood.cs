using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // Mageblood (UniqueCatalog): the belt's unique word and the stats that say how many magic utility flasks always apply,
    // counted from the left (num_magic_utility_flasks_always_apply) or, on the Foulborn belt, from the right
    // (num_magic_utility_flasks_always_apply_rightmost, the mutated mod DivinationEquipmentRewards puts on it).
    // The client shows the item and enforces "cannot be used" itself (the mod); the server is the backstop here.
    // The flask buffs are kept in step by StepUniqueBeltEffects (Modules/Core/Item/UniqueBelts/UniqueBeltsFeature.cs).
    // "Effects cannot be removed": nothing in the server removes a running flask effect besides expiry, death and the
    // flask leaving the bar, which the game does too, so there is nothing to guard yet.
    public const uint MagebloodWord = 3562871479;
    public const uint MagebloodLeftmostStat = Stat.NumMagicUtilityFlasksAlwaysApply;
    public const uint MagebloodRightmostStat = Stat.NumMagicUtilityFlasksAlwaysApplyRightmost;
    public static readonly uint MagebloodNoUseStat = Stat.Of("magic_utility_flasks_cannot_be_used");

    // One stat summed over the worn items whose requirements are met, whatever slot they are in.
    static int WornActiveStat(Player player, uint stat, IEnumerable<Item>? activeItems = null)
    {
        var mods = ItemsFor(player).Mods;
        long sum = 0;
        if (activeItems is not null)
            foreach (var item in activeItems) sum += PlainItemSum(item, mods).GetValueOrDefault(stat);
        else
            foreach (var (_, worn) in EquipmentForStats(player))
                if (!IsInactive(player, worn.Id)) sum += PlainItemSum(worn.Item, mods).GetValueOrDefault(stat);
        return (int)Math.Clamp(sum, int.MinValue, int.MaxValue);
    }

    /// <summary>The Mageblood the character wears (belt row 10), or null when it is not worn or its requirements are unmet.</summary>
    public static Item? MagebloodBelt(Player player)
    {
        var belt = ItemsOf(player).Items(PlayerInventories.Belt).FirstOrDefault();
        return belt is { } worn && !IsInactive(player, worn.Id) && IsMageblood(worn.Item) ? worn.Item : null;
    }

    public static bool IsMageblood(Item item) =>
        item.Rarity == ItemRarity.Unique && item.NameWords.Contains(MagebloodWord);

    /// <summary>How many magic utility flasks always apply from worn items from the left (Mageblood) and from the
    /// right (Foulborn Mageblood, Symbiotic Tide, etc.). Both sides apply simultaneously as a union.</summary>
    public static (int Left, int Right) MagebloodBounds(Player player, IEnumerable<Item>? activeItems = null)
    {
        var active = activeItems as Item[] ?? activeItems?.ToArray();
        int left = Math.Clamp(WornActiveStat(player, MagebloodLeftmostStat, active), 0, 5);
        int right = Math.Clamp(WornActiveStat(player, MagebloodRightmostStat, active), 0, 5);
        return (left, right);
    }

    /// <summary>How many magic utility flasks always apply from worn items (0..5), and whether they count from the
    /// right (Foulborn Mageblood) instead of the left. Any worn item with the stat counts.</summary>
    public static (int Count, bool Rightmost) MagebloodCount(Player player, IEnumerable<Item>? activeItems = null)
    {
        var (left, right) = MagebloodBounds(player, activeItems);
        return right > 0 && left == 0 ? (right, true)
            : (Math.Clamp(left + right, 0, 5), false);
    }

    /// <summary>Whether the item is a magic utility flask: the flasks Mageblood's mod applies to (not normal or unique
    /// flasks, and not life/mana flasks).</summary>
    public static bool IsMagicUtilityFlask(Item item) => IsMagicUtilityFlask(item, Items);

    public static bool IsMagicUtilityFlask(Item item, ItemCatalog items) =>
        item.Rarity == ItemRarity.Magic && items.ByHash(item.TypeHash) is { } type && items.UtilityFlaskOf(type) is not null;

    /// <summary>How many magic utility flasks Mageblood applies (2-4 in 3.29), and whether it counts them from the right
    /// (Foulborn Mageblood) instead of the left.</summary>
    public static (int Count, bool Rightmost) MagebloodFlaskCount(Item belt) => MagebloodFlaskCount(belt, Items);

    public static (int Count, bool Rightmost) MagebloodFlaskCount(Item belt, ItemCatalog items)
    {
        int left = 0, right = 0;
        foreach (var mod in belt.Mods)
            if (items.Mods.ByHash(mod.Hash) is { } row)
                for (int n = 0; n < row.Stats.Count && n < mod.Values.Count; n++)
                    if (row.Stats[n].Id == MagebloodLeftmostStat) left += mod.Values[n];
                    else if (row.Stats[n].Id == MagebloodRightmostStat) right += mod.Values[n];
        return right > 0 ? (Math.Clamp(right, 0, 5), true) : (Math.Clamp(left, 0, 5), false);
    }

    /// <summary>The flasks Mageblood keeps applied: the leftmost (or rightmost) <paramref name="count"/> magic utility
    /// flasks of the flask bar, in bar order. Other flasks in between do not count.</summary>
    public static IReadOnlyList<InventoryItem> MagebloodFlasks(IEnumerable<InventoryItem> bar, (int Count, bool Rightmost) count) =>
        MagebloodFlasks(bar, count, Items);

    public static IReadOnlyList<InventoryItem> MagebloodFlasks(IEnumerable<InventoryItem> bar, (int Count, bool Rightmost) count,
        ItemCatalog items) =>
        MagebloodFlasks(bar, count.Rightmost ? 0 : count.Count, count.Rightmost ? count.Count : 0, items);

    /// <summary>The union of the leftmost <paramref name="leftCount"/> and rightmost <paramref name="rightCount"/>
    /// magic utility flasks on the flask bar, in bar order without duplicates.</summary>
    public static IReadOnlyList<InventoryItem> MagebloodFlasks(IEnumerable<InventoryItem> bar, int leftCount, int rightCount,
        ItemCatalog? items = null)
    {
        var catalog = items ?? Items;
        var magic = bar.Where(i => IsMagicUtilityFlask(i.Item, catalog)).OrderBy(i => i.X).ToList();
        int left = Math.Clamp(leftCount, 0, magic.Count);
        int right = Math.Clamp(rightCount, 0, magic.Count);
        if (left == 0 && right == 0) return [];
        if (left + right >= magic.Count) return magic;
        var selected = new List<InventoryItem>(left + right);
        int rightStart = magic.Count - right;
        for (int i = 0; i < magic.Count; i++)
            if (i < left || i >= rightStart) selected.Add(magic[i]);
        return selected;
    }

    /// <summary>The sources of the magic utility flasks Mageblood keeps applied, or none when it is not worn. The flasks'
    /// own effect mods count; <paramref name="character"/> is the character's stats for increased flask effect/duration.</summary>
    public static IReadOnlyList<UtilityFlasks.Source> MagebloodSources(Player player, Func<uint, int> character,
        int? playerLevel = null)
    {
        var items = ItemsFor(player);
        var (left, right) = MagebloodBounds(player);
        if (left == 0 && right == 0) return [];
        double finalMultiplier = MapFlaskEffectMultiplier(player);
        List<UtilityFlasks.Source> sources = [];
        double now = AreaTime(player);
        foreach (var flask in MagebloodFlasks(ItemsOf(player).Items(PlayerInventories.Flask), left, right, items))
            if (items.ByHash(flask.Item.TypeHash) is { } type && items.UtilityFlaskOf(type) is { } utility)
            {
                int adjacentEffect = flask.X <= byte.MaxValue ? AdjacentTinctureFlaskEffect(player, (byte)flask.X, character, now) : 0;
                Func<uint, int> flaskCharacter = adjacentEffect == 0 ? character
                    : stat => stat == Stat.FlaskEffectPlusPct ? character(stat) + adjacentEffect : character(stat);
                sources.AddRange(ItemUtilityFlaskFor(utility, flask.Item, ItemModStats.Local(flask.Item, items.Mods), flaskCharacter, playerLevel ?? player.Pools.Level, finalMultiplier).Stats);
            }
        return sources;
    }

    /// <summary>A running flask and Mageblood's permanent one can be the same effect: combine both source sets before
    /// one strongest-per-(effect, stat) pass, so the effect counts once (a Granite Flask gives 1500 armour, not 3000)
    /// while different effects still stack.</summary>
    public static IReadOnlyList<(uint Stat, int Value)> CombineUtilitySources(
        IEnumerable<UtilityFlasks.Source> running, IEnumerable<UtilityFlasks.Source> permanent) =>
        UtilityFlasks.Strongest(running.Concat(permanent));

    /// <summary>The utility flask stats that count now: the running effects deduplicated against Mageblood's permanent
    /// ones. Callers apply this once, not the two sets separately.</summary>
    public static IReadOnlyList<(uint Stat, int Value)> UtilityStats(Player player, Func<uint, int> character,
        int? playerLevel = null) =>
        CombineUtilitySources(player.UtilityFlaskEffects.Sources(null, CharacterUtilitySource)
            .Concat(KillOnslaughtSources(player, character))
            .Concat(CatOnslaughtSources(player, character))
            .Concat(DancingDervishOnslaughtSources(player, character))
            .Concat(ChargeOnslaughtSources(player, character))
            .Concat(LinkedPeerFlaskSources(player))
            .Concat(player.RecoveryFlaskStats.Sources(player.FlaskEffects)),
            MagebloodSources(player, character, playerLevel));

    /// <summary>Whether any modelled source currently grants Onslaught. Cat's owned effect is independent of the
    /// kill/flask state and therefore remains true when either of those ends.</summary>
    public static bool HasOnslaught(Player player) => HasIndependentOnslaught(player) || ChargeOnslaughtActive(player);

    static bool HasMagebloodExtraBuff(Player player)
    {
        foreach (var b in player.MagebloodBuffs.Values)
            if (b.Extra is not null) return true;
        return false;
    }

    public static bool HasIndependentOnslaught(Player player)
    {
        return player.UtilityFlaskEffects.ShowsOnslaught
            || HasMagebloodExtraBuff(player)
            || KillOnslaughtActiveLocked(player)
            || CatOnslaughtActiveLocked(player)
            || DancingDervishManifested(player)
            || HasLinkedPeerOnslaught(player)
            || (MapModsOf(player)?.Get(Stat.MapPlayersGainOnslaughtDuringFlaskEffect) ?? 0) != 0
                && (player.FlaskEffects.Any || player.UtilityFlaskEffects.ActiveAt(AreaTime(player)));
    }

    /// <summary>Whether Mageblood or <c>magic_utility_flasks_cannot_be_used</c> forbids using this flask: magic utility
    /// flasks cannot be used (normal and unique ones still can).</summary>
    public static bool MagebloodBlocksFlaskUse(Player player, Item flask) =>
        IsMagicUtilityFlask(flask, ItemsFor(player))
        && (MagebloodBelt(player) is not null
            || StatSourceValues(player).GetValueOrDefault(Stat.MagicUtilityFlasksCannotBeUsed) != 0);

    public static bool MagebloodBlocksFlaskUse(Player player, Item flask, Func<uint, int> stats) =>
        IsMagicUtilityFlask(flask, ItemsFor(player))
        && (MagebloodBelt(player) is not null || stats(Stat.MagicUtilityFlasksCannotBeUsed) != 0);
    /// <summary>After the flask bar changed while Mageblood is worn: apply the new permanent flask stats now (the pools, the
    /// walk speed and the client's stats), instead of waiting for an equipment change or a relogin.</summary>
    public static async Task RefreshMagebloodFlasks(Player player)
    {
        if (MagebloodBounds(player) is (0, 0)) return;
        RecomputePoolsAndSpeed(player);
        await SendPlayerStatSnapshot(player,
            () => PlayerStatsOffFrames(player),
            "0x01b3 player stats (Mageblood flasks)");
    }
}
