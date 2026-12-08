// usage (from the repository root): dotnet run --project scripts/re/exits -c Release -- [area regex] [--all] [--seeds N]
//   [--seed S]… [--json out.json] [--quiet] [--notes] [--objects] [--quests]
// The offline area transition audit (Agents/docs/protocol/08-area-transitions.md §8). For every campaign area (WorldAreas
// ids "1_…" / "2_…" of acts 1–10 with a topology; --all: every area with one) that the Gateway generates itself
// (ServerLevels, the gate baseline), at seed 1 and N further seeds (default 3, fixed per area), it generates the layout, asks AreaTransitionCatalog for the
// exits exactly as the Gateway does when a player enters (captures off; --quests: with the QuestObjects module's act
// tables registered, as in a league that lists it, so the disabled exits a quest gates are created too) and checks:
//   missing      a node of the layout names "entranceN" (enabled), its room holds a transition object at which no exit
//                was created (by position), and no exit leads to Connections[N-1]
//   misplaced    an exit leads there, but none sits in (or next to) the room of that node
//   unexpected   an exit leads to an area no enabled "entranceN" of the layout names (and not within the area), and
//                the model matching does not lead there either (info unnamed-exit: Delve's mine; info gated: --quests, a
//                disabled entrance a quest gates, its exit in that entrance's room; info quest-exit: --quests, an exit
//                whose tile type a quest rule sends to its own version of an area, On.Exists(…, to:), and the twin it
//                creates: The Control Blocks' way into the burnt Ruined Square)
//   gated-duplicate / gated-misplaced  (--quests) more exits to a quest-gated disabled entrance's area than such
//                entrances, or one not in (or next to) their rooms
//   duplicate    more exits lead to an area than the layout's enabled entrances name it
//   teleport     a node names "teleportN" (enabled) and no in-area exit there takes the player to the "telepadN" node
//   unreachable  an exit (or teleport) the player cannot get to by walking and the layout's in-area exits, starting
//                next to the exit back to Connections[0] (else the largest walkable region); "next to" is the
//                Gateway's walk-up range (PlayerWalk.InWalkUpRange), a gate's arrival AreaLayout.Near's 20 cells
//   arrival-unwalkable / arrival-unreachable  a position the Gateway hands a player who enters (AreaLayout.Arrival: the
//                spawn, the room's authored entrance point, next to the exit back) is not a walkable cell, or is in a
//                region from which no exit or gate of the area can be used
//   gate-landing an intra-area gate would land the player on a cell that is not walkable (Travel.GateArrival)
//   labyrinth    (info) a Labyrinth area is a room of the day's layout and is audited against its connections there
//                (LabyrinthDay.Exits, every entrance created, the model matching not compared), or is not one of the
//                day's rooms and is generated without a node, so without exits
//   no-object    (info) an enabled "entranceN" with no exit there or elsewhere and no object left in its room
//   point-only   (info) the same, while another exit leads there (The Ship Graveyard's intact ship)
//   unnamed      (info) a WorldAreas connection no node of the layout names, enabled or disabled
//   lost         the model matching (08 §7) over the same objects reaches a destination no exit reaches now (info
//                lost-one-way when the layout names it only as a disabled entrance)
//   lost-gate    it had a gate (an exit within the area) where no exit is now, at an object the layout names as a
//                teleport (info not-a-gate otherwise: its pairs of unnamed objects, e.g. a Labyrinth room's two doors)
//   unusable     (info) a gate with no walkable cell in reach whose target is reached anyway
//   orphan-telepad (info) a "telepadN" no node's "teleportN" leads to (a portal the game opens after a fight)
//   dropped      (info) a placed transition object the catalog did not create, with its note
// Exit code 1 when any problem (not info) is found. --json writes every (area, seed) result for comparisons.
using System.Text.Json;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

Console.OutputEncoding = System.Text.Encoding.UTF8;
const int ObjectSize = 5; // the Gateway's AreaTransitionObjectSize
string filter = ".";
int extraSeeds = 3;
var fixedSeeds = new List<uint>();
string? jsonOut = null;
bool quiet = false, all = false, showNotes = false, showObjects = false, quests = false;
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--seeds": extraSeeds = int.Parse(args[++i]); break;
        case "--seed": fixedSeeds.Add(uint.Parse(args[++i])); break;
        case "--json": jsonOut = args[++i]; break;
        case "--quiet": quiet = true; break;
        case "--all": all = true; break;
        case "--notes": showNotes = true; break;
        case "--objects": showObjects = true; break;
        case "--quests": quests = true; break;
        default: filter = args[i]; break;
    }

