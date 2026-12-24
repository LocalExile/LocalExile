using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Split Personality's socket effect along the shortest allocated path, including nested cluster rings.</summary>
public static class JewelPathEffects
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadJewelPathEffectsData()
    {
        Graph = PassiveGraphs.Links(AscendancyCatalog.NormalGraph);
        Starts = LoadStarts();
        PureTalentWord = RadiusJewelCatalogue.WordHash("Pure Talent", "data");
        ReplicaPureTalentWord = RadiusJewelCatalogue.WordHash("Replica Pure Talent", "data");
    }

    public const uint EffectStat = Stat.LocalJewelPlusPctEffectPerPassiveBetweenJewelAndClassStart;
    const int Expansion = 1 << 16;
    // The ordinary graph; another family's comes from its loaded module.
    static Dictionary<ushort, HashSet<ushort>> Graph = default!;
    static Dictionary<int, ushort> Starts = default!;
    static uint? PureTalentWord;
    static uint? ReplicaPureTalentWord;

    // Classes use Characters.IntegerId. The Mods IDs also supply the fixed rolls for jewels saved before
    // the catalog included their explicit modifiers.
    static readonly (int Class, uint Local, uint Granted, string Mod)[] PureTalentEffects =
    [
        (0, Stat.LocalUniqueJewelAdditionalAllAttributesWithPassiveTreeConnectedToScionStart,
            Stat.AdditionalAllAttributes, "StarterPassiveTreeJewelUnique__6"),
        (1, Stat.LocalUniqueJewelMeleeSkillsAreaOfEffectPlusPctWithPassiveTreeConnectedToMarauderStart,
            Stat.MeleeSkillsAreaOfEffectPlusPct, "StarterPassiveTreeJewelUnique__7"),
        (2, Stat.LocalUniqueJewelMovementSpeedPlusPctWithPassiveTreeConnectedToRangerStart,
            Stat.BaseMovementVelocityPlusPct, "StarterPassiveTreeJewelUnique__2"),
        (3, Stat.LocalUniqueJewelManaRegenerationRatePerMinutePctWithPassiveTreeConnectedToWitchStart,
            Stat.ManaRegenerationRatePerMinutePct, "StarterPassiveTreeJewelUnique__4"),
        (4, Stat.LocalUniqueJewelLifeLeechFromAttackDamagePermyriadWithPassiveTreeConnectedToDuelistStart,
            Stat.BaseLifeLeechFromAttackDamagePermyriad, "StarterPassiveTreeJewelUnique__1_"),
        (5, Stat.LocalUniqueJewelElementalPenetrationPctWithPassiveTreeConnectedToTemplarStart,
            Stat.BasePenetrateElementalResistancesPct, "StarterPassiveTreeJewelUnique__5"),
        (6, Stat.LocalUniqueJewelAdditionalCriticalStrikeChancePermyriadWithPassiveTreeConnectedToShadowStart,
            Stat.AdditionalBaseCriticalStrikeChance, "StarterPassiveTreeJewelUnique__3"),
    ];

    // Replica Pure Talent swaps the seven class rewards: one source stat per class, mapping to one or two native stats.
    // Characters.IntegerId: 0 Scion, 1 Marauder, 2 Ranger, 3 Witch, 4 Duelist, 5 Templar, 6 Shadow.
    static readonly (int Class, uint Local, (uint Key, int Multiplier)[] Granted, string Mod)[] ReplicaPureTalentEffects =
    [
        (1, Stat.LocalUniqueJewelLifeRegenerationRatePerMinutePctWithPassiveTreeConnectedToMarauderStart,
            [(Stat.LifeRegenerationRatePerMinutePct, 1)], "StarterPassiveJewelUnique__8"),
        (4, Stat.LocalUniqueJewelMeleeRangePlusWithPassiveTreeConnectedToDuelistStart,
            [(Stat.MeleeRangePlus, 1)], "StarterPassiveJewelUnique__9_"),
        (2, Stat.LocalUniqueJewelFlaskChargesGainedPlusPctWithPassiveTreeConnectedToRangerStart,
            [(Stat.FlaskChargesGainedPlusPct, 1)], "StarterPassiveJewelUnique__10__"),
        (6, Stat.LocalUniqueJewelAttackAndCastSpeedPlusPctWithPassiveTreeConnectedToShadowStart,
            [(Stat.AttackAndCastSpeedPlusPct, 1)], "StarterPassiveJewelUnique__11__"),
        (3, Stat.LocalUniqueJewelSkillEffectDurationPlusPctWithPassiveTreeConnectedToWitchStart,
            [(Stat.SkillEffectDurationPlusPct, 1)], "StarterPassiveJewelUnique__12__"),
        (5, Stat.LocalUniqueJewelSpellAndAttackBlockPctWithPassiveTreeConnectedToTemplarStart,
            [(Stat.AdditionalBlockPct, 1), (Stat.BaseSpellBlockPct, 1)], "StarterPassiveJewelUnique__13"),
        (0, Stat.LocalUniqueJewelDamagePlusPctWithPassiveTreeConnectedToScionStart,
            [(Stat.DamagePlusPct, 1)], "StarterPassiveJewelUnique__14_"),
    ];

    static Dictionary<int, ushort> LoadStarts() =>
        ClientTables.Table("PassiveSkills")
        .SelectMany(p => p.Ints("Characters").Select(c => (Class: ClientTables.Table("Characters")[c].Int("IntegerId"),
            Node: checked((ushort)p.Int("PassiveSkillGraphId")))))
        .ToDictionary(p => p.Class, p => p.Node);

    internal static ushort? ClassStart(int cls) => Starts.TryGetValue(cls, out ushort start) ? start : null;

    sealed record Cache(PassiveTree Tree, ItemCatalog Catalog, AscendancyFamily Family, int Class,
        ushort[] Nodes, ushort[] Clusters, InventoryItem[] Jewels, Dictionary<int, int> Counts)
    {
        public bool Matches(PassiveTree tree, ItemCatalog catalog, AscendancyFamily family, int cls,
            ushort[] nodes, ushort[] clusters, IReadOnlyList<InventoryItem> jewels) =>
            ReferenceEquals(Tree, tree) && ReferenceEquals(Catalog, catalog) && Family == family && Class == cls
            && Nodes.AsSpan().SequenceEqual(nodes) && Clusters.AsSpan().SequenceEqual(clusters)
            && Jewels.Length == jewels.Count && Jewels.Zip(jewels).All(p => p.First.Id == p.Second.Id
                && p.First.X == p.Second.X && ReferenceEquals(p.First.Item, p.Second.Item));
    }
    static readonly Store<Player, Cache> Caches = new();

    public static Dictionary<int, int> PathCounts(Player player, PassiveTree tree, ItemCatalog catalog,
        AscendancyFamily family, ushort[] nodes, ushort[] clusters, IReadOnlyList<InventoryItem> jewels)
    {
        int cls = Program.Skills.ClassFor(player.Character.ClassRow).IntegerId;
        if (!Caches.TryGetValue(player, out var cache) || !cache.Matches(tree, catalog, family, cls, nodes, clusters, jewels))
        {
            var counts = Counts(tree, family, cls, nodes, clusters, jewels);
            cache = new(tree, catalog, family, cls, [.. nodes], [.. clusters], [.. jewels], counts);
            Caches.AddOrUpdate(player, cache);
        }
        return cache.Counts;
    }

    public static List<InventoryItem> Apply(Player player, PassiveTree tree, ItemCatalog catalog,
        AscendancyFamily family, ushort[] nodes, ushort[] clusters, IReadOnlyList<InventoryItem> jewels,
        List<InventoryItem> active)
    {
        var targets = active.Select(j => (Jewel: j, Percent: ItemModStats.Local(j.Item, catalog.Mods).GetValueOrDefault(EffectStat)))
            .Where(j => j.Percent != 0).ToArray();
        if (targets.Length == 0) return active;
        var counts = PathCounts(player, tree, catalog, family, nodes, clusters, jewels);
        var scaled = targets.ToDictionary(t => t.Jewel.Id, t => Scale(t.Jewel.Item, catalog.Mods,
            (long)t.Percent * counts.GetValueOrDefault(t.Jewel.X)));
        return [.. active.Select(j => scaled.TryGetValue(j.Id, out var item) ? j with { Item = item } : j)];
    }

    internal static IReadOnlyList<(uint Key, int Value)> PureTalentStats(PassiveTree tree, ModCatalog mods,
        AscendancyFamily family, int cls, IReadOnlySet<ushort> allocated, IReadOnlyList<InventoryItem> jewels)
    {
        if ((PureTalentWord is null && ReplicaPureTalentWord is null) || !Starts.TryGetValue(cls, out ushort start))
            return [];

        var links = family == AscendancyFamily.Normal ? Graph : AscendancyPolicies.Tree(family)?.Links ?? [];
        var reached = new HashSet<ushort> { start };
        foreach (ushort node in allocated)
            if (tree.Find(node) is { IsAscendancy: true } ascendancy)
                foreach (var (key, value) in ascendancy.Stats)
                    if (key == Stat.DisplayCanTakeCharacterStartPoint && Starts.TryGetValue(value, out ushort granted))
                        reached.Add(granted);

        var queue = new Queue<ushort>(reached);
        while (queue.TryDequeue(out ushort node))
            if (links.TryGetValue(node, out var neighbors))
                foreach (ushort next in neighbors)
                    if (allocated.Contains(next) && tree.Find(next) is { IsAscendancy: false, IsStart: false,
                        IsMastery: false, IsProxy: false, IsExpansion: false } && reached.Add(next))
                        queue.Enqueue(next);

        bool ClassConnected(int characterClass)
        {
            if (!Starts.TryGetValue(characterClass, out ushort classStart) || !links.TryGetValue(classStart, out var neighbors))
                return false;
            foreach (ushort node in neighbors)
                if (reached.Contains(node) && tree.Find(node) is { IsStart: false, IsNotable: false,
                    IsKeystone: false, IsJewelSocket: false })
                    return true;
            return false;
        }

        var result = new List<(uint Key, int Value)>();
        void AddEffect(Item jewel, int characterClass, uint input, IReadOnlyList<(uint Key, int Multiplier)> outputs, string mod)
        {
            if (!ClassConnected(characterClass)) return;
            var local = ItemModStats.Local(jewel, mods);
            int value = local.TryGetValue(input, out int roll) ? roll : mods.ById(mod)?.Stats.FirstOrDefault()?.Min ?? 0;
            if (value == 0) return;
            foreach (var (output, multiplier) in outputs)
                result.Add((output, value * multiplier));
        }

        if (PureTalentWord is uint pureTalent && jewels.FirstOrDefault(j =>
                j.Item.Rarity == ItemRarity.Unique && j.Item.NameWords.Contains(pureTalent)) is { } baseJewel)
            foreach (var (characterClass, input, output, mod) in PureTalentEffects)
                AddEffect(baseJewel.Item, characterClass, input, [(output, 1)], mod);

        if (ReplicaPureTalentWord is uint replica && jewels.FirstOrDefault(j =>
                j.Item.Rarity == ItemRarity.Unique && j.Item.NameWords.Contains(replica)) is { } replicaJewel)
            foreach (var (characterClass, input, outputs, mod) in ReplicaPureTalentEffects)
                AddEffect(replicaJewel.Item, characterClass, input, outputs, mod);

        return result;
    }

    public static Dictionary<int, int> Counts(PassiveTree tree, AscendancyFamily family, int cls,
        IEnumerable<ushort> ordinary, IEnumerable<ushort> clusters, IReadOnlyList<InventoryItem> jewels)
    {
        var result = new Dictionary<int, int>();
        if (ClassStart(cls) is not { } start) return result;
        var allocated = ordinary.Where(n => tree.Find(n) is { IsAscendancy: false, IsMastery: false,
            IsProxy: false, IsExpansion: false }).Select(n => (int)n).ToHashSet();
        allocated.Add(start);
        allocated.UnionWith(clusters.Select(n => Expansion + n));
        // Copy only the allocated ordinary subgraph; never bridge an unallocated node or mastery.
        var graph = new Dictionary<int, HashSet<int>>();
        void Edge(int a, int b)
        {
            if (!allocated.Contains(a) || !allocated.Contains(b)) return;
            if (!graph.TryGetValue(a, out var x)) graph[a] = x = [];
            if (!graph.TryGetValue(b, out var y)) graph[b] = y = [];
            x.Add(b); y.Add(a);
        }
        var links = family == AscendancyFamily.Normal ? Graph : AscendancyPolicies.Tree(family)?.Links ?? [];
        foreach (int n in allocated.Where(n => n < Expansion))
            foreach (ushort adjacent in links.GetValueOrDefault((ushort)n) ?? []) Edge(n, adjacent);
        var layouts = jewels.Where(j => !tree.IsAtlasJewelSlot(j.X))
            .Select(j => (j.X, Layout: ClusterJewelLayout.For(j.X, j.Item)))
            .Where(p => p.Layout is not null).ToDictionary(p => (int)p.X, p => p.Layout!);
        foreach (var (cell, layout) in layouts)
        {
            int[] ring = layout.ByOffset.Keys.Order().ToArray();
            for (int i = 0; i < ring.Length; i++)
                if (ring.Length > 1) Edge(Expansion + layout.Base + ring[i], Expansion + layout.Base + ring[(i + 1) % ring.Length]);
            int? parent = tree.JewelNodeForSlot(cell) is ushort root ? root
                : ClusterJewelLayout.TryFindParent(tree, layouts, cell, out var parentLayout, out int offset)
                    ? Expansion + parentLayout.Base + offset : null;
            if (parent is int from) Edge(from, Expansion + layout.Base + layout.EntryOffset);
        }
        var distance = new Dictionary<int, int> { [start] = 0 };
        var queue = new Queue<int>(); queue.Enqueue(start);
        while (queue.TryDequeue(out int n))
            foreach (int next in graph.GetValueOrDefault(n) ?? [])
                if (distance.TryAdd(next, distance[n] + 1)) queue.Enqueue(next);
        foreach (var jewel in jewels)
        {
            if (tree.IsAtlasJewelSlot(jewel.X)) continue;
            int? socket = tree.JewelNodeForSlot(jewel.X) is ushort root ? root
                : ClusterJewelLayout.TryFindParent(tree, layouts, jewel.X, out var layout, out int offset)
                    ? Expansion + layout.Base + offset : null;
            // The class start and the socket containing this jewel are not passives between the two endpoints.
            if (socket is int node && distance.TryGetValue(node, out int length)) result[jewel.X] = Math.Max(0, length - 1);
        }
        return result;
    }

    static Item Scale(Item item, ModCatalog mods, long percent) => percent == 0 ? item : item with
    {
        Mods = [.. item.Mods.Select(m => mods.ByHash(m.Hash) is { } row ? m with
        {
            Values = [.. m.Values.Select((v, i) => i < row.Stats.Count && !row.Stats[i].Local
                ? (int)Math.Clamp(decimal.Floor((decimal)v * (100m + percent) / 100m), int.MinValue, int.MaxValue) : v)]
        } : m)],
        RequiredLevel = item.RequiredLevel
    };
}
