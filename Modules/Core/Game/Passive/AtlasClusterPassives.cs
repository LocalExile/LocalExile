using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Dynamic Atlas cluster jewel subgraph connectivity and stat synthesis.
///
/// An Atlas cluster jewel sits in <c>PassiveJewels1</c> at a cell whose <c>PassiveJewelSlots.Slot</c> points to an
/// <c>atlas_*</c> passive node (<see cref="PassiveTree.AtlasJewelNodeForSlot"/>). Validated IDs do not collide with
/// static Atlas graph IDs and travel directly in <c>S->C 0x003d</c> and <c>C->S 0x003e / 0x003f</c> and persist in
/// each Atlas preset's <c>List&lt;ushort&gt;</c>.
/// </summary>
public static class AtlasClusterPassives
{
    public sealed record ActiveAtlasCluster(int Cell, ushort SocketNode, ClusterJewelLayout.Layout Layout, Item Jewel);

    readonly record struct AlsoGrantEntry(string Owner, int Rank, uint SourceStat, uint TargetStat, long Token, long Sequence);
    readonly record struct MarkerStatEntry(string Owner, int Rank, uint StatId, long Token, long Sequence);

    static readonly object AlsoGrantGate = new();
    static readonly List<AlsoGrantEntry> AlsoGrantEntries = [];
    static FrozenDictionary<uint, AlsoGrantEntry[]> AlsoGrantStats = FrozenDictionary<uint, AlsoGrantEntry[]>.Empty;
    static long _nextAlsoGrantToken;
    static long _nextAlsoGrantSequence;

    static readonly object MarkerStatGate = new();
    static readonly List<MarkerStatEntry> MarkerStatEntries = [];
    static MarkerStatEntry[] MarkerStatSnapshot = [];
    static long _nextMarkerStatToken;
    static long _nextMarkerStatSequence;
    static long _markerStatRevision;

    static readonly IDisposable NoOpDisposable = new AlsoGrantRegistration(() => { });

    /// <summary>Opt-in Atlas cluster marker stat ID (0 = disabled, matching client-extender
    /// <c>nm_atlas_cluster_set_marker_stat_id</c>). Global only (ModuleRank/ModRank), layered by
    /// <c>(Rank, Sequence)</c> with per-handle restore on dispose; configure via <see cref="SetMarkerStatId"/>.
    /// Note: <c>LECE#106</c>'s native C ABI (<c>nativemods_abi.h</c>) has no <c>Rank</c> parameter and no exported
    /// per-override pop API — it uses session-scoped last-writer-wins cleared on
    /// <c>atlas_cluster_reset_registrations</c>.</summary>
    public static uint MarkerStatId
    {
        get
        {
            var snapshot = Volatile.Read(ref MarkerStatSnapshot);
            return snapshot.Length > 0 ? snapshot[^1].StatId : 0;
        }
    }

    internal static long MarkerStatRevision => Volatile.Read(ref _markerStatRevision);

