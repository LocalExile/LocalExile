using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>A Crucible tree travels inside the Mods component (flag bit 7), its allocated nodes also ride in the hidden
/// list (the only list the stat calculation reads), and the save tables carry the record: the client-side layout and
/// the five rules measured in it are in Agents/docs/protocol/13-items.md §2g.</summary>
public class CrucibleWeaponTreeTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    static (Item Item, WeaponTree Tree) WithTree()
    {
        var items = Program.Items;
        var held = new ItemMod(ModSection.Implicit, items.Mods.ById("IncreasedLife1")!.Hash, [10]);
        var tree = new WeaponTree
        {
            BalanceRow = 84, Progress = 956484, NodeMask = 1, AllocatedMask = 1,
            TierPicks = [0, 0xff, 0xff, 0xff, 0xff], Nodes = [held],
        };
        return (ItemCatalog.Create(items.Find("Driftwood Sceptre")!) with { WeaponTree = tree }, tree);
    }

    /// <summary>How many hidden mods an item counts: the tree's allocated nodes are appended there, which is the list
    /// the stat calculation reads (<see cref="ItemModStats.AllMods"/>).</summary>
    static int HiddenCount(Item item)
    {
        int hidden = 0;
        foreach (var mod in ItemModStats.AllMods(item))
            if (mod.Section == ModSection.Hidden) hidden++;
        return hidden;
    }

    [Fact]
    public void A_tree_survives_the_save_tables_and_its_allocated_nodes_reach_the_item_stats()
    {
        var (item, tree) = WithTree();
        var plain = ItemCatalog.Create(Program.Items.Find("Driftwood Sceptre")!);
        var plainStats = ItemModStats.Values(plain, Program.Items.Mods).ToList();

        // Through the real tables: the items row carries the record, so a relog, a restart or another process reads it.
        TestEnvironment.OpenOwnSaves("crucible-tree");
        CharacterSaves.Write("Crucible", new(new()
        {
            [0] = [new CharacterSaves.SavedPlacement(1, 0, 0, CharacterSaves.ToSaved(item, Program.Items.Mods))],
        }));
        var saved = Assert.Single(CharacterSaves.Load("Crucible")!.Inventories[0]).Item;
        Assert.NotNull(saved.WeaponTree);
        var got = Assert.IsType<WeaponTree>(CharacterSaves.FromSaved(saved, Program.Items).WeaponTree);
        Assert.Equal(tree.BalanceRow, got.BalanceRow);
        Assert.Equal(tree.Progress, got.Progress);
        Assert.Equal(tree.NodeMask, got.NodeMask);
        Assert.Equal(tree.AllocatedMask, got.AllocatedMask);
        Assert.Equal(tree.TierPicks, got.TierPicks);
        Assert.Equal(tree.Nodes[0].Hash, Assert.Single(got.Nodes).Hash);
        Assert.Equal(tree.Nodes[0].Values, Assert.Single(got.Nodes).Values);
        Assert.Equal(ModSection.Hidden, Assert.Single(got.AllocatedMods).Section);

        // An allocated node reaches the stats, and only while it is allocated: the tree record itself never does.
        var treeStats = ItemModStats.Values(item, Program.Items.Mods).ToList();
        Assert.Contains(treeStats, stat => stat.Value == 10);
        Assert.True(treeStats.Count > plainStats.Count);
        Assert.Equal(plainStats.Count,
            ItemModStats.Values(item with { WeaponTree = tree with { AllocatedMask = 0 } }, Program.Items.Mods).Count());
        // The allocated nodes are extra mods, so a tree survives a copy whose mask changed: the stat lists are built
        // from the item, not from a cache that a `with` copy could carry over.
        Assert.Equal(plainStats.Count, ItemModStats.AllMods(item with { WeaponTree = tree with { AllocatedMask = 0 } }).Count);
        Assert.Equal(1, HiddenCount(item));
        // The nodes are joined in the stat view, never in the extra-mod hook: that hook also feeds the serialised
        // magic properties, so a tree there would put every allocated node on the wire twice.
        Assert.Null(GameEvents.ResolveItemExtraMods(item));
    }

    [Fact]
    public void The_record_sends_one_mod_per_set_bit_and_hides_itself_when_the_item_is_unidentified()
    {
        var (item, tree) = WithTree();

        // Revealed: balance row, progress, flag 1, four bitsets, five tier picks, then one mod per set bit.
        var w = new BlobWriter();
        tree.Write(w);
        var revealed = w.ToArray();
        Assert.Equal(1, revealed[8]);
        Assert.True(revealed.Length > 9 + 8 + 5, "the node mods follow the masks and picks");

        // Unidentified or foreseeing: the client writes the flag as 0 and stops (0x1421e5fc8), so no masks, no nodes.
        var hidden = new BlobWriter();
        tree.Write(hidden, revealed: false);
        var closed = hidden.ToArray();
        Assert.Equal(9, closed.Length);
        Assert.Equal(0, closed[8]);
        // And the item shows none of the nodes' stats while the record says it has no tree.
        var plain = ItemCatalog.Create(Program.Items.Find("Driftwood Sceptre")!);
        Assert.Equal(ItemModStats.Values(plain, Program.Items.Mods).Count(),
            ItemModStats.Values(item with { Identified = false }, Program.Items.Mods).Count());
        Assert.Equal(0, HiddenCount(item with { Identified = false }));

        // A node list that does not match the mask would make the client read the wrong number of mods, so it throws.
        Assert.Throws<InvalidOperationException>(() => (tree with { NodeMask = 3 }).Write(new BlobWriter()));
    }
}
