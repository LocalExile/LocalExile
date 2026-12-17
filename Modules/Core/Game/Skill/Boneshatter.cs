using GameServer.Core.Projectiles;
using GameServer.Core.World;

static partial class Game
{
    public const ushort TraumaBuffRow = 1873;
    static readonly RuleTable<Player, TraumaState> TraumaStates = new();
    internal const int MercenaryBoneshatter = 12035;
    static readonly RuleTable<SpawnedMonster, EnemyTrauma> EnemyTraumas = new();

    sealed class EnemyTrauma
    {
        public readonly PriorityQueue<double, double> Expiries = new();
        public int LastSwing = -1;
        public int BeforeSwing;
    }

    static void ReleaseMercenaryBoneshatterPulse(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        double stunSeconds, (int X, int Y) at, uint excludeTarget)
    {
        var area = player.Area;
        var instance = player.Instance;
        var stats = NativeMonsterSkillStats(SkillsFor(player), MercenaryBoneshatter, source.Level);
        int perStep = NativeMonsterStat(stats, Stat.TraumaStrikeShockwaveAreaOfEffectPlusPctPer100msStunDurationUpTo400Pct);
        if (perStep <= 0) return;
        int increased = Math.Min(400, (int)Math.Floor(10 * stunSeconds) * perStep);
        int Radius(uint key) => ActorScale.Saturate((long)NativeMonsterStat(stats, key) + source.Effects[key]
            + (key == SkillArea.BaseIncreased ? increased : 0));
        double radius = SkillArea.Radius(14, Radius, spell: false);
        if (radius <= 0) return;
        MonsterAreaAfter(player, area, 0, async () =>
        {
            if (instance is null || AreaViewer(player, instance, area) is not { } view) return;
            bool Current(Player peer) => MonsterAreaAlive(area, id, source)
                && !MonsterDamageSuppressed(source, AreaTime(peer));
            if (!Current(view)) return;
            _ = SpawnMonsterEffectObject(view, instance, area, at,
                "Metadata/Effects/Spells/trauma_strike/shockwave.ao", .6, (float)Math.Max(.1, radius / 14f));
            var pulse = attack with { AreaRadius = radius, Projectile = null, AreaAtSelf = true, AreaHitsAllPlayers = true };
            foreach (var peer in AreaPlayersIn(instance, area))
                await MonsterPeerAreaHit(peer, area, id, source, pulse, at, radius, MonsterActionSequence,
                    admitContact: entity => entity != excludeTarget, current: () => Current(peer));
        });
    }

    static DamagePacket ApplyEnemyTraumaDamage(DamagePacket hit, SpawnedMonster monster, MonsterAttack attack, double now)
    {
        if (attack.TraumaDamagePerStackPct == 0 || !EnemyTraumas.TryGetValue(monster, out var trauma)) return hit;
        ExpireTrauma(trauma.Expiries, now);
        int count = trauma.LastSwing == monster.ActionGeneration ? trauma.BeforeSwing : trauma.Expiries.Count;
        return count > 0 ? hit.Scale(Math.Max(0, 1 + attack.TraumaDamagePerStackPct * (double)count / 100)) : hit;
    }

    static void GainEnemyTraumaLocked(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, double now)
    {
        if (attack.TraumaDurationMs <= 0 || attack.TraumaSelfDamagePerStack <= 0 || monster.Dead || monster.Life == 0) return;
        var trauma = EnemyTraumas.GetOrCreateValue(monster);
        if (trauma.LastSwing == monster.ActionGeneration) return;
        ExpireTrauma(trauma.Expiries, now);
        trauma.LastSwing = monster.ActionGeneration;
        trauma.BeforeSwing = trauma.Expiries.Count;
        double duration = SkillDurationModifiers.Seconds(attack.TraumaDurationMs,
            key => monster.Effects[key], key => attack.Ailments.SourceStats?.Invoke(key) ?? 0);
        if (duration <= 0) return;
        double expires = now + duration;
        trauma.Expiries.Enqueue(expires, expires);

        var area = player.Area;
        int selfDamage = ActorScale.Saturate((long)attack.TraumaSelfDamagePerStack * trauma.Expiries.Count);
        if (monster.Invulnerable || monster.Effects[Stat.BaseCannotBeDamaged] > 0) return;
        var raw = DamagePacket.Of(DamageType.Physical, selfDamage, selfDamage);
        int damage = ResolveMonsterHit(monster, raw, critical: false, attack: false, now, default, spell: false).Damage;
        damage = AbsorbMonsterAegisLocked(area, monster, damage, 0, 0, null, DamageType.Physical, now);
        int chaos = 0;
        damage = AbsorbMonsterWardLocked(area, monster, damage, ref chaos, now);
        int lifeDamage = AbsorbMonsterEnergyShieldLocked(area, monster, damage, 0, now);
        if (lifeDamage <= 0) return;
        uint before = monster.Life;
        var (life, stageStarts) = TakeAreaDamageLocked(area, monster, lifeDamage, now);
        monster.Life = life;
        if (life == 0)
        {
            monster.Aggro = false;
            monster.Dead = true;
            CleanupDeadMonsterLocked(area, id, monster);
        }
        CommitAcceptedHitLocked(player, id, monster, new(life, stageStarts), (int)(before - life), now,
            "Boneshatter Trauma", playerKill: false, stun: new(0));
        if (stageStarts) CommitBossStage(player, id, monster, now);
    }

