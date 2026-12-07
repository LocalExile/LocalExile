using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

public static partial class EffectRules
{
    // Read once at startup. Families with a C# fallback use it when the setting is 0.
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("Game_EFFECT_RULES") != "0";

    /// <summary>Fast-path compiled tables for hot per-hit / per-kill / per-block charge, recovery, onslaught,
    /// mark, and block-trigger rules inside the unified data-driven engine.</summary>
    public sealed class FastPathSet
    {
        public sealed record MarkRule(uint Stat, bool RareOrUnique, bool RequiresNoMark);
        sealed record OnslaughtRule(uint[] Stats, bool Roll, double Seconds, uint? DurationStat, bool FromRoll);

        enum Actor { Player, Minion, Monster }

        sealed class ChargeRuleLists
        {
            public readonly Dictionary<(string Event, Actor Actor), SortedDictionary<long, ChargeGains.Rule[]>> ByEvent = [];
            public readonly HashSet<(string Event, Actor Actor, uint Stat)> Stats = [];

            public ChargeGains.Rule[] Of(string trigger, Actor actor) =>
                ByEvent.TryGetValue((trigger, actor), out var rules) ? [.. rules.Values.SelectMany(r => r)] : [];

            public (uint Stat, ChargeType Type)[] Pairs(string trigger, Actor actor) =>
                [.. Of(trigger, actor).Select(r => (r.Stat, r.Type!.Value))];
        }

        sealed class RecoveryPool
        {
            public readonly HashSet<uint> Sources = [];
            public readonly List<uint> Flat = [], PerLevel = [], Percent = [];
            (uint Flat, uint PerLevel, uint Percent)? primary;
            uint? secondPercent;

            public void Compile()
            {
                if (Flat is [var flat] && PerLevel is [var perLevel] && Percent.Count is 1 or 2)
                {
                    primary = (flat, perLevel, Percent[0]);
                    if (Percent.Count == 2) secondPercent = Percent[1];
                }
            }

            public (int Flat, int PerLevel, int Percent) Parts(Func<uint, int> get, bool recoverPercent)
            {
                if (primary is not { } keys)
                {
                    return (ActorScale.Saturate(Sum(Flat, get)),
                        ActorScale.Saturate(Sum(PerLevel, get)),
                        recoverPercent ? ActorScale.Saturate(Sum(Percent, get)) : 0);
                }
                int flat = get(keys.Flat), perLevel = get(keys.PerLevel);
                if (!recoverPercent) return (flat, perLevel, 0);
                int percent = get(keys.Percent);
                if (secondPercent is uint second) percent = ActorScale.Saturate((long)percent + get(second));
                return (flat, perLevel, percent);
            }
        }

        static long Sum(List<uint> keys, Func<uint, int> get)
        {
            long sum = 0;
            foreach (uint key in keys) sum += get(key);
            return sum;
        }

        readonly List<OnslaughtRule> onKill = [];
        readonly RecoveryPool lifeOnKill = new(), manaOnKill = new(), shieldOnKill = new();
        readonly List<uint> ignitedLife = [], chilledLifePct = [], shockedShield = [], frozenMana = [];
        readonly (uint Ignited, uint Chilled, uint Shocked, uint Frozen)? elementalStats;
        readonly List<MarkRule> onHit = [];
        readonly HashSet<uint> blockSupportStats = [];
        readonly ConcurrentDictionary<(SkillCatalog Skills, int Effect, int Level), MarkRule[]> grantedMarks = new();
        readonly IReadOnlyList<ChargeGains.Rule> killCharges, hitCharges, whenHitCharges, blockCharges, stunCharges, skillUseCharges;
        internal readonly IReadOnlyList<ChargeGains.Rule> MinionKillCharges, MinionHitCharges;
        internal readonly (uint Stat, ChargeType Type)[] MonsterHitCharges, MonsterWhenHitCharges;
        internal readonly uint[] AllChargeStats;
        internal readonly bool NeedsRareHit;
        internal readonly HashSet<string> ClaimedRuleIds = new(StringComparer.Ordinal);

