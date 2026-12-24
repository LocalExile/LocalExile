namespace GameServer.Data.Terrain.Generation;

/// <summary>A tile object the server creates itself: an area transition or a waypoint, at a grid cell, with its
/// object type (.ot), its virtual model, its angle, its height (the record's z, negative is up) and its tile's
/// orientation code; a room's server object line also its scale, flip flag, and owning <see cref="SourceRoom"/>.</summary>
public sealed record PlacedTileObject(string Type, string Model, int X, int Y, float Rotation, float Z, int Code = 0, float Scale = 1, bool Flip = false)
{
    /// <summary>For an object placed from a room's .arm file (<see cref="AreaObjects.RoomObjects"/>), the placed room
    /// that authored it; null for tile objects. Used by <see cref="AreaExits"/> to keep overlapping rooms' own objects
    /// attached to their owning room (e.g. The Twilight Temple's Solaris/Lunaris doors).</summary>
    public PlacedRoom? SourceRoom { get; init; }

    /// <summary>A reflected room or tile and the object's own reflection cancel each other.</summary>
    public bool Mirrored => IsMirrored(Code, Flip);

    public static bool IsMirrored(int code, bool flip) => (code is >= 4 and < 8) != flip;
}

/// <summary>A placed .arm room as scripts/walkmaps captures it (&lt;area&gt;_seed&lt;seed&gt;.rooms.json, the room
/// loop of the doodad stage <c>0x142046fc0</c>): its origin and its unturned size (room data +0x138 / +0x139) in grid
/// cells, and its orientation code.</summary>
public sealed record PlacedArmRoom(string Path, int X, int Y, int Width, int Height, int Code);

/// <summary>A room link (<see cref="RoomLink"/>) between two placed room objects, by their indexes in the list
/// <see cref="AreaObjects.RoomObjects"/> returns.</summary>
public sealed record PlacedLink(int From, int To, string Name);

/// <summary>Compact read-only lookup of each tile corner's ground type name (.gt first line) for a generated
/// <see cref="TileGrid"/>. Derived purely after generation with zero RNG draws.</summary>
public sealed record TileGrounds(int TileWidth, int TileHeight, string[] Palette, byte[] Corners)
{
    /// <summary>Ground name at the tile corner nearest to grid cell (<paramref name="cellX"/>, <paramref name="cellY"/>), or null.</summary>
    public string? AtCell(int cellX, int cellY)
    {
        if (TileWidth <= 0 || TileHeight <= 0 || Palette.Length == 0) return null;
        int vx = Math.Clamp((cellX + 11) / 23, 0, TileWidth);
        int vy = Math.Clamp((cellY + 11) / 23, 0, TileHeight);
        byte idx = Corners[vy * (TileWidth + 1) + vx];
        return idx < Palette.Length ? Palette[idx] : null;
    }

