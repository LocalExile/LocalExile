using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Core;

/// <summary>
/// Every area's area transitions: where they are (the client's generated layout, captured per (area, seed) by
/// scripts/walkmaps, or the atlas's static placement for fixed layouts) and where each leads (the atlas: client.db's
/// area_transition_* and area_topolog* tables, from scripts/re/atlas's data/area-transitions.json).
/// Agents/docs/protocol/08-area-transitions.md §5, §6.
/// </summary>
public static class AreaTransitionCatalog
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Atlas = Load();
        AreaActs = LoadAreaActs();
        ClientStrings = LoadClientStrings();
        ObjectTypes = LoadObjectTypes();
        VaalAreas = LoadVaalAreas();
    }

    const string Folder = "data/walkability";
    /// <summary>Server object ids of an area's area transitions: 0x2000, 0x2001, …</summary>
    public const uint FirstId = 0x2000;

    static Dictionary<ushort, AtlasArea>? Atlas = default!;

    /// <summary>The HASH16 of a WorldAreas id or name (case-insensitive, from the atlas), or null.</summary>
    public static ushort? HashOf(string idOrName) =>
        Atlas?.Values.FirstOrDefault(a => a.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase)
            || (a.Name?.Equals(idOrName, StringComparison.OrdinalIgnoreCase) ?? false))?.Hash16;

    /// <summary>The WorldAreas id of an area hash (from the atlas), or null without the atlas.</summary>
    public static string? IdOf(ushort hash) => Atlas?.GetValueOrDefault(hash)?.Id;

    // Repeated area connections are distinct edges: the k-th way out pairs with the k-th way back.
    public static int? PairedEntrance(ushort source, ushort destination, int? entrance)
    {
        var outgoing = Atlas?.GetValueOrDefault(source)?.Connections?.Where(c => c.Hash16 == destination).ToArray() ?? [];
        var incoming = Atlas?.GetValueOrDefault(destination)?.Connections?.Where(c => c.Hash16 == source).ToArray() ?? [];
        if (outgoing.Length < 2 || outgoing.Length != incoming.Length || entrance is null) return null;
        int index = Array.FindIndex(outgoing, c => c.Index == entrance);
        return index < 0 ? null : incoming[index].Index;
    }

    /// <summary>The WorldAreas name of an area hash (from the atlas), or null.</summary>
    public static string? NameOf(ushort hash) => Atlas?.GetValueOrDefault(hash)?.Name;

    /// <summary>Every area /goto finds (<see cref="HashOf"/>): its id and name.</summary>
    public static IEnumerable<(string Id, string? Name)> Areas => Atlas?.Values.Select(a => (a.Id, a.Name)) ?? [];

    /// <summary>The area transitions to create for this (area, seed), with one line per decision for the log.</summary>
    public static (uint Id, AreaTransitionObject Transition)[] For(ushort hash, string id, uint seed, List<string> notes)
    {
        var area = Atlas?.GetValueOrDefault(hash);
        if (area is null)
        {
            notes.Add(Atlas is null ? "no area_transition_areas table in client.db" : $"area 0x{hash:x4} is not in the atlas");
            return [];
        }
        // A layout the Gateway generates itself knows each object's room and graph node: that decides (§8).
        if (UseLayout && ServerLevels.For(id, seed) is { } level)
        {
            var exits = QuestExitDestinations(id, level, FromLayout(area, level, seed, notes), notes);
            AddQuestPortals(exits, id, seed, notes);
            return [.. exits.Select((t, i) => (FirstId + (uint)i, t with { InTown = area.IsTown }))];
        }
        var topologies = area.Topologies ?? [];
        var captured = LoadCapture(id, seed);
        var placed = new List<AreaTransitionObject>();
        if (captured is not null)
        {
            var local = new List<CapturedObject>();
            // The graph variant the client generated: the one whose transition models cover the capture best.
            var best = topologies.MaxBy(t => captured.Count(o => t.Transitions?.Any(x => x.Model == o.Model) == true));
            foreach (var o in captured)
            {
                if (TryDelveEntrance(id, o.Model, out ushort delveDestination))
                {
                    placed.Add(new AreaTransitionObject(o.X, o.Y, delveDestination, o.Model,
                        Rotation: o.Rotation, Height: o.Z));
                    notes.Add($"Delve entrance at ({o.X}, {o.Y}) → {IdOf(delveDestination)}");
                    continue;
                }
                // Delve's entrance and unused elevator are not a boss-arena gate pair.
                if (id is "Delve_Hub" or "Delve_Main") continue;
                var candidates = (best?.Transitions ?? []).Where(x => x.Model == o.Model).ToList();
                var usable = candidates.Where(x => Usable(id, x) && x.DestinationHash16 is not null && !IsDeadEnd(x.DestinationHash16.Value)).ToList();
                var destinations = usable.Select(x => x.DestinationHash16!.Value).Distinct().ToList();
                string what = $"{o.Model?.Split('/')[^1]} at ({o.X}, {o.Y})";
                if (destinations.Count != 1)
                {
                    if (candidates.Count == 0) { local.Add(o); continue; }
                    notes.Add(candidates.Count == 0 ? $"{what}: not in topology {best?.Id}"
                        : destinations.Count == 0 ? $"{what}: {string.Join("/", candidates.Select(x => x.Enabled == false ? "disabled" : x.Status).Distinct())}, not created"
                        : $"{what}: ambiguous ({string.Join(", ", usable.Select(x => x.Destination).Distinct())}), not created");
                    continue;
                }
                var entry = usable[0];
                var type = Resolve(o.ObjectType, what, notes, out var sm);
                placed.Add(new AreaTransitionObject(o.X, o.Y, destinations[0], o.Model, Rotation: o.Rotation, Height: o.Z,
                    Type: type) { SourceType = o.ObjectType, QuestSource = GateSource(id, entry), StateMachine = sm });
                notes.Add($"{what} → {entry.Destination} (captured, topology {best?.Id})");
            }
            // Gates no topology names lead within the area: a map's boss room has a pair (MapBeach2 boss_1.arm: points
            // teleport1-%areaname%, telepad1, teleport2-Arena, telepad2), into the arena and back. Two are paired, each
            // to the other; any other number is left out.
            if (local.Count == 2)
                for (int i = 0; i < 2; i++)
                {
                    var (o, other) = (local[i], local[1 - i]);
                    var localType = Resolve(o.ObjectType, $"{o.Model?.Split('/')[^1]} at ({o.X}, {o.Y})", notes, out var localSm);
                    placed.Add(new AreaTransitionObject(o.X, o.Y, hash, o.Model, Rotation: o.Rotation, Height: o.Z,
                        Type: localType) { TeleportTo = (other.X, other.Y), SourceType = o.ObjectType, StateMachine = localSm });
                    notes.Add($"{o.Model?.Split('/')[^1]} at ({o.X}, {o.Y}): not in topology {best?.Id}, a gate within the area to ({other.X}, {other.Y})");
                }
            else
                foreach (var o in local) notes.Add($"{o.Model?.Split('/')[^1]} at ({o.X}, {o.Y}): not in topology {best?.Id}");
        }
        else
        {
            // Fixed layouts: the atlas computed the placement from the room and tile files.
            var fixedTopology = topologies.FirstOrDefault(t => t.Transitions?.Any(x => x.Grid is not null) == true);
            foreach (var x in fixedTopology?.Transitions ?? [])
            {
                if (x.Grid is not { } g) continue;
                string what = $"{x.Model?.Split('/')[^1]} at ({g.X}, {g.Y})";
                if (!Usable(id, x) || x.DestinationHash16 is null || IsDeadEnd(x.DestinationHash16.Value))
                {
                    notes.Add($"{what}: {(x.Enabled == false ? "disabled" : x.Status)}, not created");
                    continue;
                }
                var type = Resolve(x.ObjectType, what, notes, out var sm);
                placed.Add(new AreaTransitionObject(g.X, g.Y, x.DestinationHash16.Value, x.Model, Rotation: g.Rotation, Height: g.Z,
                    Type: type) { SourceType = x.ObjectType, QuestSource = GateSource(id, x), StateMachine = sm });
                notes.Add($"{what} → {x.Destination} (fixed layout, topology {fixedTopology!.Id})");
            }
            if (fixedTopology is null)
                notes.Add($"no capture {Folder}/{id}_seed{seed}.transitions.json yet (run live.ps1 -Walkmaps)");
        }
        AddQuestPortals(placed, id, seed, notes);
        return [.. placed.Select((t, i) => (FirstId + (uint)i, t with { InTown = area.IsTown }))];
    }

    // Quest portals (Quests.PortalRule): an exit where the object that opens them stands, beside it (Maligaro's portals
    // around the Reverie Device) or on it (Sin's EpiloguePortal is the room object itself), unless the layout made it already.
    static void AddQuestPortals(List<AreaTransitionObject> placed, string id, uint seed, List<string> notes)
    {
        foreach (var rule in Quests.Everything.PointPortals(id))
        {
            if (HashOf(rule.To) is not { } destination || Quests.Everything.SourceOf(rule) is not { } source
                || QuestObjectTypes.Find(rule.Type)?.AnimatedModel is not { Length: > 0 } model) continue;
            foreach (var exit in placed.Where(t => t.DestinationHash16 == destination && t.Model is null && t.TeleportTo is null
                         && t.SourceType is null && t.QuestSource is null).ToArray())
            {
                int index = placed.IndexOf(exit);
                placed[index] = exit with { QuestReplaced = true, QuestSource = source };
                placed.Add(exit with { Model = model, SourceType = rule.Type, QuestSource = source });
            }
        }
        foreach (var portal in Quests.Portals(id))
        {
            if (placed.Any(t => t.SourceType == portal.Type)) continue;
            if (HashOf(portal.To) is not { } to) { notes.Add($"quest portal to {portal.To}: unknown area"); continue; }
            var at = new QuestObjectTypes.AreaPlacements(id, seed, notes).Of(portal.AtObject).FirstOrDefault();
            if (at is null) { notes.Add($"quest portal to {portal.To}: no room or tile places {portal.AtObject}"); continue; }
            bool itself = portal.AtObject == portal.Type;
            // The layout's exit without a model at that entrance's point (FromExits) is this very portal in the game:
            // the quest portal, with its model and its gate, replaces it (one way to Maligaro's Sanctum, not two).
            string? source = Quests.Everything.SourceOf(portal);
            if (ReplacePointExits(placed, to, source) > 0) notes.Add($"quest portal {portal.Type.Split('/')[^1]} replaces the exit without a model to {portal.To}");
            var (x, y) = itself ? (at.X, at.Y)
                : ServerLevels.For(id, seed) is { } level ? PortalCell(level.Walk, level.Width, level.Height, at.X, at.Y, at.Rotation)
                : (at.X + PortalOffset, at.Y);
            var portalType = Resolve(portal.Type, $"{portal.Type.Split('/')[^1]} at {portal.AtObject.Split('/')[^1]}", notes, out var portalSm);
            placed.Add(new AreaTransitionObject(x, y, to, itself ? at.Model : null, Rotation: at.Rotation,
                Type: portalType)
                { SourceType = portal.Type, QuestSource = source, StateMachine = portalSm });
            notes.Add($"quest portal {portal.Type.Split('/')[^1]} at ({x}, {y}) beside {portal.AtObject.Split('/')[^1]} ({at.X}, {at.Y}) → {portal.To}");
        }
    }

    // How far beside the object that opens it a quest portal stands (cells): clear of the Reverie Device's object_size 4.
    const int PortalOffset = 12;

    /// <summary>Where a quest portal beside its object stands (Maligaro's portals beside the Reverie Device): on floor the
    /// player at the object can walk to, <see cref="PortalOffset"/> cells along the object's own +X turned by its rotation,
    /// else the nearest direction round it that has such floor, else a little nearer or farther. The floor reached from the
    /// walkable cells within reach of the object (walk value 2 and up, 8 neighbours, as the exit audit reads it) without
    /// going farther than twice the offset; the cell and its 8 neighbours must all be floor. Without any, +X as before.</summary>
    public static (int X, int Y) PortalCell(byte[] walk, int width, int height, int x, int y, float rotation)
    {
        bool Floor(int cx, int cy) => cx >= 0 && cy >= 0 && cx < width && cy < height && walk[cy * width + cx] >= 2;
        const int Reach = 6, Range = PortalOffset * 2;
        var seen = new HashSet<(int, int)>();
        var queue = new Queue<(int X, int Y)>();
        for (int dy = -Reach; dy <= Reach; dy++)
            for (int dx = -Reach; dx <= Reach; dx++)
                if (dx * dx + dy * dy <= Reach * Reach && Floor(x + dx, y + dy) && seen.Add((x + dx, y + dy))) queue.Enqueue((x + dx, y + dy));
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (Math.Abs(nx - x) <= Range && Math.Abs(ny - y) <= Range && Floor(nx, ny) && seen.Add((nx, ny))) queue.Enqueue((nx, ny));
                }
        }
        bool Clear(int cx, int cy)
        {
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (!Floor(cx + dx, cy + dy)) return false;
            return seen.Contains((cx, cy));
        }
        foreach (int distance in new[] { PortalOffset, PortalOffset - 2, PortalOffset - 4, PortalOffset + 4, PortalOffset + 8 })
            for (int k = 0; k <= 16; k++)
            {
                // 0, +1, −1, +2, −2 … sixteenths of a turn from the object's own direction.
                double angle = rotation + (k % 2 == 1 ? 1 : -1) * ((k + 1) / 2) * Math.PI / 8;
                int cx = x + (int)Math.Round(Math.Cos(angle) * distance), cy = y + (int)Math.Round(Math.Sin(angle) * distance);
                if (Clear(cx, cy)) return (cx, cy);
            }
        return (x + PortalOffset, y);
    }

    /// <summary>Marks the exits without a model or object (<see cref="FromExits"/>: an entrance point no object marks)
    /// that lead to <paramref name="destination"/> as replaced by the quest portal of <paramref name="source"/>'s tables
    /// (they stand only where those do not run); returns how many.</summary>
    public static int ReplacePointExits(List<AreaTransitionObject> placed, ushort destination, string? source)
    {
        int n = 0;
        for (int i = 0; i < placed.Count; i++)
            if (placed[i] is { Model: null, TeleportTo: null, SourceType: null, QuestSource: null } t && t.DestinationHash16 == destination)
            {
                placed[i] = t with { QuestSource = source, QuestReplaced = source is not null };
                n++;
            }
        return n;
    }

    /// <summary>Two exits on one tile record that swap by a quest flag (Quests.ExistsRule with a destination): each leads to
    /// its own version of the area, and the one the layout left out (one object per record) is created beside its twin
    /// (the Control Blocks' ControlBlocksToDestroyedSquare into The Ruined Square after Avarius, the Chamber of Innocence's
    /// InnocenceToDestroyedCourts into The Torched Courts). Only in the destination's act (<see cref="SameAct"/>): Act 10's
    /// burnt Oriath has Act 5's tiles, and The Desecrated Chambers' InnocenceToDestroyedCourts leads to Act 10's own Torched
    /// Courts, as its layout says, not to Act 5's.</summary>
    static List<AreaTransitionObject> QuestExitDestinations(string areaId, ServerLevels.Level level, List<AreaTransitionObject> placed, List<string> notes)
    {
        foreach (var rule in Quests.Everything.ExitRetargets())
        {
            string type = rule.ObjectType, to = rule.To!;
            string? source = Quests.Everything.SourceOf(rule);
            if (HashOf(to) is not { } hash || !SameAct(areaId, to)) continue;
            // The layout's version stays for leagues without the tables; the quest's version leads where the rule says.
            for (int i = 0, n = placed.Count; i < n; i++)
                if (placed[i].SourceType == type && placed[i].QuestSource is null && placed[i].DestinationHash16 != hash)
                {
                    notes.Add($"{type.Split('/')[^1]}: leads to {to} (quest rule) instead of {IdOf(placed[i].DestinationHash16)}");
                    placed.Add(placed[i] with { DestinationHash16 = hash, QuestSource = source });
                    placed[i] = placed[i] with { QuestSource = source, QuestReplaced = source is not null };
                }
            if (placed.Any(t => t.SourceType == type)) continue;
            foreach (var o in level.Objects.Concat(level.TileQuestObjects).Where(o => o.Type == type).DistinctBy(o => (o.X, o.Y)))
            {
                var twinType = Resolve(o.Type, $"{o.Model.Split('/')[^1]} at ({o.X}, {o.Y})", notes, out var twinSm);
                placed.Add(new AreaTransitionObject(o.X, o.Y, hash, o.Model, Rotation: o.Rotation, Height: float.IsNaN(o.Z) ? null : o.Z,
                    Type: twinType) { SourceType = o.Type, QuestSource = source, StateMachine = twinSm });
                notes.Add($"{type.Split('/')[^1]} at ({o.X}, {o.Y}) → {to} (its twin's tile record, quest rule)");
            }
        }
        return placed;
    }

    /// <summary>Whether two areas are of one act (WorldAreas Act). Unknown areas are not: a quest's exit retarget must never
    /// apply to an area whose act the table does not give (without the table, or for a row without an act, Act 10's burnt
    /// Oriath would take Act 5's retargets and lead to Act 5's areas).</summary>
    public static bool SameAct(string a, string b) =>
        AreaActs.TryGetValue(a, out int x) && AreaActs.TryGetValue(b, out int y) && x == y;

    // WorldAreas Id → Act.
    static Dictionary<string, int> AreaActs = default!;

    // WorldAreas HASH16 → the HASH16s of the Vaal side areas its VaalArea column names, and the HASH16s of the rows
    // flagged IsVaalArea (the side areas themselves). A side area has no connection of its own: the way in is the
    // parent's "sideareaN" node (AreaExits.ExitKind.SideArea), the way out is the player's own origin, which the game
    // rules add per player (Modules/Core/Game/World/VaalSideAreas.cs).
    static (Dictionary<ushort, ushort[]> Areas, HashSet<ushort> SideAreas) VaalAreas = default!;

    /// <summary>The Vaal side areas an area's WorldAreas VaalArea column names (their HASH16s), or an empty list.</summary>
    public static IReadOnlyList<ushort> VaalSideAreasOf(ushort area) => VaalAreas.Areas?.GetValueOrDefault(area) ?? [];

    /// <summary>Whether an area is a Vaal side area (WorldAreas IsVaalArea): it has no WorldAreas connections of its own.</summary>
    public static bool IsVaalSideArea(ushort area) => VaalAreas.SideAreas?.Contains(area) == true;

    static (Dictionary<ushort, ushort[]> Areas, HashSet<ushort> SideAreas) LoadVaalAreas()
    {
        var areas = new Dictionary<ushort, ushort[]>();
        var sideAreas = new HashSet<ushort>();
        try
        {
            if (!ClientTables.Has("WorldAreas")) return (areas, sideAreas);
            var rows = ClientTables.Table("WorldAreas").ToArray();
            var hashOf = new Dictionary<int, ushort>();
            foreach (var r in rows)
                if (r.IntOrNull("HASH16") is int h && h > 0) hashOf[r.Index] = (ushort)h;
            foreach (var r in rows)
            {
                if (r.IntOrNull("HASH16") is not int h || h <= 0) continue;
                if (r.BoolOrNull("IsVaalArea") == true) sideAreas.Add((ushort)h);
                // VaalArea holds WorldAreas row keys (_row), like every other reference column.
                ushort[] side = [.. r.Ints("VaalArea").Where(hashOf.ContainsKey).Select(k => hashOf[k]).Distinct()];
                if (side.Length > 0) areas[(ushort)h] = side;
            }
        }
        catch (Exception ex) when (ex is InvalidCastException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            Console.WriteLine($"[gateway] WorldAreas VaalArea: {ex.Message}");
        }
        return (areas, sideAreas);
    }

    static Dictionary<string, int> LoadAreaActs()
    {
        var acts = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            if (!ClientTables.Has("WorldAreas")) return acts;
            foreach (var r in ClientTables.Table("WorldAreas"))
                if (r.Text("Id") is { } id) acts.TryAdd(id, r.Int("Act"));
        }
        catch (Exception ex) when (ex is InvalidCastException or InvalidOperationException or KeyNotFoundException)
        {
            Console.WriteLine($"[gateway] WorldAreas: {ex.Message}");
        }
        return acts;
    }

    /// <summary>The exits of a generated layout (<see cref="ServerLevels.Level.Exits"/>, <c>AreaExits</c>): "entranceN" leads
    /// to the area's Connections[N − 1], "teleportN" within the area to its "telepadN" node; an unused object and a
    /// disabled entrance (an arrival point only, e.g. Lioneye's Watch's Twilight Strand marker) are not created, unless a
    /// quest gates that exit (<see cref="Gated"/>). A
    /// disabled teleport (an arena's way in that the real game unlocks, e.g. the Upper Prison's into Brutus's room) is
    /// created open: the encounters that would unlock it are not modelled.</summary>
    static List<AreaTransitionObject> FromLayout(AtlasArea area, ServerLevels.Level level, uint seed, List<string> notes)
    {
        var labyrinth = LabyrinthConnections(area.Id, seed, notes);
        // Izaro's arena's ways out (boss_portals.arm "entranceNdisabled", "teleportNdisabled") open when he falls: in a room
        // of today's Labyrinth they are created, marked LayoutDisabled, and shown by the fight (IzaroFights.Beaten).
        (int X, int Y)? delveMineFallback = null;
        if (area.Id == "Delve_Main"
            && level.Exits.Any(e => e.Object.Model?.EndsWith("foothills_DelveEntrance01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true)
            && !level.Exits.Any(e => e.Object.Model?.EndsWith("delvemine_areatransition_v01_01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true))
            delveMineFallback = DelveMineStartFallback(level, seed);
        var placed = FromExits(area.Id, area.Hash16, labyrinth ?? area.Connections ?? [], level.Exits, notes, level.Entrances,
            openDisabled: labyrinth is not null, seed: seed, delveMineFallback: delveMineFallback);
        if (area.Id == LabyrinthDay.Plaza) placed.AddRange(LabyrinthEntrances(area.Hash16, level, notes));
        var trialGates = level.RoomObjects.Where(o => o.Type is LabyrinthTrials.MapTrialGate or LabyrinthTrials.MapTrialReturnGate)
            .Where(o => ServerLevels.WithinReach(level.Walk, level.Width, level.Height, o.X, o.Y, 13)).ToArray();
        AddMapTrialTransitions(placed, area.Id, area.Hash16, trialGates, seed);
        return placed;
    }

    internal static void AddMapTrialTransitions(List<AreaTransitionObject> placed, string area, ushort areaHash,
        IReadOnlyList<PlacedTileObject> rooms, uint seed)
    {
        bool inTrial = LabyrinthTrials.For(area) is { } trial && LabyrinthTrials.Tier(trial) == 4;
        if (inTrial)
        {
            foreach (var gate in rooms.Where(o => o.Type is LabyrinthTrials.MapTrialGate or LabyrinthTrials.MapTrialReturnGate)
                         .DistinctBy(o => (o.X, o.Y)))
            {
                placed.RemoveAll(t => t.GridX == gate.X && t.GridY == gate.Y);
                placed.Add(new AreaTransitionObject(gate.X, gate.Y, areaHash, gate.Model, Rotation: gate.Rotation,
                    Height: float.IsNaN(gate.Z) ? null : gate.Z) { SourceType = gate.Type });
            }
            return;
        }

        if (!ServerLevels.IsMapArea(area)) return;
        const string entryRoom = "Metadata/Terrain/Labyrinth/RoomSets/LabyrinthTrial.arm";
        var entrance = rooms.FirstOrDefault(o => o.Type == LabyrinthTrials.MapTrialGate
            && o.SourceRoom?.Room.Path.Equals(entryRoom, StringComparison.OrdinalIgnoreCase) == true);
        if (entrance is null) return;
        var destinations = LabyrinthTrials.Trials.Where(t => LabyrinthTrials.Tier(t) == 4)
            .OrderBy(t => t.Area, StringComparer.Ordinal).Select(t => HashOf(t.Area)).OfType<ushort>().ToArray();
        if (destinations.Length == 0) return;
        var destination = destinations[(int)(seed % (uint)destinations.Length)];
        placed.RemoveAll(t => t.GridX == entrance.X && t.GridY == entrance.Y);
        placed.Add(new AreaTransitionObject(entrance.X, entrance.Y, destination, entrance.Model, Rotation: entrance.Rotation,
            Height: float.IsNaN(entrance.Z) ? null : entrance.Z)
        {
            SourceType = entrance.Type,
            Label = LabelHash("ObjectDisplayTextLabyrinthTrialDoor"),
        });
    }

    /// <summary>The Aspirants' Plaza's way into the Labyrinth: the entrance tile's LabyrinthAreaTransition (behind the door
    /// the plaza's device opens). Its graph node calls it "labyrinthentrance3disabled", with no WorldAreas connection.
    /// The module sets the destination on the player's layout when they choose a difficulty. Until then it is the plaza
    /// itself, never a room: a player leaving the first room would else arrive next to it (AreaLayout.Arrival), behind
    /// the shut door (the way in stands seven cells behind it) and hidden; they arrive at the plaza's spawn.</summary>
    static IEnumerable<AreaTransitionObject> LabyrinthEntrances(ushort plaza, ServerLevels.Level level, List<string> notes)
    {
        const string type = LabyrinthDay.Entrance;
        foreach (var o in level.Exits.Select(e => e.Object).Where(o => o.Type == type).DistinctBy(o => (o.X, o.Y)))
        {
            string what = $"{o.Model.Split('/')[^1]} at ({o.X}, {o.Y})";
            notes.Add($"{what}: the way into the Labyrinth chosen at the plaza");
            var labType = Resolve(o.Type, what, notes, out var labSm);
            yield return new AreaTransitionObject(o.X, o.Y, plaza, o.Model, Rotation: o.Rotation, Height: float.IsNaN(o.Z) ? null : o.Z,
                Type: labType) { SourceType = o.Type, StateMachine = labSm };
        }
    }

    /// <summary>A room of today's Labyrinth has no WorldAreas connections: its exits lead to its neighbours in the day's
    /// layout (<see cref="LabyrinthDay.Exits"/>). Null for any other area.</summary>
    static List<AtlasConnection>? LabyrinthConnections(string areaId, uint seed, List<string> notes)
    {
        if (LabyrinthDay.Exits(areaId, seed) is not { } exits) return null;
        var connections = new List<AtlasConnection>();
        foreach (var (index, to) in exits)
            if (HashOf(to) is ushort hash) connections.Add(new(index, to, hash));
            else notes.Add($"labyrinth exit {index} → {to}: not in the atlas");
        notes.Add($"labyrinth room of day {LabyrinthDay.Seed}: exits {string.Join(", ", connections.Select(c => $"{c.Index} → {c.Id}"))}");
        return connections;
    }

    /// <summary>Connections whose model-less entrance point is only where the player lands: The Slave Pens from The Ascent's
    /// Resonator portal and The Aqueduct from The Upper Sceptre of God's one-way drop (poewiki: "though you cannot travel
    /// back to The Ascent", "though you can not travel back to the Upper Sceptre of God").</summary>
    static readonly HashSet<(string Area, string To)> ArrivalOnly = [("1_5_1", "1_4_7"), ("1_4_1", "1_3_18_2")];

    /// <summary><see cref="FromLayout"/> for an area's id, HASH16, WorldAreas connections and placed exits.
    /// <paramref name="entrances"/> (the layout's entrance points): an enabled "entranceN" that got no object, to an area
    /// no other exit leads to, is an exit without a model at its point. In the game that is a portal or an NPC's boat
    /// that appears there (The Harvest's way to Highgate after Malachai, Weylam's boat at The Beacon and the Brine King's
    /// Reef), or a town's exit no tile marks (Karui Shores' camp.arm "entrance1" to Oriath, as the atlas's point-only
    /// exits); a quest gate on the destination still applies (Quests.FlagToEnter). Not for <see cref="ArrivalOnly"/>.</summary>
    public static List<AreaTransitionObject> FromExits(string areaId, ushort areaHash, IReadOnlyList<AtlasConnection> connections,
        IReadOnlyList<PlacedExit> exits, List<string> notes, IReadOnlyList<EntrancePoint>? entrances = null, bool openDisabled = false) =>
        FromExits(areaId, areaHash, connections, exits, notes, entrances, openDisabled, seed: 0);

    public static List<AreaTransitionObject> FromExits(string areaId, ushort areaHash, IReadOnlyList<AtlasConnection> connections,
        IReadOnlyList<PlacedExit> exits, List<string> notes, IReadOnlyList<EntrancePoint>? entrances, bool openDisabled, uint seed) =>
        FromExits(areaId, areaHash, connections, exits, notes, entrances, openDisabled, seed, delveMineFallback: null);

    public static List<AreaTransitionObject> FromExits(string areaId, ushort areaHash, IReadOnlyList<AtlasConnection> connections,
        IReadOnlyList<PlacedExit> exits, List<string> notes, IReadOnlyList<EntrancePoint>? entrances, bool openDisabled, uint seed,
        (int X, int Y)? delveMineFallback)
    {
        var placed = new List<AreaTransitionObject>();
        PlacedExit? delveHubGate = areaId == "Delve_Main"
            ? exits.FirstOrDefault(e => e.Object.Model?.EndsWith("foothills_DelveEntrance01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true) : null;
        PlacedExit? delveMineGate = areaId == "Delve_Main"
            ? exits.FirstOrDefault(e => e.Object.Model?.EndsWith("delvemine_areatransition_v01_01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true) : null;
        // A route-generated Delve_Main window has no MineEntrance cell, so it has no mine-side gate. Keep the hub
        // gate paired with the current start room instead of dropping both ends of the sub-area link.
        foreach (var e in exits)
        {
            var o = e.Object;
            string what = $"{o.Model.Split('/')[^1]} at ({o.X}, {o.Y})";
            float? height = float.IsNaN(o.Z) ? null : o.Z;
            // Delve_Main keeps Hub as sub-area 1: the hub/mine gates are paired local teleports in the same instance.
            bool isHubGate = areaId == "Delve_Main" && o.Model?.EndsWith("foothills_DelveEntrance01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true;
            bool isMineGate = areaId == "Delve_Main" && o.Model?.EndsWith("delvemine_areatransition_v01_01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true;
            if (isHubGate || isMineGate)
            {
                var counterpart = isHubGate ? delveMineGate : delveHubGate;
                var pair = counterpart is not null ? (counterpart.Object.X, counterpart.Object.Y)
                    : isHubGate && delveMineFallback is { } fallback ? fallback : ((int X, int Y)?)null;
                if (pair is not { } target)
                {
                    notes.Add($"{what}: paired Delve gate has no counterpart, not created");
                    continue;
                }
                var pairType = Resolve(o.Type, what, notes, out var pairSm);
                placed.Add(new AreaTransitionObject(o.X, o.Y, areaHash, o.Model, Rotation: o.Rotation, Height: height,
                    Type: pairType)
                {
                    TeleportTo = target, Kind = 1, SourceType = o.Type,
                    LayoutDisabled = !e.Enabled, StateMachine = pairSm,
                });
                notes.Add(counterpart is null
                    ? $"{what}: Delve local teleport to current mine start at ({target.X}, {target.Y})"
                    : $"{what}: Delve local teleport to paired gate at ({target.X}, {target.Y})");
                continue;
            }
            // Delve's mine entrance and exit lead to areas no graph node names (Delve_Hub's hub.arm names no exit).
            if (TryDelveEntrance(areaId, o.Model, out ushort delveDestination))
            {
                placed.Add(new AreaTransitionObject(o.X, o.Y, delveDestination, o.Model, Rotation: o.Rotation, Height: height));
                notes.Add($"Delve entrance at ({o.X}, {o.Y}) → {IdOf(delveDestination)}");
                continue;
            }
            switch (e.Kind)
            {
                // A disabled entrance a quest gates is the game's scripted exit: created, and shown by the quest's flag.
                case ExitKind.Entrance when !e.Enabled && !openDisabled && !(connections.FirstOrDefault(c => c.Index == e.Number) is { } gated
                        && Gated(areaId, gated.Id, e.Number)):
                    notes.Add($"{what}: entrance{e.Number}disabled ({e.Why}), an arrival point only, not created");
                    break;
                case ExitKind.Entrance:
                    if (connections.FirstOrDefault(c => c.Index == e.Number) is not { } to)
                    {
                        notes.Add($"{what}: entrance{e.Number} ({e.Why}), but the area has {connections.Count} connection(s), not created");
                        break;
                    }
                    if (IsDeadEnd(to.Hash16))
                    {
                        notes.Add($"{what}: entrance{e.Number} leads to {to.Id}, which has no exit of its own, not created");
                        break;
                    }
                    var entranceType = Resolve(o.Type, what, notes, out var entranceSm);
                    placed.Add(new AreaTransitionObject(o.X, o.Y, to.Hash16, o.Model, Rotation: o.Rotation, Height: height,
                        Type: entranceType)
                    {
                        SourceType = o.Type, QuestSource = e.Enabled || openDisabled ? null : GateSourceOf(areaId, to.Id, e.Number),
                        LayoutDisabled = !e.Enabled && openDisabled, Entrance = e.Number, StateMachine = entranceSm,
                    });
                    notes.Add($"{what} → {to.Id} (entrance{e.Number}{(e.Enabled ? "" : openDisabled ? "disabled, shown once Izaro's trial is won" : "disabled, gated by a quest")}, {e.Why})");
                    break;
                case ExitKind.Teleport when e.Target is { } target:
                    // A Teleport (type 1) labelled with its ClientStrings key; "%areaname%" (or no key) shows the area's name.
                    // A map-side gate into an ExtraTerrainFeatures sub-area names that sub-area's world area (the Sacred
                    // Grove's HarvestLeague), so the client labels it with that area's name; the gate stays within the area.
                    var teleportType = Resolve(o.Type, what, notes, out var teleportSm);
                    placed.Add(new AreaTransitionObject(o.X, o.Y, SubAreaHash(e.FeatureWorldArea) ?? areaHash,
                        string.IsNullOrEmpty(o.Model) ? null : o.Model, Rotation: o.Rotation, Height: height,
                        Type: teleportType)
                        { TeleportTo = target, Kind = 1, Label = LabelHash(e.Label ?? StairsLabel(o.Model)), SourceType = o.Type, LayoutDisabled = !e.Enabled, Feature = e.Feature, StateMachine = teleportSm });
                    notes.Add($"{what}: teleport{e.Number}{(e.Enabled ? "" : "disabled")}{(e.Label is null ? "" : "-" + e.Label)} to ({target.X}, {target.Y}) within the area ({e.Why})");
                    placed[^1] = placed[^1] with { TeleportNumber = e.Number };
                    break;
                case ExitKind.Teleport:
                    notes.Add($"{what}: teleport{e.Number} ({e.Why}), not created");
                    break;
                // The entrance of the Vaal side area the layout rolled: it leads to one of the area's WorldAreas VaalArea
                // rows, which no connection names. The pick is the layout's (by its seed), so everyone in the instance sees
                // the same side area; the way back is each player's own origin (Modules/Core/Game/World/VaalSideAreas.cs).
                case ExitKind.SideArea:
                    var sideAreas = VaalSideAreasOf(areaHash);
                    if (sideAreas.Count == 0)
                    {
                        notes.Add($"{what}: sidearea{e.Number} ({e.Why}), but the area names no VaalArea row, not created");
                        break;
                    }
                    ushort sideArea = sideAreas[(int)(seed % (uint)sideAreas.Count)];
                    var sideType = Resolve(o.Type, what, notes, out var sideSm);
                    placed.Add(new AreaTransitionObject(o.X, o.Y, sideArea, o.Model, Rotation: o.Rotation, Height: height,
                        Type: sideType) { SourceType = o.Type, Kind = 2, StateMachine = sideSm });
                    notes.Add($"{what} → {IdOf(sideArea)} (sidearea{e.Number}, {e.Why})");
                    break;
                // A side area's own way out: where it leads is the instance the player came from, so it is created for
                // each player who enters, not in the shared layout.
                case ExitKind.SideAreaReturn:
                    notes.Add($"{what}: the side area's way out ({e.Why}), created for each player who enters");
                    break;
                default:
                    notes.Add($"{what}: {e.Why}, not created");
                    break;
            }
        }
        if (areaId == "Delve_Main" && delveHubGate is not null && delveMineGate is null && delveMineFallback is { } mine
            && placed.FirstOrDefault(t => t.Model?.EndsWith("foothills_DelveEntrance01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true) is { } hubGate)
        {
            const string mineModel = "Metadata/Terrain/Mountain/Mines/Features/Delve/delvemine_areatransition_v01_01_area_transition.ao";
            placed.Add(new AreaTransitionObject(mine.X, mine.Y, areaHash, mineModel, Type: AreaTransitionObject.MetadataPath)
            {
                TeleportTo = (hubGate.GridX, hubGate.GridY), Kind = 1,
                SourceType = AreaTransitionObject.MetadataPath,
            });
            notes.Add($"{mineModel.Split('/')[^1]} at ({mine.X}, {mine.Y}): synthetic mine-side pair to hub gate at ({hubGate.GridX}, {hubGate.GridY})");
        }
        foreach (var p in entrances ?? [])
        {
            if (!p.Enabled || connections.FirstOrDefault(c => c.Index == p.Number) is not { } to || IsDeadEnd(to.Hash16)) continue;
            if (ArrivalOnly.Contains((areaId, to.Id)))
            {
                notes.Add($"entrance{p.Number} → {to.Id} at its point ({p.X}, {p.Y}): an arrival point only, no way back");
                continue;
            }
            if (exits.Any(e => e.Kind == ExitKind.Entrance && e.Enabled && e.Number == p.Number)) continue;
            if (placed.Any(t => t.DestinationHash16 == to.Hash16 && t.TeleportTo is null)) continue;
            placed.Add(new AreaTransitionObject(p.X, p.Y, to.Hash16) { Entrance = p.Number });
            notes.Add($"entrance{p.Number} → {to.Id} at its point ({p.X}, {p.Y}): no object of its own, an exit without a model");
        }
        return placed;
    }

    // The HASH16 of a WorldAreas row, or null for -1 or an unknown row.
    static ushort? SubAreaHash(int row) => row < 0 ? null
        : ClientTables.TableOrEmpty("WorldAreas").FirstOrDefault(r => r.Index == row) is { } area && area.Int("HASH16") is var h and > 0
            ? (ushort)h : null;

    /// <summary>The ClientStrings HASH32 of a gate's label key (the ClientStrings client table), null for "%areaname%",
    /// an unknown key or without the table.</summary>
    // A teleport whose room line names no label shows the area's name; a staircase within the area (The Ancient Pyramid's
    // dungeon_stairs_up/down) is "Stairs" (ClientStrings Stairs), as the Sanctum's own stairs are.
    static string? StairsLabel(string? model) =>
        model is not null && model.Split('/')[^1].Contains("stairs", StringComparison.OrdinalIgnoreCase) ? "Stairs" : null;

    public static uint? LabelHash(string? key) => key is null or "%areaname%" ? null : ClientStrings?.GetValueOrDefault(key);

    static Dictionary<string, uint>? ClientStrings = default!;

    static Dictionary<string, uint>? LoadClientStrings()
    {
        if (!ClientTables.Has("ClientStrings")) return null;
        try
        {
            var doc = ClientTables.Table("ClientStrings");
            var map = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var r in doc)
                if (r.Text("Id") is { } id && r.LongOrNull("HASH32") is long h && h is >= 0 and <= uint.MaxValue && (uint)h is var hash)
                    map.TryAdd(id, hash);
            return map;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Where a player arriving from <paramref name="from"/> belongs in a generated layout: the named point of the
    /// "entranceN" (enabled or not) whose connection is that area, e.g. The Coast's authored entrance slot or The
    /// Submerged Passage's Depths return (entrance4disabled) for a player coming up from The Flooded Depths.</summary>
    public static (int X, int Y, bool NamedPoint)? EntrancePoint(ushort hash, IReadOnlyList<EntrancePoint> entrances,
        ushort from, int? entrance = null)
    {
        if (entrance is int n && entrances.FirstOrDefault(p => p.Number == n) is { } exact)
            return (exact.X, exact.Y, exact.NamedPoint);
        if (Atlas?.GetValueOrDefault(hash)?.Connections is not { } connections) return null;
        var numbers = connections.Where(c => c.Hash16 == from).Select(c => c.Index).ToHashSet();
        return entrances.Where(p => numbers.Contains(p.Number))
            .OrderBy(p => p.NamedPoint ? 0 : 1)
            .ThenBy(p => p.Enabled ? 1 : 0)
            .Select(p => ((int, int, bool)?)(p.X, p.Y, p.NamedPoint))
            .FirstOrDefault();
    }

    /// <summary>Route-generated Delve_Main windows have no feature-1 MineEntrance room, so their first cell has no
    /// <c>delvemine_areatransition</c> object. Find the start room's DelveNode in the start terrain cell and return a
    /// nearby floor cell for a synthetic mine-side gate paired with the hub's <c>foothills_DelveEntrance01</c>.</summary>
    static (int X, int Y)? DelveMineStartFallback(ServerLevels.Level level, uint seed)
    {
        (int X, int Y)? node = null;
        if (ServerLevels.DelveTerrain(seed) is { } terrain && DelveStartAnchor(terrain) is { } cell)
            node = level.RoomObjects
                .Where(o => o.Type.Contains("DelveNode", StringComparison.Ordinal))
                .Where(o => o.X >= cell.X && o.X < cell.X + 575 && o.Y >= cell.Y && o.Y < cell.Y + 575)
                .Select(o => ((int X, int Y)?)(o.X, o.Y)).FirstOrDefault();
        node ??= level.RoomObjects.Where(o => o.Type.Contains("DelveNode", StringComparison.Ordinal))
            .Select(o => ((int X, int Y)?)(o.X, o.Y)).FirstOrDefault();
        if (node is not { } n) return null;
        int preferredY = n.Y + 30;
        if (WalkableCell(level, n.X, preferredY)) return (n.X, preferredY);
        for (int r = 1; r <= 40; r++)
            for (int dy = -r; dy <= r; dy++)
                foreach (int dx in new[] { -r, r })
                {
                    if (WalkableCell(level, n.X + dx, preferredY + dy)) return (n.X + dx, preferredY + dy);
                    if (WalkableCell(level, n.X + dy, preferredY + dx)) return (n.X + dy, preferredY + dx);
                }
        return (n.X, n.Y);
    }

    static bool WalkableCell(ServerLevels.Level level, int x, int y) =>
        x >= 0 && y >= 0 && x < level.Width && y < level.Height && level.Walk[y * level.Width + x] >= 2;

    static (int X, int Y)? DelveStartAnchor(byte[] terrain)
    {
        if (!DelveGeneration.TryParseHeader(terrain, out _, out _, out int w, out int h, out int cellsOffset)) return null;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int at = cellsOffset + (y * w + x) * 5;
                bool start = (terrain[at + 4] & 1) != 0 || terrain[at] == 1;
                if (System.Numerics.BitOperations.PopCount((uint)(terrain[at + 1] >> 4)) == 1 && start)
                    return ((4 + x * 25) * 23, (4 + (h - y - 1) * 25) * 23);
            }
        return null;
    }

    /// <summary>Legacy captured-layout mapping for Delve_Hub (and captured Delve_Main fallback). Generated Delve_Main
    /// layouts pair both gates locally in <see cref="FromExits"/> before reaching this path.</summary>
    public static bool TryDelveEntrance(string area, string? model, out ushort destination)
    {
        destination = 0;
        destination = area switch
        {
            "Delve_Hub" when model?.EndsWith("DelveEntrance01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true
                => InstanceDelve.MineArea,
            "Delve_Main" when model?.EndsWith("delvemine_areatransition_v01_01_area_transition.ao", StringComparison.OrdinalIgnoreCase) == true
                => StashCatalog.DelveHub,
            _ => (ushort)0,
        };
        return destination != 0;
    }

    static bool UnregisteredTransitionMarker(string type) =>
        type.StartsWith("Metadata/MiscellaneousObjects/AreaTransitionMapMarker", StringComparison.Ordinal);

    /// <summary>The object type to create a tile object with. Types that extend
    /// AreaTransition with more components or layout marker subtypes that are not registered in the client's
    /// GameObjectTypeRegister (such as AreaTransitionMapMarker) are created as a plain AreaTransition (same model,
    /// place and destination): live 2026-10-18, The Mud Flats' Metadata/QuestObjects/WaterCave/WaterCaveAreaTransition
    /// (adds Transitionable) is read with only AreaTransition's components, so a Transitionable byte in the blob became
    /// the task count (Buffer Underflow), and without it the component kept state 0 and its post-create event crashed the
    /// client (0x141df0e19, as for monsters sent state 0). How the real server sets that state is open (08 §5).</summary>
    static string Resolve(string? type, string what, List<string> notes, out StateMachineData? stateMachine)
    {
        stateMachine = null;
        if (type is null or AreaTransitionObject.MetadataPath) return AreaTransitionObject.MetadataPath;
        if (UnregisteredTransitionMarker(type))
        {
            notes.Add($"{what}: {type} is a layout marker not registered by the client, created as a plain AreaTransition");
            return AreaTransitionObject.MetadataPath;
        }
        if (ObjectTypes?.GetValueOrDefault(type) is not { Components: not null } info)
        {
            notes.Add($"{what}: {type} is not in the object_types table, created as a plain AreaTransition");
            return AreaTransitionObject.MetadataPath;
        }
        if (!AreaTransitionObject.CanSerialize(info.Components))
        {
            var extra = info.Components.Where(c => c != "BaseEvents").Except(AreaTransitionObject.ComponentOrder).ToList();
            notes.Add($"{what}: {type} adds {string.Join(", ", extra)}, created as a plain AreaTransition");
            return AreaTransitionObject.MetadataPath;
        }
        if (info.Components.Contains("StateMachine"))
            stateMachine = info.StateMachine ?? new StateMachineData([], 0);
        return type;
    }

    // The object_types table (scripts/re/ot_components.py --all --json): each type's components and StateMachine defaults.
    static Dictionary<string, (List<string> Components, StateMachineData? StateMachine)>? ObjectTypes = default!;

    static Dictionary<string, (List<string> Components, StateMachineData? StateMachine)>? LoadObjectTypes()
    {
        if (!ClientTables.Has("object_types")) return null;
        var shared = global::ObjectTypes.SharedStates();
        return global::ObjectTypes.All().ToDictionary(
            t => t.Type,
            t => (global::ObjectTypes.Components(t.Row).ToList(), global::ObjectTypes.StateMachine(t.Row, shared)));
    }

    /// <summary>Whether an exit the atlas lists is created: a disabled one (its room point is named "…disabled": the game
    /// enables it by script) only when a quest gates that very exit (<see cref="Gated"/>).</summary>
    static bool Usable(string id, AtlasTransition x) => x.Enabled != false || x.Destination is { } to && Gated(id, to);

    /// <summary>Whether an area is a dead end the server does not play: no connection of its own leads anywhere. Both Sarn
    /// Encampments' gates lead into the Sarn Arena (ffa1_1 from The Sarn Encampment of Act 3, ffa3_1 from Act 8's), which
    /// nothing leads out of and which the game opens for its PvP modes: an exit into it would strand the player in an area
    /// with no exit and no waypoint (a town portal or a relog is the only way out). A Labyrinth room has no WorldAreas
    /// connections of its own either (the day's layout gives them, <see cref="LabyrinthConnections"/>), so it is not one.</summary>
    public static bool IsDeadEnd(ushort destination)
    {
        if (Atlas?.GetValueOrDefault(destination) is not { } area || area.IsTown) return false;
        if (area.Connections is { Count: > 0 }) return false;
        // A Vaal side area has no connection of its own either, and its way out leads to the instance the player came
        // from, which the game rules create for each player who enters (Modules/Core/Game/World/VaalSideAreas.cs).
        if (IsVaalSideArea(destination)) return false;
        return LabyrinthDay.DifficultyOf(area.Id) is null;
    }

    /// <summary>Whether a quest gates the exit from one area to the other (<see cref="Quests.FlagToEnter"/>): such an exit is
    /// created even where the layout disables it, and shown only once the character has the flag (an exit the game
    /// enables by script when a quest's boss dies).</summary>
    static bool Gated(string fromArea, string toArea) => Quests.ExitOf(fromArea, toArea) is not null;

    static bool Gated(string fromArea, string toArea, int entrance) => Quests.ExitOf(fromArea, toArea, entrance) is not null;

    // The module whose quest gate created a disabled exit (it stands only where those tables run), or null for an enabled one.
    static string? GateSource(string id, AtlasTransition x) => x.Enabled == false && x.Destination is { } to ? GateSourceOf(id, to) : null;

    static string? GateSourceOf(string fromArea, string toArea) =>
        Quests.ExitOf(fromArea, toArea) is { } rule ? Quests.Everything.SourceOf(rule) : null;

    static string? GateSourceOf(string fromArea, string toArea, int entrance) =>
        Quests.ExitOf(fromArea, toArea, entrance) is { } rule ? Quests.Everything.SourceOf(rule) : null;

    /// <summary>Whether a scripts/walkmaps capture is read for an area the Gateway does not generate (on). A generated
    /// layout never reads one (<see cref="For"/>); scripts/re/exits turns captures off so that its comparison with the
    /// model matching (<see cref="UseLayout"/> off) runs on the generated objects too.</summary>
    public static bool UseCaptures { get; set; } = true;

    /// <summary>Whether a generated layout's exits come from its graph nodes (§8, on), or from §7's model matching over
    /// its objects (off: scripts/re/exits compares the two).</summary>
    public static bool UseLayout { get; set; } = true;

    /// <summary>True once scripts/walkmaps saved this layout's tile objects.</summary>
    public static bool Captured(string id, uint seed) => UseCaptures && File.Exists(CaptureFile(id, seed));

    static string CaptureFile(string id, uint seed) => $"{Folder}/{id}_seed{seed}.transitions.json";

    // Quest exits extend AreaTransition under their own name (The Twilight Strand's SouthBeachTownEntrance). A generated
    // layout without any falls back to the atlas's fixed placement; a capture without any has none.
    static List<CapturedObject>? LoadCapture(string id, uint seed) =>
        LoadObjects(id, seed)?.Where(o => o.ObjectType is { } t && IsTransition(t)).ToList() is { } exits
            && (exits.Count > 0 || Captured(id, seed)) ? exits : null;

    // The tile objects of a capture or, without one, of the layout the Gateway generated itself, read the same way.
    static List<CapturedObject>? LoadObjects(string id, uint seed)
    {
        try
        {
            if (!Captured(id, seed))
                return ServerLevels.For(id, seed)?.Objects.Select(o => new CapturedObject(o.Type, o.Model, o.X, o.Y, o.Rotation, o.Z)).ToList();
            return JsonSerializer.Deserialize<CaptureFileData>(File.ReadAllText(CaptureFile(id, seed)), Json)?.Objects;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    static bool IsTransition(string type) =>
        (type.Contains("AreaTransition") || type.EndsWith("TownEntrance")) && !AreaObjects.IsEffect(type);

    /// <summary>Server object ids of an area's transition effects: 0x2f80, 0x2f81, …</summary>
    public const uint FirstEffectId = 0x2f80;

    /// <summary>The AreaTransitionEffects a tile places beside an entrance (Act 5's crater glow and ground shatter in The
    /// Slave Pens), from the capture or the generated layout. Their .ot are <c>server_only</c>: the client draws them
    /// only when the server creates them.</summary>
    public static (uint Id, TransitionEffect Effect)[] Effects(string id, uint seed) =>
        [.. (LoadObjects(id, seed) ?? []).Where(o => o.ObjectType is { } t && AreaObjects.IsEffect(t) && o.Model is not null)
            .Select((o, i) => (FirstEffectId + (uint)i, new TransitionEffect(o.ObjectType!, o.Model!, o.X, o.Y, o.Rotation, o.Z)))];

    static Dictionary<ushort, AtlasArea>? Load()
    {
        if (ClientTables.TableOrNull("area_transition_areas") is not { } rows) return null;
        var connections = ClientTables.TableOrEmpty("area_transition_connections").By("area");
        var topologies = ClientTables.TableOrEmpty("area_topologies").By("area");
        var transitions = ClientTables.TableOrEmpty("area_topology_transitions").By("topology");
        var areas = new Dictionary<ushort, AtlasArea>();
        foreach (var a in rows)
        {
            var area = new AtlasArea(a.Text("id")!, a.TextOrNull("name"), (ushort)a.Int("hash16"),
                [.. topologies[a.Index].Select(t => new AtlasTopology(t.Text("id")!, t.TextOrNull("kind"),
                    [.. transitions[t.Index].Select(x => new AtlasTransition(x.TextOrNull("model"), x.TextOrNull("objectType"),
                        x.BoolOrNull("enabled"), x.TextOrNull("status"), x.TextOrNull("destination"),
                        x.LongOrNull("destinationHash16") is long to ? (ushort)to : null,
                        x.IntOrNull("grid_x") is int gx && x.IntOrNull("grid_y") is int gy
                            ? new AtlasGrid(gx, gy, (float)(x.RealOrNull("grid_rotation") ?? 0), (float?)x.RealOrNull("grid_z")) : null))]))],
                [.. connections[a.Index].Select(c => new AtlasConnection(c.Int("index"), c.Text("id")!, (ushort)c.Int("hash16")))],
                a.BoolOrNull("isTown") ?? false);
            areas.TryAdd(area.Hash16, area);
        }
        Console.WriteLine($"[gateway] atlas: {areas.Count} areas from client.db");
        return areas;
    }

    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    // Only the fields the Gateway uses.
    sealed record AtlasArea(string Id, string? Name, ushort Hash16, List<AtlasTopology>? Topologies, List<AtlasConnection>? Connections,
        bool IsTown = false);
    public sealed record AtlasConnection(int Index, string Id, ushort Hash16);
    sealed record AtlasTopology(string Id, string? Kind, List<AtlasTransition>? Transitions);
    sealed record AtlasTransition(string? Model, string? ObjectType, bool? Enabled, string? Status, string? Destination,
        ushort? DestinationHash16, AtlasGrid? Grid);
    sealed record AtlasGrid(int X, int Y, float Rotation, float? Z);
    sealed record CaptureFileData(List<CapturedObject>? Objects);
    sealed record CapturedObject(string? ObjectType, string? Model, int X, int Y, float Rotation, float? Z);
}

/// <summary>An AreaTransitionEffects object (GlowyFX, SlavePensIntroGround): Positioned, Animated, BaseEvents,
/// Transitionable (<c>num_states 3</c>: 1 hidden or paused at the start, 2 plays, 3 at the animation's end).</summary>
public sealed record TransitionEffect(string Type, string Model, int X, int Y, float Rotation, float? Z)
{
    /// <summary>Created at its end state: the crater as it stands after the arrival's animation. Whether the real server
    /// plays state 2 on the first arrival is not captured.</summary>
    public const byte State = 3;

    /// <summary>The 0x2bb blob: Positioned (the record's height), Animated (the type's model), Transitionable (u8 state),
    /// tasks; BaseEvents writes nothing (as the a1q4 waterfall's).</summary>
    public byte[] Blob()
    {
        var w = new BlobWriter().U8(0).U8(0);
        w.Positioned(X, Y, Rotation, fixedHeight: Z is float h ? BlobWriter.FixedHeight(h) : null);
        w.U8(1).WStr32(Model);
        return w.U8(State).U8(0).ToArray();
    }

    public override string ToString() => $"{Type.Split('/')[^1]} at ({X}, {Y})";
}
