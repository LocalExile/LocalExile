using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

// A legendary map (UniqueMaps) opens its own area, by the unique's name word, whatever base it is built on (#1092).
public sealed class LegendaryMapDeviceTests
{
    [Fact]
    public void Unique_map_opens_its_legendary_area_at_its_tier_level()
    {
        var device = MapDevice.Load("data", _ => null);
        var uniques = ClientTables.Table("UniqueMaps");
        var words = ClientTables.Table("Words");
        uint WordOf(string name) => words[uniques.First(r => r.Text("Name") == name).Int("WordsKey")].UInt("HASH32");
        var tier1 = new MapDevice.Slot(InstanceEntities.ObjectTypeHash("Metadata/Items/Maps/MapKeyTier1"), "MapKey", "Map (Tier 1)", 0, [], 0);
        // Without the item catalog the device knows no key tiers: the area's own Maps tier sets the level.

        var rewritten = device.Check([tier1 with { Rarity = ItemRarity.Unique, NameWords = [WordOf("Rewritten Distant Memory")] }], out string why);
        Assert.True(rewritten is not null, why);
        Assert.Equal("Synthesis_MapGuardian4", rewritten.Area.Id);
        Assert.Equal(15, rewritten.Area.Tier);
        Assert.Equal(82, rewritten.Area.Level);   // Maps' tier 15, not the WorldAreas level 68
        Assert.True(device.IsMapArea(rewritten.Area.Hash16));

        var machinarium = device.Check([tier1 with { Rarity = ItemRarity.Unique, NameWords = [WordOf("Doryani's Machinarium")] }], out why);
        Assert.Equal("MapWorldsMazeUnique", machinarium?.Area.Id);
        Assert.Equal(72, machinarium?.Area.Level);

        // Cortex has WorldAreas AreaLevel 79, which must not be downgraded by its legacy tier-4 Maps row (level 71).
        var cortex = device.Check([tier1 with { Rarity = ItemRarity.Unique, NameWords = [WordOf("Cortex")] }], out why);
        Assert.Equal("Synthesis_MapBoss", cortex?.Area.Id);
        Assert.Equal(79, cortex?.Area.Level);

        // Dedicated tier bases (The Beachhead tier 10/15) keep their own tier area instead of collapsing to tier 5.
        var items = new ItemCatalog("data");
        var deviceWithBases = MapDevice.Load("data", row => items.Row(row)?.Hash, items);
        var beachheadHigh = items.Find("Metadata/Items/Maps/MapWorldsHarbingerHigh")!;
        var high = deviceWithBases.Check([new MapDevice.Slot(beachheadHigh.Hash, beachheadHigh.Class, beachheadHigh.Name, beachheadHigh.Row, [], 0)
        {
            Rarity = ItemRarity.Unique, NameWords = [WordOf("The Beachhead")],
        }], out why);
        Assert.Equal("MapWorldsHarbingerHigh", high?.Area.Id);
        Assert.Equal(82, high?.Area.Level);
        // The catalogue builds a unique map on its 3.29 base with its fixed mods; a level override mod sets the area level.
        var catalog = new UniqueCatalog(items);
        var machinariumItem = catalog.NamedMap("Doryani's Machinarium", new Random(1))!;
        Assert.Equal(items.Find("Metadata/Items/Maps/MapKeyTier1")!.Hash, machinariumItem.TypeHash);
        Assert.Equal(4, machinariumItem.Mods.Count(m => m.Section == ModSection.Explicit));
        // On a generic key it plays at the key's tier, the Monster Level its tooltip shows (tier + 67).
        foreach (int keyTier in new[] { 1, 5 })
        {
            var key = items.Find($"Metadata/Items/Maps/MapKeyTier{keyTier}")!;
            var opened = deviceWithBases.Check([new MapDevice.Slot(key.Hash, key.Class, key.Name, key.Row, machinariumItem.Mods, 0)
                { Rarity = ItemRarity.Unique, NameWords = machinariumItem.NameWords }], null, items.Mods, out why);
            Assert.Equal("MapWorldsMazeUnique", opened?.Area.Id);
            Assert.Equal(keyTier + 67, opened?.Area.Level);
        }
        var memory = catalog.NamedMap("Rewritten Distant Memory", new Random(1))!;
        var memoryType = items.ByHash(memory.TypeHash)!;
        var memoryRun = deviceWithBases.Check([new MapDevice.Slot(memory.TypeHash, memoryType.Class, memoryType.Name, memoryType.Row,
            memory.Mods, 0) { Rarity = ItemRarity.Unique, NameWords = memory.NameWords }], null, items.Mods, out why);
        Assert.True(memoryRun is not null, why);
        Assert.Equal("Synthesis_MapGuardian4", memoryRun.Area.Id);
        Assert.Equal(81, memoryRun.Area.Level);   // map_item_level_override 81

        // The same name words on a non-unique map do not pick a legendary area.
        Assert.Null(device.UniqueAreaOf([]));
        var rare = device.Check([tier1 with { Rarity = ItemRarity.Rare, NameWords = [WordOf("Rewritten Distant Memory")] }], out _);
        Assert.NotEqual("Synthesis_MapGuardian4", rare?.Area.Id);
    }
}
