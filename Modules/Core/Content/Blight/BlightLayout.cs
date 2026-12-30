using GameServer.Core;

namespace GameServer.Modules.Blight;

/// <summary>
/// The lane tree of a pump defence: a BlightTopologies row names a root BlightTopologyNodes row, and each node splits into branches.
/// The table's columns are unnamed; their meaning is read from the rows (estimated, not documented by the client):
/// Topologies <c>__col2</c>/<c>__col3</c> the area level range, <c>__col4</c> the weight, <c>__col6</c> how many copies of the tree
/// stand round the pump. Nodes: <c>Size</c> branches spread over <c>Angle</c> degrees; per branch (a shorter list repeats its last value)
/// <c>__col4</c>/<c>__col5</c> the length range in cells, <c>__col7</c>/<c>__col8</c> the delay range in milliseconds, <c>__col9</c> its
/// foundations; <c>__col1</c> the child node of each branch, the rest being lane ends. A lane waits for its own end
/// branch's delay only: in the long chain layouts the splits near the pump hold the long delays and the farthest one
/// none, so the farthest lane is there from the start and the nearer ones join its trunk later.
/// </summary>
public static class BlightLayout
{
    public sealed record Topology(int Row, string Id, int Root, int MinLevel, int MaxLevel, int Weight, int Copies);

    public sealed record Node(int Row, string Id, IReadOnlyList<int> Children, int Size, int Angle, IReadOnlyList<int> MinLength,
        IReadOnlyList<int> MaxLength, IReadOnlyList<int> MinDelay, IReadOnlyList<int> MaxDelay, IReadOnlyList<int> Foundations);

    /// <summary>One lane: its cells from the pump out to its far end (about <see cref="Step"/> cells apart) and the seconds after the
    /// waves begin before its first monster.</summary>
    public sealed record Lane(IReadOnlyList<(int X, int Y)> Path, double Delay)
    {
        public (int X, int Y) End => Path[^1];
    }

    public sealed record Plan(string Topology, IReadOnlyList<Lane> Lanes, IReadOnlyList<(int X, int Y)> Foundations)
    {
        /// <summary>Per foundation, the <see cref="Lane.Delay"/> of the first lane that runs along it: they appear
        /// together.</summary>
        public IReadOnlyList<double> FoundationDelays { get; init; } = [];
    }

    /// <summary>How far beside its lane a foundation stands: along the edge of the mycelium [estimated from retail
    /// footage; no table holds a distance].</summary>
    public const int NearestOffset = 4, FarthestOffset = 7;

    /// <summary>The foundations fill their trunk at an average gap as wide as their number allows, up to
    /// <see cref="WidestGap"/> cells, but not evenly: each gap is rolled around it, and some stand close to the
    /// one before, <see cref="PairGap"/> cells or a little more. In retail footage neighbours stand roughly 18 to
    /// 27 cells apart and the first ones 33 to 40 cells from the pump [estimated]. Closer than
    /// <see cref="FoundationGap"/> half of them will do, down to <see cref="ClosestGap"/> where walls leave little
    /// lane.</summary>
    public const int WidestGap = 60, PairGap = 9, FoundationGap = 8, ClosestGap = 5;

    /// <summary>The foundations every lane of its own gets.</summary>
    public const int LaneFoundations = 2;

    /// <summary>A foundation keeps this many cells from the pump and from a lane's far end (its portal), fewer where
    /// that leaves no room, and always this many from a lane's cells [estimated: the objects' size is 3].</summary>
    public const int PumpGap = 32, PortalGap = 20, ClosestPortalGap = 9, LaneClearance = 3;

    /// <summary>The share of its table length a lane end that splits off a trunk gets: retail portals stand
    /// roughly 15 to 30 cells off the trunk, the table's lengths are 30 to 60 [estimated: two portals judged by eye in
    /// one video]. A fan of more than <see cref="SideLanes"/> ends keeps its lengths, or its portals would stand on
    /// each other.</summary>
    public const double SideLaneLength = 0.6;
    const int SideLanes = 3;

    const int MaxDepth = 12;
    const double Step = 2;

