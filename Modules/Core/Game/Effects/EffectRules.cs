using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using GameServer.Storage;

/// <summary>
/// Unified single-engine effect rules: every rule lives in world.db's <c>fx_rules</c> tables (plus mod rules/overrides),
/// compiled once per game-data snapshot cleanly into typed fast-paths (charges, kill recovery, onslaught, marks, block
/// triggers), periodic timers, area grants, monster rules, and general event/standing rules.
/// </summary>
public static partial class EffectRules
{
    public enum What { Hit, Kill, WhenHit, Block, Stun, SkillUse, Worn, SkillHit, FlaskUse, Inflict, AreaEnter, AreaMade, Custom, Death, KillAfterRecovery, Interval }
    static readonly string[] WhatNames = ["hit", "kill", "when_hit", "block", "stun", "skill_use", "worn", "skill_hit", "flask_use", "inflict", "area_enter", "area_made", "custom", "death", "kill_after_recovery", "interval"];

    /// <summary>The loop guard: an effect kind that can cause events of its own (<see cref="Kind.Chains"/>: a released
    /// skill) does not run for an event deeper than its rule allows ("depth" on the row, 0 unless it says otherwise:
    /// a triggered skill does not trigger another). Off: every event fires, whatever caused it.</summary>
    public static volatile bool LoopGuard = true;

    /// <summary>Every rule's chance is multiplied by this (1 = as its row says): a test turns rare triggers up.</summary>
    public static double ChanceScale = 1;

    /// <summary>A rule fired (its roll passed): for tools that show it. Text is built only while someone listens.</summary>
    public static readonly GameEvent<Action<Player, string>> Fired = new();

    /// <summary>Structured payload emitted after a rule fires its effects.</summary>
    public sealed record RuleTriggeredEvent(Player Player, string Stat, uint StatKey, string Trigger, CombatEvent Event, double Now, Source? Source);

    /// <summary>Fired after an effect rule passes its conditions, rolls, and cooldown/use checks and runs its actions.</summary>
    public static readonly GameEvent<Action<RuleTriggeredEvent>> PostTrigger = new();

    /// <summary>Supplies additional carrier <see cref="Source"/> entries during <see cref="Configure"/>.</summary>
    public static readonly GameEvent<Func<Player, IEnumerable<Source>>> SourceProviders = new();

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

        /// <summary>True when this value can be resolved at build time.</summary>
        public bool CanResolveAtBuild => (Count is null || Count.CanBuild) && (Per is null || Per.CanBuild);

        /// <summary>The value for one event: <paramref name="resolved"/> is what <see cref="Resolve"/> gave for the
        /// actor; <paramref name="count"/> reads a live count.</summary>
        public double ForEvent(double resolved, Func<string, double> count)
            => ForEvent(resolved, Count is { IsLive: true } c ? count(c.Name) : null,
                Per is { IsLive: true } p ? count(p.Name) : null);

        internal double ForEvent(double resolved, Player player, CombatEvent e, Source? source = null) =>
            ForEvent(resolved,
                Count is { IsLive: true } c ? (c.LiveWithSource is { } ls ? ls(player, e, source) : c.Live!(player, e)) : null,
                Per is { IsLive: true } p ? (p.LiveWithSource is { } ps ? ps(player, e, source) : p.Live!(player, e)) : null);

        double ForEvent(double resolved, double? count, double? per)
        {
            double value = count is double raw
                ? (raw == 0 ? Fallback : raw * Scale) * (Per is { IsLive: false } ? resolved : 1)
                : resolved;
            if (per is double steps) value *= Steps(steps);
            if (Min is double min) value = Math.Max(min, value);
            if (Max is double max) value = Math.Min(max, value);
            return value;
        }

        public double Resolve(int own, Func<uint, int> get, IReadOnlyDictionary<string, double>? data = null, Player? player = null)
        {
            if (Count?.IsLive == true)
                return Per is { IsLive: false } p && p.TryBuild(player, get, out double builtPer) ? Steps(builtPer) : 1;
            double value = Fixed;
            if (Count is not null && Count.TryBuild(player, get, out double counted))
                value = counted == 0 ? Fallback : counted * Scale;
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
            if (Per is not null && Per.TryBuild(player, get, out double perBuilt)) value *= Steps(perBuilt);
            if (Min is double min) value = Math.Max(min, value);
            if (Max is double max) value = Math.Min(max, value);
            return value;
        }

