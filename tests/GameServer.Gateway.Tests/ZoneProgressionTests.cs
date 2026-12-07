using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>Zone-to-zone progression: which exits exist, and where an arrival, a checkpoint or a gate lands.</summary>
public sealed class ZoneProgressionTests
{
    [Fact]
    public void Dead_end_areas_are_filtered_and_Near_searches_the_whole_walkable_ring()
    {
        AreaTransitionCatalog.LoadGameData();
        // Both Sarn Encampments' gates lead into the Sarn Arena (ffa1_1, ffa3_1), which nothing leads out of: the game
        // opens it for its PvP modes. A player who walked in would have no exit and no waypoint.
        Assert.True(AreaTransitionCatalog.IsDeadEnd(AreaTransitionCatalog.HashOf("ffa1_1")!.Value));
        Assert.True(AreaTransitionCatalog.IsDeadEnd(AreaTransitionCatalog.HashOf("ffa3_1")!.Value));
        // An ordinary area, a town and an unknown hash are not.
        Assert.False(AreaTransitionCatalog.IsDeadEnd(AreaTransitionCatalog.HashOf("1_1_2")!.Value));
        Assert.False(AreaTransitionCatalog.IsDeadEnd(AreaLayouts.LioneyesWatch));
        Assert.False(AreaTransitionCatalog.IsDeadEnd(0x1234));

        // A target in a corridor that is open only above and below it: the ring's left and right edges are walls, so only
        // its top and bottom edges can answer.
        var layout = new AreaLayout(1, "corridor", 200, 200, 100, 100, (x, y) => x == 100 && y is >= 60 and <= 140, []);
        var (x, y) = layout.Near((100, 100));
        Assert.True(layout.Walkable!(x, y));
        Assert.Equal(100, x);
        Assert.InRange(Math.Abs(y - 100), 6, 20);
    }
}
