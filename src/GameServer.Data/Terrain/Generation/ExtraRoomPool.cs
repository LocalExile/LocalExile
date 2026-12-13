namespace GameServer.Data.Terrain.Generation;

/// <summary>A row of Data/ExtraTerrainFeatures.dat as the pool holds it: id (+0), rooms (+8, .arm), tiles (+0x18,
/// .tdt / .tst), room orientations (+0x39, 8 = any), the linked row added with it (+0x49), the world area it leads to (+0x51,
/// a WorldAreas row: a sub-area, <c>0x14204dd90</c>), the oversize flag (+0x61: a room injector's size check,
/// <c>0x142108750</c>) and the injected room's descriptions (+0x29: "link", "sidearea", "maptrial", "telepad5" …).</summary>
sealed record ExtraFeatureRow(string Name, IReadOnlyList<string> Rooms, IReadOnlyList<string> Tiles, IReadOnlyList<int> Orientations,
    int Link, int WorldArea, bool Oversize, IReadOnlyList<string> Descriptions)
{
    /// <summary><c>0x142108a70</c>'s orientation mask of the row: 0 (any) when it lists 8, else a bit per orientation.</summary>
    public int Mask => Orientations.Contains(8) ? 0 : Orientations.Aggregate(0, (m, o) => m | 1 << (o & 31));
}

/// <summary>The generator's extra room pool (+0x40, <c>0x141d8e4d0</c> …): the extra terrain features' rows waiting for
/// a place (+0x48, in the order the features rolled), the rooms injected into mission rooms (+0, 0x28-byte entries:
/// room, orientation, row), how many subgraph weight is left to share the rows over (+0x140) and how many rows the
/// current subgraph may place (+0x144).</summary>
sealed class ExtraRoomPool
{
    public readonly List<ExtraFeatureRow> Rows = [];
    public readonly List<(DungeonRoom Room, int Orientation, ExtraFeatureRow Row)> Injected = [];
    public int Total, Share;

    /// <summary>The shrine count the features rolled (generator +0x188 / pool +0x148), less the shrines placed.</summary>
    public int Shrines;

    /// <summary>The shrines placed (+0x14a).</summary>
    public int ShrinesPlaced;

    readonly TerrainCache _files;
    RawDat? _table;

    /// <summary>The pool's own tile store (+0x90, <c>0x141d8e4d0</c>): populated from each added row's <c>.tdt</c> and
    /// <c>.tst</c> files and queried as the fallback store when a master's <see cref="TileStore"/> has no tile for a
    /// room slot (<c>0x141fef200</c>, <c>0x141ff0fa0</c>, <c>0x1420f5c10</c>). Tiles stay when their row leaves.</summary>
    public TileStore TileStore { get; }

    ExtraRoomPool(TerrainCache files)
    {
        _files = files;
        TileStore = new TileStore(files);
    }

    RawDat Table => _table ??= new RawDat(_files.Raw("Data/ExtraTerrainFeatures.datc64") ?? throw new FileNotFoundException("Data/ExtraTerrainFeatures.datc64"));

    /// <summary><c>0x142050dc0</c>'s adds (<c>0x141f2f390</c>: by id): every rolled feature that is a row, in roll order.
    /// The features without a row (the Vaal side area flag, the discoverable hideout, the shrine count) stay out.</summary>
    public static ExtraRoomPool Create(TerrainCache files, IEnumerable<ExtraTerrainFeatures.Feature> features)
    {
        var list = features.ToList();
        var pool = new ExtraRoomPool(files) { Shrines = Count(list, "(shrines)") };
        foreach (var f in list)
            if (!f.Name.StartsWith('(') && f.Name != ExtraTerrainFeatures.VaalSideArea) pool.Add(f.Name, f.Count);
        return pool;

        static int Count(List<ExtraTerrainFeatures.Feature> l, string name) => l.Where(f => f.Name == name).Sum(f => f.Count);
    }

    ExtraFeatureRow Row(int row) => new(Table.String(row, 0), Table.StringList(row, 8), Table.StringList(row, 0x18),
        Table.I32List(row, 0x39), Table.Ref8(row, 0x49), Table.Ref(row, 0x51), Table.Bool(row, 0x61), Table.StringList(row, 0x29));

    /// <summary>AddExtraTerrainFeature by id: <see cref="Add(ExtraFeatureRow, int)"/> for the row named
    /// <paramref name="name"/>.</summary>
    public void Add(string name, int count)
    {
        int row = Table.Find(r => Table.String(r, 0) == name);
        if (row < 0) throw new InvalidDataException($"no ExtraTerrainFeatures row {name}");
        Add(Row(row), count);
    }

