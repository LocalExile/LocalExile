using System.Text.Json;
using GameServer.Core;

/// <summary>
/// The passive skill tree's nodes: PassiveSkills.dat rows by PassiveSkillGraphId (the id the client allocates and S→C
/// 0x3d lists), with their stats (Stats.dat rows + 1 = the client's stat keys) and the skill points they grant. Game data:
/// the PassiveSkills client table, read when the catalog is made. OrdinaryPassiveRules validates ordinary connectivity against
/// the selected generated PSG topology; AscendancyRules validates the separate ascendancy allocation.
/// Masteries: PassiveSkillMasteryGroups.dat groups a mastery node's options and PassiveSkillMasteryEffects.dat holds the
/// effects' stats. The client's 0x3d list carries the selected effects as node | effect &lt;&lt; 16; the effect is the
/// effect row's HASH16 (the value in the client's passive tree data), not its data-table row index.
/// Gold respec (Bestel's Respecialisation): a node costs VillageBalancePerLevelShared.dat's GoldRespecCost at the
/// character's level times the node's multiplier, as the client's per-node cost 0x141f019b0 computes it.
/// </summary>
public sealed class PassiveTree
{
    readonly string folder;
    readonly bool hardMode;

    public PassiveTree(string folder = "data", bool hardMode = false)
    {
        this.folder = folder;
        this.hardMode = hardMode;
        _nodes = LoadNodes(folder, hardMode);
        _rows = LoadRows(folder);
        _nodesById = BuildNodesById(_nodes);
        _effects = LoadEffects(folder);
        _effectsByHash = BuildEffectsByHash(_effects);
        _groups = LoadGroups(folder, _effects);
        _respecCosts = LoadRespecCosts(folder);
        _jewelSockets = LoadJewelSockets(folder);
        _positions = LoadPositions(folder);
    }

    public sealed record Node(ushort GraphId, string Id, string Name, IReadOnlyList<(uint Key, int Value)> Stats, int PointsGranted,
        bool IsAscendancy, bool IsStart, int MasteryGroup, int RespecMultiplier = 1, bool IsKeystone = false,
        bool IsNotable = false, bool IsJewelSocket = false, bool IsProxy = false, bool IsExpansion = false,
        int DescendancyKey = 0)
    {
        public bool IsMastery => MasteryGroup >= 0;
        // A property, not a positional parameter, so the constructor and Deconstruct compiled mods call stay as they
        // were.
        public bool IsAnointmentOnly { get; init; }

        readonly IReadOnlyList<(uint Key, int Value)> _baseStats = Stats;

        /// <summary>The node's stats as its <c>PassiveSkills</c> row has them, before <see cref="StatsHook"/>.</summary>
        public IReadOnlyList<(uint Key, int Value)> BaseStats => _baseStats;

        /// <summary>The node's stats: its row's, or what <see cref="StatsHook"/> makes of them.</summary>
        public IReadOnlyList<(uint Key, int Value)> Stats
        {
            get => HookedStats(this, _baseStats);
            init => _baseStats = value;
        }
    }

    // ---- Mod hook: a mod sets it when it loads and puts null back when it unloads ----

    /// <summary>A node's stats everywhere the server reads them (the node and its base stats): a mod returns other stats,
    /// or null for the node's own. The result is kept per node until the hook changes.</summary>
    public static Func<Node, IReadOnlyList<(uint Key, int Value)>, IReadOnlyList<(uint Key, int Value)>?>? StatsHook
    {
        get => Volatile.Read(ref _statsHook)?.Hook;
        set
        {
            var next = value is null ? null : new StatsHookState(value);
            var prev = Interlocked.Exchange(ref _statsHook, next);
            if (!ReferenceEquals(prev?.Hook, value))
            {
                Interlocked.Increment(ref _statsHookRevision);
                SourceRevisionClock.Bump();
            }
        }
    }

    /// <summary>Changes whenever <see cref="StatsHook"/> is set, replaced, or cleared, for caches that retain derived stats.</summary>
    public static long StatsHookRevision => Volatile.Read(ref _statsHookRevision);

    sealed class StatsHookState(Func<Node, IReadOnlyList<(uint Key, int Value)>, IReadOnlyList<(uint Key, int Value)>?> hook)
    {
        public readonly Func<Node, IReadOnlyList<(uint Key, int Value)>, IReadOnlyList<(uint Key, int Value)>?> Hook = hook;
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, IReadOnlyList<(uint Key, int Value)>> Cache = new();
    }

    static StatsHookState? _statsHook;
    static long _statsHookRevision;
    [ThreadStatic] static bool _inStatsHook;

