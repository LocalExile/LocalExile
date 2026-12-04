using System.Buffers.Binary;

namespace GameServer.Data.Terrain.Generation;

/// <summary>
/// The client's <c>IncursionPastPlugin</c> (<c>TerrainPlugins</c> row <c>"IncursionPastPlugin"</c>, <c>__col1</c> = 32669 =
/// <c>0x7f9d</c>, factory <c>0x141d92680</c>, vtable <c>0x1435c4a80</c>). Each 6-byte plugin state in S→C 0x1d extra data
/// carries an <c>IncursionRooms.HASH16</c> (u16 LE at +0) and a temple slot index (low 4 bits of byte +2, indexing the
/// client's 12-byte-stride door table at <c>0x142fe7690</c>).
/// <list type="bullet">
/// <item><b>+0x20</b> (<c>0x141f4c3b0</c>): queues the level's <c>Incursion_Room*</c> world area
/// (<c>IncursionBrackets.Incursion_WorldAreasKey</c>, topology <c>roomsingle_1.dgr</c>) as a sub-area record alongside the
/// primary map (<c>0x14204da40</c> with <c>ExtraTerrainFeatures</c> <c>"IncursionPast"</c>), recording its record index.</item>
/// <item><b>+0x30</b> (<c>0x141f4c5f0</c>, <c>OnCreateDungeonGraph</c>): on that sub-area's graph, replaces the <c>"room"</c>
/// node's tag with the room's <c>PastARMFile</c> tag (exist chance 100), injects that <c>.arm</c> into the record's room set,
/// sorts the six <c>"doorclosed"</c>/<c>"2doorclosed"</c> nodes by descending Y then pairwise ascending X, and sets each
/// door's exist chance to 100 or 0 from the slot's row in <c>0x142fe7690</c>.</item>
/// </list>
/// </summary>
public sealed class IncursionPastGeneration
{
    public const string PluginId = "IncursionPastPlugin";
    public const string FeatureRow = "IncursionPast";
    public const ushort PluginCode = 32669;
    public const int StateLength = 6;

    /// <summary>One <c>IncursionPastPlugin</c> entry from 0x1d: the room's <c>IncursionRooms.HASH16</c>, the slot index
    /// (0..12 in <c>0x142fe7690</c>), and the sub-area record index assigned during <c>SubAreas</c>.</summary>
    public sealed class Entry(ushort roomHash, int slot)
    {
        public ushort RoomHash { get; } = roomHash;
        public int Slot { get; } = slot;
        internal int Record { get; set; } = -1;
    }

    // Even bytes (+0, +2, +4, +6, +8, +10) of the 12-byte-stride table at 0x142fe7690 in Game.exe (3.29.3c):
    // six door exist flags in sorted door-node order (bl, br, l, r, tl, tr) per temple slot (0..10 rooms, 11 entrance, 12 boss).
    static readonly byte[][] SlotDoors =
    [
        [3, 4, 0, 1, 0, 0],       // 0
        [7, 8, 2, 0, 0, 0],       // 1
        [0, 12, 0, 9, 0, 3],      // 2
        [13, 14, 9, 10, 4, 5],    // 3
        [15, 16, 10, 11, 6, 7],   // 4
        [17, 0, 11, 0, 8, 0],     // 5
        [0, 20, 0, 18, 12, 13],   // 6
        [21, 22, 18, 19, 14, 15], // 7
        [23, 0, 19, 0, 16, 17],   // 8
        [0, 25, 0, 24, 20, 21],   // 9
        [26, 0, 24, 0, 22, 23],   // 10
        [5, 6, 1, 2, 0, 0],       // 11 (entrance)
        [0, 0, 0, 0, 25, 26],     // 12 (boss)
    ];

    readonly TerrainCache files;
    readonly Func<ushort, string?> resolvePastArm;
    readonly Dictionary<int, string> injected = [];

    public IReadOnlyList<Entry> Entries { get; }

