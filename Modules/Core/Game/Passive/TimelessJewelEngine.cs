using System.Text.Json;
using GameServer.Core;
using GameServer.Data;
using GameServer.Data.Ggpk;


/// <summary>
/// The client's alternate-passive generator for timeless jewels. The rules and the TinyMT32 RNG are the ones reverse
/// engineered by Vilsol/timeless-jewels and used to build Path of Building's LUTs; the data comes from the target
/// client's AlternateTreeVersions, AlternatePassiveSkills and AlternatePassiveAdditions tables.
/// </summary>
public sealed class TimelessJewelEngine
{
    readonly string folder;

    public TimelessJewelEngine(string folder = "data")
    {
        this.folder = folder;
        _data = Load(folder);
    }

    public sealed record AlternateNode(bool Replaces, IReadOnlyList<(uint Key, int Value)> Stats, string Name);

    sealed record TreeVersion(int Key, bool ReplaceSmallAttribute, bool ReplaceSmallNormal,
        int MinAddSmallAttribute, int MaxAddSmallAttribute, int MinAddSmallNormal, int MaxAddSmallNormal,
        int MinAddNotable, int MaxAddNotable, int NotableWeight);

    sealed record AltSkill(int Row, string Id, string Name, int TreeVersion, int[] PassiveTypes, int[] StatsKeys,
        int[] Min, int[] Max, int SpawnWeight, int ConquerorIndex, int ConquerorVersion, int RandomMin, int RandomMax);

    sealed record AltAddition(int Row, string Id, int TreeVersion, int[] PassiveTypes, int[] StatsKeys,
        int[] Min, int[] Max, int SpawnWeight);

    sealed record Data(
        IReadOnlyDictionary<int, TreeVersion> Versions,
        IReadOnlyDictionary<(int Version, int Type), AltSkill[]> Skills,
        IReadOnlyDictionary<(int Version, int Type), AltAddition[]> Additions,
        IReadOnlyDictionary<(int Version, int Conqueror, int ConquerorVersion), AltSkill> Keystones);

    readonly Data? _data;
    sealed record AbyssGraph(ushort[] Roots, IReadOnlySet<ushort> RootSet, IReadOnlyDictionary<ushort, ushort[]> Edges);
    static readonly Lazy<AbyssGraph?> AbyssLinks = new(() => LoadAbyssGraph("metadata/passiveskillgraph.psg"));
    static readonly Lazy<AbyssGraph?> CustomAbyssLinks = new(() =>
        LoadAbyssGraph("metadata/alternateskillgraphs/customascendancypassiveskillgraph.psg"));

    static AbyssGraph? LoadAbyssGraph(string path)
    {
        if (!File.Exists(GamePack.DefaultFile) || GamePack.Default.TryRead(path) is not { } raw)
            return null;
        var graph = PassiveSkillGraph.Read(raw);
        var incoming = graph.Nodes.Keys.ToDictionary(id => id, _ => new List<uint>());
        foreach (var node in graph.Groups.SelectMany(group => group.Nodes))
            foreach (uint target in node.Connections)
                incoming[target].Add(node.Id);
        // The seed indexes the frontier in incoming, then outgoing, drawing-edge order.
        var roots = graph.Roots.Select(id => checked((ushort)id)).ToArray();
        return new(roots, roots.ToHashSet(),
            graph.Nodes.Values.ToDictionary(node => checked((ushort)node.Id),
                node => incoming[node.Id].Concat(node.Connections).Select(id => checked((ushort)id)).ToArray()));
    }

