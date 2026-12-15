using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const string VaalSpectralThrowEffect = "VaalSpectralThrow";

    static void ReleaseVaalSpectralThrow(ProjectileSession session, ProjectileUse use, IReadOnlyDictionary<uint, int> own,
        Func<bool> current)
    {
        int Own(uint stat) => own.GetValueOrDefault(stat);
        int basis = Own(Stat.BaseNumberOfProjectilesInSpiralNova);
        int milliseconds = Own(Stat.ProjectileSpiralNovaTimeMs);
        if (basis < 2 || milliseconds <= 0) return;

        int extras = Math.Max(0, use.Profile.Count - Math.Max(1, Own(Stat.BaseNumberOfProjectiles)));
        int count = Math.Clamp(basis + extras, 1, 256);
        double span = milliseconds / 1000d * count / basis;
        double angle = Own(Stat.ProjectileSpiralNovaAngle) * Math.PI / 180;
        double startAngle = Own(Stat.ProjectileSpiralNovaStartingAngleOffset) * Math.PI / 180;
        bool both = Own(Stat.ProjectileSpiralNovaBothDirections) != 0;
        double step = both ? Math.Max(0, angle / 2 - Math.Abs(startAngle)) / Math.Max(1, (basis + 1) / 2 - 1)
            : angle / (basis - 1);
        var forward = (use.Aim - use.Origin).Unit;
        var basisProfile = use.Profile;
        var projectile = basisProfile with
        {
            Count = 1,
            NativeVolley = null,
            ParallelOrigins = null,
            SequentialDelay = 0,
        };
        long started = session.Runtime.Now;
        for (int i = 0; i < count; i++)
        {
            int index = i;
            double turn = both ? (startAngle - i / 2 * step) * (i % 2 == 0 ? 1 : -1) : startAngle + i * step;
            long release = started + ProjectileRuntime.Time(i * span / Math.Max(1, count - 1));
            session.Schedule(release, current, () =>
            {
                var origin = ProjectileSession.Vector(session.Player.Walk.Position(ProjectileWorldTime(session.Player)));
                var direction = forward.Rotate(turn);
                var profile = basisProfile.Legs is { } legs ? projectile with { Legs = _ => legs(index) } : projectile;
                return use with { Profile = profile, Origin = origin, Aim = origin + direction * profile.Range };
            });
        }
    }
}
