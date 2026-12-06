namespace GameServer.Gateway.Tests;

/// <summary>Stage 5 ownership: one stored King fight per actor id, and a module unload cancels it instead of leaking it.</summary>
public sealed class KingFightHostTests
{
    [Fact]
    public async Task A_second_start_for_a_running_actor_is_rejected_and_a_finished_one_is_replaced()
    {
        var host = new KingInMists.FightHost();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = host.TryStart(7, _ => gate.Task);
        Assert.NotNull(first);

        Assert.Null(host.TryStart(7, _ => Task.CompletedTask));
        Assert.Equal(1, host.Count);

        gate.SetResult();
        await first!;
        Assert.Equal(0, host.Count);
        Assert.NotNull(host.TryStart(7, _ => Task.CompletedTask));
    }

    [Fact]
    public async Task A_synchronous_fault_is_observed_and_releases_the_actor()
    {
        var host = new KingInMists.FightHost();

        var task = host.TryStart(9, _ => throw new InvalidOperationException("boom"));

        Assert.NotNull(task);
        await task!;
        Assert.Equal(0, host.Count);
        Assert.NotNull(host.TryStart(9, _ => Task.CompletedTask));
    }

    [Fact]
    public async Task Stop_cancels_the_running_fight_and_clears_the_host()
    {
        var host = new KingInMists.FightHost();
        CancellationToken token = default;
        var running = host.TryStart(3, stopping =>
        {
            token = stopping;
            return Task.Delay(Timeout.Infinite, stopping);
        });
        Assert.NotNull(running);

        host.Stop();

        // The host observes the cancellation, so the task finishes without an unobserved exception.
        await running!;
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(0, host.Count);
    }
}