    static IReadOnlyList<(uint Key, int Value)> HookedStats(Node node, IReadOnlyList<(uint Key, int Value)> stats)
    {
        if (Volatile.Read(ref _statsHook) is not { } state) return stats;
        if (state.Cache.TryGetValue(node, out var cached)) return cached;
        if (_inStatsHook) return stats;
        IReadOnlyList<(uint Key, int Value)> result;
        _inStatsHook = true;
        try { result = state.Hook(node, stats) ?? stats; }
        catch (Exception ex)
        {
            Console.WriteLine($"[events] PassiveTree.StatsHook failed for {node.Id}: {ex.Message}");
            result = stats;
        }
        finally { _inStatsHook = false; }
        state.Cache.AddOrUpdate(node, result);
        return result;
    }

    public sealed record MasteryEffect(int Row, ushort Hash, string Id, IReadOnlyList<(uint Key, int Value)> Stats)
    {
        readonly IReadOnlyList<(uint Key, int Value)> _baseStats = Stats;

        /// <summary>The effect's stats as its <c>PassiveSkillMasteryEffects</c> row has them, before <see cref="MasteryStatsHook"/>.</summary>
        public IReadOnlyList<(uint Key, int Value)> BaseStats => _baseStats;

        /// <summary>The effect's stats: its row's, or what <see cref="MasteryStatsHook"/> makes of them.</summary>
        public IReadOnlyList<(uint Key, int Value)> Stats
        {
            get => HookedMasteryStats(this, _baseStats);
            init => _baseStats = value;
        }
    }

    /// <summary>A mastery effect's stats everywhere the server reads them: a mod returns other stats, or null for the
    /// effect's own. The result is kept per effect until the hook changes.</summary>
    public static Func<MasteryEffect, IReadOnlyList<(uint Key, int Value)>, IReadOnlyList<(uint Key, int Value)>?>? MasteryStatsHook
    {
        get => Volatile.Read(ref _masteryStatsHook)?.Hook;
        set
        {
            var next = value is null ? null : new MasteryHookState(value);
            var prev = Interlocked.Exchange(ref _masteryStatsHook, next);
            if (!ReferenceEquals(prev?.Hook, value))
            {
                Interlocked.Increment(ref _masteryStatsHookRevision);
                SourceRevisionClock.Bump();
            }
        }
    }

    /// <summary>Changes whenever <see cref="MasteryStatsHook"/> is set, replaced, or cleared, for caches that retain derived stats.</summary>
    public static long MasteryStatsHookRevision => Volatile.Read(ref _masteryStatsHookRevision);

    sealed class MasteryHookState(Func<MasteryEffect, IReadOnlyList<(uint Key, int Value)>, IReadOnlyList<(uint Key, int Value)>?> hook)
    {
        public readonly Func<MasteryEffect, IReadOnlyList<(uint Key, int Value)>, IReadOnlyList<(uint Key, int Value)>?> Hook = hook;
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<MasteryEffect, IReadOnlyList<(uint Key, int Value)>> Cache = new();
    }

    static MasteryHookState? _masteryStatsHook;
    static long _masteryStatsHookRevision;
    [ThreadStatic] static bool _inMasteryStatsHook;

    static IReadOnlyList<(uint Key, int Value)> HookedMasteryStats(MasteryEffect effect, IReadOnlyList<(uint Key, int Value)> stats)
    {
        if (Volatile.Read(ref _masteryStatsHook) is not { } state) return stats;
        if (state.Cache.TryGetValue(effect, out var cached)) return cached;
        if (_inMasteryStatsHook) return stats;
        IReadOnlyList<(uint Key, int Value)> result;
        _inMasteryStatsHook = true;
        try { result = state.Hook(effect, stats) ?? stats; }
        catch (Exception ex)
        {
            Console.WriteLine($"[events] PassiveTree.MasteryStatsHook failed for {effect.Id}: {ex.Message}");
            result = stats;
        }
        finally { _inMasteryStatsHook = false; }
        state.Cache.AddOrUpdate(effect, result);
        return result;
    }

    private readonly Dictionary<ushort, Node> _nodes;
    private readonly Dictionary<int, ushort> _rows;
    private readonly Dictionary<string, Node> _nodesById;

    static Dictionary<string, Node> BuildNodesById(Dictionary<ushort, Node> nodes)
    {
        var byId = new Dictionary<string, Node>(nodes.Count, StringComparer.Ordinal);
        foreach (var node in nodes.Values)
            byId.TryAdd(node.Id, node);
        return byId;
    }

    static Dictionary<ushort, MasteryEffect> BuildEffectsByHash(Dictionary<int, MasteryEffect> effects)
    {
        var byHash = new Dictionary<ushort, MasteryEffect>(effects.Count);
        foreach (var effect in effects.Values)
            byHash.TryAdd(effect.Hash, effect);
        return byHash;
    }

