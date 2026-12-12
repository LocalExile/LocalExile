using System.Buffers.Binary;
using System.Numerics;

namespace GameServer.Data.Terrain.Generation;

/// <summary>The client's DelvePlugin (TerrainPlugins row "DelvePlugin", factory <c>0x141d924f0</c>, vtable
/// <c>0x1435c43c0</c>): driven by the 0x001d area packet's Delve terrain block (<c>0x141ecdad0</c> →
/// <c>0x141ecc7d0</c>, flag bit <c>0x20</c>, optionally preceded by bit <c>0x10</c> / <c>0x08</c> and followed by
/// per-biome mod lists). Vtable +0x20 (<c>0x141f35c90</c>) sizes the main record and queues <c>Delve_Hub</c> plus any
/// chamber/boss sub-areas from <c>DelveFeatures</c>; +0x30 (<c>0x141f3bd10</c> → <c>0x141f36130</c> /
/// <c>0x141f36820</c>) populates <c>delve_main.dgr</c>, marks <c>Delve_Hub</c>'s link, selects each cell's biome
/// master, and sets up normal, obstruction, branched, dark-chest and drill-shaft cells; +0x28 (<c>0x141f3ca60</c> →
/// <c>0x141f3bd30</c>) merges same-biome sleeves (<c>0x141f39d00</c> / <c>0x141f3aaa0</c>), caps cross-biome and
/// obstruction seams (<c>0x141f3b940</c>), and seals outer perimeter exits with <c>SpecialRooms</c> row 0
/// (<c>end_cap.arm</c>).</summary>
public sealed class DelveGeneration
{
    public const string Main = "Metadata/Terrain/Leagues/Delve/Graphs/delve_main.dgr";
    public const string EmptyCellGraph = "Metadata/Terrain/Leagues/Delve/Graphs/_delve_cell_empty.dgr";
    public const string CellGraph = "Metadata/Terrain/Leagues/Delve/Graphs/_delve_cell.dgr";
    public const string Hub = "Delve_Hub";
    const string MineMaster = "Metadata/Terrain/Leagues/Delve/Biomes/Mine/master.tsi";
    const string ConnectionEdge = "Metadata/Terrain/Leagues/Delve/Biomes/delve_connection.et";
    const string DrillEdge = "Metadata/Terrain/Leagues/Delve/Biomes/delve_drill_rooms.et";
    const string DefaultEndCapRoom = "Metadata/Terrain/Leagues/Delve/Rooms/end_cap.arm";
    const byte None = 3; // 1x1 tile edge point sentinel (3 per tile)

    // Fallback biome master table when running against an older game-files.zip that predates DelveBiomes.datc64.
    static readonly string[] FallbackBiomeMasters =
    [
        "Metadata/Terrain/Leagues/Delve/Biomes/Mine/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/Caverns/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/PetrifiedForest/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/AbyssalDepths/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/IceCaves/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/Mantle/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/SubmergedPassage/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/VaalRuins/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/AbyssalCity/master.tsi",
        "Metadata/Terrain/Leagues/Delve/Biomes/ProtoVaal/master.tsi",
    ];

    public readonly record struct Cell(byte Feature, byte Biome, byte Connections, byte Portals, byte ModListByte, byte Flags)
    {
        public bool Active => (Flags & 0x08) == 0 && ((Flags & 0x01) != 0 || Connections != 0);
        public bool Completed => (Flags & 0x01) != 0;
        public bool Blocked => (Flags & 0x02) != 0;
        public bool DarkInaccessible => (Flags & 0x04) != 0;
        public bool Drill => (Flags & 0x10) != 0;
        public bool DrillEnd => (Flags & 0x20) != 0;
    }

    /// <summary>A subgraph record's rectangle and master as <see cref="Join"/> reads them (matching DeepwaterGeneration).</summary>
    internal readonly record struct CellRecord(int X, int Y, int W, int H, string MasterPath, Dictionary<string, string> Master);

    /// <summary>A sub-area queued by <c>DelvePlugin +0x20</c> (<c>0x141f35c90</c>): either <c>Delve_Hub</c>
    /// (WorldAreaRow = -1, AreaId = "Delve_Hub") or a <c>DelveFeatures</c> chamber/boss WorldArea row.</summary>
    internal readonly record struct QueuedSubArea(string? AreaId, int WorldAreaRow, int CellIndex);

    readonly TerrainCache files;
    readonly RawDat rooms;
    readonly RawDat? biomes, features, scaling, specialRooms, worldAreas;
    readonly Cell[] cells;
    readonly Dictionary<int, List<DungeonRoom>> injected = [];
    readonly Dictionary<string, MasterData> masters = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, TileStore> tileSets = new(StringComparer.OrdinalIgnoreCase);

    sealed record MasterData(TileStore Tiles, Dictionary<string, List<(int Weight, string Path, int Orientation)>> Fills, EdgeCombiner? Combiner);

    public short MinX { get; }
    public ushort MinY { get; }
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<Cell> Cells => cells;
    public bool HasMineEntrance { get; }

    /// <summary>Index of the first cell subgraph record (records +9: primary + Delve_Hub + any feature sub-areas).</summary>
    internal int FirstCellRecord { get; set; } = 2;

    /// <summary>Parses the 0x001d extra-data header and locates the flag <c>0x20</c> Delve terrain block
    /// (<c>0x141ecdad0</c> → <c>0x141ecc7d0</c>), skipping optional preceding blocks (<c>0x08</c>, <c>0x10</c>) and
    /// validating any trailing per-biome mod lists (<c>0x141ecc430</c>).</summary>
    public static bool TryParseHeader(ReadOnlySpan<byte> terrain, out short minX, out ushort minY, out int width, out int height, out int cellsOffset)
    {
        minX = 0; minY = 0; width = 0; height = 0; cellsOffset = 0;
        if (terrain.Length < 2) return false;
        byte flagsLo = terrain[0];
        if ((flagsLo & 0x20) == 0) return false;
        // Flags bits 0x01/0x02/0x04 have variable-length payloads that never combine with Delve_Main.
        if ((flagsLo & 0x07) != 0) return false;
        int at = 2;
        if ((flagsLo & 0x08) != 0)
        {
            if (at + 7 > terrain.Length) return false;
            at += 7;
        }
        if ((flagsLo & 0x10) != 0)
        {
            // 0x141ecc640: 8-byte header, u8 counts (lo*20 + hi*1), packed 2-bit bitfield from header[5].
            if (at + 9 > terrain.Length) return false;
            byte bitHeader = terrain[at + 5];
            byte counts = terrain[at + 8];
            at += 9;
            int skip = (counts & 0x0f) * 20 + (counts >> 4) + (((bitHeader & 0x0f) + (bitHeader >> 4)) * 2 + 7) / 8;
            if (at + skip > terrain.Length) return false;
            at += skip;
        }
        if (at + 8 > terrain.Length) return false;
        minX = BinaryPrimitives.ReadInt16LittleEndian(terrain.Slice(at, 2));
        minY = BinaryPrimitives.ReadUInt16LittleEndian(terrain.Slice(at + 2, 2));
        byte size = terrain[at + 6];
        byte modLists = terrain[at + 7];
        width = size & 0x0f;
        height = size >> 4;
        if (width == 0 || height == 0) return false;
        cellsOffset = at + 8;
        int end = cellsOffset + width * height * 5;
        if (end > terrain.Length) return false;
        // Validate trailing per-biome mod lists (0x141ecc7d0 -> 0x141ecc430).
        int cursor = end;
        for (int list = 0; list < modLists; list++)
        {
            if (cursor >= terrain.Length) return false;
            byte entryCount = terrain[cursor++];
            for (int e = 0; e < entryCount; e++)
            {
                if (cursor + 3 > terrain.Length) return false;
                byte valCount = terrain[cursor + 2];
                cursor += 3 + valCount * 4;
                if (cursor > terrain.Length) return false;
            }
        }
        return true;
    }

