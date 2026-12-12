using System.Buffers.Binary;

namespace GameServer.Data.Terrain.Generation;

/// <summary>The present temple's dungeon plugin. The state has the same 36-byte plan as the panel.
/// 3.29.3d: 0x141d92730 reads the block, 0x141f4cfa0 selects the rooms and passages by row.</summary>
public sealed class IncursionTempleGeneration
{
    public const string PluginId = "IncursionTemplePlugin";
    const int RoomCount = 11, StateLength = 36;
    const uint PassageMask = (1u << 26) - 1;
    readonly string[] paths = new string[RoomCount];
    readonly uint connections;
    readonly int traps;
    readonly List<DungeonRoom> additions = [];

    public static byte[] EncodeState(IReadOnlyList<ushort> rooms, uint connections)
    {
        if (rooms.Count != RoomCount || rooms.Contains((ushort)0) || (connections & ~PassageMask) != 0)
            throw new ArgumentException("Invalid temple plan.");
        var state = new byte[StateLength];
        for (int i = 0; i < RoomCount; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(4 + i * 2), rooms[i]);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(29), connections);
        return state;
    }

    internal static bool Valid(ReadOnlySpan<byte> state)
    {
        if (state.Length != StateLength || (BinaryPrimitives.ReadUInt32LittleEndian(state[29..]) & ~PassageMask) != 0) return false;
        for (int i = 0; i < RoomCount; i++)
            if (BinaryPrimitives.ReadUInt16LittleEndian(state[(4 + i * 2)..]) == 0) return false;
        return true;
    }

    internal IncursionTempleGeneration(AreaInfo area, ReadOnlySpan<byte> state)
    {
        if (!Valid(state)) throw new InvalidDataException("Missing or invalid Incursion temple state.");
        connections = BinaryPrimitives.ReadUInt32LittleEndian(state[29..]);
        // The Gateway resolves these from client.db. The standalone generator reads the client tables directly.
        var table = area.IncursionPresentRoom is null ? area.Table?.Invoke("IncursionRooms") : null;
        for (int i = 0; i < RoomCount; i++)
        {
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(state[(4 + i * 2)..]);
            var room = area.IncursionPresentRoom?.Invoke(key);
            if (table is not null && table.Find(r => table.U16(r, 0x38) == key) is int row and >= 0)
                room = (table.String(row, 0), table.String(row, 0x30));
            if (room is not { } found || string.IsNullOrEmpty(found.Path) || found.Id is "EntranceRoom" or "Boss"
                || found.Id.StartsWith("TEMPLATE_", StringComparison.Ordinal))
                throw new InvalidDataException($"Unknown Incursion temple room 0x{key:x4}.");
            paths[i] = found.Path;
            if (traps == 0) traps = found.Id switch { "TrapRoomI" => 1, "TrapRoomII" => 2, "TrapRoomIII" => 3, _ => 0 };
        }
    }

    // Coordinates within a row differ by a few cells. The fixed group sizes are part of temple_3.dgr.
    static GraphNode[] Ordered(IEnumerable<GraphNode> nodes, ReadOnlySpan<int> widths)
    {
        var result = nodes.OrderBy(n => n.Y).ToArray();
        int offset = 0;
        foreach (int width in widths)
        {
            if (offset + width > result.Length) throw new InvalidDataException("Incomplete Incursion temple graph.");
            result.AsSpan(offset, width).Sort((a, b) => a.X.CompareTo(b.X));
            offset += width;
        }
        if (offset != result.Length) throw new InvalidDataException("Unexpected Incursion temple graph size.");
        return result;
    }

    internal void Prepare(TerrainCache files, TileGraph graph)
    {
        var rooms = Ordered(graph.Nodes.Where(n => n.Tag == "room"), [2, 4, 3, 2]);
        var doors = Ordered(graph.Nodes.Where(n => n.Tag is "door" or "2door"), [2, 6, 3, 6, 2, 4, 1, 2]);
        string Add(string path)
        {
            var room = DungeonRoomSet.Parse(files, path, 1, 255) ?? throw new FileNotFoundException(path);
            additions.Add(room);
            return room.Tag;
        }
        for (int i = 0; i < rooms.Length; i++) rooms[i].Tag = Add(paths[i]);
        if (traps != 0)
            for (int type = 1; type <= 2; type++)
                Add($"Metadata/Terrain/Leagues/Incursion/Rooms/door_open_0{type}_Trap{traps}.arm");
        for (int i = 0; i < doors.Length; i++)
        {
            if ((connections & (1u << i)) == 0) doors[i].Tag += "closed";
            else if (traps != 0) doors[i].Tag += $"Trap{traps}";
        }
    }

    internal void Inject(DungeonRoomSet set) => set.All.AddRange(additions);
}
