using System.Buffers.Binary;
using GameServer.Core;
using Point = (int X, int Y);

namespace GameServer.Data.Terrain.Generation;

sealed class HeistGeneration
{
    public const string PluginId = "HeistPlugin";
    readonly HeistWingRoute route;
    readonly ClientRow intro, biome;
    readonly (int W, int H) introSize, mainSize, wingSize;
    readonly Point min, offset;
    readonly ClientTable rooms = ClientTables.Table("HeistRooms");

    // Regular contracts, and quest contracts (HeistQuestContracts) with a rogue's quest objective, Adiyah or Kurai.
    public static bool Supports(ReadOnlySpan<byte> state) =>
        state is [_, _, _, _, 1, var row, var objective, 1, 3, <= 8, >= 1 and <= 5, 1, < 11, 0, 1, _, 0, 0] && state[12] == state[15]
        && (row is <= 3 or (>= 5 and <= 9) ? objective < 41 && state[12] < 9
            : Quest(row) is not null && objective < ClientTables.TableOrEmpty("HeistObjectives").Count);

    // A quest contract's HeistQuestContracts row; null for a regular contract.
    static ClientRow? Quest(int contractRow) => ClientTables.TableOrEmpty("HeistQuestContracts")
        .Where(q => q.IntOrNull("HeistContractsKey") == contractRow).Select(q => (ClientRow?)q).FirstOrDefault();

    public HeistGeneration(AreaInfo area, byte[] state)
    {
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(state);
        biome = ClientTables.Table("HeistAreas")[ClientTables.Table("HeistContracts")[state[5]].Int("HeistAreasKey")];
        if (!biome.Ints("WorldAreasKeys").Contains(area.WorldAreaRow)) throw new InvalidDataException("Wrong Heist area");
        route = HeistWingRoute.Build(biome.Index, area.Level, seed, state[9], true, Quest(state[5]))
            ?? throw new InvalidDataException("Cannot place the contract's wing");
        intro = ClientTables.Table("HeistIntroAreas")[route.Intro];
        min = (route.Rooms.Min(r => r.Origin.X), route.Rooms.Min(r => r.Origin.Y));
        wingSize = (route.Rooms.Max(r => r.Origin.X + Size(r).W) - min.X,
            route.Rooms.Max(r => r.Origin.Y + Size(r).H) - min.Y);
        // 0x141f43510: convert the two graphs' outer bounds to the main graph's units,
        // then minimise the combined rectangle (0x141f43b10). The introduction leads.
        int step = biome.Int("__col9") - biome.Int("__col11");
        int Scale(int n, int units, int margin, int overlap) =>
            ((units - overlap) * n + 2 * margin + overlap - biome.Int("__col11") + step - 1) / step;
        int Intro(int n) => Scale(n, intro.Int("__col5"), intro.Int("__col6"), intro.Int("__col7"));
        int Wing(int n) => Scale(n, biome.Int("__col9"), biome.Int("__col10"), biome.Int("__col11"));
        introSize = (Intro(intro.Int("__col9")), Intro(intro.Int("__col10")));
        int w = Wing(wingSize.W), h = Wing(wingSize.H);
        var horizontal = (W: introSize.W + w, H: Math.Max(introSize.H, h));
        var vertical = (W: Math.Max(introSize.W, w), H: introSize.H + h);
        bool across = horizontal.W * horizontal.H <= vertical.W * vertical.H;
        offset = across ? (introSize.W, 0) : (0, introSize.H);
        mainSize = across ? horizontal : vertical;
    }

    (int W, int H) Size(HeistWingRoute.Room room) => room.Turned
        ? (rooms[room.Row].Int("__col7"), rooms[room.Row].Int("__col6"))
        : (rooms[room.Row].Int("__col6"), rooms[room.Row].Int("__col7"));

    public (int W, int H)? SizeOf(int record) => record switch { 0 => mainSize, 2 => wingSize, _ => null };

