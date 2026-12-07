using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Rampage's <c>AlwaysStun</c> is a real stun that bypasses <see cref="HitReaction.TryFlinch"/>: it must release
/// the executor and cadence ownership just as the ordinary stun path does.</summary>
[Trait("contract", "runtime")]
public sealed class RampageStunTests
{
    [Fact]
    public async Task Rampage_stun_releases_the_executor_and_the_cadence()
    {
        using var harness = new MonsterAiHarness();
        var monster = harness.AddMonster(0x505, new PlayerWalk(10, 10, 8));
        var executor = Game.ExecutorFor(harness.Player.Area);
        var cadence = Game.RuntimeFor(harness.Player.Area).Cadence;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int generation = monster.ActionGeneration;
        cadence.BeginSwing(monster, generation + 1);
        var running = executor.Start(monster, generation, () => gate.Task);
        Assert.NotNull(running);

        var own = new RampageCatalog.SkillLevel(0, 0, 1,
            new Dictionary<uint, int> { [Stat.AlwaysStun] = 1 }, new Dictionary<uint, int>(), default, default);
        var stun = Game.RampageStatusLocked(harness.Player, 0x505, monster, own, 0);

        Assert.NotNull(stun);
        Assert.Equal(generation + 1, monster.ActionGeneration);
        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);
        Assert.False(cadence.SwingPending(monster));

        gate.SetResult();
        await running!;
    }
}
