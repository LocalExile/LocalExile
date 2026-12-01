using GameServer.Core.Protocol.Instance;

/// <summary>
/// Active Forbidden Flame + Forbidden Flesh granted ascendancy notable on a player, matching
/// <see cref="ForbiddenJewels.Granted"/> without heap allocations in the common (no pair) case.
/// </summary>
public static class ForbiddenPassives
{
    public static ushort? GrantedFor(Player player)
    {
        var jewels = Game.ItemsOf(player).Items(PlayerInventories.PassiveJewels);
        if (jewels.Count < 2) return null;

        var tree = Game.PassivesFor(player);
        var mods = Game.ItemsFor(player).Mods;
        var ordinary = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;

        static bool IsActiveSocket(Player p, PassiveTree t, List<ushort> alloc, int slot) =>
            t.JewelNodeForSlot(slot) is ushort socket && alloc.Contains(socket) || Game.ClusterSlotOpen(p, slot);

        // First scan without heap allocations; only check allocation/matching when a Flame and Flesh share a graph id.
        int flameGraph = 0;
        bool hasSecondFlame = false;
        int matchedGraph = 0;
        for (int i = 0; i < jewels.Count; i++)
        {
            var entry = jewels[i];
            if (!Game.IsNormalJewel(entry.Item) || !IsActiveSocket(player, tree, ordinary, entry.X)) continue;
            if (ForbiddenJewels.Read(entry.Item, mods) is not { } half) continue;
            if (half.Flame)
            {
                if (flameGraph == 0) flameGraph = half.Graph;
                else hasSecondFlame = true;
            }
        }
        if (flameGraph == 0) return null;

        if (!hasSecondFlame)
        {
            for (int i = 0; i < jewels.Count; i++)
            {
                var entry = jewels[i];
                if (!Game.IsNormalJewel(entry.Item) || !IsActiveSocket(player, tree, ordinary, entry.X)) continue;
                if (ForbiddenJewels.Read(entry.Item, mods) is { Flame: false } half && half.Graph == flameGraph)
                {
                    matchedGraph = flameGraph;
                    break;
                }
            }
        }
        else
        {
            // Rare case: multiple Forbidden Flame jewels socketed in tree.
            for (int i = 0; i < jewels.Count && matchedGraph == 0; i++)
            {
                var fi = jewels[i];
                if (!Game.IsNormalJewel(fi.Item) || !IsActiveSocket(player, tree, ordinary, fi.X)) continue;
                if (ForbiddenJewels.Read(fi.Item, mods) is not { Flame: true } flame) continue;
                for (int j = 0; j < jewels.Count; j++)
                {
                    if (j == i) continue;
                    var fj = jewels[j];
                    if (!Game.IsNormalJewel(fj.Item) || !IsActiveSocket(player, tree, ordinary, fj.X)) continue;
                    if (ForbiddenJewels.Read(fj.Item, mods) is { Flame: false } flesh && flesh.Graph == flame.Graph)
                    {
                        matchedGraph = flame.Graph;
                        break;
                    }
                }
            }
        }

        if (matchedGraph is <= 0 or > ushort.MaxValue) return null;
        if (ForbiddenJewels.ClassRowOf(matchedGraph) != player.Character.ClassRow) return null;
        ushort node = (ushort)matchedGraph;
        if (ordinary.Contains(node) || ascendancy.Contains(node) || player.Character.DescendancyNodes.Contains(node)) return null;
        return tree.Find(node) is { IsAscendancy: true } ? node : null;
    }

    public static ushort[] GrantedArrayFor(Player player) =>
        GrantedFor(player) is ushort node ? [node] : [];
}
