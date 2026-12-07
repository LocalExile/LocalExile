using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Storage;

/// <summary>
/// Unified single-engine effect rules: every rule lives in world.db's <c>fx_rules</c> tables (plus mod rules/overrides),
/// compiled once per game-data snapshot cleanly into typed fast-paths (charges, kill recovery, onslaught, marks, block
/// triggers), periodic timers, area grants, monster rules, and general event/standing rules.
/// </summary>
public static partial class EffectRules
{
    public enum What { Hit, Kill, WhenHit, Block, Stun, SkillUse, Worn, SkillHit, FlaskUse, Inflict, ItemUse, AreaEnter, AreaMade, Custom, Death }
    static readonly string[] WhatNames = ["hit", "kill", "when_hit", "block", "stun", "skill_use", "worn", "skill_hit", "flask_use", "inflict", "item_use", "area_enter", "area_made", "custom", "death"];

    /// <summary>The loop guard: an effect kind that can cause events of its own (<see cref="Kind.Chains"/>: a released
    /// skill) does not run for an event deeper than its rule allows ("depth" on the row, 0 unless it says otherwise:
    /// a triggered skill does not trigger another). Off: every event fires, whatever caused it.</summary>
    public static volatile bool LoopGuard = true;

    /// <summary>Every rule's chance is multiplied by this (1 = as its row says): a test turns rare triggers up.</summary>
    public static double ChanceScale = 1;

    /// <summary>A rule fired (its roll passed): for tools that show it. Text is built only while someone listens.</summary>
    public static readonly GameEvent<Action<Player, string>> Fired = new();

    /// <summary>A number a rule uses and where it comes from.</summary>
    public sealed record Value(double Fixed, string? Stat, bool OwnStat, double Scale, double Fallback, double? Min, double? Max)
    {
        /// <summary>For a chance from the rule's own stat: the event's skill adds what it has of that stat itself (a
        /// support's "chance to gain a Power Charge on Critical Strike" with the character's own).</summary>
        public bool WithSkill { get; init; }

        public static readonly Value Always = new(100, null, false, 1, 0, null, null);

        /// <summary>A number of the rule's carrier by name (a granted skill's "cooldown" or "level"), in place of a stat.</summary>
        public string? Data { get; init; }
        /// <summary>The id of <see cref="Stat"/>: what the lookups take.</summary>
        public uint StatKey { get; init; }
        /// <summary>A count in place of a stat ({"count":"poisons"}): <see cref="Counter"/>.</summary>
        public Counter? Count { get; init; }
        /// <summary>"For each": the value is multiplied by a count ({"per":"poisons"} or {"per":{"of":"stat:strength",
        /// "every":10,"max":5}}: whole steps of "every", at most "max" of them). min and max hold for the product.</summary>
        public Counter? Per { get; init; }
        public double PerEvery { get; init; } = 1;
        public double? PerMost { get; init; }
        /// <summary>Some of it is read when the rule fires (a live count).</summary>
        public bool AtFire => Count?.IsLive == true || Per?.IsLive == true;

        double Steps(double count)
        {
            double steps = PerEvery == 1 ? count : Math.Floor(count / PerEvery);
            return PerMost is double most ? Math.Min(most, steps) : steps;
        }

        /// <summary>The value for one event: <paramref name="resolved"/> is what <see cref="Resolve"/> gave for the
        /// actor; <paramref name="count"/> reads a live count.</summary>
        public double ForEvent(double resolved, Func<string, double> count)
        {
            double value = resolved;
            if (Count is { IsLive: true } live) { double raw = count(live.Name); value = raw == 0 ? Fallback : raw * Scale; }
            if (Per is { IsLive: true } per) value *= Steps(count(per.Name));
            if (Min is double min) value = Math.Max(min, value);
            if (Max is double max) value = Math.Min(max, value);
            return value;
        }

        public double Resolve(int own, Func<uint, int> get, IReadOnlyDictionary<string, double>? data = null, Player? player = null)
        {
            if (Count?.IsLive == true) return 0;
            double value = Fixed;
            if (Count is { Build: { } counted }) { double raw = player is null ? 0 : counted(player, get); value = raw == 0 ? Fallback : raw * Scale; }
            if (Data is not null)
            {
                double raw = data is not null && data.TryGetValue(Data, out double found) ? found : 0;
                value = raw == 0 ? Fallback : raw * Scale;
            }
            else if (OwnStat || Stat is not null)
            {
                int raw = OwnStat ? own : get(StatKey);
                value = raw == 0 ? Fallback : raw * Scale;
            }
            if (Per is { IsLive: true }) return value;
            if (Per is { Build: { } perBuild }) value *= Steps(player is null ? 0 : perBuild(player, get));
            if (Min is double min) value = Math.Max(min, value);
            if (Max is double max) value = Math.Min(max, value);
            return value;
        }

