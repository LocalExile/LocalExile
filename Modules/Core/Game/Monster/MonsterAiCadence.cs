using System.Runtime.CompilerServices;


/// <summary>
/// AI decisions use elapsed game time; a slow frame or pause never creates a backlog of decisions to replay.
/// Chase repaths have a separate budget so responsive attack/aggro checks do not keep restarting the same walk.
/// Access in the area's frame.
/// </summary>
public sealed class MonsterAiCadence
{
    // One decision step a frame of the area.
    public static int StepMilliseconds => Program.FrameMs;
    public static double StepSeconds => StepMilliseconds / 1000.0;
    public const double RepathSeconds = 0.1;
    // A chase aimed at the player repeats about every 200 ms (GGG's cadence), near or far.
    public const double AttackChaseSeconds = 0.2;
    public const int TargetChangeCells = 3;
    public const double RetrySeconds = 0.5;

    sealed class Schedule
    {
        public double NextChase = double.NegativeInfinity;
        public double LastChase = double.NegativeInfinity;
        public int? PendingSwing;
    }

    readonly ConditionalWeakTable<SpawnedMonster, Schedule> monsters = new();
    double nextStep = double.NegativeInfinity;
    bool running;

    /// <summary>The frame's AI path admission. Its cap comes from the area's timing snapshot when the cadence is created;
    /// the legacy per-player path never calls <see cref="PathRequestQueue.Begin"/>, where it stays open.</summary>
    internal readonly PathRequestQueue Paths;

    /// <summary>The test and legacy default: Budgeted admissions (32 paths a frame). Areas take the module's mode from
    /// their area runtime instead, so a running area never changes its cap.</summary>
    public MonsterAiCadence() : this(AiTimingOptions.Budgeted) { }

    /// <summary>An area's cadence under its captured timing mode: Base admits every path, Budgeted caps the frame.</summary>
    internal MonsterAiCadence(AiTimingOptions timing) => Paths = new() { PerFrame = timing.PathsPerFrame };

    // Avoid losing an entire decision step to the binary rounding of a deadline such as 0.1 + 0.2.
    public static bool Due(double now, double deadline) => now + 1e-9 >= deadline;

    public bool TryBeginStep(double now, bool active)
    {
        running = active;
        if (!active) { nextStep = now; return false; }
        if (!Due(now, nextStep)) return false;
        nextStep = now + StepSeconds;
        return true;
    }

    public int DelayMilliseconds(double now) => !running ? StepMilliseconds
        : (int)Math.Clamp(Math.Ceiling((nextStep - now) * 1000), 1, StepMilliseconds);

    /// <param name="walking">The monster's estimate is still on its way: a walk that long keeps being ordered, to the
    /// same cell, every <see cref="AttackChaseSeconds"/>. The client's monster stops where a body blocks a step that the
    /// estimate, with the bodies a cell or two elsewhere, does not see (live 2026-11-03: Sand Spitters standing 1.5 s
    /// after two cells of a 38-cell Move while the estimate walked 30), and only an order puts it back on its way;
    /// a monster in step with its estimate just goes on.</param>
    public bool TryChase(SpawnedMonster monster, (int X, int Y) target, double now, bool retryAfterArrival = false, bool walking = false)
    {
        var schedule = monsters.GetValue(monster, _ => new());
        if (!Due(now, schedule.NextChase)) return false;
        bool retry = false;
        if (monster.LastTarget is { } previous
            && Math.Abs(previous.X - target.X) + Math.Abs(previous.Y - target.Y) < TargetChangeCells)
        {
            // The native path budget can end a walk short of its cell: a monster that has arrived may retry the same
            // target, at most every RetrySeconds; a target that only jittered keeps the current walk, ordered again on
            // the chase cadence while it lasts.
            retry = retryAfterArrival && Due(now, monster.NextChaseRetryAt);
            bool again = walking && Due(now, schedule.LastChase + AttackChaseSeconds);
            if (!retry && !again) return false;
        }
        // Only a request that actually repaths spends the frame's path budget; a refusal must not consume the retry
        // deadline either, or the monster waits RetrySeconds for a repath that never happened.
        if (!Paths.TryTake()) return false;
        if (retry) monster.NextChaseRetryAt = now + RetrySeconds;
        schedule.NextChase = now + RepathSeconds;
        schedule.LastChase = now;
        return true;
    }

    public bool TryAttackChase(SpawnedMonster monster, double now, double staggerSeconds = 0)
    {
        var schedule = monsters.GetValue(monster, _ => new());
        if (!Due(now, schedule.NextChase)) return false;
        if (!Paths.TryTake()) return false;
        // On a large pack's first chase, spread each monster's subsequent 200 ms repath across the frames of the
        // window so hundreds of monsters do not all pathfind on the same 7th frame while the other 6 sit idle.
        double offset = double.IsNegativeInfinity(schedule.NextChase) && staggerSeconds > 0 ? staggerSeconds : 0;
        schedule.NextChase = now + AttackChaseSeconds + offset;
        schedule.LastChase = now;
        return true;
    }

    /// <summary>Whether the monster's last chase or Move order is more than <paramref name="by"/> seconds past its cadence
    /// (a deferred order must not wait for ever).</summary>
    public bool ChaseOverdue(SpawnedMonster monster, double now, double by) =>
        !monsters.TryGetValue(monster, out var schedule) || Due(now, schedule.LastChase + AttackChaseSeconds + by);

    public bool SwingPending(SpawnedMonster monster) =>
        monsters.TryGetValue(monster, out var schedule) && schedule.PendingSwing == monster.ActionGeneration;

    public void BeginSwing(SpawnedMonster monster, int action) =>
        monsters.GetValue(monster, _ => new()).PendingSwing = action;

    public void CompleteSwing(SpawnedMonster monster, int action)
    {
        if (monsters.TryGetValue(monster, out var schedule) && schedule.PendingSwing == action) schedule.PendingSwing = null;
    }

    public void ClearPendingSwing(SpawnedMonster monster)
    {
        if (monsters.TryGetValue(monster, out var schedule)) schedule.PendingSwing = null;
    }
}
