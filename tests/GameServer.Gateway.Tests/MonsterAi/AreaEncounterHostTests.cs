namespace GameServer.Gateway.Tests;

/// <summary>Stage 1 host ownership and the Stage 6 encounter contract: one pass at a time per area, one live encounter
/// per <c>(area, name)</c>, every viewer bound before the single step, and a stop on cleanup.</summary>
[Trait("contract", "runtime")]
public sealed class AreaEncounterHostTests
{
    [Fact]
    public async Task Host_skips_a_second_pass_while_the_first_runs()
    {
        var host = new Game.AreaEncounterRuntime();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool skippedRan = false;

        Assert.True(host.Pass.TryStart(() => gate.Task));
        Assert.True(host.Pass.Busy);
        Assert.False(host.Pass.TryStart(() => { skippedRan = true; return Task.CompletedTask; }));
        Assert.False(skippedRan);
        Assert.Equal(1, host.Pass.Passes);
        Assert.Equal(1, host.Pass.Skipped);

        gate.SetResult();
        await host.Pass.Current;

        Assert.False(host.Pass.Busy);
        Assert.True(host.Pass.TryStart(() => Task.CompletedTask));
        await host.Pass.Current;
        Assert.Equal(2, host.Pass.Passes);
    }

    [Fact]
    public async Task Bind_runs_for_each_viewer_before_one_step()
    {
        var runtime = new Game.AreaEncounterRuntime();
        var area = new GameArea(1);
        var first = NewPlayer(1);
        var second = NewPlayer(2);
        var fake = new FakeEncounter();
        var rows = new[] { new EncounterRegistration("test", "fake", _ => fake) };

        await RunRows(runtime, area, rows, [first, second], first, now: 0);

        Assert.Equal(["bind:1", "bind:2", "step"], fake.Calls);
    }

    [Fact]
    public async Task Register_replaces_the_factory_in_place_and_reuses_one_instance()
    {
        string area = $"test-encounter-{Guid.NewGuid():N}";
        var gameArea = new GameArea(1);
        var player = NewPlayer(3);
        var firstFactory = new FakeEncounter();
        var replacement = new FakeEncounter();
        var other = new FakeEncounter();

        Game.RegisterEncounter(new(area, "row", _ => firstFactory));
        Game.RegisterEncounter(new(area, "other", _ => other));
        Game.RegisterEncounter(new(area, "row", _ => replacement));

        var rows = Game.RegistrationsFor(area);
        Assert.Equal(2, rows.Count);
        Assert.Equal("row", rows[0].Name);
        Assert.Equal("other", rows[1].Name);

        var runtime = new Game.AreaEncounterRuntime();
        await RunRows(runtime, gameArea, rows, [player], player, now: 0);
        await RunRows(runtime, gameArea, rows, [player], player, now: 0);

        Assert.Empty(firstFactory.Calls);
        Assert.Equal(["bind:3", "step", "bind:3", "step"], replacement.Calls);
        Assert.Equal(2, runtime.Live.Count);
    }

    [Fact]
    public async Task StepRows_creates_the_context_once_for_a_live_encounter()
    {
        var area = new GameArea(1);
        var player = NewPlayer(5);
        var fake = new FakeEncounter();
        int contexts = 0;
        var rows = new[] { new EncounterRegistration("test", "fake", _ =>
        {
            contexts++;
            return fake;
        }) };

        // No attached frames, so StepRows binds no viewers; the point is that its production loop asks for the context
        // once and the live object is reused on the second frame.
        await Game.StepRows(area, player, rows);
        await Game.StepRows(area, player, rows);

        Assert.Equal(1, contexts);
        Assert.Equal(["step", "step"], fake.Calls);
    }

    [Fact]
    public async Task Cleanup_stops_each_live_encounter_once_and_clears_the_store()
    {
        var runtime = new Game.AreaEncounterRuntime();
        var area = new GameArea(1);
        var player = NewPlayer(4);
        var fake = new FakeEncounter();
        var rows = new[] { new EncounterRegistration("test", "fake", _ => fake) };

        await RunRows(runtime, area, rows, [player], player, now: 0);
        Game.StopEncounters(runtime);

        Assert.Equal(["bind:4", "step", "stop"], fake.Calls);
        Assert.Empty(runtime.Live);
    }

    [Fact]
    public async Task Leaving_isolates_a_throwing_encounter_and_reaches_the_next()
    {
        var player = NewPlayer(6);
        var area = player.Frames.World(player);
        var throwing = new FakeEncounter(throwLeaving: true);
        var second = new FakeEncounter();
        var rows = new[]
        {
            new EncounterRegistration("test", "throwing", _ => throwing),
            new EncounterRegistration("test", "second", _ => second),
        };

        await Game.StepRows(area, player, rows);
        await Game.EncounterLeaving(player);

        Assert.Equal(["step", "leaving:6"], throwing.Calls);
        Assert.Equal(["step", "leaving:6"], second.Calls);
    }

    [Fact]
    public void Stop_isolates_a_throwing_encounter_and_always_clears_the_store()
    {
        var runtime = new Game.AreaEncounterRuntime();
        var throwing = new FakeEncounter(throwStop: true);
        var second = new FakeEncounter();
        runtime.Live["throwing"] = throwing;
        runtime.Live["second"] = second;

        Game.StopEncounters(runtime);

        Assert.Equal(["stop"], throwing.Calls);
        Assert.Equal(["stop"], second.Calls);
        Assert.Empty(runtime.Live);
    }

    [Fact]
    public async Task Leaving_reaches_every_live_encounter_and_repeats_without_a_fault()
    {
        var player = NewPlayer(7);
        var area = player.Frames.World(player);
        var first = new FakeEncounter();
        var second = new FakeEncounter();
        var rows = new[]
        {
            new EncounterRegistration("test", "first", _ => first),
            new EncounterRegistration("test", "second", _ => second),
        };

        await Game.StepRows(area, player, rows);
        await Game.EncounterLeaving(player);
        await Game.EncounterLeaving(player);

        Assert.Equal(["step", "leaving:7", "leaving:7"], first.Calls);
        Assert.Equal(["step", "leaving:7", "leaving:7"], second.Calls);
    }

    static async Task RunRows(Game.AreaEncounterRuntime runtime, GameArea area,
        IReadOnlyList<EncounterRegistration> rows, IReadOnlyList<Player> viewers, Player runner, double now)
    {
        foreach (var row in rows)
        {
            var encounter = Game.LiveEncounter(runtime, row, area, runner);
            foreach (var viewer in viewers)
                await encounter.Bind(viewer);
            await encounter.Step(runner, now);
        }
    }

    static Player NewPlayer(uint id) =>
        new(new(1, "encounter-host", 100, 100, 10, 10, null, []), 1, 1) { Id = id };

    sealed class FakeEncounter(bool throwLeaving = false, bool throwStop = false) : IEncounter
    {
        public readonly List<string> Calls = [];

        public Task Bind(Player viewer) { Calls.Add($"bind:{viewer.Id}"); return Task.CompletedTask; }
        public Task Step(Player runner, double now) { Calls.Add("step"); return Task.CompletedTask; }

        public Task Leaving(Player player)
        {
            Calls.Add($"leaving:{player.Id}");
            return throwLeaving ? Task.FromException(new InvalidOperationException("leaving failed")) : Task.CompletedTask;
        }

        public void Stop()
        {
            Calls.Add("stop");
            if (throwStop) throw new InvalidOperationException("stop failed");
        }
    }
}
