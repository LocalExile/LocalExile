using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Delirium;

public sealed partial class DeliriumModule
{
    static IReadOnlySet<int> BasicOilRows = new HashSet<int>();

    static void LoadRewardData() => BasicOilRows = ClientTables.TableOrEmpty("BlightCraftingItems")
        .Where(row => row.Int("Tier") > 0).Select(row => row.Int("Oil")).ToHashSet();

    // The Interrogation drops from Kosis's world.db boss pool; The Front Line and Natural Affinity have no other
    // source (encounter_only with no boss/drop pool), so they stay in the Simulacrum encounter pool.
    static readonly string[] EncounterUniques = ["Voices", "Megalomaniac", "Split Personality", "Assailum", "Algor Mortis", "Perfidy",
        "The Front Line", "Natural Affinity"];

    /// <summary>The pools a reward roll draws from, built once for a batch of payouts (the item catalog is large).</summary>
    sealed class RewardRolls(Player player, byte level)
    {
        public readonly Random Random = AreaRng(player);
        public readonly ItemCatalog Catalog = ItemsFor(player);
        public readonly ItemDrops Drops = DropsFor(player);
        public readonly UniqueCatalog Uniques = UniquesFor(player);
        public readonly ItemRolls Rolls = RollsFor(player);
        public readonly byte Level = level;
        public readonly ItemCatalog.BaseType[] All =
            [.. ItemsFor(player).All.Where(t => t.Supported && t.DropLevel <= level
                && !t.Components.Contains("Quest"))];
        IReadOnlySet<int>? gems;
        public readonly IReadOnlySet<int> FragmentStashRows = FragmentStashRowsOf();
        public readonly MapMods? MapMods = global::Game.MapModsOf(player);
        public readonly int Voidstones = System.Numerics.BitOperations.PopCount((uint)global::Game.SocketedVoidstoneMask(player));
        public readonly bool CorruptEightModMaps = (global::Game.MapModsOf(player)?.Get(Stat.MapDroppedMapsAreCorruptedWith8Mods) ?? 0) > 0;
        readonly DropEligibility Filter = new(DropDataProvider.Default.Current);

        static IReadOnlySet<int> FragmentStashRowsOf()
        {
            var rows = new HashSet<int>();
            if (ClientTables.Has("FragmentStashTabLayout"))
                foreach (var row in ClientTables.Table("FragmentStashTabLayout"))
                    foreach (int baseRow in row.Ints("StoredItems"))
                        rows.Add(baseRow);
            return rows;
        }

        /// <summary>Picks one enabled cluster jewel at this level, weighted by <c>delirium_cluster_jewels</c> when the
        /// pool is loaded (falling back to uniform across the catalog's clusters when absent).</summary>
        public ItemCatalog.BaseType? PickClusterJewel()
        {
            var pool = All.Where(ClusterJewelEligible).ToArray();
            return PickFrom(pool, Filter.HasPool("delirium_cluster_jewels") ? t => Filter.WeightInPool("delirium_cluster_jewels", t.Id, Level) : null);
        }

        bool ClusterJewelEligible(ItemCatalog.BaseType t) => !Filter.IsDisabled(t.Id)
            && (Filter.HasPool("delirium_cluster_jewels")
                ? Filter.WeightInPool("delirium_cluster_jewels", t.Id, Level) > 0
                : t.Cluster is not null);

        bool DeliriumOrbEligible(ItemCatalog.BaseType t) => !Filter.IsDisabled(t.Id)
            && DeliriumOrbs.Obtainable(t.Id)
            && (!Filter.HasCategory("delirium-orb") || Filter.WeightInCategory("delirium-orb", t.Id) > 0);

