using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 7 parity: the new planner/target/executor path must not change the plan the old path produces for
/// the same deterministic scene. The test runs with `MonsterAiNextForced` so it does not depend on the process
/// environment.</summary>
public sealed class MonsterAiParityTests
{
    [Fact]
    public void Planner_plan_is_identical_with_the_next_path_off_and_on()
    {
        var off = Plan(next: false);
        var on = Plan(next: true);

        Assert.Equal(off.Swings, on.Swings);
        Assert.Equal(off.Moves, on.Moves);
        Assert.Equal(off.Chases, on.Chases);
        Assert.Equal(off.BossBars, on.BossBars);
    }

    [Fact]
    public void Planner_rotation_is_identical_with_a_kit_monster()
    {
        var off = PlanKit(next: false);
        var on = PlanKit(next: true);

        Assert.Equal(off.Swings, on.Swings);
        Assert.Equal(off.Moves, on.Moves);
        Assert.Equal(off.Chases, on.Chases);
    }

    static ((uint, int)[] Swings, uint[] Moves, uint[] Chases, uint[] BossBars) Plan(bool next)
    {
        using var harness = new MonsterAiHarness();
        harness.AddMonster(0x3000, new PlayerWalk(100, 100, 8), MonsterAiHarness.Melee());
        bool previous = Game.MonsterAiNextForced;
        try
        {
            Game.MonsterAiNextForced = next;
            var plan = harness.Plan(0);
            return Snapshot(plan);
        }
        finally { Game.MonsterAiNextForced = previous; }
    }

    static ((uint, int)[] Swings, uint[] Moves, uint[] Chases, uint[] BossBars) PlanKit(bool next)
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
        bool previous = Game.MonsterAiNextForced;
        try
        {
            Game.MonsterAiNextForced = next;
            var plan = harness.Plan(1);
            return Snapshot(plan);
        }
        finally { Game.MonsterAiNextForced = previous; }
    }

    static ((uint, int)[] Swings, uint[] Moves, uint[] Chases, uint[] BossBars) Snapshot(Game.MonsterAiPlan plan) =>
        ([.. plan.Swings.Select(s => (s.Id, s.Action))],
            [.. plan.Moves.Select(m => m.Id)],
            [.. plan.Chases.Select(c => c.Id)],
            [.. plan.BossBars.Select(b => b.Id)]);
}
