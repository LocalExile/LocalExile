namespace GameServer.Gateway.Tests;

/// <summary>Stage 6 model tests: triggers fire once per phase, timeline events stay ordered, and conditions defer an
/// event instead of consuming it.</summary>
[Trait("contract", "runtime")]
public sealed class MonsterEncounterTimelineTests
{
    static TriggerContext At(double elapsed = 0, double life = 100, int addsDead = 0, int addsAlive = 0,
        int players = 1, bool interrupted = false, Func<string, bool>? custom = null) =>
        new(elapsed, life, addsDead, addsAlive, players, interrupted, custom);

    [Fact]
    public void Life_percent_phase_advances_once()
    {
        var phases = new PhaseController(
        [
            new PhaseDefinition(0, "one", new(TriggerKind.LifePercent, 100)),
            new PhaseDefinition(1, "two", new(TriggerKind.LifePercent, 50)),
            new PhaseDefinition(2, "three", new(TriggerKind.LifePercent, 25)),
        ]);

        Assert.False(phases.TryAdvance(At(life: 60), out _));
        Assert.Equal(0, phases.Index);

        Assert.True(phases.TryAdvance(At(life: 50), out var two));
        Assert.Equal("two", two.Name);
        Assert.False(phases.TryAdvance(At(life: 50), out _));
        Assert.Equal(1, phases.Index);

        Assert.True(phases.TryAdvance(At(life: 25), out var three));
        Assert.Equal("three", three.Name);
        Assert.False(phases.TryAdvance(At(life: 1), out _));
        Assert.Equal(2, phases.Index);
    }

    [Fact]
    public void Elapsed_phase_advances_once()
    {
        var phases = new PhaseController(
        [
            new PhaseDefinition(0, "one", new(TriggerKind.Elapsed, 0)),
            new PhaseDefinition(1, "two", new(TriggerKind.Elapsed, 5)),
            new PhaseDefinition(2, "three", new(TriggerKind.Elapsed, 10)),
        ]);

        Assert.False(phases.TryAdvance(At(elapsed: 4.9), out _));
        Assert.True(phases.TryAdvance(At(elapsed: 5), out _));
        Assert.False(phases.TryAdvance(At(elapsed: 9.9), out _));
        Assert.True(phases.TryAdvance(At(elapsed: 10), out _));
    }

    [Fact]
    public void Phase_controller_can_peek_and_seek_a_saved_phase()
    {
        var phases = new PhaseController(
        [
            new PhaseDefinition(0, "one", new(TriggerKind.LifePercent, 100)),
            new PhaseDefinition(1, "two", new(TriggerKind.LifePercent, 50)),
            new PhaseDefinition(2, "three", new(TriggerKind.LifePercent, 25)),
        ]);

        Assert.False(phases.CanAdvance(At(life: 60)));
        Assert.True(phases.CanAdvance(At(life: 50)));
        Assert.Equal(0, phases.Index);

        phases.Seek(1);
        Assert.Equal(1, phases.Index);
        Assert.True(phases.TryAdvance(At(life: 25), out var last));
        Assert.Equal("three", last.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => phases.Seek(3));
    }

    [Theory]
    [InlineData(2, 3, 3, true)] // AddsDead
    [InlineData(2, 3, 2, false)]
    [InlineData(3, 0, 0, true)] // AddsAlive
    [InlineData(3, 0, 1, false)]
    [InlineData(4, 4, 4, true)] // PlayerCount
    [InlineData(4, 4, 3, false)]
    public void Count_triggers_read_the_context(int kind, double value, int actual, bool expected)
    {
        var trigger = new Trigger((TriggerKind)kind, value);
        var context = (TriggerKind)kind == TriggerKind.PlayerCount
            ? At(players: actual)
            : At(addsDead: actual, addsAlive: actual);
        Assert.Equal(expected, trigger.Matches(context));
    }

