using GameServer.Core.Projectiles;

public static partial class Game
{
    const string VaalPowerSiphonEffect = "VaalPowerSiphon";

    // The Vaal skills whose device volley is shaped below. A totem releases only theirs once: another Vaal projectile
    // skill would be left with a single plain volley, so it keeps repeating it.
    static bool ShapesVaalProxyVolley(string? effect) => effect is VaalPowerSiphonEffect or VaalLightningArrowEffect;

    // A trap, mine or ballista totem releases a Vaal volley in the same shape as the player's own use. Power Siphon
    // looks for its targets around the device; null is a volley with no target (a trap or mine then keeps
    // its unshaped one, a totem casts again). Delayed arrows ask current.
    static ProjectileUse? ShapeVaalProxyVolley(Player player, string? effect, ProjectileUse use,
        (int X, int Y) device, Func<double> attackSeconds, Func<bool> current) => effect switch
        {
            VaalPowerSiphonEffect => AimVaalPowerSiphon(player, use, device),
            VaalLightningArrowEffect => PrepareVaalLightningArrow(use, attackSeconds(),
                // The stats this volley was captured with (a mined trap keeps those of its placement).
                ((ProjectileOffense)use.Payload!).SkillStats.GetValueOrDefault(Stat.ProjectileRandomAngleBasedOnDistanceToTargetLocationPct))
                with { CanEmit = current },
            _ => use,
        };

    static ProjectileUse? AimVaalPowerSiphon(Player player, ProjectileUse use, (int X, int Y)? device = null)
    {
        double now = ProjectileWorldTime(player);
        var centre = device ?? player.Walk.Position(now);
        double range = use.Profile.Range;
        var forward = use.Aim - use.Origin;
        double along = Math.Atan2(forward.Y, forward.X);
        var directions = player.Area.MonstersNear(centre, (int)Math.Ceiling(range))
            .Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false })
            .Select(e => (e.Key, At: e.Value.Walk.Position(now)))
            .Where(e => Dist(e.At, centre) <= range)
            .OrderBy(e => e.Key)
            .Take(256)
            .Select(e => ProjectileSession.Vector(e.At) - use.Origin)
            .Select(ray => Math.Atan2(ray.Y, ray.X) - along)
            .ToArray();
        if (directions.Length == 0) return null;
        return use with
        {
            Profile = use.Profile with
            {
                Count = directions.Length,
                NativeVolley = new() { Angles = directions },
                ParallelOrigins = null,
                // A ballista totem's volley already rolled its returns one per projectile of the gem's own count.
                ReturnRolls = use.Profile.ReturnRolls is null ? null : ReturnRolls(use.Sequence, directions.Length, player.Id),
            },
        };
    }
}
