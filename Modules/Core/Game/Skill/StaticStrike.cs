using GameServer.Core.Projectiles;

static partial class Game
{
    public const ushort StaticStrikeBuffRow = 1172;
    const ushort StaticStrikeActionHash = 0x2254;

    sealed class StaticStrikeState
    {
        public long PulseGeneration;
        public long ExpiryGeneration;
        public bool Running;
        public GameArea? Area;
        public double Until;
        public int IntervalMs;
        public ushort SkillId;
        public ushort Sequence;
        public (int Base, int Multiplier)? Ambush;
        public ushort BuffTag;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem;
        public SupportedGem Source = null!;
        public RuthlessUse Ruthless;
        public bool CryExerted;
        public int? RallyingDamage;
    }

    static readonly RuleTable<Player, StaticStrikeState> StaticStrikeStates = new();

    public static bool IsStaticStrike(int effect) => Skills.EffectId(effect) is "StaticStrike" or "StaticStrikeAltX";

    static bool IsGatheringLightning(int effect) => Skills.EffectId(effect) == "StaticStrikeAltX";

    public static Task ScheduleStaticStrike(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, int recoveryGeneration,
        CooldownUseTicket? ticket, SkillCriticalRoll criticalRoll, ushort sequence, double? swingAt,
        bool cryExerted = false, int ancestralTargets = 0, int? rallyingDamage = null) =>
        ScheduleStaticStrike(player, skillId, gem, from, aim, targetId, recoveryGeneration, ticket, criticalRoll,
            sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse: null);

