using System.Text.Json;
using GameServer.Storage;
using GameServer.Core;

/// <summary>Snapshot of the 12 drop/loot tables read once from world.db and shared between validation and publication.</summary>
internal sealed record DropTableData(
    IReadOnlyList<GameDataStore.CurrencyWeightRow> CurrencyWeights,
    IReadOnlyList<GameDataStore.CurrencySourceRow> CurrencySources,
    IReadOnlyList<GameDataStore.BossRow> Bosses,
    IReadOnlyList<GameDataStore.BossItemRow> BossItems,
    IReadOnlyList<GameDataStore.CardAreaRow> CardAreas,
    IReadOnlyList<GameDataStore.CardSourceRow> CardSources,
    IReadOnlyList<GameDataStore.ItemWeightRow> ItemWeights,
    IReadOnlyList<GameDataStore.BossPoolRow> BossPools,
    IReadOnlyList<GameDataStore.RewardPoolRow> RewardPools,
    IReadOnlyList<GameDataStore.UniqueDropLevelRow> UniqueDropLevels,
    IReadOnlyList<GameDataStore.LootConstantRow> LootConstants,
    IReadOnlyList<string> RetiredItems)
{
    public static DropTableData Load(GameDataStore store) => new(
        store.LoadCurrencyWeights(),
        store.LoadCurrencySources(),
        store.LoadBosses(),
        store.LoadBossItems(),
        store.LoadCardAreas(),
        store.LoadCardSources(),
        store.LoadItemWeights(),
        store.LoadBossPools(),
        store.LoadRewardPools(),
        store.LoadUniqueDropLevels(),
        store.LoadLootConstants(),
        store.LoadRetiredItems());
}

/// <summary>
/// The drop tables: world.db's <c>drop_*</c> rows (Agents/docs/dev/drop-data-schema.md), published as an immutable
/// snapshot at startup and on <c>/reload</c>. A reader takes the snapshot, never SQLite.
/// </summary>
public static class GameDataDrops
{
    /// <summary>Checks the rows first (<see cref="DropDataValidation"/>): a bad row throws and the previous snapshot stays.</summary>
    public static void Reload(GameDataStore store, DropDataProvider? provider = null)
    {
        var data = DropTableData.Load(store);
        DropDataValidation.Drops(data);
        (provider ?? DropDataProvider.Default).Replace(data);
    }

    internal static void ReloadValidated(DropTableData data, DropDataProvider? provider = null) =>
        (provider ?? DropDataProvider.Default).Replace(data);

    public static void Reset() => DropDataProvider.Default.Reset();
}

/// <summary>Loot numbers kept in world.db's <c>loot_constants</c> (Agents/docs/dev/drop-data-schema.md), read from a drop
/// snapshot. A missing key returns the caller's fallback and logs once per data revision.</summary>
public static class LootConstants
{
    static readonly object Gate = new();
    static readonly HashSet<(DropDataProvider, long, string)> Logged = [];

    /// <summary>The value of <paramref name="key"/> in <paramref name="provider"/>'s snapshot (default provider when null).
    /// For a hot path, use <see cref="LootConstant"/> to re-read only when the revision changes.</summary>
    public static double Get(string key, double fallback, DropDataProvider? provider = null)
    {
        provider ??= DropDataProvider.Default;
        if (provider.Current.LootConstantsOrEmpty.TryGetValue(key, out var row)) return row.Value;
        LogMissing(provider, provider.Revision, key, fallback);
        return fallback;
    }

    /// <summary>The enabled rows of <c>drop_reward_pools</c> pool <paramref name="poolId"/>, or null (logged once per data
    /// revision as <c>[drops] reward pool missing</c>) so the caller can use its code fallback.</summary>
    public static IReadOnlyList<GameDataStore.RewardPoolRow>? RewardPool(string poolId, DropDataProvider? provider = null)
    {
        provider ??= DropDataProvider.Default;
        if (provider.Current.RewardPoolsOrEmpty.TryGetValue(poolId, out var rows))
        {
            var enabled = rows.Where(r => r.Enabled && r.Weight > 0).ToList();
            if (enabled.Count > 0) return enabled;
        }
        lock (Gate)
        {
            if (!Logged.Add((provider, provider.Revision, "pool:" + poolId))) return null;
            if (Logged.Count > 4096) { Logged.Clear(); Logged.Add((provider, provider.Revision, "pool:" + poolId)); }
        }
        Console.WriteLine($"[drops] drop_reward_pools: missing pool {poolId}, using code fallback");
        return null;
    }

