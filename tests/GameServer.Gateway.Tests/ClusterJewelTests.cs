using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public class ClusterJewelTests
{
    [Fact]
    public void A_cluster_jewel_carries_its_theme_and_its_small_passives_and_affixes_follow_it()
    {
        var items = Program.Items;
        var rolls = new ItemRolls(items);
        var sizes = new[] { "Small Cluster Jewel", "Medium Cluster Jewel", "Large Cluster Jewel" }.Select(n => items.Find(n)!).ToList();

        // A new item of each base is a whole jewel: a theme of its size, a passive count in its range, its sockets.
        for (int seed = 0; seed < 20; seed++)
            foreach (var type in sizes)
            {
                var cluster = type.Cluster!;
                var made = ItemCatalog.Create(type, random: new Random(seed));
                var theme = ClusterJewels.ThemeOf(type, made)!;
                Assert.Equal((cluster.Size, false), (theme.Size, theme.Retired));
                Assert.InRange(Game.ClusterNodeBudget(made), cluster.MinNodes, cluster.MaxNodes);
                Assert.Equal(cluster.Size, Game.ClusterSocketCount(made));
                Assert.All(made.Mods, m => Assert.Equal(ModSection.Enchant, m.Section));
                Assert.Equal(cluster.Size == 0 ? 1 : 2, made.Mods.Count);
            }
        Assert.Equal([(2, 3), (4, 6), (8, 12)], sizes.Select(t => (t.Cluster!.MinNodes, t.Cluster.MaxNodes)));
        Assert.Null(items.Find("Cobalt Jewel")!.Cluster);

        // The enchantment's first value is the theme's row plus one, as the client reads it: 13 is Fire Damage.
        var large = sizes[2];
        var fire = ClusterJewels.FindTheme(large.Cluster!, "Fire Damage")!;
        Assert.Equal((12, 13, "affliction_fire_damage", "affliction_fire_damage"), (fire.Row, fire.Value, fire.Tag, fire.Passive));
        var notables = new[] { "AfflictionNotablePrismaticHeart__", "AfflictionNotableWidespreadDestruction" }.Select(id => items.Mods.ById(id)!).ToList();
        var jewel = ClusterJewels.Create(large, fire, 8, 2, [.. notables, items.Mods.ById("AfflictionJewelSmallPassivesGrantLife2_")!])!;
        Assert.Equal(ItemRarity.Rare, jewel.Rarity);
        Assert.Equal([13, 8], jewel.Mods[0].Values);
        Assert.Same(fire, ClusterJewels.ThemeOf(large, jewel));
        Assert.Equal((8, 2), (Game.ClusterNodeBudget(jewel), Game.ClusterSocketCount(jewel)));
        // The socket enchantment decides: a legacy one-socket large keeps one, a jewel without it its size's two.
        var legacy = ClusterJewels.Create(large, fire, 8, 1)!;
        Assert.Equal((8, 1), (Game.ClusterNodeBudget(legacy), Game.ClusterSocketCount(legacy)));
        Assert.Equal(2, Game.ClusterSocketCount(jewel with { Mods = [jewel.Mods[0]] }));
        // Its one socket is the middle one: the middle child cell, at template index 6 (offset 6 + start in cell 20).
        var legacyLayout = ClusterJewelLayout.For(20, legacy)!;
        var middle = Assert.Single(legacyLayout.ChildSockets);
        Assert.Equal(1, Program.Passives.ClusterIndex(middle.Key));
        Assert.Equal(ClusterJewelLayout.Kind.Socket, legacyLayout.ByOffset[middle.Value]);
        Assert.Single(legacyLayout.ByOffset.Values, k => k == ClusterJewelLayout.Kind.Socket);

        // Its notables are behind the theme's tag: they roll on this jewel, and not on one without a theme.
        var pool = rolls.Pool(large, jewel).Select(p => p.Mod.Id).ToList();
        Assert.Contains("AfflictionNotablePrismaticHeart__", pool);
        Assert.Contains("AfflictionJewelSmallPassivesGrantLife2_", pool);
        var plain = ClusterJewels.Create(large, null, 8, 2)!;
        Assert.Null(ClusterJewels.ThemeOf(large, plain));
        Assert.DoesNotContain("AfflictionNotablePrismaticHeart__", rolls.Pool(large, plain).Select(p => p.Mod.Id));

        // A small passive grants the theme's own stats and what the jewel's "also grant" adds.
        var player = new Player(new(1, "cluster", 100, 100, 100, 100, null, []), 1, 1);
        InventoryItem[] placed = [new(11, 20, 0, jewel)];
        var layout = ClusterJewelLayout.For(20, jewel)!;
        int small = layout.ByOffset.First(p => p.Value == ClusterJewelLayout.Kind.Small).Key;
        player.Character.ClusterPassives.Add((ushort)(layout.Base + small));
        var granted = ClusterJewelStats.For(player, placed, items.Mods, Program.Stats).ToDictionary(s => s.Key, s => s.Value);
        Assert.Equal(12, granted[Stat.FireDamagePlusPct]);
        Assert.Equal(7, granted[Stat.BaseMaximumLife]);
        // A jewel from before the server wrote themes names none: only its "also grant" counts, as it did.
        InventoryItem[] old = [new(12, 20, 0, plain with { Mods = [.. plain.Mods, new ItemMod(ModSection.Enchant, items.Mods.ById("AfflictionJewelSmallPassivesGrantLife_")!.Hash, [3])] })];
        var before = Assert.Single(ClusterJewelStats.For(player, old, items.Mods, Program.Stats));
        Assert.Equal((Stat.BaseMaximumLife, 3), before);

        // What a tool composes: a jewel that does not say its passives keeps a new one's enchantments; one that does is
        // taken as given. A unique has its own lists.
        var composed = ItemCrafter.Build(items, rolls, $$"""{"base":"{{large.Id}}","mods":[{"id":"AfflictionJewelSmallPassivesGrantLife2_"}]}""", 84, new Random(4), out string? error)!;
        Assert.Null(error);
        Assert.NotNull(ClusterJewels.ThemeOf(large, composed));
        Assert.InRange(Game.ClusterNodeBudget(composed), 8, 12);
        Assert.Equal([ModSection.Enchant, ModSection.Enchant, ModSection.Explicit], composed.Mods.Select(m => m.Section));
        var given = ItemCrafter.Build(items, rolls, $$"""{"base":"{{large.Id}}","mods":[{"id":"JewelExpansionPassiveNodes","section":"enchant","values":[13,10]}]}""", 84, new Random(4), out _)!;
        Assert.Equal((fire, 10, 1), (ClusterJewels.ThemeOf(large, given), Game.ClusterNodeBudget(given), given.Mods.Count));
        Assert.DoesNotContain(new UniqueCatalog(items).Create("Megalomaniac", new Random(202))!.Mods, m => m.Section == ModSection.Enchant);

        // Five of one size and rarity vendor into one new unidentified jewel of that size and rarity at the lowest item
        // level, with a new theme, count and affixes; a corrupted input does not carry over (poewiki "Vendor recipe system").
        var five = Enumerable.Range(0, 5).Select(i => new InventoryItem((uint)(100 + i), 0, 0,
            ClusterJewels.Create(large, fire, 8, 2, notables, itemLevel: 70 + i)! with { Rarity = ItemRarity.Rare, Corrupted = i == 0 })).ToArray();
        var quote = new VendorRecipes(items).Evaluate(five, new Random(3));
        Assert.Contains("five matching bases", quote.Recipes);
        var renewed = Assert.Single(quote.Rewards);
        Assert.Equal((large.Hash, ItemRarity.Rare, false, false, (byte)70),
            (renewed.TypeHash, renewed.Rarity, renewed.Identified, renewed.Corrupted, renewed.ItemLevel));
        Assert.NotNull(ClusterJewels.ThemeOf(large, renewed));
        Assert.InRange(Game.ClusterNodeBudget(renewed), 8, 12);
    }

    [Fact]
    public void Allocated_cluster_nodes_use_the_native_cast_speed_stat_and_notable_row()
    {
        var items = Program.Items;
        var type = items.Find("Large Cluster Jewel")!;
        var theme = ClusterJewels.FindTheme(type.Cluster!, "Fire Damage")!;
        var jewel = ClusterJewels.Create(type, theme, 8, 2,
        [
            items.Mods.ById("AfflictionJewelSmallPassivesGrantCastSpeed")!,
            items.Mods.ById("AfflictionNotableDoryanisLesson_")!,
        ])!;
        var player = new Player(new(1, "cluster", 100, 100, 100, 100, null, []), 1, 1);
        InventoryItem[] placed = [new(11, 20, 0, jewel)];
        var layout = ClusterJewelLayout.For(20, jewel)!;
        uint castSpeedAffix = Stat.LocalAfflictionJewelSmallNodesGrantBaseCastSpeedPlusPct;
        int castSpeed = Assert.Single(ClusterJewelStats.Entries(jewel), s => s.Stat == castSpeedAffix).Value;
        Assert.True(castSpeed > 0);

        Assert.Empty(ClusterJewelStats.For(player, placed, items.Mods, Program.Stats));
        foreach (var (offset, _) in layout.ByOffset.Where(p => p.Value == ClusterJewelLayout.Kind.Small).Take(2))
            player.Character.ClusterPassives.Add((ushort)(layout.Base + offset));
        var fromSmalls = ClusterJewelStats.For(player, placed, items.Mods, Program.Stats).ToArray();
        Assert.Equal(2 * castSpeed, fromSmalls.Where(s => s.Key == Stat.BaseCastSpeedPlusPct).Sum(s => s.Value));

        player.Character.ClusterPassives.Clear();
        int notable = Assert.Single(layout.NotableOrders).Key;
        player.Character.ClusterPassives.Add((ushort)(layout.Base + notable));
        var expected = Program.Passives.FindById("affliction_notable_doryani's_lesson")!.Stats;
        var fromNotable = ClusterJewelStats.For(player, placed, items.Mods, Program.Stats).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, fromNotable);
    }

    [Fact]
    public async Task Removing_a_cluster_jewel_keeps_SavedPassiveProgress_in_sync_for_subsequent_passive_changes()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        player.Character.ClassRow = 1;
        string name = player.Character.Name!;
        CharacterSaves.Write(name, new(new Dictionary<byte, List<CharacterSaves.SavedPlacement>>(),
            Experience: player.Character.Experience,
            RefundPoints: 5));
        player.Character.RefundPoints = 5;
        player.Character.SavedPassiveProgress = new(default, player.Character.Passives, player.Character.MasteryEffects, 5);

        // A large cluster jewel in tree cell 20 with one small and one of its sockets allocated. A swap has no dialog and is
        // refused; right-clicking it out (the client's Refund Subtree, then 0x28) refunds both nodes for one refund point,
        // the socket's (a small or a notable costs none).
        var large = Program.Items.Find("Large Cluster Jewel")!;
        var jewel = ClusterJewels.Create(large, ClusterJewels.FindTheme(large.Cluster!, "Fire Damage"), 8, 2)!;
        var inventory = Game.ItemsOf(player);
        var placed = new InventoryItem(7001, 20, 0, jewel);
        inventory.Put(PlayerInventories.PassiveJewels, placed);
        var layout = ClusterJewelLayout.For(20, jewel)!;
        ushort small = (ushort)(layout.Base + layout.ByOffset.First(p => p.Value == ClusterJewelLayout.Kind.Small).Key);
        ushort socket = (ushort)(layout.Base + layout.ByOffset.First(p => p.Value == ClusterJewelLayout.Kind.Socket).Key);
        player.Character.ClusterPassives.UnionWith([small, socket]);

        // One node through 0x36 costs what the client charges for it: the small none, the socket one refund point, or
        // with the gold flag one passive's gold (refused without it).
        Assert.Equal(0, Game.ClusterNodeRefundCost(player, small));
        Assert.Equal(1, Game.ClusterNodeRefundCost(player, socket));
        await Game.ChangeClusterPassive(player, small, allocate: false);
        Assert.DoesNotContain(small, player.Character.ClusterPassives);
        Assert.Equal((ushort)5, player.Character.RefundPoints);
        // A socket that holds a jewel is refused, as an ordinary one: the nested jewel would keep its stats.
        var medium = Program.Items.Find("Medium Cluster Jewel")!;
        int childCell = layout.ChildSockets.First(kv => layout.Base + kv.Value == socket).Key;
        var nested = new InventoryItem(7002, (byte)childCell, 0,
            ClusterJewels.Create(medium, ClusterJewels.FindTheme(medium.Cluster!, "Fire Damage"), 4, 1)!);
        inventory.Put(PlayerInventories.PassiveJewels, nested);
        Assert.True(Game.ClusterSocketHoldsJewel(player, socket));
        await Game.ChangeClusterPassive(player, socket, allocate: false);
        Assert.Contains(socket, player.Character.ClusterPassives);
        Assert.Equal((ushort)5, player.Character.RefundPoints);
        inventory.Remove(PlayerInventories.PassiveJewels, nested.Id);
        await Game.ChangeClusterPassive(player, socket, allocate: false);
        Assert.DoesNotContain(socket, player.Character.ClusterPassives);
        Assert.Equal((ushort)4, player.Character.RefundPoints);
        Assert.Equal((ushort)4, CharacterSaves.Load(name)!.RefundPoints);
        Assert.True(player.Character.SavedPassiveProgress!.Matches(CharacterSaves.Load(name)!));
        player.Character.ClusterPassives.Add(socket);
        long gold = Game.PassivesFor(player).GoldRespecCostPerPassive(player.Pools.Level);
        Game.PersonalStashOf(player).AddGold(gold - Game.PersonalStashOf(player).Gold);
        await Game.ChangeClusterPassive(player, socket, allocate: false, goldRespec: true);
        Assert.DoesNotContain(socket, player.Character.ClusterPassives);
        Assert.Equal(0u, Game.PersonalStashOf(player).Gold);
        Assert.Equal((ushort)4, player.Character.RefundPoints);
        player.Character.ClusterPassives.Add(socket);
        await Game.ChangeClusterPassive(player, socket, allocate: false, goldRespec: true);
        Assert.Contains(socket, player.Character.ClusterPassives);
        player.Character.ClusterPassives.Add(small);
        player.Character.RefundPoints = 5;
        player.Character.SavedPassiveProgress = new(default, player.Character.Passives, player.Character.MasteryEffects, 5);
        CharacterSaves.SetRefundPoints(name, 5);

        var subtree = Game.ClusterSubtree(player, placed)!.Value;
        Assert.Equal(new[] { small, socket }.Order(), subtree.Ids);
        Assert.Equal(1, subtree.RefundCost);
        Assert.NotNull(Game.ClusterRemovalRefusal(player, placed));
        await Game.PickUpItem(player, new(PlayerInventories.InventoryId(PlayerInventories.PassiveJewels), placed.Id, 3, 0, 0));
        Assert.Contains(inventory.Items(PlayerInventories.Cursor), i => i.Id == placed.Id);
        Assert.Empty(player.Character.ClusterPassives);
        Assert.Equal((ushort)4, player.Character.RefundPoints);
        Assert.Empty(CharacterSaves.Load(name)!.ClusterPassives ?? []);

        byte baseClass = (byte)Program.Skills.ClassFor(player.Character.ClassRow).IntegerId;
        ushort node = Game.OrdinaryPassives.Frontier(baseClass, AscendancyFamily.Normal, [])[0];
        Assert.Null(await Game.ChangePassives(player, [node], allocate: true, "test"));
        Assert.Contains(node, player.Character.Passives);
        Assert.Equal((ushort)4, CharacterSaves.Load(name)!.RefundPoints);
    }
}
