using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

sealed partial class ItemEffectRules
{
    internal static bool IsFastPathCandidate(GameDataStore.FxRuleRow row)
    {
        if (row.Id == "granted_mark") return true;
        if (row.Status != "built" || row.Sources.Count == 0 || row.When.Count == 0 || row.Do.Count == 0
            || row.If.Any(c => c.Group != 0))
            return false;
        string trigger = row.When[0].Trigger;
        if (trigger == "kill_after_recovery" || row.When.Any(w => w.Trigger != trigger)) return false;
        var firstDo = row.Do[0];
        if (row.Do.All(d => (d.Action, d.Target) == ("charge", "self"))
            && ChargeEvents.Contains(trigger)
            && row.Position is not null
            && row.Sources.All(s => s.Kind == "stat")
            && row.When.All(w => MatchesSafe(w.Args, "{}")
                || (MatchesSafe(w.Args, """{"who":"minion"}""") && trigger is "kill" or "hit")
                || (MatchesSafe(w.Args, """{"who":"totem"}""") && trigger is "kill" or "hit" or "when_hit")
                || (MatchesSafe(w.Args, """{"who":"monster"}""") && trigger is "hit" or "when_hit"))
            && HasJsonProperty(firstDo.Args, "charge"))
            return true;
        if (row.Do.Count != 1 || row.When.Count != 1 || !MatchesSafe(row.When[0].Args, "{}") || row.Position is not null)
            return false;
        if (trigger == "kill" && firstDo.Action == "recover" && firstDo.Target == "self"
            && row.Sources.All(s => s.Kind == "stat")
            && IsEmptyJsonArray(firstDo.Timers)
            && IsEmptyJsonObject(firstDo.TargetArgs)
            && TryGetJsonString(firstDo.Args, "pool") is "life" or "mana" or "energy shield"
            && !HasJsonProperty(firstDo.Args, "does") && !HasJsonProperty(firstDo.Args, "unit")
            && (!HasJsonProperty(firstDo.Value, "scale") || MatchesSafe(firstDo.Value, """{"from":"roll","per":"poison","scale":0.01}"""))
            && (!HasJsonProperty(firstDo.Value, "per")
                || MatchesSafe(firstDo.Value, """{"from":"roll","per":"level"}""")
                || MatchesSafe(firstDo.Value, """{"from":"roll","per":"poison","scale":0.01}""")
                || MatchesSafe(firstDo.Value, """{"from":"roll","per":"wither"}"""))
            && (row.If.Count == 0 || (row.If.Count == 1
                && row.If[0].Condition is "enemy_ignited_at_death" or "enemy_chilled_at_death" or "enemy_shocked_at_death"
                    or "enemy_frozen_at_death" or "enemy_poisoned_at_death" or "enemy_cursed_at_death")))
            return true;
        if (trigger == "kill" && firstDo.Action == "remove" && firstDo.Target == "self"
            && row.Sources.All(s => s.Kind == "stat")
            && IsEmptyJsonArray(firstDo.Timers)
            && TryGetJsonString(firstDo.Args, "pool") is "life" or "energy shield"
            && TryGetJsonString(firstDo.Args, "of") == "maximum"
            && !HasJsonProperty(firstDo.Args, "does")
            && row.If.Count == 0)
            return true;
        if (trigger == "block" && row.Sources.All(s => s.Kind == "stat")
            && ((firstDo.Action == "recover" && firstDo.Target == "self" && IsEmptyJsonArray(firstDo.Timers)
                    && IsFastBlockRecoveryArgs(firstDo.Args))
                || (firstDo.Action == "buff" && firstDo.Target == "self"
                    && TryGetJsonString(firstDo.Args, "buff") is "unholy_might" or "elusive")
                || (firstDo.Action == "debuff" && firstDo.Target == "attacker"))
            && row.If.All(c => c.Condition is "chance" or "skill_type" or "equipment"))
            return true;
        if (trigger == "kill" && firstDo.Action == "buff" && firstDo.Target == "self"
            && MatchesSafe(firstDo.Args, """{"buff":"onslaught"}""")
            && row.Sources.All(s => s.Kind == "stat")
            && row.If.All(c => c.Condition is "chance" or "enemy_taunted"))
            return true;
        if (trigger == "hit" && firstDo.Action == "buff" && firstDo.Target == "self"
            && MatchesSafe(firstDo.Args, """{"buff":"onslaught"}""")
            && row.Sources.All(s => s.Kind == "stat")
            && row.If.Count == 0)
            return true;
        if (trigger == "kill" && firstDo.Action == "buff" && firstDo.Target == "nearby_enemies"
            && TryGetJsonString(firstDo.Args, "buff") is "onslaught" or "chaotic_might"
            && row.If.Any(c => c.Condition == "chance")
            && row.Sources.All(s => s.Kind == "stat"))
            return true;
        if (trigger == "hit" && firstDo.Action == "skill" && firstDo.Target == "enemy"
            && MatchesSafe(firstDo.Args, """{"skill":"granted"}""")
            && row.Sources.All(s => s.Kind == "skill")
            && row.If.Any(c => c.Condition == "has_mark"))
            return true;
        if (trigger == "block" && firstDo.Action == "skill" && firstDo.Target == "attacker"
            && MatchesSafe(firstDo.Args, """{"skill":"supported_socketed"}""")
            && row.Sources.All(s => s.Kind == "skill"))
            return true;
        return false;
    }

