using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using SaveFiles = GameServer.Core.Saves.SaveFiles;

/// <summary>What the Gateway knows about an area's layout: the terrain grid (for movement estimates), where the player
/// appears and the area transitions. Towns are fixed; other areas are generated from the seed, so their walkability only exists as
/// a dump of the client's walkability grid per (area, seed).</summary>
public sealed record AreaLayout(ushort Hash, string Id, int GridW, int GridH, int SpawnX, int SpawnY,
    Func<int, int, bool>? Walkable, (uint Id, AreaTransitionObject Transition)[] AreaTransitions)
{
    /// <summary>The layout's own spawn: an arrival's <c>with { SpawnX = … }</c> copy keeps it (the town portal's anchor).</summary>
    public (int X, int Y) Anchor { get; init; } = (SpawnX, SpawnY);
    public float SpawnRotation { get; init; }
    /// <summary>The area's waypoint (WaypointCatalog), if it has one and its place is known.</summary>
    public WaypointObject? Waypoint { get; init; }
    /// <summary>The area transitions' effects (<see cref="AreaTransitionCatalog.Effects"/>).</summary>
    public (uint Id, TransitionEffect Effect)[] Effects { get; init; } = [];
    public Func<int, int, int, bool>? Clearance { get; init; }

    /// <summary>The walk grid's values (the client's walk layer 0, 0 outside the map): the line a walk-up on layer 0
    /// tests (a Shield Charge's, its action's +0x178 = 0). Null without a walk map.</summary>
    public Func<int, int, int>? Ground { get; init; }

    /// <summary>The client's projectile grid (its walk layer 1: 0 stops projectiles, 1 … 5 a distance from what does;
    /// 0 outside the map), from the capture's <c>.projectile.bin</c> or the generated level: what a walk-up's line to
    /// its target is tested on (<see cref="GameServer.Core.World.ClientPathfinder.InReach"/>). Null without one.</summary>
    public Func<int, int, int>? Sight { get; init; }

    /// <summary>A generated layout's named entrance point for a player arriving from an area
    /// (<see cref="AreaTransitionCatalog.EntrancePoint"/>), preferring the room's authored entrance slot.</summary>
    public Func<ushort, int?, (int X, int Y, bool NamedPoint)?>? EntranceFrom { get; init; }

    readonly short[]? _cellHeights;
    readonly bool _cellHeightsOverridden;

    /// <summary>Every cell's ground height, row by row (GridW × GridH), when the Gateway generated the layout itself
    /// (<see cref="ServerLevels"/>); null for a capture.</summary>
    public short[]? CellHeights
    {
        get => _cellHeightsOverridden ? _cellHeights
            : Level is { } l && (l.DirectHeights is not null || l.HeightMap is not null) ? l.Heights : null;
        init { _cellHeights = value; _cellHeightsOverridden = true; }
    }

    internal short[]? DirectCellHeights => _cellHeights;
    internal bool CellHeightsOverridden => _cellHeightsOverridden;

    /// <summary>The level the Gateway generated this layout from (<see cref="ServerLevels"/>); holding it keeps it
    /// available to the projectile and height lookups for as long as a connection plays the layout.</summary>
    public ServerLevels.Level? Level { get; init; }

    /// <summary>Whether the Gateway generated this layout from the seed (<see cref="ServerLevels"/>).</summary>
    public bool ServerGenerated => _cellHeightsOverridden
        ? _cellHeights is not null
        : Level?.HeightMap is not null || Level?.DirectHeights is not null;

    /// <summary>Generated terrain and static platforms, in height steps (positive up).</summary>
    public int? SurfaceSteps(int x, int y)
    {
        if (GridW <= 0 || GridH <= 0 || (uint)x >= (uint)GridW || (uint)y >= (uint)GridH) return null;
        long idx = (long)y * GridW + x;
        if (_cellHeightsOverridden)
            return _cellHeights is { } oh && (ulong)idx < (ulong)oh.Length ? oh[idx] : null;
        if (Level is { } level && level.Width == GridW && level.Height == GridH)
        {
            if (level.DirectHeights is { } lh) return (ulong)idx < (ulong)lh.Length ? lh[idx] : null;
            if (level.HeightMap is { } hm) return hm.TryAt(x, y);
        }
        return CellHeights is { } h && (ulong)idx < (ulong)h.Length ? h[idx] : null;
    }

    public bool Equals(AreaLayout? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Hash != other.Hash
            || !EqualityComparer<string>.Default.Equals(Id, other.Id)
            || GridW != other.GridW
            || GridH != other.GridH
            || SpawnX != other.SpawnX
            || SpawnY != other.SpawnY
            || !EqualityComparer<Func<int, int, bool>?>.Default.Equals(Walkable, other.Walkable)
            || !ReferenceEquals(AreaTransitions, other.AreaTransitions)
            || Anchor != other.Anchor
            || !EqualityComparer<float>.Default.Equals(SpawnRotation, other.SpawnRotation)
            || !EqualityComparer<WaypointObject?>.Default.Equals(Waypoint, other.Waypoint)
            || !ReferenceEquals(Effects, other.Effects)
            || !EqualityComparer<Func<int, int, int, bool>?>.Default.Equals(Clearance, other.Clearance)
            || !EqualityComparer<Func<int, int, int>?>.Default.Equals(Ground, other.Ground)
            || !EqualityComparer<Func<int, int, int>?>.Default.Equals(Sight, other.Sight)
            || !EqualityComparer<Func<ushort, int?, (int X, int Y, bool NamedPoint)?>?>.Default.Equals(EntranceFrom, other.EntranceFrom)
            || !EqualityComparer<ServerLevels.Level?>.Default.Equals(Level, other.Level))
            return false;
        if (_cellHeightsOverridden == other._cellHeightsOverridden)
            return !_cellHeightsOverridden || ReferenceEquals(_cellHeights, other._cellHeights);
        var ov = _cellHeightsOverridden ? this : other;
        var def = _cellHeightsOverridden ? other : this;
        return !def.ServerGenerated
            ? ov._cellHeights is null
            : ov._cellHeights is not null && ReferenceEquals(ov._cellHeights, def.Level?.DirectHeights);
    }

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Hash);
        hc.Add(Id);
        hc.Add(GridW);
        hc.Add(GridH);
        hc.Add(SpawnX);
        hc.Add(SpawnY);
        hc.Add(Walkable);
        hc.Add(AreaTransitions);
        hc.Add(Anchor);
        hc.Add(SpawnRotation);
        hc.Add(Waypoint);
        hc.Add(Effects);
        hc.Add(Clearance);
        hc.Add(Ground);
        hc.Add(Sight);
        hc.Add(EntranceFrom);
        hc.Add(Level);
        hc.Add(ServerGenerated);
        return hc.ToHashCode();
    }

    /// <summary>The ground height at a cell in world Z (down is positive, matching <see cref="BlobWriter.FixedHeight"/>
    /// and the client's 0x141e38b40 negation of 0x141d88270: −cellHeight × 7.8125), or null without heights or outside the grid.</summary>
    public float? GroundHeight(int x, int y) => -SurfaceSteps(x, y) * 7.8125f;
    public bool WalkableFor(int x, int y, int size) => Clearance?.Invoke(x, y, size)
        ?? (Walkable?.Invoke(x, y) != false);

    /// <summary>Whether a cell lies inside a prepared sub-area (a map's Sacred Grove, an Incursion past room, a Breach
    /// Hive): map population, map content and campaign quest scatter stay out of these rooms, which their own module fills.</summary>
    public bool InFeatureArea(int x, int y)
    {
        if (Level?.FeatureAreas is not { Count: > 0 } areas) return false;
        for (int i = 0; i < areas.Count; i++)
        {
            var a = areas[i];
            if (x >= a.X0 && y >= a.Y0 && x < a.X1 && y < a.Y1) return true;
        }
        return false;
    }

    public string Describe() =>
        $"area {Id} (0x{Hash:x4}) grid {GridW}x{GridH} spawn ({SpawnX}, {SpawnY}), {(Walkable is null ? "no walkability" : "walkability")}{(Sight is null ? "" : ", projectile grid")}, {AreaTransitions.Length} area transition(s)" +
        (Waypoint is { } w ? $", waypoint at ({w.GridX}, {w.GridY})" : "");

    // One-way entries have no exit back to stand next to: the arrival is the layout's named entrance point
    // (08-area-transitions.md §3). Lioneye's Watch from The Twilight Strand: "entrance1" (disabled in beachtown.dgr).
    static readonly Dictionary<(ushort Area, ushort From), (int X, int Y)> OneWayArrivals = new()
    {
        [(AreaLayouts.LioneyesWatch, 0xf00a /* 1_1_1 The Twilight Strand */)] = (123, 308),
    };

    /// <summary>Where a player entering this area appears: the room's authored entrance point for
    /// <paramref name="cameFrom"/> when available, else next to the exit leading back to <paramref name="cameFrom"/>,
    /// else an unslotted entrance fallback, else the spawn (logins, Resurrect in Town, no exit back).</summary>
    public (int X, int Y) Arrival(ushort? cameFrom, int? entrance = null)
    {
        if (cameFrom is not { } from) return (SpawnX, SpawnY);
        if (OneWayArrivals.TryGetValue((Hash, from), out var point)) return Validated(point);
        var authored = EntranceFrom?.Invoke(from, entrance);
        if (authored is { NamedPoint: true } named)
        {
            var pt = (named.X, named.Y);
            bool onTransition = AreaTransitions.Any(t => t.Transition.DestinationHash16 == from && t.Transition.TeleportTo is null
                && Math.Abs(t.Transition.GridX - pt.X) <= 4 && Math.Abs(t.Transition.GridY - pt.Y) <= 4);
            if (!onTransition && (Walkable is null || Walkable(pt.X, pt.Y)))
                return pt;
            var near = Near(pt);
            if (Walkable is null || Walkable(near.X, near.Y))
                return near;
        }
        // The exit back to where the player came from: the paired entrance's when the transfer named one, else any.
        foreach (var (_, t) in AreaTransitions)
            if (t.DestinationHash16 == from && t.TeleportTo is null
                && (entrance is null || t.Entrance == entrance))
            {
                var near = Near((t.GridX, t.GridY));
                if (Walkable is null || Walkable(near.X, near.Y))
                    return near;
            }
        // A paired entrance the layout has no exit and no point for (the destination's own connections do not pair one to
        // one, or its room names no such entrance): any exit back is nearer to where the player came from than the area's
        // spawn is.
        if (entrance is not null)
            foreach (var (_, t) in AreaTransitions)
                if (t.DestinationHash16 == from && t.TeleportTo is null)
                {
                    var near = Near((t.GridX, t.GridY));
                    if (Walkable is null || Walkable(near.X, near.Y))
                        return near;
                }
        if (authored is { } fallback)
        {
            var near = Near((fallback.X, fallback.Y));
            if (Walkable is null || Walkable(near.X, near.Y))
                return near;
        }
        return (SpawnX, SpawnY);
    }

    /// <summary>Where "Resurrect at Checkpoint" revives: next to the area's waypoint once the character has activated it
    /// (waypoints are checkpoints), else where the player entered the area (the spawn, set to the arrival on entry).
    /// The waypoint's cell is only taken when it is walkable: a waypoint with no walkable cell in reach (a room's marker
    /// farther from the floor than the search reaches) would else revive the player inside geometry.</summary>
    public (int X, int Y) Checkpoint(bool waypointActivated)
    {
        if (!waypointActivated || Waypoint is not { } w) return (SpawnX, SpawnY);
        var near = Near((w.GridX, w.GridY));
        return Walkable is null || Walkable(near.X, near.Y) ? near : (SpawnX, SpawnY);
    }

    /// <summary>A walkable cell a few cells from (x, y), nearest first; (x + 8, y) without a walk map.</summary>
    public (int X, int Y) Near((int X, int Y) at)
    {
        if (Walkable is not { } walkable) return (at.X + 8, at.Y);
        for (int r = 6; r <= 20; r++)
            for (int dy = -r; dy <= r; dy++)
                foreach (int dx in new[] { -r, r })
                {
                    if (walkable(at.X + dx, at.Y + dy)) return (at.X + dx, at.Y + dy);
                    // The ring's top and bottom edges: the same offsets with the axes swapped.
                    if (walkable(at.X + dy, at.Y + dx)) return (at.X + dy, at.Y + dx);
                }
        return at;
    }

    /// <summary>The cell itself when it is walkable, else the nearest walkable one within reach; without a walk map the
    /// cell itself. A hardcoded or authored point is never handed out unchecked (<see cref="OneWayArrivals"/>).</summary>
    public (int X, int Y) Validated((int X, int Y) at)
    {
        if (Walkable is not { } walkable || walkable(at.X, at.Y)) return at;
        var near = Near(at);
        return walkable(near.X, near.Y) ? near : (SpawnX, SpawnY);
    }
}

