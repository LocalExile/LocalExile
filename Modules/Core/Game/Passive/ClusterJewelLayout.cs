using GameServer.Core.Protocol.Instance;
using System.Text.Json;
using GameServer.Core;


/// <summary>
/// The client's cluster jewel layout: which node sits on each position of the id block it numbers for a pane cell.
///
/// Built from <c>PassiveTreeExpansionJewels.dat</c> (the template lists of smalls, notables and sockets per size),
/// <c>PassiveJewelSlots.dat</c>'s <c>StartIndices</c> and the client's own node-id function (Ghidra <c>FUN_141f15060</c>,
/// hooked live with Frida):
/// <list type="bullet">
/// <item>the block base is <c>39 * ClusterIndex</c> for a jewel in a tree socket (cell 20, index 5, uses 195), a child
/// of one adds <c>9 * its ClusterIndex + 12</c> (cell 51 -> 207, cell 53 -> 225) and a grandchild adds 6;</item>
/// <item>a tree-socket large jewel uses the template positions: <c>id = base + (start + templateIndex) % total</c>;</item>
/// <item>a jewel in an expansion cell is compressed onto half the ring (its nodes are drawn on the client's 16-slot
/// orbit, and <c>id = base + position / 2</c>): a 4-passive medium sits at indices 0, 3, 6, 9, its socket on the
/// template's socket index (6) and the others small passives.</item>
/// </list>
///
/// Measured with <c>scripts/re/frida/trace-cluster-ids.js</c> on the live client: a large 8/2 in cell 20 gives
/// 195..206 (socket 206/198, notables 196/200/204 and smalls 195/197/202), a medium 4/1 in cell 51 gives
/// 208/209/211 (smalls) and 212 (socket), the same medium in cell 53 gives 225/228/229 and 226.
/// </summary>
public static class ClusterJewelLayout
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadClusterJewelLayoutData()
    {
        Templates = LoadTemplates();
    }

    public enum Kind { None, Small, Notable, Socket, Keystone }

    public sealed record Layout(int Base, int Total, Dictionary<int, Kind> ByOffset, Dictionary<int, int> NotableOrders)
    {
        public int EntryOffset { get; init; }
        public IReadOnlyDictionary<int, int> ChildSockets { get; init; } = new Dictionary<int, int>();
        public IReadOnlyDictionary<int, int> KeystoneOrders { get; init; } = new Dictionary<int, int>();
    }

    sealed record Template(int[] Small, int[] Notable, int[] Socket, int Total);

    static Dictionary<int, Template> Templates = default!;

    static Dictionary<int, Template> LoadTemplates()
    {
        var templates = new Dictionary<int, Template>();
        if (!ClientTables.Has("PassiveTreeExpansionJewels")) return templates;
        foreach (var row in ClientTables.Table("PassiveTreeExpansionJewels"))
        {
            int size = row.Int("PassiveTreeExpansionJewelSizesKey");
            templates[size] = new(
                [.. row.Ints("SmallIndices")],
                [.. row.Ints("NotableIndices")],
                [.. row.Ints("SocketIndices")],
                row.Int("TotalIndices"));
        }
        return templates;
    }

    /// <summary>The cell's id block base: the six stock character tree sockets take <c>39 * ClusterIndex</c>
    /// (indices 0..5; cell 20, index 5, uses 195). Mod-added Atlas size-2 sockets must use <c>ClusterIndex &gt;= 6</c>
    /// so their 39-id blocks never overlap stock character sockets. A child of a tree socket adds
    /// <c>9 * its ClusterIndex + 12</c> (cell 51 -> 207, cell 53 -> 225) and a grandchild adds 6.</summary>
    static bool ValidParentIndex(int index) =>
        index >= 0 && index <= (ushort.MaxValue - PassiveTree.ClusterBlockSize) / PassiveTree.ClusterBlockSize;

    static int? Base(int cell)
    {
        bool isAtlasRoot = Program.Passives.AtlasJewelNodeForSlot(cell) is not null;
        if (Program.Passives.IsLargeJewelSlot(cell) || isAtlasRoot)
        {
            int index = Program.Passives.ClusterIndex(cell);
            if (!ValidParentIndex(index) || (isAtlasRoot && index < 6)) return null;
            return PassiveTree.ClusterBlockSize * index;
        }
        if (Program.Passives.ClusterParent(cell) is not int parent) return null;
        bool isAtlasParent = Program.Passives.AtlasJewelNodeForSlot(parent) is not null;
        if (Program.Passives.IsLargeJewelSlot(parent) || isAtlasParent)
        {
            int parentIndex = Program.Passives.ClusterIndex(parent);
            int childIndex = Program.Passives.ClusterIndex(cell);
            if (!ValidParentIndex(parentIndex) || (isAtlasParent && parentIndex < 6)) return null;
            if (childIndex < 0 || childIndex > 2) return null;
            return PassiveTree.ClusterBlockSize * parentIndex + 9 * childIndex + 12;
        }
        return Base(parent) is int up && up <= ushort.MaxValue - 6 ? up + 6 : null;
    }

    // The layouts already worked out, by the jewel (an Item never changes: a crafted or rerolled jewel is a new one) and
    // the cell, for the data they were built from (the tree, the templates, the item catalogue and the extra mods a hook
    // adds, whose stats give the jewel's counts). A RuleTable, so it empties with the module. Passive buffs, the item-stat lookup and the cluster checks ask for them many times a frame
    // (2026-12-05: 16% of a fighting Gateway's CPU with six cluster jewels).
    sealed class Built
    {
        public object? Tree, Shapes, Catalogue;
        public long Mods = -1, ExtraMods = -1, SpecialSkills = -1, MarkerStat = -1;
        public readonly Dictionary<(int Cell, AtlasPassives? Atlas), Layout?> ByCell = [];
        public bool For(object tree, object shapes, object catalogue, long mods, long extraMods, long specialSkills, long markerStat) =>
            ReferenceEquals(Tree, tree) && ReferenceEquals(Shapes, shapes) && ReferenceEquals(Catalogue, catalogue)
            && Mods == mods && ExtraMods == extraMods && SpecialSkills == specialSkills && MarkerStat == markerStat;
    }
    static readonly RuleTable<Item, Built> Layouts = new();

    /// <summary>The layout of the cluster jewel in this pane cell, or null when the cell's block is not known or the
    /// jewel's shape is not measured yet (the caller falls back to the count-based estimate). The layout is shared:
    /// callers only read it.</summary>
    public static Layout? For(int cell, Item jewel) => For(cell, jewel, atlasCatalog: null, itemCatalog: null);

    public static Layout? For(int cell, Item jewel, AtlasPassives? atlasCatalog, ItemCatalog? itemCatalog = null)
    {
        var resolvedItems = itemCatalog ?? Program.Items;
        object tree = Program.Passives, shapes = Templates, catalogue = resolvedItems;
        long mods = resolvedItems.Mods.Revision, extraMods = GameEvents.ItemExtraMods.Revision,
            specialSkills = ClusterJewelStats.SpecialSkillsRevision, markerStat = AtlasClusterPassives.MarkerStatRevision;
        var key = (cell, atlasCatalog);
        var built = Layouts.GetValue(jewel, static _ => new Built());
        lock (built)
        {
            if (!built.For(tree, shapes, catalogue, mods, extraMods, specialSkills, markerStat))
            {
                built.ByCell.Clear();
                (built.Tree, built.Shapes, built.Catalogue, built.Mods, built.ExtraMods, built.SpecialSkills, built.MarkerStat) =
                    (tree, shapes, catalogue, mods, extraMods, specialSkills, markerStat);
            }
            if (built.ByCell.TryGetValue(key, out var known)) return known;
        }
        var layout = Build(cell, jewel, atlasCatalog, resolvedItems);
        lock (built)
        {
            if (built.For(tree, shapes, catalogue, mods, extraMods, specialSkills, markerStat)) built.ByCell[key] = layout;
        }
        return layout;
    }

    static Layout? Build(int cell, Item jewel, AtlasPassives? atlasCatalog, ItemCatalog itemCatalog)
    {
        if (Game.ClusterSize(jewel) is not int size || !Templates.TryGetValue(size, out var template)) return null;
        // The jewel keeps its own template; the cell only supplies the block base and whether the ring is compressed.
        // A smaller jewel in a larger cell is padded by the client with empty nodes, but its own positions are the
        // item's (measured: a small in the large tree socket 17 uses the 6-ring indices 0/2/4 with the cell's start 5,
        // so its first notable is 159 and its two theme smalls 157/161).
        int cellSize = Program.Passives.ClusterCellSize(cell);
        if (cellSize < 0) return null;
        if (Base(cell) is not int block) return null;
        var starts = Program.Passives.ClusterStartIndices(cell);
        int start = size < starts.Count ? starts[size] : 0;
        int total = template.Total;
        if (total <= 0) return null;

        var entries = ClusterJewelStats.Entries(jewel, itemCatalog);
        int sockets = Math.Min(Game.ClusterSocketCount(jewel, itemCatalog), template.Socket.Length);
        var specialSkills = ClusterJewelStats.SpecialSkills(jewel, itemCatalog);
        int keystones = specialSkills.Count(s => s.IsKeystone);
        int specials = specialSkills.Count;
        int nodes = Game.ClusterNodeBudget(jewel, atlasCatalog, itemCatalog);
        // Only a large cell (a tree socket) keeps the full 12-slot ring; the expansion cells are compressed onto half
        // of it, whatever the jewel's own size.
        bool compressed = cellSize != 2;

        int Offset(int index)
        {
            int position = ((index + start) % total + total) % total;
            return compressed ? position / 2 : position;
        }
        // Match stock ClusterGraph_Build (0x141F16A00): when the only special skill is a single keystone (any jewel
        // size), place it alone at orbit 0, offset 0, with no small nodes or child sockets.
        int layoutTotal = compressed ? Math.Max(1, total / 2) : total;
        if (specials == 1 && keystones == 1)
        {
            int entry = Offset(0);
            return new Layout(block, layoutTotal, new() { [entry] = Kind.Keystone }, [])
                { EntryOffset = entry, KeystoneOrders = new Dictionary<int, int> { [entry] = 0 } };
        }

        var kinds = new Dictionary<int, Kind>();
        var orders = new Dictionary<int, int>();
        var keystoneOrders = new Dictionary<int, int>();
        void Put(int index, Kind kind, int order = -1)
        {
            int offset = Offset(index);
            kinds[offset] = kind;
            if (order >= 0)
            {
                if (kind == Kind.Keystone) keystoneOrders[offset] = order;
                else orders[offset] = order;
            }
        }

        // Medium clusters use the template priorities with the client's four/five-node remapping. In particular,
        // a five-node medium without notables still has a real ring and can bridge a Split Personality socket.
        int NotablePosition(int index) => size != 1 ? index
            : sockets == 0 && specials == 2 ? index switch { 6 => 4, 10 => 8, _ => index }
            : nodes == 4 ? index switch { 10 => 9, 2 => 3, _ => index } : index;
        int SmallPosition(int index) => size != 1 ? index
            : nodes == 4 ? index switch { 8 => 9, 4 => 3, _ => index }
            : nodes == 5 && index == 4 ? 3 : index;
        var used = new HashSet<int>();
        // A legacy one-socket large jewel has its socket in the middle (index 6, the middle pane cell), as Path of
        // Building's PassiveSpec:BuildSubgraph places it ("Large clusters always have the single jewel at index 6").
        bool middleOnly = size == 2 && sockets == 1 && template.Socket.Length > 2;
        for (int i = 0; i < sockets; i++)
        {
            int socket = middleOnly ? template.Socket[2] : template.Socket[i];
            used.Add(socket);
            Put(socket, Kind.Socket);
        }
        // When specials >= 2 (e.g., Large cluster with Notables + Keystone), place all special skills on NotableIndices.
        var specialPositions = template.Notable.Select(NotablePosition).Where(i => !used.Contains(i))
            .Take(specials).Order().ToArray();
        int notableOrder = 0, keystoneOrder = 0;
        for (int i = 0; i < specialPositions.Length; i++)
        {
            used.Add(specialPositions[i]);
            bool isKeystone = specialSkills[i].IsKeystone;
            Put(specialPositions[i], isKeystone ? Kind.Keystone : Kind.Notable, isKeystone ? keystoneOrder++ : notableOrder++);
        }
        int smalls = Math.Max(0, nodes - sockets - specialPositions.Length);
        foreach (int index in template.Small.Select(SmallPosition).Where(i => !used.Contains(i)).Take(smalls))
            Put(index, Kind.Small);

        var children = new Dictionary<int, int>();
        if (size < cellSize && sockets > 0 && template.Socket.Length > 0)
        {
            // A smaller cluster jewel in a larger socket (medium in an outer large tree socket): the client
            // (0x141f16a00) attaches its socket to the middle child's grandchild cell (ClusterIndex 1 -> 0,
            // e.g. 17 -> 46 -> 49) so the opened socket carries the jewel's own smaller size.
            foreach (int child in Program.Passives.ClusterSlots(cell))
            {
                if (Program.Passives.ClusterIndex(child) != 1) continue;
                foreach (int grandchild in Program.Passives.ClusterSlots(child))
                    if (Program.Passives.ClusterIndex(grandchild) == 0)
                    {
                        children[grandchild] = Offset(template.Socket[0]);
                        break;
                    }
                break;
            }
        }
        else
        {
            foreach (int child in Program.Passives.ClusterSlots(cell))
            {
                int index = Program.Passives.ClusterIndex(child);
                // Large jewels open the two outer sockets before the middle one. Pane indexes run left/middle/right,
                // while PassiveTreeExpansionJewels.SocketIndices is ordered left/right/middle (4,8,6).
                int order = size == 2 ? index switch { 1 => 2, 2 => 1, _ => index } : index;
                if (middleOnly)
                {
                    if (index == 1) children[child] = Offset(template.Socket[2]);
                }
                else if (order >= 0 && order < sockets && order < template.Socket.Length)
                    children[child] = Offset(template.Socket[order]);
            }
        }
        return new Layout(block, layoutTotal, kinds, orders)
            { EntryOffset = Offset(0), ChildSockets = children, KeystoneOrders = keystoneOrders };
    }

    /// <summary>Finds the parent layout whose <see cref="Layout.ChildSockets"/> opens <paramref name="cell"/>,
    /// checking the direct <see cref="PassiveTree.ClusterParent"/> first and then the grandparent for a medium cluster
    /// jewel placed directly in an outer large tree socket.</summary>
    internal static bool TryFindParent(PassiveTree tree, IReadOnlyDictionary<int, Layout> layouts, int cell,
        out Layout parentLayout, out int parentOffset)
    {
        if (tree.ClusterParent(cell) is int parent)
        {
            if (layouts.TryGetValue(parent, out var direct))
            {
                if (direct.ChildSockets.TryGetValue(cell, out parentOffset))
                {
                    parentLayout = direct;
                    return true;
                }
            }
            else if (tree.ClusterParent(parent) is int grandparent
                && layouts.TryGetValue(grandparent, out var skipped) && skipped.ChildSockets.TryGetValue(cell, out parentOffset))
            {
                parentLayout = skipped;
                return true;
            }
        }
        parentLayout = null!;
        parentOffset = 0;
        return false;
    }
}
