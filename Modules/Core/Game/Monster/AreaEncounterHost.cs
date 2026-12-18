using System.Collections.Concurrent;
using System.Diagnostics;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The area's one encounter pass. Scripted fights (a boss's authored <c>Step</c>/<c>Run</c>) are started here, once per
/// area frame, by the area instead of once per player by <c>GameEvents.AreaTick</c>. The pass runs as the area's runner,
/// keeps its task, and skips a frame while it is still running; it is never fired and forgotten.
/// <para>Each family registers a factory; the host creates one <see cref="IEncounter"/> per
/// <c>(area instance, registration name)</c>, binds every active viewer of an encounter that needs them, then runs the
/// one step.</para>
/// </summary>
public static partial class Game
{
    /// <summary>One area's encounter host: the pass guard, the live encounter objects and their context.</summary>
    internal sealed class AreaEncounterRuntime
    {
        public readonly EncounterPass Pass = new();
        public readonly ConcurrentDictionary<string, IEncounter> Live = new(StringComparer.Ordinal);
    }

    /// <summary>Owns the one running encounter pass per area. A pass that is still running makes the next frame skip
    /// instead of queue another; a fault is observed and logged here, so it never finalizes unobserved. The counters are
    /// part of the primitive so a test can prove the guard without a live area.</summary>
    internal sealed class EncounterPass
    {
        Task current = Task.CompletedTask;
        readonly object timing = new();
        double lastMs, peakMs, totalMs;

        public bool Busy => !current.IsCompleted;
        /// <summary>The stored pass, or a completed task when idle.</summary>
        public Task Current => current;
        public long Passes { get; private set; }
        public long Skipped { get; private set; }
        /// <summary>How long the last pass ran, from its start until its task completed (including any frame it awaited).</summary>
        public double LastMs { get { lock (timing) return lastMs; } }
        /// <summary>The longest pass since the last <see cref="ResetTimings"/>.</summary>
        public double PeakMs { get { lock (timing) return peakMs; } }
        /// <summary>The passes' total time since the last <see cref="ResetTimings"/>; divide by the passes' count for the average.</summary>
        public double TotalMs { get { lock (timing) return totalMs; } }

        /// <summary>Clears the pass timings (not the pass/skip counters), so a benchmark or a test can measure one window.</summary>
        public void ResetTimings()
        {
            lock (timing) lastMs = peakMs = totalMs = 0;
        }

        public bool TryStart(Func<Task> run)
        {
            if (Busy) { Skipped++; return false; }
            Passes++;
            var started = Observed(run, Stopwatch.GetTimestamp());
            if (!started.IsCompleted)
            {
                Volatile.Write(ref current, started);
                _ = started.ContinueWith(static (done, state) =>
                {
                    var self = (EncounterPass)state!;
                    Interlocked.CompareExchange(ref self.current, Task.CompletedTask, done);
                }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            return true;
        }

        async Task Observed(Func<Task> run, long started)
        {
            try { await run(); }
            catch (Exception ex) { Console.WriteLine($"[gateway] encounter pass failed: {ServerLog.Describe(ex)}"); }
            finally
            {
                double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                lock (timing)
                {
                    lastMs = ms;
                    totalMs += ms;
                    if (ms > peakMs) peakMs = ms;
                }
            }
        }
    }

    static readonly RuleTable<GameArea, AreaEncounterRuntime> AreaEncounterRuntimes = new();

    static AreaEncounterRuntime HostFor(GameArea area) => AreaEncounterRuntimes.GetOrCreateValue(area);

    /// <summary>The area's host pass counters and timings, for the ownership trace and a benchmark.</summary>
    internal static EncounterPass EncounterPassFor(GameArea area) => HostFor(area).Pass;

    /// <summary>The area's encounter pass, registered after the ordinary AI pass. The view is captured once; the next
    /// frame uses the new one, and a busy pass makes this frame skip. Every area pays one scan; the old per-player
    /// `AtlasBosses.Tick` paid that scan once per player per frame.</summary>
    static void AreaEncountersNext(GameArea area, AreaFrames frames)
    {
        if (!CurrentGameWork) return;
        if (frames.View is not { } runner) return;
        if (!AreaAiPlayerCurrent(runner, out var updates) || !IsMonsterRunner(runner)) return;
        var rows = RegistrationsFor(runner.Layout.Id);
        var everyArea = RegistrationsFor(EncounterRegistration.AllAreas);
        if (!HasRunnable(rows, area) && !HasRunnable(everyArea, area)) return;
        var runtime = HostFor(area);
        runtime.Pass.TryStart(() => RunEncounters(area, runner, updates, rows, everyArea));
    }

    static bool HasRunnable(IReadOnlyList<EncounterRegistration> rows, GameArea area)
    {
        // This is only a fast path for empty areas. Let StepRows handle a faulty predicate
        // alongside the rest of its row, without aborting the area frame.
        try
        {
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].CanRun is not { } canRun || canRun(area))
                    return true;
            return false;
        }
        catch (Exception) { return true; }
    }