public static class AreaLayouts
{
    public const ushort LioneyesWatch = 0x235c, TheCoast = 0x7ad2;

    /// <summary>The area each transfer's destination ticket left through an exit; the new connection arrives next to the
    /// exit back (<see cref="AreaLayout.Arrival"/>). In memory: a Gateway restart drops the client to the login anyway.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, ushort> CameFrom = new();
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, int> ArrivalEntrances = new();

    // Lioneye's Watch is one room, Metadata/Terrain/Act1/Town/Rooms/beach_town_unique_normal.arm (18 x 30 tiles), placed
    // R270 by Graphs/beachtown.dgr ("default" "entrance2" "entrance1disabled"). Spawn (197, 261): the walkable cell farthest
    // from any edge (Agents/docs/protocol/03 §7).
    // Area transitions come from AreaTransitionCatalog (the atlas, or the client's generated layout captured by
    // scripts/walkmaps). Without the atlas the town still gets its gate to The Coast: the town tile's .tmd record
    // beachencampment_v01_01_area_transition2 as the client places it (grid (388, 231), 3π/2, z −351.04) with its
    // virtual .ao (the arch highlighted on hover). Agents/docs/protocol/08-area-transitions.md §5.
    static readonly (uint Id, AreaTransitionObject Transition)[] TownFallback =
        [(AreaTransitionCatalog.FirstId, new AreaTransitionObject(GridX: 388, GridY: 231, DestinationHash16: TheCoast,
            Model: "Metadata/Terrain/Beach/Town_v2/beachencampment_v01_01_area_transition2.ao",
            Rotation: 3 * MathF.PI / 2, Height: -351.04f) { InTown = true })];

