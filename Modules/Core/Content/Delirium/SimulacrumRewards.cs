using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Delirium;

public sealed partial class DeliriumModule
{
    static IReadOnlySet<int> BasicOilRows = new HashSet<int>();
    static IReadOnlySet<int> CachedFragmentStashRows = new HashSet<int>();

    static readonly ConditionalWeakTable<DropDataProvider.Snapshot, DropEligibility> EligibilityCache = new();
    static readonly ConditionalWeakTable<ItemCatalog, CatalogPoolCache> PoolCaches = new();

    static void ClearRewardCaches()
    {
        EligibilityCache.Clear();
        PoolCaches.Clear();
    }

    static void LoadRewardData()
    {
        BasicOilRows = ClientTables.TableOrEmpty("BlightCraftingItems")
            .Where(row => row.Int("Tier") > 0).Select(row => row.Int("Oil")).ToHashSet();
        var fragments = new HashSet<int>();
        if (ClientTables.Has("FragmentStashTabLayout"))
            foreach (var row in ClientTables.Table("FragmentStashTabLayout"))
                foreach (int baseRow in row.Ints("StoredItems"))
                    fragments.Add(baseRow);
        CachedFragmentStashRows = fragments;
    }

    static DropEligibility EligibilityFor(DropDataProvider.Snapshot snapshot) =>
        EligibilityCache.GetValue(snapshot, static s => new DropEligibility(s));