    sealed class TraumaState(GameArea area, int epoch)
    {
        public readonly GameArea Area = area;
        public readonly int Epoch = epoch;
        public readonly PriorityQueue<double, double> Expiries = new();
    }

    internal sealed class TraumaUse
    {
        public bool Gained;
    }

    sealed class BoneshatterContact(double more, bool pulse = false)
    {
        public double More { get; } = more;
        public bool Pulse { get; } = pulse;
        public readonly HashSet<uint> DirectHits = [];
        public readonly List<((int X, int Y) At, double Seconds)> Stuns = [];
    }

    static bool IsBoneshatter(int effect) => Skills.EffectId(effect) is "Boneshatter" or "BoneshatterAltX" or "BoneshatterAltY";

    static int TraumaBaseDurationMs(IReadOnlyDictionary<uint, int> own) =>
        own.GetValueOrDefault(Stat.BoneshatterTraumaBaseDurationMs) is > 0 and var boneshatter
            ? boneshatter
            : own.GetValueOrDefault(Stat.SupportTraumaBaseDurationMs);

    static bool SkillGrantsTrauma(IReadOnlyDictionary<uint, int> own) =>
        own.GetValueOrDefault(Stat.TraumaStrikeSelfDamagePerTrauma) > 0 && TraumaBaseDurationMs(own) > 0;

    static TraumaUse? TraumaUseFor(Player player, SupportedGem source)
    {
        if (!SkillGrantsTrauma(source.Stats)) return null;
        ProjectilesFor(player).Advance();
        return new TraumaUse();
    }

    static int CurrentTraumaCount(Player player, double now) => CurrentTrauma(player, now)?.Expiries.Count ?? 0;

    internal static double? TraumaNextExpiryAt(Player player, double now)
    {
        if (!TraumaStates.TryGetValue(player, out var state) || !ReferenceEquals(state.Area, player.Area)
            || state.Epoch != player.IncomingHitEpoch) return null;
        ExpireTrauma(player, state, now);
        return state.Expiries.TryPeek(out _, out double expires) && expires > now ? expires : null;
    }

    static void AddTraumaStats(Player player, Dictionary<uint, int> stats)
    {
        if (!TraumaStates.TryGetValue(player, out _)) return;
        int count = CurrentTraumaCount(player, ProjectileWorldTime(player));
        if (count > 0) stats[Stat.CurrentTrauma] = count;
    }

    static void ClearTrauma(Player player)
    {
        if (!TraumaStates.TryGetValue(player, out var state)) return;
        TraumaStates.Remove(player);
        state.Expiries.Clear();
        SkillDynamic.MarkChanged(player, SkillDynamicKey.TraumaStacks);
        state.Area.Buffs.Clear(player.Id, TraumaBuffRow, player.Id);
        if (!PublishByFrame(player, PlayerStatChange.Sources)) PresentStats(player);
    }