    internal static void LogMissing(DropDataProvider provider, long revision, string key, double fallback)
    {
        lock (Gate)
        {
            if (!Logged.Add((provider, revision, key))) return;
            if (Logged.Count > 4096) { Logged.Clear(); Logged.Add((provider, revision, key)); }
        }
        Console.WriteLine($"[drops] loot_constants: missing key {key}, using {fallback.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    }
}

/// <summary>A cached handle to one <c>loot_constants</c> key: <see cref="Value"/> re-reads the snapshot only when the
/// provider's revision changed, and allocates nothing.</summary>
public sealed class LootConstant
{
    readonly DropDataProvider _provider;
    readonly double _fallback;
    /// <summary>The value read at one revision; swapped as a whole so a reader never pairs an old value with a new revision.</summary>
    sealed record Cached(long Revision, double Value);

    Cached _cached = new(-1, 0);

    public LootConstant(string key, double fallback, DropDataProvider? provider = null)
    {
        Key = key;
        _fallback = fallback;
        _provider = provider ?? DropDataProvider.Default;
    }

    public string Key { get; }

    public double Value
    {
        get
        {
            long rev = _provider.Revision;
            var cached = Volatile.Read(ref _cached);
            if (cached.Revision == rev) return cached.Value;
            double v;
            if (_provider.Current.LootConstantsOrEmpty.TryGetValue(Key, out var row)) v = row.Value;
            else { v = _fallback; LootConstants.LogMissing(_provider, rev, Key, _fallback); }
            Volatile.Write(ref _cached, new Cached(rev, v));
            return v;
        }
    }

}

/// <summary>The published drop tables. Empty until world.db is open; callers keep their code fallback.</summary>
public sealed class DropDataProvider
{
    public sealed record Snapshot(IReadOnlyDictionary<string, GameDataStore.CurrencyWeightRow> CurrencyWeights,
        IReadOnlyDictionary<string, GameDataStore.CurrencySourceRow> CurrencySources,
        IReadOnlyDictionary<string, GameDataStore.BossRow> Bosses,
        IReadOnlyDictionary<(string BossId, string ItemId), GameDataStore.BossItemRow> BossItems,
        IReadOnlyDictionary<(string AreaId, string CardId), GameDataStore.CardAreaRow> CardAreas,
        IReadOnlyDictionary<(string CardId, string SourceKind, string SourceId), GameDataStore.CardSourceRow> CardSources,
        IReadOnlyDictionary<(string Category, string ItemId), GameDataStore.ItemWeightRow> ItemWeights,
        IReadOnlyDictionary<string, IReadOnlyList<GameDataStore.BossPoolRow>>? BossPools = null,
        IReadOnlyDictionary<string, IReadOnlyList<GameDataStore.RewardPoolRow>>? RewardPools = null,
        IReadOnlyDictionary<string, GameDataStore.UniqueDropLevelRow>? UniqueDropLevels = null,
        IReadOnlyDictionary<string, GameDataStore.LootConstantRow>? LootConstants = null,
        IReadOnlySet<string>? RetiredItems = null)
    {
        static readonly IReadOnlyDictionary<string, IReadOnlyList<GameDataStore.BossPoolRow>> EmptyBossPools =
            new Dictionary<string, IReadOnlyList<GameDataStore.BossPoolRow>>(StringComparer.Ordinal);
        static readonly IReadOnlyDictionary<string, IReadOnlyList<GameDataStore.RewardPoolRow>> EmptyRewardPools =
            new Dictionary<string, IReadOnlyList<GameDataStore.RewardPoolRow>>(StringComparer.Ordinal);
        static readonly IReadOnlyDictionary<string, GameDataStore.UniqueDropLevelRow> EmptyUniqueDropLevels =
            new Dictionary<string, GameDataStore.UniqueDropLevelRow>(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, IReadOnlyList<GameDataStore.BossPoolRow>> BossPoolsOrEmpty => BossPools ?? EmptyBossPools;
        public IReadOnlyDictionary<string, IReadOnlyList<GameDataStore.RewardPoolRow>> RewardPoolsOrEmpty => RewardPools ?? EmptyRewardPools;
        static readonly IReadOnlyDictionary<string, GameDataStore.LootConstantRow> EmptyLootConstants =
            new Dictionary<string, GameDataStore.LootConstantRow>(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, GameDataStore.LootConstantRow> LootConstantsOrEmpty => LootConstants ?? EmptyLootConstants;
        static readonly IReadOnlySet<string> EmptyRetiredItems = new HashSet<string>();
        public IReadOnlySet<string> RetiredItemsOrEmpty => RetiredItems ?? EmptyRetiredItems;
        public IReadOnlyDictionary<string, GameDataStore.UniqueDropLevelRow> UniqueDropLevelsOrEmpty => UniqueDropLevels ?? EmptyUniqueDropLevels;

        public static Snapshot Empty { get; } = new(
            new Dictionary<string, GameDataStore.CurrencyWeightRow>(),
            new Dictionary<string, GameDataStore.CurrencySourceRow>(),
            new Dictionary<string, GameDataStore.BossRow>(),
            new Dictionary<(string, string), GameDataStore.BossItemRow>(),
            new Dictionary<(string, string), GameDataStore.CardAreaRow>(),
            new Dictionary<(string, string, string), GameDataStore.CardSourceRow>(),
            new Dictionary<(string, string), GameDataStore.ItemWeightRow>(),
            EmptyBossPools,
            EmptyRewardPools,
            EmptyUniqueDropLevels);
    }

    public static DropDataProvider Default { get; } = new(DropPoolOverlays.Default);

    Snapshot _snapshot = Snapshot.Empty;
    int _hasTable;
    long _dataRevision;

    public DropDataProvider() : this(new DropPoolOverlays()) { }

    public DropDataProvider(DropPoolOverlays overlays)
    {
        Overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
    }

    /// <summary>Declarative runtime drop-pool overlays layered over the SQLite snapshot and preserved across <c>/reload</c>.</summary>
    public DropPoolOverlays Overlays { get; }

    public Snapshot Current => Volatile.Read(ref _snapshot);
    public bool HasTable => Volatile.Read(ref _hasTable) != 0;

    /// <summary>Advances whenever SQLite drop tables reload or runtime drop-pool overlays change.</summary>
    public long Revision => Volatile.Read(ref _dataRevision) + Overlays.Revision;

    /// <summary>Registers a declarative drop-pool entry on this provider's <see cref="Overlays"/>, owned by <paramref name="owner"/>.</summary>
    public IDisposable RegisterOverlay(string owner, DropPoolEntry entry) => Overlays.Add(owner, entry);

    /// <summary>Registers a batch of declarative drop-pool entries on this provider's <see cref="Overlays"/>, owned by <paramref name="owner"/>.</summary>
    public IDisposable RegisterOverlays(string owner, IEnumerable<DropPoolEntry> entries) => Overlays.AddRange(owner, entries);

    public void Replace(GameDataStore store) => Replace(DropTableData.Load(store));

    internal void Replace(DropTableData data)
    {
        var weights = data.CurrencyWeights.ToDictionary(row => row.CurrencyId);
        var sources = data.CurrencySources.ToDictionary(row => $"{row.CurrencyId}|{row.SourceKind}|{row.SourceId}");
        var bosses = data.Bosses.ToDictionary(row => row.BossId);
        var items = data.BossItems.ToDictionary(row => (row.BossId, row.ItemId));
        var areas = data.CardAreas.ToDictionary(row => (row.AreaId, row.CardId));
        var cards = data.CardSources.ToDictionary(row => (row.CardId, row.SourceKind, row.SourceId));
        var itemWeights = data.ItemWeights.ToDictionary(row => (row.Category, row.ItemId));
        var bossPools = data.BossPools
            .GroupBy(row => row.BossId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<GameDataStore.BossPoolRow>)g.ToArray(), StringComparer.Ordinal);
        var rewardPools = data.RewardPools
            .GroupBy(row => row.PoolId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<GameDataStore.RewardPoolRow>)g.ToArray(), StringComparer.Ordinal);
        var uniqueDropLevels = data.UniqueDropLevels
            .ToDictionary(row => row.Name, StringComparer.OrdinalIgnoreCase);
        var lootConstants = data.LootConstants.ToDictionary(row => row.Key, StringComparer.Ordinal);
        Volatile.Write(ref _snapshot, new Snapshot(weights, sources, bosses, items, areas, cards, itemWeights,
            bossPools, rewardPools, uniqueDropLevels, lootConstants, data.RetiredItems.ToHashSet(StringComparer.Ordinal)));
        Volatile.Write(ref _hasTable, weights.Count + sources.Count + bosses.Count + items.Count + areas.Count + cards.Count
            + itemWeights.Count + bossPools.Count + rewardPools.Count + uniqueDropLevels.Count + lootConstants.Count
            + data.RetiredItems.Count > 0 ? 1 : 0);
        Interlocked.Increment(ref _dataRevision);
    }

    public void Reset()
    {
        Volatile.Write(ref _snapshot, Snapshot.Empty);
        Volatile.Write(ref _hasTable, 0);
        Interlocked.Increment(ref _dataRevision);
    }
}
