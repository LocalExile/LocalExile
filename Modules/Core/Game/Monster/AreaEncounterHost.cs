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

    /// <summary>One authored encounter behind the host table: an optional per-viewer <see cref="Bind"/> and the one
    /// per-area <see cref="Step"/>. The area id and name make the row idempotent across module registrations.</summary>
    internal readonly record struct EncounterBinding(string Area, string Name,
        Func<Player, Task>? Bind, Func<Player, Task> Step);

    // Module-static on purpose: the keys are interned area-id strings and the delegates point into this assembly, so
    // nothing outside the module is retained (unlike the RuleTable keys, which exist for GameArea/Player identity).
    // The assembly unloads with the module and Register rebuilds the rows.
    static readonly Dictionary<string, List<EncounterBinding>> Bindings = new(StringComparer.Ordinal);
    static readonly EncounterBinding[] NoBindings = [];

    /// <summary>Adds or replaces the row for its <c>(Area, Name)</c>. A repeated registration keeps the row's position
    /// so the pass order, which is part of the packet contract, does not change.</summary>
    internal static void BindEncounter(EncounterBinding binding)
    {
        if (!Bindings.TryGetValue(binding.Area, out var rows))
            Bindings[binding.Area] = rows = [];
        int index = rows.FindIndex(row => string.Equals(row.Name, binding.Name, StringComparison.Ordinal));
        if (index >= 0) rows[index] = binding;
        else rows.Add(binding);
    }

    internal static IReadOnlyList<EncounterBinding> BindingsFor(string area) =>
        Bindings.TryGetValue(area, out var rows) ? rows : NoBindings;

    /// <summary>Runs the area's encounters as the runner, as the old per-player tick did: <c>AsPlayer</c> sets the frame
    /// values the sends and the area waits read.</summary>
    static Task RunEncounters(Player runner, PlayerUpdatesState updates) =>
        AsPlayer(runner, updates, () => StepEncounters(runner));

    // Bind first: only genuinely per-player state (blockers, exposures, private entities) belongs there; a record about
    // a shared monster or scene is area-routed by AreaDelta, so it stays in Step. Atlas runs last so it sees any
    // monster change made by an earlier row in this pass.
    static async Task StepEncounters(Player runner)
    {
        var rows = BindingsFor(runner.Layout.Id);
        if (rows.Count > 0)
        {
            var viewers = CampaignBossHelpers.ActivePlayers(runner);
            foreach (var binding in rows)
            {
                if (binding.Bind is { } bind)
                    foreach (var viewer in viewers)
                        await bind(viewer);
                await binding.Step(runner);
            }
        }
        await AtlasBosses.Tick(runner);
    }
}
