using GameServer.Core.Projectiles;

public static partial class Game
{
    const string VaalPowerSiphonEffect = "VaalPowerSiphon";

    static ProjectileUse? AimVaalPowerSiphon(Player player, ProjectileSession session, ProjectileUse use)
    {
        double now = ProjectileWorldTime(player);
        var centre = player.Walk.Position(now);
        double range = use.Profile.Range;
        var forward = use.Aim - use.Origin;
        double along = Math.Atan2(forward.Y, forward.X);
        var targets = player.Area.MonstersNear(centre, (int)Math.Ceiling(range))
            .Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false })
            .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
            .Where(e => Dist(e.At, centre) <= range)
            .OrderBy(e => e.Key)
            .Take(256).ToArray();
        if (targets.Length == 0) return null;
        var directions = targets.Select(e => ProjectileSession.Vector(e.At) - use.Origin)
            .Select(ray => Math.Atan2(ray.Y, ray.X) - along)
            .ToArray();
        return use with
        {
            Profile = use.Profile with
            {
                Count = directions.Length,
                NativeVolley = new()
                {
                    Angles = directions,
                    InitialContactTargets = targets.Select(e => session.ActorKey(e.Key, e.Value)).ToArray(),
                },
                ParallelOrigins = null,
                ReturnHitRule = new(ProjectileHitScope.InitialProjectile),
            },
        };
    }
}
