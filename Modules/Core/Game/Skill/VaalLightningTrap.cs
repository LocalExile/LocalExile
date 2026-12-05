using GameServer.Core.Projectiles;

public static partial class Game
{
    sealed record VaalLightningTrapGround(int Radius, double Duration, int Shock, IReadOnlyDictionary<uint, int> Caster);

    static ProjectileUse VaalLightningTrapTrail(ProjectileUse use, ProjectileOffense shot, IReadOnlyDictionary<uint, int> caster)
    {
        if (shot.SkillStats.GetValueOrDefault(Stat.LightningTrapProjectilesLeaveShockingGround) == 0
            || GroundKindOf("Lightning") is not { ArtCells: > 0 } kind)
            return use;

        int durationMs = shot.SkillStats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        double duration = SkillDurationModifiers.Seconds(durationMs, caster.GetValueOrDefault, shot.SkillStats.GetValueOrDefault);
        if (duration <= 0) return use;

        int radius = Math.Max(1, (int)Math.Round(kind.ArtCells));
        int shock = shot.SkillStats.GetValueOrDefault(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var magnitude
            ? magnitude : 15;
        var ground = new VaalLightningTrapGround(radius, duration, shock, caster);
        // The child marks a point along the real projectile path. It never produces an object or a hit.
        var marker = new ProjectileProfile(use.Profile.Id)
        {
            HideVisual = true,
            DirectDamage = false,
            Speed = 1,
            Range = .01,
        };
        return use with
        {
            Profile = use.Profile with
            {
                TravelEmission = new(marker, Interval: Math.Max(1, ProjectileRuntime.Time(radius / use.Profile.Speed)))
                    { ChildPayload = _ => ground },
            },
        };
    }
}