    // Module-static on purpose: the keys are interned area-id strings and the delegates point into this assembly, so
    // nothing outside the module is retained (unlike the RuleTable keys, which exist for GameArea/Player identity).
    // The assembly unloads with the module and Register rebuilds the rows.
    static readonly Dictionary<string, List<EncounterRegistration>> Registrations = new(StringComparer.Ordinal);
    static readonly EncounterRegistration[] NoRegistrations = [];

    /// <summary>Adds or replaces the factory for its <c>(Area, Name)</c>. A repeated registration keeps the row's position
    /// so the pass order, which is part of the packet contract, does not change. The live object is not replaced here: a
    /// reload or <see cref="StopEncounters"/> drops it.</summary>
    internal static void RegisterEncounter(EncounterRegistration registration)
    {
        if (!Registrations.TryGetValue(registration.Area, out var rows))
            Registrations[registration.Area] = rows = [];
        int index = rows.FindIndex(row => string.Equals(row.Name, registration.Name, StringComparison.Ordinal));
        if (index >= 0) rows[index] = registration;
        else rows.Add(registration);
    }

    internal static IReadOnlyList<EncounterRegistration> RegistrationsFor(string area) =>
        Registrations.TryGetValue(area, out var rows) ? rows : NoRegistrations;

    /// <summary>Runs the area's encounters as the runner, as the old per-player tick did: <c>AsPlayer</c> sets the frame
    /// values the sends and the area waits read.</summary>
    static Task RunEncounters(GameArea area, Player runner, PlayerUpdatesState updates,
        IReadOnlyList<EncounterRegistration> rows, IReadOnlyList<EncounterRegistration> everyArea) =>
        AsPlayer(runner, updates, () => StepEncounters(area, runner, rows, everyArea));

    // Bind first: only genuinely per-player state (blockers, exposures, private entities) belongs there; a record about
    // a shared monster or scene is area-routed by AreaDelta, so it stays in Step. Exact-area rows run first; the
    // all-area rows (the Atlas family) run last, as the old trailing `AtlasBosses.Tick` did.
    static async Task StepEncounters(GameArea area, Player runner,
        IReadOnlyList<EncounterRegistration> rows, IReadOnlyList<EncounterRegistration> everyArea)
    {
        if (rows.Count > 0) await StepRows(area, runner, rows);
        if (everyArea.Count > 0) await StepRows(area, runner, everyArea);
    }

    internal static async Task StepRows(GameArea area, Player runner, IReadOnlyList<EncounterRegistration> rows)
    {
        if (rows.Count == 0) return;
        var runtime = HostFor(area);
        var updates = AreaUpdateContext.Value;
        Player[]? viewers = null;
        double? now = null;
        for (int i = 0; i < rows.Count; i++)
        {
            if (updates?.Stop.IsCancellationRequested == true) return;
            var row = rows[i];
            try
            {
                if (row.CanRun is { } canRun && !canRun(area)) continue;
                // The context is created only when this row has no live object; a live encounter does not allocate a
                // delegate or a context every frame.
                var encounter = LiveEncounter(runtime, row, area, runner);

                if (encounter.NeedsBind)
                {
                    viewers ??= CampaignBossHelpers.ActivePlayers(runner);
                    foreach (var viewer in viewers)
                        await encounter.Bind(viewer);
                }
                now ??= AreaTime(runner);
                await encounter.Step(runner, now.Value);
            }
            // A retired runner ends the whole pass through AsPlayer, including the all-area rows.
            catch (Exception ex) when (updates?.Stop.IsCancellationRequested != true && CurrentGameWork)
            {
                Console.WriteLine($"[gateway] encounter {row.Name} failed: {ServerLog.Describe(ex)}");
            }
        }
    }