    [Fact]
    public void Custom_and_interrupted_triggers_read_the_context()
    {
        Assert.True(new Trigger(TriggerKind.Interrupted, 1).Matches(At(interrupted: true)));
        Assert.False(new Trigger(TriggerKind.Interrupted, 1).Matches(At()));

        var custom = new Trigger(TriggerKind.Custom, 0, "revenge");
        Assert.True(custom.Matches(At(custom: key => key == "revenge")));
        Assert.False(custom.Matches(At(custom: _ => false)));
        Assert.False(custom.Matches(At()));
    }

    [Fact]
    public void Timeline_events_fire_in_order_and_once()
    {
        var timeline = new EncounterTimeline(
        [
            new TimelineEvent(1, null, TargetSelectorKind.Self, EncounterAction.Cast(100)),
            new TimelineEvent(2, null, TargetSelectorKind.CurrentTarget, EncounterAction.Cast(200)),
            new TimelineEvent(3, null, TargetSelectorKind.AllPlayers, EncounterAction.Cast(300)),
        ]);

        Assert.Empty(timeline.Due(0.5, At()));
        var due = timeline.Due(2.5, At());
        Assert.Equal([100, 200], due.Select(e => e.Action.Effect));
        Assert.Empty(timeline.Due(2.5, At()));
        Assert.Equal([300], timeline.Due(3.5, At()).Select(e => e.Action.Effect));
        Assert.True(timeline.Finished);
    }

    [Fact]
    public void Timeline_condition_defers_an_event_until_it_matches()
    {
        var timeline = new EncounterTimeline(
        [
            new TimelineEvent(1, new Trigger(TriggerKind.LifePercent, 50), TargetSelectorKind.Self,
                EncounterAction.Cast(100)),
        ]);

        Assert.Empty(timeline.Due(5, At(life: 100)));
        Assert.Single(timeline.Due(5, At(life: 50)));
        Assert.Empty(timeline.Due(5, At(life: 50)));
    }

    [Fact]
    public void Timeline_next_lists_unfired_events_and_repeating_events_keep_it_open()
    {
        var timeline = new EncounterTimeline(
        [
            new TimelineEvent(1, null, TargetSelectorKind.Self, EncounterAction.Cast(100)),
            new TimelineEvent(5, null, TargetSelectorKind.Self, EncounterAction.Cast(200)),
            new TimelineEvent(9, null, TargetSelectorKind.Self, EncounterAction.Wait(1), Once: false),
        ]);

        Assert.Equal([1, 5, 9], timeline.Next(0).Select(e => e.At));
        _ = timeline.Due(10, At());
        Assert.False(timeline.Finished);
        Assert.Equal([9], timeline.Next(9).Select(e => e.At));
    }

    [Fact]
    public void Timeline_trace_describes_the_next_events_and_conditions()
    {
        var timeline = new EncounterTimeline(
        [
            new TimelineEvent(2, new Trigger(TriggerKind.LifePercent, 50), TargetSelectorKind.AllPlayers,
                EncounterAction.Cast(100)),
            new TimelineEvent(6, null, TargetSelectorKind.Self, EncounterAction.Wait(1)),
        ]);

        var lines = timeline.DescribeNext(0, 2);

        Assert.Equal("2s Cast (AllPlayers) if LifePercent 50", lines[0]);
        Assert.Equal("6s Wait (Self)", lines[1]);
    }

    [Fact]
    public void Encounter_action_factories_keep_their_payloads()
    {
        var cast = EncounterAction.Cast(1234, TargetSelectorKind.AllPlayers);
        Assert.Equal(EncounterActionKind.Cast, cast.Kind);
        Assert.Equal(1234, cast.Effect);
        Assert.Equal(TargetSelectorKind.AllPlayers, cast.Target);

        var add = EncounterAction.SpawnAdd("Metadata/Monsters/Zombies/ZombieBite", (10, 20), 3);
        Assert.Equal(EncounterActionKind.SpawnAdd, add.Kind);
        Assert.Equal((10, 20), add.At);
        Assert.Equal(3, add.Value);
        Assert.Equal("Metadata/Monsters/Zombies/ZombieBite", add.Key);

        var state = EncounterAction.SetState("rage", 1);
        Assert.Equal(EncounterActionKind.SetState, state.Kind);
        Assert.Equal("rage", state.Key);
        Assert.Equal(1, state.Value);
    }
}