if (!File.Exists("AGENTS.md") || !GameServer.Core.ClientTables.Has("WorldAreas")) { Console.Error.WriteLine("run from the repository root (needs data/client.db)"); return 2; }
// The world catalogs the Gateway builds before it listens (WorldLoader.Load), in its order: each is null until its loader
// ran (a catalog read before its loader is a null, not a slow first use), so without these the audit reads no atlas and
// no area levels — every exit empty and every area level 1 — and ServerLevels.AreaLevel throws on the null table.
GameServer.Core.ClientTables.LoadAll();
LabyrinthTrials.LoadGameData();
AreaTerrainPlugins.LoadGameData();
ServerLevels.LoadGameData();
QuestObjectTypes.LoadGameData();
AreaTransitionCatalog.LoadGameData();
WaypointCatalog.LoadGameData();
HideoutCatalog.LoadGameData();
AreaPopulation.LoadGameData();
Quests.LoadGameData();
AreaTransitionCatalog.UseCaptures = false;
// The act tables (Modules/Core/World/QuestObjects/Acts/, compiled into this tool: Exits.csproj), found as the module finds
// them, in act order: a quest's gate makes the catalog create an exit the layout disables (AreaTransitionCatalog.Gated: The
// Upper Sceptre of God's way to The Aqueduct).
using var questTables = quests
    ? Quests.Register("QuestObjects", System.Reflection.Assembly.GetExecutingAssembly().GetTypes()
        .Where(t => t.IsSubclassOf(typeof(Quests.Act)) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) is not null)
        .Select(t => (Quests.Act)Activator.CreateInstance(t)!).OrderBy(a => a.Number))
    : null;

// WorldAreas: id, name, act, hash, topologies; connections (by index) from the atlas (the JSON column is broken).
var areas = new List<(string Id, string Name, int Act, ushort Hash)>();
foreach (var r in GameServer.Core.ClientTables.Table("WorldAreas"))
{
    string id = r.Text("Id") ?? "";
    int act = r.Int("Act");
    bool campaign = Regex.IsMatch(id, @"^[12]_\d+_") && act is >= 1 and <= 10;
    if (!(all || campaign) || r.Ints("TopologiesKeys").Length == 0) continue;
    if (!Regex.IsMatch(id, filter)) continue;
    areas.Add((id, r.Text("Name") ?? "", act, (ushort)r.Int("HASH16")));
}
var connections = new Dictionary<string, List<(int Index, string Id, ushort Hash)>>(StringComparer.Ordinal);
var names = new Dictionary<ushort, string>();
var connectionsOf = GameServer.Core.ClientTables.Table("area_transition_connections").By("area");
foreach (var a in GameServer.Core.ClientTables.Table("area_transition_areas"))
{
    string id = a.Text("id")!;
    names[(ushort)a.Int("hash16")] = id;
    connections[id] = [.. connectionsOf[a.Index].Select(x => (x.Int("index"), x.Text("id")!, (ushort)x.Int("hash16")))];
}
string Name(ushort h) => names.GetValueOrDefault(h, $"0x{h:x4}");

var results = new List<AreaResult>();
var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
int checkedLoads = 0, failedLoads = 0, unsupported = 0;
var clock = System.Diagnostics.Stopwatch.StartNew();
foreach (var area in areas)
{
    if (!ServerLevels.IsSupported(area.Id)) { unsupported++; continue; }
    var seeds = new List<uint> { 1 };
    seeds.AddRange(fixedSeeds);
    var rng = new Random(StableHash(area.Id));
    for (int k = 0; k < extraSeeds; k++) seeds.Add((uint)rng.Next(2, int.MaxValue));
    foreach (uint asked in seeds.Distinct())
    {
        uint seed = ServerLevels.PlayableSeed(area.Id, asked);
        var level = ServerLevels.For(area.Id, seed);
        var result = new AreaResult(area.Id, area.Name, area.Act, asked, seed);
        results.Add(result);
        if (level is null)
        {
            failedLoads++;
            result.Problems.Add($"not generated: {ServerLevels.Error(area.Id, seed)?.Split('\n')[0]}");
            Count("not-generated");
            Print(result);
            continue;
        }
        checkedLoads++;
        var notes = new List<string>();
        // As a player whose league runs every registered table sees them: an exit a quest replaced is not there.
        var exits = AreaTransitionCatalog.For(area.Hash, area.Id, seed, notes).Select(e => e.Transition).Where(t => !t.QuestReplaced).ToList();
        // The model matching over the same objects, for the comparison (lost / lost-gate).
        AreaTransitionCatalog.UseLayout = false;
        var matched = AreaTransitionCatalog.For(area.Hash, area.Id, seed, []).Select(e => e.Transition).ToList();
        AreaTransitionCatalog.UseLayout = true;
        Audit(area, level, seed, exits, matched, notes, result);
        Print(result);
        if (showNotes) foreach (var n in notes) Console.WriteLine($"      - {n}");
        if (showObjects)
        {
            foreach (var o in level.Objects) Console.WriteLine($"      object {o.Type} {o.Model} ({o.X}, {o.Y})");
            foreach (var r in level.Records.SelectMany(r => r.Rooms))
                Console.WriteLine($"      room {r.Room.Path} at tile ({r.X}, {r.Y}) {r.Width}x{r.Height} [{string.Join(" ", r.Descriptions)}]");
        }
    }
}

