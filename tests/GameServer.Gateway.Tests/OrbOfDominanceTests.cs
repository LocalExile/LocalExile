using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>Orb of Dominance (CurrencyItems Action upgrade_influence_mod) on influenced armour.</summary>
public class OrbOfDominanceTests
{
    static ItemRolls Rolls => new(Program.Items);
    static ItemCatalog.BaseType Helmet => Program.Items.Find("Metadata/Items/Armours/Helmets/HelmetStr1")!;
    static ItemCatalog.BaseType Ring => Program.Items.Find("Metadata/Items/Rings/Ring1")!;

    /// <summary>A helmet influenced family's spawnable tiers (lowest first) and its Elevated mod.</summary>
    static (List<ModCatalog.Mod> Tiers, ModCatalog.Mod Elevated) Family(string tag, int side, int skip = 0)
    {
        static string Key(string id) => System.Text.RegularExpressions.Regex.Replace(id, "Maven|[0-9]+|_+", "");
        var mods = Program.Items.Mods.All.Where(m => m.GenerationType == side && m.SpawnWeights.Any(w => w.Tag == tag)).ToList();
        return mods.Where(m => !m.Id.Contains("Maven") && m.SpawnWeights.Any(w => w.Tag == tag && w.Weight > 0))
            .GroupBy(m => Key(m.Id))
            .Select(g => (Tiers: g.OrderBy(m => m.Level).ThenBy(m => m.Row).ToList(),
                Elevated: mods.SingleOrDefault(m => m.Id.Contains("Maven") && Key(m.Id) == g.Key)))
            .Where(f => f.Tiers.Count >= 2 && f.Elevated is not null)
            .OrderBy(f => f.Tiers[0].Row).Skip(skip).Select(f => (f.Tiers, f.Elevated!)).First();
    }

    static Item Influenced(params ModCatalog.Mod[] mods) => ItemCatalog.Create(Helmet) with
    {
        Rarity = ItemRarity.Rare,
        NameWords = [111u, 222u],
        ItemLevel = 86,
        Identified = true,
        Influences = ItemInfluence.Shaper | ItemInfluence.Elder,
        Mods = [.. mods.Select(m => m.Roll(ModSection.Explicit, new Random(1)))],
    };

    static string[] Ids(Item item) =>
        [.. item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => Program.Items.Mods.ByHash(m.Hash)!.Id)];

    [Fact]
    public void Dominance_removes_one_influenced_mod_and_upgrades_another_up_to_elevated()
    {
        var (shaper, shaperElevated) = Family("helmet_shaper", ItemRolls.Prefix);
        var (elder, _) = Family("helmet_elder", ItemRolls.Suffix);

        // Two influenced mods: one leaves, the other goes one tier up (the table's action is dispatched).
        var low = Influenced(shaper[0], elder[0]);
        var orb = Program.Items.Find(CurrencyEffects.OrbOfDominance)!;
        Assert.Equal("upgrade_influence_mod", Program.Items.CurrencyAction(orb));
        Assert.True(CurrencyEffects.TryAction(Program.Items, Rolls, low, orb, new Random(3), out var viaTable));
        var one = Ids(viaTable!);
        Assert.Single(one);
        Assert.True(one[0] == shaper[1].Id || one[0] == elder[1].Id);

        // The top tier becomes the family's Elevated mod, and an Elevated mod rerolls in place.
        for (int seed = 0; seed < 20; seed++)
        {
            var top = Rolls.Dominance(Influenced(shaper[^1], elder[0]), new Random(seed))!;
            if (Ids(top)[0] == shaperElevated.Id) break;
            Assert.Equal(elder[1].Id, Ids(top)[0]);
            Assert.NotEqual(19, seed);
        }
        for (int seed = 0; seed < 20; seed++)
        {
            var again = Rolls.Dominance(Influenced(shaperElevated, elder[0]), new Random(seed))!;
            if (Ids(again)[0] == shaperElevated.Id) break;
            Assert.NotEqual(19, seed);
        }

        // Refused, the item unchanged: a single influenced mod, normal and unique rarity, corrupted, mirrored, a fractured
        // mod (only one eligible left) and another item class.
        var pair = Influenced(shaper[0], elder[0]);
        Assert.Null(Rolls.Dominance(Influenced(shaper[0]), new Random(1)));
        Assert.Null(Rolls.Dominance(pair with { Rarity = ItemRarity.Normal }, new Random(1)));
        Assert.Null(Rolls.Dominance(pair with { Rarity = ItemRarity.Unique }, new Random(1)));
        Assert.Null(Rolls.Dominance(pair with { Corrupted = true }, new Random(1)));
        Assert.Null(Rolls.Dominance(pair with { Mirrored = true }, new Random(1)));
        Assert.Null(Rolls.Dominance(pair with { FracturedCount = 1 }, new Random(1)));
        Assert.Null(Rolls.Dominance(pair with { TypeHash = Ring.Hash }, new Random(1)));
        Assert.Equal([shaper[0].Id, elder[0].Id], Ids(pair));
    }

    [Fact]
    public void Dominance_picks_the_removed_and_the_upgraded_mod_uniformly()
    {
        var (a, _) = Family("helmet_shaper", ItemRolls.Prefix);
        var (b, _) = Family("helmet_shaper", ItemRolls.Prefix, skip: 1);
        var (c, _) = Family("helmet_elder", ItemRolls.Suffix);
        var item = Influenced(a[0], b[0], c[0]);
        var random = new Random(12345);
        var removed = new Dictionary<string, int>();
        var upgraded = new Dictionary<string, int>();
        const int Trials = 6000;
        for (int i = 0; i < Trials; i++)
        {
            var ids = Ids(Rolls.Dominance(item, random)!);
            Assert.Equal(2, ids.Length);
            foreach (var (base0, tier1) in new[] { (a[0].Id, a[1].Id), (b[0].Id, b[1].Id), (c[0].Id, c[1].Id) })
            {
                if (!ids.Contains(base0) && !ids.Contains(tier1)) removed[base0] = removed.GetValueOrDefault(base0) + 1;
                if (ids.Contains(tier1)) upgraded[base0] = upgraded.GetValueOrDefault(base0) + 1;
            }
        }
        // Three eligible mods: each is removed and each is upgraded one time in three (±3 %).
        foreach (var id in new[] { a[0].Id, b[0].Id, c[0].Id })
        {
            Assert.InRange(removed.GetValueOrDefault(id) / (double)Trials, 1 / 3.0 - 0.03, 1 / 3.0 + 0.03);
            Assert.InRange(upgraded.GetValueOrDefault(id) / (double)Trials, 1 / 3.0 - 0.03, 1 / 3.0 + 0.03);
        }
    }
}
