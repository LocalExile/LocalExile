using System.Text.Json;
using GameServer.Core;


/// <summary>
/// Ordinary allocations must remain connected to the character's implicit start in the selected client graph.
/// Callers validate the ascendancy allocation separately, then supply its candidate nodes so refunding an Ascendant
/// Path of the class cannot leave an ordinary branch depending on the removed additional start.
/// </summary>
public sealed class OrdinaryPassiveRules
{
    readonly string folder;

    public OrdinaryPassiveRules(string folder = "data")
    {
        this.folder = folder;
        _data = Load(folder);
    }

    sealed record Node(bool IsAscendancy, bool IsMastery, bool RequiresExpansion,
        IReadOnlyList<byte> Starts, byte? GrantedStart);
    sealed record Data(IReadOnlyDictionary<ushort, Node> Nodes, IReadOnlyDictionary<byte, ushort> Starts,
        Dictionary<ushort, HashSet<ushort>> Graph)
    {
        /// <summary>The family's passive graph: the ordinary one, or the one its loaded module supplies.</summary>
        public bool TryGraph(AscendancyFamily family, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Dictionary<ushort, HashSet<ushort>>? graph) =>
            (graph = family == AscendancyFamily.Normal ? Graph : AscendancyPolicies.Tree(family)?.Links) is not null;
    }

    readonly Data? _data;

    public bool Loaded => _data is not null;
    public bool GraphLoaded => Loaded;

    // A graph still referring to a missing table row is incomplete. It cannot prove a node was removed.
    internal bool Removed(byte baseClass, AscendancyFamily family, ushort id) =>
        _data is { } data && data.TryGraph(family, out var graph)
        && data.Starts.TryGetValue(baseClass, out ushort start) && graph.ContainsKey(start)
        && !graph.ContainsKey(id) && !data.Nodes.ContainsKey(id);

    /// <summary>The direct neighbours of an ordinary passive in the selected client graph, for tattoo adjacency
    /// requirements such as the Makanga tattoos' <c>RequiresAdjacent</c>/<c>MaxAdjacent</c>.</summary>
    public IReadOnlyCollection<ushort> Adjacent(ushort node, AscendancyFamily family) =>
        _data is { } data && data.TryGraph(family, out var graph) && graph.TryGetValue(node, out var set)
            ? set : [];

    /// <summary>The unallocated ordinary passives next to the class start or an allocated passive, ascending: what one more
    /// point can take while the tree stays connected (the campaign driver's /state). Masteries do not connect; class
    /// starts, ascendancy, mastery and expansion nodes are not offered.</summary>
    public IReadOnlyList<ushort> Frontier(byte baseClass, AscendancyFamily family, IReadOnlyCollection<ushort> allocated)
    {
        if (_data is not { } data || !data.TryGraph(family, out var graph) || !data.Starts.TryGetValue(baseClass, out ushort start)
            || !graph.ContainsKey(start)) return [];
        var have = allocated.ToHashSet();
        var result = new SortedSet<ushort>();
        foreach (ushort from in have.Append(start))
        {
            if (!graph.TryGetValue(from, out var next) || (data.Nodes.TryGetValue(from, out var source) && source.IsMastery)) continue;
            foreach (ushort n in next)
                if (!have.Contains(n) && data.Nodes.TryGetValue(n, out var node) && !node.IsAscendancy && !node.IsMastery
                    && node.Starts.Count == 0 && !node.RequiresExpansion)
                    result.Add(n);
        }
        return [.. result];
    }

