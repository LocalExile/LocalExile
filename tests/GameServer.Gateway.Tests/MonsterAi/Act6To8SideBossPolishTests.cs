using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Per-player lifecycle of the Act 6-8 side-boss encounter: a departed player loses the magma exposure key.</summary>
public sealed class Act6To8SideBossPolishTests
{
    [Fact]
    public async Task Leaving_removes_the_players_magma_exposure()
    {
        var area = new GameArea(1);
        var context = new EncounterContext
        {
            Area = area,
            Instance = new InstanceState(),
            Rng = new(new Random(1)),
            Output = new(),
            Formulas = new(),
            Combat = new(),
        };
        var encounter = new Act6To8SideBossPolish(context, Act6To8SideBossPolish.SolarisConcourse);
        var player = new Player(new AreaLayout(1, "side-boss", 100, 100, 10, 10, (_, _) => true, []), 1, 1);

        var exposure = encounter.ExposureFor(player);
        exposure.Last = 12;

        await encounter.Leaving(player);

        Assert.False(encounter.TryExposure(player, out _));
        Assert.True(double.IsNaN(exposure.Last));

        // A second Leaving (a re-entry that leaves again) must not throw or recreate the key.
        await encounter.Leaving(player);
        Assert.False(encounter.TryExposure(player, out _));
    }
}
