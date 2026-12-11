/// <summary>How an area's monster AI is timed. The mode is chosen once, when the area's runtime is created; an area
/// keeps the mode it started with. <see cref="Base"/> keeps the legacy cadence: every brain thinks each step and no
/// planning or path work is capped. <see cref="Budgeted"/> stretches idle distant brains and caps the frame's work.</summary>
internal enum AiTimingMode
{
    Base,
    Budgeted,
}

/// <summary>One area's immutable AI timing snapshot. It is created from the module setting when the area's runtime is
/// created, so a settings reload reaches new areas only; nothing reads the setting per frame or per monster.</summary>
internal sealed record AiTimingOptions(AiTimingMode Mode)
{
    /// <summary>The frame's planning budget under Budgeted.</summary>
    public const double BudgetedTickMilliseconds = 4.0;

    /// <summary>The frame's path-request cap under Budgeted.</summary>
    public const int BudgetedPathsPerFrame = 32;

    /// <summary>Base: the legacy cadence. LOD off, plan and path budgets unlimited.</summary>
    public static AiTimingOptions Base { get; } = new(AiTimingMode.Base);

    /// <summary>Budgeted: idle brains far from players think less often, and the frame's plan/path work is capped.</summary>
    public static AiTimingOptions Budgeted { get; } = new(AiTimingMode.Budgeted);

    /// <summary>Whether idle brains beyond the notice range think less often than the one-step cadence.</summary>
    public bool LevelOfDetail => Mode == AiTimingMode.Budgeted;

    /// <summary>The area frame's AI planning budget: unlimited under Base.</summary>
    public double TickMilliseconds => LevelOfDetail ? BudgetedTickMilliseconds : double.PositiveInfinity;

    /// <summary>The area frame's path-request admission: unlimited under Base.</summary>
    public int PathsPerFrame => LevelOfDetail ? BudgetedPathsPerFrame : int.MaxValue;
}

public static partial class Game
{
    // The mode new areas take. A module load sets it once; a running area keeps the snapshot it was created with.
    static volatile AiTimingOptions aiTiming = AiTimingOptions.Base;

    /// <summary>The timing mode an area's runtime takes when it is created.</summary>
    internal static AiTimingOptions AiTiming => aiTiming;

    /// <summary>Selects the timing mode for areas created from now on. Empty or unknown text keeps Base. Existing
    /// areas keep their own snapshot, so this never flips a scheduler or budget in the middle of a fight.</summary>
    internal static void SetAiTimingMode(string? mode) => aiTiming =
        string.Equals(mode?.Trim(), nameof(AiTimingMode.Budgeted), StringComparison.OrdinalIgnoreCase)
            ? AiTimingOptions.Budgeted
            : AiTimingOptions.Base;

    /// <summary>The Game module's settings: <c>aiTimingMode</c> chooses the timing of areas created after the load.</summary>
    public sealed class AiTimingSettings
    {
        public string? AiTimingMode { get; set; }
    }
}