        internal FastPathSet(IReadOnlyList<GameDataStore.FxRuleRow> rows)
        {
            var charges = new ChargeRuleLists();
            foreach (var row in rows)
            {
                if (!IsFastPathCandidate(row)) continue;
                ClaimedRuleIds.Add(row.Id);
                CompileFastPath(row, charges);
            }
            if (ignitedLife is [var ignited] && chilledLifePct is [var chilled] && shockedShield is [var shocked] && frozenMana is [var frozen])
                elementalStats = (ignited, chilled, shocked, frozen);
            lifeOnKill.Compile();
            manaOnKill.Compile();
            shieldOnKill.Compile();
            killCharges = charges.Of("kill", Actor.Player);
            hitCharges = charges.Of("hit", Actor.Player);
            whenHitCharges = charges.Of("when_hit", Actor.Player);
            blockCharges = charges.Of("block", Actor.Player);
            stunCharges = charges.Of("stun", Actor.Player);
            skillUseCharges = charges.Of("skill_use", Actor.Player);
            MinionKillCharges = charges.Of("kill", Actor.Minion);
            MinionHitCharges = charges.Of("hit", Actor.Minion);
            MonsterHitCharges = charges.Pairs("hit", Actor.Monster);
            MonsterWhenHitCharges = charges.Pairs("when_hit", Actor.Monster);
            AllChargeStats = [.. charges.Stats.Select(s => s.Stat).Distinct()];
            NeedsRareHit = onHit.All(rule => rule.RareOrUnique);
        }

        internal IReadOnlyList<ChargeGains.Rule> PlayerCharges(ChargeEvent e) => e switch
        {
            ChargeEvent.Kill => killCharges,
            ChargeEvent.Hit => hitCharges,
            ChargeEvent.WhenHit => whenHitCharges,
            ChargeEvent.Block => blockCharges,
            ChargeEvent.Stun => stunCharges,
            ChargeEvent.SkillUse => skillUseCharges,
            _ => [],
        };

        internal bool HasBlockRules => blockSupportStats.Count != 0;
        internal bool TriggersOnBlock(IReadOnlyList<(uint Key, int Value)> stats) =>
            stats.Any(s => s.Value != 0 && blockSupportStats.Contains(s.Key));

        internal KillRecovery BuildKillRecovery(Func<uint, int> get, int level, bool life, bool shield)
        {
            var (lifeBase, lifePerLevel, lifePct) = lifeOnKill.Parts(get, life);
            var (manaBase, manaPerLevel, manaPct) = manaOnKill.Parts(get, true);
            var (esBase, esPerLevel, esPct) = shield ? shieldOnKill.Parts(get, true) : default;
            int lifeGain = KillRecovery.ComputeLifeGained(lifeBase, lifePerLevel, level, life);
            int computedLifePct = KillRecovery.ComputeLifePct(lifePct, life);
            int mana = KillRecovery.ComputeManaGained(manaBase, manaPerLevel, level);
            int computedManaPct = KillRecovery.ComputeManaPct(manaPct, 0);
            int es = KillRecovery.ComputeEnergyShieldGained(esBase, esPerLevel, level, shield);
            int computedEsPct = KillRecovery.ComputeEnergyShieldPct(esPct, shield);
            var elemental = elementalStats is { } keys
                ? new KillRecovery.Ailing(life ? get(keys.Ignited) : 0, life ? get(keys.Chilled) : 0, shield ? get(keys.Shocked) : 0, get(keys.Frozen))
                : new KillRecovery.Ailing(life ? ActorScale.Saturate(Sum(ignitedLife, get)) : 0, life ? ActorScale.Saturate(Sum(chilledLifePct, get)) : 0,
                    shield ? ActorScale.Saturate(Sum(shockedShield, get)) : 0, ActorScale.Saturate(Sum(frozenMana, get)));
            return new(lifeGain, computedLifePct, mana, computedManaPct, es, computedEsPct)
            {
                When = elemental with
                {
                    PoisonedLifePct = life ? get(Stat.RecoverPctMaximumLifeOnKillingPoisonedEnemy) : 0,
                    LifePermyriadPerPoison = life ? get(Stat.RecoverPermyriadMaximumLifePerPoisonOnEnemyOnKill) : 0,
                    CursedLifePct = life ? get(Stat.RecoverPctMaximumLifeOnKillingCursedEnemy) : 0,
                    CursedEnergyShieldPct = shield ? get(Stat.RecoverPctMaximumEnergyShieldOnKillingCursedEnemy) : 0,
                    LifePctPerWither = life ? get(Stat.LifeGainedOnKillPerWitherStackOnSlainEnemyPct) : 0,
                }
            };
        }