    private readonly Dictionary<int, MasteryEffect> _effects;
    private readonly Dictionary<ushort, MasteryEffect> _effectsByHash;
    private readonly Dictionary<int, List<MasteryEffect>> _groups;
    private readonly Dictionary<int, int> _respecCosts;
    private readonly JewelSockets _jewelSockets;
    private readonly Dictionary<ushort, (double X, double Y)> _positions;

    /// <summary>The PassiveJewels1 pane cells: the ordinary sockets (0..20, six of which also take large cluster
    /// jewels), the cluster expansion cells and the parent/child links between them, and the three Wildwood Primalist
    /// charm sockets.</summary>
    public sealed record JewelSockets(Dictionary<int, ushort> BySlot, Dictionary<ushort, int> ByNode,
        HashSet<int> Large, Dictionary<int, ushort> Cluster, Dictionary<int, int[]> Children, Dictionary<int, int> Parents,
        Dictionary<int, int> Sizes, Dictionary<int, int[]> Starts, Dictionary<int, int> ClusterIndexes,
        Dictionary<int, ushort> CharmBySlot, Dictionary<ushort, int> CharmByNode)
    {
        public Dictionary<int, ushort> AtlasBySlot { get; init; } = [];
        public Dictionary<ushort, int> AtlasByNode { get; init; } = [];
        public int MaxAtlasSlot { get; init; } = -1;
    }

    public Node? Find(ushort graphId) => _nodes.GetValueOrDefault(graphId);

    /// <summary>The graph id of a PassiveSkills.dat row (the 0-based table row used by the client's keystone
    /// tables), or null.</summary>
    public ushort? GraphIdForRow(int row) =>
        _rows.TryGetValue(row, out ushort graphId) ? graphId : null;

    /// <summary>The node with this PassiveSkills.dat Id (<c>affliction_notable_*</c> …), or null.</summary>
    public Node? FindById(string id) => _nodesById.GetValueOrDefault(id);

    /// <summary>The PassiveJewels1 pane slot of a normal passive tree jewel socket, or null. Cluster expansion
    /// rows and the three ascendancy charm sockets are not ordinary jewel sockets.</summary>
    public ushort? JewelNodeForSlot(int slot) =>
        _jewelSockets.BySlot.TryGetValue(slot, out ushort node) ? node : null;

    /// <summary>The PassiveJewels1 pane slot that holds the jewel of this passive node, or null when it is not a normal
    /// jewel socket.</summary>
    public int? JewelSlotForNode(ushort graphId) =>
        _jewelSockets.ByNode.TryGetValue(graphId, out int slot) ? slot : null;

    public bool IsJewelSocket(ushort graphId) => _jewelSockets.ByNode.ContainsKey(graphId);

    /// <summary>Whether <paramref name="slot"/> is an Atlas passive tree jewel socket or a nested cluster child cell
    /// whose root socket is in <see cref="AtlasJewelSlots"/>. Kept separate from <see cref="JewelNodeForSlot"/> so
    /// Atlas jewels never leak into character <c>EquipmentStatSources</c>.</summary>
    public bool IsAtlasJewelSlot(int slot)
    {
        int cur = slot;
        for (int depth = 0; depth < 8; depth++)
        {
            if (_jewelSockets.AtlasBySlot.ContainsKey(cur)) return true;
            if (!_jewelSockets.Parents.TryGetValue(cur, out int parent) || parent == cur) return false;
            cur = parent;
        }
        return false;
    }

    /// <summary>The PassiveJewels1 pane cells belonging to the Atlas tree, including nested cluster child cells.</summary>
    public IEnumerable<int> AllAtlasJewelSlots =>
        _jewelSockets.AtlasBySlot.Keys.Concat(_jewelSockets.Cluster.Keys.Where(IsAtlasJewelSlot));

    /// <summary>The highest PassiveJewels1 cell index belonging to the Atlas tree (including nested cluster cells),
    /// or -1 when no Atlas jewel sockets exist.</summary>
    public int MaxAtlasJewelSlot => _jewelSockets.MaxAtlasSlot;

    public ushort? AtlasJewelNodeForSlot(int slot) =>
        _jewelSockets.AtlasBySlot.TryGetValue(slot, out ushort node) ? node : null;

    public int? AtlasSlotForJewelNode(ushort graphId) =>
        _jewelSockets.AtlasByNode.TryGetValue(graphId, out int slot) ? slot : null;

    public IReadOnlyDictionary<int, ushort> AtlasJewelSlots =>
        _jewelSockets.AtlasBySlot;

