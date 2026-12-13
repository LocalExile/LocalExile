using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // PoE Wiki, The Utmost. The base numbers are not in assembly order.
    static readonly (string Base, string Name)[] PrimordialRow =
    [
        ("Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_1", "Curio of Absorption"),
        ("Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_4", "Curio of Decay"),
        ("Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_3", "Curio of Potential"),
        ("Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_2", "Curio of Consumption"),
    ];

    static string? AssemblyFragment(Player player, Item item) =>
        item.Rarity is ItemRarity.Unique or ItemRarity.Normal
        && ItemsFor(player).ByHash(item.TypeHash) is { Class: "UniqueFragment" } type
        && (type.Id.StartsWith(AspectBase, StringComparison.Ordinal)
            || item.Rarity == ItemRarity.Unique && Array.Exists(PrimordialRow, piece => piece.Base == type.Id))
            ? type.Id : null;

    static bool PlacingFragment(Player player, byte row, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Item? held) =>
        row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory
        && held is not null && AssemblyFragment(player, held) is not null;

    // Both cell placement and clicking an occupied cell can complete a row. The handler already ran the
    // placement vetoes. Recheck the cursor inside the transaction before using that decision.
    static PlayerInventories.Placement? PlaceFragment(Player player, PlayerInventories items, byte row, Item held,
        int x, int y, uint? onto, bool one, out string why, out uint[] consumed)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || held.StackSize != 1
            || (onto is null && (x is < 0 or > byte.MaxValue || y is < 0 or > byte.MaxValue)))
        {
            why = "invalid fragment placement";
            consumed = [];
            return null;
        }
        bool expanded = row == PlayerInventories.ExpandedInventory && ExpandedInventoryGranted(player);
        string reason = "cursor changed";
        uint[] gone = [];
        var result = Saves.Atomically(() =>
        {
            if (items.Items(PlayerInventories.Cursor) is not [var cursor] || !ReferenceEquals(cursor.Item, held)
                || cursor.Item.Reservation is not null || items.IsOffered(cursor.Id)) return null;
            var done = onto is uint id
                ? items.MergeOnto(row, id, ShapeOf, out reason, one, expanded)
                : items.Place(row, x, y, ShapeOf, out reason, one, expanded);
            if (done is null || done.Merged || done.Rest is not null) return done;
            var added = AssembleFragments(player, items, done.Placed, out gone, row);
            return done with { Placed = added };
        });
        why = reason;
        consumed = gone;
        return result;
    }

    static InventoryItem AssembleFragments(Player player, PlayerInventories items, InventoryItem placed,
        out uint[] consumed, byte row = PlayerInventories.MainInventory, AccountStash? stash = null, int tab = 0)
    {
        consumed = [];
        if (AssemblyFragment(player, placed.Item) is not { } fragment) return placed;
        if (stash is not null && (!player.StashOpen || stash.IsGuild || stash.IsTrade || !stash.IsShownTab(tab)
            || !ReferenceEquals(stash, PersonalStashOf(player)) || stash.TabType(tab) is not byte type
            || !StashRules.IsGrid(type) || type == StashRules.Trade)) return placed;

        if (fragment.StartsWith(AspectBase, StringComparison.Ordinal))
            return AssembleVaalAspects(player, placed, ref consumed, row, stash, tab) ?? placed;

        var uniques = UniquesFor(player);
        // Only ordinary boss pieces are known to combine. Never silently strip a special variant or attached data.
        int Position(Item item) => item is { NameWords.Count: 1, StackSize: 1, Mods.Count: 0, Corrupted: false,
                RelicStyle: null, Influences: ItemInfluence.None, Mirrored: false, Synthesised: false, HeaderFlags: 0,
                CustomName: null, ContentData: null or { Count: 0 } } && uniques.DefinitionOf(item) is { } d
            ? Array.IndexOf(PrimordialRow, (d.BaseTypeId, d.Name)) : -1;
        int offset = Position(placed.Item);
        if (offset < 0 || placed.X < offset) return placed;
        var grid = stash is null ? items.Items(row) : stash.Inventory(tab).Items;
        var pieces = new InventoryItem[PrimordialRow.Length];
        foreach (var piece in grid)
        {
            int i = piece.X - (placed.X - offset);
            if (piece.Y != placed.Y || (uint)i >= pieces.Length) continue;
            if (pieces[i] is not null || (i == offset ? !ReferenceEquals(piece, placed) : Position(piece.Item) != i))
                return placed;
            pieces[i] = piece;
        }
        if (pieces.Any(p => p is null)) return placed;

        // Uber drops normally share level 87. Use the lowest input for mixed sets (unconfirmed).
        byte level = pieces.Min(p => p.Item.ItemLevel);
        if (uniques.Find("The Utmost") is not { Name: "The Utmost", BaseTypeId: "Metadata/Items/Amulets/Amulet6" } definition
            || uniques.Create(definition with { ItemLevel = level }, AreaRng(player)) is not { Corrupted: true } result) return placed;
        var combined = stash is null
            ? items.CombineCells(row, pieces, result, ShapeOf)
            : stash.CombineCells(tab, pieces, result, ShapeOf);
        if (combined is null) return placed;

        // Only the previous three pieces were visible in this grid. The cursor delta removes the fourth.
        consumed = [.. pieces.Where(i => i.Id != placed.Id).Select(i => i.Id)];
        return combined;
    }
}
