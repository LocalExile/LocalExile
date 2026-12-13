using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // PoEDB, The Utmost: the four pieces form a single row in this order, regardless of placement order.
    static readonly string[] PrimordialRow =
        ["Curio of Absorption", "Curio of Decay", "Curio of Potential", "Curio of Consumption"];

    static InventoryItem AssemblePrimordialRow(Player player, InventoryItem placed, ref uint[] removed,
        byte row = PlayerInventories.MainInventory, AccountStash? stash = null, int tab = 0)
    {
        if (ItemsFor(player).ByHash(placed.Item.TypeHash)?.Class != "UniqueFragment") return placed;
        if (stash is null)
        {
            if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return placed;
        }
        else if (!ReferenceEquals(stash, PersonalStashOf(player)) || stash.TabType(tab) is not byte type
            || !StashRules.IsGrid(type) || type == StashRules.Trade) return placed;

        var uniques = UniquesFor(player);
        int offset = Array.IndexOf(PrimordialRow, uniques.NameOf(placed.Item));
        if (offset < 0 || placed.X < offset) return placed;
        var grid = stash is null ? ItemsOf(player).Items(row) : stash.Inventory(tab).Items;
        var pieces = new InventoryItem[PrimordialRow.Length];
        pieces[offset] = placed;
        for (int i = 0; i < pieces.Length; i++)
        {
            if (i == offset) continue;
            var piece = grid.FirstOrDefault(v => v.Y == placed.Y && v.X == placed.X - offset + i);
            if (piece is null || uniques.NameOf(piece.Item) != PrimordialRow[i]) return placed;
            pieces[i] = piece;
        }

        if (uniques.Find("The Utmost") is not { Name: "The Utmost", BaseTypeId: "Metadata/Items/Amulets/Amulet6" } definition
            || uniques.Create(definition, AreaRng(player)) is not { Corrupted: true } result) return placed;
        var combined = stash is null
            ? ItemsOf(player).CombineCells(row, pieces, result, ShapeOf)
            : stash.CombineCells(tab, pieces, result, ShapeOf);
        if (combined is null) return placed;

        // Only the previous three pieces were ever visible in this grid. The cursor delta removes the fourth.
        removed = [.. removed, .. pieces.Where(i => i.Id != placed.Id).Select(i => i.Id)];
        return combined;
    }
}
