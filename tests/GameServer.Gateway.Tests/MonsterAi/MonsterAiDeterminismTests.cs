using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Determinism, not base/head parity: the single planner path produces the same swings, moves, chases and
/// boss bars for the same scene. The ability parity corpus separately compares the utility choice with the old
/// heuristic's oracle in <see cref="BossKits.SelectLegacy"/>.</summary>
[Trait("contract", "runtime")]
public sealed class MonsterAiDeterminismTests
{
    [Fact]
    public void Planner_plan_is_stable_for_the_deterministic_scene()
    {
        var first = Plan();
        var second = Plan();

        Assert.Equal(first.Swings, second.Swings);
        Assert.Equal(first.Moves, second.Moves);
        Assert.Equal(first.Chases, second.Chases);
        Assert.Equal(first.BossBars, second.BossBars);
    }

    [Fact]
    public void Planner_rotation_is_stable_with_a_kit_monster()
    {
        var first = PlanKit();
        var second = PlanKit();

        Assert.Equal(first.Swings, second.Swings);
        Assert.Equal(first.Moves, second.Moves);
        Assert.Equal(first.Chases, second.Chases);
    }

    [Fact]
    public void Area_pass_plans_only_the_monsters_the_think_filter_names()
    {
        using var harness = new MonsterAiHarness();
        harness.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee());
        var cadence = new MonsterAiCadence();

        var skipped = Game.MonsterAiPass.Run(harness.Player, cadence, 0, clocked: false, think: static (_, _) => false);
        Assert.Empty(skipped.Swings);
        Assert.Empty(skipped.Chases);
        Assert.Empty(skipped.Moves);

        var thought = Game.MonsterAiPass.Run(harness.Player, cadence, 0, clocked: false, think: static (_, _) => true);
        Assert.Single(thought.Swings);
    }

    static ((uint, int)[] Swings, uint[] Moves, uint[] Chases, uint[] BossBars) Plan()
    {
        using var harness = new MonsterAiHarness();
        harness.AddMonster(0x3000, new PlayerWalk(100, 100, 8), MonsterAiHarness.Melee());
        return Snapshot(harness.Plan(0));
    }

    static ((uint, int)[] Swings, uint[] Moves, uint[] Chases, uint[] BossBars) PlanKit()
    {
        using var harness = new MonsterAiHarness();
        var melee = MonsterAiHarness.Melee(0x4000, 8);
        var special = MonsterAiHarness.Ranged(0x4001, 40);
        var monster = new SpawnedMonster("kit", new PlayerWalk(100, 100, 8), 60, 2, 1000)
        {
            Attack = melee,
            Kit = [new MonsterKitSkill(100, melee, 0), new MonsterKitSkill(200, special, 5)],
            Aggro = true,
            SpawnAnchor = (100, 100),
        };
        harness.Player.Area.Monsters[0x5001] = monster;
        return Snapshot(harness.Plan(1));
    }

    static ((uint, int)[] Swings, uint[] Moves, uint[] Chases, uint[] BossBars) Snapshot(Game.MonsterAiPlan plan) =>
        ([.. plan.Swings.Select(s => (s.Id, s.Action))],
            [.. plan.Moves.Select(m => m.Id)],
            [.. plan.Chases.Select(c => c.Id)],
            [.. plan.BossBars.Select(b => b.Id)]);
}
