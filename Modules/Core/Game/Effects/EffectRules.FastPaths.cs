using System.Text.Json;

public static partial class EffectRules
{
    internal static bool Enabled => ItemEffectRules.Enabled;

    sealed record FastCache(int Revision, int OverlayVersion, ItemEffectRules Set);
    static readonly RuleTable<GameData.Snapshot, FastCache> FastTables = new();
    static volatile FastCache? _fastCache;

    /// <summary>Typed fast-path views of the currently active rules (charges, recovery, onslaught, marks, block triggers).</summary>
    internal static ItemEffectRules Fast
    {
        get
        {
            var snapshot = GameData.Current;
            int added = Volatile.Read(ref _globalVersion);
            var cached = _fastCache;
            if (cached is not null && cached.Revision == snapshot.Revision && cached.OverlayVersion == added)
                return cached.Set;
            lock (Gate)
            {
                snapshot = GameData.Current;
                added = _globalVersion;
                cached = _fastCache;
                if (cached is not null && cached.Revision == snapshot.Revision && cached.OverlayVersion == added)
                    return cached.Set;
                var rows = EffectiveRowsLocked(snapshot.FxRules);
                var set = ReferenceEquals(rows, snapshot.FxRules)
                    ? FastTables.GetValue(snapshot, static s => new(s.Revision, 0, new ItemEffectRules(s.FxRules))).Set
                    : new ItemEffectRules(rows, (rule, why) => Console.WriteLine($"[rules] left out the fast fx rule {rule}: {why}"));
                _fastCache = new(snapshot.Revision, added, set);
                return set;
            }
        }
    }

    internal static ItemEffectRules FastFor(Player? player) =>
        _scopedCount == 0 || player is null ? Fast : CurrentFor(player).Fast;

    internal static ItemEffectRules FastFor(LeagueRuntime? league) =>
        _scopedCount == 0 || league is null ? Fast : Current(league).Fast;

    /// <summary>The mark family prefix for a triggered mark granted skill id (or null if not a triggered mark).</summary>
    public static string? MarkFamily(string effect) => ItemEffectRules.MarkFamily(effect);

    /// <summary>Validates all fast-path and general effect rules in <paramref name="snapshot"/> before it becomes live.
    /// Throws <see cref="InvalidDataException"/> on any invalid rule definition.</summary>
    public static void Validate(GameData.Snapshot snapshot)
    {
        Game.EnsureEffectKinds();
        var fast = FastTables.GetValue(snapshot, static s => new(s.Revision, 0, new ItemEffectRules(s.FxRules))).Set;
        var errors = new List<string>();
        var counted = FxRules.CountedCharges(snapshot.FxRules, fast.ClaimedRuleIds, (rule, why) => errors.Add($"counted {rule}: {why}"));
        var countedKinds = counted.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var vocabulary = VocabularyFor(null);
        foreach (var compiled in FxRules.Compile(snapshot.FxRules, fast.ClaimedRuleIds, vocabulary, (rule, why) => errors.Add($"{rule}: {why}")))
        {
            try { _ = Parse(compiled.Stat, compiled.Ord, compiled.Json, countedKinds, vocabulary); }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
            { errors.Add($"{compiled.Rule} ({compiled.Stat}): {e.Message}"); }
        }
        _ = FxRules.Periodics(snapshot.FxRules, fast.ClaimedRuleIds, (rule, why) => errors.Add($"periodic {rule}: {why}"));
        _ = FxRules.AreaGrants(snapshot.FxRules, fast.ClaimedRuleIds, (rule, why) => errors.Add($"area {rule}: {why}"));
        _ = FxRules.MonsterRules(snapshot.FxRules, fast.ClaimedRuleIds, (rule, why) => errors.Add($"monster {rule}: {why}"));
        var bundleOnly = snapshot.FxRules
            .Where(r => r.Status != "not built" && !fast.ClaimedRuleIds.Contains(r.Id) && FxRules.IsBundleOnlyRuleRow(r))
            .ToList();
        if (bundleOnly.Count > 0)
            _ = FxRules.CompileProjectedMonsterRules(bundleOnly, "validate", (rule, why) => errors.Add($"bundle {rule}: {why}"));
        if (errors.Count > 0)
            throw new InvalidDataException($"Invalid fx rule{(errors.Count == 1 ? "" : "s")}: {string.Join("; ", errors)}");
    }
}
