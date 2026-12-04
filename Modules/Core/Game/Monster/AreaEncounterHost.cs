using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The area's one encounter pass. Scripted fights (a boss's authored <c>Step</c>/<c>Run</c>) are started here, once per
/// area frame, by the area instead of once per player by <c>GameEvents.AreaTick</c>. The pass runs as the area's runner,
/// keeps its task, and skips a frame while it is still running; it is never fired and forgotten.
/// </summary>
public static partial class Game
{
    /// <summary>One area's encounter host: the pass guard the trace reads.</summary>
    internal sealed class AreaEncounterRuntime
    {
        public readonly EncounterPass Pass = new();
    }

    /// <summary>Owns the one running encounter pass per area. A pass that is still running makes the next frame skip
    /// instead of queue another; a fault is observed and logged here, so it never finalizes unobserved. The counters are
    /// part of the primitive so a test can prove the guard without a live area.</summary>
    internal sealed class EncounterPass
    {
        Task current = Task.CompletedTask;

        public bool Busy => !current.IsCompleted;
        /// <summary>The stored pass, or a completed task when idle.</summary>
        public Task Current => current;
        public long Passes { get; private set; }
        public long Skipped { get; private set; }

        public bool TryStart(Func<Task> run)
        {
            if (Busy) { Skipped++; return false; }
            Passes++;
            current = Observed(run);
            return true;
        }

        static async Task Observed(Func<Task> run)
        {
            try { await run(); }
            catch (Exception ex) { Console.WriteLine($"[gateway] encounter pass failed: {ServerLog.Describe(ex)}"); }
        }
    }

    static readonly RuleTable<GameArea, AreaEncounterRuntime> AreaEncounterRuntimes = new();

    static AreaEncounterRuntime HostFor(GameArea area) => AreaEncounterRuntimes.GetOrCreateValue(area);

    /// <summary>The area's encounter pass, registered after the ordinary AI pass. The view is captured once; the next
    /// frame uses the new one, and a busy pass makes this frame skip. Every area pays one scan; the old per-player
    /// `AtlasBosses.Tick` paid that scan once per player per frame.</summary>
    static void AreaEncountersNext(GameArea area, AreaFrames frames)
    {
        if (!CurrentGameWork) return;
        if (frames.View is not { } runner) return;
        if (!AreaAiPlayerCurrent(runner, out var updates) || !IsMonsterRunner(runner)) return;
        var runtime = HostFor(area);
        runtime.Pass.TryStart(() => RunEncounters(runner, updates));
    }

    // The areas whose authored encounter this host steps first. Atlas bosses are scanned by AtlasBosses.Tick
    // in every area, so they need no entry here; later stages append their families.
    enum EncounterKind { None, Gruthkul }

    static EncounterKind EncounterIn(Player runner) =>
        runner.Layout.Id == GruthkulEncounter.Area ? EncounterKind.Gruthkul : EncounterKind.None;

    /// <summary>Runs the area's encounters as the runner, as the old per-player tick did: <c>AsPlayer</c> sets the frame
    /// values the sends and the area waits read.</summary>
    static Task RunEncounters(Player runner, PlayerUpdatesState updates) =>
        AsPlayer(runner, updates, () => StepEncounters(runner));

    // Stage 1: Gruthkul first. Atlas runs last so it sees any monster change made by an earlier entry in this pass.
    static async Task StepEncounters(Player runner)
    {
        switch (EncounterIn(runner))
        {
            case EncounterKind.Gruthkul:
                await GruthkulEncounter.HostStep(runner);
                break;
        }
        await AtlasBosses.Tick(runner);
    }
}