    static readonly Dictionary<ushort, string> Ids = new() { [LioneyesWatch] = "1_1_town", [TheCoast] = "1_1_2" };

    const string Folder = "data/walkability";

    internal static string IdOf(ushort hash) =>
        Ids.GetValueOrDefault(hash) ?? AreaTransitionCatalog.IdOf(hash) ?? HideoutCatalog.ByArea(hash)?.AreaId ?? $"0x{hash:x4}";

    /// <summary>The seed the instance's layout is generated and played at (<see cref="ServerLevels.PlayableSeed"/>).</summary>
    public static uint PlayableSeed(ushort hash, uint seed) => PlayableSeed(hash, seed, 0);

    /// <inheritdoc cref="PlayableSeed(ushort, uint)"/>
    public static uint PlayableSeed(ushort hash, uint seed, int areaLevel) => ServerLevels.PlayableSeed(IdOf(hash), seed, areaLevel);

    /// <inheritdoc cref="PlayableSeed(ushort, uint)"/>
    public static uint PlayableSeed(ushort hash, uint seed, int areaLevel, IReadOnlyDictionary<uint, int>? stats) =>
        ServerLevels.PlayableSeed(IdOf(hash), seed, areaLevel, stats);

    /// <inheritdoc cref="ServerLevels.PlayableSeed(string, uint, int, IReadOnlyDictionary{uint, int}?, int)"/>
    public static uint PlayableSeed(ushort hash, uint seed, int areaLevel, IReadOnlyDictionary<uint, int>? stats, int category) =>
        ServerLevels.PlayableSeed(IdOf(hash), seed, areaLevel, stats, category);

