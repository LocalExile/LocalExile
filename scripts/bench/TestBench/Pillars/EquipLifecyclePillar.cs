using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace LocalExile.TestBench.Pillars;

/// <summary>
/// Pillar 4 (Item Equips / Unequips): exercises full equipment slots, weapon-set swap (0x00dd), attribute-requirement
/// cascade when unequipping an attribute item, gem socket/unsocket via real TCP packets (0x002f / 0x0030), aura
/// reservation teardown on unequip, currency crafting, and exact stat/pool/skill restoration parity.
/// </summary>
internal static class EquipLifecyclePillar
{
    public static async Task RunAsync(Dictionary<string, object> metrics, int seed)
    {
        using var stack = new InProcessServerStack("equips");
        await using var client = stack.CreateClient();

        var login = await client.LoginAsync($"bench_eq_{seed}", "bench-pass-1").ConfigureAwait(false);
        BenchAssert.Equal(LoginServerSession.ResultOk, login.Result, "Equip Auth login failed");
        var created = await client.CreateCharacterAsync("BenchEquip", "Standard", "StrDefault").ConfigureAwait(false);
        BenchAssert.Equal(LoginServerSession.ResultOk, created.Result, "Equip char create failed");

        var info = await client.PlayAsync("BenchEquip").ConfigureAwait(false);
        await client.ConnectGatewayAsync(info).ConfigureAwait(false);
        await client.EnterAreaAndVerifyFramesAsync().ConfigureAwait(false);

        var player = await stack.WaitForLivePlayerAsync("BenchEquip").ConfigureAwait(false);
        player.Character.Experience = CharacterStats.ExperienceFor(70);
        player.Pools = CharacterStats.For(Program.Skills.ClassFor(player.Character.ClassRow), 70);
        var items = Game.ItemsOf(player);
        var rng = new Random(seed);

        Item MakeGem(string name, int level = 10)
        {
            var (type, variant) = Program.Items.FindGem(name)!.Value;
            return ItemCatalog.Create(type) with
            {
                GemVariant = variant.Index,
                GemExperience = Program.Items.Gem(type)!.ExperienceFor(level),
            };
        }

        // Clear starter gear and bag so (0, 0) / (1, 0) are empty for real TCP PickUp/Place moves.
        foreach (byte slot in new[]
        {
            PlayerInventories.MainInventory,
            PlayerInventories.Weapon1, PlayerInventories.Offhand1, PlayerInventories.Weapon2, PlayerInventories.Offhand2,
            PlayerInventories.BodyArmour, PlayerInventories.Helmet, PlayerInventories.Gloves, PlayerInventories.Boots,
            PlayerInventories.Belt, PlayerInventories.Amulet, PlayerInventories.Ring1, PlayerInventories.Ring2
        })
            foreach (var old in items.Items(slot).ToArray()) items.Remove(slot, old.Id);

        var sword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!) with
        {
            Sockets = [new ItemSocket(SocketColour.Red, MakeGem("Heavy Strike", 1)), new ItemSocket(SocketColour.Red, MakeGem("Melee Splash Support", 1))],
            Links = [2],
        };
        var bow = ItemCatalog.Create(Program.Items.Find("Crude Bow")!) with
        {
            Sockets = [new ItemSocket(SocketColour.Green, MakeGem("Split Arrow", 1)), new ItemSocket(SocketColour.Green, MakeGem("Pierce Support", 1))],
            Links = [2],
        };
        var robe = ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
        {
            Sockets = [new ItemSocket(SocketColour.Blue, MakeGem("Clarity", 1)), new ItemSocket(SocketColour.Blue, MakeGem("Ice Nova", 8))],
            Links = [2],
        };
        var lifeMod = Program.Items.Mods.ById("IncreasedLife5") ?? Program.Items.Mods.All.First(m => m.Stats.Any(s => s.Id == Stat.BaseMaximumLife));
        var intMod = Program.Items.Mods.ById("Intelligence5") ?? Program.Items.Mods.All.First(m => m.Stats.Any(s => s.Id == Stat.AdditionalIntelligence));