        internal IReadOnlyList<(int Chance, double Seconds)> OnslaughtRolls(Func<uint, int> get)
        {
            List<(int, double)>? rolls = null;
            foreach (var rule in onKill)
            {
                int own = 0;
                foreach (uint stat in rule.Stats) own = Math.Max(own, get(stat));
                if (own <= 0) continue;
                int ms = rule.FromRoll ? own : rule.DurationStat is uint duration ? get(duration) : 0;
                (rolls ??= []).Add((rule.Roll ? own : 100, ms > 0 ? ms / 1000d : rule.Seconds));
            }
            return rolls is null ? [] : rolls;
        }

        internal MarkRule[] Marks(SkillCatalog skills, WornGrantedSkills.Grant grant)
        {
            if (MarkFamily(grant.EffectId) is null) return [];
            return grantedMarks.GetOrAdd((skills, grant.Effect, grant.Level), key =>
            {
                var stats = key.Skills.EffectStats(key.Effect, key.Level);
                return [.. onHit.Where(rule => stats.Any(s => s.Item1 == rule.Stat && s.Item2 != 0))];
            });
        }

        internal static bool IsFastPathCandidate(GameDataStore.FxRuleRow row)
        {
            if (row.Id == "granted_mark") return true;
            if (row.When.Count == 1 && row.When[0].Trigger == "kill_after_recovery") return false;
            if (row.Position is not null) return true;
            if (row.When.Count == 0 || row.Do.Count == 0) return false;
            string trigger = row.When[0].Trigger;
            var firstDo = row.Do[0];
            if (row.Do.All(d => (d.Action, d.Target) == ("charge", "self")) && HasJsonProperty(firstDo.Args, "charge"))
                return true;
            if (trigger == "kill" && row.Do.Count == 1 && firstDo.Action == "recover" && firstDo.Target == "self"
                && IsEmptyJsonArray(firstDo.Timers)
                && !HasJsonProperty(firstDo.Args, "does") && !HasJsonProperty(firstDo.Args, "unit")
                && !HasJsonProperty(firstDo.Value, "scale")
                && (!HasJsonProperty(firstDo.Value, "per") || Matches(firstDo.Value, """{"from":"roll","per":"level"}"""))
                && (row.If.Count == 0 || (row.If.Count == 1 && row.If[0].Condition is "enemy_ignited_at_death" or "enemy_chilled_at_death" or "enemy_shocked_at_death" or "enemy_frozen_at_death")))
                return true;
            if (trigger == "kill" && row.Do.Count == 1 && firstDo.Action == "buff" && firstDo.Target == "self"
                && Matches(firstDo.Args, """{"buff":"onslaught"}""")
                && row.Sources.All(s => s.Kind == "stat")
                && (row.If.Count == 0 || (row.If.Count == 1 && row.If[0].Condition == "chance" && Matches(row.If[0].Args, """{"percent":{"from":"roll"}}"""))))
                return true;
            if (trigger == "hit" && row.Do.Count == 1 && firstDo.Action == "skill" && firstDo.Target == "enemy"
                && Matches(firstDo.Args, """{"skill":"granted"}""")
                && row.Sources.All(s => s.Kind == "skill")
                && row.If.Any(c => c.Condition == "has_mark"))
                return true;
            if (trigger == "block" && row.Do.Count == 1 && firstDo.Action == "skill" && firstDo.Target == "attacker"
                && Matches(firstDo.Args, """{"skill":"supported_socketed"}"""))
                return true;
            return false;
        }

