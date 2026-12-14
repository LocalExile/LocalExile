using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Point = (int X, int Y);

namespace GameServer.Data.Terrain.Generation;

/// <summary>A contract's ordered rooms in wing cells. The main path is followed by the reward branches.</summary>
public sealed record HeistWingRoute(int Intro, bool Flipped, IReadOnlyList<HeistWingRoute.Room> Rooms)
{
    public readonly record struct Room(int Row, Point Origin, Point? Entry, int Parent = -1, int Door = 0, int Reward = -1, bool Turned = false,
        bool Revealed = true);

    // Hidden branches occupy space while the wing is laid out, even when it never draws those rooms.
    internal IReadOnlyList<Room> Footprint { get; init; } = Rooms;

    // The shared introduction uses the separate wing index 0xff. +0x18 is its minimum
    // level, +0x1c the reservoir weight, +0x31 the number of wings (0x141f44c40).
    internal static int IntroFor(int area, int level, uint seed, int wings, int index = 0xff)
    {
        var random = new TinyMt(seed, (uint)index);
        int intro = -1;
        uint total = 0;
        foreach (var room in ClientTables.Table("HeistIntroAreas").By("HeistAreasKey")[area])
        {
            int weight = room.Int("__col3");
            if (room.Int("__col2") > level || weight <= 0 || room.Int("__col8") != wings) continue;
            total += (uint)weight;
            if (random.Pick(total) < weight) intro = room.Index;
        }
        return intro;
    }

    // Regular contract, wing zero. The factory at 0x141d92b30 defaults to generation format 1.
    // 0x1424c2700 selects the last matching level. 0x141f44270 seeds each wing separately.
    public static HeistWingRoute? Build(int area, int level, uint seed, int job, bool includeBranches = false) =>
        Build(area, level, seed, 0, new(true, [new((byte)job, 1)], [], []), IntroFor(area, level, seed, 1),
            false, null, includeBranches);