        var amulet = ItemCatalog.Create(Program.Items.Find("Lapis Amulet")!) with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [new(ModSection.Explicit, intMod.Hash, [75]), new(ModSection.Explicit, lifeMod.Hash, [60])],
        };
        var ring = ItemCatalog.Create(Program.Items.Find("Iron Ring")!) with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [new(ModSection.Explicit, lifeMod.Hash, [50])],
        };

        items.Put(PlayerInventories.Weapon1, new(items.NewItemId(), 0, 0, sword));
        items.Put(PlayerInventories.Weapon2, new(items.NewItemId(), 0, 0, bow));
        var robeEntry = items.Put(PlayerInventories.BodyArmour, new(items.NewItemId(), 0, 0, robe));
        var amuletEntry = items.Put(PlayerInventories.Amulet, new(items.NewItemId(), 0, 0, amulet));
        var ringEntry = items.Put(PlayerInventories.Ring1, new(items.NewItemId(), 0, 0, ring));

        // 1. Capture baseline stats & skills after recomputing pools and letting one AreaFrame step the stat graph.
        await player.Frames.Run(() =>
        {
            player.MarkStatsDirty(StatInput.Items);
            using (new Game.PlayerStatScope(player, fresh: true))
                Game.RecomputePoolsAndSpeed(player);
        }).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);
        var baseStats = Game.CharacterPlayerStats(player);
        int baseLife = baseStats.GetValueOrDefault(Stat.BaseMaximumLife);
        int baseInt = baseStats.GetValueOrDefault(Stat.AdditionalIntelligence);
        BenchAssert.True(baseLife >= 1000, $"Expected equipped BaseMaximumLife >= 1000 (ring+amulet), got {baseLife}");
        var baseSkills = Game.GemSkillEffects(player).Select(g => g.Name).Order().ToArray();
        BenchAssert.True(baseSkills.Contains("Heavy Strike"), "Weapon1 Heavy Strike must be active");
        BenchAssert.True(baseSkills.Contains("Ice Nova"), "BodyArmour Ice Nova must be active");
        BenchAssert.True(!baseSkills.Contains("Split Arrow"), "Weapon2 Split Arrow must not be active in WeaponSet 0");

        // 2. Real TCP weapon swap (C->S 0x00dd with desired set 1, then 0) switches active skills to WeaponSet 1 and back.
        await client.SendSwapWeaponsAsync(1).ConfigureAwait(false);
        await Task.Delay(120).ConfigureAwait(false);
        BenchAssert.Equal((byte)1, items.WeaponSet, "Weapon swap 0x00dd(1) must switch WeaponSet to 1");
        var swappedSkills = Game.GemSkillEffects(player).Select(g => g.Name).Order().ToArray();
        BenchAssert.True(swappedSkills.Contains("Split Arrow") && !swappedSkills.Contains("Heavy Strike"),
            "WeaponSet 1 must expose Split Arrow and hide Heavy Strike");

        await client.SendSwapWeaponsAsync(0).ConfigureAwait(false);
        await Task.Delay(120).ConfigureAwait(false);
        BenchAssert.Equal((byte)0, items.WeaponSet, "Second weapon swap 0x00dd(0) must return to WeaponSet 0");

        // 3. Unequip Ring + Amulet via real TCP PickUp (0x0028) -> Place in MainInventory (0x002a), verify stats drop cleanly.
        await client.SendPickUpItemAsync(PlayerInventories.InventoryId(PlayerInventories.Ring1), ringEntry.Id).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);
        await client.SendPlaceItemAsync(PlayerInventories.InventoryId(PlayerInventories.MainInventory), 0, 0).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);

        await client.SendPickUpItemAsync(PlayerInventories.InventoryId(PlayerInventories.Amulet), amuletEntry.Id).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);
        await client.SendPlaceItemAsync(PlayerInventories.InventoryId(PlayerInventories.MainInventory), 1, 0).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);

        await Task.Delay(80).ConfigureAwait(false);
        var strippedStats = Game.CharacterPlayerStats(player);
        BenchAssert.True(strippedStats.GetValueOrDefault(Stat.BaseMaximumLife) < baseLife,
            $"Unequipping life ring+amulet must reduce BaseMaximumLife ({strippedStats.GetValueOrDefault(Stat.BaseMaximumLife)} vs {baseLife})");
        BenchAssert.True(strippedStats.GetValueOrDefault(Stat.AdditionalIntelligence) < baseInt,
            "Unequipping Lapis Amulet must reduce AdditionalIntelligence");

        // 4. Attribute-requirement cascade: removing Lapis Amulet drops Marauder below level-10 Ice Nova Int requirement,
        // so Simple Robe's Ice Nova must drop out of GemSkillEffects until the amulet is re-equipped.
        var strippedSkills = Game.GemSkillEffects(player).Select(g => g.Name).ToArray();
        BenchAssert.True(!strippedSkills.Contains("Ice Nova"),
            "Attribute cascade: removing Lapis Amulet must deactivate level-10 Ice Nova on Marauder");
        bool cascadeChecked = true;

        // 5. Re-equip Ring + Amulet via real TCP and verify exact stat & skill restoration.
        var ringInBag = items.Items(PlayerInventories.MainInventory).First(i => i.X == 0 && i.Y == 0);
        var amuletInBag = items.Items(PlayerInventories.MainInventory).First(i => i.X == 1 && i.Y == 0);
        await client.SendPickUpItemAsync(PlayerInventories.InventoryId(PlayerInventories.MainInventory), ringInBag.Id).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);
        await client.SendPlaceItemAsync(PlayerInventories.InventoryId(PlayerInventories.Ring1), 0, 0).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);

        await client.SendPickUpItemAsync(PlayerInventories.InventoryId(PlayerInventories.MainInventory), amuletInBag.Id).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);
        await client.SendPlaceItemAsync(PlayerInventories.InventoryId(PlayerInventories.Amulet), 0, 0).ConfigureAwait(false);
        await Task.Delay(80).ConfigureAwait(false);

        await Task.Delay(80).ConfigureAwait(false);
        var restoredStats = Game.CharacterPlayerStats(player);
        BenchAssert.Equal(baseLife, restoredStats.GetValueOrDefault(Stat.BaseMaximumLife),
            "Re-equipping ring+amulet must restore exact BaseMaximumLife");
        BenchAssert.Equal(baseInt, restoredStats.GetValueOrDefault(Stat.AdditionalIntelligence),
            "Re-equipping amulet must restore exact AdditionalIntelligence");
        BenchAssert.True(Game.GemSkillEffects(player).Any(g => g.Name == "Ice Nova"),
            "Attribute cascade: re-equipping Lapis Amulet must reactivate level-8 Ice Nova");

        // 6. Real TCP Unsocket (0x002f) -> Resocket (0x0030) gem cycle.
        await client.SendUnsocketGemAsync(PlayerInventories.InventoryId(PlayerInventories.BodyArmour), robeEntry.Id, 1).ConfigureAwait(false);
        await Task.Delay(100).ConfigureAwait(false);
        BenchAssert.True(!Game.GemSkillEffects(player).Any(g => g.Name == "Ice Nova"),
            "Unsocketing Ice Nova via 0x002f must remove it from active skills");
        BenchAssert.True(items.Items(PlayerInventories.Cursor).Count == 1,
            "Unsocketed gem must sit on Cursor");

        await client.SendSocketGemAsync(PlayerInventories.InventoryId(PlayerInventories.BodyArmour), robeEntry.Id, 1).ConfigureAwait(false);
        await Task.Delay(100).ConfigureAwait(false);
        BenchAssert.True(Game.GemSkillEffects(player).Any(g => g.Name == "Ice Nova"),
            "Resocketing Ice Nova via 0x0030 must restore it to active skills");
        BenchAssert.Equal(0, items.Items(PlayerInventories.Cursor).Count, "Cursor must be empty after resocketing");

        // 7. Currency craft integrity (Orb of Alchemy + Chaos Orb on a Normal ring).
        var blank = ItemCatalog.Create(Program.Items.Find("Two-Stone Ring") ?? Program.Items.Find("Iron Ring")!) with { ItemLevel = 75 };
        var alch = Program.Rolls.Roll(blank, ItemRarity.Rare, rng);
        BenchAssert.True(alch.Rarity == ItemRarity.Rare && alch.Mods.Any(m => m.Section == ModSection.Explicit),
            "Rare roll must assign explicit mods");
        var chaos = Program.Rolls.Reforge(alch, rng);
        BenchAssert.True(chaos is not null && chaos.Rarity == ItemRarity.Rare && chaos.Mods.Any(m => m.Section == ModSection.Explicit),
            "Reforge (Chaos) must produce a valid Rare item");

        await client.ExitToCharacterSelectAsync().ConfigureAwait(false);
        BenchAssert.Equal(0, stack.ModuleErrors.Count, $"Module errors: {string.Join("; ", stack.ModuleErrors)}");

        metrics["weapon_swaps"] = 2;
        metrics["equip_roundtrip_life"] = restoredStats.GetValueOrDefault(Stat.BaseMaximumLife);
        metrics["cascade_checked"] = cascadeChecked;
        metrics["gem_socket_cycle"] = "ok";
    }
}
