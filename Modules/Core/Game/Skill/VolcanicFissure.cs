using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static class VolcanicFissureSweep
{
    public static IReadOnlyList<(int X, int Y)> Path(AreaLayout layout, (int X, int Y) from,
        (int X, int Y) aim, int radius, bool bendLeft, Func<(int X, int Y), bool>? blocked = null)
    {
        var direction = GroundSlamWave.Direction(from, aim);
        double distance = Math.Min(Game.Dist(from, aim), GroundSlamWave.Length(radius));
        double bend = distance < 12 ? 0 : Math.Min(radius, distance / 5) * (bendLeft ? 1 : -1);
        List<(int X, int Y)> points = [from];
        var last = from;
        for (int segment = 1; segment <= 4; segment++)
        {
            double progress = segment / 4d;
            double along = distance * progress;
            double side = Math.Sin(progress * Math.Tau) * bend;
            var waypoint = (X: (int)Math.Round(from.X + direction.X * along - direction.Y * side),
                Y: (int)Math.Round(from.Y + direction.Y * along + direction.X * side));
            foreach (var next in ClientPathfinder.Line(last, waypoint).Skip(1))
            {
                if (!layout.WalkableFor(next.X, next.Y, 0) || blocked?.Invoke(next) == true)
                {
                    if (points[^1] != last) points.Add(last);
                    return points;
                }
                last = next;
            }
            if (points[^1] != last) points.Add(last);
        }
        return points;
    }

    public static double Length(IReadOnlyList<(int X, int Y)> points)
    {
        double length = 0;
        for (int i = 1; i < points.Count; i++) length += Game.Dist(points[i - 1], points[i]);
        return length;
    }

    public static double ContactDistance((int X, int Y) from, (int X, int Y) end, (int X, int Y) target, int radius)
    {
        var origin = new ProjectileVector(from.X, from.Y);
        var path = new ProjectileVector(end.X, end.Y) - origin;
        return ContactDistance(origin, path.Unit, 0, path.Length, target, radius);
    }

    internal static double ContactDistance(ProjectileVector origin, ProjectileVector direction, double start, double end,
        (int X, int Y) target, int radius)
    {
        var relative = new ProjectileVector(target.X, target.Y) - origin;
        double along = Math.Clamp(relative.Dot(direction), start, end);
        var offset = relative - direction * along;
        return offset.Dot(offset) <= (double)radius * radius ? along : double.PositiveInfinity;
    }
}

public static partial class Game
{
    static bool IsVolcanicFissure(int effect) => Skills.EffectId(effect) == "VolcanicFissure";

    static void ScheduleFissureEruption(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) end, double now, int epoch, SkillCriticalRoll roll,
        ushort sequence, int repeat, double more, bool cryExerted, bool seismicExerted, double radiusMore,
        int? rallyingDamage, ProjectileUse? prepared = null, uint? mirage = null, double? travelled = null)
    {
        var origin = ProjectileSession.Vector(end);
        var direction = (origin - ProjectileSession.Vector(from)).Unit;
        var aim = direction.Length > 0 ? origin + direction * 20 : origin + new ProjectileVector(20, 0);
        var target = ((int)Math.Round(aim.X), (int)Math.Round(aim.Y));
        var use = prepared ?? CaptureGemProjectile(player, session, skillId, gem, target, roll, weaponHand: null, sequence: sequence,
            cryExerted: cryExerted, repeat: repeat, otherWarcryExertions: seismicExerted ? 1 : 0, rallyingDamage: rallyingDamage,
            seismicExerted: seismicExerted);
        var shot = (ProjectileOffense)use.Payload!;
        var profile = use.Profile with
        {
            NativeVolley = new() { Angles = RandomVolleyAngles(sequence, use.Profile.Count, mirage ?? player.Id, aim - origin, (uint)repeat) },
            EndArea = use.Profile.EndArea is { } area ? area with { Radius = area.Radius * radiusMore } : null
        };
        session.Schedule(ProjectileRuntime.Time(now + GroundSlamWave.AdvanceSeconds(travelled ?? Dist(from, end))),
            () => player.ProjectileActive(epoch) && player.PlayerLife > 0,
            () => use with
            {
                Origin = origin, Aim = aim, Profile = profile,
                Payload = shot with
                {
                    Hit = shot.Hit.Scale(more), AreaHit = shot.AreaHit?.Scale(more)
                }
            },
            released: () =>
            {
                if (mirage is null && profile.EndArea is { Radius: > 0 } eruption)
                    TriggerEarthshatterSpikesLocked(player, end, eruption.Radius, ProjectileWorldTime(player));
            });
    }
}