    static bool TryGainTraumaLocked(Player player, ProjectileSession? scheduledSession, SupportedGem source,
        TraumaUse? use, double now, string label = "Trauma")
    {
        if (use is not { Gained: false } || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        int Own(uint key) => source.Stats.GetValueOrDefault(key);
        int damagePerStack = Own(Stat.TraumaStrikeSelfDamagePerTrauma);
        int duration = TraumaBaseDurationMs(source.Stats);
        if (damagePerStack <= 0 || duration <= 0) return false;
        var stats = CharacterPlayerStats(player);
        int Get(uint key) => ActorScale.Add(key, stats.GetValueOrDefault(key), Own(key));
        double secondsPerStack = SkillDurationModifiers.Seconds(duration, stats.GetValueOrDefault, Own, DurationKinds(player, source.Effect))
            / RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
        if (secondsPerStack <= 0) return false;
        use.Gained = true;
        int gained = IsBoneshatter(source.Effect)
            && RandomRolls.Chance(Get(Stat.BoneshatterChanceToGainPlus1Trauma), 100, AreaRng(player)) ? 2 : 1;
        var trauma = CurrentTrauma(player, now) ?? new(player.Area, player.IncomingHitEpoch);
        TraumaStates.AddOrUpdate(player, trauma);
        double expiry = now + secondsPerStack;
        for (int i = 0; i < gained; i++) trauma.Expiries.Enqueue(expiry, expiry);
        int count = trauma.Expiries.Count;
        if (Own(Stat.LoseAllTraumaAtXTrauma) is int resetAt and > 0 && count >= resetAt)
            trauma.Expiries.Clear();
        SkillDynamic.MarkChanged(player, SkillDynamicKey.TraumaStacks);
        ShowTrauma(player, trauma, now);
        var session = scheduledSession ?? ProjectilesFor(player);
        session.Runtime.Schedule(ProjectileRuntime.Time(expiry), () =>
        {
            if (session.Active && player.IncomingHitEpoch == trauma.Epoch
                && TraumaStates.TryGetValue(player, out var current) && ReferenceEquals(current, trauma))
            {
                ExpireTrauma(player, trauma, expiry);
                ShowTrauma(player, trauma, expiry);
            }
        });
        if (!RandomRolls.Chance(Get(Stat.IgnoreSelfDamageFromTraumaChancePct), 100, AreaRng(player)))
        {
            int selfDamage = ActorScale.Saturate((long)damagePerStack * count);
            var raw = DamagePacket.Of(DamageType.Physical, selfDamage, selfDamage);
            ApplySelfHitLocked(player, raw, now);
            if (player.PlayerLife == 0)
            {
                trauma.Expiries.Clear();
                ShowTrauma(player, trauma, now);
                int deathEpoch = player.IncomingHitEpoch;
                session.Enqueue(() => PlayerDiedAtEpoch(player, $"death from {label}", deathEpoch));
            }
            else
            {
                player.Frames.Area?.Life.Changed(player);
                if (player.Frames.Area is null) session.World(player.Id, PlayerLifeUpdate(player), $"life after {label}");
                ReleaseDamageTakenTriggers(player, session);
            }
        }
        return true;
    }

    static Task ScheduleBoneshatter(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, int recoveryGeneration,
        CooldownUseTicket? ticket, SkillCriticalRoll criticalRoll, ushort sequence, double? swingAt, bool cryExerted, int ancestralTargets, int? rallyingDamage,
        TraumaUse? traumaUse = null)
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
        RuthlessUse ruthless = CaptureRuthlessUse(player, skillId, source.Stats.GetValueOrDefault);
        traumaUse ??= SkillGrantsTrauma(source.Stats) ? new TraumaUse() : null;
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            int index = repeat;
            double start = acceptedAt + repeat * duration;
            bool Valid() => session.Active && player.ActionInterruptionGeneration == recoveryGeneration
                && (ticket?.Current(player) ?? PlayerStateAllowsAction(player))
                && (index == 0 || player.ActionCount == action)
                && SameTriggerSource(source, SupportedSkill(player, skillId))
                && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null;
            ScheduleMeleeRepeatTarget(session, repeatTargets, index, start, Valid);
            session.Runtime.Schedule(ProjectileRuntime.Time(start + contact), () =>
            {
                if (!Valid()) return;
                var hit = index > 0 && repeatTargets is not null
                    ? repeatTargets.Select(index, ProjectileWorldTime(player)) : new(targetId, aim);
                ReleaseBoneshatter(player, session, skillId, gem, from, hit.At, hit.Target,
                    criticalRoll, sequence, index, cryExerted, ruthless, traumaUse, ancestralTargets, rallyingDamage);
            });
        }
        return Task.CompletedTask;
    }

    static bool ReleaseBoneshatter(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, SkillCriticalRoll criticalRoll, ushort sequence,
        int repeat, bool cryExerted, RuthlessUse ruthless, TraumaUse? traumaUse, int ancestralTargets, int? rallyingDamage,
        RetainedAreaAttack? mirage = null)
    {
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        var source = mirage?.Gem ?? SupportedSkill(player, skillId);
        int Own(uint key) => source.Stats.GetValueOrDefault(key);
        int stacks = mirage is null ? CurrentTraumaCount(player, now) : 0;
        long increase = (long)stacks * Own(Stat.TraumaStrikeDamagePlusPctFinalPerTrauma)
            + Math.Min(200, (long)stacks * Own(Stat.TraumaStrikeDamagePlusPctFinalPerTraumaCapped));
        double more = Math.Max(0, 1 + increase / 100d);
        double repeatMore = mirage is null ? MeleeRepeatDamageMore(player, skillId, repeat) : 1;
        var strike = new BoneshatterContact(more);
        var weapon = mirage?.Weapon ?? WeaponFor(player);
        int extraReach = MeleeSkillReach(player, weapon, gem.Effect, source.Stats) - weapon.Range;
        uint primary = LightningStrikeTarget(player, from, aim, targetId, now, extraReach);
        var centre = player.Area.Monsters.TryGetValue(primary, out var target) ? target.Walk.Position(now) : aim;
        var main = AreaSkillHitForUse(ruthless, player, skillId, gem, from, centre, immediate: true, sequence: sequence,
            damageMore: repeatMore, criticalRoll: criticalRoll, targetId: primary, repeat: repeat,
            scheduledSession: session, cryExerted: cryExerted, targetFilter: (id, _) => id == primary, boneshatter: strike,
            ancestralTargets: ancestralTargets, rallyingDamage: rallyingDamage, retainedAttack: mirage);
        if (!main.IsCompleted) throw new InvalidOperationException("Scheduled Boneshatter contact must not yield.");
        main.GetAwaiter().GetResult();

        if (strike.Stuns.Count > 0)
        {
            var pulse = new BoneshatterContact(more, pulse: true);
            var area = SkillAreaStats(player, source.Stats, gem.Effect);
            int areaPerStep = Own(Stat.TraumaStrikeShockwaveAreaOfEffectPlusPctPer100msStunDurationUpTo400Pct);
            var alreadyHit = strike.DirectHits;
            foreach (var (at, seconds) in strike.Stuns)
            {
                int increased = Math.Min(400, (int)Math.Floor(10 * seconds) * areaPerStep);
                int radius = SkillArea.Radius(14, key => area.GetValueOrDefault(key)
                    + (key == SkillArea.BaseIncreased ? increased : 0), spell: false);
                if (radius <= 0) continue;
                session.BoneshatterPulse(at, radius, SkillArtVariation(player, gem.Gem));
                var splash = AreaSkillHitForUse(ruthless, player, skillId, gem, at, at, immediate: true, sequence: sequence,
                    damageMore: repeatMore, criticalRoll: criticalRoll, repeat: repeat, radiusOverride: radius, once: alreadyHit,
                    scheduledSession: session, cryExerted: cryExerted, boneshatter: pulse, ancestralTargets: ancestralTargets,
                    rallyingDamage: rallyingDamage, retainedAttack: mirage);
                if (!splash.IsCompleted) throw new InvalidOperationException("Scheduled Boneshatter pulse must not yield.");
                splash.GetAwaiter().GetResult();
            }
        }

        if (mirage is not null || strike.DirectHits.Count == 0) return false;
        string label = Own(Stat.BoneshatterTraumaBaseDurationMs) > 0 ? "Boneshatter Trauma" : "Trauma";
        return TryGainTraumaLocked(player, session, source, traumaUse, now, label);
    }

    static TraumaState? CurrentTrauma(Player player, double now)
    {
        if (!TraumaStates.TryGetValue(player, out var state) || !ReferenceEquals(state.Area, player.Area)
            || state.Epoch != player.IncomingHitEpoch) return null;
        ExpireTrauma(player, state, now);
        return state;
    }

    static void ExpireTrauma(Player player, TraumaState state, double now)
    {
        int before = state.Expiries.Count;
        ExpireTrauma(state.Expiries, now);
        if (state.Expiries.Count != before) SkillDynamic.MarkChanged(player, SkillDynamicKey.TraumaStacks);
    }

    static void ExpireTrauma(PriorityQueue<double, double> expiries, double now)
    {
        while (expiries.TryPeek(out _, out double expires) && expires <= now)
            _ = expiries.Dequeue();
    }

    static void ShowTrauma(Player player, TraumaState state, double now)
    {
        if (state.Expiries.TryPeek(out _, out double expires))
            state.Area.Buffs.Set(player.Id, new(TraumaBuffRow, player.Id, U68: Buff.Seconds(expires - now),
                Stacks: (ushort)Math.Min(ushort.MaxValue, state.Expiries.Count)));
        else
            state.Area.Buffs.Clear(player.Id, TraumaBuffRow, player.Id);
        if (!PublishByFrame(player, PlayerStatChange.Sources)) PresentStats(player);
    }

    public sealed partial class ProjectileSession
    {
        public void BoneshatterPulse((int X, int Y) at, int radius, int variation)
        {
            const string art = "Metadata/Effects/Spells/trauma_strike/shockwave.ao";
            Effect(at.X, at.Y, Art.AnimatedInPlaceOf(art, variation), ProjectileRuntime.Time(.6), radius);
        }
    }
}