        bool EligibleCatalog(int kind, ItemCatalog.BaseType t)
        {
            if (Filter.IsDisabled(t.Id)) return false;
            return kind switch
            {
                10 when Filter.HasCategory("breachstone") => Filter.WeightInCategory("breachstone", t.Id) > 0,
                11 when Filter.HasCategory("essence") => Filter.WeightInCategory("essence", t.Id) > 0,
                15 when Filter.HasCategory("fossil") => Filter.WeightInCategory("fossil", t.Id) > 0,
                24 when Filter.HasCategory("catalyst") => Filter.WeightInCategory("catalyst", t.Id) > 0
                    && t.Id != CurrencyEffects.TaintedCatalyst,
                23 when Filter.HasPool("blight_oils") => Filter.WeightInPool("blight_oils", t.Id, Level) > 0,
                _ => Eligible(kind, t, kind == 2 ? gems ??= GemSources.DropPool(Catalog) : null, FragmentStashRows),
            };
        }

        double WeightOf(int kind, ItemCatalog.BaseType t) => kind switch
        {
            10 when Filter.HasCategory("breachstone") => Filter.WeightInCategory("breachstone", t.Id),
            11 when Filter.HasCategory("essence") => Filter.WeightInCategory("essence", t.Id),
            15 when Filter.HasCategory("fossil") => Filter.WeightInCategory("fossil", t.Id),
            24 when Filter.HasCategory("catalyst") => Filter.WeightInCategory("catalyst", t.Id),
            23 when Filter.HasPool("blight_oils") => Filter.WeightInPool("blight_oils", t.Id, Level),
            _ => 0,
        };

        ItemCatalog.BaseType? PickFrom(ItemCatalog.BaseType[] pool, Func<ItemCatalog.BaseType, double>? weightOf)
        {
            if (pool.Length == 0) return null;
            if (weightOf is not null)
            {
                double total = 0;
                for (int i = 0; i < pool.Length; i++)
                {
                    double w = weightOf(pool[i]);
                    if (w > 0) total += w;
                }
                if (total > 0)
                {
                    double pick = Random.NextDouble() * total;
                    ItemCatalog.BaseType? last = null;
                    for (int i = 0; i < pool.Length; i++)
                    {
                        double w = weightOf(pool[i]);
                        if (w <= 0) continue;
                        last = pool[i];
                        if (pick < w) return last;
                        pick -= w;
                    }
                    return last;
                }
            }
            return pool[Random.Next(pool.Length)];
        }

