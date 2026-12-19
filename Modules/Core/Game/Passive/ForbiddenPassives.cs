using GameServer.Core.Protocol.Instance;

/// <summary>
/// Active Forbidden Flame + Forbidden Flesh granted ascendancy notable on a player, matching
/// <see cref="ForbiddenJewels.Granted"/>. Stat lookups, incoming hits and skill publishing ask for it, so the answer is
/// kept per player until the inventories change (their mutation count), the tree or mod catalog is replaced, or the
/// class or allocated passives change.
/// </summary>
public static class ForbiddenPassives
{
    sealed record MemoSnapshot(
        PlayerInventories Items,
        long Mutations,
        PassiveTree Tree,
        object Mods,
        int ClassRow,
        int Allocation,
        bool NoPairPossible,
        ushort? Node);

    sealed class Memo
    {
        public MemoSnapshot? Current;
    }

    static readonly RuleTable<Player, Memo> Memos = new();

    public static ushort? GrantedFor(Player player)
    {
        var items = Game.ItemsOf(player);
        long mutations = items.Mutations;
        var memo = Memos.GetOrCreateValue(player);
        var snap = Volatile.Read(ref memo.Current);
        // Fast lock-free path: when the player has < 2 passive jewels and inventory has not mutated,
        // no Forbidden pair is possible regardless of passive allocation (skips hashing all ~100 passives!).
        if (snap is not null && snap.NoPairPossible && ReferenceEquals(snap.Items, items) && snap.Mutations == mutations)
            return null;

        var tree = Game.PassivesFor(player);
        var mods = Game.ItemsFor(player).Mods;
        int classRow = player.Character.ClassRow;
        int allocation = AllocationHash(player.Character);
        if (snap is not null && ReferenceEquals(snap.Items, items) && snap.Mutations == mutations
            && ReferenceEquals(snap.Tree, tree) && ReferenceEquals(snap.Mods, mods)
            && snap.ClassRow == classRow && snap.Allocation == allocation)
            return snap.Node;

        // Read before computing: an inventory change during the scan leaves a stale count, so the next call recomputes.
        bool noPairPossible = items.Items(PlayerInventories.PassiveJewels).Count < 2;
        ushort? node = noPairPossible ? null : Compute(player, items, tree, mods);
        Volatile.Write(ref memo.Current, new MemoSnapshot(items, mutations, tree, mods, classRow, allocation, noPairPossible, node));
        return node;
    }

    static int AllocationHash(Character character)
    {
        var hash = new HashCode();
        foreach (ushort node in character.Passives) hash.Add(node);
        hash.Add(-1);
        // Indexed: a foreach over the IReadOnlyList would box its enumerator on every call.
        var ascendancy = character.MainAscendancy.Allocated;
        for (int i = 0; i < ascendancy.Count; i++) hash.Add(ascendancy[i]);
        hash.Add(-2);
        int descendancy = 0;
        // A set's order is not stable across rebuilds, so its members are combined order-independently.
        foreach (ushort node in character.DescendancyNodes) descendancy = unchecked(descendancy + node * -1640531535);
        hash.Add(descendancy);
        hash.Add(character.DescendancyNodes.Count);
        return hash.ToHashCode();
    }

    // Only on a change: the same rule as the stat build (ForbiddenJewels.Granted), over normal jewels in allocated tree
    // sockets and open cluster sockets.
    static ushort? Compute(Player player, PlayerInventories items, PassiveTree tree, ModCatalog mods)
    {
        var jewels = items.Items(PlayerInventories.PassiveJewels);
        if (jewels.Count < 2) return null;
        var character = player.Character;
        var ordinary = character.Passives;
        var socketed = jewels.Where(e => Game.IsNormalJewel(e.Item)
                && (tree.JewelNodeForSlot(e.X) is ushort socket && ordinary.Contains(socket) || Game.ClusterSlotOpen(player, e.X)))
            .Select(e => e.Item);
        var allocated = new HashSet<ushort>(ordinary);
        allocated.UnionWith(character.MainAscendancy.Allocated);
        allocated.UnionWith(character.DescendancyNodes);
        return ForbiddenJewels.Granted(socketed, mods, character.ClassRow, allocated) is ushort node
            && tree.Find(node) is { IsAscendancy: true } ? node : null;
    }

    public static ushort[] GrantedArrayFor(Player player) =>
        GrantedFor(player) is ushort node ? [node] : [];

    // The notable the last 0x33 drew allocated (its second list), so a jewel change that grants or drops one resends it.
    sealed class Drawn
    {
        public ushort? Node;
    }

    static readonly RuleTable<Player, Drawn> DrawnNodes = new();

    /// <summary>The granted notable for 0x33's second list (drawn allocated without a path), remembered as drawn.</summary>
    public static ushort[] DrawnArrayFor(Player player)
    {
        ushort? node = GrantedFor(player);
        var drawn = DrawnNodes.GetOrCreateValue(player);
        lock (drawn) drawn.Node = node;
        return node is ushort n ? [n] : [];
    }

    /// <summary>Whether the granted notable differs from the one the last 0x33 drew, or no 0x33 drew one since this
    /// module loaded (a reload forgets what the client was told).</summary>
    public static bool DrawnStale(Player player)
    {
        ushort? node = GrantedFor(player);
        if (!DrawnNodes.TryGetValue(player, out var drawn)) return true;
        lock (drawn) return drawn.Node != node;
    }

    /// <summary>The passive self buffs' 0x1c1/0x1c2 (run at the send gate), the Forbidden pair's notable's buffs included:
    /// they already count in the stats, and a jewel change must also publish or clear their icon.</summary>
    public static byte[]? PassiveBuffPresentation(Player player) =>
        PassiveBuffAuras.Presentation(player, [.. GrantedArrayFor(player), .. Game.JewelAllocatedNodes(player)]);
}
