/// <summary>Stage 8 path admission. AI paths are computed synchronously on the area's thread because lockstep placement
/// and walk snapshots need the result in the same pass; a worker queue would delay the order a frame or more. This queue
/// therefore budgets the synchronous searches: a request over the frame's cap is deferred, not dropped, and the monster
/// asks again on its next think. It is active only while simulation LOD is on.</summary>
public sealed class PathRequestQueue
{
    int served;
    bool started;

    /// <summary>How many AI path requests may be served in one area frame.</summary>
    public int PerFrame { get; init; } = 32;

    /// <summary>Requests refused this frame and left for the next one (cumulative).</summary>
    public long Deferred { get; private set; }

    /// <summary>Requests served in the last frame.</summary>
    public int LastServed { get; private set; }

    public void Begin()
    {
        served = 0;
        started = Game.MonsterAiLodEnabled;
    }

    public bool TryTake()
    {
        if (!started) return true;
        if (served < PerFrame)
        {
            served++;
            return true;
        }
        Deferred++;
        return false;
    }

    public void End()
    {
        if (!started) return;
        LastServed = served;
        started = false;
    }
}
