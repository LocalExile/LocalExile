namespace GameServer.Data.Terrain.Generation;

/// <summary>One exit of a dungeon room: a unit side's door type (an .et, null = no door), height and chirality. A
/// room of w × h units has 2(w + h) exits, clockwise from the top-left: top left to right, right top to bottom, bottom
/// right to left, left bottom to top.</summary>
public readonly record struct RoomExit(string? Type, sbyte Height, bool Chirality);

/// <summary>A room (.arm) as the dungeon generator sees it (<c>0x142a18700</c>): unit size, size in units, tag,
/// uniqueness and exits, with its RoomSet weight and orientation mask, and the parsed slots for tilising.</summary>
public sealed record DungeonRoom(string Path, int Unit, int Width, int Height, string Tag, bool Unique, RoomExit[] Exits,
    int Weight, int Mask, RoomDef? Def)
{
    TerrainCache? _files;
    RoomDef? _def = Def;
    bool _defLoaded = Def is not null;
    string? _defPath = Def is not null ? Path : null;
    readonly bool _hasHeaderKey;
    readonly string? _headerPath;
    RoomExit[]?[]? _turnedExits;

    DungeonRoom(DungeonRoom original)
    {
        Path = original.Path;
        Unit = original.Unit;
        Width = original.Width;
        Height = original.Height;
        Tag = original.Tag;
        Unique = original.Unique;
        Exits = original.Exits;
        Weight = original.Weight;
        Mask = original.Mask;
        _files = original._files;
        _def = original._def;
        _defLoaded = original._defLoaded;
        _defPath = original._defPath;
        _hasHeaderKey = original._hasHeaderKey;
        _headerPath = original._headerPath;
        FirstHeaderEdge = original.FirstHeaderEdge;
        HeaderUniformGround = original.HeaderUniformGround;
        HeaderGround0 = original.HeaderGround0;
        _turnedExits = null;
    }

    internal DungeonRoom(string path, int unit, int width, int height, string tag, bool unique, RoomExit[] exits,
        int weight, int mask, TerrainCache files, bool hasHeaderKey, string? firstHeaderEdge, bool headerUniformGround, string? headerGround0)
        : this(path, unit, width, height, tag, unique, exits, weight, mask, null)
    {
        _files = files;
        _defLoaded = false;
        _defPath = null;
        _hasHeaderKey = hasHeaderKey;
        _headerPath = hasHeaderKey ? path : null;
        FirstHeaderEdge = firstHeaderEdge;
        HeaderUniformGround = headerUniformGround;
        HeaderGround0 = headerGround0;
    }

    public RoomDef? Def
    {
        get
        {
            if (_defLoaded && (_files is null || string.Equals(_defPath, Path, StringComparison.Ordinal))) return _def;
            _def = _files?.Room(Path);
            _defPath = Path;
            _defLoaded = true;
            return _def;
        }
        init
        {
            _files = null;
            _def = value;
            _defPath = null;
            _defLoaded = true;
        }
    }

    internal bool HasHeaderKey => _hasHeaderKey && _files is not null && string.Equals(_headerPath, Path, StringComparison.Ordinal);
    internal string? FirstHeaderEdge { get; }
    internal bool HeaderUniformGround { get; }
    internal string? HeaderGround0 { get; }

    internal RoomExit[] TurnedExits(int orientation, Func<string, bool> directional)
    {
        if (orientation is <= 0 or >= 8) return Exits;
        var cache = _turnedExits;
        if (cache is null || !ReferenceEquals(cache[0], Exits))
        {
            cache = new RoomExit[]?[8];
            cache[0] = Exits;
            _turnedExits = cache;
        }
        return cache[orientation] ??= DungeonRoomSet.TurnExits(Exits, Width, Height, orientation, directional);
    }

    public bool Equals(DungeonRoom? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (!EqualityComparer<string>.Default.Equals(Path, other.Path)
            || Unit != other.Unit
            || Width != other.Width
            || Height != other.Height
            || !EqualityComparer<string>.Default.Equals(Tag, other.Tag)
            || Unique != other.Unique
            || !EqualityComparer<RoomExit[]>.Default.Equals(Exits, other.Exits)
            || Weight != other.Weight
            || Mask != other.Mask)
            return false;
        if (_files is not null && ReferenceEquals(_files, other._files)) return true;
        return EqualityComparer<RoomDef?>.Default.Equals(Def, other.Def);
    }

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Path);
        hc.Add(Unit);
        hc.Add(Width);
        hc.Add(Height);
        hc.Add(Tag);
        hc.Add(Unique);
        hc.Add(Exits);
        hc.Add(Weight);
        hc.Add(Mask);
        return hc.ToHashCode();
    }

    /// <summary>The .arm reader's special flag (room data +8, <c>0x142a18700</c>): the tag starts with "special".</summary>
    public bool Special => Tag.StartsWith("special", StringComparison.Ordinal);

    /// <summary>Room data +4: the number after "special" (its list at room set +0x1c0), else −1.</summary>
    public int Number => Special && !Tag.StartsWith("specialchance", StringComparison.Ordinal) && Tag.Length > 7 &&
        int.TryParse(Tag.AsSpan(7), out int n) ? n : -1;

    /// <summary>Room data +5: the chance in percent of a "specialchance…" room (the number after it), else 100.</summary>
    public int Chance => Tag.StartsWith("specialchance", StringComparison.Ordinal) && Tag.Length > 13 &&
        int.TryParse(Tag.AsSpan(13), out int c) ? c : 100;
}

