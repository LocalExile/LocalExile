using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Storage;
using GameServer.Core;

/// <summary>
/// Turns the fx rule tables (fx_rules, fx_rule_sources, fx_rule_when, fx_rule_if, fx_rule_do) into rules of the engine
/// (<see cref="EffectRules"/>). It runs when the game data loads, never during play: what comes out is the same rule
/// object a row of effect_rules gives, so a rule from the tables costs an event exactly what one from JSON does.
/// A row the engine cannot carry out yet is refused with the reason (a part with no code, groups it cannot combine).
/// Agents/docs/dev/effect-rules.md, "The fx tables".
/// </summary>
public static class FxRules
{
    /// <summary>One engine rule from the tables: the stat that turns it on, its place among that stat's rules, and
    /// the rule as the engine reads it.</summary>
    public sealed record Compiled(string Rule, string Stat, int Ord, string Json);

    static readonly Dictionary<string, string> Triggers = new(StringComparer.Ordinal)
    {
        ["hit"] = "hit", ["kill"] = "kill", ["kill_after_recovery"] = "kill_after_recovery", ["when_hit"] = "when_hit", ["block"] = "block", ["stun"] = "stun",
        ["skill_use"] = "skill_use", ["active"] = "worn", ["skill_hit"] = "skill_hit", ["flask_use"] = "flask_use",
        ["inflict"] = "inflict", ["interval"] = "interval",
        ["area_enter"] = "area_enter", ["area_made"] = "area_made", ["critical"] = "hit", ["custom"] = "custom", ["death"] = "death",
    };

    static bool IsGrantAction(string action) =>
        action is "grant" or "grant_unique_bundle" or "grant_mod_bundle";

    static JsonObject ExtractBundleNode(string action, JsonObject with)
    {
        if (action == "grant")
        {
            return with["bundle"]?.DeepClone() as JsonObject
                ?? throw new FormatException("the action \"grant\" needs \"bundle\"");
        }
        var bundle = with["bundle"]?.DeepClone() as JsonObject ?? new JsonObject();
        if (action == "grant_unique_bundle")
        {
            if (with["unique"] is { } u) bundle["unique"] = u.DeepClone();
            if (with["variant"] is { } v) bundle["variant"] = v.DeepClone();
            if (bundle["unique"] is null)
                throw new FormatException("the action \"grant_unique_bundle\" needs \"unique\"");
        }
        else if (action == "grant_mod_bundle")
        {
            if (with["mod"] is { } m) bundle["mod"] = m.DeepClone();
            if (with["mods"] is { } ms) bundle["mods"] = ms.DeepClone();
            if (with["stats"] is { } st) bundle["stats"] = st.DeepClone();
            if (bundle["mod"] is null && bundle["mods"] is null && bundle["stats"] is null)
                throw new FormatException("the action \"grant_mod_bundle\" needs \"mod\", \"mods\", or \"stats\"");
        }
        if (with["exclude_stats"] is { } ex) bundle["exclude_stats"] = ex.DeepClone();
        if (with["include_rules"] is { } ir) bundle["include_rules"] = ir.DeepClone();
        if (with["shows"] is { } sh) bundle["shows"] = sh.DeepClone();
        if (with["name"] is { } nm) bundle["name"] = nm.DeepClone();
        return bundle;
    }

    internal static bool IsAreaGrantRow(GameDataStore.FxRuleRow row) =>
        row.Sources.Count > 0 && row.Sources.All(s => s.Kind == "area")
        && row.When.Count == 1 && row.When[0].Trigger == "active"
        && row.If.Count == 0
        && row.Do.Count == 1 && IsGrantAction(row.Do[0].Action)
        && row.Do[0].Target is "enemies_area" or "players_area" or "area";

    internal static bool IsBundleOnlyRuleRow(GameDataStore.FxRuleRow row) =>
        row.Sources.Count > 0 && row.Sources.All(s => s.Kind is "unique" or "mod");

    internal static bool IsMonsterRuleRow(GameDataStore.FxRuleRow row)
    {
        if (IsBundleOnlyRuleRow(row)) return false;
        if (row.Sources.Any(s => s.Kind == "monster")) return true;
        if (row.When.Count == 1 && Object(row.When[0].Args)["who"]?.GetValue<string>() == "monster") return true;
        return false;
    }

    /// <summary>Every enabled fx rule the engine can carry out, one entry per stat or carrier source that turns it on.
    /// <paramref name="skipIds"/> excludes rule IDs already handled by fast-path dispatch or disabled by a mod.
    /// <paramref name="refused"/> is told each rule left out, and why.</summary>
    public static List<Compiled> Compile(IReadOnlyList<GameDataStore.FxRuleRow> rows, Action<string, string>? refused = null) =>
        Compile(rows, null, refused);

    /// <summary>Every enabled fx rule the engine can carry out, skipping any rule id in <paramref name="skipIds"/>.</summary>
    public static List<Compiled> Compile(IReadOnlyList<GameDataStore.FxRuleRow> rows, IReadOnlySet<string>? skipIds,
        Action<string, string>? refused = null) => Compile(rows, skipIds, EffectRules.VocabularyFor(null), refused);