    /// <summary>Checks a complete candidate set without modifying either supplied allocation. <paramref name="bypassNodes"/>
    /// are allocated nodes that an Intuitive Leap/Thread of Hope jewel lets stand without a path to the class start.
    /// They are allowed as individual exceptions, but do not bridge to their neighbours unless they are adjacent to
    /// the normally connected component (the PoB/game no-bridge rule). <paramref name="bypassProviders"/> maps each
    /// bypass node to the socket(s) of the jewels that grant it; a node whose provider socket is not connected to the
    /// tree is not honoured (the jewel slot itself must be connected).</summary>
    public void Validate(byte baseClass, AscendancyFamily family, IEnumerable<ushort> nodes,
        IEnumerable<ushort>? ascendancyNodes = null, IReadOnlySet<ushort>? bypassNodes = null,
        IReadOnlyDictionary<ushort, HashSet<ushort>>? bypassProviders = null)
    {
        ushort[] detached = Detached(baseClass, family, nodes, ascendancyNodes, bypassNodes, bypassProviders);
        if (detached.Length > 0)
            throw new AscendancyRuleException("Ordinary passive nodes must remain connected to an available class start: "
                + string.Join(", ", detached));
    }

    /// <summary>The allocated nodes <see cref="Validate"/> rejects as not connected to a class start (in order); any other
    /// fault still throws.</summary>
    public ushort[] Detached(byte baseClass, AscendancyFamily family, IEnumerable<ushort> nodes,
        IEnumerable<ushort>? ascendancyNodes = null, IReadOnlySet<ushort>? bypassNodes = null,
        IReadOnlyDictionary<ushort, HashSet<ushort>>? bypassProviders = null)
    {
        ushort[] requested = nodes.ToArray();
        // An empty/reset ordinary tree needs no graph and cannot contain an orphaned branch.
        if (requested.Length == 0) return [];
        var data = _data ?? throw new AscendancyRuleException(
            "Passive graph data is missing; run scripts/dev/extract-data.ps1");
        if (!data.TryGraph(family, out var graph) || !data.Starts.TryGetValue(baseClass, out ushort start) ||
            !graph.ContainsKey(start))
            throw new AscendancyRuleException($"No ordinary passive start for class {baseClass} in the {family.Name()} client graph");

        var allocated = new HashSet<ushort>();
        foreach (ushort id in requested)
        {
            if (!allocated.Add(id)) throw new AscendancyRuleException($"Duplicate ordinary passive {id}");
            if (!graph.ContainsKey(id) || !data.Nodes.TryGetValue(id, out var node))
                throw new AscendancyRuleException($"Ordinary passive {id} is absent from the {family.Name()} client graph");
            if (node.IsAscendancy) throw new AscendancyRuleException($"Ascendancy passive {id} is not an ordinary passive");
            if (node.Starts.Count != 0) throw new AscendancyRuleException($"Class start {id} is implicit and cannot be allocated");
            if (node.RequiresExpansion)
                throw new AscendancyRuleException($"Passive {id} requires unsupported expansion/cluster jewel topology");
        }

        var roots = new HashSet<ushort> { start };
        var allocatedBypass = new HashSet<ushort>();
        if (bypassNodes is not null)
            foreach (ushort id in bypassNodes)
            {
                if (!allocated.Contains(id)) continue;
                if (!graph.ContainsKey(id) || !data.Nodes.TryGetValue(id, out var bypass) || bypass.IsAscendancy ||
                    bypass.IsMastery || bypass.Starts.Count != 0 || bypass.RequiresExpansion)
                    throw new AscendancyRuleException($"Passive {id} cannot be allocated through a radius jewel");
                allocatedBypass.Add(id);
            }
        foreach (ushort id in ascendancyNodes ?? [])
        {
            if (!graph.ContainsKey(id) || !data.Nodes.TryGetValue(id, out var node) || !node.IsAscendancy)
                throw new AscendancyRuleException($"Ascendancy passive {id} is absent from the {family.Name()} client graph");
            if (node.GrantedStart is { } granted && data.Starts.TryGetValue(granted, out ushort additional) &&
                graph.ContainsKey(additional))
                roots.Add(additional);
        }

        // A bypass node that is not otherwise connected to the tree is an allowed exception, but it does not
        // connect its neighbours: PoB/Intuitive Leap only allows the passives inside the radius, not a bridge to
        // the next node outside it. Bypass nodes adjacent to the normal component are normal bridges and are
        // traversed in the second pass.
        HashSet<ushort> Reach(IEnumerable<ushort> seeds, IReadOnlySet<ushort> skip)
        {
            var reached = new HashSet<ushort>(seeds);
            var queue = new Queue<ushort>(reached);
            while (queue.TryDequeue(out ushort current))
            {
                // A mastery can be selected from any adjacent allocated notable; it cannot connect those notables.
                if (data.Nodes[current].IsMastery) continue;
                foreach (ushort next in graph[current])
                    if (allocated.Contains(next) && !skip.Contains(next) && reached.Add(next)) queue.Enqueue(next);
            }
            return reached;
        }
        var normalReached = Reach(roots, allocatedBypass);
        var connectedBypass = allocatedBypass.Where(id => graph[id].Any(normalReached.Contains)).ToHashSet();
        var reached = Reach(normalReached.Concat(connectedBypass), new HashSet<ushort>());
        var honoredBypass = bypassProviders is null
            ? allocatedBypass
            : allocatedBypass.Where(id => bypassProviders.TryGetValue(id, out var providers) &&
                providers.Any(reached.Contains)).ToHashSet();
        return [.. allocated.Where(id => !reached.Contains(id) && !honoredBypass.Contains(id)).Order()];
    }

