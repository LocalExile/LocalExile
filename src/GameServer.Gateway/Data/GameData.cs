using System.Runtime.CompilerServices;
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
        public IReadOnlyList<GameDataStore.FxModifierRow> FxModifiers { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxPerRow> FxPerRows { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxAreaStatRow> FxAreaMonsterStats { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxAreaStatRow> FxAreaPlayerStats { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxAliasRow> FxAliases { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxPerAttributeRow> FxPerAttribute { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxItemLocalRow> FxItemLocal { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxSkillStatRow> FxSkillStats { get; init; } = [];
        public IReadOnlyList<(string Family, string Stat)> FxAuraEffects { get; init; } = [];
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

    public static IReadOnlyList<GameDataStore.FxAreaStatRow> FxAreaMonsterStats => FxAreaMonsterStatsFor(GameEvents.CurrentLeague());
    public static IReadOnlyList<GameDataStore.FxAreaStatRow> FxAreaPlayerStats => FxAreaPlayerStatsFor(GameEvents.CurrentLeague());
    public static IReadOnlyList<GameDataStore.FxAliasRow> FxAliases => FxAliasesFor(GameEvents.CurrentLeague());
    public static IReadOnlyList<GameDataStore.FxPerAttributeRow> FxPerAttribute => FxPerAttributeFor(GameEvents.CurrentLeague());
    public static IReadOnlyList<GameDataStore.FxItemLocalRow> FxItemLocal => FxItemLocalFor(GameEvents.CurrentLeague());
    public static IReadOnlyList<GameDataStore.FxSkillStatRow> FxSkillStats => FxSkillStatsFor(GameEvents.CurrentLeague());
    public static IReadOnlyList<(string Family, string Stat)> FxAuraEffects => FxAuraEffectsFor(GameEvents.CurrentLeague());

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
        lock (OverlayGate)
        {
            _fxOverlays.Clear();
            Volatile.Write(ref _globalMerged, null);
            _leagueMerged.Clear();
            Interlocked.Increment(ref _overlayRevision);
            SourceRevisionClock.Bump();
            Volatile.Write(ref _hasFxOverlays, 0);
        }
        StatConditions.ResetOverlays();
        ChargeEffects.ResetOverlays();
        AuraCatalog.LoadEffectTable([]);
        RecentEvents.ClearExtraWindows();
        ModRangeProvider.Default.Replace(Empty.ModRanges);
        LimitSettings.Default.Replace(Empty.Limits);
        UniqueWeightProvider.Default.Reset();
        GameDataDrops.Reset();
        GameDataCatalog.Reset();
        SystemSettings.Reset();
        Quantities.Reset();
        old?.Dispose();
    }

    static void ValidateFxTables(Snapshot snapshot)
    {
        foreach (var row in snapshot.FxAliases)
            if (!double.IsFinite(row.Scale)) throw new FormatException($"fx_aliases {row.Stat}: non-finite scale {row.Scale}");
        foreach (var row in snapshot.FxPerAttribute)
        {
            if (row.Every <= 0) throw new FormatException($"fx_per_attribute {row.Stat}: every must be positive ({row.Every})");
            if (!double.IsFinite(row.Scale)) throw new FormatException($"fx_per_attribute {row.Stat}: non-finite scale {row.Scale}");
        }
        foreach (var row in snapshot.FxItemLocal)
            if (!double.IsFinite(row.Scale)) throw new FormatException($"fx_item_local {row.Stat}: non-finite scale {row.Scale}");
        foreach (var row in snapshot.FxSkillStats)
            if (!double.IsFinite(row.Scale)) throw new FormatException($"fx_skill_stats {row.Stat}: non-finite scale {row.Scale}");
        foreach (var row in snapshot.FxAreaMonsterStats)
            if (!double.IsFinite(row.Scale)) throw new FormatException($"fx_modifiers {row.Stat} (enemies_area): non-finite scale {row.Scale}");
        foreach (var row in snapshot.FxAreaPlayerStats)
            if (!double.IsFinite(row.Scale)) throw new FormatException($"fx_modifiers {row.Stat} (players_area): non-finite scale {row.Scale}");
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
            FxModifiers = store.LoadFxModifiers(),
            FxPerRows = store.LoadFxPerRows(),
            FxAreaMonsterStats = store.LoadFxAreaMonsterRows(),
            FxAreaPlayerStats = store.LoadFxAreaPlayerRows(),
            FxAliases = store.LoadFxAliases(),
            FxPerAttribute = store.LoadFxPerAttribute(),
            FxItemLocal = store.LoadFxItemLocal(),
            FxSkillStats = store.LoadFxSkillStats(),
            FxAuraEffects = store.LoadFxAuraEffects(),
            EffectSkills = store.LoadEffectSkills(),
            EffectBuffs = store.LoadEffectBuffs(),
            FxReadsAs = store.LoadFxReadsAs(),
        };

        // Build the catalogues and settings first: a bad payload leaves the previous ranges/limits and catalogues intact.
        foreach (var validate in Validating.All) validate(snapshot);
        // The drop, weight, and active quantity/modifier tables are checked before anything is published, so a bad row changes nothing.
        var dropData = DropTableData.Load(store);
        DropDataValidation.Validate(store, dropData);
        Quantities.Validate(snapshot.FxQuantities);
        ValidateFxTables(snapshot);
        var (compiledConditions, baseWindows) = StatConditions.ValidateAndCompileBase(snapshot.FxModifiers);
        var compiledCharges = ChargeEffects.ValidateAndCompile(snapshot.FxPerRows, strict: true);
        GameDataCatalog.Reload(store);
        SystemSettings.Reload(store);
        GameDataWeights.Reload(store);
        GameDataDrops.ReloadValidated(dropData);
        ModRangeProvider.Default.Replace(ranges);
        LimitSettings.Default.Replace(limits);
        Quantities.Load(snapshot.FxQuantities);
        Volatile.Write(ref _snapshot, snapshot);
        SourceRevisionClock.Bump();
        StatConditions.ApplyBaseTable(snapshot.FxModifiers, compiledConditions, baseWindows);
        ChargeEffects.ApplyCompiledTable(compiledCharges);
        AuraCatalog.LoadEffectTable(snapshot.FxAuraEffects);
        var (uniqueWeights, uniqueWeightOverrides) = store.UniqueWeightCounts();
        Console.WriteLine($"[gateway] game data: revision {snapshot.Revision}, {ranges.Count} mod range override(s), " +
            $"{limits.Count} limit override(s), {SystemSettings.Default.Values.Count} system setting(s) ({reason}); " +
            $"{uniqueWeights} unique weight(s), {uniqueWeightOverrides} unique weight override(s); " +
            $"{dropData.CurrencyWeights.Count} currency weight(s), {dropData.Bosses.Count} boss(es), {dropData.BossItems.Count} boss item(s), " +
            $"{dropData.CardAreas.Count} card area(s), {dropData.ItemWeights.Count} item weight(s); {GameDataCatalog.Summary}");
    }

    sealed record FxOverlayEntry(
        string? Owner,
        IReadOnlyList<GameDataStore.FxAliasRow>? Aliases,
        IReadOnlyList<GameDataStore.FxPerAttributeRow>? PerAttribute,
        IReadOnlyList<GameDataStore.FxItemLocalRow>? ItemLocal,
        IReadOnlyList<(string Family, string Stat)>? AuraEffects,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? AreaMonsterStats,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? AreaPlayerStats,
        IReadOnlyList<GameDataStore.FxSkillStatRow>? SkillStats = null);

    sealed record MergedFxTables(
        int SnapshotRevision,
        long OverlayRevision,
        IReadOnlyList<GameDataStore.FxAliasRow> Aliases,
        IReadOnlyList<GameDataStore.FxPerAttributeRow> PerAttribute,
        IReadOnlyList<GameDataStore.FxItemLocalRow> ItemLocal,
        IReadOnlyList<(string Family, string Stat)> AuraEffects,
        IReadOnlyList<GameDataStore.FxAreaStatRow> AreaMonsterStats,
        IReadOnlyList<GameDataStore.FxAreaStatRow> AreaPlayerStats,
        IReadOnlyList<GameDataStore.FxSkillStatRow> SkillStats);

    static readonly object OverlayGate = new();
    static readonly List<FxOverlayEntry> _fxOverlays = [];
    static int _hasFxOverlays;
    static long _overlayRevision;
    static MergedFxTables? _globalMerged;
    static ConditionalWeakTable<LeagueRuntime, MergedFxTables> _leagueMerged = new();

    public static bool HasFxOverlays => Volatile.Read(ref _hasFxOverlays) != 0;
    public static long OverlayRevision => Volatile.Read(ref _overlayRevision);

    public static LeagueRuntime? CurrentLeague() => GameEvents.CurrentLeague();

    public static IReadOnlyList<GameDataStore.FxAliasRow> FxAliasesFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxAliases : MergedFor(league).Aliases;

    public static IReadOnlyList<GameDataStore.FxPerAttributeRow> FxPerAttributeFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxPerAttribute : MergedFor(league).PerAttribute;

    public static IReadOnlyList<GameDataStore.FxItemLocalRow> FxItemLocalFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxItemLocal : MergedFor(league).ItemLocal;

    public static IReadOnlyList<GameDataStore.FxSkillStatRow> FxSkillStatsFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxSkillStats : MergedFor(league).SkillStats;

    public static IReadOnlyList<(string Family, string Stat)> FxAuraEffectsFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxAuraEffects : MergedFor(league).AuraEffects;

    public static IReadOnlyList<GameDataStore.FxAreaStatRow> FxAreaMonsterStatsFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxAreaMonsterStats : MergedFor(league).AreaMonsterStats;

    public static IReadOnlyList<GameDataStore.FxAreaStatRow> FxAreaPlayerStatsFor(LeagueRuntime? league) =>
        Volatile.Read(ref _hasFxOverlays) == 0 ? Current.FxAreaPlayerStats : MergedFor(league).AreaPlayerStats;

    static MergedFxTables MergedFor(LeagueRuntime? league)
    {
        var snapshot = Current;
        long ovRev = Volatile.Read(ref _overlayRevision);
        if (league is null)
        {
            var cached = Volatile.Read(ref _globalMerged);
            if (cached is not null && cached.SnapshotRevision == snapshot.Revision && cached.OverlayRevision == ovRev)
                return cached;
        }
        else if (_leagueMerged.TryGetValue(league, out var cached)
            && cached.SnapshotRevision == snapshot.Revision && cached.OverlayRevision == ovRev)
        {
            return cached;
        }

        lock (OverlayGate)
        {
            snapshot = Current;
            ovRev = _overlayRevision;
            if (league is null)
            {
                if (_globalMerged is { } existing && existing.SnapshotRevision == snapshot.Revision && existing.OverlayRevision == ovRev)
                    return existing;
            }
            else if (_leagueMerged.TryGetValue(league, out var existing)
                && existing.SnapshotRevision == snapshot.Revision && existing.OverlayRevision == ovRev)
            {
                return existing;
            }

            List<GameDataStore.FxAliasRow>? aliases = null;
            List<GameDataStore.FxPerAttributeRow>? perAttr = null;
            List<GameDataStore.FxItemLocalRow>? itemLocal = null;
            List<(string Family, string Stat)>? auraEffects = null;
            List<GameDataStore.FxAreaStatRow>? areaMonster = null;
            List<GameDataStore.FxAreaStatRow>? areaPlayer = null;
            List<GameDataStore.FxSkillStatRow>? skillStats = null;
            foreach (var entry in _fxOverlays)
            {
                if (!string.IsNullOrEmpty(entry.Owner) && !AppliesToOwner(entry.Owner, league))
                    continue;
                if (entry.Aliases is { Count: > 0 }) (aliases ??= [.. snapshot.FxAliases]).AddRange(entry.Aliases);
                if (entry.PerAttribute is { Count: > 0 }) (perAttr ??= [.. snapshot.FxPerAttribute]).AddRange(entry.PerAttribute);
                if (entry.ItemLocal is { Count: > 0 }) (itemLocal ??= [.. snapshot.FxItemLocal]).AddRange(entry.ItemLocal);
                if (entry.AuraEffects is { Count: > 0 }) (auraEffects ??= [.. snapshot.FxAuraEffects]).AddRange(entry.AuraEffects);
                if (entry.AreaMonsterStats is { Count: > 0 }) (areaMonster ??= [.. snapshot.FxAreaMonsterStats]).AddRange(entry.AreaMonsterStats);
                if (entry.AreaPlayerStats is { Count: > 0 }) (areaPlayer ??= [.. snapshot.FxAreaPlayerStats]).AddRange(entry.AreaPlayerStats);
                if (entry.SkillStats is { Count: > 0 }) (skillStats ??= [.. snapshot.FxSkillStats]).AddRange(entry.SkillStats);
            }
            var built = new MergedFxTables(
                snapshot.Revision, ovRev,
                aliases is null ? snapshot.FxAliases : [.. aliases],
                perAttr is null ? snapshot.FxPerAttribute : [.. perAttr],
                itemLocal is null ? snapshot.FxItemLocal : [.. itemLocal],
                auraEffects is null ? snapshot.FxAuraEffects : [.. auraEffects],
                areaMonster is null ? snapshot.FxAreaMonsterStats : [.. areaMonster],
                areaPlayer is null ? snapshot.FxAreaPlayerStats : [.. areaPlayer],
                skillStats is null ? snapshot.FxSkillStats : [.. skillStats]);
            if (league is null) Volatile.Write(ref _globalMerged, built);
            else _leagueMerged.AddOrUpdate(league, built);
            return built;
        }
    }

    /// <summary>Registers mod-provided fx table rows (aliases, per-attribute, item-local, aura effects, and area mappings),
    /// scoped to <paramref name="owner"/> when provided; disposing removes them cleanly.</summary>
    public static IDisposable AddFxTableOverlay(
        string? owner = null,
        IReadOnlyList<GameDataStore.FxAliasRow>? aliases = null,
        IReadOnlyList<GameDataStore.FxPerAttributeRow>? perAttribute = null,
        IReadOnlyList<GameDataStore.FxItemLocalRow>? itemLocal = null,
        IReadOnlyList<(string Family, string Stat)>? auraEffects = null,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? areaMonsterStats = null,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? areaPlayerStats = null) =>
        AddFxTableOverlay(owner, aliases, perAttribute, itemLocal, auraEffects, areaMonsterStats, areaPlayerStats, skillStats: null);

    /// <summary>Registers mod-provided <c>fx_aliases</c> rows, scoped to <paramref name="owner"/> when provided.</summary>
    public static IDisposable AddFxAliases(string? owner, IReadOnlyList<GameDataStore.FxAliasRow> aliases) =>
        AddFxTableOverlay(owner, aliases, null, null, null, null, null, null, ownHandle: true);

    /// <summary>Registers mod-provided <c>fx_aliases</c> rows, optionally attaching lifetime ownership to <paramref name="owner"/>.</summary>
    public static IDisposable AddFxAliases(string? owner, IReadOnlyList<GameDataStore.FxAliasRow> aliases, bool ownHandle) =>
        AddFxTableOverlay(owner, aliases, null, null, null, null, null, null, ownHandle);

    /// <summary>Registers mod-provided <c>fx_per_attribute</c> rows, scoped to <paramref name="owner"/> when provided.</summary>
    public static IDisposable AddFxPerAttribute(string? owner, IReadOnlyList<GameDataStore.FxPerAttributeRow> perAttribute) =>
        AddFxTableOverlay(owner, null, perAttribute, null, null, null, null, null, ownHandle: true);

    /// <summary>Registers mod-provided <c>fx_per_attribute</c> rows, optionally attaching lifetime ownership to <paramref name="owner"/>.</summary>
    public static IDisposable AddFxPerAttribute(string? owner, IReadOnlyList<GameDataStore.FxPerAttributeRow> perAttribute, bool ownHandle) =>
        AddFxTableOverlay(owner, null, perAttribute, null, null, null, null, null, ownHandle);

    /// <summary>Registers mod-provided <c>fx_item_local</c> rows, scoped to <paramref name="owner"/> when provided.</summary>
    public static IDisposable AddFxItemLocal(string? owner, IReadOnlyList<GameDataStore.FxItemLocalRow> itemLocal) =>
        AddFxTableOverlay(owner, null, null, itemLocal, null, null, null, null, ownHandle: true);

    /// <summary>Registers mod-provided <c>fx_item_local</c> rows, optionally attaching lifetime ownership to <paramref name="owner"/>.</summary>
    public static IDisposable AddFxItemLocal(string? owner, IReadOnlyList<GameDataStore.FxItemLocalRow> itemLocal, bool ownHandle) =>
        AddFxTableOverlay(owner, null, null, itemLocal, null, null, null, null, ownHandle);

    /// <summary>Registers mod-provided <c>fx_aura_effects</c> rows, scoped to <paramref name="owner"/> when provided.</summary>
    public static IDisposable AddFxAuraEffects(string? owner, IReadOnlyList<(string Family, string Stat)> auraEffects) =>
        AddFxTableOverlay(owner, null, null, null, auraEffects, null, null, null, ownHandle: true);

    /// <summary>Registers mod-provided <c>fx_aura_effects</c> rows, optionally attaching lifetime ownership to <paramref name="owner"/>.</summary>
    public static IDisposable AddFxAuraEffects(string? owner, IReadOnlyList<(string Family, string Stat)> auraEffects, bool ownHandle) =>
        AddFxTableOverlay(owner, null, null, null, auraEffects, null, null, null, ownHandle);

    /// <summary>Registers mod-provided <c>fx_skill_stats</c> rows, scoped to <paramref name="owner"/> when provided.</summary>
    public static IDisposable AddFxSkillStats(string? owner, IReadOnlyList<GameDataStore.FxSkillStatRow> skillStats) =>
        AddFxTableOverlay(owner, null, null, null, null, null, null, skillStats, ownHandle: true);

    /// <summary>Registers mod-provided <c>fx_skill_stats</c> rows, optionally attaching lifetime ownership to <paramref name="owner"/>.</summary>
    public static IDisposable AddFxSkillStats(string? owner, IReadOnlyList<GameDataStore.FxSkillStatRow> skillStats, bool ownHandle) =>
        AddFxTableOverlay(owner, null, null, null, null, null, null, skillStats, ownHandle);

    /// <summary>Registers mod-provided fx table rows (aliases, per-attribute, item-local, skill-specific, aura effects, and area mappings),
    /// scoped to <paramref name="owner"/> when provided; disposing removes them cleanly.</summary>
    public static IDisposable AddFxTableOverlay(
        string? owner,
        IReadOnlyList<GameDataStore.FxAliasRow>? aliases,
        IReadOnlyList<GameDataStore.FxPerAttributeRow>? perAttribute,
        IReadOnlyList<GameDataStore.FxItemLocalRow>? itemLocal,
        IReadOnlyList<(string Family, string Stat)>? auraEffects,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? areaMonsterStats,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? areaPlayerStats,
        IReadOnlyList<GameDataStore.FxSkillStatRow>? skillStats) =>
        AddFxTableOverlay(owner, aliases, perAttribute, itemLocal, auraEffects, areaMonsterStats, areaPlayerStats, skillStats, ownHandle: true);

    /// <summary>Registers mod-provided fx table rows with explicit lifetime ownership control.</summary>
    public static IDisposable AddFxTableOverlay(
        string? owner,
        IReadOnlyList<GameDataStore.FxAliasRow>? aliases,
        IReadOnlyList<GameDataStore.FxPerAttributeRow>? perAttribute,
        IReadOnlyList<GameDataStore.FxItemLocalRow>? itemLocal,
        IReadOnlyList<(string Family, string Stat)>? auraEffects,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? areaMonsterStats,
        IReadOnlyList<GameDataStore.FxAreaStatRow>? areaPlayerStats,
        IReadOnlyList<GameDataStore.FxSkillStatRow>? skillStats,
        bool ownHandle)
    {
        var aliasesCopy = aliases is { Count: > 0 } ? aliases.ToArray() : null;
        var perAttrCopy = perAttribute is { Count: > 0 } ? perAttribute.ToArray() : null;
        var itemLocalCopy = itemLocal is { Count: > 0 } ? itemLocal.ToArray() : null;
        var auraEffectsCopy = auraEffects is { Count: > 0 } ? auraEffects.ToArray() : null;
        var areaMonsterCopy = areaMonsterStats is { Count: > 0 } ? areaMonsterStats.ToArray() : null;
        var areaPlayerCopy = areaPlayerStats is { Count: > 0 } ? areaPlayerStats.ToArray() : null;
        var skillStatsCopy = skillStats is { Count: > 0 } ? skillStats.ToArray() : null;
        if (aliasesCopy is null && perAttrCopy is null && itemLocalCopy is null
            && auraEffectsCopy is null && areaMonsterCopy is null && areaPlayerCopy is null && skillStatsCopy is null)
            return EmptyDisposable.Instance;
        if (aliasesCopy is not null)
            foreach (var r in aliasesCopy)
            {
                if (string.IsNullOrWhiteSpace(r.Stat) || string.IsNullOrWhiteSpace(r.CountsAs))
                    throw new ArgumentException("fx_aliases stat and counts_as must be non-empty", nameof(aliases));
                if (!double.IsFinite(r.Scale)) throw new ArgumentException($"fx_aliases {r.Stat}: non-finite scale", nameof(aliases));
            }
        if (perAttrCopy is not null)
            foreach (var r in perAttrCopy)
            {
                if (string.IsNullOrWhiteSpace(r.Stat) || string.IsNullOrWhiteSpace(r.CountsAs))
                    throw new ArgumentException("fx_per_attribute stat and counts_as must be non-empty", nameof(perAttribute));
                if (r.Attribute is not ("strength" or "dexterity" or "intelligence"))
                    throw new ArgumentException($"fx_per_attribute {r.Stat}: invalid attribute '{r.Attribute}'", nameof(perAttribute));
                if (r.Every <= 0) throw new ArgumentException($"fx_per_attribute {r.Stat}: every must be positive", nameof(perAttribute));
                if (!double.IsFinite(r.Scale)) throw new ArgumentException($"fx_per_attribute {r.Stat}: non-finite scale", nameof(perAttribute));
            }
        if (itemLocalCopy is not null)
            foreach (var r in itemLocalCopy)
            {
                if (string.IsNullOrWhiteSpace(r.Stat) || string.IsNullOrWhiteSpace(r.CountsAs))
                    throw new ArgumentException("fx_item_local stat and counts_as must be non-empty", nameof(itemLocal));
                if (r.Slot is not ("any" or "left_ring" or "right_ring"))
                    throw new ArgumentException($"fx_item_local {r.Stat}: invalid slot '{r.Slot}'", nameof(itemLocal));
                if (!double.IsFinite(r.Scale)) throw new ArgumentException($"fx_item_local {r.Stat}: non-finite scale", nameof(itemLocal));
            }
        if (auraEffectsCopy is not null)
            foreach (var r in auraEffectsCopy)
                if (string.IsNullOrWhiteSpace(r.Family) || string.IsNullOrWhiteSpace(r.Stat))
                    throw new ArgumentException("fx_aura_effects family and stat must be non-empty", nameof(auraEffects));
        if (skillStatsCopy is not null)
            foreach (var r in skillStatsCopy)
            {
                if (string.IsNullOrWhiteSpace(r.Stat) || string.IsNullOrWhiteSpace(r.Skill) || string.IsNullOrWhiteSpace(r.Gives))
                    throw new ArgumentException("fx_skill_stats stat, skill, and gives must be non-empty", nameof(skillStats));
                if (!double.IsFinite(r.Scale)) throw new ArgumentException($"fx_skill_stats {r.Stat}: non-finite scale", nameof(skillStats));
            }
        if (areaMonsterCopy is not null)
            foreach (var r in areaMonsterCopy)
            {
                if (string.IsNullOrWhiteSpace(r.Stat) || string.IsNullOrWhiteSpace(r.TargetStat))
                    throw new ArgumentException("fx_modifiers area stat and target must be non-empty", nameof(areaMonsterStats));
                if (!double.IsFinite(r.Scale)) throw new ArgumentException($"fx_modifiers {r.Stat}: non-finite scale", nameof(areaMonsterStats));
            }
        if (areaPlayerCopy is not null)
            foreach (var r in areaPlayerCopy)
            {
                if (string.IsNullOrWhiteSpace(r.Stat) || string.IsNullOrWhiteSpace(r.TargetStat))
                    throw new ArgumentException("fx_modifiers area stat and target must be non-empty", nameof(areaPlayerStats));
                if (!double.IsFinite(r.Scale)) throw new ArgumentException($"fx_modifiers {r.Stat}: non-finite scale", nameof(areaPlayerStats));
            }

        var entry = new FxOverlayEntry(string.IsNullOrWhiteSpace(owner) ? null : owner,
            aliasesCopy, perAttrCopy, itemLocalCopy, auraEffectsCopy, areaMonsterCopy, areaPlayerCopy, skillStatsCopy);
        lock (OverlayGate)
        {
            _fxOverlays.Add(entry);
            Volatile.Write(ref _globalMerged, null);
            _leagueMerged.Clear();
            Interlocked.Increment(ref _overlayRevision);
            SourceRevisionClock.Bump();
            Volatile.Write(ref _hasFxOverlays, 1);
        }
        var handle = new FxOverlayHandle(entry);
        if (ownHandle && !string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        return handle;
    }

    /// <summary>Registers mod-provided <c>fx_modifiers</c> rows (self conditional/alias, <c>per</c>, <c>enemies_area</c>,
    /// and <c>players_area</c>), scoped to <paramref name="owner"/> when provided; disposing removes them cleanly.</summary>
    public static IDisposable AddFxModifiers(IReadOnlyList<GameDataStore.FxModifierEntry> modifiers) =>
        AddFxModifiers(null, modifiers, ownHandle: true);

    /// <summary>Registers mod-provided <c>fx_modifiers</c> rows with explicit lifetime ownership control.</summary>
    public static IDisposable AddFxModifiers(string? owner, IReadOnlyList<GameDataStore.FxModifierEntry> modifiers, bool ownHandle = true)
    {
        if (modifiers.Count == 0) return EmptyDisposable.Instance;
        var selfRows = new List<GameDataStore.FxModifierRow>();
        var perRows = new List<GameDataStore.FxPerRow>();
        var areaMonsterRows = new List<GameDataStore.FxAreaStatRow>();
        var areaPlayerRows = new List<GameDataStore.FxAreaStatRow>();
        foreach (var row in modifiers)
        {
            if (row is null)
                throw new ArgumentException("fx_modifiers entry must not be null", nameof(modifiers));
            if (string.IsNullOrWhiteSpace(row.Stat))
                throw new ArgumentException("fx_modifiers stat must be non-empty", nameof(modifiers));
            if (row.Ord < 0)
                throw new ArgumentException($"fx_modifiers {row.Stat}: ord must be >= 0", nameof(modifiers));
            if (!double.IsFinite(row.Scale))
                throw new ArgumentException($"fx_modifiers {row.Stat}: non-finite scale", nameof(modifiers));
            if (row.How is not ("flat" or "increased" or "more" or "override" or "minimum" or "maximum" or "flag"))
                throw new ArgumentException($"fx_modifiers {row.Stat}: invalid how '{row.How}'", nameof(modifiers));

            string cond = "[]";
            bool hasConditions = false;
            if (!string.IsNullOrWhiteSpace(row.Conditions))
            {
                using var condDoc = System.Text.Json.JsonDocument.Parse(row.Conditions);
                if (condDoc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
                    throw new ArgumentException($"fx_modifiers {row.Stat}: conditions must be a JSON array", nameof(modifiers));
                hasConditions = condDoc.RootElement.GetArrayLength() > 0;
                if (hasConditions) cond = row.Conditions;
            }
            string? per = string.IsNullOrWhiteSpace(row.Per) ? null : row.Per;
            string target = string.IsNullOrWhiteSpace(row.Target) ? "self" : row.Target;
            string? areaOrPerTarget = !string.IsNullOrWhiteSpace(row.Quantity) ? row.Quantity
                : !string.IsNullOrWhiteSpace(row.CountsAs) ? row.CountsAs : null;
            switch (target)
            {
                case "enemies_area":
                    if (per is not null)
                        throw new ArgumentException($"fx_modifiers {row.Stat}: enemies_area rows cannot set per", nameof(modifiers));
                    if (hasConditions)
                        throw new ArgumentException($"fx_modifiers {row.Stat}: enemies_area rows cannot set conditions", nameof(modifiers));
                    if (areaOrPerTarget is null)
                        throw new ArgumentException($"fx_modifiers {row.Stat}: enemies_area row needs quantity or counts_as", nameof(modifiers));
                    areaMonsterRows.Add(new(row.Stat, areaOrPerTarget, row.Scale));
                    break;
                case "players_area":
                    if (per is not null)
                        throw new ArgumentException($"fx_modifiers {row.Stat}: players_area rows cannot set per", nameof(modifiers));
                    if (hasConditions)
                        throw new ArgumentException($"fx_modifiers {row.Stat}: players_area rows cannot set conditions", nameof(modifiers));
                    if (areaOrPerTarget is null)
                        throw new ArgumentException($"fx_modifiers {row.Stat}: players_area row needs quantity or counts_as", nameof(modifiers));
                    areaPlayerRows.Add(new(row.Stat, areaOrPerTarget, row.Scale));
                    break;
                case "self":
                    if (per is not null)
                    {
                        if (hasConditions)
                            throw new ArgumentException($"fx_modifiers {row.Stat}: per rows cannot set conditions", nameof(modifiers));
                        if (areaOrPerTarget is null)
                            throw new ArgumentException($"fx_modifiers {row.Stat}: per row needs quantity or counts_as", nameof(modifiers));
                        perRows.Add(new(row.Stat, row.Ord, areaOrPerTarget, row.Scale, per));
                    }
                    else
                    {
                        string? countsAs = string.IsNullOrWhiteSpace(row.CountsAs) ? null : row.CountsAs;
                        if (countsAs is not null || hasConditions)
                            selfRows.Add(new(row.Stat, row.Ord, row.Scale, cond, countsAs));
                    }
                    break;
                default:
                    throw new ArgumentException($"fx_modifiers {row.Stat}: unsupported target '{target}'", nameof(modifiers));
            }
        }
        if (selfRows.Count == 0 && perRows.Count == 0 && areaMonsterRows.Count == 0 && areaPlayerRows.Count == 0)
            return EmptyDisposable.Instance;

        var handles = new List<IDisposable>(3);
        try
        {
            if (selfRows.Count > 0)
                handles.Add(StatConditions.AddOverlay(owner ?? "", selfRows, ownHandle: false));
            if (perRows.Count > 0)
                handles.Add(ChargeEffects.AddOverlay(owner, perRows, ownHandle: false));
            if (areaMonsterRows.Count > 0 || areaPlayerRows.Count > 0)
                handles.Add(AddFxTableOverlay(owner, aliases: null, perAttribute: null, itemLocal: null, auraEffects: null,
                    areaMonsterStats: areaMonsterRows, areaPlayerStats: areaPlayerRows, skillStats: null, ownHandle: false));
        }
        catch
        {
            for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
            throw;
        }
        IDisposable result = handles.Count == 1 ? handles[0] : new CompositeFxDisposable(handles);
        if (ownHandle && !string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, result);
        return result;
    }

    sealed class EmptyDisposable : IDisposable
    {
        public static readonly EmptyDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class FxOverlayHandle(FxOverlayEntry entry) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OverlayGate)
            {
                if (_fxOverlays.Remove(entry))
                {
                    Volatile.Write(ref _globalMerged, null);
                    _leagueMerged.Clear();
                    Interlocked.Increment(ref _overlayRevision);
            SourceRevisionClock.Bump();
                    Volatile.Write(ref _hasFxOverlays, _fxOverlays.Count > 0 ? 1 : 0);
                }
            }
        }
    }

    sealed class CompositeFxDisposable(IReadOnlyList<IDisposable> items) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            for (int i = items.Count - 1; i >= 0; i--) items[i].Dispose();
        }
    }

    internal static bool AppliesToOwner(string owner, LeagueRuntime? league)
    {
        int rank = GameEventOwners.RankOf(owner);
        if (league is null)
            return rank is not (GameEventOwners.LeagueRank or GameEventOwners.LeagueModRank);
        return rank == GameEventOwners.LeagueRank ? league.Id.Equals(owner, StringComparison.OrdinalIgnoreCase)
            : rank == GameEventOwners.ModRank || league.Modules.Contains(owner);
    }

    public static int Limit(string key, int baseValue) =>
        Current.Limits.TryGetValue(key, out int value) ? Math.Max(0, value) : baseValue;
}