    public HashSet<ushort> Affected(PassiveTree tree, ushort socket, TimelessSpec spec, IReadOnlySet<ushort> allocated,
        int baseClass, AscendancyCatalog.Definition? ascendancy)
    {
        if (!spec.IsAbyss) return tree.NodesInRadius(socket, spec.Radius).ToHashSet();
        var graph = ascendancy is { Identity.Family: not AscendancyFamily.Normal } ? CustomAbyssLinks.Value : AbyssLinks.Value;
        if (graph is null || !graph.Edges.ContainsKey(socket)) return [];
        if (spec.AbyssToCharacterStart)
        {
            if (JewelPathEffects.ClassStart(baseClass) is not { } start) return [];
            HashSet<ushort> path = AllocatedPath(socket, start, graph.Edges, id => allocated.Contains(id)
                && tree.Find(id) is { IsAscendancy: false, IsMastery: false, IsStart: false, IsProxy: false, IsExpansion: false });
            // Client 0x141f0a6c1: the 0x5a1c Ascendancy walk runs only when the socket has an allocated path (> 1 node).
            if (path.Count > 1 && spec.AbyssAscendancyCount > 0 && ascendancy is not null)
                foreach (ushort notable in AbyssAscendancyNodes(tree, graph, start, ascendancy, (uint)spec.Seed, spec.AbyssAscendancyCount))
                    path.Add(notable);
            return path;
        }
        if (spec.AbyssSize is <= 0 or > 60) return [];

        // Client 0x141f0ac3d..0x141f0aff9: visited starts empty (not containing the socket), so the socket re-enters the
        // frontier with weight 5 on the first popped neighbour before CanConquer skips transforming it.
        var random = new TinyMt32(socket, (uint)spec.Seed, abyss: true);
        var frontier = new List<(ushort Node, uint Weight)> { (socket, 1) };
        var visited = new HashSet<ushort>();
        var result = new HashSet<ushort>();
        uint total = 1;
        for (int attempt = 0; attempt < spec.AbyssSize && frontier.Count > 0; attempt++)
        {
            uint roll = random.GenerateSingle(total);
            int index = 0;
            while (roll >= frontier[index].Weight)
                roll -= frontier[index++].Weight;
            var (node, weight) = frontier[index];
            frontier.RemoveAt(index);
            total -= weight;
            if (tree.Find(node) is { } picked && CanConquer(picked)) result.Add(node);
            foreach (ushort next in graph.Edges[node])
            {
                var passive = tree.Find(next);
                if (passive is { IsMastery: true } or { IsStart: true } || !visited.Add(next)) continue;
                uint nextWeight = passive is { IsNotable: true } ? 25u : passive is not null && Type(passive) == 1 ? 1u : 5u;
                frontier.Add((next, nextWeight));
                total += nextWeight;
            }
        }
        return result;
    }

    internal static HashSet<ushort> AllocatedPath(ushort socket, ushort start,
        IReadOnlyDictionary<ushort, ushort[]> edges, Func<ushort, bool> allocated)
    {
        var parent = new Dictionary<ushort, ushort> { [socket] = socket };
        var pending = new Queue<ushort>();
        pending.Enqueue(socket);
        while (pending.TryDequeue(out ushort node))
        {
            foreach (ushort next in edges.GetValueOrDefault(node) ?? [])
            {
                if (next == start)
                {
                    var path = new HashSet<ushort> { start, socket };
                    for (ushort step = node; step != socket; step = parent[step]) path.Add(step);
                    return path;
                }
                if (allocated(next) && parent.TryAdd(next, node)) pending.Enqueue(next);
            }
        }
        return [];
    }

    // Client 0x141f0a6d0..0x141f0ab50 + PSG loader 0x141f12070/0x141f12840: walks from the synthetic root (id 0,
    // PassiveSkills* == null) with an initially empty visited set. Synthetic root 0 has outgoing edges to graph.Roots,
    // and every root has 0 as its first incoming edge, so popping classStart pushes 0 back into the frontier ahead of
    // ascendancy.StartNode. Stops once picked.Count >= count; no depth cap.
    static List<ushort> AbyssAscendancyNodes(PassiveTree tree, AbyssGraph graph, ushort classStart,
        AscendancyCatalog.Definition ascendancy, uint seed, int count)
    {
        var picked = new List<ushort>();
        if (count <= 0) return picked;

        var random = new TinyMt32(seed);
        var frontier = new List<ushort> { 0 };
        var visited = new HashSet<ushort>();
        while (frontier.Count > 0 && picked.Count < count)
        {
            int index = frontier.Count == 1 ? 0 : (int)random.GenerateSingle((uint)frontier.Count);
            ushort node = frontier[index];
            frontier.RemoveAt(index);
            IEnumerable<ushort> edges = node == 0
                ? graph.Roots
                : graph.RootSet.Contains(node)
                    ? graph.Edges[node].Prepend((ushort)0)
                    : graph.Edges[node];
            foreach (ushort next in edges)
            {
                if (!visited.Add(next)) continue;
                if (next != 0 && next != classStart)
                {
                    if (!ascendancy.Nodes.TryGetValue(next, out var candidate)) continue;
                    if (!candidate.IsStart && !candidate.IsChoice && !candidate.IsChoiceOption
                        && tree.Find(next) is { IsNotable: true, PointsGranted: 0, IsJewelSocket: false, IsStart: false })
                        picked.Add(next);
                }
                frontier.Add(next);
            }
        }
        return picked;
    }