    /// <summary>The PassiveJewels1 pane cell (57..59) of a Wildwood Primalist charm socket, or null. The cell accepts a
    /// charm (ItemClasses AnimalCharm) only while its Charm Socket node is allocated.</summary>
    public ushort? CharmNodeForSlot(int slot) =>
        _jewelSockets.CharmBySlot.TryGetValue(slot, out ushort node) ? node : null;

    public bool IsCharmSocket(ushort graphId) => _jewelSockets.CharmByNode.ContainsKey(graphId);

    /// <summary>Node slots reserved for a tree socket's own large cluster ring (before any child expansion blocks).</summary>
    public const int LargeClusterRingSize = 12;

    /// <summary>Total node IDs reserved for a tree socket's cluster jewel block, including nested expansions.</summary>
    public const int ClusterBlockSize = 39;

    /// <summary>A character-tree socket that accepts a large cluster jewel (PassiveJewelSlots' ClusterJewelSize 2).
    /// Atlas sockets are intentionally excluded so character-tree consumers never treat them as character sockets.</summary>
    public bool IsLargeJewelSlot(int slot) => _jewelSockets.Large.Contains(slot);

    /// <summary>The expansion pane cell's node (the cluster jewel's own socket/notable/small nodes), or null for an
    /// ordinary cell.</summary>
    public ushort? ClusterNodeForSlot(int slot) =>
        _jewelSockets.Cluster.TryGetValue(slot, out ushort node) ? node : null;

    /// <summary>The expansion pane cells a socket creates, in cluster index order (a large cluster jewel's three
    /// medium sockets, a medium one's single small socket); empty for the rest.</summary>
    public IReadOnlyList<int> ClusterSlots(int slot) =>
        _jewelSockets.Children.TryGetValue(slot, out var children) ? children : [];

    /// <summary>The pane cell whose cluster jewel creates this expansion cell, or null for a tree socket.</summary>
    public int? ClusterParent(int cell) =>
        _jewelSockets.Parents.TryGetValue(cell, out int parent) ? parent : null;

    /// <summary>The cluster jewel size the pane cell takes: 2 large, 1 medium, 0 small, -1 for a basic tree socket that
    /// takes normal jewels only.</summary>
    public int ClusterCellSize(int cell) =>
        _jewelSockets.Sizes.TryGetValue(cell, out int size) ? size : -1;

    /// <summary>PassiveJewelSlots.dat's StartIndices for the cell: the orbit offset the client applies to the
    /// cluster template for each size (0 small, 1 medium, 2 large), i.e. the proxy node's orbit position.</summary>
    public IReadOnlyList<int> ClusterStartIndices(int cell) =>
        _jewelSockets.Starts.TryGetValue(cell, out int[]? starts) ? starts : [];

    /// <summary>PassiveJewelSlots.dat's ClusterIndex for the cell: the position among the cell's siblings (0-based),
    /// which the client turns into the cluster graph's id block.</summary>
    public int ClusterIndex(int cell) =>
        _jewelSockets.ClusterIndexes.TryGetValue(cell, out int index) ? index : 0;

    /// <summary>The first id of a tree socket's cluster jewel block: the six tree sockets take 39 ids each in
    /// ClusterIndex order (0, 39, 78, 117, 156, 195; measured: cell 20, ClusterIndex 5, uses 195..206). Also resolves
    /// any Atlas root socket with ClusterIndex &gt;= 6. Null for an expansion cell, whose block comes from
    /// <c>ClusterJewelLayout</c>.</summary>
    public int? ClusterBlockBase(int cell)
    {
        int idx = ClusterIndex(cell);
        return (IsLargeJewelSlot(cell) || (AtlasJewelNodeForSlot(cell) is not null && idx >= 6))
            && idx >= 0 && idx <= (ushort.MaxValue - ClusterBlockSize) / ClusterBlockSize
            ? ClusterBlockSize * idx : null;
    }

    /// <summary>The client's socket node ids of a tree socket's cluster jewel block, for the first `count` sockets: the
    /// large template's SocketIndices (4, 8, 6) moved by the cell's StartIndices for that size (cell 20: 206 and 198).
    /// The six tree sockets only take large jewels, so the template is fixed.</summary>
    public IReadOnlyList<ushort> ClusterSocketIds(int cell, int count)
    {
        if (ClusterBlockBase(cell) is not int block) return [];
        var starts = ClusterStartIndices(cell);
        int start = starts.Count > 2 ? starts[2] : 0;
        int[] template = [4, 8, 6];
        var ids = new List<ushort>();
        for (int i = 0; i < Math.Min(count, template.Length); i++)
            ids.Add((ushort)(block + (template[i] + start) % 12));
        return ids;
    }

    public bool Loaded => _nodes.Count > 0;

    /// <summary>Whether the extracted passive graph carries group and orbit geometry (passive-graphs v5).</summary>
    public bool HasGeometry => _positions.Count > 0;

