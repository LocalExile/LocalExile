using System.Collections.Concurrent;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;

/// <summary>
/// The day's Labyrinth (roadmap world.md "The Labyrinth", the day's layout): its seed, the layout the client builds from
/// it (<see cref="LabyrinthLayout"/>), the area each room is played in, and the labyrinth node an area's extra data names
/// (<c>0x141ecdad0</c> flag 0x08; with it the client applies the room's LabyrinthNodeOverrides and secrets, and the
/// server's level generator must too, <see cref="ServerLevels"/>).
/// The official server's daily seed and its pick of a room's area are not in the client; poelab.com's layouts show both:
/// the seed is the UTC day's number since 1970, the same for every tier (<c>Game_LAB_SEED</c> overrides it), and a room's
/// area is one of its LabyrinthAreas row's areas for the difficulty (<see cref="LabyrinthLayout.AreaPick"/>).
/// </summary>
public static class LabyrinthDay
{
    static readonly ConcurrentDictionary<(uint Seed, int Difficulty), Day> Days = new();

    /// <summary>A built day: its layout and each node's WorldAreas Id.</summary>
    public sealed record Day(LabyrinthLayout Layout, IReadOnlyList<string?> Areas);

    /// <summary>The day and difficulty selected at the plaza, with the first room's area hash.</summary>
    public sealed record Entry(uint Seed, int Difficulty, ushort Destination)
    {
        /// <summary>The select window's option beyond the difficulty (C→S 0x212's high nibble: a LabyrinthBonusItems row,
        /// 1-based; 0 none), kept with the run for the rules to read back (<see cref="OptionOf"/>).</summary>
        public int Option { get; init; }

        /// <summary>The level the run's rooms are played at; 0: each area's own WorldAreas level.</summary>
        public int Level { get; init; }
    }

    public static Entry? EntryFor(uint seed, int difficulty) =>
        For(seed, difficulty).Areas.FirstOrDefault() is { } first && AreaTransitionCatalog.HashOf(first) is ushort hash
            ? new(seed, difficulty, hash) : null;

    /// <summary>Today's seed.</summary>
    public static uint Seed =>
        uint.TryParse(Environment.GetEnvironmentVariable("Game_LAB_SEED"), out uint fixedSeed) ? fixedSeed
            : (uint)(DateTime.UtcNow.Date - DateTime.UnixEpoch).Days;

    /// <summary>The difficulty a Labyrinth area belongs to (1 Normal … 4 Eternal) by its id, or null.</summary>
    public static int? DifficultyOf(string areaId) =>
        areaId.StartsWith("1_Labyrinth", StringComparison.Ordinal) ? 1
        : areaId.StartsWith("2_Labyrinth", StringComparison.Ordinal) ? 2
        : areaId.StartsWith("3_Labyrinth", StringComparison.Ordinal) ? 3
        : areaId.StartsWith("EndGame_Labyrinth", StringComparison.Ordinal) ? 4 : null;

    /// <summary>The last room of a Labyrinth (LabyrinthAreas FinalBoss1-3: <c>N_Labyrinth_boss_K_end</c>, some with a
    /// <c>_#</c>): Izaro's last arena and behind it the Ascendancy Chamber (boss_ascendancy.arm: the font, the portal out).</summary>
    public static bool IsChamber(string areaId) => DifficultyOf(areaId) is not null
        && areaId.Contains("_Labyrinth_boss_", StringComparison.Ordinal) && areaId.Contains("_end", StringComparison.Ordinal);

    /// <summary>The day's layout for a difficulty, with its rooms' areas.</summary>
    public static Day For(uint seed, int difficulty) => Days.GetOrAdd((seed, difficulty), key => Build(key.Seed, key.Difficulty));

    /// <summary>The labyrinth node of an instance: the room of a run played at this (area, seed) (<see cref="Enter"/>),
    /// else the first room of today's layout played in the area (a /goto), or null when the area is not in today's
    /// Labyrinth (it is then generated and sent without one, as before).</summary>
    public static LabyrinthNodeKey? NodeFor(string areaId, uint instanceSeed) =>
        RunRooms.TryGetValue((areaId, instanceSeed), out var room) ? room : NodeFor(areaId);

