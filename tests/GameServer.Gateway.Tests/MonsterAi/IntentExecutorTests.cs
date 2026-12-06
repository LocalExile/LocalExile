using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Executor ownership: one active action per body, task ownership, cancel-once, and no unobserved
/// faults. The brain's own action lifecycle is covered by <see cref="MonsterBrainTests"/>.</summary>
public sealed class IntentExecutorTests
{
    static SpawnedMonster Monster() => new("executor", new PlayerWalk(0, 0, 8), 60, 2, 100);

    static TaskCompletionSource Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public void Executor_allows_one_active_action_per_monster()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();

        Assert.True(executor.Start(monster, 1, () => gate.Task));
        Assert.False(executor.Start(monster, 2, () => Task.CompletedTask));
        Assert.Equal(1, executor.ActiveCount);
        Assert.True(executor.IsActive(monster));
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Rejected);

        gate.SetResult();
    }

    [Fact]
    public void Executor_keeps_equal_ids_in_different_bodies_independent()
    {
        var executor = new IntentExecutor();
        var first = Monster();
        var second = Monster();
        var firstGate = Pending();
        var secondGate = Pending();
        Assert.True(executor.Start(first, 1, () => firstGate.Task));
        Assert.True(executor.Start(second, 1, () => secondGate.Task));

        Assert.Equal(2, executor.ActiveCount);
        Assert.True(executor.CancelOwned(first));
        Assert.True(executor.IsActive(second));

        firstGate.SetResult();
        secondGate.SetResult();
    }

    [Fact]
    public async Task Executor_start_owns_the_task_and_releases_the_generation()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();

        Assert.True(executor.Start(monster, 9, () => gate.Task));
        Assert.Equal(1, executor.PendingCount);
        Assert.True(executor.IsActive(monster));
        Assert.False(executor.Start(monster, 10, () => Task.CompletedTask));

        gate.SetResult();
        for (int i = 0; i < 1000 && executor.PendingCount != 0; i++) await Task.Yield();

        Assert.Equal(0, executor.PendingCount);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Completed);
        Assert.Equal(1, executor.Rejected);
    }

    [Fact]
    public void Executor_cancel_owned_is_once()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();
        Assert.True(executor.Start(monster, 5, () => gate.Task));

        Assert.True(executor.CancelOwned(monster));
        Assert.False(executor.CancelOwned(monster));
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
    }

    [Fact]
    public void Executor_forget_releases_a_body_that_left_the_area()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();
        Assert.True(executor.Start(monster, 1, () => gate.Task));

        executor.Forget(monster);

        Assert.False(executor.IsActive(monster));
        Assert.Equal(0, executor.ActiveCount);
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
    }

    [Fact]
    public void Cancel_monster_action_releases_the_executor_and_the_cadence()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x500, new PlayerWalk(0, 0, 8));
        var cadence = new MonsterAiCadence();
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = Pending();

        cadence.BeginSwing(monster, monster.ActionGeneration);
        Assert.True(executor.Start(monster, monster.ActionGeneration, () => gate.Task));
        Assert.True(cadence.SwingPending(monster));
        Assert.True(executor.IsActive(monster));

        Game.CancelMonsterAction(harness.Player.Area, monster, cadence);

        Assert.False(cadence.SwingPending(monster));
        Assert.False(executor.IsActive(monster));
        Assert.Null(monster.SwingGeneration);
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
    }

    [Fact]
    public void Executor_observes_a_synchronous_fault_and_releases_the_generation()
    {
        var executor = new IntentExecutor();
        var monster = Monster();

        Assert.True(executor.Start(monster, 7, () => throw new InvalidOperationException("boom")));

        Assert.False(executor.IsActive(monster));
        Assert.Equal(0, executor.PendingCount);
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Completed);
    }
}