    public void Prepare(TileGraph graph, int record)
    {
        if (record == 1)
        {
            // 0x141f45f40 / 0x141f60bd0: stably move the nodes east and south
            // of the entrance to the front. A diagonal tie favours the vertical axis.
            if (graph.Nodes.FirstOrDefault(n => n.Tag == "entrance") is { } start)
                graph.Nodes = [.. graph.Nodes.OrderByDescending(n => Math.Abs(n.X - start.X) > Math.Abs(n.Y - start.Y)
                    ? n.X > start.X : n.Y > start.Y)];
            var transition = graph.Nodes.First(n => n.Tag == biome.Text("Id") || graph.Nodes.Count == 1);
            transition.Descriptions.RemoveAll(d => d.StartsWith("telepad") || d.StartsWith("teleport"));
            transition.Descriptions.AddRange(["telepad1", "teleport2-%areaname%"]);
            return;
        }
        if (SizeOf(record) is not { } size) return;
        graph.Width = size.W;
        graph.Height = size.H;
        if (record != 0) return;
        graph.Nodes.Add(new GraphNode { X = 11, Y = 11, Tag = "graph", Orientation = 0,
            Descriptions = [intro.Text("DGRFile")!, introSize.W.ToString(), introSize.H.ToString()] });
        graph.Nodes.Add(new GraphNode { X = 11 + 23 * offset.X, Y = 11 + 23 * offset.Y, Tag = "graph", Orientation = 0,
            Descriptions = [biome.Text("DGRFile")!, (wingSize.W + 1).ToString(), (wingSize.H + 1).ToString()] });
    }

    readonly List<(int Row, Point From, Point To)> doors = [];
    TileStore? tiles;

    // The door tile at the midpoint of the connected cells is replaced after
    // outer fill, keeping its key and height. Escape locks face the reverse way.
    public void Join(TileGrid grid, LevelRandom rng)
    {
        if (tiles is null) throw new InvalidOperationException("Heist wing missing");
        int margin = biome.Int("__col10"), unit = biome.Int("__col9"), step = unit - biome.Int("__col11");
        foreach (var (row, from, to) in doors)
        {
            int x = offset.X * step + margin + unit / 2 + (from.X + to.X - 2 * min.X) * step / 2;
            int y = offset.Y * step + margin + unit / 2 + (from.Y + to.Y - 2 * min.Y) * step / 2;
            var old = grid[x, y] ?? throw new InvalidOperationException("Heist door tile missing");
            var type = ClientTables.Table("HeistDoors")[row];
            var variants = tiles.Candidates(type.Text("__col1")!, old.Tile.Key.Rotate(old.Orientation));
            if (variants.Count == 0) throw new InvalidOperationException($"Missing Heist door {type.Text("Id")}");
            int direction = from.X > to.X ? 1 : from.X < to.X ? 3 : from.Y > to.Y ? 2 : 0;
            if (type.IntOrNull("HeistJobsKey1") is null && type.IntOrNull("HeistJobsKey2") is not null)
                direction ^= 2;
            var pick = Pick(variants);
            grid.Place(pick.Tile, direction, x - old.OffsetX, y - old.OffsetY, old.HeightOffset, true);

            // 0x141f49a30 searches a five-tile strip on each side of the doorway for
            // vents and levers. The first untagged tile with a compatible key wins.
            int dx = to.X - from.X, dy = to.Y - from.Y;
            foreach (string tag in type.Texts("__col5")) Accessory(tag, x - dx, y - dy);
            foreach (string tag in type.Texts("__col6")) Accessory(tag, x + dx, y + dy);

            void Accessory(string tag, int cx, int cy)
            {
                for (int i = -2; i <= 2; i++)
                {
                    int u = cx + i * Math.Abs(dy), v = cy + i * Math.Abs(dx);
                    if (grid[u,v] is not { IsOrigin: true } tile || tile.Tile.Tag.Length != 0) continue;
                    var options = tiles.Candidates(tag, tile.Tile.Key.Rotate(tile.Orientation));
                    if (options.Count == 0) continue;
                    var choice = Pick(options);
                    grid.Place(choice.Tile, choice.Orientation, u, v, tile.HeightOffset, true);
                    return;
                }
            }
        }

        (TileDef Tile, int Orientation) Pick(List<(TileDef Tile, int Orientation, int Weight)> options)
        {
            int roll = (int)rng.Next((uint)options.Sum(o => o.Weight));
            foreach (var option in options)
                if ((roll -= option.Weight) < 0) return (option.Tile, option.Orientation);
            throw new InvalidDataException("Empty Heist door pool");
        }
    }

