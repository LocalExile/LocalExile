using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Monster & Minion Rules Engine: runs fx_rules whose giver is a monster (source kind "monster" or stat rule with
    // who = "monster") across active (standing), hit (monster hits player), when_hit (player hits monster), and death.
    // Fast path: when no monster rules are loaded for a trigger, every hook returns in one check; per-monster active
    // rules are cached by Effects snapshot so ordinary monsters with no rule stats pay one lookup.

    sealed record CompiledMonsterTable(
        FxRules.MonsterRule[] Active,
        FxRules.MonsterRule[] Hit,
        FxRules.MonsterRule[] WhenHit,
        FxRules.MonsterRule[] Death);

    static readonly RuleTable<FxRules.MonsterRule[], CompiledMonsterTable> MonsterTables = new();

    static CompiledMonsterTable CurrentMonsterRules(LeagueRuntime? league) =>
        MonsterTables.GetValue(EffectRules.MonsterRulesFor(league), static all => new(
            [.. all.Where(r => r.Trigger == "active")],
            [.. all.Where(r => r.Trigger == "hit")],
            [.. all.Where(r => r.Trigger == "when_hit")],
            [.. all.Where(r => r.Trigger == "death")]));

    sealed class MonsterRuleState
    {
        public readonly Dictionary<string, double> NextAllowed = new(StringComparer.Ordinal);
        public bool DeathRulesFired;
    }

    sealed class StandingPlayerGrant(uint sourceId, SpawnedMonster source, ushort? shows, (uint Key, int Value)[] stats)
    {
        public readonly uint SourceId = sourceId;
        public readonly SpawnedMonster Source = source;
        public readonly ushort? Shows = shows;
        public readonly (uint Key, int Value)[] Stats = stats;
        public readonly Dictionary<Player, StrongBox<bool>> Players = [];
        public bool Ended;
    }

    sealed class AreaMonsterGrantState
    {
        public readonly Dictionary<(SpawnedMonster Target, string Key), (uint Id, uint SourceId, double Until, ushort? Shows)> Timed = [];
        public readonly Dictionary<string, (uint SourceId, SpawnedMonster Source, HashSet<(uint Id, SpawnedMonster Monster)> Given, ushort? Shows)> Standing = new(StringComparer.Ordinal);
        public readonly Dictionary<string, StandingPlayerGrant> StandingPlayers = new(StringComparer.Ordinal);
    }

    static readonly RuleTable<SpawnedMonster, MonsterRuleState> MonsterRuleStates = new();
    static readonly RuleTable<GameArea, AreaMonsterGrantState> AreaMonsterGrants = new();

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
        if (checks.Length == 0) return true;
        int i = 0;
        while (i < checks.Length)
        {
            int group = checks[i].Group;
            bool all = true;
            for (; i < checks.Length && checks[i].Group == group; i++)
            {
                if (!all) continue;
                var check = checks[i];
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
                    "self_low_life" => (ulong)m.Life * 2 <= m.MaxLife,
                    "self_full_life" => m.Life >= m.MaxLife,
                    _ => false,
                };
                if (holds == check.Negate) all = false;
            }
            if (all) return true;
        }
        return false;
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
                        if (act.Word2 is "lose_all" or "lose_one")
                            LoseMonsterChargeLocked(area, tid, target, type, now, act.Word2 == "lose_one" ? 1 : 0);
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
                    if (act.Target is "enemy" or "enemies_near" or "enemies_area" or "players_area" or "area")
                    {
                        if (!source.Hostile && act.Target != "players_area") break;
                        var spec = BuffSpecForGrant(bundle, stats);
                        foreach (var p in MonsterPlayerTargets(opponent, origin, act.Target, radius, now))
                            GainTimedBuffLocked(p, spec, seconds, 1, AreaTime(p));
                        break;
                    }
                    var monsterStats = ForMonsters(stats, area.League);
                    string key = $"mfx:{sourceId}:{rule.Rule}:{bundle.Name}";
                    var grantState = AreaMonsterGrants.GetOrCreateValue(area);
                    foreach (var (tid, target) in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                    {
                        if (target.Dead || target.Life == 0) continue;
                        grantState.Timed[(target, key)] = (tid, sourceId, now + seconds, bundle.Shows);
                        bool isNew = !target.TemporaryStats.ContainsKey(key);
                        if (!target.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                            target.SetTemporaryStats(key, monsterStats);
                        if (isNew && bundle.Shows is ushort showRow)
                            area.Buffs.Set(tid, new(showRow, sourceId, U68: Buff.Seconds(seconds)));
                    }
                    break;
                }
                case "ailment":
                {
                    if (seconds <= 0 || !source.Hostile || IsMonsterExtinguished(source, now)) break;
                    foreach (var p in MonsterPlayerTargets(opponent, origin, act.Target, radius, now))
                    {
                        double pNow = AreaTime(p);
                        int mag = val > 0 ? (int)Math.Round(val) : 15;
                        var pStats = StatSourceValues(p);
                        int PGet(uint key) => pStats.GetValueOrDefault(key);
                        var pRng = AreaRng(p);
                        switch (act.Word1)
                        {
                            case "ignite": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Ignite, mag, seconds, pNow, PGet, pRng); break;
                            case "chill": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, mag, seconds, pNow, PGet, pRng); break;
                            case "shock": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Shock, mag, seconds, pNow, PGet, pRng); break;
                            case "freeze": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Freeze, 1, seconds, pNow, PGet, pRng); break;
                        }
                    }
                    break;
                }
                case "ground":
                {
                    if (!source.Hostile) break;
                    var pos = act.Word2 == "enemy" && opponent is not null ? opponent.Walk.Position(AreaTime(opponent)) : origin;
                    double patchRadius = radius > 0 ? radius : 12;
                    double patchSeconds = seconds > 0 ? seconds : 4;
                    var gKind = act.Word1 switch
                    {
                        "shocked_ground" => MonsterGroundEffectKind.Shocked,
                        "chilled_ground" => MonsterGroundEffectKind.Chilled,
                        "burning_ground" => MonsterGroundEffectKind.Burning,
                        _ => MonsterGroundEffectKind.None,
                    };
                    if (gKind != MonsterGroundEffectKind.None)
                        PendingMonsterGrounds.GetOrCreateValue(area).Pending.Enqueue(new(
                            sourceId, gKind, pos, patchRadius, patchSeconds, BuildMonsterGroundStats(gKind, source.Level)));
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
        var candidates = radius > 0 ? area.MonstersNear(origin, radius + 4) : area.Monsters;
        foreach (var (id, m) in candidates)
        {
            if (m.Dead || m.Life == 0 || m.Hostile != source.Hostile) continue;
            if (excludeSelf && ReferenceEquals(m, source)) continue;
            if (radius <= 0 || Dist(origin, m.Walk.Position(now)) <= radius)
                result.Add((id, m));
        }
        return result;
    }

    static List<Player> MonsterPlayerTargets(Player? opponent, (int X, int Y) origin, string target, double radius, double now,
        IReadOnlyList<Player>? areaPlayers = null)
    {
        var result = new List<Player>();
        if (target == "enemy")
        {
            if (opponent is { Closed: false, LeavingArea: false, PlayerLife: > 0 }) result.Add(opponent);
            return result;
        }
        IReadOnlyList<Player>? candidates = areaPlayers ?? (opponent is not null ? RuleAreaPlayers(opponent) : null);
        if (candidates is null) return result;
        foreach (var p in candidates)
        {
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || InTown(p)) continue;
            if (target is "players_area" or "enemies_area" or "area" || radius <= 0 || Dist(origin, p.Walk.Position(now)) <= radius)
                result.Add(p);
        }
        return result;
    }

    /// <summary>Fires monster <c>hit</c> rules when monster <paramref name="m"/> hits <paramref name="player"/>.</summary>
    public static void MonsterHitRulesLocked(Player player, uint monsterId, SpawnedMonster m,
        bool spell, bool critical, bool blocked, bool melee, double now)
    {
        if (!EffectRules.Enabled || m.Dead || m.Life == 0) return;
        var table = CurrentMonsterRules(LeagueFor(player));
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
        if (!EffectRules.Enabled || m.Dead || m.Life == 0) return;
        var table = CurrentMonsterRules(LeagueFor(player));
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
        if (!EffectRules.Enabled) return;
        var table = CurrentMonsterRules(area.League);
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
    public static void StepMonsterRulesLocked(GameArea area, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now,
        IReadOnlyList<Player>? players = null)
    {
        if (!EffectRules.Enabled) return;
        var table = CurrentMonsterRules(area.League);
        bool hasStore = AreaMonsterGrants.TryGetValue(area, out var grantState);
        if (table.Active.Length == 0 && !hasStore) return;
        grantState ??= AreaMonsterGrants.GetOrCreateValue(area);

        // 1. Expire timed monster grants.
        if (grantState.Timed.Count > 0)
        {
            foreach (var (key, (tid, srcId, until, shows)) in grantState.Timed.ToArray())
            {
                if (now < until && !key.Target.Dead) continue;
                grantState.Timed.Remove(key);
                if (!key.Target.Dead)
                {
                    key.Target.RemoveTemporaryStats(key.Key);
                    if (shows is ushort row) area.Buffs.Clear(tid, row, srcId);
                }
            }
        }

        // 2. Reconcile standing ("active") monster & player grants.
        if (table.Active.Length == 0 && grantState.Standing.Count == 0 && grantState.StandingPlayers.Count == 0) return;
        HashSet<string>? activeKeys = null;
        HashSet<string>? activePlayerKeys = null;
        if (table.Active.Length > 0)
        {
            for (int i = 0; i < living.Count; i++)
            {
                var (sourceId, source) = living[i];
                if (source.Dead || source.Life == 0) continue;
                var origin = source.Walk.Position(now);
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
                        double radius = act.Radius.Eval(own, Get);
                        if (act.Target is "enemy" or "enemies_near" or "enemies_area" or "players_area" or "area")
                        {
                            if (!source.Hostile && act.Target != "players_area") continue;
                            if (players is not { Count: > 0 }) continue;
                            (activePlayerKeys ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                            if (!grantState.StandingPlayers.TryGetValue(key, out var pGrant))
                            {
                                pGrant = new(sourceId, source, bundle.Shows, [.. stats.Select(s => (s.Key, s.Value))]);
                                grantState.StandingPlayers[key] = pGrant;
                            }
                            var wantedPlayers = new HashSet<Player>();
                            foreach (var p in MonsterPlayerTargets(null, origin, act.Target, radius, now, players))
                                wantedPlayers.Add(p);
                            foreach (var other in wantedPlayers)
                            {
                                if (!pGrant.Players.TryGetValue(other, out var box))
                                {
                                    box = new StrongBox<bool>(true);
                                    pGrant.Players[other] = box;
                                    var capturedBox = box;
                                    var capturedGrant = pGrant;
                                    GainStandingStats(other, pGrant.Stats,
                                        () => capturedBox.Value && !capturedGrant.Source.Dead && capturedGrant.Source.Life > 0
                                            && other.PlayerLife > 0 && !InTown(other),
                                        alive: () => !capturedGrant.Ended && !capturedGrant.Source.Dead
                                            && capturedGrant.Source.Life > 0 && !other.Closed && !other.LeavingArea);
                                    if (pGrant.Shows is ushort showRow) area.Buffs.Set(other.Id, new(showRow, sourceId));
                                }
                                else if (!box.Value)
                                {
                                    box.Value = true;
                                    if (pGrant.Shows is ushort showRow) area.Buffs.Set(other.Id, new(showRow, sourceId));
                                    MarkPlayerStats(other, PlayerStatStep.Sources);
                                }
                            }
                            foreach (var (other, box) in pGrant.Players.ToArray())
                            {
                                bool departed = other.Closed || other.LeavingArea;
                                if (!departed && (!box.Value || wantedPlayers.Contains(other))) continue;
                                if (departed) pGrant.Players.Remove(other);
                                if (!box.Value) continue;
                                box.Value = false;
                                if (pGrant.Shows is ushort showRow && !departed) area.Buffs.Clear(other.Id, showRow, sourceId);
                                if (!departed) MarkPlayerStats(other, PlayerStatStep.Sources);
                            }
                            continue;
                        }
                        if (act.Target is not ("self" or "allies_near")) continue;
                        (activeKeys ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                        var monsterStats = ForMonsters(stats, area.League);
                        if (!grantState.Standing.TryGetValue(key, out var tracked))
                        {
                            tracked = (sourceId, source, [], bundle.Shows);
                            grantState.Standing[key] = tracked;
                        }
                        var wanted = new HashSet<(uint Id, SpawnedMonster Monster)>();
                        foreach (var pair in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                        {
                            wanted.Add(pair);
                            bool added = !pair.Monster.TemporaryStats.ContainsKey(key);
                            if (!pair.Monster.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                                pair.Monster.SetTemporaryStats(key, monsterStats);
                            if (added && tracked.Shows is ushort showRow)
                                area.Buffs.Set(pair.Id, new(showRow, sourceId));
                            tracked.Given.Add(pair);
                        }
                        foreach (var old in tracked.Given.ToArray())
                            if (!wanted.Contains(old))
                            {
                                if (!old.Monster.Dead)
                                {
                                    old.Monster.RemoveTemporaryStats(key);
                                    if (tracked.Shows is ushort showRow) area.Buffs.Clear(old.Id, showRow, sourceId);
                                }
                                tracked.Given.Remove(old);
                            }
                    }
                }
            }
        }

        // Remove standing grants whose source monster died or lost the stat.
        if (grantState.Standing.Count > 0)
        {
            foreach (var (key, (srcId, _, given, shows)) in grantState.Standing.ToArray())
            {
                if (activeKeys is not null && activeKeys.Contains(key)) continue;
                foreach (var (gid, target) in given)
                    if (!target.Dead)
                    {
                        target.RemoveTemporaryStats(key);
                        if (shows is ushort row) area.Buffs.Clear(gid, row, srcId);
                    }
                grantState.Standing.Remove(key);
            }
        }
        if (grantState.StandingPlayers.Count > 0)
        {
            foreach (var (key, pGrant) in grantState.StandingPlayers.ToArray())
            {
                if (activePlayerKeys is not null && activePlayerKeys.Contains(key)) continue;
                pGrant.Ended = true;
                foreach (var (other, box) in pGrant.Players)
                {
                    if (!box.Value) continue;
                    box.Value = false;
                    if (pGrant.Shows is ushort row && !other.Closed && !other.LeavingArea)
                        area.Buffs.Clear(other.Id, row, pGrant.SourceId);
                    if (!other.Closed && !other.LeavingArea) MarkPlayerStats(other, PlayerStatStep.Sources);
                }
                pGrant.Players.Clear();
                grantState.StandingPlayers.Remove(key);
            }
        }
    }

    /// <summary>Removes all <c>mfx:*</c> monster-rule grants across live areas when the Game module unloads.</summary>
    internal static IDisposable CleanupMonsterRulesOnUnload() => new MonsterRuleCleanup();

    sealed class MonsterRuleCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (area, grantState) in AreaMonsterGrants)
            {
                void Strip()
                {
                    foreach (var ((target, key), (tid, srcId, _, shows)) in grantState.Timed.ToArray())
                    {
                        target.RemoveTemporaryStats(key);
                        if (shows is ushort row) area.Buffs.Clear(tid, row, srcId);
                    }
                    grantState.Timed.Clear();
                    foreach (var (key, (srcId, _, given, shows)) in grantState.Standing.ToArray())
                        foreach (var (gid, target) in given)
                        {
                            target.RemoveTemporaryStats(key);
                            if (shows is ushort row) area.Buffs.Clear(gid, row, srcId);
                        }
                    grantState.Standing.Clear();
                    foreach (var pGrant in grantState.StandingPlayers.Values.ToArray())
                    {
                        pGrant.Ended = true;
                        foreach (var (other, box) in pGrant.Players)
                        {
                            if (!box.Value) continue;
                            box.Value = false;
                            if (pGrant.Shows is ushort row && !other.Closed && !other.LeavingArea)
                                area.Buffs.Clear(other.Id, row, pGrant.SourceId);
                            if (!other.Closed && !other.LeavingArea) MarkPlayerStats(other, PlayerStatStep.Sources);
                        }
                        pGrant.Players.Clear();
                    }
                    grantState.StandingPlayers.Clear();
                    foreach (var (_, m) in area.Monsters)
                        StripPrefix(m);
                    foreach (var (_, m) in area.DormantMonsters)
                        StripPrefix(m);
                }
                if (area.Owned || !area.Driven) Strip();
                else area.Defer(_ => Strip());
            }
            AreaMonsterGrants.Clear();

            static void StripPrefix(SpawnedMonster m)
            {
                if (m.TemporaryStats.Count == 0) return;
                foreach (string key in m.TemporaryStats.Keys.Where(k => k.StartsWith("mfx:", StringComparison.Ordinal)).ToArray())
                    m.RemoveTemporaryStats(key);
            }
        }
    }
}
