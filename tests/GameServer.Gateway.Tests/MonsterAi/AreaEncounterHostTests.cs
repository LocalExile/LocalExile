namespace GameServer.Gateway.Tests;

/// <summary>Stage 1 host ownership and the Stage 6 encounter contract: one pass at a time per area, one live encounter
/// per <c>(area, name)</c>, every viewer bound before the single step, and a stop on cleanup.</summary>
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
        var first = NewPlayer(1);
        var second = NewPlayer(2);
        var fake = new FakeEncounter();
        var rows = new[] { new EncounterRegistration("test", "fake", _ => fake) };

        await Game.RunEncounterRows(runtime, rows, [first, second], first, now: 0, context: () => null!);

        Assert.Equal(["bind:1", "bind:2", "step"], fake.Calls);
    }

    [Fact]
    public async Task Register_replaces_the_factory_in_place_and_reuses_one_instance()
    {
        string area = $"test-encounter-{Guid.NewGuid():N}";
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
        await Game.RunEncounterRows(runtime, rows, [player], player, now: 0, context: () => null!);
        await Game.RunEncounterRows(runtime, rows, [player], player, now: 0, context: () => null!);

        Assert.Empty(firstFactory.Calls);
        Assert.Equal(["bind:3", "step", "bind:3", "step"], replacement.Calls);
        Assert.Equal(2, runtime.Live.Count);
    }

    [Fact]
    public async Task Context_is_created_once_for_a_live_encounter_across_two_frames()
    {
        var runtime = new Game.AreaEncounterRuntime();
        var player = NewPlayer(5);
        var fake = new FakeEncounter();
        var rows = new[] { new EncounterRegistration("test", "fake", _ => fake) };
        int contexts = 0;

        await Game.RunEncounterRows(runtime, rows, [player], player, now: 0, context: () =>
        {
            contexts++;
            return null!;
        });
        await Game.RunEncounterRows(runtime, rows, [player], player, now: 1, context: () =>
        {
            contexts++;
            return null!;
        });

        Assert.Equal(1, contexts);
        Assert.Equal(["bind:5", "step", "bind:5", "step"], fake.Calls);
    }

    [Fact]
    public async Task Cleanup_stops_each_live_encounter_once_and_clears_the_store()
    {
        var runtime = new Game.AreaEncounterRuntime();
        var player = NewPlayer(4);
        var fake = new FakeEncounter();
        var rows = new[] { new EncounterRegistration("test", "fake", _ => fake) };

        await Game.RunEncounterRows(runtime, rows, [player], player, now: 0, context: () => null!);
        Game.StopEncounters(runtime);

        Assert.Equal(["bind:4", "step", "stop"], fake.Calls);
        Assert.Empty(runtime.Live);
    }

    static Player NewPlayer(uint id) =>
        new(new(1, "encounter-host", 100, 100, 10, 10, null, []), 1, 1) { Id = id };

    sealed class FakeEncounter : IEncounter
    {
        public readonly List<string> Calls = [];

        public Task Bind(Player viewer) { Calls.Add($"bind:{viewer.Id}"); return Task.CompletedTask; }
        public Task Step(Player runner, double now) { Calls.Add("step"); return Task.CompletedTask; }
        public Task Leaving(Player player) { Calls.Add($"leaving:{player.Id}"); return Task.CompletedTask; }
        public void Stop() => Calls.Add("stop");
    }
}
