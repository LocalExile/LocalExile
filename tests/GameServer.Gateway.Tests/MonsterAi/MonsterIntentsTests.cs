using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Trait("contract", "runtime")]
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

    [Fact]
    public void Plan_prelude_maps_ailments_then_ended_actions()
    {
        var plan = new Game.MonsterAiPlan();
        plan.Ailments.Add(([1, 2], "ailment"));
        plan.EndedActions.Add(7);

        var intents = MonsterIntents.PreludeFromPlan(plan);

        Assert.Equal([MonsterActionIntentKind.Ailment, MonsterActionIntentKind.EndAction], intents.Select(i => i.Kind));
        Assert.Equal([1, 2], intents[0].Packet);
        Assert.Equal("ailment", intents[0].Log);
        Assert.Equal(7u, intents[1].Id);
    }

    [Fact]
    public void Plan_actions_map_to_action_intents_in_execution_order()
    {
        var monster = new SpawnedMonster("action", new PlayerWalk(100, 100, 8), 60, 2, 100);
        var minion = new PlayerMinions.Attack(1, monster, (0, 0), 2, monster, (1, 1), 0.5);
        var plan = new Game.MonsterAiPlan();
        plan.BossBars.Add((1, monster));
        plan.Swings.Add((2, monster, 3));
        plan.ArrivedSwings.Add((4, monster, 5, 1.5));
        plan.MinionSwings.Add(minion);
        plan.WeaponSwings.Add((6, monster, 7, 8, monster));
        plan.DecoySwings.Add((9, monster, 10, null!));

        var intents = MonsterIntents.ActionsFromPlan(plan);

        Assert.Equal(
            [
                MonsterActionIntentKind.BossBar, MonsterActionIntentKind.Swing, MonsterActionIntentKind.ArrivedSwing,
                MonsterActionIntentKind.MinionSwing, MonsterActionIntentKind.WeaponSwing, MonsterActionIntentKind.DecoySwing,
            ],
            intents.Select(i => i.Kind));
        Assert.Equal([1u, 2u, 4u, 0u, 6u, 9u], intents.Select(i => i.Id));
        Assert.Equal(1.5, intents[2].BegunAt);
        Assert.Same(minion, intents[3].Minion);
        Assert.Equal(8u, intents[4].Target);
        Assert.Same(monster, intents[4].Weapon);
    }
}