    /// <inheritdoc cref="ServerLevels.PlayableSeed(string, uint, int, IReadOnlyDictionary{uint, int}?, int, IReadOnlyList{ValueTuple{ushort, byte[]}}?)"/>
    public static uint PlayableSeed(ushort hash, uint seed, int areaLevel, IReadOnlyDictionary<uint, int>? stats, int category,
        IReadOnlyList<(ushort Plugin, byte[] State)>? pluginStates) =>
        ServerLevels.PlayableSeed(IdOf(hash), seed, areaLevel, stats, category, pluginStates);

    /// <inheritdoc cref="ServerLevels.PlayableSeed(string, uint, int, IReadOnlyDictionary{uint, int}?, int, IReadOnlyList{ValueTuple{ushort, byte[]}}?, bool)"/>
    public static uint PlayableSeed(ushort hash, uint seed, int areaLevel, IReadOnlyDictionary<uint, int>? stats, int category,
        IReadOnlyList<(ushort Plugin, byte[] State)>? pluginStates, bool hardMode) =>
        ServerLevels.PlayableSeed(IdOf(hash), seed, areaLevel, stats, category, pluginStates, hardMode);

    public static AreaLayout For(ushort hash, uint seed)
    {
        var hideout = HideoutCatalog.ByArea(hash);
        string id = IdOf(hash);
        // A hideout's waypoint is one of its decoration's doodads (21-hideouts.md §2), not a tile object.
        var layout = WithoutWaypoint(hash, id, seed);
        var waypoint = hideout is null ? WaypointCatalog.For(hash, id, seed) : HideoutCatalog.Waypoint(hideout);
        // League hubs whose tiles place no waypoint (the Monastery of the Keepers; the Rogue Harbour when its level was not
        // generated, else its room's Gondolier): one by the arrival,
        // so the player can travel back. Waypoint.ot has no default Animated object and plays
        // "inert" on activation. Use the default waypoint's model (HideoutDoodads row 1383).
        if (waypoint is null && id is WaypointCatalog.HeistHub or WaypointCatalog.ChayulaHub)
            waypoint = new WaypointObject(layout.SpawnX, layout.SpawnY - 12,
                "Metadata/Terrain/Missions/Hideouts/Objects/waypointcore.ao", Active: 1);
        return layout with { Waypoint = waypoint };
    }

