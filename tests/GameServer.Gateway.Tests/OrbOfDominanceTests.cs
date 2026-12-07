using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>Orb of Dominance (CurrencyItems Action upgrade_influence_mod) and Awakener's Orb (transfer_item_influence) on
/// influenced armour.</summary>
public class OrbOfDominanceTests
{
    static ModCatalog.Mod Mod(int row) => Program.Items.Mods.Row(row)!;

    // InfluenceModUpgrades rows 82 and 83: two Hunter body armour prefixes and their exact upgrades.
    const int Curse = 21980, Regeneration = 21981, CurseElevated = 25851, ObsoleteCurseElevated = 25850, RegenerationElevated = 25852;

    // StrMasterItemGenerationCannotChangePrefixes, the crafted "Prefixes Cannot Be Changed" suffix.
    const int PrefixesLocked = 9403;

    // The Crusader body armour mod PhysTakenAsLightningInfluence1 and the Hunter PhysTakenAsChaosInfluence1_ of its family.
    const int CrusaderPhysAsLightning = 21932, HunterPhysAsChaos = 21978;

    static Item HunterBodyArmour(params int[] rows) => BodyArmour(ItemInfluence.Hunter, rows);

    static Item BodyArmour(ItemInfluence influence, params int[] rows) =>
        ItemCatalog.Create(Program.Items.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!) with
        {
            Rarity = ItemRarity.Rare,
            NameWords = [111u, 222u],
            ItemLevel = 82,
            Identified = true,
            Influences = influence,
            Mods = [.. rows.Select(r => Mod(r).Roll(ModSection.Explicit, new Random(1)))],
        };

