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

            // 6. Private tab strips only trade price directives (~price / ~b/o / ~exact / ~skip) and keeps other ~ notes intact.
            var baseType = catalog.All.First(t => t.Class == "Ring" && t.Components.Contains("Base"));
            int privateNormalTab = Enumerable.Range(0, stash.Count).First(i => stash.IsShownTab(i) && stash.TabType(i) == 0 && !stash.IsPublic(i));
            var mixed = ItemCatalog.Create(baseType) with { Note = "Symbiotic pair #AABBCC-A\n~price 5 divine" };
            var placedMixed = stash.Place(privateNormalTab, 4, 0, new InventoryItem(901, 0, 0, mixed), ShapeOf, out string why1);
            Assert.True(placedMixed is not null, why1);
            Assert.Equal("Symbiotic pair #AABBCC-A", placedMixed!.Value.Placed.Item.Note);

            var tildeCustom = ItemCatalog.Create(baseType) with { Note = "~20 maps left" };
            var placedTilde = stash.Place(privateNormalTab, 6, 0, new InventoryItem(903, 0, 0, tildeCustom), ShapeOf, out string whyTilde);
            Assert.True(placedTilde is not null, whyTilde);
            Assert.Equal("~20 maps left", placedTilde!.Value.Placed.Item.Note);

            var tildeAndPrice = ItemCatalog.Create(baseType) with { Note = "~20 maps left\n~exact 1 mirror\n~skip" };
            var placedTildeAndPrice = stash.Place(privateNormalTab, 7, 0, new InventoryItem(904, 0, 0, tildeAndPrice), ShapeOf, out string whyTilde2);
            Assert.True(placedTildeAndPrice is not null, whyTilde2);
            Assert.Equal("~20 maps left", placedTildeAndPrice!.Value.Placed.Item.Note);

            var purePrice = ItemCatalog.Create(baseType) with { Note = "~b/o 10 chaos" };
            var placedPrice = stash.Place(privateNormalTab, 5, 0, new InventoryItem(902, 0, 0, purePrice), ShapeOf, out string why2);
            Assert.True(placedPrice is not null, why2);
            Assert.Null(placedPrice!.Value.Placed.Item.Note);

            // 7. Merging a noted Chaos Orb into an unmarked stack preserves the note in inventory and stash (grid + slotted).
            var chaosType = catalog.Find("Chaos Orb")!;
            var unmarkedChaos = ItemCatalog.Create(chaosType) with { StackSize = 2 };
            var notedChaos = ItemCatalog.Create(chaosType) with { StackSize = 1, Note = "~20 maps left" };

            // 7a. Inventory Place merge (cursor noted onto unmarked stack).
            var invTarget = items.Add(PlayerInventories.MainInventory, 5, 0, unmarkedChaos);
            var invNoted = items.Add(PlayerInventories.MainInventory, 6, 0, notedChaos);
            Assert.NotNull(items.PickUp(PlayerInventories.MainInventory, invNoted.Id));
            var placedMerge = items.Place(PlayerInventories.MainInventory, 5, 0, ShapeOf, out string whyInvMerge);
            Assert.True(placedMerge is not null, whyInvMerge);
            Assert.True(placedMerge!.Merged);
            Assert.Equal((ushort)3, placedMerge.Placed.Item.StackSize);
            Assert.Equal("~20 maps left", placedMerge.Placed.Item.Note);

            // 7b. Inventory AddStacked merge (noted onto unmarked stack).
            var invTarget2 = items.Add(PlayerInventories.MainInventory, 7, 0, unmarkedChaos);
            items.Remove(PlayerInventories.MainInventory, invTarget.Id);
            var invStacked = items.AddStacked(PlayerInventories.MainInventory, notedChaos, ShapeOf);
            Assert.Single(invStacked.Changed);
            Assert.Equal((ushort)3, invStacked.Changed[0].Item.StackSize);
            Assert.Equal("~20 maps left", invStacked.Changed[0].Item.Note);
            items.Remove(PlayerInventories.MainInventory, invTarget2.Id);

            // 7c. Stash Merge (private Normal tab) preserves note across reload.
            var stashUnmarked = stash.Place(privateNormalTab, 0, 4, new InventoryItem(910, 0, 0, unmarkedChaos), ShapeOf, out string whyS1);
            Assert.True(stashUnmarked is not null, whyS1);
            var stashMerged = stash.Merge(privateNormalTab, 0, 4, new InventoryItem(911, 0, 0, notedChaos), ShapeOf);
            Assert.NotNull(stashMerged);
            Assert.Equal((ushort)3, stashMerged!.Value.Stack.Item.StackSize);
            Assert.Equal("~20 maps left", stashMerged.Value.Stack.Item.Note);

            // 7d. Stash AddStacked (private Normal tab) preserves note on unmarked stack.
            var stashUnmarked2 = stash.Place(privateNormalTab, 1, 4, new InventoryItem(912, 0, 0, unmarkedChaos), ShapeOf, out string whyS2);
            Assert.True(stashUnmarked2 is not null, whyS2);
            var notedOther = ItemCatalog.Create(chaosType) with { StackSize = 1, Note = "keep for crafting" };
            var stashStacked = stash.AddStacked(privateNormalTab, notedOther, ShapeOf, out string whyS3);
            Assert.True(stashStacked is not null, whyS3);
            Assert.Single(stashStacked!.Changed);
            Assert.Equal(stashUnmarked2!.Value.Placed.Id, stashStacked.Changed[0].Id);
            Assert.Equal((ushort)3, stashStacked.Changed[0].Item.StackSize);
            Assert.Equal("keep for crafting", stashStacked.Changed[0].Item.Note);

            // 7e. Slotted Currency tab AddStacked preserves note on unmarked stack and survives restart.
            int currencyTab = Enumerable.Range(0, stash.Count).First(i => stash.IsShownTab(i) && stash.TabType(i) == StashRules.Currency);
            Assert.NotNull(stash.AddStacked(currencyTab, unmarkedChaos, ShapeOf, out string whyC1));
            var currencyMerged = stash.AddStacked(currencyTab, notedChaos, ShapeOf, out string whyC2);
            Assert.True(currencyMerged is not null, whyC2);
            Assert.Single(currencyMerged!.Changed);
            Assert.Equal((ushort)3, currencyMerged.Changed[0].Item.StackSize);
            Assert.Equal("~20 maps left", currencyMerged.Changed[0].Item.Note);

            AccountStash.Forget(stashKey);
            stash = AccountStash.For(stashKey, catalog);
            Assert.Equal("~20 maps left", stash.Inventory(privateNormalTab).Items.Single(i => i.Id == stashMerged.Value.Stack.Id).Item.Note);
            Assert.Equal("keep for crafting", stash.Inventory(privateNormalTab).Items.Single(i => i.Id == stashUnmarked2.Value.Placed.Id).Item.Note);
            Assert.Equal("~20 maps left", stash.Inventory(currencyTab).Items.Single(i => i.Item.TypeHash == chaosType.Hash).Item.Note);
        }
        finally
        {
            PlayerInventories.Forget(account);
            AccountStash.Forget(stashKey);
        }
    }
}
