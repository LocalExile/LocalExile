namespace GameServer.Data.Terrain.Generation;

/// <summary>The fill of <c>0x14211cf00</c> (<c>0x141ff5890</c>): every empty entry of the view, row by row, gets a fill
/// tile or fill room for the ground of its top-left vertex from the master's FillTiles (.gft, master +0x218: per ground
/// name, tiles and rooms with weights; no ground or one left out of keys is "default"), <c>0x141ff2190</c>.</summary>
sealed class Fill(TerrainCache files, LevelRandom rng, TileGrid grid, int offsetX, int offsetY, int width, int height, TileStore store,
    Dictionary<string, List<(int Weight, string Path, int Orientation)>> fills, List<PlacedRoom> rooms, List<string> notes)
{
    /// <summary>A fill choice: a tile or a room, its orientation (8 = any) and weight (0x18 / 0x20-byte entries).</summary>
    sealed record Choice(TileDef? Tile, RoomDef? Room, int Orientation, int Weight);

    sealed class ResolvedGroup(Choice[] tiles, Choice[] rooms, int tilesTotal)
    {
        public readonly Choice[] Tiles = tiles;
        public readonly Choice[] Rooms = rooms;
        public readonly int TilesTotal = tilesTotal;
    }

    readonly Dictionary<string, ResolvedGroup?> _groupsByName = new(StringComparer.Ordinal);
    readonly Dictionary<string, ResolvedGroup?> _groupsByGroundPath = new(StringComparer.Ordinal);
    ResolvedGroup? _defaultGroup;
    bool _hasDefaultGroup;

    int Flags(string? g) => files.Ground(g)?.Flags ?? 0;

    /// <summary>The listeners <c>0x141ff2190</c> / <c>0x141fef200</c> call after each tile (tile, orientation, view
    /// x, y).</summary>
    public Action<TileDef, int, int, int>? TilePlaced { get; init; }

    /// <summary>The extra room pool's tile store (+0x90, the second store a fill room's slot falls back to in
    /// <c>0x141fef200</c>); null when this fill has no pool.</summary>
    public TileStore? PoolStore { get; init; }

    TileEntry? Entry(int x, int y) => grid[x + offsetX, y + offsetY];

    public void Run()
    {
        grid.CheckGrounds = false;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (Entry(x, y) is not null) continue;
                string? g = grid.Corner(x + offsetX, y + offsetY).Ground;
                // Param 5: the vertex has no ground or a flag-4 one, and is not unwalkable (vertex flag 8).
                bool open = (g is null || (Flags(g) & 4) != 0) && (grid.Corner(x + offsetX, y + offsetY).Flags & 8) == 0;
                x += FillEntry(x, y, g, open);
            }
        grid.CheckGrounds = true;
    }

    ResolvedGroup? GroupByName(string name)
    {
        if (_groupsByName.TryGetValue(name, out var cached)) return cached;
        // 0x141ff6260: a ground without fill tiles or rooms of its own takes the default ones.
        if (!fills.TryGetValue(name, out var list))
        {
            if (name != "default") return _groupsByName[name] = GroupByName("default");
            return _groupsByName[name] = null;
        }
        var tiles = new List<Choice>(list.Count);
        var roomsList = new List<Choice>();
        int tilesTotal = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var (weight, path, o) = list[i];
            if (path.EndsWith(".arm", StringComparison.OrdinalIgnoreCase))
                roomsList.Add(new Choice(null, files.Room(path) ?? throw new FileNotFoundException(path), o, weight));
            else
            {
                var tile = files.Tile(path) ?? throw new FileNotFoundException(path);
                if (weight > 0)
                {
                    tiles.Add(new Choice(tile, null, o, weight));
                    tilesTotal += weight;
                }
            }
        }
        var resolved = new ResolvedGroup([.. tiles], [.. roomsList], tilesTotal);
        return _groupsByName[name] = resolved;
    }

    ResolvedGroup? Group(string? ground)
    {
        if (ground is null)
        {
            if (!_hasDefaultGroup) { _defaultGroup = GroupByName("default"); _hasDefaultGroup = true; }
            return _defaultGroup;
        }
        if (_groupsByGroundPath.TryGetValue(ground, out var cached)) return cached;
        var gt = files.Ground(ground);
        string name = gt is null || (gt.Flags & 0x10) != 0 ? "default" : gt.Name;
        var resolved = GroupByName(name);
        _groupsByGroundPath[ground] = resolved;
        return resolved;
    }

    static Choice Pick(Choice[] list, int r)
    {
        for (int i = 0; i < list.Length; i++)
        {
            var c = list[i];
            if (r < c.Weight) return c;
            r -= c.Weight;
        }
        return list[^1];
    }

    static Choice Pick(List<Choice> list, int r)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if (r < c.Weight) return c;
            r -= c.Weight;
        }
        return list[^1];
    }

    /// <summary><c>0x141ff2190</c>: returns how many more entries of the row the placed tile covers. A given height
    /// (the dungeon fill's, <c>0x1420fa6e0</c>) is used as it is; without one (0x80000000) the area's corners give it
    /// (<c>0x141ff3110</c>).</summary>
    internal int FillEntry(int x, int y, string? ground, bool open, short? height = null)
    {
        if (ground is not null && (Flags(ground) & 0x10) != 0) ground = null;
        var group = Group(ground) ?? throw new InvalidOperationException(
            $"No fill tiles or fill rooms for ground type \"{(ground is null ? "default" : files.Ground(ground)?.Name)}\" at ({x}, {y})");
        Choice? chosen = null;
        int o = 8;
        if (group.Rooms.Length == 0)
        {
            var arr = group.Tiles;
            int total = group.TilesTotal;
            if (arr.Length > 0 && total > 0)
            {
                var c = Pick(arr, (int)rng.Next((uint)total));
                o = TileOrientation(c, x, y);
                if (o == 8)
                {
                    var list = new List<Choice>(arr);
                    Without(list, c, ref total);
                    while (list.Count > 0 && total > 0)
                    {
                        c = Pick(list, (int)rng.Next((uint)total));
                        o = TileOrientation(c, x, y);
                        if (o != 8) break;
                        Without(list, c, ref total);
                    }
                }
                if (o != 8) chosen = c;
            }
        }
        else
        {
            // 0x1420197c0 / 0x141ff3af0: the tiles, then the rooms (a room with named points only when open). A room with
            // a real edge or a corner ground that does not suit the vertex's (0x141d7ad00) is fatal.
            var list = new List<Choice>(group.Tiles.Length + group.Rooms.Length);
            int total = 0;
            for (int i = 0; i < group.Tiles.Length; i++)
            {
                var c = group.Tiles[i];
                if (c.Weight > 0) { list.Add(c); total += c.Weight; }
            }
            for (int i = 0; i < group.Rooms.Length; i++)
            {
                var c = group.Rooms[i];
                var k = c.Room!.Key;
                if (k.Edges.Any(e => e is not null && files.Edge(e)?.Wildcard != true) || k.Grounds.Any(rg => Unsuited(rg, ground)))
                    throw new InvalidOperationException($"Fill room {c.Room.Path} is not compatable with ground type {ground ?? "(default)"}");
                if (!open && c.Room.PointCount != 0) continue;
                if (c.Weight > 0) { list.Add(c); total += c.Weight; }
            }
            while (list.Count > 0 && total > 0)
            {
                var c = Pick(list, (int)rng.Next((uint)total));
                o = c.Tile is not null ? TileOrientation(c, x, y) : RoomOrientation(c.Room!, c.Orientation, x, y);
                if (o != 8) { chosen = c; break; }
                Without(list, c, ref total);
            }
        }
        if (chosen is null) throw new InvalidOperationException($"Failed to find suitable fill tile/room. ({x}, {y})");
        if (chosen.Tile is { } tile)
        {
            var (w, h) = Orientation.Size(o, tile.Width, tile.Height);
            grid.Place(tile, o, x + offsetX, y + offsetY, height ?? AreaHeight(x, y, w, h));
            TilePlaced?.Invoke(tile, o, x, y);
            return w - 1;
        }
        var room = chosen.Room!;
        var (rw, rh) = Orientation.Size(o, room.Width, room.Height);
        notes.Add($"fill room {Path.GetFileName(room.Path)} o{o} at ({x + offsetX}, {y + offsetY})");
        FillRoom(room, x, y, o, height ?? AreaHeight(x, y, rw, rh), ground, open);
        return Entry(x, y) is null ? FillEntry(x, y, ground, open, height) : 0;
    }

    /// <summary><c>0x141ff3e60</c>: the fill of the empty entry beside an edge tile's open side
    /// (<see cref="GroundStages.EdgePoints"/>), at the given height. As <see cref="FillEntry"/>, but a choice reaching
    /// across the side is shifted to end at the entry (side 0: up by its height − 1; side 3: left by its width − 1),
    /// "open" comes from the ground alone (none or flag 4), and no room is left out for its spawn points
    /// (<c>0x141ff5210</c>).</summary>
    internal void FillSide(int x, int y, string? ground, short height, int side)
    {
        if (!grid.Inside(x + offsetX, y + offsetY) || Entry(x, y) is not null) return;
        if (ground is not null && (Flags(ground) & 0x10) != 0) ground = null;
        bool open = ground is null || (Flags(ground) & 4) != 0;
        var group = Group(ground) ?? throw new InvalidOperationException(
            $"No fill tiles or fill rooms for ground type \"{(ground is null ? "default" : files.Ground(ground)?.Name)}\" at ({x}, {y})");
        Choice? chosen = null;
        int o = 8;
        if (group.Rooms.Length == 0)
        {
            var arr = group.Tiles;
            int total = group.TilesTotal;
            if (arr.Length > 0 && total > 0)
            {
                var c = Pick(arr, (int)rng.Next((uint)total));
                o = TileOrientation(c, x, y, side);
                if (o != 8) chosen = c;
                else
                {
                    var list = new List<Choice>(arr);
                    Without(list, c, ref total);
                    while (list.Count > 0 && total > 0)
                    {
                        c = Pick(list, (int)rng.Next((uint)total));
                        o = TileOrientation(c, x, y, side);
                        if (o != 8) { chosen = c; break; }
                        Without(list, c, ref total);
                    }
                }
            }
        }
        else
        {
            var list = new List<Choice>(group.Tiles.Length + group.Rooms.Length);
            int total = 0;
            for (int i = 0; i < group.Tiles.Length; i++)
            {
                var c = group.Tiles[i];
                if (c.Weight > 0) { list.Add(c); total += c.Weight; }
            }
            for (int i = 0; i < group.Rooms.Length; i++)
            {
                var c = group.Rooms[i];
                var k = c.Room!.Key;
                if (k.Edges.Any(e => e is not null && files.Edge(e)?.Wildcard != true))
                    throw new InvalidOperationException($"Room in fill tile list has edge(s) in its Room Tile Key: {c.Room.Path}");
                if (k.Grounds.Any(rg => Unsuited(rg, ground)))
                    throw new InvalidOperationException($"Fill room {c.Room.Path} is not compatable with ground type {ground ?? "(default)"}");
                if (c.Weight > 0) { list.Add(c); total += c.Weight; }
            }
            while (list.Count > 0 && total > 0)
            {
                var c = Pick(list, (int)rng.Next((uint)total));
                o = c.Tile is not null ? TileOrientation(c, x, y, side) : RoomOrientation(c.Room!, c.Orientation, x, y, side);
                if (o != 8) { chosen = c; break; }
                Without(list, c, ref total);
            }
        }
        if (chosen is null) return;
        if (chosen.Tile is { } tile)
        {
            var (w, h) = Orientation.Size(o, tile.Width, tile.Height);
            var (ax, ay) = Anchor(x, y, w, h, side);
            grid.Place(tile, o, ax + offsetX, ay + offsetY, height);
            TilePlaced?.Invoke(tile, o, ax, ay);
            return;
        }
        var room = chosen.Room!;
        var (rw, rh) = Orientation.Size(o, room.Width, room.Height);
        var (rx, ry) = Anchor(x, y, rw, rh, side);
        notes.Add($"edge fill room {Path.GetFileName(room.Path)} o{o} at ({rx + offsetX}, {ry + offsetY})");
        FillRoom(room, rx, ry, o, height, ground, open);
    }

    /// <summary><c>0x141ff4c80</c> / <c>0x141ff4e90</c>: a w × h choice beside side 0 or 3 ends at the entry.</summary>
    static (int X, int Y) Anchor(int x, int y, int w, int h, int side) =>
        (side == 3 ? x + 1 - w : x, side == 0 ? y + 1 - h : y);

    /// <summary><c>0x141fef200</c> for a room placed before the fill (the tile graph's shrines and pre-unique rooms):
    /// see <see cref="FillRoom"/>.</summary>
    internal void PlaceRoom(RoomDef room, int x, int y, int o, short height, string? ground, bool open, ExtraFeatureRow? feature = null) =>
        FillRoom(room, x, y, o, height, ground, open, feature);

    /// <summary><c>0x141d7ad00</c>: two grounds that do not suit each other: different, unless either is null or flag 8
    /// against a null or flag-8 one, or both lack flags 1 and 4.</summary>
    bool Unsuited(string? a, string? b)
    {
        if (a == b) return false;
        bool Loose(string? g) => g is null || (Flags(g) & 8) != 0;
        if (Loose(a) && Loose(b)) return false;
        return !(a is not null && b is not null && (Flags(a) & 5) == 0 && (Flags(b) & 5) == 0);
    }

    // 0x141ff2190's retries take out only the list's first entry of the same tile (or room) and line orientation: a
    // second line of the same tile stays (2_8_3's fill, 2026-10-27).
    static void Without(List<Choice> list, Choice c, ref int total)
    {
        int i = list.FindIndex(e => e.Tile == c.Tile && e.Room == c.Room && e.Orientation == c.Orientation);
        if (i < 0) return;
        total -= list[i].Weight;
        list.RemoveAt(i);
    }

    /// <summary><c>0x141ff3110</c> with no height given: the middle (rounded up) of the heights at the area's four corner
    /// vertices that have one written (flag 2); 0 when none has.</summary>
    short AreaHeight(int x, int y, int w, int h)
    {
        int count = 0, lo = int.MaxValue, hi = int.MinValue;
        void Check(int vx, int vy)
        {
            if ((grid.Corner(vx + offsetX, vy + offsetY).Flags & 2) != 0)
            {
                int v = grid.HeightAt(vx + offsetX, vy + offsetY);
                if (v < lo) lo = v;
                if (v > hi) hi = v;
                count++;
            }
        }
        Check(x, y); Check(x + w, y); Check(x, y + h); Check(x + w, y + h);
        return count == 0 ? (short)0 : (short)(hi - (hi - lo) / 2);
    }

    /// <summary><c>0x141ff3520</c>: a fixed orientation if the tile fits so; a square tile <c>Next(8)</c> when it fits;
    /// any other the orientations it fits in (even codes for its own size, odd for the turned one), <c>Next(840)</c>.</summary>
    int TileOrientation(Choice c, int x, int y, int side = -1)
    {
        var tile = c.Tile!;
        if (c.Orientation != 8) return TileFits(tile, x, y, c.Orientation, side) ? c.Orientation : 8;
        if (tile.Width == tile.Height) return TileFits(tile, x, y, 0, side) ? (int)rng.Next(8u) : 8;
        byte mask = (byte)((TileFits(tile, x, y, 0, side) ? 0x55 : 0) | (TileFits(tile, x, y, 1, side) ? 0xaa : 0));
        return mask == 0 ? 8 : LevelRandom.OrientationFromMask(mask, rng.Next(840u));
    }

    /// <summary><c>0x141ff3430</c> → <c>0x142002430</c>: within the view give or take one entry, and the map area is free
    /// (<c>0x141d88560</c> with the ground checks off; <c>0x141ff2020</c> only looks at the entry itself, which is empty).
    /// Beside an edge tile's side (<c>0x141ff4c80</c>) the tile is first shifted to end at the entry.</summary>
    bool TileFits(TileDef tile, int x, int y, int o, int side = -1)
    {
        var (w, h) = Orientation.Size(o, tile.Width, tile.Height);
        (x, y) = Anchor(x, y, w, h, side);
        if (x < -1 || y < -1 || x + w > width + 1 || y + h > height + 1) return false;
        return AreaFree(x + offsetX, y + offsetY, w, h);
    }

    /// <summary><c>0x141d884a0</c>: inside the map and every entry empty.</summary>
    bool AreaFree(int x, int y, int w, int h)
    {
        if (x < 0 || y < 0 || x + w > grid.Width || y + h > grid.Height) return false;
        for (int v = 0; v < h; v++)
            for (int u = 0; u < w; u++)
                if (grid[x + u, y + v] is not null) return false;
        return true;
    }

    /// <summary><c>0x141ff37a0</c>: a fixed orientation if the room fits so; a square room <c>Next(8)</c> when it fits;
    /// any other the orientations it fits in, <c>Next(840)</c>.</summary>
    int RoomOrientation(RoomDef room, int fixedO, int x, int y, int side = -1)
    {
        if (fixedO != 8) return RoomFits(room, x, y, fixedO, side) ? fixedO : 8;
        if (room.Width == room.Height) return RoomFits(room, x, y, 0, side) ? (int)rng.Next(8u) : 8;
        byte mask = (byte)((RoomFits(room, x, y, 0, side) ? 0x55 : 0) | (RoomFits(room, x, y, 1, side) ? 0xaa : 0));
        return mask == 0 ? 8 : LevelRandom.OrientationFromMask(mask, rng.Next(840u));
    }

    /// <summary><c>0x141ff36b0</c>: the turned room lies inside the view on free entries (<c>0x141ff4e90</c>: shifted
    /// to end at the entry beside an edge tile's side).</summary>
    bool RoomFits(RoomDef room, int x, int y, int o, int side = -1)
    {
        var (w, h) = Orientation.Size(o, room.Width, room.Height);
        (x, y) = Anchor(x, y, w, h, side);
        return x >= 0 && y >= 0 && x + w <= width && y + h <= height && AreaFree(x + offsetX, y + offsetY, w, h);
    }

    // 0x141ff0cf0's per-orientation shift of a tile in a slot by (1 − w, 1 − h).
    static readonly int[] SlotShift = [0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 0, 1, 0, 1, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0];

    static (int X, int Y) Shift(int o, int w, int h)
    {
        int so = Math.Min(o, 7) * 4;
        return ((1 - w) * SlotShift[so] + (1 - h) * SlotShift[so + 2], (1 - w) * SlotShift[so + 1] + (1 - h) * SlotShift[so + 3]);
    }

    internal static bool IsFillSlot(RoomSlot s)
    {
        if (s.Tag.Length != 0) return false;
        var k = s.Key!;
        return k.Edges[0] is null && k.Edges[1] is null && k.Edges[2] is null && k.Edges[3] is null
            && k.Grounds[1] == k.Grounds[0] && k.Grounds[2] == k.Grounds[0] && k.Grounds[3] == k.Grounds[0];
    }

    bool Wild(string? g) => g is null || (Flags(g) & 8) != 0;

    /// <summary><c>0x141fef200</c>: a fill room's slots, column by column: a fill slot (no tag or edges, one ground) on an
    /// empty entry takes a fill tile for its ground that fits the map and the room's fill slots (<c>0x141ff0cf0</c>,
    /// <c>0x141feee80</c>), turned by the room, its vertices taking the slot's ground; any other slot (or a fill slot with
    /// no fitting tile) takes a tile from the TileSet for its key and tag (up to five draws until one fits). Then the
    /// room's own vertex grounds go in (<c>0x1420025c0</c>) and every vertex of the room without a ground takes the fill
    /// ground.</summary>
    void FillRoom(RoomDef room, int x, int y, int o, short h0, string? fillGround, bool open, ExtraFeatureRow? feature = null)
    {
        bool check = grid.CheckGrounds;
        grid.CheckGrounds = false;
        for (int col = 0; col < room.Width; col++)
            for (int row = 0; row < room.Height; row++)
            {
                var slot = room.Slots[col, row];
                if (slot is null || slot.Kind is not ('k' or 'f' or 's') || slot.Key is null) continue;
                var key = slot.Key;
                var (gx, gy) = Orientation.Map(o, col + slot.ShiftX, row + slot.ShiftY, room.Width, room.Height);
                var (kw, kh) = (key.Width, key.Height);
                var (sx, sy) = Shift(o, kw, kh);
                int bx = x + gx + sx, by = y + gy + sy;
                short h = (short)(slot.Height + h0);
                if (IsFillSlot(slot))
                {
                    if (Entry(bx, by) is not null) continue;
                    if (FillSlot(room, col, row, o, x + gx, y + gy, h) is int th)
                    {
                        row += th - 1;
                        continue;
                    }
                }
                if (Entry(bx, by) is not null) continue;
                var rotatedKey = slot.RotatedKey(o)!;
                var list = store.Candidates(slot.Tag, rotatedKey);
                if (list.Count == 0)
                {
                    // 0x141fef200: no tile in the tile set; "missiontile" takes a mission tile (not ported); any other
                    // falls back to the extra room pool's tile store (param_1[2] + 0x90), placing directly on hit and
                    // failing otherwise (BetrayalMastermindFight seed 1's churchruin_4 'round west').
                    if (slot.Tag == "missiontile")
                        throw new NotSupportedException($"{room.Path}: slot ({col}, {row}) tag '{slot.Tag}' has no tile in the tile set (mission tiles are not ported)");
                    var fallback = PoolStore?.Candidates(slot.Tag, rotatedKey);
                    if (fallback is null || fallback.Count == 0)
                        throw new InvalidOperationException(slot.Tag.Length > 0
                            ? $"Could not find matching feature tile at ({bx + offsetX}, {by + offsetY}) with feature name '{slot.Tag}', " +
                              $"While placing fill room {room.Path} @ ({x + offsetX}, {y + offsetY})"
                            : $"Could not find matching tile at ({bx + offsetX}, {by + offsetY}) while placing fill room {room.Path} @ ({x + offsetX}, {y + offsetY})");
                    int fr = (int)rng.Next((uint)fallback.Sum(c => c.Weight));
                    var fp = fallback[^1];
                    foreach (var e in fallback)
                    {
                        if (fr < e.Weight) { fp = e; break; }
                        fr -= e.Weight;
                    }
                    grid.Place(fp.Tile, fp.Orientation, bx + offsetX, by + offsetY, h);
                    TilePlaced?.Invoke(fp.Tile, fp.Orientation, bx, by);
                    continue;
                }
                (TileDef Tile, int Orientation, int Weight)? pick = null;
                for (int tries = 0; tries <= 4 && pick is null; tries++)
                {
                    int r = (int)rng.Next((uint)list.Sum(c => c.Weight));
                    var c = list[^1];
                    foreach (var e in list)
                    {
                        if (r < e.Weight) { c = e; break; }
                        r -= e.Weight;
                    }
                    if (TileFits(c.Tile, bx, by, c.Orientation)) pick = c;
                }
                if (pick is not { } p) throw new InvalidOperationException($"No tile could fit at ({bx}, {by}) for the fill room here");
                grid.Place(p.Tile, p.Orientation, bx + offsetX, by + offsetY, h);
                TilePlaced?.Invoke(p.Tile, p.Orientation, bx, by);
            }
        var (rw, rh) = Orientation.Size(o, room.Width, room.Height);
        rooms.Add(DungeonTiler.Featured(new PlacedRoom(room, x + offsetX, y + offsetY, rw, rh, [], o), feature));
        // 0x1420025c0: the room's own inner vertex grounds (the .arm's), turned with it, before the fill ground.
        if (room.VertexGrounds.Length > 0)
            for (int v = 1; v < room.Height; v++)
                for (int u = 1; u < room.Width; u++)
                    if (room.VertexGrounds[(v - 1) * (room.Width - 1) + u - 1] is { } vg)
                    {
                        var (dx, dy) = Orientation.MapVertex(o, u, v, room.Width, room.Height);
                        grid.ForceGround(x + dx + offsetX, y + dy + offsetY, vg);
                    }
        for (int v = 0; v <= rh; v++)
            for (int u = 0; u <= rw; u++)
                if (grid.Corner(x + u + offsetX, y + v + offsetY).Ground is null) grid.SetGround(x + u + offsetX, y + v + offsetY, fillGround);
        grid.CheckGrounds = check;
    }

    /// <summary>A fill slot (no tag or edges, one ground) of <paramref name="room"/> at (<paramref name="col"/>,
    /// <paramref name="row"/>), the slot's cell turned by the room at view (<paramref name="sx"/>, <paramref name="sy"/>):
    /// a fill tile for its ground that fits (<see cref="FillSlotTile"/>), turned by the room, its vertices taking the
    /// slot's ground. Returns the tile's turned height, or null when the ground has no fill tile that fits.</summary>
    internal int? FillSlot(RoomDef room, int col, int row, int o, int sx, int sy, short h)
    {
        string? g = room.Slots[col, row]!.Key!.Grounds[0];
        if (Group(g) is not { } group || group.Tiles.Length == 0) return null;
        var (tile, to) = FillSlotTile(group.Tiles, group.TilesTotal, room, col, row, o, sx, sy);
        if (tile is null) return null;
        int placed = DungeonTiler.Compose(to, o);
        var (tw, th) = Orientation.Size(to, tile.Width, tile.Height);
        var (tx, ty) = Shift(o, tw, th);
        int px = sx + tx, py = sy + ty;
        grid.Place(tile, placed, px + offsetX, py + offsetY, h);
        TilePlaced?.Invoke(tile, placed, px, py);
        for (int v = 0; v <= th; v++)
            for (int u = 0; u <= tw; u++)
            {
                ref var c = ref grid.Corner(px + u + offsetX, py + v + offsetY);
                if ((c.Flags & 1) == 0 || c.Ground == g || (Wild(c.Ground) && Wild(g)))
                    grid.SetGround(px + u + offsetX, py + v + offsetY, g);
            }
        return th;
    }

    /// <summary>The fill tile of a fill slot (<c>0x141fef200</c> with <c>0x141ff0e90</c>): <c>Next(total)</c>, its
    /// orientation (relative to the room) as for a fill tile, retried without the failed choice.</summary>
    (TileDef? Tile, int Orientation) FillSlotTile(Choice[] tiles, int tilesTotal, RoomDef room, int col, int row, int o, int sx, int sy)
    {
        int Orient(Choice c)
        {
            var t = c.Tile!;
            if (c.Orientation != 8) return SlotFits(t, c.Orientation, room, col, row, o, sx, sy) ? c.Orientation : 8;
            if (t.Width == t.Height) return SlotFits(t, 0, room, col, row, o, sx, sy) ? (int)rng.Next(8u) : 8;
            byte mask = (byte)((SlotFits(t, 0, room, col, row, o, sx, sy) ? 0x55 : 0) | (SlotFits(t, 1, room, col, row, o, sx, sy) ? 0xaa : 0));
            return mask == 0 ? 8 : LevelRandom.OrientationFromMask(mask, rng.Next(840u));
        }
        int total = tilesTotal;
        if (tiles.Length == 0 || total <= 0) return (null, 8);
        var first = Pick(tiles, (int)rng.Next((uint)total));
        int to = Orient(first);
        if (to != 8) return (first.Tile, to);
        var list = new List<Choice>(tiles);
        Without(list, first, ref total);
        while (list.Count > 0 && total > 0)
        {
            var c = Pick(list, (int)rng.Next((uint)total));
            to = Orient(c);
            if (to != 8) return (c.Tile, to);
            Without(list, c, ref total);
        }
        return (null, 8);
    }

    /// <summary><c>0x141ff0cf0</c>: the tile turned by its orientation and the room's fits the map at the slot (shifted
    /// for its size, <c>0x142002430</c>) and covers only fill slots of the room with its ground and height
    /// (<c>0x141feee80</c>).</summary>
    bool SlotFits(TileDef tile, int to, RoomDef room, int col, int row, int o, int sx, int sy)
    {
        var (tw, th) = Orientation.Size(to, tile.Width, tile.Height);
        var (dx, dy) = Shift(o, tw, th);
        if (!TileFits(tile, sx + dx, sy + dy, DungeonTiler.Compose(to, o))) return false;
        if (col + tw > room.Width || row + th > room.Height) return false;
        var first = room.Slots[col, row];
        if (first is null || first.Kind == 'n') return false;
        string? tg = tile.VertexGround(0, 0);
        for (int j = 0; j < th; j++)
            for (int i = 0; i < tw; i++)
            {
                var s = room.Slots[col + i, row + j];
                if (s is null || s.Kind == 'n' || s.Key is null) return false;
                string? g = s.Key.Grounds[0];
                if (g != tg && !(Wild(g) && Wild(tg))) return false;
                if (!IsFillSlot(s) || s.Height != first.Height) return false;
            }
        return true;
    }
}
