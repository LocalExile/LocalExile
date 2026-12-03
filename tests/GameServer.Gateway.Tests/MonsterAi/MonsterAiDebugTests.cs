using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 9 debug surface: a snapshot answers state/target/next events, the trace is opt-in and bounded, and the
/// stale-swing replay reproduces a historical lost-order bug deterministically.</summary>
[Collection("MonsterAiTrace")]
public sealed class MonsterAiDebugTests
{
    [Fact]
    public void Snapshot_reports_state_target_action_and_next_think()
    {
        using var h = new MonsterAiHarness();
        var monster = h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee());
        var brain = MonsterBrains.Of(monster);
        brain.NextThinkAt = 0.75;

        var before = Game.Snapshot(h.Player, 0x3000, 0);
        Assert.NotNull(before);
        Assert.Equal("monster-3000", before!.Variety);
        Assert.Equal("Alert", before.State);
        Assert.Null(before.TargetId);
        Assert.Equal(0.75, before.NextThinkAt);
        Assert.Null(before.ActionPhase);

        bool previous = Game.MonsterAiNextForced;
        try
        {
            Game.MonsterAiNextForced = true;
            h.Plan(0);
        }
        finally { Game.MonsterAiNextForced = previous; }

        var after = Game.Snapshot(h.Player, 0x3000, 0);
        Assert.NotNull(after);
        Assert.Equal(h.Player.Id, after!.TargetId);
        Assert.Equal("nearest", after.TargetReason);
        Assert.Equal("Windup", after.State);
        Assert.Equal("0x3188", after.CurrentEffect);
    }

    [Fact]
    public void Snapshot_reports_the_next_timeline_events_and_phase()
    {
        using var h = new MonsterAiHarness();
        var monster = h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee());
        var timeline = new EncounterTimeline([
            new TimelineEvent(1, new Trigger(TriggerKind.Elapsed, 1), TargetSelectorKind.Self, EncounterAction.Say("one")),
            new TimelineEvent(2, null, TargetSelectorKind.Self, EncounterAction.Say("two")),
        ]);
        MonsterAiTimelines.Register(monster, timeline, 0,
            new PhaseController([new PhaseDefinition(0, "opening", new Trigger(TriggerKind.Elapsed, 0))]));

        var snapshot = Game.Snapshot(h.Player, 0x3000, 0.5);

        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot!.NextEvents.Count);
        Assert.Contains("1s Say", snapshot.NextEvents[0]);
        Assert.Contains("2s Say", snapshot.NextEvents[1]);
        Assert.Equal(0, snapshot.Phase);
    }

    [Fact]
    public void Trace_off_has_no_hot_path_allocation()
    {
        using var h = new MonsterAiHarness();
        h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee());

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) MonsterAiTrace.Record(h.Player, 0x3000, 0, "state", "x");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Trace_on_records_target_state_and_ability()
    {
        using var h = new MonsterAiHarness();
        var melee = MonsterAiHarness.Melee();
        var special = MonsterAiHarness.Ranged(0x4001, 40);
        var monster = new SpawnedMonster("debug-kit", new PlayerWalk(104, 100, 8), 60, 2, 1000)
        {
            Attack = melee,
            Kit = [new MonsterKitSkill(100, melee, 0), new MonsterKitSkill(200, special, 5)],
            Aggro = true,
            SpawnAnchor = (100, 100),
        };
        h.Player.Area.Monsters[0x5001] = monster;

        bool previous = Game.MonsterAiNextForced;
        try
        {
            Game.MonsterAiNextForced = true;
            using (MonsterAiTrace.Trace(h.Player, 0x5001))
            {
                h.Plan(0);

                var events = MonsterAiTrace.Of(h.Player, 0x5001);
                Assert.Contains(events, e => e.Kind == "target" && e.Detail.Contains("1000"));
                Assert.Contains(events, e => e.Kind == "state");
                Assert.Contains(events, e => e.Kind == "ability" && e.Detail.StartsWith("0x"));
            }

            Assert.Empty(MonsterAiTrace.Of(h.Player, 0x5001));
            Assert.False(MonsterAiTrace.Enabled);
        }
        finally { Game.MonsterAiNextForced = previous; }
    }

    [Fact]
    public void Trace_ring_keeps_only_the_newest_events()
    {
        using var h = new MonsterAiHarness();
        h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee());

        using (MonsterAiTrace.Trace(h.Player, 0x3000, capacity: 2))
        {
            MonsterAiTrace.Record(h.Player, 0x3000, 0, "state", "one");
            MonsterAiTrace.Record(h.Player, 0x3000, 1, "state", "two");
            MonsterAiTrace.Record(h.Player, 0x3000, 2, "state", "three");

            var events = MonsterAiTrace.Of(h.Player, 0x3000);
            Assert.Equal(2, events.Count);
            Assert.Equal("two", events[0].Detail);
            Assert.Equal("three", events[1].Detail);
        }
    }

    [Fact]
    public void Replay_stale_swing_is_cancelled_when_the_player_leaves_reach()
    {
        using var h = new MonsterAiHarness();
        var monster = h.AddMonster(0x3000, new PlayerWalk(104, 100, 8), MonsterAiHarness.Melee(range: 8));
        var cadence = new MonsterAiCadence();

        var ordered = h.Plan(0, cadence);
        Assert.Single(ordered.Swings);
        Assert.Equal(monster.ActionGeneration, monster.SwingGeneration);

        // The player leaves reach inside SwingOrderSeconds (0.15 s): the client would walk after them and swing late, so
        // the server cancels the just-ordered swing and lets the next plan chase instead.
        h.Player.Walk.Teleport(160, 100, 0);
        var next = h.Plan(0.1, cadence);

        Assert.Empty(next.Swings);
        Assert.Null(monster.SwingGeneration);
    }
}