    public IncursionPastGeneration(TerrainCache files, IReadOnlyList<Entry> entries, Func<ushort, string?> resolvePastArm)
    {
        this.files = files;
        this.resolvePastArm = resolvePastArm;
        Entries = entries;
    }

    /// <summary>Whether a 0x1d <c>IncursionPastPlugin</c> state is valid for generation (6 bytes, non-zero room hash,
    /// slot index within the client's 13-slot temple table).</summary>
    public static bool IsSupportedState(ReadOnlySpan<byte> state) =>
        state.Length == StateLength
        && BinaryPrimitives.ReadUInt16LittleEndian(state) != 0
        && (state[2] & 0x0f) < SlotDoors.Length;

    /// <summary>Encodes a 6-byte little-endian <c>IncursionPastPlugin</c> state.</summary>
    public static byte[] EncodeState(ushort roomHash, int slot)
    {
        var state = new byte[StateLength];
        BinaryPrimitives.WriteUInt16LittleEndian(state, roomHash);
        state[2] = (byte)(slot & 0x0f);
        return state;
    }

    /// <summary>Decodes a 6-byte little-endian <c>IncursionPastPlugin</c> state.</summary>
    public static (ushort RoomHash, int Slot) DecodeState(ReadOnlySpan<byte> state) =>
        (BinaryPrimitives.ReadUInt16LittleEndian(state), state[2] & 0x0f);

    /// <summary><c>0x141f4c5f0</c> (<c>IncursionPastPlugin::OnCreateDungeonGraph</c>): rewrites the sub-area's
    /// <c>roomsingle_1.dgr</c> node tag and six door exist chances.</summary>
    internal void Prepare(TileGraph graph, int record)
    {
        Entry? entry = null;
        for (int i = 0; i < Entries.Count; i++)
            if (Entries[i].Record == record) { entry = Entries[i]; break; }
        if (entry is null) return;

        string? pastArm = resolvePastArm(entry.RoomHash);
        if (string.IsNullOrEmpty(pastArm))
            throw new InvalidOperationException($"Invalid Incursion past room hash 0x{entry.RoomHash:x4}");
        var roomDef = files.Room(pastArm) ?? throw new FileNotFoundException(pastArm);

        GraphNode? roomNode = null;
        var doors = new List<GraphNode>(6);
        foreach (var node in graph.Nodes)
        {
            if (node.Tag == "room") roomNode = node;
            else if (node.Tag is "doorclosed" or "2doorclosed") doors.Add(node);
        }
        if (roomNode is null || doors.Count != 6)
            throw new InvalidOperationException($"Invalid Incursion Past graph: room={(roomNode is not null)}, doors={doors.Count}");

        roomNode.Tag = roomDef.Tag;
        roomNode.Exist = 100;

        // 0x141f4ca02..0x141f4ca82: sort all 6 door nodes by Y descending, then pairs [0..2], [2..4], [4..6] by X ascending.
        doors.Sort((a, b) => b.Y.CompareTo(a.Y));
        doors.Sort(0, 2, Comparer<GraphNode>.Create((a, b) => a.X.CompareTo(b.X)));
        doors.Sort(2, 2, Comparer<GraphNode>.Create((a, b) => a.X.CompareTo(b.X)));
        doors.Sort(4, 2, Comparer<GraphNode>.Create((a, b) => a.X.CompareTo(b.X)));

        byte[] flags = SlotDoors[entry.Slot];
        for (int k = 0; k < 6; k++) doors[k].Exist = flags[k] > 0 ? 100 : 0;

        injected[record] = pastArm;
    }

    /// <summary>Adds the past room's <c>.arm</c> to the sub-area's room set (<c>0x141f4cb45</c> → <c>gen + 0x58</c>).</summary>
    internal void Inject(DungeonRoomSet set, int record)
    {
        if (injected.TryGetValue(record, out string? path) && DungeonRoomSet.Parse(files, path, 1, 255) is { } room)
            set.All.Add(room);
    }
}