    sealed class WeightedBasePool(ItemCatalog.BaseType[] items, double[]? cumulative, double total)
    {
        public ItemCatalog.BaseType? Pick(Random random)
        {
            if (items.Length == 0) return null;
            if (cumulative is { } cum && total > 0 && double.IsFinite(total))
            {
                double pick = random.NextDouble() * total;
                int lo = 0, hi = cum.Length - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi) >>> 1;
                    if (cum[mid] > pick) hi = mid;
                    else lo = mid + 1;
                }
                return items[lo];
            }
            return items[random.Next(items.Length)];
        }
    }

    sealed class PoolState(DropDataProvider.Snapshot snapshot, long catalogRevision, long gemSourcesRevision,
        IReadOnlySet<int> oilRows, IReadOnlySet<int> fragmentRows)
    {
        public readonly DropDataProvider.Snapshot Snapshot = snapshot;
        public readonly long CatalogRevision = catalogRevision;
        public readonly long GemSourcesRevision = gemSourcesRevision;
        public readonly IReadOnlySet<int> OilRows = oilRows;
        public readonly IReadOnlySet<int> FragmentRows = fragmentRows;
        public readonly ConcurrentDictionary<byte, LevelPools> ByLevel = new();
        IReadOnlySet<int>? gemDropPool;

        public IReadOnlySet<int> GemDropPoolFor(ItemCatalog catalog)
        {
            var existing = Volatile.Read(ref gemDropPool);
            if (existing is not null) return existing;
            var built = GemSources.DropPool(catalog);
            return Interlocked.CompareExchange(ref gemDropPool, built, null) ?? built;
        }
    }

    sealed class CatalogPoolCache
    {
        readonly object gate = new();
        PoolState? state;

        public LevelPools ForLevel(ItemCatalog catalog, DropDataProvider.Snapshot snapshot, byte level)
        {
            long catRev = catalog.Revision;
            long gemRev = GemSources.Revision;
            var oils = BasicOilRows;
            var fragments = CachedFragmentStashRows;
            var current = Volatile.Read(ref state);
            if (current is null || !ReferenceEquals(current.Snapshot, snapshot)
                || current.CatalogRevision != catRev || current.GemSourcesRevision != gemRev
                || !ReferenceEquals(current.OilRows, oils) || !ReferenceEquals(current.FragmentRows, fragments))
            {
                lock (gate)
                {
                    current = state;
                    if (current is null || !ReferenceEquals(current.Snapshot, snapshot)
                        || current.CatalogRevision != catRev || current.GemSourcesRevision != gemRev
                        || !ReferenceEquals(current.OilRows, oils) || !ReferenceEquals(current.FragmentRows, fragments))
                    {
                        current = new PoolState(snapshot, catRev, gemRev, oils, fragments);
                        Volatile.Write(ref state, current);
                    }
                }
            }
            var bound = current;
            return bound.ByLevel.GetOrAdd(level, lvl => new LevelPools(catalog, bound, lvl));
        }
    }

    sealed class LevelPools(ItemCatalog catalog, PoolState state, byte level)
    {
        readonly DropEligibility filter = EligibilityFor(state.Snapshot);
        readonly ItemCatalog.BaseType[] all =
            [.. catalog.All.Where(t => t.Supported && t.DropLevel <= level && !t.Components.Contains("Quest"))];
        readonly ConcurrentDictionary<int, WeightedBasePool> byKind = new();
        WeightedBasePool? clusterJewels, deliriumOrbs, nonClusterDeliriumOrbs;

        static WeightedBasePool Build(IEnumerable<ItemCatalog.BaseType> source, Func<ItemCatalog.BaseType, double>? weightOf)
        {
            if (weightOf is null)
            {
                var items = new List<ItemCatalog.BaseType>();
                foreach (var item in source) items.Add(item);
                return new([.. items], null, 0);
            }
            var allItems = new List<ItemCatalog.BaseType>();
            var posItems = new List<ItemCatalog.BaseType>();
            var posCum = new List<double>();
            double acc = 0, maxW = 0;
            foreach (var item in source)
            {
                allItems.Add(item);
                double w = weightOf(item);
                if (w > 0 && double.IsFinite(w))
                {
                    if (w > maxW) maxW = w;
                    posItems.Add(item);
                    acc += w;
                    posCum.Add(acc);
                }
            }
            if (acc <= 0) return new([.. allItems], null, 0);
            if (!double.IsFinite(acc))
            {
                acc = 0;
                for (int i = 0; i < posItems.Count; i++)
                {
                    acc += weightOf(posItems[i]) / maxW;
                    posCum[i] = acc;
                }
                if (acc <= 0 || !double.IsFinite(acc)) return new([.. allItems], null, 0);
            }
            return new([.. posItems], [.. posCum], acc);
        }

        static WeightedBasePool GetOrBuild(ref WeightedBasePool? slot, Func<WeightedBasePool> build)
        {
            var existing = Volatile.Read(ref slot);
            if (existing is not null) return existing;
            var built = build();
            return Interlocked.CompareExchange(ref slot, built, null) ?? built;
        }

        public WeightedBasePool ClusterJewels => GetOrBuild(ref clusterJewels, () => Build(
            all.Where(t => !filter.IsDisabled(t.Id) && (filter.HasPool("delirium_cluster_jewels")
                ? filter.WeightInPool("delirium_cluster_jewels", t.Id, level) > 0
                : t.Cluster is not null)),
            filter.HasPool("delirium_cluster_jewels") ? t => filter.WeightInPool("delirium_cluster_jewels", t.Id, level) : null));

        bool DeliriumOrbEligible(ItemCatalog.BaseType t) => !filter.IsDisabled(t.Id)
            && DeliriumOrbs.Obtainable(t.Id)
            && (!filter.HasCategory("delirium-orb") || filter.WeightInCategory("delirium-orb", t.Id) > 0);

        public WeightedBasePool DeliriumOrbsPool => GetOrBuild(ref deliriumOrbs, () => Build(
            all.Where(DeliriumOrbEligible),
            filter.HasCategory("delirium-orb") ? t => filter.WeightInCategory("delirium-orb", t.Id) : null));

        public WeightedBasePool NonClusterDeliriumOrbsPool => GetOrBuild(ref nonClusterDeliriumOrbs, () => Build(
            all.Where(t => DeliriumOrbEligible(t) && t.Cluster is null),
            filter.HasCategory("delirium-orb") ? t => filter.WeightInCategory("delirium-orb", t.Id) : null));

        public WeightedBasePool ForKind(int kind) => byKind.GetOrAdd(kind, k =>
        {
            var gems = k == 2 ? state.GemDropPoolFor(catalog) : null;
            var fragments = state.FragmentRows;
            bool weighted = k is 10 or 11 or 15 or 23 or 24;
            return Build(all.Where(t => EligibleCatalog(k, t, gems, fragments)), weighted ? t => WeightOf(k, t) : null);
        });

        bool EligibleCatalog(int kind, ItemCatalog.BaseType t, IReadOnlySet<int>? gems, IReadOnlySet<int> fragments)
        {
            if (filter.IsDisabled(t.Id)) return false;
            return kind switch
            {
                10 when filter.HasCategory("breachstone") => filter.WeightInCategory("breachstone", t.Id) > 0,
                11 when filter.HasCategory("essence") => filter.WeightInCategory("essence", t.Id) > 0,
                15 when filter.HasCategory("fossil") => filter.WeightInCategory("fossil", t.Id) > 0,
                24 when filter.HasCategory("catalyst") => filter.WeightInCategory("catalyst", t.Id) > 0
                    && t.Id != CurrencyEffects.TaintedCatalyst,
                23 when filter.HasPool("blight_oils") => filter.WeightInPool("blight_oils", t.Id, level) > 0,
                _ => Eligible(kind, t, gems, fragments),
            };
        }

        double WeightOf(int kind, ItemCatalog.BaseType t) => kind switch
        {
            10 when filter.HasCategory("breachstone") => filter.WeightInCategory("breachstone", t.Id),
            11 when filter.HasCategory("essence") => filter.WeightInCategory("essence", t.Id),
            15 when filter.HasCategory("fossil") => filter.WeightInCategory("fossil", t.Id),
            24 when filter.HasCategory("catalyst") => filter.WeightInCategory("catalyst", t.Id),
            23 when filter.HasPool("blight_oils") => filter.WeightInPool("blight_oils", t.Id, level),
            _ => 0,
        };
    }

    // The Interrogation drops from Kosis's world.db boss pool; The Front Line and Natural Affinity have no other
    // source (encounter_only with no boss/drop pool), so they stay in the Simulacrum encounter pool.
    static readonly string[] EncounterUniques = ["Voices", "Megalomaniac", "Split Personality", "Assailum", "Algor Mortis", "Perfidy",
        "The Front Line", "Natural Affinity"];

    /// <summary>The pools a reward roll draws from, backed by cached per-level weighted pools.</summary>
    sealed class RewardRolls(Player player, byte level)
    {
        public readonly Random Random = AreaRng(player);
        public readonly ItemCatalog Catalog = ItemsFor(player);
        public readonly ItemDrops Drops = DropsFor(player);
        public readonly UniqueCatalog Uniques = UniquesFor(player);
        public readonly ItemRolls Rolls = RollsFor(player);
        public readonly byte Level = level;
        public readonly MapMods? MapMods = global::Game.MapModsOf(player);
        public readonly int Voidstones = System.Numerics.BitOperations.PopCount((uint)global::Game.SocketedVoidstoneMask(player));
        public readonly bool CorruptEightModMaps = (global::Game.MapModsOf(player)?.Get(Stat.MapDroppedMapsAreCorruptedWith8Mods) ?? 0) > 0;
        readonly LevelPools Pools = PoolCaches.GetOrCreateValue(ItemsFor(player)).ForLevel(ItemsFor(player), DropDataProvider.Default.Current, level);

        /// <summary>Picks one enabled cluster jewel at this level, weighted by <c>delirium_cluster_jewels</c> when the
        /// pool is loaded (falling back to uniform across the catalog's clusters when absent).</summary>
        public ItemCatalog.BaseType? PickClusterJewel() => Pools.ClusterJewels.Pick(Random);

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
                        type = Pools.DeliriumOrbsPool.Pick(Random);
                }
                else
                {
                    type = Pools.NonClusterDeliriumOrbsPool.Pick(Random) ?? PickClusterJewel();
                }
                item = type is null ? null : ItemCatalog.Create(type);
                if (item is not null && type is not null && (ItemDrops.EquipmentClasses.Contains(type.Class) || type.Class.Contains("Jewel", StringComparison.Ordinal)))
                    item = Rolls.Roll(item with { ItemLevel = Level }, Random.Next(100) < 70 ? ItemRarity.Rare : ItemRarity.Magic, Random) with { Identified = false };
            }
            else
            {
                var type = Pools.ForKind(kind).Pick(Random);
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

    // Boss keys only their own encounter gives, so the fragment reward (kind 13) leaves them out.
    static readonly HashSet<string> EncounterKeys = new(StringComparer.Ordinal)
    {
        "Metadata/Items/MapFragments/CurrencyMavenKey",
        "Metadata/Items/MapFragments/CurrencyHarvestBossKey",
        "Metadata/Items/MapFragments/CurrencyBrequelBossKey",
        "Metadata/Items/MapFragments/AtlasMemory/CurrencyFearKey",
        "Metadata/Items/MapFragments/AtlasMemory/CurrencyBenevolenceKey",
        "Metadata/Items/MapFragments/AtlasMemory/CurrencyIgnoranceKey",
        "Metadata/Items/MapFragments/RitualBossFragment",
        "Metadata/Items/MapFragments/CurrencyMastermindsLair",
    };

    public static bool Eligible(int kind, ItemCatalog.BaseType t, IReadOnlySet<int>? gems, IReadOnlySet<int>? fragmentRows = null) => kind switch
    {
        2 => gems?.Contains(t.Row) == true,
        4 => ItemDrops.Droppable(t) && t.Class is "Ring" or "Amulet" or "Belt",
        5 => ItemDrops.Droppable(t) && t.Class is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield",
        6 => ItemDrops.Droppable(t) && ItemDrops.EquipmentClasses.Contains(t.Class) && t.Components.Contains("Weapon"),
        // 7 (Abyss), 10 (Breach), 15 (Fossils), 19 (Talismans), 22 (Legion) and 24 (Catalysts) stay for saves that already rolled them.
        7 => t.Class == "AbyssJewel" || t.Id.Contains("/JewelAbyss", StringComparison.Ordinal),
        8 => t.Class is "ExpeditionCurrency" or "ExpeditionLogbook" || t.Id.Contains("/CurrencyRefresh", StringComparison.Ordinal),
        10 => t.Id.Contains("/CurrencyBreach", StringComparison.Ordinal) || t.Id.Contains("/Breach", StringComparison.Ordinal) && t.Class == "MapFragment",
        11 => EssenceBases.Droppable(t),
        13 => t.Class == "MapFragment" && !t.Id.Contains("CurrencyAffliction", StringComparison.Ordinal)
            && !t.Id.Contains("/Scarabs/", StringComparison.Ordinal)
            && !t.Id.Contains("Complete", StringComparison.Ordinal) && !t.Id.Contains("Uber", StringComparison.Ordinal)
            && !t.Id.Contains("Quest", StringComparison.Ordinal) && !t.Name.Contains("[DNT", StringComparison.Ordinal)
            && !t.Name.StartsWith("[", StringComparison.Ordinal)
            && !t.Name.StartsWith("Allflame Ember", StringComparison.Ordinal)
            && !ItemDrops.IsRetired(t.Id) && !EncounterKeys.Contains(t.Id)
            && (fragmentRows is not { Count: > 0 } || fragmentRows.Contains(t.Row)),
        15 => t.Id.Contains("/CurrencyDelveCrafting", StringComparison.Ordinal),
        19 => t.Class == "Amulet" && t.Id.Contains("Talisman", StringComparison.Ordinal),
        20 => t.Id.Contains("/CurrencyOfferingToTheGoddess", StringComparison.Ordinal),
        22 => t.Class == "IncubatorStackable" || t.Id.Contains("CurrencyLegion", StringComparison.Ordinal) && !t.Id.Contains("Uber", StringComparison.Ordinal),
        23 => t.Class == "StackableCurrency" && BasicOilRows.Contains(t.Row),
        24 => t.Class == "StackableCurrency" && t.Id.Contains("/CurrencyJewelleryQuality", StringComparison.Ordinal)
            && t.Id != CurrencyEffects.TaintedCatalyst,
        25 => t.Cluster is not null || DeliriumOrbs.Obtainable(t.Id),
        _ => false,
    };
}