    public bool Loaded => _data is not null;

    /// <summary>The alternate version of a node, or null when the node is not a passive a timeless jewel may conquer.
    /// <see cref="AlternateNode.Replaces"/> says whether the original stats are removed (replacement) or kept and the
    /// returned stats are additions.</summary>
    public AlternateNode? Alternate(PassiveTree.Node node, TimelessSpec spec, uint graphId)
    {
        if (_data is not { } data || !data.Versions.TryGetValue(spec.TreeVersion, out var version)) return null;
        if (node.IsAscendancy)
            return spec.AbyssAscendancyNotable && node is { IsNotable: true, IsStart: false }
                ? Replace(data, spec, graphId, version, 5) : null;
        if (!CanConquer(node)) return null;
        int type = Type(node);

        if (type == 4)
        {
            // The Abyss keystone marker stats have no modelled server mechanics yet; leave the original keystone
            // intact instead of replacing it with an inert marker.
            if (spec.IsAbyss) return null;
            if (!data.Keystones.TryGetValue((spec.TreeVersion, spec.ConquerorIndex, spec.ConquerorVersion), out var stone)
                && !data.Keystones.TryGetValue((spec.TreeVersion, spec.ConquerorIndex, 0), out stone)
                && (!spec.IsAbyss || !data.Keystones.TryGetValue((spec.TreeVersion, 0, 0), out stone))) return null;
            if (stone.StatsKeys.Length == 0 || stone.Min.Length == 0) return null;
            return new(true, [((uint)stone.StatsKeys[0] + 1, stone.Min[0])], stone.Name);
        }

        bool replace = type switch
        {
            3 => version.NotableWeight >= 100
                 || version.NotableWeight > 0 && Roll(graphId, spec, 0, 100) < (uint)version.NotableWeight,
            1 => version.ReplaceSmallAttribute,
            _ => version.ReplaceSmallNormal,
        };
        return replace
            ? Replace(data, spec, graphId, version, type)
            : Augment(data, node, spec, graphId, version, type);
    }

    internal static bool CanConquer(PassiveTree.Node node) =>
        !node.IsJewelSocket && !node.IsAscendancy && !node.IsMastery && !node.IsProxy && !node.IsExpansion
        && !node.IsStart && node.Stats.Count > 0;

    // The client's classification: one base Strength/Dexterity/Intelligence stat is the small-attribute type. Its stat
    // keys are 576, 579 and 582 (the rows are 0-based in PassiveSkills/Mods, client keys are row + 1); the client checks
    // them as (key - 576) in mask 0x49.
    static int Type(PassiveTree.Node node) =>
        node.IsKeystone ? 4
        : node.IsNotable ? 3
        : node.Stats.Count == 1 && node.Stats[0].Key is 576 or 579 or 582 ? 1
        : 2;

