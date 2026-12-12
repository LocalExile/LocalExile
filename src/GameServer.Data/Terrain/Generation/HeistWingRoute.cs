using GameServer.Core;
using Point = (int X, int Y);

namespace GameServer.Data.Terrain.Generation;

/// <summary>A contract's ordered rooms in wing cells. The main path is followed by the reward branches.</summary>
public sealed record HeistWingRoute(int Intro, bool Flipped, IReadOnlyList<HeistWingRoute.Room> Rooms)
{
    public readonly record struct Room(int Row, Point Origin, Point? Entry, int Parent = -1, int Door = 0, int Reward = -1, bool Turned = false);

    // The shared introduction uses the separate wing index 0xff. +0x18 is its minimum
    // level, +0x1c the reservoir weight, +0x31 the number of wings (0x141f44c40).
    static int IntroFor(int area, int level, uint seed)
    {
        var random = new TinyMt(seed, 0xffu);
        int intro = -1;
        uint total = 0;
        foreach (var room in ClientTables.Table("HeistIntroAreas").By("HeistAreasKey")[area])
        {
            int weight = room.Int("__col3");
            if (room.Int("__col2") > level || weight <= 0 || room.Int("__col8") != 1) continue;
            total += (uint)weight;
            if (random.Pick(total) < weight) intro = room.Index;
        }
        return intro;
    }

