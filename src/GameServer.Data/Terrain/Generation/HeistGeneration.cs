using GameServer.Core;
using Point = (int X, int Y);

namespace GameServer.Data.Terrain.Generation;

sealed class HeistGeneration
{
    public const string PluginId = "HeistPlugin";
    readonly ClientRow biome;
    readonly HeistLayout.Map plan;
    readonly (int W, int H) mainSize;
    readonly ClientTable rooms = ClientTables.Table("HeistRooms");
    readonly List<Part> parts = [];
    readonly int introCount;

    public int IntroRecord => plan.IntroRecord;
    public string? BossArea => plan.BossArea is int row ? ClientTables.Table("WorldAreas")[row].Text("Id") : null;
    int PartIndex(int record) => record - IntroRecord;
    int WingIndex(int record) => PartIndex(record) - introCount;

    sealed class Part(string path, Point size, Point extent, Point min = default)
    {
        public readonly string Path = path;
        public readonly Point Size = size, Extent = extent, Min = min;
        public Point At;
        public int Right => At.X + Extent.X;
        public int Bottom => At.Y + Extent.Y;
    }

    public static bool Supports(ReadOnlySpan<byte> state) => HeistLayout.Read(state) is not null;

    public HeistGeneration(AreaInfo area, byte[] state)
    {
        biome = ClientTables.Table("HeistAreas").First(a => a.Ints("WorldAreasKeys").Contains(area.WorldAreaRow));
        plan = HeistLayout.Read(state)?.Place(biome.Index, area.Level, area.HardMode)
            ?? throw new InvalidDataException("Cannot place the Heist wings");
        introCount = plan.Intros.Count;
        int step = biome.Int("__col9") - biome.Int("__col11");
        int Scale(int n, int units, int margin, int overlap) =>
            ((units - overlap) * n + 2 * margin + overlap - biome.Int("__col11") + step - 1) / step;
        foreach (var entry in plan.Intros)
        {
            var intro = ClientTables.Table("HeistIntroAreas")[entry.Row];
            int Intro(int n) => Scale(n, intro.Int("__col5"), intro.Int("__col6"), intro.Int("__col7"));
            Point size = (intro.Int("__col9"), intro.Int("__col10"));
            parts.Add(new(intro.Text("DGRFile")!, size, (Intro(size.X), Intro(size.Y))));
        }
        foreach (var wing in plan.Wings)
        {
            var bounds = wing.Route.Footprint;
            Point min = (bounds.Min(r => r.Origin.X), bounds.Min(r => r.Origin.Y));
            Point size = (bounds.Max(r => r.Origin.X + Size(r).W) - min.X, bounds.Max(r => r.Origin.Y + Size(r).H) - min.Y);
            int Wing(int n) => Scale(n, biome.Int("__col9"), biome.Int("__col10"), biome.Int("__col11"));
            parts.Add(new(biome.Text("DGRFile")!, size, (Wing(size.X), Wing(size.Y)), min));
        }
        mainSize = Pack();
    }

    // 0x141f43510, 0x141f43b10. Pack the wings first, then each introduction. The client
    // keeps the first minimum-area rectangle, preferring the right edge to the bottom edge.
    Point Pack()
    {
        int width = 0, height = 0;
        var placed = new List<Part>();
        foreach (var part in parts.Skip(introCount).Concat(parts.Take(introCount)))
        {
            int best = int.MaxValue;
            foreach (var other in placed)
            {
                Try(other.Right, other.At.Y);
                Try(other.At.X, other.Bottom);
            }
            width = Math.Max(width, part.Right);
            height = Math.Max(height, part.Bottom);
            placed.Add(part);

            void Try(int x, int y)
            {
                int right = x + part.Extent.X, bottom = y + part.Extent.Y;
                int cost = Math.Max(width, right) * Math.Max(height, bottom);
                if (cost >= best || placed.Any(p => x < p.Right && y < p.Bottom && p.At.X < right && p.At.Y < bottom)) return;
                best = cost;
                part.At = (x, y);
            }
        }
        var first = parts[0];
        bool flipX = width - first.Right < first.At.X, flipY = height - first.Size.Y < 2 * first.At.Y;
        foreach (var part in parts)
        {
            if (flipX) part.At.X = width - part.Right;
            if (flipY) part.At.Y = height - part.Bottom;
        }
        for (int pass = 0; pass < 2; pass++)
            foreach (var other in parts.Skip(1).Take(introCount - 1))
                if (other.Size == first.Size && other.At.X <= first.At.X && other.At.Y <= first.At.Y
                    && (pass == 0 ? other.At.X < first.At.X : other.At.Y < first.At.Y))
                    (first.At, other.At) = (other.At, first.At);
        return (width, height);
    }

