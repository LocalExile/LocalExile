using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>The production "chance to Knock Back on Hit" path, not only the commit helper: the pushed body must release
/// the executor and the cadence marker the interrupted swing owned.</summary>
[Trait("contract", "runtime")]
public sealed class KnockbackExecutorTests
{
    [Fact]
    public async Task Knockback_on_hit_releases_the_executor_and_the_cadence()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x504, new PlayerWalk(12, 10, 8));
        var executor = Game.ExecutorFor(harness.Player.Area);
        var cadence = Game.RuntimeFor(harness.Player.Area).Cadence;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int generation = monster.ActionGeneration;
        // The marker is registered for the generation the knockback creates: only ClearPendingSwing removes it, because
        // SwingPending compares against the current generation and would otherwise read false after the bump.
        cadence.BeginSwing(monster, generation + 1);
        var running = executor.Start(monster, generation, () => gate.Task);
        Assert.NotNull(running);

        bool knocked = Game.KnockbackOnHitLocked(harness.Player, monster, new Dictionary<uint, int>(), null, 0,
            new Random(1), guaranteed: true);

        Assert.True(knocked);
        Assert.Equal(generation + 1, monster.ActionGeneration);
        Assert.NotNull(monster.KnockbackPending);
        Assert.False(executor.IsActive(monster));
        Assert.False(cadence.SwingPending(monster));

        gate.SetResult();
        await running!;
    }
}