    internal static Task ScheduleStaticStrike(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, int recoveryGeneration,
        CooldownUseTicket? ticket, SkillCriticalRoll criticalRoll, ushort sequence, double? swingAt,
        bool cryExerted, int ancestralTargets, int? rallyingDamage, TraumaUse? traumaUse)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        double acceptedAt = swingAt ?? ProjectileWorldTime(player);
        double duration = SupportedAttackSeconds(player, skillId, sequence);
        double contact = GemAttackContactDelay(player, gem.Effect, duration, out _, out _);
        int repeats = MeleeAttackRepeats(player, skillId);
        int action = player.ActionCount;
        var source = SupportedSkill(player, skillId);
        var repeatTargets = CaptureMeleeRepeatTargets(player, skillId, source, repeats, sequence, targetId, aim);
        var ruthless = CaptureRuthlessUse(player, skillId, source.Stats.GetValueOrDefault);
        bool Valid() => session.Active && player.ActionInterruptionGeneration == recoveryGeneration
            && (ticket?.Current(player) ?? PlayerStateAllowsAction(player))
            && SameTriggerSource(source, SupportedSkill(player, skillId))
            && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null;
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            int index = repeat;
            double start = acceptedAt + repeat * duration;
            bool RepeatValid() => Valid() && (index == 0 || player.ActionCount == action);
            ScheduleMeleeRepeatTarget(session, repeatTargets, index, start, RepeatValid);
            session.Runtime.Schedule(ProjectileRuntime.Time(start + contact),
                () =>
                {
                    if (!RepeatValid()) return;
                    var hit = index > 0 && repeatTargets is not null
                        ? repeatTargets.Select(index, ProjectileWorldTime(player)) : new(targetId, aim);
                    ReleaseStaticStrike(player, session, skillId, gem, from, hit.At, hit.Target,
                        criticalRoll, sequence, index, cryExerted, ruthless, ancestralTargets, rallyingDamage, traumaUse);
                });
        }
        return Task.CompletedTask;
    }

    public static void ReleaseStaticStrike(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, SkillCriticalRoll criticalRoll,
        ushort sequence, int repeat = 0, bool cryExerted = false, double? ruthlessMore = null, int ancestralTargets = 0, int? rallyingDamage = null) =>
        ReleaseStaticStrike(player, session, skillId, gem, from, aim, targetId, criticalRoll, sequence, repeat,
            cryExerted, ruthlessMore is double more ? new RuthlessUse(more, 1, 0) : null, ancestralTargets, rallyingDamage, traumaUse: null);

    internal static void ReleaseStaticStrike(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, SkillCriticalRoll criticalRoll,
        ushort sequence, int repeat, bool cryExerted, RuthlessUse? ruthlessUse, int ancestralTargets, int? rallyingDamage,
        TraumaUse? traumaUse)
    {
        if (IsGatheringLightning(gem.Effect))
        {
            ReleaseGatheringLightning(player, session, skillId, gem, from, aim, targetId, criticalRoll, sequence,
                repeat, cryExerted, ruthlessUse, ancestralTargets, rallyingDamage, traumaUse);
            return;
        }
        bool hit = false;
        var source = SupportedSkill(player, skillId);
        var ruthless = ruthlessUse ?? CaptureRuthlessUse(player, skillId, source.Stats.GetValueOrDefault);
        var melee = AreaSkillHitForUse(ruthless, player, skillId, gem, from, aim,
            immediate: true, sequence: sequence, criticalRoll: criticalRoll, targetId: targetId,
            onHit: _ => hit = true, scheduledSession: session, cryExerted: cryExerted, repeat: repeat, ancestralTargets: ancestralTargets,
            rallyingDamage: rallyingDamage, traumaUse: traumaUse);
        if (!melee.IsCompleted) throw new InvalidOperationException("Scheduled Static Strike contact must not yield.");
        melee.GetAwaiter().GetResult();
        if (hit) StartStaticStrike(player, skillId, gem, sequence, source,
            ruthless, cryExerted, rallyingDamage, criticalRoll);
    }

    static void ClearStaticStrike(Player player, StaticStrikeState state)
    {
        state.Running = false;
        (state.Area ?? player.Area).Buffs.Clear(player.Id, StaticStrikeBuffRow, player.Id, tag: state.BuffTag);
        state.Area = null;
    }

    static void StartStaticStrike(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, ushort sequence, SupportedGem source,
        RuthlessUse ruthless, bool cryExerted, int? rallyingDamage, SkillCriticalRoll contactCritical)
    {
        int baseDuration = source.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (baseDuration <= 0) return;
        double seconds = Math.Max(.1, SkillDurationModifiers.Seconds(baseDuration,
            n => CharacterPlayerStats(player).GetValueOrDefault(n), n => source.Stats.GetValueOrDefault(n)));
        double now = AreaTime(player);
        int interval = StaticStrikeIntervalMs(source);
        var state = StaticStrikeStates.GetOrCreateValue(player);
        bool sameArea = ReferenceEquals(state.Area, player.Area);
        bool keepPulse = state.Running && sameArea && now < state.Until && state.IntervalMs == interval;
        if (state.Running && (!sameArea || state.BuffTag != sequence))
            (state.Area ?? player.Area).Buffs.Clear(player.Id, StaticStrikeBuffRow, player.Id, tag: state.BuffTag);
        long expiryGeneration = ++state.ExpiryGeneration;
        state.Area = player.Area;
        state.Until = now + seconds;
        state.IntervalMs = interval;
        state.SkillId = skillId;
        state.Sequence = sequence;
        state.Ambush = contactCritical.AmbushExerted ? (contactCritical.AmbushBaseCrit, contactCritical.AmbushCritMultiplier) : null;
        state.BuffTag = sequence;
        state.Gem = gem;
        state.Source = source;
        state.Ruthless = ruthless;
        state.CryExerted = cryExerted;
        state.RallyingDamage = rallyingDamage;
        state.Running = true;
        // Client StaticStrikeNew (3.29.3c FUN_141b17220 / FUN_141b17570 / FUN_141b175d0) activates and stops its
        // native periodic beam engine only when static_strike_buff carries SourceSkill == action sequence (+0x42)
        // and ActiveSkill.Id == skillId (+0x48). Using sequence as Tag forces a fresh wire instance on refresh so
        // the client restarts its countdown clock and binds to the newly cloned StaticStrikeNew instance.
        ushort actionHash = SkillsFor(player).ActionHash(gem.Effect) ?? StaticStrikeActionHash;
        player.Area.Buffs.Set(player.Id, new(StaticStrikeBuffRow, player.Id, sequence,
            U68: Buff.Seconds(seconds), ActiveSkill: (skillId, actionHash), Tag: sequence));
        if (!keepPulse)
        {
            long pulseGeneration = ++state.PulseGeneration;
            EveryAsPlayer(player, interval,
                () =>
                {
                    if (StaticStrikeCurrent(player, state, pulseGeneration)) return true;
                    if (state.Running && state.PulseGeneration == pulseGeneration) ClearStaticStrike(player, state);
                    return false;
                },
                _ => StaticStrikePulse(player, state, pulseGeneration));
        }
        AfterAsPlayer(player, seconds, p =>
        {
            if (!state.Running || state.ExpiryGeneration != expiryGeneration) return Task.CompletedTask;
            ClearStaticStrike(p, state);
            return Task.CompletedTask;
        });
    }

    static int StaticStrikeIntervalMs(SupportedGem source) => StaticStrikeIntervalMs(source.Stats.GetValueOrDefault);

    static int StaticStrikeIntervalMs(Func<uint, int> get)
    {
        int baseMs = Math.Max(1, get(Stat.StaticStrikeBaseZapFrequencyMs));
        int speed = get(Stat.StaticStrikeZapSpeedPlusPct);
        return Math.Max(1, (int)Math.Round(baseMs * 100.0 / Math.Max(1, 100 + speed)));
    }

    static bool StaticStrikeCurrent(Player player, StaticStrikeState state, long pulseGeneration) =>
        state.Running && ReferenceEquals(state.Area, player.Area) && state.PulseGeneration == pulseGeneration
        && AreaTime(player) < state.Until
        && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
        && SameTriggerSource(state.Source, SupportedSkill(player, state.SkillId))
        && Skills.EffectId(state.Source.Effect) == "StaticStrike"
        && GemSkillInstanceDisabled(player, state.Source.Effect, state.SkillId) is null;

    public static Task PulseStaticStrike(Player player) =>
        StaticStrikeStates.TryGetValue(player, out var state) && state.Running
            ? StaticStrikePulse(player, state, state.PulseGeneration)
            : Task.CompletedTask;

    static Task StaticStrikePulse(Player player, StaticStrikeState state, long pulseGeneration)
    {
        if (!StaticStrikeCurrent(player, state, pulseGeneration))
        {
            if (state.Running && state.PulseGeneration == pulseGeneration) ClearStaticStrike(player, state);
            return Task.CompletedTask;
        }
        var session = ProjectilesFor(player);
        session.Advance();
        SkillCriticalRoll? critical = null;
        if (state.Ambush is { } ambush)
        {
            critical = CaptureSkillCriticalRoll(player, state.SkillId);
            critical.SetAmbush(ambush.Base, ambush.Multiplier);
        }
        StaticStrikeBeams(player, session, state.Gem, SupportedSkill(player, state.SkillId),
            player.Walk.Position(ProjectileWorldTime(player)), state.Sequence, critical, null, state);
        return Task.CompletedTask;
    }

    static void StartProxyStaticStrike(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        RetainedAreaAttack attack, (int X, int Y) at, Func<bool> current)
    {
        var source = attack.Gem;
        int duration = source.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        double seconds = SkillDurationModifiers.Seconds(duration, CharacterPlayerStats(player).GetValueOrDefault,
            source.Stats.GetValueOrDefault);
        long interval = ProjectileRuntime.Time(StaticStrikeIntervalMs(source) / 1000d);
        long expires = session.Runtime.Now + ProjectileRuntime.Time(seconds);
        Schedule(session.Runtime.Now + interval);

        void Schedule(long when)
        {
            if (when >= expires) return;
            session.ScheduleContact(when, () => session.Active && player.PlayerLife > 0 && current(), () =>
            {
                StaticStrikeBeams(player, session, gem, source, at, 0xffff, null, attack);
                Schedule(when + interval);
            });
        }
    }

    static void StaticStrikeBeams(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) from, ushort sequence, SkillCriticalRoll? critical, RetainedAreaAttack? attack,
        StaticStrikeState? state = null)
    {
        double now = ProjectileWorldTime(player);
        // Client StaticStrikeNew (3.29.3c FUN_141b16ad0) uses 25 cells (0x19 = 2.5 m) scaled by AoE.
        int radius = SkillRadius(player, 25, source.Stats, spell: false, source.Effect);
        int chainRadius = Math.Max(1, (int)Math.Round(radius * (100.0 + source.Stats.GetValueOrDefault(Stat.ChainingRangePlusPct)) / 100.0));
        int count = Math.Max(1, source.Stats.GetValueOrDefault(Stat.StaticStrikeNumberOfBeamTargets)
            + source.Stats.GetValueOrDefault(Stat.StaticStrikeAdditionalNumberOfBeamTargets));
        int baseChains = ActorScale.Saturate((long)source.Stats.GetValueOrDefault(Stat.NumberOfChains)
            + CharacterPlayerStats(player).GetValueOrDefault(Stat.NumberOfChains));
        int chains = FinalChainCount(baseChains, source.Stats.GetValueOrDefault(Stat.SupportChainCountPlusPctFinal));
        double more = Math.Max(0, 1 + source.Stats.GetValueOrDefault(Stat.StaticStrikeBeamDamagePlusPctFinal) / 100.0);
        var sphere = attack is null ? session.ReadyHydrosphere() : null;
        var targets = StaticStrikeTargets(player, from, radius, chainRadius, count, chains, now,
            sphere is { } ready ? (ready.Id, ready.At) : null);
        uint sphereId = 0;
        if (sphere is { } selected && targets.Any(t => t.Id == selected.Id))
        {
            var hand = AttackHandFor(player, gem.Id, sequence);
            if (session.HydrosphereSkillHit(selected.Id, gem.Id, source, spell: false,
                    criticalRoll: critical, area: null, weapon: HandWeapon(player, hand),
                    weaponCritical: hand == AttackHand.Off ? HandWeaponCritical(player, hand) : null, more: more))
                sphereId = selected.Id;
            else
                targets = StaticStrikeTargets(player, from, radius, chainRadius, count, chains, now, sphere: null);
        }
        foreach (var target in targets)
        {
            if (target.Id == sphereId) continue;
            int reach = Math.Max(radius, (int)Math.Ceiling(Dist(from, target.Position)) + 1);
            var task = AreaSkillHitForUse(state?.Ruthless ?? RuthlessUse.None, player, gem.Id, gem,
                from, target.Position, immediate: true, sequence: sequence, melee: false, criticalRoll: critical,
                damageMore: more, radiusOverride: reach, targetId: target.Id, singleStrikeTarget: target.Id,
                scheduledSession: session, cryExerted: state?.CryExerted ?? false,
                rallyingDamage: state?.RallyingDamage, allowMeleeSplash: false, retainedAttack: attack);
            if (!task.IsCompleted) throw new InvalidOperationException("Static Strike beam contact must not yield.");
            task.GetAwaiter().GetResult();
        }
    }

    public static IReadOnlyList<(uint Id, (int X, int Y) Position)> StaticStrikeTargets(Player player,
        (int X, int Y) from, int radius, int chainRadius, int count, int chains, double now) =>
        StaticStrikeTargets(player, from, radius, chainRadius, count, chains, now, sphere: null);

    static IReadOnlyList<(uint Id, (int X, int Y) Position)> StaticStrikeTargets(Player player,
        (int X, int Y) from, int radius, int chainRadius, int count, int chains, double now,
        (uint Id, (int X, int Y) Position)? sphere)
    {
        IEnumerable<(uint Id, (int X, int Y) Position)> Nearby((int X, int Y) at, double reach) =>
            player.Area.MonstersNear(at, reach)
                .Where(p => p.Value.Hostile && !p.Value.Dead && p.Value.Life > 0 && p.Value.OwnerId is null && MonsterFlight.IsMeleeReachable(p.Value))
                .Select(p => (p.Key, p.Value.Walk.Position(now)));
        var primary = Nearby(from, radius);
        if (sphere is { } ready && MeleeArcSight(player, from, ready.Position))
            primary = primary.Append(ready);
        return SelectStaticStrikeBeamTargets(from, radius, chainRadius, count, chains, primary, Nearby);
    }

    internal static IReadOnlyList<(uint Id, (int X, int Y) Position)> SelectStaticStrikeBeamTargets(
        (int X, int Y) from, double radius, double chainRadius, int count, int chains,
        IEnumerable<(uint Id, (int X, int Y) Position)> primary,
        Func<(int X, int Y), double, IEnumerable<(uint Id, (int X, int Y) Position)>> nearby)
    {
        var starts = primary.Where(p => Dist(from, p.Position) <= radius)
            .OrderBy(p => Dist(from, p.Position)).ThenBy(p => p.Id);
        var result = new List<(uint Id, (int X, int Y) Position)>();
        var used = new HashSet<uint>();
        foreach (var first in starts.Take(count))
        {
            var visited = used;
            if (!visited.Add(first.Id)) continue;
            result.Add(first);
            var origin = first.Position;
            for (int chain = 0; chain < chains; chain++)
            {
                var next = nearby(origin, chainRadius)
                    .Where(p => !visited.Contains(p.Id) && Dist(origin, p.Position) <= chainRadius)
                    .OrderBy(p => Dist(origin, p.Position)).ThenBy(p => p.Id)
                    .FirstOrDefault();
                if (next.Id == 0 || !visited.Add(next.Id)) break;
                result.Add(next);
                origin = next.Position;
            }
        }
        return result;
    }
}