    /// <summary>The client's tree position of a node: its group's centre plus its orbit radius at the orbit angle. Null
    /// for a node the graph does not carry (cluster expansion nodes are not in the ordinary PSG) and for an anoint-only
    /// passive, which is not on the drawn tree.</summary>
    public (double X, double Y)? Position(ushort graphId) =>
        _positions.TryGetValue(graphId, out var position) ? position : null;

    /// <summary>The squared distance between two tree nodes, or null when either has no graph position.</summary>
    public double? DistanceSquared(ushort from, ushort to) =>
        Position(from) is { } a && Position(to) is { } b
            ? (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) : null;

    /// <summary>All graph nodes within this radius of a socket node (the socket itself excluded). The client's jewel
    /// radius check is <c>distanceSquared &lt;= radiusSquared</c>; filtering to the passive types a jewel may conquer is
    /// left to the caller.</summary>
    public IReadOnlyList<ushort> NodesInRadius(ushort socket, double radius)
    {
        if (Position(socket) is not { } centre) return [];
        double radiusSquared = radius * radius;
        var result = new List<ushort>();
        foreach (var (id, position) in _positions)
        {
            if (id == socket) continue;
            double dx = position.X - centre.X, dy = position.Y - centre.Y;
            if (dx * dx + dy * dy <= radiusSquared) result.Add(id);
        }
        return result;
    }

    /// <summary>All graph nodes in an annulus around a socket node: Path of Building's Thread of Hope check is
    /// <c>innerSquared &lt;= distanceSquared &lt;= outerSquared</c>. The socket itself is excluded.</summary>
    public IReadOnlyList<ushort> NodesInRing(ushort socket, double inner, double outer)
    {
        if (Position(socket) is not { } centre) return [];
        double innerSquared = inner * inner, outerSquared = outer * outer;
        var result = new List<ushort>();
        foreach (var (id, position) in _positions)
        {
            if (id == socket) continue;
            double dx = position.X - centre.X, dy = position.Y - centre.Y;
            double distanceSquared = dx * dx + dy * dy;
            if (distanceSquared >= innerSquared && distanceSquared <= outerSquared) result.Add(id);
        }
        return result;
    }

    /// <summary>The effects a mastery node offers, in the table's order (the client shows them in this order).</summary>
    public IReadOnlyList<MasteryEffect> EffectsFor(ushort graphId) =>
        Find(graphId) is { MasteryGroup: >= 0 } node && _groups.TryGetValue(node.MasteryGroup, out var effects)
            ? effects : [];

    /// <summary>The effect by the client's HASH16, falling back to the data-table row index.</summary>
    public MasteryEffect? FindEffect(int id) =>
        (id is >= 0 and <= ushort.MaxValue && _effectsByHash.TryGetValue((ushort)id, out var byHash) ? byHash : null)
        ?? _effects.GetValueOrDefault(id);

    /// <summary>The skill points the allocated nodes grant themselves (the client counts them as extra points).</summary>
    public int PointsGranted(IEnumerable<ushort> nodes) => nodes.Sum(n => Find(n)?.PointsGranted ?? 0);

    /// <summary>
    /// The gold a respec of these nodes costs at the character's level (client 0x141f019b0): GoldRespecCost of the
    /// VillageBalancePerLevelShared.dat row for the level, times each node's multiplier (1 for ordinary/Wildwood;
    /// 5 for Main Ascendancy / 3.29 Bloodlines; 0 for multiple-choice shells and starts; <c>__col26</c> for expansion
    /// nodes). The 2-argument overload skips ascendancy nodes (for Refund All 0x0037); pass
    /// <c>includeAscendancy: true</c> for per-node 0x0036 gold respec.
    /// </summary>
    public long GoldRespecCost(IEnumerable<ushort> nodes, int level) =>
        GoldRespecCost(nodes, level, includeAscendancy: false);

    public long GoldRespecCost(IEnumerable<ushort> nodes, int level, bool includeAscendancy)
    {
        long perNode = GoldRespecCostPerPassive(level);
        return nodes.Sum(n => Find(n) is { } node && (includeAscendancy || !node.IsAscendancy)
            ? perNode * node.RespecMultiplier : 0);
    }

    /// <summary>The gold one ordinary passive's respec costs at this level (VillageBalancePerLevelShared.dat).</summary>
    public long GoldRespecCostPerPassive(int level) => _respecCosts.GetValueOrDefault(level);