Console.WriteLine();
Console.WriteLine($"{areas.Count} areas ({unsupported} not generated by the Gateway, skipped), {checkedLoads} loads checked, {failedLoads} not generated, {clock.Elapsed.TotalMinutes:0.0} min");
Console.WriteLine($"loads with a problem: {results.Count(r => r.Problems.Count > 0)}; areas with a problem: {results.Where(r => r.Problems.Count > 0).Select(r => r.Area).Distinct().Count()}");
foreach (var (k, v) in counts) Console.WriteLine($"  {k,-14} {v}");
if (jsonOut is not null)
{
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(new { counts, results }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"written {jsonOut}");
}
return results.Any(r => r.Problems.Any(p => !p.StartsWith("not generated"))) ? 1 : 0;

void Count(string kind) => counts[kind] = counts.GetValueOrDefault(kind) + 1;

void Print(AreaResult r)
{
    if (quiet && r.Problems.Count == 0) return;
    Console.WriteLine($"{r.Area} ({r.Name}) seed {r.Seed}{(r.Seed != r.AskedSeed ? $" (for {r.AskedSeed})" : "")}: {r.Exits} exit(s){(r.Problems.Count == 0 ? " ok" : "")}");
    foreach (var p in r.Problems) Console.WriteLine($"    {p}");
    if (!quiet) foreach (var p in r.Info) Console.WriteLine($"    ({p})");
}