    static Data? Load(string folder)
    {
        const string passivePath = "PassiveSkills";
        if (!PassiveGraphs.Available || !new[] { passivePath, "Characters", "Stats" }.All(ClientTables.Has)) return null;
        PassiveGraphs.RequireRevision(AscendancyCatalog.Revision, "passive");
        var links = PassiveGraphs.Links(AscendancyCatalog.NormalGraph);
        byte[] classes = ClientTables.Table("Characters")
            .Select(r => checked((byte)r.Int("IntegerId"))).ToArray();
        int grantStat = Array.FindIndex(ClientTables.Table("Stats").ToArray(),
            r => r.Text("Id") == "display_can_take_character_start_point");
        var passives = ClientTables.Table(passivePath);
        var nodes = new Dictionary<ushort, Node>();
        var starts = new Dictionary<byte, ushort>();
        foreach (var row in passives)
        {
            int id = row.Int("PassiveSkillGraphId");
            if (id is <= 0 or > ushort.MaxValue) continue;
            byte[] startClasses = row.Ints("Characters").Select(index =>
            {
                if (index < 0 || index >= classes.Length)
                    throw new InvalidDataException($"{passivePath}: passive {id} has unknown character row {index}");
                return classes[index];
            }).ToArray();
            byte? grantedStart = null;
            int statIndex = 0;
            foreach (int stat in row.Ints("Stats"))
            {
                if (grantStat >= 0 && stat == grantStat)
                {
                    int targetClass = row.Int($"Stat{statIndex + 1}Value");
                    if (targetClass < 0 || targetClass > byte.MaxValue || !classes.Contains((byte)targetClass))
                        throw new InvalidDataException($"{passivePath}: passive {id} grants unknown class start {targetClass}");
                    grantedStart = (byte)targetClass;
                }
                statIndex++;
            }
            if (!nodes.TryAdd((ushort)id, new(!row.IsNull("AscendancyKey"),
                    row.IntOrNull("MasteryGroup") >= 0,
                    row.BoolOrNull("IsExpansion") == true || row.BoolOrNull("IsProxyPassive") == true,
                    startClasses, grantedStart)))
                throw new InvalidDataException($"{passivePath}: duplicate passive graph id {id}");
            foreach (byte startClass in startClasses)
                if (!starts.TryAdd(startClass, (ushort)id))
                    throw new InvalidDataException($"{passivePath}: duplicate start for class {startClass}");
        }
        return new(nodes, starts, links);
    }
}
