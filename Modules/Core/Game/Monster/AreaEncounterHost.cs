using System.Diagnostics;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The area's one encounter pass. Scripted fights (a boss's authored <c>Step</c>/<c>Run</c>) are started here, once per
/// area frame, by the area instead of once per player by <c>GameEvents.AreaTick</c>. The pass runs as the area's runner,
/// keeps its task, and skips a frame while it is still running; it is never fired and forgotten.
/// <para>Each family registers a factory; the host creates one <see cref="IEncounter"/> per
/// <c>(area instance, registration name)</c>, binds every active viewer, then runs the one step.</para>
/// </summary>
public static partial class Game
{
    /// <summary>One area's encounter host: the pass guard, the live encounter objects and their context.</summary>
    internal sealed class AreaEncounterRuntime
    {
        public readonly EncounterPass Pass = new();
        public readonly Dictionary<string, IEncounter> Live = new(StringComparer.Ordinal);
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
            current = Observed(run, Stopwatch.GetTimestamp());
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
        var runtime = HostFor(area);
        runtime.Pass.TryStart(() => RunEncounters(area, runner, updates));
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
    static Task RunEncounters(GameArea area, Player runner, PlayerUpdatesState updates) =>
        AsPlayer(runner, updates, () => StepEncounters(area, runner));

    // Bind first: only genuinely per-player state (blockers, exposures, private entities) belongs there; a record about
    // a shared monster or scene is area-routed by AreaDelta, so it stays in Step. Exact-area rows run first; the
    // all-area rows (the Atlas family) run last, as the old trailing `AtlasBosses.Tick` did.
    static async Task StepEncounters(GameArea area, Player runner)
    {
        var rows = RegistrationsFor(runner.Layout.Id);
        if (rows.Count > 0) await StepRows(area, runner, rows);
        var everyArea = RegistrationsFor(EncounterRegistration.AllAreas);
        if (everyArea.Count > 0) await StepRows(area, runner, everyArea);
    }

    static async Task StepRows(GameArea area, Player runner, IReadOnlyList<EncounterRegistration> rows)
    {
        if (rows.Count == 0) return;
        var runtime = HostFor(area);
        Player[]? viewers = null;
        double? now = null;
        foreach (var row in rows)
        {
            if (!runtime.Live.TryGetValue(row.Name, out var encounter))
            {
                // A new encounter pays for its context; a live one does not allocate one every frame.
                encounter = row.Factory(new EncounterContext
                {
                    Area = area,
                    Instance = runner.Instance,
                    Rng = new(runner.Frames.Rng),
                    Output = new(),
                    Formulas = new(),
                    Combat = new(),
                });
                runtime.Live[row.Name] = encounter;
            }

            viewers ??= CampaignBossHelpers.ActivePlayers(runner);
            now ??= AreaTime(runner);
            foreach (var viewer in viewers)
                await encounter.Bind(viewer);
            await encounter.Step(runner, now.Value);
        }
    }

    /// <summary>The pass body: every viewer is bound to each running encounter before that encounter's one step. A row's
    /// encounter is created on its first pass and reused for the instance's lifetime. Factored out so the fake-encounter
    /// tests prove the order without a live area.</summary>
    internal static async Task RunEncounterRows(
        AreaEncounterRuntime runtime,
        IReadOnlyList<EncounterRegistration> rows,
        IReadOnlyList<Player> viewers,
        Player runner,
        double now,
        Func<EncounterContext> context)
    {
        foreach (var row in rows)
        {
            var encounter = LiveEncounter(runtime, row, context);
            foreach (var viewer in viewers)
                await encounter.Bind(viewer);
            await encounter.Step(runner, now);
        }
    }

    /// <summary>The one live object for <paramref name="row"/> in this runtime; a repeated registration does not replace it.
    /// The context is created when the object is, so it never captures a pass's runner or time.</summary>
    internal static IEncounter LiveEncounter(AreaEncounterRuntime runtime, EncounterRegistration row,
        Func<EncounterContext> context)
    {
        if (runtime.Live.TryGetValue(row.Name, out var encounter)) return encounter;
        encounter = row.Factory(context());
        runtime.Live[row.Name] = encounter;
        return encounter;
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
            await encounter.Leaving(player);
    }

    /// <summary>Stops and forgets every live encounter of one area. Module cleanup calls this before the rule tables are
    /// emptied, so an encounter's own task or state cannot outlive the assembly.</summary>
    internal static void StopEncounters(AreaEncounterRuntime runtime)
    {
        foreach (var encounter in runtime.Live.Values) encounter.Stop();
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