void Audit((string Id, string Name, int Act, ushort Hash) area, ServerLevels.Level level, uint seed, List<AreaTransitionObject> exits,
    List<AreaTransitionObject> matched, List<string> notes, AreaResult result)
{
    result.Exits = exits.Count;
    // A room of the day's Labyrinth has no WorldAreas connections of its own: the exits the catalog creates lead to the
    // room's neighbours in the day's layout (LabyrinthDay.Exits, the room's N-th connection being its N-th link), and
    // every entrance, disabled ones included, is created (Izaro's arena's ways out open when he falls). So the day's
    // connections are the ones to audit against, whatever seed the room is generated at.
    bool labyrinth = LabyrinthDay.DifficultyOf(area.Id) is not null;
    List<(int Index, string Id, ushort Hash)>? dayConnections = null;
    if (labyrinth && LabyrinthDay.Exits(area.Id, seed) is { } dayExits)
        dayConnections = [.. dayExits.Where(x => AreaTransitionCatalog.HashOf(x.Area) is not null)
            .Select(x => (x.Index, x.Area, AreaTransitionCatalog.HashOf(x.Area)!.Value))];
    List<(int Index, string Id, ushort Hash)> conns = dayConnections ?? connections.GetValueOrDefault(area.Id) ?? [];
    // A room of the day's layout: its entrances are all created (openDisabled), and the atlas's model matching has no say.
    bool dayLayout = dayConnections is not null;
    var rooms = level.Records.SelectMany(r => r.Rooms).ToList();
    // The layout's descriptions, per room: entranceN[disabled], teleportN[disabled][-label], telepadN.
    var entrances = new List<(int N, bool Enabled, PlacedRoom Room)>();
    var teleports = new List<(int N, bool Enabled, PlacedRoom Room)>();
    var telepads = new List<(int N, PlacedRoom Room)>();
    foreach (var room in rooms)
        foreach (var d in room.Descriptions)
        {
            var m = Regex.Match(d, @"^entrance\s*(\d+)(-?disabled)?$", RegexOptions.IgnoreCase);
            if (m.Success) { entrances.Add((int.Parse(m.Groups[1].Value), !m.Groups[2].Success, room)); continue; }
            m = Regex.Match(d, @"^teleport\s*(\d+)(disabled)?([-=].*)?$", RegexOptions.IgnoreCase);
            if (m.Success) { teleports.Add((int.Parse(m.Groups[1].Value), !m.Groups[2].Success, room)); continue; }
            m = Regex.Match(d, @"^telepad\s*(\d+)(-.*)?$", RegexOptions.IgnoreCase);
            if (m.Success) telepads.Add((int.Parse(m.Groups[1].Value), room));
        }
    bool Near(PlacedRoom room, int x, int y, int margin = 23) =>
        x >= room.X * 23 - margin && y >= room.Y * 23 - margin && x < (room.X + room.Width) * 23 + margin && y < (room.Y + room.Height) * 23 + margin;

    void Problem(string kind, string text) { result.Problems.Add($"{kind}: {text}"); Count(kind); }
    void Info(string kind, string text) { result.Info.Add($"{kind}: {text}"); Count(kind); }

    if (dayLayout)
        Info("labyrinth", $"a room of day {LabyrinthDay.Seed}'s layout: audited against its connections there ({string.Join(", ", conns.Select(c => $"{c.Index} → {c.Id}"))}), not the atlas's, which it has none of");
    else if (labyrinth)
        Info("labyrinth", $"not a room of day {LabyrinthDay.Seed}'s layout: generated without a labyrinth node, so with the atlas's connections ({conns.Count})");

    // Connections the layout names.
    var expected = new Dictionary<ushort, int>();
    foreach (var (n, enabled, room) in entrances)
    {
        var c = conns.FirstOrDefault(c => c.Index == n);
        if (c.Id is null) { Info("no-connection", $"entrance{n} in {Path.GetFileName(room.Room.Path)}, the area has {conns.Count} connection(s)"); continue; }
        // A room of the day's Labyrinth creates its disabled entrances too (the fight shows them when Izaro falls).
        if (!enabled && !dayLayout) continue;
        expected[c.Hash] = expected.GetValueOrDefault(c.Hash) + 1;
        var to = exits.Where(e => e.DestinationHash16 == c.Hash && e.TeleportTo is null).ToList();
        // A transition object placed in the room where no exit was created could have been this one (by position only).
        bool holdsObject = level.Exits.Any(x => Near(room, x.Object.X, x.Object.Y, 0)
            && !exits.Any(e => e.GridX == x.Object.X && e.GridY == x.Object.Y));
        if (to.Count == 0 && !holdsObject) Info("no-object", $"entrance{n} → {c.Id}: {Path.GetFileName(room.Room.Path)} holds no transition object (a quest portal or a one-way arrival)");
        else if (to.Count == 0 && AreaTransitionCatalog.IsDeadEnd(c.Hash)) Info("dead-end", $"entrance{n} → {c.Id}: {c.Id} has no exit of its own (a PvP arena the server does not play), not created");
        else if (to.Count == 0) Problem("missing", $"entrance{n} → {c.Id} ({Path.GetFileName(room.Room.Path)}) has no exit");
        else if (!to.Any(e => Near(room, e.GridX, e.GridY)) && !level.Exits.Any(x => Near(room, x.Object.X, x.Object.Y, 0)))
            Info("point-only", $"entrance{n} → {c.Id}: {Path.GetFileName(room.Room.Path)} holds no transition object; exit(s) there elsewhere");
        else if (!to.Any(e => Near(room, e.GridX, e.GridY))) Problem("misplaced", $"entrance{n} → {c.Id}: exit(s) at {string.Join(", ", to.Select(e => $"({e.GridX}, {e.GridY})"))}, not in {Path.GetFileName(room.Room.Path)} at tile ({room.X}, {room.Y})");
    }
    foreach (var c in conns)
        if (!entrances.Any(e => e.N == c.Index)) Info("unnamed", $"connection {c.Index} {c.Id} is named by no node of this layout");
    foreach (var g in exits.Where(e => e.TeleportTo is null).GroupBy(e => e.DestinationHash16))
    {
        if (g.Key == area.Hash) continue;
        // --quests: an entrance the layout disables that a quest gates is created on purpose (The Library's way into The
        // Archives, the tower top's to The Aqueduct): one exit at most per such entrance, each in (or next to) its room.
        var disabledTo = entrances.Where(e => !e.Enabled && conns.Any(c => c.Hash == g.Key && c.Index == e.N)).ToList();
        if (!expected.ContainsKey(g.Key) && disabledTo.Count > 0 && Quests.FlagToEnter(area.Id, Name(g.Key)) is { } flag)
        {
            if (g.Count() > disabledTo.Count)
                Problem("gated-duplicate", $"{g.Count()} exits to {Name(g.Key)} for {disabledTo.Count} disabled entrance(s) a quest gates: {string.Join(", ", g.Select(e => $"({e.GridX}, {e.GridY})"))}");
            else if (g.FirstOrDefault(e => !disabledTo.Any(d => Near(d.Room, e.GridX, e.GridY))) is { } away)
                Problem("gated-misplaced", $"exit to {Name(g.Key)} at ({away.GridX}, {away.GridY}), not in {string.Join(" or ", disabledTo.Select(d => Path.GetFileName(d.Room.Room.Path)))}");
            else
                Info("gated", $"{g.Count()} exit(s) to {Name(g.Key)} at a disabled entrance ({string.Join(", ", disabledTo.Select(d => Path.GetFileName(d.Room.Room.Path)))}), created because a quest gates it ({flag})");
        }
        // --quests: two exits of one tile record that swap by flag each lead to their own version of the area, and the
        // twin the layout left out is created (AreaTransitionCatalog.QuestExitDestinations).
        else if (!expected.ContainsKey(g.Key) && g.All(e => Quests.ExitTo(e.SourceType) == Name(g.Key)))
            Info("quest-exit", $"{g.Count()} exit(s) to {Name(g.Key)} ({string.Join(", ", g.Select(e => e.SourceType!.Split('/')[^1]).Distinct())}), led there by a quest rule");
        // A rolled Vaal side area (WorldAreas.VaalArea): the catalog creates its entrance from the kept sidearea node,
        // which no entranceN names, and the way back is made per player on entry (VaalSideAreas).
        else if (AreaTransitionCatalog.IsVaalSideArea(g.Key))
            Info("side-area", $"{g.Count()} exit(s) to the Vaal side area {Name(g.Key)} at {string.Join(", ", g.Select(e => $"({e.GridX}, {e.GridY})"))}");
        else if (!dayLayout && !expected.TryGetValue(g.Key, out int want) && matched.Any(m => m.DestinationHash16 == g.Key && m.TeleportTo is null))
            Info("unnamed-exit", $"{g.Count()} exit(s) to {Name(g.Key)}, which no node names; the model matching leads there too");
        else if (!expected.TryGetValue(g.Key, out want)) Problem("unexpected", $"{g.Count()} exit(s) to {Name(g.Key)} at {string.Join(", ", g.Select(e => $"({e.GridX}, {e.GridY})"))}, which no enabled entrance names");
        else if (g.Count() > want) Problem("duplicate", $"{g.Count()} exits to {Name(g.Key)} for {want} entrance(s): {string.Join(", ", g.Select(e => $"({e.GridX}, {e.GridY})"))}");
    }
    // In-area teleports.
    foreach (var (n, enabled, room) in teleports)
    {
        var pads = telepads.Where(t => t.N == n).Select(t => t.Room).ToList();
        if (pads.Count == 0) { Info("no-telepad", $"teleport{n} in {Path.GetFileName(room.Room.Path)} has no telepad{n} node"); continue; }
        var gate = exits.FirstOrDefault(e => e.TeleportTo is { } to && Near(room, e.GridX, e.GridY) && pads.Any(p => Near(p, to.X, to.Y)));
        if (gate is null)
        {
            if (enabled) Problem("teleport", $"teleport{n} ({Path.GetFileName(room.Room.Path)}) → telepad{n} ({Path.GetFileName(pads[0].Room.Path)}) has no gate");
            else Info("teleport-off", $"teleport{n}disabled ({Path.GetFileName(room.Room.Path)}) has no gate");
        }
    }
    foreach (var (n, room) in telepads.Where(p => !teleports.Any(t => t.N == p.N)))
        Info("orphan-telepad", $"telepad{n} in {Path.GetFileName(room.Room.Path)}: no node names teleport{n}");
    foreach (var e in exits.Where(e => e.TeleportTo is { } to && !teleports.Any(t => Near(t.Room, e.GridX, e.GridY))))
        Info("gate", $"in-area gate at ({e.GridX}, {e.GridY}) → ({e.TeleportTo!.Value.X}, {e.TeleportTo!.Value.Y}) in no teleport node");
    foreach (var n in notes.Where(n => n.Contains("not created") || n.Contains("ambiguous") || n.Contains("not in topology")))
        Info("dropped", n);

    // Against the model matching over the same objects: a destination it reaches that no exit reaches now, and a gate of
    // its with no exit near it now. A room of the day's Labyrinth is not compared: the day's layout, not the atlas's
    // topologies, decides where its exits lead.
    if (!dayLayout)
    {
        foreach (var g in matched.Where(e => e.TeleportTo is null && e.DestinationHash16 != area.Hash).GroupBy(e => e.DestinationHash16))
            if (exits.Any(e => e.DestinationHash16 == g.Key && e.TeleportTo is null)) continue;
            // The layout names that connection only as a disabled entrance: an arrival point, no way back (The Sarn Ramparts'
            // "entrance1-disabled" from The Temple of Decay).
            else if (conns.Where(c => c.Hash == g.Key).All(c => entrances.Any(e => e.N == c.Index && !e.Enabled)))
                Info("lost-one-way", $"the model matching led to {Name(g.Key)}; the layout names it only as a disabled entrance");
            else
                Problem("lost", $"the model matching led to {Name(g.Key)} from {string.Join(", ", g.Select(e => $"({e.GridX}, {e.GridY})"))}, no exit does now");
        // Its gates pair two objects no topology names; one the layout names as an entrance or as no exit was no gate.
        foreach (var m in matched.Where(e => e.TeleportTo is not null || e.DestinationHash16 == area.Hash))
            if (!exits.Any(e => Math.Abs(e.GridX - m.GridX) <= 10 && Math.Abs(e.GridY - m.GridY) <= 10))
            {
                var role = level.Exits.FirstOrDefault(x => x.Object.X == m.GridX && x.Object.Y == m.GridY);
                if (role is { Kind: ExitKind.Teleport })
                    Problem("lost-gate", $"the model matching had a gate at ({m.GridX}, {m.GridY}), no exit is there now");
                else
                    Info("not-a-gate", $"the model matching paired ({m.GridX}, {m.GridY}) as a gate; the layout: {role?.Why ?? "no such object"}");
            }
    }

    // Reachability over the walk grid (cells >= 2, 8 neighbours) and the in-area gates.
    var comp = Components(level.Walk, level.Width, level.Height, out int[] sizes);
    // The regions a player can use an object from: walkable cells in the Gateway's walk-up range
    // (PlayerWalk.InWalkUpRange with the area transition's size); a gate's arrival: AreaLayout.Near's rings (up to 20).
    HashSet<int> Around(int x, int y, bool arrival = false)
    {
        var set = new HashSet<int>();
        int r = arrival ? 20 : 2 * ObjectSize + 3;
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
            {
                int cx = x + dx, cy = y + dy;
                if (cx < 0 || cy < 0 || cx >= level.Width || cy >= level.Height) continue;
                if (!arrival && !GameServer.Core.World.PlayerWalk.InWalkUpRange((cx, cy), (x, y), ObjectSize)) continue;
                if (comp[cy * level.Width + cx] is int c and >= 0) set.Add(c);
            }
        return set;
    }
    if (sizes.Length == 0) return;
    var start = new HashSet<int>();
    var back = conns.FirstOrDefault(c => c.Index == 1);
    foreach (var e in exits.Where(e => back.Id is not null && e.DestinationHash16 == back.Hash && e.TeleportTo is null))
        start.UnionWith(Around(e.GridX, e.GridY));
    if (start.Count == 0) start.Add(Array.IndexOf(sizes, sizes.Max()));
    var reach = new HashSet<int>(start);
    for (bool grew = true; grew;)
    {
        grew = false;
        foreach (var e in exits.Where(e => e.TeleportTo is not null))
            if (Around(e.GridX, e.GridY).Overlaps(reach))
                foreach (int c in Around(e.TeleportTo!.Value.X, e.TeleportTo!.Value.Y, arrival: true))
                    grew |= reach.Add(c);
        // Act 9 The Rotting Core (2_9_10_2): defeating The Depraved Trinity in boss_3.arm (telepad15) washes the
        // player onto UnholyTrioLootLocator in weylam.arm (telepad16), where Lilly and the Act 10 exit sit
        // (DepravedTrinity.Landing; no static AreaTransition gate connects boss_3.arm to weylam.arm).
        if (area.Id == "2_9_10_2"
            && telepads.FirstOrDefault(t => t.N == 15) is { Room: not null } trinityPad
            && exits.Any(e => e.TeleportTo is { } to && Near(trinityPad.Room, to.X, to.Y) && Around(to.X, to.Y, arrival: true).Overlaps(reach))
            && level.RoomObjects.FirstOrDefault(o => o.Type == "Metadata/Terrain/Act9/Area10Level2/Objects/UnholyTrioLootLocator") is { } landing)
            foreach (int c in Around(landing.X, landing.Y, arrival: true))
                grew |= reach.Add(c);
    }
    int Nearest(int x, int y)
    {
        for (int r = 0; r < 200; r++)
            for (int dy = -r; dy <= r; dy++)
                foreach (int dx in new[] { -r, r })
                    foreach (var (cx, cy) in new[] { (x + dx, y + dy), (x + dy, y + dx) })
                        if (cx >= 0 && cy >= 0 && cx < level.Width && cy < level.Height && level.Walk[cy * level.Width + cx] >= 2) return r;
        return -1;
    }
    if (Environment.GetEnvironmentVariable("EXITS_WHY") == "1")
        foreach (var e in exits.Where(e => e.TeleportTo is not null))
            Console.WriteLine($"      why: gate ({e.GridX}, {e.GridY}) walkable at {Nearest(e.GridX, e.GridY)}; target {e.TeleportTo} walkable at {Nearest(e.TeleportTo!.Value.X, e.TeleportTo!.Value.Y)}");
    foreach (var e in exits)
        if (Around(e.GridX, e.GridY).Count == 0 && e.TeleportTo is { } to && Around(to.X, to.Y, arrival: true).Overlaps(reach))
            Info("unusable", $"gate at ({e.GridX}, {e.GridY}) has no walkable cell in reach; where it leads is reached anyway");
        else if (!Around(e.GridX, e.GridY).Overlaps(reach) && e.TeleportTo is null && e.Model is null && e.SourceType is null
            && Quests.FlagToEnter(area.Id, Name(e.DestinationHash16)) is { } standInFlag)
            // A point-only exit a quest gates, in a room nothing leads to: it stands in for a transport the game opens by
            // script (The Rotting Core's weylam.arm, whose way out of Act 9 is Lilly's voyage), so no player can walk to
            // it. An exit with an object of its own that cannot be reached is still a problem.
            Info("gated-stand-in", $"exit to {Name(e.DestinationHash16)} at ({e.GridX}, {e.GridY}) is a gated stand-in for a transport ({standInFlag}) and cannot be walked to");
        else if (!Around(e.GridX, e.GridY).Overlaps(reach))
            Problem("unreachable", $"{(e.TeleportTo is null ? "exit to " + Name(e.DestinationHash16) : "gate")} at ({e.GridX}, {e.GridY})");

    var sideReturns = AreaTransitionCatalog.IsVaalSideArea(area.Hash)
        ? level.Exits.Where(e => e.Kind == ExitKind.SideAreaReturn).Select(e => e.Object).ToList()
        : [];
    foreach (var sr in sideReturns)
        if (!Around(sr.X, sr.Y).Overlaps(reach))
            Problem("unreachable", $"side-area return at ({sr.X}, {sr.Y})");
    // Arrival and gate landing: every position the Gateway hands a player (AreaLayout.Arrival, Travel.GateArrival) must
    // be a walkable cell, and from an arrival at least one exit or gate of the area must be usable — one who lands where
    // nothing can be used is bricked. (Not "in the region the audit starts from": that start is a heuristic, and an area
    // whose exits are behind gates or whose hub is sealed would be misread.) The Gateway's own layout for this (area,
    // seed) decides, not a model of it here.
    var stdout = Console.Out;
    var layoutLog = new StringWriter();
    AreaLayout layout;
    try { Console.SetOut(layoutLog); layout = AreaLayouts.For(area.Hash, seed); }
    finally { Console.SetOut(stdout); }
    if (showNotes) foreach (var line in layoutLog.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        Console.WriteLine($"      - {line.TrimEnd()}");
    if (layout.Walkable is not { } walkable) return;
    // What a player standing in a region can walk to and use: its exits and gates, and what those gates lead to.
    bool CanUseAnything((int X, int Y) at)
    {
        if (exits.Count == 0 && sideReturns.Count == 0) return true; // an area with no exit has none to be stranded from
        int region = comp[at.Y * level.Width + at.X];
        if (region < 0) return false;
        var from = new HashSet<int> { region };
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var e in exits.Where(e => e.TeleportTo is not null))
                if (Around(e.GridX, e.GridY).Overlaps(from))
                    foreach (int c in Around(e.TeleportTo!.Value.X, e.TeleportTo!.Value.Y, arrival: true))
                        grew |= from.Add(c);
        }
        return exits.Any(e => Around(e.GridX, e.GridY).Overlaps(from))
            || sideReturns.Any(sr => Around(sr.X, sr.Y).Overlaps(from));
    }
    // The spawn (a login, a town portal, "Resurrect at Checkpoint" without a waypoint) and, for every area a player can
    // come from, the arrival for each entrance the transfer can name (AreaTransitionCatalog.PairedEntrance names one of
    // this area's connections to that area).
    var arrivals = new List<(string What, (int X, int Y) At)> { ("the spawn", layout.Arrival(null)) };
    foreach (ushort from in conns.Select(c => c.Hash).Concat(exits.Where(e => e.TeleportTo is null).Select(e => e.DestinationHash16))
        .Where(h => h != area.Hash).Distinct())
        foreach (int? entrance in new int?[] { null }.Concat(conns.Where(c => c.Hash == from).Select(c => (int?)c.Index)).Distinct())
            arrivals.Add(($"arrival from {Name(from)}{(entrance is int n ? $" by entrance{n}" : "")}", layout.Arrival(from, entrance)));
    foreach (var (what, at) in arrivals.DistinctBy(a => a.At))
        if (!walkable(at.X, at.Y))
            Problem("arrival-unwalkable", $"{what} is at ({at.X}, {at.Y}), which is not a walkable cell");
        else if (!CanUseAnything(at))
            Problem("arrival-unreachable", $"{what} is at ({at.X}, {at.Y}), in a region from which no exit or gate of the area can be used");
    foreach (var e in exits.Where(e => e.TeleportTo is { } pair))
    {
        var pair = e.TeleportTo!.Value;
        var landing = GateLanding(layout, level, e, pair);
        if (!layout.WalkableFor(landing.X, landing.Y, 1))
            Problem("gate-landing", $"gate at ({e.GridX}, {e.GridY}) → ({pair.X}, {pair.Y}) lands on ({landing.X}, {landing.Y}), which is not walkable");
    }

    // Where a player crossing an intra-area gate lands (Travel.GateArrival, Modules/Core/Game/World/Travel.cs, which this
    // tool does not reference): the boss room's centre for 2_7_12_2's arena door, else next to the gate's pair, else the
    // gate's own side.
    static (int X, int Y) GateLanding(AreaLayout layout, ServerLevels.Level level, AreaTransitionObject gate, (int X, int Y) pair)
    {
        if (layout.Id == "2_7_12_2" && gate.SourceType == "Metadata/QuestObjects/BossArenaEntranceTransition"
            && level.Records.SelectMany(r => r.Rooms).LastOrDefault(r =>
                r.Room.Path.EndsWith("/boss.arm", StringComparison.OrdinalIgnoreCase)
                && pair.X >= r.X * 23 && pair.X < (r.X + r.Width) * 23
                && pair.Y >= r.Y * 23 && pair.Y < (r.Y + r.Height) * 23) is { } room)
        {
            var centre = (X: room.X * 23 + room.Width * 23 / 2, Y: room.Y * 23 + room.Height * 23 / 2);
            if (layout.WalkableFor(centre.X, centre.Y, 1)) return centre;
            var near = layout.Near(centre);
            if (near.X >= room.X * 23 && near.X < (room.X + room.Width) * 23
                && near.Y >= room.Y * 23 && near.Y < (room.Y + room.Height) * 23 && layout.WalkableFor(near.X, near.Y, 1)) return near;
        }
        var arrival = layout.Near(pair);
        if (layout.WalkableFor(arrival.X, arrival.Y, 1)) return arrival;
        var own = layout.Near((gate.GridX, gate.GridY));
        return layout.WalkableFor(own.X, own.Y, 1) ? own : (gate.GridX, gate.GridY);
    }
}

