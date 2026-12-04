using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Monster & Minion Rules Engine: runs fx_rules whose giver is a monster (source kind "monster" or stat rule with
    // who = "monster") across active (standing), hit (monster hits player), when_hit (player hits monster), and death.
    // Fast path: when no monster rules are loaded for a trigger, every hook returns in one check; per-monster active
    // rules are cached by Effects snapshot so ordinary monsters with no rule stats pay one lookup.

    sealed record CompiledMonsterTable(
        int Revision,
        FxRules.MonsterRule[] Active,
        FxRules.MonsterRule[] Hit,
        FxRules.MonsterRule[] WhenHit,
        FxRules.MonsterRule[] Death);

    static CompiledMonsterTable _monsterRuleTable = new(-1, [], [], [], []);

    static CompiledMonsterTable CurrentMonsterRules()
    {
        if (!EffectRules.Enabled) return new(-1, [], [], [], []);
        int rev = EffectRules.Revision;
        var cached = Volatile.Read(ref _monsterRuleTable);
        if (cached.Revision == rev) return cached;
        var all = EffectRules.MonsterRules;
        var built = new CompiledMonsterTable(
            rev,
            [.. all.Where(r => r.Trigger == "active")],
            [.. all.Where(r => r.Trigger == "hit")],
            [.. all.Where(r => r.Trigger == "when_hit")],
            [.. all.Where(r => r.Trigger == "death")]);
        Volatile.Write(ref _monsterRuleTable, built);
        return built;
    }

    sealed class MonsterRuleState
    {
        public readonly Dictionary<string, double> NextAllowed = new(StringComparer.Ordinal);
        public bool DeathRulesFired;
    }

    sealed class AreaMonsterGrantState
    {
        public readonly Dictionary<(SpawnedMonster Target, string Key), (uint Id, double Until, ushort? Shows)> Timed = [];
        public readonly Dictionary<string, (uint SourceId, SpawnedMonster Source, HashSet<(uint Id, SpawnedMonster Monster)> Given, ushort? Shows)> Standing = new(StringComparer.Ordinal);
    }

    static readonly ConditionalWeakTable<SpawnedMonster, MonsterRuleState> MonsterRuleStates = new();
    static readonly ConditionalWeakTable<GameArea, AreaMonsterGrantState> AreaMonsterGrants = new();

    static bool MatchesMonsterRule(SpawnedMonster m, FxRules.MonsterRule rule, out int own)
    {
        own = 0;
        if (rule.Always) { own = 1; return true; }
        if (rule.VarietyPrefix is { } prefix)
        {
            if (m.Variety?.Id is { } vid && vid.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                own = 1;
                return true;
            }
            return false;
        }
        own = m.Effects[rule.Stat];
        return own != 0;
    }

    static bool PassesMonsterChecks(SpawnedMonster m, FxRules.MonsterCheck[] checks, bool spell, bool critical, bool blocked, bool melee)
    {
        foreach (var check in checks)
        {
            bool holds = check.Fact switch
            {
                "critical" => critical,
                "spell" => spell,
                "attack" => !spell,
                "melee" => melee,
                "blocked" => blocked,
                "normal" => m.Rarity == MonsterRarity.Normal,
                "magic" => m.Rarity == MonsterRarity.Magic,
                "rare" => m.Rarity == MonsterRarity.Rare,
                "unique" => m.Rarity == MonsterRarity.Unique,
                "rare_or_unique" => m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique,
                "self_low_life" => m.Life * 2 <= m.MaxLife,
                "self_full_life" => m.Life >= m.MaxLife,
                _ => false,
            };
            if (holds == check.Negate) return false;
        }
        return true;
    }

    static bool MonsterRuleReady(SpawnedMonster m, FxRules.MonsterRule rule, int own, double now, Random rng)
    {
        double chance = rule.Chance.Eval(own, key => m.Effects[key]) * EffectRules.ChanceScale;
        if (chance <= 0) return false;
        if (chance < 100 && rng.NextDouble() * 100 >= chance) return false;
        double cd = rule.Cooldown.Eval(own, key => m.Effects[key]);
        if (cd > 0)
        {
            var state = MonsterRuleStates.GetOrCreateValue(m);
            if (state.NextAllowed.TryGetValue(rule.Rule, out double readyAt) && now < readyAt) return false;
            state.NextAllowed[rule.Rule] = now + cd;
        }
        return true;
    }

    static void ExecuteMonsterActionsLocked(GameArea area, uint sourceId, SpawnedMonster source, Player? opponent,
        FxRules.MonsterRule rule, int own, double now, Random rng)
    {
        int Get(uint key) => source.Effects[key];
        var origin = source.Walk.Position(now);
        foreach (var act in rule.Do)
        {
            double val = act.Value.Eval(own, Get);
            double seconds = act.Seconds.Eval(own, Get);
            double radius = act.Radius.Eval(own, Get);
            switch (act.Action)
            {
                case "charge":
                {
                    ChargeType type;
                    if (act.Word1 == "random") type = Charges.Types[rng.Next(Charges.Types.Length)];
                    else if (!Enum.TryParse(act.Word1, ignoreCase: true, out type)) break;
                    int count = act.Word2 == "to_maximum" ? 3 : Math.Max(1, (int)Math.Round(val));
                    foreach (var (tid, target) in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                    {
                        if (act.Word2 is "lose_all" or "lose_one") ClearMonsterChargesLocked(area, tid, target);
                        else GrantMonsterChargeLocked(area, tid, target, type, now, count, allowFriendly: !target.Hostile);
                    }
                    break;
                }
                case "recover":
                {
                    if (act.Word1 != "life") break;
                    bool lose = act.Word2 == "lose";
                    foreach (var (tid, target) in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                    {
                        if (target.Dead || target.Life == 0) continue;
                        long delta = act.PercentOfMax
                            ? (long)Math.Floor(target.MaxLife * val / 100.0)
                            : (long)Math.Floor(val);
                        if (delta <= 0) continue;
                        uint before = target.Life;
                        target.Life = lose
                            ? (uint)Math.Max(1, (long)before - Math.Min(before - 1, delta))
                            : (uint)Math.Min(target.MaxLife, (long)before + delta);
                        if (target.Life != before) area.Life.Set(tid, AreaLife.LifePool, target.Life);
                    }
                    break;
                }
                case "grant":
                {
                    if (act.Bundle is not { } bundle || seconds <= 0) break;
                    var stats = BundleAt(bundle, act.Roll.Eval(own, Get), act.Effect.Eval(own, Get), own);
                    if (stats.Count == 0) break;
                    if (act.Target == "area")
                    {
                        SetAreaRuleGrant(area, $"mfx:{sourceId}:{rule.Rule}:{bundle.Name}", stats, null, now + seconds);
                        break;
                    }
                    if (act.Target is "enemy" or "enemies_near" or "players_area")
                    {
                        var spec = BuffSpecForGrant(bundle, stats);
                        foreach (var p in MonsterPlayerTargets(opponent, origin, act.Target, radius, now))
                            GainTimedBuffLocked(p, spec, seconds, 1, AreaTime(p));
                        break;
                    }
                    var monsterStats = ForMonsters(stats);
                    string key = $"mfx:{sourceId}:{rule.Rule}:{bundle.Name}";
                    var grantState = AreaMonsterGrants.GetOrCreateValue(area);
                    foreach (var (tid, target) in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                    {
                        if (target.Dead || target.Life == 0) continue;
                        grantState.Timed[(target, key)] = (tid, now + seconds, bundle.Shows);
                        if (!target.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                            target.SetTemporaryStats(key, monsterStats);
                    }
                    break;
                }
                case "ailment":
                {
                    if (seconds <= 0) break;
                    foreach (var p in MonsterPlayerTargets(opponent, origin, act.Target, radius, now))
                    {
                        double pNow = AreaTime(p);
                        int mag = val > 0 ? (int)Math.Round(val) : 15;
                        var pStats = StatSourceValues(p);
                        int PGet(uint key) => pStats.GetValueOrDefault(key);
                        var pRng = AreaRng(p);
                        switch (act.Word1)
                        {
                            case "chill": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, mag, seconds, pNow, PGet, pRng); break;
                            case "shock": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Shock, mag, seconds, pNow, PGet, pRng); break;
                            case "freeze": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Freeze, 1, seconds, pNow, PGet, pRng); break;
                        }
                    }
                    break;
                }
                case "ground":
                {
                    if (opponent is null || seconds <= 0) break;
                    int patchRadius = Math.Max(1, (int)Math.Round(radius));
                    var pt = act.Word2 == "enemy" ? opponent.Walk.Position(now) : origin;
                    PlaceRuleGroundLocked(opponent, act.Word1, pt, patchRadius, seconds, AreaTime(opponent));
                    break;
                }
            }
        }
    }

    static List<(uint Id, SpawnedMonster Monster)> MonsterAllyTargets(GameArea area, uint sourceId, SpawnedMonster source,
        string target, double radius, bool excludeSelf, double now)
    {
        var result = new List<(uint, SpawnedMonster)>();
        if (target == "self")
        {
            if (!source.Dead && source.Life > 0) result.Add((sourceId, source));
            return result;
        }
        if (target != "allies_near") return result;
        var origin = source.Walk.Position(now);
        foreach (var (id, m) in area.Monsters)
        {
            if (m.Dead || m.Life == 0 || m.Hostile != source.Hostile) continue;
            if (excludeSelf && ReferenceEquals(m, source)) continue;
            if (radius <= 0 || Dist(origin, m.Walk.Position(now)) <= radius)
                result.Add((id, m));
        }
        return result;
    }

    static List<Player> MonsterPlayerTargets(Player? opponent, (int X, int Y) origin, string target, double radius, double now)
    {
        var result = new List<Player>();
        if (opponent is null) return result;
        if (target == "enemy")
        {
            if (!opponent.Closed && !opponent.LeavingArea && opponent.PlayerLife > 0) result.Add(opponent);
            return result;
        }
        foreach (var p in RuleAreaPlayers(opponent))
        {
            if (p.PlayerLife == 0) continue;
            if (target == "players_area" || radius <= 0 || Dist(origin, p.Walk.Position(now)) <= radius)
                result.Add(p);
        }
        return result;
    }

    /// <summary>Fires monster <c>hit</c> rules when monster <paramref name="m"/> hits <paramref name="player"/>.</summary>
    public static void MonsterHitRulesLocked(Player player, uint monsterId, SpawnedMonster m,
        bool spell, bool critical, bool blocked, bool melee, double now)
    {
        if (m.Dead || m.Life == 0) return;
        var table = CurrentMonsterRules();
        if (table.Hit.Length == 0) return;
        var rng = AreaRng(player);
        foreach (var rule in table.Hit)
        {
            if (!MatchesMonsterRule(m, rule, out int own)) continue;
            if (!PassesMonsterChecks(m, rule.Checks, spell, critical, blocked, melee)) continue;
            if (!MonsterRuleReady(m, rule, own, now, rng)) continue;
            ExecuteMonsterActionsLocked(player.Area, monsterId, m, player, rule, own, now, rng);
        }
    }

    /// <summary>Fires monster <c>when_hit</c> rules when <paramref name="player"/>'s hit lands on monster <paramref name="m"/>.</summary>
    public static void MonsterWhenHitRulesLocked(Player player, uint monsterId, SpawnedMonster m,
        bool spell, bool critical, bool melee, double now)
    {
        if (m.Dead || m.Life == 0) return;
        var table = CurrentMonsterRules();
        if (table.WhenHit.Length == 0) return;
        var rng = AreaRng(player);
        foreach (var rule in table.WhenHit)
        {
            if (!MatchesMonsterRule(m, rule, out int own)) continue;
            if (!PassesMonsterChecks(m, rule.Checks, spell, critical, blocked: false, melee)) continue;
            if (!MonsterRuleReady(m, rule, own, now, rng)) continue;
            ExecuteMonsterActionsLocked(player.Area, monsterId, m, player, rule, own, now, rng);
        }
    }

    /// <summary>Fires monster <c>death</c> rules once when monster <paramref name="dead"/> dies.</summary>
    public static void MonsterDeathRulesLocked(GameArea area, uint monsterId, SpawnedMonster dead, Player? killer, double now)
    {
        var table = CurrentMonsterRules();
        if (table.Death.Length == 0) return;
        var state = MonsterRuleStates.GetOrCreateValue(dead);
        if (state.DeathRulesFired) return;
        state.DeathRulesFired = true;
        var rng = killer is not null ? AreaRng(killer) : Random.Shared;
        foreach (var rule in table.Death)
        {
            if (!MatchesMonsterRule(dead, rule, out int own)) continue;
            if (!PassesMonsterChecks(dead, rule.Checks, spell: false, critical: false, blocked: false, melee: false)) continue;
            if (!MonsterRuleReady(dead, rule, own, now, rng)) continue;
            ExecuteMonsterActionsLocked(area, monsterId, dead, killer, rule, own, now, rng);
        }
    }

    /// <summary>Steps standing (<c>active</c>) monster rules and expires timed monster-rule grants in the area.</summary>
    public static void StepMonsterRulesLocked(GameArea area, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now)
    {
        var table = CurrentMonsterRules();
        bool hasStore = AreaMonsterGrants.TryGetValue(area, out var grantState);
        if (table.Active.Length == 0 && !hasStore) return;
        grantState ??= AreaMonsterGrants.GetOrCreateValue(area);

        // 1. Expire timed monster grants.
        if (grantState.Timed.Count > 0)
        {
            foreach (var (key, (_, until, _)) in grantState.Timed.ToArray())
            {
                if (now < until && !key.Target.Dead && EffectRules.Enabled) continue;
                grantState.Timed.Remove(key);
                if (!key.Target.Dead) key.Target.RemoveTemporaryStats(key.Key);
            }
        }

        // 2. Reconcile standing ("active") monster grants.
        if (table.Active.Length == 0 && grantState.Standing.Count == 0) return;
        HashSet<string>? activeKeys = null;
        if (table.Active.Length > 0 && EffectRules.Enabled)
        {
            for (int i = 0; i < living.Count; i++)
            {
                var (sourceId, source) = living[i];
                if (source.Dead || source.Life == 0) continue;
                foreach (var rule in table.Active)
                {
                    if (!MatchesMonsterRule(source, rule, out int own)) continue;
                    int Get(uint k) => source.Effects[k];
                    foreach (var act in rule.Do)
                    {
                        if (act.Action != "grant" || act.Bundle is not { } bundle) continue;
                        var stats = BundleAt(bundle, act.Roll.Eval(own, Get), act.Effect.Eval(own, Get), own);
                        if (stats.Count == 0) continue;
                        string key = $"mfx:{sourceId}:{rule.Rule}:{bundle.Name}";
                        (activeKeys ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                        if (act.Target == "area")
                        {
                            SetAreaRuleGrant(area, key, stats, () => !source.Dead && source.Life > 0 && EffectRules.Enabled);
                            continue;
                        }
                        if (act.Target is not ("self" or "allies_near")) continue;
                        double radius = act.Radius.Eval(own, Get);
                        var monsterStats = ForMonsters(stats);
                        if (!grantState.Standing.TryGetValue(key, out var tracked))
                        {
                            tracked = (sourceId, source, [], bundle.Shows);
                            grantState.Standing[key] = tracked;
                        }
                        var wanted = new HashSet<(uint Id, SpawnedMonster Monster)>();
                        foreach (var pair in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                        {
                            wanted.Add(pair);
                            if (!pair.Monster.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                                pair.Monster.SetTemporaryStats(key, monsterStats);
                            tracked.Given.Add(pair);
                        }
                        foreach (var old in tracked.Given.ToArray())
                            if (!wanted.Contains(old))
                            {
                                if (!old.Monster.Dead) old.Monster.RemoveTemporaryStats(key);
                                tracked.Given.Remove(old);
                            }
                    }
                }
            }
        }

        // Remove standing grants whose source monster died or lost the stat.
        if (grantState.Standing.Count > 0)
        {
            foreach (var (key, (_, _, given, _)) in grantState.Standing.ToArray())
            {
                if (activeKeys is not null && activeKeys.Contains(key)) continue;
                foreach (var (_, target) in given)
                    if (!target.Dead) target.RemoveTemporaryStats(key);
                grantState.Standing.Remove(key);
            }
        }
    }
}
