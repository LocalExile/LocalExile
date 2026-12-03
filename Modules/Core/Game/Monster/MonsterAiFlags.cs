public static partial class Game
{
    /// <summary>
    /// Selects the new monster AI path introduced by the monster AI refactor. The current path stays the default until
    /// the new brain, planner, and scheduler pass their stage acceptance criteria. Read once per process.
    /// </summary>
    internal static bool MonsterAiNextEnabled =>
        MonsterAiNextForced || Environment.GetEnvironmentVariable("Game_AI_NEXT") == "1";

    /// <summary>Test-only override. Production uses the environment variable; tests set this in a try/finally so the
    /// new path can be exercised without changing the process environment.</summary>
    internal static bool MonsterAiNextForced { get; set; }

    /// <summary>
    /// Stage 8 simulation LOD. It only changes the scheduler's think deadlines; the planner, packets, and the legacy
    /// path are untouched. Requires <see cref="MonsterAiNextEnabled"/>: without the area scheduler it has no effect.
    /// </summary>
    internal static bool MonsterAiLodEnabled =>
        MonsterAiLodForced ?? Environment.GetEnvironmentVariable("Game_AI_LOD") == "1";

    /// <summary>Test-only override for the LOD policy: true forces it on, false forces it off, null follows the
    /// environment.</summary>
    internal static bool? MonsterAiLodForced { get; set; }
}
