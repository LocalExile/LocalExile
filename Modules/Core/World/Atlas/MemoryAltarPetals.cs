using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The Memory Altar lines that spend Rose Petals when a Rare monster dies
/// (<c>map_consume_X_petals_on_rare_monster_death_…</c>): the monster stands up once more, its modifiers go to the killer for
/// 30 seconds, its items become one type, it drops nothing that can have a rarity, or its non-unique equipment becomes Gold.
/// The killer pays; a line its petals do not cover does nothing. The effects are those of the memory skills these lines
/// replaced in 3.28 (poewiki, "List of memory petal skills": Panic, Mocking, Familiarity, Disbelief, Impulsiveness).
/// ESTIMATED: a kill's own petals count before it pays; with several lines the revival is paid first, then the modifiers, then
/// the items; the one type is that of an item drawn from the kill's drops, and every other item is rolled anew as that type
/// at the monster's level; an item's Gold is that of the Deepwater charts' equipment. Maps, fragments, Gold and
/// quest items are no item of the lines about types and Gold.
/// </summary>
internal static class MemoryAltarPetals
{
    const double StolenModSeconds = 30;

    static bool Counts(Player player, MonsterRarity rarity) =>
        rarity == MonsterRarity.Rare && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea;

    /// <summary>A Rare monster's death (GameEvents.Kill, after <see cref="OriginatorPetals.OnKill"/>): the revival and the modifiers.</summary>
    internal static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        var m = kill.Monster;
        if (!Counts(player, m.Rarity) || !m.Hostile || m.TemporarilyAllied || global::Game.MonsterGivesNoRewards(m)
            || global::Game.MapModsOf(player) is not { } mods) return;
        if (mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathReviveOnce) is > 0 and var revival)
            Revive(kill, revival);
        int steal = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathStealMods);
        if (steal <= 0) return;
        var catalog = ItemsFor(player).Mods;
        if (StolenMods.EligibleAffixes(m.Mods, catalog).Any() && OriginatorPetals.TrySpend(player, steal))
            player.StolenMods.Steal(m.Mods, catalog, global::Game.AreaTime(player), StolenModSeconds);
    }

    static void Revive(KillContext kill, int cost) =>
        global::Game.ReviveOnce(kill, () => OriginatorPetals.TrySpend(kill.Player, cost));

    /// <summary>A Rare monster's drops (GameEvents.Drops). A preview of them spends nothing: the petals go with the award.</summary>
    internal static void Drops(DropRoll roll)
    {
        var player = roll.Player;
        if (!Counts(player, roll.Monster.Rarity) || global::Game.MapModsOf(player) is not { } mods) return;
        int noRarity = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathDropNoItemsWithMods);
        int sameType = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathAllNaturalDropsSameClass);
        int toGold = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathConvertNonUniquesToGold);
        if (noRarity <= 0 && sameType <= 0 && toGold <= 0) return;
        RegisterTransforms(roll, noRarity, sameType, toGold);
    }

    // Keep captured state off the ordinary kill path.
    static void RegisterTransforms(DropRoll roll, int noRarity, int sameType, int toGold)
    {
        var player = roll.Player;
        int cost = 0;
        roll.AddTransform(drops =>
        {
            cost = 0;
            int held = OriginatorPetals.Of(player);
            var rng = global::Game.AreaRng(player);
            if (Pays(noRarity)) drops.RemoveAll(drop => CanHaveRarity(drop.Type));
            if (Pays(sameType)) MakeOneType(player, drops, roll.Monster, roll.Context, rng);
            if (Pays(toGold)) EquipmentToGold(player, drops, roll.Monster, rng);

            bool Pays(int petals)
            {
                if (petals <= 0 || held - cost < petals) return false;
                cost += petals;
                return true;
            }
        });
        roll.OnAward(() => { if (cost > 0) OriginatorPetals.TrySpend(player, cost); });
    }

    static bool IsFlask(string itemClass) =>
        itemClass is "LifeFlask" or "ManaFlask" or "HybridFlask" or "UtilityFlask" or "UtilityFlaskCritical" or "Tincture";

    static bool IsEquipment(string itemClass) =>
        ItemDrops.EquipmentClasses.Contains(itemClass) || itemClass == "AbyssJewel" || IsFlask(itemClass);

    internal static bool CanHaveRarity(ItemCatalog.BaseType type) => IsEquipment(type.Class) || CurrencyEffects.IsMap(type);

    static bool IsGem(string itemClass) => itemClass is "Active Skill Gem" or "Support Skill Gem";

    static bool HasType(ItemDrops.Drop drop) =>
        IsEquipment(drop.Type.Class) || IsGem(drop.Type.Class) || drop.Type.Class is "StackableCurrency" or "DivinationCard";

    static void MakeOneType(Player player, List<ItemDrops.Drop> drops, MonsterInfo monster, DropContext? kill,
        Random rng)
    {
        var natural = drops.Where(HasType).ToArray();
        if (natural.Length < 2) return;

        // Try another class from this kill if a pool is empty. Never leave a half-converted drop.
        rng.Shuffle(natural);
        var replacements = new ItemDrops.Drop[natural.Length];
        foreach (var itemClass in natural.Select(d => d.Type.Class).Distinct())
        {
            var from = DropsFor(player);
            var bases = itemClass is "StackableCurrency" or "DivinationCard" || IsGem(itemClass) ? null
                : ItemsFor(player).All.Where(t => t.Class == itemClass && t.DropLevel <= monster.Level && ItemDrops.Droppable(t)).ToList();
            int count = 0;
            foreach (var drop in natural)
            {
                if (drop.Type.Class == itemClass) continue;
                var other = itemClass switch
                {
                    "StackableCurrency" => from.CurrencyDrop(monster.Level, rng),
                    "DivinationCard" => AreaCard(from, player, monster.Level, kill, rng),
                    "Active Skill Gem" or "Support Skill Gem" => from.GemDrop(monster.Level, rng, supportsOnly: itemClass == "Support Skill Gem"),
                    _ => bases is { Count: > 0 }
                        ? from.RollBase(ItemDrops.PickLevelWeighted(bases, monster.Level, rng), monster.Level, monster.Rarity, rng)
                        : null,
                };
                if (other?.Type.Class != itemClass) break;
                replacements[count++] = other;
            }
            if (count != natural.Count(d => d.Type.Class != itemClass)) continue;
            for (int i = 0; i < drops.Count; i++)
                if (HasType(drops[i]) && drops[i].Type.Class != itemClass)
                    drops[i] = replacements[--count];
            return;
        }
    }

    // The area's card pool is the one monster kills use: a Scrying Orb puts its source map's in place of the map's own.
    static ItemDrops.Drop? AreaCard(ItemDrops from, Player player, int level, DropContext? kill, Random rng)
    {
        var map = global::Game.MapRunOf(player);
        var mods = global::Game.MapModsOf(player);
        var cardArea = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, map, mods, rng);
        // The kill's own context: drop pools match its monster and the area the player is in, not the card pool's.
        var context = kill ?? new DropContext(AreaId: player.Layout.Id);
        return from.Card(rng, level, cardArea, map?.Area.Tier ?? 0, factors: null, context,
            secondaryArea: map?.Area.SecondaryDivinationCardArea);
    }

    static void EquipmentToGold(Player player, List<ItemDrops.Drop> drops, MonsterInfo monster, Random rng)
    {
        for (int i = 0; i < drops.Count; i++)
            if (drops[i].Item.Rarity != ItemRarity.Unique && IsEquipment(drops[i].Type.Class)
                && ItemsFor(player).Find(ItemDrops.GoldId) is { Supported: true } gold)
                drops[i] = global::Game.EquipmentGold(gold, drops[i], monster.Level, rng);
    }
}
