/// <summary>Areas whose monster count an official capture measured, as a factor on the scattered pack count
/// (<see cref="GameHooks.AreaPackDensity"/>; 14-monster-packs.md §1).</summary>
public static class CapturedPackDensity
{
    // The Blood Aqueduct (2_9_1): ~605 monsters in one official run against ~191 here (184/193/195 on three seeds).
    // The same capture's Desecrated Chambers (2_10_4) had ~788 against ~535; no one factor fits both, so it stays at 1.
    static readonly Dictionary<string, double> Areas = new(StringComparer.Ordinal) { ["2_9_1"] = 3.2 };

    public static double Apply(Player player, double density) =>
        Areas.TryGetValue(player.Layout.Id, out double factor) ? density * factor : density;
}
