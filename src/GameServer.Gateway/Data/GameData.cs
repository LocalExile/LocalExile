using GameServer.Storage;

/// <summary>
/// The Gateway's game content: world.db (built from <c>sql/</c>, Agents/docs/dev/databases.md) read at startup and on
/// <c>/reload</c>, published as atomically swapped snapshots the catalogues read. A reload that fails keeps the
/// previous snapshots.
/// </summary>
public static class GameData
{
    public sealed record Snapshot(int Revision,
        IReadOnlyDictionary<(string ModId, int Index), (int Min, int Max)> ModRanges,
        IReadOnlyDictionary<string, int> Limits)
    {
        public IReadOnlyList<GameDataStore.FxRuleRow> FxRules { get; init; } = [];
        public IReadOnlyDictionary<string, string> FxQuantities { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public IReadOnlyList<GameDataStore.EffectSkillRow> EffectSkills { get; init; } = [];
        public IReadOnlyList<GameDataStore.EffectBuffRow> EffectBuffs { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxReadsAsRow> FxReadsAs { get; init; } = [];
    }

    public static readonly GameEvent<Action<Snapshot>> Validating = new();

    static readonly Snapshot Empty = new(0,
        new Dictionary<(string, int), (int, int)>(),
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));

    static GameDataStore? _store;
    static Snapshot _snapshot = Empty;
    static int _revision;

    /// <summary>data/world.db, or <c>Game_WORLD_DB</c>.</summary>
    public static string DefaultPath => GameDataStore.DefaultPath;

    public static GameDataStore? Store => _store;
    public static Snapshot Current => Volatile.Read(ref _snapshot);
    public static IReadOnlyList<GameDataStore.FxRuleRow> FxRules => Current.FxRules;
    public static IReadOnlyList<GameDataStore.EffectSkillRow> EffectSkills => Current.EffectSkills;
    public static IReadOnlyList<GameDataStore.EffectBuffRow> EffectBuffs => Current.EffectBuffs;
    public static IReadOnlyList<GameDataStore.FxReadsAsRow> FxReadsAs => Current.FxReadsAs;

    /// <summary>Open world.db (bringing it up to date from sql/) and publish its rows. Called once at Gateway startup.</summary>
    public static void Open(string path)
    {
        var store = new GameDataStore(path);
        var old = _store;
        _store = store;
        try
        {
            Reload("startup");
        }
        catch
        {
            _store = old;
            store.Dispose();
            throw;
        }
        old?.Dispose();
    }

    public static void Close()
    {
        var old = _store;
        _store = null;
        Volatile.Write(ref _snapshot, Empty);
        ModRangeProvider.Default.Replace(Empty.ModRanges);
        LimitSettings.Default.Replace(Empty.Limits);
        UniqueWeightProvider.Default.Reset();
        GameDataDrops.Reset();
        GameDataCatalog.Reset();
        SystemSettings.Reset();
        Quantities.Reset();
        old?.Dispose();
    }

    /// <summary>Read the content and publish it. A failed read leaves the previous snapshot in place.</summary>
    public static void Reload(string reason)
    {
        var store = _store ?? throw new InvalidOperationException("the game-data store is not open");
        var ranges = store.LoadModRanges()
            .ToDictionary(row => (row.ModId, row.StatIndex), row => (row.Minimum, row.Maximum));
        var limits = store.LoadLimits()
            .ToDictionary(row => row.Key, row => row.Value, StringComparer.OrdinalIgnoreCase);
        var snapshot = new Snapshot(Interlocked.Increment(ref _revision), ranges, limits)
        {
            FxRules = store.LoadFxRules(),
            FxQuantities = store.LoadFxQuantities(),
            EffectSkills = store.LoadEffectSkills(),
            EffectBuffs = store.LoadEffectBuffs(),
            FxReadsAs = store.LoadFxReadsAs(),
        };

        // Build the catalogues and settings first: a bad payload leaves the previous ranges/limits and catalogues intact.
        foreach (var validate in Validating.All) validate(snapshot);
        // The drop, weight, and active quantity tables are checked before anything is published, so a bad row changes nothing.
        DropDataValidation.Validate(store);
        Quantities.Validate(snapshot.FxQuantities);
        GameDataCatalog.Reload(store);
        SystemSettings.Reload(store);
        GameDataWeights.Reload(store);
        GameDataDrops.Reload(store);
        ModRangeProvider.Default.Replace(ranges);
        LimitSettings.Default.Replace(limits);
        Quantities.Load(snapshot.FxQuantities);
        Volatile.Write(ref _snapshot, snapshot);
        var (uniqueWeights, uniqueWeightOverrides) = store.UniqueWeightCounts();
        var drop = store.DropCounts();
        Console.WriteLine($"[gateway] game data: revision {snapshot.Revision}, {ranges.Count} mod range override(s), " +
            $"{limits.Count} limit override(s), {SystemSettings.Default.Values.Count} system setting(s) ({reason}); " +
            $"{uniqueWeights} unique weight(s), {uniqueWeightOverrides} unique weight override(s); " +
            $"{drop.CurrencyWeights} currency weight(s), {drop.Bosses} boss(es), {drop.BossItems} boss item(s), " +
            $"{drop.CardAreas} card area(s), {drop.ItemWeights} item weight(s); {GameDataCatalog.Summary}");
    }

    internal static bool AppliesToOwner(string owner, LeagueRuntime league)
    {
        int rank = GameEventOwners.RankOf(owner);
        return rank == GameEventOwners.LeagueRank ? league.Id.Equals(owner, StringComparison.OrdinalIgnoreCase)
            : rank == GameEventOwners.ModRank || league.Modules.Contains(owner);
    }

    public static int Limit(string key, int baseValue) =>
        Current.Limits.TryGetValue(key, out int value) ? Math.Max(0, value) : baseValue;
}