        public override string ToString() => (Count is not null ? Scaled($"the count {Count.Name}") : Data is not null ? Scaled($"the carrier's {Data}")
            : OwnStat ? Scaled("the stat") : Stat is not null ? Scaled(Stat) : $"{Fixed:0.###}") + (Per is not null ? $" per {(PerEvery == 1 ? "" : $"{PerEvery:0.###} ")}{Per.Name}{(PerMost is double most ? $" (at most {most:0.###})" : "")}" : "");
        string Scaled(string from) => (Scale == 1 ? from : $"{from} x {Scale:0.######}") + (Fallback != 0 ? $" (else {Fallback:0.###})" : "");
    }

    internal enum FactKind : byte
    {
        Dynamic,
        LowLife, FullLife, AllEquippedElder, WasNotChilledBefore,
        AreaIs, DuringFlask, HasBuff, ItemIs, WornSlot, SourceIs, SelfState, EnemyImmune, EnemyAvoids, Recently,
    }

    static (FactKind Kind, string? Arg) CompileFact(string fact) => fact switch
    {
        "low_life" => (FactKind.LowLife, null),
        "full_life" => (FactKind.FullLife, null),
        "all_equipped_elder" => (FactKind.AllEquippedElder, null),
        "was_not_chilled_before" => (FactKind.WasNotChilledBefore, null),
        _ when fact.StartsWith("area_is:", StringComparison.Ordinal) => (FactKind.AreaIs, fact[8..]),
        _ when fact.StartsWith("during_flask:", StringComparison.Ordinal) => (FactKind.DuringFlask, fact[13..]),
        _ when fact.StartsWith("has_buff:", StringComparison.Ordinal) => (FactKind.HasBuff, fact[9..]),
        _ when fact.StartsWith("item_is:", StringComparison.Ordinal) => (FactKind.ItemIs, fact[8..]),
        _ when fact.StartsWith("worn_slot:", StringComparison.Ordinal) => (FactKind.WornSlot, fact[10..]),
        _ when fact.StartsWith("source_is:", StringComparison.Ordinal) => (FactKind.SourceIs, fact[10..]),
        _ when fact.StartsWith("self_", StringComparison.Ordinal) => (FactKind.SelfState, fact[5..]),
        _ when fact.StartsWith("enemy_immune:", StringComparison.Ordinal) => (FactKind.EnemyImmune, fact[13..]),
        _ when fact.StartsWith("enemy_avoids:", StringComparison.Ordinal) => (FactKind.EnemyAvoids, fact[13..]),
        _ when fact.StartsWith("recently:", StringComparison.Ordinal) => (FactKind.Recently, fact[9..]),
        _ => (FactKind.Dynamic, null),
    };

    /// <summary>One check of a rule: a fact of the event, or a number of the event held against bounds ("at_least",
    /// "at_most": values, worked out for the actor with the rule's other numbers). Checks of one group must all hold;
    /// the rule passes when any group does.</summary>
    public sealed record Check(string Fact, bool Not)
    {
        internal Func<Player, CombatEvent, Source?, bool>? Predicate { get; init; }
        internal Counter? Count { get; init; }
        internal FactKind Kind { get; init; }
        internal string? Arg { get; init; }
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
    internal readonly record struct RuleScope(string Owner, int Rank);

    /// <summary>Who: whose event fires the rule (CombatActors: "self" unless the row says otherwise); null for anyone's.
    /// Carrier: where the rule's stat is read. Null: the actor's own summed stats. Otherwise a kind of
    /// <see cref="Source"/> ("skill": each skill an item grants), and the rule is live once for each one that has it.</summary>
    public sealed record Rule(string Stat, int Ord, What When, string? Who, Check[] Checks, bool Any, Value Chance, Value? Cooldown, EffectSpec[] Do)
    {
        /// <summary>Draw Next(100) at every positive chance, even a guaranteed grant.</summary>
        public bool RollIntegerPercent { get; init; }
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
        /// <summary>The rule id in <c>fx_rules</c> / <c>fx_rules.json</c> when compiled from a row.</summary>
        public string? Id { get; init; }
        /// <summary>For <see cref="What.Death"/>: whose death (<c>self</c>, <c>minion</c>, <c>enemy_nearby</c>).</summary>
        public string? DeathWhose { get; init; }
        /// <summary>For <see cref="What.Interval"/>: timer period in seconds.</summary>
        public Value? Interval { get; init; }
        /// <summary>When loaded from a scoped overlay: owner &amp; host rank for per-player filtering.</summary>
        internal RuleScope? Scope { get; init; }
        /// <summary>Declaration index in Table.Rules to preserve exact rule evaluation order.</summary>
        internal int Index { get; init; }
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

    public sealed record Term(string Stat, uint Key, string? Fact, bool Not)
    {
        internal Func<Player, CombatEvent, Source?, bool>? Predicate { get; init; }
    }
    internal sealed record LiveEffect(Kind Kind, double[] Values, string?[] Names, object? Data)
    {
        // The row's values when one of them is read at fire time (Value.AtFire); null otherwise.
        public Value[]? AtFire { get; init; }
        public double Delay { get; init; }
        public double RepeatSeconds { get; init; }
        public int RepeatCount { get; init; }
    }
    public sealed record Need(string Stat, uint Key, Value? Min, Value? Max);
    internal sealed record LiveRule(Rule Rule, double Chance, double Cooldown, LiveEffect[] Do, Source? Source = null, int Uses = 1)
    {
        // The actor's own value of each term of a summed chance (Rule.Sum).
        public int[]? Terms { get; init; }
        // Each check's bounds for this actor (2 per check: at least, at most), for a rule with a numeric check.
        public double[]? Bounds { get; init; }
        // Each check's count when it is one worked out at the stat build (NaN: read when the rule fires).
        public double[]? Counted { get; init; }
        // Resolved timer interval (seconds) for What.Interval rules.
        public double IntervalSeconds { get; init; }
        internal IntervalEvent? CachedIntervalEvent { get; init; }
        internal int SourceSeq { get; init; }
    }
    internal sealed class Live(bool empty = false)
    {
        public readonly bool Empty = empty;
        public Table? Table;
        internal volatile Table? EmptyTable;
        public LiveRule[][] ByWhat = NoRules;
        public int ConfigureVersion;
        // A rule's cooldown uses: how many are held and when the next comes back.
        public Dictionary<(Rule Rule, object? Source), (int Held, double NextAt)>? Cooldowns;
        // The "worn" rules whose effects stand now, by rule and carrier. Replaced whole, read by each effect's On.
        public HashSet<(Rule Rule, object? Source)> Standing = [];

        // Returns whether a use is available at now without consuming it.
        public bool HasUse(LiveRule rule, double now)
        {
            var key = (rule.Rule, rule.Source?.Key);
            int uses = Math.Max(1, rule.Uses);
            var (held, nextAt) = Cooldowns is not null && Cooldowns.TryGetValue(key, out var state) ? state : (uses, 0d);
            held = Math.Min(held, uses);
            if (rule.Cooldown > 0)
                while (held < uses && now >= nextAt) { held++; nextAt += rule.Cooldown; }
            return held > 0;
        }

        // Takes one use at now, or says there is none. Uses come back one at a time, a cooldown apart (or never refill when cooldown is 0).
        public bool TakeUse(LiveRule rule, double now) => TryTakeUse(rule, now, out _, out _);

        public bool TryTakeUse(LiveRule rule, double now, out bool hadEntry, out (int Held, double NextAt) previous)
        {
            var key = (rule.Rule, rule.Source?.Key);
            int uses = Math.Max(1, rule.Uses);
            hadEntry = (Cooldowns ??= []).TryGetValue(key, out previous);
            var (held, nextAt) = hadEntry ? previous : (uses, 0d);
            held = Math.Min(held, uses);
            if (rule.Cooldown > 0)
                while (held < uses && now >= nextAt) { held++; nextAt += rule.Cooldown; }
            if (held == 0) { Cooldowns[key] = (held, nextAt); return false; }
            if (rule.Cooldown > 0 && held == uses) nextAt = now + rule.Cooldown;
            Cooldowns[key] = (held - 1, nextAt);
            return true;
        }

        public void RestoreUse(LiveRule rule, bool hadEntry, (int Held, double NextAt) previous)
        {
            if (Cooldowns is null) return;
            var key = (rule.Rule, rule.Source?.Key);
            if (hadEntry) Cooldowns[key] = previous;
            else Cooldowns.Remove(key);
        }
    }
    internal sealed record Table(int Revision, int OverlayVersion, Rule[] Rules, Dictionary<string, Rule[]> ByCarrier, HashSet<uint> SkillChanceStats)
    {
        public readonly int Identity = Interlocked.Increment(ref _nextTableIdentity);
        public readonly Live EmptyLive = new(empty: true);
        public Rule[] NonCarrierRules { get; init; } = [];
        public Dictionary<string, Rule[]> ByCarrierStatRules { get; init; } = [];
        public Dictionary<string, Dictionary<string, Rule[]>> ByCarrierSourceKey { get; init; } = [];
        public Dictionary<string, HashSet<string>?> CarrierSourceKeyFilter { get; init; } = [];
        public bool Global { get; init; }
        public int KindCount { get; init; }
        public ItemEffectRules Fast { get; init; } = null!;
        public Dictionary<string, Game.CountedCharge> Counted { get; init; } = [];
        public IReadOnlyList<ChargeGains.Periodic> Periodics { get; init; } = [];
        public FxRules.AreaGrant[] AreaGrants { get; init; } = [];
        public FxRules.MonsterRule[] MonsterRules { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxRuleRow> RawRows { get; init; } = [];
        public IReadOnlyList<GameDataStore.FxReadsAsRow> ReadsAs { get; init; } = [];
        public IReadOnlyList<GameDataStore.EffectSkillRow> EffectSkills { get; init; } = [];
        public IReadOnlyList<GameDataStore.EffectBuffRow> EffectBuffs { get; init; } = [];
        public IReadOnlyDictionary<string, Rule> ById { get; init; } = new Dictionary<string, Rule>(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, Rule> ByStat { get; init; } = new Dictionary<string, Rule>(StringComparer.Ordinal);
        public bool HasPhasingOnKillRule { get; init; }
        public bool HasAfterKillRules { get; } = Rules.Any(r => r.When == What.KillAfterRecovery);
        public bool HasIntervalRules { get; init; }
        public bool HasDuringFlaskWorn { get; init; }
        public bool HasAreaTargetGrants { get; init; }
        public IReadOnlySet<string> RememberedEvents { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    }

    internal static IReadOnlyList<GameDataStore.FxReadsAsRow> ReadsAsFor(LeagueRuntime? league) =>
        _scopedCount == 0 && _globalReadsAsOverlay == 0 ? GameData.FxReadsAs : Current(league).ReadsAs;
    internal static IReadOnlyList<GameDataStore.EffectSkillRow> EffectSkillsFor(LeagueRuntime? league) =>
        _scopedCount == 0 && _globalEffectSkillsOverlay == 0 ? GameData.EffectSkills : Current(league).EffectSkills;
    internal static IReadOnlyList<GameDataStore.EffectBuffRow> EffectBuffsFor(LeagueRuntime? league) =>
        _scopedCount == 0 && _globalEffectBuffsOverlay == 0 ? GameData.EffectBuffs : Current(league).EffectBuffs;

    internal static int CarrierRulesKey(Player player) => CurrentFor(player).Identity;

    /// <summary>Stats referenced by active rules that sum skill/support stats.</summary>
    internal static HashSet<uint> SkillChanceStatsFor(Player player) => CurrentFor(player).SkillChanceStats;
    internal static IReadOnlyDictionary<string, Game.CountedCharge> CountedFor(Player? player) => CurrentFor(player).Counted;
    internal static IReadOnlyList<ChargeGains.Periodic> PeriodicsFor(Player? player) => CurrentFor(player).Periodics;

    /// <summary>What areas give because of their own stats (FxRules.AreaGrants).</summary>
    public static IReadOnlyList<FxRules.AreaGrant> AreaGrants => Current().AreaGrants;
    internal static IReadOnlyList<FxRules.AreaGrant> AreaGrantsFor(LeagueRuntime? league) => Current(league).AreaGrants;
    internal static bool HasAreaTargetGrantsFor(Player? player) => Enabled && CurrentFor(player).HasAreaTargetGrants;

    /// <summary>Rules whose giver is a monster (kind "monster", or stat rules with who "monster").</summary>
    public static IReadOnlyList<FxRules.MonsterRule> MonsterRules => Current().MonsterRules;
    internal static FxRules.MonsterRule[] MonsterRulesFor(LeagueRuntime? league) => Current(league).MonsterRules;

    static readonly LiveRule[][] NoRules = [.. WhatNames.Select(_ => Array.Empty<LiveRule>())];
    static int _nextTableIdentity;
    [ThreadStatic] static HashSet<Player>? _configuring;
    static readonly Store<Player, Live> Lives = new();
    sealed record EquippedRules(PlayerInventories Items, long Changes);
    static readonly RuleTable<Player, EquippedRules> ConfiguredEquipment = new();
    static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal);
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
        [What.AreaEnter] = ["shield", "dual_wield", "wand", "claw_or_dagger"],
        [What.AreaMade] = [],
        [What.Custom] = [],
        [What.Death] = ["normal", "magic", "rare", "unique", "rare_or_unique"],
        [What.Interval] = ["shield", "dual_wield", "wand", "claw_or_dagger"],
    };

    static bool IsValidFact(What when, string fact, Vocabulary vocabulary)
    {
        if (Facts[when].Contains(fact)) return true;
        if (fact is "low_life" or "full_life" or "all_equipped_elder") return true;
        if (fact.StartsWith("area_is:", StringComparison.Ordinal))
            return fact[8..] is "map" or "town" or "hideout" or "league_area";
        if (fact.StartsWith("during_flask:", StringComparison.Ordinal))
            return Game.IsValidDuringFlaskSpec(fact[13..]);
        if (fact.StartsWith("has_buff:", StringComparison.Ordinal))
            return fact.Length > 9;
        if (fact.StartsWith("item_is:", StringComparison.Ordinal))
        {
            string spec = fact[8..];
            if (string.IsNullOrEmpty(spec)) return false;
            int start = 0;
            while (start < spec.Length)
            {
                int next = spec.IndexOf(';', start);
                string part = next < 0 ? spec[start..] : spec[start..next];
                int eq = part.IndexOf('=');
                if (eq <= 0 || eq >= part.Length - 1
                    || part[..eq] is not ("rarity" or "corrupted" or "mirrored" or "class" or "influenced"))
                    return false;
                if (next < 0) break;
                start = next + 1;
            }
            return true;
        }
        if (fact.StartsWith("worn_slot:", StringComparison.Ordinal))
            return Game.IsValidWornSlot(fact[10..]);
        if (fact.StartsWith("source_is:", StringComparison.Ordinal))
            return Game.IsValidSourceSpec(fact[10..]);
        if (fact.StartsWith("self_", StringComparison.Ordinal))
            return Game.IsValidSelfState(fact[5..]);
        if (fact.StartsWith("enemy_immune:", StringComparison.Ordinal))
            return Game.IsValidEnemyImmune(fact[13..]);
        if (fact.StartsWith("enemy_avoids:", StringComparison.Ordinal))
            return Game.IsValidEnemyAvoids(fact[13..]);
        if (fact.StartsWith("recently:", StringComparison.Ordinal))
            return fact.Length > 9;
        if (vocabulary.Conditions.ContainsKey(fact)) return true;
        return false;
    }

    // Providers are selected when compiling a league's rules. The event only invokes the selected callback.
    internal sealed class Vocabulary
    {
        public readonly Dictionary<string, Kind> Actions = new(Kinds, StringComparer.Ordinal);
        public readonly Dictionary<string, Func<Player, CombatEvent, Source?, bool>> Conditions = new(StringComparer.Ordinal);
        public readonly ConcurrentDictionary<string, Counter> Values = new(Counters, StringComparer.Ordinal);
        public readonly Dictionary<string, string> Triggers = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Func<string, Counter?>> Families = new(CounterFamilies, StringComparer.Ordinal);

        public Counter? FindCounter(string name)
        {
            if (Values.TryGetValue(name, out var counter)) return counter;
            foreach (var (prefix, make) in Families)
                if (name.StartsWith(prefix, StringComparison.Ordinal) && make(name[prefix.Length..]) is { } made)
                    return Values.GetOrAdd(name, made);
            return null;
        }
    }

    static Vocabulary? _globalVocabulary;

    internal static Vocabulary VocabularyFor(LeagueRuntime? league)
    {
        lock (Gate)
        {
            if (league is null && _globalVocabulary is { } current) return current;
            var vocabulary = new Vocabulary();
            foreach (var overlay in Overlays)
                if (overlay.AppliesTo(league)) overlay.Register?.Invoke(vocabulary);
            if (league is null) _globalVocabulary = vocabulary;
            return vocabulary;
        }
    }

    static void InvalidateLocked()
    {
        Interlocked.Increment(ref _addedVersion);
        Interlocked.Increment(ref _globalVersion);
        _globalVocabulary = null;
        Volatile.Write(ref _table, new(-1, -1, [], new(), []));
        _fastCache = null;
        LeagueTables.Clear();
        SourceRevisionClock.Bump();
    }

    static T Own<T>(string owner, T handle) where T : IDisposable
    {
        if (!string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        return handle;
    }

    /// <summary>Adds an effect kind. The game module registers its own when it loads; a mod can add more, and may
    /// dispose the returned handle on unload so its delegates do not retain its load context.</summary>
    public static IDisposable Register(Kind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind.Name);
        lock (Gate) { Kinds[kind.Name] = kind; InvalidateLocked(); }
        return new KindHandle(kind);
    }

    sealed class KindHandle(Kind kind) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate)
                if (Kinds.TryGetValue(kind.Name, out var existing) && ReferenceEquals(existing, kind))
                {
                    Kinds.Remove(kind.Name);
                    InvalidateLocked();
                }
        }
    }

    /// <summary>Registers a scoped custom action (<see cref="Kind"/>) owned by <paramref name="owner"/>; disposing
    /// or unloading the mod removes it cleanly.</summary>
    public static IDisposable RegisterAction(string owner, Kind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind.Name);
        return Own(owner, ApplyOverlay(owner, [], [], v => v.Actions[kind.Name] = kind));
    }

