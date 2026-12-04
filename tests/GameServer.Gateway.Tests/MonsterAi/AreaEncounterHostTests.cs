namespace GameServer.Gateway.Tests;

/// <summary>Stage 1 host ownership: one encounter pass at a time per area, with no queued overlap.</summary>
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
    public async Task Bindings_replace_the_same_area_and_name_in_place()
    {
        string area = $"test-bind-{Guid.NewGuid():N}";
        int first = 0, replacement = 0;

        Game.BindEncounter(new(area, "row", null, _ => { first++; return Task.CompletedTask; }));
        Game.BindEncounter(new(area, "other", null, _ => Task.CompletedTask));
        Game.BindEncounter(new(area, "row", null, _ => { replacement++; return Task.CompletedTask; }));

        var rows = Game.BindingsFor(area);
        Assert.Equal(2, rows.Count);
        Assert.Equal("row", rows[0].Name);
        Assert.Equal("other", rows[1].Name);

        await rows[0].Step(null!);
        Assert.Equal(0, first);
        Assert.Equal(1, replacement);
    }

    [Fact]
    public void BindingsFor_returns_only_that_areas_rows()
    {
        string first = $"test-bind-a-{Guid.NewGuid():N}";
        string second = $"test-bind-b-{Guid.NewGuid():N}";

        Game.BindEncounter(new(first, "one", null, _ => Task.CompletedTask));
        Game.BindEncounter(new(second, "two", null, _ => Task.CompletedTask));

        var rows = Game.BindingsFor(first);
        Assert.Single(rows);
        Assert.Equal("one", rows[0].Name);
        Assert.Empty(Game.BindingsFor($"test-bind-none-{Guid.NewGuid():N}"));
    }
}