        public override string ToString() => (Count is not null ? Scaled($"the count {Count.Name}") : Data is not null ? Scaled($"the carrier's {Data}")
            : OwnStat ? Scaled("the stat") : Stat is not null ? Scaled(Stat) : $"{Fixed:0.###}") + (Per is not null ? $" per {(PerEvery == 1 ? "" : $"{PerEvery:0.###} ")}{Per.Name}{(PerMost is double most ? $" (at most {most:0.###})" : "")}" : "");
        string Scaled(string from) => (Scale == 1 ? from : $"{from} x {Scale:0.######}") + (Fallback != 0 ? $" (else {Fallback:0.###})" : "");
    }

    /// <summary>One check of a rule: a fact of the event, or a number of the event held against bounds ("at_least",
    /// "at_most": values, worked out for the actor with the rule's other numbers). Checks of one group must all hold;
    /// the rule passes when any group does.</summary>
    public sealed record Check(string Fact, bool Not)
    {
        public int Group { get; init; }
        public Value? AtLeast { get; init; }
        public Value? AtMost { get; init; }
        public bool Counts => AtLeast is not null || AtMost is not null;
    }

    /// <summary>What an effect kind takes and does: its value parameters (numbers) and name parameters (words), by name.</summary>
    public sealed record Kind(string Name, string[] Values, string[] Names, Action<Fire> Run, Func<string, string, bool>? NameOk = null)
    {
        /// <summary>Value parameters a row may leave out, with the number used then.</summary>
        public IReadOnlyDictionary<string, double> Defaults { get; init; } = new Dictionary<string, double>();
        /// <summary>Further keys the kind reads itself in <see cref="Prepare"/>.</summary>
        public string[] Extra { get; init; } = [];
        /// <summary>What the kind does can cause combat events of its own (it releases a skill): the loop guard applies.</summary>
        public bool Chains { get; init; }
        /// <summary>Name parameters a row may leave out, with the word used then.</summary>
        public IReadOnlyDictionary<string, string> NameDefaults { get; init; } = new Dictionary<string, string>();
        /// <summary>Reads the kind's own keys when a row loads: what it returns is handed to <see cref="Fire.Data"/>, and
        /// a <see cref="FormatException"/> refuses the row.</summary>
        public Func<JsonElement, object?>? Prepare { get; init; }
        /// <summary>Starts the effect for a "worn" rule: it runs until <see cref="Standing.On"/> turns false, and ends
        /// itself then. A kind without it cannot be used by a "worn" rule.</summary>
        public Action<Standing>? Stand { get; init; }
        /// <summary>The kind does nothing for an event: only a "worn" rule may use it.</summary>
        public bool StandOnly { get; init; }
        /// <summary>Runs the effect and says whether the rest of its rule goes on: false (a charge to spend that is not
        /// held) stops the effects after it. A kind without it always goes on.</summary>
        public Func<Fire, bool>? Pays { get; init; }
    }

    /// <summary>One effect of a "worn" rule, started for this actor. On: whether the rule still stands (its stat is
    /// still there and this actor is still in its area); the effect asks it every step and ends when it is false.</summary>
    public sealed record Standing(Player Conn, Kind Kind, double[] Values, string?[] Names, object? Data, Source? Source, Func<bool> On)
    {
        /// <summary>The stat that turned the rule on (its id).</summary>
        public uint Stat { get; init; }
        public string? Word(string name) => Names[Array.IndexOf(Kind.Names, name)];
    }

    public sealed record EffectSpec(Kind Kind, Value[] Values, string?[] Names, object? Data)
    {
        public Value? Delay { get; init; }
        public Value? RepeatSeconds { get; init; }
        public Value? RepeatCount { get; init; }
    }
    /// <summary>Who: whose event fires the rule (CombatActors: "self" unless the row says otherwise); null for anyone's.
    /// Carrier: where the rule's stat is read. Null: the actor's own summed stats. Otherwise a kind of
    /// <see cref="Source"/> ("skill": each skill an item grants), and the rule is live once for each one that has it.</summary>
    public sealed record Rule(string Stat, int Ord, What When, string? Who, Check[] Checks, bool Any, Value Chance, Value? Cooldown, EffectSpec[] Do)
    {
        public string? Carrier { get; init; }
        /// <summary>How many uses the cooldown holds: each comes back one cooldown after the one before. 1 when the row
        /// does not say.</summary>
        public Value? Uses { get; init; }
        /// <summary>True when the rule explicitly set a use limit (<c>uses</c>), even without a cooldown.</summary>
        public bool HasUsesLimit { get; init; }
        /// <summary>The deepest event (CombatEvent.Depth) the rule's chaining effects run for (LoopGuard).</summary>
        public int MaxDepth { get; init; }
        public bool Chains { get; init; }
        /// <summary>What the stats must be for the rule to be live ("need"): the carrier's own first (a worn item's lines),
        /// then the actor's, as a value that names a stat reads them.</summary>
        public Need[] Needs { get; init; } = [];
        /// <summary>Live only while its carrier stands ("standing"): a flask's event rule only during the flask's effect.</summary>
        public bool Standing { get; init; }
        /// <summary>The id of <see cref="Stat"/>: what the lookups take.</summary>
        public uint Key { get; init; }
        /// <summary>The one carrier (Source.Name) the rule is for, when many carriers share its stat and each has its
        /// own trigger ("only").</summary>
        public string? Only { get; init; }
        /// <summary>A chance that is several stats added up and rolled once ("chance": {"sum": [...]}): each term is a
        /// stat, counted only for an event with its fact when it names one ("attack": the attacks-only stat). The rule
        /// is live while any of them is there. SumWithSkill: the event's skill adds its own share of each.</summary>
        public Term[]? Sum { get; init; }
        public bool SumWithSkill { get; init; }
        /// <summary>Always active without a source stat (<c>fx_rule_sources.kind = 'always'</c>).</summary>
        public bool Always { get; init; }
        /// <summary>Named non-stat carrier key (passive node id, buff id, currency name).</summary>
        public string? SourceKey { get; init; }
        /// <summary>For <see cref="What.Custom"/>: the custom event name this rule listens for.</summary>
        public string? EventName { get; init; }
        /// <summary>For <see cref="What.Death"/>: whose death (<c>self</c>, <c>minion</c>, <c>enemy_nearby</c>).</summary>
        public string? DeathWhose { get; init; }
    }

    /// <summary>
    /// Something of an actor that carries stats of its own and can turn rules on for it: a skill an item grants today
    /// (later a buff, a minion, a ground patch). Key tells two of them apart and keeps a cooldown across stat builds;
    /// Get reads its stats; Data are its own named numbers a row's values may use; Thing is what an effect kind acts on.
    /// </summary>
    public sealed record Source(string Carrier, object Key, Func<uint, int> Get, IReadOnlyDictionary<string, double> Data,
        object Thing, string Label)
    {
        /// <summary>What the carrier is called in the game's data (a granted skill's GrantedEffects Id), for a rule
        /// that is for one carrier only ("only").</summary>
        public string? Name { get; init; }
        /// <summary>The item the carrier is, for one that is an item (its id in the inventories); 0 otherwise.</summary>
        public uint ItemId { get; init; }
        /// <summary>Equipment/inventory slot byte (e.g. <see cref="PlayerInventories.Ring1"/>), 0 when not slot-bound.</summary>
        public byte Slot { get; init; }
        /// <summary>Whether the carrier's standing ("worn") rules hold now. A flask in the flask bar carries its
        /// "when used" rules always, and its "during Effect" rules only while its effect runs.</summary>
        public bool Standing { get; init; } = true;
    }

    /// <summary>One effect of a rule that fired, with its numbers resolved for this actor.</summary>
    public readonly record struct Fire(Player Conn, CombatEvent Event, double Now, Kind Kind, double[] Values, string?[] Names, object? Data)
    {
        /// <summary>The carrier whose stat turned the rule on, for a rule that has one.</summary>
        public Source? Source { get; init; }
        /// <summary>The stat that turned the rule on (its id).</summary>
        public uint Stat { get; init; }
        public double Number(string name) => Values[Array.IndexOf(Kind.Values, name)];
        public string? Word(string name) => Names[Array.IndexOf(Kind.Names, name)];
    }

    public sealed record Term(string Stat, uint Key, string? Fact, bool Not);
    sealed record LiveEffect(Kind Kind, double[] Values, string?[] Names, object? Data)
    {
        // The row's values when one of them is read at fire time (Value.AtFire); null otherwise.
        public Value[]? AtFire { get; init; }
        public double Delay { get; init; }
        public double RepeatSeconds { get; init; }
        public int RepeatCount { get; init; }
    }
    public sealed record Need(string Stat, uint Key, Value? Min, Value? Max);
    sealed record LiveRule(Rule Rule, double Chance, double Cooldown, LiveEffect[] Do, Source? Source = null, int Uses = 1)
    {
        // The actor's own value of each term of a summed chance (Rule.Sum).
        public int[]? Terms { get; init; }
        // Each check's bounds for this actor (2 per check: at least, at most), for a rule with a numeric check.
        public double[]? Bounds { get; init; }
        // Each check's count when it is one worked out at the stat build (NaN: read when the rule fires).
        public double[]? Counted { get; init; }
    }
    sealed class Live
    {
        public LiveRule[][] ByWhat = NoRules;
        // A rule's cooldown uses: how many are held and when the next comes back.
        public Dictionary<(Rule Rule, object? Source), (int Held, double NextAt)>? Cooldowns;
        // The "worn" rules whose effects stand now, by rule and carrier. Replaced whole, read by each effect's On.
        public HashSet<(Rule Rule, object? Source)> Standing = [];

        // Takes one use at now, or says there is none. Uses come back one at a time, a cooldown apart (or never refill when cooldown is 0).
        public bool TakeUse(LiveRule rule, double now)
        {
            var key = (rule.Rule, rule.Source?.Key);
            int uses = Math.Max(1, rule.Uses);
            var (held, nextAt) = (Cooldowns ??= []).TryGetValue(key, out var state) ? state : (uses, 0d);
            held = Math.Min(held, uses);
            if (rule.Cooldown > 0)
                while (held < uses && now >= nextAt) { held++; nextAt += rule.Cooldown; }
            if (held == 0) { Cooldowns[key] = (held, nextAt); return false; }
            if (rule.Cooldown > 0 && held == uses) nextAt = now + rule.Cooldown;
            Cooldowns[key] = (held - 1, nextAt);
            return true;
        }
    }
    sealed record Table(int Revision, int OverlayVersion, Rule[] Rules, Dictionary<string, Rule[]> ByCarrier, HashSet<uint> SkillChanceStats)
    {
        public FxRules.AreaGrant[] AreaGrants { get; init; } = [];
        public FxRules.MonsterRule[] MonsterRules { get; init; } = [];
    }

    /// <summary>Stats referenced by any active rule that sums skill/support stats (<c>"skill": true</c>).</summary>
    internal static HashSet<uint> SkillChanceStats => Current().SkillChanceStats;

    /// <summary>What areas give because of their own stats (FxRules.AreaGrants).</summary>
    public static IReadOnlyList<FxRules.AreaGrant> AreaGrants => Current().AreaGrants;

    /// <summary>Rules whose giver is a monster (kind "monster", or stat rules with who "monster").</summary>
    public static IReadOnlyList<FxRules.MonsterRule> MonsterRules => Current().MonsterRules;

    static readonly LiveRule[][] NoRules = [.. WhatNames.Select(_ => Array.Empty<LiveRule>())];
    static readonly Live EmptyLive = new();
    static readonly RuleTable<Player, Live> Lives = new();
    static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, Func<Player, CombatEvent, Source?, bool>> CustomConditions = new(StringComparer.Ordinal);
    static readonly object Gate = new();
    static Table _table = new(-1, -1, [], new(), []);
    static readonly HashSet<string> KnownCarriers = new(StringComparer.Ordinal);

    /// <summary>The facts each event can answer, for a rule's checks.</summary>
    static readonly Dictionary<What, string[]> Facts = new()
    {
        [What.Hit] = ["critical", "spell", "attack", "melee", "bow", "killed", "frozen", "ignited", "bleeding", "marked", "has_mark",
            "poisoned", "chilled", "shocked", "blinded", "cursed", "was_not_chilled_before", "enemy_full_life",
            "deals_fire", "deals_cold", "deals_lightning", "normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.Kill] = ["frozen", "ignited", "bleeding", "poisoned", "chilled", "shocked", "cursed", "five_poisons", "shield", "dual_wield", "normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.SkillHit] = ["critical", "spell", "attack", "melee", "killed", "primary", "frozen", "bleeding", "marked", "self_bleeding", "self_poisoned",
            "shield", "dual_wield", "wand", "claw_or_dagger", "normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.WhenHit] = ["critical", "melee", "spell", "attack", "suppressed", "normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.Inflict] = ["ignite", "chill", "freeze", "shock", "bleed", "poison", "knockback", "melee", "spell", "attack",
            "chilled", "shocked", "frozen", "ignited", "bleeding", "poisoned", "was_not_chilled_before",
            "normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.Block] = ["spell", "attack", "melee", "normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.Stun] = ["melee"],
        [What.Worn] = [],
        [What.FlaskUse] = ["utility", "life", "mana", "hybrid"],
        [What.SkillUse] = ["vaal", "curse", "trap", "attack", "spell", "melee", "bow", "travel", "movement", "warcry", "strike", "slam", "channelled", "brand", "aura", "guard"],
        [What.ItemUse] = [],
        [What.AreaEnter] = [],
        [What.AreaMade] = [],
        [What.Custom] = [],
        [What.Death] = ["normal", "magic", "rare", "unique", "rare_or_unique"],
    };

    static bool IsValidFact(What when, string fact)
    {
        if (Facts[when].Contains(fact)) return true;
        if (fact is "low_life" or "full_life") return true;
        if (fact.StartsWith("area_is:", StringComparison.Ordinal))
            return fact[8..] is "map" or "town" or "hideout" or "league_area";
        if (fact.StartsWith("during_flask:", StringComparison.Ordinal))
            return fact[13..] is "this_one" or "any" or "utility" or "life" or "mana" or "hybrid";
        if (fact.StartsWith("has_buff:", StringComparison.Ordinal))
            return fact.Length > 9;
        if (fact.StartsWith("item_is:", StringComparison.Ordinal))
        {
            string spec = fact[8..];
            int eq = spec.IndexOf('=');
            return eq > 0 && eq < spec.Length - 1
                && spec[..eq] is "rarity" or "corrupted" or "mirrored" or "class" or "influenced";
        }
        if (fact.StartsWith("worn_slot:", StringComparison.Ordinal))
            return Game.IsValidWornSlot(fact[10..]);
        if (fact.StartsWith("enemy_immune:", StringComparison.Ordinal))
            return Game.IsValidEnemyImmune(fact[13..]);
        if (fact.StartsWith("enemy_avoids:", StringComparison.Ordinal))
            return Game.IsValidEnemyAvoids(fact[13..]);
        if (fact.StartsWith("recently:", StringComparison.Ordinal))
            return fact.Length > 9;
        if (CustomConditions.ContainsKey(fact)) return true;
        return false;
    }

    internal static bool HasCustomCondition(string name) => CustomConditions.ContainsKey(name);

    internal static bool TryGetAction(string name, out Kind kind)
    {
        lock (Gate) return Kinds.TryGetValue(name, out kind!);
    }

    static void InvalidateLocked()
    {
        _addedVersion++;
        _table = new(-1, -1, [], new(), []);
        _fastCache = null;
    }

    static T Own<T>(string owner, T handle) where T : IDisposable
    {
        if (!string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        return handle;
    }

    /// <summary>Adds an effect kind. The game module registers its own when it loads; a mod can add more.</summary>
    public static void Register(Kind kind)
    {
        lock (Gate) { Kinds[kind.Name] = kind; InvalidateLocked(); }
    }

    /// <summary>Registers a scoped custom action (<see cref="Kind"/>) owned by <paramref name="owner"/>; disposing
    /// or unloading the mod removes it cleanly.</summary>
    public static IDisposable RegisterAction(string owner, Kind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind.Name);
        lock (Gate) { Kinds[kind.Name] = kind; InvalidateLocked(); }
        return Own(owner, new ActionHandle(kind.Name, kind));
    }

    sealed class ActionHandle(string name, Kind kind) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate)
            {
                if (Kinds.TryGetValue(name, out var existing) && ReferenceEquals(existing, kind))
                    Kinds.Remove(name);
                InvalidateLocked();
            }
        }
    }

    /// <summary>Registers a custom named condition check (<see cref="Fact"/>) usable in <c>fx_rules</c> <c>if</c>
    /// blocks; disposing or unloading <paramref name="owner"/> removes it cleanly.</summary>
    public static IDisposable RegisterCondition(string owner, string name, Func<Player, CombatEvent, Source?, bool> check)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.StartsWith('!')) throw new ArgumentException("Condition name must not start with '!'.", nameof(name));
        ArgumentNullException.ThrowIfNull(check);
        CustomConditions[name] = check;
        lock (Gate) InvalidateLocked();
        return Own(owner, new ConditionHandle(name, check));
    }

    sealed class ConditionHandle(string name, Func<Player, CombatEvent, Source?, bool> check) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (CustomConditions.TryGetValue(name, out var current) && ReferenceEquals(current, check))
                CustomConditions.TryRemove(name, out _);
            lock (Gate) InvalidateLocked();
        }
    }

    /// <summary>Registers a custom dynamic counter/value resolver usable in rule <c>count</c>/<c>per</c>/<c>at_least</c>/
    /// <c>at_most</c> expressions; disposing or unloading <paramref name="owner"/> removes it cleanly.</summary>
    public static IDisposable RegisterValue(string owner, string name, Func<Player, CombatEvent?, Source?, double> resolve)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(resolve);
        var counter = new Counter(name, (p, _) => resolve(p, null, null), (p, e) => resolve(p, e, null));
        Counters[name] = counter;
        lock (Gate) InvalidateLocked();
        return Own(owner, new ValueHandle(name, counter));
    }

    sealed class ValueHandle(string name, Counter counter) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (Counters.TryGetValue(name, out var existing) && ReferenceEquals(existing, counter))
                Counters.TryRemove(name, out _);
            lock (Gate) InvalidateLocked();
        }
    }

    /// <summary>One rule as a mod or module writes it: the rows the fx tables hold for one rule (fx_rule_sources,
    /// fx_rule_when, fx_rule_if, fx_rule_do), each with the same columns in the same order and the same JSON.</summary>
    public sealed record NewRule(string Id, string Title,
        IReadOnlyList<(string Kind, string Key)> Sources, IReadOnlyList<(string Trigger, string Args)> When,
        IReadOnlyList<(int Group, string Condition, bool Negate, string Args)> If,
        IReadOnlyList<(string Action, string Args, string Target, string TargetArgs, string Value, string Timers)> Do)
    {
        public long? Position { get; init; }
    }

    /// <summary>Adds mod/module rules on top of the active <c>fx_rules</c>; disposing removes them.</summary>
    public static IDisposable Add(IReadOnlyList<NewRule> rules)
    {
        IReadOnlyList<GameDataStore.FxRuleRow> rows = [.. rules.Select(r =>
            new GameDataStore.FxRuleRow(r.Id, "added", r.Title, null, "built", r.Sources,
                r.When, r.If, r.Do) { Position = r.Position })];
        lock (Gate) { _added = [.. _added, rows]; InvalidateLocked(); }
        return new Added(rows);
    }

    /// <summary>Adds mod/module rules scoped to <paramref name="owner"/> via <see cref="GameEventOwners.Own"/>.</summary>
    public static IDisposable Add(string owner, IReadOnlyList<NewRule> rules) => Own(owner, Add(rules));

    /// <summary>Temporarily suppresses built-in rules by id (for mod overrides/replacements); disposing restores them.</summary>
    public static IDisposable Disable(IReadOnlyList<string> ruleIds)
    {
        if (ruleIds.Count == 0) return NoopDisposable.Instance;
        string[] ids = [.. ruleIds];
        lock (Gate) { _disabled.Add(ids); InvalidateLocked(); }
        return new DisabledHandle(ids);
    }

    /// <summary>Suppresses built-in rules scoped to <paramref name="owner"/> via <see cref="GameEventOwners.Own"/>.</summary>
    public static IDisposable Disable(string owner, IReadOnlyList<string> ruleIds) => Own(owner, Disable(ruleIds));

    sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class DisabledHandle(string[] ids) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate) { _disabled.Remove(ids); InvalidateLocked(); }
        }
    }

    sealed class Added(IReadOnlyList<GameDataStore.FxRuleRow> rules) : IDisposable
    {
        public void Dispose()
        {
            lock (Gate) { _added = [.. _added.Where(r => !ReferenceEquals(r, rules))]; InvalidateLocked(); }
        }
    }

    static IReadOnlyList<GameDataStore.FxRuleRow>[] _added = [];
    static readonly List<string[]> _disabled = [];
    static int _addedVersion;

    static IReadOnlyList<GameDataStore.FxRuleRow> EffectiveRowsLocked(IReadOnlyList<GameDataStore.FxRuleRow> baseRows)
    {
        if (_added.Length == 0 && _disabled.Count == 0) return baseRows;
        HashSet<string>? disabled = null;
        if (_disabled.Count > 0)
        {
            disabled = new HashSet<string>(StringComparer.Ordinal);
            foreach (var list in _disabled)
                foreach (string id in list)
                    disabled.Add(id);
        }
        var result = new List<GameDataStore.FxRuleRow>(baseRows.Count + _added.Sum(a => a.Count));
        foreach (var r in baseRows)
            if (disabled is null || !disabled.Contains(r.Id)) result.Add(r);
        foreach (var batch in _added)
            foreach (var r in batch)
                if (disabled is null || !disabled.Contains(r.Id)) result.Add(r);
        return result;
    }

    /// <summary>All currently compiled general effect rules (including mod additions).</summary>
    public static IReadOnlyList<Rule> GetRules() => Current().Rules;

    /// <summary>Looks up compiled rules whose stat/rule id matches <paramref name="id"/>.</summary>
    public static Rule? GetRule(string id) =>
        Current().Rules.FirstOrDefault(r => string.Equals(r.Stat, id, StringComparison.Ordinal));

    /// <summary>Fires a <c>custom</c> trigger event by <paramref name="eventName"/> on <paramref name="player"/>.</summary>
    public static void FireCustomTrigger(Player player, string eventName, CombatEvent? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        Run(player, new CustomRuleEvent(eventName)
        {
            Monster = source?.Monster,
            Who = source?.Who ?? CombatActors.Self,
            Depth = source?.Depth ?? 0,
            TargetItem = source?.TargetItem,
            TargetItemId = source?.TargetItemId ?? 0,
        });
    }

    /// <summary>Makes a carrier name known, so rows may use it ("carrier":"skill").</summary>
    public static void RegisterCarrier(string carrier)
    {
        lock (Gate) { KnownCarriers.Add(carrier); InvalidateLocked(); }
    }

    /// <summary>Whether a loaded rule reads its stat from this kind of carrier: what the carrier's owner asks before it
    /// gathers its sources.</summary>
    public static bool HasCarrierRules(string carrier) => Current().ByCarrier.ContainsKey(carrier);

    /// <summary>Whether a loaded rule of this carrier is turned on by one of these stats.</summary>
    public static bool CarrierRuleFor(string carrier, Func<uint, int> get, string? name = null)
    {
        if (!Current().ByCarrier.TryGetValue(carrier, out var rules)) return false;
        foreach (var rule in rules)
            if ((rule.Only is null || rule.Only == name) && get(rule.Key) != 0) return true;
        return false;
    }

    /// <summary>Changes whenever the loaded rules do: what a carrier's owner keys a remembered answer about them by.</summary>
    public static int Revision => Current().Revision + 100003 * Volatile.Read(ref _addedVersion);

    static Table Current()
    {
        var table = Volatile.Read(ref _table);
        var snapshot = GameData.Current;
        int revision = snapshot.Revision;
        int addedVersion = Volatile.Read(ref _addedVersion);
        if (table.Revision == revision && table.OverlayVersion == addedVersion) return table;
        lock (Gate)
        {
            snapshot = GameData.Current;
            revision = snapshot.Revision;
            addedVersion = Volatile.Read(ref _addedVersion);
            if (_table.Revision == revision && _table.OverlayVersion == addedVersion) return _table;
            Game.EnsureEffectKinds();
            var rows = EffectiveRowsLocked(snapshot.FxRules);
            var fast = (_added.Length == 0 && _disabled.Count == 0)
                ? FastTables.GetValue(snapshot, static s => new(s.FxRules))
                : new FastPathSet(rows);
            _fastCache = new(revision, addedVersion, fast);

            // Counted charges (Void Charges) first: a rule's "charge" action may name one.
            var counted = FxRules.CountedCharges(rows, fast.ClaimedRuleIds,
                (rule, why) => Console.WriteLine($"[rules] left out the timed fx rule {rule}: {why}"));
            Game.LoadCountedCharges(counted);
            if (counted.Count > 0) Console.WriteLine($"[rules] {counted.Count} counted charge kind(s) from the fx tables ({string.Join(", ", counted.Select(c => c.Name))})");

            var rules = new List<Rule>();
            foreach (var compiled in FxRules.Compile(rows, fast.ClaimedRuleIds,
                (rule, why) => Console.WriteLine($"[rules] left out the fx rule {rule}: {why}")))
            {
                try { rules.Add(Parse(compiled.Stat, compiled.Ord, compiled.Json)); }
                catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
                { Console.WriteLine($"[rules] refused the fx rule {compiled.Rule} for {compiled.Stat}: {e.Message}"); }
            }
            var timed = FxRules.Periodics(rows, fast.ClaimedRuleIds,
                (rule, why) => Console.WriteLine($"[rules] left out the timed fx rule {rule}: {why}"));
            ChargeGains.LoadPeriodics(timed);
            if (timed.Count > 0) Console.WriteLine($"[rules] {timed.Count} timed rule(s) from the fx tables (charges over time)");
            Console.WriteLine($"[rules] {rules.Count} effect rule(s) + {fast.ClaimedRuleIds.Count} fast-path rule(s) loaded, {Kinds.Count} effect kind(s) (game data revision {revision})");
            var areaGrants = FxRules.AreaGrants(rows, (rule, why) => Console.WriteLine($"[rules] left out the area's fx rule {rule}: {why}"));
            if (areaGrants.Count > 0) Console.WriteLine($"[rules] {areaGrants.Count} thing(s) areas give from the fx tables");
            var monsterRules = FxRules.MonsterRules(rows, (rule, why) => Console.WriteLine($"[rules] left out the monster fx rule {rule}: {why}"));
            if (monsterRules.Count > 0) Console.WriteLine($"[rules] {monsterRules.Count} monster rule(s) from the fx tables");
            var skillChanceStats = new HashSet<uint>();
            foreach (var r in rules)
            {
                if (r.Carrier is not null) continue;
                if (r.Chance.WithSkill && r.Key != 0) skillChanceStats.Add(r.Key);
                if (r.SumWithSkill && r.Sum is { } sumTerms)
                    foreach (var term in sumTerms)
                        if (term.Key != 0) skillChanceStats.Add(term.Key);
            }
            Volatile.Write(ref _table, new(revision, addedVersion, [.. rules],
                rules.Where(r => r.Carrier is not null).GroupBy(r => r.Carrier!).ToDictionary(g => g.Key, g => g.ToArray()),
                skillChanceStats)
            {
                AreaGrants = [.. areaGrants],
                MonsterRules = [.. monsterRules],
            });
            return _table;
        }
    }

    static Rule Parse(string stat, int ord, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        foreach (var property in root.EnumerateObject())
            if (property.Name is not ("when" or "who" or "carrier" or "source_key" or "always" or "event_name" or "whose" or "checks" or "groups" or "any" or "need" or "only" or "standing" or "chance" or "cooldown" or "uses" or "depth" or "do"))
                throw new FormatException($"unknown key \"{property.Name}\"");
        bool always = root.TryGetProperty("always", out var alwaysProp) && alwaysProp.GetBoolean();
        string? sourceKey = root.TryGetProperty("source_key", out var skProp) ? skProp.GetString() : null;
        uint statKey = 0;
        if (!always && sourceKey is null)
        {
            if (Program.Stats.Key(stat) is not uint knownKey) throw new FormatException("unknown stat");
            statKey = knownKey;
        }
        string whenName = root.GetProperty("when").GetString() ?? "";
        int when = Array.IndexOf(WhatNames, whenName);
        if (when < 0) throw new FormatException($"unknown event \"{whenName}\"");
        // Whose event: the character's own unless the row names another actor of its side, or "any".
        string? who = root.TryGetProperty("who", out var whose) ? whose.GetString() : CombatActors.Self;
        if (string.IsNullOrEmpty(who)) throw new FormatException("\"who\" is empty");
        if (who == "any") who = null;
        if ((What)when == What.Worn && (root.TryGetProperty("chance", out _) || root.TryGetProperty("cooldown", out _) || root.TryGetProperty("uses", out _)))
            throw new FormatException("a \"worn\" rule stands while its stat is there: it has no chance, cooldown or uses");
        // Checks: "checks" (all must hold, or any with "any": true), or "groups", a list of lists (any group whose
        // checks all hold). A check is a fact ("frozen", "!frozen") or an object {"fact", "not", "at_least", "at_most"}.
        var checks = new List<Check>();
        bool any = root.TryGetProperty("any", out var anyOf) && anyOf.GetBoolean();
        Check ParseCheck(JsonElement item, int group)
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string text = item.GetString() ?? "";
                bool not = text.StartsWith('!');
                string fact = not ? text[1..] : text;
                if (!IsValidFact((What)when, fact)) throw new FormatException($"the event \"{whenName}\" has no fact \"{fact}\"");
                return new(fact, not) { Group = group };
            }
            foreach (var property in item.EnumerateObject())
                if (property.Name is not ("fact" or "not" or "at_least" or "at_most")) throw new FormatException($"a check has no \"{property.Name}\"");
            string name = item.TryGetProperty("fact", out var f) ? f.GetString() ?? "" : throw new FormatException("a check needs \"fact\"");
            bool negated = item.TryGetProperty("not", out var n) && n.GetBoolean();
            Value? low = item.TryGetProperty("at_least", out var l) ? ParseValue(l) : null, high = item.TryGetProperty("at_most", out var h) ? ParseValue(h) : null;
            if (low is null && high is null)
            {
                if (!IsValidFact((What)when, name)) throw new FormatException($"the event \"{whenName}\" has no fact \"{name}\"");
            }
            else CounterFor(name, (What)when, whenName);
            return new(name, negated) { Group = group, AtLeast = low, AtMost = high };
        }
        if (root.TryGetProperty("groups", out var groupList))
        {
            if (root.TryGetProperty("checks", out _) || any) throw new FormatException("\"groups\" stands in place of \"checks\" and \"any\"");
            int group = 0;
            foreach (var inner in groupList.EnumerateArray())
            {
                foreach (var item in inner.EnumerateArray()) checks.Add(ParseCheck(item, group));
                group++;
            }
        }
        else if (root.TryGetProperty("checks", out var list))
        {
            int index = 0;
            foreach (var item in list.EnumerateArray()) checks.Add(ParseCheck(item, any ? index++ : 0));
        }
        Term[]? sum = null;
        bool sumWithSkill = false;
        if (root.TryGetProperty("chance", out var summed) && summed.ValueKind == JsonValueKind.Object && summed.TryGetProperty("sum", out var terms))
        {
            foreach (var property in summed.EnumerateObject())
                if (property.Name is not ("sum" or "skill")) throw new FormatException($"a summed chance has no \"{property.Name}\"");
            sumWithSkill = summed.TryGetProperty("skill", out var adds) && adds.GetBoolean();
            var summedTerms = new List<Term>();
            foreach (var term in terms.EnumerateArray())
            {
                string termStat = term.GetProperty("stat").GetString() ?? "";
                if (Program.Stats.Key(termStat) is not uint termKey) throw new FormatException($"unknown stat \"{termStat}\"");
                string? text = term.TryGetProperty("if", out var termIf) ? termIf.GetString() : null;
                bool not = text?.StartsWith('!') == true;
                string? fact = not ? text![1..] : text;
                if (fact is not null && !IsValidFact((What)when, fact)) throw new FormatException($"the event \"{whenName}\" has no fact \"{fact}\"");
                summedTerms.Add(new(termStat, termKey, fact, not));
            }
            if (summedTerms.Count == 0) throw new FormatException("a summed chance needs a term");
            if (summedTerms[0].Key != statKey) throw new FormatException("a summed chance's first term is the rule's own stat");
            sum = [.. summedTerms];
        }
        var chance = sum is null && root.TryGetProperty("chance", out var c) ? ParseValue(c) : Value.Always;
        var cooldown = root.TryGetProperty("cooldown", out var cd) ? ParseValue(cd) : null;
        var effects = new List<EffectSpec>();
        foreach (var effect in root.GetProperty("do").EnumerateArray())
        {
            string kindName = effect.GetProperty("kind").GetString() ?? "";
            if (!Kinds.TryGetValue(kindName, out var kind)) throw new FormatException($"unknown effect kind \"{kindName}\"");
            foreach (var property in effect.EnumerateObject())
                if (property.Name is not ("kind" or "delay" or "repeat_seconds" or "repeat_count")
                    && !kind.Values.Contains(property.Name) && !kind.Names.Contains(property.Name)
                    && !kind.Extra.Contains(property.Name))
                    throw new FormatException($"the effect \"{kindName}\" has no parameter \"{property.Name}\"");
            var values = new Value[kind.Values.Length];
            for (int i = 0; i < values.Length; i++)
                values[i] = effect.TryGetProperty(kind.Values[i], out var v) ? ParseValue(v)
                    : kind.Defaults.TryGetValue(kind.Values[i], out double byDefault) ? new(byDefault, null, false, 1, 0, null, null)
                    : throw new FormatException($"the effect \"{kindName}\" needs \"{kind.Values[i]}\"");
            var names = new string?[kind.Names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = effect.TryGetProperty(kind.Names[i], out var n) ? n.GetString()
                    : kind.NameDefaults.TryGetValue(kind.Names[i], out string? word) ? word
                    : throw new FormatException($"the effect \"{kindName}\" needs \"{kind.Names[i]}\"");
                if (kind.NameOk is { } ok && !ok(kind.Names[i], names[i] ?? ""))
                    throw new FormatException($"the effect \"{kindName}\" does not know {kind.Names[i]} \"{names[i]}\"");
            }
            var delay = effect.TryGetProperty("delay", out var dl) ? ParseValue(dl) : null;
            var repeatSec = effect.TryGetProperty("repeat_seconds", out var rs) ? ParseValue(rs) : null;
            var repeatCnt = effect.TryGetProperty("repeat_count", out var rc) ? ParseValue(rc) : null;
            effects.Add(new(kind, values, names, kind.Prepare?.Invoke(effect)) { Delay = delay, RepeatSeconds = repeatSec, RepeatCount = repeatCnt });
        }
        if (effects.Count == 0) throw new FormatException("\"do\" is empty");
        string? carrier = root.TryGetProperty("carrier", out var carried) ? carried.GetString() : null;
        if (carrier is not null && !KnownCarriers.Contains(carrier)) throw new FormatException($"unknown carrier \"{carrier}\"");
        var uses = root.TryGetProperty("uses", out var u) ? ParseValue(u) : null;
        // Counts: each must be one the event can answer. A live one is read when the rule fires: in an effect's values
        // and the chance, not in a cooldown, the uses or a check's bounds (worked out once for the actor).
        foreach (var v in effects.SelectMany(e => e.Values.Append(e.Delay).Append(e.RepeatSeconds).Append(e.RepeatCount)).Append(chance).Append(cooldown).Append(uses)
            .Concat(checks.SelectMany(c => new[] { c.AtLeast, c.AtMost })))
            if (v is not null)
                foreach (var counter in new[] { v.Count, v.Per })
                    if (counter is not null) CounterFor(counter.Name, (What)when, whenName);
        if ((cooldown?.AtFire ?? false) || (uses?.AtFire ?? false) || checks.Any(c => c.AtLeast?.AtFire == true || c.AtMost?.AtFire == true))
            throw new FormatException("a count read when the rule fires is for an effect's value or the chance, not a cooldown, the uses or a bound");
        if (carrier is null && (chance.Data ?? cooldown?.Data ?? uses?.Data ?? effects.SelectMany(e => e.Values.Append(e.Delay).Append(e.RepeatSeconds).Append(e.RepeatCount)).FirstOrDefault(v => v?.Data is not null)?.Data) is { } data)
            throw new FormatException($"the value \"{data}\" is a carrier's, and the rule has no \"carrier\"");
        // What the actor itself must have for the rule to be live at all ("with at least 150 Strength"): stats of the
        // actor, read where its rules are worked out, so nothing is checked per event.
        var needs = new List<Need>();
        if (root.TryGetProperty("need", out var needed))
            foreach (var item in needed.EnumerateArray())
            {
                foreach (var property in item.EnumerateObject())
                    if (property.Name is not ("stat" or "min" or "max")) throw new FormatException($"unknown need key \"{property.Name}\"");
                string needStat = item.GetProperty("stat").GetString() ?? "";
                if (Program.Stats.Key(needStat) is not uint needKey) throw new FormatException($"unknown stat \"{needStat}\"");
                needs.Add(new(needStat, needKey, item.TryGetProperty("min", out var low) ? ParseValue(low) : null,
                    item.TryGetProperty("max", out var high) ? ParseValue(high) : null));
            }
        int depth = root.TryGetProperty("depth", out var deep) ? deep.GetInt32() : 0;
        if (depth < 0) throw new FormatException("\"depth\" is negative");
        if ((What)when != What.Worn && effects.Find(e => e.Kind.StandOnly) is { } standsOnly)
            throw new FormatException($"the effect \"{standsOnly.Kind.Name}\" is for a \"worn\" rule only");
        if ((What)when == What.Worn && effects.Find(e => e.Kind.Stand is null && e.RepeatSeconds is null && e.Delay is null) is { } cannot)
            throw new FormatException($"the effect \"{cannot.Kind.Name}\" cannot stand: it is for an event, not for \"worn\"");
        string? eventName = root.TryGetProperty("event_name", out var evn) ? evn.GetString() : null;
        string? deathWhose = root.TryGetProperty("whose", out var dwh) ? dwh.GetString() : null;
        return new(stat, ord, (What)when, who, [.. checks], any, chance, cooldown, [.. effects])
        { Key = statKey, Carrier = carrier, Uses = uses, HasUsesLimit = uses is not null, MaxDepth = depth, Chains = effects.Exists(e => e.Kind.Chains), Needs = [.. needs],
          Sum = carrier is null || sum is null ? sum : throw new FormatException("a summed chance is for a rule of the actor's own stats, not a carrier's"), SumWithSkill = sumWithSkill,
          Only = root.TryGetProperty("only", out var only) ? carrier is not null ? only.GetString() : throw new FormatException("\"only\" names a carrier, and the rule has no \"carrier\"") : null,
          Standing = root.TryGetProperty("standing", out var standing) && standing.GetBoolean()
            && (carrier is not null ? true : throw new FormatException("\"standing\" is about a carrier, and the rule has no \"carrier\"")),
          Always = always, SourceKey = sourceKey, EventName = eventName, DeathWhose = deathWhose };
    }

    static Value ParseValue(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number) return new(e.GetDouble(), null, false, 1, 0, null, null);
        double? Number(string name) => e.TryGetProperty(name, out var n) ? n.GetDouble() : null;
        foreach (var property in e.EnumerateObject())
            if (property.Name is not ("fixed" or "from" or "stat" or "data" or "count" or "event" or "per" or "scale" or "fallback" or "min" or "max" or "skill"))
                throw new FormatException($"unknown value key \"{property.Name}\"");
        bool own = e.TryGetProperty("from", out var from)
            && (from.GetString() == "stat" ? true : throw new FormatException($"unknown value source \"{from.GetString()}\""));
        string? stat = e.TryGetProperty("stat", out var s) ? s.GetString() : null;
        double? value = Number("fixed");
        string? data = e.TryGetProperty("data", out var d) ? d.GetString() : null;
        string? ev = e.TryGetProperty("count", out var cp) ? cp.GetString() : e.TryGetProperty("event", out var evp) ? evp.GetString() : null;
        Counter? counted = ev is null ? null : FindCounter(ev) ?? throw new FormatException($"nothing counts \"{ev}\"");
        Counter? per = null; double every = 1; double? most = null;
        if (e.TryGetProperty("per", out var pp))
        {
            string? of = pp.ValueKind == JsonValueKind.String ? pp.GetString() : pp.TryGetProperty("of", out var o) ? o.GetString() : null;
            if (pp.ValueKind == JsonValueKind.Object)
                foreach (var property in pp.EnumerateObject())
                    if (property.Name is not ("of" or "every" or "max")) throw new FormatException($"a \"per\" has no \"{property.Name}\"");
            per = FindCounter(of ?? throw new FormatException("a \"per\" needs \"of\"")) ?? throw new FormatException($"nothing counts \"{of}\"");
            if (pp.ValueKind == JsonValueKind.Object && pp.TryGetProperty("every", out var ev2)) every = ev2.GetDouble();
            if (pp.ValueKind == JsonValueKind.Object && pp.TryGetProperty("max", out var mx)) most = mx.GetDouble();
            if (every <= 0) throw new FormatException("\"every\" must be above 0");
        }
        if ((own ? 1 : 0) + (stat is not null ? 1 : 0) + (value is not null ? 1 : 0) + (data is not null ? 1 : 0) + (ev is not null ? 1 : 0) != 1)
            throw new FormatException("a value needs exactly one of \"fixed\", \"from\", \"stat\", \"data\" and \"event\"");
        uint key = 0;
        if (stat is not null && Program.Stats.Key(stat) is not uint known) throw new FormatException($"unknown stat \"{stat}\"");
        else if (stat is not null) key = Program.Stats.Key(stat)!.Value;
        bool withSkill = e.TryGetProperty("skill", out var adds) && adds.GetBoolean();
        if (withSkill && !own) throw new FormatException("\"skill\" adds the event's skill to a value from the rule's own stat (\"from\":\"stat\")");
        return new(value ?? 0, stat, own, Number("scale") ?? 1, Number("fallback") ?? 0, Number("min"), Number("max")) { Data = data, StatKey = key, WithSkill = withSkill, Count = counted, Per = per, PerEvery = every, PerMost = most };
    }

    /// <summary>Works out the actor's live rules from its stats, and from the stats of its carriers
    /// (<paramref name="sources"/>) for the rules that name one. Called where the player stats are built.</summary>
    public static void Configure(Player player, Func<uint, int> get, IReadOnlyList<Source>? sources = null,
        Func<uint, bool>? skillHasStat = null)
    {
        var table = Current();
        List<LiveRule>?[]? lists = null;
        void Add(Rule rule, int own, Source? source, int[]? terms = null, bool fromSkill = false)
        {
            // A carrier's own stats come first for a value that names a stat; the actor's are behind them.
            Func<uint, int> read = source is null ? get : key => source.Get(key) is var held and not 0 ? held : get(key);
            double chance = terms is null ? rule.Chance.Resolve(own, read, source?.Data, player) : 100;
            if (chance <= 0 && !fromSkill) return;
            foreach (var need in rule.Needs)
                if (read(need.Key) is var has && (has < need.Min?.Resolve(own, read, source?.Data, player) || has > need.Max?.Resolve(own, read, source?.Data, player))) return;
            double[]? bounds = null, counted = null;
            if (rule.Checks.Any(c => c.Counts))
            {
                bounds = new double[rule.Checks.Length * 2];
                counted = new double[rule.Checks.Length];
                for (int i = 0; i < rule.Checks.Length; i++)
                {
                    bounds[2 * i] = rule.Checks[i].AtLeast?.Resolve(own, read, source?.Data, player) ?? double.NegativeInfinity;
                    bounds[2 * i + 1] = rule.Checks[i].AtMost?.Resolve(own, read, source?.Data, player) ?? double.PositiveInfinity;
                    counted[i] = rule.Checks[i].Counts && FindCounter(rule.Checks[i].Fact) is { Build: { } build } ? build(player, read) : double.NaN;
                }
            }
            var effects = new LiveEffect[rule.Do.Length];
            for (int i = 0; i < effects.Length; i++)
            {
                var spec = rule.Do[i];
                var numbers = new double[spec.Values.Length];
                for (int n = 0; n < numbers.Length; n++) numbers[n] = spec.Values[n].Resolve(own, read, source?.Data, player);
                effects[i] = new(spec.Kind, numbers, spec.Names, spec.Data)
                {
                    AtFire = spec.Values.Any(v => v.AtFire) ? spec.Values : null,
                    Delay = Math.Max(0, spec.Delay?.Resolve(own, read, source?.Data, player) ?? 0),
                    RepeatSeconds = Math.Max(0, spec.RepeatSeconds?.Resolve(own, read, source?.Data, player) ?? 0),
                    RepeatCount = Math.Max(0, (int)Math.Round(spec.RepeatCount?.Resolve(own, read, source?.Data, player) ?? 0)),
                };
            }
            var liveRule = new LiveRule(rule, chance, rule.Cooldown?.Resolve(own, read, source?.Data, player) ?? 0, effects, source,
                (int)Math.Round(rule.Uses?.Resolve(own, read, source?.Data, player) ?? 1)) { Terms = terms, Bounds = bounds, Counted = counted };
            if (rule.When == What.Worn && rule.Checks.Length > 0 && !Passes(liveRule, WornCheck, player)) return;
            lists ??= new List<LiveRule>?[WhatNames.Length];
            (lists[(int)rule.When] ??= []).Add(liveRule);
        }
        foreach (var rule in table.Rules)
        {
            if (rule.Always || rule.Carrier == Game.CurrencyCarrier)
            {
                Add(rule, 1, null);
            }
            else if (rule.Sum is { } sum)
            {
                // Live while any of its stats is there (or on an equipped skill for SumWithSkill); each term keeps the actor's own value.
                var held = new int[sum.Length];
                bool any = false;
                for (int i = 0; i < sum.Length; i++) any |= (held[i] = get(sum[i].Key)) != 0;
                if (any) Add(rule, held[0], null, held);
                else if (rule.SumWithSkill && skillHasStat is not null && sum.Any(t => skillHasStat(t.Key)))
                    Add(rule, 0, null, held, fromSkill: true);
            }
            else if (rule.Carrier is null)
            {
                if (get(rule.Key) is var own and not 0) Add(rule, own, null);
                else if (rule.Chance.WithSkill && skillHasStat is not null && skillHasStat(rule.Key))
                    Add(rule, 0, null, fromSkill: true);
            }
            else if (sources is not null)
                foreach (var source in sources)
                    if (source.Carrier == rule.Carrier && (rule.Only is null || rule.Only == source.Name)
                        && (source.Standing || rule.When != What.Worn && !rule.Standing))
                    {
                        if (rule.SourceKey is not null)
                        {
                            if (string.Equals(source.Name, rule.SourceKey, StringComparison.OrdinalIgnoreCase))
                                Add(rule, 1, source);
                        }
                        else if (source.Get(rule.Key) is var held and not 0) Add(rule, held, source);
                    }
        }
        // No live rule and nothing kept from before: cache EmptyLive so Listens/Run stay O(1) without allocating.
        bool hadExisting = Lives.TryGetValue(player, out var existing);
        if (lists is null && (!hadExisting || ReferenceEquals(existing, EmptyLive)))
        {
            if (!hadExisting) Lives.AddOrUpdate(player, EmptyLive);
            return;
        }
        var live = existing;
        if (live is null || ReferenceEquals(live, EmptyLive))
        {
            live = new();
            Lives.AddOrUpdate(player, live);
        }
        var byWhat = lists is null ? NoRules : [.. lists.Select(l => l?.ToArray() ?? [])];
        Volatile.Write(ref live.ByWhat, byWhat);
        // The "worn" rules: one that is new starts its effects, one that is gone leaves the set and its effects see
        // that at their next step. A rule that stays is not started again.
        var worn = byWhat[(int)What.Worn];
        var before = Volatile.Read(ref live.Standing);
        if (worn.Length == 0 && before.Count == 0) return;
        var now = new HashSet<(Rule, object?)>(worn.Select(r => (r.Rule, r.Source?.Key)));
        Volatile.Write(ref live.Standing, now);
        foreach (var rule in worn)
        {
            var key = (rule.Rule, rule.Source?.Key);
            if (before.Contains(key)) continue;
            bool On() => !player.Closed && !player.LeavingArea && Volatile.Read(ref live.Standing).Contains(key);
            foreach (var effect in rule.Do)
            {
                if (effect.RepeatSeconds > 0 || effect.Delay > 0)
                {
                    var capturedEffect = effect;
                    var capturedRule = rule;
                    Game.ScheduleRuleTimerLocked(player, capturedEffect.Delay, capturedEffect.RepeatSeconds, capturedEffect.RepeatCount, On,
                        at => new Fire(player, WornCheck, at, capturedEffect.Kind, capturedEffect.Values, capturedEffect.Names, capturedEffect.Data)
                            { Source = capturedRule.Source, Stat = capturedRule.Rule.Key },
                        Game.ProjectileWorldTime(player));
                }
                else
                    effect.Kind.Stand?.Invoke(new(player, effect.Kind, effect.Values, effect.Names, effect.Data, rule.Source, On) { Stat = rule.Rule.Key });
            }
        }
        // A rule that is gone took stats with it, perhaps: the sources are read again.
        if (before.Any(key => !now.Contains(key))) Game.MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static Live? EnsureConfigured(Player player)
    {
        if (Lives.TryGetValue(player, out var live)) return live;
        Lives.AddOrUpdate(player, EmptyLive);
        var stats = Game.CharacterPlayerStats(player);
        Configure(player, key => stats.GetValueOrDefault(key), Game.RuleSources(player), Game.SkillHasChanceStatFor(player));
        return Lives.TryGetValue(player, out live) ? live : null;
    }

    /// <summary>Whether the actor has a live rule for this event: what a per-hit caller asks before it builds one.</summary>
    public static bool Listens(Player player, What what) =>
        EnsureConfigured(player) is { } live && Volatile.Read(ref live.ByWhat)[(int)what].Length > 0;

    sealed record WornCheckEvent : CombatEvent;
    static readonly WornCheckEvent WornCheck = new();

    /// <summary>Runs the actor's live rules for a combat event of its side. A hit is <see cref="HitLanded"/>, raised
    /// where every hit passes; the charge system's own hit record (ChargeEvent.Hit) is not an event here.</summary>
    public static void Run(Player player, CombatEvent e)
    {
        if (EnsureConfigured(player) is not { } live) return;
        // What.Worn (6) is no event: nothing maps to it here.
        int what = e switch
        {
            HitLanded => 0, ChargeEvent.Kill => 1, ChargeEvent.WhenHit => 2, ChargeEvent.Block => 3,
            ChargeEvent.Stun => 4, ChargeEvent.SkillUse => 5, ChargeEvent.Hit => 7, ChargeEvent.FlaskUse => 8,
            ChargeEvent.Inflict => 9, ItemUseEvent => 10, AreaEnterEvent => 11, AreaMadeEvent => 12,
            CustomRuleEvent => 13, DeathRuleEvent => 14, _ => -1,
        };
        if (what < 0) return;
        var rules = Volatile.Read(ref live.ByWhat)[what];
        if (rules.Length == 0) return;
        double now = Game.AreaTime(player);
        foreach (var rule in rules)
        {
            if (rule.Rule.Who is { } who && who != e.Who) continue;
            // A minion acts on its own stats: "anyone's" means the character and what it places (totems, traps, mines),
            // whose hits use the character's stats. A rule is for minions only when it names them.
            if (rule.Rule.Who is null && e.Who == CombatActors.Minion) continue;
            // A flask's own line fires for that flask's use, not for another flask's.
            if (e is ChargeEvent.FlaskUse used && rule.Source is { ItemId: not 0 } carrier && carrier.ItemId != used.ItemId) continue;
            // A currency rule fires only when that currency item was used.
            if (rule.Rule.Carrier == Game.CurrencyCarrier && (e is not ItemUseEvent itemUse || !Game.MatchesCurrency(itemUse, rule.Rule.SourceKey))) continue;
            if (e is CustomRuleEvent custom && rule.Rule.EventName is { } wanted && !wanted.Equals(custom.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (e is DeathRuleEvent death && rule.Rule.DeathWhose is { } whose && !whose.Equals(death.Whose, StringComparison.OrdinalIgnoreCase)) continue;
            if (rule.Rule.Chains && e.Depth > rule.Rule.MaxDepth && LoopGuard) continue;
            if (!Passes(rule, e, player)) continue;
            double chance;
            if (rule.Terms is { } held) chance = SummedChance(rule.Rule, held, e, player);
            else
            {
                double baseChance = e is HitLanded { PlayerStats: { } hitStats }
                    && rule.Rule.Carrier is null && rule.Rule.Chance.OwnStat
                    && rule.Rule.Chance.Count is null && rule.Rule.Chance.Per is null
                    ? rule.Rule.Chance.Resolve(hitStats.GetValueOrDefault(rule.Rule.Key), key => hitStats.GetValueOrDefault(key), null, player)
                    : rule.Chance;
                chance = rule.Rule.Chance.WithSkill ? baseChance + SkillStat(e, rule.Rule.Key) : baseChance;
            }
            if (rule.Rule.Chance.AtFire) chance = rule.Rule.Chance.ForEvent(chance, n => CountNow(n, e, player));
            if (chance * ChanceScale < 100 && Game.AreaRng(player).NextDouble() * 100 >= chance * ChanceScale) continue;
            if (rule.Cooldown > 0 || rule.Rule.HasUsesLimit)
                lock (live)
                    if (!live.TakeUse(rule, now)) continue;
            foreach (var effect in rule.Do)
            {
                var values = effect.Values;
                if (effect.AtFire is { } written)
                {
                    values = (double[])values.Clone();
                    for (int n = 0; n < values.Length; n++)
                        if (written[n].AtFire) values[n] = written[n].ForEvent(values[n], name => CountNow(name, e, player));
                }
                var fire = new Fire(player, e, now, effect.Kind, values, effect.Names, effect.Data) { Source = rule.Source, Stat = rule.Rule.Key };
                if (effect.Delay > 0)
                {
                    var capturedFire = fire;
                    Game.ScheduleRuleTimerLocked(player, effect.Delay, effect.RepeatSeconds, effect.RepeatCount, null,
                        at => capturedFire with { Now = at }, Game.ProjectileWorldTime(player));
                    continue;
                }
                bool goesOn = true;
                try
                {
                    if (effect.Kind.Pays is { } pays) goesOn = pays(fire);
                    else effect.Kind.Run(fire);
                }
                catch (Exception ex) { Console.WriteLine($"[rules] {rule.Rule.Stat}: the effect {effect.Kind.Name} failed: {ex.Message}"); }
                if (!goesOn) break;
                if (effect.RepeatSeconds > 0 && effect.RepeatCount > 1)
                {
                    var capturedFire = fire;
                    Game.ScheduleRuleTimerLocked(player, effect.RepeatSeconds, effect.RepeatSeconds, effect.RepeatCount - 1, null,
                        at => capturedFire with { Now = at }, Game.ProjectileWorldTime(player));
                }
            }
            if (Fired.Any)
            {
                string text = $"{(rule.Source is { } from ? from.Label + ": " : "")}{rule.Rule.Stat} on {WhatNames[what]}: {Describe(rule)}";
                foreach (var (owner, run) in Fired.Subscribers(player))
                    try { run(player, text); }
                    catch (Exception ex) { Console.WriteLine($"[events] {owner}: EffectRules.Fired failed: {ex.Message}"); }
            }
        }
    }

    // A summed chance for this event: every term whose fact the event has, the actor's own value and the skill's.
    static double SummedChance(Rule rule, int[] held, CombatEvent e, Player player)
    {
        long chance = 0;
        var terms = rule.Sum!;
        for (int i = 0; i < terms.Length; i++)
        {
            if (terms[i].Fact is { } fact && Fact(fact, e, player) == terms[i].Not) continue;
            chance += held[i] + (rule.SumWithSkill ? SkillStat(e, terms[i].Key) : 0);
        }
        return chance;
    }

    // What the event's own skill has of a stat (its supports' included), for a chance that adds it.
    static int SkillStat(CombatEvent e, uint stat) => e switch
    {
        ChargeEvent.Hit h => h.Skill?.Invoke(stat) ?? 0,
        ChargeEvent.Kill k => k.Skill?.Invoke(stat) ?? 0,
        ChargeEvent.Stun s => s.Skill?.Invoke(stat) ?? 0,
        HitLanded h => h.SkillStats?.GetValueOrDefault(stat) ?? 0,
        _ => 0,
    };

    // Any group whose checks all hold (the checks are kept in group order).
    static bool Passes(LiveRule live, CombatEvent e, Player player)
    {
        var checks = live.Rule.Checks;
        if (checks.Length == 0) return true;
        int i = 0;
        while (i < checks.Length)
        {
            int group = checks[i].Group;
            bool all = true;
            for (; i < checks.Length && checks[i].Group == group; i++)
                if (all && !Holds(live, i, e, player)) all = false;
            if (all) return true;
        }
        return false;
    }

    static bool Holds(LiveRule live, int i, CombatEvent e, Player player)
    {
        var check = live.Rule.Checks[i];
        if (!check.Counts) return Fact(check.Fact, e, player, live.Source) != check.Not;
        double n = Number(live, i, e, player);
        bool within = n >= live.Bounds![2 * i] && n <= live.Bounds[2 * i + 1];
        return within != check.Not;
    }

    // A check's number: a live count now, or a build-time one worked out with the rule (LiveRule.Counted).
    static double Number(LiveRule live, int i, CombatEvent e, Player player) =>
        live.Counted is { } counted && !double.IsNaN(counted[i]) ? counted[i] : CountNow(live.Rule.Checks[i].Fact, e, player);

    // A hit's facts about the monster are read from the monster when a rule asks (the hit is raised inside the
    // Monsters lock): nothing is worked out for a hit no rule checks.
    static bool Fact(string fact, CombatEvent e, Player player, Source? source = null)
    {
        if (CustomConditions.TryGetValue(fact, out var custom)) return custom(player, e, source);
        switch (fact)
        {
            case "low_life": return Game.PlayerIsLowLife(player);
            case "full_life": return Game.PlayerIsFullLife(player);
            case "was_not_chilled_before":
                return e switch
                {
                    ChargeEvent.Inflict inf => inf.WasNotChilledBefore,
                    HitLanded { Monster: { } hm } hl => hm.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, hl.At ?? Game.ProjectileWorldTime(player)) <= 0,
                    _ => false,
                };
        }
        if (fact.StartsWith("area_is:", StringComparison.Ordinal))
            return Game.AreaMatchesKind(player, e, fact[8..]);
        if (fact.StartsWith("during_flask:", StringComparison.Ordinal))
            return Game.PlayerDuringFlask(player, fact[13..], source);
        if (fact.StartsWith("has_buff:", StringComparison.Ordinal))
            return Game.PlayerHasBuff(player, fact[9..]);
        if (fact.StartsWith("item_is:", StringComparison.Ordinal))
            return Game.ItemMatchesCheck(player, source, e, fact[8..]);
        if (fact.StartsWith("worn_slot:", StringComparison.Ordinal))
            return Game.MatchesWornSlot(player, source, fact[10..]);
        if (fact.StartsWith("enemy_immune:", StringComparison.Ordinal))
            return Game.MonsterIsImmune(e.Monster, fact[13..]);
        if (fact.StartsWith("enemy_avoids:", StringComparison.Ordinal))
            return Game.MonsterAvoids(player, e.Monster, fact[13..]);
        if (fact.StartsWith("recently:", StringComparison.Ordinal))
            return Game.PlayerRecentEvent(player, fact[9..]);

        return (fact, e) switch
        {
            ("utility" or "life" or "mana" or "hybrid", ChargeEvent.FlaskUse used) => used.Kind == fact,
            // The character's own weapons, for a rule that asks ("while holding a Shield", "with Wands").
            ("shield", _) => Game.WeaponProfileFor(player).Shield,
            ("dual_wield", _) => Game.WeaponProfileFor(player).DualWield,
            ("wand", _) => Game.WeaponProfileFor(player).Wand,
            ("claw_or_dagger", _) => Game.WeaponProfileFor(player) is { Claw: true } or { Dagger: true },
            // The hit as the charge system counts it carries its facts.
            ("critical", ChargeEvent.Hit h) => h.Critical,
            ("spell", ChargeEvent.Hit h) => h.Spell,
            ("attack", ChargeEvent.Hit h) => !h.Spell,
            ("melee", ChargeEvent.Hit h) => h.Melee ?? (!h.Spell && Game.WeaponProfileFor(player) is { Bow: false, Wand: false }),
            ("killed", ChargeEvent.Hit h) => h.Killed,
            ("primary", ChargeEvent.Hit h) => h.Primary,
            ("frozen", ChargeEvent.Hit h) => h.Frozen,
            ("bleeding", ChargeEvent.Hit h) => h.Bleeding,
            ("marked", ChargeEvent.Hit h) => h.Marked,
            ("self_bleeding", ChargeEvent.Hit h) => h.SelfBleeding,
            ("self_poisoned", ChargeEvent.Hit h) => h.SelfPoisoned,
            (_, ChargeEvent.Hit h) => Rarity(fact, h.Rarity),
            ("five_poisons", ChargeEvent.Kill k) => k.Poisons >= 5,
            ("chilled", ChargeEvent.Kill k) => k.Chilled || (k.Monster is { } cm && cm.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, Game.ProjectileWorldTime(player)) > 0),
            ("shocked", ChargeEvent.Kill k) => k.Shocked || (k.Monster is { } sm && sm.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, Game.ProjectileWorldTime(player)) > 0),
            ("cursed", ChargeEvent.Kill k) => k.Cursed || (k.Monster is { } kcm && Game.CursedNow(kcm, Game.ProjectileWorldTime(player))),
            ("critical", HitLanded h) => h.Critical,
            ("critical", ChargeEvent.WhenHit w) => w.Critical,
            ("spell", ChargeEvent.WhenHit w) => w.Spell,
            ("attack", ChargeEvent.WhenHit w) => !w.Spell,
            ("suppressed", ChargeEvent.WhenHit w) => w.Suppressed,
            ("melee", ChargeEvent.Inflict i) => i.Melee,
            ("spell", ChargeEvent.Inflict i) => i.Spell,
            ("attack", ChargeEvent.Inflict i) => !i.Spell,
            ("ignite" or "chill" or "freeze" or "shock" or "bleed" or "poison" or "knockback", ChargeEvent.Inflict i) => i.What == fact,
            // The monster's state once the ailment is on it ("when you Shock a Chilled Enemy", "Non-Chilled Enemies you
            // Bleed"): the event is raised where the ailment lands.
            ("chilled", ChargeEvent.Inflict { Monster: { } im }) => im.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, Game.ProjectileWorldTime(player)) > 0,
            ("shocked", ChargeEvent.Inflict { Monster: { } im }) => im.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, Game.ProjectileWorldTime(player)) > 0,
            ("frozen", ChargeEvent.Inflict { Monster: { } im }) => Game.MonsterFrozenNow(player, im),
            ("ignited", ChargeEvent.Inflict { Monster: { } im }) => im.Ignites.Burning,
            ("bleeding", ChargeEvent.Inflict { Monster: { } im }) => im.Bleeds.Burning,
            ("poisoned", ChargeEvent.Inflict { Monster: { } im }) => im.Poisons.Stacks(Game.ProjectileWorldTime(player)) > 0,
            (_, ChargeEvent.Inflict { Monster: { } inflicted }) => Rarity(fact, inflicted.Rarity),
            ("spell", HitLanded h) => h.Spell,
            ("spell", ChargeEvent.Block b) => b.Spell,
            ("attack", HitLanded h) => !h.Spell,
            ("attack", ChargeEvent.Block b) => !b.Spell,
            ("killed", HitLanded h) => h.Killed,
            ("frozen", HitLanded { Monster: { } m }) => Game.MonsterFrozenNow(player, m),
            ("frozen", ChargeEvent.Kill k) => k.Frozen,
            ("bleeding", HitLanded { Monster: { } m }) => m.Bleeds.Burning,
            ("ignited", HitLanded { Monster: { } m }) => m.Ignites.Burning,
            // A kill is read after the death, which ends the monster's ignites and bleeds: they keep that it died with one.
            ("ignited", ChargeEvent.Kill { Monster: { } m }) => DiedWith(player, m.Ignites),
            ("bleeding", ChargeEvent.Kill { Monster: { } m }) => DiedWith(player, m.Bleeds),
            ("marked", HitLanded { Monster: { } m }) => Game.MarkedBy(player, m),
            // The monster's state as the hit found it (the event is raised before the hit's own ailments and debuffs).
            // Read at the hit's own time where its site gave one.
            ("poisoned", HitLanded { Monster: { } m } h) => m.Poisons.Stacks(h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("chilled", HitLanded { Monster: { } m } h) => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("shocked", HitLanded { Monster: { } m } h) => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("blinded", HitLanded h) => h.MonsterId != 0 && Game.Blinded(player, h.MonsterId, h.At ?? Game.ProjectileWorldTime(player)),
            ("cursed", HitLanded { Monster: { } m } h) => Game.CursedNow(m, h.At ?? Game.ProjectileWorldTime(player)),
            ("enemy_full_life", HitLanded { Monster: { } m }) => m.MaxLife > 0 && m.Life >= m.MaxLife,
            ("has_mark", HitLanded) => Game.HasMarkedEnemy(player),
            ("poisoned", ChargeEvent.Kill k) => k.Poisons > 0,
            ("melee", ChargeEvent.Stun s) => s.Melee,
            ("melee", ChargeEvent { MeleeAttacker: var meleeAttacker } and (ChargeEvent.WhenHit or ChargeEvent.Block)) => meleeAttacker,
            ("melee", HitLanded h) => Game.MeleeHit(player, h),
            ("bow", HitLanded h) => !h.Spell && Game.BowWorn(player),
            // The hit's own damage by type, after the monster's mitigation ("on Hit with Fire Damage").
            ("deals_fire", HitLanded h) => h.Damage is { } dealt && dealt[GameServer.Core.World.DamageType.Fire].Max > 0,
            ("deals_cold", HitLanded h) => h.Damage is { } dealt && dealt[GameServer.Core.World.DamageType.Cold].Max > 0,
            ("deals_lightning", HitLanded h) => h.Damage is { } dealt && dealt[GameServer.Core.World.DamageType.Lightning].Max > 0,
            ("vaal", ChargeEvent.SkillUse u) => u.Vaal,
            (_, ChargeEvent.SkillUse { Effect: >= 0 } u) when fact is not ("curse" or "trap") => UseFact(fact, u.Effect, player),
            ("curse", ChargeEvent.SkillUse u) => u.Curse,
            ("trap", ChargeEvent.SkillUse u) => u.Trap,
            (_, HitLanded { Monster: { } m }) => Rarity(fact, m.Rarity),
            (_, ChargeEvent.Kill k) => Rarity(fact, k.Rarity),
            // The attacker's rarity, for a monster's hit that reached the actor.
            (_, ChargeEvent.WhenHit { Monster: { } by }) => Rarity(fact, by.Rarity),
            (_, ChargeEvent.Block { Monster: { } by }) => Rarity(fact, by.Rarity),
            (_, DeathRuleEvent { DeadMonster: { } dm }) => Rarity(fact, dm.Rarity),
            _ => false,
        };
    }

    // What kind of skill was used: the catalog's own skill types.
    static bool UseFact(string fact, int effect, Player player)
    {
        var skills = Game.SkillsFor(player);
        return fact switch
        {
            "attack" => skills.IsAttack(effect),
            "spell" => skills.IsSpell(effect),
            "melee" => skills.IsMelee(effect),
            "bow" => skills.IsAttack(effect) && Game.BowWorn(player),
            "travel" => skills.IsTravel(effect),
            "movement" => skills.IsMovement(effect),
            "warcry" => skills.IsWarcry(effect),
            "strike" => skills.IsStrike(effect),
            "slam" => skills.HasType(effect, "Slam"),
            "channelled" => skills.IsChannelled(effect),
            "brand" => skills.IsBrand(effect),
            "aura" => skills.IsAura(effect),
            "guard" => skills.IsGuard(effect),
            _ => false,
        };
    }

    static bool DiedWith(Player player, MonsterIgnites burns)
    {
        return burns.Burning || burns.DiedBurning;
    }

    static bool Rarity(string fact, GameServer.Core.Protocol.Instance.MonsterRarity rarity) => fact switch
    {
        "normal" => rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Normal,
        "magic" => rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Magic,
        "rare" => rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Rare,
        "unique" => rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Unique,
        "rare_or_unique" => rarity is GameServer.Core.Protocol.Instance.MonsterRarity.Rare or GameServer.Core.Protocol.Instance.MonsterRarity.Unique,
        _ => false,
    };

    static string Describe(LiveRule rule) =>
        (rule.Rule.Who == CombatActors.Self ? "" : $"by {rule.Rule.Who ?? "anyone"}, ")
        + (rule.Chance < 100 ? $"{rule.Chance:0.##}% chance, " : "")
        + (rule.Cooldown > 0 ? $"cooldown {rule.Cooldown:0.###} s{(rule.Uses > 1 ? $" x {rule.Uses} uses" : "")}, " : "")
        + string.Join(" + ", rule.Do.Select(d => d.Kind.Name
            + string.Concat(d.Kind.Names.Select((n, i) => $" {n}={d.Names[i]}"))
            + (d.Data is { } data ? $" {data}" : "")
            + string.Concat(d.Kind.Values.Select((n, i) => $" {n}={d.Values[i]:0.###}"))));

    /// <summary>The actor's live rules as text, one line each: for tools that show them.</summary>
    public static IReadOnlyList<string> Describe(Player player)
    {
        if (!Lives.TryGetValue(player, out var live)) return [];
        var lines = new List<string>();
        var byWhat = Volatile.Read(ref live.ByWhat);
        for (int what = 0; what < byWhat.Length; what++)
            foreach (var rule in byWhat[what])
                lines.Add($"{(rule.Source is { } from ? from.Label + ": " : "")}{rule.Rule.Stat} on {WhatNames[what]}"
                    + (rule.Rule.Checks.Length > 0 ? $" if {string.Join(" or ", rule.Rule.Checks.GroupBy(c => c.Group).Select(g => string.Join(" and ", g.Select(CheckText))))}" : "")
                    + $": {Describe(rule)}");
        return lines;
    }

    static string CheckText(Check c) => (c.Not ? "not " : "") + c.Fact
        + (c.AtLeast is { } low ? $" >= {low}" : "") + (c.AtMost is { } high ? $" <= {high}" : "");

    /// <summary>How many rules are loaded and how many effect kinds there are.</summary>
    public static (int Rules, int Kinds) Counts() { var table = Current(); lock (Gate) return (table.Rules.Length, Kinds.Count); }
}
