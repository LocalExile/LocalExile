using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Ritual;

/// <summary>
/// Implements all 16 Ritual Omens (<c>Metadata/Items/Currency/AncestralOmen*</c>):
/// Each character can consume one Omen per combat instance.
/// </summary>
public static class RitualOmens
{
    public const string Amelioration = "Metadata/Items/Currency/AncestralOmenOnDeathPreventExpLoss";
    public const string Return = "Metadata/Items/Currency/AncestralOmenOnDeathCreatePortal";
    public const string DeathDancing = "Metadata/Items/Currency/AncestralOmenOnCriticalLifeAvoidDamage";
    public const string Refreshment = "Metadata/Items/Currency/AncestralOmenOnCriticalLifeRecoverFlaskCharges";
    public const string SoulDevourer = "Metadata/Items/Currency/AncestralOmenOnLevelingUpGainSoulEater";
    public const string Acceleration = "Metadata/Items/Currency/AncestralOmenOnLevelingUpSpawnAccelerationShrine";
    public const string Fortune = "Metadata/Items/Currency/AncestralOmenOnChanceMakeUnique";
    public const string Jeweller = "Metadata/Items/Currency/AncestralOmenOnJewellersMakeFullSockets";
    public const string Connections = "Metadata/Items/Currency/AncestralOmenOnFusingMakeFullLinks";
    public const string Trichromatism = "Metadata/Items/Currency/AncestralOmenOnChromaticAddWhiteSockets";
    public const string Revenge = "Metadata/Items/Currency/AncestralOmenOnDeathNearbyEnemiesMoreDamage";
    public const string Bequeathal = "Metadata/Items/Currency/AncestralOmenOnDeathGemsGainExperience";
    public const string Resurgence = "Metadata/Items/Currency/AncestralOmenOnCriticalLifeRecoupLife";
    public const string Adrenaline = "Metadata/Items/Currency/AncestralOmenOnCriticalLifeGainAdrenaline";
    public const string DeathsDoor = "Metadata/Items/Currency/AncestralOmenOnCriticalLifeGainShadeForm";
    public const string Brilliance = "Metadata/Items/Currency/AncestralOmenOnLevelingUpGainExperienceBuff";