        static bool HasJsonProperty(string json, string prop)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}") return false;
            try { return JsonNode.Parse(json) is JsonObject obj && obj.ContainsKey(prop); }
            catch (JsonException) { return false; }
        }

        static bool IsEmptyJsonArray(string json) =>
            json == "[]" || (json.Trim() == "[]" || (JsonNode.Parse(json) is JsonArray arr && arr.Count == 0));

        static readonly HashSet<string> ChargeEvents = ["kill", "hit", "when_hit", "block", "stun", "skill_use"];

        void CompileFastPath(GameDataStore.FxRuleRow row, ChargeRuleLists charges)
        {
            try
            {
                if (row.Status != "built" || row.Sources.Count == 0 || row.When.Count == 0 || row.Do.Count == 0)
                    throw new FormatException("expected a built rule with a source, a trigger and an action");
                string trigger = row.When[0].Trigger;
                var (action, args, target, _, value, timers) = row.Do[0];
                bool chargeRule = (action, target) == ("charge", "self");
                if (row.Do.Count > 1 && !row.Do.All(d => (d.Action, d.Target) == ("charge", "self")))
                    throw new FormatException("only charge rules may have several actions");
                foreach (var d in row.Do)
                    if (!Matches(d.TargetArgs, "{}") || d.Action != "recover" && !Matches(d.Value, "{}"))
                        throw new FormatException("unsupported target or value arguments");
                var actors = new List<Actor>();
                foreach (var (eventName, eventArgs) in row.When)
                {
                    if (eventName != trigger) throw new FormatException("expected one event kind per rule");
                    Actor? actor = Matches(eventArgs, "{}") ? Actor.Player
                        : chargeRule && Matches(eventArgs, """{"who":"minion"}""") && trigger is "kill" or "hit" ? Actor.Minion
                        : chargeRule && Matches(eventArgs, """{"who":"monster"}""") && trigger is "hit" or "when_hit" ? Actor.Monster
                        : null;
                    if (actor is not { } who || actors.Contains(who))
                        throw new FormatException($"unsupported or duplicate {trigger} trigger with args {eventArgs}");
                    actors.Add(who);
                }
                if (row.Position is not null && !chargeRule) throw new FormatException($"unsupported position for {trigger} with {action}");
                var conditions = row.If.ToDictionary(c => c.Condition, StringComparer.Ordinal);
                bool Take(string name, string expected, bool negate = false)
                {
                    if (!conditions.Remove(name, out var c)) return false;
                    if (c.Group != 0 || c.Negate != negate || !Matches(c.Args, expected))
                        throw new FormatException($"unsupported {name} condition");
                    return true;
                }
                uint[] Sources(string kind) => [.. row.Sources.Select(source => source.Kind == kind
                    ? StatKey(source.Key) : throw new FormatException($"expected a {kind} source"))];

                switch (trigger, action, target)
                {
                    case ("kill", "recover", "self") when Matches(timers, "[]"):
                        string? condition = row.If.Count == 0 ? null : row.If[0].Condition;
                        if (condition != null) Take(condition, "{}");
                        CompileKillRecovery(args, value, Sources("stat"), condition);
                        break;
                    case ("kill", "buff", "self") when Matches(args, """{"buff":"onslaught"}"""):
                        var stats = Sources("stat");
                        bool roll = Take("chance", """{"percent":{"from":"roll"}}""");
                        var (seconds, durationStat, fromRoll) = Duration(timers);
                        if (stats.Length > 1 && (roll || !fromRoll))
                            throw new FormatException("multiple duration sources require a guaranteed gain from their strongest roll");
                        onKill.Add(new(stats, roll, seconds, durationStat, fromRoll));
                        break;
                    case (_, "charge", "self") when ChargeEvents.Contains(trigger):
                        CompileCharges(row, trigger, actors, conditions, Take("chance", """{"percent":{"from":"roll"}}"""),
                            Sources("stat"), charges);
                        break;
                    case ("hit", "skill", "enemy") when Matches(args, """{"skill":"granted"}""") && Matches(timers, "[]"):
                        bool rare = Take("enemy_rarity", """{"is":"rare_or_unique"}""");
                        bool unmarked = Take("has_mark", "{}", negate: true);
                        if (!Take("cooldown", """{"seconds":{"from":"source","name":"cooldown"}}"""))
                            throw new FormatException("granted marks require the skill's cooldown");
                        foreach (var stat in Sources("skill")) onHit.Add(new(stat, rare, unmarked));
                        break;
                    case ("block", "skill", "attacker") when Matches(args, """{"skill":"supported_socketed"}""") && Matches(timers, "[]"):
                        foreach (var stat in Sources("skill")) blockSupportStats.Add(stat);
                        break;
                    default:
                        throw new FormatException($"unsupported {trigger} trigger with {action} action on {target}, args {args}, timers {timers}");
                }
                if (conditions.Count != 0)
                    throw new FormatException($"unsupported condition {conditions.Keys.First()} for {trigger}");
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
            {
                throw new InvalidDataException($"Invalid fx rule '{row.Id}': {ex.Message}", ex);
            }
        }

        void CompileKillRecovery(string args, string value, uint[] sources, string? condition)
        {
            if (JsonNode.Parse(args) is not JsonObject recovery) throw new FormatException("expected a recovery pool");
            string? name = (string?)recovery["pool"];
            var pool = name switch
            {
                "life" => lifeOnKill,
                "mana" => manaOnKill,
                "energy shield" => shieldOnKill,
                _ => throw new FormatException("unknown recovery pool"),
            };
            var amounts = recovery.Count switch
            {
                1 when Matches(value, """{"from":"roll"}""") => pool.Flat,
                1 when Matches(value, """{"from":"roll","per":"level"}""") => pool.PerLevel,
                2 when (string?)recovery["of"] == "maximum" && Matches(value, """{"from":"roll"}""") => pool.Percent,
                _ => throw new FormatException("expected flat, per-level or percent-of-maximum recovery from the roll"),
            };
            if (condition != null)
            {
                amounts = (condition, name) switch
                {
                    ("enemy_ignited_at_death", "life") when amounts == pool.Flat => ignitedLife,
                    ("enemy_chilled_at_death", "life") when amounts == pool.Percent => chilledLifePct,
                    ("enemy_shocked_at_death", "energy shield") when amounts == pool.Flat => shockedShield,
                    ("enemy_frozen_at_death", "mana") when amounts == pool.Flat => frozenMana,
                    _ => throw new FormatException($"unsupported {condition} condition for this recovery amount"),
                };
            }
            foreach (uint stat in sources)
            {
                if (!pool.Sources.Add(stat))
                    throw new FormatException($"{Program.Stats.Name(stat)} already supplies this recovery pool on kill");
                amounts.Add(stat);
            }
        }

        static void CompileCharges(GameDataStore.FxRuleRow row, string trigger, List<Actor> actors,
            Dictionary<string, (int Group, string Condition, bool Negate, string Args)> conditions, bool chance, uint[] sources,
            ChargeRuleLists charges)
        {
            if (row.Position is not long position) throw new FormatException("expected a position");
            bool player = actors.Contains(Actor.Player);
            static bool ActorKnows(string condition, string trigger) => (condition, trigger) is
                ("critical", "hit") or ("enemy_frozen_at_death", "kill") or ("enemy_poison_count_at_death", "kill");
            if (actors.Any(a => a != Actor.Player) && (!chance || conditions.Keys.Any(c => !ActorKnows(c, trigger))
                    || actors.Contains(Actor.Monster) && conditions.Count != 0))
                throw new FormatException("a minion or monster charge rule needs a chance and supports only the conditions its actor knows");
            var checks = new List<Func<ChargeEvent, WeaponProfile, bool>>();
            foreach (var (name, (group, _, negate, args)) in conditions.ToArray())
            {
                if (group != 0) throw new FormatException($"unsupported {name} condition group");
                var check = ChargeCondition(trigger, name, JsonNode.Parse(args) as JsonObject ?? [], negate, player);
                checks.Add(negate ? (e, w) => !check(e, w) : check);
                conditions.Remove(name);
            }
            Func<ChargeEvent, bool> isEvent = trigger switch
            {
                "kill" => static e => e is ChargeEvent.Kill,
                "hit" => static e => e is ChargeEvent.Hit,
                "when_hit" => static e => e is ChargeEvent.WhenHit,
                "block" => static e => e is ChargeEvent.Block,
                "stun" => static e => e is ChargeEvent.Stun,
                _ => static e => e is ChargeEvent.SkillUse,
            };
            Func<ChargeEvent, WeaponProfile, bool>[] all = [.. checks];
            bool When(ChargeEvent e, WeaponProfile w)
            {
                if (!isEvent(e)) return false;
                foreach (var check in all)
                    if (!check(e, w)) return false;
                return true;
            }
            var outcomes = row.Do.Select(d => ChargeOutcome(d.Args, d.Timers)).ToArray();
            if (actors.Any(a => a != Actor.Player) && outcomes.Any(o => o.Type is null || o.Does != ChargeGains.Outcome.Gain))
                throw new FormatException("a minion or monster charge rule gains one named charge");
            ChargeGains.Rule[] rules = [.. sources.SelectMany(stat => outcomes.Select(o => new ChargeGains.Rule(stat, o.Type, When, !chance, o.Does)))];
            foreach (var actor in actors)
            {
                foreach (uint stat in sources)
                    if (!charges.Stats.Add((trigger, actor, stat)))
                        throw new FormatException($"{Program.Stats.Name(stat)} already has a {trigger} charge rule");
                var byPosition = charges.ByEvent.TryGetValue((trigger, actor), out var known) ? known : charges.ByEvent[(trigger, actor)] = [];
                if (!byPosition.TryAdd(position, rules)) throw new FormatException($"position {position} is already taken for {trigger}");
            }
        }

        static (ChargeType? Type, ChargeGains.Outcome Does) ChargeOutcome(string args, string timers)
        {
            if (!Matches(timers, "[]") || JsonNode.Parse(args) is not JsonObject charge || charge.Count is < 1 or > 2
                || charge["charge"]?.GetValue<string>() is not string name)
                throw new FormatException("expected a named charge");
            ChargeType? type = name == "random" ? null : Charges.Parse(name) ?? throw new FormatException($"unknown charge '{name}'");
            var does = (charge.Count == 2 ? (string?)charge["does"] : "gain") switch
            {
                "gain" => ChargeGains.Outcome.Gain,
                "to_maximum" => ChargeGains.Outcome.ToMaximum,
                "lose_all" => ChargeGains.Outcome.LoseAll,
                "lose_one" => ChargeGains.Outcome.LoseOne,
                var other => throw new FormatException($"unknown charge outcome '{other}'"),
            };
            if (type is null && does != ChargeGains.Outcome.Gain) throw new FormatException("a random charge can only be gained");
            return (type, does);
        }

        static Func<ChargeEvent, WeaponProfile, bool> ChargeCondition(string trigger, string name, JsonObject args, bool negate,
            bool player)
        {
            string? Is() => args.Count == 1 ? (string?)args["is"] : null;
            bool NoArgs() => args.Count == 0;
            Func<ChargeEvent, WeaponProfile, bool>? check = (trigger, name) switch
            {
                ("hit", "critical") when NoArgs() => static (e, _) => e is ChargeEvent.Hit { Critical: true },
                ("when_hit", "critical") when NoArgs() => static (e, _) => e is ChargeEvent.WhenHit { Critical: true },
                ("hit", "skill_type") when !negate => Is() switch
                {
                    "melee" => static (e, w) => e is ChargeEvent.Hit h && ChargeGains.Melee(h, w),
                    "attack" => static (e, _) => e is ChargeEvent.Hit { Spell: false },
                    _ => null,
                },
                ("stun", "skill_type") when !negate && Is() == "melee" => static (e, _) => e is ChargeEvent.Stun { Melee: true },
                ("block", "skill_type") when !negate => Is() switch
                {
                    "attack" => static (e, _) => e is ChargeEvent.Block { Spell: false },
                    "spell" => static (e, _) => e is ChargeEvent.Block { Spell: true },
                    _ => null,
                },
                ("skill_use", "skill_type") when !negate => Is() switch
                {
                    "vaal" => static (e, _) => e is ChargeEvent.SkillUse { Vaal: true },
                    "curse" => static (e, _) => e is ChargeEvent.SkillUse { Curse: true },
                    "trap" => static (e, _) => e is ChargeEvent.SkillUse { Trap: true },
                    _ => null,
                },
                ("hit" or "kill", "equipment") when !negate && player => Is() switch
                {
                    "holding_shield" => static (_, w) => w.Shield,
                    "dual_wielding" => static (_, w) => w.DualWield,
                    "wand" => static (_, w) => w.Wand,
                    "claw_or_dagger" => static (_, w) => w.Claw || w.Dagger,
                    _ => null,
                },
                ("hit", "enemy_rarity") when !negate => Is() switch
                {
                    "rare_or_unique" => static (e, _) => e is ChargeEvent.Hit { Rarity: MonsterRarity.Rare or MonsterRarity.Unique },
                    "unique" => static (e, _) => e is ChargeEvent.Hit { Rarity: MonsterRarity.Unique },
                    _ => null,
                },
                ("hit", "enemy_frozen") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Frozen: true },
                ("hit", "enemy_bleeding") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Bleeding: true },
                ("hit", "enemy_no_armour") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { NoArmour: true },
                ("hit", "enemy_no_evasion") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { NoEvasion: true },
                ("hit", "enemy_marked") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Marked: true },
                ("hit", "enemy_killed") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Killed: true },
                ("hit", "self_bleeding") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { SelfBleeding: true },
                ("hit", "self_poisoned") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { SelfPoisoned: true },
                ("hit", "primary_target") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Primary: true },
                ("hit", "used_skill") when !negate && UsedSkills(args) is { } hitSkills =>
                    (e, _) => e is ChargeEvent.Hit { SkillEffect: { } skill } && hitSkills(skill),
                ("stun", "used_skill") when !negate && UsedSkills(args) is { } stunSkills =>
                    (e, _) => e is ChargeEvent.Stun { SkillEffect: { } skill } && stunSkills(skill),
                ("kill", "enemy_frozen_at_death") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Kill { Frozen: true },
                ("kill", "enemy_poison_count_at_death") when args.Count == 1 && args["at_least"] is JsonValue bound
                    && bound.TryGetValue<int>(out int threshold) && threshold >= 0 =>
                    (e, _) => e is ChargeEvent.Kill kill && kill.Poisons >= threshold,
                _ => null,
            };
            return check ?? throw new FormatException($"unsupported {name} condition for {trigger}");
        }

        static Func<string, bool>? UsedSkills(JsonObject args)
        {
            if (args.Count != 1) return null;
            if (args["id"] is JsonValue single && single.TryGetValue<string>(out var id) && !string.IsNullOrWhiteSpace(id))
                return skill => skill == id;
            if (args["ids"] is not JsonArray { Count: > 0 } multiple) return null;
            var skills = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in multiple)
                if (entry is not JsonValue value || !value.TryGetValue<string>(out var skill)
                    || string.IsNullOrWhiteSpace(skill) || !skills.Add(skill)) return null;
            return skills.Contains;
        }

        static bool Matches(string json, string expected)
        {
            if (string.Equals(json, expected, StringComparison.Ordinal)) return true;
            return JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(expected));
        }

        static uint StatKey(string name) => Program.Stats.Key(name) ?? throw new FormatException($"unknown stat '{name}'");

        static (double Seconds, uint? Stat, bool FromRoll) Duration(string json)
        {
            if (JsonNode.Parse(json) is not JsonArray { Count: 1 } timers || timers[0] is not JsonObject { Count: 2 } timer
                || (string?)timer["timer"] != "duration" || timer["seconds"] is not JsonObject seconds)
                throw new FormatException("expected one duration timer in seconds");
            if (seconds.Count == 1 && seconds["fixed"] is JsonValue fixedValue)
                return (PositiveSeconds(fixedValue), null, false);
            if ((double?)seconds["scale"] == 0.001)
            {
                if (seconds.Count == 2 && (string?)seconds["from"] == "roll") return (0, null, true);
                if (seconds.Count == 4 && (string?)seconds["from"] == "stat" && (string?)seconds["stat"] is string stat
                    && seconds["fallback"] is JsonValue fallback) return (PositiveSeconds(fallback), StatKey(stat), false);
            }
            throw new FormatException("expected fixed seconds, roll milliseconds or stat milliseconds with fallback seconds");
        }

        static double PositiveSeconds(JsonValue value) =>
            value.TryGetValue<double>(out var seconds) && double.IsFinite(seconds) && seconds > 0
                ? seconds : throw new FormatException("duration must be a finite positive number");
    }

    sealed record FastCache(int Revision, int OverlayVersion, FastPathSet Set);
    static readonly RuleTable<GameData.Snapshot, FastPathSet> FastTables = new();
    static volatile FastCache? _fastCache;

    /// <summary>Typed fast-path views of the currently active rules (charges, kill recovery, onslaught, marks, block triggers).</summary>
    public static FastPathSet Fast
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
                    ? FastTables.GetValue(snapshot, static s => new(s.FxRules))
                    : new FastPathSet(rows);
                _fastCache = new(snapshot.Revision, added, set);
                return set;
            }
        }
    }

    internal static FastPathSet FastFor(Player? player) =>
        _scopedCount == 0 || player is null ? Fast : CurrentFor(player).Fast;
    internal static FastPathSet FastFor(LeagueRuntime? league) =>
        _scopedCount == 0 || league is null ? Fast : Current(league).Fast;

    /// <summary>The mark family prefix for a triggered mark granted skill id (or null if not a triggered mark).</summary>
    public static string? MarkFamily(string effect)
    {
        const string suffix = "Triggered";
        if (!effect.EndsWith(suffix, StringComparison.Ordinal)) return null;
        string family = effect[..^suffix.Length];
        return CurseCatalog.All.TryGetValue(family, out var curse) && curse.Mark ? family : null;
    }

    /// <summary>Validates all fast-path and general effect rules in <paramref name="snapshot"/> before it becomes live.
    /// Throws <see cref="InvalidDataException"/> on any invalid rule definition.</summary>
    public static void Validate(GameData.Snapshot snapshot)
    {
        Game.EnsureEffectKinds();
        var fast = FastTables.GetValue(snapshot, static s => new(s.FxRules));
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
        _ = FxRules.AreaGrants(snapshot.FxRules, (rule, why) => errors.Add($"area {rule}: {why}"));
        _ = FxRules.MonsterRules(snapshot.FxRules, (rule, why) => errors.Add($"monster {rule}: {why}"));
        if (errors.Count > 0)
            throw new InvalidDataException($"Invalid fx rule{(errors.Count == 1 ? "" : "s")}: {string.Join("; ", errors)}");
    }
}