    (int W, int H) Size(HeistWingRoute.Room room) => room.Turned
        ? (rooms[room.Row].Int("__col7"), rooms[room.Row].Int("__col6"))
        : (rooms[room.Row].Int("__col6"), rooms[room.Row].Int("__col7"));

    public (int W, int H)? SizeOf(int record) => record == 0 ? mainSize :
        WingIndex(record) < 0 ? null : parts[PartIndex(record)].Size;

    public void Prepare(TileGraph graph, int record)
    {
        if (record >= IntroRecord && WingIndex(record) < 0)
        {
            var intro = plan.Intros[PartIndex(record)];
            // 0x141f45f40 / 0x141f60bd0: stably move the nodes east and south
            // of the entrance to the front. A diagonal tie favours the vertical axis.
            if (record == IntroRecord && graph.Nodes.FirstOrDefault(n => n.Tag == "entrance") is { } start)
                graph.Nodes = [.. graph.Nodes.OrderByDescending(n => Math.Abs(n.X - start.X) > Math.Abs(n.Y - start.Y)
                    ? n.X > start.X : n.Y > start.Y)];
            if (record != IntroRecord)
                foreach (var n in graph.Nodes) n.Descriptions.RemoveAll(d => d.StartsWith("default"));
            int slot = 0;
            foreach (var transition in graph.Nodes.Where(n => n.Tag == biome.Text("Id") || graph.Nodes.Count == 1))
            {
                if (slot >= plan.Wings.Count) { transition.Exist = 0; continue; }
                transition.Descriptions.RemoveAll(d => d.StartsWith("telepad") || d.StartsWith("teleport"));
                int pad = record == IntroRecord ? plan.Wings[slot].ReturnPad : intro.Pad;
                int target = record == IntroRecord ? plan.Wings[slot].EntryPad : intro.Target;
                transition.Descriptions.AddRange([$"telepad{pad}", $"teleport{target}-%areaname%"]);
                if (slot == 0 && !string.IsNullOrEmpty(intro.EntranceTag)) transition.Tag = intro.EntranceTag;
                slot++;
            }
            return;
        }
        if (SizeOf(record) is not { } size) return;
        graph.Width = size.W;
        graph.Height = size.H;
        if (record != 0) return;
        foreach (var part in parts)
            graph.Nodes.Add(new GraphNode
            {
                X = 11 + 23 * part.At.X, Y = 11 + 23 * part.At.Y, Tag = "graph", Orientation = 0,
                Descriptions = [part.Path, part.Extent.X.ToString(), part.Extent.Y.ToString()]
            });
    }

    readonly List<(int Row, Point From, Point To, Part Part)> doors = [];
    TileStore? tiles;

    // The door tile at the midpoint of the connected cells is replaced after
    // outer fill, keeping its key and height. Escape locks face the reverse way.
    public void Join(TileGrid grid, LevelRandom rng)
    {
        if (tiles is null) throw new InvalidOperationException("Heist wing missing");
        int margin = biome.Int("__col10"), unit = biome.Int("__col9"), step = unit - biome.Int("__col11");
        foreach (var (row, from, to, part) in doors)
        {
            Point offset = part.At, min = part.Min;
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
        if (WingIndex(record) >= 0) tiles = store;
    }

    public void Place(int record, DungeonMap map, DungeonRoomSet set, LevelRandom rng)
    {
        if (WingIndex(record) < 0) return;
        var wing = plan.Wings[WingIndex(record)];
        var route = wing.Route;
        var part = parts[PartIndex(record)];
        Point min = part.Min;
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
            doors.Add((room.Door, adjacent, (x, y), part));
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
                i == 0 ? [$"teleport{wing.ReturnPad}-HeistEscapeRouteLabel", $"telepad{wing.EntryPad}"]
                    : i == main - 1 && BossArea is { } boss ? ["link", $"subarea={boss}"]
                    : room.Reward == 0 ? [$"teleport{wing.EscapePad}-HeistEscapeRouteLabel"] : [], null, true, true, 1, 0, null);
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