    /// <summary><c>0x141d8e4d0</c>: <paramref name="count"/> copies of the row at the end of the list (its tiles go to the
    /// pool's own tile store, +0x90), then the row it links to, as many times. The Shrine row is capped by the shrine
    /// count: with the Shrine rows already waiting or injected (<c>0x141d8e370</c>), at most that many; none, and the
    /// link is not added either.</summary>
    void Add(ExtraFeatureRow row, int count)
    {
        if (count == 0) return;
        if (row.Rooms.Count == 0) return;
        // 0x141d8e4d0: load the row's .tdt (weight 1, mask 0xff via 0x141d84b80) and .tst (0x141d84590) entries into
        // the pool's own tile store (+0x90), once per Add call.
        foreach (string path in row.Tiles)
        {
            if (path.EndsWith(".tdt", StringComparison.OrdinalIgnoreCase))
            {
                TileStore.Add(1, path, 0xff);
                HasTiles = true;
            }
            else if (path.EndsWith(".tst", StringComparison.OrdinalIgnoreCase))
            {
                TileStore.Add(_files.TileList(path));
                HasTiles = true;
            }
        }
        if (row.Name == Shrine)
        {
            int have = Rows.Count(r => r.Name == Shrine) + Injected.Count(i => i.Row.Name == Shrine);
            if (Shrines < have + count) count = Math.Max(0, Shrines - have);
            if (count == 0) return;
        }
        for (int i = 0; i < count; i++) Rows.Add(row);
        if (row.Link >= 0) Add(Row(row.Link), count);
    }

    /// <summary>A row added tiles to the pool's tile store (+0x90): the second store a fill room's tagged slot falls
    /// back to (<c>0x141fef200</c>). The tiles stay when their row leaves.</summary>
    public bool HasTiles { get; private set; }

    /// <summary><c>0x141d8f230</c>: the subgraph's share of the rows by its weight (its master's +0x152): all of them
    /// when no weight is left to share by; else rows × weight / left, plus one when <c>Next(left)</c> falls below the
    /// remainder; the weight is then taken from what is left.</summary>
    public void Spread(int weight, LevelRandom rng)
    {
        if (Total == 0)
        {
            Share = Rows.Count;
            return;
        }
        if (weight == 0)
        {
            Share = 0;
            return;
        }
        weight = Math.Min(weight, Total);
        Share = Rows.Count * weight / Total;
        int rest = Rows.Count * weight % Total;
        if (rest != 0 && rng.Next((uint)Total) < (uint)rest) Share++;
        Total -= weight;
    }

    /// <summary><c>0x141d8e950</c>: the row leaves the list (its first copy); with <paramref name="counted"/> the
    /// share drops by one.</summary>
    public void Remove(ExtraFeatureRow row, bool counted)
    {
        Rows.Remove(row);
        if (counted && Share != 0) Share--;
    }

    /// <summary><c>0x141d8e950</c> given the row named <paramref name="name"/> (the table's row: its first copy in the
    /// list, none waiting is a no-op).</summary>
    public void Remove(string name, bool counted)
    {
        int i = Rows.FindIndex(r => r.Name == name);
        if (i < 0) return;
        Rows.RemoveAt(i);
        if (counted && Share != 0) Share--;
    }

    /// <summary>The pool's placed rooms (+0x60, <c>0x141d8e240</c>): map rectangles of the unique rooms and shrines
    /// placed. The overlays keep off them (exclusion bit 0x20, <c>0x142004a90</c>).</summary>
    public readonly List<(int X0, int Y0, int X1, int Y1)> Placed = [];

    /// <summary>The rows of the placed rooms (+0x60 entries' +0), where a placing pass gives one.</summary>
    public readonly List<ExtraFeatureRow> PlacedRows = [];

    /// <summary><c>0x141d8e240</c>: a room of w × h at map (x, y) was placed for a row.</summary>
    public void RoomPlaced(int x, int y, int w, int h, ExtraFeatureRow? row = null)
    {
        Placed.Add((x, y, x + w, y + h));
        if (row is not null) PlacedRows.Add(row);
    }

    /// <summary><c>0x141d8f030</c>: a shrine room was placed. The shrine count drops by one (not below 0), the placed
    /// count goes up, and the first Shrine row leaves the list (the share stays). A shrine with a size (map position and
    /// turned size) goes to the placed rooms; the layout's shrine rooms (<c>0x142109d90</c>) give none here (their
    /// position is the shrine object's, the size not ported).</summary>
    public void ShrinePlaced(int x = 0, int y = 0, int w = 0, int h = 0)
    {
        if (w > 0 && h > 0) RoomPlaced(x, y, w, h);
        if (Shrines != 0) Shrines--;
        ShrinesPlaced++;
        int i = Rows.FindIndex(r => r.Name == Shrine);
        if (i >= 0) Rows.RemoveAt(i);
    }

    const string Shrine = "Shrine";

    /// <summary>The ExtraTerrainFeatures row the Vaal side area adds to the pool when a graph has no side area nodes.
    /// <see cref="ExtraTerrainFeatures.VaalSideArea"/> is the roll's flag name ("(vaal side area)"), which is no row:
    /// the pool's <see cref="Add(string, int)"/> and <see cref="Remove(string, bool)"/> take a row's name.</summary>
    public const string VaalSideAreaRow = "VaalSideArea";

    /// <summary><c>0x141d8eae0</c>: an injected room whose turned size is w × h, <c>Next(count)</c> among them (in list
    /// order); it leaves the list. Null when none fits.</summary>
    public (DungeonRoom Room, int Orientation, ExtraFeatureRow Row)? Take(int w, int h, LevelRandom rng)
    {
        var fits = Injected.Where(i => Orientation.Size(i.Orientation, i.Room.Def!.Width, i.Room.Def.Height) == (w, h)).ToList();
        if (fits.Count == 0) return null;
        var pick = fits[(int)rng.Next((uint)fits.Count)];
        Injected.Remove(pick);
        return pick;
    }
}