    internal static HeistWingRoute? Build(int area, int level, uint seed, int index, HeistWing wing, int intro,
        bool blueprint, ClientRow? quest, bool includeBranches = true, bool hardMode = false)
    {
        if (intro < 0) return null;
        var generation = ClientTables.Table("HeistGeneration").Where(r => r.Int("__col1") == 1
            && r.Int("Level") <= level).ToArray();
        if (generation.Length == 0) return null;
        var row = generation[^1];
        var random = new TinyMt(seed, (uint)index);
        // 0x141f3da40 draws the four job obstacle counts before choosing the entrance.
        // A fixed range consumes no draw. Later placement uses these counts for rooms and doors.
        bool noIn = quest?.Int("__col10") == 1, noOut = quest?.Int("__col11") == 1;
        int roomOverride = (quest?.Int("__col13") ?? 0) >> 8;
        int doorOverride = quest?.Int("__col28") ?? 0;
        int incoming = noIn ? 0 : roomOverride > 0 ? roomOverride : random.Range(row.Int("__col6"), row.Int("__col7"));
        int inDoors = noIn ? 0 : doorOverride > 0 ? doorOverride : random.Range(row.Int("__col17"), row.Int("__col18"));
        int outgoing = noOut ? 0 : random.Range(row.Int("__col8"), row.Int("__col9"));
        int outDoors = noOut ? 0 : random.Range(row.Int("__col19"), row.Int("__col20"));

        // 0x141f40c90 indexes rooms by local id. +0x55 excludes quest overrides.
        var rooms = ClientTables.Table("HeistRooms").By("HeistAreasKey")[area]
            .Where(r => r.Int("__col11") == 0).OrderBy(r => r.Int("Id")).ToArray();
        var entrances = rooms.Where(r => r.Int("__col5") == 0).ToArray();
        if (entrances.Length == 0) return null;
        var table = ClientTables.Table("HeistRooms");
        // When a branch cannot fit the client retries this wing alone. Keep the
        // obstacle counts and advance the same RNG from the failed edge search.
        for (int attempt = 0; attempt < 100; attempt++)
        {
            var route = TryPlace(ref random, incoming, outgoing, out bool crowded);
            if (!crowded) return route;
        }
        return null;

        bool Has(int? key) => key is int job && wing.Jobs.Any(j => j.Row == job);

        HeistWingRoute? TryPlace(ref TinyMt random, int incoming, int outgoing, out bool crowded)
        {
            crowded = false;
            var entrance = quest?.IntOrNull("HeistRoomsKey2") is int forcedEntry
                ? table[forcedEntry] : entrances[random.Range(0, entrances.Length - 1)];
            bool flipped = (random.Next() & 1) != 0;

            // 0x141f41fe0 keeps independent reservoirs for job and neutral goals, preferring a job goal.
            int goal = quest?.IntOrNull("HeistRoomsKey1") ?? -1;
            for (int bp = blueprint ? 1 : 0; bp >= 0 && goal < 0; bp--)
            {
                int neutral = -1;
                uint total = 0, neutralWeight = 0;
                foreach (var room in rooms)
                {
                    if (room.Int("__col5") != 1 || room.Int("__col10") != bp) continue;
                    var a = room.IntOrNull("HeistJobsKey1");
                    var b = room.IntOrNull("HeistJobsKey2");
                    if (a == null && b == null)
                    {
                        if (random.Pick(neutralWeight += 100) < 100) neutral = room.Index;
                    }
                    else if ((a == null || Has(a)) && (b == null || Has(b)) && random.Pick(total += 100) < 100)
                        goal = room.Index;
                }
                if (goal < 0) goal = neutral;
            }
            if (goal < 0) return null;
            int length = roomOverride > 0 ? roomOverride : random.Range(row.Int("__col2"), row.Int("__col3"));
            var main = Pack(intro, ref random, rooms, entrance, flipped, table[goal], length);
            if (!includeBranches || main is null) return main;
            var path = main.Rooms.ToList();
            // 0x141f417b0 counts the job at the objective against the inbound obstacles.
            var doors = ClientTables.Table("HeistDoors").Where(r => r.IntOrNull("HeistAreasKey") != area
                && (Has(r.IntOrNull("HeistJobsKey1")) || Has(r.IntOrNull("HeistJobsKey2")))).ToArray();
            if (table[goal].IntOrNull("HeistJobsKey1") is not null) incoming--;
            if (table[goal].IntOrNull("HeistJobsKey2") is not null) outgoing--;
            Obstacles(ref random, rooms, path, doors, incoming, inDoors, "HeistJobsKey1");
            Obstacles(ref random, rooms, path, doors, outgoing, outDoors, "HeistJobsKey2");
            var sides = rooms.Where(r => r.Int("__col5") == 3).ToArray();
            var escapes = rooms.Where(r => r.Int("__col5") == 5).ToArray();
            // World +0xd7 reaches 0x141f430c0 through 0x141f45440 and 0x141f3da40.
            // Excluding the other mode before the weighted draw also preserves the branch RNG.
            var rewards = ClientTables.Table("HeistChestRewardTypes").Where(r => r.Int("MinLevel") <= level
                && r.Int("MaxLevel") >= level && r.Int("__col11") != (hardMode ? 1 : 2) && r.Int("Weight") > 0
                && r.Ints("HeistJobsKey").Any(job => Has(job))).ToArray();
            int count = blueprint ? wing.Rooms.Count : quest?.Int("__col26") == 1 ? 0
                : random.Range(row.Int("__col4"), row.Int("__col5"));
            if (sides.Length == 0 || !blueprint && count > 0 && rewards.Length == 0) return null;
            var occupied = path.SelectMany(r =>
            {
                var size = Size(table[r.Row]);
                return Cells(r.Origin, r.Turned ? (size.Y, size.X) : size);
            }).ToHashSet();
            for (int n = 0; n < count; n++)
            {
                var branch = blueprint ? wing.Rooms[n] : null;
                var choices = branch?.Row == 0 ? escapes : sides;
                if (choices.Length == 0) return null;
                var side = choices[random.Range(0, choices.Length - 1)];
                if (Size(side) != (1, 1)) return null;
                int door = 0, reward = -1;
                uint weight = 0;
                int chance = row.Int("__col10");
                if (chance >= 100 || random.Pick(100) < chance)
                    foreach (var type in doors)
                        if (Has(type.IntOrNull("HeistJobsKey1")) && random.Pick(weight += 100) < 100)
                            door = type.Index;
                weight = 0;
                if (branch is not null) reward = branch.Row;
                else foreach (var type in rewards)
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
                if (parent < 0)
                {
                    crowded = true;
                    return null;
                }
                random.Pick(100); // 0x141f41b90: even a 1×1 room has a reservoir of origins.
                path.Add(new(side.Index, position, position, parent, door, reward, Revealed: branch?.Revealed ?? true));
                occupied.Add(position);
            }
            if (wing.Jobs.Count > 1)
            {
                // Once the vault consumes the final room of a direction, 0x141f417b0
                // removes that job-room pool before it attempts substitutions.
                var replacements = rooms.Where(r => r.Int("__col5") == 2
                    && (incoming > 0 || r.IntOrNull("HeistJobsKey1") == null)
                    && (outgoing > 0 || r.IntOrNull("HeistJobsKey2") == null)).ToArray();
                if (!CoverJobs(ref random, wing, path, doors, replacements)) return null;
            }
            return main with { Footprint = path, Rooms = path.Where(r => r.Revealed).ToArray() };
        }

        // 0x141f42720 fits job rooms to equal-sized neutral placements. Unused room
        // requirements join the job doors; 0x141f425b0 picks among unassigned connections.
        // A job without its doors turns them into rooms only when it rolled a room too.
        void Obstacles(ref TinyMt random, ClientRow[] rooms, List<Room> path, ClientRow[] doors,
            int roomCount, int doorCount, string column)
        {
            var table = ClientTables.Table("HeistRooms");
            if (roomCount > 0 && !doors.Any(d => Has(d.IntOrNull(column))))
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
                    if (type.Int("__col5") != 2 || !Has(type.IntOrNull(column))) continue;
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
                    if (!Has(type.IntOrNull(column))) continue;
                    for (int i = 1; i < path.Count; i++)
                        if (path[i].Door == 0 && random.Pick(weight += 100) < 100) (row, slot) = (type.Index, i);
                }
                if (slot < 0) break;
                path[slot] = path[slot] with { Door = row };
            }
        }
    }

    // 0x141f3da40. The objective itself does not satisfy the job coverage check.
    // For each missing job, first try replacing a duplicate of the same kind and direction.
    // Otherwise turn a free connection into a door for that job. Hidden branches count here.
    static bool CoverJobs(ref TinyMt random, HeistWing wing, List<Room> path, ClientRow[] doors, ClientRow[] rooms)
    {
        var doorTable = ClientTables.Table("HeistDoors");
        var roomTable = ClientTables.Table("HeistRooms");
        var slots = new SortedDictionary<int, List<int>[]>();
        void Track(ClientRow row, int i, int kind)
        {
            int? entry = row.IntOrNull("HeistJobsKey1"), exit = row.IntOrNull("HeistJobsKey2");
            if ((entry ?? exit) is not int job) return;
            if (!slots.TryGetValue(job, out var lists)) slots.Add(job, lists = [[], [], [], []]);
            lists[kind + (entry == null ? 1 : 0)].Add(i);
        }
        for (int i = 1; i < path.Count; i++)
        {
            var room = roomTable[path[i].Row];
            if (room.Int("__col5") == 2) Track(room, i, 2);
            Track(doorTable[path[i].Door], i, 0);
        }
        foreach (var job in wing.Jobs)
        {
            if (slots.ContainsKey(job.Row)) continue;
            int inDoor = -1, outDoor = -1;
            bool placed = false;
            for (int kind = 0; kind < 4; kind++)
            {
                int candidate = -1;
                uint total = 0;
                foreach (var row in kind < 2 ? doors : rooms)
                {
                    if (row.IntOrNull(kind % 2 == 0 ? "HeistJobsKey1" : "HeistJobsKey2") == job.Row
                        && random.Pick(total += 100) < 100) candidate = row.Index;
                }
                if (candidate < 0) continue;
                if (kind == 0) inDoor = candidate;
                if (kind == 1) outDoor = candidate;
                var repeated = slots.Values.Select(v => v[kind]).FirstOrDefault(v => v.Count > 1);
                if (repeated == null) continue;
                int i = repeated[random.Range(0, repeated.Count - 1)];
                if (kind >= 2 && Size(roomTable[path[i].Row]) != Size(roomTable[candidate])) continue;
                path[i] = kind < 2 ? path[i] with { Door = candidate } : path[i] with { Row = candidate };
                placed = true;
                break;
            }
            if (placed) continue;
            int door = inDoor >= 0 ? inDoor : outDoor;
            if (door < 0) return false;
            uint weight = 0;
            int chosen = -1;
            for (int i = 1; i < path.Count; i++)
                if (path[i].Door == 0 && random.Pick(weight += 100) < 100) chosen = i;
            if (chosen < 0) return false;
            path[chosen] = path[chosen] with { Door = door };
        }
        return true;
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
                // A rotated and an upright rectangle can share an origin. Keep the selected
                // reservoir slot, not the first matching coordinate.
                int pick = -1;
                for (int j = 0; j < options.Count; j++)
                    if (random.Pick((uint)(j + 1) * 100) < 100) pick = j;
                if (pick < 0) break;
                var origin = options[pick];
                bool turned = pick >= upright;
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