    /// <summary>The allocated nodes' stats, with their selected mastery effects, summed by key.</summary>
    public Dictionary<uint, int> Stats(IEnumerable<ushort> nodes, IReadOnlyDictionary<ushort, ushort>? masteries = null)
    {
        var sum = new Dictionary<uint, int>();
        foreach (var n in nodes)
        {
            if (Find(n) is { } node)
                foreach (var (k, v) in node.Stats) sum[k] = ArcaneMight.Combine(k, sum.GetValueOrDefault(k), v);
            if (masteries is not null && masteries.TryGetValue(n, out var effect) && FindEffect(effect) is { } mastery)
                foreach (var (k, v) in mastery.Stats) sum[k] = ArcaneMight.Combine(k, sum.GetValueOrDefault(k), v);
        }
        return sum;
    }

    /// <summary>Whether the effect belongs to the mastery node's group (the client only offers those).</summary>
    public bool IsEffectFor(ushort graphId, MasteryEffect effect) =>
        EffectsFor(graphId).Any(e => e.Row == effect.Row && e.Hash == effect.Hash);

    static bool Flag(ClientRow row, string name) =>
        row.BoolOrNull(name) == true;

    private static Dictionary<int, ushort> LoadRows(string folder)
    {
        var rows = new Dictionary<int, ushort>();
        if (!ClientTables.Has("PassiveSkills")) return rows;
        var d = ClientTables.Table("PassiveSkills");
        int row = 0;
        foreach (var r in d)
        {
            int graphId = r.Int("PassiveSkillGraphId");
            if (graphId is > 0 and <= ushort.MaxValue) rows[row] = (ushort)graphId;
            row++;
        }
        return rows;
    }

    private static Dictionary<ushort, Node> LoadNodes(string folder, bool hardMode)
    {
        var nodes = new Dictionary<ushort, Node>();
        if (!ClientTables.Has("PassiveSkills")) return nodes;
        foreach (var r in ClientTables.Table("PassiveSkills"))
        {
            int graphId = r.Int("PassiveSkillGraphId");
            if (graphId is <= 0 or > ushort.MaxValue) continue;
            // The mode flag is per catalog, never global: regular and HardMode characters may be online together.
            // A marked alternate replaces the entire vector, including an empty vector or explicit zero values.
            bool alternate = hardMode && r.BoolOrNull("HasHardmodeAlternate") == true;
            var keys = r.Ints(alternate ? "StatsHardmode" : "Stats");
            var stats = new List<(uint, int)>();
            for (int i = 0; i < keys.Length && i < 5; i++)
                stats.Add(((uint)keys[i] + 1, r.Int($"Stat{i + 1}Value{(alternate ? "Hardmode" : "")}")));
            int masteryGroup = r.IntOrNull("MasteryGroup") ?? -1;
            int descendancyKey = r.IntOrNull("DescendancyKey") ?? 0;
            bool mainAscendancy = !r.IsNull("AscendancyKey");
            // Descendancy nodes are the second ascendancy layer: not ordinary, even though they have no AscendancyKey.
            bool ascendancyNode = mainAscendancy || descendancyKey > 0;
            // Client 0x141f019b0 multiplier: start/multiple-choice shells cost 0; expansion nodes (cluster passives
            // and 3.29 Bloodlines descendancy nodes) use __col26 (0/1 or 5); main Ascendancy costs 5; Wildwood
            // descendancy and ordinary nodes cost 1.
            int respec = Flag(r, "IsAscendancyStartingNode") || Flag(r, "IsMultipleChoice") ? 0
                : Flag(r, "IsExpansion") ? r.Int("__col26")
                : mainAscendancy ? AscendancyRules.RefundPointsPerAscendancyPoint
                : 1;
            string name = r.Text("Name") ?? "";
            if (alternate && r.Text("NameHardmode") is { Length: > 0 } alternateName) name = alternateName;
            nodes.TryAdd((ushort)graphId, new Node((ushort)graphId, r.Text("Id") ?? "", name,
                stats, r.Int(alternate ? "SkillPointsGrantedHardmode" : "SkillPointsGranted"), ascendancyNode,
                r.Ints("Characters").Length > 0, masteryGroup, respec,
                IsKeystone: Flag(r, "IsKeystone"),
                IsNotable: Flag(r, "IsNotable"),
                IsJewelSocket: Flag(r, "IsJewelSocket"),
                IsProxy: Flag(r, "IsProxyPassive"),
                IsExpansion: Flag(r, "IsExpansion"),
                DescendancyKey: descendancyKey) { IsAnointmentOnly = Flag(r, "IsAnointmentOnly") });
        }
        return nodes;
    }