    // Wing zero of a regular contract, or of a quest contract (quest = its HeistQuestContracts row, 0x141f3da40's
    // contract argument). The factory at 0x141d92b30 defaults to generation format 1.
    // 0x1424c2700 selects the last matching level. 0x141f44270 seeds each wing separately.
    public static HeistWingRoute? Build(int area, int level, uint seed, int job, bool includeBranches = false, ClientRow? quest = null)
    {
        var generation = ClientTables.Table("HeistGeneration").Where(r => r.Int("__col1") == 1
            && r.Int("Level") <= level).ToArray();
        if (generation.Length == 0) return null;
        var row = generation[^1];
        var random = new TinyMt(seed, 0u);
        // A quest can skip the inbound (+0x6d) or outbound (+0x6e) obstacles, and fix the inbound count and
        // main path length (u32 +0x74, which the schema splits across __col13 and __col14) and the inbound
        // doors (+0xe6).
        bool noInbound = false, noOutbound = false, noSides = false;
        int fixedCount = 0, fixedDoors = 0, goal = -1, fixedEntrance = -1, fixedIntro = -1;
        if (quest is { } q)
        {
            (noInbound, noOutbound, noSides) = (q.Int("__col10") != 0, q.Int("__col11") != 0, q.Int("__col26") != 0);
            fixedCount = (int)((uint)q.Int("__col13") >> 8 | (uint)q.Int("__col14") << 24);
            fixedDoors = q.Int("__col28");
            (goal, fixedEntrance, fixedIntro) = (q.IntOrNull("HeistRoomsKey1") ?? -1, q.IntOrNull("HeistRoomsKey2") ?? -1,
                q.IntOrNull("HeistIntroAreasKey") ?? -1);
        }
        // 0x141f3da40 draws the four job obstacle counts before choosing the entrance.
        // A fixed range consumes no draw. Later placement uses these counts for rooms and doors.
        int incoming = noInbound ? 0 : fixedCount != 0 ? fixedCount : random.Range(row.Int("__col6"), row.Int("__col7"));
        int inDoors = noInbound ? 0 : fixedDoors != 0 ? fixedDoors : random.Range(row.Int("__col17"), row.Int("__col18"));
        int outgoing = noOutbound ? 0 : random.Range(row.Int("__col8"), row.Int("__col9"));
        int outDoors = noOutbound ? 0 : random.Range(row.Int("__col19"), row.Int("__col20"));

        // 0x141f40c90 indexes rooms by local id. +0x55 excludes quest overrides.
        var rooms = ClientTables.Table("HeistRooms").By("HeistAreasKey")[area]
            .Where(r => r.Int("__col11") == 0).OrderBy(r => r.Int("Id")).ToArray();
        // A quest's entrance (HeistRoomsKey2, +0xea) replaces the draw.
        ClientRow entrance;
        if (fixedEntrance >= 0) entrance = ClientTables.Table("HeistRooms")[fixedEntrance];
        else
        {
            var entrances = rooms.Where(r => r.Int("__col5") == 0).ToArray();
            if (entrances.Length == 0) return null;
            entrance = entrances[random.Range(0, entrances.Length - 1)];
        }
        bool flipped = (random.Next() & 1) != 0;

        // The regular goal pool in 0x141f41fe0 uses a weight-100 reservoir over matching job rooms.
        // A quest contract's room (HeistRoomsKey1, +0x4d) is the goal without a draw.
        uint total = 0;
        foreach (var room in goal >= 0 ? [] : rooms)
        {
            if (room.Int("__col5") != 1 || room.Int("__col10") != 0
                || job != room.IntOrNull("HeistJobsKey1")) continue;
            total += 100;
            if (random.Pick(total) < 100) goal = room.Index;
        }
        if (goal < 0) return null;
        int length = fixedCount != 0 ? fixedCount : random.Range(row.Int("__col2"), row.Int("__col3"));
        // 0x141f44270: a quest's introduction (HeistIntroAreasKey, +0xd6) replaces the draw.
        int intro = fixedIntro >= 0 ? fixedIntro : IntroFor(area, level, seed);
        if (intro < 0) return null;
        var main = Pack(intro, ref random, rooms, entrance, flipped, ClientTables.Table("HeistRooms")[goal], length);
        if (!includeBranches || main is null) return main;
        var path = main.Rooms.ToList();
        // 0x141f417b0 counts a placed room's jobs against the obstacles: a regular goal's inbound job
        // uses one, and a quest goal room has no job.
        var goalRoom = ClientTables.Table("HeistRooms")[goal];
        int incomingLeft = goalRoom.IntOrNull("HeistJobsKey1") is null ? incoming : incoming - 1;
        int outgoingLeft = goalRoom.IntOrNull("HeistJobsKey2") is null ? outgoing : outgoing - 1;
        var doors = ClientTables.Table("HeistDoors").Where(r => r.IntOrNull("HeistAreasKey") != area
            && (r.IntOrNull("HeistJobsKey1") == job || r.IntOrNull("HeistJobsKey2") == job)).ToArray();
        Obstacles(ref random, rooms, path, doors, incomingLeft, inDoors, "HeistJobsKey1", job);
        Obstacles(ref random, rooms, path, doors, outgoingLeft, outDoors, "HeistJobsKey2", job);
        var sides = rooms.Where(r => r.Int("__col5") == 3).ToArray();
        var rewards = ClientTables.Table("HeistChestRewardTypes").Where(r => r.Int("MinLevel") <= level
            && r.Int("MaxLevel") >= level && r.Int("__col11") != 2 && r.Int("Weight") > 0
            && r.Ints("HeistJobsKey").Contains(job)).ToArray();
        int count = random.Range(row.Int("__col4"), row.Int("__col5"));
        if (noSides) count = 0; // +0xd5 caps the side rooms at none.
        if (sides.Length == 0 || rewards.Length == 0) return null;
        var table = ClientTables.Table("HeistRooms");
        var occupied = path.SelectMany(r =>
        {
            var size = Size(table[r.Row]);
            return Cells(r.Origin, r.Turned ? (size.Y, size.X) : size);
        }).ToHashSet();
        for (int n = 0; n < count; n++)
        {
            var side = sides[random.Range(0, sides.Length - 1)];
            if (Size(side) != (1, 1)) return null;
            int door = 0, reward = -1;
            uint weight = 0;
            int chance = row.Int("__col10");
            if (chance >= 100 || random.Pick(100) < chance)
                foreach (var type in doors)
                    if (type.IntOrNull("HeistJobsKey1") == job && random.Pick(weight += 100) < 100)
                        door = type.Index;
            weight = 0;
            foreach (var type in rewards)
            {
                uint w = (uint)type.Int("Weight");
                if (random.Pick(weight += w) < w) reward = type.Index;
            }
            // 0x141f429d0 samples a free edge on the main path, excluding both endpoints.
            // Distinct edges can lead to the same cell. The chosen edge determines the door.
            weight = 0;
            int parent = -1;
            Point position = default;
            for (int i = 1; i <= length; i++)
                foreach (var cell in Exits(path[i] with { Entry = null }, Size(table[path[i].Row]), occupied))
                    if (random.Pick(weight += 100) < 100) (parent, position) = (i, cell);
            if (parent < 0) return null;
            random.Pick(100); // 0x141f41b90: even a 1×1 room has a reservoir of origins.
            path.Add(new(side.Index, position, position, parent, door, reward));
            occupied.Add(position);
        }
        return main with { Rooms = path };

        // 0x141f42720 fits job rooms to equal-sized neutral placements. Unused room
        // requirements join the job doors; 0x141f425b0 picks among unassigned connections.
        static void Obstacles(ref TinyMt random, ClientRow[] rooms, List<Room> path, ClientRow[] doors,
            int roomCount, int doorCount, string column, int job)
        {
            var table = ClientTables.Table("HeistRooms");
            if (!doors.Any(d => d.IntOrNull(column) == job))
            {
                roomCount += doorCount;
                doorCount = 0;
            }
            while (roomCount > 0)
            {
                int row = -1, slot = -1;
                uint weight = 0;
                foreach (var type in rooms)
                {
                    if (type.Int("__col5") != 2 || type.IntOrNull(column) != job) continue;
                    for (int i = 1; i < path.Count - 1; i++)
                    {
                        var r = table[path[i].Row];
                        if (r.IntOrNull("HeistJobsKey1") is not null || r.IntOrNull("HeistJobsKey2") is not null
                            || Size(type) != Size(r)) continue;
                        if (random.Pick(weight += 100) < 100) (row, slot) = (type.Index, i);
                    }
                }
                if (row < 0) break;
                path[slot] = path[slot] with { Row = row };
                roomCount--;
            }
            for (int n = 0; n < roomCount + doorCount; n++)
            {
                int row = -1, slot = -1;
                uint weight = 0;
                foreach (var type in doors)
                {
                    if (type.IntOrNull(column) != job) continue;
                    for (int i = 1; i < path.Count; i++)
                        if (path[i].Door == 0 && random.Pick(weight += 100) < 100) (row, slot) = (type.Index, i);
                }
                if (slot < 0) break;
                path[slot] = path[slot] with { Door = row };
            }
        }
    }

