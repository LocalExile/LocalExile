using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Executor ownership: one active action per body, task ownership, cancel-once, and observed faults.
/// The brain's own action lifecycle is covered by <see cref="MonsterBrainTests"/>.</summary>
[Trait("contract", "runtime")]
public sealed class IntentExecutorTests
{
    static SpawnedMonster Monster() => new("executor", new PlayerWalk(0, 0, 8), 60, 2, 100);

    static TaskCompletionSource Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task Executor_allows_one_active_action_per_monster()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();

        var running = executor.Start(monster, 1, () => gate.Task);
        Assert.NotNull(running);
        Assert.Null(executor.Start(monster, 2, () => Task.CompletedTask));
        Assert.Equal(1, executor.ActiveCount);
        Assert.True(executor.IsActive(monster));
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Rejected);

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Executor_keeps_equal_ids_in_different_bodies_independent()
    {
        var executor = new IntentExecutor();
        var first = Monster();
        var second = Monster();
        var firstGate = Pending();
        var secondGate = Pending();
        var firstRunning = executor.Start(first, 1, () => firstGate.Task);
        var secondRunning = executor.Start(second, 1, () => secondGate.Task);
        Assert.NotNull(firstRunning);
        Assert.NotNull(secondRunning);

        Assert.Equal(2, executor.ActiveCount);
        Assert.True(executor.CancelOwned(first));
        Assert.True(executor.IsActive(second));

        firstGate.SetResult();
        secondGate.SetResult();
        await firstRunning!;
        await secondRunning!;
    }

    [Fact]
    public async Task Executor_start_owns_the_task_and_releases_the_generation()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();

        var running = executor.Start(monster, 9, () => gate.Task);
        Assert.NotNull(running);
        Assert.Equal(1, executor.PendingCount);
        Assert.True(executor.IsActive(monster));
        Assert.Null(executor.Start(monster, 10, () => Task.CompletedTask));

        gate.SetResult();
        await running!;

        Assert.Equal(0, executor.PendingCount);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Completed);
        Assert.Equal(1, executor.Rejected);
    }

    [Fact]
    public async Task Executor_cancel_owned_is_once()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();
        var running = executor.Start(monster, 5, () => gate.Task);
        Assert.NotNull(running);

        Assert.True(executor.CancelOwned(monster));
        Assert.False(executor.CancelOwned(monster));
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Executor_forget_releases_a_body_that_left_the_area()
    {
        var executor = new IntentExecutor();
        var monster = Monster();
        var gate = Pending();
        var running = executor.Start(monster, 1, () => gate.Task);
        Assert.NotNull(running);

        executor.Forget(monster);

        Assert.False(executor.IsActive(monster));
        Assert.Equal(0, executor.ActiveCount);
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Cancel_monster_action_releases_the_executor_and_the_cadence()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x500, new PlayerWalk(0, 0, 8));
        var cadence = new MonsterAiCadence();
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = Pending();

        cadence.BeginSwing(monster, monster.ActionGeneration);
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);
        Assert.True(cadence.SwingPending(monster));
        Assert.True(executor.IsActive(monster));

        Game.CancelMonsterAction(harness.Player.Area, monster, cadence);

        Assert.False(cadence.SwingPending(monster));
        Assert.False(executor.IsActive(monster));
        Assert.Null(monster.SwingGeneration);
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Knockback_commit_cancels_the_executor_ownership()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x501, new PlayerWalk(10, 10, 8));
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = Pending();
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);
        Assert.True(executor.IsActive(monster));

        Game.KnockbackCommitLocked(monster, (12, 10), 0, harness.Player.Area);

        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Stun_cancels_the_executor_and_the_cadence()
    {
        using var harness = new MonsterAiHarness();
        var monster = new SpawnedMonster("stunned", new PlayerWalk(10, 10, 8), 60, 2, 100)
        {
            HitAnimations = [new HitAnimation(5, 1.0)],
            Hostile = true,
        };
        harness.Player.Area.Monsters[0x503] = monster;
        var executor = Game.ExecutorFor(harness.Player.Area);
        var cadence = Game.RuntimeFor(harness.Player.Area).Cadence;
        var gate = Pending();

        // The marker is registered for the generation the stun creates: only ClearPendingSwing removes it, because
        // SwingPending compares against the current generation and would otherwise read false after the bump.
        cadence.BeginSwing(monster, monster.ActionGeneration + 1);
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);

        var stunned = HitReaction.TryFlinch(monster,
            new StunHit(Damage: 10, Owner: harness.Player, Guaranteed: true), 0, new Random(1));

        Assert.True(stunned);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);
        Assert.False(cadence.SwingPending(monster));

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Ownerless_stun_with_a_live_target_releases_the_executor_and_clears_the_swing_marker()
    {
        using var harness = new MonsterAiHarness();
        var monster = new SpawnedMonster("ownerless-stun", new PlayerWalk(10, 10, 8), 60, 2, 100)
        {
            HitAnimations = [new HitAnimation(5, 1.0)],
            Hostile = true,
            Target = harness.Player,
        };
        harness.Player.Area.Monsters[0x504] = monster;
        var executor = Game.ExecutorFor(harness.Player.Area);
        var cadence = Game.RuntimeFor(harness.Player.Area).Cadence;
        var gate = Pending();

        // The marker is registered for the generation the stun creates: only ClearPendingSwing removes it, because
        // SwingPending compares against the current generation and would otherwise read false after the bump.
        cadence.BeginSwing(monster, monster.ActionGeneration + 1);
        monster.SwingGeneration = monster.ActionGeneration;
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);

        // No Owner: the monster's live target is the only thing that names the area.
        var stunned = HitReaction.TryFlinch(monster, new StunHit(Damage: 10, Guaranteed: true), 0, new Random(1));

        Assert.True(stunned);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);
        Assert.False(cadence.SwingPending(monster));
        Assert.Null(monster.SwingGeneration);

        gate.SetResult();
        await running!;
    }

    [Fact]
    [Trait("contract", "known-gap")]
    public async Task Ownerless_stun_with_no_target_clears_the_swing_marker_but_leaves_the_executor_active_S1_B_HR_01()
    {
        using var harness = new MonsterAiHarness();
        var monster = new SpawnedMonster("ownerless-stun-no-target", new PlayerWalk(10, 10, 8), 60, 2, 100)
        {
            HitAnimations = [new HitAnimation(5, 1.0)],
            Hostile = true,
        };
        harness.Player.Area.Monsters[0x505] = monster;
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = Pending();

        monster.SwingGeneration = monster.ActionGeneration;
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);

        // No Owner and no Target: the stun has no area to resolve the executor by.
        var stunned = HitReaction.TryFlinch(monster, new StunHit(Damage: 10, Guaranteed: true), 0, new Random(1));

        Assert.True(stunned);
        // The marker is always cleared, so the old generation cannot revive a queued swing after the stun.
        Assert.Null(monster.SwingGeneration);
        // Documented residual (S1-B-HR-01): the executor stays owned until its task completes, because
        // Game.CancelMonsterAction needs a GameArea and this monster has neither an owner nor a target to name one.
        Assert.True(executor.IsActive(monster));

        gate.SetResult();
        await running!;
        // Its own completion still releases the generation; the residual is bounded by the in-flight task.
        Assert.False(executor.IsActive(monster));
    }

    [Fact]
    public async Task Death_cleanup_releases_the_executor_ownership()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x502, new PlayerWalk(10, 10, 8));
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = Pending();
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);
        Assert.True(executor.IsActive(monster));

        Game.CleanupDeadMonsterLocked(harness.Player.Area, 0x502, monster);

        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
        await running!;
    }

    [Fact]
    public async Task Executor_observes_a_synchronous_fault_and_releases_the_generation()
    {
        var executor = new IntentExecutor();
        var monster = Monster();

        var running = executor.Start(monster, 7, () => throw new InvalidOperationException("boom"));

        Assert.NotNull(running);
        await running!;
        Assert.True(running!.IsCompletedSuccessfully);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(0, executor.PendingCount);
        Assert.Equal(1, executor.Started);
        Assert.Equal(1, executor.Completed);
    }
}