    /// <summary>Registers an opt-in Atlas cluster marker stat ID owned by <paramref name="owner"/> so
    /// <see cref="GameEventOwners.Release"/> cleans it up on unload/reload; disposing the returned handle removes only
    /// that registration and restores the prior active marker. Only global
    /// (<see cref="GameEventOwners.ModuleRank"/> / <see cref="GameEventOwners.ModRank"/>) owners are supported, layered
    /// by <c>(Rank, Sequence)</c>. Passing <c>0</c> returns a shared no-op handle. Unlike Core, <c>LECE#106</c>'s
    /// <c>nm_atlas_cluster_set_marker_stat_id</c> has no <c>Rank</c> parameter and no exported per-override pop API
    /// (session-scoped last-writer-wins, cleared on <c>atlas_cluster_reset_registrations</c>).</summary>
    public static IDisposable SetMarkerStatId(string owner, uint statId)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        int rank = ModHost.RankOf(owner) ?? GameEventOwners.ModuleRank;
        if (rank is not (GameEventOwners.ModuleRank or GameEventOwners.ModRank))
            throw new ArgumentException($"Atlas cluster marker stat owner '{owner}' has unsupported rank {rank}; only global ModuleRank ({GameEventOwners.ModuleRank}) and ModRank ({GameEventOwners.ModRank}) owners are supported.", nameof(owner));
        if (statId == 0) return NoOpDisposable;
        long token = Interlocked.Increment(ref _nextMarkerStatToken);
        long sequence = Interlocked.Increment(ref _nextMarkerStatSequence);
        var added = new MarkerStatEntry(owner, rank, statId, token, sequence);
        lock (MarkerStatGate)
        {
            MarkerStatEntries.Add(added);
            RebuildMarkerStatSnapshotLocked();
        }
        Interlocked.Increment(ref _markerStatRevision);
        SourceRevisionClock.Bump();
        var handle = new AlsoGrantRegistration(() =>
        {
            bool removed;
            lock (MarkerStatGate)
            {
                removed = MarkerStatEntries.RemoveAll(e => e.Token == token) > 0;
                if (removed) RebuildMarkerStatSnapshotLocked();
            }
            if (removed)
            {
                Interlocked.Increment(ref _markerStatRevision);
                SourceRevisionClock.Bump();
            }
        });
        return GameEventOwners.Own(owner, handle);
    }

    static void RebuildMarkerStatSnapshotLocked()
    {
        if (MarkerStatEntries.Count == 0)
        {
            Volatile.Write(ref MarkerStatSnapshot, []);
            return;
        }
        var sorted = new List<MarkerStatEntry>(MarkerStatEntries);
        sorted.Sort((a, b) =>
        {
            int byRank = a.Rank.CompareTo(b.Rank);
            return byRank != 0 ? byRank : a.Sequence.CompareTo(b.Sequence);
        });
        Volatile.Write(ref MarkerStatSnapshot, [.. sorted]);
    }

    /// <summary>Whether <paramref name="theme"/> classifies <paramref name="jewel"/> as an Atlas cluster jewel, via
    /// the theme itself (<c>SkillType == 1 || Id.StartsWith("atlas_")</c>) or the opt-in
    /// <see cref="MarkerStatId"/>.</summary>
    internal static bool IsAtlasTheme(ClusterJewels.Theme? theme, Item jewel, ItemCatalog? itemCatalog = null)
    {
        if (theme is { IsAtlas: true }) return true;
        uint marker = MarkerStatId;
        if (marker == 0) return false;
        var mods = (itemCatalog ?? Program.Items).Mods;
        foreach (var mod in jewel.Mods)
            if (mods.ByHash(mod.Hash) is { } row)
                for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                    if (row.Stats[i].Id == marker && mod.Values[i] != 0)
                        return true;
        return false;
    }

    /// <summary>Registers mappings from local "also grant" stat IDs on Atlas cluster jewels to the Atlas map stat
    /// IDs they grant. Target stat values are forwarded raw without applying the small-node effect multiplier,
    /// matching stock client behaviour (<c>sub_141F18A00</c>) and <c>LECE#106</c>. Owned by <paramref name="owner"/>
    /// so <see cref="GameEventOwners.Release"/> cleans them up on unload; disposing the returned handle also
    /// unregisters only that registration (safe across double-register). Core layers entries by <c>(Rank, Sequence)</c>;
    /// note that <c>LECE#106</c>'s <c>nm_atlas_cluster_register_also_grant</c> uses flat sequence last-writer-wins
    /// (no <c>Rank</c> parameter) and clears via <c>nm_atlas_cluster_clear_also_grants</c> /
    /// <c>atlas_cluster_reset_registrations</c>.</summary>
    public static IDisposable RegisterAlsoGrantStats(string owner, IReadOnlyDictionary<uint, uint> mappings)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        ArgumentNullException.ThrowIfNull(mappings);
        if (mappings.Count == 0) return NoOpDisposable;
        int rank = ModHost.RankOf(owner) ?? GameEventOwners.ModuleRank;
        long token = Interlocked.Increment(ref _nextAlsoGrantToken);
        var added = new List<AlsoGrantEntry>(mappings.Count);
        foreach (var (source, target) in mappings)
        {
            if (source == 0 || target == 0 || source == target)
                throw new ArgumentException($"Invalid also-grant mapping {source} -> {target}: stat IDs must be non-zero and distinct.", nameof(mappings));
            long sequence = Interlocked.Increment(ref _nextAlsoGrantSequence);
            added.Add(new AlsoGrantEntry(owner, rank, source, target, token, sequence));
        }
        if (added.Count > 0)
        {
            lock (AlsoGrantGate)
            {
                AlsoGrantEntries.AddRange(added);
                RebuildAlsoGrantSnapshotLocked();
            }
            SourceRevisionClock.Bump();
        }
        var handle = new AlsoGrantRegistration(() =>
        {
            if (added.Count == 0) return;
            bool removed = false;
            lock (AlsoGrantGate)
            {
                removed = AlsoGrantEntries.RemoveAll(e => e.Token == token) > 0;
                if (removed) RebuildAlsoGrantSnapshotLocked();
            }
            if (removed) SourceRevisionClock.Bump();
        });
        return GameEventOwners.Own(owner, handle);
    }

    static void RebuildAlsoGrantSnapshotLocked()
    {
        if (AlsoGrantEntries.Count == 0)
        {
            Volatile.Write(ref AlsoGrantStats, FrozenDictionary<uint, AlsoGrantEntry[]>.Empty);
            return;
        }
        var grouped = new Dictionary<uint, List<AlsoGrantEntry>>(AlsoGrantEntries.Count);
        foreach (var entry in AlsoGrantEntries)
        {
            if (!grouped.TryGetValue(entry.SourceStat, out var list))
                grouped[entry.SourceStat] = list = [];
            list.Add(entry);
        }
        var dict = new Dictionary<uint, AlsoGrantEntry[]>(grouped.Count);
        foreach (var (source, list) in grouped)
        {
            // Sort ascending by (Rank, Sequence) so backward scan picks highest Rank, tie-broken by latest registration.
            list.Sort((a, b) =>
            {
                int byRank = a.Rank.CompareTo(b.Rank);
                return byRank != 0 ? byRank : a.Sequence.CompareTo(b.Sequence);
            });
            dict[source] = [.. list];
        }
        Volatile.Write(ref AlsoGrantStats, dict.ToFrozenDictionary());
    }

    sealed class AlsoGrantRegistration(Action remove) : IDisposable
    {
        int _disposed;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) remove(); }
    }

    static int ScaleSmall(long value, int effect) =>
        (int)Math.Clamp(Math.Floor((double)value * effect / 100.0), int.MinValue, int.MaxValue);

    /// <summary>Enumerates socketed Atlas cluster jewels whose socket node is allocated in <paramref name="allocated"/>.</summary>
    public static List<ActiveAtlasCluster> ActiveJewels(Player player, IReadOnlyCollection<ushort> allocated) =>
        ActiveJewels(player, allocated, itemCatalog: null);

    internal static List<ActiveAtlasCluster> ActiveJewels(Player player, IReadOnlyCollection<ushort> allocated, ItemCatalog? itemCatalog)
    {
        if (Passives.AtlasJewelSlots.Count == 0) return [];
        var catalog = Program.LeagueFor(player).HardMode ? Game.HardModeAtlasPassives : Game.AtlasPassiveNodes;
        return ActiveJewels(Game.ItemsOf(player), allocated, catalog, itemCatalog ?? Game.ItemsFor(player));
    }

    // Only the Atlas theme supplies map stats. Character clusters and child sockets use a different tree.
    // When catalog is null (e.g. socket-fit checks without a player), validate against both standard and HardMode trees.
    internal static ClusterJewelLayout.Layout? LayoutFor(int cell, Item jewel, AtlasPassives? catalog = null, ItemCatalog? itemCatalog = null)
    {
        var tree = catalog ?? Game.AtlasPassiveNodes;
        var items = itemCatalog ?? Program.Items;
        bool checkHardMode = catalog is null && Game.HardModeAtlasPassives is { Loaded: true };
        if (!jewel.Identified || items.ByHash(jewel.TypeHash) is not { Cluster: { } cluster } type) return null;
        var theme = ClusterJewels.ThemeOf(type, jewel);
        string? themePassive = theme is not null && theme.Size == cluster.Size && IsAtlasTheme(theme, jewel, items) ? theme.Passive : null;
        if (themePassive is null
            || cluster.Size > Passives.ClusterCellSize(cell) || tree.FindById(themePassive) is null
            || (checkHardMode && Game.HardModeAtlasPassives.FindById(themePassive) is null)
            || ClusterJewelLayout.For(cell, jewel, tree, items) is not { } layout || layout.Base < 0 || layout.Base > ushort.MaxValue - layout.Total
            || layout.ByOffset.Count == 0
            || !layout.ByOffset.ContainsKey(layout.EntryOffset)) return null;
        bool singleKeystone = layout.ByOffset.Count == 1 && layout.ByOffset.Values.Single() == ClusterJewelLayout.Kind.Keystone;
        if (!singleKeystone && layout.ByOffset.Count != Game.ClusterNodeBudget(jewel, tree, items)) return null;
        if (layout.ByOffset.Any(kv =>
                kv.Value is not (ClusterJewelLayout.Kind.Small or ClusterJewelLayout.Kind.Notable
                    or ClusterJewelLayout.Kind.Keystone or ClusterJewelLayout.Kind.Socket)
                || tree.Find((ushort)(layout.Base + kv.Key)) is not null
                || (checkHardMode && Game.HardModeAtlasPassives.Find((ushort)(layout.Base + kv.Key)) is not null))) return null;
        return layout;
    }

    static int AtlasSocketDepth(int cell)
    {
        int cur = cell;
        for (int depth = 0; depth < 8; depth++)
        {
            if (Passives.AtlasJewelNodeForSlot(cur) is not null) return depth;
            if (Passives.ClusterParent(cur) is not int parent || parent == cur) return 99;
            cur = parent;
        }
        return 99;
    }

    static List<ActiveAtlasCluster> ActiveJewels(PlayerInventories items, IReadOnlyCollection<ushort> allocated, AtlasPassives catalog,
        ItemCatalog? itemCatalog = null)
    {
        var result = new List<ActiveAtlasCluster>();
        var byCell = new Dictionary<int, ActiveAtlasCluster>();
        foreach (var invItem in items.Items(PlayerInventories.PassiveJewels)
                     .Where(i => Passives.IsAtlasJewelSlot(i.X))
                     .OrderBy(i => AtlasSocketDepth(i.X))
                     .ThenBy(i => i.X))
        {
            ushort socketNode;
            if (Passives.AtlasJewelNodeForSlot(invItem.X) is ushort treeSocket)
            {
                socketNode = treeSocket;
            }
            else if (Passives.ClusterParent(invItem.X) is int parentCell)
            {
                // Match TryClusterHost & ClusterJewelLayout.Build: a medium jewel in an outer large socket opens its
                // child socket on the middle child's grandchild cell while the intermediate medium cell stays empty.
                if (byCell.TryGetValue(parentCell, out var parent)
                    && parent.Layout.ChildSockets.TryGetValue(invItem.X, out int childOffset))
                    socketNode = (ushort)(parent.Layout.Base + childOffset);
                else if (Passives.ClusterParent(parentCell) is int grandCell
                         && byCell.TryGetValue(grandCell, out var grand)
                         && grand.Layout.ChildSockets.TryGetValue(invItem.X, out int grandOffset))
                    socketNode = (ushort)(grand.Layout.Base + grandOffset);
                else continue;
            }
            else continue;
            if (!allocated.Contains(socketNode)) continue;
            if (LayoutFor(invItem.X, invItem.Item, catalog, itemCatalog) is not { } layout) continue;
            var entry = new ActiveAtlasCluster(invItem.X, socketNode, layout, invItem.Item);
            byCell[invItem.X] = entry;
            result.Add(entry);
        }
        return result;
    }

    /// <summary>Merges dynamic cluster ring edges (socket &lt;-&gt; entry, and consecutive present nodes around the ring)
    /// into <paramref name="baseLinks"/>. Returns <paramref name="baseLinks"/> unchanged when no Atlas cluster jewels
    /// are active.</summary>
    public static IReadOnlyDictionary<ushort, HashSet<ushort>> BuildClusterLinks(
        IReadOnlyDictionary<ushort, HashSet<ushort>> baseLinks,
        IReadOnlyList<ActiveAtlasCluster> activeJewels)
    {
        if (activeJewels.Count == 0) return baseLinks;
        var merged = new Dictionary<ushort, HashSet<ushort>>(baseLinks.Count + activeJewels.Count * 12);
        foreach (var (node, neighbors) in baseLinks)
            merged[node] = [.. neighbors];

        static void Connect(Dictionary<ushort, HashSet<ushort>> graph, ushort a, ushort b)
        {
            if (a == b) return;
            if (!graph.TryGetValue(a, out var sa)) graph[a] = sa = [];
            if (!graph.TryGetValue(b, out var sb)) graph[b] = sb = [];
            sa.Add(b);
            sb.Add(a);
        }

        foreach (var jewel in activeJewels)
        {
            var layout = jewel.Layout;
            var ringOffsets = layout.ByOffset
                .Where(kv => kv.Value != ClusterJewelLayout.Kind.None)
                .Select(kv => kv.Key)
                .OrderBy(offset => offset)
                .ToArray();
            if (ringOffsets.Length == 0) continue;

            ushort entryId = (ushort)(layout.Base + layout.EntryOffset);
            Connect(merged, jewel.SocketNode, entryId);

            if (ringOffsets.Length >= 2)
            {
                for (int i = 0; i < ringOffsets.Length; i++)
                {
                    ushort a = (ushort)(layout.Base + ringOffsets[i]);
                    ushort b = (ushort)(layout.Base + ringOffsets[(i + 1) % ringOffsets.Length]);
                    Connect(merged, a, b);
                }
            }
        }
        return merged;
    }

    // Use the same theme and HardMode vector for the tree, live maps and maps opened while their owner is offline.
    internal static List<AtlasPassives.Node> Resolve(AtlasPassives catalog, string owner, IReadOnlyCollection<ushort> allocated,
        LeagueRuntime? league = null, ItemCatalog? itemCatalog = null)
    {
        if (Passives.AtlasJewelSlots.Count == 0)
        {
            var plain = new List<AtlasPassives.Node>(allocated.Count);
            foreach (ushort id in allocated.Distinct())
                if (catalog.Find(id) is { } node)
                    plain.Add(node);
            return plain;
        }
        bool hasAtlasSlot = false;
        foreach (ushort slotNode in Passives.AtlasJewelSlots.Values)
            if (allocated.Contains(slotNode)) { hasAtlasSlot = true; break; }
        var resolvedItems = itemCatalog ?? Items;
        var active = hasAtlasSlot && PlayerInventories.TryFor(owner, resolvedItems) is { } items
            ? ActiveJewels(items, allocated, catalog, resolvedItems) : [];
        var nodes = new List<AtlasPassives.Node>(allocated.Count);
        foreach (ushort id in allocated.Distinct())
            if ((catalog.Find(id) ?? FindClusterNode(active, id, resolvedItems, catalog, league)) is { } node)
                nodes.Add(node);
        return nodes;
    }

    /// <summary>Whether <paramref name="nodeId"/> belongs to an active Atlas cluster jewel layout.</summary>
    public static bool ContainsClusterNode(IReadOnlyList<ActiveAtlasCluster> activeJewels, ushort nodeId)
    {
        foreach (var active in activeJewels)
        {
            int offset = nodeId - active.Layout.Base;
            if (offset >= 0 && offset < active.Layout.Total
                && active.Layout.ByOffset.TryGetValue(offset, out var kind)
                && kind != ClusterJewelLayout.Kind.None)
                return true;
        }
        return false;
    }

    /// <summary>Finds the cluster node for <paramref name="nodeId"/>. Passing <paramref name="items"/> resolves theme
    /// stats from the Atlas catalog; omitting it performs a layout-only lookup returning a synthetic node with empty
    /// stats.</summary>
    public static AtlasPassives.Node? FindClusterNode(IReadOnlyList<ActiveAtlasCluster> activeJewels, ushort nodeId, ItemCatalog? items = null) =>
        FindClusterNode(activeJewels, nodeId, items, items is null ? null : Game.AtlasPassiveNodes, league: null);

    public static AtlasPassives.Node? FindClusterNode(IReadOnlyList<ActiveAtlasCluster> activeJewels, ushort nodeId, ItemCatalog? items, LeagueRuntime? league) =>
        FindClusterNode(activeJewels, nodeId, items,
            items is null ? null : (league?.HardMode == true ? Game.HardModeAtlasPassives : Game.AtlasPassiveNodes), league);

    static bool TryResolveAlsoGrantTarget(FrozenDictionary<uint, AlsoGrantEntry[]> map, uint sourceStat, LeagueRuntime? league, out uint targetStat)
    {
        if (map.TryGetValue(sourceStat, out var candidates))
        {
            for (int i = candidates.Length - 1; i >= 0; i--)
            {
                var entry = candidates[i];
                bool applies = league is not null
                    ? GameEventOwners.AppliesTo(entry.Owner, entry.Rank, league)
                    : entry.Rank is GameEventOwners.ModuleRank or GameEventOwners.ModRank;
                if (applies)
                {
                    targetStat = entry.TargetStat;
                    return true;
                }
            }
        }
        targetStat = 0;
        return false;
    }

    static AtlasPassives.Node? FindClusterNode(IReadOnlyList<ActiveAtlasCluster> activeJewels, ushort nodeId, ItemCatalog? items, AtlasPassives? catalog, LeagueRuntime? league)
    {
        foreach (var active in activeJewels)
        {
            var layout = active.Layout;
            int offset = nodeId - layout.Base;
            if (offset < 0 || offset >= layout.Total) continue;
            if (!layout.ByOffset.TryGetValue(offset, out var kind) || kind == ClusterJewelLayout.Kind.None) continue;
            if (kind == ClusterJewelLayout.Kind.Socket)
            {
                string socketName = Game.ClusterSize(active.Jewel) == 1
                    ? "Small Cluster Jewel Socket"
                    : "Medium Cluster Jewel Socket";
                return new AtlasPassives.Node(nodeId, $"atlas_cluster_socket_{nodeId}", socketName,
                    false, false, []);
            }
            if (kind == ClusterJewelLayout.Kind.Notable)
            {
                if (layout.NotableOrders.TryGetValue(offset, out int notableOrder))
                {
                    var notables = ClusterJewelStats.Notables(active.Jewel, items);
                    if (notableOrder < notables.Count && ClusterJewelStats.SpecialSkillId(notables[notableOrder]) is { } notableId
                        && catalog?.FindById(notableId) is { } notableNode)
                        return notableNode with { GraphId = nodeId, IsNotable = true };
                }
                return new AtlasPassives.Node(nodeId, $"atlas_cluster_{nodeId}", $"Atlas Cluster {kind}",
                    true, false, []);
            }
            if (kind == ClusterJewelLayout.Kind.Keystone)
            {
                var keystones = ClusterJewelStats.KeystoneStats(active.Jewel, items);
                int keystoneOrder = layout.KeystoneOrders.TryGetValue(offset, out int order) ? order : 0;
                if (keystoneOrder < keystones.Count && ClusterJewelStats.SpecialSkillId(keystones[keystoneOrder]) is { } keystoneId
                    && catalog?.FindById(keystoneId) is { } keystoneNode)
                    return keystoneNode with { GraphId = nodeId, IsKeystone = true };
                return new AtlasPassives.Node(nodeId, $"atlas_cluster_{nodeId}", $"Atlas Cluster {kind}",
                    false, true, []);
            }
            if (items?.ByHash(active.Jewel.TypeHash) is { } type
                && ClusterJewels.ThemeOf(type, active.Jewel) is { } theme
                && catalog?.FindById(theme.Passive) is { } source)
            {
                var entries = ClusterJewelStats.Entries(active.Jewel, items);
                long effectSum = 100;
                foreach (var e in entries)
                    if (e.Stat == Stat.LocalAfflictionJewelSmallNodesHaveEffectPlusPct)
                        effectSum += e.Value;
                int effect = (int)Math.Clamp(effectSum, int.MinValue, int.MaxValue);
                var alsoGrantMap = Volatile.Read(ref AlsoGrantStats);
                bool hasAlsoGrant = alsoGrantMap.Count > 0 && entries.Any(e => e.Value != 0 && TryResolveAlsoGrantTarget(alsoGrantMap, e.Stat, league, out _));
                // Both branches keep unhooked synthesized stats in BaseStats so AtlasPassives.StatsHook runs once on read.
                var sourceStats = source.BaseStats;
                if (effect == 100 && !hasAlsoGrant)
                    return source with { GraphId = nodeId, Stats = sourceStats };
                var merged = new Dictionary<uint, long>(sourceStats.Count + (hasAlsoGrant ? 2 : 0));
                foreach (var (key, value) in sourceStats)
                    merged[key] = merged.GetValueOrDefault(key) + ScaleSmall(value, effect);
                if (hasAlsoGrant)
                    foreach (var (stat, value) in entries)
                        if (value != 0 && TryResolveAlsoGrantTarget(alsoGrantMap, stat, league, out uint targetKey))
                            // Forward raw value without small-node effect scaling, matching stock sub_141F18A00 & LECE#106.
                            merged[targetKey] = merged.GetValueOrDefault(targetKey) + value;
                return source with
                {
                    GraphId = nodeId,
                    Stats = [.. merged.Select(kv => (kv.Key, (int)Math.Clamp(kv.Value, int.MinValue, int.MaxValue)))],
                };
            }
            return new AtlasPassives.Node(nodeId, $"atlas_cluster_{nodeId}", $"Atlas Cluster {kind}",
                kind == ClusterJewelLayout.Kind.Notable, kind == ClusterJewelLayout.Kind.Keystone, []);
        }
        return null;
    }

    /// <summary>Counts how many expanded cluster nodes belonging to an Atlas cluster jewel at <paramref name="cell"/>
    /// are currently allocated across any of the player's Atlas presets.</summary>
    public static int AllocatedClusterNodesForCell(Player player, int cell, Item jewel)
    {
        var catalog = Program.LeagueFor(player).HardMode ? Game.HardModeAtlasPassives : Game.AtlasPassiveNodes;
        var allAllocated = player.Character.AtlasPassives.SelectMany(p => p);
        if (ClusterJewelLayout.For(cell, jewel, catalog, Game.ItemsFor(player)) is { } layout)
            return allAllocated.Count(id => id >= layout.Base && id < layout.Base + layout.Total && catalog.Find(id) is null);
        if (Passives.ClusterBlockBase(cell) is int block)
            return allAllocated.Count(id => id >= block && id < block + PassiveTree.LargeClusterRingSize && catalog.Find(id) is null);
        return 0;
    }
}
