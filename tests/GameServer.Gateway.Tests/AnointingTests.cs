using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Blight;

namespace GameServer.Gateway.Tests;

public sealed class AnointingTests
{
    [Fact]
    public void Anointed_passives_grant_notable_stats_deduplicate_allocated_and_support_stranglegrasp_and_tattoos()
    {
        var items = Program.Items;
        var mods = items.Mods;
        var tree = Program.Passives;
        var amuletBase = items.Find("Amber Amulet")!;

        // 4918 = Indiscriminate Revenge, 15226 = Cruel Retort, 36687 = Avatar of the Hunt (-28849 as signed short),
        // 37425 = Practised Reapplication, plus a +30 attribute notable for attribute & tattoo checks.
        ushort n1 = 4918, n2 = 15226, n3 = 36687, n4 = 37425;
        Assert.NotNull(tree.Find(n1));
        Assert.NotNull(tree.Find(n2));
        Assert.NotNull(tree.Find(n3));
        Assert.NotNull(tree.Find(n4));

        var gp1 = mods.ById("GrantedPassive")!;
        var gp2 = mods.ById("GrantedPassive2")!;
        var gp3 = mods.ById("GrantedPassive3")!;
        var gp4 = mods.ById("GrantedPassive4")!;

        // Verify signed 16-bit negative passive_hash normalization (-28849 -> 36687).
        Assert.Equal(n3, ItemAnoints.NormalizePassiveHash(unchecked((short)n3)));
        Assert.Null(ItemAnoints.NormalizePassiveHash(0));

        // Stranglegrasp-style 4-anoint item (with one signed-short hash to verify both encodings).
        var stranglegrasp = ItemCatalog.Create(amuletBase) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods =
            [
                new(ModSection.Enchant, gp1.Hash, [n1]),
                new(ModSection.Enchant, gp2.Hash, [n2]),
                new(ModSection.Enchant, gp3.Hash, [unchecked((short)n3)]),
                new(ModSection.Enchant, gp4.Hash, [n4]),
            ],
        };
        // Second item anointing n1 again (must NOT double-count).
        var duplicateItem = ItemCatalog.Create(amuletBase) with
        {
            Identified = true,
            Mods = [new(ModSection.Enchant, gp1.Hash, [n1])],
        };

        Assert.Equal([n1, n2, n3, n4], ItemAnoints.Read(stranglegrasp, mods));

        // n2 is already allocated on the passive tree: must NOT be granted again.
        var allocated = new HashSet<ushort> { n2 };
        var noTattoos = new Dictionary<ushort, string>();
        var passives = new Dictionary<uint, int>();

        long sumsBefore = ItemModStats.SumsOnThisThread;
        var granted = AnointPassives.Apply([stranglegrasp, duplicateItem], mods, tree, allocated, noTattoos, passives);
        Assert.Equal(sumsBefore, ItemModStats.SumsOnThisThread);

        Assert.Equal([n1, n3, n4], granted);
        foreach (var (k, v) in tree.Find(n1)!.Stats)
            Assert.Equal(v, passives[k]);
        // n2's stats must NOT have been added by AnointPassives since it's already in allocated.
        foreach (var (k, v) in tree.Find(n2)!.Stats)
        {
            int fromOthers = tree.Find(n1)!.Stats.Concat(tree.Find(n3)!.Stats).Concat(tree.Find(n4)!.Stats)
                .Where(s => s.Key == k).Sum(s => s.Value);
            Assert.Equal(fromOthers, passives.GetValueOrDefault(k));
        }

        // Attribute notable (Beef, 15027, +30 Strength): AddAttributes contributes once, and tattoo reflection replaces its stats.
        ushort beefId = 15027;
        var attrNotable = tree.Find(beefId)!;
        var attrAmulet = ItemCatalog.Create(amuletBase) with
        {
            Identified = true,
            Mods = [new(ModSection.Enchant, gp1.Hash, [beefId])],
        };
        var rawAttrs = new Dictionary<uint, long>();
        AnointPassives.AddAttributes([attrAmulet], mods, tree, new HashSet<ushort>(), noTattoos, rawAttrs);
        foreach (var (k, v) in attrNotable.Stats.Where(s => AttributeModifiers.IsInput(s.Key)))
            Assert.Equal(v, rawAttrs[k]);

        // Reflect a non-runegraft, non-adjacency tattoo on the anointed notable.
        var tattooEntry = TattooCatalogue.All.First(t => !t.IsRunegraft && t.RequiresAdjacent <= 0 && t.MaxAdjacent <= 0
            && TattooStats.For(t.Name) is { Count: > 0 });
        var tattooedStats = TattooStats.For(tattooEntry.Name)!;
        var withTattoo = new Dictionary<uint, int>();
        AnointPassives.Apply([attrAmulet], mods, tree, new HashSet<ushort>(),
            new Dictionary<ushort, string> { [beefId] = tattooEntry.Name }, withTattoo);
        foreach (var (k, v) in tattooedStats)
            Assert.Equal(v, withTattoo[k]);

