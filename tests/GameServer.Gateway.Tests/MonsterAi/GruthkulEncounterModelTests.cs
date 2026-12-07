namespace GameServer.Gateway.Tests;

/// <summary>Stage 2 model ownership: every fight gets fresh, independent phase and timeline state.</summary>
[Trait("contract", "authored-content")]
[Trait("kind", "characterization")]
public sealed class GruthkulEncounterModelTests
{
    static TriggerContext At(double lifePercent) => new(0, lifePercent);

    [Fact]
    public void Gruthkul_phases_and_timeline_are_fresh_per_fight()
    {
        var first = GruthkulEncounter.GruthkulPhases.New();
        var second = GruthkulEncounter.GruthkulPhases.New();

        Assert.Equal(0, first.Index);
        Assert.Equal(0, second.Index);

        Assert.False(first.CanAdvance(At(51)));
        Assert.True(first.CanAdvance(At(50)));
        Assert.True(first.TryAdvance(At(50), out var phase));
        Assert.Equal(1, first.Index);
        Assert.Equal("enraged", phase.Name);

        Assert.False(first.TryAdvance(At(0), out _));
        Assert.Equal(1, first.Index);
        Assert.Equal(0, second.Index);

        var timeline = GruthkulEncounter.GruthkulTimeline.New();
        var marker = Assert.Single(timeline.Events);
        Assert.Equal(0, marker.At);
        Assert.Equal(EncounterActionKind.SetState, marker.Action.Kind);
        Assert.Equal("gruthkul.started", marker.Action.Key);

        // The mutable fired flags are per timeline: firing this one must not consume a fresh one.
        Assert.Single(timeline.Due(0, At(0)));
        Assert.Single(GruthkulEncounter.GruthkulTimeline.New().Due(0, At(0)));
    }
}