    /// <summary>How many steps ahead a lane looks for walls, so that it curves away before it meets them.</summary>
    const int LookAhead = 4;

    /// <summary>The cells around the pump that later branches keep clear of.</summary>
    const int PumpRoom = 28;

    /// <summary>A Blighted map's lanes are at least this many cells long, so that its towers get time on every monster,
    /// and up to <see cref="BlightedLaneSpread"/> longer [design choice; the table's branches make 120 to 600]. They
    /// cross and run along each other; only their portals keep apart and off the pump.</summary>
    const int ShortestBlightedLane = 200, BlightedLaneSpread = 80, BlightedPumpRoom = 64, BlightedPortalRoom = 24;

    /// <summary>The lanes of a Blighted map wind around the pump within about this many cells, two screens, and its
    /// foundations, <see cref="BlightedLaneFoundations"/> for every lane, stand within them, one of them within
    /// <see cref="BlightedNear"/> cells [design choice: a tower farther off is of no use to a player who guards the
    /// pump, and poewiki advises against building there; the table's numbers make 116].</summary>
    public const int BlightedReach = 120, BlightedNear = 60, BlightedLaneFoundations = 3;

    /// <summary>Within this many cells of the pump a Blighted map's lanes run by preference.</summary>
    const int BlightedClose = 80;

    /// <summary>A Blighted map's lanes split within this many cells of each other (the table: 30 to 150), so that many
    /// of them run near the pump. The splits head around it: this many degrees off the way out from it, up to
    /// <see cref="TowardPump"/> more the farther off they are, and each bend tried may lean up to
    /// <see cref="BlightedLean"/> to either side [design choice].</summary>
    const int BlightedSplit = 65, AroundPump = 60, TowardPump = 60, BlightedLean = 50;

    /// <summary>How many degrees a Blighted map's lane may turn in all to one side before another way is better: its
    /// waves take about 200, a full circle in a small room 360 more.</summary>
    const int MostSwing = 270;

    /// <summary>How often a Blighted map's lanes are laid to find room for all of them at full length.</summary>
    const int BlightedTries = 6;

    /// <summary>The bends rolled for each branch; the one that keeps its length, stays clear of the other lanes, does
    /// not come back on itself and runs straight the least is taken. A lane that needs another way on tries fewer for
    /// each.</summary>
    const int BendTries = 24, WayOnTries = 8;

    /// <summary>The bends of a branch: how many degrees it swings off its heading, by the cells walked. Two waves
    /// make the wide arcs of the retail lanes, which hardly ever run straight [estimated from footage]. The long lanes
    /// of a Blighted map bend over <paramref name="stretch"/> times the way.</summary>
    readonly record struct Bends(double Wide, double WideLength, double Small, double SmallLength)
    {
        public static Bends Roll(Random rng, double stretch)
        {
            double wide = 35 + rng.NextDouble() * 25, small = 8 + rng.NextDouble() * 12;
            return new(rng.Next(2) == 0 ? wide : -wide, (75 + rng.NextDouble() * 50) * stretch,
                rng.Next(2) == 0 ? small : -small, (30 + rng.NextDouble() * 20) * stretch);
        }

        public double At(double walked) => Wide * Math.Sin(Math.Tau * walked / WideLength)
            + Small * Math.Sin(Math.Tau * walked / SmallLength);
    }

