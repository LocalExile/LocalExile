using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 7 executor ownership: one active action per body, contact once, cancel once, and no contact after
/// cancel.</summary>
public sealed class IntentExecutorTests
{
    static SpawnedMonster Monster() => new("executor", new PlayerWalk(0, 0, 8), 60, 2, 100);

    static bool Begin(IntentExecutor executor, SpawnedMonster monster, MonsterBrain brain, double now = 0) =>
        executor.TryBegin(monster, brain, 1234, 1, now, seconds: 1, contactFraction: 0.5, out _, out _);

    [Fact]
    public void Executor_allows_one_active_action_per_monster()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var brain = new MonsterBrain();

        Assert.True(Begin(executor, monster, brain));
        Assert.False(Begin(executor, monster, brain, now: 0.1));
        Assert.Equal(1, executor.ActiveCount);
        Assert.True(executor.IsActive(monster));
    }

    [Fact]
    public void Executor_keeps_equal_ids_in_different_bodies_independent()
    {
        var executor = new IntentExecutor();
        var first = Monster();
        var second = Monster();
        var firstBrain = new MonsterBrain();
        var secondBrain = new MonsterBrain();
        Assert.True(Begin(executor, first, firstBrain));
        Assert.True(Begin(executor, second, secondBrain));

        Assert.Equal(2, executor.ActiveCount);
        Assert.True(executor.TryCancel(first, firstBrain, 0.2));
        Assert.True(executor.IsActive(second));
    }

    [Fact]
    public void Executor_accepts_contact_once()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, monster, brain));

        Assert.True(executor.TryContact(monster, brain, out var contact));
        Assert.Equal(MonsterActionPhase.Contact, contact!.Phase);
        Assert.False(executor.TryContact(monster, brain, out _));
    }

    [Fact]
    public void Executor_cancel_is_once_and_prevents_contact()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, monster, brain));

        Assert.True(executor.TryCancel(monster, brain, now: 0.2));
        Assert.False(executor.TryCancel(monster, brain, now: 0.2));
        Assert.False(executor.TryContact(monster, brain, out _));
        Assert.Equal(0, executor.ActiveCount);
    }

    [Fact]
    public void Executor_complete_releases_the_slot()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, monster, brain));

        Assert.True(executor.TryComplete(monster, brain, now: 1.0));
        Assert.False(executor.IsActive(monster));
        Assert.True(Begin(executor, monster, brain, now: 1.0));
    }

    [Fact]
    public void Executor_rejects_a_stale_contact_after_a_new_action_reuses_the_monster()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var brain = new MonsterBrain();
        Assert.True(Begin(executor, monster, brain));
        Assert.True(executor.TryCancel(monster, brain, 0.2));
        Assert.True(Begin(executor, monster, brain, now: 0.3));

        Assert.True(executor.TryContact(monster, brain, out var contact));
        Assert.Equal(2, contact!.Id);
    }

    [Fact]
    public async Task Executor_start_owns_the_task_and_releases_the_generation()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(executor.Start(monster, 9, () => gate.Task));
        Assert.Equal(1, executor.PendingCount);
        Assert.True(executor.IsActive(monster));
        Assert.False(executor.Start(monster, 10, () => Task.CompletedTask));

        gate.SetResult(true);
        await executor.PendingTasks();

        Assert.Equal(0, executor.PendingCount);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Completed);
        Assert.Equal(1, executor.Rejected);
    }

    [Fact]
    public void Executor_generation_guard_rejects_duplicates_and_stale_completion()
    {
        var executor = new IntentExecutor();
        var monster = Monster();

        Assert.True(executor.TryBeginGeneration(monster, 3, out _));
        Assert.False(executor.TryBeginGeneration(monster, 4, out _));
        Assert.False(executor.TryCompleteGeneration(monster, 4));
        Assert.True(executor.TryCompleteGeneration(monster, 3));
        Assert.False(executor.IsActive(monster));
    }

    [Fact]
    public void Executor_cancel_owned_is_once()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        Assert.True(executor.TryBeginGeneration(monster, 5, out _));

        Assert.True(executor.CancelOwned(monster));
        Assert.False(executor.CancelOwned(monster));
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);
    }

    [Fact]
    public void Executor_forget_releases_a_body_that_left_the_area()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        Assert.True(Begin(executor, monster, new MonsterBrain()));
        executor.Forget(monster);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(0, executor.ActiveCount);
    }

    [Fact]
    public void Cancel_monster_action_releases_the_executor_and_the_cadence()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x500, new PlayerWalk(0, 0, 8));
        var cadence = new MonsterAiCadence();
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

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