    /// <summary>The first room of today's layout played in the area, or null.</summary>
    public static LabyrinthNodeKey? NodeFor(string areaId)
    {
        if (DifficultyOf(areaId) is not int difficulty) return null;
        uint seed = Seed;
        Day day;
        try { day = For(seed, difficulty); }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException)
        {
            Console.WriteLine($"[gateway] labyrinth day {seed}: {ex.Message}");
            return null;
        }
        int index = day.Areas.ToList().IndexOf(areaId);
        return index < 0 ? null : new LabyrinthNodeKey(seed, day.Layout.Nodes[index].Row, difficulty);
    }

    // A character's run (ours, kept while the server runs): the day and tier it is of, each room's instance and seed, the
    // rooms been in (the map's progress) and the room now. It starts at the plaza's way in and ends when the character is
    // anywhere but one of its rooms (a portal or a death's way to town, the plaza, another area).
    sealed class Run(uint seed, int difficulty)
    {
        public readonly uint Seed = seed;
        public readonly int Difficulty = difficulty;
        public int Option { get; init; }
        public int Level { get; init; }
        public readonly Dictionary<int, (ulong Instance, uint Seed)> Rooms = [];
        public readonly HashSet<int> Visited = [];
        // Rooms a glyph statue showed without the character having been in them (Reveal).
        public readonly HashSet<int> Revealed = [];
        // Izaro's Aspirant's Trials won (their sections' numbers, 1 …): the map's Izaro icons go.
        public readonly HashSet<int> Izaro = [];
        public readonly HashSet<uint> Darkshrines = [];
        public readonly HashSet<int> Trinkets = [];
        public volatile bool HasTrinkets;
        // What his trials' mechanics left on him for the later ones (LabyrinthSecretEffects Ids: a statue still on, a
        // gargoyle alive), with the trial that left it.
        public readonly Dictionary<string, int> Carried = new(StringComparer.Ordinal);
        public int Node = -1;
        public long Number = Interlocked.Increment(ref runs);
    }
    static long runs;
    static readonly ConcurrentDictionary<string, Run> Runs = new(StringComparer.Ordinal);
    // Which room of a run an instance is (its area and the seed the run gave it): its generation and 0x1d's node.
    static readonly ConcurrentDictionary<(string Area, uint Seed), LabyrinthNodeKey> RunRooms = new();
    // The option and level of the run a room's instance belongs to (Entry.Option, Entry.Level), when it has either.
    static readonly ConcurrentDictionary<(string Area, uint Seed), (int Option, int Level)> RunRoomOptions = new();

    /// <summary>The plaza option (<see cref="Entry.Option"/>) of the run a room's instance belongs to, or 0.</summary>
    public static int OptionOf(string areaId, uint instanceSeed) =>
        RunRoomOptions.TryGetValue((areaId, instanceSeed), out var o) ? o.Option : 0;

    /// <summary>The level a room's instance is played at: its run's <see cref="Entry.Level"/>, else 0 (the area's own).</summary>
    public static int LevelOf(string areaId, uint instanceSeed) =>
        RunRoomOptions.TryGetValue((areaId, instanceSeed), out var o) ? o.Level : 0;

    /// <summary>The level an area's instance is played at: a Labyrinth run's (<see cref="LevelOf"/>), else the area's
    /// WorldAreas level.</summary>
    public static int AreaLevel(string areaId, uint instanceSeed) =>
        LevelOf(areaId, instanceSeed) is > 0 and var level ? level : ServerLevels.AreaLevel(areaId);

    public static bool HasDarkshrine(string? character, uint effect)
    {
        if (character is null || !Runs.TryGetValue(character, out var run)) return false;
        lock (run) return run.Darkshrines.Contains(effect);
    }

    public static void GainDarkshrine(string? character, uint effect)
    {
        if (character is not null && Runs.TryGetValue(character, out var run))
            lock (run) run.Darkshrines.Add(effect);
    }

    public static int TrinketFor(string area, uint seed)
    {
        if (NodeFor(area, seed) is not { } node) return -1;
        var day = For(node.Seed, node.Difficulty);
        int index = IndexOf(day, node.Row);
        if (index < 0) return -1;
        foreach (var room in IzaroRooms(day))
            if (room.Node >= index)
                return day.Layout.Nodes[room.Node].Secret1 switch
                {
                    8 => 0, 10 or 12 or 14 or 16 => 1, 20 or 22 or 24 or 26 => 2,
                    44 => 5, 42 => 7, _ => -1,
                };
        return -1;
    }

    static volatile bool anyTrinkets;

    public static bool HasAnyTrinket(string? character) =>
        anyTrinkets && character is not null && Runs.TryGetValue(character, out var run) && run.HasTrinkets;

    public static bool ChangeTrinket(string? character, int row, bool grant)
    {
        if (row < 0 || character is null || !Runs.TryGetValue(character, out var run)) return false;
        lock (run)
        {
            bool changed = grant ? run.Trinkets.Add(row) : run.Trinkets.Remove(row);
            run.HasTrinkets = run.Trinkets.Count > 0;
            if (run.HasTrinkets) anyTrinkets = true;
            return changed;
        }
    }

    static int IndexOf(Day day, int row) => day.Layout.Nodes.ToList().FindIndex(n => n.Row == row);

    /// <summary>The way to a room of a run from a transition: the plaza's way in starts a new run of the selected day
    /// and difficulty at its first room; an exit of a run's room goes to its neighbour in the layout (the exit's
    /// <paramref name="entrance"/> N: the N-th connection, else the neighbour played in the exit's area), its instance
    /// when the run has been there, else a new one at a seed the run picks, so the server knows its room.
    /// Null: not a run's way (an ordinary transfer).</summary>
    public static PendingTransfer? Transfer(string character, string fromArea, uint fromSeed, string? sourceType, ushort destination, string? destinationArea,
        int? entrance = null, Entry? entry = null)
    {
        Run? run;
        int to;
        if (fromArea == Plaza && sourceType == Entrance)
        {
            if (entry is null || entry.Destination != destination) return null;
            run = Runs[character] = new Run(entry.Seed, entry.Difficulty) { Option = entry.Option, Level = entry.Level };
            to = 0;
            Console.WriteLine($"[gateway] {character}: Labyrinth run {run.Number} of day {run.Seed}, difficulty {run.Difficulty}"
                + (run.Option != 0 ? $", option {run.Option}, level {run.Level}" : "") + ", starts");
        }
        else
        {
            if (!Runs.TryGetValue(character, out run) || NodeFor(fromArea, fromSeed) is not { } from || from.Seed != run.Seed) return null;
            var day = For(run.Seed, run.Difficulty);
            int index = IndexOf(day, from.Row);
            if (index < 0) return null;
            to = Neighbour(day, index, destinationArea, entrance);
            if (to < 0) return null;
        }
        lock (run)
        {
            if (run.Rooms.TryGetValue(to, out var known) && known.Instance != 0)
                return new PendingTransfer(destination, known.Instance, false);
            var day = For(run.Seed, run.Difficulty);
            uint seed = (uint)(HashCode.Combine(character, run.Number, to) & 0x7fffffff) | 2;
            run.Rooms[to] = (0, seed);
            RunRooms[(day.Areas[to]!, seed)] = new LabyrinthNodeKey(run.Seed, day.Layout.Nodes[to].Row, run.Difficulty);
            if (run.Option != 0 || run.Level > 0) RunRoomOptions[(day.Areas[to]!, seed)] = (run.Option, run.Level);
            return new PendingTransfer(destination, 0, true)
            {
                Seed = seed,
                Done = answer =>
                {
                    if (!answer.Ok) return;
                    lock (run) run.Rooms[to] = (answer.Instance, seed);
                },
            };
        }
    }

    /// <summary>The layout index of the room an exit of room <paramref name="index"/> leads to, or -1. Two exits can lead
    /// to rooms played in the same area, so the exit's entranceN names its neighbour (the N-th connection); without one (a
    /// passage secret's way, counted after the connections) it is the neighbour played in the exit's area.</summary>
    public static int Neighbour(Day day, int index, string? area, int? entrance)
    {
        var links = day.Layout.Nodes[index].Links;
        return entrance is int n && n >= 1 && n <= links.Count && links[n - 1] >= 0 && day.Areas[links[n - 1]] == area
            ? links[n - 1]
            : links.Where(l => l >= 0).FirstOrDefault(l => day.Areas[l] == area, -1);
    }

    /// <summary>A character enters an area: in a room of their run it is remembered (the map's progress to send,
    /// <see cref="Progress"/>); anywhere else their run ends. The progress, or null outside a run.</summary>
    public static byte[]? Enter(string character, string areaId, uint instanceSeed)
    {
        if (!Runs.TryGetValue(character, out var run)) return null;
        var node = RunRooms.TryGetValue((areaId, instanceSeed), out var room) && room.Seed == run.Seed ? room : null;
        var day = For(run.Seed, run.Difficulty);
        int index = node is null ? -1 : IndexOf(day, node.Row);
        lock (run)
            if (index < 0 || !run.Rooms.TryGetValue(index, out var mine) || mine.Seed != instanceSeed)
            {
                Runs.TryRemove(new KeyValuePair<string, Run>(character, run));
                Console.WriteLine($"[gateway] {character}: Labyrinth run {run.Number} ends in {areaId}");
                return null;
            }
            else
            {
                run.Node = index;
                run.Visited.Add(index);
                return Progress(run.Visited.Concat(run.Revealed), run.Izaro);
            }
    }

    /// <summary>The map's progress outside a run (a /goto into a room of today's Labyrinth): that room alone.</summary>
    public static byte[] Visit(LabyrinthNodeKey node) => Progress([IndexOf(For(node.Seed, node.Difficulty), node.Row)]);

    /// <summary>A glyph statue by a room's exit (<see cref="GameServer.Core.Protocol.Instance.AreaTransitionObject.Entrance"/> N, the room's N-th
    /// connection): the room behind it is shown on the map from now on, and the map opens with the way to it in green
    /// (0x7b kind 0x0f's first u32, <see cref="RevealedRoom.Row"/>). In a run the room stays shown; outside one (a /goto)
    /// the progress is this room and that one. Null when the area is not a room of today's Labyrinth or the exit leads
    /// out of it (the plaza, Izaro's last room's way out).</summary>
    public static RevealedRoom? Reveal(string character, string areaId, uint instanceSeed, int entrance)
    {
        if (NodeFor(areaId, instanceSeed) is not { } node) return null;
        var day = For(node.Seed, node.Difficulty);
        int index = IndexOf(day, node.Row);
        if (index < 0) return null;
        var links = day.Layout.Nodes[index].Links;
        if (entrance < 1 || entrance > links.Count || links[entrance - 1] is not (>= 0 and var neighbour)) return null;
        int row = day.Layout.Nodes[neighbour].Row;
        if (Runs.TryGetValue(character, out var run) && run.Seed == node.Seed && run.Difficulty == node.Difficulty)
            lock (run)
                if (run.Node == index)
                {
                    run.Revealed.Add(neighbour);
                    return new RevealedRoom(Progress(run.Visited.Concat(run.Revealed), run.Izaro), row);
                }
        return new RevealedRoom(Progress([index, neighbour]), row);
    }

    /// <summary>A room a glyph statue showed: the progress to send and the room's LabyrinthSectionLayout row.</summary>
    public sealed record RevealedRoom(byte[] Progress, int Row);

    /// <summary>S→C 0x1cb, the run's progress (dispatcher case 0x84, 96 bits, bit i in byte i / 8): the Labyrinth map
    /// (LabyrinthMapWindow, <c>0x140bcebb0</c>) shows a room whose bit 0x11 + its index is set, and Izaro's rooms (a
    /// section's last, +0x5a = slot + 1) with his icon until bit slot + 1 is set. The secrets' numbers
    /// (<see cref="LabyrinthLayout.Node.Number1"/>) start after the rooms' bits.</summary>
    public static byte[] Progress(IEnumerable<int> rooms, IEnumerable<int>? izaro = null)
    {
        var bytes = new byte[2 + 12];
        bytes[0] = 0x01; bytes[1] = 0xcb;
        foreach (int room in rooms)
            if (room + 0x11 is int bit and < 96) bytes[2 + bit / 8] |= (byte)(1 << (bit % 8));
        foreach (int section in izaro ?? [])
            if (section is > 0 and < 0x11) bytes[2 + section / 8] |= (byte)(1 << (section % 8));
        return bytes;
    }

    /// <summary>Izaro's Aspirant's Trial in a room of today's Labyrinth (<see cref="NodeFor(string, uint)"/>): its
    /// section's number (the layout node's <see cref="LabyrinthLayout.Node.SectionEnd"/>, 1 …) of the layout's sections,
    /// the day and difficulty, and the node's secrets (LabyrinthSecrets rows, -1: none; the first is the arena's mechanic,
    /// a "…2" row brings an earlier trial's mechanic back).
    /// Null in any other room.</summary>
    public static (int Number, int Of, uint Seed, int Difficulty, int Secret, int Secret2)? IzaroRoom(string areaId, uint instanceSeed)
    {
        if (!areaId.Contains("_Labyrinth_boss_", StringComparison.Ordinal) || NodeFor(areaId, instanceSeed) is not { } node) return null;
        var day = For(node.Seed, node.Difficulty);
        int index = IndexOf(day, node.Row);
        return IzaroRooms(day).FirstOrDefault(r => r.Node == index) is { Number: > 0 } room
            ? (room.Number, room.Of, node.Seed, node.Difficulty, day.Layout.Nodes[index].Secret1, day.Layout.Nodes[index].Secret2) : null;
    }

    /// <summary>A day's Izaro rooms (each section's last, <see cref="LabyrinthLayout.Node.SectionEnd"/>): node index, the
    /// section's number and the layout's sections.</summary>
    public static IEnumerable<(int Node, int Number, int Of)> IzaroRooms(Day day)
    {
        for (int i = 0; i < day.Layout.Nodes.Count; i++)
            if (day.Layout.Nodes[i].SectionEnd > 0) yield return (i, day.Layout.Nodes[i].SectionEnd, day.Layout.Sections.Count);
    }

    /// <summary>What Izaro's earlier trials of the character's run left on him (<see cref="Carry"/>), with the trial that
    /// left each; none outside a run.</summary>
    public static IReadOnlyList<(string Effect, int Trial)> Carried(string character)
    {
        if (!Runs.TryGetValue(character, out var run)) return [];
        lock (run) return [.. run.Carried.Select(c => (c.Key, c.Value))];
    }

    /// <summary>A trial's mechanic leaves these effects on Izaro for the run's later trials (an effect already carried
    /// keeps the trial that first left it).</summary>
    public static void Carry(string character, int trial, IEnumerable<string> effects)
    {
        if (!Runs.TryGetValue(character, out var run)) return;
        lock (run) foreach (string e in effects) run.Carried.TryAdd(e, trial);
    }

    /// <summary>A carried effect is gone (a gargoyle an earlier trial left was killed in a later one).</summary>
    public static void Uncarry(string character, IEnumerable<string> effects)
    {
        if (!Runs.TryGetValue(character, out var run)) return;
        lock (run) foreach (string e in effects) run.Carried.Remove(e);
    }

    /// <summary>The character's run has won Izaro's Aspirant's Trial of this section: the map's progress (his icon there
    /// goes), or null outside a run.</summary>
    public static byte[]? IzaroBeaten(string character, int section)
    {
        if (!Runs.TryGetValue(character, out var run)) return null;
        lock (run)
        {
            run.Izaro.Add(section);
            return Progress(run.Visited.Concat(run.Revealed), run.Izaro);
        }
    }

    /// <summary>The Aspirants' Plaza: where the first room's way out (its -1 connection) leads.</summary>
    public const string Plaza = "Labyrinth_Airlock";

    /// <summary>The plaza's way into the Labyrinth (the entrance tile's LabyrinthAreaTransition) and the flag of its door,
    /// which the Labyrinth chosen at the device (C→S 0x212) opens: the way in is shown only then. The flag is per player
    /// (ClientState.LabyrinthEntry, read by Game.ClientHasQuestFlag); setting it on the instance does nothing.</summary>
    public const string Entrance = "Metadata/Terrain/Labyrinth/Objects/LabyrinthAreaTransition";
    public static readonly string PlazaDoorOpen = Quests.InstanceFlag("PlazaDoor");

    /// <summary>An area's exits today, as its WorldAreas connections would be: the room's "entranceN" leads to its N-th
    /// connection in the layout (the client counts a passage secret's "entrance&lt;N&gt;" after them the same way), that
    /// room's area; the first room's way out to the plaza. The last room's way out (to Izaro) has none yet. Null when the
    /// area is not in today's Labyrinth.</summary>
    public static IReadOnlyList<(int Index, string Area)>? Exits(string areaId, uint instanceSeed)
    {
        if (NodeFor(areaId, instanceSeed) is not { } node) return null;
        var day = For(node.Seed, node.Difficulty);
        int index = day.Layout.Nodes.ToList().FindIndex(n => n.Row == node.Row);
        var exits = new List<(int, string)>();
        var links = day.Layout.Nodes[index].Links;
        for (int n = 0; n < links.Count; n++)
        {
            string? to = links[n] >= 0 ? day.Areas[links[n]] : index == 0 ? Plaza : null;
            if (to is not null) exits.Add((n + 1, to));
        }
        return exits;
    }

    /// <summary>The area extra data (0x1d's terrain block) naming the node: flags 0x08, 0x00, then u32 seed, u16 node
    /// (its LabyrinthSectionLayout row), u8 difficulty, little-endian (<c>0x141ecdad0</c>).</summary>
    public static byte[] ExtraData(LabyrinthNodeKey node)
    {
        var bytes = new byte[9];
        bytes[0] = 0x08;
        BitConverter.TryWriteBytes(bytes.AsSpan(2), node.Seed);
        BitConverter.TryWriteBytes(bytes.AsSpan(6), (ushort)node.Row);
        bytes[8] = (byte)node.Difficulty;
        return bytes;
    }

    /// <summary>The day's layout as text lines for /lab_layout: each room's number, area, section and place, connections
    /// (out: the plaza or the boss) and secrets with their numbers.</summary>
    public static IEnumerable<string> Describe(uint seed, int difficulty)
    {
        static byte[]? Read(string path) => GamePack.Default.TryRead(path);
        var day = For(seed, difficulty);
        var sections = new RawDat(Read("Data/LabyrinthSection.datc64")!);
        var secrets = new RawDat(Read("Data/LabyrinthSecrets.datc64")!);
        string Secret(int row, int number) => row < 0 ? "" : $" {secrets.String(row, 0)}#{number}";
        for (int i = 0; i < day.Layout.Nodes.Count; i++)
        {
            var n = day.Layout.Nodes[i];
            yield return $"{i}: {day.Areas[i] ?? "(no area)"} — {sections.String(n.Section, 0)} {n.Place}, to " +
                string.Join(", ", n.Links.Select(l => l < 0 ? "out" : l.ToString())) +
                Secret(n.Secret1, n.Number1) + Secret(n.Secret2, n.Number2);
        }
    }

    /// <summary>The seed of a UTC day: its number since 1970, as the official server's.</summary>
    public static uint SeedOf(DateOnly day) => (uint)(day.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber);

    /// <summary>
    /// The day's four Labyrinths as JSON lines for outside tools (`GameServer.Gateway labyrinth [yyyy-mm-dd | seed]`, a
    /// map like the in-game one): a "day" line (seed, and the date when the seed is a day's), then per tier a "tier" line
    /// (its Labyrinths name) and one "room" line per node: its index, area id and name, slot (section 0-2) and place, map
    /// position (LabyrinthSectionLayout +0x54 / +0x58: x 0-3, y 0-2 within the slot), connections (-1: the way out, the
    /// plaza before the first room, Izaro after the last), its secrets (LabyrinthSecrets Id and Name with the number a
    /// key shares with its door) and, on a slot's last room, Izaro (slot + 1).
    /// </summary>
    public static IEnumerable<System.Text.Json.Nodes.JsonObject> Listing(uint seed, bool dated)
    {
        static byte[]? Read(string path) => GamePack.Default.TryRead(path);
        RawDat Table(string name) => new(Read($"Data/{name}.datc64") ?? throw new FileNotFoundException($"Data/{name}.datc64"));
        var labyrinths = Table("Labyrinths");
        var layouts = Table("LabyrinthSectionLayout");
        var secrets = Table("LabyrinthSecrets");
        var worldAreas = Table("WorldAreas");
        var areaNames = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int r = 0; r < worldAreas.Count; r++) areaNames.TryAdd(worldAreas.String(r, 0), worldAreas.String(r, 8));
        float F32(int row, int at) => BitConverter.Int32BitsToSingle(layouts.I32(row, at));
        System.Text.Json.Nodes.JsonObject Secret(int row, int number) => new()
        {
            ["id"] = secrets.String(row, 0), ["name"] = secrets.String(row, 0x75), ["number"] = number,
        };

        var head = new System.Text.Json.Nodes.JsonObject { ["type"] = "day", ["seed"] = seed };
        if (dated) head["date"] = DateOnly.FromDateTime(DateTime.UnixEpoch).AddDays((int)seed).ToString("yyyy-MM-dd");
        yield return head;
        for (int r = 0; r < labyrinths.Count; r++)
        {
            int tier = labyrinths.I32(r, 0);
            var day = For(seed, tier);
            yield return new() { ["type"] = "tier", ["tier"] = tier, ["name"] = labyrinths.String(r, 4) };
            var sections = day.Layout.Sections.ToList();
            for (int i = 0; i < day.Layout.Nodes.Count; i++)
            {
                var n = day.Layout.Nodes[i];
                var found = new System.Text.Json.Nodes.JsonArray();
                if (n.Secret1 >= 0) found.Add(Secret(n.Secret1, n.Number1));
                if (n.Secret2 >= 0) found.Add(Secret(n.Secret2, n.Number2));
                yield return new()
                {
                    ["type"] = "room", ["tier"] = tier, ["index"] = i,
                    ["area"] = day.Areas[i], ["name"] = day.Areas[i] is { } a ? areaNames.GetValueOrDefault(a) : null,
                    ["slot"] = sections.IndexOf(n.Section), ["place"] = n.Place,
                    ["x"] = F32(n.Row, 0x54), ["y"] = F32(n.Row, 0x58),
                    ["links"] = new System.Text.Json.Nodes.JsonArray([.. n.Links.Select(l => (System.Text.Json.Nodes.JsonNode?)l)]),
                    ["secrets"] = found, ["izaro"] = n.SectionEnd,
                };
            }
        }
    }

    static Day Build(uint seed, int difficulty)
    {
        static byte[]? Read(string path) => GamePack.Default.TryRead(path);
        var layout = LabyrinthLayout.Build(Read, seed, difficulty);
        var layouts = new RawDat(Read("Data/LabyrinthSectionLayout.datc64") ?? throw new FileNotFoundException("LabyrinthSectionLayout"));
        var areas = new RawDat(Read("Data/LabyrinthAreas.datc64") ?? throw new FileNotFoundException("LabyrinthAreas"));
        var worldAreas = new RawDat(Read("Data/WorldAreas.datc64") ?? throw new FileNotFoundException("WorldAreas"));
        // LabyrinthAreas: Id +0, then the Normal, Cruel, Merciless and Endgame WorldAreas lists (+8, +0x18, +0x28, +0x38).
        int column = 8 + 0x10 * (difficulty - 1);
        var picked = new List<string?>();
        for (int i = 0; i < layout.Nodes.Count; i++)
        {
            int row = layouts.Ref(layout.Nodes[i].Row, 0x44);
            int[] choices = row < 0 ? [] : areas.RefList(row, column);
            picked.Add(choices.Length == 0 ? null : worldAreas.String(choices[layout.AreaPick(layout.Nodes[i], choices.Length)], 0));
        }
        return new Day(layout, picked);
    }
}
