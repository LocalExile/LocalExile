using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MonsterIntentsTests
{
    [Fact]
    public void Plan_lists_map_to_intents_in_the_same_order()
    {
        var monster = new SpawnedMonster("intent", new PlayerWalk(100, 100, 8), 60, 2, 100);
        var plan = new Game.MonsterAiPlan();
        plan.Moves.Add((1, monster, 1, (0, 0), (1, 1), "why"));
        plan.Chases.Add((2, monster, 2, (2, 2), (3, 3)));
        plan.Legs.Add((3, monster, 3, (4, 4), (5, 5)));
        plan.MoveLegs.Add((4, monster, 4, (6, 6), (7, 7)));

        var intents = MonsterIntents.FromPlan(plan);

        Assert.Equal(
            [MonsterOrderKind.Move, MonsterOrderKind.Chase, MonsterOrderKind.Leg, MonsterOrderKind.MoveLeg],
            intents.Select(i => i.Kind));
        Assert.Equal([1u, 2u, 3u, 4u], intents.Select(i => i.Id));
        Assert.Equal("why", intents[0].Why);
        Assert.Equal((6, 6), intents[3].From);
        Assert.Equal((7, 7), intents[3].To);
    }
}
