/// <summary>
/// Where a town's crafting bench (TownCraftingBench) stands: the town rooms list one next to their stash, as a server
/// object line (<c>x y 0 angle … "model.ao" "Metadata/Terrain/Missions/Hideouts/Objects/TownCraftingBench"</c>), which the
/// client does not spawn itself, so the server creates it. Cells are room cells turned into area cells the way
/// <see cref="TownNpcs.Room.Cell"/> turns them (a room placed with code 0 at (0, 0) keeps them as they are).
/// Hideouts use their decoration's bench instead (HideoutScene.Bench).
/// </summary>
static class TownBench
{
    public const string Type = "Metadata/Terrain/Missions/Hideouts/Objects/TownCraftingBench";
    public const string MenagerieType = "Metadata/Terrain/Missions/Hideouts/Objects/MenagerieCraftingBench";

    /// <summary>A town's bench: its area cell and facing (radians), its object type and the model its room line names.</summary>
    public sealed record Placement(int X, int Y, float Rotation, string Type, string? Model);

    static readonly Dictionary<ushort, Placement> Towns = new()
    {
        // Oriath Docks (2_10_town, HASH16 0x95b0): dock_town.arm (503 × 503 cells, code 0, origin (0, 0)) lists the bench
        // at (507, 300), angle 0, model TownCraftingBench01_01.ao — to the screen-left of the stash at (532, 296).
        [StashCatalog.OriathDocks] = new(507, 300, 0, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // The Sovereign (DeepwaterHub): hub_interior.arm (origin (0, 0)) lists the crafting bench below deck at (201, 103).
        [StashCatalog.DeepwaterHub] = new(201, 103, -1.57862f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench02_01.ao"),
        // Every other campaign town whose room lists a TownCraftingBench line, at that line's own cell and angle turned
        // through the town's room placement (TownNpcs.Room.Cell / Room.Angle, as the NPCs and the stashes are).
        // The Forest Encampment (1_2_town, 0x2233): forest_town.arm (391 × 483, R270 at (0, 92)) line (184, 223) -0.079021.
        [0x2233] = new(223, 298, 4.633368f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench02_01.ao"),
        // The Sarn Encampment (1_3_town, 0x0431): city_town.arm (759 × 667, I at (69, 69)) line (210, 309) 1.5708.
        [StashCatalog.SarnEncampment] = new(279, 378, 1.5708f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench02_01.ao"),
        // Highgate (1_4_town, 0xb63e): town.arm (759 × 943, R270 at (0, 0)) line (311, 195) 0.620018.
        [0xb63e] = new(195, 447, 5.332407f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // The Overseer's Tower (1_5_town, 0xbeab): town_01.arm (437 × 437, I at (138, 138)) line (219, 237) -3.13385.
        [0xbeab] = new(357, 375, 3.149335f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // Lioneye's Watch (2_6_town, 0xb0fb): part2_beach_town.arm (552 × 690, R270 at (0, 0)) line (167, 231) -0.222221.
        [StashCatalog.LioneyesWatchAct6] = new(231, 384, 4.490168f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // The Bridge Encampment (2_7_town, 0x2a6d): broken_bridge_town.arm (230 × 759, I at (437, 207)) line (61, 366) 2.272.
        [0x2a6d] = new(498, 573, 2.272f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // The Sarn Encampment (2_8_town, 0x0334): city_town.arm (759 × 667, I at (69, 69)) line (157, 328) 2.6922.
        [0x0334] = new(226, 397, 2.6922f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench02_01.ao"),
        // Highgate (2_9_town, 0x23f3): town.arm (759 × 943, R270 at (0, 0)) line (215, 205) -0.612825.
        [0x23f3] = new(205, 543, 4.099564f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // The Karui Shores (2_11_endgame_town, 0xb4e7): camp.arm (1679 × 1058, I at (92, 92)) line (670, 688) -1.5708.
        [StashCatalog.KaruiShores] = new(762, 780, 4.712385f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
        // Oriath (2_11_town, 0xf580): no room of the town lists a bench (fountain.arm, entrance_04.arm, entrance_shaper.arm
        // and mastery_statue.arm have no TownCraftingBench line), so this cell is ours, as the town's stashes are when a
        // room has none: one more step along the room's own row of stash (596, 651) and guild stash (583, 653).
        [StashCatalog.Oriath] = new(570, 655, 3.225935f, Type, "Metadata/Terrain/Doodads/TownCraftingBench/TownCraftingBench01_01.ao"),
    };

    /// <summary>The bench of the town whose area is <paramref name="areaHash"/>, or null.</summary>
    public static Placement? In(ushort areaHash) => Towns.GetValueOrDefault(areaHash);

    /// <summary>The bench of the town whose area is <paramref name="areaHash"/>, transformed through dynamic level
    /// generation rooms when available (e.g. Oriath's generated <c>fountain.arm</c>).</summary>
    public static Placement? In(ushort areaHash, IReadOnlyList<GameServer.Data.Terrain.Generation.PlacedArmRoom>? rooms)
    {
        if (Towns.GetValueOrDefault(areaHash) is not { } baseline) return null;
        if (areaHash == StashCatalog.Oriath && rooms is { Count: > 0 }
            && rooms.FirstOrDefault(r => string.Equals(r.Path, "Metadata/Terrain/Act11/Town/Rooms/Unique/fountain.arm", StringComparison.OrdinalIgnoreCase)) is { } placed)
        {
            var room = new TownNpcs.Room(placed.Path, 575, 575, placed.Code, placed.X, placed.Y);
            var (x, y) = room.Cell(271, 356);
            return baseline with { X = x, Y = y, Rotation = room.Angle(3.225935f) };
        }
        return baseline;
    }

    public static Placement? In(AreaLayout layout)
    {
        if (layout.Hash != StashCatalog.MenagerieHub) return In(layout.Hash, layout.Level?.Rooms);
        if (layout.Level is { } level
            && level.RoomObjects.Concat(level.TileQuestObjects).FirstOrDefault(obj => obj.Type == MenagerieType) is { } bench)
            return new(bench.X, bench.Y, bench.Rotation, MenagerieType, string.IsNullOrWhiteSpace(bench.Model) ? null : bench.Model);
        // Older layouts lack the room object. Place it beside the Menagerie stash.
        var at = layout.Near((471, 472));
        return new(at.X, at.Y, 0, MenagerieType, null);
    }
}