    static AlternateNode? Replace(Data data, TimelessSpec spec, uint graphId,
        TreeVersion version, int type)
    {
        if (!data.Skills.TryGetValue((spec.TreeVersion, type), out var candidates) || candidates.Length == 0)
            return null;
        var rng = new TinyMt32(graphId, (uint)spec.Seed, spec.IsAbyss);
        if (type == 3) rng.Generate(0, 100);   // notable pre-roll, before the weighted choice
        if (Pick(rng, candidates) is not { } chosen) return null;
        var stats = Stats(rng, chosen.StatsKeys, chosen.Min, chosen.Max, 4);
        if (type != 5)
        {
            var (min, max) = Additions(version, type);
            stats.AddRange(RollAdditions(rng, data, spec.TreeVersion, type, min + chosen.RandomMin, max + chosen.RandomMax));
        }
        else if (stats.Count != 1 || stats[0].Key != Stat.ReclaimedMalevolenceNotableAbyssSearching)
        {
            // Only the Searching Reclaimed Malevolence notable has a server consumer; the Ghastly/Hypnotic/
            // Murderous markers are inert, so do not replace the original ascendancy notable with them.
            return null;
        }
        return new(true, stats, chosen.Name);
    }

    static AlternateNode? Augment(Data data, PassiveTree.Node node, TimelessSpec spec, uint graphId,
        TreeVersion version, int type)
    {
        var rng = new TinyMt32(graphId, (uint)spec.Seed, spec.IsAbyss);
        if (type == 3) rng.Generate(0, 100);   // notable pre-roll
        var (min, max) = Additions(version, type);
        return new(false, RollAdditions(rng, data, spec.TreeVersion, type, min, max), "");
    }

    static (int Min, int Max) Additions(TreeVersion version, int type) => type switch
    {
        1 => (version.MinAddSmallAttribute, version.MaxAddSmallAttribute),
        3 => (version.MinAddNotable, version.MaxAddNotable),
        _ => (version.MinAddSmallNormal, version.MaxAddSmallNormal),
    };

    static AltSkill? Pick(TinyMt32 rng, AltSkill[] candidates)
    {
        AltSkill? picked = null;
        uint cumulative = 0;
        foreach (var candidate in candidates)
        {
            if (candidate.SpawnWeight <= 0) continue;
            cumulative += (uint)candidate.SpawnWeight;
            if (rng.GenerateSingle(cumulative) < (uint)candidate.SpawnWeight) picked = candidate;
        }
        return picked;
    }

    static List<(uint Key, int Value)> RollAdditions(TinyMt32 rng, Data data, int treeVersion, int type,
        int minimum, int maximum)
    {
        int count = maximum > minimum ? (int)rng.Generate((uint)minimum, (uint)maximum) : minimum;
        var result = new List<(uint, int)>();
        for (int i = 0; i < count; i++)
        {
            AltAddition? addition = null;
            // The client retries until it rolls one; a table with no positive weights would otherwise spin forever.
            for (int attempt = 0; attempt < 64 && addition is null; attempt++)
                addition = PickAddition(rng, data, treeVersion, type);
            if (addition is null) break;
            result.AddRange(Stats(rng, addition.StatsKeys, addition.Min, addition.Max, 2));
        }
        return result;
    }

    static AltAddition? PickAddition(TinyMt32 rng, Data data, int treeVersion, int type)
    {
        if (!data.Additions.TryGetValue((treeVersion, type), out var candidates) || candidates.Length == 0)
            return null;
        uint total = 0;
        foreach (var candidate in candidates) total += (uint)candidate.SpawnWeight;
        if (total == 0) return null;
        uint roll = rng.GenerateSingle(total);
        foreach (var candidate in candidates)
        {
            if ((uint)candidate.SpawnWeight > roll) return candidate;
            roll -= (uint)candidate.SpawnWeight;
        }
        return null;
    }

    static List<(uint Key, int Value)> Stats(TinyMt32 rng, int[] keys, int[] min, int[] max, int limit)
    {
        var result = new List<(uint, int)>();
        int count = Math.Min(Math.Min(keys.Length, min.Length), Math.Min(max.Length, limit));
        for (int i = 0; i < count; i++)
            result.Add(((uint)keys[i] + 1, max[i] > min[i] ? (int)rng.Generate((uint)min[i], (uint)max[i]) : min[i]));
        return result;
    }

    static uint Roll(uint graphId, TimelessSpec spec, uint min, uint max) =>
        new TinyMt32(graphId, (uint)spec.Seed, spec.IsAbyss).Generate(min, max);

