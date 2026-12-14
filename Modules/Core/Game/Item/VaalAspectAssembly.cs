using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string VaalAspectBase = "Metadata/Items/UniqueFragments/FragmentUniqueMap26_";

    static readonly (int Kind, int X, int Y)[] VaalAspectLayout =
        [(1, 0, 0), (3, 1, 0), (4, 2, 0), (2, 0, 2)];

    internal static (InventoryItem Jewel, uint[] Consumed)? AssembleVaalAspects(Player player, PlayerInventories items,
        byte row, InventoryItem placed)
    {
        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return null;
        var catalog = ItemsFor(player);
        string? id = catalog.ByHash(placed.Item.TypeHash)?.Id;
        if (id is null || !id.StartsWith(VaalAspectBase, StringComparison.Ordinal)) return null;

        var position = VaalAspectLayout.FirstOrDefault(piece => id == VaalAspectBase + piece.Kind);
        if (position.Kind == 0) return null;
        int left = placed.X - position.X, top = placed.Y - position.Y;
        if (left < 0 || top < 0) return null;
        var contents = items.Items(row);
        var pieces = new List<InventoryItem>(VaalAspectLayout.Length);
        foreach (var (kind, x, y) in VaalAspectLayout)
        {
            if (catalog.Find(VaalAspectBase + kind) is not { } type
                || contents.FirstOrDefault(i => i.X == left + x && i.Y == top + y
                    && i.Item.TypeHash == type.Hash) is not { } piece
                || kind == position.Kind && piece.Id != placed.Id)
                return null;
            pieces.Add(piece);
        }
        if (UniquesFor(player).Create("The Adorned", AreaRng(player)) is not { } result
            || items.AssemblePieces(row, pieces, result with { Corrupted = true }) is not { } jewel)
            return null;
        return (jewel, [.. pieces.Where(piece => piece.Id != placed.Id).Select(piece => piece.Id)]);
    }

}
