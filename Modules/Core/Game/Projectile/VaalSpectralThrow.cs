using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const string VaalSpectralThrowEffect = "VaalSpectralThrow";

    /// <summary>Vaal Spectral Throw's spiral: each weapon's turn from the aim and its release time after the first, from
    /// the skill's spiral nova stats. <paramref name="extras"/> are additional projectiles: they lengthen the spiral.
    /// Empty without the stats.</summary>
    internal static (double Turn, double Seconds)[] VaalSpectralThrowSpiral(IReadOnlyDictionary<uint, int> own, int extras)
    {
        int Own(uint stat) => own.GetValueOrDefault(stat);
        int basis = Own(Stat.BaseNumberOfProjectilesInSpiralNova);
        int milliseconds = Own(Stat.ProjectileSpiralNovaTimeMs);
        if (basis < 2 || milliseconds <= 0) return [];

        int count = (int)Math.Clamp((long)basis + extras, 1, 256);
        double span = milliseconds / 1000d * count / basis;
        double angle = Own(Stat.ProjectileSpiralNovaAngle) * Math.PI / 180;
        double startAngle = Own(Stat.ProjectileSpiralNovaStartingAngleOffset) * Math.PI / 180;
        bool both = Own(Stat.ProjectileSpiralNovaBothDirections) != 0;
        double step = both ? Math.Max(0, angle / 2 - Math.Abs(startAngle)) / Math.Max(1, (basis + 1) / 2 - 1)
            : angle / (basis - 1);
        var spiral = new (double Turn, double Seconds)[count];
        for (int i = 0; i < count; i++)
            spiral[i] = (both ? (startAngle - i / 2 * step) * (i % 2 == 0 ? 1 : -1) : startAngle + i * step,
                i * span / Math.Max(1, count - 1));
        return spiral;
    }

    /// <summary>One of the two mirrored spirals of the weapons the client draws for a daemon's action (Frida 2026-12-23,
    /// 3.29.3c): each weapon turns angle / (basis - 1) further from the starting offset, and the other spiral is its mirror,
    /// released at the same time. Count and release times as <see cref="VaalSpectralThrowSpiral"/>'s.</summary>
    internal static (double Turn, double Seconds)[] VaalSpectralThrowMirrored(IReadOnlyDictionary<uint, int> own, int extras)
    {
        var spiral = VaalSpectralThrowSpiral(own, extras);
        if (spiral.Length == 0) return spiral;
        double step = own.GetValueOrDefault(Stat.ProjectileSpiralNovaAngle) * Math.PI / 180
            / (own.GetValueOrDefault(Stat.BaseNumberOfProjectilesInSpiralNova) - 1);
        double start = own.GetValueOrDefault(Stat.ProjectileSpiralNovaStartingAngleOffset) * Math.PI / 180;
        for (int i = 0; i < spiral.Length; i++) spiral[i].Turn = start + i * step;
        return spiral;
    }

    static void ReleaseVaalSpectralThrow(ProjectileSession session, ProjectileUse use, IReadOnlyDictionary<uint, int> own,
        Func<bool> current)
    {
        var spiral = VaalSpectralThrowSpiral(own,
            Math.Max(0, use.Profile.Count - Math.Max(1, own.GetValueOrDefault(Stat.BaseNumberOfProjectiles))));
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
        for (int i = 0; i < spiral.Length; i++)
        {
            int index = i;
            var (turn, seconds) = spiral[i];
            long release = started + ProjectileRuntime.Time(seconds);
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
