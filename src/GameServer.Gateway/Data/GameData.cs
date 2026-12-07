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

    public static IReadOnlyList<GameDataStore.EffectSkillRow> EffectSkills => Volatile.Read(ref _effectSkills);
    static IReadOnlyList<GameDataStore.EffectSkillRow> _effectSkills = [];
    /// <summary>The enabled rows of <c>effect_buffs</c>: the buffs released skills give (the game module reads them).</summary>
    public static IReadOnlyList<GameDataStore.EffectBuffRow> EffectBuffs => Volatile.Read(ref _effectBuffs);
    /// <summary>The fx rules as their tables have them (fx_rules and its four tables).</summary>
    public static IReadOnlyList<GameDataStore.FxRuleRow> FxRules => Volatile.Read(ref _fxRules);
    static IReadOnlyList<GameDataStore.FxRuleRow> _fxRules = [];

    /// <summary>The area modifiers the fx tables turn into stats of the area's monsters (fx_modifiers rows with the
    /// target enemies_area).</summary>
    public static IReadOnlyList<GameDataStore.FxAreaMonsterRow> FxAreaMonsterStats => Volatile.Read(ref _fxAreaMonsterStats);
    /// <summary>Area modifiers that give the area's players a stat they already act on (fx_modifiers, target
    /// players_area; the row's MonsterStat is the player's stat here).</summary>
    public static IReadOnlyList<GameDataStore.FxAreaMonsterRow> FxAreaPlayerStats => Volatile.Read(ref _fxAreaPlayerStats);
    static IReadOnlyList<GameDataStore.FxAreaMonsterRow> _fxAreaPlayerStats = [];
    /// <summary>A character's stats that are a general stat for one skill (fx_skill_stats).</summary>
    public static IReadOnlyList<GameDataStore.FxSkillStatRow> FxSkillStats => Volatile.Read(ref _fxSkillStats);
    static IReadOnlyList<GameDataStore.FxSkillStatRow> _fxSkillStats = [];
    /// <summary>Stats that are also another stat, with no condition (fx_aliases).</summary>
    public static IReadOnlyList<GameDataStore.FxAliasRow> FxAliases => Volatile.Read(ref _fxAliases);
    static IReadOnlyList<GameDataStore.FxAliasRow> _fxAliases = [];
    /// <summary>Stats that give another stat per so many points of an attribute (fx_per_attribute).</summary>
    public static IReadOnlyList<GameDataStore.FxPerAttributeRow> FxPerAttribute => Volatile.Read(ref _fxPerAttribute);
    static IReadOnlyList<GameDataStore.FxPerAttributeRow> _fxPerAttribute = [];
    /// <summary>The fx_item_local rows: item-local stats that count as a character stat while worn in a slot.</summary>
    public static IReadOnlyList<GameDataStore.FxItemLocalRow> FxItemLocal => Volatile.Read(ref _fxItemLocal);
    static IReadOnlyList<GameDataStore.FxItemLocalRow> _fxItemLocal = [];
    /// <summary>What an actor of another kind reads for a stat a bundle gives it (fx_reads_as).</summary>
    public static IReadOnlyList<GameDataStore.FxReadsAsRow> FxReadsAs => Volatile.Read(ref _fxReadsAs);
    static IReadOnlyList<GameDataStore.FxReadsAsRow> _fxReadsAs = [];
    static IReadOnlyList<GameDataStore.FxAreaMonsterRow> _fxAreaMonsterStats = [];
    static IReadOnlyList<GameDataStore.EffectBuffRow> _effectBuffs = [];
    public static Snapshot Current => Volatile.Read(ref _snapshot);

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
        Volatile.Write(ref _fxRules, []);
        Volatile.Write(ref _effectSkills, []);
        Volatile.Write(ref _effectBuffs, []);
        ModRangeProvider.Default.Replace(Empty.ModRanges);
        LimitSettings.Default.Replace(Empty.Limits);
        UniqueWeightProvider.Default.Reset();
        GameDataDrops.Reset();
        GameDataCatalog.Reset();
        SystemSettings.Reset();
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
        var fxRules = store.LoadFxRules();
        var snapshot = new Snapshot(Interlocked.Increment(ref _revision), ranges, limits)
        {
            FxRules = fxRules
        };
        var effectSkills = store.LoadEffectSkills();
        var effectBuffs = store.LoadEffectBuffs();
        var fxModifiers = store.LoadFxModifiers();
        var fxPerRows = store.LoadFxPerRows();
        var fxAreaMonsterStats = store.LoadFxAreaMonsterRows();
        var fxUnscalable = store.LoadFxUnscalable();

        // Build the catalogues and settings first: a bad payload leaves the previous ranges/limits and catalogues intact.
        foreach (var validate in Validating.All) validate(snapshot);
        // The drop and weight tables are checked before anything is published, so a bad row changes nothing.
        DropDataValidation.Validate(store);
        GameDataCatalog.Reload(store);
        SystemSettings.Reload(store);
        GameDataWeights.Reload(store);
        GameDataDrops.Reload(store);
        ModRangeProvider.Default.Replace(ranges);
        LimitSettings.Default.Replace(limits);
        Volatile.Write(ref _fxRules, fxRules);
        Volatile.Write(ref _fxAreaMonsterStats, fxAreaMonsterStats);
        var baseReadsAs = store.LoadFxReadsAs();
        var baseAuraEffects = store.LoadFxAuraEffects();
        lock (OverlayGate)
        {
            _baseFxSkillStats = store.LoadFxSkillStats();
            _baseFxAliases = store.LoadFxAliases();
            _baseFxPerAttribute = store.LoadFxPerAttribute();
            _baseFxItemLocal = store.LoadFxItemLocal();
            _baseFxAuraEffects = baseAuraEffects;
            _baseFxReadsAs = baseReadsAs;
            _baseEffectSkills = effectSkills;
            _baseEffectBuffs = effectBuffs;
            _baseUnscalableStats = fxUnscalable.Stats;
            _baseUnscalableLines = fxUnscalable.Lines;
            PublishFxOverlaysLocked();
        }
        Volatile.Write(ref _fxAreaPlayerStats, store.LoadFxAreaPlayerRows());
        QuantityHooks.Install();
        Quantities.Load(store.LoadFxQuantityFormulas());
        StatConditions.LoadTable(fxModifiers);
        ChargeEffects.LoadTable(fxPerRows);
        StatConditions.SetRecorderStats(fxRules.Where(r => r.Status != "not built" && r.Do.Any(d => d.Action == "raise"))
            .SelectMany(r => r.Sources.Where(s => s.Kind == "stat").Select(s => s.Key)));
        Volatile.Write(ref _snapshot, snapshot);
        var (uniqueWeights, uniqueWeightOverrides) = store.UniqueWeightCounts();
        var drop = store.DropCounts();
        Console.WriteLine($"[gateway] game data: revision {snapshot.Revision}, {ranges.Count} mod range override(s), " +
            $"{limits.Count} limit override(s), {SystemSettings.Default.Values.Count} system setting(s) ({reason}); " +
            $"{uniqueWeights} unique weight(s), {uniqueWeightOverrides} unique weight override(s); " +
            $"{drop.CurrencyWeights} currency weight(s), {drop.Bosses} boss(es), {drop.BossItems} boss item(s), " +
            $"{drop.CardAreas} card area(s), {drop.ItemWeights} item weight(s); {fxRules.Count} fx rule(s), {effectSkills.Count} effect skill(s), {effectBuffs.Count} effect buff(s); {GameDataCatalog.Summary}");
    }

    static readonly object OverlayGate = new();
    static IReadOnlyList<GameDataStore.FxSkillStatRow> _baseFxSkillStats = [];
    static IReadOnlyList<GameDataStore.FxAliasRow> _baseFxAliases = [];
    static IReadOnlyList<GameDataStore.FxPerAttributeRow> _baseFxPerAttribute = [];
    static IReadOnlyList<GameDataStore.FxItemLocalRow> _baseFxItemLocal = [];
    static IReadOnlyList<(string Family, string Stat)> _baseFxAuraEffects = [];
    static IReadOnlyList<GameDataStore.FxReadsAsRow> _baseFxReadsAs = [];
    static IReadOnlyList<GameDataStore.EffectSkillRow> _baseEffectSkills = [];
    static IReadOnlyList<GameDataStore.EffectBuffRow> _baseEffectBuffs = [];
    static IReadOnlyDictionary<string, bool> _baseUnscalableStats = new Dictionary<string, bool>(StringComparer.Ordinal);
    static IReadOnlyDictionary<string, bool> _baseUnscalableLines = new Dictionary<string, bool>(StringComparer.Ordinal);

    static readonly List<IReadOnlyList<GameDataStore.FxSkillStatRow>> _modFxSkillStats = [];
    static readonly List<IReadOnlyList<GameDataStore.FxAliasRow>> _modFxAliases = [];
    static readonly List<IReadOnlyList<GameDataStore.FxPerAttributeRow>> _modFxPerAttribute = [];
    static readonly List<IReadOnlyList<GameDataStore.FxItemLocalRow>> _modFxItemLocal = [];
    static readonly List<IReadOnlyList<(string Family, string Stat)>> _modFxAuraEffects = [];
    static readonly List<IReadOnlyList<GameDataStore.FxReadsAsRow>> _modFxReadsAs = [];
    static readonly List<IReadOnlyList<GameDataStore.EffectSkillRow>> _modEffectSkills = [];
    static readonly List<IReadOnlyList<GameDataStore.EffectBuffRow>> _modEffectBuffs = [];
    static readonly List<IReadOnlyDictionary<string, bool>> _modUnscalableLines = [];

    static void PublishFxOverlaysLocked()
    {
        Volatile.Write(ref _fxSkillStats, _modFxSkillStats.Count == 0 ? _baseFxSkillStats : [.. _baseFxSkillStats, .. _modFxSkillStats.SelectMany(x => x)]);
        Volatile.Write(ref _fxAliases, _modFxAliases.Count == 0 ? _baseFxAliases : [.. _baseFxAliases, .. _modFxAliases.SelectMany(x => x)]);
        Volatile.Write(ref _fxPerAttribute, _modFxPerAttribute.Count == 0 ? _baseFxPerAttribute : [.. _baseFxPerAttribute, .. _modFxPerAttribute.SelectMany(x => x)]);
        Volatile.Write(ref _fxItemLocal, _modFxItemLocal.Count == 0 ? _baseFxItemLocal : [.. _baseFxItemLocal, .. _modFxItemLocal.SelectMany(x => x)]);
        Volatile.Write(ref _fxReadsAs, _modFxReadsAs.Count == 0 ? _baseFxReadsAs : [.. _baseFxReadsAs, .. _modFxReadsAs.SelectMany(x => x)]);
        Volatile.Write(ref _effectSkills, _modEffectSkills.Count == 0 ? _baseEffectSkills : [.. _baseEffectSkills, .. _modEffectSkills.SelectMany(x => x)]);
        Volatile.Write(ref _effectBuffs, _modEffectBuffs.Count == 0 ? _baseEffectBuffs : [.. _baseEffectBuffs, .. _modEffectBuffs.SelectMany(x => x)]);
        AuraCatalog.LoadEffectTable(_modFxAuraEffects.Count == 0 ? _baseFxAuraEffects : [.. _baseFxAuraEffects, .. _modFxAuraEffects.SelectMany(x => x)]);
        if (_modUnscalableLines.Count == 0)
        {
            ModScaling.LoadTable(_baseUnscalableStats, _baseUnscalableLines);
        }
        else
        {
            var mergedLines = new Dictionary<string, bool>(_baseUnscalableLines, StringComparer.Ordinal);
            foreach (var layer in _modUnscalableLines)
                foreach (var (k, v) in layer) mergedLines[k] = v;
            ModScaling.LoadTable(_baseUnscalableStats, mergedLines);
        }
    }

    /// <summary>Adds mod-provided fx table rows (skill stats, aliases, per-attribute, item-local, aura effects,
    /// reads-as, unscalable lines, effect skills, and effect buffs) on top of world.db; disposing removes them
    /// atomically and invalidates downstream caches.</summary>
    public static IDisposable AddFxTableOverlay(
        IReadOnlyList<GameDataStore.FxSkillStatRow>? skillStats = null,
        IReadOnlyList<GameDataStore.FxAliasRow>? aliases = null,
        IReadOnlyList<GameDataStore.FxPerAttributeRow>? perAttribute = null,
        IReadOnlyList<GameDataStore.FxItemLocalRow>? itemLocal = null,
        IReadOnlyList<(string Family, string Stat)>? auraEffects = null,
        IReadOnlyList<GameDataStore.FxReadsAsRow>? readsAs = null,
        IReadOnlyDictionary<string, bool>? unscalableLines = null,
        IReadOnlyList<GameDataStore.EffectSkillRow>? effectSkills = null,
        IReadOnlyList<GameDataStore.EffectBuffRow>? effectBuffs = null)
    {
        lock (OverlayGate)
        {
            if (skillStats is { Count: > 0 }) _modFxSkillStats.Add(skillStats);
            if (aliases is { Count: > 0 }) _modFxAliases.Add(aliases);
            if (perAttribute is { Count: > 0 }) _modFxPerAttribute.Add(perAttribute);
            if (itemLocal is { Count: > 0 }) _modFxItemLocal.Add(itemLocal);
            if (auraEffects is { Count: > 0 }) _modFxAuraEffects.Add(auraEffects);
            if (readsAs is { Count: > 0 }) _modFxReadsAs.Add(readsAs);
            if (unscalableLines is { Count: > 0 }) _modUnscalableLines.Add(unscalableLines);
            if (effectSkills is { Count: > 0 }) _modEffectSkills.Add(effectSkills);
            if (effectBuffs is { Count: > 0 }) _modEffectBuffs.Add(effectBuffs);
            PublishFxOverlaysLocked();
        }
        return new FxOverlayHandle(skillStats, aliases, perAttribute, itemLocal, auraEffects, readsAs, unscalableLines, effectSkills, effectBuffs);
    }

    sealed class FxOverlayHandle(
        IReadOnlyList<GameDataStore.FxSkillStatRow>? skillStats,
        IReadOnlyList<GameDataStore.FxAliasRow>? aliases,
        IReadOnlyList<GameDataStore.FxPerAttributeRow>? perAttribute,
        IReadOnlyList<GameDataStore.FxItemLocalRow>? itemLocal,
        IReadOnlyList<(string Family, string Stat)>? auraEffects,
        IReadOnlyList<GameDataStore.FxReadsAsRow>? readsAs,
        IReadOnlyDictionary<string, bool>? unscalableLines,
        IReadOnlyList<GameDataStore.EffectSkillRow>? effectSkills,
        IReadOnlyList<GameDataStore.EffectBuffRow>? effectBuffs) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OverlayGate)
            {
                if (skillStats is { Count: > 0 }) _modFxSkillStats.Remove(skillStats);
                if (aliases is { Count: > 0 }) _modFxAliases.Remove(aliases);
                if (perAttribute is { Count: > 0 }) _modFxPerAttribute.Remove(perAttribute);
                if (itemLocal is { Count: > 0 }) _modFxItemLocal.Remove(itemLocal);
                if (auraEffects is { Count: > 0 }) _modFxAuraEffects.Remove(auraEffects);
                if (readsAs is { Count: > 0 }) _modFxReadsAs.Remove(readsAs);
                if (unscalableLines is { Count: > 0 }) _modUnscalableLines.Remove(unscalableLines);
                if (effectSkills is { Count: > 0 }) _modEffectSkills.Remove(effectSkills);
                if (effectBuffs is { Count: > 0 }) _modEffectBuffs.Remove(effectBuffs);
                PublishFxOverlaysLocked();
            }
        }
    }

    public static int Limit(string key, int baseValue) =>
        Current.Limits.TryGetValue(key, out int value) ? Math.Max(0, value) : baseValue;
}