    /// <summary>True when any corner of the tile covering (<paramref name="cellX"/>, <paramref name="cellY"/>) matches one of <paramref name="grounds"/>.</summary>
    public bool CellMatchesAny(int cellX, int cellY, IReadOnlyList<string> grounds)
    {
        if (TileWidth <= 0 || TileHeight <= 0 || Palette.Length == 0 || grounds.Count == 0) return false;
        int tx = Math.Clamp(cellX / 23, 0, TileWidth - 1);
        int ty = Math.Clamp(cellY / 23, 0, TileHeight - 1);
        int stride = TileWidth + 1;
        for (int dy = 0; dy <= 1; dy++)
            for (int dx = 0; dx <= 1; dx++)
            {
                byte idx = Corners[(ty + dy) * stride + (tx + dx)];
                if (idx >= Palette.Length) continue;
                string g = Palette[idx];
                for (int i = 0; i < grounds.Count; i++)
                    if (string.Equals(g, grounds[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
        return false;
    }

    /// <summary>Exclusions sample the same four corners as required ground types.</summary>
    public bool CellExcluded(int cellX, int cellY, IReadOnlyList<string> grounds) =>
        CellMatchesAny(cellX, cellY, grounds);
}

/// <summary>The area transitions and waypoints of a generated grid, placed as <see cref="DoodadStage"/>'s tile lines
/// place tile objects (<c>0x142047a50</c>): row by row, every tile origin's objects (the record master's Reskin copy
/// when there is one; per sub-tile for a tile made of them), then the .tmd the .tdt names (+0x180), turned by the
/// entry's orientation. What scripts/walkmaps captures from the client as &lt;area&gt;_seed&lt;seed&gt;.transitions.json.
/// The transitions' server-only effects (<see cref="EffectsFolder"/>: Act 5's crater glow and ground shatter) are
/// placed too.</summary>
public static class AreaObjects
{
    /// <summary>The two server-only Transitionable effects a tile places beside an entrance (GlowyFX,
    /// SlavePensIntroGround); no area transition themselves.</summary>
    public const string EffectsFolder = "Metadata/MiscellaneousObjects/AreaTransitionEffects/";

    public static bool IsEffect(string type) => type.StartsWith(EffectsFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>The quest tile objects scripts/walkmaps records apart (&lt;area&gt;_seed&lt;seed&gt;.objects.json): a1q4's
    /// Rhoa nests and glyph wall in The Mud Flats, The Twilight Strand's support gem chest.</summary>
    public static readonly IReadOnlySet<string> QuestTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "Metadata/Chests/QuestChests/RhoaChest", "Metadata/Chests/QuestChests/RhoaChest2", "Metadata/Chests/QuestChests/RhoaChest3",
        "Metadata/QuestObjects/WaterCave/GlyphWall", "Metadata/Chests/TutorialSupportGemChest",
    };

    /// <summary>The .arm rooms of a generated grid, in the order the doodad stage visits them (each record's rooms),
    /// once each: what the recorder writes to &lt;area&gt;_seed&lt;seed&gt;.rooms.json.</summary>
    public static List<PlacedArmRoom> Rooms(GenerationResult result)
    {
        var rooms = new List<PlacedArmRoom>();
        foreach (var record in result.Records)
            foreach (var r in record.Rooms)
            {
                if (!r.Room.Path.EndsWith(".arm", StringComparison.OrdinalIgnoreCase) || r.Orientation is < 0 or > 7) continue;
                if (r.Room.Width == 0 || r.Room.Height == 0) continue;
                var room = new PlacedArmRoom(r.Room.Path, r.X * 23, r.Y * 23, r.Room.Width * 23, r.Room.Height * 23, r.Orientation);
                if (!rooms.Contains(room)) rooms.Add(room);
            }
        return rooms;
    }

    /// <remarks>The model is the one the client gives the record (<see cref="ClientModel"/>): The Sovereign's waypoint
    /// record DeepwaterHubBoat_waypoint names Deepwater/Waypoint/waypoint.ao, and its virtual
    /// DeepwaterHubBoat_waypoint.ao is no file.</remarks>
    public static List<PlacedTileObject> Transitions(TerrainCache files, GenerationResult result) =>
        Place(files, result, t => files.IsTransitionType(t) || IsEffect(t), tile => files.HasTransition(tile), (o, tdt) => ClientModel(files, o, tdt));

    /// <summary>The waypoints a placed .arm room holds as a server object line (type <c>Waypoint</c>) instead of a tile
    /// object: The Ledge's <c>Act1/Area5/Rooms/waypoint.arm</c>. Not in the recorder's .transitions.json (it records tile
    /// objects only).</summary>
    public static List<PlacedTileObject> RoomWaypoints(GenerationResult result) => RoomObjects(result, t => t == WaypointType);

    /// <summary><see cref="RoomWaypoints(GenerationResult)"/> with <paramref name="isWaypoint"/> also taking the types that
    /// extend it (the Rogue Harbour's Gondolier).</summary>
    public static List<PlacedTileObject> RoomWaypoints(GenerationResult result, Func<string, bool> isWaypoint) =>
        RoomObjects(result, isWaypoint);

    /// <summary>The server object lines of the placed .arm rooms whose type <paramref name="keep"/> takes (default: any type
    /// but the plain doodad: a waypoint, an area transition such as The Submerged Passage's <c>DepthsReturnTransition</c>
    /// boat, a quest object), placed as <see cref="DoodadStage"/>'s room lines (<c>0x142046fc0</c>: the cell turned by the
    /// room's code, the angle mirrored for codes 4–7 plus (code &amp; 3)·π/2), which skip them as no client doodad; with
    /// <paramref name="points"/> also the
    /// named points named by an object type (a room's point list can place a chest: The Cavern of Anger's
    /// <c>BlackFlagChest</c>, "x y angle "type""). The quest engine's fallback for rooms data/room-points.json does not keep
    /// (The Ascent's Resonator in ascent_summit_01.arm, Kitava's socket in bossentry.arm: their objects are not QuestObjects).
    /// A point has no model and no fixed height (NaN).</summary>
    /// <remarks>With <paramref name="links"/>, the room links (<see cref="RoomFile.Links"/>) between two kept lines are
    /// added to it, as indexes in the list returned.</remarks>
    public static List<PlacedTileObject> RoomObjects(GenerationResult result, Func<string, bool>? keep = null, bool points = false,
        List<PlacedLink>? links = null)
    {
        keep ??= t => t != DoodadType;
        var placed = new List<PlacedTileObject>();
        var indexByObj = new Dictionary<PlacedTileObject, int>();
        foreach (var record in result.Records)
            foreach (var room in record.Rooms)
            {
                int code = room.Orientation;
                short roomHeight = RoomHeight(result.Grid, result.Records, record, room);
                int Add(string type, string model, float x, float y, float rawAngle, float z, float scale = 1, bool flip = false)
                {
                    var (px, py, angle) = Place(room, x, y, rawAngle);
                    var o = new PlacedTileObject(type, model, px, py, angle, z, code, scale, flip) { SourceRoom = room };
                    if (indexByObj.TryGetValue(o, out int at)) return at;
                    at = placed.Count;
                    placed.Add(o);
                    indexByObj[o] = at;
                    return at;
                }
                var lines = new Dictionary<int, int>();
                for (int i = 0; i < room.Room.Doodads.Count; i++)
                    if (room.Room.Doodads[i] is var d && keep(d.Type))
                    {
                        // 0x142035a10: fixed world Z is shifted by the room's base height offset (0x14211f200).
                        float z = d.FixedHeight is float fh ? fh - roomHeight * 7.8125f : float.NaN;
                        lines[i] = Add(d.Type, d.Model, d.X, d.Y, d.Angle, z, d.Scale, d.Flip);
                    }
                if (points)
                    foreach (var p in room.Room.Points)
                        if (p.Name.StartsWith("Metadata/", StringComparison.Ordinal) && keep(p.Name)) Add(p.Name, "", p.X, p.Y, p.Angle, float.NaN);
                if (links is not null)
                    foreach (var l in room.Room.Links)
                        if (lines.TryGetValue(l.From, out int from) && lines.TryGetValue(l.To, out int to)) links.Add(new PlacedLink(from, to, l.Name));
            }
        return placed;
    }

    // 0x14211f200 + 0x142053420: the room's scaled base height offset (room +0x18 * StoreyHeight), matching the last
    // non-plain placed slot's final tile HeightOffset less its authored slot Height scaled by StoreyHeight.
    internal static short RoomHeight(TileGrid grid, IReadOnlyList<DoodadRecord> records, DoodadRecord record, PlacedRoom room)
    {
        int w = room.Room.Width, h = room.Room.Height;
        if (w <= 0 || h <= 0) return 0;
        int anyCol = 0, anyRow = 0;
        int nonPlainCol = -1, nonPlainRow = -1;
        for (int row = 0; row < h; row++)
            for (int col = 0; col < w; col++)
            {
                var slot = room.Room.Slots[col, row];
                if (slot is null || slot.Kind is not ('k' or 'f' or 's')) continue;
                anyCol = col; anyRow = row;
                bool nonPlain = slot.Key is { } key && (key.Edges.Any(e => e is not null) || key.Grounds.Distinct().Count() > 1);
                if (nonPlain) { nonPlainCol = col; nonPlainRow = row; }
            }
        int bestCol = nonPlainCol >= 0 ? nonPlainCol : anyCol;
        int bestRow = nonPlainRow >= 0 ? nonPlainRow : anyRow;
        var (gx, gy) = Orientation.Map(room.Orientation, bestCol, bestRow, w, h);
        int tx = room.X + gx, ty = room.Y + gy;
        if ((uint)tx >= (uint)grid.Width || (uint)ty >= (uint)grid.Height) return 0;
        if (grid[tx, ty] is not { } entry) return 0;
        var owner = record;
        for (int k = records.Count - 1; k >= 0; k--)
        {
            var r = records[k];
            if (tx >= r.X && tx < r.X + r.W && ty >= r.Y && ty < r.Y + r.H) { owner = r; break; }
        }
        int storey = int.TryParse(owner.Master.GetValueOrDefault("StoreyHeight"), out int st) ? st : 0;
        int slotHeight = room.Room.Slots[bestCol, bestRow]?.Height ?? 0;
        return (short)(entry.HeightOffset - slotHeight * storey);
    }

    /// <summary>A room line's or point's cell and angle in the level, as <see cref="DoodadStage"/>'s room lines place them
    /// (<c>0x142046fc0</c>): the cell turned by the room's code, the angle mirrored for codes 4–7 plus (code &amp; 3)·π/2.</summary>
    public static (int X, int Y, float Angle) Place(PlacedRoom room, float x, float y, float rawAngle)
    {
        int code = room.Orientation;
        var (cx, cy) = Orientation.Map(code, (int)x, (int)y, room.Room.Width * 23, room.Room.Height * 23);
        float angle = code is >= 4 and < 8 ? MathF.PI * 2 - rawAngle : rawAngle;
        angle = (angle + (code & 3) * (MathF.PI / 2)) % (MathF.PI * 2);
        return (room.X * 23 + cx, room.Y * 23 + cy, angle);
    }

    /// <summary>Where the player arrives in a level whose terrain plugin marks a start room (<see cref="GenerationResult.Start"/>):
    /// that room's <c>default</c> point, placed; null without a start room or point.</summary>
    public static (int X, int Y, float Angle)? Start(GenerationResult result) =>
        result.Start is { } room && room.Room.Points.FirstOrDefault(p => p.Name == "default") is { } p ? Place(room, p.X, p.Y, p.Angle) : null;

    /// <summary>The best <c>default</c> spawn point across non-feature rooms: prefers non-boss entrance rooms
    /// (ranked by <see cref="EntranceRoomTier"/>), falling back to a boss/arena <c>default</c> point only when no
    /// non-boss room carries one (e.g. Elder Guardian or Primordial boss arenas).</summary>
    public static (int X, int Y, float Angle)? Entrance(GenerationResult result)
    {
        (int X, int Y, float Angle)? best = null;
        int bestTier = int.MaxValue;

        foreach (var record in result.Records)
        {
            if (record.FeatureWorldArea >= 0) continue;
            foreach (var placed in record.Rooms)
            {
                if (placed.Room.Points.FirstOrDefault(p => p.Name == "default") is not { } entry) continue;
                int tier = IsBossOrArenaEntranceCandidate(placed) ? 3 : EntranceRoomTier(placed);
                if (tier < bestTier)
                {
                    bestTier = tier;
                    best = Place(placed, entry.X, entry.Y, entry.Angle);
                    if (bestTier == 0) return best;
                }
            }
        }
        return best;
    }

    static bool MatchesNumberedPrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (value.Length == prefix.Length || value[prefix.Length] == '_' || char.IsAsciiDigit(value[prefix.Length]));

    static int EntranceRoomTier(PlacedRoom placed)
    {
        bool hasDefaultDesc = false;
        for (int i = 0; i < placed.Descriptions.Count; i++)
        {
            string d = placed.Descriptions[i];
            if (d.Equals("default", StringComparison.OrdinalIgnoreCase)) { hasDefaultDesc = true; break; }
        }
        string path = placed.Room.Path ?? "";
        string file = System.IO.Path.GetFileNameWithoutExtension(path);
        string tag = placed.Room.Tag ?? "";
        bool namedEntrance = MatchesNumberedPrefix(file, "entrance")
            || MatchesNumberedPrefix(file, "map_entrance")
            || MatchesNumberedPrefix(file, "mapentrance")
            || tag.Equals("entrance", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("mapentrance", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("map_entrance", StringComparison.OrdinalIgnoreCase);
        if (hasDefaultDesc && namedEntrance) return 0;
        if (hasDefaultDesc || namedEntrance) return 1;
        return 2;
    }

    static bool IsBossOrArenaEntranceCandidate(PlacedRoom placed)
    {
        string path = placed.Room.Path ?? "";
        string file = System.IO.Path.GetFileNameWithoutExtension(path);
        string tag = placed.Room.Tag ?? "";
        if (file.EndsWith("_exit", StringComparison.OrdinalIgnoreCase)
            || file.Contains("entrance", StringComparison.OrdinalIgnoreCase))
            return false;
        static bool HasToken(string value) =>
            value.Contains("boss", StringComparison.OrdinalIgnoreCase)
            || value.Contains("arena", StringComparison.OrdinalIgnoreCase)
            || value.Contains("pietycircle", StringComparison.OrdinalIgnoreCase)
            || value.Contains("organ_", StringComparison.OrdinalIgnoreCase)
            || value.Equals("organ1", StringComparison.OrdinalIgnoreCase)
            || value.Equals("organ2", StringComparison.OrdinalIgnoreCase)
            || value.Equals("organ3", StringComparison.OrdinalIgnoreCase);

        return HasToken(file) || HasToken(tag);
    }

    const string DoodadType = "Metadata/MiscellaneousObjects/Doodad";

    const string WaypointType = "Metadata/MiscellaneousObjects/Waypoint";

    /// <summary>The <see cref="QuestTypes"/> objects of a generated grid, placed as <see cref="Transitions"/>.</summary>
    public static List<PlacedTileObject> QuestObjects(TerrainCache files, GenerationResult result) =>
        Place(files, result, QuestTypes.Contains, _ => false);

    /// <summary>The tile objects of a generated grid whose type <paramref name="keep"/> takes, placed as
    /// <see cref="Transitions"/> (the Gateway's quest objects: seals, levers, quest chests, altars).</summary>
    /// <remarks>A record whose virtual model is no file of its own but which names an .ao (the Ancient Seal's
    /// dungeon_bossrelease_v01_01_ball_replacement record: a static mesh, and bossrelease.ao with the animation its .ot
    /// plays on creation) is placed with that .ao, as the doodad stage takes it; live, the static model hung the client.</remarks>
    public static List<PlacedTileObject> TileObjects(TerrainCache files, GenerationResult result, Func<string, bool> keep) =>
        Place(files, result, keep, _ => false, (o, tdt) => ClientModel(files, o, tdt));

    /// <summary>Compact read-only ground type name grid derived from the already-placed <see cref="TileGrid"/> corners
    /// (zero RNG draws, zero grid mutation).</summary>
    public static TileGrounds Grounds(TerrainCache files, GenerationResult result)
    {
        var grid = result.Grid;
        int w = grid.Width, h = grid.Height;
        int stride = w + 1;
        var corners = new byte[(w + 1) * (h + 1)];
        var palette = new List<string>();
        var index = new Dictionary<string, byte>(StringComparer.Ordinal);
        for (int vy = 0; vy <= h; vy++)
            for (int vx = 0; vx <= w; vx++)
            {
                string? name = grid.Corner(vx, vy).Ground is { } path ? files.Ground(path)?.Name : null;
                if (string.IsNullOrEmpty(name))
                {
                    corners[vy * stride + vx] = byte.MaxValue;
                    continue;
                }
                if (!index.TryGetValue(name, out byte id))
                {
                    if (palette.Count >= byte.MaxValue) { corners[vy * stride + vx] = byte.MaxValue; continue; }
                    id = (byte)palette.Count;
                    palette.Add(name);
                    index[name] = id;
                }
                corners[vy * stride + vx] = id;
            }
        return new TileGrounds(w, h, [.. palette], corners);
    }

    /// <summary>Walks every placed tile origin once and dispatches matching tile objects into up to 32 bit-masked
    /// categories in a single pass, matching <see cref="Transitions"/>, <see cref="QuestObjects"/>, and
    /// <see cref="TileObjects"/> bit-for-bit (including sub-tiles and reskin copies).</summary>
    /// <param name="classify">Bitmask of category bits (0..31) that accept a given object type.</param>
    /// <param name="tileBits">Extra tile-level scan-enabling category bits forced on for a tile (e.g.
    /// <see cref="TerrainCache.HasTransition"/>); emitted objects are still filtered by <c>classify(o.Type) &amp; mask</c>.</param>
    /// <param name="virtualModelBits">Category bits that use raw <see cref="TileObject.VirtualModel"/> instead of
    /// <see cref="ClientModel"/> (matches <see cref="QuestObjects"/>).</param>
    /// <param name="allCategoryBits">Bitmask of all active categories, enabled for a tile when it contains an effect object
    /// so sub-tile and reskin objects are scanned for every category.</param>
    /// <param name="onObject">Invoked with <c>(categoryMask, clientModelObject, virtualModelObject)</c>;
    /// <c>clientModelObject</c> is <see langword="null"/> when <c>(categoryMask &amp; ~virtualModelBits) == 0</c>, and
    /// <c>virtualModelObject</c> is only populated when <c>(categoryMask &amp; virtualModelBits) != 0</c>.</param>
    public static void CollectTileObjects(TerrainCache files, GenerationResult result, Func<string, uint> classify,
        Func<TileDef, uint> tileBits, uint virtualModelBits, uint allCategoryBits,
        Action<uint, PlacedTileObject?, PlacedTileObject?> onObject)
    {
        var grid = result.Grid;
        var records = result.Records;
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                if (grid[x, y] is not { IsOrigin: true } e) continue;
                var tile = e.Tile;
                uint mask = tileBits(tile);
                var objs1 = files.TileObjects(tile);
                var objs2 = files.SecondObjects(tile);
                for (int i = 0; i < objs1.Count; i++)
                {
                    string t = objs1[i].Type;
                    mask |= classify(t) | (IsEffect(t) ? allCategoryBits : 0u);
                }
                for (int i = 0; i < objs2.Count; i++)
                {
                    string t = objs2[i].Type;
                    mask |= classify(t) | (IsEffect(t) ? allCategoryBits : 0u);
                }
                if (mask == 0) continue;
                int index = 0;
                for (int k = 0; k < records.Count; k++)
                    if (x >= records[k].X && x < records[k].X + records[k].W && y >= records[k].Y && y < records[k].Y + records[k].H) index = k;
                string? reskin = records.Count != 0 ? records[index].Master.GetValueOrDefault("Reskin") : null;

                void Line(TileObject o, int cellX, int cellY, float angle)
                {
                    uint bits = classify(o.Type) & mask;
                    if (bits == 0) return;
                    var (cx, cy) = Orientation.Map(e.Orientation, cellX, cellY, tile.Width * 23, tile.Height * 23);
                    int px = x * 23 + cx, py = y * 23 + cy;
                    float rot = TilePlacement.Angle(e.Orientation, angle);
                    float z = o.Z - e.HeightOffset * 7.8125f;
                    string? effectModel = IsEffect(o.Type) ? EffectModel(files, o.Type) : null;
                    PlacedTileObject? clientObj = null, virtualObj = null;
                    if ((bits & ~virtualModelBits) != 0)
                    {
                        string cm = effectModel ?? ClientModel(files, o, tile.Path);
                        clientObj = new PlacedTileObject(o.Type, cm, px, py, rot, z, e.Orientation);
                    }
                    if ((bits & virtualModelBits) != 0)
                    {
                        string vm = effectModel ?? o.VirtualModel(tile.Path);
                        virtualObj = clientObj is not null && vm == clientObj.Model
                            ? clientObj
                            : new PlacedTileObject(o.Type, vm, px, py, rot, z, e.Orientation);
                    }
                    onObject(bits, clientObj, virtualObj);
                }

                if (objs1.Count != 0 && (files.TileFlags(tile.Path) & 0x200) != 0) SubTiles(files, tile, reskin, Line);
                else if (objs1.Count != 0)
                {
                    var active = reskin is { Length: > 0 } ? files.ReskinObjects(tile, reskin) ?? objs1 : objs1;
                    for (int i = 0; i < active.Count; i++) Line(active[i], active[i].CellX, active[i].CellY, active[i].Angle);
                }
                for (int i = 0; i < objs2.Count; i++) Line(objs2[i], objs2[i].CellX, objs2[i].CellY, objs2[i].Angle);
            }
    }

    // The record's model as the client holds it (record +0x38, which 0x142047e30 places): the virtual
    // "<.tdt folder>/<name>.ao" when that file exists, else the .ao the record names.
    static string ClientModel(TerrainCache files, TileObject o, string tdt) =>
        !files.AoExists(o.VirtualModel(tdt)) && o.Animation is { } ao && ao.EndsWith(".ao", StringComparison.OrdinalIgnoreCase)
            ? ao : o.VirtualModel(tdt);

    // The tile objects of the types kept; a tile is looked at when it has one of them (has) or an effect.
    static List<PlacedTileObject> Place(TerrainCache files, GenerationResult result, Func<string, bool> keep, Func<TileDef, bool> has,
        Func<TileObject, string, string>? modelOf = null)
    {
        var grid = result.Grid;
        var records = result.Records;
        var placed = new List<PlacedTileObject>();
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                if (grid[x, y] is not { IsOrigin: true } e) continue;
                var tile = e.Tile;
                var objs1 = files.TileObjects(tile);
                var objs2 = files.SecondObjects(tile);
                if (!has(tile))
                {
                    bool any = false;
                    for (int i = 0; i < objs1.Count && !any; i++) if (IsEffect(objs1[i].Type) || keep(objs1[i].Type)) any = true;
                    for (int i = 0; i < objs2.Count && !any; i++) if (IsEffect(objs2[i].Type) || keep(objs2[i].Type)) any = true;
                    if (!any) continue;
                }
                int index = 0;
                for (int k = 0; k < records.Count; k++)
                    if (x >= records[k].X && x < records[k].X + records[k].W && y >= records[k].Y && y < records[k].Y + records[k].H) index = k;
                string? reskin = records.Count != 0 ? records[index].Master.GetValueOrDefault("Reskin") : null;

                void Line(TileObject o, int cellX, int cellY, float angle)
                {
                    if (!keep(o.Type)) return;
                    var (cx, cy) = Orientation.Map(e.Orientation, cellX, cellY, tile.Width * 23, tile.Height * 23);
                    string model = IsEffect(o.Type) && EffectModel(files, o.Type) is { } own ? own : modelOf?.Invoke(o, tile.Path) ?? o.VirtualModel(tile.Path);
                    placed.Add(new PlacedTileObject(o.Type, model, x * 23 + cx, y * 23 + cy,
                        TilePlacement.Angle(e.Orientation, angle), o.Z - e.HeightOffset * 7.8125f, e.Orientation));
                }

                if (objs1.Count != 0 && (files.TileFlags(tile.Path) & 0x200) != 0) SubTiles(files, tile, reskin, Line);
                else if (objs1.Count != 0)
                {
                    var active = reskin is { Length: > 0 } ? files.ReskinObjects(tile, reskin) ?? objs1 : objs1;
                    for (int i = 0; i < active.Count; i++) Line(active[i], active[i].CellX, active[i].CellY, active[i].Angle);
                }
                for (int i = 0; i < objs2.Count; i++) Line(objs2[i], objs2[i].CellX, objs2[i].CellY, objs2[i].Angle);
            }
        return placed;
    }

    // An effect's model is its type's Animated animated_object (the record's virtual .ao is not what the client holds:
    // 1_5_1's slave_crater_v01_01_glowyFX record is crater_glow.ao).
    static string? EffectModel(TerrainCache files, string type) => files.EffectModel(type);

    // As DoodadStage.SubTileDoodads: each sub-tile's mesh objects, turned by the slot's code inside its span.
    static void SubTiles(TerrainCache files, TileDef tile, string? reskin, Action<TileObject, int, int, float> line)
    {
        if (files.Walk(tile.Path) is not { } walkData || walkData.SubTiles.Length < tile.Width * tile.Height) return;
        SubTileWalk Slot(int u, int v) => walkData.SubTiles[v * tile.Width + u];
        for (int v = 0; v < tile.Height; v++)
            for (int u = 0; u < tile.Width; u++)
            {
                var slot = Slot(u, v);
                if ((slot.G & 0xe) != 0) continue;
                if (files.SubTileObjects(tile, slot.Mesh, reskin) is not { } objects) continue;
                int w = 1, h = 1;
                while (u + w < tile.Width && (Slot(u + w, v).G & 2) != 0) w++;
                while (v + h < tile.Height && (Slot(u, v + h).G & 4) != 0) h++;
                int code = slot.Code;
                if ((code & 1) != 0) (w, h) = (h, w);
                var (t0, t1, t2) = TilePlacement.Row(code);
                foreach (var o in objects)
                {
                    Span<float> a = [w * 250 - o.X, o.X, h * 250 - o.Y, o.Y];
                    float px = u * 250f + a[t1 + 2 * t0], py = v * 250f + a[(t0 == 0 ? 2 : 0) + t2];
                    line(o, (int)MathF.Floor(px * 0.092f), (int)MathF.Floor(py * 0.092f), TilePlacement.Angle(code, o.Angle));
                }
            }
    }
}