    public DelveGeneration(TerrainCache files, byte[] terrain)
    {
        this.files = files;
        if (!TryParseHeader(terrain, out short minX, out ushort minY, out int width, out int height, out int cellsOffset))
            throw new ArgumentException("Invalid Delve terrain block");
        MinX = minX;
        MinY = minY;
        Width = width;
        Height = height;
        cells = new Cell[width * height];
        bool hasEntrance = false;
        for (int i = 0; i < cells.Length; i++)
        {
            int o = cellsOffset + i * 5;
            byte feat = terrain[o];
            byte b1 = terrain[o + 1];
            byte portals = terrain[o + 2];
            byte modByte = terrain[o + 3];
            byte flags = terrain[o + 4];
            cells[i] = new Cell(feat, (byte)(b1 & 0x0f), (byte)(b1 >> 4), portals, modByte, flags);
            if (feat == 1) hasEntrance = true;
        }
        HasMineEntrance = hasEntrance;
        rooms = files.Table("Data/DelveRooms.datc64") ?? throw new FileNotFoundException("Data/DelveRooms.datc64");
        biomes = files.Table("Data/DelveBiomes.datc64");
        features = files.Table("Data/DelveFeatures.datc64");
        scaling = files.Table("Data/DelveLevelScaling.datc64");
        specialRooms = files.Table("Data/SpecialRooms.datc64");
        worldAreas = files.Table("Data/WorldAreas.datc64");
    }

