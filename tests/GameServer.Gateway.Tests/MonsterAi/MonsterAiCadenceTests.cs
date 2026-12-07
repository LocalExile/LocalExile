using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>S23: Base keeps the legacy per-player chase clock inside the area's one cadence, so a co-op target handoff
/// gives the new owner a fresh deadline; Budgeted keeps one area-wide clock.</summary>
[Trait("contract", "runtime")]
public sealed class MonsterAiCadenceTests
{
    static Player Owner(uint id) =>
        new(new AreaLayout(1, "cadence", 100, 100, 10, 10, (_, _) => true, []), 1, 1) { Id = id };

    static SpawnedMonster Monster() => new("cadence", new PlayerWalk(0, 0, 8), 60, 2, 100);

    [Fact]
    public void Base_owner_b_gets_a_fresh_chase_deadline_after_owner_a_chases()
    {
        var cadence = new MonsterAiCadence(AiTimingOptions.Base);
        var monster = Monster();
        var first = Owner(1);
        var second = Owner(2);

        cadence.Paths.Begin();
        try
        {
            // Owner A's chase sets A's deadline only.
            Assert.True(cadence.TryChase(monster, (10, 10), 0, first));
            Assert.False(cadence.TryChase(monster, (10, 10), 0.05, first));
            // The handoff at 0.05 is the new owner's first chase: a fresh deadline, like the legacy per-player loop.
            Assert.True(cadence.TryChase(monster, (10, 10), 0.05, second));

            Assert.True(cadence.TryChase(monster, (10, 10), 0.1, first));
            Assert.False(cadence.TryChase(monster, (10, 10), 0.14, second));
            Assert.True(cadence.TryChase(monster, (10, 10), 0.15, second));
        }
        finally { cadence.Paths.End(); }
    }

    [Fact]
    public void Budgeted_owner_b_is_still_blocked_by_the_shared_area_deadline()
    {
        // The parameterless constructor is the test/legacy default: Budgeted admissions and the area-wide clock.
        var cadence = new MonsterAiCadence();
        var monster = Monster();
        var first = Owner(1);
        var second = Owner(2);

        cadence.Paths.Begin();
        try
        {
            Assert.True(cadence.TryChase(monster, (10, 10), 0, first));
            Assert.False(cadence.TryChase(monster, (10, 10), 0.05, second));
            Assert.True(cadence.TryChase(monster, (10, 10), 0.1, second));
        }
        finally { cadence.Paths.End(); }
    }

    [Fact]
    public void Base_plan_pass_hands_the_chase_clock_to_the_new_owner()
    {
        using var harness = new MonsterAiHarness(instance: new InstanceState());
        var incumbent = harness.Player;
        var peer = new Player(harness.Layout, 1, 1)
        {
            Id = 0x1001,
            Pools = new(1, 1000, 100, 2, 0),
            PlayerLife = 500,
            Connection = { PlayerSent = true },
            Character = { Name = "peer" },
            Instance = incumbent.Instance,
        };
        incumbent.Instance.AddPlayer(peer);
        try
        {
            var monster = harness.AddMonster(0x3000, new PlayerWalk(180, 100, 8), MonsterAiHarness.Melee(),
                aggroRange: 200);
            monster.Target = incumbent;
            var cadence = new MonsterAiCadence(AiTimingOptions.Base);

            var first = Game.PlanMonsterAi(incumbent, cadence, 0);
            Assert.NotEmpty(first.Legs.Concat(first.Chases));
            // The co-op handoff: the new owner's first pass must not be blocked by the old owner's chase deadline.
            peer.Walk.Teleport(175, 100, 0.033);
            var second = Game.PlanMonsterAi(peer, cadence, 0.05);
            Assert.Same(peer, monster.Target);
            Assert.NotEmpty(second.Chases);
        }
        finally { peer.Closed = true; }
    }

    [Fact]
    public void Base_attack_chase_and_overdue_follow_the_owner_clock()
    {
        var cadence = new MonsterAiCadence(AiTimingOptions.Base);
        var monster = Monster();
        var first = Owner(1);
        var second = Owner(2);

        cadence.Paths.Begin();
        try
        {
            // No clock yet for either owner: both are overdue and may chase at once.
            Assert.True(cadence.ChaseOverdue(monster, 0, 0, first));
            Assert.True(cadence.TryAttackChase(monster, 0, first));
            Assert.False(cadence.ChaseOverdue(monster, 0.05, 0, first));
            Assert.True(cadence.ChaseOverdue(monster, 0.05, 0, second));

            // The S23 handoff: A attack-chased at t=0, but B's t=0.05 chase is not blocked by A's 200 ms deadline.
            Assert.True(cadence.TryAttackChase(monster, 0.05, second));
            Assert.False(cadence.ChaseOverdue(monster, 0.1, 0, second));
        }
        finally { cadence.Paths.End(); }
    }
}
