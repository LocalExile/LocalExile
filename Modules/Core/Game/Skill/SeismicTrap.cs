using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const ushort SeismicSequence = ushort.MaxValue;
    const double SeismicFirstWaveSeconds = .5;
    const double SeismicFissureSeconds = .15;
    const int SeismicMinimumDistance = 18;

    sealed record SeismicTrapPattern(int Count, int IntervalMs, double Seconds, int RadiusPercent,
        int SmallRadius, int LargeRadius, int Range);
    static readonly RuleTable<PlacedSkills.Placed, SeismicTrapPattern> SeismicTraps = new();

    static bool IsSeismicTrap(string? effect) => effect is "SeismicTrap" or "SeismicTrapAltX" or "SeismicTrapAltY";

    static int SeismicTrapInterval(Player player, Func<uint, int> get)
    {
        int interval = get(Stat.PhysCascadeTrapBaseIntervalDurationMs);
        if (interval <= 0) return 0;
        long frequency = get(Stat.SeismicTrapFrequencyPlusPct);
        if (get(Stat.ModifiersToTrapThrowSpeedApplyToSeismicTrapFrequency) != 0)
            frequency += PlacedThrowIncrease(get, false, EffectiveChargeCount(player, ChargeType.Frenzy),
                PlacedWeaponThrowSpeed(player, get, false));
        return (int)Math.Clamp(interval / Math.Max(.01, 1 + frequency / 100d), 1, int.MaxValue);
    }

    static SeismicTrapPattern? CaptureSeismicTrap(Player player, uint gem, string? id,
        Dictionary<uint, int> payload, Func<uint, int> get)
    {
        if (!IsSeismicTrap(id)) return null;
        int count = Math.Clamp(ActorScale.Saturate((long)get(Stat.PhysCascadeTrapNumberOfCascades)
            + get(Stat.PhysCascadeTrapNumberOfAdditionalCascades)), 0, byte.MaxValue);
        int interval = SeismicTrapInterval(player, get);
        int art = gem == 0 ? 0 : SkillArtVariation(player, gem);
        int scale = Math.Max(0, 100 + payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal]);
        int range = (int)((1 + get(Stat.PhysCascadeTrapRangePlusPct) / 100f) * 40 - SeismicMinimumDistance);
        payload[Stat.PhysCascadeTrapNumberOfCascades] = count;
        payload[Stat.PhysCascadeTrapIntervalDurationMs] = interval;
        payload[Stat.PhysCascadeTrapRangePlusPct] = get(Stat.PhysCascadeTrapRangePlusPct);
        payload[Stat.SkillArtVariation] = art;
        return new(count, interval, payload.GetValueOrDefault(Stat.SkillEffectDuration) / 1000d, scale,
            (int)((art == 1 ? 7L : 9L) * scale / 100), (int)((art == 1 ? 12L : 18L) * scale / 100), range);
    }

    static void StartSeismicTrap(Player player, PlacedSkills.Placed placed, SeismicTrapPattern pattern,
        bool currentSkill, bool spellDamage, double more)
    {
        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        var terrain = player.Layout;
        var origin = placed.At;
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        long start = runtime.Now;
        long end = start + ProjectileRuntime.Time(pattern.Seconds);
        long interval = ProjectileRuntime.Time(Math.Max(TickSeconds, pattern.IntervalMs / 1000d));
        long propagation = ProjectileRuntime.Time(SeismicFissureSeconds);
        byte frame = 0;
        var contacts = new List<KeyValuePair<uint, SpawnedMonster>>();

        bool Current() => session.Active && player.PlayerLife > 0
            && GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source);

        void Impact((int X, int Y) point, int radius, double now, HashSet<uint>? struck = null)
        {
            if (radius <= 0) return;
            contacts.Clear();
            foreach (var entry in player.Area.MonstersNear(point, radius))
            {
                var monster = entry.Value;
                if (monster is not { Hostile: true, Dead: false, WorldHidden: false, Life: > 0 }
                    || struck?.Contains(entry.Key) == true) continue;
                var at = monster.Walk.Position(now);
                if (Dist(point, at) > radius + LivingCollision.Size(monster)
                    || !MeleeArcSight(player, point, at)) continue;
                struck?.Add(entry.Key);
                contacts.Add(entry);
            }
            if (contacts.Count == 0) return;
            using var stats = new PlayerStatScope(player, fresh: true);
            PlacedAreaDamageLocked(player, placed, point, radius, now, more, currentSkill, spellDamage,
                spatialSpell: true, sharedCritical: critical, selected: contacts, includeTargetSize: true);
        }

        void Propagate((int X, int Y) tip, long at)
        {
            int dx = tip.X - origin.X, dy = tip.Y - origin.Y;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (pattern.SmallRadius > 0 && length > 0)
            {
                // Each branch gives its first small burst a visual only and hits each target once with the rest.
                float diameter = 2f * pattern.SmallRadius;
                float ratio = length / diameter;
                int steps = (int)MathF.Ceiling(ratio);
                float spacing = (steps - ratio) * diameter / steps;
                var struck = new HashSet<uint>();
                for (int i = 1; i <= steps; i++)
                {
                    float along = i / (float)steps;
                    float back = (i + 1) * spacing / length;
                    var point = (origin.X + SeismicRound(dx * along) - SeismicRound(dx * back),
                        origin.Y + SeismicRound(dy * along) - SeismicRound(dy * back));
                    ScheduleImpact(at + propagation * i / steps, point, pattern.SmallRadius, struck);
                }
            }
            // The endpoint is a separate hit even if the same target was already touched along this branch.
            ScheduleImpact(at + propagation, tip, pattern.LargeRadius, null);
        }

        void ScheduleImpact(long at, (int X, int Y) point, int radius, HashSet<uint>? struck)
        {
            runtime.Schedule(at, () =>
            {
                if (!Current()) return;
                Impact(point, radius, runtime.Now / (double)ProjectileRuntime.QuantaPerSecond, struck);
                if (ServerTrace.Skills)
                    Console.WriteLine($"[gateway] seismic trap 0x{placed.Id:x} {(struck is null ? "large" : "small")} "
                        + $"centre={point.X},{point.Y} radius={radius}");
            });
        }

        if (pattern.IntervalMs == 0 || pattern.Seconds >= SeismicFirstWaveSeconds)
            runtime.Schedule(start + ProjectileRuntime.Time(SeismicFirstWaveSeconds), Wave);

        void Wave()
        {
            if (!Current()) return;
            long at = runtime.Now;
            double now = at / (double)ProjectileRuntime.QuantaPerSecond;
            Impact(origin, pattern.SmallRadius, now);
            frame++;
            if (ServerTrace.Skills)
                Console.WriteLine($"[gateway] seismic trap 0x{placed.Id:x} wave frame={frame - 1} paths={pattern.Count} "
                    + $"interval-ms={pattern.IntervalMs} offset-ms={(at - start) * 1000d / ProjectileRuntime.QuantaPerSecond:0.###}");

            // The client samples one direction inside each sector and stops it on the projectile grid.
            var random = new AnimationVariantSelector.NativeRandom([SeismicSequence, 2, 0, placed.Id, frame]);
            for (int i = 0; i < pattern.Count; i++, frame++)
            {
                float angle = i * MathF.Tau / pattern.Count + random.Range(0, 1) * MathF.Tau / pattern.Count;
                float distance = pattern.RadiusPercent
                    * (MathF.Sqrt(random.Range(0, (float)pattern.Range * pattern.Range)) + SeismicMinimumDistance) / 100f;
                var aim = (origin.X + (int)(MathF.Sin(angle) * distance),
                    origin.Y - (int)(MathF.Cos(angle) * distance));
                var tip = origin;
                foreach (var cell in ClientPathfinder.Line(origin, aim))
                {
                    bool open = terrain.Sight is { } sight ? sight(cell.X, cell.Y) > 0
                        : terrain.WalkableFor(cell.X, cell.Y, 1);
                    if (!open) break;
                    tip = cell;
                }
                if (Dist(origin, tip) < SeismicMinimumDistance) continue;
                if (ServerTrace.Skills)
                    Console.WriteLine($"[gateway] seismic trap 0x{placed.Id:x} plan frame={frame} tip={tip.X},{tip.Y}");
                Propagate(tip, at);
            }
            if (pattern.IntervalMs > 0 && at + interval <= end) runtime.Schedule(at + interval, Wave);
        }
    }

    static int SeismicRound(float value) => (int)MathF.Floor(value + .5f);
}
