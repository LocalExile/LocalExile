using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class OrbOfChanceUniqueTests
{
    [Fact]
    public void Orb_of_chance_rolls_startup_uniques_enforces_329_guards_and_preserves_metadata()
    {
        var items = Program.Items;
        var rolls = Program.Rolls;
        var uniques = Program.UniqueItems;
        Assert.NotNull(uniques);
        Assert.Same(uniques, Game.Uniques);

        var woolShoesType = items.Find("Metadata/Items/Armours/Boots/BootsInt1")!;
        var enchantMod = items.Mods.All.First(m => m.DefaultSection == ModSection.Enchant && m.Stats.Count > 0)
            .Roll(ModSection.Enchant, new Random(1));
        var skinDonor = ItemCatalog.Create(woolShoesType);
        var baseBoots = ItemCatalog.Create(woolShoesType) with
        {
            ItemLevel = 12,
            Quality = 10,
            AlternateQualityType = 3,
            DefenceBaseRoll = 27,
            MemoryStrands = 4,
            Intangibility = 2,
            Split = true,
            Influences = ItemInfluence.Shaper,
            Sockets = [new(SocketColour.Blue), new(SocketColour.Green)],
            Links = [2],
            SkinTransferSource = skinDonor,
            Mods = [enchantMod],
        };

        // 1. Binary-compatible 3-arg CurrencyEffects.Chance rolls an eligible unique and preserves all item metadata.
        Item? rolledUnique = null;
        int rareCount = 0, magicCount = 0;
        for (int attempt = 0; attempt < 500; attempt++)
        {
            var chanced = CurrencyEffects.Chance(baseBoots, rolls, new Random(attempt + 1));
            Assert.NotNull(chanced);
            Assert.True(chanced.Identified);
            if (chanced.Rarity == ItemRarity.Unique) { rolledUnique ??= chanced; break; }
            if (chanced.Rarity == ItemRarity.Rare) rareCount++;
            else if (chanced.Rarity == ItemRarity.Magic) magicCount++;
        }
        Assert.NotNull(rolledUnique);
        Assert.Equal(ItemRarity.Unique, rolledUnique.Rarity);
        Assert.Equal((byte)12, rolledUnique.ItemLevel);
        Assert.Equal((byte)10, rolledUnique.Quality);
        Assert.Equal((byte?)3, rolledUnique.AlternateQualityType);
        Assert.Equal((byte)27, rolledUnique.DefenceBaseRoll);
        Assert.Equal((byte)4, rolledUnique.MemoryStrands);
        Assert.Equal((byte)2, rolledUnique.Intangibility);
        Assert.True(rolledUnique.Split);
        Assert.Equal(ItemInfluence.Shaper, rolledUnique.Influences);
        Assert.Same(skinDonor, rolledUnique.SkinTransferSource);
        Assert.Contains(rolledUnique.Mods, m => m.Section == ModSection.Enchant && m.Hash == enchantMod.Hash);
        Assert.True(rareCount > 0 && magicCount > 0);

        // 2. Explicit Ruthless/HardMode overload works and flasks remain refused.
        Assert.NotNull(CurrencyEffects.Chance(baseBoots, rolls, new Random(99), uniques, hardMode: true));
        Assert.Null(rolls.Chance(ItemCatalog.Create(items.Find("Metadata/Items/Flasks/FlaskLife1")!) with { ItemLevel = 5 }, new Random(1)));

        // 3. 3.29 admission guards: Eldritch implicits are refused; Synthesised bases never roll Unique.
        var eldritchMod = items.Mods.All.First(m => m.GenerationType == ItemRolls.EaterImplicit && m.Stats.Count > 0)
            .Roll(ModSection.Implicit, new Random(1));
        var eldritchBoots = ItemCatalog.Create(woolShoesType) with { ItemLevel = 75, Mods = [eldritchMod] };
        Assert.True(rolls.HasEldritchImplicit(eldritchBoots));
        Assert.Null(CurrencyEffects.Chance(eldritchBoots, rolls, new Random(1), uniques, hardMode: false));

        var synthesisedBoots = ItemCatalog.Create(woolShoesType) with { ItemLevel = 75, Synthesised = true };
        for (int attempt = 0; attempt < 200; attempt++)
        {
            var rolled = CurrencyEffects.Chance(synthesisedBoots, rolls, new Random(attempt + 1), uniques, hardMode: false);
            Assert.NotNull(rolled);
            Assert.NotEqual(ItemRarity.Unique, rolled.Rarity);
        }
    }
}
