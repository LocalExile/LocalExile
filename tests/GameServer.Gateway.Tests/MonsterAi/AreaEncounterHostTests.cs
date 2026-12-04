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
}