        // End-to-end Progression + PrimalAegis cross-subsystem integration: equipping an anointed amulet grants its
        // attributes/stats through CharacterStatSources with zero ItemModStats.Sum calls on cache hit, and increments
        // AllocatedNotableCount without double-counting when also allocated on the passive tree.
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var baseSources = Game.CharacterStatSources(player);
        long baseStr = baseSources.Attributes.Strength;
        int baseNotables = Game.AllocatedNotableCount(player);
        Game.ItemsOf(player).Add(PlayerInventories.Amulet, 0, 0, attrAmulet);
        var anointedSources = Game.CharacterStatSources(player);
        Assert.Equal(baseStr + 30, anointedSources.Attributes.Strength);
        Assert.Equal(baseNotables + 1, Game.AllocatedNotableCount(player));
        long cachedSums = ItemModStats.SumsOnThisThread;
        _ = Game.CharacterStatSources(player);
        Assert.Equal(cachedSums, ItemModStats.SumsOnThisThread);
        player.Character.Passives = [.. player.Character.Passives, beefId];
        Assert.Equal(baseNotables + 1, Game.AllocatedNotableCount(player));
    }

    [Fact]
    public void Blight_oil_anoint_crafting_handles_amulets_uniques_rings_maps_corrupted_mirrored_and_wire_packets()
    {
        BlightModule.LoadData();
        var items = Program.Items;
        var mods = items.Mods;
        var rng = new Random(42);

        Item Oil(string name) => ItemCatalog.Create(items.Find(name)!) with { Identified = true };
        var clear = Oil("Clear Oil");
        var sepia = Oil("Sepia Oil");
        var amber = Oil("Amber Oil");
        var tainted = Oil("Tainted Oil");
        var reflective = Oil("Reflective Oil");

        // 1. Amulet 3-oil anoint: order-independent recipe match, replaces existing enchant on 1-anoint amulet.
        var amulet = ItemCatalog.Create(items.Find("Amber Amulet")!) with { Identified = true };
        Assert.True(BlightAnointing.TryCraft(amulet, [clear, sepia, amber], items, rng, out var anointedA, out _));
        Assert.True(BlightAnointing.TryCraft(amulet, [amber, clear, sepia], items, rng, out var anointedB, out _));
        Assert.Equal(ItemAnoints.Read(anointedA!, mods), ItemAnoints.Read(anointedB!, mods));
        Assert.Single(ItemAnoints.Read(anointedA!, mods));

        // Replacing on 1-anoint amulet replaces the old enchant.
        Assert.True(BlightAnointing.TryCraft(anointedA!, [clear, clear, clear], items, rng, out var replaced, out _));
        Assert.Single(ItemAnoints.Read(replaced!, mods));
        Assert.Equal((ushort)4918, ItemAnoints.Read(replaced!, mods)[0]);

        // 2. Corrupted & Mirrored gating (Tainted Oil / Reflective Oil).
        var corruptedAmulet = amulet with { Corrupted = true };
        Assert.False(BlightAnointing.TryCraft(corruptedAmulet, [clear, clear, clear], items, rng, out _, out var err));
        Assert.Contains("Tainted Oil", err);
        Assert.True(BlightAnointing.TryCraft(corruptedAmulet, [clear, clear, clear, tainted], items, rng, out var corrCrafted, out _));
        Assert.Equal([(ushort)4918], ItemAnoints.Read(corrCrafted!, mods));
        Assert.False(BlightAnointing.TryCraft(amulet, [clear, clear, clear, tainted], items, rng, out _, out err));
        Assert.Contains("Corrupted", err);

        var mirroredAmulet = amulet with { Mirrored = true };
        Assert.False(BlightAnointing.TryCraft(mirroredAmulet, [clear, clear, clear], items, rng, out _, out err));
        Assert.Contains("Reflective Oil", err);
        Assert.True(BlightAnointing.TryCraft(mirroredAmulet, [clear, clear, clear, reflective], items, rng, out var mirrCrafted, out _));
        Assert.Equal([(ushort)4918], ItemAnoints.Read(mirrCrafted!, mods));
        Assert.False(BlightAnointing.TryCraft(amulet, [clear, clear, clear, reflective], items, rng, out _, out err));
        Assert.Contains("Mirrored", err);

        // 3. Blight Unique (The Stampede) + multi-anoint (Stranglegrasp: 4 distinct anoints, rejects duplicate).
        var stampede = new UniqueCatalog(items).Create("The Stampede", rng)!;
        Assert.True(BlightAnointing.TryCraft(stampede, [clear, clear, clear], items, rng, out var anointedBoots, out _));
        Assert.Equal([(ushort)4918], ItemAnoints.Read(anointedBoots!, mods));

        var multi4Mod = mods.ById("MultipleEnchantmentsAllowedUnique__2")!;
        var stranglegrasp = amulet with
        {
            Rarity = ItemRarity.Unique,
            Mods = [multi4Mod.Roll(ModSection.Explicit, rng)],
        };
        Assert.True(BlightAnointing.TryCraft(stranglegrasp, [clear, clear, clear], items, rng, out var s1, out _));
        Assert.False(BlightAnointing.TryCraft(s1!, [clear, clear, clear], items, rng, out _, out _)); // duplicate rejected
        Assert.True(BlightAnointing.TryCraft(s1!, [clear, clear, sepia], items, rng, out var s2, out _));
        Assert.True(BlightAnointing.TryCraft(s2!, [clear, sepia, sepia], items, rng, out var s3, out _));
        Assert.True(BlightAnointing.TryCraft(s3!, [sepia, sepia, sepia], items, rng, out var s4, out _));
        Assert.Equal(4, ItemAnoints.Read(s4!, mods).Count);
        // 5th distinct anoint replaces one existing enchant, keeping count at 4.
        Assert.True(BlightAnointing.TryCraft(s4!, [clear, clear, amber], items, rng, out var s5, out _));
        Assert.Equal(4, ItemAnoints.Read(s5!, mods).Count);

        // 4. Ring 2-oil tower enchant.
        var ring = ItemCatalog.Create(items.Find("Coral Ring")!) with { Identified = true };
        Assert.True(BlightAnointing.TryCraft(ring, [clear, clear], items, rng, out var craftedRing, out _));
        Assert.Contains(craftedRing!.Mods, m => m.Section == ModSection.Enchant);

        // 5. Blighted Map (cap 3) and Blight-ravaged Map (cap 9, max 3 of same oil).
        var mapBase = items.Find("Beach Map") ?? items.All.First(t => t.Class == "Map");
        var infectedMod = mods.ById("InfectedMap")!;
        var uberInfectedMod = mods.ById("UberInfectedMap__")!;
        var blightedMap = ItemCatalog.Create(mapBase) with
        {
            Identified = true,
            Mods = [infectedMod.Roll(ModSection.Implicit, rng)],
        };
        Assert.True(BlightAnointing.TryCraft(blightedMap, [clear, sepia, amber], items, rng, out var map3, out _));
        Assert.Equal(3, map3!.Mods.Count(m => m.Section == ModSection.Enchant));
        Assert.False(BlightAnointing.TryCraft(map3, [clear], items, rng, out _, out err));
        Assert.Contains("more than 3", err);

        var ravagedMap = ItemCatalog.Create(mapBase) with
        {
            Identified = true,
            Mods = [uberInfectedMod.Roll(ModSection.Implicit, rng)],
        };
        Assert.True(BlightAnointing.TryCraft(ravagedMap, [clear, clear, clear], items, rng, out var rav3, out _));
        Assert.False(BlightAnointing.TryCraft(rav3!, [clear], items, rng, out _, out err));
        Assert.Contains("same Blight modifier", err);
        Assert.True(BlightAnointing.TryCraft(rav3!, [sepia, sepia, sepia], items, rng, out var rav6, out _));
        Assert.True(BlightAnointing.TryCraft(rav6!, [amber, amber, amber], items, rng, out var rav9, out _));
        Assert.Equal(9, rav9!.Mods.Count(m => m.Section == ModSection.Enchant));
        Assert.False(BlightAnointing.TryCraft(rav9, [sepia], items, rng, out _, out err));
        Assert.Contains("more than 9", err);

        // 6. Wire framing for C→S 0x026b and C→S 0x00f4.
        Assert.Equal(6, ClientPackets.Find(InstanceBlight.AnointId)?.FixedLength);
        Assert.Equal(9, ClientPackets.Find(InstanceBlight.AnointMoveId)?.FixedLength);
        Assert.Equal(0x0000080cu, InstanceBlight.ReadAnoint([0x02, 0x6b, 0x00, 0x00, 0x08, 0x0c]));
        var move = InstanceBlight.ReadAnointMove([0x00, 0xf4, 0x00, 0x00, 0x00, 0x2a, 0x00, 0x01, 0x01]);
        Assert.Equal(new InstanceBlight.AnointMove(42u, FromExpanded: false, IntoWindow: true, IsItemSlot: true), move);
    }
}