    // 0x141f3da40. A failed extension restarts at the entrance with the same length
    // and endpoints, consuming further draws from the wing's stream (0x141f42250).
    static HeistWingRoute? Pack(int intro, ref TinyMt random, ClientRow[] rooms,
        ClientRow entrance, bool flipped, ClientRow goal, int length)
    {
        // The filler pool groups neutral rooms by size, retaining local id order within a group.
        var pool = rooms.Where(r => r.Int("__col5") == 2 && r.IntOrNull("HeistJobsKey1") is null
                && r.IntOrNull("HeistJobsKey2") is null)
            .GroupBy(Size).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        if (length > 0 && pool.Length == 0) return null;
        var path = new Room[length + 2];
        path[0] = new(entrance.Index, default, null);
        var occupied = new HashSet<Point>();
        for (int attempt = 0; attempt < 100; attempt++)
        {
            occupied.Clear();
            var size = Size(entrance);
            occupied.UnionWith(Cells(default, size));
            for (int i = 1; i < path.Length; i++)
            {
                var previous = path[i - 1];
                if (Pick(ref random, Exits(previous, size, occupied)) is not { } entry) break;
                var room = goal;
                if (i <= length)
                {
                    var group = pool[random.Range(0, pool.Length - 1)];
                    room = group[random.Range(0, group.Length - 1)];
                }
                size = Size(room);
                // 0x141f41b90 considers every origin containing the entry, in row-major order.
                IEnumerable<Point> Options(Point dimensions) =>
                    Cells((entry.X - dimensions.X + 1, entry.Y - dimensions.Y + 1), dimensions)
                        .Where(at => !Cells(at, dimensions).Any(occupied.Contains));
                var options = Options(size).ToList();
                int upright = options.Count;
                // The rotated footprint competes in the same reservoir for rectangular vaults.
                if (size.X != size.Y) options.AddRange(Options((size.Y, size.X)));
                if (Pick(ref random, options) is not { } origin) break;
                bool turned = options.IndexOf(origin) >= upright;
                if (turned) size = (size.Y, size.X);
                path[i] = new(room.Index, origin, entry, i - 1, Turned: turned);
                if (i == path.Length - 1) return new(intro, flipped, path);
                occupied.UnionWith(Cells(origin, size));
            }
        }
        return null;
    }

    static Point Size(ClientRow room) => (room.Int("__col6"), room.Int("__col7"));

    static Point? Pick(ref TinyMt random, IEnumerable<Point> cells)
    {
        Point? chosen = null;
        uint weight = 0;
        foreach (var cell in cells)
            if (random.Pick(weight += 100) < 100) chosen = cell;
        return chosen;
    }

    static IEnumerable<Point> Cells(Point origin, Point size)
    {
        for (int y = origin.Y; y < origin.Y + size.Y; y++)
            for (int x = origin.X; x < origin.X + size.X; x++)
                yield return (x, y);
    }

    // 0x141f59280 visits the outside perimeter clockwise. Larger rooms cannot
    // immediately exit beside their incoming door.
    static IEnumerable<Point> Exits(Room room, Point size, HashSet<Point> occupied)
    {
        var (x, y) = room.Origin;
        IEnumerable<Point> Perimeter()
        {
            for (int i = 0; i < size.X; i++) yield return (x + i, y - 1);
            for (int i = 0; i < size.Y; i++) yield return (x + size.X, y + i);
            for (int i = size.X - 1; i >= 0; i--) yield return (x + i, y + size.Y);
            for (int i = size.Y - 1; i >= 0; i--) yield return (x - 1, y + i);
        }

        foreach (var cell in Perimeter())
        {
            if (occupied.Contains(cell)) continue;
            if (size.X >= 2 && size.Y >= 2 && room.Entry is { } entry
                && Math.Abs(cell.X - entry.X) + Math.Abs(cell.Y - entry.Y) == 1) continue;
            yield return cell;
        }
    }
}
