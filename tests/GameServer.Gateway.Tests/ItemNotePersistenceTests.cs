using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class ItemNotePersistenceTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Item_note_persists_across_private_stash_uniques_tab_equipment_ground_and_restart()
    {
        var catalog = new ItemCatalog("data");
        TestEnvironment.OpenOwnSaves("itemnotes");
        string account = "NoteKeep" + Guid.NewGuid().ToString("N")[..10];
        string stashKey = AccountStash.Key(account, "Standard");
        const string legacyNote = "Legacy version: last in patch 2.6 (changed in 3.0.0)";
        PlayerInventories.Shape? ShapeOf(Item item) =>
            catalog.ByHash(item.TypeHash) is { } bt ? new PlayerInventories.Shape(bt.Width, bt.Height, bt.Class, bt.MaxStack) : null;

        try
        {
            var uniques = new UniqueCatalog(catalog, "data");
            var uniqueDef = uniques.Find("Chalice of Horrors") ?? uniques.All.First(u => catalog.Stash.Uniques.Find(uniques.Create(u, new Random(1))!) is not null);
            var uniqueItem = uniques.Create(uniqueDef, new Random(42))! with { Note = legacyNote };

            var items = PlayerInventories.For(account, catalog);
            var stash = AccountStash.For(stashKey, catalog);

            // 1. Put noted legacy unique in inventory -> move into private Normal tab -> take back out.
            var added = items.Add(PlayerInventories.MainInventory, 0, 0, uniqueItem);
            Assert.Equal(legacyNote, added.Item.Note);

            int normalTab = Enumerable.Range(0, stash.Count).First(i => stash.IsShownTab(i) && stash.TabType(i) == 0 && !stash.IsPublic(i));
            var toNormal = ItemMoves.InventoryToStash(stash, items, normalTab, added.Id, ShapeOf, out string whyNormal);
            Assert.True(toNormal is not null, whyNormal);
            Assert.Equal(legacyNote, toNormal!.TabAdded.Single().Item.Note);

            // Simulate server restart while item is in the private Normal tab.
            AccountStash.Forget(stashKey);
            stash = AccountStash.For(stashKey, catalog);
            var reloadedInNormal = stash.Inventory(normalTab).Items.Single(i => i.Id == toNormal.TabAdded.Single().Id);
            Assert.Equal(legacyNote, reloadedInNormal.Item.Note);

            var backToInv = ItemMoves.StashToInventory(stash, items, normalTab, reloadedInNormal.Id, ShapeOf);
            Assert.NotNull(backToInv);
            var inInv = backToInv!.InventoryAdded.Single();
            Assert.Equal(legacyNote, inInv.Item.Note);

            // 2. Move into Unique Collection Tab -> restart -> take back out.
            int uniqueTab = Enumerable.Range(0, stash.Count).First(i => stash.IsShownTab(i) && stash.TabType(i) == StashRules.Unique);
            Assert.False(stash.IsPublic(uniqueTab));
            var toUnique = ItemMoves.InventoryToStash(stash, items, uniqueTab, inInv.Id, ShapeOf, out string whyUnique);
            Assert.True(toUnique is not null, whyUnique);
            int uniqueSubTab = toUnique!.Tab;
            uint uniqueStashItemId = toUnique.TabAdded.Single().Id;
            Assert.Equal(legacyNote, toUnique.TabAdded.Single().Item.Note);

            AccountStash.Forget(stashKey);
            stash = AccountStash.For(stashKey, catalog);
            var reloadedInUnique = stash.Inventory(uniqueSubTab).Items.Single(i => i.Id == uniqueStashItemId);
            Assert.Equal(legacyNote, reloadedInUnique.Item.Note);

            var outOfUnique = ItemMoves.StashToInventory(stash, items, uniqueSubTab, uniqueStashItemId, ShapeOf);
            Assert.NotNull(outOfUnique);
            var outItem = outOfUnique!.InventoryAdded.Single();
            Assert.Equal(legacyNote, outItem.Item.Note);

            // 3. Equip / wear item -> restart -> reload worn equipment.
            var picked = items.PickUp(PlayerInventories.MainInventory, outItem.Id);
            Assert.NotNull(picked);
            byte equipRow = PlayerInventories.Offhand1;
            if (items.Place(equipRow, 0, 0, ShapeOf, out _) is null)
            {
                equipRow = PlayerInventories.BodyArmour;
                Assert.NotNull(items.Place(equipRow, 0, 0, ShapeOf, out _));
            }
            Assert.Equal(legacyNote, items.Items(equipRow).Single().Item.Note);

            PlayerInventories.Forget(account);
            items = PlayerInventories.For(account, catalog);
            var wornAfterRestart = items.Items(equipRow).Single();
            Assert.Equal(legacyNote, wornAfterRestart.Item.Note);

            // 4. Drop on the ground (WorldItemObject) -> serialize payload -> pick back up -> restart.
            var unequipped = items.PickUp(equipRow, wornAfterRestart.Id);
            Assert.NotNull(unequipped);
            var ground = new WorldItemObject(100, 100, unequipped!.Item) { PlayerDropped = true };
            Assert.Equal(legacyNote, ground.Item.Note);
            Assert.NotEmpty(ground.Blob(justDropped: true));
            Assert.NotEmpty(ground.Item.Payload());

            // Pick back up into main inventory.
            items.Remove(PlayerInventories.Cursor, unequipped.Id);
            var pickedUp = items.Add(PlayerInventories.MainInventory, 0, 0, ground.Item);
            Assert.Equal(legacyNote, pickedUp.Item.Note);

            PlayerInventories.Forget(account);
            items = PlayerInventories.For(account, catalog);
            Assert.Equal(legacyNote, items.Items(PlayerInventories.MainInventory).Single(i => i.Id == pickedUp.Id).Item.Note);
        }
        finally
        {
            PlayerInventories.Forget(account);
            AccountStash.Forget(stashKey);
        }
    }

    [Fact]
    public void Private_stash_tab_strips_only_trade_price_lines_and_keeps_non_trade_notes()
    {
        var catalog = new ItemCatalog("data");
        TestEnvironment.OpenOwnSaves("itemnotes_trade");
        string account = "NoteTrade" + Guid.NewGuid().ToString("N")[..10];
        string stashKey = AccountStash.Key(account, "Standard");
        PlayerInventories.Shape? ShapeOf(Item item) =>
            catalog.ByHash(item.TypeHash) is { } bt ? new PlayerInventories.Shape(bt.Width, bt.Height, bt.Class, bt.MaxStack) : null;

        try
        {
            var baseType = catalog.All.First(t => t.Class == "Ring" && t.Components.Contains("Base"));
            var stash = AccountStash.For(stashKey, catalog);
            int normalTab = Enumerable.Range(0, stash.Count).First(i => stash.IsShownTab(i) && stash.TabType(i) == 0 && !stash.IsPublic(i));

            // Mixed note (mod note + trade price line) -> keeps mod note, strips ~price line.
            var mixed = ItemCatalog.Create(baseType) with { Note = "Symbiotic pair #AABBCC-A\n~price 5 divine" };
            var placedMixed = stash.Place(normalTab, 0, 0, new InventoryItem(1, 0, 0, mixed), ShapeOf, out string why1);
            Assert.True(placedMixed is not null, why1);
            Assert.Equal("Symbiotic pair #AABBCC-A", placedMixed!.Value.Placed.Item.Note);

            // Pure trade price note -> cleared in private tab.
            var purePrice = ItemCatalog.Create(baseType) with { Note = "~b/o 10 chaos" };
            var placedPrice = stash.Place(normalTab, 1, 0, new InventoryItem(2, 0, 0, purePrice), ShapeOf, out string why2);
            Assert.True(placedPrice is not null, why2);
            Assert.Null(placedPrice!.Value.Placed.Item.Note);
        }
        finally
        {
            AccountStash.Forget(stashKey);
        }
    }
}