    /// <summary><c>0x141f35c90</c> (vtable +0x20): <c>Delve_Hub</c> first, then each active unblocked cell whose
    /// <c>DelveFeatures</c> row names a sub-area (<c>+0x20</c> WorldAreasKey: city chambers and boss arenas).</summary>
    internal List<QueuedSubArea> SubAreas()
    {
        var list = new List<QueuedSubArea> { new(Hub, -1, -1) };
        if (features is not null)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                var c = cells[i];
                if (!c.Active || c.Blocked || c.Feature >= features.Count) continue;
                int wa = features.Ref(c.Feature, 0x20);
                if (wa >= 0) list.Add(new(null, wa, i));
            }
        }
        FirstCellRecord = 1 + list.Count;
        return list;
    }

    int DepthMonsterLevel(int depth)
    {
        if (scaling is null || scaling.Count == 0) return 68;
        int row = scaling.Find(r => scaling.I32(r, 0) == depth);
        if (row < 0) row = Math.Clamp(depth - 1, 0, scaling.Count - 1);
        return scaling.I32(row, 4);
    }

    string BiomeMaster(int cellIndex)
    {
        var c = cells[cellIndex];
        if (biomes is not null && worldAreas is not null && c.Biome < biomes.Count)
        {
            var areaRows = biomes.RefList(c.Biome, 0x10);
            if (areaRows.Length > 0)
            {
                int depth = MinY + 1 + cellIndex / Width;
                int monsterLevel = DepthMonsterLevel(depth);
                int chosen = areaRows[0];
                int chosenLevel = worldAreas.I32(chosen, 0x26);
                for (int k = 1; k < areaRows.Length; k++)
                {
                    int candidate = areaRows[k];
                    int lvl = worldAreas.I32(candidate, 0x26);
                    if (lvl <= monsterLevel && lvl > chosenLevel)
                    {
                        chosen = candidate;
                        chosenLevel = lvl;
                    }
                }
                string tsi = worldAreas.String(chosen, 0x192);
                if (tsi.Length > 0) return tsi;
            }
        }
        return c.Biome < FallbackBiomeMasters.Length ? FallbackBiomeMasters[c.Biome] : MineMaster;
    }

    internal string Master(string graphPath, int record, string fallback)
    {
        if (graphPath != CellGraph) return fallback;
        int cell = record - FirstCellRecord;
        if (cell < 0 || cell >= cells.Length) return MineMaster;
        return BiomeMaster(cell);
    }

    internal (int W, int H) Size(string graphPath, int w, int h) => graphPath == Main ? (Width, Height) : (w, h);

    internal void Inject(DungeonRoomSet set, int record)
    {
        if (!injected.TryGetValue(record, out var rooms)) return;
        foreach (var room in rooms)
            if (!set.All.Any(r => string.Equals(r.Tag, room.Tag, StringComparison.Ordinal)))
                set.All.Add(room);
    }

    void AddInjected(int record, DungeonRoom room)
    {
        if (!injected.TryGetValue(record, out var list)) injected[record] = list = [];
        list.Add(room);
    }

    /// <summary><c>0x141ea9f50</c>: neighbor cell's <c>Blocked</c> bit (<c>flags &amp; 2</c>), or boundary cell's
    /// vertical (<c>bit 7</c>) / horizontal (<c>bit 6</c>) continuation bit when outside the window.</summary>
    bool NeighborBlocked(int x, int y)
    {
        if (x >= 0 && x < Width)
        {
            if (y >= 0 && y < Height) return (cells[y * Width + x].Flags & 0x02) != 0;
            if (y < 0) return (cells[x].Flags & 0x80) != 0;
            return (cells[(Height - 1) * Width + x].Flags & 0x80) != 0;
        }
        if (y >= 0 && y < Height)
        {
            if (x < 0) return (cells[y * Width].Flags & 0x40) != 0;
            return (cells[(y + 1) * Width - 1].Flags & 0x40) != 0;
        }
        return false;
    }

    /// <summary><c>0x141f3bd10</c> (vtable +0x30): <c>0x141f36130</c> on <c>delve_main.dgr</c>, <c>0x141f36820</c> on
    /// <c>Delve_Hub</c> and each active <c>_delve_cell.dgr</c>.</summary>
    internal void Prepare(TileGraph graph, string path, int record, LevelRandom rng, Func<DungeonRoomSet>? getRoomSet = null)
    {
        if (path == Main)
        {
            graph.Width = Width;
            graph.Height = Height;
            graph.Nodes.Clear();
            graph.Edges.Clear();
            graph.Links.Clear();
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    graph.Nodes.Add(new GraphNode
                    {
                        X = x * 23 + 11,
                        Y = (Height - y - 1) * 23 + 11,
                        Tag = "graph",
                        Orientation = 0,
                        Descriptions = [cells[y * Width + x].Active ? CellGraph : EmptyCellGraph, "1", "1"],
                    });
            return;
        }
        // 0x141f36820 lines 155-199: Delve_Hub (record 1) gets "link" when any cell has feature == 1 (MineEntrance).
        if (record == 1)
        {
            if (HasMineEntrance && graph.Nodes.Count == 1)
                graph.Nodes[0].Descriptions.Add("link");
            return;
        }
        if (path != CellGraph) return;
        int cellIndex = record - FirstCellRecord;
        if (cellIndex < 0 || cellIndex >= cells.Length) return;
        var cell = cells[cellIndex];
        if (!cell.Active) return;

        var centre = graph.Nodes.Single(n => n.Tag == "node");
        var north = graph.Nodes.Single(n => n.Tag == "north");
        var south = graph.Nodes.Single(n => n.Tag == "south");
        var east = graph.Nodes.Single(n => n.Tag == "east");
        var west = graph.Nodes.Single(n => n.Tag == "west");
        var sides = new GraphNode?[] { south, east, north, west };

        int unitX = graph.CellWidth / graph.Width;
        int unitY = graph.CellHeight / graph.Height;
        int cx0 = cellIndex % Width;
        int cy0 = cellIndex / Width;
        string pathEdgeType = centre.Slots.First(e => e is not null)!.Type;

        bool isDrill = cell.Drill;
        bool isDrillTop = isDrill && (cell.Connections & 4) == 0;
        bool isDrillEnd = isDrill && cell.DrillEnd;
        bool skipSideSetup = isDrill && !isDrillTop && !isDrillEnd;

        void SetupSide(int side, (int Dx, int Dy) delta, int slot, bool neighborBlocked)
        {
            var node = sides[side]!;
            if (skipSideSetup) return;
            bool accessible = !neighborBlocked || !cell.Blocked;
            if (accessible)
            {
                node.Slots.First(e => e is not null)!.Dungeon!.Accessible = true;
                node.Descriptions.Add("accessible");
            }
            node.Tag = "";
            var outside = graph.AddNode((node.X + delta.Dx, node.Y + delta.Dy));
            outside.Placed = true;
            outside.Descriptions = [slot.ToString()];
            graph.AddEdge(node, outside, new GraphEdge
            {
                Type = pathEdgeType,
                Dungeon = new DungeonEdge { Accessible = accessible },
            });
        }

        // Side 0 = south (bit 0x10), 1 = east (bit 0x20), 2 = north (bit 0x40), 3 = west (bit 0x80).
        int southSlot = cell.Portals & 3;
        int eastSlot = (cell.Portals >> 2) & 3;
        int northSlot = (cell.Portals >> 4) & 3;
        int westSlot = (cell.Portals >> 6) & 3;

        if ((cell.Connections & 1) == 0) { DeleteNode(graph, south); sides[0] = south = null; }
        else
        {
            south.X = southSlot * unitX + unitX / 2;
            SetupSide(0, (0, -1000), southSlot, NeighborBlocked(cx0, cy0 + 1));
        }
        if ((cell.Connections & 2) == 0) { DeleteNode(graph, east); sides[1] = east = null; }
        else
        {
            east.Y = eastSlot * unitY + unitY / 2;
            SetupSide(1, (1000, 0), eastSlot, NeighborBlocked(cx0 + 1, cy0));
        }
        if ((cell.Connections & 4) == 0) { DeleteNode(graph, north); sides[2] = north = null; }
        else
        {
            north.X = (graph.Width - northSlot) * unitX - unitX / 2;
            SetupSide(2, (0, 1000), northSlot, NeighborBlocked(cx0, cy0 - 1));
        }
        if ((cell.Connections & 8) == 0) { DeleteNode(graph, west); sides[3] = west = null; }
        else
        {
            west.Y = (graph.Height - westSlot) * unitY - unitY / 2;
            SetupSide(3, (-1000, 0), westSlot, NeighborBlocked(cx0 - 1, cy0));
        }

        if (graph.Edges.Count == 0)
        {
            graph.Nodes.Clear();
            graph.Edges.Clear();
            graph.Links.Clear();
            return;
        }

        int footprint = 1;
        if (!isDrill)
        {
            if (cell.Feature == 0)
            {
                if (cell.Completed) throw new InvalidOperationException("Delve node has no feature!");
                centre.Tag = "";
            }
            else
            {
                int row = rooms.Find(r => rooms.Ref(r, 0) == cell.Biome && rooms.Ref(r, 0x10) == cell.Feature);
                if (row < 0) throw new InvalidOperationException($"No DelveRooms row for biome {cell.Biome} feature {cell.Feature}");
                string armPath = rooms.String(row, 0x20);
                var parsed = DungeonRoomSet.Parse(files, armPath, 1, 255) ?? throw new FileNotFoundException(armPath);
                centre.Tag = parsed.Tag;
                footprint = parsed.Width;
                AddInjected(record, parsed);

                switch (cell.Feature)
                {
                    case 1: // MineEntrance
                        centre.Orientation = 0;
                        centre.Descriptions.Add("link");
                        centre.Descriptions.Add("subarea=" + Hub);
                        break;
                    case 2: // ObstructionNorth
                        north!.Tag = centre.Tag;
                        north.Orientation = (byte)((cell.Portals & 0x30) < 0x20 ? 4 : 0);
                        centre.Tag = "";
                        break;
                    case 3: // ObstructionEast
                        east!.Tag = centre.Tag;
                        east.Orientation = (byte)((cell.Portals & 0x0c) < 8 ? 7 : 3);
                        centre.Tag = "";
                        break;
                    case 4: // ObstructionSouth
                        south!.Tag = centre.Tag;
                        south.Orientation = (byte)((cell.Portals & 3) < 2 ? 6 : 2);
                        centre.Tag = "";
                        break;
                    case 5: // ObstructionWest
                        west!.Tag = centre.Tag;
                        west.Orientation = (byte)((cell.Portals >> 6) < 2 ? 5 : 1);
                        centre.Tag = "";
                        break;
                    default:
                        centre.Orientation = (byte)rng.Next(8);
                        if (features is not null && worldAreas is not null && !cell.Blocked && cell.Feature < features.Count)
                        {
                            int wa = features.Ref(cell.Feature, 0x20);
                            if (wa >= 0)
                            {
                                centre.Descriptions.Add("link");
                                centre.Descriptions.Add("subarea=" + worldAreas.String(wa, 0));
                            }
                        }
                        break;
                }
            }
        }
        else
        {
            // Drill shaft cell (0x141f36820 lines 773-1027).
            footprint = 4;
            centre.X = 0;
            centre.Y = 0;
            var targetExits = new RoomExit[16];

            void MarkNorthDrill()
            {
                targetExits[9] = new RoomExit(DrillEdge, 0, false);
                targetExits[10] = new RoomExit(DrillEdge, 0, false);
                if (north is not null)
                {
                    north.Slots.First(e => e is not null)!.Type = DrillEdge;
                    DeleteNode(graph, north);
                    sides[2] = north = null;
                }
            }

            if (isDrillEnd)
            {
                centre.Orientation = 0;
                centre.Tag = "drill_end";
                centre.X = unitX;
                centre.Y = unitY;
                MarkNorthDrill();
            }
            else
            {
                if (!isDrillTop) MarkNorthDrill();
                targetExits[1] = new RoomExit(DrillEdge, 0, false);
                targetExits[2] = new RoomExit(DrillEdge, 0, false);
                if (south is not null)
                {
                    south.Slots.First(e => e is not null)!.Type = DrillEdge;
                    DeleteNode(graph, south);
                    sides[0] = south = null;
                }
                if (!isDrillTop && BitOperations.PopCount(cell.Connections) == 2 && cell.Completed)
                {
                    centre.Tag = "drill_node";
                    centre.Orientation = 0;
                }
                else
                {
                    if (west is not null)
                    {
                        targetExits[12 + westSlot] = new RoomExit(pathEdgeType, 0, false);
                        DeleteNode(graph, west);
                        sides[3] = west = null;
                    }
                    if (east is not null)
                    {
                        targetExits[4 + eastSlot] = new RoomExit(pathEdgeType, 0, false);
                        DeleteNode(graph, east);
                        sides[1] = east = null;
                    }
                    var roomSet = getRoomSet?.Invoke()
                        ?? throw new InvalidOperationException("Drill cell requires biome RoomSet");
                    var matches = new List<(DungeonRoom Room, int Orientation, int Weight)>();
                    // 0x141f36820 lines 934-964: iterate RoomSet per-tag buckets (sorted by tag ordinal).
                    foreach (var bucket in roomSet.All.GroupBy(r => r.Tag, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
                    {
                        foreach (var r in bucket)
                        {
                            if (r.Weight == 0) continue;
                            for (int o = 0; o < 8; o++)
                            {
                                if ((r.Mask >> o & 1) == 0) continue;
                                var (rw, rh) = (o & 1) != 0 ? (r.Height, r.Width) : (r.Width, r.Height);
                                if (rw != 4 || rh != 4) continue;
                                var turned = DungeonRoomSet.TurnExits(r.Exits, r.Width, r.Height, o, Directional);
                                if (ExitsEqual(turned, targetExits))
                                    matches.Add((r, o, r.Weight));
                            }
                        }
                    }
                    if (matches.Count == 0) throw new InvalidOperationException("No features rooms found for Delve drill node");
                    int total = matches.Sum(m => m.Weight);
                    int roll = rng.Next(total);
                    var pick = matches[^1];
                    foreach (var m in matches)
                    {
                        if (roll < m.Weight) { pick = m; break; }
                        roll -= m.Weight;
                    }
                    centre.Tag = pick.Room.Tag;
                    centre.Orientation = (byte)pick.Orientation;
                }
            }
        }

        int degree = centre.Degree;
        // 0x141f36820 lines 1040-1452: only cells with degree < 3 and !isDrill reposition centre (and place DarkChest).
        // Branched cells (degree >= 3) keep _delve_cell.dgr's default centre (40, 40) -> room cell (1, 1).
        if (degree < 3 && !isDrill)
        {
            int maxEast = cell.Completed && footprint >= 2 ? 1 : 2;
            int minX = west is not null ? 1 : 0;
            int maxX = east is not null ? maxEast : 3;
            int minY = south is not null ? 1 : 0;
            int maxY = north is not null ? (cell.Completed ? 1 : 2) : 3;

            int px = rng.Range(minX, maxX);
            int py = rng.Range(minY, maxY);

            if (!cell.Completed && cell.Feature == 0)
            {
                while (px % 3 == 0 && py % 3 == 0)
                {
                    px = rng.Range(minX, maxX);
                    py = rng.Range(minY, maxY);
                }
                int dcRow = rooms.Find(r => rooms.Ref(r, 0) == cell.Biome && rooms.Ref(r, 0x10) == 6);
                if (dcRow >= 0)
                {
                    var candidates = new List<(int X, int Y, byte Orientation)>();
                    if (north is null && py < maxY) candidates.Add((px, rng.Range(py + 1, maxY), 2));
                    if (south is null && minY < py) candidates.Add((px, rng.Range(minY, py - 1), 0));
                    if (east is null && px < maxX) candidates.Add((rng.Range(px + 1, maxX), py, 1));
                    if (west is null && minX < px) candidates.Add((rng.Range(minX, px - 1), py, 3));
                    if (candidates.Count == 0) throw new InvalidOperationException("Failed to place dark chest feature node");

                    string dcArm = rooms.String(dcRow, 0x20);
                    var dcRoom = DungeonRoomSet.Parse(files, dcArm, 1, 255) ?? throw new FileNotFoundException(dcArm);
                    AddInjected(record, dcRoom);

                    var chosen = candidates[rng.Next(candidates.Count)];
                    var dcNode = graph.AddNode((chosen.X * graph.CellWidth / graph.Width, chosen.Y * graph.CellHeight / graph.Height));
                    dcNode.Orientation = chosen.Orientation;
                    dcNode.Tag = dcRoom.Tag;
                    if (!cell.DarkInaccessible) dcNode.Descriptions.Add("accessible");

                    var chain = new List<GraphNode> { dcNode };
                    int stepX = Math.Sign(px - chosen.X);
                    int stepY = Math.Sign(py - chosen.Y);
                    int ux = chosen.X + stepX, uy = chosen.Y + stepY;
                    while (ux != px || uy != py)
                    {
                        chain.Add(graph.AddNode((ux * graph.CellWidth / graph.Width, uy * graph.CellHeight / graph.Height)));
                        ux += stepX;
                        uy += stepY;
                    }
                    chain.Add(centre);
                    for (int k = 1; k < chain.Count; k++)
                    {
                        bool edgeAccessible = k < chain.Count - 1 && !cell.DarkInaccessible;
                        graph.AddEdge(chain[k - 1], chain[k], new GraphEdge
                        {
                            Type = DungeonRoomSet.Rooms,
                            Dungeon = new DungeonEdge { Accessible = edgeAccessible },
                        });
                    }
                }
            }

            centre.X = px * graph.CellWidth / graph.Width;
            centre.Y = py * graph.CellHeight / graph.Height;
        }

        // 0x141f36820 lines 1453-1472 -> 0x141f392d0: insert bend nodes when degree > 1.
        if (degree > 1)
        {
            int cx = graph.Width * centre.X / graph.CellWidth;
            int cy = graph.Height * centre.Y / graph.CellHeight;
            Bend(north, cx + (cx < 3 - northSlot ? 1 : 0), 3);
            Bend(south, cx + (cx < southSlot ? 1 : 0), 0);
            Bend(east, 3, cy + (cy < eastSlot ? 1 : 0));
            Bend(west, 0, cy + (cy < 3 - westSlot ? 1 : 0));
        }

        void Bend(GraphNode? side, int bx, int by)
        {
            if (side is null) return;
            int sx = graph.Width * side.X / graph.CellWidth;
            int sy = graph.Height * side.Y / graph.CellHeight;
            if (sx == bx && sy == by) return;
            var bend = graph.AddNode((graph.CellWidth * bx / graph.Width, graph.CellHeight * by / graph.Height));
            var original = side.Slots.First(e => e is not null)!;
            var copy = original.Copy();
            // 0x141f392d0: re-point original from centre to bend; re-point copy from side to bend.
            if (original.A == centre) original.A = bend;
            else if (original.B == centre) original.B = bend;
            for (int i = 0; i < 4; i++)
                if (centre.Slots[i] == original) { centre.Slots[i] = null; break; }
            for (int i = 0; i < 4; i++)
                if (bend.Slots[i] is null) { bend.Slots[i] = original; break; }
            if (copy.A == side) copy.A = bend;
            else if (copy.B == side) copy.B = bend;
            for (int i = 0; i < 4; i++)
                if (centre.Slots[i] is null) { centre.Slots[i] = copy; break; }
            for (int i = 0; i < 4; i++)
                if (bend.Slots[i] is null) { bend.Slots[i] = copy; break; }
            graph.Edges.Add(copy);
        }
    }

    bool Directional(string type) => files.Edge(type) is { } et &&
        EdgeSplitting.IsDirectional(et, t => files.Edge(t) ?? throw new FileNotFoundException(t));

    /// <summary><c>0x141f54890</c>: unconditionally removes <paramref name="node"/> and its zero-point incident edges
    /// without <see cref="TileGraph.RemoveNode"/>'s merge-through or tag-clearing behavior.</summary>
    static void DeleteNode(TileGraph graph, GraphNode node)
    {
        var gone = new List<GraphEdge>();
        foreach (var e in graph.Edges)
        {
            if (e.A == node)
            {
                if (e.Points.Count == 0) { gone.Add(e); continue; }
                e.A = graph.AddNode(e.Points[0]);
                for (int s = 0; s < 4; s++) if (e.A.Slots[s] is null) { e.A.Slots[s] = e; break; }
                e.Points.RemoveAt(0);
            }
            else if (e.B == node)
            {
                if (e.Points.Count == 0) { gone.Add(e); continue; }
                e.B = graph.AddNode(e.Points[^1]);
                for (int s = 0; s < 4; s++) if (e.B.Slots[s] is null) { e.B.Slots[s] = e; break; }
                e.Points.RemoveAt(e.Points.Count - 1);
            }
        }
        foreach (var e in gone)
        {
            for (int s = 0; s < 4; s++) if (e.A.Slots[s] == e) e.A.Slots[s] = null;
            for (int s = 0; s < 4; s++) if (e.B.Slots[s] == e) e.B.Slots[s] = null;
            graph.Edges.Remove(e);
        }
        graph.Nodes.Remove(node);
    }

    static bool ExitsEqual(RoomExit[] a, RoomExit[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!string.Equals(a[i].Type, b[i].Type, StringComparison.OrdinalIgnoreCase)
                || a[i].Height != b[i].Height || a[i].Chirality != b[i].Chirality)
                return false;
        return true;
    }

    // Cells of the same biome and their joins look up tiles in the same immutable index.
    internal TileStore Tiles(string path)
    {
        if (!tileSets.TryGetValue(path, out var tiles))
            tileSets[path] = tiles = new TileStore(files, files.TileList(path));
        return tiles;
    }

    MasterData GetMaster(string masterPath, Dictionary<string, string> master)
    {
        if (masters.TryGetValue(masterPath, out var cached)) return cached;
        string Resolve(string key) => TerrainText.Resolve(masterPath, master.GetValueOrDefault(key)
            ?? throw new InvalidDataException($"{masterPath}: no {key}"));
        var data = new MasterData(
            Tiles(Resolve("TileSet")),
            files.FillTiles(Resolve("FillTiles")),
            master.TryGetValue("EdgeCombination", out var ecf)
                ? EdgeCombiner.Parse(files.Text(TerrainText.Resolve(masterPath, ecf))!, masterPath)
                : null);
        return masters[masterPath] = data;
    }

    /// <summary><c>0x141f3bd30</c> (vtable +0x28): same-biome sleeve merges (<c>0x141f39d00</c> / <c>0x141f3aaa0</c>),
    /// cross-biome / obstruction seam caps (<c>0x141f3b940</c>), and outer perimeter <c>end_cap.arm</c> sealing via
    /// <c>SpecialRooms</c> row 0 (<c>0x141ff0fa0</c>).</summary>
    internal void Join(TileGrid grid, LevelRandom rng, IReadOnlyList<CellRecord> records)
    {
        if (records.Count < FirstCellRecord + cells.Length) return;
        grid.CheckGrounds = false;
        var caps = new List<(int X, int Y, byte Orientation)>();

        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x;
                var rec = records[FirstCellRecord + i];

                // Horizontal join: cell (x, y) east -> cell (x + 1, y) west.
                if (x + 1 < Width)
                {
                    var cellA = cells[i];
                    if (cellA.Active && (cellA.Connections & 2) != 0)
                    {
                        var cellB = cells[i + 1];
                        var recB = records[FirstCellRecord + i + 1];
                        bool special = cellA.Feature == 3 || cellB.Feature == 5;
                        int eastSlot = (cellA.Portals >> 2) & 3;
                        if (string.Equals(rec.MasterPath, recB.MasterPath, StringComparison.OrdinalIgnoreCase) && !special)
                        {
                            int x1 = Math.Max(rec.X + rec.W, rec.X);
                            int y1 = Math.Max(rec.Y + rec.H, rec.Y);
                            Across(grid, rng, GetMaster(rec.MasterPath, rec.Master), x1 - 1, rec.Y, y1);
                        }
                        else
                        {
                            SealDoor(grid, rng, rec, eastSlot, 1, null);
                            SealDoor(grid, rng, recB, eastSlot, 3, null);
                        }
                    }
                }

                // Vertical join: cell (x, y - 1) south -> cell (x, y) north.
                if (y > 0)
                {
                    int aboveIdx = (y - 1) * Width + x;
                    var above = cells[aboveIdx];
                    if (above.Active && (above.Connections & 1) != 0)
                    {
                        var below = cells[i];
                        var recAbove = records[FirstCellRecord + aboveIdx];
                        bool special = (above.Feature == 4 || below.Feature == 2) && !(above.Drill && below.Drill);
                        int southSlot = above.Portals & 3;
                        bool merged = false;
                        if (string.Equals(recAbove.MasterPath, rec.MasterPath, StringComparison.OrdinalIgnoreCase) && !special)
                        {
                            int x1 = Math.Max(recAbove.X + recAbove.W, recAbove.X);
                            merged = Down(grid, rng, GetMaster(recAbove.MasterPath, recAbove.Master), recAbove.Y, recAbove.X, x1);
                        }
                        if (!merged)
                        {
                            SealDoor(grid, rng, recAbove, southSlot, 0, null);
                            SealDoor(grid, rng, rec, southSlot, 2, null);
                        }
                    }
                }
            }
        }

        // Outer perimeter exits: west/east per row, then north/south per column (0x141f3bd30 lines 232-308).
        for (int y = 0; y < Height; y++)
        {
            int westIdx = y * Width;
            var westCell = cells[westIdx];
            if (westCell.Active && (westCell.Connections & 8) != 0)
                SealDoor(grid, rng, records[FirstCellRecord + westIdx], 3 - (westCell.Portals >> 6), 3, caps);

            int eastIdx = y * Width + (Width - 1);
            var eastCell = cells[eastIdx];
            if (eastCell.Active && (eastCell.Connections & 2) != 0)
                SealDoor(grid, rng, records[FirstCellRecord + eastIdx], (eastCell.Portals >> 2) & 3, 1, caps);
        }
        for (int x = 0; x < Width; x++)
        {
            var northCell = cells[x];
            if (northCell.Active && (northCell.Connections & 4) != 0)
            {
                int slot = northCell.Drill ? 4 : 3 - ((northCell.Portals >> 4) & 3);
                SealDoor(grid, rng, records[FirstCellRecord + x], slot, 2, caps);
            }
            int southIdx = (Height - 1) * Width + x;
            var southCell = cells[southIdx];
            if (southCell.Active && (southCell.Connections & 1) != 0)
            {
                int slot = southCell.Drill && !southCell.DrillEnd ? 4 : southCell.Portals & 3;
                SealDoor(grid, rng, records[FirstCellRecord + southIdx], slot, 0, caps);
            }
        }

        // Seal collected perimeter exits with SpecialRooms[0] (end_cap.arm) via RoomTiler (0x141ff0fa0).
        if (caps.Count > 0)
        {
            string endCapPath = specialRooms is { Count: > 0 } ? specialRooms.String(0, 8) : DefaultEndCapRoom;
            var endCapRoom = files.Room(endCapPath) ?? throw new FileNotFoundException(endCapPath);
            var mainMaster = GetMaster(records[0].MasterPath, records[0].Master);
            var tiler = new RoomTiler(rng, grid, records[0].X, records[0].Y, mainMaster.Tiles);
            foreach (var (cx, cy, orient) in caps)
                tiler.Tilise(endCapRoom, cx - records[0].X, cy - records[0].Y, orient, fillGrounds: true, []);
        }

        grid.CheckGrounds = true;
    }

    static TileKey KeyOf(TileEntry e)
    {
        var k = e.Tile.Key.Clone();
        e.Tile.KeyGrounds.CopyTo(k.Grounds, 0);
        return k.Rotate(e.Orientation);
    }

    static bool OneByOne(TileEntry? e) => e is { IsOrigin: true, Tile: { Width: 1, Height: 1 } };

    bool PlainFill(TileEntry? e) => e is { } t && t.Tile.Tag.Length == 0 && Seams.PlainFill(files, t.Tile);

    /// <summary><c>0x141f39d00</c>: horizontal sleeve merge along column <paramref name="x"/> and <c>x + 1</c>.</summary>
    void Across(TileGrid grid, LevelRandom rng, MasterData master, int x, int y0, int y1)
    {
        for (int y = y0; y < y1; y++)
        {
            var a = grid[x, y];
            var b = grid[x + 1, y];
            if (!OneByOne(a) || !OneByOne(b)) continue;
            var ka = KeyOf(a!.Value);
            var kb = KeyOf(b!.Value);
            MergeEdge(master.Combiner, ka, kb, 2);
            MergeEdge(master.Combiner, ka, kb, 0);
            kb.Edges[3] = ka.Edges[3]; kb.PointA[3] = ka.PointA[3]; kb.PointB[3] = ka.PointB[3];
            kb.Grounds[3] = ka.Grounds[3]; kb.Grounds[0] = ka.Grounds[0];
            ka.Edges[2] = null; ka.PointA[2] = ka.PointB[2] = None;
            ka.Edges[0] = null; ka.PointA[0] = ka.PointB[0] = None;
            ka.Edges[1] = ka.Edges[3]; ka.PointA[1] = ka.PointA[3]; ka.PointB[1] = ka.PointB[3];
            ka.Grounds[2] = ka.Grounds[3]; ka.Grounds[1] = ka.Grounds[0];
            Pick(grid, rng, master, x, y, ka, a.Value, noFill: false);
            Pick(grid, rng, master, x + 1, y, kb, b.Value, noFill: false);
        }
    }

    /// <summary><c>0x141f3aaa0</c>: vertical sleeve merge between row <paramref name="y"/> (above) and <c>y - 1</c>
    /// (below), with <c>0x141f3a3c0</c> left/right end trimming and undo rollback when fewer than 2 columns remain.</summary>
    bool Down(TileGrid grid, LevelRandom rng, MasterData master, int y, int x0, int x1)
    {
        var undo = new List<(int X, int Y, TileDef Tile, int Orientation, short Height)>();
        bool mutated = false;
        if (x0 < x1)
        {
            while (x0 < x1)
            {
                if (TrimEnd(grid, rng, master, x0, y, 1, ref mutated, undo)) break;
                x0++;
            }
            if (mutated) x0++;
        }
        mutated = false;
        if (x0 < x1)
        {
            bool stop;
            int before;
            do
            {
                before = x1;
                x1--;
                stop = TrimEnd(grid, rng, master, x1, y, 3, ref mutated, undo);
            } while (!stop && x0 < x1);
            if (stop) x1 = before;
            if (mutated) x1--;
        }
        if (x0 + 1 >= x1)
        {
            foreach (var u in undo)
                grid.Place(u.Tile, u.Orientation, u.X, u.Y, u.Height, true);
            return false;
        }
        for (int x = x0; x < x1; x++)
        {
            var a = grid[x, y];
            var b = grid[x, y - 1];
            if (!OneByOne(a) || !OneByOne(b)) continue;
            var ka = KeyOf(a!.Value);
            var kb = KeyOf(b!.Value);
            MergeEdge(master.Combiner, ka, kb, 3);
            MergeEdge(master.Combiner, ka, kb, 1);
            kb.Edges[2] = ka.Edges[2]; kb.PointA[2] = ka.PointA[2]; kb.PointB[2] = ka.PointB[2];
            kb.Grounds[3] = ka.Grounds[3]; kb.Grounds[2] = ka.Grounds[2];
            ka.Edges[3] = null; ka.PointA[3] = ka.PointB[3] = None;
            ka.Edges[1] = null; ka.PointA[1] = ka.PointB[1] = None;
            ka.Edges[0] = ka.Edges[2]; ka.PointA[0] = ka.PointA[2]; ka.PointB[0] = ka.PointB[2];
            ka.Grounds[0] = ka.Grounds[3]; ka.Grounds[1] = ka.Grounds[2];
            Pick(grid, rng, master, x, y, ka, a.Value, noFill: false);
            Pick(grid, rng, master, x, y - 1, kb, b.Value, noFill: false);
        }
        return true;
    }

    /// <summary><c>0x141f3a3c0</c>: trims one column of a vertical seam; when both tiles share an edge on
    /// <paramref name="side"/> whose self-combination is null, folds that edge onto the shared seam and re-picks.</summary>
    bool TrimEnd(TileGrid grid, LevelRandom rng, MasterData master, int x, int y, int side, ref bool mutated,
        List<(int X, int Y, TileDef Tile, int Orientation, short Height)> undo)
    {
        if (PlainFill(grid[x, y]) && PlainFill(grid[x, y - 1])) return true;
        int far = (side - 2) & 3;
        if (grid[x, y] is not { } upper || upper.Tile.Key.Rotate(upper.Orientation).Edges[far] is null)
            if (grid[x, y - 1] is not { } lower || lower.Tile.Key.Rotate(lower.Orientation).Edges[far] is null)
                return true;
        var a = grid[x, y];
        var b = grid[x, y - 1];
        if (!OneByOne(a) || !OneByOne(b)) return false;
        var ka = KeyOf(a!.Value);
        var kb = KeyOf(b!.Value);
        if (ka.Edges[side] is not { } ea || !string.Equals(ea, kb.Edges[side], StringComparison.OrdinalIgnoreCase))
            return false;
        if (master.Combiner?.Combine(ea, ea, 0) is not null) return false;

        undo.Add((x, y, a.Value.Tile, a.Value.Orientation, a.Value.HeightOffset));
        undo.Add((x, y - 1, b.Value.Tile, b.Value.Orientation, b.Value.HeightOffset));

        ka.Edges[0] = ka.Edges[side]; ka.PointA[0] = ka.PointA[side]; ka.PointB[0] = ka.PointB[side];
        ka.Edges[side] = null; ka.PointA[side] = ka.PointB[side] = None;
        kb.Edges[2] = kb.Edges[side]; kb.PointA[2] = kb.PointA[side]; kb.PointB[2] = kb.PointB[side];
        kb.Edges[side] = null; kb.PointA[side] = kb.PointB[side] = None;

        // 0x141f3a3c0 lines 235-280 corner ground table: side 1 copies corner 2 -> 1 (ka) and 2 (kb); side 3 copies 3 -> 0 (ka) and 3 (kb).
        if (side == 1)
        {
            ka.Grounds[1] = ka.Grounds[2];
            kb.Grounds[2] = ka.Grounds[1];
        }
        else if (side == 3)
        {
            ka.Grounds[0] = ka.Grounds[3];
            kb.Grounds[3] = ka.Grounds[0];
        }

        Pick(grid, rng, master, x, y, ka, a.Value, noFill: true);
        Pick(grid, rng, master, x, y - 1, kb, b.Value, noFill: true);
        mutated = true;
        return true;
    }

    static void MergeEdge(EdgeCombiner? combiner, TileKey a, TileKey b, int side)
    {
        if (a.Edges[side] is not { } edge) return;
        if (b.Edges[side] is null)
        {
            b.Edges[side] = edge;
            b.PointA[side] = a.PointA[side];
            b.PointB[side] = a.PointB[side];
            return;
        }
        b.Edges[side] = combiner?.Combine(edge, b.Edges[side], 0);
        b.PointA[side] = b.Edges[side] is null ? None : (byte)1;
        b.PointB[side] = None;
    }

    /// <summary><c>0x141f3b940</c>: rewrites the 3 tiles of a Delve cell's open doorway with
    /// <c>delve_connection.et</c> (<c>0x141f3b320</c> corners, <c>0x141f3b600</c> middle) and optionally records an
    /// outer <c>end_cap.arm</c> placement.</summary>
    void SealDoor(TileGrid grid, LevelRandom rng, CellRecord rec, int slot, int side, List<(int X, int Y, byte Orientation)>? caps)
    {
        int x0 = rec.X, y0 = rec.Y;
        int x1 = Math.Max(rec.X + rec.W, rec.X);
        int y1 = Math.Max(rec.Y + rec.H, rec.Y);
        int offset = slot == 4 ? 9 : slot * 6;
        var master = GetMaster(rec.MasterPath, rec.Master);

        switch (side)
        {
            case 0: // south (row y0)
            {
                int u = x0 + 2 + offset;
                SealCorner(grid, rng, master, u, y0, 0, 1, 1);
                SealCorner(grid, rng, master, u + 2, y0, 0, 3, 0);
                SealMiddle(grid, rng, master, u + 1, y0, 3, 1, 0, 1);
                caps?.Add((u, y0 - 3, 2));
                break;
            }
            case 1: // east (col x1 - 1)
            {
                int v = y0 + 2 + offset;
                SealCorner(grid, rng, master, x1 - 1, v, 1, 2, 2);
                SealCorner(grid, rng, master, x1 - 1, v + 2, 1, 0, 1);
                SealMiddle(grid, rng, master, x1 - 1, v + 1, 2, 0, 2, 1);
                caps?.Add((x1, v, 3));
                break;
            }
            case 2: // north (row y1 - 1)
            {
                int u = x0 + 2 + offset;
                SealCorner(grid, rng, master, u, y1 - 1, 2, 1, 2);
                SealCorner(grid, rng, master, u + 2, y1 - 1, 2, 3, 3);
                SealMiddle(grid, rng, master, u + 1, y1 - 1, 3, 1, 3, 2);
                caps?.Add((u, y1, 0));
                break;
            }
            case 3: // west (col x0)
            {
                int v = y0 + 2 + offset;
                SealCorner(grid, rng, master, x0, v, 3, 2, 3);
                SealCorner(grid, rng, master, x0, v + 2, 3, 0, 0);
                SealMiddle(grid, rng, master, x0, v + 1, 2, 0, 3, 0);
                caps?.Add((x0 - 3, v, 1));
                break;
            }
        }
    }

    /// <summary><c>0x141f3b320</c>: doorway corner tile.</summary>
    void SealCorner(TileGrid grid, LevelRandom rng, MasterData master, int x, int y, int side, int edgeSide, int clearGround)
    {
        if (grid[x, y] is not { } orig)
            throw new InvalidOperationException($"Delve cell sleeve door corner tile is not set at ({x}, {y})");
        var key = KeyOf(orig);
        key.Edges[side] = ConnectionEdge;
        key.PointA[side] = 1;
        CombineConnection(master.Combiner, key, edgeSide);
        key.Grounds[clearGround] = null;
        Pick(grid, rng, master, x, y, key, orig, noFill: true);
    }

    /// <summary><c>0x141f3b600</c>: doorway middle tile.</summary>
    void SealMiddle(TileGrid grid, LevelRandom rng, MasterData master, int x, int y, int edgeSideA, int edgeSideB, int clearG0, int clearG1)
    {
        if (grid[x, y] is not { } orig)
            throw new InvalidOperationException($"Delve cell sleeve door middle tile is not set at ({x}, {y})");
        var key = KeyOf(orig);
        CombineConnection(master.Combiner, key, edgeSideA);
        CombineConnection(master.Combiner, key, edgeSideB);
        key.Grounds[clearG0] = null;
        key.Grounds[clearG1] = null;
        Pick(grid, rng, master, x, y, key, orig, noFill: false);
    }

    static void CombineConnection(EdgeCombiner? combiner, TileKey key, int side)
    {
        string? combined = combiner is not null
            ? combiner.Combine(key.Edges[side], ConnectionEdge, 0)
            : (key.Edges[side] is null ? ConnectionEdge : null);
        if (combined is null)
        {
            key.Edges[side] = null;
            key.PointA[side] = None;
            key.PointB[side] = None;
        }
        else
        {
            key.Edges[side] = combined;
            key.PointA[side] = 1;
        }
    }

    /// <summary><c>0x141f39690</c>: re-picks one 1×1 tile for <paramref name="key"/> at (<paramref name="x"/>,
    /// <paramref name="y"/>), matching the client's exact fill-first / height-flatten / IgnoredInKeys fallback order.</summary>
    void Pick(TileGrid grid, LevelRandom rng, MasterData master, int x, int y, TileKey key, TileEntry original, bool noFill)
    {
        if (!noFill && original.Tile.Tag.Length == 0
            && key.Edges.All(e => e is null || files.Edge(e)?.Wildcard == true)
            && key.Grounds.All(g => string.Equals(g, key.Grounds[0], StringComparison.OrdinalIgnoreCase)))
        {
            if (PickFill(rng, master.Fills, key.Grounds[0]) is { } fillTile)
            {
                grid.Place(fillTile, rng.Next(8), x, y, original.HeightOffset, true);
                return;
            }
            throw new InvalidOperationException($"Cannot find matching tile key to connect Delve cell at ({x}, {y}): {key}");
        }

        var choices = master.Tiles.Candidates(original.Tile.Tag, key);
        if (choices.Count == 0 && key.Grounds.Any(g => g is not null && ((files.Ground(g)?.Flags ?? 0) & 1) == 0))
        {
            var flat = key.Clone();
            for (int c = 0; c < 4; c++)
                if (flat.Grounds[c] is { } g && ((files.Ground(g)?.Flags ?? 0) & 1) == 0) flat.Heights[c] = 0;
            choices = master.Tiles.Candidates(original.Tile.Tag, flat);
        }
        if (choices.Count > 0)
        {
            int roll = rng.Next(choices.Sum(c => c.Weight));
            var chosen = choices[^1];
            foreach (var c in choices) { if (roll < c.Weight) { chosen = c; break; } roll -= c.Weight; }
            grid.Place(chosen.Tile, chosen.Orientation < 8 ? chosen.Orientation : rng.Next(8), x, y, original.HeightOffset, true);
            return;
        }

        if (key.Grounds.Any(g => files.Ground(g) is { IgnoredInKeys: true }))
        {
            var stripped = key.Clone();
            for (int c = 0; c < 4; c++)
                if (files.Ground(stripped.Grounds[c]) is { IgnoredInKeys: true }) stripped.Grounds[c] = null;
            Pick(grid, rng, master, x, y, stripped, original, noFill: true);
            return;
        }

        throw new InvalidOperationException($"Cannot find matching tile key to connect Delve cell at ({x}, {y}): {key}");
    }

    /// <summary><c>0x141f39470</c> / <c>0x141f5f2e0</c>: picks a 1×1 fill tile from all lists in FillTiles matching
    /// <paramref name="ground"/> on corner 0, with strict flag checks when ground is null or has flag 4.</summary>
    TileDef? PickFill(LevelRandom rng, Dictionary<string, List<(int Weight, string Path, int Orientation)>> fills, string? ground)
    {
        bool strict = ground is null || ((files.Ground(ground)?.Flags ?? 0) & 4) != 0;
        var found = new List<(TileDef Tile, int Weight)>();
        foreach (var list in fills.Values)
            foreach (var (weight, path, _) in list)
                if (weight != 0 && path.EndsWith(".tdt", StringComparison.OrdinalIgnoreCase) && files.Tile(path) is { } t
                    && t.Width == 1 && t.Height == 1
                    && string.Equals(t.KeyGrounds[0], ground, StringComparison.OrdinalIgnoreCase)
                    && (!strict || (files.TileFlags(path) & 0xc0) == 0xc0 && (FirstSlotF(path) & 8) == 0))
                    found.Add((t, weight));
        int total = found.Sum(f => f.Weight);
        int roll = rng.Next(total);
        if (total == 0) return null;
        foreach (var (tile, weight) in found)
        {
            if (roll < weight) return tile;
            roll -= weight;
        }
        return found[^1].Tile;
    }

    int FirstSlotF(string path) => files.Walk(path) is { SubTiles.Length: > 0 } w ? w.SubTiles[0].F : 0;
}
