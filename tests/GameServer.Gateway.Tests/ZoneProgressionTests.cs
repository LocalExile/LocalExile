using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>Zone-to-zone progression: which exits exist, and where an arrival, a checkpoint or a gate lands.</summary>
public sealed class ZoneProgressionTests
{
    [Fact]
    public void Dead_end_areas_are_filtered_and_Near_searches_the_whole_walkable_ring()
    {
        // CI checkouts carry sql/ without a built data/client.db; fall back to minimal in-memory atlas tables there
        // so both the real database (locally) and the IsDeadEnd predicate (on CI) are verified.
        IDisposable? overrideTables = null;
        if (!ClientTables.Has("area_transition_areas"))
        {
            var areas = ClientTable.FromRows("area_transition_areas",
            [
                new Dictionary<string, object?> { ["id"] = "ffa1_1", ["name"] = "The Sarn Arena", ["hash16"] = 0x5101, ["isTown"] = false },
                new Dictionary<string, object?> { ["id"] = "ffa3_1", ["name"] = "The Sarn Arena", ["hash16"] = 0x5102, ["isTown"] = false },
                new Dictionary<string, object?> { ["id"] = "1_1_2", ["name"] = "The Coast", ["hash16"] = 0x5103, ["isTown"] = false },
                new Dictionary<string, object?> { ["id"] = "1_1_town", ["name"] = "Lioneye's Watch", ["hash16"] = (int)AreaLayouts.LioneyesWatch, ["isTown"] = true },
            ]);
            var connections = ClientTable.FromRows("area_transition_connections",
            [
                new Dictionary<string, object?> { ["area"] = 2, ["index"] = 1, ["id"] = "1_1_town", ["hash16"] = (int)AreaLayouts.LioneyesWatch },
            ]);
            overrideTables = ClientTables.Use(areas, connections);
        }
        try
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
        }
        finally
        {
            if (overrideTables is not null)
            {
                overrideTables.Dispose();
                AreaTransitionCatalog.LoadGameData();
            }
        }

        // A target in a corridor that is open only above and below it: the ring's left and right edges are walls, so only
        // its top and bottom edges can answer.
        var layout = new AreaLayout(1, "corridor", 200, 200, 100, 100, (x, y) => x == 100 && y is >= 60 and <= 140, []);
        var (x, y) = layout.Near((100, 100));
        Assert.True(layout.Walkable!(x, y));
        Assert.Equal(100, x);
        Assert.InRange(Math.Abs(y - 100), 6, 20);
    }
}
