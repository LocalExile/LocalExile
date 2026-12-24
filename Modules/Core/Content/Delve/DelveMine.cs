using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Delve;

/// <summary>Account/league progress; coordinates describe the chart, not a particular area's terrain cells.</summary>
sealed record DelveMine(int Version, uint Seed, DelveMine.Point Current, IReadOnlyList<DelveMine.Point> Opened, DelveMine.Plan? Pending = null,
    IReadOnlyList<DelveMine.Edge>? Links = null, IReadOnlyList<uint>? SeenTerrain = null,
    IReadOnlyList<string>? SeenRoutes = null, DelveMine.Plan? LastScene = null, IReadOnlyList<uint>? SceneSeeds = null,
    int NikoDepth = 0, uint PendingIntroAzurite = 0, int PendingIntroProgressionDepth = 0,
    string? PendingIntroProgressionCharacter = null)
{
    static readonly string[] DelvePackMultiplierInputs = ["depth"];

    static double ComputeDelvePackMultiplier(int depth)
    {
        double code = 1d + Math.Max(0L, (long)depth - 1L) / 100d;
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_delve_pack_mult_live", code, DelvePackMultiplierInputs,
            [depth]);
        return Math.Clamp(value, 0, int.MaxValue);
    }

    public const string Key = "delve.mine.v1";
    public sealed record Edge(Point A, Point B);
    public readonly record struct Point(int X, int Y)
    {
        public int Depth => checked(Y + 1);
        static int Floor8(int n) => (int)Math.Floor(n / 8.0);
        public InstanceDelve.RoutePoint Wire => new(Floor8(X), Floor8(Y), X - Floor8(X) * 8, Y - Floor8(Y) * 8);
        public static Point Read(InstanceDelve.RoutePoint p)
        {
            if (p.CellX is < 0 or > 7 || p.CellY is < 0 or > 7) throw new ArgumentException("Invalid mine cell");
            int y = checked(p.BlockY * 8 + p.CellY);
            if (y < 0 || y == int.MaxValue) throw new ArgumentException("Invalid mine depth");
            return new(checked(p.BlockX * 8 + p.CellX), y);
        }
    }
    public sealed record Plan(Guid Id, IReadOnlyList<Point> Route, int Cost, bool Reward = true)
    {
        public uint SceneSeed { get; init; }
        public byte[]? Terrain { get; init; }
        public uint TerrainHash { get; init; }
        public string? RailShape { get; init; }
        public byte DestinationFeature { get; init; } = 7;
        public Point From => Route[0];
        public Point To => Route[^1];
        public int Depth => To.Depth;
    }

    public static DelveMine Fresh(uint seed = 0) => new(1, seed, new(2, 0), [new(2, 0)]);
    public static DelveMine Load(ISavedData account) => Parse(account.Get(Key));
    static DelveMine Parse(string? text) => text is null ? Fresh() : JsonSerializer.Deserialize<DelveMine>(text) ?? Fresh();
    public static bool Change(ISavedData account, Func<DelveMine, DelveMine?> change) =>
        Change(account, change, accountKey: null);

    public static bool Change(ISavedData account, Func<DelveMine, DelveMine?> change, string? accountKey)
    {
        bool changed = account.Change(Key, old =>
            change(Parse(old)) is { } next ? JsonSerializer.Serialize(next) : null);
        if (changed) DelveModule.MarkPendingIntroCheckNeeded(account, accountKey);
        return changed;
    }


    public sealed record DepthScale(byte Level, int SulphiteCost, MonsterModSet? EncounterMods,
        int DarknessResistance = 0, int LightRadius = 0);
    static DepthScale[] Depths = [];

    internal static void LoadDepthScaling()
    {
        Depths = [.. ClientTables.Table("DelveLevelScaling").OrderBy(row => row.Int("Depth")).Select(row =>
        {
            int life = row.Int("MoreMonsterLife"), damage = row.Int("MoreMonsterDamage");
            MonsterModSet? mods = life == 0 && damage == 0 ? null : new([], [], new MonsterModEffects(
                new Dictionary<uint, int>
                {
                    [MonsterModCatalog.MapHiddenLifeStat] = life,
                    [MonsterModCatalog.MapHiddenDamageStat] = damage,
                }));
            return new DepthScale((byte)row.Int("MonsterLevel"), row.Int("SulphiteCost"), mods,
                row.Int("DarknessResistance"), row.Int("LightRadius"));
        })];
    }

    public static DepthScale Scaling(int depth) => Depths[Math.Clamp(depth - 1, 0, Depths.Length - 1)];
    public static int FirstDepthCost => Depths.Length > 0 ? Math.Max(1, Depths[0].SulphiteCost) : 1;
    public static byte MonsterLevel(int depth) => Scaling(depth).Level;
    public static double PackMultiplier(int depth) => ComputeDelvePackMultiplier(depth);

    internal bool CanExtendNikoTunnel => Pending is null
        && (LastScene is null || (LastScene.From == new Point(2, 0) && LastScene.To == new Point(2, 1)))
        && Current.X == 2 && Current.Depth == Math.Max(LastScene is null ? 1 : 2, NikoDepth)
        && Opened.Count == Current.Depth && Opened.All(p => p.X == 2);

    public DelveMine? ExtendNikoTunnel(int depth)
    {
        if (!CanExtendNikoTunnel || depth <= Current.Depth) return null;
        var tunnel = Enumerable.Range(Current.Depth, depth - Current.Depth).Select(y => new Point(2, y)).ToArray();
        var links = tunnel.Prepend(Current).Zip(tunnel, (a, b) => new Edge(a, b));
        return this with { Current = tunnel[^1], NikoDepth = depth, Opened = [.. Opened, .. tunnel], Links = [.. (Links ?? []), .. links] };
    }

    public Plan? Select(IReadOnlyList<InstanceDelve.RoutePoint> selected, Func<int, int> price, out string why)
    {
        why = "";
        if (selected.Count is 0 or > byte.MaxValue) { why = "Choose a destination connected to an opened checkpoint."; return null; }
        Point[] route;
        try { route = selected.Select(Point.Read).ToArray(); }
        catch (Exception e) when (e is OverflowException or ArgumentException) { why = "Invalid mine coordinates."; return null; }
        // Older builds could save a corridor cell. Resume the selected native path from that cell, without a loop.
        int currentIndex = Array.IndexOf(route, Current);
        if (currentIndex > 0) route = route[currentIndex..];
        // Clicking an opened checkpoint can send just that point. Only completed links may supply its path.
        if (route.Length == 1 && (route[0] == Current || !Opened.Contains(route[0])))
        { why = "Choose another destination."; return null; }
        if (route[0] != Current)
        {
            // The native chart chooses the opened node nearest the requested branch. Rejoin it from the actual
            // saved Crawler position using only edges that have previously been completed, never guessed links.
            var previous = new Dictionary<Point, Point> { [Current] = Current };
            var links = new Dictionary<Point, List<Point>>();
            foreach (var edge in Links ?? [])
            {
                if (!links.TryGetValue(edge.A, out var a)) links[edge.A] = a = [];
                if (!links.TryGetValue(edge.B, out var b)) links[edge.B] = b = [];
                a.Add(edge.B); b.Add(edge.A);
            }
            var queue = new Queue<Point>(); queue.Enqueue(Current);
            while (queue.TryDequeue(out var p) && !previous.ContainsKey(route[0]))
                foreach (var n in links.GetValueOrDefault(p) ?? [])
                    if (previous.TryAdd(n, p)) queue.Enqueue(n);
            if (!previous.ContainsKey(route[0])) { why = "Choose a route connected to the last completed checkpoint."; return null; }
            var prefix = new List<Point>();
            for (var p = route[0]; p != Current; p = previous[p])
            {
                // RouteConfirmed has a one-byte count. Never start a trip the client would see truncated.
                if (prefix.Count + route.Length >= byte.MaxValue)
                { why = "Choose a nearer checkpoint."; return null; }
                prefix.Add(previous[p]);
            }
            prefix.Reverse(); route = [.. prefix, .. route];
        }
        if (route.Distinct().Count() != route.Length) { why = "A route cannot loop back on itself."; return null; }
        var traversed = Opened.ToHashSet();
        foreach (var edge in Links ?? [])
        {
            traversed.Add(edge.A);
            traversed.Add(edge.B);
        }
        long cost = 0;
        for (int i = 1; i < route.Length; i++)
        {
            long gap = Math.Abs((long)route[i].X - route[i - 1].X) + Math.Abs((long)route[i].Y - route[i - 1].Y);
            if (gap != 1) { why = "Follow connected mine cells."; return null; }
            if (!traversed.Contains(route[i])) cost += Math.Max(0, price(route[i].Depth));
        }
        // Native paths include corridor cells with no checkpoint icon. The chosen final node is one trip's
        // destination; intermediate cells must not become separate arrivals or automatically queued journeys.
        if (cost > ushort.MaxValue) { why = "The route costs more sulphite than can be carried; choose a nearer checkpoint."; return null; }
        if (Pending is { } pending && pending.Route.SequenceEqual(route)) return pending;
        if (Pending is not null) { why = "Finish the current trip before choosing another destination."; return null; }
        return new(Guid.NewGuid(), route, (int)cost, !Opened.Contains(route[^1]));
    }

    public DelveMine Finish(Guid trip) => Pending?.Id != trip ? this : this with
    {
        Current = Pending.To, Opened = [.. Opened.Append(Pending.To).Distinct()], Pending = null,
        Links = [.. (Links ?? []).Concat(Pending.Route.Zip(Pending.Route.Skip(1), (a, b) => new Edge(a, b))).Distinct()],
        SeenTerrain = Pending.SceneSeed == 0 ? SeenTerrain : [.. (SeenTerrain ?? []).Append(Pending.TerrainHash).Distinct()],
        SeenRoutes = Pending.RailShape is null ? SeenRoutes : [.. (SeenRoutes ?? []).Append(Pending.RailShape).Distinct()],
        LastScene = Pending.SceneSeed == 0 ? LastScene : Pending,
    };

    public IReadOnlyList<InstanceDelve.Cell> Chart()
    {
        var blocks = new Dictionary<(int BlockX, int BlockY), ulong>();
        foreach (var p in Opened)
        {
            var wire = p.Wire; var block = (wire.BlockX, wire.BlockY);
            // The entrance is implicitly open. Marking it completed makes the native block disappear.
            blocks[block] = blocks.GetValueOrDefault(block) | (p == new Point(2, 0) ? 0 : 1UL << (wire.CellY * 8 + wire.CellX));
        }
        // The native mask reaches five cells and crosses all eight neighbours. A complete 8-cell block halo
        // keeps its fade inside available data, including when a completed point lies on a block corner.
        foreach (var (x, y) in blocks.Keys.ToArray())
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (y + dy >= 0) blocks.TryAdd((x + dx, y + dy), 0);
        // The wire count is u16: retain the complete account graph, send a bounded window nearest its Crawler.
        var current = Current.Wire;
        return blocks.OrderBy(b => Math.Abs((long)b.Key.BlockX - current.BlockX) + Math.Abs((long)b.Key.BlockY - current.BlockY))
            .Take(ushort.MaxValue).OrderBy(b => b.Value != 0).Select(b => new InstanceDelve.Cell(unchecked((ushort)b.Key.BlockX),
                unchecked((ushort)b.Key.BlockY), b.Value, 0, 0)).ToArray();
    }

    /// <summary>Incremental chart cells for S→C 0x0240 (dispatcher case 0xb5 upserts blocks into the client map):
    /// only the block(s) touched by <paramref name="touched"/> and their immediate 8-neighbor halo.</summary>
    public IReadOnlyList<InstanceDelve.Cell> DeltaChart(IReadOnlyList<Point> touched)
    {
        var allMasks = new Dictionary<(int BlockX, int BlockY), ulong>();
        foreach (var p in Opened)
        {
            var wire = p.Wire; var block = (wire.BlockX, wire.BlockY);
            allMasks[block] = allMasks.GetValueOrDefault(block) | (p == new Point(2, 0) ? 0 : 1UL << (wire.CellY * 8 + wire.CellX));
        }
        var dirty = new HashSet<(int BlockX, int BlockY)>();
        foreach (var p in touched)
        {
            var w = p.Wire;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (w.BlockY + dy >= 0) dirty.Add((w.BlockX + dx, w.BlockY + dy));
        }
        return dirty
            .OrderBy(b => allMasks.GetValueOrDefault(b) != 0)
            .Select(b => new InstanceDelve.Cell(unchecked((ushort)b.BlockX), unchecked((ushort)b.BlockY), allMasks.GetValueOrDefault(b), 0, 0))
            .ToArray();
    }
}
