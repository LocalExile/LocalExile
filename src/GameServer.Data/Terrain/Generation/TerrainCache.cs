using System.Buffers.Binary;
using System.Text;

namespace GameServer.Data.Terrain.Generation;

/// <summary>A ground type (.gt): its name (fill tile lists name grounds) and the five flag numbers on its second line
/// as bits (number i → bit i, <c>0x1429ffde0</c>; numbers left out are 1, 1, 1, 1, 0; bit 4 = the ground is left out
/// of tile keys, <c>0x141d84a50</c>).</summary>
public sealed record GroundType(string Path, string Name, int Flags)
{
    public bool IgnoredInKeys => (Flags & 0x10) != 0;
}

/// <summary>A tile (.tdt, version 10) as the generator uses it: its key (after the table: u32 "", u32 .tgt, u32 tag,
/// 4 × u32 edges, u8 w, u8 h, 4 × u32 grounds, 4 × i8 heights, 4 × u8 points a, 4 × u8 points b).
/// <see cref="VertexGrounds"/> are the grounds of all (w + 1) × (h + 1) vertices, row by row (the tile data's +0xa8,
/// written to the map's corner grid on placement by <c>0x141d86a70</c>), as the file has them (grounds left out of
/// keys included); empty when the file has none. <see cref="VertexHeights"/> likewise (empty = all 0).</summary>
public sealed record TileDef(string Path, string Tag, TileKey Key)
{
    TileKey?[]? _rotated;

    TileDef(TileDef original)
    {
        Path = original.Path;
        Tag = original.Tag;
        Key = original.Key;
        VertexGrounds = original.VertexGrounds;
        VertexHeights = original.VertexHeights;
        RawGrounds = original.RawGrounds;
        Mesh = original.Mesh;
        ObjectsFile = original.ObjectsFile;
        NoMeshObjects = original.NoMeshObjects;
        Restriction = original.Restriction;
        _rotated = null;
    }

    /// <summary>Cached read-only rotated <see cref="TileKey"/> for orientation 0..7 (zero allocation after first use).
    /// Callers must NOT mutate the returned key.</summary>
    internal TileKey RotatedKey(int orientation)
    {
        if (orientation is 0 or < 0 or >= 8) return Key;
        var cache = _rotated;
        if (cache is null || !ReferenceEquals(cache[0], Key))
        {
            cache = new TileKey?[8];
            cache[0] = Key;
            _rotated = cache;
        }
        return cache[orientation] ??= Key.Rotate(orientation);
    }

    public int Width => Key.Width;
    public int Height => Key.Height;
    public string?[] VertexGrounds { get; init; } = [];
    public sbyte[] VertexHeights { get; init; } = [];
    /// <summary>The key's corner grounds as the file gives them, grounds left out of keys included (tile data +0x40's
    /// key; <see cref="Key"/> leaves them out, as <c>0x141d84a50</c> does for lookups). Null for the key's.</summary>
    public string?[]? RawGrounds { get; init; }
    public string?[] KeyGrounds => RawGrounds ?? Key.Grounds;
    /// <summary>The tile's mesh (.tgt, u32 4 of the header; tile data +0x20, <c>0x141d80d90</c>), null for none.</summary>
    public string? Mesh { get; init; }
    /// <summary>The second objects file (tile data +0x180): the .tmd the file names, the first of the two strings after the
    /// vertex block. Found as the string table's .tmd string (the table holds only the header's strings).</summary>
    public string? ObjectsFile { get; init; }
    /// <summary>A tile over a base tile with neither a mesh (flags bit 0) nor a .tmd (bit 1) of its own places none of its mesh's
    /// objects, only the base's .tmd: the Lake causeway slopes (HideoutLake, LakePrototype) show no column doodad where
    /// the base tile and the slopes naming their own .tmd do; HallsOfTheDead's walls, with a mesh of their own, place its glowing eyes.
    /// Where the loader (<c>0x1429fc500</c>) drops them was not found.</summary>
    public bool NoMeshObjects { get; init; }
    /// <summary>The orientations the tile may take (tile data +0x171; 0 or 0xff = no restriction).</summary>
    public byte Restriction { get; init; }

    /// <summary><c>0x141d84c20</c>: a TileSet line's orientation mask (0 = none given) with the tile's restriction.</summary>
    public int AllowedOrientations(int mask) =>
        Restriction is 0 or 0xff ? mask : mask == 0 ? Restriction : mask & Restriction;

    public string? VertexGround(int u, int v) => VertexGrounds.Length == 0 ? null : VertexGrounds[v * (Width + 1) + u];
    public sbyte VertexHeight(int u, int v) => VertexHeights.Length == 0 ? (sbyte)0 : VertexHeights[v * (Width + 1) + u];

    /// <summary><c>0x141d835e0</c>: the height of vertex (u, v) of the tile turned by an orientation code (the vertex
    /// in the turned tile's frame, mapped back through the inverse code, table 0x142fc2028).</summary>
    public int VertexHeightAt(int code, int u, int v)
    {
        var (tu, tv) = Unturn(code, u, v);
        return VertexHeight(tu, tv);
    }

    /// <summary><c>0x141d836c0</c>: the ground of vertex (u, v) of the turned tile.</summary>
    public string? VertexGroundAt(int code, int u, int v)
    {
        var (tu, tv) = Unturn(code, u, v);
        return VertexGround(tu, tv);
    }

    static readonly byte[] InverseCode = [0, 3, 2, 1, 4, 5, 6, 7, 8];

    (int U, int V) Unturn(int code, int u, int v)
    {
        var (w, h) = Orientation.Size(code, Width, Height);
        return Orientation.MapVertex(InverseCode[Math.Min(code, 8)], u, v, w, h);
    }

    public bool Equals(TileDef? other) =>
        other is not null
        && EqualityComparer<string>.Default.Equals(Path, other.Path)
        && EqualityComparer<string>.Default.Equals(Tag, other.Tag)
        && EqualityComparer<TileKey>.Default.Equals(Key, other.Key)
        && EqualityComparer<string?[]>.Default.Equals(VertexGrounds, other.VertexGrounds)
        && EqualityComparer<sbyte[]>.Default.Equals(VertexHeights, other.VertexHeights)
        && EqualityComparer<string?[]?>.Default.Equals(RawGrounds, other.RawGrounds)
        && EqualityComparer<string?>.Default.Equals(Mesh, other.Mesh)
        && EqualityComparer<string?>.Default.Equals(ObjectsFile, other.ObjectsFile)
        && NoMeshObjects == other.NoMeshObjects
        && Restriction == other.Restriction;

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Path);
        hc.Add(Tag);
        hc.Add(Key);
        hc.Add(VertexGrounds);
        hc.Add(VertexHeights);
        hc.Add(RawGrounds);
        hc.Add(Mesh);
        hc.Add(ObjectsFile);
        hc.Add(NoMeshObjects);
        hc.Add(Restriction);
        return hc.ToHashCode();
    }
}

/// <summary>An edge type (.et, parser <c>0x142a00c50</c>, built by <c>0x141d7ea40</c> / <c>0x141d7ec00</c> /
/// <c>0x141d7ed70</c>): its name (first word of line 1), the ground on each side (null = "wildcard"), then
/// "n0 size n2" and either "virtual" with two (sub-edge, chirality) lines (chirality: flag bits 1 and 2) and the default min / max width, or the
/// wiggle, can_end, force_height_zero and a centre ground. <see cref="Wildcard"/> is flag 0x80 (the name starts with
/// "Wildcard": such edges are left out of tile edge keys and removed from the graph after the special nodes).</summary>
public sealed record EdgeType(string Path, string Name, string? Ground1, string? Ground2, int N0, int Size, bool N2, bool Virtual,
    string?[] SubEdges, bool[] SubChirality, int MinWidth, int MaxWidth, int Wiggle = 0, bool CanEnd = false)
{
    public bool Wildcard => Name.StartsWith("Wildcard", StringComparison.Ordinal);
}

/// <summary>One slot of a room's grid: 'k' (a key at its top-left slot), 'n' (covered by a larger key or nothing),
/// 'f' (a 1 × 1 key with only a tag), 's' (a 1 × 1 key with nothing) or 'o'.</summary>
public sealed record RoomSlot(char Kind, int Column, int Row, TileKey? Key, string Tag, int Height)
{
    TileKey?[]? _rotated;

    RoomSlot(RoomSlot original)
    {
        Kind = original.Kind;
        Column = original.Column;
        Row = original.Row;
        Key = original.Key;
        Tag = original.Tag;
        Height = original.Height;
        Corner = original.Corner;
        _rotated = null;
    }