    static AreaLayout WithoutWaypoint(ushort hash, string id, uint seed)
    {
        // An area the port reproduces is generated here from the seed; any other needs the client's capture.
        if (ServerLevels.For(id, seed) is { } generated)
        {
            if (generated.WalkGrid is { } walkGrid)
                return WithGrid(hash, id, seed, walkGrid, generated.Start, generated.FeatureAreas, generated.Entrance) with
                {
                    EntranceFrom = (from, entrance) => AreaTransitionCatalog.EntrancePoint(hash, generated.Entrances, from, entrance),
                    Level = generated,
                };
            return WithCells(hash, id, seed, generated.Walk, generated.Width, generated.Height,
                SightOf(generated.Projectile, generated.Width, generated.Height), generated.Start, generated.FeatureAreas, generated.Entrance) with
            {
                CellHeights = generated.Heights,
                EntranceFrom = (from, entrance) => AreaTransitionCatalog.EntrancePoint(hash, generated.Entrances, from, entrance),
                Level = generated,
            };
        }
        byte[]? cells = LoadCells(id, seed, out int w, out int h);
        return WithCells(hash, id, seed, cells, w, h, LoadSight(id, seed));
    }

    static AreaLayout WithGrid(ushort hash, string id, uint seed, WalkGrid grid,
        (int X, int Y, float Angle)? start = null, IReadOnlyList<(int X0, int Y0, int X1, int Y1)>? featureAreas = null,
        (int X, int Y, float Angle)? entrance = null)
    {
        var notes = new List<string>();
        var transitions = AreaTransitionCatalog.For(hash, id, seed, notes);
        foreach (var n in notes) Console.WriteLine($"[gateway] area {id} seed {seed}: {n}");
        int w = grid.Width, h = grid.Height;
        if (hash == LioneyesWatch)
        {
            if (transitions.Length == 0) transitions = TownFallback;
            bool fits = (w, h) == (690, 414);
            return new AreaLayout(hash, id, 690, 414, 197, 261, fits ? Walkable(grid) : null, transitions)
            {
                Clearance = fits ? Clearance(grid) : null,
                Ground = fits ? WalkValues(grid) : null,
                Effects = AreaTransitionCatalog.Effects(id, seed),
                Sight = SightOf(grid),
            };
        }
        start ??= entrance;
        if (start is null && AreaPopulation.LoadPoints(id, seed, []).FirstOrDefault(p => p.Name == "default") is { } point)
            start = (point.X, point.Y, point.Angle);
        var walkable = Walkable(grid);
        (int X, int Y) spawn;
        if (start is { } marker)
        {
            spawn = (marker.X, marker.Y);
            if (!walkable(spawn.X, spawn.Y)) spawn = NearestWalkableSpawn(grid, spawn);
        }
        else spawn = DeepestCell(grid, featureAreas);
        return new AreaLayout(hash, id, w, h, spawn.X, spawn.Y, walkable, transitions)
        {
            Clearance = Clearance(grid),
            Ground = WalkValues(grid),
            SpawnRotation = start?.Angle ?? 0,
            Effects = AreaTransitionCatalog.Effects(id, seed),
            Sight = SightOf(grid),
        };
    }

    // Backing grid metadata attached to AreaLayouts' Walkable delegates so AreaPopulation can scan cells directly
    // without 3.2M delegate invocations per area entry.
    internal sealed record WalkSource(int Width, int Height, WalkGrid? Grid, byte[]? Cells);
    static readonly ConditionalWeakTable<Func<int, int, bool>, WalkSource> WalkSources = new();
    internal static bool TryGetWalkSource(Func<int, int, bool> walkable, out WalkSource source) =>
        WalkSources.TryGetValue(walkable, out source!);

    static AreaLayout WithCells(ushort hash, string id, uint seed, byte[]? cells, int w, int h, Func<int, int, int>? sight,
        (int X, int Y, float Angle)? start = null, IReadOnlyList<(int X0, int Y0, int X1, int Y1)>? featureAreas = null,
        (int X, int Y, float Angle)? entrance = null)
    {
        var layout = WithTransitions(hash, id, seed, cells, w, h, start, featureAreas, entrance);
        return layout with { Effects = AreaTransitionCatalog.Effects(id, seed), Sight = sight };
    }

