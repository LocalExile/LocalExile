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
    const string AltarCorrupt = "Metadata/Items/Currency/CurrencyIncursionCorrupt1";
    const string CorruptionAltarUsed = "VaalRuinsCorruptionDeviceUsed";

    // corruptiondevice.ot has no row in object_types (no room data names it): the components the server writes (the .ot's
    // own, before the client-only Render and Targetable), with its Positioned and Animated values.
    internal static void RegisterCorruptionAltar(string owner)
    {
        ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(Act2Objects.CorruptionAltar,
            ["Positioned", "BaseEvents", "Animated", "MinimapIcon", "InteractionAction"],
            ObjectSize: 5, Blocking: false, Model: "Metadata/Terrain/Doodads/Act5/Theopolis/Reliquary/relic_stand_v01_04.ao",
            Static: true));
        uint altar = PlayerInventories.InventoryId(CorruptionAltarRow);
        GameEvents.InventoryPick.Add(owner, (_, pick) => Task.FromResult(pick.InventoryId == altar));
        GameEvents.InventoryPlace.Add(owner, (_, place) => Task.FromResult(place.InventoryId == altar));
        GameEvents.InventoryItemAction.Add(owner, (_, action) => Task.FromResult(action.InventoryId == altar));
        GameEvents.CurrencyUsed.Add(owner, async (player, currency, inventoryId, _, _) =>
        {
            if (inventoryId != altar || ItemsFor(player).ByHash(currency.TypeHash)?.Id != AltarCorrupt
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