    internal static List<Compiled> Compile(IReadOnlyList<GameDataStore.FxRuleRow> rows, IReadOnlySet<string>? skipIds,
        EffectRules.Vocabulary vocabulary, Action<string, string>? refused)
    {
        var result = new List<Compiled>();
        var ords = new Dictionary<string, int>(StringComparer.Ordinal);
        var recoveryPositions = new HashSet<long>();
        foreach (var row in rows.OrderBy(r => r.Position))
        {
            if (row.Status == "not built") continue;
            if (skipIds is not null && skipIds.Contains(row.Id)) continue;
            // Unconditional active area grants to enemies_area/players_area/area go through AreaGrants.
            if (IsAreaGrantRow(row)) continue;
            // Rules whose giver is a monster (kind "monster", or who "monster") go through MonsterRules.
            if (IsMonsterRuleRow(row)) continue;
            // Rules sourced exclusively by unique/mod ids project through bundles rather than player triggers.
            if (IsBundleOnlyRuleRow(row)) continue;
            try
            {
                var rule = Engine(row, vocabulary);
                if (row.When[0].Trigger == "kill_after_recovery"
                    && (row.Position is not long position || !recoveryPositions.Add(position)))
                    throw new FormatException("a kill_after_recovery rule needs a unique position");
                // A summed chance is one rule for all its stats (its sources), not one for each.
                bool summed = rule["chance"] is JsonObject chance && chance.ContainsKey("sum");
                bool single = summed || row.Sources.Count == 1;
                foreach (var (kind, key) in summed ? row.Sources.Take(1) : row.Sources)
                {
                    var json = single ? rule : (JsonObject)rule.DeepClone();
                    string emitKey = key;
                    switch (kind)
                    {
                        case "stat":
                            if (json.ContainsKey("only")) throw new FormatException("\"source_is\" names a skill, and the source is not a skill's stat");
                            break;
                        case "skill":
                            json["carrier"] = Game.SkillCarrier;
                            break;
                        case "item":
                            if (json.ContainsKey("only")) throw new FormatException("\"source_is\" names a skill, and the source is not a skill's stat");
                            json["carrier"] = LocalStat(key) ? Game.ItemCarrier
                                : throw new FormatException($"an \"item\" source reads the item's own (local) stats, and \"{key}\" is the character's: its kind is \"stat\"");
                            break;
                        case "area":
                            if (json.ContainsKey("only")) throw new FormatException("\"source_is\" names a skill, and the source is not a skill's stat");
                            if (Program.Stats.Key(key) is null) throw new FormatException($"unknown area stat \"{key}\"");
                            json["carrier"] = Game.AreaCarrier;
                            break;
                        case "passive":
                            if (json.ContainsKey("only")) throw new FormatException("\"source_is\" names a skill, and the source is not a skill's stat");
                            string passiveId = Game.ResolvePassiveSourceKey(key)
                                ?? throw new FormatException($"unknown passive \"{key}\"");
                            json["carrier"] = Game.PassiveCarrier;
                            json["source_key"] = passiveId;
                            emitKey = $"passive:{passiveId}";
                            break;
                        case "buff":
                            if (json.ContainsKey("only")) throw new FormatException("\"source_is\" names a skill, and the source is not a skill's stat");
                            if (!Game.IsKnownBuffId(key)) throw new FormatException($"unknown buff \"{key}\"");
                            json["carrier"] = Game.BuffCarrier;
                            json["source_key"] = key;
                            emitKey = $"buff:{key}";
                            break;
                        case "always":
                            if (json.ContainsKey("only")) throw new FormatException("\"source_is\" names a skill, and the source is not a skill's stat");
                            json["always"] = true;
                            emitKey = $"always:{row.Id}";
                            break;
                        case "unique":
                        case "mod":
                            continue;
                        default:
                            throw new FormatException($"a source of kind \"{kind}\" has no code yet");
                    }
                    int ord = ords.GetValueOrDefault(emitKey);
                    ords[emitKey] = ord + 1;
                    result.Add(new(row.Id, emitKey, ord, json.ToJsonString()));
                }
                if (row.Sources.Count == 0) throw new FormatException("no source");
            }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                refused?.Invoke(row.Id, e.Message);
            }
        }
        return result;
    }

    static bool TryObject(string text, out JsonObject? obj)
    {
        try
        {
            obj = JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject;
            return obj is not null;
        }
        catch (JsonException)
        {
            obj = null;
            return false;
        }
    }

    internal static bool IsCountedChargeRow(GameDataStore.FxRuleRow row)
    {
        if (row.When.Count != 1 || row.When[0].Trigger != "interval") return false;
        if (row.Do.Count != 1 || row.Do[0].Action != "charge") return false;
        return TryObject(row.Do[0].Args, out var args) && args!.ContainsKey("maximum");
    }

    internal static bool IsLegacyPeriodicChargeRow(GameDataStore.FxRuleRow row)
    {
        if (row.When.Count != 1 || row.When[0].Trigger != "interval") return false;
        if (row.Sources.Count != 1 || row.Sources[0].Kind != "stat") return false;
        if (row.Do.Count != 1 || row.Do[0].Action != "charge" || row.Do[0].Target != "self") return false;
        if (!TryObject(row.Do[0].Args, out var doArgs) || doArgs!.ContainsKey("maximum")) return false;
        if (!string.IsNullOrWhiteSpace(row.Do[0].Timers) && row.Do[0].Timers.Trim() != "[]") return false;
        if (row.If.Select(r => r.Group).Distinct().Count() > 1) return false;
        foreach (var (_, name, negate, text) in row.If)
        {
            if (!TryObject(text, out var asked)) return false;
            string? word = asked!["is"] is JsonValue isVal && isVal.TryGetValue<string>(out var s1) ? s1
                : asked["event"] is JsonValue evVal && evVal.TryGetValue<string>(out var s2) ? s2 : null;
            bool supported = (name, word, negate) switch
            {
                ("recently", "been_hit", _) => true,
                ("self_state", "stationary", false) => true,
                ("self_state", "moving", false) => true,
                ("recently", "detonated_mines", true) => true,
                ("recently", "lost_charge", true) => true,
                _ => false,
            };
            if (!supported) return false;
        }
        return true;
    }

    /// <summary>The "interval" rules of a counted charge: a "charge" action whose type is not an Endurance, Frenzy or
    /// Power Charge and that names the stat of its maximum ({"type":"void","maximum":{"stat":"maximum_void_arrows"}}).
    /// The rule's stat is the period, its "seconds" the scale ({"from":"roll","scale":0.001} for milliseconds).</summary>
    public static List<Game.CountedCharge> CountedCharges(IReadOnlyList<GameDataStore.FxRuleRow> rows, Action<string, string>? refused = null) =>
        CountedCharges(rows, null, refused, null);

    public static List<Game.CountedCharge> CountedCharges(IReadOnlyList<GameDataStore.FxRuleRow> rows, IReadOnlySet<string>? skipIds,
        Action<string, string>? refused = null, HashSet<string>? claimedIds = null)
    {
        var result = new List<Game.CountedCharge>();
        foreach (var row in rows)
        {
            if (row.Status == "not built" || (skipIds is not null && skipIds.Contains(row.Id))
                || !IsCountedChargeRow(row)) continue;
            claimedIds?.Add(row.Id);
            try
            {
                var with = Object(row.Do[0].Args);
                string name = with["type"]?.GetValue<string>() ?? throw new FormatException("the action \"charge\" needs \"type\"");
                if (name == "random" || Enum.TryParse<ChargeType>(name, ignoreCase: true, out _))
                    throw new FormatException($"\"{name}\" charges are the charge system's: a timed rule for them has no \"maximum\"");
                if (row.Sources.Count != 1 || row.Sources[0].Kind != "stat") throw new FormatException("a timed rule is turned on by one stat");
                uint every = Program.Stats.Key(row.Sources[0].Key) ?? throw new FormatException($"unknown stat \"{row.Sources[0].Key}\"");
                string maximumName = with["maximum"]?["stat"]?.GetValue<string>() ?? throw new FormatException("\"maximum\" names a stat: {\"stat\":...}");
                uint maximum = Program.Stats.Key(maximumName) ?? throw new FormatException($"unknown stat \"{maximumName}\"");
                var seconds = Object(row.When[0].Args)["seconds"] as JsonObject ?? throw new FormatException("a counted charge's timer is the stat's value: {\"from\":\"roll\",\"scale\":...}");
                if (seconds["from"]?.GetValue<string>() != "roll") throw new FormatException("a counted charge's timer is the stat's value (\"from\":\"roll\")");
                double scale = seconds["scale"]?.GetValue<double>() ?? 1;
                int count = JsonNode.Parse(row.Do[0].Value) is JsonValue n ? (int)n.GetValue<double>() : 1;
                if (row.If.Count > 0) throw new FormatException("a counted charge's timer takes no condition so far");
                result.Add(new(name, every, scale, Math.Max(1, count), maximum));
            }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or ArgumentException)
            {
                refused?.Invoke(row.Id, e.Message);
            }
        }
        return result;
    }

    /// <summary>The "interval" rules that give or take charges, as the charge system's own timers read them
    /// (ChargeGains.Periodic): the stat, the charge type (null: a random one each), the one condition the timers know,
    /// and the period and count worked out from the stat's value. <paramref name="refused"/> is told each one left out.</summary>
    public static List<ChargeGains.Periodic> Periodics(IReadOnlyList<GameDataStore.FxRuleRow> rows, Action<string, string>? refused = null) =>
        Periodics(rows, null, refused, null);

    public static List<ChargeGains.Periodic> Periodics(IReadOnlyList<GameDataStore.FxRuleRow> rows, IReadOnlySet<string>? skipIds,
        Action<string, string>? refused = null, HashSet<string>? claimedIds = null)
    {
        var result = new List<ChargeGains.Periodic>();
        foreach (var row in rows)
        {
            if (row.Status == "not built" || (skipIds is not null && skipIds.Contains(row.Id))
                || !IsLegacyPeriodicChargeRow(row)) continue;
            claimedIds?.Add(row.Id);
            try
            {
                if (row.Sources.Count != 1 || row.Sources[0].Kind != "stat") throw new FormatException("a timed rule is turned on by one stat");
                uint stat = Program.Stats.Key(row.Sources[0].Key) ?? throw new FormatException($"unknown stat \"{row.Sources[0].Key}\"");
                if (row.Do.Count != 1 || row.Do[0].Action != "charge" || row.Do[0].Target != "self")
                    throw new FormatException("a timed rule gives or takes the actor's charges only so far");
                // A number of the rule: fixed, or the stat's own value times a scale.
                static Func<int, double> Number(JsonNode? node, string what)
                {
                    if (node is JsonValue plain) { double n = plain.GetValue<double>(); return _ => n; }
                    if (node is not JsonObject written) throw new FormatException($"a timed rule needs {what}");
                    if (written["fixed"] is { } given) { double n = given.GetValue<double>(); return _ => n; }
                    if (written["from"]?.GetValue<string>() != "roll") throw new FormatException($"{what} is fixed or the stat's own value (\"from\":\"roll\")");
                    double scale = written["scale"]?.GetValue<double>() ?? 1;
                    return value => value * scale;
                }
                var seconds = Number(Object(row.When[0].Args)["seconds"], "\"seconds\"");
                var with = Object(row.Do[0].Args);
                string word = with["type"]?.GetValue<string>() ?? throw new FormatException("the action \"charge\" needs \"type\"");
                // A counted charge (one with a "maximum" stat, such as Void Charges) is CountedCharges' to read.
                if (with.ContainsKey("maximum")) continue;
                ChargeType? type = word == "random" ? null
                    : Enum.TryParse(word, ignoreCase: true, out ChargeType known) ? known : throw new FormatException($"unknown charge type \"{word}\"");
                var count = with["does"]?.GetValue<string>() switch
                {
                    null or "gain" => Number(JsonNode.Parse(row.Do[0].Value), "a count"),
                    "lose_one" => _ => -1,
                    var other => throw new FormatException($"a timed rule cannot \"{other}\" yet"),
                };
                // Every condition of a timed rule must hold (all its rows are one group).
                var conditions = new List<ChargeGains.PeriodicCondition>();
                if (row.If.Select(r => r.Group).Distinct().Count() > 1) throw new FormatException("a timed rule's conditions are one group: all must hold");
                foreach (var (_, name, negate, text) in row.If)
                {
                    var asked = Object(text);
                    conditions.Add((name, asked["is"]?.GetValue<string>() ?? asked["event"]?.GetValue<string>(), negate) switch
                    {
                        ("recently", "been_hit", false) => ChargeGains.PeriodicCondition.HitRecently,
                        ("recently", "been_hit", true) => ChargeGains.PeriodicCondition.NotHitRecently,
                        ("self_state", "stationary", false) => ChargeGains.PeriodicCondition.Stationary,
                        ("self_state", "moving", false) => ChargeGains.PeriodicCondition.Moving,
                        ("recently", "detonated_mines", true) => ChargeGains.PeriodicCondition.NoMineDetonatedRecently,
                        ("recently", "lost_charge", true) => ChargeGains.PeriodicCondition.NotLostRecently,
                        _ => throw new FormatException($"the condition \"{name}\" has no code yet for a timed rule"),
                    });
                }
                var condition = conditions.Count > 0 ? conditions[0] : ChargeGains.PeriodicCondition.Always;
                result.Add(new(stat, type, condition, value => (seconds(value), (int)Math.Round(count(value)))) { Also = [.. conditions.Skip(1)] });
            }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                refused?.Invoke(row.Id, e.Message);
            }
        }
        return result;
    }

    /// <summary>One thing an area gives because of a stat of its own (a map modifier): a bundle for its monsters
    /// (<c>enemies_area</c>), its players (<c>players_area</c>), or the area itself (<c>area</c>). The bundle's roll
    /// and effect are a fixed number plus so much for each point of the area's stat.</summary>
    public sealed record AreaGrant(string Rule, uint Stat, Game.StatBundle Bundle, string Target,
        double Roll, double RollPerPoint, double Effect, double EffectPerPoint)
    {
        public bool Players => Target == "players_area";
    }

    /// <summary>
    /// The rules whose source is the area (kind "area", key: a stat the area has, a map modifier's): active, with one
    /// "grant" to enemies_area (the area's monsters) or players_area (its players).
    /// </summary>
    public static List<AreaGrant> AreaGrants(IReadOnlyList<GameDataStore.FxRuleRow> rows, Action<string, string>? refused = null) =>
        AreaGrants(rows, null, refused);

    public static List<AreaGrant> AreaGrants(IReadOnlyList<GameDataStore.FxRuleRow> rows, IReadOnlySet<string>? skipIds,
        Action<string, string>? refused = null)
    {
        var result = new List<AreaGrant>();
        foreach (var row in rows)
        {
            if (row.Status == "not built" || (skipIds is not null && skipIds.Contains(row.Id)) || !IsAreaGrantRow(row)) continue;
            try
            {
                if (row.Sources.Any(s => s.Kind != "area")) throw new FormatException("an area's rule has only \"area\" sources");
                if (row.When.Count != 1 || row.When[0].Trigger != "active") throw new FormatException("an area's rule is \"active\": it holds while the area has the stat");
                if (row.If.Count > 0) throw new FormatException("an area's rule has no conditions yet");
                if (row.Do.Count != 1 || !IsGrantAction(row.Do[0].Action)) throw new FormatException("an area's rule does one \"grant\" so far");
                var (doAction, text, target, _, _, _) = row.Do[0];
                if (target is not ("enemies_area" or "players_area" or "area"))
                    throw new FormatException($"an area gives to \"enemies_area\", \"players_area\", or \"area\", not to \"{target}\"");
                var with = Object(text);
                var bundleNode = ExtractBundleNode(doAction, with);
                var bundle = Game.BundleOf(JsonDocument.Parse(bundleNode.ToJsonString()).RootElement);
                if (bundle.OfLine) throw new FormatException("an area has no line: name the template");
                // A number: fixed, or the area's own value for the stat ({"from":"roll"}) times a scale.
                (double Fixed, double PerPoint) Number(string name, double byDefault)
                {
                    if (with[name] is not { } node) return (byDefault, 0);
                    if (node is not JsonObject written) return (node.GetValue<double>(), 0);
                    if (written["fixed"] is { } value) return (value.GetValue<double>(), 0);
                    if (written["from"]?.GetValue<string>() is "roll" or "stat") return (0, written["scale"]?.GetValue<double>() ?? 1);
                    throw new FormatException($"the \"{name}\" of an area's grant is a number or {{\"from\":\"roll\"}}");
                }
                var (roll, rollPer) = Number("roll", 100);
                var (effect, effectPer) = Number("effect", 100);
                foreach (var (_, key) in row.Sources)
                    result.Add(new(row.Id, Program.Stats.Key(key) ?? throw new FormatException($"unknown stat \"{key}\""), bundle,
                        target, roll, rollPer, effect, effectPer));
            }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                refused?.Invoke(row.Id, e.Message);
            }
        }
        return result;
    }

    /// <summary>A numeric value on a monster rule: fixed, the monster's source stat roll, or another stat of the monster,
    /// scaled and clamped.</summary>
    public readonly record struct MonsterNumber(double Fixed, bool OwnRoll, uint StatKey, double Scale, double Fallback, double? Min, double? Max)
    {
        public double Eval(int own, Func<uint, int> get)
        {
            double v = OwnRoll ? (own == 0 ? Fallback : own * Scale)
                : StatKey != 0 ? (get(StatKey) is var s and not 0 ? s * Scale : Fallback)
                : Fixed;
            if (Min is double lo) v = Math.Max(lo, v);
            if (Max is double hi) v = Math.Min(hi, v);
            return v;
        }
        public static readonly MonsterNumber Always = new(100, false, 0, 1, 0, null, null);
        public static readonly MonsterNumber Zero = new(0, false, 0, 1, 0, null, null);
        public static readonly MonsterNumber One = new(1, false, 0, 1, 0, null, null);
    }

    public sealed record MonsterCheck(string Fact, bool Negate, int Group = 0,
        string? CountCounter = null, uint CountStatKey = 0, MonsterNumber? CountMin = null, MonsterNumber? CountMax = null);

    public sealed record MonsterAction(
        string Action,
        string Target,
        MonsterNumber Value,
        MonsterNumber Seconds,
        MonsterNumber Radius,
        MonsterNumber Roll,
        MonsterNumber Effect,
        string Word1,
        string Word2,
        bool ExcludeSelf,
        bool PercentOfMax,
        Game.StatBundle? Bundle);

    /// <summary>One compiled rule whose giver is a monster (source kind <c>monster</c> or <c>stat</c> with
    /// <c>who = "monster"</c>).</summary>
    public sealed record MonsterRule(
        string Rule,
        uint Stat,
        string? VarietyPrefix,
        bool Always,
        string Trigger,
        MonsterCheck[] Checks,
        MonsterNumber Chance,
        MonsterNumber Cooldown,
        MonsterAction[] Do)
    {
        /// <summary>Optional <c>fx_reads_as</c> monster-stat translations for projected <c>stat</c> rules whose source stat was remapped on the monster.</summary>
        public (uint Stat, double Scale)[]? ReadsAs { get; init; }
    }

    /// <summary>Compiles all enabled monster rules (sources with kind <c>monster</c>, or <c>stat</c> rules whose trigger
    /// specifies <c>who: "monster"</c>). Supports triggers <c>active</c>, <c>hit</c>, <c>when_hit</c>, and
    /// <c>death</c>.</summary>
    public static List<MonsterRule> MonsterRules(IReadOnlyList<GameDataStore.FxRuleRow> rows, Action<string, string>? refused = null) =>
        MonsterRules(rows, null, refused);

    public static List<MonsterRule> MonsterRules(IReadOnlyList<GameDataStore.FxRuleRow> rows, IReadOnlySet<string>? skipIds,
        Action<string, string>? refused = null)
    {
        var result = new List<MonsterRule>();
        foreach (var row in rows)
        {
            if (row.Status == "not built" || (skipIds is not null && skipIds.Contains(row.Id)) || !IsMonsterRuleRow(row)) continue;
            CompileMonsterRule(row, row.Id, projected: false, bundle: null, bundleStats: null, bundleUnique: null, bundleUniqueKey: null, bundleMods: null, readsAs: null, result, refused);
        }
        return result;
    }

    /// <summary>Compiles projected <c>fx_rules</c> resolved from a stat/unique/mod bundle into monster rules.
    /// Non-projectable player-only triggers, conditions, or actions are skipped (reported to <paramref name="refused"/>
    /// if provided), and nested grant bundles have <see cref="Game.StatBundle.IncludeRules"/> cleared to prevent recursion.</summary>
    public static List<MonsterRule> CompileProjectedMonsterRules(IReadOnlyList<GameDataStore.FxRuleRow> rows,
        string bundleKeyPrefix, Action<string, string>? refused = null) =>
        CompileProjectedMonsterRules(rows, bundleKeyPrefix, bundle: null, readsAs: null, refused);

    internal static List<MonsterRule> CompileProjectedMonsterRules(IReadOnlyList<GameDataStore.FxRuleRow> rows,
        string bundleKeyPrefix, Game.StatBundle? bundle, IReadOnlyDictionary<uint, (uint Stat, double Scale)[]>? readsAs,
        Action<string, string>? refused = null)
    {
        HashSet<uint>? bundleStats = null;
        if (bundle is { Stats.Length: > 0 })
        {
            bundleStats = new HashSet<uint>();
            foreach (var (statId, _, _, _, _, _) in bundle.Stats)
                bundleStats.Add(statId);
        }
        string? bundleUnique = bundle?.SourceUnique is { Length: > 0 } u ? u : null;
        string? bundleUniqueKey = bundleUnique is not null ? UniqueCatalog.NameKey(bundleUnique) : null;
        HashSet<string>? bundleMods = bundle is { SourceMods.Length: > 0 }
            ? new HashSet<string>(bundle.SourceMods, StringComparer.OrdinalIgnoreCase)
            : null;
        var result = new List<MonsterRule>();
        foreach (var row in rows)
        {
            if (row.Status == "not built" || IsMonsterRuleRow(row)) continue;
            CompileMonsterRule(row, $"{bundleKeyPrefix}:{row.Id}", projected: true, bundle, bundleStats, bundleUnique, bundleUniqueKey, bundleMods, readsAs, result, refused);
        }
        return result;
    }

    static void CompileMonsterRule(GameDataStore.FxRuleRow row, string ruleId, bool projected,
        Game.StatBundle? bundle, HashSet<uint>? bundleStats, string? bundleUnique, string? bundleUniqueKey,
        HashSet<string>? bundleMods, IReadOnlyDictionary<uint, (uint Stat, double Scale)[]>? readsAs,
        List<MonsterRule> result, Action<string, string>? refused)
    {
        static MonsterNumber ParseNum(JsonNode? node, MonsterNumber byDefault)
        {
            if (node is null) return byDefault;
            if (node is JsonValue plain) return new(plain.GetValue<double>(), false, 0, 1, 0, null, null);
            if (node is not JsonObject obj || obj.Count == 0) return byDefault;
            string? from = obj["from"]?.GetValue<string>();
            double scale = obj["scale"]?.GetValue<double>() ?? 1;
            double fallback = obj["fallback"]?.GetValue<double>() ?? 0;
            double? min = obj["min"]?.GetValue<double>();
            double? max = obj["max"]?.GetValue<double>();
            if (obj["fixed"] is { } f) return new(f.GetValue<double>(), false, 0, 1, 0, min, max);
            if (from is "roll" or "stat" && obj["stat"] is null) return new(0, true, 0, scale, fallback, min, max);
            if (obj["stat"]?.GetValue<string>() is { } statName)
            {
                uint key = Program.Stats.Key(statName) ?? throw new FormatException($"unknown stat \"{statName}\"");
                return new(0, false, key, scale, fallback, min, max);
            }
            throw new FormatException("unsupported number in monster rule");
        }
        try
        {
            if (row.When.Count != 1) throw new FormatException("a monster rule needs exactly one trigger");
            string trigger = row.When[0].Trigger;
            if (trigger is not ("active" or "hit" or "when_hit" or "death"))
                throw new FormatException($"monster trigger \"{trigger}\" is not supported yet");
            if (projected)
            {
                var whenArgs = Object(row.When[0].Args);
                if (whenArgs["who"]?.GetValue<string>() is { Length: > 0 } who && who is not ("any" or "monster"))
                    throw new FormatException($"projected monster rule does not support trigger who \"{who}\"");
                if (whenArgs["whose"]?.GetValue<string>() is { Length: > 0 } whose && whose != "self")
                    throw new FormatException($"projected monster rule does not support trigger whose \"{whose}\"");
            }
            var checks = new List<MonsterCheck>();
            var chance = MonsterNumber.Always;
            var cooldown = MonsterNumber.Zero;
            foreach (var (grp, cond, neg, text) in row.If)
            {
                var with = Object(text);
                switch (cond)
                {
                    case "chance": chance = ParseNum(with["percent"], MonsterNumber.Always); break;
                    case "cooldown": cooldown = ParseNum(with["seconds"], MonsterNumber.Zero); break;
                    case "critical": checks.Add(new("critical", neg, grp)); break;
                    case "skill_type": checks.Add(new(with["is"]?.GetValue<string>() ?? throw new FormatException("\"skill_type\" needs \"is\""), neg, grp)); break;
                    case "enemy_rarity": checks.Add(new(with["is"]?.GetValue<string>() ?? throw new FormatException("\"enemy_rarity\" needs \"is\""), neg, grp)); break;
                    case "self_state":
                    {
                        string st = (with["is"]?.GetValue<string>() ?? throw new FormatException("\"self_state\" needs \"is\""))
                            .Trim().ToLowerInvariant().Replace(' ', '_');
                        if (!Game.IsValidMonsterSelfState(st))
                            throw new FormatException($"unmodeled monster \"self_state\" \"{st}\"");
                        checks.Add(new("self_" + st, neg, grp));
                        break;
                    }
                    case "count":
                    {
                        var copy = (JsonObject)with.DeepClone();
                        string counterName = copy.Remove("counter", out var cNode)
                            ? "counter:" + (cNode?.GetValue<string>() ?? throw new FormatException("\"count\" needs \"counter\""))
                            : copy.Remove("of", out var ofNode)
                                ? (ofNode?.GetValue<string>() ?? throw new FormatException("\"count\" needs \"of\""))
                                : throw new FormatException("\"count\" needs \"of\"");
                        string? fromKind = copy.Remove("from", out var fk) ? fk?.GetValue<string>() : null;
                        if (fromKind == "counter" && !counterName.StartsWith("counter:", StringComparison.Ordinal)
                            && !counterName.StartsWith("enemy_counter:", StringComparison.Ordinal))
                            counterName = "counter:" + counterName;
                        if (counterName.StartsWith("enemy_counter:", StringComparison.Ordinal))
                            counterName = "counter:" + counterName["enemy_counter:".Length..];
                        string? countCounter = null;
                        uint countStatKey = 0;
                        if (counterName.StartsWith("counter:", StringComparison.Ordinal))
                            countCounter = counterName[8..];
                        else
                        {
                            string statKeyName = counterName.StartsWith("stat:", StringComparison.Ordinal) ? counterName[5..] : counterName;
                            if (Program.Stats.Key(statKeyName) is not uint statKey)
                                throw new FormatException($"monster \"count\" does not know \"{counterName}\"");
                            countStatKey = statKey;
                        }
                        if (copy.ContainsKey("eq") && (copy.ContainsKey("min") || copy.ContainsKey("max") || copy.ContainsKey("at_least") || copy.ContainsKey("at_most")))
                            throw new FormatException("\"count\" cannot combine \"eq\" with min/max bounds");
                        if (copy.ContainsKey("min") && copy.ContainsKey("at_least"))
                            throw new FormatException("\"count\" cannot specify both \"min\" and \"at_least\"");
                        if (copy.ContainsKey("max") && copy.ContainsKey("at_most"))
                            throw new FormatException("\"count\" cannot specify both \"max\" and \"at_most\"");
                        JsonNode? lowNode = null, highNode = null;
                        foreach (var (k, part) in copy)
                        {
                            if (k is "min" or "at_least") lowNode = part;
                            else if (k is "max" or "at_most") highNode = part;
                            else if (k == "eq") { lowNode = part; highNode = part; }
                            else throw new FormatException($"\"count\" takes no \"{k}\"");
                        }
                        if (lowNode is null && highNode is null)
                            throw new FormatException("\"count\" needs \"min\", \"max\", \"eq\", \"at_least\", or \"at_most\"");
                        MonsterNumber? lowBound = lowNode is not null ? ParseNum(lowNode, MonsterNumber.Zero) : null;
                        MonsterNumber? highBound = highNode is not null ? ParseNum(highNode, MonsterNumber.Zero) : null;
                        checks.Add(new("count", neg, grp, CountCounter: countCounter, CountStatKey: countStatKey,
                            CountMin: lowBound, CountMax: highBound));
                        break;
                    }
                    default: throw new FormatException($"monster rule condition \"{cond}\" is not supported yet");
                }
            }
            checks.Sort((a, b) => a.Group.CompareTo(b.Group));
            var actions = new List<MonsterAction>();
            foreach (var (action, text, target, targetArgs, value, timers) in row.Do)
            {
                var with = Object(text);
                var targs = Object(targetArgs);
                JsonNode? durNode = null;
                foreach (var timer in JsonNode.Parse(timers)?.AsArray() ?? [])
                    if (timer?["timer"]?.GetValue<string>() == "duration") { durNode = timer["seconds"]; break; }
                var seconds = ParseNum(durNode, MonsterNumber.Zero);
                var radius = ParseNum(targs["radius"] ?? with["radius"], MonsterNumber.Zero);
                bool excludeSelf = targs["exclude_self"]?.GetValue<bool>() == true;
                switch (action)
                {
                    case "charge":
                        if (target is not ("self" or "allies_near"))
                            throw new FormatException($"monster action \"charge\" targets self or allies_near, not \"{target}\"");
                        actions.Add(new("charge", target, ParseNum(JsonNode.Parse(value), MonsterNumber.One), seconds, radius,
                            MonsterNumber.Always, MonsterNumber.Always,
                            with["type"]?.GetValue<string>() ?? throw new FormatException("charge needs \"type\""),
                            with["does"]?.GetValue<string>() ?? "gain", excludeSelf, false, null));
                        break;
                    case "recover":
                        if (target is not ("self" or "allies_near"))
                            throw new FormatException($"monster action \"recover\" targets self or allies_near, not \"{target}\"");
                        actions.Add(new("recover", target, ParseNum(JsonNode.Parse(value), MonsterNumber.Zero), seconds, radius,
                            MonsterNumber.Always, MonsterNumber.Always,
                            (with["pool"]?.GetValue<string>() ?? "life").Replace(' ', '_'),
                            with["does"]?.GetValue<string>() ?? "gain", excludeSelf,
                            with["of"]?.GetValue<string>() == "maximum", null));
                        break;
                    case "grant" or "grant_unique_bundle" or "grant_mod_bundle":
                        if (target is not ("self" or "allies_near" or "enemy" or "enemies_near" or "enemies_area" or "players_area" or "area"))
                            throw new FormatException($"monster action \"{action}\" cannot target \"{target}\"");
                        var bundleNode = ExtractBundleNode(action, with);
                        var nestedBundle = Game.BundleOf(JsonDocument.Parse(bundleNode.ToJsonString()).RootElement);
                        if (projected && nestedBundle.IncludeRules) nestedBundle = nestedBundle with { IncludeRules = false };
                        actions.Add(new("grant", target, MonsterNumber.Zero, seconds,
                            radius.Fixed == 0 && !radius.OwnRoll && radius.StatKey == 0 && nestedBundle.Radius > 0
                                ? new(nestedBundle.Radius, false, 0, 1, 0, null, null) : radius,
                            ParseNum(with["roll"], MonsterNumber.Always),
                            ParseNum(with["effect"], MonsterNumber.Always),
                            nestedBundle.Name, "", excludeSelf, false, nestedBundle));
                        break;
                    case "ground":
                        if (target is not ("self" or "enemy" or "ground"))
                            throw new FormatException($"monster action \"ground\" targets self, enemy or ground, not \"{target}\"");
                        string groundKind = (with["kind"] ?? with["ground"])?.GetValue<string>()
                            ?? throw new FormatException("ground needs \"kind\"");
                        if (groundKind is not ("shocked_ground" or "chilled_ground" or "burning_ground" or "consecrated_ground"))
                            throw new FormatException($"monster ground kind \"{groundKind}\" is not supported yet");
                        actions.Add(new("ground", target, ParseNum(targs["count"], MonsterNumber.One), seconds,
                            ParseNum(with["radius"], new(12, false, 0, 1, 0, null, null)),
                            MonsterNumber.Always, MonsterNumber.Always,
                            groundKind,
                            targs["at"]?.GetValue<string>() ?? (target == "enemy" ? "enemy" : "self"), excludeSelf, false, null));
                        break;
                    case "ailment":
                        if (target is not ("enemy" or "enemies_near"))
                            throw new FormatException($"monster action \"ailment\" targets enemy or enemies_near, not \"{target}\"");
                        actions.Add(new("ailment", target, ParseNum(JsonNode.Parse(value), MonsterNumber.Zero),
                            seconds.Fixed == 0 && !seconds.OwnRoll && seconds.StatKey == 0 ? new(4, false, 0, 1, 0, null, null) : seconds,
                            radius, MonsterNumber.Always, MonsterNumber.Always,
                            with["ailment"]?.GetValue<string>() ?? throw new FormatException("ailment needs \"ailment\""),
                            "", excludeSelf, false, null));
                        break;
                    default:
                        throw new FormatException($"monster action \"{action}\" is not supported yet");
                }
            }
            if (actions.Count == 0) throw new FormatException("monster rule \"do\" is empty");
            MonsterCheck[] builtChecks = [.. checks];
            MonsterAction[] builtActions = [.. actions];
            if (!projected)
            {
                foreach (var (kind, key) in row.Sources)
                {
                    if (kind == "monster" && key == "always")
                        result.Add(new(ruleId, 0, null, true, trigger, builtChecks, chance, cooldown, builtActions));
                    else if (kind == "monster" && key.StartsWith("variety:", StringComparison.OrdinalIgnoreCase))
                        result.Add(new(ruleId, 0, key["variety:".Length..], false, trigger, builtChecks, chance, cooldown, builtActions));
                    else if (kind is "monster" or "stat")
                    {
                        uint statKey = Program.Stats.Key(key) ?? throw new FormatException($"unknown monster stat \"{key}\"");
                        result.Add(new(ruleId, statKey, null, false, trigger, builtChecks, chance, cooldown, builtActions));
                    }
                    else if (kind is "unique" or "mod")
                        continue;
                    else
                        throw new FormatException($"monster rule cannot use source kind \"{kind}\"");
                }
                return;
            }

            // Projected bundle rules: emit at most ONE MonsterRule per row from the matching source(s).
            if (bundle is not null)
            {
                foreach (var (kind, key) in row.Sources)
                {
                    if (kind == "unique" && bundleUnique is not null
                        && (key.Equals(bundleUnique, StringComparison.OrdinalIgnoreCase)
                            || UniqueCatalog.NameKey(key).Equals(bundleUniqueKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(new(ruleId, 0, null, true, trigger, builtChecks, chance, cooldown, builtActions));
                        return;
                    }
                    if (kind == "mod" && bundleMods is not null && bundleMods.Contains(key))
                    {
                        result.Add(new(ruleId, 0, null, true, trigger, builtChecks, chance, cooldown, builtActions));
                        return;
                    }
                }
                if (bundleStats is not null)
                {
                    foreach (var (kind, key) in row.Sources)
                    {
                        if (kind != "stat") continue;
                        if (Program.Stats.Key(key) is not uint statKey || !bundleStats.Contains(statKey)) continue;
                        (uint Stat, double Scale)[]? mapped = readsAs is not null && readsAs.TryGetValue(statKey, out var r) && r.Length > 0 ? r : null;
                        result.Add(new(ruleId, statKey, null, false, trigger, builtChecks, chance, cooldown, builtActions) { ReadsAs = mapped });
                        return;
                    }
                }
                return;
            }

            // Direct / validation projection without a specific bundle: emit at most one rule per row.
            foreach (var (kind, _) in row.Sources)
                if (kind is "unique" or "mod")
                {
                    result.Add(new(ruleId, 0, null, true, trigger, builtChecks, chance, cooldown, builtActions));
                    return;
                }
            foreach (var (kind, key) in row.Sources)
                if (kind == "stat")
                {
                    uint statKey = Program.Stats.Key(key) ?? throw new FormatException($"unknown monster stat \"{key}\"");
                    (uint Stat, double Scale)[]? mapped = readsAs is not null && readsAs.TryGetValue(statKey, out var r) && r.Length > 0 ? r : null;
                    result.Add(new(ruleId, statKey, null, false, trigger, builtChecks, chance, cooldown, builtActions) { ReadsAs = mapped });
                    return;
                }
            throw new FormatException("projected monster rule has no stat, unique, or mod source");
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            refused?.Invoke(row.Id, e.Message);
        }
    }

    static HashSet<string>? _localStats;

    /// <summary>Populates the set of local stat IDs from <c>Stats</c> inside <c>LoadData</c>.</summary>
    internal static void LoadLocalStats()
    {
        if (!ClientTables.Has("Stats")) return;
        Volatile.Write(ref _localStats,
            [.. ClientTables.Table("Stats").Where(r => r.Bool("IsLocal")).Select(r => r.Text("Id") ?? "")]);
    }

    static bool LocalStat(string stat)
    {
        var local = Volatile.Read(ref _localStats);
        if (local is null && ClientTables.Has("Stats"))
        {
            local = [.. ClientTables.Table("Stats").Where(r => r.Bool("IsLocal")).Select(r => r.Text("Id") ?? "")];
            Volatile.Write(ref _localStats, local);
        }
        return local is not null && local.Contains(stat);
    }

    // The rule without its source, in the engine's own form (EffectRules.Parse reads it).
    static JsonObject Engine(GameDataStore.FxRuleRow row, EffectRules.Vocabulary vocabulary)
    {
        JsonNode? Value(JsonNode? node) => ReadValue(node, vocabulary);
        if (row.When.Count != 1) throw new FormatException(row.When.Count == 0 ? "no trigger" : "several triggers have no code yet");
        var (trigger, whenArgs) = row.When[0];
        bool isRegisteredTrigger = false;
        if (!Triggers.TryGetValue(trigger, out string? when))
        {
            if (vocabulary.Triggers.ContainsKey(trigger))
            {
                when = "custom";
                isRegisteredTrigger = true;
            }
            else throw new FormatException($"the trigger \"{trigger}\" has no code yet");
        }
        var rule = new JsonObject { ["when"] = when };
        if (isRegisteredTrigger) rule["event_name"] = trigger;
        var args = Object(whenArgs);
        foreach (var (name, value) in args)
            if (name is "who" or "depth") rule[name] = value?.DeepClone();
            else if (trigger == "custom" && name is "name" or "event") rule["event_name"] = value?.DeepClone();
            else if (trigger == "death" && name == "whose") rule["whose"] = (value?.GetValue<string>() ?? "").Replace(' ', '_');
            else if (trigger == "interval" && name == "seconds")
                rule["interval"] = Value(value) ?? throw new FormatException("the trigger \"interval\" needs \"seconds\"");
            else throw new FormatException($"the trigger \"{trigger}\" takes no \"{name}\"");
        if (trigger == "interval" && !rule.ContainsKey("interval"))
            throw new FormatException("the trigger \"interval\" needs \"seconds\"");

        // Conditions: the event's facts (all of one group, or one each of several groups), and the ones worked out
        // once for the actor (a chance, a cooldown, a needed stat, the one skill the rule is for).
        var facts = new SortedDictionary<int, List<JsonNode>>();
        var needs = new JsonArray();
        foreach (var (group, condition, negate, text) in row.If)
        {
            var with = Object(text);
            string? Word(string name) => with.TryGetPropertyValue(name, out var node) ? node?.GetValue<string>() : null;
            string Fact(string fact) => negate ? "!" + fact : fact;
            void Whole(string what) { if (negate) throw new FormatException($"\"{what}\" cannot be negated"); }
            switch (condition)
            {
                case "chance":
                    Whole(condition);
                    if (with.ContainsKey("roll")) rule["roll"] = Word("roll")
                        ?? throw new FormatException("a chance roll mode must have a name");
                    // {"from":"sum","of":[{"stat":...,"when":"attack"}, ...],"skill":true}: several stats, one roll.
                    if (with["percent"] is JsonObject { } percent && percent["from"]?.GetValue<string>() == "sum")
                    {
                        var terms = new JsonArray();
                        foreach (var term in percent["of"]?.AsArray() ?? throw new FormatException("a summed chance needs \"of\""))
                        {
                            var one = new JsonObject { ["stat"] = term?["stat"]?.DeepClone() ?? throw new FormatException("a summed chance's term needs \"stat\"") };
                            if (term["when"] is { } only) one["if"] = only.DeepClone();
                            terms.Add(one);
                        }
                        var summed = new JsonObject { ["sum"] = terms };
                        if (percent["skill"] is { } adds) summed["skill"] = adds.DeepClone();
                        rule["chance"] = summed;
                    }
                    else rule["chance"] = Value(with["percent"]);
                    break;
                case "cooldown":
                    Whole(condition);
                    rule["cooldown"] = Value(with["seconds"]);
                    if (with.ContainsKey("uses")) rule["uses"] = Value(with["uses"]);
                    break;
                case "source_is":
                {
                    if (with.Count == 0)
                        throw new FormatException("\"source_is\" needs at least one property (kind, name, slot, item_class)");
                    bool singleSkillNameOnly = !negate
                        && with.Count == 1
                        && with.ContainsKey("name")
                        && row.If.Select(c => c.Group).Distinct().Count() <= 1
                        && row.Sources.Count > 0
                        && row.Sources.All(s => s.Kind == "skill");
                    if (singleSkillNameOnly)
                    {
                        Whole(condition);
                        rule["only"] = Word("name") ?? throw new FormatException("\"source_is\" needs \"name\"");
                        break;
                    }
                    var parts = new List<string>(with.Count);
                    foreach (var (prop, node) in with)
                    {
                        string canon = prop == "item_class" ? "class" : prop;
                        if (canon is not ("kind" or "name" or "slot" or "class"))
                            throw new FormatException($"\"source_is\" takes no \"{prop}\"");
                        string val = (node?.GetValue<string>() ?? throw new FormatException($"\"source_is\" property \"{prop}\" needs a value")).Trim();
                        if (val.Length == 0 || val.Contains(';') || val.Contains('='))
                            throw new FormatException($"\"source_is\" property \"{prop}\" has an invalid value \"{val}\"");
                        parts.Add($"{canon}={val}");
                    }
                    string spec = string.Join(';', parts);
                    if (!Game.IsValidSourceSpec(spec))
                        throw new FormatException($"\"source_is\" specification \"{spec}\" is invalid");
                    Add(facts, group, Fact($"source_is:{spec}"));
                    break;
                }
                // The carrier must stand: a flask's event rule ("During Effect, ... when you Block") only while it runs.
                case "carrier_active": Whole(condition); rule["standing"] = true; break;
                case "stat_at_least":
                {
                    string statName = Word("stat") ?? throw new FormatException("\"stat_at_least\" needs \"stat\"");
                    bool multiGroup = row.If.Select(c => c.Group).Distinct().Count() > 1;
                    if (negate || multiGroup)
                    {
                        var check = new JsonObject { ["fact"] = $"stat:{statName}" };
                        if (negate) check["not"] = true;
                        if (with.ContainsKey("min")) check["at_least"] = Value(with["min"]);
                        if (with.ContainsKey("max")) check["at_most"] = Value(with["max"]);
                        Add(facts, group, check);
                        break;
                    }
                    Whole(condition);
                    var need = new JsonObject { ["stat"] = statName };
                    if (with.ContainsKey("min")) need["min"] = Value(with["min"]);
                    if (with.ContainsKey("max")) need["max"] = Value(with["max"]);
                    needs.Add(need);
                    break;
                }
                case "critical" or "has_mark" or "suppressed" or "low_life" or "full_life" or "was_not_chilled_before" or "all_equipped_elder":
                    Add(facts, group, Fact(condition));
                    break;
                case "uses":
                    Whole(condition);
                    rule["uses"] = Value(with["count"] ?? with["uses"] ?? throw new FormatException("\"uses\" needs \"count\""));
                    break;
                case "area_is":
                    Add(facts, group, Fact("area_is:" + (Word("kind") ?? Word("is") ?? throw new FormatException("\"area_is\" needs \"kind\"")).Replace(' ', '_')));
                    break;
                case "during_flask":
                {
                    string rawWhich = (Word("which") ?? Word("is") ?? Word("base") ?? Word("flask") ?? "any").Trim();
                    string normWhich = rawWhich.Equals("this one", StringComparison.OrdinalIgnoreCase)
                        || rawWhich.Equals("this_one", StringComparison.OrdinalIgnoreCase) ? "this_one"
                        : rawWhich.ToLowerInvariant() is "any" or "utility" or "life" or "mana" or "hybrid" ? rawWhich.ToLowerInvariant()
                        : rawWhich;
                    Add(facts, group, Fact("during_flask:" + normWhich));
                    break;
                }
                case "has_buff":
                    Add(facts, group, Fact("has_buff:" + (Word("buff") ?? Word("is") ?? throw new FormatException("\"has_buff\" needs \"buff\""))));
                    break;
                case "worn_slot":
                {
                    if (with.Count == 0)
                        throw new FormatException("\"worn_slot\" needs a \"slot\", \"class\"/\"item_class\", or weapon/armour \"type\"");
                    string spec;
                    if (with.Count == 1 && (with.ContainsKey("slot") || with.ContainsKey("is")))
                    {
                        spec = (Word("slot") ?? Word("is") ?? throw new FormatException("\"worn_slot\" needs \"slot\"")).Trim().ToLowerInvariant().Replace(' ', '_');
                    }
                    else
                    {
                        var parts = new List<string>(with.Count);
                        foreach (var (prop, node) in with)
                        {
                            string canon = prop switch
                            {
                                "slot" or "is" => "slot",
                                "class" or "item_class" => "class",
                                "type" or "weapon_type" or "armour_type" or "armor_type" => "type",
                                _ => throw new FormatException($"\"worn_slot\" takes no \"{prop}\""),
                            };
                            string val = (node?.GetValue<string>() ?? throw new FormatException($"\"worn_slot\" property \"{prop}\" needs a value")).Trim();
                            if (val.Length == 0 || val.Contains(';') || val.Contains('='))
                                throw new FormatException($"\"worn_slot\" property \"{prop}\" has an invalid value \"{val}\"");
                            parts.Add($"{canon}={val}");
                        }
                        spec = string.Join(';', parts);
                    }
                    Add(facts, group, Fact("worn_slot:" + spec));
                    break;
                }
                case "enemy_state_at_death":
                    Add(facts, group, Fact(Word("is") ?? throw new FormatException("\"enemy_state_at_death\" needs \"is\"")));
                    break;
                case "enemy_immune":
                    Add(facts, group, Fact("enemy_immune:" + (Word("to") ?? Word("is") ?? Word("what") ?? throw new FormatException("\"enemy_immune\" needs \"to\"")).Replace(' ', '_')));
                    break;
                case "enemy_avoids":
                    Add(facts, group, Fact("enemy_avoids:" + (Word("to") ?? Word("is") ?? Word("what") ?? throw new FormatException("\"enemy_avoids\" needs \"to\"")).Replace(' ', '_')));
                    break;
                case "item_is":
                {
                    if (with.Count == 0) throw new FormatException("\"item_is\" needs at least one property (rarity, class, corrupted, mirrored, influenced)");
                    var parts = new List<string>(with.Count);
                    foreach (var (prop, node) in with)
                    {
                        if (prop is not ("rarity" or "class" or "corrupted" or "mirrored" or "influenced"))
                            throw new FormatException($"\"item_is\" takes no \"{prop}\"");
                        string val = node is JsonValue jv && jv.TryGetValue<bool>(out bool b) ? (b ? "true" : "false")
                            : node?.GetValue<string>() ?? throw new FormatException($"\"item_is\" property \"{prop}\" needs a value");
                        parts.Add($"{prop}={val}");
                    }
                    Add(facts, group, Fact($"item_is:{string.Join(';', parts)}"));
                    break;
                }
                case "recently":
                {
                    string ev = Word("event") ?? Word("is") ?? throw new FormatException("\"recently\" needs \"event\"");
                    double? sec = with["seconds"] is JsonValue sv ? sv.GetValue<double>()
                        : with["seconds"] is JsonObject so && so["fixed"] is JsonValue sf ? sf.GetValue<double>()
                        : null;
                    Add(facts, group, Fact(sec is double s && s > 0
                        ? $"recently:{ev}@{s.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}"
                        : $"recently:{ev}"));
                    break;
                }
                // A count held against bounds (values): how many poisons on the enemy (the hit's target, or the kill's at
                // its death), or any count ({"of":"stat:strength","at_least":200}, {"of":"equipped_magic","at_least":5}).
                case "enemy_poison_count" or "enemy_poison_count_at_death" or "count":
                {
                    string? explicitCounter = with.Remove("counter", out var explicitCounterNode) ? explicitCounterNode?.GetValue<string>() : null;
                    string? fromKind = with.Remove("from", out var fromNode) ? fromNode?.GetValue<string>() : null;
                    JsonNode? ofNode = null;
                    if (condition == "count" && explicitCounter is null && !with.Remove("of", out ofNode))
                        throw new FormatException("\"count\" needs \"of\" or \"counter\"");
                    string factName;
                    if (ofNode is null && explicitCounter is null)
                        factName = "poisons";
                    else
                    {
                        string raw = explicitCounter ?? ofNode!.GetValue<string>();
                        if (explicitCounter is not null || fromKind == "counter")
                            factName = raw.StartsWith("counter:", StringComparison.Ordinal) || raw.StartsWith("enemy_counter:", StringComparison.Ordinal)
                                ? CounterName(raw, vocabulary)
                                : CounterName("counter:" + raw, vocabulary);
                        else
                            factName = CounterName(raw, vocabulary);
                    }
                    var check = new JsonObject { ["fact"] = factName };
                    if (negate) check["not"] = true;
                    if (with.ContainsKey("eq") && (with.ContainsKey("min") || with.ContainsKey("max") || with.ContainsKey("at_least") || with.ContainsKey("at_most")))
                        throw new FormatException($"\"{condition}\" cannot combine \"eq\" with min/max bounds");
                    if (with.ContainsKey("min") && with.ContainsKey("at_least"))
                        throw new FormatException($"\"{condition}\" cannot specify both \"min\" and \"at_least\"");
                    if (with.ContainsKey("max") && with.ContainsKey("at_most"))
                        throw new FormatException($"\"{condition}\" cannot specify both \"max\" and \"at_most\"");
                    foreach (var (name, part) in with)
                    {
                        if (name is "at_least" or "min") check["at_least"] = Value(part);
                        else if (name is "at_most" or "max") check["at_most"] = Value(part);
                        else if (name == "eq") { check["at_least"] = Value(part); check["at_most"] = Value(part); }
                        else throw new FormatException($"\"{condition}\" takes no \"{name}\"");
                    }
                    if (!check.ContainsKey("at_least") && !check.ContainsKey("at_most"))
                        throw new FormatException($"\"{condition}\" needs \"min\", \"max\", \"eq\", \"at_least\", or \"at_most\"");
                    Add(facts, group, check);
                    break;
                }
                // What the hit inflicted (the "inflict" trigger): {"is":"ignite"}, "knockback" ...
                case "inflicted": Add(facts, group, Fact(Word("is") ?? throw new FormatException("\"inflicted\" needs \"is\""))); break;
                case "enemy_rarity" or "skill_type":
                    Add(facts, group, Fact(Word("is") ?? throw new FormatException($"\"{condition}\" needs \"is\"")));
                    break;
                case "flask_kind":
                    Add(facts, group, Fact((Word("is") ?? Word("kind") ?? throw new FormatException("\"flask_kind\" needs \"is\"")).Trim().ToLowerInvariant()));
                    break;
                case "enemy_state":
                {
                    string st = Word("is") ?? throw new FormatException("\"enemy_state\" needs \"is\"");
                    Add(facts, group, Fact(st == "full_life" ? "enemy_full_life" : st));
                    break;
                }
                case "damage_type":
                    Add(facts, group, Fact("deals_" + (Word("is") ?? throw new FormatException("\"damage_type\" needs \"is\""))));
                    break;
                case "self_state":
                {
                    string st = (Word("is") ?? throw new FormatException("\"self_state\" needs \"is\""))
                        .Trim().ToLowerInvariant().Replace(' ', '_');
                    if (!Game.IsValidSelfState(st))
                        throw new FormatException($"unmodeled \"self_state\" \"{st}\"");
                    Add(facts, group, Fact("self_" + st));
                    break;
                }
                case "weapon":
                    Add(facts, group, Fact(Word("is") switch
                    {
                        "shield" => "shield", "dual wielding" => "dual_wield", "wand" => "wand", "claw or dagger" => "claw_or_dagger",
                        var other => throw new FormatException($"the weapon \"{other}\" has no code yet for a rule"),
                    }));
                    break;
                default:
                    if (vocabulary.Conditions.ContainsKey(condition))
                        Add(facts, group, Fact(condition));
                    else
                        throw new FormatException($"the condition \"{condition}\" has no code yet");
                    break;
            }
        }
        if (trigger == "critical")
        {
            if (facts.Count == 0) Add(facts, 0, "critical");
            else foreach (var list in facts.Values) list.Add("critical");
        }
        if (needs.Count > 0) rule["need"] = needs;
        // One group: all its conditions hold. Several: any group whose conditions all hold.
        if (facts.Count == 1) rule["checks"] = Nodes(facts.Values.First());
        else if (facts.Count > 1)
        {
            var groups = new JsonArray();
            foreach (var list in facts.Values) groups.Add(Nodes(list));
            rule["groups"] = groups;
        }

        var effects = new JsonArray();
        foreach (var (action, text, target, targetArgs, value, timers) in row.Do)
        {
            var with = Object(text);
            var targs = Object(targetArgs);
            var effect = new JsonObject();
            var timerList = JsonNode.Parse(timers)?.AsArray();
            JsonNode? Duration()
            {
                if (timerList is null) return null;
                foreach (var timer in timerList)
                    if (timer?["timer"]?.GetValue<string>() == "duration") return Value(timer["seconds"]);
                return null;
            }
            JsonNode? WindowOrDuration()
            {
                if (timerList is null) return null;
                foreach (var timer in timerList)
                    if (timer?["timer"]?.GetValue<string>() is "window" or "duration") return Value(timer["seconds"]);
                return null;
            }
            void ApplyEnemyTarget(bool radiusOptional = false)
            {
                if (target is not ("enemy" or "enemies_near" or "enemies_area"))
                    throw new FormatException($"the action \"{action}\" targets enemy, enemies_near or enemies_area, not \"{target}\"");
                effect["to"] = target;
                if (target == "enemies_near")
                {
                    foreach (var (k, _) in targs)
                        if (k is not ("radius" or "of" or "count")) throw new FormatException($"target \"enemies_near\" takes no \"{k}\"");
                    if (Value(targs["radius"]) is { } reach) effect["radius"] = reach;
                    else if (!radiusOptional) throw new FormatException("target \"enemies_near\" needs \"radius\" in its target_args");
                    if (targs["of"] is { } ofNode) effect["of"] = ofNode.DeepClone();
                    if (Value(targs["count"]) is { } cap) effect["count"] = cap;
                }
                else if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
            }
            void ApplyAllyTarget(bool allowMinions, bool radiusOptional = false)
            {
                bool ok = target is "self" or "players_area" or "allies_near" || (allowMinions && target == "minions");
                if (!ok) throw new FormatException($"the action \"{action}\" cannot target \"{target}\"");
                effect["to"] = target;
                if (target == "allies_near")
                {
                    foreach (var (k, _) in targs)
                        if (k is not ("radius" or "players_only" or "exclude_self")) throw new FormatException($"target \"allies_near\" takes no \"{k}\"");
                    if (Value(targs["radius"]) is { } reach) effect["radius"] = reach;
                    else if (!radiusOptional) throw new FormatException("target \"allies_near\" needs \"radius\" in its target_args");
                    var flags = new List<string>();
                    if (targs["players_only"]?.GetValue<bool>() == true) flags.Add("players_only");
                    if (targs["exclude_self"]?.GetValue<bool>() == true) flags.Add("exclude_self");
                    if (flags.Count > 0) effect["flags"] = string.Join(",", flags);
                }
                else if (target == "minions")
                {
                    foreach (var (k, _) in targs)
                        if (k is not ("kinds" or "radius")) throw new FormatException($"target \"minions\" takes no \"{k}\"");
                    if (targs["kinds"] is JsonArray arr)
                        effect["kinds"] = string.Join(",", arr.Select(x => x?.GetValue<string>() ?? ""));
                    else if (targs["kinds"] is JsonValue oneKind)
                        effect["kinds"] = oneKind.GetValue<string>();
                    if (Value(targs["radius"]) is { } reach) effect["radius"] = reach;
                }
                else if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
            }
            void ApplyGroundArgs(string atKey, string ofKey, string radiusKey)
            {
                foreach (var (k, _) in targs)
                    if (k is not ("at" or "of" or "count" or "radius")) throw new FormatException($"target \"ground\" takes no \"{k}\"");
                effect[atKey] = targs["at"]?.DeepClone() ?? "self";
                if (targs["of"] is { } ofNode) effect[ofKey] = ofNode.DeepClone();
                if (Value(targs["count"]) is { } cnt) effect["count"] = cnt;
                if (Value(targs["radius"]) is { } spread) effect[radiusKey] = spread;
            }
            switch (action)
            {
                case "skill":
                    if (with.Count != 1 || with["skill"]?.GetValue<string>() != "granted") throw new FormatException("the action \"skill\" releases the granted skill only so far: {\"skill\":\"granted\"}");
                    effect["kind"] = "skill";
                    if (target == "ground")
                    {
                        effect["at"] = "ground";
                        ApplyGroundArgs("ground_at", "ground_of", "radius");
                    }
                    else
                    {
                        effect["at"] = target switch { "enemy" => "monster", "self" => "self", _ => throw new FormatException($"the action \"skill\" cannot target \"{target}\" yet") };
                        if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                    }
                    break;
                case "ground":
                    effect["kind"] = "ground";
                    effect["ground"] = (with["kind"] ?? with["ground"])?.DeepClone() ?? throw new FormatException("the action \"ground\" needs \"kind\"");
                    if (Value(with["radius"]) is { } patchRadius) effect["radius"] = patchRadius;
                    effect["seconds"] = Duration() ?? throw new FormatException("the action \"ground\" needs a \"duration\" timer");
                    if (target == "ground") ApplyGroundArgs("at", "of", "spread");
                    else if (target is "self" or "enemy")
                    {
                        effect["at"] = target;
                        if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                    }
                    else throw new FormatException($"the action \"ground\" targets ground, self or enemy, not \"{target}\"");
                    break;
                case "buff" when with["buff"]?.GetValue<string>() == "onslaught":
                    ApplyAllyTarget(allowMinions: true);
                    effect["kind"] = "onslaught";
                    effect["seconds"] = Duration() ?? throw new FormatException("Onslaught needs a \"duration\" timer");
                    break;
                case "buff" when with["buff"]?.GetValue<string>() == "phasing":
                    ApplyAllyTarget(allowMinions: false);
                    effect["kind"] = "phasing";
                    effect["seconds"] = Duration() ?? throw new FormatException("Phasing needs a \"duration\" timer");
                    break;
                case "buff" when with["buff"]?.GetValue<string>() == "arcane_surge":
                    ApplyAllyTarget(allowMinions: false);
                    effect["kind"] = "arcane_surge";
                    break;
                case "recover":
                    ApplyAllyTarget(allowMinions: true);
                    effect["kind"] = "recover";
                    effect["pool"] = (with["pool"]?.GetValue<string>() ?? throw new FormatException("the action \"recover\" needs \"pool\"")).Replace(' ', '_');
                    if (with.ContainsKey("does")) effect["does"] = with["does"]!.DeepClone();
                    // The value is flat, or a percent of the pool's maximum with "of": "maximum".
                    if (Value(JsonNode.Parse(value)) is { } recovered) effect[with["of"]?.GetValue<string>() == "maximum" ? "percent" : "amount"] = recovered;
                    break;
                case "damage":
                    ApplyEnemyTarget();
                    effect["kind"] = "damage";
                    effect["type"] = with["type"]?.DeepClone() ?? throw new FormatException("the action \"damage\" needs \"type\"");
                    if (Value(JsonNode.Parse(value)) is { } dealt)
                        effect[with["of"]?.GetValue<string>() == "physical_taken" ? "percent_of_physical_taken" : "minimum"] = dealt;
                    if (with.ContainsKey("maximum") && Value(with["maximum"]) is { } most) effect["maximum"] = most;
                    break;
                case "remove":
                    if (target is "enemy" or "enemies_near" or "enemies_area") ApplyEnemyTarget();
                    else ApplyAllyTarget(allowMinions: true);
                    effect["kind"] = "remove";
                    effect["what"] = (with["what"]?.GetValue<string>() ?? throw new FormatException("the action \"remove\" needs \"what\"")).Replace(' ', '_');
                    if (with.ContainsKey("buff")) effect["buff"] = with["buff"]!.DeepClone();
                    if (Value(JsonNode.Parse(value)) is { } protects) effect["seconds"] = protects;
                    break;
                case "count":
                    if (target is "enemy" or "enemies_near" or "enemies_area")
                    {
                        ApplyEnemyTarget();
                        if (effect.Remove("count", out var enemyCap)) effect["cap"] = enemyCap;
                    }
                    else ApplyAllyTarget(allowMinions: false);
                    effect["kind"] = "count";
                    effect["name"] = with["name"]?.DeepClone() ?? throw new FormatException("the action \"count\" needs \"name\"");
                    if (with.ContainsKey("change")) effect["change"] = with["change"]!.DeepClone();
                    if (Value(with["max"]) is { } maxCount) effect["max"] = maxCount;
                    if (Value(JsonNode.Parse(value)) is { } delta) effect["amount"] = delta;
                    if (Duration() is { } countDur) effect["seconds"] = countDur;
                    break;
                case "summon":
                    effect["kind"] = "summon";
                    effect["which"] = with["which"]?.DeepClone() ?? throw new FormatException("the action \"summon\" needs \"which\"");
                    if (Value(with["count"]) is { } sumCount) effect["count"] = sumCount;
                    else if (Value(JsonNode.Parse(value)) is { } valCount) effect["count"] = valCount;
                    if (Value(with["limit"]) is { } sumLimit) effect["limit"] = sumLimit;
                    if (Duration() is { } sumDur) effect["seconds"] = sumDur;
                    if (target == "ground") ApplyGroundArgs("at", "of", "spread");
                    else if (target is "self" or "enemy")
                    {
                        effect["at"] = target;
                        if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                    }
                    else throw new FormatException($"the action \"summon\" targets ground, self or enemy, not \"{target}\"");
                    break;
                case "drop":
                    effect["kind"] = "drop";
                    effect["what"] = with["what"]?.DeepClone() ?? throw new FormatException("the action \"drop\" needs \"what\"");
                    if (Value(with["count"]) is { } dropCount) effect["count"] = dropCount;
                    else if (Value(JsonNode.Parse(value)) is { } valDrop) effect["count"] = valDrop;
                    if (Value(with["stack"]) is { } stackSize) effect["stack"] = stackSize;
                    if (target == "ground") ApplyGroundArgs("at", "of", "spread");
                    else if (target is "self" or "enemy")
                    {
                        effect["at"] = target;
                        if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                    }
                    else throw new FormatException($"the action \"drop\" targets ground, self or enemy, not \"{target}\"");
                    break;
                case "projectile":
                    if (target is not ("self" or "enemy" or "enemies_near" or "ground"))
                        throw new FormatException($"the action \"projectile\" cannot target \"{target}\"");
                    if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args for \"projectile\"");
                    effect["kind"] = "projectile";
                    if (with.ContainsKey("which")) effect["which"] = with["which"]!.DeepClone();
                    if (with.ContainsKey("pattern")) effect["pattern"] = with["pattern"]!.DeepClone();
                    if (with.ContainsKey("damage_type")) effect["damage_type"] = with["damage_type"]!.DeepClone();
                    if (Value(with["count"]) is { } projCount) effect["count"] = projCount;
                    if (Value(with["spread"]) is { } projSpread) effect["spread"] = projSpread;
                    if (Value(with["speed"]) is { } projSpeed) effect["speed"] = projSpeed;
                    if (Value(with["range"]) is { } projRange) effect["range"] = projRange;
                    if (Value(with["damage"]) is { } projDamage) effect["damage"] = projDamage;
                    else if (Value(JsonNode.Parse(value)) is { } valProjDmg) effect["damage"] = valProjDmg;
                    break;
                case "item":
                    if (target is not ("item_self" or "item_target"))
                        throw new FormatException($"the action \"item\" targets item_self or item_target, not \"{target}\"");
                    if (target == "item_target" && when == "worn")
                        throw new FormatException("an \"item\" action on \"item_target\" is for an event: an active rule has no target item");
                    if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                    effect["kind"] = "item";
                    effect["to"] = target;
                    effect["what"] = (with["what"]?.GetValue<string>() ?? throw new FormatException("the action \"item\" needs \"what\"")).Replace(' ', '_');
                    if ((with["mod"] ?? with["rarity"] ?? with["param"]) is { } itemParam) effect["param"] = itemParam.DeepClone();
                    if (Value(JsonNode.Parse(value)) is { } itemVal) effect["value"] = itemVal;
                    break;
                case "area":
                    if (target != "area") throw new FormatException($"the action \"area\" targets \"area\", not \"{target}\"");
                    if (targs.Count > 0) throw new FormatException("target \"area\" takes no target_args");
                    effect["kind"] = "area";
                    effect["what"] = (with["what"]?.GetValue<string>() ?? throw new FormatException("the action \"area\" needs \"what\"")).Replace(' ', '_');
                    if ((with["stat"] ?? with["kind"] ?? with["variety"] ?? with["param"]) is { } areaParam) effect["param"] = areaParam.DeepClone();
                    if (Value(with["count"]) is { } areaCount) effect["value"] = areaCount;
                    else if (Value(JsonNode.Parse(value)) is { } areaVal) effect["value"] = areaVal;
                    if (Value(with["radius"]) is { } areaRadius) effect["radius"] = areaRadius;
                    if (Duration() is { } areaDur) effect["seconds"] = areaDur;
                    break;
                case "raise":
                    if (target != "self") throw new FormatException("an event is recorded for the actor itself");
                    effect["kind"] = "remember";
                    effect["event"] = (with["event"] ?? with["name"])?.DeepClone() ?? throw new FormatException("the action \"raise\" needs \"event\"");
                    if (WindowOrDuration() is { } remembered) effect["seconds"] = remembered;
                    break;
                case "ailment":
                    if (target == "self") effect["to"] = "self";
                    else ApplyEnemyTarget();
                    effect["kind"] = "ailment";
                    effect["ailment"] = with["ailment"]?.DeepClone() ?? throw new FormatException("the action \"ailment\" needs \"ailment\"");
                    if (Duration() is { } lasts) effect["seconds"] = lasts;
                    if (Value(JsonNode.Parse(value)) is { } stated) effect["amount"] = stated;
                    break;
                case "curse":
                    ApplyEnemyTarget();
                    effect["kind"] = "curse";
                    effect["curse"] = with["curse"]?.DeepClone() ?? throw new FormatException("the action \"curse\" needs \"curse\"");
                    if (with.ContainsKey("effect")) effect["effect"] = Value(with["effect"]) ?? throw new FormatException("the action \"curse\" has an empty \"effect\"");
                    if (with.ContainsKey("refresh_after")) effect["refresh_after"] = with["refresh_after"]!.DeepClone();
                    // "ignore": the limits this curse does not count against (EffectLimits), such as "curse_limit".
                    if (with.ContainsKey("ignore")) effect["ignore"] = with["ignore"]!.DeepClone();
                    if (Value(JsonNode.Parse(value)) is { } level) effect["level"] = level;
                    break;
                case "charge" when with["type"]?.GetValue<string>() == "spirit":
                    if (target != "self") throw new FormatException("Spirit charges are given to the actor itself");
                    effect["kind"] = "spirit_charge";
                    break;
                case "buff":
                    ApplyAllyTarget(allowMinions: false);
                    effect["kind"] = "buff";
                    foreach (var (name, node) in with)
                        if (name == "values" && node is JsonArray list && list.Any(v => v is JsonObject))
                        {
                            // Values that are not all plain numbers: each one is a value of its own (value_1 ...).
                            if (list.Count > 8) throw new FormatException("a buff takes 8 values at most");
                            for (int v = 0; v < list.Count; v++) effect[$"value_{v + 1}"] = Value(list[v]);
                        }
                        else effect[name] = name == "effect" ? Value(node) : node?.DeepClone();
                    effect["seconds"] = Duration() ?? throw new FormatException("a buff needs a \"duration\" timer");
                    break;
                case "quantity":
                    if (target is not ("self" or "item_self" or "area") || !with.ContainsKey("stats"))
                        throw new FormatException("the action \"quantity\" gives \"self\", \"item_self\", or \"area\" \"stats\"");
                    if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                    effect["kind"] = "stats";
                    effect["to"] = target;
                    effect["stats"] = with["stats"]!.DeepClone();
                    // The value, when there is one, is a percent of the listed numbers (the line's roll can be it).
                    if (Value(JsonNode.Parse(value)) is { } percent) effect["percent"] = percent;
                    break;
                case "grant" or "grant_unique_bundle" or "grant_mod_bundle":
                    effect["kind"] = "grant";
                    var resolvedBundle = ExtractBundleNode(action, with);
                    effect["bundle"] = resolvedBundle;
                    foreach (string number in (string[])["roll", "effect"])
                        if (with.ContainsKey(number)) effect[number] = Value(with[number]) ?? throw new FormatException($"the action \"{action}\" has an empty \"{number}\"");
                    if (action == "grant")
                    {
                        foreach (var (name, _) in with)
                            if (name is not ("bundle" or "roll" or "effect")) throw new FormatException($"the action \"grant\" has no \"{name}\"");
                    }
                    // The line's own rolled value, for a bundle stat that takes it.
                    effect["own"] = new JsonObject { ["from"] = "stat" };
                    bool hasTemplate = resolvedBundle["template"] is not null;
                    switch (target)
                    {
                        case "enemy" or "enemies_near" or "enemies_area":
                            if (target == "enemy" && when == "worn") throw new FormatException("a grant to \"enemy\" is for an event: an active rule has no enemy");
                            ApplyEnemyTarget(radiusOptional: hasTemplate);
                            if (when != "worn") effect["seconds"] = Duration() ?? throw new FormatException($"a grant to \"{target}\" from an event needs a \"duration\" timer");
                            else if (Duration() is { } wornEnemyDur) effect["seconds"] = wornEnemyDur;
                            break;
                        case "self" or "players_area" or "allies_near" or "minions":
                            ApplyAllyTarget(allowMinions: true, radiusOptional: hasTemplate);
                            if (when != "worn") effect["seconds"] = Duration() ?? throw new FormatException($"a grant to \"{target}\" from an event needs a \"duration\" timer");
                            else if (Duration() is { } wornAllyDur) effect["seconds"] = wornAllyDur;
                            break;
                        case "item_self" or "item_target":
                            if (target == "item_target" && when == "worn") throw new FormatException("a grant to \"item_target\" is for an event: an active rule has no target item");
                            if (targs.Count > 0) throw new FormatException($"target \"{target}\" takes no target_args");
                            effect["to"] = target;
                            if (when != "worn" && Duration() is { } itemDur) effect["seconds"] = itemDur;
                            break;
                        case "area":
                            if (targs.Count > 0) throw new FormatException("target \"area\" takes no target_args");
                            effect["to"] = "area";
                            if (when != "worn") effect["seconds"] = Duration() ?? throw new FormatException("a grant to \"area\" from an event needs a \"duration\" timer");
                            break;
                        default: throw new FormatException($"the action \"grant\" cannot target \"{target}\" yet");
                    }
                    break;
                case "debuff":
                    ApplyEnemyTarget();
                    effect["kind"] = "debuff";
                    effect["debuff"] = with["debuff"]?.DeepClone() ?? throw new FormatException("the action \"debuff\" needs \"debuff\"");
                    effect["seconds"] = Duration() ?? throw new FormatException("a debuff needs a \"duration\" timer");
                    // Its base magnitude, for a debuff that has one (an Exposure's resistance).
                    if (Value(JsonNode.Parse(value)) is { } amount) effect["amount"] = amount;
                    break;
                case "charge":
                    ApplyAllyTarget(allowMinions: true);
                    effect["kind"] = "charge";
                    effect["type"] = with["type"]?.DeepClone() ?? throw new FormatException("the action \"charge\" needs \"type\"");
                    if (with.ContainsKey("does")) effect["does"] = with["does"]!.DeepClone();
                    effect["count"] = Value(JsonNode.Parse(value)) ?? 1;
                    break;
                case "override_resistance":
                    effect["kind"] = "override_resistance";
                    if (target is not ("self" or "enemies_near" or "enemies_area"))
                        throw new FormatException("override_resistance targets self, enemies_near or enemies_area");
                    effect["to"] = target;
                    effect["damage_type"] = with["damage_type"]?.DeepClone() ?? "chaos";
                    effect["mode"] = with["mode"]?.DeepClone() ?? "zero";
                    if (targs["radius"] is { } resRad) effect["radius"] = Value(resRad) ?? 60;
                    break;
                case "convert_all":
                    effect["kind"] = "convert_all";
                    effect["from"] = with["from"]?.DeepClone() ?? "elemental";
                    effect["to"] = with["to"]?.DeepClone() ?? "chaos";
                    break;
                default:
                    if (vocabulary.Actions.TryGetValue(action, out var customKind))
                    {
                        effect["kind"] = action;
                        foreach (var (k, part) in with)
                        {
                            if (part is null) continue;
                            effect[k] = customKind.Values.Contains(k) ? Value(part) : part.DeepClone();
                        }
                        if (Value(JsonNode.Parse(value)) is { } parsedVal)
                        {
                            if (customKind.Values.Length == 1 && !effect.ContainsKey(customKind.Values[0]))
                                effect[customKind.Values[0]] = parsedVal;
                            else if (customKind.Values.Contains("amount") && !effect.ContainsKey("amount"))
                                effect["amount"] = parsedVal;
                            else if (customKind.Values.Contains("value") && !effect.ContainsKey("value"))
                                effect["value"] = parsedVal;
                        }
                        if (!string.IsNullOrEmpty(target) && customKind.Names.Contains("to") && !effect.ContainsKey("to"))
                            effect["to"] = target;
                        if (Duration() is { } customDur && customKind.Values.Contains("duration") && !effect.ContainsKey("duration"))
                            effect["duration"] = customDur;
                        break;
                    }
                    throw new FormatException($"the action \"{action}\" has no code yet");
            }
            if (timerList is not null)
            {
                foreach (var timer in timerList)
                {
                    string? kind = timer?["timer"]?.GetValue<string>();
                    if (kind == "delay")
                        effect["delay"] = Value(timer!["seconds"]) ?? throw new FormatException("timer \"delay\" needs \"seconds\"");
                    else if (kind == "repeat")
                    {
                        effect["repeat_seconds"] = Value(timer!["seconds"]) ?? throw new FormatException("timer \"repeat\" needs \"seconds\"");
                        if (Value(timer["count"]) is { } repeatCount) effect["repeat_count"] = repeatCount;
                    }
                }
            }
            effects.Add(effect);
        }
        rule["do"] = effects;
        return rule;
    }

    // A value as the tables write it ({"from":"roll"}, {"from":"stat","stat":...}, {"from":"source","name":...},
    // {"from":"event","name":...}, {"fixed":n} or a bare number; any with "per": a number of the event), as the
    // engine reads it.
    static JsonNode? ReadValue(JsonNode? node, EffectRules.Vocabulary vocabulary)
    {
        string Name(string name) => CounterName(name, vocabulary);
        if (node is null) return null;
        if (node is not JsonObject written) return node.DeepClone();
        if (written.Count == 0) return null;
        var value = new JsonObject();
        string? from = written["from"]?.GetValue<string>();
        foreach (var (name, part) in written)
            switch (name)
            {
                case "from": break;
                case "stat" when from == "stat": value["stat"] = part?.DeepClone(); break;
                case "name" when from == "source": value["data"] = part?.DeepClone(); break;
                case "name" when from is "event" or "count": value["count"] = Name(part!.GetValue<string>()); break;
                case "count" when from is null: value["count"] = Name(part!.GetValue<string>()); break;
                case "name" when from == "counter": value["count"] = Name("counter:" + part!.GetValue<string>()); break;
                case "fixed" or "scale" or "fallback" or "min" or "max" or "skill": value[name] = part?.DeepClone(); break;
                case "per" when part is JsonValue: value["per"] = Name(part.GetValue<string>()); break;
                case "per" when part is JsonObject per:
                    var steps = (JsonObject)per.DeepClone();
                    if (steps["of"] is JsonValue of) steps["of"] = Name(of.GetValue<string>());
                    value["per"] = steps;
                    break;
                default: throw new FormatException($"a value has no \"{name}\"" + (from is null ? "" : $" from \"{from}\""));
            }
        if (from == "roll") value["from"] = "stat";
        else if (from == "area_level") value["count"] = "area_level";
        else if (from is not (null or "stat" or "source" or "event" or "count" or "counter" or "area_level")) throw new FormatException($"a value from \"{from}\" has no code yet");
        return value;
    }

    // A count as the tables name it: the engine's own name, or the names the "count" condition of fx_conditions uses
    // for modifier rows ("strength", "equipped_magic").
    static string CounterName(string name, EffectRules.Vocabulary vocabulary) =>
        vocabulary.FindCounter(name) is not null ? name
        : name.StartsWith("equipped_", StringComparison.Ordinal) && vocabulary.FindCounter("equipped:" + name["equipped_".Length..]) is not null ? "equipped:" + name["equipped_".Length..]
        : vocabulary.FindCounter(name) is null && vocabulary.FindCounter("equipped:" + name) is not null ? "equipped:" + name
        : vocabulary.FindCounter("stat:" + name) is not null ? "stat:" + name
        : throw new FormatException($"nothing counts \"{name}\"");

    static JsonObject Object(string text) => JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject
        ?? throw new FormatException("inputs must be a JSON object");

    static JsonArray Nodes(IEnumerable<JsonNode> nodes)
    {
        var array = new JsonArray();
        foreach (var node in nodes) array.Add(node.DeepClone());
        return array;
    }

    static void Add(SortedDictionary<int, List<JsonNode>> groups, int group, JsonNode fact)
    {
        if (!groups.TryGetValue(group, out var list)) groups[group] = list = [];
        list.Add(fact);
    }
}
