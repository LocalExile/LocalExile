/// <summary>The Delirium Orbs a 3.29 player can still get.</summary>
public static class DeliriumOrbs
{
    /// <summary>A Delirium Orb a 3.29 player can still get, the one rule for every source. Out: the orbs the client's
    /// DeliriumStashTabLayout flags removed (Abyss, Perandus, Harbinger, Breach, Fossils, Prophecies, Talismans,
    /// Labyrinth, Incubators, Metamorphosis), HardMode, and the generic Delirium Orb (no stash slot).</summary>
    public static bool Obtainable(string id) =>
        id.Contains("/CurrencyAfflictionOrb", StringComparison.Ordinal)
        && !id.Contains("Harbinger", StringComparison.Ordinal) && !id.Contains("Prophecies", StringComparison.Ordinal)
        && !id.Contains("HardMode", StringComparison.Ordinal)
        && !Retired.Any(suffix => id.EndsWith(suffix, StringComparison.Ordinal));

    static readonly string[] Retired =
    [
        "OrbAbyss", "OrbBreach", "OrbFossils", "OrbTalismans", "OrbIncubators", "OrbPerandus", "OrbLabyrinth",
        "OrbMetamorphosis", "OrbGeneric",
    ];
}
