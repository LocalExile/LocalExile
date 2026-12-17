namespace GameServer.Modules.Wildwood;

/// <summary>Waypoint-tunable settings for the core 3.29 Viridian Wildwood (<c>settings.json</c>).</summary>
public sealed record WildwoodSettings(
    int SpawnChancePct = 8,
    int MinAreaLevel = 83,
    double WispYieldMultiplier = 1.0,
    double FuelMultiplier = 1.0)
{
    public static readonly WildwoodSettings Default = new();
}
