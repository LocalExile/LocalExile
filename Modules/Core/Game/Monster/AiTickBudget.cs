using System.Diagnostics;

/// <summary>One area frame's AI planning budget. The first monster is always allowed so a tiny budget cannot starve
/// everyone; once the budget is spent the rest keep their due deadline and are planned next frame, not dropped. Running
/// actions and contacts are owned by the executor and do not depend on a think.</summary>
sealed class AiTickBudget
{
    readonly Stopwatch clock = new();
    bool started;
    bool any;
    bool over;

    /// <summary>The planning budget for one area frame.</summary>
    public double Milliseconds { get; init; } = AiTimingOptions.BudgetedTickMilliseconds;

    /// <summary>Ticks since creation that planned at least one monster and then deferred the rest.</summary>
    public long Overruns { get; private set; }

    /// <summary>The planning time of the last frame, in milliseconds.</summary>
    public double LastMilliseconds { get; private set; }

    public void Begin()
    {
        clock.Restart();
        started = true;
        any = false;
        over = false;
    }

    public bool Allow()
    {
        if (!started) return true;
        if (!any)
        {
            any = true;
            return true;
        }
        if (clock.Elapsed.TotalMilliseconds < Milliseconds) return true;
        if (!over)
        {
            over = true;
            Overruns++;
        }
        return false;
    }

    public void End()
    {
        if (!started) return;
        LastMilliseconds = clock.Elapsed.TotalMilliseconds;
        started = false;
    }
}