    // The client's tree constants (Path of Building's TreeData/3_29/tree.lua): the number of positions on each orbit
    // comes from the PSG's own orbit list, and these are the orbit radii in tree units. They are the same units as
    // PassiveJewelRadii (Large = 1500), which is why the radius check can use them directly.
    static readonly double[] OrbitRadii = [0, 82, 162, 335, 493, 662, 846];
    static readonly int[] Orbit16 = [0, 30, 45, 60, 90, 120, 135, 150, 180, 210, 225, 240, 270, 300, 315, 330];
    static readonly int[] Orbit40 = [0, 10, 20, 30, 40, 45, 50, 60, 70, 80, 90, 100, 110, 120, 130, 135, 140, 150, 160, 170,
        180, 190, 200, 210, 220, 225, 230, 240, 250, 260, 270, 280, 290, 300, 310, 315, 320, 330, 340, 350];

    private static Dictionary<ushort, (double X, double Y)> LoadPositions(string folder)
    {
        var positions = new Dictionary<ushort, (double X, double Y)>();
        if (PassiveGraphs.Graph(AscendancyCatalog.NormalGraph) is not { } normal) return positions;
        int[] orbits = normal.Ints("orbits");
        // PassiveSkills.IsAnointmentOnly (Blight's 29 special notables and its keystone): the graph keeps them in a
        // group, but they are not on the drawn tree, so they have no tree position and no jewel radius reaches them.
        var anointOnly = ClientTables.TableOrEmpty("PassiveSkills").Where(r => r.BoolOrNull("IsAnointmentOnly") == true)
            .Select(r => r.Int("PassiveSkillGraphId")).ToHashSet();
        var members = ClientTables.TableOrEmpty("passive_graph_group_nodes").By("grp");
        foreach (var group in ClientTables.TableOrEmpty("passive_graph_groups").By("graph")[normal.Index])
        {
            double gx = group.Real("x"), gy = group.Real("y");
            foreach (var node in members[group.Index])
            {
                int id = node.Int("id");
                int orbit = node.Int("orbit");
                int index = node.Int("orbitIndex");
                if (anointOnly.Contains(id)) continue;
                if (id is <= 0 or > ushort.MaxValue || orbit < 0 || orbit >= orbits.Length
                    || orbit >= OrbitRadii.Length || orbits[orbit] <= 0) continue;
                if (index < 0 || index >= orbits[orbit]) continue;
                // The 16/40-slot orbits contain both diagonal and cardinal positions, not uniform spacing.
                double angle = Math.PI / 180 * (orbits[orbit] == 16 ? Orbit16[index]
                    : orbits[orbit] == 40 ? Orbit40[index] : 360.0 * index / orbits[orbit]);
                positions.TryAdd((ushort)id,
                    (gx + Math.Sin(angle) * OrbitRadii[orbit], gy - Math.Cos(angle) * OrbitRadii[orbit]));
            }
        }
        return positions;
    }

    private static Dictionary<int, int> LoadRespecCosts(string folder)
    {
        var costs = new Dictionary<int, int>();
        if (!ClientTables.Has("VillageBalancePerLevelShared")) return costs;
        var d = ClientTables.Table("VillageBalancePerLevelShared");
        // The client looks the row up by its first column (the level, 1–100).
        foreach (var r in d)
            costs[r.Int("MaxAccountLevel")] = r.Int("GoldRespecCost");
        return costs;
    }