    /// <param name="start">The start a terrain plugin marks (<see cref="ServerLevels.Level.Start"/>): the spawn, without
    /// the room fit.</param>
    static AreaLayout WithTransitions(ushort hash, string id, uint seed, byte[]? cells, int w, int h, (int X, int Y, float Angle)? start = null,
        IReadOnlyList<(int X0, int Y0, int X1, int Y1)>? featureAreas = null, (int X, int Y, float Angle)? entrance = null)
    {
        var notes = new List<string>();
        var transitions = AreaTransitionCatalog.For(hash, id, seed, notes);
        foreach (var n in notes) Console.WriteLine($"[gateway] area {id} seed {seed}: {n}");
        if (hash == LioneyesWatch)
        {
            if (transitions.Length == 0) transitions = TownFallback;
            // Older dumps were saved as data/walkability/1_1_town.bin without a .json.
            if (cells is null && File.Exists($"{Folder}/1_1_town.bin")) { cells = File.ReadAllBytes($"{Folder}/1_1_town.bin"); (w, h) = (690, 414); }
            bool fits = cells is not null && cells.Length == 690 * 414 && (w, h) == (690, 414);
            return new AreaLayout(hash, id, 690, 414, 197, 261, fits ? Walkable(cells!, w, h) : null, transitions)
            { Clearance = fits ? Clearance(cells!, w, h) : null, Ground = fits ? WalkValues(cells!, w, h) : null };
        }
        if (cells is not null)
        {
            // The area's start point (a room's "default", e.g. The Twilight Strand's beach), else the generator's tiered
            // entrance room, else the legacy room-point fallback, else the deepest cell.
            start ??= entrance;
            if (start is null && AreaPopulation.LoadPoints(id, seed, []).FirstOrDefault(p => p.Name == "default") is { } point)
                start = (point.X, point.Y, point.Angle);
            var walkable = Walkable(cells, w, h);
            (int X, int Y) spawn;
            if (start is { } marker)
            {
                spawn = (marker.X, marker.Y);
                if (!walkable(spawn.X, spawn.Y)) spawn = NearestWalkableSpawn(cells, w, h, spawn);
            }
            else spawn = DeepestCell(cells, w, h, featureAreas);
            return new AreaLayout(hash, id, w, h, spawn.X, spawn.Y, walkable, transitions)
                { Clearance = Clearance(cells, w, h), Ground = WalkValues(cells, w, h), SpawnRotation = start?.Angle ?? 0 };
        }
        // No walk map yet: a position inside any grid; the client may place the player on unwalkable ground.
        return new AreaLayout(hash, id, 0, 0, 197, 261, null, transitions);
    }

    /// <summary>Dev: the walk-map recorder runs beside the Gateway (live.ps1 -Walkmaps sets Game_WALKMAPS=1). Only then does
    /// the Gateway write anything for an area load (<see cref="Announce"/>) and run capture tours (/tour, CaptureTour,
    /// TourRecords); by default it records nothing.</summary>
    public static readonly bool Recording = Environment.GetEnvironmentVariable("Game_WALKMAPS") == "1";

    /// <summary>Tells scripts/walkmaps which area the next generated grid belongs to (data/walkability/current.json),
    /// when it runs (<see cref="Recording"/>).</summary>
    public static void Announce(AreaLayout layout, uint seed) =>
        Announce(layout, seed, Recording && layout.Id == "Delve_Main" ? ServerLevels.DelveTerrain(seed) : null);

