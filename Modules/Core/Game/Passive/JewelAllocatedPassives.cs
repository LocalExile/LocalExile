using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    internal static bool SuppressOrdinaryJewels(Player player, PassiveTree tree, AscendancyIdentity? selection)
    {
        var selectedDefinition = selection is null ? null : Ascendancies.Find(selection);
        if (selectedDefinition is not null)
        {
            var nodes = player.Character.MainAscendancy.Allocated;
            for (int i = 0; i < nodes.Count; i++)
                if (tree.Find(nodes[i]) is { IsAscendancy: true } passive
                    && AscendancyPolicies.NodeStats(player, selectedDefinition, nodes[i], passive.Stats)
                        .Any(stat => stat.Key == Stat.SocketedNonClusterJewelsHaveNoEffect && stat.Value != 0))
                    return true;
        }
        foreach (ushort node in player.Character.DescendancyNodes)
            if (tree.Find(node) is { DescendancyKey: > 0 } passive
                && passive.Stats.Any(stat => stat.Key == Stat.SocketedNonClusterJewelsHaveNoEffect && stat.Value != 0))
                return true;
        return false;
    }

    // Inventory mutations change the candidates. Socket allocation and ascendancy rules can change independently.
    sealed class JewelGrants
    {
        public long Mutations = -1;
        public ModCatalog? Mods;
        public IReadOnlyList<InventoryItem> Candidates = [];
    }

    static readonly RuleTable<PlayerInventories, JewelGrants> GrantsByInventory = new();

    static bool HasGrants(IReadOnlyList<InventoryItem> socketed, ModCatalog mods)
    {
        for (int i = 0; i < socketed.Count; i++)
            if (ItemAnoints.Read(socketed[i].Item, mods).Count != 0) return true;
        return false;
    }

    public static IReadOnlyList<ushort> JewelAllocatedNodes(Player player)
    {
        var items = ItemsOf(player);
        var mods = ItemsFor(player).Mods;
        var memo = GrantsByInventory.GetOrCreateValue(items);
        long mutations = items.Mutations;
        IReadOnlyList<InventoryItem>? jewels;
        lock (memo)
            jewels = memo.Mutations == mutations && memo.Mods == mods ? memo.Candidates : null;
        if (jewels is null)
        {
            var socketed = items.Items(PlayerInventories.PassiveJewels);
            jewels = HasGrants(socketed, mods) ? socketed : [];
            lock (memo)
            {
                memo.Candidates = jewels;
                memo.Mutations = mutations;
                memo.Mods = mods;
            }
        }
        if (jewels.Count == 0) return [];
        var tree = PassivesFor(player);
        var c = player.Character;
        HashSet<ushort> allocated = [.. c.Passives, .. c.MainAscendancy.Allocated, .. c.DescendancyNodes];
        return ReadJewelNodes(player, jewels, tree, mods, allocated, SuppressOrdinaryJewels(player, tree, c.MainAscendancy.Selection));
    }

    static IReadOnlyList<ushort> ReadJewelNodes(Player player, IReadOnlyList<InventoryItem> jewels,
        PassiveTree tree, ModCatalog mods, HashSet<ushort> allocated, bool suppressOrdinary)
    {
        List<ushort>? result = null;
        for (int i = 0; i < jewels.Count; i++)
        {
            var jewel = jewels[i];
            if (IsNormalJewel(jewel.Item) ? suppressOrdinary : ClusterSize(jewel.Item) is null) continue;
            if (!(tree.JewelNodeForSlot(jewel.X) is { } socket && allocated.Contains(socket) || ClusterSlotOpen(player, jewel.X))) continue;
            foreach (ushort hash in ItemAnoints.Read(jewel.Item, mods))
            {
                if (allocated.Contains(hash) || result?.Contains(hash) == true || tree.Find(hash) is not { } node) continue;
                if (node.IsStart || node.IsJewelSocket || node.RespecMultiplier == 0 && !node.IsExpansion && node.Stats.Count == 0) continue;
                (result ??= []).Add(hash);
            }
        }
        return result ?? (IReadOnlyList<ushort>)[];
    }

    /// <summary>A jewel-allocated node's stats as the game takes them: its own, without the character's ascendancy policy
    /// (it is not the character's ascendancy). "+# to Maximum Power and Frenzy Charges" (a Phrecia node's) is the two
    /// maximums it is.</summary>
    public static IReadOnlyList<(uint Key, int Value)> JewelNodeStats(IReadOnlyList<(uint Key, int Value)> stats)
    {
        if (!stats.Any(s => s.Key == Stat.MaximumPowerAndFrenzyChargesPlus)) return stats;
        var result = new List<(uint Key, int Value)>(stats.Count + 1);
        foreach (var (key, value) in stats)
            if (key == Stat.MaximumPowerAndFrenzyChargesPlus) { result.Add((Stat.MaxFrenzyCharges, value)); result.Add((Stat.MaxPowerCharges, value)); }
            else result.Add((key, value));
        return result;
    }
}