    static Data? Load(string folder)
    {
        if (!new[] { "AlternateTreeVersions", "AlternatePassiveSkills", "AlternatePassiveAdditions" }.All(ClientTables.Has)) return null;

        var versions = new Dictionary<int, TreeVersion>();
        {
            int row = 0;
            foreach (var r in ClientTables.Table("AlternateTreeVersions"))
            {
                int key = row++;
                if (key == 0) continue;
                versions[key] = new(key, Bool(r, "__col1"), Bool(r, "__col2"),
                    Int(r, "__col3"), Int(r, "__col4"), Int(r, "__col5"), Int(r, "__col6"),
                    Int(r, "__col7"), Int(r, "__col8"), Int(r, "__col9"));
            }
        }

        var skills = new Dictionary<(int, int), List<AltSkill>>();
        var keystones = new Dictionary<(int, int, int), AltSkill>();
        {
            int row = 0;
            foreach (var r in ClientTables.Table("AlternatePassiveSkills"))
            {
                var types = Ints(r, "PassiveType");
                var skill = new AltSkill(row++, Str(r, "Id"), Str(r, "Name"), Int(r, "AlternateTreeVersionsKey"),
                    types, Ints(r, "StatsKeys"),
                    [Int(r, "Stat1Min"), Int(r, "Stat2Min")], [Int(r, "Stat1Max"), Int(r, "Stat2Max")],
                    Int(r, "SpawnWeight"), Int(r, "__col18"), Int(r, "__col24"), Int(r, "RandomMin"), Int(r, "RandomMax"));
                foreach (int type in types)
                {
                    if (!skills.TryGetValue((skill.TreeVersion, type), out var list))
                        skills[(skill.TreeVersion, type)] = list = [];
                    list.Add(skill);
                }
                if (types.Contains(4))
                    keystones.TryAdd((skill.TreeVersion, skill.ConquerorIndex, skill.ConquerorVersion), skill);
            }
        }

        var additions = new Dictionary<(int, int), List<AltAddition>>();
        {
            int row = 0;
            foreach (var r in ClientTables.Table("AlternatePassiveAdditions"))
            {
                var addition = new AltAddition(row++, Str(r, "Id"), Int(r, "AlternateTreeVersionsKey"),
                    Ints(r, "PassiveType"), Ints(r, "StatsKeys"),
                    [Int(r, "Stat1Min"), Int(r, "__col6")], [Int(r, "Stat1Max"), Int(r, "__col7")],
                    Int(r, "SpawnWeight"));
                foreach (int type in addition.PassiveTypes)
                {
                    if (!additions.TryGetValue((addition.TreeVersion, type), out var list))
                        additions[(addition.TreeVersion, type)] = list = [];
                    list.Add(addition);
                }
            }
        }

        return new(versions,
            skills.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
            additions.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
            keystones);
    }

    static string Str(ClientRow e, string name) => e.Has(name) ? e.TextOrNull(name) ?? "" : "";

    static int Int(ClientRow e, string name) => e.Has(name) ? e.IntOrNull(name) ?? 0 : 0;

    static bool Bool(ClientRow e, string name) => e.Has(name) && e.BoolOrNull(name) == true;

    static int[] Ints(ClientRow e, string name) => e.Ints(name);
}

/// <summary>The client's TinyMT32 generator, with the bounded-draw rules of both the Legion and Abyss jewels.</summary>
public sealed class TinyMt32
{
    const uint InitialStateConstant0 = 0x40336050, InitialStateConstant1 = 0xCFA3723C,
        InitialStateConstant2 = 0x3CAC5F6F, InitialStateConstant3 = 0x3793FDFF;
    const uint TinyMT32SH0 = 1, TinyMT32SH1 = 10, TinyMT32Mask = 0x7FFFFFFF,
        TinyMT32Alpha = 0x19660D, TinyMT32Bravo = 0x5D588B65;

    readonly uint[] state = new uint[4];
    readonly bool abyss;

