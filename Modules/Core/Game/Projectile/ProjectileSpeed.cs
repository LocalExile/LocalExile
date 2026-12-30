using System.Globalization;


/// <summary>Projectile speed, resolved once when the projectile leaves the caster.</summary>
public static class ProjectileSpeed
{
    // Task.Delay(TimeSpan) accepts at most 0xfffffffe milliseconds on .NET 6 and later.
    const double MaximumFlightSeconds = (uint.MaxValue - 1L) / 1000.0;
    static readonly string[] ProjectileSpeedScaledInputs = ["speed", "increased_pct", "more_factor"];

    /// <summary>
    /// The player's virtual projectile_speed_+% already includes base_projectile_speed_+% (PanelStats).
    /// Add only the skill's raw base input, separately: overlaying its dictionary would lose player bonuses.
    /// Apply the skill and support speed multipliers independently. A finite positive override is in cells/s.
    /// </summary>
    public static float CellsPerSecond(int worldUnitsPerSecond, Func<uint, int> playerFinal,
        Func<uint, int> skillRaw, string? testOverride = null) =>
        CellsPerSecond(worldUnitsPerSecond, playerFinal, skillRaw, testOverride, firesArrows: false);

    internal static float CellsPerSecond(int worldUnitsPerSecond, Func<uint, int> playerFinal,
        Func<uint, int> skillRaw, string? testOverride, bool firesArrows)
    {
        if (SpeedOverride(testOverride) is float forced) return forced;
        return (float)Scale(BaseCellsPerSecond(worldUnitsPerSecond), playerFinal, skillRaw, firesArrows);
    }

    internal static double BaseCellsPerSecond(int worldUnitsPerSecond) =>
        Math.Max(0, worldUnitsPerSecond) / (250.0 / 23.0);

    internal static double MoreMultiplier(Func<uint, int> playerFinal, Func<uint, int> skillRaw) =>
        Math.Max(0, 1 + playerFinal(Stat.UltimatumProjectileSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + skillRaw(Stat.ActiveSkillProjectileSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + skillRaw(Stat.SupportSlowerProjectilesProjectileSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + ((long)playerFinal(Stat.PassiveMasteryMoreProjectileSpeedPlusPctFinal)
                + skillRaw(Stat.PassiveMasteryMoreProjectileSpeedPlusPctFinal)) / 100d)
            * Math.Max(0, 1 + ((long)playerFinal(Stat.PassiveMasteryLessProjectileSpeedPlusPctFinal)
                + skillRaw(Stat.PassiveMasteryLessProjectileSpeedPlusPctFinal)) / 100d);

    internal static double Scale(double speed, Func<uint, int> playerFinal, Func<uint, int> skillRaw) =>
        Scale(speed, playerFinal, skillRaw, firesArrows: false);

    internal static double Scale(
        double speed, Func<uint, int> playerFinal, Func<uint, int> skillRaw, bool firesArrows)
    {
        // PanelStats projects ArrowSpeedPlusPct from player BaseArrowSpeedPlusPct + BaseProjectileSpeedPlusPct.
        // Add only the skill's raw base arrow/projectile inputs here so player bonuses are counted once.
        long increased = firesArrows
            ? (long)playerFinal(Stat.ArrowSpeedPlusPct) + skillRaw(Stat.BaseArrowSpeedPlusPct)
                + skillRaw(Stat.BaseProjectileSpeedPlusPct)
            : (long)playerFinal(Stat.ProjectileSpeedPlusPct) + skillRaw(Stat.BaseProjectileSpeedPlusPct);
        double more = MoreMultiplier(playerFinal, skillRaw);
        double code = speed * Math.Max(0, 1 + increased / 100.0) * more;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("projectile_speed_scaled", code, ProjectileSpeedScaledInputs, [speed, increased, more]);
    }

    internal static double FrostboltFinalMultiplier(int frostboltFinalPct) =>
        1 + Math.Max(-99, frostboltFinalPct) / 100d;

    /// <summary>Constant acceleration in cells/s² from <c>frostbolt_projectile_acceleration</c>.
    /// In the 3.29 client (<c>FUN_141b88290</c> + <c>FUN_141bb6080</c> + <c>FUN_141bb6360</c> + <c>FUN_141b88230</c>),
    /// elapsed acceleration adds onto <c>100 + projectile_speed_+%</c> before more/less multipliers, so acceleration
    /// scales base speed by more/less multipliers and <c>frostbolt_projectile_speed_+%_final</c>, excluding
    /// <c>projectile_speed_+%</c> and <c>base_projectile_speed_+%</c>.</summary>
    internal static double AccelerationCellsPerSecondSquared(int worldUnitsPerSecond, int acceleration,
        Func<uint, int> playerFinal, Func<uint, int> skillRaw, int frostboltFinalPct = 0)
    {
        if (acceleration <= 0) return 0;
        return BaseCellsPerSecond(worldUnitsPerSecond) * MoreMultiplier(playerFinal, skillRaw)
            * FrostboltFinalMultiplier(frostboltFinalPct) * acceleration / 100d;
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