    /// <summary>Cached read-only rotated <see cref="Key"/> for orientation 0..7. Callers must NOT mutate the returned key.</summary>
    internal TileKey? RotatedKey(int orientation)
    {
        if (Key is null || orientation is 0 or < 0 or >= 8) return Key;
        var cache = _rotated;
        if (cache is null || !ReferenceEquals(cache[0], Key))
        {
            cache = new TileKey?[8];
            cache[0] = Key;
            _rotated = cache;
        }
        return cache[orientation] ??= Key.Rotate(orientation);
    }

    /// <summary>The key's last number (slot +0x73, version > 18): the corner of the key at the slot's cell, 0 top left,
    /// 1 top right, 2 bottom right, 3 bottom left. <c>0x1420f5c10</c> moves the key by 1 − w for 1 and 2 (any value
    /// not a multiple of 3) and by 1 − h for 2 and 3 (above 1), in the room's own (unturned) cells.</summary>
    public int Corner { get; init; }

    public int ShiftX => Key is null || Corner % 3 == 0 ? 0 : 1 - Key.Width;
    public int ShiftY => Key is null || Corner <= 1 ? 0 : 1 - Key.Height;

    public bool Equals(RoomSlot? other) =>
        other is not null
        && Kind == other.Kind
        && Column == other.Column
        && Row == other.Row
        && EqualityComparer<TileKey?>.Default.Equals(Key, other.Key)
        && EqualityComparer<string>.Default.Equals(Tag, other.Tag)
        && Height == other.Height
        && Corner == other.Corner;

    public override int GetHashCode() =>
        HashCode.Combine(Kind, Column, Row, Key, Tag, Height, Corner);
}

/// <summary>A room (.arm): its tag, its own key (the first "k" line: size in tiles, outer edges, corners) and slot grid.</summary>
public sealed record RoomDef(string Path, string Tag, TileKey Key, RoomSlot[,] Slots)
{
    TileKey?[]? _rotated;

    RoomDef(RoomDef original)
    {
        Path = original.Path;
        Tag = original.Tag;
        Key = original.Key;
        Slots = original.Slots;
        PointCount = original.PointCount;
        Overlap = original.Overlap;
        VertexGrounds = original.VertexGrounds;
        Doodads = original.Doodads;
        Points = original.Points;
        PointsLoaded = original.PointsLoaded;
        Links = original.Links;
        _rotated = null;
    }

    /// <summary>Cached read-only rotated <see cref="Key"/> for orientation 0..7. Callers must NOT mutate the returned key.</summary>
    internal TileKey RotatedKey(int orientation)
    {
        if (orientation is 0 or < 0 or >= 8) return Key;
        var cache = _rotated;
        if (cache is null || !ReferenceEquals(cache[0], Key))
        {
            cache = new TileKey?[8];
            cache[0] = Key;
            _rotated = cache;
        }
        return cache[orientation] ??= Key.Rotate(orientation);
    }

    /// <summary>How many spawn locations the room has (its first point list, room data +0x188, 0x30 bytes each).</summary>
    public int PointCount { get; init; }

    /// <summary>The room's unit overlap (room data +1, header after version 21).</summary>
    public int Overlap { get; init; }

    /// <summary>The grounds of the room's inner vertices (u = 1 … w − 1, v = 1 … h − 1, row by row; room data +0xe8),
    /// null where none: the file's last numbers, each a dictionary index (<c>0x142a18700</c> reads them to the end of
    /// the file); empty when the file has none.</summary>
    public string?[] VertexGrounds { get; init; } = [];

    /// <summary>The room's doodads and objects (room data +0x70, 0x58 bytes each), in file order.</summary>
    public IReadOnlyList<RoomDoodad> Doodads { get; init; } = [];

    /// <summary>The room's named points (all its point lists), in file order: spawn points, boss points, and objects a point
    /// line places by type (AreaObjects.RoomObjects).</summary>
    public IReadOnlyList<NamedPoint> Points { get; init; } = [];
    /// <summary>Whether the room's authored point lists have been read from its .arm file.</summary>
    public bool PointsLoaded { get; init; }

    /// <summary>The links between the room's doodad lines (<see cref="RoomFile.Links"/>).</summary>
    public IReadOnlyList<RoomLink> Links { get; init; } = [];

    public int Width => Key.Width;
    public int Height => Key.Height;

    public bool Equals(RoomDef? other) =>
        other is not null
        && EqualityComparer<string>.Default.Equals(Path, other.Path)
        && EqualityComparer<string>.Default.Equals(Tag, other.Tag)
        && EqualityComparer<TileKey>.Default.Equals(Key, other.Key)
        && EqualityComparer<RoomSlot[,]>.Default.Equals(Slots, other.Slots)
        && PointCount == other.PointCount
        && Overlap == other.Overlap
        && EqualityComparer<string?[]>.Default.Equals(VertexGrounds, other.VertexGrounds)
        && EqualityComparer<IReadOnlyList<RoomDoodad>>.Default.Equals(Doodads, other.Doodads)
        && EqualityComparer<IReadOnlyList<NamedPoint>>.Default.Equals(Points, other.Points)
        && PointsLoaded == other.PointsLoaded
        && EqualityComparer<IReadOnlyList<RoomLink>>.Default.Equals(Links, other.Links);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Path);
        hc.Add(Tag);
        hc.Add(Key);
        hc.Add(Slots);
        hc.Add(PointCount);
        hc.Add(Overlap);
        hc.Add(VertexGrounds);
        hc.Add(Doodads);
        hc.Add(Points);
        hc.Add(PointsLoaded);
        hc.Add(Links);
        return hc.ToHashCode();
    }
}

/// <summary>Reads and caches the terrain files the generator needs from any file source (the GGPK, or an
/// extracted copy).</summary>
public sealed class TerrainCache(Func<string, byte[]?> read)
{
    internal readonly record struct AoMeta(bool Exists, AoSet? Set, Exception? SetError, DoodadHull? Hull, Exception? HullError);

    sealed class TdtRecord
    {
        public TileDef? Tile;
        public Exception? TileError;
        public TileWalk? Walk;
        public Exception? WalkError;
        public int TileFlags;
        public int WalkFlags;
    }

    sealed record GftRecord(Dictionary<string, List<(int Weight, string Path, int Orientation)>> Fills, List<EdgePoint> EdgeTypes);

    readonly HashSet<string> _loadingTdt = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _loadingAo = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _loadingTileLists = new(StringComparer.OrdinalIgnoreCase);