    /// <summary>Registers a custom named condition check (<see cref="Fact"/>) usable in <c>fx_rules</c> <c>if</c>
    /// blocks; disposing or unloading <paramref name="owner"/> removes it cleanly.</summary>
    public static IDisposable RegisterCondition(string owner, string name, Func<Player, CombatEvent, Source?, bool> check)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.StartsWith('!')) throw new ArgumentException("Condition name must not start with '!'.", nameof(name));
        ArgumentNullException.ThrowIfNull(check);
        return Own(owner, ApplyOverlay(owner, [], [], v => v.Conditions[name] = check));
    }

    static readonly CompositeTriggerListenerDisposable NoopTriggerDisposable = new([]);

    sealed class CompositeTriggerListenerDisposable(IDisposable[] items) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var item in items) item.Dispose();
        }
    }

    readonly record struct TriggerListener(string Owner, int Rank, string Name, Action<Player, CombatEvent> Run, long Id);
    static ImmutableArray<TriggerListener> _triggerListeners = [];
    static long _nextTriggerListenerId;

    /// <summary>Zero-allocation fast-path check indicating whether any mod/module subscribed via <see cref="RegisterTrigger"/>.</summary>
    internal static bool HasTriggerListeners => !_triggerListeners.IsEmpty;

    [ThreadStatic] static int _dispatchDepth;
    [ThreadStatic] static int _dispatchCalls;
    const int MaxDispatchDepth = 16;
    const int MaxDispatchCalls = 128;

    static bool TryEnterDispatch()
    {
        if (_dispatchDepth == 0) _dispatchCalls = 0;
        if (_dispatchDepth >= MaxDispatchDepth || _dispatchCalls >= MaxDispatchCalls) return false;
        _dispatchDepth++;
        _dispatchCalls++;
        return true;
    }

    static void ExitDispatch()
    {
        if (--_dispatchDepth <= 0)
        {
            _dispatchDepth = 0;
            _dispatchCalls = 0;
        }
    }

    static bool IsBuiltinTriggerName(string name)
    {
        if (name.Equals("critical", StringComparison.OrdinalIgnoreCase)
            || name.Equals("active", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (string w in WhatNames)
            if (w.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static bool HasTriggerListenerFor(Player? player, string triggerName)
    {
        var listeners = _triggerListeners;
        if (listeners.IsEmpty) return false;
        var league = player is null ? null : Program.LeagueFor(player);
        foreach (var listener in listeners)
        {
            if (!listener.Name.Equals(triggerName, StringComparison.OrdinalIgnoreCase)) continue;
            if (league is null || GameEventOwners.AppliesTo(listener.Owner, listener.Rank, league, player, null)) return true;
        }
        return false;
    }

    static bool HasCustomTriggerListenerFor(Player? player)
    {
        var listeners = _triggerListeners;
        if (listeners.IsEmpty) return false;
        var league = player is null ? null : Program.LeagueFor(player);
        foreach (var listener in listeners)
        {
            if (!listener.Name.Equals("custom", StringComparison.OrdinalIgnoreCase) && IsBuiltinTriggerName(listener.Name))
                continue;
            if (league is null || GameEventOwners.AppliesTo(listener.Owner, listener.Rank, league, player, null)) return true;
        }
        return false;
    }

    static void NotifyTriggerListeners(Player player, string triggerName, CombatEvent e)
    {
        var listeners = _triggerListeners;
        if (listeners.IsEmpty) return;
        var league = Program.LeagueFor(player);
        foreach (var listener in listeners)
        {
            if (!listener.Name.Equals(triggerName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!GameEventOwners.AppliesTo(listener.Owner, listener.Rank, league, player, null)) continue;
            GameEventOwners.Guard(listener.Owner, $"EffectRules.Trigger:{triggerName}", () => listener.Run(player, e));
        }
    }

    /// <summary>Reads the current value of a player rule counter (<see cref="Game.RuleCounterValue(Player, string, double)"/>).</summary>
    public static double RuleCounterValue(Player player, string name, double now = 0) =>
        Game.RuleCounterValue(player, name, now);

    /// <summary>Reads the current value of a monster rule counter (<see cref="Game.RuleCounterValue(SpawnedMonster, string, double)"/>).</summary>
    public static double RuleCounterValue(SpawnedMonster monster, string name, double now = 0) =>
        Game.RuleCounterValue(monster, name, now);

    /// <summary>Registers a scoped custom trigger name usable in <c>fx_rules</c> <c>when</c> blocks (or attaches a
    /// callback to a custom or built-in trigger such as <c>area_enter</c> or <c>interval</c>), scoped to
    /// <paramref name="owner"/>. Disposing or unloading <paramref name="owner"/> removes it cleanly and bumps rule caches.</summary>
    public static IDisposable RegisterTrigger(string owner, string name, Action<Player, CombatEvent>? onTrigger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string trimmed = name.Trim();
        bool builtin = IsBuiltinTriggerName(trimmed);
        string listenerName = builtin ? trimmed.ToLowerInvariant() : trimmed;
        int rank = ModHost.RankOf(owner) ?? GameEventOwners.ModuleRank;
        var disposables = new List<IDisposable>(2);
        // Built-in triggers still attach an empty scoped overlay so registration and disposal bump table revisions.
        IDisposable overlayHandle = builtin
            ? ApplyOverlay(owner, [], [])
            : ApplyOverlay(owner, [], [], v => v.Triggers[trimmed] = trimmed);
        disposables.Add(overlayHandle);
        if (onTrigger is not null)
        {
            long id = Interlocked.Increment(ref _nextTriggerListenerId);
            var listener = new TriggerListener(owner, rank, listenerName, onTrigger, id);
            ImmutableInterlocked.Update(ref _triggerListeners, s =>
            {
                int at = s.Length;
                while (at > 0 && s[at - 1].Rank > rank) at--;
                return s.Insert(at, listener);
            });
            disposables.Add(new KindUndo(() => ImmutableInterlocked.Update(ref _triggerListeners, s => s.RemoveAll(e => e.Id == id))));
        }
        return Own(owner, disposables.Count == 1 ? disposables[0] : new CompositeTriggerListenerDisposable([.. disposables]));
    }

    sealed class KindUndo(Action undo) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) undo();
        }
    }

    /// <summary>Registers a scoped custom value resolver usable in rule <c>count</c>/<c>per</c>/<c>at_least</c>/
    /// <c>at_most</c> expressions; disposing or unloading <paramref name="owner"/> removes it cleanly.</summary>
    public static IDisposable RegisterValue(string owner, string name, Func<Player, CombatEvent?, Source?, double> resolve)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(resolve);
        var counter = new Counter(name, (p, _) => resolve(p, null, null), (p, e) => resolve(p, e, null))
        {
            LiveWithSource = resolve,
        };
        return Own(owner, ApplyOverlay(owner, [], [], v => v.Values[name] = counter));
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
    public static IDisposable Add(IReadOnlyList<NewRule> rules) => ApplyOverlay(null, rules, []);

    /// <summary>Adds rules for the leagues where the owner's hooks run.</summary>
    public static IDisposable Add(string owner, IReadOnlyList<NewRule> rules) => Own(owner, ApplyOverlay(owner, rules, []));

    /// <summary>Temporarily suppresses rules by id in every league.</summary>
    public static IDisposable Disable(IReadOnlyList<string> ruleIds) => ApplyOverlay(null, [], ruleIds);

    /// <summary>Temporarily suppresses rules in the leagues where the owner's hooks run.</summary>
    public static IDisposable Disable(string owner, IReadOnlyList<string> ruleIds) => Own(owner, ApplyOverlay(owner, [], ruleIds));

    sealed class Overlay(string? owner, int rank, GameDataStore.FxRuleRow[] rows, string[] disabled, Action<Vocabulary>? register,
        GameDataStore.FxReadsAsRow[]? readsAs = null, GameDataStore.EffectSkillRow[]? effectSkills = null,
        GameDataStore.EffectBuffRow[]? effectBuffs = null) : IDisposable
    {
        public readonly string? Owner = owner;
        public readonly int Rank = rank;
        public readonly GameDataStore.FxRuleRow[] Rows = rows;
        public readonly string[] Disabled = disabled;
        public readonly Action<Vocabulary>? Register = register;
        public readonly GameDataStore.FxReadsAsRow[] ReadsAs = readsAs ?? [];
        public readonly GameDataStore.EffectSkillRow[] EffectSkills = effectSkills ?? [];
        public readonly GameDataStore.EffectBuffRow[] EffectBuffs = effectBuffs ?? [];
        public bool Global => Rank == GameEventOwners.ModRank;
        public RuleScope? Scope => Global ? null : new(Owner!, Rank);
        public bool AppliesTo(LeagueRuntime? league, Player? player = null) =>
            Global || league is not null && GameEventOwners.AppliesTo(Owner!, Rank, league, player, null);

        public void InvalidateViews()
        {
            if (Global) { InvalidateLocked(); return; }
            Interlocked.Increment(ref _addedVersion);
            foreach (var key in LeagueTables.Keys)
                if (GameEventOwners.AppliesTo(Owner!, Rank, key.League, key.Modules))
                    LeagueTables.TryRemove(key, out _);
            SourceRevisionClock.Bump();
        }

        public void Dispose()
        {
            lock (Gate)
                if (Overlays.Remove(this))
                {
                    if (!Global) _scopedCount--;
                    else
                    {
                        if (ReadsAs.Length != 0) _globalReadsAsOverlay--;
                        if (EffectSkills.Length != 0) _globalEffectSkillsOverlay--;
                        if (EffectBuffs.Length != 0) _globalEffectBuffsOverlay--;
                    }
                    InvalidateViews();
                }
        }
    }

    static readonly List<Overlay> Overlays = [];
    static readonly ConcurrentDictionary<(string League, IReadOnlySet<string> Modules), Table> LeagueTables = new();
    static volatile int _scopedCount, _globalReadsAsOverlay, _globalEffectSkillsOverlay, _globalEffectBuffsOverlay;
    static int _addedVersion, _globalVersion;

    internal static int OverlayVersion => Volatile.Read(ref _addedVersion);

    internal static IDisposable ApplyOverlay(string? owner, IReadOnlyList<NewRule> rules, IReadOnlyList<string> disabled,
        Action<Vocabulary>? register = null, int? rankOverride = null,
        IReadOnlyList<GameDataStore.FxReadsAsRow>? readsAs = null,
        IReadOnlyList<GameDataStore.EffectSkillRow>? effectSkills = null,
        IReadOnlyList<GameDataStore.EffectBuffRow>? effectBuffs = null)
    {
        var rank = rankOverride ?? (string.IsNullOrWhiteSpace(owner) ? GameEventOwners.ModRank : ModHost.RankOf(owner) ?? GameEventOwners.ModuleRank);
        var overlay = new Overlay(owner, rank, [.. rules.Select(r =>
            new GameDataStore.FxRuleRow(r.Id, "added", r.Title, null, "built", r.Sources, r.When, r.If, r.Do)
            { Position = r.Position })], [.. disabled], register,
            readsAs is { Count: > 0 } ? [.. readsAs] : null,
            effectSkills is { Count: > 0 } ? [.. effectSkills] : null,
            effectBuffs is { Count: > 0 } ? [.. effectBuffs] : null);
        lock (Gate)
        {
            Overlays.Add(overlay);
            if (!overlay.Global) _scopedCount++;
            else
            {
                if (overlay.ReadsAs.Length != 0) _globalReadsAsOverlay++;
                if (overlay.EffectSkills.Length != 0) _globalEffectSkillsOverlay++;
                if (overlay.EffectBuffs.Length != 0) _globalEffectBuffsOverlay++;
            }
            overlay.InvalidateViews();
        }
        return overlay;
    }

    static Vocabulary VocabularyForValidation(string? owner)
    {
        lock (Gate)
        {
            if (string.IsNullOrWhiteSpace(owner)) return _globalVocabulary ?? VocabularyFor(null);
            var vocabulary = new Vocabulary();
            foreach (var overlay in Overlays)
                if (overlay.Global || string.Equals(overlay.Owner, owner, StringComparison.OrdinalIgnoreCase))
                    overlay.Register?.Invoke(vocabulary);
            return vocabulary;
        }
    }

    /// <summary>Validates a batch of mod <c>fx_rules.json</c> rule definitions one at a time, returning only valid rules
    /// so a single malformed overlay rule cannot poison <see cref="Current()"/> for other rules or players.</summary>
    internal static List<NewRule> FilterValidRules(string owner, IReadOnlyList<NewRule> rules)
    {
        Game.EnsureEffectKinds();
        var vocabulary = VocabularyForValidation(owner);
        var countedKinds = Current().Counted;
        var valid = new List<NewRule>(rules.Count);
        foreach (var rule in rules)
        {
            var row = new GameDataStore.FxRuleRow(rule.Id, "added", rule.Title, null, "built",
                rule.Sources, rule.When, rule.If, rule.Do) { Position = rule.Position };
            string? reason = null;
            try
            {
                if (ItemEffectRules.IsFastPathCandidate(row))
                    _ = new ItemEffectRules([row], (_, why) => reason ??= why);
                else if (FxRules.IsCountedChargeRow(row))
                    _ = FxRules.CountedCharges([row], null, (_, why) => reason ??= why);
                else if (FxRules.IsLegacyPeriodicChargeRow(row))
                    _ = FxRules.Periodics([row], null, (_, why) => reason ??= why);
                else if (FxRules.IsAreaGrantRow(row))
                    _ = FxRules.AreaGrants([row], (_, why) => reason ??= why);
                else if (FxRules.IsMonsterRuleRow(row))
                    _ = FxRules.MonsterRules([row], (_, why) => reason ??= why);
                else if (FxRules.IsBundleOnlyRuleRow(row))
                    _ = FxRules.CompileProjectedMonsterRules([row], "validate", (_, why) => reason ??= why);
                else
                {
                    foreach (var compiled in FxRules.Compile([row], null, vocabulary, (_, why) => reason ??= why))
                        _ = Parse(compiled.Stat, compiled.Ord, compiled.Json, countedKinds, vocabulary);
                }
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                reason ??= ex.Message;
            }
            if (reason is null) valid.Add(rule);
            else Console.WriteLine($"[rules] mod '{owner}' skipped invalid rule '{rule.Id}': {reason}");
        }
        return valid;
    }

    static IReadOnlyList<GameDataStore.FxRuleRow> EffectiveRowsLocked(IReadOnlyList<GameDataStore.FxRuleRow> baseRows,
        LeagueRuntime? league = null, Dictionary<string, RuleScope>? rowScopes = null)
    {
        if (Overlays.Count == 0) return baseRows;
        var active = Overlays.Where(o => (o.Rows.Length != 0 || o.Disabled.Length != 0) && o.AppliesTo(league)).ToArray();
        if (active.Length == 0) return baseRows;
        var disabled = active.SelectMany(o => o.Disabled).ToHashSet(StringComparer.Ordinal);
        var merged = new List<GameDataStore.FxRuleRow>(baseRows.Count + active.Sum(o => o.Rows.Length));
        foreach (var row in baseRows)
            if (!disabled.Contains(row.Id)) merged.Add(row);
        foreach (var overlay in active)
        {
            foreach (var row in overlay.Rows)
            {
                bool blockedByOther = false;
                foreach (var other in active)
                    if (!ReferenceEquals(other, overlay) && other.Disabled.Contains(row.Id, StringComparer.Ordinal))
                    {
                        blockedByOther = true;
                        break;
                    }
                if (!blockedByOther)
                {
                    merged.Add(row);
                    if (rowScopes is not null && overlay.Scope is { } scope)
                        rowScopes[row.Id] = scope;
                }
            }
        }
        return merged;
    }

    /// <summary>Raw effective <c>fx_rules</c> rows for <paramref name="league"/> (base rows plus active overlays).</summary>
    public static IReadOnlyList<GameDataStore.FxRuleRow> RawRulesFor(LeagueRuntime? league = null) => Current(league).RawRows;
    internal static object CacheKeyFor(LeagueRuntime? league) => Current(league);

    /// <summary>All currently compiled general effect rules (including mod additions).</summary>
    public static IReadOnlyList<Rule> GetRules() => Current().Rules;
    public static IReadOnlyList<Rule> GetRules(LeagueRuntime league) => Current(league).Rules;

    /// <summary>Looks up compiled rules whose rule id or stat matches <paramref name="id"/>.</summary>
    public static Rule? GetRule(string id) => GetRule(id, null);
    public static Rule? GetRule(string id, LeagueRuntime? league)
    {
        var table = Current(league);
        return table.ById.GetValueOrDefault(id) ?? table.ByStat.GetValueOrDefault(id);
    }

    internal static bool HasPhasingOnKillRuleFor(Player player) => CurrentFor(player).HasPhasingOnKillRule;

    internal static bool HasRememberedEvent(string name)
    {
        if (_scopedCount == 0) return Current().RememberedEvents.Contains(name);
        if (Current().RememberedEvents.Contains(name)) return true;
        lock (Gate)
        {
            foreach (var t in LeagueTables.Values)
                if (t.RememberedEvents.Contains(name)) return true;
        }
        return false;
    }

    /// <summary>Fires a <c>custom</c> trigger event by <paramref name="eventName"/> on <paramref name="player"/>.</summary>
    public static void FireCustomTrigger(Player player, string eventName, CombatEvent? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        int depth = source is not null ? Math.Max(source.Depth + 1, _dispatchDepth) : _dispatchDepth;
        Run(player, new CustomRuleEvent(eventName)
        {
            Monster = source?.Monster,
            Who = source?.Who ?? CombatActors.Self,
            Depth = depth,
            TargetItem = source?.TargetItem,
            TargetItemId = source?.TargetItemId ?? 0,
        });
    }

    /// <summary>Makes a carrier name known, so rows may use it ("carrier":"skill").</summary>
    public static void RegisterCarrier(string carrier)
    {
        lock (Gate) { KnownCarriers.Add(carrier); InvalidateLocked(); }
    }

    sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        Action? _onDispose = onDispose;
        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }

    static void BumpRuleSourcesRevision()
    {
        lock (Gate) InvalidateLocked();
    }

    /// <summary>Registers an owner-scoped provider of extra carrier <see cref="Source"/> entries; disposing unregisters it.</summary>
    public static IDisposable RegisterSourceProvider(string owner, Func<Player, IEnumerable<Source>> provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentNullException.ThrowIfNull(provider);
        var sub = SourceProviders.Add(owner, provider);
        BumpRuleSourcesRevision();
        return Own(owner, new ActionDisposable(() => { sub.Dispose(); BumpRuleSourcesRevision(); }));
    }

    /// <summary>Registers an owner-scoped post-trigger callback invoked after a rule executes its effects.</summary>
    public static IDisposable RegisterPostTrigger(string owner, Action<RuleTriggeredEvent> listener)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentNullException.ThrowIfNull(listener);
        return Own(owner, PostTrigger.Add(owner, listener));
    }

    internal static List<Source>? AppendRegisteredSources(Player player, IReadOnlyList<Source> baseSources, List<Source>? existing)
    {
        if (!SourceProviders.Any) return existing;
        var all = existing;
        foreach (var (owner, provide) in SourceProviders.Subscribers(player))
        {
            GameEventOwners.Guard(owner, nameof(SourceProviders), () =>
            {
                if (provide(player) is not { } added) return;
                foreach (var src in added)
                    if (src is not null) (all ??= [.. baseSources]).Add(src);
            });
        }
        return all;
    }

    /// <summary>Whether a loaded rule reads its stat from this kind of carrier: what the carrier's owner asks before it
    /// gathers its sources.</summary>
    public static bool HasCarrierRules(string carrier) => Current().ByCarrier.ContainsKey(carrier);
    internal static bool HasCarrierRules(Player player, string carrier) => CurrentFor(player).ByCarrier.ContainsKey(carrier);

    /// <summary>When every rule for <paramref name="carrier"/> matches an explicit <c>source_key</c>, returns the set of
    /// matching keys so callers can skip constructing <see cref="Source"/> objects for non-matching entities. Returns null
    /// when any rule for the carrier reads stats generically.</summary>
    internal static HashSet<string>? SourceKeyFilterFor(Player player, string carrier) =>
        CurrentFor(player).CarrierSourceKeyFilter.TryGetValue(carrier, out var filter) ? filter : null;

    /// <summary>Whether a loaded rule of this carrier is turned on by one of these stats.</summary>
    public static bool CarrierRuleFor(string carrier, Func<uint, int> get, string? name = null) => CarrierRuleFor(null, carrier, get, name);
    internal static bool CarrierRuleFor(Player? player, string carrier, Func<uint, int> get, string? name = null)
    {
        if (!CurrentFor(player).ByCarrier.TryGetValue(carrier, out var rules)) return false;
        foreach (var rule in rules)
            if ((rule.Only is null || rule.Only == name) && get(rule.Key) != 0) return true;
        return false;
    }

    /// <summary>Changes whenever the loaded rules do: what a carrier's owner keys a remembered answer about them by.</summary>
    public static int Revision => GameData.Current.Revision + 100003 * Volatile.Read(ref _addedVersion);

    static Table CurrentFor(Player? player) =>
        Current(_scopedCount == 0 || player is null ? null : Program.LeagueFor(player));

    static Table Current(LeagueRuntime? league = null)
    {
        bool scoped = league is not null && _scopedCount != 0;
        var table = scoped
            ? (LeagueTables.TryGetValue((league!.Id, league.Modules), out var lt) ? lt : null)
            : Volatile.Read(ref _table);
        var snapshot = GameData.Current;
        int addedVersion = Volatile.Read(ref _globalVersion);
        if (table is not null && table.Revision == snapshot.Revision && table.OverlayVersion == addedVersion) return table;
        return BuildCurrentTable(league);
    }

    static Table BuildCurrentTable(LeagueRuntime? league)
    {
        Game.EnsureEffectKinds();
        lock (Gate)
        {
            bool scoped = league is not null && _scopedCount != 0;
            var snapshot = GameData.Current;
            int addedVersion = Volatile.Read(ref _globalVersion);
            var table = scoped
                ? (LeagueTables.TryGetValue((league!.Id, league.Modules), out var cached) ? cached : null)
                : _table;
            if (table is not null && table.Revision == snapshot.Revision && table.OverlayVersion == addedVersion) return table;
            if (scoped && !Overlays.Any(o => !o.Global && o.AppliesTo(league)))
                return LeagueTables[(league!.Id, league.Modules)] = Current();
            Dictionary<string, RuleScope>? rowScopes = scoped ? new(StringComparer.Ordinal) : null;
            var rows = EffectiveRowsLocked(snapshot.FxRules, league, rowScopes);
            var fast = ReferenceEquals(rows, snapshot.FxRules)
                ? FastTables.GetValue(snapshot, static s => new(s.Revision, 0, new ItemEffectRules(s.FxRules))).Set
                : new ItemEffectRules(rows, (rule, why) => Console.WriteLine($"[rules] left out the fast fx rule {rule}: {why}"));
            if (!scoped) _fastCache = new(snapshot.Revision, addedVersion, fast);
            var activeOverlays = Overlays.Where(o => o.AppliesTo(league)).ToArray();
            IReadOnlyList<GameDataStore.FxReadsAsRow> readsAs = activeOverlays.Any(o => o.ReadsAs.Length != 0)
                ? [.. snapshot.FxReadsAs, .. activeOverlays.SelectMany(o => o.ReadsAs)]
                : snapshot.FxReadsAs;
            IReadOnlyList<GameDataStore.EffectSkillRow> effectSkills = activeOverlays.Any(o => o.EffectSkills.Length != 0)
                ? [.. snapshot.EffectSkills, .. activeOverlays.SelectMany(o => o.EffectSkills)]
                : snapshot.EffectSkills;
            IReadOnlyList<GameDataStore.EffectBuffRow> effectBuffs = activeOverlays.Any(o => o.EffectBuffs.Length != 0)
                ? [.. snapshot.EffectBuffs, .. activeOverlays.SelectMany(o => o.EffectBuffs)]
                : snapshot.EffectBuffs;
            int revision = snapshot.Revision;
            var claimed = new HashSet<string>(fast.ClaimedRuleIds, StringComparer.Ordinal);
            // Counted charges (Void Charges) first: a rule's "charge" action may name one.
            var counted = FxRules.CountedCharges(rows, claimed,
                (rule, why) => Console.WriteLine($"[rules] left out the timed fx rule {rule}: {why}"), claimed);
            var countedKinds = counted.ToDictionary(c => c.Name, StringComparer.Ordinal);
            if (counted.Count > 0) Console.WriteLine($"[rules] {counted.Count} counted charge kind(s) from the fx tables ({string.Join(", ", counted.Select(c => c.Name))})");

            var timed = FxRules.Periodics(rows, claimed,
                (rule, why) => Console.WriteLine($"[rules] left out the timed fx rule {rule}: {why}"), claimed);
            if (timed.Count > 0) Console.WriteLine($"[rules] {timed.Count} timed rule(s) from the fx tables (charges over time)");

            var vocabulary = VocabularyFor(league);
            var rules = new List<Rule>();
            foreach (var compiled in FxRules.Compile(rows, claimed, vocabulary,
                (rule, why) => Console.WriteLine($"[rules] left out the fx rule {rule}: {why}")))
            {
                try
                {
                    var parsed = Parse(compiled.Stat, compiled.Ord, compiled.Json, countedKinds, vocabulary) with
                    {
                        Id = compiled.Rule,
                        Index = rules.Count,
                    };
                    if (rowScopes is not null && rowScopes.TryGetValue(compiled.Rule, out var scope))
                        parsed = parsed with { Scope = scope };
                    rules.Add(parsed);
                }
                catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
                { Console.WriteLine($"[rules] refused the fx rule {compiled.Rule} for {compiled.Stat}: {e.Message}"); }
            }
            Console.WriteLine($"[rules] {rules.Count} effect rule(s) + {fast.ClaimedRuleIds.Count} fast-path rule(s) loaded, {vocabulary.Actions.Count} effect kind(s) (game data revision {revision})");
            var areaGrants = FxRules.AreaGrants(rows, claimed, (rule, why) => Console.WriteLine($"[rules] left out the area's fx rule {rule}: {why}"));
            if (areaGrants.Count > 0) Console.WriteLine($"[rules] {areaGrants.Count} thing(s) areas give from the fx tables");
            var monsterRules = FxRules.MonsterRules(rows, claimed, (rule, why) => Console.WriteLine($"[rules] left out the monster fx rule {rule}: {why}"));
            if (monsterRules.Count > 0) Console.WriteLine($"[rules] {monsterRules.Count} monster rule(s) from the fx tables");
            var skillChanceStats = new HashSet<uint>();
            var byId = new Dictionary<string, Rule>(rules.Count, StringComparer.Ordinal);
            var byStat = new Dictionary<string, Rule>(rules.Count, StringComparer.Ordinal);
            var remembered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in rules)
            {
                if (r.Id is { Length: > 0 } rid) byId.TryAdd(rid, r);
                if (r.Stat.Length > 0) byStat.TryAdd(r.Stat, r);
                foreach (var spec in r.Do)
                    if (spec.Kind.Name == "remember" && spec.Data is string eventName && eventName.Length > 0)
                        remembered.Add(eventName);
                if (r.Carrier is not null) continue;
                if (r.Chance.WithSkill && r.Key != 0) skillChanceStats.Add(r.Key);
                if (r.SumWithSkill && r.Sum is { } sumTerms)
                    foreach (var term in sumTerms)
                        if (term.Key != 0) skillChanceStats.Add(term.Key);
            }
            var byCarrier = rules.Where(r => r.Carrier is not null).GroupBy(r => r.Carrier!).ToDictionary(g => g.Key, g => g.ToArray());
            var nonCarrierRules = rules.Where(r => r.Always || r.Carrier is null).ToArray();
            var byCarrierStatRules = new Dictionary<string, Rule[]>(byCarrier.Count, StringComparer.Ordinal);
            var byCarrierSourceKey = new Dictionary<string, Dictionary<string, Rule[]>>(byCarrier.Count, StringComparer.Ordinal);
            var carrierSourceKeyFilter = new Dictionary<string, HashSet<string>?>(byCarrier.Count, StringComparer.Ordinal);
            foreach (var (carrier, cRules) in byCarrier)
            {
                List<Rule>? statOnly = null;
                Dictionary<string, List<Rule>>? keyed = null;
                for (int i = 0; i < cRules.Length; i++)
                {
                    var r = cRules[i];
                    if (r.Always) continue;
                    if (r.SourceKey is { } sk)
                    {
                        keyed ??= new(StringComparer.OrdinalIgnoreCase);
                        if (!keyed.TryGetValue(sk, out var list)) keyed[sk] = list = [];
                        list.Add(r);
                    }
                    else (statOnly ??= []).Add(r);
                }
                if (statOnly is not null) byCarrierStatRules[carrier] = [.. statOnly];
                if (keyed is not null)
                {
                    var map = new Dictionary<string, Rule[]>(keyed.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var (sk, list) in keyed) map[sk] = [.. list];
                    byCarrierSourceKey[carrier] = map;
                }
                carrierSourceKeyFilter[carrier] = statOnly is null && keyed is not null
                    ? new HashSet<string>(keyed.Keys, StringComparer.OrdinalIgnoreCase)
                    : null;
            }
            table = new(revision, addedVersion, [.. rules], byCarrier, skillChanceStats)
            {
                NonCarrierRules = nonCarrierRules,
                ByCarrierStatRules = byCarrierStatRules,
                ByCarrierSourceKey = byCarrierSourceKey,
                CarrierSourceKeyFilter = carrierSourceKeyFilter,
                Global = !scoped,
                KindCount = vocabulary.Actions.Count,
                Fast = fast,
                Counted = countedKinds,
                Periodics = ChargeGains.MergePeriodics(timed),
                AreaGrants = [.. areaGrants],
                MonsterRules = [.. monsterRules],
                RawRows = rows,
                ReadsAs = readsAs,
                EffectSkills = effectSkills,
                EffectBuffs = effectBuffs,
                ById = byId,
                ByStat = byStat,
                HasPhasingOnKillRule = byId.ContainsKey("phasing_for_4_seconds_on_kill_%") || byStat.ContainsKey("phasing_for_4_seconds_on_kill_%"),
                HasIntervalRules = rules.Any(r => r.When == What.Interval),
                HasDuringFlaskWorn = rules.Any(r => r.When == What.Worn && r.Checks.Any(c => c.Fact.StartsWith("during_flask:", StringComparison.Ordinal))),
                HasAreaTargetGrants = areaGrants.Any(g => g.Target == "area"),
                RememberedEvents = remembered,
            };
            table.EmptyLive.Table = table;
            if (scoped) LeagueTables[(league!.Id, league.Modules)] = table;
            else Volatile.Write(ref _table, table);
            return table;
        }
    }

    static Rule Parse(string stat, int ord, string json, IReadOnlyDictionary<string, Game.CountedCharge> counted, Vocabulary vocabulary)
    {
        Value ParseValue(JsonElement element) => ReadValue(element, vocabulary);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        foreach (var property in root.EnumerateObject())
            if (property.Name is not ("when" or "who" or "carrier" or "source_key" or "always" or "event_name" or "whose" or "interval" or "checks" or "groups" or "any" or "need" or "only" or "standing" or "chance" or "roll" or "cooldown" or "uses" or "depth" or "do"))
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
        var factsOf = (What)when == What.KillAfterRecovery ? What.Kill : (What)when;
        bool integerPercent = false;
        if (root.TryGetProperty("roll", out var roll))
        {
            if (roll.GetString() != "integer_percent" || !root.TryGetProperty("chance", out _))
                throw new FormatException("a roll mode must be integer_percent on a chance condition");
            integerPercent = true;
        }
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
                if (!IsValidFact(factsOf, fact, vocabulary)) throw new FormatException($"the event \"{whenName}\" has no fact \"{fact}\"");
                var (fk, farg) = CompileFact(fact);
                return new(fact, not) { Group = group, Kind = fk, Arg = farg, Predicate = vocabulary.Conditions.GetValueOrDefault(fact) };
            }
            foreach (var property in item.EnumerateObject())
                if (property.Name is not ("fact" or "not" or "at_least" or "at_most")) throw new FormatException($"a check has no \"{property.Name}\"");
            string name = item.TryGetProperty("fact", out var f) ? f.GetString() ?? "" : throw new FormatException("a check needs \"fact\"");
            bool negated = item.TryGetProperty("not", out var n) && n.GetBoolean();
            Value? low = item.TryGetProperty("at_least", out var l) ? ParseValue(l) : null, high = item.TryGetProperty("at_most", out var h) ? ParseValue(h) : null;
            if (low is null && high is null)
            {
                if (!IsValidFact(factsOf, name, vocabulary)) throw new FormatException($"the event \"{whenName}\" has no fact \"{name}\"");
            }
            var (cfk, cfarg) = low is null && high is null ? CompileFact(name) : (FactKind.Dynamic, null);
            return new(name, negated)
            {
                Group = group, AtLeast = low, AtMost = high, Kind = cfk, Arg = cfarg,
                Predicate = vocabulary.Conditions.GetValueOrDefault(name),
                Count = low is null && high is null ? null : CounterFor(name, factsOf, whenName, vocabulary),
            };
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
                if (fact is not null && !IsValidFact(factsOf, fact, vocabulary)) throw new FormatException($"the event \"{whenName}\" has no fact \"{fact}\"");
                summedTerms.Add(new(termStat, termKey, fact, not) { Predicate = fact is null ? null : vocabulary.Conditions.GetValueOrDefault(fact) });
            }
            if (summedTerms.Count == 0) throw new FormatException("a summed chance needs a term");
            if (summedTerms[0].Key != statKey) throw new FormatException("a summed chance's first term is the rule's own stat");
            sum = [.. summedTerms];
        }
        var chance = sum is null && root.TryGetProperty("chance", out var c) ? ParseValue(c) : Value.Always;
        var cooldown = root.TryGetProperty("cooldown", out var cd) ? ParseValue(cd) : null;
        var interval = root.TryGetProperty("interval", out var iv) ? ParseValue(iv) : null;
        if ((What)when == What.Interval && interval is null)
            throw new FormatException("an \"interval\" rule needs \"interval\" seconds");
        if ((What)when != What.Interval && interval is not null)
            throw new FormatException("\"interval\" is for an \"interval\" trigger only");
        if (interval is { Stat: null, Count: null, Data: null, Per: null, OwnStat: false } && (!double.IsFinite(interval.Fixed) || interval.Fixed <= 0))
            throw new FormatException("an \"interval\" trigger's \"seconds\" must be positive");
        var effects = new List<EffectSpec>();
        foreach (var effect in root.GetProperty("do").EnumerateArray())
        {
            string kindName = effect.GetProperty("kind").GetString() ?? "";
            if (!vocabulary.Actions.TryGetValue(kindName, out var kind)) throw new FormatException($"unknown effect kind \"{kindName}\"");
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
                if (kind.NameOk is { } ok && !ok(kind.Names[i], names[i] ?? "")
                    && !(kindName == "charge" && kind.Names[i] == "type" && counted.ContainsKey(names[i] ?? "")))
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
        // and the chance, not in a cooldown, the uses, the interval or a check's bounds (worked out once for the actor).
        foreach (var v in effects.SelectMany(e => e.Values.Append(e.Delay).Append(e.RepeatSeconds).Append(e.RepeatCount)).Append(chance).Append(cooldown).Append(uses).Append(interval)
            .Concat(checks.SelectMany(c => new[] { c.AtLeast, c.AtMost })))
            if (v is not null)
                foreach (var counter in new[] { v.Count, v.Per })
                    if (counter is not null) CounterFor(counter.Name, factsOf, whenName, vocabulary);
        if (!(cooldown?.CanResolveAtBuild ?? true) || !(uses?.CanResolveAtBuild ?? true)
            || !(interval?.CanResolveAtBuild ?? true)
            || checks.Any(c => !(c.AtLeast?.CanResolveAtBuild ?? true) || !(c.AtMost?.CanResolveAtBuild ?? true)))
            throw new FormatException("a count read when the rule fires is for an effect's value or the chance, not a cooldown, the uses or a bound");
        if (carrier is null && (chance.Data ?? cooldown?.Data ?? uses?.Data ?? interval?.Data ?? effects.SelectMany(e => e.Values.Append(e.Delay).Append(e.RepeatSeconds).Append(e.RepeatCount)).FirstOrDefault(v => v?.Data is not null)?.Data) is { } data)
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
        if ((What)when != What.Worn && effects.Find(e => e.RepeatSeconds is not null && e.RepeatCount is null) is { } unboundedRepeat)
            throw new FormatException($"the repeating effect \"{unboundedRepeat.Kind.Name}\" on an event rule needs \"repeat_count\"");
        string? eventName = root.TryGetProperty("event_name", out var evn) ? evn.GetString() : null;
        string? deathWhose = root.TryGetProperty("whose", out var dwh) ? dwh.GetString() : null;
        return new(stat, ord, (What)when, who, [.. checks], any, chance, cooldown, [.. effects])
        { Key = statKey, Carrier = carrier, Uses = uses, HasUsesLimit = uses is not null, MaxDepth = depth, Chains = effects.Exists(e => e.Kind.Chains), Needs = [.. needs],
          Sum = carrier is null || sum is null ? sum : throw new FormatException("a summed chance is for a rule of the actor's own stats, not a carrier's"), SumWithSkill = sumWithSkill,
          Only = root.TryGetProperty("only", out var only) ? carrier is not null ? only.GetString() : throw new FormatException("\"only\" names a carrier, and the rule has no \"carrier\"") : null,
          Standing = root.TryGetProperty("standing", out var standing) && standing.GetBoolean()
            && (carrier is not null ? true : throw new FormatException("\"standing\" is about a carrier, and the rule has no \"carrier\"")),
          Always = always, SourceKey = sourceKey, EventName = eventName, DeathWhose = deathWhose, Interval = interval, RollIntegerPercent = integerPercent };
    }

    static Value ReadValue(JsonElement e, Vocabulary vocabulary)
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
        Counter? counted = ev is null ? null : vocabulary.FindCounter(ev) ?? throw new FormatException($"nothing counts \"{ev}\"");
        Counter? per = null; double every = 1; double? most = null;
        if (e.TryGetProperty("per", out var pp))
        {
            string? of = pp.ValueKind == JsonValueKind.String ? pp.GetString() : pp.TryGetProperty("of", out var o) ? o.GetString() : null;
            if (pp.ValueKind == JsonValueKind.Object)
                foreach (var property in pp.EnumerateObject())
                    if (property.Name is not ("of" or "every" or "max")) throw new FormatException($"a \"per\" has no \"{property.Name}\"");
            per = vocabulary.FindCounter(of ?? throw new FormatException("a \"per\" needs \"of\"")) ?? throw new FormatException($"nothing counts \"{of}\"");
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
        if (!Enabled) return;
        var table = CurrentFor(player);
        var items = Game.ItemsOf(player);
        long changes = items.Changes;
        if (!ConfiguredEquipment.TryGetValue(player, out var equipped) || !ReferenceEquals(equipped.Items, items) || equipped.Changes != changes)
            ConfiguredEquipment.AddOrUpdate(player, new(items, changes));
        List<LiveRule>?[]? lists = null;
        int nextSeq = 0;
        void Add(Rule rule, int own, Source? source, int[]? terms = null, bool fromSkill = false)
        {
            if (rule.Scope is { } scope
                && !GameEventOwners.AppliesTo(scope.Owner, scope.Rank, Program.LeagueFor(player), player, null))
                return;
            // A carrier's own stats come first for a value that names a stat; the actor's are behind them.
            Func<uint, int> read = source is null ? get : key => source.Get(key) is var held and not 0 ? held : get(key);
            double intervalSeconds = 0;
            if (rule.When == What.Interval)
            {
                intervalSeconds = rule.Interval?.Resolve(own, read, source?.Data, player) ?? 0;
                if (!double.IsFinite(intervalSeconds) || intervalSeconds <= 0) return;
            }
            double chance = terms is null ? rule.Chance.Resolve(own, read, source?.Data, player) : 100;
            if (chance <= 0 && !fromSkill && !rule.Chance.AtFire) return;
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
                    counted[i] = rule.Checks[i].Count is { IsLive: false } checkCount && checkCount.TryBuild(player, read, out double builtCheck)
                        ? builtCheck : double.NaN;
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
                (int)Math.Round(rule.Uses?.Resolve(own, read, source?.Data, player) ?? 1))
            {
                Terms = terms, Bounds = bounds, Counted = counted, IntervalSeconds = intervalSeconds,
                CachedIntervalEvent = rule.When == What.Interval ? new IntervalEvent(intervalSeconds) { Who = rule.Who ?? CombatActors.Self } : null,
                SourceSeq = nextSeq++,
            };
            if (rule.When == What.Worn && rule.Checks.Length > 0 && !Passes(liveRule, WornCheck, player)) return;
            lists ??= new List<LiveRule>?[WhatNames.Length];
            (lists[(int)rule.When] ??= []).Add(liveRule);
        }
        var nonCarrier = table.NonCarrierRules;
        for (int i = 0; i < nonCarrier.Length; i++)
        {
            var rule = nonCarrier[i];
            if (rule.Always)
            {
                Add(rule, 1, null);
            }
            else if (rule.Sum is { } sum)
            {
                // Live while any of its stats is there (or on an equipped skill for SumWithSkill); each term keeps the actor's own value.
                bool any = false;
                for (int j = 0; j < sum.Length; j++)
                    if (get(sum[j].Key) != 0) { any = true; break; }
                if (any)
                {
                    var held = new int[sum.Length];
                    for (int j = 0; j < sum.Length; j++) held[j] = get(sum[j].Key);
                    Add(rule, held[0], null, held);
                }
                else if (rule.SumWithSkill && skillHasStat is not null)
                {
                    for (int j = 0; j < sum.Length; j++)
                        if (skillHasStat(sum[j].Key)) { Add(rule, 0, null, new int[sum.Length], fromSkill: true); break; }
                }
            }
            else
            {
                if (get(rule.Key) is var own and not 0) Add(rule, own, null);
                else if (rule.Chance.WithSkill && skillHasStat is not null && skillHasStat(rule.Key))
                    Add(rule, 0, null, fromSkill: true);
            }
        }
        if (sources is { Count: > 0 })
        {
            for (int si = 0; si < sources.Count; si++)
            {
                var source = sources[si];
                if (source.Name is { Length: > 0 } sname
                    && table.ByCarrierSourceKey.TryGetValue(source.Carrier, out var byKey)
                    && byKey.TryGetValue(sname, out var keyedRules))
                {
                    for (int ri = 0; ri < keyedRules.Length; ri++)
                    {
                        var rule = keyedRules[ri];
                        if ((rule.Only is null || rule.Only == source.Name)
                            && (source.Standing || rule.When != What.Worn && !rule.Standing))
                            Add(rule, 1, source);
                    }
                }
                if (table.ByCarrierStatRules.TryGetValue(source.Carrier, out var statRules))
                {
                    for (int ri = 0; ri < statRules.Length; ri++)
                    {
                        var rule = statRules[ri];
                        if ((rule.Only is null || rule.Only == source.Name)
                            && (source.Standing || rule.When != What.Worn && !rule.Standing)
                            && source.Get(rule.Key) is var held and not 0)
                            Add(rule, held, source);
                    }
                }
            }
        }
        // No live rule and nothing kept from before: cache EmptyLive so Listens/Run stay O(1) without allocating.
        bool hadExisting = Lives.TryGetValue(player, out var existing);
        if (lists is null && (!hadExisting || existing!.Empty))
        {
            if (!ReferenceEquals(existing, table.EmptyLive))
            {
                table.EmptyLive.EmptyTable = table;
                Lives.AddOrUpdate(player, table.EmptyLive);
            }
            return;
        }
        var live = existing;
        if (live is null || live.Empty)
        {
            live = new();
            Lives.AddOrUpdate(player, live);
        }
        LiveRule[][] byWhat;
        if (lists is null) byWhat = NoRules;
        else
        {
            byWhat = new LiveRule[lists.Length][];
            for (int w = 0; w < lists.Length; w++)
            {
                var l = lists[w];
                if (l is null || l.Count == 0) { byWhat[w] = []; continue; }
                if (l.Count > 1)
                    l.Sort(static (a, b) =>
                    {
                        int cmp = a.Rule.Index.CompareTo(b.Rule.Index);
                        return cmp != 0 ? cmp : a.SourceSeq.CompareTo(b.SourceSeq);
                    });
                byWhat[w] = l.ToArray();
            }
        }
        if (live.Table != null && !ReferenceEquals(live.Table, table))
            lock (live) live.Cooldowns?.Clear();
        Volatile.Write(ref live.ByWhat, byWhat);
        Volatile.Write(ref live.Table, table);
        Interlocked.Increment(ref live.ConfigureVersion);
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
            bool On() => !player.Closed && !player.LeavingArea && IsCurrent(player, table) && Volatile.Read(ref live.Standing).Contains(key);
            foreach (var effect in rule.Do)
            {
                if (effect.RepeatSeconds > 0 || effect.Delay > 0)
                {
                    var capturedEffect = effect;
                    var capturedRule = rule;
                    Game.ScheduleRuleTimerLocked(player, capturedEffect.Delay, capturedEffect.RepeatSeconds, capturedEffect.RepeatCount, On,
                        at => new Fire(player, WornCheck, at, capturedEffect.Kind, capturedEffect.Values, capturedEffect.Names, capturedEffect.Data)
                            { Source = capturedRule.Source, Stat = capturedRule.Rule.Key },
                        Game.AreaTime(player));
                }
                else
                    effect.Kind.Stand?.Invoke(new(player, effect.Kind, effect.Values, effect.Names, effect.Data, rule.Source, On) { Stat = rule.Rule.Key });
            }
        }
        // A rule that is gone took stats with it, perhaps: the sources are read again.
        if (before.Any(key => !now.Contains(key))) Game.MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static bool IsCurrent(Player player, Table table) =>
        table.OverlayVersion == Volatile.Read(ref _globalVersion) && table.Revision == GameData.Current.Revision
        && (_scopedCount == 0 ? table.Global : ReferenceEquals(table, CurrentFor(player)));

    static Live? EnsureConfigured(Player player)
    {
        Lives.TryGetValue(player, out var live);
        if (live is not null)
        {
            if (live.Empty)
            {
                if (live.EmptyTable is { } emptyTable && IsCurrent(player, emptyTable)) return live;
            }
            else if (live.Table is { } table && IsCurrent(player, table)) return live;
        }
        return EnsureConfiguredSlow(player, live);
    }

    static Live? EnsureConfiguredSlow(Player player, Live? live)
    {
        if (_configuring is { } existing && existing.Contains(player)) return live;
        var active = _configuring ??= [];
        active.Add(player);
        try
        {
            var stats = Game.CharacterPlayerStats(player);
            Configure(player, key => stats.GetValueOrDefault(key), Game.RuleSources(player), Game.SkillHasChanceStatFor(player));
        }
        finally
        {
            active.Remove(player);
        }
        return Lives.TryGetValue(player, out live) ? live : null;
    }

    internal static bool HasAnyIntervalRulesFor(Player? player) =>
        Enabled && (CurrentFor(player).HasIntervalRules || (HasTriggerListeners && HasTriggerListenerFor(player, "interval")));

    internal static bool HasDuringFlaskWornRules(Player player) =>
        Enabled && CurrentFor(player).HasDuringFlaskWorn;

    internal static bool HasLiveRules(Player player, What what) =>
        Enabled && EnsureConfigured(player) is { } live && Volatile.Read(ref live.ByWhat)[(int)what].Length > 0;

    internal static int PlayerConfigureVersion(Player player) =>
        Lives.TryGetValue(player, out var live) && !live.Empty ? Volatile.Read(ref live.ConfigureVersion) : 0;

    internal static (LiveRule[] Rules, Table? Table, int Version) LiveIntervalSnapshot(Player player) =>
        Enabled && EnsureConfigured(player) is { } live
            ? (Volatile.Read(ref live.ByWhat)[(int)What.Interval], Volatile.Read(ref live.Table), Volatile.Read(ref live.ConfigureVersion))
            : ([], null, 0);

    internal static bool IsIntervalSnapshotCurrent(Player player, Table? table, int version) =>
        table is not null && IsCurrent(player, table)
        && Lives.TryGetValue(player, out var live) && !live.Empty
        && ReferenceEquals(Volatile.Read(ref live.Table), table)
        && Volatile.Read(ref live.ConfigureVersion) == version;

    internal static void RunIntervalRule(Player player, object liveRuleObj, IntervalEvent e, double now)
    {
        if (!Enabled || liveRuleObj is not LiveRule rule
            || !Lives.TryGetValue(player, out var live) || live.Empty) return;
        if (!TryEnterDispatch()) return;
        try { ExecuteMatchedRule(player, live, rule, e, (int)What.Interval, now); }
        finally { ExitDispatch(); }
    }

    internal static void NotifyTrigger(Player player, string triggerName, CombatEvent e)
    {
        if (!HasTriggerListeners || !TryEnterDispatch()) return;
        try { NotifyTriggerListeners(player, triggerName, e); }
        finally { ExitDispatch(); }
    }

    sealed class AreaEnterCooldownMap
    {
        public int TableRevision;
        public Player? LastPlayer;
        public double LastTouched;
        public readonly Dictionary<(string RuleKey, object? SourceKey), (int Held, double NextAt)> Entries = [];
    }

    static readonly RuleTable<Character, AreaEnterCooldownMap> AreaEnterCharCooldowns = new();
    static readonly ConcurrentDictionary<string, AreaEnterCooldownMap> AreaEnterCharCooldownsById = new(StringComparer.Ordinal);
    static double WallSeconds => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    static string? AreaEnterCharIdentity(Character ch)
    {
        if (ch.Id is { } guid && guid != Guid.Empty) return $"id:{guid:N}";
        if (!string.IsNullOrWhiteSpace(ch.Name)) return $"name:{ch.Account ?? ""}|{ch.League ?? ""}|{ch.Name}";
        return null;
    }

    static bool TryGetAreaEnterCooldownMap(Character ch, out AreaEnterCooldownMap map)
    {
        if (AreaEnterCharIdentity(ch) is { } id)
            return AreaEnterCharCooldownsById.TryGetValue(id, out map!);
        return AreaEnterCharCooldowns.TryGetValue(ch, out map!);
    }

    static AreaEnterCooldownMap GetOrCreateAreaEnterCooldownMap(Character ch, double wallNow)
    {
        if (AreaEnterCharIdentity(ch) is { } id)
        {
            if (AreaEnterCharCooldownsById.Count > 512)
                foreach (var kv in AreaEnterCharCooldownsById)
                    if (wallNow - kv.Value.LastTouched > 600)
                        AreaEnterCharCooldownsById.TryRemove(kv.Key, out _);
            return AreaEnterCharCooldownsById.GetOrAdd(id, static _ => new AreaEnterCooldownMap());
        }
        return AreaEnterCharCooldowns.GetOrCreateValue(ch);
    }

    internal static void ClearTransientState()
    {
        AreaEnterCharCooldownsById.Clear();
        AreaEnterCharCooldowns.Clear();
    }

    static (string RuleKey, object? SourceKey) AreaEnterEntryKey(LiveRule rule)
    {
        object? sourceKey = rule.Source is null ? null
            : rule.Source.ItemId != 0 ? rule.Source.ItemId
            : rule.Source.Name is { Length: > 0 } name ? (rule.Source.Carrier, name)
            : rule.Source.Key;
        return (rule.Rule.Id ?? rule.Rule.Stat, sourceKey);
    }

    static bool HasAreaEnterCharUse(Player player, Live live, LiveRule rule)
    {
        if (rule.Cooldown <= 0 || player.Character is not { } ch) return true;
        var key = (rule.Rule, rule.Source?.Key);
        lock (live)
            if (live.Cooldowns?.ContainsKey(key) == true) return true;
        if (!TryGetAreaEnterCooldownMap(ch, out var map)) return true;
        int rev = Revision;
        lock (map)
        {
            if (map.TableRevision != rev) { map.Entries.Clear(); map.TableRevision = rev; return true; }
            if (ReferenceEquals(map.LastPlayer, player)) return true;
            var charKey = AreaEnterEntryKey(rule);
            if (!map.Entries.TryGetValue(charKey, out var state)) return true;
            double wallNow = WallSeconds;
            int uses = Math.Max(1, rule.Uses);
            int held = Math.Min(state.Held, uses);
            double nextAt = state.NextAt;
            while (held < uses && wallNow >= nextAt) { held++; nextAt += rule.Cooldown; }
            return held > 0;
        }
    }

    static void RecordAreaEnterCharUse(Player player, LiveRule rule)
    {
        if (rule.Cooldown <= 0 || player.Character is not { } ch) return;
        double wallNow = WallSeconds;
        var map = GetOrCreateAreaEnterCooldownMap(ch, wallNow);
        int rev = Revision;
        lock (map)
        {
            if (map.TableRevision != rev) { map.Entries.Clear(); map.TableRevision = rev; }
            var charKey = AreaEnterEntryKey(rule);
            int uses = Math.Max(1, rule.Uses);
            var (held, nextAt) = map.Entries.TryGetValue(charKey, out var state) ? state : (uses, 0d);
            held = Math.Min(held, uses);
            while (held < uses && wallNow >= nextAt) { held++; nextAt += rule.Cooldown; }
            if (held == uses) nextAt = wallNow + rule.Cooldown;
            map.Entries[charKey] = (Math.Max(0, held - 1), nextAt);
            map.LastPlayer = player;
            map.LastTouched = wallNow;
        }
    }

    /// <summary>Whether the actor has a live rule for this event: what a per-hit caller asks before it builds one.</summary>
    public static bool Listens(Player player, What what) =>
        Enabled && ((EnsureConfigured(player) is { } live && Volatile.Read(ref live.ByWhat)[(int)what].Length > 0)
            || (HasTriggerListeners && (what == What.Custom
                ? HasCustomTriggerListenerFor(player)
                : HasTriggerListenerFor(player, WhatNames[(int)what])
                    || (what == What.Hit && HasTriggerListenerFor(player, "critical")))));

    sealed record WornCheckEvent : CombatEvent;
    static readonly WornCheckEvent WornCheck = new();

    /// <summary>Runs the actor's live rules for a combat event of its side. A hit is <see cref="HitLanded"/>, raised
    /// where every hit passes; the charge system's own hit record (ChargeEvent.Hit) is not an event here.</summary>
    public static void Run(Player player, CombatEvent e)
    {
        if (!Enabled) return;
        // What.Worn (6) is no event: nothing maps to it here.
        int what = e switch
        {
            HitLanded => (int)What.Hit,
            ChargeEvent.Kill => (int)What.Kill,
            ChargeEvent.WhenHit => (int)What.WhenHit,
            ChargeEvent.Block => (int)What.Block,
            ChargeEvent.Stun => (int)What.Stun,
            ChargeEvent.SkillUse => (int)What.SkillUse,
            ChargeEvent.Hit => (int)What.SkillHit,
            ChargeEvent.FlaskUse => (int)What.FlaskUse,
            ChargeEvent.Inflict => (int)What.Inflict,
            AreaEnterEvent => (int)What.AreaEnter,
            AreaMadeEvent => (int)What.AreaMade,
            CustomRuleEvent => (int)What.Custom,
            DeathRuleEvent => (int)What.Death,
            _ => -1,
        };
        if (what >= 0) Run(player, e, what);
    }

    /// <summary>A flask was used: a kill before the next stat frame configures its after-kill rules again first, with the
    /// flask's effect. Spent charges are not in <see cref="PlayerInventories.Changes"/>.</summary>
    internal static void FlaskUsed(Player player)
    {
        if (Enabled && CurrentFor(player).HasAfterKillRules && ConfiguredEquipment.TryGetValue(player, out var equipped))
            ConfiguredEquipment.AddOrUpdate(player, equipped with { Changes = -1 });
    }

    // The original kill event, at the point where the killer survived all recovery and losses.
    internal static void RunAfterKillRecovery(Player player, ChargeEvent.Kill kill)
    {
        if (!Enabled) return;
        // A projectile can land between an equipment swap or a flask use (FlaskUsed) and the next stat frame.
        var items = Game.ItemsOf(player);
        if (ConfiguredEquipment.TryGetValue(player, out var equipped)
            && (!ReferenceEquals(equipped.Items, items) || equipped.Changes != items.Changes))
        {
            var fresh = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Configure(player, fresh.GetValueOrDefault, Game.RuleSources(player), Game.SkillHasChanceStatFor(player));
        }
        Run(player, kill, (int)What.KillAfterRecovery);
    }

    static void Run(Player player, CombatEvent e, int what)
    {
        if (!TryEnterDispatch()) return;
        try
        {
            if (HasTriggerListeners)
            {
                string triggerName = e is CustomRuleEvent customEv ? customEv.Name : WhatNames[what];
                NotifyTriggerListeners(player, triggerName, e);
                if (what == (int)What.Hit && e is HitLanded { Critical: true })
                    NotifyTriggerListeners(player, "critical", e);
            }
            if (EnsureConfigured(player) is not { } live) return;
            var rules = Volatile.Read(ref live.ByWhat)[what];
            if (rules.Length == 0) return;
            double now = Game.AreaTime(player);
            foreach (var rule in rules)
            {
                if (e is ChargeEvent.FlaskUse used && rule.Source is { ItemId: not 0 } carrier && carrier.ItemId != used.ItemId) continue;
                if (e is CustomRuleEvent custom && rule.Rule.EventName is { } wanted && !wanted.Equals(custom.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (e is DeathRuleEvent death && rule.Rule.DeathWhose is { } whose && !whose.Equals(death.Whose, StringComparison.OrdinalIgnoreCase)) continue;
                ExecuteMatchedRule(player, live, rule, e, what, now);
            }
        }
        finally
        {
            ExitDispatch();
        }
    }

    static void ExecuteMatchedRule(Player player, Live live, LiveRule rule, CombatEvent e, int what, double now)
    {
        if (rule.Rule.Who is { } who && who != e.Who) return;
        // A minion acts on its own stats: "anyone's" means the character and what it places (totems, traps, mines),
        // whose hits use the character's stats. A rule is for minions only when it names them.
        if (rule.Rule.Who is null && e.Who == CombatActors.Minion) return;
        if (rule.Rule.Chains && e.Depth > rule.Rule.MaxDepth && LoopGuard) return;
        if (!Passes(rule, e, player)) return;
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
        if (rule.Rule.Chance.AtFire) chance = rule.Rule.Chance.ForEvent(chance, player, e, rule.Source);
        chance *= ChanceScale;
        if (chance <= 0) return;
        if (rule.Rule.RollIntegerPercent)
        {
            if (Game.AreaRng(player).Next(100) >= chance) return;
        }
        else if (chance < 100 && Game.AreaRng(player).NextDouble() * 100 >= chance) return;
        bool limited = rule.Cooldown > 0 || rule.Rule.HasUsesLimit;
        if (limited)
        {
            if (what == (int)What.AreaEnter && !HasAreaEnterCharUse(player, live, rule)) return;
            lock (live)
                if (!live.HasUse(rule, now)) return;
        }
        bool useTaken = !limited;
        bool failed = false;
        foreach (var effect in rule.Do)
        {
            if (!useTaken && effect.Kind.Pays is null)
            {
                lock (live)
                    if (!live.TakeUse(rule, now)) { failed = true; break; }
                useTaken = true;
            }
            var values = effect.Values;
            if (effect.AtFire is { } written)
            {
                values = (double[])values.Clone();
                for (int n = 0; n < values.Length; n++)
                    if (written[n].AtFire) values[n] = written[n].ForEvent(values[n], player, e, rule.Source);
            }
            var fire = new Fire(player, e, now, effect.Kind, values, effect.Names, effect.Data) { Source = rule.Source, Stat = rule.Rule.Key };
            if (effect.Delay > 0)
            {
                if (!useTaken)
                {
                    lock (live)
                        if (!live.TakeUse(rule, now)) { failed = true; break; }
                    useTaken = true;
                }
                var capturedFire = fire;
                var table = live.Table!;
                Game.ScheduleRuleTimerLocked(player, effect.Delay, effect.RepeatSeconds, effect.RepeatCount, null,
                    at => capturedFire with { Now = at }, Game.AreaTime(player), () => IsCurrent(player, table));
                continue;
            }
            bool tookForPay = false;
            bool hadUseEntry = false;
            (int Held, double NextAt) previousUse = default;
            if (!useTaken && effect.Kind.Pays is not null)
            {
                lock (live)
                    if (!live.TryTakeUse(rule, now, out hadUseEntry, out previousUse)) { failed = true; break; }
                useTaken = true;
                tookForPay = true;
            }
            bool goesOn = true;
            try
            {
                if (effect.Kind.Pays is { } pays) goesOn = pays(fire);
                else effect.Kind.Run(fire);
            }
            catch (Exception ex) { Console.WriteLine($"[rules] {rule.Rule.Stat}: the effect {effect.Kind.Name} failed: {ex.Message}"); }
            if (!goesOn)
            {
                if (tookForPay)
                {
                    lock (live) live.RestoreUse(rule, hadUseEntry, previousUse);
                    useTaken = false;
                }
                failed = true;
                break;
            }
            if (effect.RepeatSeconds > 0 && effect.RepeatCount > 1)
            {
                if (!useTaken)
                {
                    lock (live)
                        if (!live.TakeUse(rule, now)) { failed = true; break; }
                    useTaken = true;
                }
                var capturedFire = fire;
                var table = live.Table!;
                int remainingRepeats = effect.RepeatCount - 1;
                Game.ScheduleRuleTimerLocked(player, effect.RepeatSeconds, effect.RepeatSeconds, remainingRepeats, null,
                    at => capturedFire with { Now = at }, Game.AreaTime(player), () => IsCurrent(player, table));
            }
        }
        if (failed) return;
        if (!useTaken)
            lock (live)
                if (!live.TakeUse(rule, now)) return;
        if (limited && what == (int)What.AreaEnter)
            RecordAreaEnterCharUse(player, rule);
        if (Fired.Any)
        {
            string text = $"{(rule.Source is { } from ? from.Label + ": " : "")}{rule.Rule.Stat} on {WhatNames[what]}: {Describe(rule)}";
            foreach (var (owner, run) in Fired.Subscribers(player))
                try { run(player, text); }
                catch (Exception ex) { Console.WriteLine($"[events] {owner}: EffectRules.Fired failed: {ex.Message}"); }
        }
        if (PostTrigger.Any)
        {
            var triggered = new RuleTriggeredEvent(player, rule.Rule.Stat, rule.Rule.Key, WhatNames[what], e, now, rule.Source);
            foreach (var (owner, run) in PostTrigger.Subscribers(player))
                GameEventOwners.Guard(owner, nameof(PostTrigger), () => run(triggered));
        }
    }

    // A summed chance for this event: every term whose fact the event has, the actor's own value and the skill's.
    static double SummedChance(Rule rule, int[] held, CombatEvent e, Player player)
    {
        long chance = 0;
        var terms = rule.Sum!;
        for (int i = 0; i < terms.Length; i++)
        {
            if (terms[i].Fact is { } fact && (terms[i].Predicate?.Invoke(player, e, null) ?? Fact(fact, e, player)) == terms[i].Not) continue;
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
        if (!check.Counts)
        {
            bool holds = check.Predicate is { } pred
                ? pred(player, e, live.Source)
                : check.Kind != FactKind.Dynamic
                    ? EvalCompiledFact(check.Kind, check.Arg, e, player, live.Source, live.Rule)
                    : Fact(check.Fact, e, player, live.Source, live.Rule);
            return holds != check.Not;
        }
        double n = Number(live, i, e, player);
        bool within = n >= live.Bounds![2 * i] && n <= live.Bounds[2 * i + 1];
        return within != check.Not;
    }

    static bool EvalCompiledFact(FactKind kind, string? arg, CombatEvent e, Player player, Source? source, Rule? rule) => kind switch
    {
        FactKind.LowLife => Game.PlayerIsLowLife(player),
        FactKind.FullLife => Game.PlayerIsFullLife(player),
        FactKind.AllEquippedElder => Game.AllEquippedItemsAreElder(player),
        FactKind.WasNotChilledBefore => e switch
        {
            ChargeEvent.Inflict inf => inf.WasNotChilledBefore,
            HitLanded hl => hl.WasNotChilledBefore,
            _ => false,
        },
        FactKind.AreaIs => Game.AreaMatchesKind(player, e, arg!),
        FactKind.DuringFlask => Game.PlayerDuringFlask(player, arg!, source),
        FactKind.HasBuff => Game.PlayerHasBuff(player, arg!),
        FactKind.ItemIs => Game.ItemMatchesCheck(player, source, e, arg!),
        FactKind.WornSlot => Game.MatchesWornSlot(player, source, arg!),
        FactKind.SourceIs => Game.MatchesSourceSpec(player, source, rule, arg!),
        FactKind.SelfState => Game.PlayerSelfState(player, arg!, e),
        FactKind.EnemyImmune => Game.MonsterIsImmune(e.Monster, arg!),
        FactKind.EnemyAvoids => Game.MonsterAvoids(player, e.Monster, arg!),
        FactKind.Recently => Game.PlayerRecentEvent(player, arg!),
        _ => false,
    };

    // A check's number: a live count now, or a build-time one worked out with the rule (LiveRule.Counted).
    static double Number(LiveRule live, int i, CombatEvent e, Player player) =>
        live.Counted is { } counted && !double.IsNaN(counted[i])
            ? counted[i]
            : live.Rule.Checks[i].Count is { } count
                ? (count.LiveWithSource is { } ls ? ls(player, e, live.Source) : count.Live?.Invoke(player, e) ?? 0)
                : 0;

    // A hit's facts about the monster are read from the monster when a rule asks (the hit is raised inside the
    // Monsters lock): nothing is worked out for a hit no rule checks.
    static bool Fact(string fact, CombatEvent e, Player player, Source? source = null, Rule? rule = null)
    {
        switch (fact)
        {
            case "low_life": return Game.PlayerIsLowLife(player);
            case "full_life": return Game.PlayerIsFullLife(player);
            case "all_equipped_elder": return Game.AllEquippedItemsAreElder(player);
            case "was_not_chilled_before":
                return e switch
                {
                    ChargeEvent.Inflict inf => inf.WasNotChilledBefore,
                    HitLanded hl => hl.WasNotChilledBefore,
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
        if (fact.StartsWith("source_is:", StringComparison.Ordinal))
            return Game.MatchesSourceSpec(player, source, rule, fact[10..]);
        if (fact.StartsWith("self_", StringComparison.Ordinal))
            return Game.PlayerSelfState(player, fact[5..], e);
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
            ("ignited", ChargeEvent.Inflict { Monster: { } im }) => im.Ignites.BurningAt(Game.ProjectileWorldTime(player)),
            ("bleeding", ChargeEvent.Inflict { Monster: { } im }) => im.Bleeds.BurningAt(Game.ProjectileWorldTime(player)),
            ("poisoned", ChargeEvent.Inflict { Monster: { } im }) => im.Poisons.Stacks(Game.ProjectileWorldTime(player)) > 0,
            (_, ChargeEvent.Inflict { Monster: { } inflicted }) => Rarity(fact, inflicted.Rarity),
            ("spell", HitLanded h) => h.Spell,
            ("spell", ChargeEvent.Block b) => b.Spell,
            ("attack", HitLanded h) => !h.Spell,
            ("attack", ChargeEvent.Block b) => !b.Spell,
            ("killed", HitLanded h) => h.Killed,
            ("frozen", HitLanded { Monster: { } m } h) => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("frozen", ChargeEvent.Kill k) => k.Frozen,
            ("bleeding", HitLanded { Monster: { } m } h) => m.Bleeds.BurningAt(h.At ?? Game.ProjectileWorldTime(player)),
            ("ignited", HitLanded { Monster: { } m } h) => m.Ignites.BurningAt(h.At ?? Game.ProjectileWorldTime(player)),
            // A kill is read after the death, which ends the monster's ignites and bleeds: they keep that it died with one.
            ("ignited", ChargeEvent.Kill { Monster: { } m }) => DiedWith(player, m.Ignites),
            ("bleeding", ChargeEvent.Kill { Monster: { } m }) => DiedWith(player, m.Bleeds),
            ("marked", HitLanded { Monster: { } m } h) => m.HasCurses && m.Curses.HasMark(player.Id, h.At ?? Game.ProjectileWorldTime(player)),
            // The monster's state as the hit found it (the event is raised before the hit's own ailments and debuffs).
            // Read at the hit's own time where its site gave one.
            ("poisoned", HitLanded { Monster: { } m } h) => m.Poisons.Stacks(h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("chilled", HitLanded { Monster: { } m } h) => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("shocked", HitLanded { Monster: { } m } h) => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, h.At ?? Game.ProjectileWorldTime(player)) > 0,
            ("blinded", HitLanded h) => h.MonsterId != 0 && Game.Blinded(player, h.MonsterId, h.At ?? Game.ProjectileWorldTime(player)),
            ("cursed", HitLanded { Monster: { } m } h) => Game.CursedNow(m, h.At ?? Game.ProjectileWorldTime(player)),
            ("enemy_full_life", HitLanded h) => h.EnemyWasFullLife,
            ("has_mark", HitLanded h) => Game.HasMarkedEnemy(player, h.At ?? Game.ProjectileWorldTime(player)),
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
    public static (int Rules, int Kinds) Counts() { var table = Current(); return (table.Rules.Length, table.KindCount); }
}
