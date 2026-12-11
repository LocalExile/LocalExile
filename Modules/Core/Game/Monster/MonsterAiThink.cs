/// <summary>Stage 8 simulation LOD: how long until a brain thinks again. Engaged brains keep the one-step cadence;
/// only idle brains with no player close stretch it. The scheduler owns the deadline; this policy only names it.
/// Distances are cells, Chebyshev like the wake zone.</summary>
static class MonsterAiThink
{
    // Idle thresholds. Near idle monsters keep the old per-frame scan so a player stepping into notice range is seen at
    // once; the slower tiers only cover distances beyond the notice range.
    public const double NearCells = 60;
    public const double MidCells = 120;
    public const double MidSeconds = 0.25;
    public const double FarSeconds = 0.5;

    public static double Interval(MonsterBrain brain, double nearestPlayerCells, AiTimingOptions timing)
    {
        // Base keeps the legacy cadence: LOD is off and every brain thinks each step, whatever its distance.
        if (!timing.LevelOfDetail || brain.Aggro || brain.State is not MonsterState.Idle) return MonsterAiCadence.StepSeconds;
        if (double.IsPositiveInfinity(nearestPlayerCells) || nearestPlayerCells > MidCells) return FarSeconds;
        if (nearestPlayerCells >= NearCells) return MidSeconds;
        return MonsterAiCadence.StepSeconds;
    }
}