static int[] Components(byte[] walk, int w, int h, out int[] sizes)
{
    var comp = new int[w * h];
    Array.Fill(comp, -1);
    var list = new List<int>();
    var queue = new Queue<int>();
    for (int i = 0; i < comp.Length; i++)
    {
        if (walk[i] < 2 || comp[i] >= 0) continue;
        int id = list.Count, size = 0;
        comp[i] = id;
        queue.Enqueue(i);
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            size++;
            int x = at % w, y = at / w;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int n = ny * w + nx;
                    if (walk[n] >= 2 && comp[n] < 0) { comp[n] = id; queue.Enqueue(n); }
                }
        }
        list.Add(size);
    }
    sizes = [.. list];
    return comp;
}

static int StableHash(string s)
{
    unchecked
    {
        int h = 23;
        foreach (char c in s) h = h * 31 + c;
        return h & 0x7fffffff;
    }
}

sealed class AreaResult(string area, string name, int act, uint askedSeed, uint seed)
{
    public string Area { get; } = area;
    public string Name { get; } = name;
    public int Act { get; } = act;
    public uint AskedSeed { get; } = askedSeed;
    public uint Seed { get; } = seed;
    public int Exits { get; set; }
    public List<string> Problems { get; } = [];
    public List<string> Info { get; } = [];
}
