using System.Text.RegularExpressions;

namespace GameServer.Data.Terrain.Generation;

/// <summary>What an area transition object of a generated layout is, from the graph node of the room it stands in.</summary>
public enum ExitKind
{
    /// <summary>The node names no exit for it (a sewer grate of a side area that did not roll, an unused transition room's
    /// arch), or the node's exits went to objects nearer their points: not created.</summary>
    Unused,
    /// <summary>"entranceN": the exit to the area's WorldAreas Connections[N − 1]; "entranceNdisabled" is only the
    /// arrival point from there (<see cref="PlacedExit.Enabled"/> false: not created).</summary>
    Entrance,
    /// <summary>"teleportN[-label]": a gate within the area to the slot of "telepadN" (<see cref="PlacedExit.Target"/>);
    /// "teleportNdisabled-…" starts locked in the game (an arena's way in, a shortcut back).</summary>
    Teleport,
    /// <summary>"sidearea[N]": the entrance of the Vaal side area the area rolled, in the room whose node the generator
    /// kept (TileGraphGenerator.SideAreas; the ExtraTerrainFeatures VaalSideArea row's injected room says "sidearea").
    /// It leads to one of the area's WorldAreas VaalArea rows, which no connection names.</summary>
    SideArea,
    /// <summary>"sideentrance": the way out of a Vaal side area, in the room a player arrives in. A side area has no
    /// WorldAreas connection of its own: where it leads is the instance's origin, which the server decides per player
    /// (Modules/Core/Game/World/VaalSideAreas.cs), so the layout only says which object it is.</summary>
    SideAreaReturn,
}

/// <summary>An area transition object of a generated layout with its role: the object, what it is, the description's
/// number N, whether the description is enabled, the teleport's label key ("BrutusAreaName", "%areaname%" for the area's
/// own name) and target cell, the room it stands in and why (for the log).</summary>
public sealed record PlacedExit(PlacedTileObject Object, ExitKind Kind, int Number, bool Enabled, string? Label,
    (int X, int Y)? Target, string? Room, string Why)
{
    /// <summary>The ExtraTerrainFeatures row whose link this gate is (<see cref="AreaExits.Links"/>), or null.</summary>
    public string? Feature { get; init; }
    /// <summary>The WorldAreas row of the sub-area a map-side link gate leads into (e.g. HarvestLeague or an
    /// Expedition subterranean area), so the gate is labelled with that area's name; -1 for every other gate.</summary>
    public int FeatureWorldArea { get; init; } = -1;
    /// <summary>The map-cell footprint <c>(X0, Y0, X1, Y1)</c> of the placed feature room a map-side feature-linked
    /// gate stands in, or null for every other exit.</summary>
    public (int X0, int Y0, int X1, int Y1)? FeatureRoomRect { get; init; }
}

/// <summary>A placed <c>ExtraTerrainFeatures</c> room paired 1-to-1 in layout order with its sub-area record
/// (<c>0x141f3d580</c>); for surface-only features without a sub-area, <see cref="SubArea"/> is null and
/// <see cref="SubAreaWorldArea"/> is -1.</summary>
public sealed record FeatureRoom(string Feature, PlacedRoom Room, int SubAreaWorldArea, DoodadRecord? SubArea)
{
    /// <summary>The placed room's footprint in map cells.</summary>
    public (int X0, int Y0, int X1, int Y1) CellRect =>
        (Room.X * 23, Room.Y * 23, (Room.X + Room.Width) * 23, (Room.Y + Room.Height) * 23);
}

/// <summary>A layout's named entrance point: where "entranceN" (enabled or not) sits, i.e. where a player arriving from
/// Connections[N − 1] belongs. <paramref name="NamedPoint"/> is true when the room authored an explicit entrance point
/// slot (rather than falling back to the transition object or room centre).</summary>
public sealed record EntrancePoint(int Number, bool Enabled, int X, int Y, bool NamedPoint = true);

/// <summary>
/// The area transitions of a generated layout and where each leads, decided by the layout itself
/// (Agents/docs/protocol/08-area-transitions.md §8). Every transition object (a tile's .tmd record or a room's object line
/// whose type has the AreaTransition component) stands in a placed room, and that room's graph node descriptions name its
/// exits: "entranceN" leads to WorldAreas Connections[N − 1] ("…disabled": an arrival point only), "teleportN[-label]"
/// within the area to "telepadN", which may be in another room or the same one.
/// <para>A room places them at its named points ("slots"), in order: the k-th generic "telepad"/"teleport" point holds
/// the k-th lowest "telepadN" left (the arrival), the k-th "entrance" point its k-th enabled "entranceN"; a
/// numbered point ("entrance2", "telepad1") holds its own number. A gate stands beside the arrival from where it leads
/// (only open gates pair within one room). So every arrival is next to the gate back (The Harvest's boss1: "telepad7"
/// "teleport8" "teleport9" "telepad10", point 0 = the arrival from the core and the gate back, point 1 = the gate to
/// boss2 and the arrival from it). Each slot takes the nearest object of the room; an exit without a point of its kind
/// takes a point left over (The Upper Prison's stairs room has an "entrance" point and the node's only exit
/// "teleport1"), else an object left over.</para>
/// <para>The model plays no part, so reskinned tiles (The Cavern of Wrath's corrupted_* records), objects no static file
/// lists (The Submerged Passage's watery_depth_entrance) and one model used for different exits all resolve.</para>
/// </summary>
public static class AreaExits
{
    static readonly Regex EntranceDescription = new(@"^entrance\s*(\d+)(-?disabled)?$", RegexOptions.IgnoreCase);
    static readonly Regex TeleportDescription = new(@"^teleport\s*(\d+)(disabled)?(?:[-=](.*))?$", RegexOptions.IgnoreCase);
    static readonly Regex TelepadDescription = new(@"^telepad\s*(\d+)(?:-.*)?$", RegexOptions.IgnoreCase);
    // The Vaal side area's two node names (TileGraphGenerator.SideAreas; ExtraRoomPool's row says "sidearea"). Only the
    // plain "sideentrance" is a side area's way out: "sideentrance1"/"2" and "sideentrancedisabled" belong to other
    // areas' own rooms (the Abyss depths, the Labyrinth trials, the Sanctum foyer chains) and stay unparsed.
    static readonly Regex SideAreaDescription = new(@"^sidearea\s*(\d*)$", RegexOptions.IgnoreCase);
    static readonly Regex SideEntranceDescription = new(@"^sideentrance$", RegexOptions.IgnoreCase);
    static readonly Regex EntrancePointName = new(@"^entrance(\d*)$", RegexOptions.IgnoreCase);
    static readonly Regex TeleportPointName = new(@"^(?:telepad|teleport)(\d*)$", RegexOptions.IgnoreCase);

