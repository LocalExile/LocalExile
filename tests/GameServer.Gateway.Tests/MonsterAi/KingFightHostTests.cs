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
    public async Task A_concurrent_start_is_rejected_while_the_first_run_has_not_assigned_its_task()
    {
        var host = new KingInMists.FightHost();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;

        // The first run blocks inside TryStart, before the old code assigned the entry's task, so the second call lands
        // in the window the admission flag closes. Task.Run keeps the test thread free for that call.
        var firstCall = Task.Run<Task?>(() => host.TryStart(7, _ =>
        {
            if (Interlocked.Increment(ref runs) == 1)
            {
                started.SetResult();
                release.Task.GetAwaiter().GetResult();
            }
            return Task.CompletedTask;
        }));
        await started.Task;

        var second = host.TryStart(7, _ =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        });
        release.SetResult();
        var first = await firstCall;
        Assert.NotNull(first);
        await first!;

        Assert.Null(second);
        Assert.Equal(1, runs);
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
