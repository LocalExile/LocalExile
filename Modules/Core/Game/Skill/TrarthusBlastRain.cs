using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string TrarthusBlastRain = "BlastRainAltX";
    internal const int MercenaryTrarthusBlastRain = 5270;
    const ushort TrarthusBurnBuff = 2613;
    const double TrarthusWaveFirstQuery = .1;
    const double TrarthusWaveDuration = .25;
    static readonly double TrarthusWaveEdge = Math.Cos(100 * Math.PI / 180);
    static readonly RuleTable<GameArea, HashSet<uint>> TrarthusBurnTargets = new();
    static readonly RuleTable<SpawnedMonster, MonsterIgnites> TrarthusBurns = new();

    static readonly uint[] BowRainBurnMore =
    [
        Stat.SupportBurningDamagePlusPctFinal, Stat.SupportGemElementalDamagePlusPctFinal,
        Stat.SupportEfficacyDamageOverTimePlusPctFinal, Stat.SupportRapidDecayDamageOverTimePlusPctFinal,
        Stat.SupportReducedDurationDamagePlusPctFinal, Stat.CrueltyDamageOverTimePlusPctFinal,
        Stat.ActiveSkillDamagePlusPctFinal, Stat.ActiveSkillFireDamagePlusPctFinal,
        Stat.ActiveSkillElementalDamagePlusPctFinal, Stat.ActiveSkillProjectileDamagePlusPctFinal,
        Stat.SupportChanceToIgniteFireDamagePlusPctFinal,
        Stat.SupportAttackSkillsElementalDamagePlusPctFinal,
        Stat.SupportSlowerProjectilesDamagePlusPctFinal, Stat.SupportPierceProjectileDamagePlusPctFinal,
        Stat.SupportMultipleProjectileDamagePlusPctFinal, Stat.SupportLesserMultipleProjectileDamagePlusPctFinal,
        Stat.SupportSplitProjectileDamagePlusPctFinal, Stat.SupportForkProjectileDamagePlusPctFinal,
        Stat.SupportParallelProjectilesDamagePlusPctFinal, Stat.SupportGreaterVolleyProjectileDamagePlusPctFinal,
        Stat.SupportRainProjectileDamagePlusPctFinal,
    ];

    public static DamageOverTime BowRainBurnDamage(ProjectileOffense? shot, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> caster, double seconds, bool trap, bool mine, bool recentMine, double damageFactor)
    {
        var merged = MergeSkillStats(caster, own);
        int Get(uint key) => merged.GetValueOrDefault(key);
        // The debuff uses projectile damage modifiers. Its application area only determines which targets receive it.
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.FireDamagePlusPct) + Get(Stat.ElementalDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct)
            + Get(Stat.ProjectileDamagePlusPct) + (shot?.FromTotem == true ? Get(Stat.TotemDamagePlusPct) : 0)
            + (trap || mine ? (double)Get(mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct)
                + Get(Stat.TrapOrMineDamagePlusPct) + (recentMine ? Get(Stat.MineAreaDamagePlusPctIfDetonatedMineRecently) : 0) : 0);
        double more = DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal));
        foreach (uint stat in BowRainBurnMore) more *= Math.Max(0, 1 + Get(stat) / 100d);
        if (trap || mine)
        {
            more *= Math.Max(0, 1 + Get(Stat.SkitterbotsTrapMineDamagePlusPctFinal) / 100d);
            foreach (uint stat in PlacedChaosGroundMoreStats) more *= Math.Max(0, 1 + Get(stat) / 100d);
        }
        if (shot?.FromTotem == true)
            more *= DamageFactor(own.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal))
                * DamageFactor(own.GetValueOrDefault(Stat.SupportAdditionalTotemDamagePlusPctFinal));
        double dotMultiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)
            + Get(Stat.DotMultiplierPlusWithBowSkills)) / 100);
        double dps = own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100)
            * more * dotMultiplier * (shot?.Mirage == true ? MirageDamageFactor(own) : 1) * damageFactor
            * Game.SupportedDotMore(DamageType.Fire, Get);
        if (DamageStats.ProhibitedOverTime(DamageType.Fire, Get)) dps = 0;
        return new SkillDamageContext(SkillHitKind.Attack, caster).OverTime(new(DamageType.Fire, dps, seconds));
    }

    static void ReleaseMercenaryTrarthusBlastRain(Player player, uint id, SpawnedMonster monster,
        MonsterAttack attack, (int X, int Y) origin, (int X, int Y) centre, ushort sequence, double startedAt)
    {
        var session = ProjectilesFor(player);
        var own = GolemData.Skill(SkillsFor(player), MercenaryTrarthusBlastRain, monster.Level).Stats;
        int Get(uint key) => own.GetValueOrDefault(key);
        var effects = monster.Effects;
        double radius = attack.AreaRadius * effects.AreaScaleFactor;
        int waveRadius = (int)Math.Ceiling(SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius),
            Get, spell: false) * effects.AreaScaleFactor);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => effects[key], Get);
        int increased = Get(Stat.ProjectileDamagePlusPct) + effects[Stat.ProjectileDamagePlusPct];
        int perMinute = (int)Math.Clamp(effects.OverTime(Get(Stat.BaseFireDamageToDealPerMinute), DamageType.Fire, increased),
            0, int.MaxValue);
        var stats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = perMinute };
        var conversion = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire,
            Get(Stat.SkillPhysicalDamagePctToConvertToFire));
        var impact = attack with { Damage = attack.Damage.Convert(conversion) };
        var at = ProjectileSession.Vector(centre);
        var direction = (at - ProjectileSession.Vector(origin)).Unit;
        var area = player.Area;
        var seen = new HashSet<uint>();
        bool Current() => session.Active && ReferenceEquals(player.Area, area) && MonsterPresent(player, id, monster)
            && monster.Hostile;

        // Match the release and fall intervals of the player action.
        long fall = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(startedAt + .325));
        long land = fall + ProjectileRuntime.Time(.33);
        double landedAt = land / (double)ProjectileRuntime.QuantaPerSecond;
        System.Diagnostics.Debug.Assert(waveRadius >= radius);
        session.ScheduleContact(land, Current, () =>
        {
            bool burns = perMinute > 0 && seconds > 0 && !MonsterDamageSuppressed(monster, ProjectileWorldTime(player));
            var payload = burns ? impact with { Debuffs = [.. impact.Debuffs, new(TrarthusBurnBuff, stats, seconds)] } : impact;
            var peers = AreaPlayers(player).ToArray();
            session.Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, monster,
                payload, centre, radius, sequence, current: Current))));
            if (burns && waveRadius > 0)
                ScheduleTrarthusWave(session, land, waveRadius, reach => TouchWave(reach, peers));
        });

        void TouchWave(int reach, Player[] peers)
        {
            if (!Current()) return;
            double now = ProjectileWorldTime(player);
            foreach (var target in peers)
            {
                if (!ReferenceEquals(target.Area, area) || target.Closed || target.LeavingArea || target.Paused
                    || target.PlayerLife == 0 || InGracePeriod(target) || !monster.CanFight(target)) continue;
                var point = target.Walk.Position(now);
                var offset = ProjectileSession.Vector(point) - at;
                double distance = offset.Length;
                if (distance > reach || offset.Dot(direction) < distance * TrarthusWaveEdge
                    || !MeleeArcSight(target, centre, point) || target.PlayerUpdatesState is not PlayerUpdatesState updates
                    || !seen.Add(target.Id)) continue;
                session.Enqueue(() => AsPlayer(target, updates, async () =>
                {
                    if (!ReferenceEquals(target.Area, area) || !Current()) return;
                    if (ActivePlayerDebuffs(target, AreaTime(target)).Any(debuff => debuff.Row == TrarthusBurnBuff
                        && debuff.Caster == id && debuff.Until >= landedAt + seconds)) return;
                    await AddPlayerDebuff(target, TrarthusBurnBuff, id, stats, seconds, endsOnDeath: true);
                }));
            }
        }
    }

    static void ScheduleTrarthusWave(ProjectileSession session, long landAt, int waveRadius, Action<int> touch)
    {
        long waveTime = ProjectileRuntime.Time(TrarthusWaveDuration);
        long firstQuery = ProjectileRuntime.Time(TrarthusWaveFirstQuery);
        long tick = ProjectileRuntime.Time(TickSeconds);
        for (long elapsed = firstQuery; ; elapsed += tick)
        {
            long step = Math.Min(elapsed, waveTime);
            int reach = (int)(waveRadius * step / waveTime);
            session.Runtime.Schedule(landAt + step, () => touch(reach));
            if (step == waveTime) break;
        }
    }

    static bool HasTrarthusBurn(GameArea area) =>
        TrarthusBurnTargets.TryGetValue(area, out var targets) && targets.Count > 0;

    static bool TrarthusBurning(SpawnedMonster monster, double now) =>
        TrarthusBurns.TryGetValue(monster, out var burns) && burns.IgnitedAt(now);

    static Task TickTrarthusBurn(Player player) => TrarthusBurnTargets.TryGetValue(player.Area, out var targets)
        ? TickStrongestDots(player, targets, TrarthusBurns.GetOrCreateValue,
            (monster, now) => MonsterDotTaken(monster, DamageType.Fire, now), "burnt by Blast Rain of Trarthus", DamageType.Fire)
        : Task.CompletedTask;

    public static void ApplyTrarthusBurn(Player player, uint id, SpawnedMonster monster, DamageOverTime burn, double now)
    {
        var burns = TrarthusBurns.GetOrCreateValue(monster);
        burns.SetExpiryRate(now, monster.RecipientDebuffRate);
        if (!burns.Add(now, burn.DamagePerSecond, burn.RemainingSeconds)) return;
        TrarthusBurnTargets.GetOrCreateValue(player.Area).Add(id);
        ShowDotBuffLocked(player, id, burns, TrarthusBurnBuff, now);
        if (ServerTrace.Projectiles)
            Console.WriteLine($"[trarthus-blast] burn {id} t={now:F6} dps={burn.DamagePerSecond:F2} duration={burn.RemainingSeconds:F3}");
    }

    static void ReleaseTrarthusBlastRain(ProjectileSession session, ProjectileUse use,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> playerStats, ushort skill, int effect,
        double damageFactor, bool trap, bool mine, double? actionStart)
    {
        var player = session.Player;
        var shot = (ProjectileOffense)use.Payload!;
        var caster = shot.ActualCaster ?? playerStats;
        double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, own.GetValueOrDefault);
        var burn = BowRainBurnDamage(shot, own, caster, seconds, trap, mine,
            mine && player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(player)), damageFactor);
        int radius = SkillRadius(player, own, spell: false, effect);
        int waveRadius = SkillSecondaryRadius(player, own, spell: false, effect);
        int speed = RainOfArrowsFallSpeed(player, skill, playerStats, own, shot.FromTotem,
            selfUsed: !shot.Mirage && !shot.FromTotem && !shot.FromTrapOrMine);
        if (burn.DamagePerSecond > 0 && burn.RemainingSeconds > 0)
            use = use with { Payload = shot with { TrarthusBurn = burn } };
        ScheduleTrarthusBlastRain(session, use, radius, waveRadius, speed, burn, actionStart,
            () => session.Active && player.PlayerLife != 0);
    }

    public static void ScheduleTrarthusBlastRain(ProjectileSession session, ProjectileUse use, int radius, int waveRadius,
        int speed, DamageOverTime burn, double? actionStart, Func<bool> current)
    {
        var player = session.Player;
        var at = use.Aim;
        var direction = (at - use.Origin).Unit;
        float facing = (float)Math.Atan2(direction.X, -direction.Y);
        // Native 3.29.3c chooses a single aimed impact with a .33 s fall animation after the release delay.
        double preFall = .325 * Math.Min(2.4, 100d / (100 + speed));
        long now = session.Runtime.Now;
        long fallAt = Math.Max(now, ProjectileRuntime.Time(actionStart ?? now / (double)ProjectileRuntime.QuantaPerSecond)
            + ProjectileRuntime.Time(preFall));
        long landAt = fallAt + ProjectileRuntime.Time(.33);
        bool burning = burn.DamagePerSecond > 0 && burn.RemainingSeconds > 0;
        session.Runtime.Schedule(fallAt, () =>
        {
            if (current())
                session.RainArt(at, "Metadata/Effects/Spells/blast_rain/arrow_drop.ao", 1, rotation: facing, clip: 0);
        });
        session.Runtime.Schedule(landAt, () =>
        {
            if (!current()) return;
            session.RainImpact(use, at, new(TrarthusBlastRain, radius));
            session.RainArt(at, "Metadata/Effects/Spells/blast_rain/blastrainexplosion_aoe.ao", 1, radius);
            if (waveRadius <= 0) return;
            session.RainArt(at, "Metadata/Effects/Spells/blast_rain/wave_effect_new.ao", 1, waveRadius, facing);
            if (burning) ScheduleWave();
        });

        void ScheduleWave()
        {
            var seen = new HashSet<uint>();
            var centre = ((int)at.X, (int)at.Y);
            ScheduleTrarthusWave(session, landAt, waveRadius, TouchWave);

            void TouchWave(int reach)
            {
                if (!current()) return;
                double time = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                foreach (var (id, monster) in player.Area.MonstersNear((at.X, at.Y), reach))
                {
                    if (seen.Contains(id) || !monster.Hostile || monster.Dead || monster.Life == 0
                        || monster.Invulnerable || monster.WorldHidden || monster.Effects[Stat.BaseCannotBeDamaged] != 0) continue;
                    var point = monster.Walk.Position(time);
                    var offset = ProjectileSession.Vector(point) - at;
                    double distance = offset.Length;
                    if (distance > reach || offset.Dot(direction) < distance * TrarthusWaveEdge
                        || (player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(centre, point, sight, 1))
                        || (player.SightBarrier.Count > 0 && ClientPathfinder.Line(centre, point).Any(player.SightBarrier.Contains)))
                        continue;
                    seen.Add(id);
                    ApplyTrarthusBurn(player, id, monster, burn, time);
                }
            }
        }
    }
}