    const string WaypointType = "Metadata/MiscellaneousObjects/Waypoint";

    /// <summary>Builds exit transition objects from pre-collected tile transitions (avoids re-scanning the grid).</summary>
    public static List<PlacedTileObject> Objects(TerrainCache files, GenerationResult result, IReadOnlyList<PlacedTileObject> tileTransitions)
    {
        var objects = new List<PlacedTileObject>(tileTransitions.Count);
        for (int i = 0; i < tileTransitions.Count; i++)
        {
            var o = tileTransitions[i];
            if (o.Type != WaypointType && !AreaObjects.IsEffect(o.Type)) objects.Add(o);
        }
        HashSet<PlacedRoom>? isolatedRooms = null;
        foreach (var record in result.Records)
            if (record.FeatureRow is IncursionPastGeneration.FeatureRow or AzmeriGeneration.FeatureRow)
                foreach (var room in record.Rooms) (isolatedRooms ??= new(ReferenceEqualityComparer.Instance)).Add(room);
        foreach (var o in AreaObjects.RoomObjects(result, t => t != WaypointType && files.IsTransitionType(t)))
            if (isolatedRooms is null || o.SourceRoom is null || !isolatedRooms.Contains(o.SourceRoom))
                objects.Add(o);
        return objects;
    }

    /// <summary>The transition objects of a generated layout (no waypoints, no effects): the tiles' records
    /// (<see cref="AreaObjects.Transitions"/>) and the rooms' object lines of a transition type.</summary>
    public static List<PlacedTileObject> Objects(TerrainCache files, GenerationResult result) =>
        Objects(files, result, AreaObjects.Transitions(files, result));

    /// <summary>Each transition object of the layout with its role, and where each "entranceN" is (<see cref="Entrances"/>).
    /// <paramref name="usable"/>: whether a player can walk up to an object at a cell (a walkable cell in reach).</summary>
    public static (List<PlacedExit> Exits, List<EntrancePoint> Entrances) Resolve(TerrainCache files, GenerationResult result,
        Func<int, int, bool>? usable = null) => Resolve(files, result.Records, Objects(files, result), usable);

    /// <summary><see cref="Resolve(TerrainCache, GenerationResult, Func{int, int, bool}?)"/> for a layout's subgraph records
    /// and transition objects, with the ExtraTerrainFeatures "link" rooms paired (<see cref="Links"/>).</summary>
    public static (List<PlacedExit> Exits, List<EntrancePoint> Entrances) Resolve(TerrainCache files, IReadOnlyList<DoodadRecord> records,
        IReadOnlyList<PlacedTileObject> objects, Func<int, int, bool>? usable = null)
    {
        var exitRecords = records.Any(r => r.FeatureRow is IncursionPastGeneration.FeatureRow or AzmeriGeneration.FeatureRow)
            ? records.Where(r => r.FeatureRow is not (IncursionPastGeneration.FeatureRow or AzmeriGeneration.FeatureRow)).ToList() : records;
        var links = Links(exitRecords);
        var rooms = Rooms(files, exitRecords.SelectMany(r => r.Rooms), links);
        return (Resolve(rooms, objects, usable), Entrances(rooms, objects, usable));
    }