/// <summary>A master's RoomSet (.rs) for the dungeon generator (<c>0x141ffe180</c>): its rooms in file order, and
/// per door type the room sizes the grid fill may use (<c>0x141ffbfb0</c>, <c>0x141ffcba0</c>).</summary>
sealed class DungeonRoomSet
{
    /// <summary>The door type the generator uses where none is given (the string at 0x1445cc118).</summary>
    public const string Rooms = "Metadata/Terrain/Dungeon/rooms.et";

    public readonly List<DungeonRoom> All = [];
    readonly Dictionary<string, List<(int W, int H, int Weight)>> _sizes = new(StringComparer.OrdinalIgnoreCase);

    // Pre-indexed lookups built lazily / incrementally from All (safe even when plugins append to All via Clone()).
    readonly Dictionary<string, List<DungeonRoom>> _roomsByTag = new(StringComparer.Ordinal);
    readonly Dictionary<(int W, int H), List<(DungeonRoom Room, int Orientation)>> _bySize = [];
    readonly List<DungeonRoom> _fillRooms = [];
    int _indexedCount;
    bool _hasSpecialRooms;

    public DungeonRoomSet(TerrainCache files, string? path)
    {
        foreach (var (weight, roomPath, mask) in path is null ? [] : files.TileListCached(path))
            if (Parse(files, roomPath, weight, mask) is { } room) All.Add(room);

        // 0x141ffd1b0: rooms with these tags go to lists of their own; every other room is filed under each door type
        // of its exits other than rooms.et, or under rooms.et (room data +0x180) when it has no other.
        var weights = new Dictionary<string, SortedDictionary<(int, int), int>>(StringComparer.OrdinalIgnoreCase);
        var allowed = new Dictionary<string, HashSet<(int, int)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in All)
        {
            if (Apart(r.Tag)) continue;
            if (r.Tag.StartsWith("league_", StringComparison.Ordinal))
                throw new NotSupportedException($"{r.Path}: room set tag '{r.Tag}' (0x141ffd1b0) is not ported");
            var types = r.Exits.Select(e => e.Type).Where(t => t is not null && !t.Equals(Rooms, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (types.Count == 0)
            {
                // Room data +0x180: the first edge of the room's own key, else rooms.et for a room with a door, else none
                // (the writer was not found; MapWorldsMoonTempleUnique's size totals). Its solaris entrance, door and
                // fusions (key edges -, temple_corridor, -, rooms) are in no rooms.et table, its lunaris ones (-, rooms, -,
                // temple_corridor), hideout (-, -, -, rooms) and the keyless 2x2/template_1 with rooms.et doors are; the
                // boss room, keyless and without doors, is in none, nor are 1_5_7's exitless fills, abyss_forceblank and
                // vault_blocked_01.
                string? own = FirstOwnEdge(r) ?? (r.Exits.Any(e => e.Type is not null) ? Rooms : null);
                if (own is not null) types.Add(own);
            }
            foreach (var t in types) File(r, t!, weights, allowed);
        }
        // 0x141ffcba0: a door type's sizes are those with a weight that some room of the type allows.
        foreach (var (type, sizes) in weights)
        {
            var ok = allowed.GetValueOrDefault(type) ?? [];
            _sizes[type] = [.. sizes.Where(s => s.Value != 0 && ok.Contains(s.Key)).Select(s => (s.Key.Item1, s.Key.Item2, s.Value))];
        }
        SyncIndex();
    }

    DungeonRoomSet(DungeonRoomSet source)
    {
        All = [.. source.All];
        _sizes = source._sizes;
        foreach (var (k, v) in source._roomsByTag) _roomsByTag[k] = [.. v];
        foreach (var (k, v) in source._bySize) _bySize[k] = [.. v];
        _fillRooms = [.. source._fillRooms];
        _indexedCount = source._indexedCount;
        _hasSpecialRooms = source._hasSpecialRooms;
    }

    /// <summary>Shallow copy that shares all immutable <see cref="DungeonRoom"/> entries so per-generation plugins can
    /// inject extra rooms without mutating the cached template.</summary>
    public DungeonRoomSet Clone() => new(this);

    void SyncIndex()
    {
        if (All.Count < _indexedCount)
        {
            _roomsByTag.Clear();
            _bySize.Clear();
            _fillRooms.Clear();
            _indexedCount = 0;
            _hasSpecialRooms = false;
        }
        for (; _indexedCount < All.Count; _indexedCount++)
        {
            var r = All[_indexedCount];
            if (!_roomsByTag.TryGetValue(r.Tag, out var tagList)) _roomsByTag[r.Tag] = tagList = [];
            tagList.Add(r);
            bool apart = Apart(r.Tag);
            if (apart) _hasSpecialRooms = true;
            if (!r.Unique && !apart)
            {
                for (int o = 0; o < 8; o++)
                {
                    if ((r.Mask >> o & 1) == 0) continue;
                    var key = (o & 1) != 0 ? (r.Height, r.Width) : (r.Width, r.Height);
                    if (!_bySize.TryGetValue(key, out var sizeList)) _bySize[key] = sizeList = [];
                    sizeList.Add((r, o));
                }
            }
            if (r.Weight != 0 && IsFill(r)) _fillRooms.Add(r);
        }
    }

    static string? FirstOwnEdge(DungeonRoom r)
    {
        if (r.HasHeaderKey) return r.FirstHeaderEdge is { } edge && r.Def is not null ? edge : null;
        return r.Def?.Key.Edges.FirstOrDefault(e => e is not null);
    }

    /// <summary><c>0x141ffbfb0</c>'s size maps: the room's weight at (w, h) when its mask allows an even orientation,
    /// and at (h, w) for a room that is not square and allows an odd one. A size is allowed for a type by a room that is
    /// not unique (room data +6) and, for rooms.et, whose exits all have a door at height 0.</summary>
    static void File(DungeonRoom r, string type, Dictionary<string, SortedDictionary<(int, int), int>> weights,
        Dictionary<string, HashSet<(int, int)>> allowed)
    {
        if (!weights.TryGetValue(type, out var map)) weights[type] = map = [];
        bool even = (r.Mask & 0x55) != 0, odd = (r.Mask & 0xaa) != 0;
        if (even) map[(r.Width, r.Height)] = map.GetValueOrDefault((r.Width, r.Height)) + r.Weight;
        if (r.Width != r.Height && odd) map[(r.Height, r.Width)] = map.GetValueOrDefault((r.Height, r.Width)) + r.Weight;
        if (r.Unique || type.Equals(Rooms, StringComparison.OrdinalIgnoreCase) &&
            r.Exits.Any(e => e.Height != 0 || !string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase)))
            return;
        if (!allowed.TryGetValue(type, out var set)) allowed[type] = set = [];
        if (even) set.Add((r.Width, r.Height));
        if (r.Width != r.Height && odd) set.Add((r.Height, r.Width));
    }