    readonly Dictionary<string, string?> _texts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RawDat?> _tables = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, GroundType?> _grounds = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, EdgeType?> _edges = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _directionalEdges = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, TdtRecord?> _tdts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RoomDef?> _rooms = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Terrain.RoomFile?> _armFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, GftRecord?> _gfts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, IReadOnlyList<(int Weight, string Path, int Mask)>> _tileLists = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AoMeta> _aoMeta = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (bool Created, bool Static, int? Size)> _clientTypes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string?> _effectModels = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, IReadOnlyList<TileObject>> _tileObjects = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _unmirrored = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _transitionTiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _transitionTypes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, IReadOnlyList<TileObject>?> _objectFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string Path, string TdtPath, string Reskin), IReadOnlyList<TileObject>?> _reskinObjects = new(ReskinKeyComparer.Instance);
    readonly Dictionary<string, TileStore> _tileStores = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DungeonRoomSet> _dungeonRoomSets = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RoomSetIndex> _roomSetIndices = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<OverlayPass>> _overlayPasses = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DoodadTable?> _doodadTables = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string Path, string RelativeTo), EdgeCombiner> _edgeCombiners = new(PairIgnoreCaseComparer.Instance);
    readonly Dictionary<string, Dictionary<string, string>> _masters = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<string, IReadOnlyList<string>>> _fileGroups = new(StringComparer.OrdinalIgnoreCase);
    DungeonRoomSet? _emptyRoomSet;

    sealed class PairIgnoreCaseComparer : IEqualityComparer<(string A, string B)>
    {
        public static readonly PairIgnoreCaseComparer Instance = new();
        public bool Equals((string A, string B) x, (string A, string B) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.A, y.A) && StringComparer.OrdinalIgnoreCase.Equals(x.B, y.B);
        public int GetHashCode((string A, string B) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.A), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.B));
    }

    sealed class ReskinKeyComparer : IEqualityComparer<(string Path, string TdtPath, string Reskin)>
    {
        public static readonly ReskinKeyComparer Instance = new();
        public bool Equals((string Path, string TdtPath, string Reskin) x, (string Path, string TdtPath, string Reskin) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Path, y.Path)
            && StringComparer.OrdinalIgnoreCase.Equals(x.TdtPath, y.TdtPath)
            && StringComparer.Ordinal.Equals(x.Reskin, y.Reskin);
        public int GetHashCode((string Path, string TdtPath, string Reskin) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TdtPath),
                StringComparer.Ordinal.GetHashCode(obj.Reskin));
    }

    sealed class TileListMemoKeyComparer : IEqualityComparer<(string Path, int Depth)>
    {
        public static readonly TileListMemoKeyComparer Instance = new();
        public bool Equals((string Path, int Depth) x, (string Path, int Depth) y) =>
            x.Depth == y.Depth && StringComparer.OrdinalIgnoreCase.Equals(x.Path, y.Path);
        public int GetHashCode((string Path, int Depth) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path), obj.Depth);
    }

    sealed class TileListWalkState
    {
        public readonly Dictionary<(string Path, int Depth), (IReadOnlyList<(int Weight, string Path, int Mask)> Items, bool DepthTruncated, int MinHitDepth)> Memo =
            new(TileListMemoKeyComparer.Instance);
        public readonly List<(string Path, int Depth)>?[] ScopedMemo = new List<(string Path, int Depth)>[32];
        public int RemainingVisits = 4096;
        public bool BudgetHit;
    }

    /// <summary>Decodes a text file without pinning its raw string in <see cref="_texts"/>.</summary>
    internal string? ReadTextUncached(string path) => read(path) is { } d ? TerrainText.Decode(d) : null;

    public string? Text(string path)
    {
        if (_texts.TryGetValue(path, out var hit)) return hit;
        var value = ReadTextUncached(path);
        _texts[path] = value;
        return value;
    }

    /// <summary>A file's bytes as they are (tables), uncached.</summary>
    public byte[]? Raw(string path) => read(path);

    internal RawDat? Table(string path)
    {
        if (_tables.TryGetValue(path, out var hit)) return hit;
        var data = read(path);
        var value = data is null ? null : new RawDat(data);
        _tables[path] = value;
        return value;
    }

    public GroundType? Ground(string? path)
    {
        if (path is null) return null;
        if (_grounds.TryGetValue(path, out var hit)) return hit;
        var data = read(path);
        GroundType? value = null;
        if (data is not null)
        {
            var lines = TerrainText.Lines(TerrainText.Decode(data)).Where(l => l.Trim().Length > 0).ToArray();
            // 0x1429ffde0 reads five numbers in turn; one the file leaves out keeps its default (1, 1, 1, 1, 0).
            int flags = 0b01111;
            if (lines.Length > 1)
            {
                var numbers = lines[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < Math.Min(numbers.Length, 5); i++)
                    flags = numbers[i] != "0" ? flags | 1 << i : flags & ~(1 << i);
            }
            value = new GroundType(path, lines.Length > 0 ? lines[0].Trim() : "", flags);
        }
        _grounds[path] = value;
        return value;
    }

    public EdgeType? Edge(string? path)
    {
        if (path is null) return null;
        if (_edges.TryGetValue(path, out var hit)) return hit;
        var data = read(path);
        EdgeType? value = null;
        if (data is not null)
        {
            var words = TerrainText.Decode(data).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= 3)
            {
                // Line 1 is "Name [#colour]": the colour, if any, is skipped before the grounds.
                int at = 1;
                if (at < words.Length && words[at].StartsWith('#')) at++;
                string? Ground(string w) => w == "wildcard" ? null : w.Trim('"');
                string? g1 = Ground(words[at++]), g2 = Ground(words[at++]);
                int Number(int fallback) => at < words.Length && int.TryParse(words[at], out int v) ? (at++, v).v : fallback;
                int n0 = Number(0), size = Number(1), n2 = Number(0);
                bool isVirtual = at < words.Length && words[at] == "virtual";
                var sub = new string?[2];
                var chirality = new bool[2];
                int minW = 0, maxW = 0;
                if (isVirtual)
                {
                    at++;
                    for (int i = 0; i < 2 && at + 1 < words.Length; i++, at += 2)
                    {
                        sub[i] = words[at].Trim('"');
                        chirality[i] = words[at + 1] != "0";
                    }
                    minW = Number(0);
                    maxW = Number(0);
                }
                int wiggle = !isVirtual ? Number(0) : 0;
                // Then can_end (flag 0x10, 0x141d7ed70) and force_height_zero.
                bool canEnd = !isVirtual && Number(0) != 0;
                value = new EdgeType(path, words[0], g1, g2, n0, size, n2 != 0, isVirtual, sub, chirality, minW, maxW, wiggle, canEnd);
            }
        }
        _edges[path] = value;
        return value;
    }

    /// <summary>Cached <see cref="EdgeSplitting.IsDirectional"/> check for an edge type path.</summary>
    internal bool IsDirectional(string path)
    {
        if (_directionalEdges.TryGetValue(path, out bool known)) return known;
        bool dir = Edge(path) is { } et && EdgeSplitting.IsDirectional(et, t => Edge(t) ?? throw new FileNotFoundException(t));
        _directionalEdges[path] = dir;
        return dir;
    }

    // Reads and parses a .tdt file in one file read: TileDef, TileWalk, TileFlags, and WalkFlags.
    TdtRecord? LoadTdt(string path) => LoadTdt(path, 0, out _);

    TdtRecord? LoadTdt(string path, int depth, out bool truncated)
    {
        truncated = false;
        if (_tdts.TryGetValue(path, out var hit)) return hit;
        if (depth >= 15 || !_loadingTdt.Add(path)) { truncated = true; return null; }
        try
        {
            var data = read(path);
            if (data is null) { _tdts[path] = null; return null; }

            bool anyTruncated = false;
            string? memoBasePath = null;
            TdtRecord? memoBaseRec = null;
            bool memoBaseTrunc = false;
            TdtRecord? LoadBase(string target)
            {
                if (!string.Equals(memoBasePath, target, StringComparison.OrdinalIgnoreCase))
                {
                    memoBasePath = target;
                    memoBaseRec = LoadTdt(target, depth + 1, out memoBaseTrunc);
                }
                if (memoBaseTrunc) anyTruncated = true;
                return memoBaseRec;
            }
            TileDef? LoadBaseTile(string target)
            {
                var baseRec = LoadBase(target);
                if (baseRec is null) return null;
                if (baseRec.TileError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(baseRec.TileError).Throw();
                return baseRec.Tile;
            }

            int tileFlags = 0, walkFlags = 0;
            TileWalk? walk = null;
            Exception? walkError = null;
            if (data.Length >= 8)
            {
                string? baseTile = null;
                byte own = 0;
                int flagsAt = -1;
                try
                {
                    int version = (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
                    flagsAt = TileWalk.FlagsAt(data, out baseTile, out own);
                    if (flagsAt >= 0 && flagsAt + 2 <= data.Length)
                        tileFlags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(flagsAt));
                    if (version < 14) tileFlags &= ~0x100;
                    if (version < 13) tileFlags &= ~0x200;

                    walkFlags = baseTile is not null && (own & 0x10) == 0
                        ? LoadBase(baseTile)?.WalkFlags ?? 0
                        : tileFlags;
                }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
                {
                    tileFlags = 0;
                    walkFlags = 0;
                    baseTile = null;
                    flagsAt = -1;
                }

                try
                {
                    walk = TileWalk.Parse(data);
                    if (walk is null && flagsAt > 0 && baseTile is not null)
                    {
                        var baseRec = LoadBase(baseTile);
                        if (baseRec?.WalkError is not null) walkError = baseRec.WalkError;
                        else walk = baseRec?.Walk;
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException)
                {
                    walkError = ex;
                }
            }

            TileDef? tile = null;
            Exception? tileError = null;
            try { tile = ParseTile(path, data, LoadBaseTile); }
            catch (Exception ex) when (ex is NotSupportedException or FileNotFoundException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                tileError = ex;
            }

            var rec = new TdtRecord
            {
                Tile = tile,
                TileError = tileError,
                Walk = walk,
                WalkError = walkError,
                TileFlags = tileFlags,
                WalkFlags = walkFlags,
            };
            truncated = anyTruncated;
            if (!anyTruncated) _tdts[path] = rec;
            return rec;
        }
        finally
        {
            _loadingTdt.Remove(path);
        }
    }

    public TileDef? Tile(string path)
    {
        var rec = LoadTdt(path);
        if (rec is null) return null;
        if (rec.TileError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(rec.TileError).Throw();
        return rec.Tile;
    }

    /// <summary>A tile's walkability data (<see cref="TileWalk.Parse"/>); a tile over a base tile without a hull of its
    /// own has the base tile's.</summary>
    public TileWalk? Walk(string path)
    {
        var rec = LoadTdt(path);
        if (rec is null) return null;
        if (rec.WalkError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(rec.WalkError).Throw();
        return rec.Walk;
    }

    /// <summary>The u16 flags word after a .tdt's key (tile data +0x16c / +0x16d; bit 4: doodads may go on the tile;
    /// bit 0x200: made of sub-tiles). The reader (<c>0x1429fc500</c>) clears 0x100 before version 14 and 0x200 before 13.</summary>
    public int TileFlags(string path) => LoadTdt(path)?.TileFlags ?? 0;

    /// <summary>The flags the walk data carries (bit 4: doodads may go on the tile): a tile over a base tile without walk
    /// data of its own (flags bit 4) has the base tile's, as it has its hull (Leagues/Abyss's forestcave_abyssmulti_hole
    /// tiles, the Breach tower's wall variants). <see cref="TileFlags"/>' bit 3 stays the file's own: it decides the
    /// mesh objects as the tile loads (Lake's Causeway_Static_01 keeps its columns).</summary>
    public int WalkFlags(string path) => LoadTdt(path)?.WalkFlags ?? 0;

    /// <summary>Tile data +0x16f bit 0 (<c>0x141d802e0</c>, run on both object files as they load): one of the tile's
    /// objects (<see cref="TileObjects"/> or <see cref="SecondObjects"/>) is of a type with an AreaTransition component
    /// or the "waypoint" interaction (<c>0x141ec56a0</c>).</summary>
    public bool HasTransition(TileDef tile)
    {
        if (_transitionTiles.TryGetValue(tile.Path, out bool known)) return known;
        bool has = false;
        foreach (var o in TileObjects(tile)) if (IsTransitionType(o.Type)) { has = true; break; }
        if (!has) foreach (var o in SecondObjects(tile)) if (IsTransitionType(o.Type)) { has = true; break; }
        return _transitionTiles[tile.Path] = has;
    }

    /// <summary><c>0x1420020c0</c>: a tile with tile data +0x16f bit 1 (<c>0x141d802e0</c>: one of its objects' type path
    /// contains "Spawner") and no key edge other than none or a wildcard (.et +0x48 bit 7) is placed at its orientation
    /// &amp; 3, its mirror dropped (the Labyrinth's statue spawners).</summary>
    public bool Unmirrored(TileDef tile)
    {
        if (_unmirrored.TryGetValue(tile.Path, out bool known)) return known;
        bool result = tile.Key.Edges.All(e => e is null || Edge(e)?.Wildcard == true);
        if (result)
        {
            result = false;
            foreach (var o in TileObjects(tile)) if (o.Type.Contains("Spawner", StringComparison.Ordinal)) { result = true; break; }
            if (!result) foreach (var o in SecondObjects(tile)) if (o.Type.Contains("Spawner", StringComparison.Ordinal)) { result = true; break; }
        }
        return _unmirrored[tile.Path] = result;
    }

    /// <summary>A .tmd's records, null when the file does not exist.</summary>
    IReadOnlyList<TileObject>? ObjectFile(string path)
    {
        if (_objectFiles.TryGetValue(path, out var known)) return known;
        var data = read(path);
        return _objectFiles[path] = data is null ? null : TileObjectFile.Parse(data);
    }

    /// <summary><c>0x141d83340</c>: the .tmd of mesh <paramref name="index"/> (<c>0x141d83020</c>: the index-th part of the
    /// ';' list for a tile made of sub-tiles, else the whole mesh string), its last four characters replaced by ".tmd".</summary>
    string? MeshObjectsPath(TileDef tile, int index)
    {
        string? mesh = tile.Mesh;
        if ((TileFlags(tile.Path) & 0x200) != 0 && mesh is not null)
        {
            var parts = mesh.Split(';');
            mesh = index < parts.Length ? parts[index] : null;
        }
        return mesh is { Length: >= 4 } ? mesh[..^4] + ".tmd" : null;
    }

    /// <summary>Tile data +0x178 (<c>0x141d831f0</c>): for each part of the mesh's ';' list, the .tmd beside it; the last
    /// one that exists. None when the flags word has bit 3.</summary>
    public IReadOnlyList<TileObject> TileObjects(TileDef tile)
    {
        if (_tileObjects.TryGetValue(tile.Path, out var cached)) return cached;
        if ((TileFlags(tile.Path) & 8) != 0 || tile.Mesh is null) return _tileObjects[tile.Path] = [];
        IReadOnlyList<TileObject>? objects = null;
        for (int i = 0, n = tile.Mesh.Count(c => c == ';') + 1; i < n; i++)
            if (MeshObjectsPath(tile, i) is { } p && ObjectFile(p) is { } o) objects = o;
        return _tileObjects[tile.Path] = objects ?? [];
    }

    /// <summary>Tile data +0x180 (<c>0x141d816f0</c>): the .tmd the .tdt names (<see cref="TileDef.ObjectsFile"/>), e.g.
    /// a goat spawner's or a wall chest's objects. Placed after +0x178's, with no Reskin.</summary>
    public IReadOnlyList<TileObject> SecondObjects(TileDef tile) =>
        tile.ObjectsFile is { } p ? ObjectFile(p) ?? [] : [];

    /// <summary><c>0x141d82ac0</c>: the objects of a sub-tile's mesh <paramref name="index"/>, from the master's Reskin copy
    /// when there is one; null when neither exists.</summary>
    public IReadOnlyList<TileObject>? SubTileObjects(TileDef tile, int index, string? reskin)
    {
        if (MeshObjectsPath(tile, index) is not { } p) return null;
        return (reskin is { Length: > 0 } ? ReskinObjects(p, tile.Path, reskin) : null) ?? ObjectFile(p);
    }

    /// <summary><c>0x141d82d90</c> with a master's Reskin: the tile's .tmd under "alttiles/&lt;reskin&gt;/&lt;reskin&gt;_"
    /// beside it (<c>0x141d8bea0</c>), null when there is none.</summary>
    public IReadOnlyList<TileObject>? ReskinObjects(TileDef tile, string reskin) =>
        ReskinObjects(tile.Mesh is { } m && m.EndsWith(".tgt", StringComparison.OrdinalIgnoreCase) ? m : tile.Path, tile.Path, reskin);

    IReadOnlyList<TileObject>? ReskinObjects(string p, string tdtPath, string reskin)
    {
        var key = (p, tdtPath, reskin);
        if (_reskinObjects.TryGetValue(key, out var cached)) return cached;
        int slash = p.LastIndexOf('/');
        if (slash < 0) return _reskinObjects[key] = null;
        var data = read(p[..(slash + 1)] + "alttiles/" + reskin + "/" + reskin + "_" + p[(slash + 1)..^4] + ".tmd");
        if (data is null) return _reskinObjects[key] = null;
        string prefix = reskin + "_";
        var parsed = TileObjectFile.Parse(data);
        // The copy's records are named "<reskin>_<name>". The captures keep that name when its .ao exists (1_3_14_1's
        // lunaris_temple_to_battlefront_… pillars, beside the original .ao); else they place "<.tdt folder>/<name>.ao"
        // (its Hull) when the record starts with the Reskin as the master writes it (case counts) and that .ao exists,
        // else the reskinned name, a virtual .ao: 2_9_5's foothills ramps and 2_9_10_2's boss platform strip, 2_9_10_2's
        // rot_…_assHole02 / rot_…_bellyfx (no such files) and 2_10_6's blood_…_cartblocker (master "Blood") keep it.
        // The client code that does it was not found.
        var list = new List<TileObject>(parsed.Count);
        foreach (var o in parsed)
        {
            if (o.Name.StartsWith(prefix, StringComparison.Ordinal) && !AoExists(o.VirtualModel(tdtPath)))
            {
                var original = o with { Name = o.Name[prefix.Length..] };
                if (AoExists(original.VirtualModel(tdtPath))) { list.Add(original); continue; }
            }
            list.Add(o);
        }
        return _reskinObjects[key] = list;
    }

    internal bool AoExists(string path) => LoadAo(path, 0, out _).Exists;

    internal AoSet? AoSetOf(string path)
    {
        var meta = LoadAo(path, 0, out _);
        if (meta.SetError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(meta.SetError).Throw();
        return meta.Set;
    }

    internal DoodadHull? AoHull(string path)
    {
        var meta = LoadAo(path, 0, out _);
        if (meta.HullError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(meta.HullError).Throw();
        return meta.Hull;
    }

    AoMeta LoadAo(string path, int depth, out bool truncated)
    {
        truncated = false;
        if (_aoMeta.TryGetValue(path, out var hit)) return hit;
        if (depth >= 16 || !_loadingAo.Add(path)) { truncated = true; return new AoMeta(false, null, null, null, null); }
        try
        {
            var text = ReadTextUncached(path);
            if (text is null)
            {
                var missing = new AoMeta(false, null, null, null, null);
                _aoMeta[path] = missing;
                return missing;
            }
            AoSet? set = null;
            Exception? setError = null;
            if (text.Contains("AOSet", StringComparison.Ordinal))
            {
                try { set = AoSet.Parse(text); }
                catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException or IndexOutOfRangeException)
                {
                    setError = ex;
                }
            }
            var lines = TerrainText.Lines(text);
            DoodadHull? hull = null;
            Exception? hullError = null;
            try { hull = DoodadHull.Parse(lines); }
            catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException or IndexOutOfRangeException)
            {
                hullError = ex;
            }
            if (hull is null && hullError is null)
            {
                string? parent = null;
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (!trimmed.StartsWith("extends ", StringComparison.Ordinal)) continue;
                    var toks = TerrainText.Tokenize(trimmed);
                    if (toks.Count > 1) { parent = toks[1].Text; break; }
                }
                if (parent is { Length: > 0 } && parent != "nothing")
                {
                    if (depth < 15)
                    {
                        string parentPath = parent.EndsWith(".ao", StringComparison.OrdinalIgnoreCase) ? parent : parent + ".ao";
                        var parentMeta = LoadAo(parentPath, depth + 1, out truncated);
                        hull = parentMeta.Hull;
                        hullError = parentMeta.HullError;
                    }
                    else
                    {
                        truncated = true;
                    }
                }
            }
            var meta = new AoMeta(true, set, setError, hull, hullError);
            if (!truncated) _aoMeta[path] = meta;
            return meta;
        }
        finally
        {
            _loadingAo.Remove(path);
        }
    }

    /// <summary>Whether a room or tile line's object type is created as a client object (<c>0x1420481b0</c>,
    /// <c>0x142047e30</c>, vtable +0x98 = <c>0x14152f9a0</c>): the type (<c>0x141ec7c10</c>) takes its BaseEvents
    /// flags, +0x2a4 serialised (no <c>no_serialise</c>), +0x2a8 1 for <c>client_only</c> / 2 for <c>server_only</c>,
    /// +0x2ac <c>league_category</c> (60 without one, else it must be the generator's +0xd0). So: not serialised or
    /// client only, not server only. Across the captures this holds for every type, <c>DoodadNoBlocking</c> included
    /// (all 5 062 of its room and tile lines in the 117 captures the stage reaches are captured; it is not static).
    /// Types with a league category are taken as another league's. The MiscObjects.dat rows <c>DoodadNoOverlap</c> / <c>DoodadNoOverlap3</c> /
    /// <c>TileUpperDoodadNoOverlap</c> (<c>0x142035e90</c> → <c>0x142048310</c>) and <c>DoodadLayerDoodad</c>
    /// (<c>0x142035d80</c> → world vtable +0x60) go elsewhere: not ported, left out. Static: the type's Positioned has
    /// <c>static = true</c> (<c>Doodad</c>, <c>DoodadInvisible</c>); only those stamp their Hull. The others
    /// (<c>HangingSlave</c>, <c>BellyGrassClusterTrigger</c>, the <c>FlowBlocking</c> objects) are created without
    /// collision, as the captured grids show. Size: the Positioned <c>object_size</c> (0 without one) of a type whose
    /// Positioned has <c>blocking = true</c>, null otherwise (see <see cref="DoodadStage"/>). Results are cached and raw
    /// .ot text is discarded.</summary>
    internal (bool Created, bool Static, int? Size) ClientType(string type)
    {
        if (_clientTypes.TryGetValue(type, out var known)) return known;
        bool? noSerialise = null, clientOnly = null, serverOnly = null;
        bool league = false, found = false, isStatic = false;
        bool? blocking = null;
        int? size = null;
        // The .ot and the ones it extends, nearest first: the first value of a key wins.
        string? t = type;
        for (int depth = 0; t is { Length: > 0 } && t != "nothing" && depth < 16; depth++)
        {
            var text = ReadTextUncached(t + ".ot");
            if (text is null) break;
            found = true;
            var lines = TerrainText.Lines(text);
            int braces = 0;
            string block = "";
            string? next = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                if (l.Length == 0) continue;
                // A component is a top-level block (the client section's blocks are one level down).
                if (braces == 0 && l != "{" && l != "}") block = l;
                if (next is null && l.StartsWith("extends ", StringComparison.Ordinal))
                {
                    var toks = TerrainText.Tokenize(l);
                    if (toks.Count > 1) next = toks[1].Text;
                }
                if (l.Contains('='))
                {
                    string compact = l.Replace(" ", "").Replace("\t", "");
                    if (braces == 1 && block == "Positioned")
                    {
                        if (compact == "static=true") isStatic = true;
                        else if (size is null && compact.StartsWith("object_size=", StringComparison.Ordinal)
                            && int.TryParse(compact.AsSpan("object_size=".Length), out int sz)) size = sz;
                        else if (blocking is null && compact.StartsWith("blocking=", StringComparison.Ordinal))
                            blocking = compact == "blocking=true";
                    }
                    if (compact.StartsWith("no_serialise=", StringComparison.Ordinal)) noSerialise ??= compact.EndsWith("=true", StringComparison.Ordinal);
                    else if (compact.StartsWith("client_only=", StringComparison.Ordinal)) clientOnly ??= compact.EndsWith("=true", StringComparison.Ordinal);
                    else if (compact.StartsWith("server_only=", StringComparison.Ordinal)) serverOnly ??= compact.EndsWith("=true", StringComparison.Ordinal);
                    else if (compact.StartsWith("league_category=", StringComparison.Ordinal)) league = true;
                }
                for (int k = 0; k < l.Length; k++)
                {
                    if (l[k] == '{') braces++;
                    else if (l[k] == '}') braces--;
                }
            }
            t = next;
        }
        string name = type[(type.LastIndexOf('/') + 1)..];
        bool routed = name is "DoodadNoOverlap" or "TileUpperDoodadNoOverlap" or "DoodadLayerDoodad";
        bool created = found && !routed && !league && (noSerialise == true || clientOnly == true) && serverOnly != true;
        return _clientTypes[type] = (created, isStatic, blocking == true ? size ?? 0 : null);
    }

    /// <summary>Cached effect .ot <c>animated_object</c> model path (discards raw .ot text).</summary>
    internal string? EffectModel(string type)
    {
        if (_effectModels.TryGetValue(type, out var cached)) return cached;
        string? result = null;
        if (ReadTextUncached(type + ".ot") is { } text)
        {
            foreach (var raw in TerrainText.Lines(text))
            {
                string l = raw.Trim();
                if (!l.StartsWith("animated_object", StringComparison.Ordinal)) continue;
                int first = l.IndexOf('"'), last = l.LastIndexOf('"');
                if (first >= 0 && last > first) { result = l[(first + 1)..last]; break; }
            }
        }
        return _effectModels[type] = result;
    }

    public bool IsTransitionType(string type)
    {
        if (_transitionTypes.TryGetValue(type, out bool known)) return known;
        bool result = false;
        string? t = type;
        for (int depth = 0; t is { Length: > 0 } && t != "nothing" && depth < 16 && !result; depth++)
        {
            var text = ReadTextUncached(t + ".ot");
            if (text is null) break;
            string? next = null;
            foreach (var raw in TerrainText.Lines(text))
            {
                string l = raw.Trim();
                if (l == "AreaTransition" || l.Replace(" ", "") == "action_name=\"waypoint\"") { result = true; break; }
                if (next is null && l.StartsWith("extends ", StringComparison.Ordinal))
                {
                    var toks = TerrainText.Tokenize(l);
                    if (toks.Count > 1) next = toks[1].Text;
                }
            }
            t = next;
        }
        return _transitionTypes[type] = result;
    }

    internal TileStore TileStore(string path)
    {
        if (_tileStores.TryGetValue(path, out var hit)) return hit;
        var store = new TileStore(this, TileListCached(path));
        _tileStores[path] = store;
        return store;
    }

    internal DungeonRoomSet DungeonRoomSet(string? path)
    {
        if (path is null) return _emptyRoomSet ??= new DungeonRoomSet(this, null);
        if (_dungeonRoomSets.TryGetValue(path, out var hit)) return hit;
        var set = new DungeonRoomSet(this, path);
        _dungeonRoomSets[path] = set;
        return set;
    }

    internal RoomSetIndex RoomSetIndex(string path)
    {
        if (_roomSetIndices.TryGetValue(path, out var hit)) return hit;
        var index = new RoomSetIndex(this, path);
        _roomSetIndices[path] = index;
        return index;
    }

    internal List<OverlayPass> OverlayPasses(string path)
    {
        if (_overlayPasses.TryGetValue(path, out var hit)) return hit;
        var passes = Overlays.Parse(this, path);
        _overlayPasses[path] = passes;
        return passes;
    }

    internal DoodadTable? DoodadTable(string path)
    {
        if (_doodadTables.TryGetValue(path, out var hit)) return hit;
        var text = ReadTextUncached(path);
        var table = text is null ? null : Generation.DoodadTable.Parse(text);
        _doodadTables[path] = table;
        return table;
    }

    internal EdgeCombiner EdgeCombiner(string path, string relativeTo)
    {
        var key = (path, relativeTo);
        if (_edgeCombiners.TryGetValue(key, out var hit)) return hit;
        var combiner = Generation.EdgeCombiner.Parse(ReadTextUncached(path) ?? "", relativeTo);
        _edgeCombiners[key] = combiner;
        return combiner;
    }

    internal Dictionary<string, string> Master(string path)
    {
        if (_masters.TryGetValue(path, out var hit)) return hit;
        var master = TerrainText.KeyValues(ReadTextUncached(path) ?? throw new FileNotFoundException(path));
        _masters[path] = master;
        return master;
    }

    /// <summary>A FileGroups file (.fgp, master +0x268, <c>0x141feec00</c>): after the version line, a quoted group name,
    /// then its files (relative to the .fgp) until the next name.</summary>
    internal Dictionary<string, IReadOnlyList<string>> FileGroups(string path)
    {
        if (_fileGroups.TryGetValue(path, out var hit)) return hit;
        var groups = new Dictionary<string, IReadOnlyList<string>>();
        List<string>? current = null;
        foreach (var line in TerrainText.Lines(ReadTextUncached(path) ?? throw new FileNotFoundException(path)))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith("version", StringComparison.OrdinalIgnoreCase)) continue;
            if (t.StartsWith('"')) groups[t.Trim('"')] = current = [];
            else current?.Add(TerrainText.Resolve(path, t));
        }
        _fileGroups[path] = groups;
        return groups;
    }

    TileDef ParseTile(string path, byte[] data, Func<string, TileDef?> loadBase)
    {
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        string table = Encoding.Unicode.GetString(data, 8, 2 * length);
        byte[] h = data[(8 + 2 * length)..];
        string? Str(int at)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(at));
            if (offset == uint.MaxValue || offset >= table.Length) return null;
            int end = table.IndexOf('\0', (int)offset);
            string s = table[(int)offset..(end < 0 ? table.Length : end)];
            return s.Length == 0 ? null : s;
        }
        // The tag and key from byte t on: tag u32, edges 4 × u32, size 2 bytes, corner grounds 4 × u32, heights and
        // both point sets 4 bytes each.
        (string Tag, TileKey Key, string?[] Raw) TagAndKey(int t)
        {
            var key = new TileKey { Width = h[t + 20], Height = h[t + 21] };
            var raw = new string?[4];
            for (int i = 0; i < 4; i++)
            {
                key.Edges[i] = Str(t + 4 + 4 * i);
                string? ground = raw[i] = Str(t + 22 + 4 * i);
                key.Grounds[i] = Ground(ground) is { IgnoredInKeys: true } ? null : ground;
                key.Heights[i] = (sbyte)h[t + 38 + i];
                key.PointA[i] = h[t + 42 + i];
                key.PointB[i] = h[t + 46 + i];
            }
            return (Str(t) ?? "", key, raw);
        }
        // 0x1429fc500: a tile naming a base tile (u32 0) takes the base's data; a flags byte follows, each bit a group of
        // fields the file gives itself, in this order from byte 5: bit 3 its own tag and key (as above, 50 bytes), bit 1
        // a string (the file's own .tmd), bit 2 a string (setter +0x50, not read by the generator), bit 5 its orientation
        // restriction byte (setter +0x58, tile data +0x171; its unique-mesh data follows later). Bit 4 marks its packed
        // sub-tiles (its hull, with a size the key gives), which the generator does not read. Bits 0 and 6 are not
        // ported (Breach tower and Lake tiles have 0x2a / 0x1c, 2026-10-27).
        if (Str(0) is { } basePath)
        {
            byte own = h[4];
            if ((own & ~0x3f) != 0) throw new NotSupportedException($"{path}: a tile over a base tile with fields 0x{own:x2} of its own is not ported");
            // Bit 0: its mesh (u32) first, and later its own vertex blocks; then bit 3's tag and key (or bit 4's 2-byte size),
            // then the u16 vertex-flags word, then (bit 5) the restriction byte.
            int keyAt = 5 + ((own & 1) != 0 ? 4 : 0);
            int flagsAt = keyAt + ((own & 8) != 0 ? 50 : (own & 0x10) != 0 ? 2 : 0);
            int at = flagsAt + 2;
            var baseTile = loadBase(basePath) ?? throw new FileNotFoundException(basePath);
            var (ownTag, ownKey, ownRaw) = (own & 8) != 0 ? TagAndKey(keyAt) : (baseTile.Tag, baseTile.Key, baseTile.KeyGrounds);
            string?[] ownGrounds = baseTile.VertexGrounds;
            sbyte[] ownHeights = baseTile.VertexHeights;
            if ((own & 9) != 0 && flagsAt + 2 <= h.Length)
            {
                // Blocks the word leaves out stay the base tile's (the Theatre's BackStageThickWall_St_05, its own mesh
                // over St_01 with the word 0, keeps St_01's black_inside_wall vertices).
                ushort vf = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(flagsAt));
                var (vg, vh) = (vf & 2) != 0 ? VertexBlock(h, table.Length, ownKey.Width, ownKey.Height, (vf & 1) != 0, (own & 8) != 0 ? keyAt : 8, overBase: true)
                    : (vf & 1) != 0 ? (null, HeightBlock(h, table.Length, ownKey)) : (null, null);
                if (vg is not null) ownGrounds = [.. vg.Select(o => o == uint.MaxValue ? null : TableString(table, o))];
                if (vh is not null) ownHeights = vh;
            }
            if (ownKey.Width != baseTile.Width || ownKey.Height != baseTile.Height)
                throw new NotSupportedException($"{path}: a tile over a base tile of another size is not ported");
            return baseTile with
            {
                Path = path,
                Tag = ownTag,
                Key = ownKey,
                RawGrounds = ownRaw,
                Mesh = (own & 1) != 0 ? Str(5) : baseTile.Mesh,
                VertexGrounds = ownGrounds,
                VertexHeights = ownHeights,
                Restriction = (own & 0x20) != 0 && at < h.Length ? h[at] : baseTile.Restriction,
                ObjectsFile = FindTmdInTable(table) ?? baseTile.ObjectsFile,
                NoMeshObjects = (own & 3) == 0,
            };
        }
        var (tag, key, rawGrounds) = TagAndKey(8);
        // The u16 after the key says which vertex blocks the tile has (bit 2 grounds, bit 1 heights).
        ushort flags = h.Length >= 60 ? BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(58)) : (ushort)0;
        var (grounds, heights) = (flags & 2) != 0 ? VertexBlock(h, table.Length, key.Width, key.Height, (flags & 1) != 0)
            : (flags & 1) != 0 ? (null, HeightBlock(h, table.Length, key)) : (null, null);
        // 0x1429fc500: from version 10, a tile without a base tile has one more byte after the flags word, its
        // orientation restriction mask (tile data +0x171, set by 0x141d80e70).
        int version = (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
        byte restriction = version > 9 && h.Length >= 61 ? h[60] : (byte)0;
        return new TileDef(path, tag, key)
        {
            RawGrounds = rawGrounds,
            Restriction = restriction,
            VertexGrounds = grounds is null ? [] : [.. grounds.Select(o => o == uint.MaxValue ? null : TableString(table, o))],
            VertexHeights = heights ?? [],
            Mesh = Str(4),
            ObjectsFile = FindTmdInTable(table),
        };
    }

    static string? FindTmdInTable(string table)
    {
        int start = 0;
        while (start < table.Length)
        {
            int end = table.IndexOf('\0', start);
            if (end < 0) end = table.Length;
            int len = end - start;
            if (len >= 4 && table.AsSpan(end - 4, 4).Equals(".tmd", StringComparison.OrdinalIgnoreCase))
                return table[start..end];
            start = end + 1;
        }
        return null;
    }

    static string? TableString(string table, uint offset)
    {
        if (offset >= table.Length) return null;
        int end = table.IndexOf('\0', (int)offset);
        string s = table[(int)offset..(end < 0 ? table.Length : end)];
        return s.Length == 0 ? null : s;
    }

    /// <summary>The vertex block of a .tdt (<c>0x1429fc500</c>: (w + 1) × (h + 1) u32 ground strings when the flags
    /// word has bit 2, then as many i8 heights with bit 1, then two u32 strings and a byte). It follows the sub-tile
    /// records, whose packing (<c>0x1429fed00</c>) is not ported, so the block is found by a scan from the end: the
    /// last place where every value is a string offset and the four corners are the key's corner grounds (the header's,
    /// grounds left out of keys included), followed by two string offsets (after the heights when
    /// <paramref name="hasHeights"/>).</summary>
    static (uint[]? Grounds, sbyte[]? Heights) VertexBlock(byte[] h, int tableLength, int w, int ht, bool hasHeights, int keyAt = 8,
        bool overBase = false)
    {
        int n = (w + 1) * (ht + 1);
        uint U(int at) => BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(at));
        bool Valid(uint o) => o == uint.MaxValue || o < tableLength;
        int g = keyAt + 22;
        uint c0 = U(g), c1 = U(g + 4), c2 = U(g + 8), c3 = U(g + 12);
        // A tile over a base tile ends with its block (no two strings after it).
        for (int p = h.Length - 4 * n - (hasHeights ? n : 0) - (overBase ? 0 : 8); p >= 58; p--)
        {
            if (U(p) != c0 || U(p + 4 * w) != c1 || U(p + 4 * (n - 1)) != c2 || U(p + 4 * (n - 1 - w)) != c3) continue;
            bool ok = true;
            for (int i = 0; i < n && ok; i++) ok = Valid(U(p + 4 * i));
            if (!ok) continue;
            var grounds = new uint[n];
            for (int i = 0; i < n; i++) grounds[i] = U(p + 4 * i);
            int after = p + 4 * n, tail = after + (hasHeights ? n : 0);
            if (overBase ? tail != h.Length : tail + 8 > h.Length || !Valid(U(tail)) || !Valid(U(tail + 4))) continue;
            sbyte[]? heights = null;
            if (hasHeights)
            {
                heights = new sbyte[n];
                for (int i = 0; i < n; i++) heights[i] = (sbyte)h[after + i];
            }
            return (grounds, heights);
        }
        return (null, null);
    }

    /// <summary>The vertex block of a .tdt with heights and no grounds (flags word bit 1 only): (w + 1) × (h + 1) i8
    /// heights, then two u32 strings and a byte. Found like <see cref="VertexBlock"/>: the last place whose four corners
    /// are the key's corner heights, followed by two string offsets.</summary>
    static sbyte[]? HeightBlock(byte[] h, int tableLength, TileKey key)
    {
        int w = key.Width, n = (w + 1) * (key.Height + 1);
        bool Valid(int at) => BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(at)) is var o && (o == uint.MaxValue || o < tableLength);
        for (int p = h.Length - n - 8; p >= 58; p--)
        {
            if ((sbyte)h[p] != key.Heights[0] || (sbyte)h[p + w] != key.Heights[1] || (sbyte)h[p + n - 1] != key.Heights[2] ||
                (sbyte)h[p + n - 1 - w] != key.Heights[3]) continue;
            if (!Valid(p + n) || !Valid(p + n + 4)) continue;
            var heights = new sbyte[n];
            for (int i = 0; i < n; i++) heights[i] = (sbyte)h[p + i];
            return heights;
        }
        return null;
    }

    /// <summary>A tile list (.tst, <c>0x142a003a0</c>): per line an optional weight (1), the .tdt and orientation
    /// words (I, R90, FR180, …) as a mask of allowed orientations (none: all, 0xff); nested lists through "include"
    /// lines. A line starting with "//" is a comment (<c>0x142a003a0</c>, and the .rs reader <c>0x142a16cb0</c>):
    /// 94 room sets comment rooms out as <c>//!100 "…"</c>.</summary>
    public List<(int Weight, string Path, int Mask)> TileList(string path) => [.. TileListCached(path)];

    internal IReadOnlyList<(int Weight, string Path, int Mask)> TileListCached(string path)
    {
        if (_tileLists.TryGetValue(path, out var cached)) return cached;
        TileListWalkState? state = null;
        return LoadTileList(path, 0, ref state, out _, out _);
    }

    IReadOnlyList<(int Weight, string Path, int Mask)> LoadTileList(string path, int depth,
        ref TileListWalkState? state, out bool depthTruncated, out int minHitDepth)
    {
        depthTruncated = false;
        minHitDepth = int.MaxValue;
        if (_tileLists.TryGetValue(path, out var cached)) return cached;
        if (state is not null && state.Memo.TryGetValue((path, depth), out var memoHit))
        {
            depthTruncated = memoHit.DepthTruncated;
            minHitDepth = memoHit.MinHitDepth;
            return memoHit.Items;
        }
        if (_loadingTileLists.TryGetValue(path, out int activeDepth))
        {
            minHitDepth = activeDepth;
            return [];
        }
        if (depth >= 32)
        {
            depthTruncated = true;
            return [];
        }
        if (state is not null)
        {
            if (state.RemainingVisits <= 0)
            {
                state.BudgetHit = true;
                depthTruncated = true;
                return [];
            }
            state.RemainingVisits--;
        }
        _loadingTileLists[path] = depth;
        try
        {
            var result = new List<(int, string, int)>();
            foreach (var line in TerrainText.Lines(ReadTextUncached(path) ?? ""))
            {
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                var t = TerrainText.Tokenize(line);
                int q = t.FindIndex(x => x.Quoted);
                if (q < 0) continue;
                string p = TerrainText.Resolve(path, t[q].Text);
                if (t.Count > 0 && t[0].Text == "include")
                {
                    state ??= new TileListWalkState();
                    var included = LoadTileList(p, depth + 1, ref state, out bool childDepthTrunc, out int childMinHit);
                    if (childDepthTrunc) depthTruncated = true;
                    if (childMinHit < minHitDepth) minHitDepth = childMinHit;
                    result.AddRange(included);
                    continue;
                }
                int weight = q > 0 && t[0].IsNumber ? t[0].Int : 1;
                int mask = 0;
                for (int wi = q + 1; wi < t.Count; wi++)
                {
                    int o = Orientation.Parse(t[wi].Text);
                    if (o == 8) throw new InvalidDataException($"{path}: \"{t[wi].Text}\" is not a valid Orientation");
                    mask |= 1 << o;
                }
                result.Add((weight, p, mask == 0 ? 0xff : mask));
            }
            bool budgetHit = state?.BudgetHit == true;
            if (!depthTruncated && minHitDepth == int.MaxValue && !budgetHit)
            {
                _tileLists[path] = result;
            }
            else if (state is not null && !budgetHit && depth > 0)
            {
                // Scoped to the active parent (depth - 1) so sibling includes under the same ancestor chain
                // reuse this result without leaking depth- or cycle-dependent partials across unrelated branches.
                var key = (path, depth);
                state.Memo[key] = (result, depthTruncated, minHitDepth);
                (state.ScopedMemo[depth - 1] ??= []).Add(key);
            }
            return result;
        }
        finally
        {
            _loadingTileLists.Remove(path);
            if (state is not null && state.ScopedMemo[depth] is { Count: > 0 } scoped)
            {
                foreach (var k in scoped) state.Memo.Remove(k);
                scoped.Clear();
            }
        }
    }

    GftRecord? LoadGft(string path)
    {
        if (_gfts.TryGetValue(path, out var hit)) return hit;
        var text = ReadTextUncached(path);
        if (text is null) return _gfts[path] = null;
        var groups = new Dictionary<string, List<(int, string, int)>>(StringComparer.Ordinal);
        var edgeTypes = new List<EdgePoint>();
        List<(int, string, int)>? current = null;
        foreach (var line in TerrainText.Lines(text))
        {
            var t = TerrainText.Tokenize(line);
            if (t.Count == 1 && t[0].Quoted) current = groups.TryGetValue(t[0].Text, out var had) ? had : groups[t[0].Text] = [];
            else if (t.Count == 2 && t[0].Quoted && t[1].IsNumber)
            {
                // An edge type header ("path.et" mode, 0x141ff6140) files its lines under its own key (+0x40 / +0xc0),
                // which no ported stage reads.
                current = null;
                edgeTypes.Add(new EdgePoint(TerrainText.Resolve(path, t[0].Text), t[1].Int));
            }
            else if (t.Count >= 2 && t[0].IsNumber && t[1].Quoted && current is not null)
                current.Add((t[0].Int, TerrainText.Resolve(path, t[1].Text), t.Count > 2 ? Orientation.Parse(t[2].Text) : 8));
        }
        // A header without lines makes no group: its ground takes the default ones (the Gardens hideout's empty
        // "BlackInsideWall", 2026-10-27).
        foreach (var name in groups.Where(g => g.Value.Count == 0).Select(g => g.Key).ToList()) groups.Remove(name);
        return _gfts[path] = new GftRecord(groups, edgeTypes);
    }

    /// <summary>A fill tile list (.gft, version 2): a quoted ground name, then "weight path [orientation]" lines (I, R90 …
    /// FR270; none = 8, any).</summary>
    public Dictionary<string, List<(int Weight, string Path, int Orientation)>> FillTiles(string path) =>
        LoadGft(path)?.Fills ?? [];

    /// <summary>A fill tile list's edge type headers ("path.et" mode), in file order: the FillTiles object's +0x140 list
    /// (<c>0x141ff6140</c>), whose edge tiles get their open sides filled (<c>0x141ff5540</c>).</summary>
    public List<EdgePoint> FillEdgeTypes(string path) =>
        LoadGft(path)?.EdgeTypes ?? [];

    /// <summary>A room (.arm): its dictionary, tag, size and slot grid. Slot keys are resolved to paths.</summary>
    public RoomDef? Room(string path)
    {
        if (_rooms.TryGetValue(path, out var hit)) return hit;
        var text = ReadTextUncached(path);
        var value = text is null ? null : ParseRoom(path, text);
        _rooms[path] = value;
        return value;
    }

    /// <summary>A room file as <see cref="Terrain.RoomFile"/> reads it (its named points), parsed once (AreaExits).</summary>
    public Terrain.RoomFile? ArmFile(string path)
    {
        if (_armFiles.TryGetValue(path, out var hit)) return hit;
        var text = ReadTextUncached(path);
        var value = text is null ? null : Terrain.RoomFile.Parse(text);
        _armFiles[path] = value;
        return value;
    }

    /// <summary><c>0x142a18700</c>'s header up to the unit overlap (room data +1): version, dictionary, unit size (x, then
    /// y before version 31), then the overlap after version 21 (0 before).</summary>
    static int HeaderOverlap(List<TerrainText.Token>[] lines)
    {
        int version = -1, dictCount = -1, seen = 0, target = -1;
        for (int li = 0; li < lines.Length; li++)
        {
            var line = lines[li];
            for (int ti = 0; ti < line.Count; ti++)
            {
                var tok = line[ti];
                if (seen == 0) { if (tok.Text != "version") return 0; }
                else if (seen == 1) { if (!tok.IsNumber) return 0; version = tok.Int; }
                else if (seen == 2)
                {
                    if (!tok.IsNumber) return 0;
                    dictCount = tok.Int;
                    if (version <= 0x15) return 0;
                    target = 3 + dictCount + (version < 0x1f ? 2 : 1);
                }
                else if (seen == target) return tok.IsNumber ? tok.Int : 0;
                seen++;
            }
        }
        return 0;
    }

    RoomDef? ParseRoom(string path, string text)
    {
        var file = RoomFile.Parse(text);
        if (file.RoomKey is null) return null;
        var lines = TerrainText.Lines(text).Select(TerrainText.Tokenize).ToArray();
        int w = file.Width, h = file.Height, at = -1;
        // Values per key: as many as the room's own key line has (24; 23 in older versions, without the extra).
        int values = lines.FirstOrDefault(l => l.Count > 3 && l[0].Text == "k")?.Skip(1).TakeWhile(x => x.IsNumber).Count() ?? 24;
        // The slot grid: the first run of h lines that each hold exactly w slots after the room's own key line (the
        // first slot line after the tag, as RoomFile finds it; a 1 × 1 room's "s" key line would pass as a grid).
        int tagLine = Array.FindIndex(lines, l => l.Count == 1 && l[0].Quoted);
        int keyLine = Array.FindIndex(lines, tagLine + 1, l => l.Count > 0 && !l[0].Quoted && l[0].Text is "k" or "n" or "s" or "f" or "o");
        for (int k = keyLine + 1; k + h <= lines.Length && at < 0; k++)
            if (lines[k].Count > 0 && !lines[k][0].Quoted && lines[k][0].Text is "k" or "n" or "s" or "f" or "o" && Grid(lines, k, w, h, values) is not null)
                at = k;
        if (at < 0) return null;
        var slots = Grid(lines, at, w, h, values)!;
        var grid = new RoomSlot[w, h];
        foreach (var (kind, col, row, v) in slots)
        {
            TileKey? key = null;
            string tag = "";
            int extra = 0, corner = 0;
            if (v is not null)
            {
                key = new TileKey { Width = (byte)v[0], Height = (byte)v[1] };
                for (int i = 0; i < 4; i++)
                {
                    key.Edges[i] = Path(file, v[2 + i]);
                    key.PointA[i] = (byte)v[6 + 2 * i];
                    key.PointB[i] = (byte)v[7 + 2 * i];
                    key.Grounds[i] = Path(file, v[14 + i]);
                    key.Heights[i] = (sbyte)v[18 + i];
                }
                OrderPoints(key);
                // 0x142a17600: the corners keep their heights above the lowest, which becomes the slot's height (+0x132).
                // The last number (version > 18, "corner") is not the height but the key's anchor corner.
                int low = Math.Min(Math.Min(key.Heights[0], key.Heights[1]), Math.Min(key.Heights[2], key.Heights[3]));
                for (int i = 0; i < 4; i++) key.Heights[i] -= (sbyte)low;
                tag = file.Dict(v[22]);
                extra = low;
                if (kind == 'k' && values > 23) corner = v[23];
            }
            grid[col, row] = new RoomSlot(kind, col, row, key, tag, extra) { Corner = corner };
        }
        var rk = file.RoomKey;
        var roomKey = new TileKey { Width = (byte)rk.Width, Height = (byte)rk.Height };
        for (int i = 0; i < 4; i++)
        {
            roomKey.Edges[i] = Path(file, rk.Edges[i]);
            roomKey.PointA[i] = (byte)rk.Points[2 * i];
            roomKey.PointB[i] = (byte)rk.Points[2 * i + 1];
            roomKey.Grounds[i] = Path(file, rk.Grounds[i]);
            roomKey.Heights[i] = (sbyte)rk.Heights[i];
        }
        // As for the slots, the corners keep their heights above the lowest (0x142a17600).
        int roomLow = Math.Min(Math.Min(roomKey.Heights[0], roomKey.Heights[1]), Math.Min(roomKey.Heights[2], roomKey.Heights[3]));
        for (int i = 0; i < 4; i++) roomKey.Heights[i] -= (sbyte)roomLow;
        // The inner vertex grounds: the file's last line, when it holds exactly (w − 1) × (h − 1) whole numbers (rooms
        // without them end with the single counts of the sections before).
        int inner = Math.Max(0, w - 1) * Math.Max(0, h - 1);
        var last = lines.LastOrDefault(l => l.Count > 0);
        string?[] vertexGrounds = [];
        if (inner > 0 && last is not null && last.Count == inner && last.All(t => t.IsNumber && !t.Text.Contains('.')))
            vertexGrounds = [.. last.Select(t => Path(file, t.Int))];
        return new RoomDef(path, file.Tag, roomKey, grid) { PointCount = file.Points.Count(p => p.Section == 0), VertexGrounds = vertexGrounds, Overlap = HeaderOverlap(lines), Doodads = file.Doodads, Points = file.Points, PointsLoaded = true, Links = file.Links };
    }

    /// <summary><c>0x141d83f50</c>, as <c>0x141ff9a60</c> turns a room slot into its key: per side, no edge puts both
    /// points at the side's length (3 per tile), an edge that is not virtual (.et +0x48 flag 4) its second point there,
    /// and a virtual edge's points go in ascending order (rooms write some descending; tiles never do, and the store's
    /// lookup compares the keys byte for byte).</summary>
    void OrderPoints(TileKey key)
    {
        for (int i = 0; i < 4; i++)
        {
            byte length = (byte)(((i & 1) == 0 ? key.Width : key.Height) * 3);
            if (key.Edges[i] is null) key.PointA[i] = key.PointB[i] = length;
            else if (Edge(key.Edges[i]) is not { Virtual: true }) key.PointB[i] = length;
            else if (key.PointB[i] < key.PointA[i]) (key.PointA[i], key.PointB[i]) = (key.PointB[i], key.PointA[i]);
        }
    }

    static string? Path(RoomFile file, int index) => file.Dict(index) is { Length: > 0 } s ? s : null;

    static List<(char, int, int, int[]?)>? Grid(List<TerrainText.Token>[] lines, int first, int w, int h, int values)
    {
        var slots = new List<(char, int, int, int[]?)>();
        for (int row = 0; row < h; row++)
        {
            var t = lines[first + row];
            int col = 0, i = 0;
            while (i < t.Count)
            {
                switch (t[i].Text)
                {
                    case "k":
                        if (i + values >= t.Count) return null;
                        var v = new int[24];
                        for (int k = 0; k < values; k++)
                        {
                            if (!t[i + 1 + k].IsNumber) return null;
                            v[k] = t[i + 1 + k].Int;
                        }
                        slots.Add(('k', col, row, v));
                        i += values + 1;
                        break;
                    case "f":
                        // "f N": a 1 × 1 slot with no edges or grounds and tag N (forced tiles such as "forcedblank").
                        if (i + 1 >= t.Count || !t[i + 1].IsNumber) return null;
                        var f = new int[24];
                        f[0] = f[1] = 1;
                        for (int k = 6; k < 14; k++) f[k] = 3; // edge points: none (the edge's length)
                        f[22] = t[i + 1].Int;
                        slots.Add(('f', col, row, f));
                        i += 2;
                        break;
                    case "s":
                        // "s": a 1 × 1 slot with no edges, grounds or tag (the fill takes it, 0x141fef200).
                        var e = new int[24];
                        e[0] = e[1] = 1;
                        for (int k = 6; k < 14; k++) e[k] = 3;
                        slots.Add(('s', col, row, e));
                        i++;
                        break;
                    case "n" or "o":
                        slots.Add((t[i].Text[0], col, row, null));
                        i++;
                        break;
                    default:
                        return null;
                }
                col++;
            }
            if (col != w) return null;
        }
        return slots;
    }
}