    /// <summary>The one live object for <paramref name="row"/> in this runtime; a repeated registration does not replace
    /// it. The context is created when the object is, so it never captures a pass's runner or time. A live object is
    /// returned before this method builds any context or delegate. The factory runs outside any host lock; when two
    /// callers race, the losing instance is stopped and the winner returned.</summary>
    internal static IEncounter LiveEncounter(AreaEncounterRuntime runtime, EncounterRegistration row,
        GameArea area, Player runner)
    {
        if (runtime.Live.TryGetValue(row.Name, out var encounter)) return encounter;
        var created = row.Factory(new EncounterContext
        {
            Area = area,
            Instance = runner.Instance,
            Rng = new(runner.Frames.Rng),
            Output = new(),
            Formulas = new(),
            Combat = new(),
        });
        // A failed add means another caller won, unless an unload cleared the entry between the add and the read; in
        // that case the insert is retried instead of reading a key that a concurrent clear removed.
        while (!runtime.Live.TryAdd(row.Name, created))
        {
            if (!runtime.Live.TryGetValue(row.Name, out var existing)) continue;
            created.Stop();
            return existing;
        }
        return created;
    }

    /// <summary>A module event (a kill hook) reaching the live encounter of an area without a second owner: the hook
    /// only reports, the encounter's <see cref="IEncounter.Step"/> applies it on the next frame.</summary>
    internal static bool TryGetLiveEncounter(GameArea area, string name, out IEncounter encounter)
    {
        if (AreaEncounterRuntimes.TryGetValue(area, out var runtime) && runtime.Live.TryGetValue(name, out encounter!))
            return true;
        encounter = null!;
        return false;
    }

    /// <summary>The single player-leaving route into every live encounter of the player's area. During the adapter phase
    /// the adapter's <see cref="IEncounter.Leaving"/> is a no-op, so a family's old per-class row still owns its cleanup
    /// until that family migrates and removes the row in the same commit.</summary>
    internal static async Task EncounterLeaving(Player player)
    {
        if (!AreaEncounterRuntimes.TryGetValue(player.Area, out var runtime)) return;
        foreach (var encounter in runtime.Live.Values.ToArray())
        {
            // Leaving/Stop have no cancellation token, and this route has no host stop token to compare against, so a
            // canceled send is this encounter's cleanup failure, not host cancellation: record it and clean up the rest.
            try { await encounter.Leaving(player); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] encounter {encounter.GetType().Name} leaving failed: {ServerLog.Describe(ex)}");
            }
        }
    }

    /// <summary>Stops and forgets every live encounter of one area. Module cleanup calls this before the rule tables are
    /// emptied, so an encounter's own task or state cannot outlive the assembly.</summary>
    internal static void StopEncounters(AreaEncounterRuntime runtime)
    {
        foreach (var encounter in runtime.Live.Values.ToArray())
        {
            try { encounter.Stop(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] encounter {encounter.GetType().Name} stop failed: {ServerLog.Describe(ex)}");
            }
        }
        runtime.Live.Clear();
    }

    /// <summary>The module-lifetime cleanup: every live encounter of every area is stopped once, then the per-area
    /// runtimes are released.</summary>
    internal static IDisposable CleanupEncounters() => new EncounterCleanup();

    sealed class EncounterCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in AreaEncounterRuntimes) StopEncounters(pair.Value);
            AreaEncounterRuntimes.Clear();
        }
    }
}
