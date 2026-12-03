public static partial class Game
{
    /// <summary>
    /// Selects the new monster AI path introduced by the monster AI refactor. The current path stays the default until
    /// the new brain, planner, and scheduler pass their stage acceptance criteria. Read once per process.
    /// </summary>
    internal static bool MonsterAiNextEnabled =>
        Environment.GetEnvironmentVariable("Game_AI_NEXT") == "1";
}