    /// <summary>The sizes (w, h, weight) the fill may give a blank room of this door type, by width then height.</summary>
    public IReadOnlyList<(int W, int H, int Weight)> Sizes(string type) => _sizes.GetValueOrDefault(type) ?? [];

    /// <summary><c>0x141ffbfb0</c>'s per-tag lists (0x60-byte entries): every room of the tag in every orientation its
    /// mask allows, with its turned size and exits (+0x38, <c>0x141ff94f0</c>).</summary>
    public IEnumerable<(DungeonRoom Room, int Orientation, int W, int H, RoomExit[] Exits)> Variants(string tag, Func<string, bool> directional)
    {
        if (_indexedCount != All.Count) SyncIndex();
        if (!_roomsByTag.TryGetValue(tag, out var list)) yield break;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            for (int o = 0; o < 8; o++)
            {
                if ((r.Mask >> o & 1) == 0) continue;
                var (w, h) = (o & 1) != 0 ? (r.Height, r.Width) : (r.Width, r.Height);
                yield return (r, o, w, h, r.TurnedExits(o, directional));
            }
        }
    }

    /// <summary><c>0x141ffbfb0</c>'s per-size lists (0x40-byte entries, looked up by <c>0x141ffeb50</c>): every room
    /// that is not unique (room +6) and not filed apart for its tag, in every orientation its mask allows that gives
    /// it this size, with its turned exits.</summary>
    public IEnumerable<(DungeonRoom Room, int Orientation, RoomExit[] Exits)> BySize(int w, int h, Func<string, bool> directional)
    {
        if (_indexedCount != All.Count) SyncIndex();
        if (!_bySize.TryGetValue((w, h), out var list)) yield break;
        for (int i = 0; i < list.Count; i++)
        {
            var (r, o) = list[i];
            yield return (r, o, r.TurnedExits(o, directional));
        }
    }

    /// <summary>Room data +9 (<c>0x141ffb6c0</c>): a fill room, its key's four corner grounds the same, no exits and
    /// room data +0x40 clear (unidentified; taken to be "no tag": the Prison's boss_exit.arm, tag "boss", one ground and
    /// no exits, is not filed in the client, while 2_9_8's unique 1 × 2 pitfill_2.arm is).</summary>
    internal static bool IsFill(DungeonRoom r)
    {
        if (r.Tag.Length != 0) return false;
        for (int i = 0; i < r.Exits.Length; i++)
            if (r.Exits[i].Type is not null) return false;
        if (r.HasHeaderKey) return r.HeaderUniformGround && r.Def is not null;
        return r.Def is { } d && d.Key.Grounds.All(g => string.Equals(g, d.Key.Grounds[0], StringComparison.OrdinalIgnoreCase));
    }

    static bool SameGround(DungeonRoom r, string? ground) =>
        r.HasHeaderKey
            ? string.Equals(r.HeaderGround0, ground, StringComparison.OrdinalIgnoreCase) && r.Def is not null
            : r.Def is { } d && string.Equals(d.Key.Grounds[0], ground, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>0x141ffbfb0</c>'s per-ground size lists (room set +0x98, keyed by room data +0x13a): each fill
    /// room of the ground adds (w, h) and, when not square, (h, w), each at its weight, in room set order.</summary>
    public IEnumerable<(int W, int H, int Weight)> FillSizes(string? ground)
    {
        if (_indexedCount != All.Count) SyncIndex();
        for (int i = 0; i < _fillRooms.Count; i++)
        {
            var r = _fillRooms[i];
            if (!SameGround(r, ground)) continue;
            yield return (r.Width, r.Height, r.Weight);
            if (r.Width != r.Height) yield return (r.Height, r.Width, r.Weight);
        }
    }

    /// <summary><c>0x141ffbfb0</c>'s per-ground, per-size room lists (room set +0xd8, <c>0x141fff960</c>): the fill rooms
    /// of the ground with that size, with their orientation mask (square: all of it; else the even orientations at
    /// (w, h), the odd ones at (h, w)) and weight.</summary>
    public IEnumerable<(DungeonRoom Room, int Mask, int Weight)> FillRooms(string? ground, int w, int h)
    {
        if (_indexedCount != All.Count) SyncIndex();
        for (int i = 0; i < _fillRooms.Count; i++)
        {
            var r = _fillRooms[i];
            if (!SameGround(r, ground)) continue;
            if (r.Width == r.Height) { if (r.Width == w && r.Height == h) yield return (r, r.Mask, r.Weight); }
            else if (r.Width == w && r.Height == h) yield return (r, r.Mask & 0x55, r.Weight);
            else if (r.Height == w && r.Width == h) yield return (r, r.Mask & 0xaa, r.Weight);
        }
    }

    /// <summary>The room set has rooms <c>0x141ffd1b0</c> files apart for their tag.</summary>
    public bool HasSpecialRooms
    {
        get
        {
            if (_indexedCount != All.Count) SyncIndex();
            return _hasSpecialRooms;
        }
    }

    /// <summary>The tags <c>0x141ffd1b0</c> files in lists of their own. Tags starting with "special" (also
    /// "specialchance…") give the room flag +8 in the .arm reader (<c>0x142a18700</c>, with the number after "special"
    /// at +4, else −1); such rooms go to room set +0x1c0[+4] or, at −1, to a list of their own.</summary>
    static bool Apart(string tag) =>
        tag is "shrine" or "mission" or "stonecircle" or "preunique" || tag.StartsWith("special", StringComparison.Ordinal) || tag.StartsWith("telepad_injector", StringComparison.Ordinal) ||
        tag.StartsWith("room_injector", StringComparison.Ordinal) || tag.StartsWith("tile_injector", StringComparison.Ordinal);

    /// <summary><c>0x141ff94f0</c> (and <c>0x141d790e0</c> for one exit): exit i of a w × h room turned by the
    /// orientation goes to (j + a·w + b·h) mod 2(w + h), j = i, or 2(w + h) − 1 − i for the mirrored orientations 4..7,
    /// which also flip the chirality of a type with a direction.</summary>
    public static RoomExit[] TurnExits(RoomExit[] exits, int w, int h, int orientation, Func<string, bool> directional)
    {
        ReadOnlySpan<byte> a = [0, 0, 1, 1, 1, 1, 2, 2, 0], b = [0, 1, 1, 2, 0, 1, 1, 2, 0];
        int o = Math.Min(orientation, 8), n = 2 * (w + h);
        bool mirrored = o is >= 4 and < 8;
        var turned = new RoomExit[n];
        for (int i = 0; i < n; i++)
        {
            int j = mirrored ? n - i - 1 : i;
            var x = exits[i];
            // 0x141ff94f0 tests the type's fields for a direction; EdgeSplitting.IsDirectional (0x141d7f380) stands in.
            if (mirrored && x.Type is not null && directional(x.Type)) x = x with { Chirality = !x.Chirality };
            turned[(j + a[o] * w + b[o] * h) % n] = x;
        }
        return turned;
    }

    // Minimal line-by-line header tokenizer: stops right after exits so unplaced rooms never tokenize their slot/doodad grids.
    ref struct HeaderScanner(string text)
    {
        int _pos;
        List<TerrainText.Token>? _line;
        int _tok;

        bool Refill()
        {
            while (_pos < text.Length)
            {
                int start = _pos;
                while (_pos < text.Length && text[_pos] != '\n') _pos++;
                int end = _pos;
                if (_pos < text.Length) _pos++;
                if (end > start && text[end - 1] == '\r') end--;
                if (end == start) continue;
                var line = TerrainText.Tokenize(text[start..end]);
                if (line.Count == 0) continue;
                _line = line;
                _tok = 0;
                return true;
            }
            _line = null;
            _tok = 0;
            return false;
        }

        public bool HasNext => (_line is not null && _tok < _line.Count) || Refill();

        public TerrainText.Token Next(string path)
        {
            if (!HasNext) throw new InvalidDataException($"{path}: room ends early");
            return _line![_tok++];
        }

        public int Int(string path) => Next(path).Int;

        public List<TerrainText.Token>? NextLineTokens()
        {
            if (!HasNext) return null;
            // Return remaining tokens on the current line and advance past it.
            var line = _tok == 0 ? _line! : _line!.GetRange(_tok, _line.Count - _tok);
            _line = null;
            _tok = 0;
            return line;
        }
    }

    /// <summary><c>0x142a18700</c>'s header: version, dictionary, unit size (x, then y before version 31, then the unit
    /// overlap after version 21), size in units, tag ("specialchance…" takes a number), uniqueness, the random monster
    /// flag (after version 15), the room's own key line, then the exits: door type index (0 = none; version 11 has a
    /// flag for rooms.et), height, and later the height override flag (after version 29) and, for a type with a
    /// direction, the chirality (from version 21) and its override flag (after version 29).</summary>
    internal static DungeonRoom? Parse(TerrainCache files, string path, int weight, int mask)
    {
        var text = files.ReadTextUncached(path);
        if (string.IsNullOrEmpty(text)) return null;
        var scan = new HeaderScanner(text);
        if (!scan.HasNext) return null;
        if (scan.Next(path).Text != "version") throw new InvalidDataException($"{path}: Bad start of file");
        int version = scan.Int(path);
        int count = scan.Int(path);
        if (count < 0) throw new InvalidDataException($"{path}: negative dictionary count {count}");
        var dict = new List<string>(Math.Min(count, 256));
        for (int i = 0; i < count; i++) dict.Add(scan.Next(path).Text);
        int unit = scan.Int(path);
        if (version < 0x1f && scan.Int(path) != unit) throw new InvalidDataException($"{path}: Room unit sizes must be equal");
        if (version > 0x15) scan.Int(path);
        int w = scan.Int(path), h = scan.Int(path);
        string tag = scan.Next(path).Text;
        if (tag.StartsWith("specialchance", StringComparison.Ordinal)) scan.Int(path);
        bool unique = scan.Int(path) != 0;
        if (version > 0xf) scan.Int(path);

        // The room's own key: one slot line (0x142a17600 reads any slot: "k", or "s" in shrine_1_1.arm).
        var keyTokens = scan.NextLineTokens();
        if (keyTokens is null || keyTokens.Count == 0 || keyTokens[0].Text is not ("k" or "n" or "s" or "f" or "o"))
            throw new InvalidDataException($"{path}: no room key after the header");

        string? DictPath(int idx) => idx >= 1 && idx <= dict.Count && dict[idx - 1].Length > 0 ? dict[idx - 1] : null;
        bool hasHeaderKey = false;
        string? firstHeaderEdge = null;
        bool headerUniformGround = false;
        string? headerGround0 = null;
        string keyKind = keyTokens[0].Text;
        if (keyKind == "k" && keyTokens.Count >= 24)
        {
            bool allNumbers = true;
            for (int i = 1; i < 24; i++)
                if (!keyTokens[i].IsNumber) { allNumbers = false; break; }
            if (allNumbers)
            {
                hasHeaderKey = true;
                for (int i = 0; i < 4; i++)
                {
                    if (firstHeaderEdge is null)
                        firstHeaderEdge = DictPath(keyTokens[3 + i].Int);
                }
                headerGround0 = DictPath(keyTokens[15].Int);
                headerUniformGround = true;
                for (int i = 1; i < 4; i++)
                {
                    string? gi = DictPath(keyTokens[15 + i].Int);
                    if (!string.Equals(gi, headerGround0, StringComparison.OrdinalIgnoreCase))
                    {
                        headerUniformGround = false;
                        break;
                    }
                }
            }
        }
        else if ((keyKind == "s" && keyTokens.Count == 1) || (keyKind == "f" && keyTokens.Count == 2 && keyTokens[1].IsNumber))
        {
            hasHeaderKey = true;
            headerUniformGround = true;
            headerGround0 = null;
        }

        var exits = new RoomExit[2 * (w + h)];
        for (int i = 0; i < exits.Length; i++)
        {
            string? type;
            if (version == 0xb) type = scan.Int(path) != 0 ? Rooms : null;
            else
            {
                int index = scan.Int(path);
                type = index == 0 ? null : TerrainText.Resolve(path, dict[index - 1]);
            }
            var height = (sbyte)scan.Int(path);
            if (version == 0xb) { exits[i] = new RoomExit(type, height, false); continue; }
            if (version > 0x1d) scan.Int(path);
            bool chirality = false;
            bool directional = version >= 0x15 && type is not null && files.IsDirectional(type);
            if (directional) chirality = scan.Int(path) != 0;
            if (version > 0x1d && directional) scan.Int(path);
            exits[i] = new RoomExit(type, height, chirality);
        }
        return new DungeonRoom(path, unit, w, h, tag, unique, exits, weight, mask, files,
            hasHeaderKey, firstHeaderEdge, headerUniformGround, headerGround0);
    }
}