    /// <summary>Every placed <c>ExtraTerrainFeatures</c> room across <paramref name="records"/>, paired 1-to-1 in layout
    /// order with its matching secondary sub-area record (<c>0x141f3d580</c>).</summary>
    public static List<FeatureRoom> FeatureRooms(IReadOnlyList<DoodadRecord> records)
    {
        var subAreas = new Dictionary<string, Queue<DoodadRecord>>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (record.FeatureRow is not { } row || record.FeatureWorldArea < 0) continue;
            if (!subAreas.TryGetValue(row, out var q)) subAreas[row] = q = [];
            q.Enqueue(record);
        }
        var result = new List<FeatureRoom>();
        foreach (var record in records)
            foreach (var room in record.Rooms)
            {
                if (room.Feature is not { } row) continue;
                var sub = subAreas.TryGetValue(row, out var q) && q.Count > 0 ? q.Dequeue() : null;
                result.Add(new FeatureRoom(row, room, sub?.FeatureWorldArea ?? -1, sub));
            }
        return result;
    }

    /// <summary>The first number of the gates <see cref="Links"/> makes up: above any the 3.29 graphs use (22 at most).</summary>
    public const int LinkNumbers = 900;

    /// <summary>Pairs placed <c>ExtraTerrainFeatures</c> rooms and graph <c>subarea=</c> rooms 1-to-1 in layout order
    /// with the sub-area records they added (<c>0x141f3d580</c>).
    /// <para>Pass 1: rows whose descriptions (+0x29) say <c>"link"</c> (HarvestEncounter, BetrayalLaboratory,
    /// SynthesisEncounter, the Sanctum rows, BrequelSkyHiveEncounter) pair with the <c>"link"</c> rooms of the
    /// matching secondary records, preserving each secondary record's distinct <see cref="DoodadRecord.FeatureWorldArea"/>.</para>
    /// <para>Pass 2: graph nodes with <c>"subarea=&lt;tag&gt;"</c> and <c>"link"</c> pair with the matching secondary
    /// record's <c>"link"</c> room.</para>
    /// <para>Pass 3: secondary feature records without <c>"link"</c> rooms (such as Expedition Logbook subterranean
    /// chambers, caves, and boss arenas) pair their entry room 1-to-1 in layout order with the surface rooms placed for
    /// the same <see cref="DoodadRecord.FeatureRow"/>, marking the map-side gate <c>disabled</c> so the area's module
    /// controls unlocking while carrying each pair's distinct <see cref="DoodadRecord.FeatureWorldArea"/>.</para></summary>
    internal static LinkRooms Links(IReadOnlyList<DoodadRecord> records)
    {
        var extra = new Dictionary<PlacedRoom, (string[] Descriptions, string? Row, int Into)>(ReferenceEqualityComparer.Instance);
        var unpaired = new HashSet<PlacedRoom>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<PlacedRoom>(ReferenceEqualityComparer.Instance);
        static string? LinkLabel(IReadOnlyList<string> d)
        {
            foreach (string s in d)
            {
                if (s.Equals("link", StringComparison.OrdinalIgnoreCase)) return "";
                if (s.Length > 5 && s.StartsWith("link-", StringComparison.OrdinalIgnoreCase)) return s[5..];
            }
            return null;
        }
        static string TeleportDesc(int number, string label, bool disabled)
        {
            string head = disabled ? $"teleport{number}disabled" : $"teleport{number}";
            return label.Length > 0 ? $"{head}-{label}" : head;
        }
        static string? SubAreaTagOf(IReadOnlyList<string> d)
        {
            foreach (string s in d)
                if (s.Length > 8 && s.StartsWith("subarea=", StringComparison.OrdinalIgnoreCase))
                    return s[8..];
            return null;
        }
        static PlacedRoom? SubAreaEntryRoom(DoodadRecord record) =>
            record.Rooms.FirstOrDefault(r => r.Feature is null && r.Room.Tag.Equals("entrance", StringComparison.OrdinalIgnoreCase))
            ?? record.Rooms.FirstOrDefault(r => r.Feature is null && r.Room.Points.Any(p => TeleportPointName.IsMatch(p.Name)))
            ?? record.Rooms.FirstOrDefault(r => r.Feature is null);
        int k = 0;
        void PairByKey(StringComparer comparer, Action<
            Action<string, PlacedRoom, string>,
            Action<string, PlacedRoom, string, int>> collect, bool exposeFeature, bool disablePoolGate)
        {
            var order = new List<string>();
            var pool = new Dictionary<string, List<(PlacedRoom Room, string Label)>>(comparer);
            var sub = new Dictionary<string, List<(PlacedRoom Room, string Label, int WorldArea)>>(comparer);
            void AddPool(string key, PlacedRoom room, string label)
            {
                if (!seen.Add(room)) return;
                if (!pool.ContainsKey(key) && !sub.ContainsKey(key)) order.Add(key);
                if (!pool.TryGetValue(key, out var list)) pool[key] = list = [];
                list.Add((room, label));
            }
            void AddSub(string key, PlacedRoom room, string label, int worldArea)
            {
                if (!seen.Add(room)) return;
                if (!pool.ContainsKey(key) && !sub.ContainsKey(key)) order.Add(key);
                if (!sub.TryGetValue(key, out var list)) sub[key] = list = [];
                list.Add((room, label, worldArea));
            }
            collect(AddPool, AddSub);
            foreach (var key in order)
            {
                var a = pool.GetValueOrDefault(key) ?? [];
                var b = sub.GetValueOrDefault(key) ?? [];
                int n = Math.Min(a.Count, b.Count);
                for (int i = 0; i < n; i++, k++)
                {
                    int to = LinkNumbers + 2 * k, back = to + 1;
                    extra[a[i].Room] = ([TeleportDesc(to, a[i].Label, disablePoolGate), $"telepad{back}"], exposeFeature ? key : null, b[i].WorldArea);
                    extra[b[i].Room] = ([TeleportDesc(back, b[i].Label, disabled: false), $"telepad{to}"], exposeFeature ? key : null, -1);
                }
                foreach (var item in a.Skip(n)) unpaired.Add(item.Room);
                foreach (var item in b.Skip(n)) unpaired.Add(item.Room);
            }
        }
        PairByKey(StringComparer.Ordinal, (addPool, addSub) =>
        {
            foreach (var record in records)
                foreach (var room in record.Rooms)
                    if (room.Feature is { } row && LinkLabel(room.FeatureDescriptions) is { } label) addPool(row, room, label);
            foreach (var record in records)
                if (record.FeatureRow is { } row)
                    foreach (var room in record.Rooms)
                        if (room.Feature is null && LinkLabel(room.Descriptions) is { } label && SubAreaTagOf(room.Descriptions) is null)
                            addSub(row, room, label, record.FeatureWorldArea);
        }, exposeFeature: true, disablePoolGate: false);
        PairByKey(StringComparer.OrdinalIgnoreCase, (addPool, addSub) =>
        {
            foreach (var record in records)
                foreach (var room in record.Rooms)
                    if (room.Feature is null && LinkLabel(room.Descriptions) is { } label && SubAreaTagOf(room.Descriptions) is { Length: > 0 } tag)
                        addPool(tag, room, label);
            foreach (var record in records)
                if (record.SubAreaTag is { Length: > 0 } tag)
                    foreach (var room in record.Rooms)
                        if (room.Feature is null && LinkLabel(room.Descriptions) is { } label && SubAreaTagOf(room.Descriptions) is null)
                            addSub(tag, room, label, record.SubAreaWorldArea);
        }, exposeFeature: false, disablePoolGate: false);
        // Pass 3: feature sub-areas without "link" descriptions (e.g. Expedition Logbook subterranean entrances).
        // Collect secondary sub-areas first so surface-only features without sub-areas (e.g. shrines, surface bosses)
        // are not marked unpaired.
        var unlinkedFeatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
            if (record.FeatureRow is { } row && row is not (IncursionPastGeneration.FeatureRow or AzmeriGeneration.FeatureRow) && record.FeatureWorldArea >= 0
                && !record.Rooms.Any(r => r.Feature is null && LinkLabel(r.Descriptions) is not null)
                && records.Any(pr => pr.Rooms.Any(r => r.Feature == row && LinkLabel(r.FeatureDescriptions) is null)))
                unlinkedFeatures.Add(row);
        if (unlinkedFeatures.Count > 0)
            PairByKey(StringComparer.Ordinal, (addPool, addSub) =>
            {
                foreach (var record in records)
                    foreach (var room in record.Rooms)
                        if (room.Feature is { } row && unlinkedFeatures.Contains(row) && LinkLabel(room.FeatureDescriptions) is null)
                            addPool(row, room, "");
                foreach (var record in records)
                    if (record.FeatureRow is { } row && unlinkedFeatures.Contains(row) && record.FeatureWorldArea >= 0
                        && !record.Rooms.Any(r => r.Feature is null && LinkLabel(r.Descriptions) is not null)
                        && SubAreaEntryRoom(record) is { } entry)
                        addSub(row, entry, "", record.FeatureWorldArea);
            }, exposeFeature: true, disablePoolGate: true);
        return new(extra, unpaired);
    }

    /// <summary>The paired "link" rooms' added descriptions, row and the sub-area's WorldAreas row the map-side room leads
    /// into (-1 for the sub-area's own room), and the "link" rooms without a partner.</summary>
    internal sealed record LinkRooms(Dictionary<PlacedRoom, (string[] Descriptions, string? Row, int Into)> Extra, HashSet<PlacedRoom> Unpaired);

    /// <summary>Where each "entranceN" of the layout is (its slot, else its room's first usable transition object, else
    /// the room's centre).</summary>
    public static List<EntrancePoint> Entrances(IReadOnlyList<LayoutRoom> rooms, IReadOnlyList<PlacedTileObject> objects) =>
        Entrances(rooms, objects, usable: null);

    /// <inheritdoc cref="Entrances(IReadOnlyList{LayoutRoom}, IReadOnlyList{PlacedTileObject})"/>
    public static List<EntrancePoint> Entrances(IReadOnlyList<LayoutRoom> rooms, IReadOnlyList<PlacedTileObject> objects,
        Func<int, int, bool>? usable)
    {
        var points = new List<EntrancePoint>();
        foreach (var room in rooms)
            foreach (var d in room.Descriptions.Where(d => d.Kind == ExitKind.Entrance))
            {
                var slot = room.SlotOf(d);
                var inRoom = slot is null
                    ? objects.Where(o => room.Contains(o.X, o.Y)).OrderBy(o => usable?.Invoke(o.X, o.Y) != false ? 0 : 1).FirstOrDefault()
                    : null;
                (int X, int Y) at = slot is { } p ? (p.X, p.Y) : inRoom is { } o ? (o.X, o.Y) : room.Centre;
                points.Add(new EntrancePoint(d.Number, d.Enabled, at.X, at.Y, NamedPoint: slot is not null));
            }
        return points;
    }

    /// <summary>The roles of <paramref name="objects"/> in a layout of rooms (<see cref="Rooms"/>).</summary>
    public static List<PlacedExit> Resolve(IReadOnlyList<LayoutRoom> rooms, IReadOnlyList<PlacedTileObject> objects,
        Func<int, int, bool>? usable = null)
    {
        var exits = new List<PlacedExit>();
        var byRoom = new Dictionary<LayoutRoom, List<PlacedTileObject>>();
        // A room whose node names an exit of its own (an entrance, a gate) comes before one that names a Vaal side area
        // link, and that before one that names none (a background fill room): the entrance of a rolled side area belongs
        // to the room that kept it, and never takes an object from a room that names an exit.
        bool NamesExit(LayoutRoom r) => r.Descriptions.Any(d => !d.IsTelepad && d.Kind is not (ExitKind.SideArea or ExitKind.SideAreaReturn));
        bool NamesSideLink(LayoutRoom r) => r.Descriptions.Any(d => d.Kind is ExitKind.SideArea or ExitKind.SideAreaReturn);
        foreach (var o in objects)
        {
            // The room it stands in: if the object was authored by a specific placed room (.arm object line) whose node
            // names an exit, keep it attached to that room even when another room overlaps it (The Twilight Temple's
            // Solaris and Lunaris doors sit at the same cell in overlapping sub-graph rooms). Otherwise, of those whose
            // footprint holds it, pick one whose node names an exit (a background fill room around The Rogue Harbour's
            // rooms names none), the last placed (rooms placed later lie on top). An object a few cells outside such a
            // room, in one that names none, is the exit room's (The Cathedral Rooftop's Kitava ladder, 3 cells off
            // bossentry.arm in a fill room).
            var room = (o.SourceRoom is { } authored
                    ? rooms.FirstOrDefault(r => ReferenceEquals(r.Room, authored) && (NamesExit(r) || NamesSideLink(r)))
                    : null)
                ?? rooms.LastOrDefault(r => r.Contains(o.X, o.Y) && NamesExit(r))
                ?? rooms.LastOrDefault(r => r.Contains(o.X, o.Y, 23) && NamesExit(r))
                ?? rooms.LastOrDefault(r => r.Contains(o.X, o.Y) && NamesSideLink(r))
                ?? rooms.LastOrDefault(r => r.Contains(o.X, o.Y));
            if (room is null) { exits.Add(new PlacedExit(o, ExitKind.Unused, 0, false, null, null, null, "in no placed room")); continue; }
            if (!byRoom.TryGetValue(room, out var list)) byRoom[room] = list = [];
            list.Add(o);
        }
        var roomOf = new Dictionary<PlacedTileObject, LayoutRoom>(ReferenceEqualityComparer.Instance);
        foreach (var (room, list) in byRoom)
        {
            exits.AddRange(Assign(room, list, rooms, usable));
            foreach (var o in list) roomOf[o] = room;
        }
        ArriveByTheGateBack(exits, roomOf, rooms);
        // The objects' order (the client's tile order).
        var order = new Dictionary<PlacedTileObject, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < objects.Count; i++) order.TryAdd(objects[i], i);
        return [.. exits.OrderBy(e => order.GetValueOrDefault(e.Object, int.MaxValue))];
    }

    /// <summary>A named point of a placed room, in the layout's cells.</summary>
    public sealed record RoomPoint(string Name, int X, int Y);

    /// <summary>An exit description of a room's graph node: kind, N, enabled, label; telepads are kind
    /// <see cref="ExitKind.Unused"/> with <see cref="IsTelepad"/>.</summary>
    public sealed record Description(ExitKind Kind, int Number, bool Enabled, string? Label, bool IsTelepad = false);

    /// <summary>A placed room with its named points and its node's exit descriptions, each description with its slot.</summary>
    public sealed class LayoutRoom
    {
        public required PlacedRoom Room { get; init; }
        public required IReadOnlyList<RoomPoint> Points { get; init; }
        public required IReadOnlyList<Description> Descriptions { get; init; }
        /// <summary>An ExtraTerrainFeatures "link" room that found no partner (<see cref="Links"/>).</summary>
        public bool UnpairedLink { get; init; }
        /// <summary>The ExtraTerrainFeatures row of a paired "link" room (<see cref="Links"/>).</summary>
        public string? LinkFeature { get; init; }
        /// <summary>For a paired map-side "link" room, the WorldAreas row of the sub-area its gate leads into; else -1.</summary>
        public int LinkInto { get; init; } = -1;
        readonly Dictionary<Description, RoomPoint> _slots = new(ReferenceEqualityComparer.Instance);

        public string Name => Path.GetFileName(Room.Room.Path);
        public bool Contains(int x, int y, int margin = 0) =>
            x >= Room.X * 23 - margin && y >= Room.Y * 23 - margin && x < (Room.X + Room.Width) * 23 + margin
            && y < (Room.Y + Room.Height) * 23 + margin;
        public (int X, int Y) Centre => (Room.X * 23 + Room.Width * 23 / 2, Room.Y * 23 + Room.Height * 23 / 2);
        public RoomPoint? SlotOf(Description d) => _slots.GetValueOrDefault(d);

        // Slots: numbered points by number; then the generic points of a kind in order (telepads by ascending number;
        // a gate first takes its arrival's slot, else the k-th generic point no gate took; Phase 1 and 2); then points
        // left over, in order.
        int Number(RoomPoint p, Regex r) => r.Match(p.Name).Groups[1].Value is { Length: > 0 } n ? int.Parse(n) : 0;
        List<RoomPoint> EntrancePoints => [.. Points.Where(p => EntrancePointName.IsMatch(p.Name))];
        List<RoomPoint> TeleportPoints => [.. Points.Where(p => TeleportPointName.IsMatch(p.Name))];

        // Phase 1, the room alone: entrances (numbered points by number, then the k-th generic "entrance" point for the
        // k-th enabled one: a disabled one is only an arrival point, The Control Blocks' "entrance2disabled"
        // "entrance1") and telepads (by number, then the k-th generic "telepad"/"teleport" point for the k-th lowest
        // one left).
        internal void PlaceArrivals()
        {
            void Place(IEnumerable<Description> descriptions, List<RoomPoint> points, Regex name)
            {
                var list = descriptions.ToList();
                foreach (var d in list)
                    if (points.FirstOrDefault(p => Number(p, name) == d.Number) is { } numbered) _slots[d] = numbered;
                var generic = points.Where(p => Number(p, name) == 0).ToList();
                int k = 0;
                foreach (var d in list.Where(d => !_slots.ContainsKey(d)))
                    if (k < generic.Count) _slots[d] = generic[k++];
            }
            Place(Descriptions.Where(d => d.Kind == ExitKind.Entrance).OrderBy(d => d.Enabled ? 0 : 1), EntrancePoints, EntrancePointName);
            // Generic "telepad" points go to the telepads by number, not in the graph node's order: The Rotting
            // Core's boss_2.arm ("telepad6" "telepad7" "telepad8" "telepad1": each portal beside its boss's arrival),
            // The Ivory Temple's bossentry.arm ("telepad3" "telepad1": stairs to the arena, garden gate to the
            // passage).
            Place(Descriptions.Where(d => d.IsTelepad).OrderBy(d => d.Number), TeleportPoints, TeleportPointName);
        }

        // Phase 2, with every room's telepads: a gate stands beside the arrival from the place it leads to: "teleportM"
        // takes the slot of this room's "telepadK" whose "teleportK" stands in the room of "telepadM" (K ≠ M). The
        // Cathedral Rooftop's bossentry ("telepad1" "telepad2" "telepad3" "teleport4" "teleport3-ArenaNameKitava"
        // "teleport1-%areaname%" "teleport5-…Ladder"): the arena gate teleport3 is at telepad1's point, its way out
        // teleport1 at telepad3's, the way to the dock teleport4 at telepad2's (the dock's teleport2 lands there). Else a
        // numbered point, else the k-th generic one no gate took; then points left over; a telepad without a point
        // arrives at its room's gate.
        internal void PlaceGates(IReadOnlyList<LayoutRoom> rooms)
        {
            LayoutRoom? RoomOf(Func<Description, bool> which) =>
                rooms.Where(r => r.Descriptions.Any(which)).OrderBy(r => ReferenceEquals(r, this) ? 1 : 0).FirstOrDefault();
            var teleportPoints = TeleportPoints;
            var gates = Descriptions.Where(d => d.Kind == ExitKind.Teleport).ToList();
            var gateTaken = new HashSet<RoomPoint>(ReferenceEqualityComparer.Instance);
            foreach (var g in gates)
            {
                if (teleportPoints.FirstOrDefault(p => Number(p, TeleportPointName) == g.Number) is { } numbered) { _slots[g] = numbered; continue; }
                var target = RoomOf(d => d.IsTelepad && d.Number == g.Number);
                // Within one room only open gates pair: The Pen's entry ("telepad2" "teleport1disabled" "telepad4"
                // "teleport2disabled" "telepad1" "teleport3-Arena" "telepad3" "teleport1-%areaname%"): the arena gate
                // at telepad1, its way back at telepad3; the shut gates take the plain points no gate took.
                bool sameRoom = ReferenceEquals(target, this);
                if (sameRoom && !g.Enabled) continue;
                var arrivals = Descriptions.Where(d => d.IsTelepad && d.Number != g.Number && _slots.ContainsKey(d))
                    .Where(d => target is not null
                        && ReferenceEquals(RoomOf(t => t.Kind == ExitKind.Teleport && t.Number == d.Number), target)
                        && (!sameRoom || Descriptions.Any(t => t.Kind == ExitKind.Teleport && t.Number == d.Number
                            && t.Enabled)))
                    .ToList();
                // For same-room teleports (target == this), only pair by room when there is a single inverse arrival
                // (a 2-gate pair such as Grand Promenade's garden2 or Gardens' boss room); multi-gate rooms (Forking
                // River, Laboratory's boss room, Tukohama's Fortress) would otherwise collapse every gate onto the
                // first telepad slot.
                var arrival = sameRoom
                    ? (arrivals.Count == 1 ? arrivals[0] : null)
                    : arrivals.FirstOrDefault();
                if (arrival is not null) { _slots[g] = _slots[arrival]; gateTaken.Add(_slots[g]); }
            }
            var generic = teleportPoints.Where(p => Number(p, TeleportPointName) == 0).ToList();
            var genericAssigned = new List<Description>();
            RoomPoint? OwnPadSlot(Description g) =>
                Descriptions.FirstOrDefault(d => d.IsTelepad && d.Number == g.Number) is { } own && _slots.TryGetValue(own, out var s) ? s : null;
            foreach (var g in gates.Where(g => !_slots.ContainsKey(g)))
            {
                var ownSlot = OwnPadSlot(g);
                var free = generic.FirstOrDefault(p => !gateTaken.Contains(p) && !ReferenceEquals(p, ownSlot))
                    ?? generic.FirstOrDefault(p => !gateTaken.Contains(p));
                if (free is null) continue;
                _slots[g] = free;
                gateTaken.Add(free);
                // If the last remaining generic point happened to be this gate's own telepad slot, swap with an
                // earlier generic gate whose own telepad isn't at that slot so neither gate loops onto itself.
                if (ReferenceEquals(free, ownSlot))
                {
                    for (int k = genericAssigned.Count - 1; k >= 0; k--)
                    {
                        var prev = genericAssigned[k];
                        var prevSlot = _slots[prev];
                        if (!ReferenceEquals(prevSlot, ownSlot) && !ReferenceEquals(free, OwnPadSlot(prev)))
                        {
                            _slots[g] = prevSlot;
                            _slots[prev] = free;
                            break;
                        }
                    }
                }
                genericAssigned.Add(g);
            }
            var taken = new HashSet<RoomPoint>(_slots.Where(s => !s.Key.IsTelepad).Select(s => s.Value), ReferenceEqualityComparer.Instance);
            var left = EntrancePoints.Concat(teleportPoints).Where(p => !taken.Contains(p)).ToList();
            foreach (var d in Descriptions.Where(d => !_slots.ContainsKey(d) && !d.IsTelepad))
            {
                if (left.Count == 0) break;
                _slots[d] = left[0];
                left.RemoveAt(0);
            }
            foreach (var d in Descriptions.Where(d => d.IsTelepad && !_slots.ContainsKey(d)))
                if (_slots.FirstOrDefault(s => s.Key.Kind == ExitKind.Teleport && s.Key.Number != d.Number).Value is { } gate) _slots[d] = gate;
                else if (Points.FirstOrDefault(p => EntrancePointName.IsMatch(p.Name) || TeleportPointName.IsMatch(p.Name)) is { } any) _slots[d] = any;
        }
    }

    /// <summary>The placed rooms with their points, descriptions and slots.</summary>
    public static List<LayoutRoom> Rooms(TerrainCache files, IEnumerable<PlacedRoom> rooms) => Rooms(files, rooms, null);

    /// <summary><see cref="Rooms(TerrainCache, IEnumerable{PlacedRoom})"/> with descriptions added to some rooms (the
    /// paired "link" rooms' gates) and the "link" rooms left without a partner.</summary>
    static List<LayoutRoom> Rooms(TerrainCache files, IEnumerable<PlacedRoom> rooms, LinkRooms? links)
    {
        var list = rooms.Select(r =>
        {
            (string[] Descriptions, string? Row, int Into)? more = links?.Extra.TryGetValue(r, out var found) == true ? found : null;
            // The Vaal side area's injected room (the ExtraTerrainFeatures row's `vaal_side_area.arm`, placed when the
            // graph has no side area nodes) has no graph node of its own: its "sidearea" is the row's description (+0x29).
            IEnumerable<string> own = r.Feature == ExtraRoomPool.VaalSideAreaRow
                ? r.Descriptions.Concat(r.FeatureDescriptions) : r.Descriptions;
            return new LayoutRoom
            {
                Room = r, Points = Points(files, r),
                Descriptions = Descriptions(more is { } m ? own.Concat(m.Descriptions) : own),
                UnpairedLink = links?.Unpaired.Contains(r) == true,
                LinkFeature = more?.Row,
                LinkInto = more?.Into ?? -1,
            };
        }).ToList();
        foreach (var room in list) room.PlaceArrivals();
        foreach (var room in list) room.PlaceGates(list);
        return list;
    }

    // The room's named points (room cells, turned by its orientation like its doodads, 0x142046fc0) other than spawns
    // (named by a Metadata path), in file order.
    static List<RoomPoint> Points(TerrainCache files, PlacedRoom room)
    {
        var rawPoints = room.Room.PointsLoaded || room.Room.Points.Count > 0
            ? room.Room.Points
            : files.ArmFile(room.Room.Path)?.Points;
        if (rawPoints is not { Count: > 0 }) return [];
        int w = room.Room.Width * 23, h = room.Room.Height * 23;
        var points = new List<RoomPoint>(rawPoints.Count);
        for (int i = 0; i < rawPoints.Count; i++)
        {
            var p = rawPoints[i];
            if (p.Name.Contains('/')) continue;
            var (cx, cy) = Orientation.Map(room.Orientation, (int)p.X, (int)p.Y, w, h);
            points.Add(new RoomPoint(p.Name, room.X * 23 + cx, room.Y * 23 + cy));
        }
        return points;
    }

    static List<Description> Descriptions(IEnumerable<string> descriptions)
    {
        var list = new List<Description>();
        foreach (var d in descriptions)
        {
            if (EntranceDescription.Match(d) is { Success: true } e)
                list.Add(new Description(ExitKind.Entrance, int.Parse(e.Groups[1].Value), !e.Groups[2].Success, null));
            else if (TeleportDescription.Match(d) is { Success: true } t)
                list.Add(new Description(ExitKind.Teleport, int.Parse(t.Groups[1].Value), !t.Groups[2].Success,
                    t.Groups[3].Success && t.Groups[3].Value.Length > 0 ? t.Groups[3].Value : null));
            else if (TelepadDescription.Match(d) is { Success: true } p)
                list.Add(new Description(ExitKind.Unused, int.Parse(p.Groups[1].Value), true, null, IsTelepad: true));
            else if (SideAreaDescription.Match(d) is { Success: true } s)
                list.Add(new Description(ExitKind.SideArea, s.Groups[1].Value is { Length: > 0 } digits ? int.Parse(digits) : 1, true, null));
            else if (SideEntranceDescription.Match(d).Success)
                list.Add(new Description(ExitKind.SideAreaReturn, 0, true, null));
        }
        return list;
    }

    static long Distance(int x, int y, PlacedTileObject o) => (long)(x - o.X) * (x - o.X) + (long)(y - o.Y) * (y - o.Y);

    static IEnumerable<PlacedExit> Assign(LayoutRoom room, List<PlacedTileObject> objects, IReadOnlyList<LayoutRoom> rooms,
        Func<int, int, bool>? usable)
    {
        var exitsOfNode = room.Descriptions.Where(d => !d.IsTelepad).OrderBy(d => d.Enabled || d.Kind == ExitKind.Teleport ? 0 : 1).ToList();
        if (exitsOfNode.Count == 0)
        {
            foreach (var o in objects)
                yield return new PlacedExit(o, ExitKind.Unused, 0, false, null, null, room.Name,
                    room.UnpairedLink ? $"{room.Name}: link without a partner" : $"{room.Name}'s node names no exit");
            yield break;
        }
        // Each exit with a slot takes the nearest object (closest pairs first); exits without one take what is left. An
        // object no player can walk up to comes after every usable one (The Harbour Bridge arena's transition1 door, 44
        // cells from walkable ground; The Lower Prison's ceiling marker). Of gates tied for an object, one leading to
        // another room picks first.
        var pick = new Dictionary<PlacedTileObject, (Description D, string Why)>(ReferenceEqualityComparer.Instance);
        bool Usable(PlacedTileObject o) => usable?.Invoke(o.X, o.Y) != false;
        bool Inward(Description d) => d.Kind == ExitKind.Teleport
            && rooms.Where(r => r.Descriptions.Any(t => t.IsTelepad && t.Number == d.Number)).All(r => ReferenceEquals(r, room));
        var pairs = from d in exitsOfNode
                    let slot = room.SlotOf(d)
                    where slot is not null
                    from o in objects
                    // A node that names an exit and a Vaal side area link (no graph node does today) gives the exit its
                    // object first; the side link takes what is left.
                    orderby d.Kind is ExitKind.SideArea or ExitKind.SideAreaReturn ? 1 : 0, Usable(o) ? 0 : 1, Distance(slot.X, slot.Y, o), Inward(d) ? 1 : 0
                    select (d, o, slot);
        var done = new HashSet<Description>(ReferenceEqualityComparer.Instance);
        foreach (var (d, o, slot) in pairs)
        {
            if (done.Contains(d) || pick.ContainsKey(o)) continue;
            pick[o] = (d, exitsOfNode.Count == 1 ? $"{room.Name}'s only exit" : $"{room.Name}, at point \"{slot.Name}\"");
            done.Add(d);
        }
        foreach (var d in exitsOfNode.Where(d => !done.Contains(d)))
            if (objects.Where(o => !pick.ContainsKey(o)).OrderBy(o => Usable(o) ? 0 : 1).FirstOrDefault() is { } o)
                pick[o] = (d, $"{room.Name}, no point for it");
        foreach (var o in objects)
        {
            if (!pick.TryGetValue(o, out var p))
            {
                yield return new PlacedExit(o, ExitKind.Unused, 0, false, null, null, room.Name, $"{room.Name}'s exits went to objects nearer their points");
                continue;
            }
            var (d, why) = p;
            (int X, int Y)? target = null;
            if (d.Kind == ExitKind.Teleport)
            {
                target = Telepad(rooms, d.Number, room);
                if (target is null) why += $", no telepad{d.Number}";
            }
            bool isLink = d.Kind == ExitKind.Teleport && d.Number >= LinkNumbers;
            yield return new PlacedExit(o, d.Kind, d.Number, d.Enabled, d.Label, target, room.Name, why)
            {
                Feature = isLink ? room.LinkFeature : null,
                FeatureWorldArea = isLink ? room.LinkInto : -1,
                FeatureRoomRect = isLink && room.LinkFeature is not null && room.Room.Feature is not null
                    ? (room.Room.X * 23, room.Room.Y * 23, (room.Room.X + room.Room.Width) * 23, (room.Room.Y + room.Room.Height) * 23)
                    : null,
            };
        }
    }

    // An arrival is next to the gate back: "teleportN" in room S lands in the room R that names "telepadN", beside R's
    // gate (another number's) whose own telepad is in S, at that gate's object. The Hall of Grandmasters' main.arm has
    // eight gates to the arena entrances and eight arrivals from them at "telepad" points that repeat; each arrival is at
    // the door back to its arena. Without such a gate the telepad's slot stays.
    static void ArriveByTheGateBack(List<PlacedExit> exits, Dictionary<PlacedTileObject, LayoutRoom> roomOf, IReadOnlyList<LayoutRoom> rooms)
    {
        LayoutRoom? PadRoom(int n, LayoutRoom from)
        {
            var pads = rooms.Where(r => r.Descriptions.Any(d => d.IsTelepad && d.Number == n)).ToList();
            return pads.FirstOrDefault(r => !ReferenceEquals(r, from)) ?? pads.FirstOrDefault();
        }
        var gates = exits.Where(e => e.Kind == ExitKind.Teleport).ToList();
        for (int i = 0; i < exits.Count; i++)
        {
            var e = exits[i];
            if (e.Kind != ExitKind.Teleport || !roomOf.TryGetValue(e.Object, out var from) || PadRoom(e.Number, from) is not { } to) continue;
            bool sameRoom = ReferenceEquals(to, from);
            var candidates = gates.Where(g => g.Number != e.Number && roomOf.TryGetValue(g.Object, out var r) && ReferenceEquals(r, to)
                && PadRoom(g.Number, to) is { } there && ReferenceEquals(there, from)).ToList();
            // Within one room an open gate's way back is an open gate when there is one: The Pen's entry has two shut
            // gates beside its open pair. Unlike PlaceGates, which pairs only open gates, a gate with only a shut way
            // back keeps it: the Museum's boss room's shut arena door and its open way back land beside each other.
            if (sameRoom && e.Enabled && candidates.Any(g => g.Enabled))
                candidates = candidates.Where(g => g.Enabled).ToList();
            // For same-room teleports (to == from), only snap to the gate back when it is unique (a 2-gate pair);
            // rooms with >2 same-room gates (Forking River, Laboratory's boss room, Tukohama's Fortress) keep each
            // gate's own telepad target.
            var back = sameRoom
                ? (candidates.Count == 1 ? candidates[0] : null)
                : candidates.FirstOrDefault();
            if (back is not null) exits[i] = e with { Target = (back.Object.X, back.Object.Y) };
        }
    }

    // Where "teleportN" takes the player: the slot of "telepadN" (in another room than the gate's when several rooms name
    // it), else that room's centre.
    static (int X, int Y)? Telepad(IReadOnlyList<LayoutRoom> rooms, int n, LayoutRoom from)
    {
        var pads = rooms.SelectMany(r => r.Descriptions.Where(d => d.IsTelepad && d.Number == n).Select(d => (Room: r, D: d))).ToList();
        if (pads.Count == 0) return null;
        var (room, d) = pads.FirstOrDefault(p => !ReferenceEquals(p.Room, from)) is { Room: not null } other ? other : pads[0];
        return room.SlotOf(d) is { } slot ? (slot.X, slot.Y) : room.Centre;
    }
}
