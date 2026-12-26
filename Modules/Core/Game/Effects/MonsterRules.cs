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
        FxRules.MonsterRule[] Death,
        bool ActiveHasAlwaysOrVariety)
    {
        public bool IsEmpty => Active.Length == 0 && Hit.Length == 0 && WhenHit.Length == 0 && Death.Length == 0;
    }

    static readonly CompiledMonsterTable EmptyMonsterTable = new([], [], [], [], false);
    static readonly RuleTable<FxRules.MonsterRule[], CompiledMonsterTable> MonsterTables = new();

    static CompiledMonsterTable CompileTable(IEnumerable<FxRules.MonsterRule> all)
    {
        var active = all.Where(r => r.Trigger == "active").ToArray();
        var hit = all.Where(r => r.Trigger == "hit").ToArray();
        var whenHit = all.Where(r => r.Trigger == "when_hit").ToArray();
        var death = all.Where(r => r.Trigger == "death").ToArray();
        if (active.Length == 0 && hit.Length == 0 && whenHit.Length == 0 && death.Length == 0)
            return EmptyMonsterTable;
        bool activeAlwaysOrVariety = false;
        for (int i = 0; i < active.Length; i++)
            if (active[i].Always || active[i].VarietyPrefix is not null) { activeAlwaysOrVariety = true; break; }
        return new(active, hit, whenHit, death, activeAlwaysOrVariety);
    }

    static CompiledMonsterTable CurrentMonsterRules(LeagueRuntime? league) =>
        MonsterTables.GetValue(EffectRules.MonsterRulesFor(league), CompileTable);

    static readonly RuleTable<object, ConditionalWeakTable<StatBundle, CompiledMonsterTable>> ProjectedBundleTables = new();
    sealed record AreaProjectedEntry(object RuleKey, MapMods MapMods, CompiledMonsterTable Table);
    static readonly RuleTable<GameArea, AreaProjectedEntry> AreaProjectedMonsterRules = new();
    sealed class AreaProjectedState
    {
        public readonly object Gate = new();
        public readonly List<WeakReference<SpawnedMonster>> Entries = [];
        public int ActiveCount;
    }
    static readonly RuleTable<GameArea, AreaProjectedState> AreaProjectedStates = new();

    static void TrackAreaActiveProjected(GameArea area, SpawnedMonster m)
    {
        var aps = AreaProjectedStates.GetOrCreateValue(area);
        lock (aps.Gate)
        {
            for (int i = aps.Entries.Count - 1; i >= 0; i--)
            {
                if (!aps.Entries[i].TryGetTarget(out var target)) { aps.Entries.RemoveAt(i); continue; }
                if (ReferenceEquals(target, m))
                {
                    Volatile.Write(ref aps.ActiveCount, aps.Entries.Count);
                    return;
                }
            }
            aps.Entries.Add(new WeakReference<SpawnedMonster>(m));
            Volatile.Write(ref aps.ActiveCount, aps.Entries.Count);
        }
    }

    static void UntrackAreaActiveProjected(GameArea area, SpawnedMonster m)
    {
        if (!AreaProjectedStates.TryGetValue(area, out var aps)) return;
        lock (aps.Gate)
        {
            for (int i = aps.Entries.Count - 1; i >= 0; i--)
                if (!aps.Entries[i].TryGetTarget(out var target) || ReferenceEquals(target, m))
                    aps.Entries.RemoveAt(i);
            Volatile.Write(ref aps.ActiveCount, aps.Entries.Count);
        }
    }

    static bool HasAnyActiveRules(CompiledMonsterTable[] tables)
    {
        for (int i = 0; i < tables.Length; i++)
            if (tables[i].Active.Length > 0) return true;
        return false;
    }

    static CompiledMonsterTable ProjectedMonsterRulesFor(StatBundle? bundle, LeagueRuntime? league)
    {
        if (bundle is null || !bundle.IncludeRules || !EffectRules.Enabled) return EmptyMonsterTable;
        var cacheKey = EffectRules.CacheKeyFor(league);
        var perRule = ProjectedBundleTables.GetOrCreateValue(cacheKey);
        if (perRule.TryGetValue(bundle, out var cached)) return cached;
        var rows = ResolveBundleRules(bundle, league);
        var table = rows.Count == 0
            ? EmptyMonsterTable
            : CompileTable(FxRules.CompileProjectedMonsterRules(rows, $"proj:{bundle.Name}", bundle, MonsterReadsAs(EffectRules.ReadsAsFor(league))));
        perRule.AddOrUpdate(bundle, table);
        return table;
    }

    static void AttachProjectedBundleRules(GameArea? area, SpawnedMonster m, string key, StatBundle? bundle, LeagueRuntime? league)
    {
        var table = ProjectedMonsterRulesFor(bundle, league);
        if (table.IsEmpty)
        {
            DetachProjectedBundleRules(m, key);
            return;
        }
        var state = MonsterRuleStates.GetOrCreateValue(m);
        lock (state)
        {
            state.ProjectedByKey ??= new(StringComparer.Ordinal);
            if (state.ProjectedByKey.TryGetValue(key, out var prev) && ReferenceEquals(prev, table)
                && (!state.HasActiveProjected || ReferenceEquals(state.AttachedArea, area))) return;
            state.ProjectedByKey[key] = table;
            var snap = state.ProjectedByKey.Values.ToArray();
            state.ProjectedSnapshot = snap;
            if (!m.HasProjectedMonsterRules)
            {
                for (int i = 0; i < snap.Length; i++)
                    if (snap[i].WhenHit.Length > 0) { m.HasProjectedMonsterRules = true; break; }
            }
            bool nowActive = HasAnyActiveRules(snap);
            if (state.HasActiveProjected && (!nowActive || !ReferenceEquals(state.AttachedArea, area)))
            {
                if (state.AttachedArea is { } oldArea) UntrackAreaActiveProjected(oldArea, m);
                state.HasActiveProjected = false;
                state.AttachedArea = null;
            }
            if (nowActive && !state.HasActiveProjected && area is not null)
            {
                state.HasActiveProjected = true;
                state.AttachedArea = area;
                TrackAreaActiveProjected(area, m);
            }
        }
    }

    static void DetachProjectedBundleRules(SpawnedMonster m, string key)
    {
        if (!MonsterRuleStates.TryGetValue(m, out var state)) return;
        lock (state)
        {
            if (state.ProjectedByKey is null || !state.ProjectedByKey.Remove(key)) return;
            var snap = state.ProjectedByKey.Count == 0 ? [] : state.ProjectedByKey.Values.ToArray();
            state.ProjectedSnapshot = snap;
            if (state.HasActiveProjected && !HasAnyActiveRules(snap))
            {
                if (state.AttachedArea is { } oldArea) UntrackAreaActiveProjected(oldArea, m);
                state.HasActiveProjected = false;
                state.AttachedArea = null;
            }
        }
    }

    static void DetachProjectedBundleRulesByPrefix(SpawnedMonster m, string prefix)
    {
        if (!MonsterRuleStates.TryGetValue(m, out var state)) return;
        lock (state)
        {
            if (state.ProjectedByKey is not { Count: > 0 } dict) return;
            int removed = 0;
            foreach (string k in dict.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                if (dict.Remove(k)) removed++;
            if (removed == 0) return;
            var snap = dict.Count == 0 ? [] : dict.Values.ToArray();
            state.ProjectedSnapshot = snap;
            if (state.HasActiveProjected && !HasAnyActiveRules(snap))
            {
                if (state.AttachedArea is { } oldArea) UntrackAreaActiveProjected(oldArea, m);
                state.HasActiveProjected = false;
                state.AttachedArea = null;
            }
        }
    }

    static void DetachAllProjectedBundleRules(SpawnedMonster m)
    {
        if (!MonsterRuleStates.TryGetValue(m, out var state)) return;
        lock (state)
        {
            if (state.ProjectedByKey is { Count: > 0 } dict) dict.Clear();
            state.ProjectedSnapshot = [];
            if (state.HasActiveProjected)
            {
                if (state.AttachedArea is { } oldArea) UntrackAreaActiveProjected(oldArea, m);
                state.HasActiveProjected = false;
                state.AttachedArea = null;
            }
        }
    }

    /// <summary>Projects <c>fx_rules</c> from active <c>enemies_area</c> <see cref="EffectRules.AreaGrantsFor"/> onto <paramref name="area"/>.</summary>
    internal static void RegisterAreaMapMods(GameArea? area, MapMods? mapMods, LeagueRuntime? league)
    {
        if (area is null || mapMods is null || !EffectRules.Enabled) return;
        var areaGrants = EffectRules.AreaGrantsFor(league);
        if (areaGrants.Count == 0)
        {
            if (!AreaProjectedMonsterRules.TryGetValue(area, out _)) return;
            lock (AreaProjectedMonsterRules)
                AreaProjectedMonsterRules.Remove(area);
            return;
        }
        var ruleKey = EffectRules.CacheKeyFor(league);
        if (AreaProjectedMonsterRules.TryGetValue(area, out var fast)
            && ReferenceEquals(fast.RuleKey, ruleKey) && ReferenceEquals(fast.MapMods, mapMods))
            return;
        lock (AreaProjectedMonsterRules)
        {
            if (AreaProjectedMonsterRules.TryGetValue(area, out var existing)
                && ReferenceEquals(existing.RuleKey, ruleKey) && ReferenceEquals(existing.MapMods, mapMods))
                return;
            var all = new List<FxRules.MonsterRule>();
            Dictionary<uint, (uint Stat, double Scale)[]>? readsAs = null;
            foreach (var grant in areaGrants)
            {
                if (grant.Target != "enemies_area" || !grant.Bundle.IncludeRules) continue;
                int has = mapMods.Get(grant.Stat);
                if (has == 0) continue;
                var stats = BundleAt(grant.Bundle, grant.Roll + grant.RollPerPoint * has, grant.Effect + grant.EffectPerPoint * has, has);
                if (stats.Count == 0) continue;
                var rows = ResolveBundleRules(grant.Bundle, league);
                if (rows.Count > 0)
                {
                    readsAs ??= MonsterReadsAs(EffectRules.ReadsAsFor(league));
                    all.AddRange(FxRules.CompileProjectedMonsterRules(rows, $"afx:{grant.Rule}:{grant.Bundle.Name}", grant.Bundle, readsAs));
                }
            }
            var table = all.Count == 0 ? EmptyMonsterTable : CompileTable(all);
            AreaProjectedMonsterRules.AddOrUpdate(area, new(ruleKey, mapMods, table));
        }
    }

    static CompiledMonsterTable AreaProjectedTable(GameArea? area, LeagueRuntime? league)
    {
        if (area is null || !AreaProjectedMonsterRules.TryGetValue(area, out var entry)) return EmptyMonsterTable;
        if (ReferenceEquals(entry.RuleKey, EffectRules.CacheKeyFor(league))) return entry.Table;
        RegisterAreaMapMods(area, entry.MapMods, league);
        return AreaProjectedMonsterRules.TryGetValue(area, out var updated) ? updated.Table : EmptyMonsterTable;
    }

    sealed class MonsterRuleState
    {
        public readonly Dictionary<string, double> NextAllowed = new(StringComparer.Ordinal);
        public Dictionary<string, CompiledMonsterTable>? ProjectedByKey;
        public volatile CompiledMonsterTable[] ProjectedSnapshot = [];
        public GameArea? AttachedArea;
        public bool HasActiveProjected;
        public bool DeathRulesFired;
    }

    sealed class StandingPlayerGrant(uint sourceId, SpawnedMonster source, ushort? shows, IReadOnlyDictionary<uint, int> stats)
    {
        public readonly uint SourceId = sourceId;
        public readonly SpawnedMonster Source = source;
        public readonly ushort? Shows = shows;
        public readonly (uint Key, int Value)[] Stats = [.. stats.Select(s => (s.Key, s.Value))];

        public bool Matches(SpawnedMonster actor, ushort? row, IReadOnlyDictionary<uint, int> values) =>
            ReferenceEquals(actor, Source) && row == Shows && values.Count == Stats.Length
            && Stats.All(s => values.TryGetValue(s.Key, out int value) && value == s.Value);
        public readonly Dictionary<Player, StrongBox<bool>> Players = [];
        public bool Ended;
    }

    sealed class AreaMonsterGrantState
    {
        // Multiple timed grants may share one row. Keep its longest outstanding duration.
        readonly Dictionary<(SpawnedMonster Target, uint Source, ushort Row), Dictionary<string, double>> rows = new();

        public void UpdateRow(GameArea area, SpawnedMonster target, uint id, uint source, string key,
            ushort row, double now, double? until)
        {
            var index = (target, source, row);
            if (!rows.TryGetValue(index, out var holders))
            {
                if (until is null) return;
                rows[index] = holders = new(StringComparer.Ordinal);
            }
            if (until.HasValue) holders[key] = until.Value;
            else holders.Remove(key);
            if (holders.Count == 0) rows.Remove(index);
            if (!ReferenceEquals(area.Monsters.GetValueOrDefault(id), target)) return;
            double maxUntil = holders.Count > 0 ? holders.Values.Max() : double.NegativeInfinity;
            if (holders.Count == 0 || target.Dead || target.Life == 0 || maxUntil <= now)
                area.Buffs.Clear(id, row, source);
            else area.Buffs.Set(id, new(row, source, U68: Buff.Seconds(maxUntil - now)));
        }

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
        if (own != 0) return true;
        if (rule.ReadsAs is { Length: > 0 } mapped)
        {
            foreach (var (altStat, scale) in mapped)
            {
                int altVal = m.Effects[altStat];
                if (altVal != 0)
                {
                    own = scale != 0
                        ? (int)Math.Clamp(Math.Round(altVal / scale, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue)
                        : altVal;
                    if (own != 0) return true;
                }
            }
        }
        return false;
    }

    static bool EvalMonsterCountCheck(SpawnedMonster m, FxRules.MonsterCheck check, int own, double now)
    {
        double val = check.CountCounter is { } counterName
            ? RuleCounterValue(m, counterName, now)
            : check.CountStatKey != 0 ? m.Effects[check.CountStatKey] : 0;
        double low = check.CountMin is { } min ? min.Eval(own, key => m.Effects[key]) : double.NegativeInfinity;
        double high = check.CountMax is { } max ? max.Eval(own, key => m.Effects[key]) : double.PositiveInfinity;
        return val >= low && val <= high;
    }

    static bool PassesMonsterChecks(SpawnedMonster m, FxRules.MonsterCheck[] checks, bool spell, bool critical, bool blocked, bool melee, int own, double now, bool secondary = false)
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
                    "attack" => !spell && !secondary,
                    "melee" => melee,
                    "blocked" => blocked,
                    "normal" => m.Rarity == MonsterRarity.Normal,
                    "magic" => m.Rarity == MonsterRarity.Magic,
                    "rare" => m.Rarity == MonsterRarity.Rare,
                    "unique" => m.Rarity == MonsterRarity.Unique,
                    "rare_or_unique" => m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique,
                    "self_low_life" => (ulong)m.Life * 2 <= m.MaxLife,
                    "self_full_life" => m.Life >= m.MaxLife,
                    "self_chilled" => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
                    "self_frozen" => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0,
                    "self_shocked" => m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0,
                    "self_ignited" => m.Ignites.IgnitedAt(now),
                    "self_bleeding" => m.Bleeds.IgnitedAt(now),
                    "self_poisoned" => m.Poisons.Stacks(now) > 0,
                    "self_cursed" => m.HasCurses && m.Curses.HasActive(now),
                    "count" => EvalMonsterCountCheck(m, check, own, now),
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
                    int count = Math.Max(1, (int)Math.Round(val));
                    foreach (var (tid, target) in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                    {
                        if (act.Word2 is "lose_all" or "lose_one")
                            LoseMonsterChargeLocked(area, tid, target, type, now, act.Word2 == "lose_one" ? 1 : 0);
                        else GrantMonsterChargeLocked(area, tid, target, type, now,
                            act.Word2 == "to_maximum" ? MonsterChargeMaximum(target, type) : count, allowFriendly: !target.Hostile);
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
                        if (target.Life != before) area.Life.Changed(tid, InstanceProtocol.LifeReasonHit);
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
                        if (grantState.Timed.TryGetValue((target, key), out var old) && old.Shows is ushort previous && previous != bundle.Shows)
                            grantState.UpdateRow(area, target, tid, old.SourceId, key, previous, now, null);
                        grantState.Timed[(target, key)] = (tid, sourceId, now + seconds, bundle.Shows);
                        if (!target.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                            ChangeGrantLayer(area, tid, target, key, monsterStats, bundle, area.League);
                        if (bundle.Shows is ushort showRow)
                            grantState.UpdateRow(area, target, tid, sourceId, key, showRow, now, now + seconds);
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
                        var pStats = WithShieldAilmentAvoidanceLocked(p, StatSourceValues(p));
                        int PGet(uint key) => pStats.GetValueOrDefault(key);
                        var pRng = AreaRng(p);
                        switch (act.Word1)
                        {
                            case "ignite":
                                p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Ignite, mag, seconds, pNow,
                                    DamagingAilmentDefencesAt(p, pNow, PGet), pRng);
                                break;
                            case "chill": p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, mag, seconds, pNow, PGet, pRng); break;
                            case "shock":
                                long shocks = p.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Shock);
                                p.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Shock, mag, seconds, pNow, PGet, pRng,
                                    canInflict: null, source: sourceId);
                                if (p.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Shock) > shocks)
                                    ReflectShockLocked(p, pNow, PGet);
                                break;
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
                    if (act.Word1 == "consecrated_ground")
                    {
                        SpawnMonsterConsecratedGroundLocked(area, opponent, pos, patchRadius, patchSeconds, now);
                        break;
                    }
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
        var league = LeagueFor(player);
        var table = CurrentMonsterRules(league);
        var areaHit = m.Hostile ? AreaProjectedTable(player.Area, league).Hit : [];
        CompiledMonsterTable[] monsterProj = MonsterRuleStates.TryGetValue(m, out var state) ? state.ProjectedSnapshot : [];
        bool hasMonsterHit = false;
        for (int i = 0; i < monsterProj.Length; i++)
            if (monsterProj[i].Hit.Length > 0) { hasMonsterHit = true; break; }
        if (table.Hit.Length == 0 && areaHit.Length == 0 && !hasMonsterHit) return;
        var rng = AreaRng(player);
        void RunRules(FxRules.MonsterRule[] rules)
        {
            foreach (var rule in rules)
            {
                if (!MatchesMonsterRule(m, rule, out int own)) continue;
                if (!PassesMonsterChecks(m, rule.Checks, spell, critical, blocked, melee, own, now)) continue;
                if (!MonsterRuleReady(m, rule, own, now, rng)) continue;
                ExecuteMonsterActionsLocked(player.Area, monsterId, m, player, rule, own, now, rng);
            }
        }
        if (table.Hit.Length > 0) RunRules(table.Hit);
        if (areaHit.Length > 0) RunRules(areaHit);
        if (hasMonsterHit)
            foreach (var pt in monsterProj)
                if (pt.Hit.Length > 0) RunRules(pt.Hit);
    }

    internal static bool MonsterWhenHitRulesPossible(Player player)
    {
        if (!EffectRules.Enabled) return false;
        var league = LeagueFor(player);
        if (CurrentMonsterRules(league).WhenHit.Length > 0) return true;
        return player.Area is { } area && AreaProjectedTable(area, league).WhenHit.Length > 0;
    }

    /// <summary>Fires monster <c>when_hit</c> rules when <paramref name="player"/>'s hit lands on monster <paramref name="m"/>.</summary>
    public static void MonsterWhenHitRulesLocked(Player player, uint monsterId, SpawnedMonster m,
        bool spell, bool critical, bool melee, double now) =>
        MonsterWhenHitRulesLocked(player, monsterId, m, spell, critical, melee, now, secondary: false);

    internal static void MonsterWhenHitRulesLocked(Player player, uint monsterId, SpawnedMonster m,
        bool spell, bool critical, bool melee, double now, bool secondary)
    {
        if (!EffectRules.Enabled || m.Dead || m.Life == 0) return;
        var league = LeagueFor(player);
        var table = CurrentMonsterRules(league);
        var areaWhenHit = m.Hostile ? AreaProjectedTable(player.Area, league).WhenHit : [];
        CompiledMonsterTable[] monsterProj = MonsterRuleStates.TryGetValue(m, out var state) ? state.ProjectedSnapshot : [];
        bool hasMonsterWhenHit = false;
        for (int i = 0; i < monsterProj.Length; i++)
            if (monsterProj[i].WhenHit.Length > 0) { hasMonsterWhenHit = true; break; }
        if (table.WhenHit.Length == 0 && areaWhenHit.Length == 0 && !hasMonsterWhenHit) return;
        var rng = AreaRng(player);
        void RunRules(FxRules.MonsterRule[] rules)
        {
            foreach (var rule in rules)
            {
                if (!MatchesMonsterRule(m, rule, out int own)) continue;
                if (!PassesMonsterChecks(m, rule.Checks, spell, critical, blocked: false, melee, own, now, secondary)) continue;
                if (!MonsterRuleReady(m, rule, own, now, rng)) continue;
                ExecuteMonsterActionsLocked(player.Area, monsterId, m, player, rule, own, now, rng);
            }
        }
        if (table.WhenHit.Length > 0) RunRules(table.WhenHit);
        if (areaWhenHit.Length > 0) RunRules(areaWhenHit);
        if (hasMonsterWhenHit)
            foreach (var pt in monsterProj)
                if (pt.WhenHit.Length > 0) RunRules(pt.WhenHit);
    }

    /// <summary>Fires monster <c>death</c> rules once when monster <paramref name="dead"/> dies.</summary>
    public static void MonsterDeathRulesLocked(GameArea area, uint monsterId, SpawnedMonster dead, Player? killer, double now)
    {
        if (!EffectRules.Enabled) return;
        var table = CurrentMonsterRules(area.League);
        var areaDeath = dead.Hostile ? AreaProjectedTable(area, area.League).Death : [];
        CompiledMonsterTable[] monsterProj = MonsterRuleStates.TryGetValue(dead, out var existingState) ? existingState.ProjectedSnapshot : [];
        bool hasMonsterDeath = false;
        for (int i = 0; i < monsterProj.Length; i++)
            if (monsterProj[i].Death.Length > 0) { hasMonsterDeath = true; break; }
        if (table.Death.Length == 0 && areaDeath.Length == 0 && !hasMonsterDeath)
        {
            if (monsterProj.Length > 0) DetachAllProjectedBundleRules(dead);
            return;
        }
        var state = existingState ?? MonsterRuleStates.GetOrCreateValue(dead);
        if (state.DeathRulesFired) return;
        state.DeathRulesFired = true;
        var rng = killer is not null ? AreaRng(killer) : Random.Shared;
        void RunRules(FxRules.MonsterRule[] rules)
        {
            foreach (var rule in rules)
            {
                if (!MatchesMonsterRule(dead, rule, out int own)) continue;
                if (!PassesMonsterChecks(dead, rule.Checks, spell: false, critical: false, blocked: false, melee: false, own, now)) continue;
                if (!MonsterRuleReady(dead, rule, own, now, rng)) continue;
                ExecuteMonsterActionsLocked(area, monsterId, dead, killer, rule, own, now, rng);
            }
        }
        if (table.Death.Length > 0) RunRules(table.Death);
        if (areaDeath.Length > 0) RunRules(areaDeath);
        if (hasMonsterDeath)
            foreach (var pt in monsterProj)
                if (pt.Death.Length > 0) RunRules(pt.Death);
        if (monsterProj.Length > 0) DetachAllProjectedBundleRules(dead);
    }

    static void EndStandingPlayerGrant(GameArea area, StandingPlayerGrant pGrant)
    {
        pGrant.Ended = true;
        foreach (var (other, box) in pGrant.Players)
        {
            if (!box.Value) continue;
            box.Value = false;
            if (pGrant.Shows is ushort row)
                area.Buffs.Clear(other.Id, row, pGrant.SourceId);
            if (!other.Closed && !other.LeavingArea) MarkPlayerStats(other, PlayerStatStep.Sources);
        }
        pGrant.Players.Clear();
    }

    static void EndStandingMonsterGrant(GameArea area, uint id, SpawnedMonster target, string key, uint source, ushort? shows)
    {
        ChangeGrantLayer(area, id, target, key, null, null, area.League);
        if (shows is ushort row && ReferenceEquals(area.Monsters.GetValueOrDefault(id), target))
            area.Buffs.Clear(id, row, source);
    }

    /// <summary>Steps standing (<c>active</c>) monster rules and expires timed monster-rule grants in the area.</summary>
    public static void StepMonsterRulesLocked(GameArea area, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now,
        IReadOnlyList<Player>? players = null)
    {
        if (!EffectRules.Enabled) return;
        var table = CurrentMonsterRules(area.League);
        bool hasStore = AreaMonsterGrants.TryGetValue(area, out var grantState);
        var areaProjActive = AreaProjectedTable(area, area.League).Active;
        AreaProjectedState? areaProjState = AreaProjectedStates.TryGetValue(area, out var aps) ? aps : null;
        bool hasMonsterActive = areaProjState is not null && Volatile.Read(ref areaProjState.ActiveCount) > 0;
        bool hasProjectedActive = areaProjActive.Length > 0 || hasMonsterActive;
        if (table.Active.Length == 0 && !hasStore && !hasProjectedActive) return;
        grantState ??= AreaMonsterGrants.GetOrCreateValue(area);

        // 1. Expire timed monster grants without allocating unless something actually expired.
        if (grantState.Timed.Count > 0)
        {
            List<((SpawnedMonster Target, string Key) Key, uint Tid, uint SrcId, ushort? Shows)>? expired = null;
            foreach (var (key, (tid, srcId, until, shows)) in grantState.Timed)
                if (now >= until || key.Target.Dead || key.Target.Life == 0)
                    (expired ??= []).Add((key, tid, srcId, shows));
            if (expired is not null)
                for (int i = 0; i < expired.Count; i++)
                {
                    var (key, tid, srcId, shows) = expired[i];
                    grantState.Timed.Remove(key);
                    ChangeGrantLayer(area, tid, key.Target, key.Key, null, null, area.League);
                    if (shows is ushort row)
                        grantState.UpdateRow(area, key.Target, tid, srcId, key.Key, row, now, null);
                }
        }

        // 2. Reconcile standing ("active") monster & player grants.
        hasMonsterActive = areaProjState is not null && Volatile.Read(ref areaProjState.ActiveCount) > 0;
        hasProjectedActive = areaProjActive.Length > 0 || hasMonsterActive;
        if (table.Active.Length == 0 && !hasProjectedActive && grantState.Standing.Count == 0 && grantState.StandingPlayers.Count == 0) return;
        HashSet<string>? activeKeys = null;
        HashSet<string>? activePlayerKeys = null;
        int matchedActiveProjectedMonsters = 0;
        if (table.Active.Length > 0 || hasProjectedActive)
        {
            bool tableNeedsEffects = table.Active.Length > 0 && !table.ActiveHasAlwaysOrVariety;
            for (int i = 0; i < living.Count; i++)
            {
                var (sourceId, source) = living[i];
                if (source.Dead || source.Life == 0) continue;
                CompiledMonsterTable[] projSnapshot = hasMonsterActive && MonsterRuleStates.TryGetValue(source, out var srcState)
                    ? srcState.ProjectedSnapshot : [];
                if (projSnapshot.Length > 0 && HasAnyActiveRules(projSnapshot)) matchedActiveProjectedMonsters++;
                bool runTable = table.Active.Length > 0 && (!tableNeedsEffects || source.Effects.Ids.Count > 0);
                bool runAreaProj = source.Hostile && areaProjActive.Length > 0;
                if (!runTable && !runAreaProj && projSnapshot.Length == 0) continue;
                var origin = source.Walk.Position(now);
                void RunActiveRules(FxRules.MonsterRule[] activeRules)
                {
                    foreach (var rule in activeRules)
                    {
                        if (!MatchesMonsterRule(source, rule, out int own)) continue;
                        if (!PassesMonsterChecks(source, rule.Checks, spell: false, critical: false, blocked: false, melee: false, own, now)) continue;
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
                                if (!grantState.StandingPlayers.TryGetValue(key, out var pGrant)
                                    || !pGrant.Matches(source, bundle.Shows, stats))
                                {
                                    if (pGrant is not null) EndStandingPlayerGrant(area, pGrant);
                                    pGrant = new(sourceId, source, bundle.Shows, stats);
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
                                    if (pGrant.Shows is ushort showRow) area.Buffs.Clear(other.Id, showRow, sourceId);
                                    if (!departed) MarkPlayerStats(other, PlayerStatStep.Sources);
                                }
                                continue;
                            }
                            if (act.Target is not ("self" or "allies_near")) continue;
                            (activeKeys ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                            var monsterStats = ForMonsters(stats, area.League);
                            if (!grantState.Standing.TryGetValue(key, out var tracked)
                                || !ReferenceEquals(tracked.Source, source) || tracked.Shows != bundle.Shows)
                            {
                                if (tracked.Given is not null)
                                {
                                    foreach (var old in tracked.Given)
                                        EndStandingMonsterGrant(area, old.Id, old.Monster, key, tracked.SourceId, tracked.Shows);
                                    tracked.Given.Clear();
                                }
                                tracked = (sourceId, source, [], bundle.Shows);
                                grantState.Standing[key] = tracked;
                            }
                            var wanted = new HashSet<(uint Id, SpawnedMonster Monster)>();
                            foreach (var pair in MonsterAllyTargets(area, sourceId, source, act.Target, radius, act.ExcludeSelf, now))
                            {
                                wanted.Add(pair);
                                bool added = !pair.Monster.TemporaryStats.ContainsKey(key);
                                if (!pair.Monster.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                                    ChangeGrantLayer(area, pair.Id, pair.Monster, key, monsterStats, bundle, area.League);
                                if (added && tracked.Shows is ushort showRow)
                                    area.Buffs.Set(pair.Id, new(showRow, sourceId));
                                tracked.Given.Add(pair);
                            }
                            foreach (var old in tracked.Given.ToArray())
                                if (!wanted.Contains(old))
                                {
                                    EndStandingMonsterGrant(area, old.Id, old.Monster, key, sourceId, tracked.Shows);
                                    tracked.Given.Remove(old);
                                }
                        }
                    }
                }
                if (runTable) RunActiveRules(table.Active);
                if (runAreaProj) RunActiveRules(areaProjActive);
                foreach (var pt in projSnapshot)
                    if (pt.Active.Length > 0) RunActiveRules(pt.Active);
            }
            if (hasMonsterActive && matchedActiveProjectedMonsters == 0 && areaProjState is not null)
            {
                List<SpawnedMonster>? staleDead = null;
                lock (areaProjState.Gate)
                {
                    for (int i = areaProjState.Entries.Count - 1; i >= 0; i--)
                    {
                        if (!areaProjState.Entries[i].TryGetTarget(out var target))
                        {
                            areaProjState.Entries.RemoveAt(i);
                            continue;
                        }
                        bool aliveInArea = !target.Dead && target.Life > 0
                            && (area.Monsters.Values.Contains(target)
                                || area.DormantRoster.Values.Contains(target)
                                || (players is not null && players.Any(p => LivingMinions(p).Any(lm => ReferenceEquals(lm.Monster, target)))));
                        if (!aliveInArea)
                        {
                            areaProjState.Entries.RemoveAt(i);
                            (staleDead ??= []).Add(target);
                        }
                    }
                    Volatile.Write(ref areaProjState.ActiveCount, areaProjState.Entries.Count);
                }
                if (staleDead is not null)
                    foreach (var deadTarget in staleDead) DetachAllProjectedBundleRules(deadTarget);
            }
        }

        // Remove standing grants whose source monster died or lost the stat.
        if (grantState.Standing.Count > 0)
        {
            foreach (var (key, (srcId, _, given, shows)) in grantState.Standing.ToArray())
            {
                if (activeKeys is not null && activeKeys.Contains(key)) continue;
                foreach (var (gid, target) in given)
                    EndStandingMonsterGrant(area, gid, target, key, srcId, shows);
                grantState.Standing.Remove(key);
            }
        }
        if (grantState.StandingPlayers.Count > 0)
        {
            foreach (var (key, pGrant) in grantState.StandingPlayers.ToArray())
            {
                if (activePlayerKeys is not null && activePlayerKeys.Contains(key)) continue;
                EndStandingPlayerGrant(area, pGrant);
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
                        if (shows is ushort row && ReferenceEquals(area.Monsters.GetValueOrDefault(tid), target))
                            area.Buffs.Clear(tid, row, srcId);
                    }
                    grantState.Timed.Clear();
                    foreach (var (key, (srcId, _, given, shows)) in grantState.Standing.ToArray())
                        foreach (var (gid, target) in given)
                        {
                            target.RemoveTemporaryStats(key);
                            if (shows is ushort row && ReferenceEquals(area.Monsters.GetValueOrDefault(gid), target))
                                area.Buffs.Clear(gid, row, srcId);
                        }
                    grantState.Standing.Clear();
                    foreach (var pGrant in grantState.StandingPlayers.Values.ToArray())
                    {
                        EndStandingPlayerGrant(area, pGrant);
                    }
                    grantState.StandingPlayers.Clear();
                    foreach (var (_, m) in area.Monsters)
                        StripPrefix(m);
                    foreach (var (_, m) in area.DormantRoster)
                        StripPrefix(m);
                }
                if (area.Owned || !area.Driven) Strip();
                else area.Defer(_ => Strip());
            }
            AreaMonsterGrants.Clear();
            lock (AreaProjectedMonsterRules)
                AreaProjectedMonsterRules.Clear();
            foreach (var (m, _) in MonsterRuleStates)
                DetachAllProjectedBundleRules(m);
            AreaProjectedStates.Clear();
            ProjectedBundleTables.Clear();

            static void StripPrefix(SpawnedMonster m)
            {
                DetachProjectedBundleRulesByPrefix(m, "mfx:");
                if (m.TemporaryStats.Count == 0) return;
                foreach (string key in m.TemporaryStats.Keys.Where(k => k.StartsWith("mfx:", StringComparison.Ordinal)).ToArray())
                    m.RemoveTemporaryStats(key);
            }
        }
    }
}