    internal static void Announce(AreaLayout layout, uint seed, byte[]? terrain)
    {
        if (!Recording) return;
        // A read-only data folder (a container image) has no recorder to tell; stop instead of waiting on every entry.
        if (!folderWritable.Value) return;
        try
        {
            string json = JsonSerializer.Serialize(new
            {
                id = layout.Id, seed, hash = layout.Hash, written = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                nonce = Guid.NewGuid().ToString("N"),
                // The terrain plugin states (and Delve terrain block) of the load, for the trace: levelgen generates with them.
                pluginStates = ServerLevels.PluginStatesOf(layout.Id, seed)?.ToDictionary(p => p.Key.ToString(), p => Convert.ToHexString(p.Value)),
                delveTerrain = layout.Id == "Delve_Main" && terrain is not null ? Convert.ToHexString(terrain) : null,
            });
            SaveFiles.Write($"{Folder}/current.json", json);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // A fresh file name nobody else holds, so a denial means the folder itself is not writable.
    static readonly Lazy<bool> folderWritable = new(() =>
    {
        try
        {
            Directory.CreateDirectory(Folder);
            using (new FileStream(Path.Combine(Folder, $"probe.{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Console.WriteLine($"[gateway] {Folder} is not writable ({e.Message}): the walk-map recorder is not told about areas");
            return false;
        }
    });

    /// <summary>When the client reports the area generated (0x7d): the walk map scripts/walkmaps saved meanwhile, if
    /// any. Waits up to 2 s for the file while the recorder runs (<see cref="Recording"/>); without it nothing writes
    /// the file, so it looks once and does not wait: the player is already past the loading screen, and the wait held
    /// every arrival in an area without a walk map for 2 s (2026-11-17).</summary>
    public static async Task<AreaLayout?> WaitFor(AreaLayout layout, uint seed)
    {
        string bin = $"{Folder}/{layout.Id}_seed{seed}.bin";
        for (int i = 0; i < 20; i++)
        {
            if (File.Exists(bin) && File.Exists(Path.ChangeExtension(bin, ".json")))
            {
                var better = For(layout.Hash, seed);
                return better.Walkable is null ? null : better;
            }
            if (!Recording) return null;
            await Task.Delay(100);
        }
        return null;
    }

    /// <summary>When the client reports the area generated (0x7d) and the layout has no area transitions yet: the ones
    /// scripts/walkmaps captured meanwhile, if any. Waits up to 1 s for the file while the recorder runs
    /// (<see cref="Recording"/>); without it it looks once and does not wait. A hideout has no area transitions, so the
    /// wait held every arrival in one for a second (2026-11-17).</summary>
    public static async Task<AreaLayout?> WaitForTransitions(AreaLayout layout, uint seed)
    {
        for (int i = 0; i < 10; i++)
        {
            if (AreaTransitionCatalog.Captured(layout.Id, seed))
            {
                if (Recording) await Task.Delay(200);   // the capture is rewritten per object; let the last ones land
                var better = For(layout.Hash, seed);
                return better.AreaTransitions.Length > 0 || better.Waypoint is not null ? better : null;
            }
            if (!Recording) return null;
            await Task.Delay(100);
        }
        return null;
    }

    static byte[]? LoadCells(string id, uint seed, out int w, out int h) =>
        GameServer.Core.World.WalkMapCapture.Load(id, seed, out w, out h);

    /// <summary>The capture's projectile grid beside its walk map (scripts/walkmaps: <c>&lt;id&gt;_seed&lt;seed&gt;.projectile.bin</c>,
    /// one byte per cell, sized by the walk map's .json), or null without one.</summary>
    static Func<int, int, int>? LoadSight(string id, uint seed)
    {
        string bin = $"{Folder}/{id}_seed{seed}.projectile.bin", meta = $"{Folder}/{id}_seed{seed}.json";
        if (!File.Exists(bin) || !File.Exists(meta)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(meta));
            var m = doc.RootElement;
            int w = m.GetProperty("w").GetInt32(), h = m.GetProperty("h").GetInt32();
            byte[] cells = File.ReadAllBytes(bin);
            return w > 0 && h > 0 && cells.LongLength == (long)w * h ? SightOf(cells, w, h) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // 1 byte per cell, 0 … 5; a cell off the grid reads 0, as the client's does (0x141d888f0).
    static Func<int, int, int> SightOf(byte[] cells, int w, int h) =>
        w <= 0 || h <= 0 || cells.LongLength < (long)w * h
            ? (_, _) => 0
            : (x, y) => (uint)x < (uint)w && (uint)y < (uint)h ? cells[y * w + x] : 0;

    static Func<int, int, int> SightOf(WalkGrid grid) => grid.ProjectileOrZero;

    static Func<int, int, int, bool> Clearance(byte[] cells, int w, int h) =>
        w <= 0 || h <= 0 || cells.LongLength < (long)w * h
            ? (_, _, _) => false
            : (x, y, size) => (uint)x < (uint)w && (uint)y < (uint)h && cells[y * w + x] >= size + 1;

    static Func<int, int, int, bool> Clearance(WalkGrid grid) =>
        (x, y, size) => (uint)x < (uint)grid.Width && (uint)y < (uint)grid.Height && grid.WalkAt(x, y) >= size + 1;

    static Func<int, int, int> WalkValues(byte[] cells, int w, int h) =>
        w <= 0 || h <= 0 || cells.LongLength < (long)w * h
            ? (_, _) => 0
            : (x, y) => (uint)x < (uint)w && (uint)y < (uint)h ? cells[y * w + x] : 0;

    static Func<int, int, int> WalkValues(WalkGrid grid) => grid.WalkOrZero;

    // 1 byte per cell; the client walks on values >= 2 (Agents/docs/protocol/07 §5).
    static Func<int, int, bool> Walkable(byte[] cells, int w, int h)
    {
        if (w <= 0 || h <= 0 || cells.LongLength < (long)w * h) return (_, _) => false;
        Func<int, int, bool> fn = (x, y) => (uint)x < (uint)w && (uint)y < (uint)h && cells[y * w + x] >= 2;
        WalkSources.AddOrUpdate(fn, new WalkSource(w, h, null, cells));
        return fn;
    }

    static Func<int, int, bool> Walkable(WalkGrid grid)
    {
        Func<int, int, bool> fn = (x, y) => grid.WalkOrZero(x, y) >= 2;
        WalkSources.AddOrUpdate(fn, new WalkSource(grid.Width, grid.Height, grid, null));
        return fn;
    }

    static (int X, int Y) NearestWalkableSpawn(WalkGrid grid, (int X, int Y) marker)
    {
        var nearest = marker;
        long distance = long.MaxValue;
        int w = grid.Width, h = grid.Height;
        for (int y = 0; y < h; y++)
        {
            long dy = (long)y - marker.Y;
            if (dy * dy >= distance) continue;
            for (int x = 0; x < w; x++)
            {
                if (grid.WalkAt(x, y) < 2) continue;
                long dx = (long)x - marker.X;
                long squared = dx * dx + dy * dy;
                if (squared >= distance) continue;
                distance = squared;
                nearest = (x, y);
            }
        }
        return nearest;
    }


    // A room's default marker can be farther from the floor than the walk-up search for waypoints and transitions.
    // Search the grid only for a blocked marker, preserving the marker as a fallback if the grid has no floor at all.
    static (int X, int Y) NearestWalkableSpawn(byte[] cells, int w, int h, (int X, int Y) marker)
    {
        var nearest = marker;
        long distance = long.MaxValue;
        for (int y = 0; y < h; y++)
        {
            long dy = (long)y - marker.Y;
            if (dy * dy >= distance) continue;
            for (int x = 0; x < w; x++)
            {
                if (cells[y * w + x] < 2) continue;
                long dx = (long)x - marker.X;
                long squared = dx * dx + dy * dy;
                if (squared >= distance) continue;
                distance = squared;
                nearest = (x, y);
            }
        }
        return nearest;
    }

    /// <summary>The walkable cell farthest from any blocked cell (exact 2-pass Manhattan distance transform from blocked
    /// cells), preferring primary map cells outside <paramref name="featureAreas"/>.</summary>
    static (int X, int Y) DeepestCell(byte[] cells, int w, int h, IReadOnlyList<(int X0, int Y0, int X1, int Y1)>? featureAreas = null)
    {
        int n = w * h;
        var dist = new ushort[n];
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] >= 2) dist[i] = ushort.MaxValue;
        return FinishDeepestCell(dist, w, h, featureAreas);
    }

    static (int X, int Y) DeepestCell(WalkGrid grid, IReadOnlyList<(int X0, int Y0, int X1, int Y1)>? featureAreas = null)
    {
        int w = grid.Width, h = grid.Height;
        var dist = new ushort[w * h];
        int tw = grid.TileWidth, th = grid.TileHeight;
        for (int ty = 0; ty < th; ty++)
            for (int tx = 0; tx < tw; tx++)
            {
                var block = grid.TileBlock(tx, ty, out byte uniform);
                int baseX = tx * 23, baseY = ty * 23;
                if (block is null)
                {
                    if ((uniform & 0x0f) < 2) continue;
                    for (int y = 0; y < 23; y++) dist.AsSpan((baseY + y) * w + baseX, 23).Fill(ushort.MaxValue);
                }
                else
                {
                    for (int y = 0; y < 23; y++)
                    {
                        int dstRow = (baseY + y) * w + baseX, srcRow = y * 23;
                        for (int x = 0; x < 23; x++)
                            if ((block[srcRow + x] & 0x0f) >= 2) dist[dstRow + x] = ushort.MaxValue;
                    }
                }
            }
        return FinishDeepestCell(dist, w, h, featureAreas);
    }

    static (int X, int Y) FinishDeepestCell(ushort[] dist, int w, int h, IReadOnlyList<(int X0, int Y0, int X1, int Y1)>? featureAreas)
    {
        int n = w * h;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                int d = dist[i];
                if (d == 0) continue;
                if (x > 0)
                {
                    int cand = dist[i - 1] + 1;
                    if (cand < d) d = cand;
                }
                if (y > 0)
                {
                    int cand = dist[i - w] + 1;
                    if (cand < d) d = cand;
                }
                dist[i] = (ushort)d;
            }
        }
        for (int y = h - 1; y >= 0; y--)
        {
            int row = y * w;
            for (int x = w - 1; x >= 0; x--)
            {
                int i = row + x;
                int d = dist[i];
                if (d == 0) continue;
                if (x + 1 < w)
                {
                    int cand = dist[i + 1] + 1;
                    if (cand < d) d = cand;
                }
                if (y + 1 < h)
                {
                    int cand = dist[i + w] + 1;
                    if (cand < d) d = cand;
                }
                dist[i] = (ushort)d;
            }
        }
        bool hasFeatures = featureAreas is { Count: > 0 };
        static bool InFeature(IReadOnlyList<(int X0, int Y0, int X1, int Y1)> areas, int x, int y)
        {
            for (int j = 0; j < areas.Count; j++)
            {
                var (x0, y0, x1, y1) = areas[j];
                if (x >= x0 && x < x1 && y >= y0 && y < y1) return true;
            }
            return false;
        }
        int best = -1, deepest = -1, fallback = -1, fallbackDeepest = -1;
        for (int i = 0; i < n; i++)
        {
            int d = dist[i];
            if (d == ushort.MaxValue || (d <= deepest && (best >= 0 || !hasFeatures || d <= fallbackDeepest))) continue;
            if (hasFeatures && InFeature(featureAreas!, i % w, i / w))
            {
                if (best < 0 && d > fallbackDeepest) { fallbackDeepest = d; fallback = i; }
                continue;
            }
            if (d > deepest) { deepest = d; best = i; }
        }
        int chosen = best >= 0 ? best : fallback;
        if (chosen < 0) throw new InvalidOperationException("Sequence contains no elements");
        return (chosen % w, chosen / w);
    }

}
