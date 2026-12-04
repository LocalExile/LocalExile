using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The area's one encounter pass. Scripted fights (a boss's authored <c>Step</c>/<c>Run</c>) are started here, once per
/// area frame, by the area instead of once per player by <c>GameEvents.AreaTick</c>. The pass runs as the area's runner,
/// keeps its task, and skips a frame while it is still running; it is never fired and forgotten.
/// </summary>
public static partial class Game
{
    /// <summary>One area's encounter host: the pass guard and the counters the AI trace prints.</summary>
    internal sealed class AreaEncounterRuntime
    {
        public readonly EncounterPass Pass = new();
        public long Passes, Skipped;
    }

    /// <summary>Owns the one running encounter pass per area. A pass that is still running makes the next frame skip
    /// instead of queue another; a fault is observed and logged here, so it never finalizes unobserved.</summary>
    internal sealed class EncounterPass
    {
        Task current = Task.CompletedTask;

        public bool Busy => !current.IsCompleted;

        public bool TryStart(Func<Task> run)
        {
            if (Busy) return false;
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
    /// frame uses the new one, and a busy pass makes this frame skip. Areas with no migrated encounter pay nothing.</summary>
    static void AreaEncountersNext(GameArea area, AreaFrames frames)
    {
        if (!CurrentGameWork) return;
        if (frames.View is not { } runner || !HasEncounter(runner)) return;
        if (!AreaAiPlayerCurrent(runner, out var updates) || !IsMonsterRunner(runner)) return;
        var runtime = HostFor(area);
        if (runtime.Pass.TryStart(() => RunEncounters(runner, updates))) runtime.Passes++;
        else runtime.Skipped++;
    }

    // Stage 1 adds no controller: the migration commit makes this the Gruthkul area check.
    static bool HasEncounter(Player runner) => false;

    /// <summary>Runs the area's encounters as the runner, as the old per-player tick did: the sends and the area waits
    /// read the player's frame values. The three values are restored so the pass cannot leak them into later phases.</summary>
    static async Task RunEncounters(Player runner, PlayerUpdatesState updates)
    {
        var (context, guard, acting) = (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value, Program.ActingPlayer.Value);
        try
        {
            await AsPlayer(runner, updates, () => StepEncounters(runner));
        }
        finally
        {
            AreaUpdateContext.Value = context;
            Program.ProjectileOutputGuard.Value = guard;
            Program.ActingPlayer.Value = acting;
        }
    }

    // Stage 1: no controller dispatch yet. Later stages append entries without changing the pass guard.
    static Task StepEncounters(Player runner) => Task.CompletedTask;
}
