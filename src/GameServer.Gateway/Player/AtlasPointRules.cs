/// <summary>
/// Where Atlas Passive Skill Points come from, and a hook a mod can set to change how many each source gives. The Atlas
/// module counts each source's points as the game does (a normal map's bonus objective is one, up to 100...) and passes
/// that count through <see cref="Points"/>.
/// </summary>
public static class AtlasPointRules
{
    public enum Source
    {
        /// <summary>Normal maps with their bonus objective completed: one each, up to 100.</summary>
        NormalMaps,
        /// <summary>Atlas unique maps (area tag <c>unique_map</c>, not the Synthesis maps) with their bonus objective
        /// completed: one each, up to 10.</summary>
        UniqueMaps,
        /// <summary>Nightmare (tier 17) maps with their bonus objective completed: one each, up to 5.</summary>
        NightmareMaps,
        /// <summary>Completed Maven Invitations: one each.</summary>
        MavenInvitations,
        /// <summary>Atlas Books of Skill from the pinnacle bosses: one each.</summary>
        PinnacleBooks,
        /// <summary>Atlas Books of Skill from the memory bosses: two each.</summary>
        MemoryBooks,
    }

    static Func<Source, int, int>? _pointsHook;

    /// <summary>A mod's say: the points a source gives, from the points the game gives for it. Null: the game's.</summary>
    public static Func<Source, int, int>? PointsHook
    {
        get => Volatile.Read(ref _pointsHook);
        set => Volatile.Write(ref _pointsHook, value);
    }

    /// <summary>The points <paramref name="source"/> gives for what the game counts as <paramref name="points"/>.</summary>
    public static int Points(Source source, int points)
    {
        if (points <= 0 || Volatile.Read(ref _pointsHook) is not { } hook) return points;
        try { return Math.Clamp(hook(source, points), 0, 10_000); }
        catch (Exception ex)
        {
            Console.WriteLine($"[events] AtlasPointRules.PointsHook failed for {source}: {ex.Message}");
            return points;
        }
    }
}
