using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Observable planner behavior: notice range, melee swing, ranged LOS, flinch and kit cooldown. These are
/// stable runtime outputs, not a temporary freeze of a boss implementation.</summary>
[Trait("contract", "runtime")]
public sealed class MonsterAiPlannerBehaviorTests
{
    [Fact]
    public void A_monster_notices_the_player_inside_its_notice_range_and_ignores_one_outside_it()
    {
        using var h = new MonsterAiHarness();
        var near = h.AddMonster(0x3000, new PlayerWalk(159, 100, 8), MonsterAiHarness.Melee(),
            aggroRange: 60, aggroed: false);
        var far = h.AddMonster(0x3001, new PlayerWalk(161, 100, 8), MonsterAiHarness.Melee(),
            aggroRange: 60, aggroed: false);

        h.Plan(0);

        Assert.True(near.Aggro);
        Assert.False(far.Aggro);
    }

    [Fact]
    public void A_melee_monster_in_reach_orders_one_swing()
    {
        using var h = new MonsterAiHarness();
        var monster = h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee(range: 8));

        var plan = h.Plan(0);

        var swing = Assert.Single(plan.Swings);
        Assert.Equal(0x3000u, swing.Id);
        Assert.Equal(monster.ActionGeneration, swing.Action);
    }

    [Fact]
    public void A_ranged_monster_does_not_shoot_through_a_closed_sight_line()
    {
        bool open = false;
        var layout = new AreaLayout(1, "monster-ai-sight", 300, 300, 100, 100, (_, _) => true, [])
        {
            Sight = (x, y) => x == 105 && y == 100 && !open ? 0 : 1,
        };
        using (var blocked = new MonsterAiHarness(layout: layout))
        {
            blocked.AddMonster(0x3000, new PlayerWalk(110, 100, 8), MonsterAiHarness.Ranged(range: 30));
            Assert.Empty(blocked.Plan(0).Swings);
        }

        open = true;
        using var clear = new MonsterAiHarness(layout: layout);
        clear.AddMonster(0x3000, new PlayerWalk(110, 100, 8), MonsterAiHarness.Ranged(range: 30));
        Assert.Single(clear.Plan(0).Swings);
    }

    [Fact]
    public void A_flinch_holds_the_next_action_until_it_ends()
    {
        using var h = new MonsterAiHarness();
        var monster = h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee());
        monster.FlinchUntil = 1.0;
        var cadence = new MonsterAiCadence();

        Assert.Empty(h.Plan(0.5, cadence).Swings);
        Assert.Single(h.Plan(1.0, cadence).Swings);
    }

    [Fact]
    public void Boss_kit_selection_skips_a_special_on_cooldown()
    {
        var melee = MonsterAiHarness.Melee(range: 8);
        var special = MonsterAiHarness.Melee(skillId: 0x4001, range: 30) with { Spell = true };
        var monster = new SpawnedMonster("kit", new PlayerWalk(100, 100, 8), aggroRange: 60, stopRange: 2, maxLife: 1000)
        {
            Attack = melee,
            Kit = [new MonsterKitSkill(100, melee, 0), new MonsterKitSkill(200, special, 5)],
            KitReadyAt = { [200] = 10 },
        };

        var chosen = BossKits.Choose(monster, now: 1, distance: 5);

        Assert.NotNull(chosen);
        Assert.Equal(melee.SkillId, chosen!.SkillId);
    }
}