public static partial class Game
{
    sealed record ItemMarkSource(ushort Skill, WornGrantedSkills.Grant Grant, EffectRules.FastPathSet.MarkRule Rule);
    sealed record ItemMarks(PlayerInventories Items, long Changes, LeagueRuntime League, EffectRules.FastPathSet Rules, ItemMarkSource[] Sources);
    static readonly RuleTable<Player, ItemMarks> ItemMarksByPlayer = new();

    static ItemMarkSource[] MarksForHit(Player player, EffectRules.FastPathSet rules)
    {
        var items = ItemsOf(player);
        var league = LeagueFor(player);
        if (ItemMarksByPlayer.TryGetValue(player, out var known) && ReferenceEquals(items, known.Items)
            && items.Changes == known.Changes && ReferenceEquals(league, known.League) && ReferenceEquals(rules, known.Rules))
            return known.Sources;
        var skills = SkillsFor(player);
        ItemMarkSource[] sources = [];
        if (AllWornGrantedSkillsOf(player).Any(g => rules.Marks(skills, g).Length != 0))
        {
            List<ItemMarkSource> equipped = [];
            foreach (var source in PlayerSkillSourcesNow(player))
                if (source.WornGrant is { } grant)
                    foreach (var rule in rules.Marks(skills, grant))
                        equipped.Add(new(source.Id, grant, rule));
            sources = [.. equipped];
        }
        ItemMarksByPlayer.AddOrUpdate(player, new(items, items.Changes, league, rules, sources));
        return sources;
    }

