using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MonsterBrainTests
{
    [Fact]
    public void A_brain_starts_idle()
    {
        var brain = new MonsterBrain();

        Assert.Equal(MonsterState.Idle, brain.State);
        Assert.Null(brain.Action);
    }

    [Fact]
    public void The_common_lifecycle_runs_alert_chase_windup_contact_recover_idle()
    {
        var brain = new MonsterBrain();

        Assert.True(brain.TryEnter(MonsterState.Alert, 0, out _));
        Assert.True(brain.TryEnter(MonsterState.Chase, 1, out _));
        Assert.True(brain.TryBeginAction(100, 0x4000, 2, seconds: 2, contactFraction: .5,
            out var action, out _));

        Assert.NotNull(action);
        Assert.Equal(MonsterState.Windup, brain.State);
        Assert.Equal(3, action!.ContactAt, 6);

        Assert.True(brain.TryContact(action.Id, out var contacted));
        Assert.Equal(MonsterActionPhase.Contact, contacted!.Phase);
        Assert.Equal(MonsterState.Recover, brain.State);

        Assert.True(brain.TryComplete(action.Id, 4, out _));
        Assert.Equal(MonsterActionPhase.Done, brain.Action!.Phase);
        Assert.Equal(MonsterState.Idle, brain.State);
    }

    [Fact]
    public void An_illegal_transition_is_rejected_with_the_edge_in_the_reason()
    {
        var brain = new MonsterBrain();

        Assert.False(brain.TryEnter(MonsterState.Chase, 0, out var reason));
        Assert.Equal("Idle->Chase", reason);
    }

    [Fact]
    public void A_cancelled_action_cannot_contact_or_complete()
    {
        var brain = new MonsterBrain();
        Assert.True(brain.TryEnter(MonsterState.Alert, 0, out _));
        Assert.True(brain.TryBeginAction(100, 0x4000, 1, seconds: 2, contactFraction: .5,
            out var action, out _));

        Assert.True(brain.TryCancel(action!.Id, 1.5, out _));
        Assert.Equal(MonsterActionPhase.Cancelled, brain.Action!.Phase);
        Assert.Equal(MonsterState.Idle, brain.State);

        Assert.False(brain.TryContact(action.Id, out _));
        Assert.False(brain.TryComplete(action.Id, 2, out _));
        Assert.False(brain.TryCancel(action.Id, 2, out _));
    }

    [Fact]
    public void A_stale_action_id_is_rejected()
    {
        var brain = new MonsterBrain();
        Assert.True(brain.TryEnter(MonsterState.Alert, 0, out _));
        Assert.True(brain.TryBeginAction(100, 0x4000, 1, seconds: 2, contactFraction: .5,
            out var action, out _));

        Assert.False(brain.TryContact(action!.Id + 1, out _));
        Assert.False(brain.TryComplete(action.Id + 1, 2, out _));
        Assert.False(brain.TryCancel(action.Id + 1, 2, out _));
    }

    [Fact]
    public void Action_ids_are_monotonic_across_completed_actions()
    {
        var brain = new MonsterBrain();
        Assert.True(brain.TryEnter(MonsterState.Alert, 0, out _));

        Assert.True(brain.TryBeginAction(100, 0x4000, 1, seconds: 2, contactFraction: .5,
            out var first, out _));
        Assert.True(brain.TryComplete(first!.Id, 2, out _));
        Assert.True(brain.TryBeginAction(200, 0x4001, 3, seconds: 2, contactFraction: .5,
            out var second, out _));

        Assert.True(second!.Id > first.Id);
    }

    [Fact]
    public void The_planner_mirrors_a_notice_into_the_brain_when_the_new_path_is_on()
    {
        try
        {
            Game.MonsterAiNextForced = true;
            using var h = new MonsterAiHarness();
            var monster = h.AddMonster(0x3000, new PlayerWalk(159, 100, 8), MonsterAiHarness.Melee(),
                aggroRange: 60, aggroed: false);

            h.Plan(0);

            var brain = MonsterBrains.Of(monster);
            Assert.Equal(MonsterState.Alert, brain.State);
            Assert.Same(h.Player, brain.Target);
            Assert.Equal((159, 100), brain.LastKnownTarget);
        }
        finally
        {
            Game.MonsterAiNextForced = false;
        }
    }

    [Fact]
    public void The_planner_writes_notice_aggro_and_target_into_the_brain()
    {
        try
        {
            Game.MonsterAiNextForced = true;
            using var h = new MonsterAiHarness();
            var monster = h.AddMonster(0x3000, new PlayerWalk(159, 100, 8), MonsterAiHarness.Melee(),
                aggroRange: 60, aggroed: false);

            h.Plan(0);

            var brain = MonsterBrains.Of(monster);
            Assert.True(monster.Aggro);
            Assert.Same(h.Player, monster.Target);
            Assert.True(brain.Aggro);
            Assert.Same(h.Player, brain.Target);
        }
        finally
        {
            Game.MonsterAiNextForced = false;
        }
    }

    [Fact]
    public void Flee_and_return_setters_mirror_the_state()
    {
        try
        {
            Game.MonsterAiNextForced = true;
            var monster = new SpawnedMonster("brain", new PlayerWalk(100, 100, 8), 60, 2, 100);

            MonsterBrains.SetFleeing(monster, true, 1);
            Assert.True(monster.Fleeing);
            Assert.Equal(MonsterState.Flee, MonsterBrains.Of(monster).State);

            MonsterBrains.SetFleeing(monster, false, 2);
            Assert.False(monster.Fleeing);
            Assert.Equal(MonsterState.Idle, MonsterBrains.Of(monster).State);

            MonsterBrains.SetReturningHome(monster, true, 3);
            Assert.True(monster.ReturningHome);
            Assert.Equal(MonsterState.Return, MonsterBrains.Of(monster).State);

            MonsterBrains.SetReturningHome(monster, false, 4);
            Assert.False(monster.ReturningHome);
            Assert.Equal(MonsterState.Idle, MonsterBrains.Of(monster).State);
        }
        finally
        {
            Game.MonsterAiNextForced = false;
        }
    }

    [Fact]
    public void MonsterBrains_returns_one_brain_per_monster()
    {
        var monster = new SpawnedMonster("brain", new PlayerWalk(100, 100, 8), 60, 2, 100);

        Assert.Same(MonsterBrains.Of(monster), MonsterBrains.Of(monster));
        Assert.NotNull(MonsterBrains.Find(monster));
        Assert.Null(MonsterBrains.Find(new SpawnedMonster("other", new PlayerWalk(100, 100, 8), 60, 2, 100)));
    }
}