    /// <summary>
    /// The nodes. <c>__col1</c> holds 8-byte row keys the export read as 4-byte ints: a list of N keys shows its first N/2 as
    /// "key, 0" pairs. The keys that do not show are the rows no shown key names, by their Ids (the shown key's Id with its last
    /// number counted up, or with "_2" or "2" added); where none is free the branch repeats the last key [estimated].
    /// </summary>
    public static IReadOnlyList<Node> ReadNodes(ClientTable table, IReadOnlyCollection<int> roots)
    {
        var rows = table.ToList();
        string[] ids = [.. rows.Select(r => r.Text("Id") ?? "")];
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < ids.Length; i++) byId.TryAdd(ids[i], i);
        var raw = rows.Select(r => r.Ints("__col1")).ToList();
        var shown = raw.Select(seen => seen.Where((_, i) => i % 2 == 0).ToList()).ToList();
        var used = new HashSet<int>(shown.SelectMany(k => k));
        used.UnionWith(roots);
        var children = new List<IReadOnlyList<int>>();
        for (int n = 0; n < rows.Count; n++)
        {
            var keys = shown[n];
            while (keys.Count > 0 && keys.Count < raw[n].Length)
            {
                int next = NextKey(ids, byId, used, keys[^1]) ?? keys[^1];
                used.Add(next);
                keys.Add(next);
            }
            children.Add(keys);
        }
        return [.. rows.Select((r, n) => new Node(n, ids[n], children[n], Math.Max(1, r.Int("Size")), r.Int("Angle"),
            r.Ints("__col4"), r.Ints("__col5"), r.Ints("__col7"), r.Ints("__col8"), r.Ints("__col9")))];
    }

    static int? NextKey(string[] ids, Dictionary<string, int> byId, HashSet<int> used, int last)
    {
        if (last < 0 || last >= ids.Length) return null;
        string id = ids[last];
        int digits = id.Length - id.Reverse().TakeWhile(char.IsDigit).Count();
        var names = new List<string>();
        if (digits < id.Length && int.TryParse(id[digits..], out int number)) names.Add(id[..digits] + (number + 1));
        names.Add(id + "_2");
        names.Add(id + "2");
        foreach (string name in names)
            if (byId.TryGetValue(name, out int row) && !used.Contains(row)) return row;
        return null;
    }

    /// <summary>The highest area level (a row's range can name a level above it: BlightTopologies row 64, BlightedMapTree1, holds 101 to 102).</summary>
    public const int MaxAreaLevel = 100;

    /// <summary>One of the rows whose level range holds the area level, by weight; null when none fits. A Blighted map takes the rows whose
    /// range lies above every area level (the Blighted map's own tree) when the table has any [estimated: no capture holds a Blighted map].</summary>
    public static Topology? Pick(IReadOnlyList<Topology> topologies, int level, Random rng, bool blighted = false)
    {
        var fits = blighted ? topologies.Where(t => t.Weight > 0 && t.MinLevel > MaxAreaLevel).ToList() : [];
        if (fits.Count == 0) fits = [.. topologies.Where(t => t.Weight > 0 && t.MinLevel <= level && level <= t.MaxLevel)];
        int total = fits.Sum(t => t.Weight);
        if (total <= 0) return null;
        int roll = rng.Next(total);
        foreach (var t in fits)
            if ((roll -= t.Weight) < 0) return t;
        return fits[^1];
    }

    static int At(IReadOnlyList<int> values, int branch) => values.Count == 0 ? 0 : values[Math.Min(branch, values.Count - 1)];

    /// <summary>Whether any lane finds a way from the pump.</summary>
    public static bool HasWay(IReadOnlyList<Node> nodes, Topology topology, (int X, int Y) pump,
        Func<int, int, bool> walkable, Random rng) =>
        Grow(nodes, topology, pump, walkable, rng, blightedMap: false).Lanes.Count > 0;

    /// <summary>Lays a topology out from the pump on walkable ground: each branch heads out at its angle, winds along
    /// its <see cref="Bends"/> for its rolled length, turns up to 90 degrees away from walls and ends short with no way
    /// on. A branch with a child goes on into it from its end; one without is a lane's far end, and its delay is the
    /// lane's. Then the foundations of the branches the lanes use are spread along them.</summary>
    public static Plan Lay(IReadOnlyList<Node> nodes, Topology topology, (int X, int Y) pump, Func<int, int, bool> walkable, Random rng)
    {
        bool blightedMap = topology.Id.StartsWith("BlightedMap", StringComparison.Ordinal);
        var ways = Grow(nodes, topology, pump, walkable, rng, blightedMap);
        // Walls can leave a lane of a Blighted map no way to its full length: another heading may.
        for (int n = 1, poor = Poor(ways); blightedMap && poor > 0 && n < BlightedTries; n++)
        {
            var other = Grow(nodes, topology, pump, walkable, rng, blightedMap);
            if (Poor(other) is var less && less < poor) (ways, poor) = (other, less);
        }
        var placed = new List<(int X, int Y)>();
        var delays = new List<double>();
        foreach (var trunk in ways.Branches.Where(b => double.IsFinite(b.Delay)).GroupBy(b => b.Trunk))
        {
            int table = trunk.Sum(b => b.Foundations);
            int own = ways.TrunkLanes[trunk.Key];
            if (!blightedMap)
            {
                Spread(Math.Max(LaneFoundations, Math.Min(table, Wanted(own))), 0, int.MaxValue);
                continue;
            }
            int before = placed.Count, wanted = Math.Max(own, Math.Min(table, own * BlightedLaneFoundations));
            Spread(own, 0, BlightedNear);
            Spread(wanted - (placed.Count - before), BlightedNear, BlightedReach);

            void Spread(int number, int from, int to) =>
                Place(ways.Lanes, [.. trunk], number, pump, (from, to), walkable, rng, placed, delays);
        }
        // A lane that leaves its trunk early can miss the trunk's foundations near the pump.
        foreach (var lane in ways.Lanes)
        {
            if (!blightedMap || placed.Any(f => D(f, pump) <= BlightedNear && RunsBy(lane, f))) continue;
            int before = placed.Count;
            Place(ways.Lanes, [new([.. lane.Path], 0, lane.Delay, 0)], 1, pump, (0, BlightedNear), walkable, rng,
                placed, delays);
            // It stands on the way of other lanes too, and comes with the first of them.
            for (int i = before; i < placed.Count; i++)
                delays[i] = ways.Lanes.Where(l => RunsBy(l, placed[i])).Select(l => l.Delay).Append(lane.Delay).Min();
        }
        return new Plan(topology.Id, ways.Lanes, placed) { FoundationDelays = delays };

        static bool RunsBy(Lane lane, (int X, int Y) spot) => lane.Path.Any(c => D(c, spot) <= FarthestOffset + 1);

        // The missing lanes, the short ones, those that turn round on the spot or lead far off and the portals at the
        // pump.
        int Poor(Ways ways) => Math.Max(0, 20 - ways.Lanes.Count) * 200 + ways.Lanes.Sum(l =>
            Math.Max(0, ShortestBlightedLane - (int)(Step * l.Path.Count)) + 4 * Returns([], l.Path)
            + l.Path.Count(c => D(c, pump) > BlightedReach) + (int)Math.Max(0, Swing(l.Path) - MostSwing) / 2
            + (D(l.End, pump) < BlightedPumpRoom ? 40 : 0));
    }

    /// <summary>The lanes and branches grown from the pump, and how many lanes end on each trunk, a branch that leaves
    /// the pump with all that grows from it.</summary>
    readonly record struct Ways(List<Lane> Lanes, List<Branch> Branches, List<int> TrunkLanes);

    static Ways Grow(IReadOnlyList<Node> nodes, Topology topology, (int X, int Y) pump, Func<int, int, bool> walkable,
        Random rng, bool blightedMap)
    {
        var lanes = new List<Lane>();
        var branches = new List<Branch>();
        var trunkLanes = new List<int>();
        int copies = Math.Max(1, topology.Copies);
        double heading = rng.NextDouble() * 360;
        // Blocks of 4 x 4 cells around the pump and within 8 to 12 cells of a branch laid so far.
        var crowded = new HashSet<(int X, int Y)>();
        Crowd(pump, PumpRoom / 4);
        for (int copy = 0; copy < copies; copy++)
            Expand(nodes[topology.Root], pump, heading, [pump], copy, copies, 0);
        return new(lanes, branches, trunkLanes);

        // Returns the delay of the first lane past the node (none: infinity), when the branches leading to it appear.
        double Expand(Node node, (int X, int Y) from, double toward, List<(int X, int Y)> path, int copy,
            int copiesHere, int depth)
        {
            double first = double.PositiveInfinity;
            if (depth > MaxDepth) return first;
            int size = node.Size;
            // The four trunks of a Blighted map split twice more: around the pump, whichever way they lean.
            if (blightedMap && depth > 0)
            {
                double away = Math.Atan2(from.Y - pump.Y, from.X - pump.X) * 180 / Math.PI;
                double off = AroundPump + TowardPump * Math.Min(1, D(from, pump) / BlightedReach);
                toward = away + (Math.IEEERemainder(toward - away, 360) < 0 ? -off : off);
            }
            if (node.Angle < 360 && copiesHere > 1) toward += 360.0 * copy / copiesHere;
            // Which side the first branch takes: a chain's trunk goes on to the side that leads off the pump, else it
            // would wind itself around it.
            int hand = rng.Next(2) == 0 ? 1 : -1;
            int trunk = Enumerable.Range(0, size).FirstOrDefault(b => !Leaf(b), -1);
            if (depth > 0 && trunk >= 0 && size > 1)
            {
                double away = Math.Atan2(from.Y - pump.Y, from.X - pump.X) * 180 / Math.PI;
                double off = Math.IEEERemainder(away - toward, 360);
                int side = Math.Sign(trunk / (size - 1.0) - 0.5);
                if (side != 0 && Math.Abs(off) > 10) hand = Math.Sign(off) * side;
            }
            for (int b = 0; b < size; b++)
            {
                double angle = node.Angle >= 360 ? toward + 360.0 * (copy * size + b) / (copiesHere * size)
                    : size == 1 ? toward : toward + hand * node.Angle * (b / (size - 1.0) - 0.5);
                int min = At(node.MinLength, b), max = Math.Max(min, At(node.MaxLength, b));
                double length = min + rng.NextDouble() * (max - min);
                bool leaf = Leaf(b);
                if (!leaf && blightedMap)
                    length = min + rng.NextDouble() * Math.Max(0, Math.Min(max, BlightedSplit) - min);
                if (leaf && depth > 0 && size <= SideLanes) length *= SideLaneLength;
                int dmin = At(node.MinDelay, b), dmax = Math.Max(dmin, At(node.MaxDelay, b));
                double wait = (dmin + rng.NextDouble() * (dmax - dmin)) / 1000;
                double walked = Step * path.Count;
                if (leaf && blightedMap)
                    length = Math.Max(min / 2, ShortestBlightedLane + rng.Next(BlightedLaneSpread) - walked);
                var (cells, end) = Best(path, angle, length, leaf);
                for (int n = 0; n < 4 && leaf && blightedMap && cells.Count > 0; n++)
                {
                    double missing = ShortestBlightedLane - walked - Step * cells.Count;
                    if (missing < Step || WayOn(path, cells, length) is not { } on) break;
                    cells = on;
                }
                foreach (var c in cells) Crowd(c, blightedMap ? 1 : 2);
                int branch = branches.Count;
                if (depth == 0) trunkLanes.Add(0);
                branches.Add(new(cells, At(node.Foundations, b), wait, trunkLanes.Count - 1));
                List<(int X, int Y)> lane = [.. path, .. cells];
                if (!leaf && cells.Count > 0)
                {
                    wait = Expand(nodes[node.Children[b]], cells[^1], end, lane, 0, 1, depth + 1);
                    branches[branch] = branches[branch] with { Delay = wait };
                }
                else if (cells.Count > 0)
                {
                    lanes.Add(new Lane(lane, wait));
                    trunkLanes[^1]++;
                }
                else continue;
                first = Math.Min(first, wait);
            }
            return first;

            bool Leaf(int b) => b >= node.Children.Count || node.Children[b] < 0 || node.Children[b] >= nodes.Count;
        }

        void Crowd((int X, int Y) c, int blocks)
        {
            for (int dy = -blocks; dy <= blocks; dy++)
                for (int dx = -blocks; dx <= blocks; dx++)
                    crowded.Add(((c.X >> 2) + dx, (c.Y >> 2) + dy));
        }

        // Walls cut a lane short: from its end or farther back, whichever way leads farthest without a turn on the
        // spot.
        List<(int X, int Y)>? WayOn(List<(int X, int Y)> path, List<(int X, int Y)> cells, double length)
        {
            List<(int X, int Y)>? best = null;
            int most = cells.Count - 3 * Returns(path, cells) - Off(path, cells);
            foreach (int keep in new[] { cells.Count, cells.Count * 2 / 3, cells.Count / 3 }.Where(k => k > 3))
            {
                var (a, b) = (cells[keep - 4], cells[keep - 1]);
                double ahead = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
                List<(int X, int Y)> kept = [.. cells.Take(keep)], behind = [.. path, .. kept];
                foreach (int turn in new[] { 0, 50, -50, 110, -110 })
                {
                    var way = Best(behind, ahead + turn, length - Step * keep, true, WayOnTries).Cells;
                    int score = keep + way.Count - 3 * Returns(behind, way) - Off(path, [.. kept, .. way]);
                    if (score > most) (best, most) = ([.. kept, .. way], score);
                }
            }
            return best;
        }

        (List<(int X, int Y)> Cells, double Heading) Best(List<(int X, int Y)> path, double angle, double length,
            bool leaf, int tries = BendTries)
        {
            (List<(int X, int Y)> Cells, double Heading) best = ([], angle);
            int most = int.MinValue;
            var back = path[Math.Max(0, path.Count - 4)];
            double ahead = Math.Atan2(path[^1].Y - back.Y, path[^1].X - back.X) * 180 / Math.PI;
            for (int n = 0; n < tries; n++)
            {
                double lean = blightedMap && path.Count > 1 ? (2 * rng.NextDouble() - 1) * BlightedLean : 0;
                var way = Trace(path[^1], angle + lean, length, walkable, Bends.Roll(rng, blightedMap ? 1.5 : 1));
                // A lane necessarily starts among the others: only what follows its first cells counts, and its end,
                // where a portal or the next split stands.
                // A Blighted map's lanes may share their way, but better spread out.
                int crowd = way.Cells.Skip(8).Count(Crowded);
                int score = way.Cells.Count - (blightedMap ? crowd / 2 : 2 * crowd) - 3 * Returns(path, way.Cells);
                if (way.Cells.Count > 0 && !blightedMap && Crowded(way.Cells[^1])) score -= 20;
                if (way.Cells.Count > 0 && leaf && blightedMap && Taken(way.Cells[^1])) score -= 60;
                // No hairpin at a split.
                if (blightedMap && path.Count > 4 && Math.Abs(Math.IEEERemainder(angle + lean - ahead, 360)) > 100)
                    score -= 40;
                score -= StraightRuns(way.Cells) + Off(path, way.Cells);
                if (score > most) (best, most) = (way, score);
            }
            return best;

            bool Crowded((int X, int Y) c) => crowded.Contains((c.X >> 2, c.Y >> 2));
            bool Taken((int X, int Y) c) =>
                D(c, pump) < BlightedPumpRoom || lanes.Any(l => D(c, l.End) < BlightedPortalRoom);
        }

        // What takes a Blighted map's lane out of the towers' hands: cells far from the pump, and turning in circles.
        int Off(List<(int X, int Y)> behind, IReadOnlyList<(int X, int Y)> way)
        {
            if (!blightedMap) return 0;
            double off = Math.Max(0, Swing([.. behind, .. way]) - MostSwing) / 2;
            foreach (var c in way) off += D(c, pump) switch { > BlightedReach => 3, > BlightedClose => 0.5, _ => 0 };
            return (int)off;
        }
    }

    /// <summary>One branch: its cells, the table's foundations, the first delay past it and its trunk.</summary>
    readonly record struct Branch(List<(int X, int Y)> Cells, int Foundations, double Delay, int Trunk);

    /// <summary>The foundations of a trunk with this many lanes: two for a lane of its own, three more for every two
    /// lanes that join it. The table's numbers per branch are higher and crowd a trunk that many lanes share
    /// [design choice].</summary>
    public static int Wanted(int lanes) => LaneFoundations + (lanes - 1) * 3 / 2;

    /// <summary>Scatters a trunk's foundations over its branches at the given distances from the pump: the widest
    /// average gap at which a walk along them finds room for all of them. Adds them and their delays to the ones placed
    /// before.</summary>
    static void Place(List<Lane> lanes, IReadOnlyList<Branch> branches, int wanted, (int X, int Y) pump,
        (int From, int To) reach, Func<int, int, bool> walkable, Random rng, List<(int X, int Y)> placed,
        List<double> delays)
    {
        int before = placed.Count;
        var lanePoints = lanes.SelectMany(l => l.Path).ToHashSet();
        var ends = lanes.Select(l => l.End).ToHashSet();
        // Per path cell the spots on its two sides, null where one does not fit.
        ((int X, int Y)? Left, (int X, int Y)? Right)[][] spots = [];
        double pumpRoom = PumpGap + rng.NextDouble() * 12;
        // Rolled once, or the search for a gap would settle on a run of pairs: how far on from each foundation the next
        // one stands, in gaps (0: close by, which never happens twice in a row), and on which side.
        var rolls = new List<(double Gaps, int Close, bool Left)>();
        for (int i = 0; i <= 3 * wanted; i++)
            rolls.Add((rng.Next(3) == 0 && (i == 0 || rolls[^1].Gaps > 0) ? 0 : 0.7 + 0.9 * rng.NextDouble(),
                PairGap + rng.Next(5), rng.Next(2) == 0));
        Scatter(narrow: false);
        // A narrow corridor may have no room at the distances rolled.
        if (placed.Count - before < Math.Min(wanted, LaneFoundations)) Scatter(narrow: true);
        // A gap one cell closer can find room for more than wanted.
        while (placed.Count - before > wanted)
        {
            int extra = rng.Next(before, placed.Count);
            placed.RemoveAt(extra);
            delays.RemoveAt(extra);
        }

        void Scatter(bool narrow)
        {
            spots = [.. branches.Select(b => b.Cells.Select((_, i) => (Beside(b.Cells, i, 1, narrow),
                Beside(b.Cells, i, -1, narrow))).ToArray())];
            for (int gap = WidestGap; gap >= ClosestGap; gap--)
            {
                Walk(gap);
                int enough = gap > FoundationGap ? wanted
                    : Math.Max(Math.Min(wanted, LaneFoundations), (wanted + 1) / 2);
                if (placed.Count - before >= enough) break;
            }
        }

        void Walk(int gap)
        {
            placed.RemoveRange(before, placed.Count - before);
            delays.RemoveRange(before, delays.Count - before);
            double pumpGap = Math.Max(reach.From, Math.Min(pumpRoom, 2 * gap)), apart = gap;
            int portalGap = Math.Clamp(gap, ClosestPortalGap, PortalGap);
            bool left = rolls[0].Left;
            for (int b = 0; b < branches.Count; b++)
                foreach (var (l, r) in spots[b])
                {
                    var (first, second) = left ? (l, r) : (r, l);
                    var spot = Free(first) ? first : Free(second) ? second : null;
                    if (spot is not { } cell) continue;
                    placed.Add(cell);
                    delays.Add(branches[b].Delay);
                    var next = rolls[Math.Min(placed.Count - before, rolls.Count - 1)];
                    apart = Math.Max(ClosestGap, next.Gaps > 0 ? gap * next.Gaps : Math.Min(gap, next.Close));
                    left = next.Left;
                }

            bool Free((int X, int Y)? spot) =>
                spot is { } c && D(c, pump) >= pumpGap && D(c, pump) <= reach.To && ends.All(e => D(c, e) >= portalGap)
                && placed.All(p => D(c, p) >= apart);
        }

        (int X, int Y)? Beside(List<(int X, int Y)> cells, int at, int side, bool narrow)
        {
            if (!narrow) return At(rng.Next(NearestOffset, FarthestOffset + 1));
            for (int off = FarthestOffset; off >= NearestOffset; off--)
                if (At(off) is { } spot) return spot;
            return null;

            (int X, int Y)? At(int distance)
            {
                var (from, to) = (cells[Math.Max(at - 1, 0)], cells[Math.Min(at + 1, cells.Count - 1)]);
                double dx = to.X - from.X, dy = to.Y - from.Y, len = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy));
                int off = side * distance;
                (int X, int Y) c = ((int)Math.Round(cells[at].X - dy / len * off),
                    (int)Math.Round(cells[at].Y + dx / len * off));
                if (!walkable(c.X, c.Y)) return null;
                for (int y = -LaneClearance + 1; y < LaneClearance; y++)
                    for (int x = -LaneClearance + 1; x < LaneClearance; x++)
                        if (lanePoints.Contains((c.X + x, c.Y + y))) return null;
                return c;
            }
        }
    }

    static readonly int[] Turns = [0, 15, -15, 30, -30, 45, -45, 60, -60, 75, -75, 90, -90];

    static (List<(int X, int Y)> Cells, double Heading) Trace((int X, int Y) from, double angle, double length,
        Func<int, int, bool> walkable, Bends bends)
    {
        var cells = new List<(int X, int Y)>();
        double x = from.X, y = from.Y, h = angle;
        for (double walked = 0; walked < length; walked += Step)
        {
            (int X, int Y)? next = null;
            double swing = bends.At(walked);
            // The smallest turn with a clear way ahead, else the smallest that can take the next step.
            if ((Turn(LookAhead) ?? Turn(1)) is { } turn)
            {
                h += turn;
                double r = (h + swing) * Math.PI / 180;
                (x, y) = (x + Step * Math.Cos(r), y + Step * Math.Sin(r));
                next = ((int)Math.Round(x), (int)Math.Round(y));
            }
            if (next is not { } cell) break;
            if (cells.Count == 0 || cells[^1] != cell) cells.Add(cell);

            int? Turn(int steps)
            {
                foreach (int turn in Turns)
                {
                    double r = (h + swing + turn) * Math.PI / 180;
                    int k = 1;
                    while (k <= steps && walkable((int)Math.Round(x + k * Step * Math.Cos(r)),
                        (int)Math.Round(y + k * Step * Math.Sin(r)))) k++;
                    if (k > steps) return turn;
                }
                return null;
            }
        }
        return (cells, h);
    }

    static double D((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>How many of a way's cells come back within 8 to 12 cells of the lane's own ones, the path behind it or
    /// its own start, from 30 cells or more before: a lane that turns round on the spot.</summary>
    static int Returns(List<(int X, int Y)> behind, IReadOnlyList<(int X, int Y)> way)
    {
        const int Later = 15;
        var first = new Dictionary<(int X, int Y), int>();
        int back = 0;
        for (int i = 0; i < behind.Count + way.Count; i++)
        {
            var c = i < behind.Count ? behind[i] : way[i - behind.Count];
            if (i >= behind.Count && Near()) back++;
            first.TryAdd((c.X >> 2, c.Y >> 2), i);

            bool Near()
            {
                for (int y = -2; y <= 2; y++)
                    for (int x = -2; x <= 2; x++)
                        if (first.TryGetValue(((c.X >> 2) + x, (c.Y >> 2) + y), out int at) && i - at > Later)
                            return true;
                return false;
            }
        }
        return back;
    }

    /// <summary>The widest turn a way makes in all, in degrees: from its leftmost heading to its rightmost one, full
    /// circles counted on.</summary>
    static double Swing(IReadOnlyList<(int X, int Y)> way)
    {
        double heading = 0, left = 0, right = 0, last = double.NaN;
        for (int i = 4; i < way.Count; i += 2)
        {
            double now = Math.Atan2(way[i].Y - way[i - 4].Y, way[i].X - way[i - 4].X) * 180 / Math.PI;
            if (!double.IsNaN(last)) heading += Math.IEEERemainder(now - last, 360);
            (last, left, right) = (now, Math.Min(left, heading), Math.Max(right, heading));
        }
        return right - left;
    }

    /// <summary>How many stretches of 10 steps (about 20 cells) stay within 1.2 cells of a straight line.</summary>
    static int StraightRuns(List<(int X, int Y)> cells)
    {
        int runs = 0;
        for (int i = 0; i + 10 < cells.Count; i++)
        {
            var (a, m, b) = (cells[i], cells[i + 5], cells[i + 10]);
            double off = Math.Abs((double)(b.X - a.X) * (m.Y - a.Y) - (double)(b.Y - a.Y) * (m.X - a.X));
            if (off <= 1.2 * D(a, b)) runs++;
        }
        return runs;
    }
}