    static void ItemMarksOnHitLocked(Player player, SpawnedMonster target, double now)
    {
        if (target.Dead || target.Life == 0 || !target.Hostile
            || player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.Paused) return;
        var rules = EffectRules.FastFor(player);
        bool rare = target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        if (rules.NeedsRareHit && !rare) return;
        foreach (var source in MarksForHit(player, rules))
        {
            int effect = source.Grant.Effect;
            if (RuleTriggeredGrant(player, source.Grant)) continue;
            if (source.Rule.RareOrUnique && !rare || now < player.SkillReadyAt.GetValueOrDefault(effect)) continue;
            if (source.Rule.RequiresNoMark && ActiveMarkTarget(player, now) is not null) continue;
            var gem = SupportedSkill(player, source.Skill);
            if (!gem.RequirementsMet || gem.WornGrant != source.Grant || GemSkillInstanceDisabled(player, effect, source.Skill, triggered: true) is not null)
                continue;
            var cooldown = CooldownForSkill(player, source.Skill);
            if (!PayMana(player, source.Skill, out uint mana, out uint life, 100, triggered: true)) continue;
            int ms = cooldown?.BaseMilliseconds ?? SkillsFor(player).CooldownMs(effect, gem.Level);
            double rate = cooldown?.RecoveryRate ?? 1;
            player.SkillReadyAt[effect] = ms == 0 ? now : rate > 0 ? now + ms / (1000d * rate) : double.PositiveInfinity;
            ApplyCurseDataLocked(player, target, source.Skill, EffectRules.MarkFamily(source.Grant.EffectId)!,
                gem.Stats, now, false, null, 0, 1);
            if (mana != 0 || life != 0)
            {
                player.Frames.Area?.Life.Resend(player);
                if (player.ProjectileRuntime is { Active: true } session)
                    session.Enqueue(() => SendSkillCost(player, life, "item mark cost"));
            }
        }
    }
}
