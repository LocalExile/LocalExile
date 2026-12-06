using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // The Vaal Ruins' Corruption Altar (Act2Objects.CorruptionAltar, room corruption_altar_1.arm): once per character it
    // corrupts an item as a Vaal Orb does. Its window is the client's IncursionCorruptionWindow (S→C 0x7b kind 0x1a, text 0):
    // no slot, a button that uses the only item of the inventory the 0x7b names as currency (C→S 0x71 from it). The server
    // keeps one Corrupt there (CurrencyIncursionCorrupt1, Action corrupt_item: Vaal Orb rules), in Inventories row 71
    // (DONOTUSE6, a 1×1 crafting slot the client registers and no window shows), and the item cannot be moved by hand;
    // its use sets VaalRuinsCorruptionDeviceUsed, the flag the altar's Targetable turns off by (corruptiondevice.ot).
    internal const byte CorruptionAltarRow = 71;
    const string AltarCorrupt = VaalCorruption.AltarCorrupt;
    const string CorruptionAltarUsed = "VaalRuinsCorruptionDeviceUsed";

    // The altar's object type is the client fix corruption_altar_object_type.sql (no room data names its room); here the
    // altar's inventory is kept for the window alone.
    internal static void RegisterCorruptionAltar(string owner)
    {
        uint altar = PlayerInventories.InventoryId(CorruptionAltarRow);
        GameEvents.InventoryPick.Add(owner, (_, pick) => Task.FromResult(pick.InventoryId == altar));
        GameEvents.InventoryPlace.Add(owner, (_, place) => Task.FromResult(place.InventoryId == altar));
        GameEvents.InventoryItemAction.Add(owner, (_, action) => Task.FromResult(action.InventoryId == altar));
        // Nor can it leave by a Ctrl+click into the stash or a sell or trade offer, and nothing else goes in (a reward).
        GameEvents.RowHoldsItems.Add(owner, (_, row) => row == CorruptionAltarRow);
        GameEvents.InventoryRefusal.Add(owner, (_, row, _) => row == CorruptionAltarRow ? "the Corruption Altar's row" : null);
        // One corruption per character: a Corrupt is refused once the altar was used, or while the altar's row holds none
        // (before the altar gave one).
        GameEvents.CurrencyRefusal.Add(owner, (player, _, currency) =>
        {
            if (ItemsFor(player).ByHash(currency)?.Id != AltarCorrupt) return null;
            if (ClientHasQuestFlag(player, CorruptionAltarUsed)) return "the Corruption Altar was already used";
            return ItemsOf(player).Items(CorruptionAltarRow).Any(i => i.Item.TypeHash == currency)
                ? null : "a Corrupt is used only from the Corruption Altar";
        });
        // Any Corrupt used sets the flag, wherever it was (one that left the row before it was kept there included), so a
        // character gets one corruption. The flag is a save after the use's own: a server failure between the two leaves
        // the altar to give a Corrupt again.
        GameEvents.CurrencyUsed.Add(owner, async (player, currency, _, _, _) =>
        {
            if (ItemsFor(player).ByHash(currency.TypeHash)?.Id != AltarCorrupt
                || ClientHasQuestFlag(player, CorruptionAltarUsed)) return;
            await SetQuestFlags(player, [CorruptionAltarUsed]);
        });
    }

    // The altar clicked: one Corrupt in its row (what else is there goes), then the window on it.
    internal static async Task UseCorruptionAltar(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (ClientHasQuestFlag(player, CorruptionAltarUsed))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Corruption Altar: already used by this character");
            return;
        }
        var items = ItemsOf(player);
        var held = items.Items(CorruptionAltarRow);
        if (held.Count != 1 || ItemsFor(player).ByHash(held[0].Item.TypeHash)?.Id != AltarCorrupt)
        {
            if (ItemsFor(player).Find(AltarCorrupt) is not { } type)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} Corruption Altar: no {AltarCorrupt} in the item data");
                return;
            }
            List<uint> gone = [.. held.Select(i => i.Id)];
            foreach (uint id in gone) items.Remove(CorruptionAltarRow, id);
            var corrupt = items.Add(CorruptionAltarRow, 0, 0, ItemCatalog.Create(type));
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(CorruptionAltarRow),
                items.NextRevision(CorruptionAltarRow), gone, [corrupt]), $"0x00bf Corruption Altar: Corrupt {corrupt.Id} in row {CorruptionAltarRow}");
        }
        await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.IncursionCorruptionUi, 0,
            PlayerInventories.InventoryId(CorruptionAltarRow)), "0x007b open the Corruption Altar");
    }
}