        /// <summary>One item of one AfflictionRewardTypes kind, or null when its pool has nothing at this level.</summary>
        public Item? Kind(int kind, int orbChancePct = 0, bool allowDeliriumOrbs = true)
        {
            if (kind == 18)
                kind = DeliriumMirrorEncounter.MirrorRewardPool[Random.Next(DeliriumMirrorEncounter.MirrorRewardPool.Length)];
            Item? item;
            if (kind is 0 or 9 or 16) item = Currency();
            else if (kind == 14) item = global::Game.ScarabsDisabled(MapMods) ? null : Drops.Scarab(Random, Level, MapMods)?.Item;
            else if (kind == 17) item = Drops.Card(Random, Level)?.Item;
            else if (kind == 3) item = Drops.Map(Level, MonsterRarity.Rare, Math.Clamp(Level - 67, 1, 16), Random, voidstones: Voidstones, chanceFactor: 100, tierUpgradePermillage: 0, increasedRarity: 0, corruptEightMods: CorruptEightModMaps, nightmareChancePermyriad: 0,
                elevatedRegion: MapMods?.ContentFlags.Contains(MapInfluence.ElevatedVoidstoneQuadrant) == true,
                equity: player.Instance is { } eqInst ? global::Game.LootStateOf(eqInst).Equity : null)?.Item;
            else if (kind == 1) item = Drops.UniqueDrop(Level, Random, itemLevel: Level, inMap: true)?.Item;
            else if (kind == 25)
            {
                const double BaseOrbChance = 0.55;
                bool wantCluster = !allowDeliriumOrbs || (orbChancePct == 0
                    ? Random.Next(100) < 45
                    : Random.NextDouble() >= Math.Clamp(BaseOrbChance * (1 + orbChancePct / 100d), 0, 1));
                ItemCatalog.BaseType? type;
                if (wantCluster)
                {
                    type = PickClusterJewel();
                    if (type is null && allowDeliriumOrbs)
                    {
                        var orbs = All.Where(DeliriumOrbEligible).ToArray();
                        type = PickFrom(orbs, Filter.HasCategory("delirium-orb") ? t => Filter.WeightInCategory("delirium-orb", t.Id) : null);
                    }
                }
                else
                {
                    var orbs = All.Where(t => DeliriumOrbEligible(t) && t.Cluster is null).ToArray();
                    type = PickFrom(orbs, Filter.HasCategory("delirium-orb") ? t => Filter.WeightInCategory("delirium-orb", t.Id) : null)
                        ?? PickClusterJewel();
                }
                item = type is null ? null : ItemCatalog.Create(type);
                if (item is not null && type is not null && (ItemDrops.EquipmentClasses.Contains(type.Class) || type.Class.Contains("Jewel", StringComparison.Ordinal)))
                    item = Rolls.Roll(item with { ItemLevel = Level }, Random.Next(100) < 70 ? ItemRarity.Rare : ItemRarity.Magic, Random) with { Identified = false };
            }
            else
            {
                var pool = All.Where(t => EligibleCatalog(kind, t)).ToArray();
                bool weighted = kind is 10 or 11 or 15 or 23 or 24;
                var type = PickFrom(pool, weighted ? t => WeightOf(kind, t) : null);
                item = type is null ? null : ItemCatalog.Create(type);
                if (item is not null && type is not null && (ItemDrops.EquipmentClasses.Contains(type.Class) || type.Class.Contains("Jewel", StringComparison.Ordinal)))
                    item = Rolls.Roll(item with { ItemLevel = Level }, Random.Next(100) < 70 ? ItemRarity.Rare : ItemRarity.Magic, Random) with { Identified = false };
                if (item is not null && kind == 19) item = item with { Corrupted = true };
            }
            return item is null ? null : item with { ItemLevel = Level };
        }

        Item? Currency()
        {
            if (Drops.CurrencyDrop(Level, Random, excludeScrolls: true) is not { } cur) return null;
            double w = DropDataProvider.Default.Current.CurrencyWeights.TryGetValue(cur.Type.Id, out var row) ? row.Weight : 1.0;
            // Only common orbs (weight >= 50) roll stack sizes 1-3; rare orbs (Divine/Exalt/Mirror/etc.) drop as stack 1.
            int stack = w >= 50.0 ? Random.Next(1, 4) : 1;
            return cur.Item with { StackSize = (ushort)Math.Min(cur.Type.MaxStack, stack) };
        }
    }

    /// <summary>The drop tables read once for a reward batch: enabled category and reward-pool rows, plus the base
    /// ids retired by a disabled or non-positive <c>drop_item_weights</c> row in any category.</summary>
    sealed class DropEligibility(DropDataProvider.Snapshot snapshot)
    {
        readonly HashSet<string> categories = [.. snapshot.ItemWeights.Keys.Select(key => key.Category)];
        readonly HashSet<string> disabled = [.. snapshot.ItemWeights
            .Where(pair => !pair.Value.Enabled || pair.Value.Weight <= 0).Select(pair => pair.Key.ItemId)];

        public bool HasCategory(string category) => categories.Contains(category);
        public bool HasPool(string poolId) => snapshot.RewardPoolsOrEmpty.ContainsKey(poolId);
        public bool IsDisabled(string itemId) => disabled.Contains(itemId);
        public double WeightInCategory(string category, string itemId) =>
            snapshot.ItemWeights.TryGetValue((category, itemId), out var row) && row.Enabled && row.Weight > 0
                ? row.Weight : 0;
        public double WeightInPool(string poolId, string itemId, int level)
        {
            if (!snapshot.RewardPoolsOrEmpty.TryGetValue(poolId, out var rows)) return 0;
            foreach (var row in rows)
                if (row.EntryId == itemId && row.Enabled && row.Weight > 0 && row.MinLevel <= level) return row.Weight;
            return 0;
        }
    }

