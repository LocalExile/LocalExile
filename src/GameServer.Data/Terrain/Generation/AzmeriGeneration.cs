namespace GameServer.Data.Terrain.Generation;

/// <summary>
/// The client's <c>AzmeriPlugin</c> (<c>TerrainPlugins</c> row <c>"AzmeriPlugin"</c>, <c>__col1</c> = 17645 =
/// <c>0x44ed</c>, factory <c>0x141d7bd60</c>): each 5-byte state in S→C 0x1d extra data carries four
/// <c>AzmeriFeatureRooms</c> row indices (bytes 0..3) and a boolean flag (byte 4) selecting whether
/// <c>AzmeriLeagueIntroTunnel</c> is also queued beside <c>AzmeriLeagueArea</c>.
/// <list type="bullet">
/// <item><b>+0x20</b> (<c>0x141f28c40</c>): queues <c>AzmeriLeagueArea</c> (<c>woods_01..05.tgr</c>) as a sub-area
/// record when the primary area's type is not <c>0x2f</c>, and optionally <c>AzmeriLeagueIntroTunnel</c> when byte 4
/// is non-zero.</item>
/// <item><b>+0x30</b> (<c>0x141f29070</c>, <c>OnCreateTileGraph</c>): on the <c>AzmeriLeagueArea</c> subgraph, collects
/// every <c>"clearing"</c> node in graph order, then iterates bytes 0..3 popping from the back of that list, replacing
/// each node's tag with the feature room's <c>.arm</c> tag, appending <c>"accessible"</c> and splitting the row's
/// extra descriptions (<c>__col3</c>) on spaces.</item>
/// </list>
/// </summary>
public sealed class AzmeriGeneration
{
    public const string PluginId = "AzmeriPlugin";
    public const string FeatureRow = "AzmeriWoods";
    public const string AreaId = "AzmeriLeagueArea";
    public const string IntroTunnelAreaId = "AzmeriLeagueIntroTunnel";
    public const ushort PluginCode = 17645;
    public const int AreaType = 0x2f;
    public const int RoomSlots = 4;
    public const int StateLength = 5;

    readonly TerrainCache files;
    readonly Func<byte, (string ArmPath, string ExtraTags)?> resolveRoom;

    /// <summary>The four <c>AzmeriFeatureRooms</c> row indices from bytes 0..3 of the 0x1d plugin state.</summary>
    public byte[] Rooms { get; }

    /// <summary>Whether byte 4 of the 0x1d plugin state requests <c>AzmeriLeagueIntroTunnel</c>.</summary>
    public bool HasIntroTunnel { get; }

    /// <summary>Subgraph record index assigned to <c>AzmeriLeagueArea</c> during <c>SubAreas</c> (-1 when omitted).</summary>
    public int WildwoodRecord { get; internal set; } = -1;

    /// <summary>Subgraph record index assigned to <c>AzmeriLeagueIntroTunnel</c> during <c>SubAreas</c> (-1 when omitted).</summary>
    public int IntroTunnelRecord { get; internal set; } = -1;

    public AzmeriGeneration(TerrainCache files, ReadOnlySpan<byte> state, Func<byte, (string ArmPath, string ExtraTags)?> resolveRoom)
    {
        if (!IsSupportedState(state))
            throw new ArgumentException($"AzmeriPlugin state must be {StateLength} bytes (got {state.Length})", nameof(state));
        this.files = files;
        this.resolveRoom = resolveRoom;
        Rooms = [state[0], state[1], state[2], state[3]];
        HasIntroTunnel = state[4] != 0;
    }

    /// <summary>Whether a 0x1d <c>AzmeriPlugin</c> state has the 5-byte layout <c>0x141f293e0</c> reads.</summary>
    public static bool IsSupportedState(ReadOnlySpan<byte> state) => state.Length == StateLength;

    /// <summary>Encodes a 5-byte <c>AzmeriPlugin</c> state (four <c>AzmeriFeatureRooms</c> row bytes + intro-tunnel flag).</summary>
    public static byte[] EncodeState(ReadOnlySpan<byte> rooms, bool hasIntroTunnel = false)
    {
        if (rooms.Length != RoomSlots)
            throw new ArgumentException($"AzmeriPlugin requires exactly {RoomSlots} feature room indices", nameof(rooms));
        return [rooms[0], rooms[1], rooms[2], rooms[3], hasIntroTunnel ? (byte)1 : (byte)0];
    }

    /// <summary>Decodes a 5-byte <c>AzmeriPlugin</c> state.</summary>
    public static (byte[] Rooms, bool HasIntroTunnel) DecodeState(ReadOnlySpan<byte> state) =>
        ([state[0], state[1], state[2], state[3]], state[4] != 0);

    /// <summary><c>0x141f29070</c>: rewrites the four <c>"clearing"</c> nodes of <c>AzmeriLeagueArea</c>'s tile graph,
    /// popping from the back of the collected clearing nodes in state order (0..3).</summary>
    internal void Prepare(TileGraph graph, int record)
    {
        if (record != WildwoodRecord) return;
        var clearings = new List<GraphNode>(RoomSlots);
        foreach (var node in graph.Nodes)
            if (node.Tag == "clearing") clearings.Add(node);
        int remaining = clearings.Count;
        for (int i = 0; i < Rooms.Length && remaining > 0; i++)
        {
            var entry = resolveRoom(Rooms[i])
                ?? throw new InvalidOperationException($"Unknown AzmeriFeatureRooms row {Rooms[i]}");
            var roomDef = files.Room(entry.ArmPath) ?? throw new FileNotFoundException(entry.ArmPath);
            var target = clearings[--remaining];
            target.Tag = roomDef.Tag;
            target.Descriptions.Add("accessible");
            if (!string.IsNullOrEmpty(entry.ExtraTags))
                foreach (string token in entry.ExtraTags.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    target.Descriptions.Add(token);
        }
    }
}
