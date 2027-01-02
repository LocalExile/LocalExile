namespace GameServer.Data.Terrain.Generation;

/// <summary>A pass of a master's Overlays file (.toy, <c>0x142003280</c>): which overlay passes run it (bits 1 and 2,
/// default both; leading "0" / "1" words), the order (Random 0, FileOrder 1, SizeOrder 2) and its groups: each
/// room line in each allowed orientation adds its room's key turned by it to the group with that key and overlay
/// flags (0x78-byte records: key, flags +0x4e, rooms +0x50, total weight +0x70).</summary>
sealed record OverlayPass(byte Passes, int Order, List<OverlayGroup> Groups);

sealed record OverlayGroup(TileKey Key, byte Flags, List<OverlayRoom> Rooms)
{
    public int Weight { get; internal set; }
}

/// <summary>One room of a group (0x30 bytes): the room, its limit ("limit=", +8), the orientations under which its key
/// is the group's (+0xa, a mask), the line's weight (+0x28) and the tile tags it requires under it ("!tag" words, +0x10;
/// <c>0x1420074a0</c>).</summary>
sealed record OverlayRoom(RoomDef Room, int Limit, byte OrientationMask, int Weight, IReadOnlyList<string> Requires);

/// <summary>The overlays of <c>0x14211cf00</c> (<c>0x142004a90</c> sets up, <c>0x1420059f0</c> runs a pass): rooms
/// whose one key matches the map at a spot (its corner grounds and heights, <c>0x142001000</c>) replace the tiles
/// there.</summary>
sealed class Overlays
{
    // 0x142fc9d80: the overlay flag names (bit i). The exclusion grid uses the same bits: a cell with bit i set takes
    // only overlays whose flags have bit i.
    static readonly string[] FlagNames =
        ["OverlayTileOverlays", "OverlayFeatureTiles", "OverlayFeatureRooms", "OverlayFeatureRoomOverlap",
         "OverlayDescriptionNodes", "OverlayExtraFeatures", "MatchAllTileKeys"];

    readonly TerrainCache _files;
    readonly LevelRandom _rng;
    readonly List<string> _notes;
    readonly TileGrid _grid;
    readonly int _offsetX, _offsetY, _width, _height;
    readonly RoomTiler _tiler;
    readonly byte[] _excluded;
    // The graph record's +0x90 bit 0 (a .dgr): every position is a spot, not only every third.
    readonly bool _dungeon;
    // The rooms placed so far, per room (.arm) across the groups its orientations went to (0x14200aa00).
    readonly Dictionary<RoomDef, int> _placed = new(ReferenceEqualityComparer.Instance);

    public Overlays(TerrainCache files, LevelRandom rng, List<string> notes, TileGrid grid, int offsetX, int offsetY, int width, int height,
        RoomTiler tiler, IReadOnlyList<PlacedRoom> rooms, int roomOverlap, IEnumerable<(int X0, int Y0, int X1, int Y1)>? extraFeatures = null,
        bool dungeon = false)
    {
        _dungeon = dungeon;
        (_files, _rng, _notes, _grid, _offsetX, _offsetY, _width, _height, _tiler) = (files, rng, notes, grid, offsetX, offsetY, width, height, tiler);
        // 0x142004a90: rooms of nodes with descriptions 0x10; rooms 4 (shrunk by the master's RoomOverlap when the room's
        // own overlap, room data +1, is the same) and 8; tiles with a tag 2; the pool's placed rooms (unique rooms and
        // shrines, pool +0x60) 0x20.
        _excluded = new byte[width * height];
        foreach (var r in rooms)
            if (r.Descriptions.Count != 0) Mark(r.X, r.Y, r.X + r.Width, r.Y + r.Height, 0x10);
        // Bits 4 and 8 only for a room with a tag (room data +0x20: the length of the tag string at +0x10); the Azmeri
        // arena's untagged maze rooms take overlays inside them.
        foreach (var r in rooms.Where(r => r.Room.Tag.Length != 0))
        {
            if (r.Room.Overlap == roomOverlap)
            {
                int ov = roomOverlap;
                Mark(r.X + ov, r.Y + ov, Math.Max(r.X + ov, r.X + r.Width - ov), Math.Max(r.Y + ov, r.Y + r.Height - ov), 4);
            }
            else Mark(r.X, r.Y, r.X + r.Width, r.Y + r.Height, 4);
            Mark(r.X, r.Y, r.X + r.Width, r.Y + r.Height, 8);
        }
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (Entry(x, y) is { IsOrigin: true } e && e.Tile.Tag.Length != 0)
                {
                    var (w, h) = Size(e);
                    Mark(x + offsetX, y + offsetY, x + offsetX + w, y + offsetY + h, 2);
                }
        foreach (var (x0, y0, x1, y1) in extraFeatures ?? []) Mark(x0, y0, x1, y1, 0x20);
    }