    /// <summary>
    /// Everything the wave pays, rolled once when it is over: one item of a type for each cycle its bar completed
    /// (<see cref="Run.RewardCounts"/>), then the bosses' exclusive uniques and one cluster jewel. Nothing drops while
    /// the wave runs — the bars only count.
    /// </summary>
    List<Item> RollRewards(Player player, Run run)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0") return [];
        var rolls = new RewardRolls(player, (byte)SimulacrumRules.RewardLevel(run.Wave));
        var random = rolls.Random;
        var result = new List<Item>();
        for (int i = 0; i < run.Rewards.Length; i++)
        {
            int count = i < run.RewardCounts.Length ? run.RewardCounts[i] : 0;
            for (int n = 0; n < count; n++)
                if (rolls.Kind(run.Rewards[i]) is { } earned) result.Add(earned);
        }
        int bosses = (run.OmniThisWave ? 1 : 0) + (run.KosisThisWave ? 1 : 0);
        var exclusive = EncounterUniques.Select(rolls.Uniques.Find).OfType<UniqueCatalog.Definition>().ToArray();
        double uniqueChance = Math.Clamp(Setting("simulacrum_unique_chance_pct", 25) / 100, 0, 1);
        for (int i = 0; i < bosses; i++)
            if (exclusive.Length > 0 && random.NextDouble() < uniqueChance
                && rolls.Drops.PickUnique(exclusive, random) is { } definition && rolls.Uniques.Create(definition, random) is { } reward)
                result.Add(reward with
                {
                    ItemLevel = rolls.Level,
                    Identified = reward.Identified && rolls.Catalog.ByHash(reward.TypeHash)?.Class != "Jewel",
                });
        // ESTIMATED: estimated gem chance until the Kosis wave drop rate is measured.
        if (run.KosisSpawnedThisWave && random.NextDouble() < 0.02
            && rolls.Catalog.Find("Metadata/Items/Gems/SupportGemBloodsoakedBanner") is { Supported: true } banner)
            result.Add(ItemCatalog.Create(banner) with { ItemLevel = 1 });
        // A cluster jewel is part of each wave's Delirium rewards, with its own native enchantments and rolled affixes.
        if (rolls.PickClusterJewel() is { } cluster)
            result.Add(rolls.Rolls.Roll(ItemCatalog.Create(cluster) with { ItemLevel = rolls.Level }, ItemRarity.Rare, random) with { Identified = false });
        return result;
    }

    public static List<Item> RollMirrorRewards(Player player, byte level, IReadOnlyList<int> rewards, IReadOnlyList<int> counts, int splinters)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return [];
        var leagueStats = player.Instance?.AreaStats(() => AreaLeagueStats(player)) ?? AreaLeagueStats(player);
        if (DeliriumMirrorEncounter.SuppressMirrorRewardTypes(leagueStats)) return [];
        bool hasTileRewards = false;
        for (int i = 0; i < rewards.Count; i++)
        {
            if (i < counts.Count && counts[i] > 0) { hasTileRewards = true; break; }
        }
        var result = new List<Item>();
        bool unendingNightmare = leagueStats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0
            || leagueStats.GetValueOrDefault(Stat.MapDeliriumNoSplinters) > 0;
        if (hasTileRewards)
        {
            var rolls = new RewardRolls(player, level);
            int orbChance = leagueStats.GetValueOrDefault(Stat.MapAfflictionRewardsPlusPctChanceToDropDeliriumOrbs);
            for (int i = 0; i < rewards.Count; i++)
            {
                int count = i < counts.Count ? counts[i] : 0;
                for (int n = 0; n < count; n++)
                    if (rolls.Kind(rewards[i], orbChance, allowDeliriumOrbs: !unendingNightmare) is { } earned) result.Add(earned);
            }
        }
        if (splinters > 0 && !unendingNightmare && leagueStats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmareHardMode) <= 0
            && ItemsFor(player).Find("Metadata/Items/Currency/CurrencyAfflictionShard") is { Supported: true } shard)
        {
            int remaining = splinters;
            while (remaining > 0)
            {
                ushort stack = (ushort)Math.Clamp(remaining, 1, Math.Max(1, (int)shard.MaxStack));
                result.Add(ItemCatalog.Create(shard) with { StackSize = stack, ItemLevel = level });
                remaining -= stack;
            }
        }
        return result;
    }

    public static bool Eligible(int kind, ItemCatalog.BaseType t, IReadOnlySet<int>? gems, IReadOnlySet<int>? fragmentRows = null) => kind switch
    {
        2 => gems?.Contains(t.Row) == true,
        4 => ItemDrops.Droppable(t) && t.Class is "Ring" or "Amulet" or "Belt",
        5 => ItemDrops.Droppable(t) && t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield",
        6 => ItemDrops.Droppable(t) && ItemDrops.EquipmentClasses.Contains(t.Class) && t.Components.Contains("Weapon"),
        // Kept for mid-run saves that already rolled kind 7 (Abyss) or 22 (Legion) before 3.29 removed them from new rolls.
        7 => t.Class == "AbyssJewel" || t.Id.Contains("/JewelAbyss", StringComparison.Ordinal),
        8 => t.Class is "ExpeditionCurrency" or "ExpeditionLogbook" || t.Id.Contains("/CurrencyRefresh", StringComparison.Ordinal),
        10 => t.Id.Contains("/CurrencyBreach", StringComparison.Ordinal) || t.Id.Contains("/Breach", StringComparison.Ordinal) && t.Class == "MapFragment",
        11 => t.Class == "StackableCurrency" && t.Id.Contains("Essence", StringComparison.Ordinal) && !t.Id.Contains("Corrupt", StringComparison.Ordinal),
        13 => t.Class == "MapFragment" && !t.Id.Contains("CurrencyAffliction", StringComparison.Ordinal)
            && !t.Id.Contains("/Scarabs/", StringComparison.Ordinal)
            && !t.Id.Contains("Complete", StringComparison.Ordinal) && !t.Id.Contains("Uber", StringComparison.Ordinal)
            && !t.Id.Contains("Quest", StringComparison.Ordinal) && !t.Name.Contains("[DNT", StringComparison.Ordinal)
            && !t.Name.StartsWith("[", StringComparison.Ordinal)
            && !t.Name.StartsWith("Allflame Ember", StringComparison.Ordinal)
            && (fragmentRows is not { Count: > 0 } || fragmentRows.Contains(t.Row)),
        15 => t.Id.Contains("/CurrencyDelveCrafting", StringComparison.Ordinal),
        19 => t.Class == "Amulet" && t.Id.Contains("Talisman", StringComparison.Ordinal),
        20 => t.Id.Contains("/CurrencyOfferingToTheGoddess", StringComparison.Ordinal),
        22 => t.Class == "IncubatorStackable" || t.Id.Contains("CurrencyLegion", StringComparison.Ordinal) && !t.Id.Contains("Uber", StringComparison.Ordinal),
        23 => t.Class == "StackableCurrency" && (BasicOilRows.Contains(t.Row)
            || t.Id == "Metadata/Items/Currency/CurrencyExtractOil"),
        24 => t.Class == "StackableCurrency" && t.Id.Contains("/CurrencyJewelleryQuality", StringComparison.Ordinal)
            && t.Id != CurrencyEffects.TaintedCatalyst,
        25 => t.Cluster is not null || DeliriumOrbs.Obtainable(t.Id),
        _ => false,
    };
}
