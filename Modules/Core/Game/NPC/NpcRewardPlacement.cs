using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>Place a reward from an NPC's choice window (0x88). The caller commits placement and
    /// consumption of its particular offer together. Equipment changes also affect live skills.</summary>
    public static async Task<bool> ClaimNpcItemAt(Player player, Item reward, byte row, byte x, byte y,
        Func<PlayerInventories.Placement?> claim)
    {
        bool equipment = row is >= 1 and <= 11 or 14 or 15 or PlayerInventories.Ring3;
        if (row != PlayerInventories.MainInventory && row != PlayerInventories.Cursor && !equipment
            && (row != PlayerInventories.ExpandedInventory || !ExpandedInventoryGranted(player))) return false;
        if (LevelTooLow(player, row, reward) is { } low)
        {
            await PlayerOf(player).Tell(low);
            return false;
        }
        var items = ItemsOf(player);
        var replaced = row == PlayerInventories.Cursor ? null
            : items.PreviewPurchase(row, x, y, reward, ShapeOf, ExpandedInventoryGranted(player), allowDisplace: equipment)?.Displaced;
        if (GameEvents.FirstInventoryRefusal(player, row, reward, replaced, x, y) is { } objection)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0088 NPC reward refused ({objection})");
            return false;
        }
        PlayerInventories.Placement? placement;
        if (ItemModStats.EquipmentRows.Contains(row))
        {
            using (ProjectileMutation(player, advance: false, phase: "NPC reward equipment"))
            using (new PlayerStatScope(player, fresh: true))
            {
                var sourcesBefore = CaptureGemSourceRowsLocked(player);
                placement = claim();
                if (placement is not null)
                {
                    RecomputePoolsAndSpeed(player);
                    ReconcileBeastCompanionsLocked(player);
                    ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                }
            }
        }
        else placement = claim();
        if (placement is null) return false;
        if (placement.Row == PlayerInventories.Flask)
            placement = placement with { Placed = EmptyIfEquippedInHostileArea(player, items, placement.Placed) };
        uint[] removed = placement.Merged ? [placement.Placed.Id]
            : placement.Displaced is { } old ? [old.Id] : [];
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(placement.Row),
            items.NextRevision(placement.Row), removed, [placement.Placed]),
            $"0x00bf claimed NPC reward at ({placement.Placed.X}, {placement.Placed.Y})");
        if (placement.Displaced is { } displaced)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [displaced]), "0x00bf replaced item to cursor");
        else if (placement.Rest is { } rest)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [rest]), "0x00bf NPC reward overflow to cursor");
        if (ItemModStats.EquipmentRows.Contains(placement.Row)) await SendEquipment(player, items);
        if (placement.Row == PlayerInventories.Flask)
        {
            await ReconcileTincturesAfterFlaskBarChange(player);
            await RefreshMagebloodFlasks(player);
        }
        await GameEvents.RunInventoryChanged(player, placement.Row);
        return true;
    }
}