    public void SetTiles(int record, TileStore store)
    {
        if (record == 2) tiles = store;
    }

    public void Place(int record, DungeonMap map, DungeonRoomSet set, LevelRandom rng)
    {
        if (record != 2) return;
        const string normal = "Metadata/Terrain/Leagues/Heist/PathRooms.et";
        const string incoming = "Metadata/Terrain/Leagues/Heist/PathRoomsIn.et";
        const string outgoing = "Metadata/Terrain/Leagues/Heist/PathRoomsOut.et";
        var exits = route.Rooms.Select(r => new string?[2 * (Size(r).W + Size(r).H)]).ToArray();
        int main = route.Rooms.TakeWhile(r => r.Reward < 0).Count();
        for (int i = 1; i < route.Rooms.Count; i++)
        {
            var room = route.Rooms[i];
            var parent = route.Rooms[room.Parent];
            var (x, y) = room.Entry!.Value;
            var (w, h) = Size(parent);
            var adjacent = (Math.Clamp(x, parent.Origin.X, parent.Origin.X + w - 1), Math.Clamp(y, parent.Origin.Y, parent.Origin.Y + h - 1));
            doors.Add((room.Door, adjacent, (x, y)));
            Connect(i, adjacent, incoming);
            Connect(room.Parent, (x, y), i < main ? outgoing : normal);
        }
        for (int i = 0; i < route.Rooms.Count; i++)
        {
            var room = route.Rooms[i];
            var (w, h) = Size(room);
            string path = rooms[room.Row].Text("ARMFile")!;
            var tag = set.All.First(r => string.Equals(path, r.Path, StringComparison.OrdinalIgnoreCase)).Tag;
            var variants = set.Variants(tag, map.Directional).Where(v => v.W == w && v.H == h).ToArray();
            bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            var match = variants.Where(v => v.Exits.Select(x => x.Type).SequenceEqual(exits[i], StringComparer.OrdinalIgnoreCase)).ToArray();
            if (match.Length == 0)
                match = variants.Where(v => v.Exits.Zip(exits[i]).All(e => e.Second is null || Same(e.First.Type, e.Second))).ToArray();
            // Direction matters along the job itself. A side reward is also accessible through
            // a spare inbound or outbound exit (0x141f48a30, 0x141f47f10).
            if (match.Length == 0)
                match = variants.Where(v => v.Exits.Zip(exits[i]).All(e => e.Second is null ||
                    (e.Second == normal ? e.First.Type is not null : Same(e.First.Type, e.Second)))).ToArray();
            if (match.Length == 0) throw new InvalidDataException($"No fitting Heist room {path} {tag} {string.Join(",",exits[i])}");
            var v = match[rng.Next((uint)match.Length)];
            var placed = map.Place(v.Room, v.Orientation, w, h, room.Origin.X - min.X, room.Origin.Y - min.Y, 0,
                i == 0 ? ["teleport1-HeistEscapeRouteLabel", "telepad2"] : [], null, true, true, 1, 0, null);
            // 0x141f47f10 retains only requested connections, even if the selected variant offers more.
            for (int k = 0; k < exits[i].Length; k++) placed.Exits[k].Type = exits[i][k];
        }

        void Connect(int index, Point outside, string type)
        {
            var r = route.Rooms[index];
            var (w, h) = Size(r);
            int x = outside.X - r.Origin.X, y = outside.Y - r.Origin.Y;
            int slot = y < 0 ? x : x >= w ? w + y : y >= h ? 2 * w + h - 1 - x : 2 * (w + h) - 1 - y;
            var row = rooms[r.Row];
            bool job = row.IntOrNull("HeistJobsKey1") is not null || row.IntOrNull("HeistJobsKey2") is not null;
            exits[index][slot] = job && index < main - 1 ? type : normal;
        }
    }
}
