using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Retiring a scripted encounter's monsters releases the executor they owned before the body leaves the area.</summary>
[Trait("contract", "runtime")]
public sealed class RetireMonstersTests
{
    [Fact]
    public async Task Retire_monsters_releases_the_executor_ownership()
    {
        var instance = new InstanceState();
        using var harness = new MonsterAiHarness(instance: instance);
        var monster = harness.AddMonster(0x506, new PlayerWalk(10, 10, 8));
        var executor = Game.ExecutorFor(harness.Player.Area);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = executor.Start(monster, monster.ActionGeneration, () => gate.Task);
        Assert.NotNull(running);
        Assert.True(executor.IsActive(monster));

        await CampaignBossHelpers.RetireMonsters(harness.Player, [0x506]);

        Assert.False(executor.IsActive(monster));
        Assert.Equal(1, executor.Cancelled);

        gate.SetResult();
        await running!;
    }
}