    public TinyMt32(uint graphId, uint seed) : this(graphId, seed, abyss: false) { }

    internal TinyMt32(uint graphId, uint seed, bool abyss)
    {
        this.abyss = abyss;
        state[0] = InitialStateConstant0;
        state[1] = InitialStateConstant1;
        state[2] = InitialStateConstant2;
        state[3] = InitialStateConstant3;
        Initialize(graphId, seed);
    }

    internal TinyMt32(uint seed)
    {
        abyss = true;
        state[0] = seed;
        state[1] = 0x8F7011EE;
        state[2] = 0xFC78FF1F;
        state[3] = InitialStateConstant3;
        for (uint i = 1; i < 8; i++)
        {
            uint previous = state[(i - 1) & 3];
            state[i & 3] ^= unchecked(i + 1812433253u * (previous ^ (previous >> 30)));
        }
        for (int i = 0; i < 8; i++) GenerateNextState();
    }

    void Initialize(uint graphId, uint seed)
    {
        uint index = 1;
        for (int i = 0; i < 2; i++)
        {
            uint round = ManipulateAlpha(state[index % 4] ^ state[(index + 1) % 4] ^ state[(index + 3) % 4]);
            state[(index + 1) % 4] += round;
            round += (i == 0 ? graphId : seed) + index;
            state[(index + 2) % 4] += round;
            state[index % 4] = round;
            index = (index + 1) % 4;
        }
        for (int i = 0; i < 5; i++)
        {
            uint round = ManipulateAlpha(state[index % 4] ^ state[(index + 1) % 4] ^ state[(index + 3) % 4]);
            state[(index + 1) % 4] += round;
            round += index;
            state[(index + 2) % 4] += round;
            state[index % 4] = round;
            index = (index + 1) % 4;
        }
        for (int i = 0; i < 4; i++)
        {
            uint round = ManipulateBravo(state[index % 4] + state[(index + 1) % 4] + state[(index + 3) % 4]);
            state[(index + 1) % 4] ^= round;
            round -= index;
            state[(index + 2) % 4] ^= round;
            state[index % 4] = round;
            index = (index + 1) % 4;
        }
        for (int i = 0; i < 8; i++) GenerateNextState();
    }

    public uint Generate(uint min, uint max)
    {
        uint a = unchecked(min + 0x80000000), b = unchecked(max + 0x80000000);
        uint roll = GenerateSingle(unchecked(b - a + 1));
        return unchecked(roll + a + 0x80000000);
    }

    public uint GenerateSingle(uint exclusiveMaximum)
    {
        if (exclusiveMaximum == 0 || abyss && exclusiveMaximum == 1) return 0;
        if (!abyss) return GenerateUInt() % exclusiveMaximum;
        ulong limit = (1UL << 32) / exclusiveMaximum * exclusiveMaximum;
        uint value;
        do value = GenerateUInt(); while (value >= limit);
        return value % exclusiveMaximum;
    }

    uint GenerateUInt()
    {
        GenerateNextState();
        return Temper();
    }

    void GenerateNextState()
    {
        uint a = state[3];
        uint b = ((state[0] & TinyMT32Mask) ^ state[1]) ^ state[2];
        a ^= a << (int)TinyMT32SH0;
        b ^= (b >> (int)TinyMT32SH0) ^ a;
        state[0] = state[1];
        state[1] = state[2];
        state[2] = a ^ (b << (int)TinyMT32SH1);
        state[3] = b;
        state[1] ^= unchecked((uint)-(int)(b & 1)) & 0x8F7011EE;
        state[2] ^= unchecked((uint)-(int)(b & 1)) & 0xFC78FF1F;
    }

    uint Temper()
    {
        uint b = state[0] + (state[2] >> 8);
        uint a = state[3] ^ b;
        return a ^ (unchecked((uint)-(int)(b & 1)) & 0x3793FDFF);
    }

    static uint ManipulateAlpha(uint value) => unchecked((value ^ (value >> 27)) * TinyMT32Alpha);
    static uint ManipulateBravo(uint value) => unchecked((value ^ (value >> 27)) * TinyMT32Bravo);
}