    TileEntry? Entry(int x, int y) => (uint)x < (uint)_width && (uint)y < (uint)_height ? _grid[x + _offsetX, y + _offsetY] : null;

    static (int W, int H) Size(TileEntry e) => Orientation.Size(e.Orientation, e.Tile.Width, e.Tile.Height);

    int Flags(string? g) => _files.Ground(g)?.Flags ?? 0;

    /// <summary><c>0x142004ea0</c>: a rectangle of map entries, clamped to the view, gets a bit.</summary>
    void Mark(int x0, int y0, int x1, int y1, byte bit)
    {
        x0 = Math.Clamp(x0 - _offsetX, 0, _width); x1 = Math.Clamp(x1 - _offsetX, 0, _width);
        y0 = Math.Clamp(y0 - _offsetY, 0, _height); y1 = Math.Clamp(y1 - _offsetY, 0, _height);
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) _excluded[y * _width + x] |= bit;
    }

    /// <summary>Parses a .toy file: "version", then pass lines, each followed by its "weight "path" args" room lines.</summary>
    public static List<OverlayPass> Parse(TerrainCache files, string path)
    {
        var passes = new List<OverlayPass>();
        string text = files.ReadTextUncached(path) ?? throw new FileNotFoundException(path);
        List<(int Weight, string Path, List<string> Args)>? rooms = null;
        List<string>? header = null;
        void Flush()
        {
            if (header is not null) passes.Add(BuildPass(files, header, rooms!));
        }
        foreach (var line in TerrainText.Lines(text))
        {
            var t = TerrainText.Tokenize(line);
            if (t.Count == 0 || t[0].Text == "version") continue;
            int q = t.FindIndex(x => x.Quoted);
            if (q == 1 && t[0].IsNumber)
            {
                if (rooms is null) throw new InvalidOperationException($"{path}: a room line before the first pass");
                rooms.Add((t[0].Int, TerrainText.Resolve(path, t[1].Text), [.. t.Skip(2).Select(x => x.Text)]));
                continue;
            }
            Flush();
            header = [.. t.Select(x => x.Text)];
            rooms = [];
        }
        Flush();
        return passes;
    }

    /// <summary><c>0x142003280</c> for one pass.</summary>
    static OverlayPass BuildPass(TerrainCache files, List<string> header, List<(int Weight, string Path, List<string> Args)> lines)
    {
        byte passes = 3, flags = 0x18;
        int order = 0, bit = 0;
        foreach (var word in header)
        {
            if (bit < 3 && word is "0" or "1")
            {
                passes = (byte)(word == "1" ? passes | (1 << bit) : passes & ~(1 << bit));
                bit++;
                continue;
            }
            if (word is "SizeOrder") order = 2;
            else if (word is "FileOrder") order = 1;
            else if (word is "Random") order = 0;
            else if (word.Contains("SuppressUnderlying")) continue;
            else if (word.Length > 1 && word[0] is '+' or '-') flags = Flag(flags, word);
            else throw new InvalidOperationException($"Unknown overlay pass argument: \"{word}\"");
        }
        var groups = new List<OverlayGroup>();
        foreach (var (weight, path, args) in lines)
        {
            var room = files.Room(path) ?? throw new FileNotFoundException(path);
            byte roomFlags = flags, mask = 0;
            int limit = 0;
            var requires = new List<string>();
            foreach (var word in args)
            {
                if (word.Contains("SuppressUnderlying")) continue;
                if (word.Length > 1 && word[0] == '!') { requires.Add(word[1..]); continue; }
                if (word.StartsWith("limit=", StringComparison.Ordinal)) { limit = Math.Min(255, int.Parse(word[6..])); continue; }
                if (word.Length > 1 && word[0] is '+' or '-') { roomFlags = Flag(roomFlags, word); continue; }
                int o = Orientation.Parse(word);
                if (o < 8) { mask |= (byte)(1 << o); continue; }
                throw new NotSupportedException($"overlay room argument \"{word}\" (required=, conditions) is not ported");
            }
            if (mask == 0) mask = 0xff;
            if (weight <= 0) continue;
            for (int o = 0; o < 8; o++)
            {
                if ((mask & (1 << o)) == 0) continue;
                var key = room.RotatedKey(o);
                var group = groups.FirstOrDefault(g => g.Flags == roomFlags && g.Key.Equals(key));
                if (group is null) groups.Add(group = new OverlayGroup(key, roomFlags, []));
                // The same room under another orientation with this key only adds the orientation.
                int at = group.Rooms.FindIndex(r => r.Room == room);
                if (at >= 0) group.Rooms[at] = group.Rooms[at] with { OrientationMask = (byte)(group.Rooms[at].OrientationMask | 1 << o) };
                else group.Rooms.Add(new OverlayRoom(room, limit, (byte)(1 << o), weight, requires));
            }
        }
        foreach (var g in groups)
        {
            int sum = 0;
            for (int i = 0; i < g.Rooms.Count; i++) sum += g.Rooms[i].Weight;
            g.Weight = sum;
        }
        // SizeOrder (0x142003280 → 0x14201cae0): the groups stably sorted by key area, then width, then height, the
        // largest first; then group by group as with FileOrder (the Beacon of Salvation hideout, Shipwreck Reef).
        if (order == 2) groups = [.. groups.OrderByDescending(g => g.Key.Width * g.Key.Height).ThenByDescending(g => g.Key.Width).ThenByDescending(g => g.Key.Height)];
        return new OverlayPass(passes, order, groups);
    }

    // 0x1420030f0. OverlayExtraFeatures (0x20) is a known name that changes nothing: the client skips that bit for
    // + and -, so the pool's placed rooms (exclusion 0x20) stay closed to every overlay (2_8_7_1_ 29983204's door
    // overlays keep off its shrine; the probe of 2026-10-28 read flags 0x1e for "+OverlayFeatureTiles
    // +OverlayFeatureRooms +OverlayExtraFeatures").
    static byte Flag(byte flags, string word)
    {
        int i = Array.IndexOf(FlagNames, word[1..]);
        if (i < 0) throw new InvalidOperationException($"Unknown OverlayFlag: \"{word}\"");
        if (1 << i == 0x20) return flags;
        return (byte)(word[0] == '-' ? flags & ~(1 << i) : flags | (1 << i));
    }

    /// <summary><c>0x142005ae0</c>: a pass: with FileOrder each group's spots are found and placed in turn; with Random all
    /// groups' spots together.</summary>
    public void Run(OverlayPass pass, bool saveTiles)
    {
        if (pass.Groups.Count == 0) return;
        if (pass.Order == 0)
        {
            // Random: one list of spots for every group in file order, then one draw sequence over it.
            // Indexed by x * _height + y so collecting in flat order yields exact (x * 0x10000 + y) order with O(1) merge.
            var map = new Spot?[_width * _height];
            int count = 0;
            foreach (var g in pass.Groups) SpotsIntoMap(g, map, ref count);
            if (count == 0) return;
            var pooled = new List<Spot>(count);
            for (int idx = 0; idx < map.Length; idx++)
                if (map[idx] is { } s) pooled.Add(s);
            Place(pooled, saveTiles);
            return;
        }
        foreach (var g in pass.Groups)
        {
            var spots = new List<Spot>();
            SpotsSingle(g, spots);
            if (spots.Count > 0) Place(spots, saveTiles);
        }
    }

    /// <summary>The fill (<c>0x141ff2190</c>, no height given) for the entries a saving pass leaves empty: view x, y,
    /// ground, open.</summary>
    public Func<int, int, string?, bool, int>? FillEntry { get; set; }

    sealed class Spot(int x, int y)
    {
        public readonly int X = x, Y = y;
        public int Weight;
        public readonly List<OverlayGroup> Groups = [];
    }

    /// <summary>True when the graph record's +0x90 bit 0 (a .dgr) is off and an edge of the key has size 3, so spots are
    /// scanned at every third position in both axes (<c>0x142005e40</c>).</summary>
    bool Step3(OverlayGroup g)
    {
        if (_dungeon) return false;
        var edges = g.Key.Edges;
        for (int i = 0; i < 4; i++)
            if (edges[i] is { } e && _files.Edge(e)?.Size == 3) return true;
        return false;
    }

    /// <summary><c>0x142005e40</c>: single-group scan (every third position when <see cref="Step3"/> holds), x outer / y
    /// inner so spots are emitted already sorted by (x, y) (<c>0x142006090</c>).</summary>
    void SpotsSingle(OverlayGroup g, List<Spot> spots)
    {
        if (g.Rooms.Count == 0) return;
        int gw = g.Weight;
        byte gf = g.Flags;
        if (Step3(g))
        {
            for (int x = 0; x <= _width - 3; x += 3)
                for (int y = 0; y <= _height - 3; y += 3)
                    if (Fits(g, x, y, gf))
                    {
                        var spot = new Spot(x, y) { Weight = gw };
                        spot.Groups.Add(g);
                        spots.Add(spot);
                    }
            return;
        }
        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
                if (Fits(g, x, y, gf))
                {
                    var spot = new Spot(x, y) { Weight = gw };
                    spot.Groups.Add(g);
                    spots.Add(spot);
                }
    }

    /// <summary><c>0x142005e40</c>: multi-group scan for <c>Order == 0</c> (every third position when <see cref="Step3"/>
    /// holds), inserting into the <c>x * _height + y</c> flat map so linear extraction matches <c>0x142006090</c>'s (x, y)
    /// sort order.</summary>
    void SpotsIntoMap(OverlayGroup g, Spot?[] map, ref int count)
    {
        if (g.Rooms.Count == 0) return;
        int gw = g.Weight;
        byte gf = g.Flags;
        if (Step3(g))
        {
            for (int y = 0; y <= _height - 3; y += 3)
                for (int x = 0; x <= _width - 3; x += 3)
                    if (Fits(g, x, y, gf))
                    {
                        int idx = x * _height + y;
                        var spot = map[idx];
                        if (spot is null) { map[idx] = spot = new Spot(x, y); count++; }
                        spot.Weight += gw;
                        spot.Groups.Add(g);
                    }
            return;
        }
        for (int y = 0; y < _height; y++)
            for (int x = 0; x < _width; x++)
                if (Fits(g, x, y, gf))
                {
                    int idx = x * _height + y;
                    var spot = map[idx];
                    if (spot is null) { map[idx] = spot = new Spot(x, y); count++; }
                    spot.Weight += gw;
                    spot.Groups.Add(g);
                }
    }

    /// <summary><c>0x1420063c0</c>: spots are drawn by weight until none is left; at each, a group that still fits
    /// (<c>Next(total)</c>), then one of its rooms under its limit, padded with nothing to 100 (<c>Next</c>), and its
    /// orientation (<c>Next(840)</c>, <c>0x1429a6db0</c>). The tiles under the spot leave, the spot's vertices lose their
    /// grounds and the room is tilised (<c>0x141ff0fa0</c>); the spot is closed to later overlays (bit 1) either way.
    /// A saving pass (param 3: the tile graph's second pass, both dungeon passes) first notes every entry of each tile
    /// it removes and afterwards mends them (<see cref="Restore"/>).</summary>
    void Place(List<Spot> spots, bool saveTiles)
    {
        int n = spots.Count;
        if (n == 0) return;
        int total = 0;
        var bit = new int[n + 1];
        for (int idx = 1; idx <= n; idx++)
        {
            int w = spots[idx - 1].Weight;
            total += w;
            bit[idx] += w;
            int parent = idx + (idx & -idx);
            if (parent <= n) bit[parent] += bit[idx];
        }
        int highestPow2 = 1;
        while ((highestPow2 << 1) <= n) highestPow2 <<= 1;
        var fits = new List<OverlayGroup>();
        var rooms = new List<OverlayRoom?>();
        var weights = new List<int>();
        for (int remaining = n; remaining > 0; remaining--)
        {
            if (total <= 0) break;
            int r = (int)_rng.Next((uint)total);
            int pos = 0, rem = r;
            for (int step = highestPow2; step > 0; step >>= 1)
            {
                int next = pos + step;
                if (next <= n && bit[next] <= rem)
                {
                    rem -= bit[next];
                    pos = next;
                }
            }
            if (pos >= n) pos = n - 1;
            var spot = spots[pos];
            int sw = spot.Weight;
            total -= sw;
            for (int idx = pos + 1; idx <= n; idx += idx & -idx) bit[idx] -= sw;

            fits.Clear();
            int fitsTotal = 0;
            for (int gi = 0; gi < spot.Groups.Count; gi++)
            {
                var g = spot.Groups[gi];
                if (g.Weight > 0 && Fits(g, spot.X, spot.Y, g.Flags))
                {
                    fits.Add(g);
                    fitsTotal += g.Weight;
                }
            }
            if (fits.Count == 0 || fitsTotal <= 0) continue;
            int gr = (int)_rng.Next((uint)fitsTotal);
            var group = fits[^1];
            for (int gi = 0; gi < fits.Count; gi++)
            {
                if (gr < fits[gi].Weight) { group = fits[gi]; break; }
                gr -= fits[gi].Weight;
            }
            int kw = group.Key.Width, kh = group.Key.Height;
            rooms.Clear();
            weights.Clear();
            int sum = 0;
            for (int ri = 0; ri < group.Rooms.Count; ri++)
            {
                var room = group.Rooms[ri];
                if (room.Limit != 0 && _placed.GetValueOrDefault(room.Room) >= room.Limit) continue;
                if (room.Requires.Count != 0 && !HasTags(room.Requires, spot.X, spot.Y, kw, kh)) continue;
                if ((group.Flags & 0x40) != 0) throw new NotSupportedException("MatchAllTileKeys overlays (0x1420077b0) are not ported");
                if (room.Weight > 0) { rooms.Add(room); weights.Add(room.Weight); sum += room.Weight; }
            }
            if (rooms.Count == 0) continue;
            if (sum < 100) { rooms.Add(null); weights.Add(100 - sum); sum = 100; }
            int pr = (int)_rng.Next((uint)sum), k = 0;
            while (k < rooms.Count - 1 && pr >= weights[k]) pr -= weights[k++];
            var chosen = rooms[k];
            if (chosen is null)
            {
                Mark(spot.X + _offsetX, spot.Y + _offsetY, spot.X + _offsetX + kw, spot.Y + _offsetY + kh, 1);
                continue;
            }
            int o = LevelRandom.OrientationFromMask(chosen.OrientationMask, _rng.Next(840u));
            if (!Height(chosen.Room, spot.X, spot.Y, o, out int offset)) continue;
            var saved = new List<(int X, int Y, TileEntry Entry)>();
            for (int y = spot.Y; y < spot.Y + kh; y++)
                for (int x = spot.X; x < spot.X + kw; x++)
                {
                    if (saveTiles && Entry(x, y) is { } e)
                    {
                        // 0x14200a4c0: every entry the tile covers, in view entries, with its tile, orientation and height,
                        // kept sorted by x · 0x10000 + y (column by column; 1_1_1's ocean floor refills in that order).
                        int ox = x - e.OffsetX, oy = y - e.OffsetY;
                        var (w, h) = Size(e);
                        for (int v = oy; v < oy + h; v++)
                            for (int u = ox; u < ox + w; u++)
                                if (!saved.Exists(s => s.X == u && s.Y == v)) saved.Add((u, v, e));
                    }
                    _grid.Remove(x + _offsetX, y + _offsetY);
                }
            for (int v = 0; v <= kh; v++)
                for (int u = 0; u <= kw; u++)
                {
                    ref var c = ref _grid.Corner(spot.X + u + _offsetX, spot.Y + v + _offsetY);
                    c.Ground = null;
                    c.Flags &= unchecked((byte)~1);
                }
            _tiler.Tilise(chosen.Room, spot.X, spot.Y, o, fillGrounds: true, [], offset);
            Mark(spot.X + _offsetX, spot.Y + _offsetY, spot.X + _offsetX + kw, spot.Y + _offsetY + kh, 1);
            if (saveTiles) Restore([.. saved.OrderBy(s => s.X * 0x10000 + s.Y)]);
            _placed[chosen.Room] = _placed.GetValueOrDefault(chosen.Room) + 1;
            _notes.Add($"overlay {Path.GetFileName(chosen.Room.Path)} o{o} at ({spot.X + _offsetX}, {spot.Y + _offsetY})");
        }
    }

    /// <summary><c>0x1420063c0</c> after a saving pass's room: each noted entry left empty is filled for its top-left
    /// vertex's ground (open when none or flag 4); one now holding the blank tile (<c>0x141d840c0</c> 2,
    /// overlay_blank.tdt) gets its old tile back when that was 1 × 1 without edges (<c>0x1420020c0</c>), else is emptied
    /// and filled. Entries holding another tile stay.</summary>
    void Restore(List<(int X, int Y, TileEntry Entry)> saved)
    {
        foreach (var (x, y, old) in saved)
        {
            var now = Entry(x, y);
            if (now is { } n)
            {
                if (!n.Tile.Path.Equals(BlankTile, StringComparison.OrdinalIgnoreCase)) continue;
                if (old.Tile.Width == 1 && old.Tile.Height == 1 && old.Tile.Key.Edges.All(e => e is null || _files.Edge(e)?.Wildcard == true))
                {
                    _grid.Place(old.Tile, old.Orientation, x + _offsetX, y + _offsetY, old.HeightOffset);
                    continue;
                }
                _grid.Remove(x + _offsetX, y + _offsetY);
            }
            string? g = _grid.Corner(x + _offsetX, y + _offsetY).Ground;
            if (FillEntry is null) throw new NotSupportedException("an overlay's saved entry needs the fill, which this pass has not got");
            FillEntry(x, y, g, g is null || (Flags(g) & 4) != 0);
        }
    }

    const string BlankTile = "Metadata/Terrain/overlay_blank.tdt";

    /// <summary><c>0x1420074a0</c>: every required tag (a multiset) is on a tile whose origin lies in the w × h area at
    /// view position (x, y), one tile per occurrence.</summary>
    bool HasTags(IReadOnlyList<string> tags, int x, int y, int w, int h)
    {
        var left = tags.ToList();
        for (int v = y; v < y + h; v++)
            for (int u = x; u < x + w; u++)
                if (Entry(u, v) is { IsOrigin: true } e && e.Tile.Tag.Length != 0) left.Remove(e.Tile.Tag);
        return left.Count == 0;
    }

    /// <summary><c>0x142005030</c>: the room's height offset from the map's vertex heights under its border slots: for
    /// each slot with a key (row by row), each key corner on the room's border whose map vertex has a height (flag 2)
    /// gives map height − corner height − slot height. Corners whose key ground is none or flag 1 must all agree (else
    /// the room is not placed) and give the offset; without them the most common value of the others (ties: the
    /// highest), else 0.</summary>
    bool Height(RoomDef room, int x, int y, int o, out int offset)
    {
        offset = 0;
        int? open = null;
        var votes = new SortedDictionary<int, int>();
        for (int row = 0; row < room.Height; row++)
            for (int col = 0; col < room.Width; col++)
            {
                var slot = room.Slots[col, row];
                if (slot?.Key is not { } key || slot.Kind is not ('k' or 'f' or 's')) continue;
                int sx = col + slot.ShiftX, sy = row + slot.ShiftY;
                (int X, int Y)[] at = [(sx, sy), (sx + key.Width, sy), (sx + key.Width, sy + key.Height), (sx, sy + key.Height)];
                for (int c = 0; c < 4; c++)
                {
                    var (cx, cy) = at[c];
                    if (cx >= 1 && cx < room.Width && cy >= 1 && cy < room.Height) continue;
                    var (dx, dy) = Orientation.MapVertex(o, cx, cy, room.Width, room.Height);
                    int mx = x + dx + _offsetX, my = y + dy + _offsetY;
                    if (!_grid.InsideCorners(mx, my) || (_grid.Corner(mx, my).Flags & 2) == 0) continue;
                    int d = _grid.HeightAt(mx, my) - key.Heights[c] - slot.Height;
                    if (key.Grounds[c] is not { } g || (Flags(g) & 1) != 0)
                    {
                        if (open is { } v && v != d) return false;
                        open = d;
                    }
                    else votes[d] = votes.GetValueOrDefault(d) + 1;
                }
            }
        // 0x142015070: a stable sort of the (value, count) pairs by count; the last one wins.
        offset = open ?? (votes.Count == 0 ? 0 : votes.OrderBy(kv => kv.Value).Last().Key);
        return true;
    }

    /// <summary><c>0x1420057b0</c>: the key fits at view position (x, y): inside the view, no cell closed to the flags,
    /// the area holds tiles that all lie inside it (<c>0x141d88740</c>) and the map matches the key there
    /// (<c>0x142001000</c>).</summary>
    bool Fits(OverlayGroup g, int x, int y, byte flags)
    {
        int kw = g.Key.Width, kh = g.Key.Height;
        if ((uint)x >= (uint)_width || (uint)y >= (uint)_height || (uint)(x + kw - 1) >= (uint)_width || (uint)(y + kh - 1) >= (uint)_height) return false;
        for (int v = y; v < y + kh; v++)
            for (int u = x; u < x + kw; u++)
                if ((_excluded[v * _width + u] & ~flags) != 0) return false;
        int ax = x + _offsetX, ay = y + _offsetY;
        if (ax + kw > _grid.Width || ay + kh > _grid.Height) return false;
        return TilesInside(ax, ay, kw, kh) && KeyMatch(ax, ay, g.Key) == 0;
    }

    bool TilesInside(int x0, int y0, int w, int h)
    {
        bool any = false;
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
            {
                if (_grid[x, y] is not { } e) continue;
                any = true;
                int ox = x - e.OffsetX, oy = y - e.OffsetY;
                var (tw, th) = Size(e);
                if (ox < x0 || oy < y0 || ox + tw > x0 + w || oy + th > y0 + h) return false;
            }
        return any;
    }

    /// <summary><c>0x142001000</c> (with param 4 and 9 at 0): 0 when the key fits at map entry (x, y): the four corner
    /// grounds match (<c>0x142000cc0</c>; not all four only "different"), the height differences at the corners whose
    /// grounds take heights agree, and every side inside the map matches the edges across it (<c>0x142000be0</c>).</summary>
    int KeyMatch(int x, int y, TileKey key)
    {
        int w = key.Width, h = key.Height;
        if (x < 0 || y < 0 || x + w > _grid.Width || y + h > _grid.Height) return 5;
        int different = 0;
        ref var c0 = ref _grid.Corner(x, y);
        if (!CornerMatch(c0.Ground, key.Grounds[0], ref different)) return 6;
        ref var c1 = ref _grid.Corner(x + w, y);
        if (!CornerMatch(c1.Ground, key.Grounds[1], ref different)) return 7;
        ref var c2 = ref _grid.Corner(x + w, y + h);
        if (!CornerMatch(c2.Ground, key.Grounds[2], ref different)) return 8;
        ref var c3 = ref _grid.Corner(x, y + h);
        if (!CornerMatch(c3.Ground, key.Grounds[3], ref different)) return 9;
        if (different == 4) return 6;
        int diffCount = 0, firstDiff = 0;
        bool CheckDiff(ref TileCorner corner, string? kg, sbyte kh)
        {
            bool keyOpen = kg is null || (Flags(kg) & 1) != 0;
            bool mapOpen = corner.Ground is not { } mg || (Flags(mg) & 1) != 0;
            if (!keyOpen || !mapOpen) return true;
            int d = kh - corner.Height;
            if (diffCount == 0) { firstDiff = d; diffCount = 1; return true; }
            return d == firstDiff;
        }
        if (!CheckDiff(ref c0, key.Grounds[0], key.Heights[0])) return 10;
        if (!CheckDiff(ref c1, key.Grounds[1], key.Heights[1])) return 10;
        if (!CheckDiff(ref c2, key.Grounds[2], key.Heights[2])) return 10;
        if (!CheckDiff(ref c3, key.Grounds[3], key.Heights[3])) return 10;
        if (0 < y && !SideMatch(x, y, key, 0)) return 1;
        if (0 < x && !SideMatch(x, y, key, 3)) return 4;
        if (x + w < _grid.Width && !SideMatch(x, y, key, 1)) return 2;
        if (y + h < _grid.Height && !SideMatch(x, y, key, 2)) return 3;
        return 0;
    }

    /// <summary><c>0x142000cc0</c>: the map's ground at a corner against the key's (grounds with flag 0x10 count as none):
    /// equal, or a flag-8 ground on the map, or one on the key over a map ground, or the map ground has flag 0x100, fit;
    /// two grounds that both lack flags 1 and 4 fit but count as different.</summary>
    bool CornerMatch(string? map, string? key, ref int different)
    {
        if (map is not null && (Flags(map) & 0x10) != 0) map = null;
        if (key is not null && (Flags(key) & 0x10) != 0) key = null;
        if (map == key) return true;
        if (map is null) return false;
        if ((Flags(map) & 8) != 0 && (key is null || (Flags(key) & 8) != 0)) return true;
        if ((Flags(map) & 0x100) != 0) return true;
        if ((Flags(map) & 5) == 0 && key is not null && (Flags(key) & 5) == 0)
        {
            different++;
            return true;
        }
        return false;
    }

    /// <summary><c>0x142000be0</c>: a side without an edge fits when no edge of a tile outside crosses into it
    /// (<c>0x142000500</c>); a side with an edge (not a wildcard) fits when the tile outside has a matching edge at the
    /// key's edge point (<c>0x142000730</c>, both points of a virtual edge).</summary>
    bool SideMatch(int x, int y, TileKey key, int side)
    {
        if (key.Edges[side] is not { } edge) return !CrossesInto(x, y, key, side);
        var type = _files.Edge(edge) ?? throw new FileNotFoundException(edge);
        if (type.Wildcard) return true;
        if (!EdgeMeets(x, y, key, side, false)) return false;
        return !type.Virtual || EdgeMeets(x, y, key, side, true);
    }

    // The entry just outside side s of a w × h area at (x, y), i along the side.
    static (int X, int Y) Outside(int x, int y, int w, int h, int s, int i) => s switch
    {
        0 => (x + i, y - 1),
        1 => (x + w, y + i),
        2 => (x + i, y + h),
        _ => (x - 1, y + i),
    };

    /// <summary><c>0x142000110</c>: the edge on map side s of the tile at entry e, with its points along the side in
    /// map order (left to right, top to bottom).</summary>
    (EdgeType? Type, int A, int B) EdgeOn(TileEntry e, int s)
    {
        var key = e.Tile.RotatedKey(e.Orientation);
        if (key.Edges[s] is not { } edge) return (null, 0, 0);
        var type = _files.Edge(edge);
        int len = 3 * ((s & 1) == 0 ? key.Width : key.Height);
        int a = key.PointA[s], b = type?.Virtual == true ? key.PointB[s] : 0;
        if (s > 1) { a = len - a - 1; if (type?.Virtual == true) b = len - b - 1; }
        return (type, a, b);
    }

    /// <summary><c>0x142000500</c>: an edge (not a wildcard or flag 0x10) of a tile just outside side s crosses into the
    /// span of the side.</summary>
    bool CrossesInto(int x, int y, TileKey key, int side)
    {
        int len = (side & 1) == 0 ? key.Width : key.Height, start = (side & 1) == 0 ? x : y;
        for (int i = 0; i < len; i++)
        {
            var (nx, ny) = Outside(x, y, key.Width, key.Height, side, i);
            if (!_grid.Inside(nx, ny)) return false;
            if (_grid[nx, ny] is not { } e) continue;
            var (type, a, b) = EdgeOn(e, (side + 2) & 3);
            if (type is null || type.Wildcard || type.CanEnd) continue;
            int origin = (side & 1) == 0 ? nx - e.OffsetX : ny - e.OffsetY;
            int pa = a / 3 + origin;
            if (pa >= start && pa < start + len) return true;
            if (type.Virtual && b / 3 + origin >= start && b / 3 + origin < start + len) return true;
        }
        return false;
    }

    /// <summary><c>0x142000730</c>: the tile just outside side s at the key's edge point (A, or B when
    /// <paramref name="second"/>) has an edge meeting it at the same point, of a matching type (<c>0x142000340</c>), or
    /// has no edge there while the key's type has flag 0x10; outside the map only the flag counts. Then no other tile
    /// outside the side (besides the one at the other point of a virtual edge) may have an edge entering its span.</summary>
    bool EdgeMeets(int x, int y, TileKey key, int side, bool second)
    {
        int len = (side & 1) == 0 ? key.Width : key.Height, start = (side & 1) == 0 ? x : y;
        int Absolute(int point) => side > 1 ? 3 * len - point - 1 : point;
        int p = Absolute(second ? key.PointB[side] : key.PointA[side]);
        var mine = _files.Edge(key.Edges[side])!;
        var (nx, ny) = Outside(x, y, key.Width, key.Height, side, p / 3);
        if (!_grid.Inside(nx, ny)) return mine.CanEnd;
        if (_grid[nx, ny] is not { } e) return false;
        int Along(TileEntry t, int cx, int cy) => (side & 1) == 0 ? cx - t.OffsetX : cy - t.OffsetY;
        var (theirs, a, b) = EdgeOn(e, (side + 2) & 3);
        bool ok;
        if (theirs is null) ok = mine.CanEnd;
        else if (theirs.Wildcard) ok = false;
        else
        {
            int along = Along(e, nx, ny), at = p + 3 * start;
            if (a + 3 * along != at && !(theirs.Virtual && b + 3 * along == at)) return false;
            ok = SameType(theirs, mine);
        }
        if (!ok) return false;
        int m0x = nx - e.OffsetX, m0y = ny - e.OffsetY;
        bool hasM1 = false;
        int m1x = 0, m1y = 0;
        if (mine.Virtual)
        {
            int q = Absolute(second ? key.PointA[side] : key.PointB[side]);
            var (qx, qy) = Outside(x, y, key.Width, key.Height, side, q / 3);
            if (_grid.Inside(qx, qy) && _grid[qx, qy] is { } eq) { hasM1 = true; m1x = qx - eq.OffsetX; m1y = qy - eq.OffsetY; }
        }
        for (int i = 0; i < len; i++)
        {
            var (cx, cy) = Outside(x, y, key.Width, key.Height, side, i);
            if (!_grid.Inside(cx, cy) || _grid[cx, cy] is not { } t) continue;
            int tx = cx - t.OffsetX, ty = cy - t.OffsetY;
            if ((tx == m0x && ty == m0y) || (hasM1 && tx == m1x && ty == m1y)) continue;
            var (other, oa, ob) = EdgeOn(t, (side + 2) & 3);
            if (other is null || other.Wildcard) continue;
            int origin = Along(t, cx, cy);
            int ia = oa / 3 - start + origin, ib = ob / 3 - start + origin;
            if ((ia >= 0 && ia < len) || (other.Virtual && ib >= 0 && ib < len)) return false;
        }
        return true;
    }

    /// <summary><c>0x142000340</c>: two edge types match when equal, or one is virtual and the other is one of its two
    /// sub-edges, or both are virtual and share a sub-edge.</summary>
    static bool SameType(EdgeType a, EdgeType b)
    {
        static bool Is(string? x, EdgeType t) => x is not null && string.Equals(x, t.Path, StringComparison.OrdinalIgnoreCase);
        if (!a.Virtual && !b.Virtual) return string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        if (!a.Virtual) return Is(b.SubEdges[0], a) || Is(b.SubEdges[1], a);
        if (!b.Virtual) return Is(a.SubEdges[0], b) || Is(a.SubEdges[1], b);
        return a.SubEdges.Any(s => s is not null && b.SubEdges.Any(t => string.Equals(s, t, StringComparison.OrdinalIgnoreCase)));
    }
}