    /// <summary>
    /// The PassiveJewels1 pane slots (60 stock, plus appended rows) and the PassiveSkills.dat row each one belongs to. PassiveJewelSlots.dat's
    /// first column (<c>Slot</c>) is that row index; the ordinary tree's 21 jewel sockets are slots 0..20 (six of them
    /// large, which also accept a large cluster jewel), and the rows with a <c>ReplacesSlot</c> are the expansion cells
    /// a cluster jewel in the parent socket creates (large 11/12/13/15/17/20 -> three medium sockets each, a medium ->
    /// one small). The rows with <c>__col6</c> are the three Wildwood Primalist charm sockets (57..59); they hold a
    /// charm, not a jewel, and are gated by their Charm Socket node.
    /// </summary>
    private static JewelSockets LoadJewelSockets(string folder)
    {
        var bySlot = new Dictionary<int, ushort>();
        var byNode = new Dictionary<ushort, int>();
        var large = new HashSet<int>();
        var cluster = new Dictionary<int, ushort>();
        var sizes = new Dictionary<int, int>();
        var children = new Dictionary<int, List<(int Index, int Cell)>>();
        var starts = new Dictionary<int, int[]>();
        var clusterIndexes = new Dictionary<int, int>();
        var charmBySlot = new Dictionary<int, ushort>();
        var charmByNode = new Dictionary<ushort, int>();
        var atlasBySlot = new Dictionary<int, ushort>();
        var atlasByNode = new Dictionary<ushort, int>();
        if (!ClientTables.Has("PassiveJewelSlots") || !ClientTables.Has("PassiveSkills"))
            return new(bySlot, byNode, large, cluster, [], [], [], [], [], charmBySlot, charmByNode);
        var slots = ClientTables.Table("PassiveJewelSlots");
        var rows = ClientTables.Table("PassiveSkills").ToArray();
        int slot = 0;
        foreach (var row in slots)
        {
            int index = slot++;
            int passiveRow = row.Int("Slot");
            if (passiveRow < 0 || passiveRow >= rows.Length) continue;
            var passive = rows[passiveRow];
            int graphId = passive.Int("PassiveSkillGraphId");
            if (graphId is <= 0 or > ushort.MaxValue) continue;
            if (row.Bool("__col6"))
            {
                charmBySlot[index] = (ushort)graphId;
                charmByNode[(ushort)graphId] = index;
                continue;
            }
            if (!passive.Bool("IsJewelSocket")) continue;
            if (!row.IsNull("StartIndices"))
                starts[index] = row.Ints("StartIndices");
            if (row.IntOrNull("ClusterIndex") is int clusterIndex)
                clusterIndexes[index] = clusterIndex;
            if (row.IntOrNull("ReplacesSlot") is int parent)
            {
                cluster[index] = (ushort)graphId;
                if (!row.IsNull("ClusterJewelSize"))
                    sizes[index] = row.Int("ClusterJewelSize");
                int order = row.Int("ClusterIndex");
                if (!children.TryGetValue(parent, out var list)) children[parent] = list = [];
                list.Add((order, index));
                continue;
            }
            bool isAtlas = passive.IntOrNull("SkillType") == 1
                || (passive.Text("Id") ?? "").StartsWith("atlas_", StringComparison.Ordinal);
            if (isAtlas)
            {
                atlasBySlot[index] = (ushort)graphId;
                atlasByNode[(ushort)graphId] = index;
            }
            else
            {
                bySlot[index] = (ushort)graphId;
                byNode[(ushort)graphId] = index;
            }
            int cellSize = row.IntOrNull("ClusterJewelSize") ?? -1;
            sizes[index] = cellSize;
            // Keep Atlas sockets out of Large so character-tree callers of IsLargeJewelSlot never pick them up.
            if (cellSize == 2 && !isAtlas) large.Add(index);
        }
        var parentMap = children.SelectMany(kv => kv.Value.Select(c => (Cell: c.Cell, Parent: kv.Key)))
            .ToDictionary(x => x.Cell, x => x.Parent);
        int maxAtlasSlot = -1;
        foreach (int key in atlasBySlot.Keys)
            if (key > maxAtlasSlot) maxAtlasSlot = key;
        foreach (int key in cluster.Keys)
        {
            if (key <= maxAtlasSlot) continue;
            int cur = key;
            for (int depth = 0; depth < 8; depth++)
            {
                if (atlasBySlot.ContainsKey(cur)) { maxAtlasSlot = key; break; }
                if (!parentMap.TryGetValue(cur, out int parent) || parent == cur) break;
                cur = parent;
            }
        }
        return new(bySlot, byNode, large, cluster,
            children.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(c => c.Index).Select(c => c.Cell).ToArray()),
            parentMap,
            sizes, starts, clusterIndexes, charmBySlot, charmByNode)
            { AtlasBySlot = atlasBySlot, AtlasByNode = atlasByNode, MaxAtlasSlot = maxAtlasSlot };
    }

    private static Dictionary<int, MasteryEffect> LoadEffects(string folder)
    {
        var effects = new Dictionary<int, MasteryEffect>();
        if (!ClientTables.Has("PassiveSkillMasteryEffects")) return effects;
        var d = ClientTables.Table("PassiveSkillMasteryEffects");
        int row = 0;
        foreach (var r in d)
        {
            var keys = r.Ints("Stats").ToList();
            var stats = new List<(uint, int)>();
            for (int i = 0; i < keys.Count && i < 3; i++)
                stats.Add(((uint)keys[i] + 1, r.Int($"Stat{i + 1}Value")));
            int hash = r.Int("HASH16");
            effects[row] = new MasteryEffect(row, (ushort)hash, r.Text("Id") ?? "", stats);
            row++;
        }
        return effects;
    }

    private static Dictionary<int, List<MasteryEffect>> LoadGroups(string folder, Dictionary<int, MasteryEffect> effects)
    {
        var groups = new Dictionary<int, List<MasteryEffect>>();
        if (!ClientTables.Has("PassiveSkillMasteryGroups")) return groups;
        var d = ClientTables.Table("PassiveSkillMasteryGroups");
        int row = 0;
        foreach (var r in d)
        {
            var list = new List<MasteryEffect>();
            foreach (int e in r.Ints("MasteryEffects"))
                if (effects.TryGetValue(e, out var effect)) list.Add(effect);
            groups[row++] = list;
        }
        return groups;
    }
}