    static readonly byte[] BagRows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory];
    static readonly string[] LowLifeOmens = [DeathDancing, Resurgence, Refreshment, Adrenaline, DeathsDoor];

    sealed class PlayerOmenState
    {
        public bool ConsumedInArea;
        public double DeathDancingUntil;
        public double AdrenalineUntil;
        public double ResurgenceUntil;
        public double ShadeFormUntil;
        public double NextStatExpiry;
        public double SoulEaterUntil;
        public double BrillianceUntil;
        public long CachedInventoryMutation = -1;
        public bool HasLowLifeOmen;
    }

    static readonly ConditionalWeakTable<Player, PlayerOmenState> States = new();

    public static void Clear() => States.Clear();

    static PlayerOmenState StateOf(Player player) => States.GetOrCreateValue(player);

    static bool IsCombatArea(Player player) =>
        !InTown(player) && HideoutCatalog.ByArea(player.Layout.Hash) is null;

    static bool HasOmen(Player player, string omenId)
    {
        var items = ItemsOf(player);
        if (ItemsFor(player).Find(omenId) is not { } type) return false;
        foreach (byte row in BagRows)
            foreach (var item in items.Items(row))
                if (item.Item.TypeHash == type.Hash) return true;
        return false;
    }

    static async Task<bool> TryConsumeOmen(Player player, string omenId, Action? committed = null)
    {
        bool limited = IsCombatArea(player);
        var state = StateOf(player);
        if (limited && state.ConsumedInArea) return false;
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        if (catalog.Find(omenId) is not { } type) return false;
        foreach (byte row in BagRows)
        {
            if (row == PlayerInventories.ExpandedInventory && !ExpandedInventoryGranted(player)) continue;
            var found = items.Items(row).FirstOrDefault(i => i.Item.TypeHash == type.Hash);
            if (found is null) continue;
            string key = $"Ritual/omen/{CharacterName(player)}";
            var instance = limited ? player.Instance : null;
            if (instance is not null && !instance.ContentState.TryAdd(key, "1"))
            {
                state.ConsumedInArea = true;
                return false;
            }
            var taken = items.ConsumeOne(row, found.Id);
            if (taken is null)
            {
                instance?.ContentState.TryRemove(key, out _);
                continue;
            }
            if (limited) state.ConsumedInArea = true;
            committed?.Invoke();
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                items.NextRevision(row), [found.Id], taken.Left is { } left ? [left] : []),
                $"0x00bf Omen consumed: {type.Name}");
            await Send(player, InstanceChat.ChatLine($"Your {type.Name} has been consumed."),
                $"0x0017 Omen consumed chat ({type.Name})");
            return true;
        }
        return false;
    }

    static bool HasAnyOmen(Player player, string[] omenIds)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        foreach (string id in omenIds)
        {
            if (catalog.Find(id) is not { } type) continue;
            foreach (byte row in BagRows)
                foreach (var item in items.Items(row))
                    if (item.Item.TypeHash == type.Hash) return true;
        }
        return false;
    }

    // ---- 1. Crafting Omens --------------------------------------------------------------------------------------------

    public static async Task<Item?> OnCurrencyCrafting(Player player, Item target, uint currencyTypeHash, Random random)
    {

        // Compatibility for callers of the standalone hook. Ordinary currency use commits the cost with the orb.
        if (PrepareCraft(player, target, currencyTypeHash, random) is not { } craft
            || ItemsFor(player).ByHash(craft.Cost.Item.TypeHash) is not { } omen) return null;
        return await TryConsumeOmen(player, omen.Id) ? craft.Result : null;
    }

    internal static GameEvents.PaidCurrencyCraft? PrepareCraft(Player player, Item target, uint currencyTypeHash, Random random)
    {
        var catalog = ItemsFor(player);
        string? id = catalog.ByHash(currencyTypeHash)?.Id switch
        {
            CurrencyEffects.OrbOfChance => Fortune,
            CurrencyEffects.JewellersOrb => Jeweller,
            CurrencyEffects.OrbOfFusing => Connections,
            CurrencyEffects.ChromaticOrb => Trichromatism,
            _ => null,
        };
        if (id is null || ItemModStats.IsLockedByCorruption(target, catalog.Mods) || target.Mirrored
            || (id == Fortune && target.Vestigial)
            || catalog.Find(id) is not { } omen || catalog.ByHash(target.TypeHash) is not { } targetType) return null;
        var items = ItemsOf(player);
        foreach (byte row in BagRows)
        {
            var found = items.Items(row).FirstOrDefault(i => i.Item.TypeHash == omen.Hash && !items.IsOffered(i.Id));
            if (found is null || row == PlayerInventories.ExpandedInventory && !ExpandedInventoryGranted(player)) continue;
            bool limited = IsCombatArea(player);
            string? key = limited ? $"Ritual/omen/{CharacterName(player)}" : null;
            if (key is not null && (StateOf(player).ConsumedInArea || player.Instance.ContentState.ContainsKey(key))) return null;
            if (Craft(player, target, targetType, id, random) is not { } result) return null;
            return new(result, row, found, key, () =>
            {
                if (limited) StateOf(player).ConsumedInArea = true;
                return Send(player, InstanceChat.ChatLine($"Your {omen.Name} has been consumed."),
                    $"0x0017 Omen consumed chat ({omen.Name})");
            });
        }
        return null;
    }

    static Item? Craft(Player player, Item target, ItemCatalog.BaseType targetType, string omen, Random random)
    {
        var catalog = ItemsFor(player);
        // Omen of Fortune: Orb of Chance -> guaranteed chanceable Unique of that base type via the shared
        // OrbOfChanceUnique pipeline (excludes Synthesised/Fractured/Eldritch/EncounterOnly/Corrupted/Mirrored/Replica/
        // Foulborn/zero-weight uniques, weights by UniqueWeight, preserves influences/implicits/enchants/fixed sockets,
        // and creates before consuming the Omen).
        if (omen == Fortune && target.Rarity == ItemRarity.Normal
            && !RollsFor(player).HasEldritchImplicit(target)
            && OrbOfChanceUnique.TryRollUnique(catalog, UniquesFor(player), DropsFor(player), target, random, guaranteed: true) is { } created)
            return created;

        // Omen of the Jeweller: Jeweller's Orb -> maximum possible sockets (preserving any Abyssal sockets).
        if (omen == Jeweller)
        {
            int maxSockets = CurrencyEffects.MaximumSockets(target, targetType);
            int capacity = CurrencyEffects.SocketCapacity(target, targetType);
            var abyss = target.Sockets.Where(s => s.Colour == SocketColour.Abyss).ToArray();
            bool blockedByAbyssOnly = abyss.Length > 0
                && ItemModStats.Local(target, catalog.Mods).ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets);
            if (!blockedByAbyssOnly && maxSockets > 0 && target.Sockets.Count < Math.Min(maxSockets, capacity)
                && target.Sockets.All(s => s.Gem is null))
            {
                // As with a Jeweller's Orb, kept sockets keep their colours and the added ones are white.
                var ordinary = target.Sockets.Where(s => s.Colour != SocketColour.Abyss).ToArray();
                int ordinaryCount = Math.Max(0, maxSockets - abyss.Length);
                var sockets = new ItemSocket[maxSockets];
                for (int i = 0; i < ordinaryCount; i++)
                    sockets[i] = i < ordinary.Length ? ordinary[i]
                        : new ItemSocket(CurrencyEffects.NewSocketColour(target, catalog, targetType, random));
                for (int i = 0; i < abyss.Length && ordinaryCount + i < maxSockets; i++)
                    sockets[ordinaryCount + i] = abyss[i];
                // A Heist "All Sockets Linked" enchant keeps the ordinary sockets in one group, as a Jeweller's Orb does.
                bool allLinked = ItemModStats.LocalValue(target, catalog.Mods, Stat.LocalAllSocketsLinked) != 0;
                IReadOnlyList<byte> links = allLinked && ordinaryCount > 0
                    ? [(byte)ordinaryCount, .. Enumerable.Repeat((byte)1, maxSockets - ordinaryCount)]
                    : [.. Enumerable.Repeat((byte)1, maxSockets)];
                return target with { Sockets = sockets, Links = links };
            }
        }

        // Omen of Connections: Orb of Fusing -> all linkable (non-Abyssal) sockets linked.
        if (omen == Connections && target.Sockets.Count >= 2
            && target.Sockets.Count <= CurrencyEffects.SocketCapacity(target, targetType))
        {
            var fullLinks = MaxLinkLayout(target.Sockets);
            bool alreadyFull = target.Links is { } curLinks && curLinks.SequenceEqual(fullLinks);
            bool hasLinkablePair = fullLinks.Any(g => g >= 2);
            if (hasLinkablePair && !alreadyFull)
                return target with { Links = fullLinks };
        }

        if (omen == Trichromatism)
        {
            var sockets = target.Sockets.ToArray();
            var ordinary = Enumerable.Range(0, sockets.Length)
                .Where(i => sockets[i].Colour is SocketColour.Red or SocketColour.Green or SocketColour.Blue or SocketColour.White).ToArray();
            if (ordinary.Length >= 3)
            {
                random.Shuffle(ordinary);
                var req = catalog.Requirements(targetType);
                // A Heist "no red/green/blue sockets" enchant drops that colour from the guaranteed three.
                var required = new[] { SocketColour.Red, SocketColour.Green, SocketColour.Blue }
                    .Where(c => !CurrencyEffects.ColourBanned(target, catalog.Mods, c)).ToArray();
                for (int i = 0; i < ordinary.Length; i++)
                {
                    // The sockets past the guaranteed three roll as a Chromatic Orb's do, white included.
                    var colour = i < required.Length ? required[i] : CurrencyEffects.RollAllowed(target, catalog.Mods, req, random);
                    int index = ordinary[i];
                    sockets[index] = sockets[index] with { Colour = colour };
                }
                return target with { Sockets = sockets };
            }
        }

        return null;
    }

    static byte[] MaxLinkLayout(IReadOnlyList<ItemSocket> sockets)
    {
        var groups = new List<byte>();
        byte run = 0;
        foreach (var socket in sockets)
        {
            if (socket.Colour == SocketColour.Abyss)
            {
                if (run > 0) { groups.Add(run); run = 0; }
                groups.Add(1);
            }
            else
            {
                run++;
            }
        }
        if (run > 0) groups.Add(run);
        return [.. groups];
    }

    // ---- 2. On-Death Omens (DeathPenaltyPct + PlayerDied) --------------------------------------------------------------

    public static async Task<decimal> OnDeathPenaltyPct(Player player, decimal percent)
    {
        if (percent <= 0 || !IsCombatArea(player)) return percent;
        if (await TryConsumeOmen(player, Amelioration))
            return percent / 4; // 75% less XP lost
        return percent;
    }

    public static async Task OnPlayerDied(Player player, uint experienceLost)
    {
        if (!IsCombatArea(player)) return;
        // Omen of Return: open a town portal at death location.
        if (await TryConsumeOmen(player, Return))
        {
            var at = player.Walk.Position(AreaTime(player));
            await GameEvents.RequestPortal(player, at.X, at.Y, "Omen of Return");
            return;
        }
        if (await TryConsumeOmen(player, Revenge))
        {
            var at = player.Walk.Position(AreaTime(player));
            foreach (var (_, monster) in player.Area.MonstersNear(at, 50))
                if (monster.Hostile && !monster.Dead && monster.Life > 0 && Dist(at, monster.Walk.Position(AreaTime(player))) <= 50)
                    monster.SetTemporaryStats("Ritual/Revenge", RevengeStats);
            return;
        }
        if (experienceLost > 0 && await TryConsumeOmen(player, Bequeathal))
            await GrantGemExperience(player, (int)Math.Min(int.MaxValue, 3L * experienceLost));
    }

    static readonly IReadOnlyDictionary<uint, int> RevengeStats =
        new Dictionary<uint, int> { [Stat.DamageTakenPlusPctFinalFromAncestralOmen] = 25 };

    // ---- 3. Critical Life (<= 25%) Omens & Timed Buff Refresh (checked in AreaTick) ------------------------------------

    public static async Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea || !IsCombatArea(player)) return;
        var st = StateOf(player);
        double now = AreaTime(player);

        if (st.NextStatExpiry > 0 && now >= st.NextStatExpiry)
        {
            st.NextStatExpiry = 0;
            MarkPlayerStats(player, PlayerStatStep.Subscribers);
            await SendCharacterStats(player, PlayerStatChange.Build);
        }

        if (player.PlayerLife == 0) return;
        if (st.ConsumedInArea) return;
        var items = ItemsOf(player);
        if (items.Mutations != st.CachedInventoryMutation)
        {
            st.CachedInventoryMutation = items.Mutations;
            st.HasLowLifeOmen = HasAnyOmen(player, LowLifeOmens);
        }
        if (!st.HasLowLifeOmen) return;
        if (player.PlayerMaxLife == 0 || player.PlayerLife * 4 > player.PlayerMaxLife) return;

        // Priority order: Resurgence -> Refreshment -> Adrenaline -> Death-dancing -> Death's Door.
        if (await TryConsumeOmen(player, Resurgence))
        {
            st.NextStatExpiry = st.ResurgenceUntil = now + 4;
            await SendCharacterStats(player, PlayerStatChange.Build);
        }
        else if (await TryConsumeOmen(player, Refreshment))
        {
            await GainFlaskCharges(player, int.MaxValue, "Omen of Refreshment");
        }
        else if (await TryGainOmenAdrenaline(player, st, now))
        {
            await SendCharacterStats(player, PlayerStatChange.Build);
        }
        else if (await TryConsumeOmen(player, DeathDancing))
        {
            st.NextStatExpiry = st.DeathDancingUntil = now + 4;
            await SendCharacterStats(player, PlayerStatChange.Build);
        }
        else if (await TryConsumeOmen(player, DeathsDoor))
        {
            st.NextStatExpiry = st.ShadeFormUntil = now + 3;
            player.Area.Buffs.Set(player.Id, new(1018, player.Id, U68: Buff.Seconds(3)));
            await SendCharacterStats(player, PlayerStatChange.Build);
            player.PhysicalImmunityUntil = Math.Max(player.PhysicalImmunityUntil, now + 3.0);
        }
    }

    static Task<bool> TryGainOmenAdrenaline(Player player, PlayerOmenState state, double now)
    {
        if (!HasOmen(player, Adrenaline)) return Task.FromResult(false);
        var stats = global::Game.CharacterPlayerStats(player);
        if (global::Game.AlreadyHasAdrenaline(player, now, stats)) return Task.FromResult(false);
        return TryConsumeOmen(player, Adrenaline, () =>
        {
            state.NextStatExpiry = state.AdrenalineUntil = now + 10;
            global::Game.OnAdrenalineGainedLocked(player, now, stats);
            player.Area.Buffs.Set(player.Id, new(RitualTables.AdrenalineBuffRow, player.Id, U68: Buff.Seconds(10)));
        });
    }

    // ---- 4. Level-Up Omens (GameEvents.PlayerLevelUp) ------------------------------------------------------------------

    public static async Task OnLevelUp(Player player, int level)
    {
        if (!IsCombatArea(player)) return;
        double now = AreaTime(player);
        var st = StateOf(player);
        if (await TryConsumeOmen(player, SoulDevourer))
        {
            st.NextStatExpiry = st.SoulEaterUntil = now + 300;
            await SendCharacterStats(player, PlayerStatChange.Build);
        }
        else if (await TryConsumeOmen(player, Acceleration))
            await GameServer.Modules.Shrines.ShrineManager.SpawnReward(player, "Acceleration");
        else if (await TryConsumeOmen(player, Brilliance))
        {
            int mapRate = MapModsOf(player)?.Get(Stat.MapPlayerBuffTimePassedPlusPctOnlyBuffCategory) ?? 0;
            double duration = 60 / RecipientEffectTime.Rate(1, stat => stat == Stat.BuffTimePassedPlusPctOnlyBuffCategory ? mapRate : 0);
            st.NextStatExpiry = st.BrillianceUntil = now + duration;
            MarkPlayerStats(player, PlayerStatStep.Subscribers);
            player.Area.Buffs.Set(player.Id, new(2298, player.Id, U68: Buff.Seconds(duration)));
            await SendCharacterStats(player, PlayerStatChange.Build);
        }
    }

    // ---- 5. Ongoing Buff Stat / Damage / Kill / XP Hooks ---------------------------------------------------------------

    public static void ApplyStats(StatSheet sheet)
    {
        if (!States.TryGetValue(sheet.Player, out var st)) return;
        double now = AreaTime(sheet.Player);
        if (now < st.AdrenalineUntil)
        {
            sheet.Add(Stat.HasAdrenaline, 1);
            sheet.Add(Stat.DamagePlusPct, 100);
            sheet.Add(Stat.AttackSpeedPlusPct, 25);
            sheet.Add(Stat.BaseCastSpeedPlusPct, 25);
            sheet.Add(Stat.BaseMovementVelocityPlusPct, 25);
            sheet.Add(Stat.AdditionalPhysicalDamageReductionPct, 10);
        }
        if (now < st.SoulEaterUntil) sheet.Add(Stat.MapPlayerConsumeNearbySouls, 1);
        if (now < st.BrillianceUntil) sheet.Add(Stat.ExperienceGainPlusPct, 100);
        if (now < st.ResurgenceUntil) sheet.Add(Stat.DamageTakenGoesToLifeOver4SecondsPct, 100);
        if (now < st.DeathDancingUntil) sheet.Add(Stat.AvoidDamagePct, 75);
        if (now < st.ShadeFormUntil) sheet.Add(Stat.StealthPlusPct, 100);
    }
}