    static string? TryGetJsonString(string json, string prop)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}") return null;
        try { return JsonNode.Parse(json) is JsonObject obj ? (string?)obj[prop] : null; }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    static bool IsFastBlockRecoveryArgs(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject r || r.Count != 2) return false;
            return ((string?)r["pool"], (string?)r["of"], (string?)r["does"]) is
                ("life", "maximum", null) or ("mana", "maximum", null)
                or ("energy shield", "maximum", null) or ("energy shield", "armour" or "evasion", null)
                or ("energy shield", null, "start_recharge") or ("ward", null, "restore");
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    static bool HasJsonProperty(string json, string prop)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}") return false;
        try { return JsonNode.Parse(json) is JsonObject obj && obj.ContainsKey(prop); }
        catch (JsonException) { return false; }
    }

    static bool IsEmptyJsonArray(string json)
    {
        if (json == "[]" || json.Trim() == "[]") return true;
        try { return JsonNode.Parse(json) is JsonArray { Count: 0 }; }
        catch (JsonException) { return false; }
    }

    static bool IsEmptyJsonObject(string json)
    {
        if (json == "{}" || json.Trim() == "{}") return true;
        try { return JsonNode.Parse(json) is JsonObject { Count: 0 }; }
        catch (JsonException) { return false; }
    }

    static bool MatchesSafe(string json, string expected)
    {
        if (string.Equals(json, expected, StringComparison.Ordinal)) return true;
        try { return JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(expected)); }
        catch (JsonException) { return false; }
    }

    // Compile once per world snapshot. Combat only sees resolved stat keys and typed values.
    void Compile(GameDataStore.FxRuleRow row, ChargeRuleLists charges)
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
                if (!Matches(d.TargetArgs, "{}") || d.Action is not ("recover" or "remove") && !Matches(d.Value, "{}"))
                    throw new FormatException("unsupported target or value arguments");
            var actors = new List<Actor>();
            foreach (var (eventName, eventArgs) in row.When)
            {
                if (eventName != trigger) throw new FormatException("expected one event kind per rule");
                Actor? actor = Matches(eventArgs, "{}") ? Actor.Player
                    : chargeRule && Matches(eventArgs, """{"who":"minion"}""") && trigger is "kill" or "hit" ? Actor.Minion
                    : chargeRule && Matches(eventArgs, """{"who":"totem"}""") && trigger is "kill" or "hit" or "when_hit" ? Actor.Totem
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
                    CompileKillRecovery(args, value, conditions, Sources("stat"));
                    break;
                case ("kill", "remove", "self") when Matches(timers, "[]"):
                    CompileKillLoss(args, value, Sources("stat"));
                    break;
                case ("block", "recover", "self") when Matches(timers, "[]"):
                    CompileBlockRecovery(args, value, conditions, Take("chance", """{"percent":{"from":"roll"}}"""), Sources("stat"));
                    break;
                case ("block", "buff", "self"):
                    CompileBlockBuff(args, timers, conditions, Take("chance", """{"percent":{"from":"roll"}}"""), Sources("stat"));
                    break;
                case ("block", "debuff", "attacker"):
                    CompileBlockDebuff(args, timers, conditions, Take("chance", """{"percent":{"from":"roll"}}"""), Sources("stat"));
                    break;
                case ("kill", "buff", "self") when Matches(args, """{"buff":"onslaught"}"""):
                    var stats = Sources("stat");
                    bool taunted = Take("enemy_taunted", "{}");
                    bool roll = Take("chance", """{"percent":{"from":"roll"}}""");
                    var (seconds, durationStat, fromRoll) = Duration(timers);
                    if (taunted)
                    {
                        if (roll || !fromRoll)
                            throw new FormatException("taunted-kill Onslaught requires a guaranteed duration from the roll");
                        onTauntedKillOnslaughtMs.AddRange(stats);
                    }
                    else
                    {
                        if (stats.Length > 1 && (roll || !fromRoll))
                            throw new FormatException("multiple duration sources require a guaranteed gain from their strongest roll");
                        onKill.Add(new(stats, roll, seconds, durationStat, fromRoll));
                    }
                    break;
                case ("hit", "buff", "self") when Matches(args, """{"buff":"onslaught"}"""):
                    var hitStats = Sources("stat");
                    var (_, _, hitFromRoll) = Duration(timers);
                    if (!hitFromRoll) throw new FormatException("on-hit Onslaught requires duration from the roll");
                    onHitOnslaughtMs.AddRange(hitStats);
                    break;
                case ("kill", "buff", "nearby_enemies"):
                    CompileNearbyEnemyKillBuff(args, timers, Take("chance", """{"percent":{"from":"roll"}}"""), Sources("stat"));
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

    static readonly HashSet<string> ChargeEvents = ["kill", "hit", "when_hit", "block", "stun", "skill_use"];

    void CompileKillRecovery(string args, string value,
        Dictionary<string, (int Group, string Condition, bool Negate, string Args)> conditions, uint[] sources)
    {
        if (JsonNode.Parse(args) is not JsonObject recovery) throw new FormatException("expected a recovery pool");
        var poolKind = (string?)recovery["pool"] switch
        {
            "life" => RecoveryPoolKind.Life,
            "mana" => RecoveryPoolKind.Mana,
            "energy shield" => RecoveryPoolKind.EnergyShield,
            _ => throw new FormatException("unknown recovery pool"),
        };
        var pool = poolKind switch
        {
            RecoveryPoolKind.Life => lifeOnKill,
            RecoveryPoolKind.Mana => manaOnKill,
            _ => shieldOnKill,
        };
        if (conditions.Count == 0 && !Matches(value, """{"from":"roll","per":"poison","scale":0.01}""")
            && !Matches(value, """{"from":"roll","per":"wither"}"""))
        {
            var amounts = recovery.Count switch
            {
                1 when Matches(value, """{"from":"roll"}""") => pool.Flat,
                1 when Matches(value, """{"from":"roll","per":"level"}""") => pool.PerLevel,
                2 when (string?)recovery["of"] == "maximum" && Matches(value, """{"from":"roll"}""") => pool.Percent,
                _ => throw new FormatException("expected flat, per-level or percent-of-maximum recovery from the roll"),
            };
            ValidateSourcesNotInPool(pool, sources);
            foreach (uint stat in sources)
            {
                pool.Sources.Add(stat);
                amounts.Add(stat);
            }
            return;
        }
        bool percent = recovery.Count == 2 && (string?)recovery["of"] == "maximum";
        if (!percent && recovery.Count != 1)
            throw new FormatException("expected flat or percent-of-maximum conditional recovery");
        if (conditions.Count == 0)
        {
            if (!percent || poolKind != RecoveryPoolKind.Life)
                throw new FormatException("per-stack kill recovery supports percent of maximum life");
            KillCondition perStack = Matches(value, """{"from":"roll","per":"poison","scale":0.01}""")
                ? KillCondition.PerPoisonPermyriad
                : Matches(value, """{"from":"roll","per":"wither"}""") ? KillCondition.PerWitherPct
                : throw new FormatException("unsupported per-stack kill recovery value");
            ValidateSourcesNotInPool(pool, sources);
            foreach (uint stat in sources)
            {
                pool.Sources.Add(stat);
                conditionalKillRecovery.Add(new(stat, poolKind, perStack, Percent: true));
            }
            return;
        }
        if (conditions.Count != 1 || !Matches(value, """{"from":"roll"}"""))
            throw new FormatException("conditional kill recovery expects one enemy death condition and value from roll");
        var entry = conditions.First();
        if (entry.Value.Group != 0 || entry.Value.Negate || !Matches(entry.Value.Args, "{}"))
            throw new FormatException($"unsupported {entry.Key} condition");
        KillCondition cond = (entry.Key, poolKind, percent) switch
        {
            ("enemy_ignited_at_death", RecoveryPoolKind.Life, false) => KillCondition.Ignited,
            ("enemy_chilled_at_death", RecoveryPoolKind.Life, true) => KillCondition.Chilled,
            ("enemy_shocked_at_death", RecoveryPoolKind.EnergyShield, false) => KillCondition.Shocked,
            ("enemy_frozen_at_death", RecoveryPoolKind.Mana, false) => KillCondition.Frozen,
            ("enemy_poisoned_at_death", RecoveryPoolKind.Life, true) => KillCondition.Poisoned,
            ("enemy_cursed_at_death", RecoveryPoolKind.Life, true) => KillCondition.Cursed,
            ("enemy_cursed_at_death", RecoveryPoolKind.EnergyShield, true) => KillCondition.Cursed,
            _ => throw new FormatException($"unsupported {entry.Key} condition for this recovery amount"),
        };
        conditions.Remove(entry.Key);
        ValidateSourcesNotInPool(pool, sources);
        foreach (uint stat in sources)
        {
            pool.Sources.Add(stat);
            conditionalKillRecovery.Add(new(stat, poolKind, cond, percent));
        }

        static void ValidateSourcesNotInPool(RecoveryPool pool, uint[] sources)
        {
            var seen = new HashSet<uint>();
            foreach (uint stat in sources)
                if (pool.Sources.Contains(stat) || !seen.Add(stat))
                    throw new FormatException($"{Stats.Name(stat)} already supplies this recovery pool on kill");
        }
    }

    void CompileKillLoss(string args, string value, uint[] sources)
    {
        if (JsonNode.Parse(args) is not JsonObject loss || loss.Count != 2 || (string?)loss["of"] != "maximum"
            || !Matches(value, """{"from":"roll"}"""))
            throw new FormatException("kill pool loss requires percent of maximum from roll");
        var pool = (string?)loss["pool"] switch
        {
            "life" => RecoveryPoolKind.Life,
            "energy shield" => RecoveryPoolKind.EnergyShield,
            _ => throw new FormatException("unknown loss pool"),
        };
        foreach (uint stat in sources) lossOnKill.Add(new(stat, pool));
    }

    void CompileBlockRecovery(string args, string value,
        Dictionary<string, (int Group, string Condition, bool Negate, string Args)> conditions, bool chance, uint[] sources)
    {
        if (JsonNode.Parse(args) is not JsonObject recovery) throw new FormatException("expected a block recovery object");
        bool? requiresAttack = null;
        if (conditions.Remove("skill_type", out var st))
        {
            if (st.Group != 0 || st.Negate) throw new FormatException("unsupported skill_type condition");
            requiresAttack = Matches(st.Args, """{"is":"attack"}""") ? true
                : Matches(st.Args, """{"is":"spell"}""") ? false
                : throw new FormatException("unsupported skill_type condition for block");
        }
        bool requiresStaff = false;
        if (conditions.Remove("equipment", out var eq))
        {
            if (eq.Group != 0 || eq.Negate || !Matches(eq.Args, """{"is":"staff"}"""))
                throw new FormatException("unsupported equipment condition for block recovery");
            requiresStaff = true;
        }
        BlockRecoveryKind kind = ((string?)recovery["pool"], (string?)recovery["of"], (string?)recovery["does"]) switch
        {
            ("life", "maximum", null) when recovery.Count == 2 && !chance && Matches(value, """{"from":"roll"}""") => BlockRecoveryKind.LifePct,
            ("mana", "maximum", null) when recovery.Count == 2 && !chance && Matches(value, """{"from":"roll"}""") => BlockRecoveryKind.ManaPct,
            ("energy shield", "maximum", null) when recovery.Count == 2 && !chance && Matches(value, """{"from":"roll"}""") => BlockRecoveryKind.EnergyShieldPct,
            ("energy shield", "armour", null) when recovery.Count == 2 && !chance && Matches(value, """{"from":"roll"}""") => BlockRecoveryKind.EnergyShieldPctOfArmour,
            ("energy shield", "evasion", null) when recovery.Count == 2 && !chance && Matches(value, """{"from":"roll"}""") => BlockRecoveryKind.EnergyShieldPctOfEvasion,
            ("energy shield", null, "start_recharge") when recovery.Count == 2 && chance && Matches(value, "{}") => BlockRecoveryKind.StartEsRecharge,
            ("ward", null, "restore") when recovery.Count == 2 && chance && Matches(value, "{}") => BlockRecoveryKind.RestoreWard,
            _ => throw new FormatException($"unsupported block recovery args {args}"),
        };
        foreach (uint stat in sources) blockRecovery.Add(new(stat, kind, requiresAttack, requiresStaff, chance));
    }

    void CompileBlockBuff(string args, string timers,
        Dictionary<string, (int Group, string Condition, bool Negate, string Args)> conditions, bool chance, uint[] sources)
    {
        if (JsonNode.Parse(args) is not JsonObject buffObj || buffObj.Count != 1)
            throw new FormatException("expected a block buff name");
        var kind = (string?)buffObj["buff"] switch
        {
            "unholy_might" => BlockBuffKind.UnholyMight,
            "elusive" => BlockBuffKind.Elusive,
            _ => throw new FormatException("unsupported block buff"),
        };
        bool requiresDualWield = false;
        if (conditions.Remove("equipment", out var eq))
        {
            if (eq.Group != 0 || eq.Negate || !Matches(eq.Args, """{"is":"dual_wielding"}"""))
                throw new FormatException("unsupported equipment condition for block buff");
            requiresDualWield = true;
        }
        double seconds = 0;
        uint? durationStat = null;
        if (kind == BlockBuffKind.UnholyMight)
        {
            var (s, ds, _) = Duration(timers);
            seconds = s;
            durationStat = ds;
        }
        else if (!Matches(timers, "[]"))
            throw new FormatException("elusive uses its own buff duration");
        foreach (uint stat in sources) blockBuffs.Add(new(stat, kind, chance, seconds, durationStat, requiresDualWield));
    }

    void CompileBlockDebuff(string args, string timers,
        Dictionary<string, (int Group, string Condition, bool Negate, string Args)> conditions, bool chance, uint[] sources)
    {
        if (JsonNode.Parse(args) is not JsonObject obj || obj.Count != 1 || (string?)obj["debuff"] is not { Length: > 0 } debuff)
            throw new FormatException("expected a block debuff name");
        bool requiresShield = false;
        if (conditions.Remove("equipment", out var eq))
        {
            if (eq.Group != 0 || eq.Negate || !Matches(eq.Args, """{"is":"holding_shield"}"""))
                throw new FormatException("unsupported equipment condition for block debuff");
            requiresShield = true;
        }
        var (seconds, _, _) = Duration(timers);
        foreach (uint stat in sources) blockDebuffs.Add(new(stat, debuff, chance, seconds, requiresShield));
    }

    void CompileNearbyEnemyKillBuff(string args, string timers, bool chance, uint[] sources)
    {
        if (!chance || JsonNode.Parse(args) is not JsonObject obj || obj.Count != 1
            || (string?)obj["buff"] is not ("onslaught" or "chaotic_might") and var buff)
            throw new FormatException("unsupported nearby-enemy kill buff");
        var (seconds, _, _) = Duration(timers);
        foreach (uint stat in sources) nearbyEnemyKillBuffs.Add(new(stat, (string)obj["buff"]!, seconds));
    }

    // A charge rule: one rule per source stat and action, at the rule's position in its event for each actor. Without a
    // chance the stat is a flag: any value but 0 gains. The conditions are ANDed after the event's own type test.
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
        foreach (var actor in actors)
        {
            var seen = new HashSet<uint>();
            foreach (uint stat in sources)
                if (charges.Stats.Contains((trigger, actor, stat)) || !seen.Add(stat))
                    throw new FormatException($"{Stats.Name(stat)} already has a {trigger} charge rule");
            if (charges.ByEvent.TryGetValue((trigger, actor), out var existing) && existing.ContainsKey(position))
                throw new FormatException($"position {position} is already taken for {trigger}");
        }
        ChargeGains.Rule[] rules = [.. sources.SelectMany(stat => outcomes.Select(o => new ChargeGains.Rule(stat, o.Type, When, !chance, o.Does)))];
        foreach (var actor in actors)
        {
            foreach (uint stat in sources)
                charges.Stats.Add((trigger, actor, stat));
            var byPosition = charges.ByEvent.TryGetValue((trigger, actor), out var known) ? known : charges.ByEvent[(trigger, actor)] = [];
            byPosition.Add(position, rules);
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

    // One condition of a charge rule, for the events whose facts can answer it.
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
            ("hit", "enemy_ignited") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Ignited: true },
            ("hit", "enemy_chilled") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Chilled: true },
            ("hit", "enemy_shocked") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Shocked: true },
            ("hit", "enemy_cursed") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Hit { Cursed: true },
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
            ("kill", "enemy_ignited_at_death") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Kill { Ignited: true },
            ("kill", "enemy_chilled_at_death") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Kill { Chilled: true },
            ("kill", "enemy_shocked_at_death") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Kill { Shocked: true },
            ("kill", "enemy_cursed_at_death") when !negate && NoArgs() => static (e, _) => e is ChargeEvent.Kill { Cursed: true },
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

    static bool Matches(string json, string expected) => JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(expected));
    static uint StatKey(string name) => Program.Stats.Key(name) ?? throw new FormatException($"unknown stat '{name}'");

    static (double Seconds, uint? Stat, bool FromRoll) Duration(string json)
    {
        if (JsonNode.Parse(json) is not JsonArray { Count: 1 } timers || timers[0] is not JsonObject { Count: 2 } timer
            || (string?)timer["timer"] != "duration" || timer["seconds"] is not JsonObject seconds)
            throw new FormatException("expected one duration timer in seconds");
        if (seconds.Count == 1 && seconds["fixed"] is JsonValue fixedValue)
            return (PositiveSeconds(fixedValue), null, false);
        if (seconds.Count == 1 && (string?)seconds["from"] == "roll")
            return (0, null, true);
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