    static int[] Rows(Item item) =>
        [.. item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => Program.Items.Mods.ByHash(m.Hash)!.Row)];

    [Fact]
    public async Task Dominance_through_the_currency_use_upgrades_by_the_client_table_and_spends_one_orb()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);
        uint inventory = PlayerInventories.InventoryId(PlayerInventories.MainInventory);
        var orbs = items.Add(PlayerInventories.MainInventory, 0, 0,
            ItemCatalog.Create(Program.Items.Find(CurrencyEffects.OrbOfDominance)!) with { StackSize = 200 });
        int Left() => items.Items(PlayerInventories.MainInventory).Single(i => i.Id == orbs.Id).Item.StackSize;

        // One use on a fresh copy of the item: its explicit rows after, and how many orbs it took.
        async Task<(int[] Rows, int Spent, Item After)> Use(Item item)
        {
            var placed = items.Add(PlayerInventories.MainInventory, 4, 0, item);
            int before = Left();
            await Game.UseItemOn(player, new(inventory, orbs.Id, inventory, placed.Id), "");
            var after = items.Items(PlayerInventories.MainInventory).Single(i => i.Id == placed.Id).Item;
            items.Remove(PlayerInventories.MainInventory, placed.Id);
            return (Rows(after), before - Left(), after);
        }

        // Both outcomes on the reviewed item, each with the exact row from InfluenceModUpgrades: the curse goes to the
        // current Elevated 25851 (not the obsolete 25850), and life regeneration to RegenerateLifeOverMaven.
        // The pick is the area's random, so the item is used until both have happened.
        var seen = new HashSet<int>();
        for (int i = 0; i < 64 && seen.Count < 2; i++)
        {
            var (rows, spent, after) = await Use(HunterBodyArmour(Curse, Regeneration));
            Assert.Equal(1, spent);
            Assert.Equal((82, ItemRarity.Rare), (after.ItemLevel, after.Rarity));
            int survivor = Assert.Single(rows);
            Assert.Contains(survivor, new[] { CurseElevated, RegenerationElevated });
            seen.Add(survivor);
        }
        Assert.Equal(new[] { CurseElevated, RegenerationElevated }, seen.Order());

        // An Elevated mod rerolls in place, the current row and the obsolete one alike.
        foreach (int elevated in new[] { CurseElevated, ObsoleteCurseElevated })
        {
            var (rows, spent, _) = await Use(HunterBodyArmour(elevated, Regeneration));
            Assert.Equal(1, spent);
            Assert.Contains(Assert.Single(rows), new[] { elevated, RegenerationElevated });
        }

        // Refused, with no orb spent and the item unchanged: one influenced mod, normal and unique rarity, corrupted,
        // mirrored, a fractured mod (one eligible left), prefixes locked by the bench craft, and another item class.
        var pair = HunterBodyArmour(Curse, Regeneration);
        foreach (var refused in new[]
        {
            HunterBodyArmour(Curse), pair with { Rarity = ItemRarity.Normal }, pair with { Rarity = ItemRarity.Unique },
            pair with { Corrupted = true }, pair with { Mirrored = true }, pair with { FracturedCount = 1 },
            HunterBodyArmour(Curse, Regeneration, PrefixesLocked),
            pair with { TypeHash = Program.Items.Find("Metadata/Items/Rings/Ring1")!.Hash },
        })
        {
            var (rows, spent, _) = await Use(refused);
            Assert.Equal(0, spent);
            Assert.Equal(Rows(refused), rows);
        }
    }

    [Fact]
    public void Dominance_picks_the_removed_and_the_upgraded_mod_uniformly()
    {
        // Three spawnable Hunter body armour mods from the client table, each upgrading to a row none of the others is.
        var upgrades = new List<(int From, int To)>();
        foreach (var r in GameServer.Core.ClientTables.Table("InfluenceModUpgrades"))
        {
            int from = r.Int("InfluenceMod"), to = r.Int("UpgradedMod");
            if (upgrades.Count < 3 && Mod(from).SpawnWeights.Any(w => w.Tag == "body_armour_basilisk" && w.Weight > 0)
                && upgrades.All(u => u.To != to && u.From != to && u.To != from))
                upgrades.Add((from, to));
        }
        Assert.Equal(3, upgrades.Count);
        var item = HunterBodyArmour([.. upgrades.Select(u => u.From)]);
        var random = new Random(12345);
        var removed = new Dictionary<int, int>();
        var upgraded = new Dictionary<int, int>();
        const int Trials = 6000;
        for (int i = 0; i < Trials; i++)
        {
            var rows = Rows(OrbOfDominance.Apply(Program.Items, item, random)!);
            Assert.Equal(2, rows.Length);
            foreach (var (from, to) in upgrades)
            {
                if (!rows.Contains(from) && !rows.Contains(to)) removed[from] = removed.GetValueOrDefault(from) + 1;
                if (rows.Contains(to)) upgraded[from] = upgraded.GetValueOrDefault(from) + 1;
            }
        }
        // Three eligible mods: each is removed and each is upgraded one time in three (±3 %).
        foreach (var (from, _) in upgrades)
        {
            Assert.InRange(removed.GetValueOrDefault(from) / (double)Trials, 1 / 3.0 - 0.03, 1 / 3.0 + 0.03);
            Assert.InRange(upgraded.GetValueOrDefault(from) / (double)Trials, 1 / 3.0 - 0.03, 1 / 3.0 + 0.03);
        }
    }

    [Fact]
    public async Task Awakening_keeps_one_influenced_mod_of_each_item_for_one_orb_and_refuses_the_rest()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);
        uint inventory = PlayerInventories.InventoryId(PlayerInventories.MainInventory);

        // Awakener's Orb (C→S 0x73): the first item is destroyed and the second comes back rare with both influences, one
        // influenced mod of each that share no family (Craft of Exile's awaken) and new mods to 4-6, for one orb. The Hunter
        // physical-as-chaos mod shares its family with the Crusader physical-as-lightning one, so the curse is always kept
        // and the other never comes back.
        var awakeners = items.Add(PlayerInventories.MainInventory, 1, 0,
            ItemCatalog.Create(Program.Items.Find(InfluencedItems.AwakenersOrb)!) with { StackSize = 10 });
        int Awakeners() => items.Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Id == awakeners.Id)?.Item.StackSize ?? 0;
        async Task<(Item? Donor, Item Target, int Spent)> Awaken(Item donor, Item target)
        {
            var placedDonor = items.Add(PlayerInventories.MainInventory, 4, 0, donor);
            var placedTarget = items.Add(PlayerInventories.MainInventory, 6, 0, target);
            int before = Awakeners();
            await Game.UseItemOnTwo(player, new(inventory, awakeners.Id, inventory, placedDonor.Id, inventory, placedTarget.Id), "");
            var main = items.Items(PlayerInventories.MainInventory);
            var donorAfter = main.FirstOrDefault(i => i.Id == placedDonor.Id)?.Item;
            var targetAfter = main.Single(i => i.Id == placedTarget.Id).Item;
            if (donorAfter is not null) items.Remove(PlayerInventories.MainInventory, placedDonor.Id);
            items.Remove(PlayerInventories.MainInventory, placedTarget.Id);
            return (donorAfter, targetAfter, before - Awakeners());
        }
        var hunter = BodyArmour(ItemInfluence.Hunter, Curse, HunterPhysAsChaos);
        var crusader = BodyArmour(ItemInfluence.Crusader, CrusaderPhysAsLightning);
        for (int i = 0; i < 8; i++)
        {
            var (gone, awakened, spent) = await Awaken(hunter, crusader);
            Assert.Null(gone);
            Assert.Equal(1, spent);
            Assert.Equal((ItemInfluence.Hunter | ItemInfluence.Crusader, ItemRarity.Rare, 82),
                (awakened.Influences, awakened.Rarity, awakened.ItemLevel));
            var rows = Rows(awakened);
            Assert.Contains(Curse, rows);
            Assert.Contains(CrusaderPhysAsLightning, rows);
            Assert.DoesNotContain(HunterPhysAsChaos, rows);
            Assert.InRange(rows.Length, 4, 6);
        }

        // Refused, with no orb spent and both items as they were: the same influence, an only pair of one family, a donor
        // with two influences or a gem socketed, a corrupted target, and another item class.
        foreach (var (donor, target) in new[]
        {
            (hunter, hunter), (BodyArmour(ItemInfluence.Hunter, HunterPhysAsChaos), crusader),
            (hunter with { Influences = ItemInfluence.Hunter | ItemInfluence.Warlord }, crusader),
            (hunter with { Sockets = [new(SocketColour.Red, ItemCatalog.Create(Program.Items.FindGem("Ice Shot")!.Value.Type))] }, crusader),
            (hunter, crusader with { Corrupted = true }),
            (hunter, crusader with { TypeHash = Program.Items.Find("Metadata/Items/Rings/Ring1")!.Hash }),
        })
        {
            var (donorAfter, targetAfter, spent) = await Awaken(donor, target);
            Assert.Equal(0, spent);
            Assert.Equal(Rows(donor), Rows(Assert.IsType<Item>(donorAfter)));
            Assert.Equal(Rows(target), Rows(targetAfter));
        }
    }
}
