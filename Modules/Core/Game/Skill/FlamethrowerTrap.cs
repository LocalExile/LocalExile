using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int FlamethrowerBaseReach = 32;
    const double FlamethrowerInterval = .1;
    const double FlamethrowerHalfWidth = 5;

    sealed record FlamethrowerFlames(int Count, int Reach, double Seconds, bool Rotates,
        IReadOnlyDictionary<uint, int> AreaStats);

    static readonly RuleTable<PlacedSkills.Placed, FlamethrowerFlames> FlamethrowerTraps = new();

    static FlamethrowerFlames? CaptureFlamethrower(string? effect, Dictionary<uint, int> payload,
        Func<uint, int> get, IReadOnlyDictionary<uint, int> areaStats)
    {
        if (effect is not ("FlamethrowerTrap" or "FlamethrowerTrapAltX")) return null;
        bool rotates = effect == "FlamethrowerTrap";
        int count = Math.Max(0, ActorScale.Saturate((long)get(Stat.FlamethrowerTowerTrapNumberOfFlamethrowers)
            + get(Stat.FlamethrowerTowerTrapNumberOfAdditionalFlamethrowers)));
        payload[Stat.SkillBehaviourVariation] = rotates ? 0 : 1;
        payload[Stat.FlamethrowerTowerTrapNumberOfFlamethrowers] = count;
        // The native action scales 32 cells by the transmitted radius percentage.
        int reach = FlamethrowerReach(payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal]);
        return new(count, reach, payload.GetValueOrDefault(Stat.SkillEffectDuration) / 1000d, rotates, areaStats);
    }

    static int FlamethrowerReach(int radiusPercent) => (int)(FlamethrowerBaseReach * (100L + radiusPercent) / 100);

    static void StartFlamethrower(Player player, PlacedSkills.Placed placed, FlamethrowerFlames flames,
        bool currentSkill, bool spellDamage, double more)
    {
        if (flames.Seconds <= 0 || flames.Reach <= 0 || flames.Count <= 0) return;
        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        long end = start + ProjectileRuntime.Time(flames.Seconds);
        long interval = ProjectileRuntime.Time(FlamethrowerInterval);
        // FlamethrowerTrap seeds the angle from the trigger action before creating its detached child.
        // The normal variant turns a quarter revolution per second.
        var random = new AnimationVariantSelector.NativeRandom([ushort.MaxValue, 0, 0, placed.Id]);
        float initialAngle = random.Range(0, MathF.Tau);
        float angularStep = MathF.Tau / flames.Count;
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        var rays = new FlamethrowerRay[flames.Count];
        var targets = new List<KeyValuePair<uint, SpawnedMonster>>();
        double searchReach = flames.Reach + FlamethrowerHalfWidth + 1;
        runtime.Schedule(start, Pulse);

        void Pulse()
        {
            if (!session.Active || player.PlayerLife == 0
                || !GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source)) return;
            long at = runtime.Now;
            double now = at / (double)ProjectileRuntime.QuantaPerSecond;
            float elapsed = (float)((at - start) / (double)ProjectileRuntime.QuantaPerSecond);
            float angle = flames.Rotates ? initialAngle + elapsed * (MathF.PI / 2) : initialAngle;
            for (int i = 0; i < rays.Length; i++)
            {
                float direction = angle + i * angularStep;
                rays[i] = new((int)MathF.Floor(MathF.Sin(direction) * flames.Reach + .5f),
                    (int)MathF.Floor(-MathF.Cos(direction) * flames.Reach + .5f));
            }
            targets.Clear();
            foreach (var entry in player.Area.MonstersNear(placed.At, searchReach))
            {
                var monster = entry.Value;
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, WorldHidden: false })
                    continue;
                var position = monster.Walk.Position(now);
                int dx = position.X - placed.At.X, dy = position.Y - placed.At.Y;
                double body = Math.Max(0, LivingCollision.Size(monster));
                foreach (var ray in rays)
                {
                    if (!ray.Overlaps(dx, dy, body)) continue;
                    if (MeleeArcSight(player, placed.At, position)) targets.Add(entry);
                    break;
                }
            }
            if (targets.Count != 0)
            {
                using var stats = new PlayerStatScope(player, fresh: true);
                PlacedAreaDamageLocked(player, placed, placed.At, double.PositiveInfinity, now, more, currentSkill, spellDamage,
                    sharedCritical: critical, spatialSpell: true, selected: targets);
            }
            if (ServerTrace.Skills)
                Console.WriteLine($"[gateway] flamethrower trap 0x{placed.Id:x} pulse={elapsed:0.000} "
                    + $"rays={string.Join(";", rays.Select(ray => $"{ray.X},{ray.Y}"))} targets={targets.Count}");
            // The native update resolves a due pulse before checking expiration in the same frame.
            if (at + interval <= end) runtime.Schedule(at + interval, Pulse);
        }
    }

    // Each ray tests a 10-cell-wide rectangle with square ends. A target can be hit once across all rays in a pulse.
    readonly struct FlamethrowerRay(int dx, int dy)
    {
        readonly double length = Math.Sqrt((double)dx * dx + (double)dy * dy);
        public int X => dx;
        public int Y => dy;

        public bool Overlaps(int x, int y, double body)
        {
            double nx = dx / length, ny = dy / length;
            double px = x - dx * .5, py = y - dy * .5;
            double halfLength = length * .5, halfWidth = FlamethrowerHalfWidth;
            double bodyProjection = body * (Math.Abs(nx) + Math.Abs(ny));
            return Math.Abs(px) <= halfLength * Math.Abs(nx) + halfWidth * Math.Abs(ny) + body
                && Math.Abs(py) <= halfLength * Math.Abs(ny) + halfWidth * Math.Abs(nx) + body
                && Math.Abs(px * nx + py * ny) <= halfLength + bodyProjection
                && Math.Abs(py * nx - px * ny) <= halfWidth + bodyProjection;
        }
    }
}
