using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Read corruption from worn items, including weapons replaced in the stat view.
    internal static bool HasCorruptedEquipmentThreshold(
        IReadOnlyList<(byte Row, InventoryItem Item)> worn,
        IReadOnlyList<(byte Row, InventoryItem Item)> statEquipment,
        IReadOnlySet<uint> inactive, int required)
    {
        int count = 0;
        foreach (var (row, equipped) in worn)
        {
            if (!equipped.Item.Corrupted || inactive.Contains(equipped.Id)) continue;
            if (row == PlayerInventories.Ring3
                && !statEquipment.Any(entry => entry.Row == row && entry.Item.Id == equipped.Id)) continue;
            if (++count >= required) return true;
        }
        return false;
    }
}
