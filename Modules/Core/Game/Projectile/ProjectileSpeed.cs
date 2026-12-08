using System.Globalization;


/// <summary>Projectile speed, resolved once when the projectile leaves the caster.</summary>
public static class ProjectileSpeed
{
    // Task.Delay(TimeSpan) accepts at most 0xfffffffe milliseconds on .NET 6 and later.
    const double MaximumFlightSeconds = (uint.MaxValue - 1L) / 1000.0;

    /// <summary>
    /// The player's virtual projectile_speed_+% already includes base_projectile_speed_+% (PanelStats).
    /// Add only the skill's raw base input, separately: overlaying its dictionary would lose player bonuses.
    /// Apply the skill and support speed multipliers independently. A finite positive override is in cells/s.
    /// </summary>
    public static float CellsPerSecond(int worldUnitsPerSecond, Func<uint, int> playerFinal,
        Func<uint, int> skillRaw, string? testOverride = null)
    {
        if (SpeedOverride(testOverride) is float forced) return forced;
        return (float)Scale(Math.Max(0, worldUnitsPerSecond) / (250.0 / 23.0), playerFinal, skillRaw);
    }

    internal static double Scale(double speed, Func<uint, int> playerFinal, Func<uint, int> skillRaw)
    {
        long increased = (long)playerFinal(Stat.ProjectileSpeedPlusPct) + skillRaw(Stat.BaseProjectileSpeedPlusPct);
        return speed * Math.Max(0, 1 + increased / 100.0)
            * Math.Max(0, 1 + playerFinal(Stat.UltimatumProjectileSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + skillRaw(Stat.ActiveSkillProjectileSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + skillRaw(Stat.SupportSlowerProjectilesProjectileSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + ((long)playerFinal(Stat.PassiveMasteryMoreProjectileSpeedPlusPctFinal)
                + skillRaw(Stat.PassiveMasteryMoreProjectileSpeedPlusPctFinal)) / 100d)
            * Math.Max(0, 1 + ((long)playerFinal(Stat.PassiveMasteryLessProjectileSpeedPlusPctFinal)
                + skillRaw(Stat.PassiveMasteryLessProjectileSpeedPlusPctFinal)) / 100d);
    }

    internal static float? SpeedOverride(string? testOverride) =>
        float.TryParse(testOverride, NumberStyles.Float, CultureInfo.InvariantCulture, out float forced)
            && float.IsFinite(forced) && forced > 0 ? forced : null;

    /// <summary>Keep the longest possible flight within Task.Delay's numeric limit before predicting collisions.
    /// Ordinary positive overrides remain exact; only a zero/unsafe delay needs a distance-dependent speed floor.</summary>
    public static float ForFlightDistance(float cellsPerSecond, double maximumFlightCells)
    {
        double distance = Math.Max(1, maximumFlightCells);
        float minimum = (float)(distance / MaximumFlightSeconds);
        // A downward float rounding at the boundary would still make Task.Delay throw.
        if (distance / minimum > MaximumFlightSeconds) minimum = MathF.BitIncrement(minimum);
        return Math.Max(cellsPerSecond, minimum);
    }
}
