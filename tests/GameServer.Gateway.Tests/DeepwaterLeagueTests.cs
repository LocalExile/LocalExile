using System.Buffers.Binary;
using System.Reflection;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using GameServer.Modules.Deepwater;

namespace GameServer.Gateway.Tests;

public sealed class DeepwaterLeagueTests
{
    // The Allflame leagues list the Deepwater module, which answers the league category the client's topology pick and
    // Deepwater pin read (LeagueCategoryToDisplayName's id for LeagueNames "Deepwater") and map_deepwater_league on every
    // area; every other league keeps category 60 and no league stat, whatever its name.
    [Fact]
    public void Allflame_leagues_play_in_the_Deepwater_category_with_the_league_stat()
    {
        var leagues = LeagueCatalog.FromFolder("Leagues");
        Assert.Empty(leagues.Errors);
        var allflame = leagues.All.Where(l => l.Base == "Allflame").ToList();
        Assert.Equal(8, allflame.Count);
        Assert.All(allflame, l => Assert.Contains("Core/Content/Deepwater", l.Modules));
        Assert.All(leagues.All.Where(l => l.Base != "Allflame"), l => Assert.DoesNotContain("Core/Content/Deepwater", l.Modules));

        var lifetime = new ModuleLifetime("Deepwater");
        try
        {
            new DeepwaterModule().Load(Context(lifetime));
            const uint flag = Stat.MapDeepwaterLeague;
            var request = new AreaStatsRequest("Exile", null, 0x7ad2 /* 1_1_2 The Coast */, null);
            foreach (var league in allflame)
            {
                var runtime = new LeagueRuntime(league, ServerLeagues.ModulesOf(league));
                Assert.Equal(59, InstanceEvents.ComposeLeagueCategory(runtime, request with { League = league.Name }));
                Assert.Equal(1, InstanceEvents.ComposeAreaStats(runtime, request with { League = league.Name }).GetValueOrDefault(flag));
            }
            var standard = new LeagueRuntime(leagues.Find("Standard")!, ServerLeagues.ModulesOf(leagues.Find("Standard")!));
            var named = request with { League = "Deepwater Standard" };
            Assert.Equal(LeagueCategory.None, InstanceEvents.ComposeLeagueCategory(standard, named));
            Assert.False(InstanceEvents.ComposeAreaStats(standard, named).ContainsKey(flag));
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            GameEventOwners.Release("Deepwater", GameEventOwners.ModuleRank);
        }
    }

    // ValerieTutorial (Stats, Functions, StateMachine after the base six) is written: Stats as a monster's with no pairs
    // (compact count, u32, u32, u8), nothing for Functions, then her StateMachine (2 states, 2 timers).
    // A lantern placement (C->S 0x2ca) is framed, and a lantern ends its blob with its light task.
    [Fact]
    public void Allflame_objects_and_ruleset_actions_are_written()
    {
        DeepwaterModule.LoadData();
        var valerie = NpcCatalog.Load().Find("Metadata/NPC/League/Deepwater/ValerieTutorial");
        Assert.NotNull(valerie);
        Assert.True(valerie.Supported);
        byte[] blob = new NpcObject(236, 190, valerie.Components!, 0, valerie.StateMachine, valerie.TransitionState).Blob();
        Assert.Equal("0000" + "EC000000" + "BE000000" + "00000000" + "0000" + "0000" + "00" + "00" + "01FF" + "00"
            + "00" + "00000000" + "00000000" + "00"
            + "0202" + "0000" + "0000" + "0000000000" + "0000000000" + "00", Convert.ToHexString(blob));

        // A lantern placement (C->S 0x2ca for ruleset 171, opcode 0 and the cell) is framed, so the tick after it survives.
        byte[] place = Convert.FromHexString("02CAAB09" + "00" + "EC000000" + "BE000000");
        var split = InstanceProtocol.SplitClientMessages([.. place, .. Tick()], out byte[] partial, out byte[] unknown);
        Assert.Empty(partial);
        Assert.Empty(unknown);
        Assert.Equal([(ushort)0x2ca, (ushort)0x1b], split.Select(m => m.Id));
        var (row, payload) = InstanceRulesets.ReadAction(split[0].Bytes);
        Assert.Equal(0xab, row);
        Assert.Equal(place[4..], payload);

        // Right-clicking a removable buff (C->S 0x004b, 6 bytes: u32 BE buff instance id) is framed too.
        byte[] cancelBuff = Convert.FromHexString("004B0000002A");
        var cancelSplit = InstanceProtocol.SplitClientMessages([.. cancelBuff, .. Tick()], out byte[] cancelPartial, out byte[] cancelUnknown);
        Assert.Empty(cancelPartial);
        Assert.Empty(cancelUnknown);
        Assert.Equal([(ushort)InstanceEntities.CancelBuffId, (ushort)0x1b], cancelSplit.Select(m => m.Id));
        Assert.Equal(0x2au, InstanceEntities.ReadCancelBuff(cancelSplit[0].Bytes));

        // DropRoll post-roll transforms stay inert by default, run in registration order, and isolate faults.
        var dropRoll = new DropRoll(null!, new MonsterInfo("test", "Test", 1, MonsterRarity.Normal, 0, 0));
        Assert.False(dropRoll.HasTransforms);
        var transformOrder = new List<int>();
        dropRoll.AddTransform(_ => transformOrder.Add(1));
        dropRoll.AddTransform(_ => throw new InvalidOperationException("simulated transform fault"));
        dropRoll.AddTransform(_ => transformOrder.Add(2));
        Assert.True(dropRoll.HasTransforms);
        dropRoll.ApplyTransforms([]);
        Assert.Equal([1, 2], transformOrder);

        // DeepwaterGeneration.Connections masks to 4 bits across all orientations.
        Assert.Equal(15, GameServer.Data.Terrain.Generation.DeepwaterGeneration.Connections(15, 0));
        Assert.Equal(2, GameServer.Data.Terrain.Generation.DeepwaterGeneration.Connections(4, 1));
        Assert.Equal(8, GameServer.Data.Terrain.Generation.DeepwaterGeneration.Connections(1, 1));

        // The Lantern's components and its DeepwaterLantern task (GameObjectTasks HASH16 0xc4df, LE) close its blob.
        byte[] light = new byte[16];
        byte[] lantern = new QuestObject(236, 190, ["Positioned", "BaseEvents", "Animated", "Buffs", "StateMachine", "MinimapIcon", "Functions"])
        {
            StateMachine = new StateMachineData([0], 0),
            Tasks = [(0xc4df, light)],
        }.Blob();
        Assert.Equal("01DFC4" + Convert.ToHexString(light), Convert.ToHexString(lantern[^19..]));

        // An int script variable (type 9): this.RandomNumber = 3 in the base data.
        Assert.Equal(0xe70679ebu, QuestObject.VariableHash("RandomNumber"));
        byte[] numbered = new QuestObject(0, 0, ["Positioned"]) { IntVariables = new Dictionary<uint, int> { [0xe70679eb] = 3 } }.Blob();
        Assert.Equal("0001" + "EB7906E7" + "000109" + "03000000", Convert.ToHexString(numbered[..13]));

        // A chart base writes its DeepwaterChart part (u8 Area Level, u8 rotation, DeepwaterRooms row; a row past the end
        // crashes the client) last, and the header
        // flags (0x0006: a Dredged item, accepted by the capsule grid) follow the type hash.
        var chart = new ItemCatalog("data").Find("Metadata/Items/Deepwater/ChartSandy");
        Assert.NotNull(chart);
        Assert.True(chart.Supported);
        byte[] item = (ItemCatalog.Create(chart) with { HeaderFlags = 6, Chart = new(68, 3, 3) }).Payload();
        Assert.Equal("0600", Convert.ToHexString(item[4..6]));
        Assert.Equal("440303", Convert.ToHexString(item[^3..]));

        // Ctrl + click into the capsule (C->S 0x0112, live: item 7 from the main inventory) is framed and read.
        split = InstanceProtocol.SplitClientMessages([.. Convert.FromHexString("0112000000070001"), .. Tick()], out partial, out unknown);
        Assert.Empty(unknown);
        Assert.Equal([(ushort)0x112, (ushort)0x1b], split.Select(m => m.Id));
        Assert.Equal(new InstanceItems.LeagueWindowMove(7, false, true), InstanceItems.ReadLeagueWindowMove(split[0].Bytes));

        // The voyage planner's start (C->S 0x2ca for ruleset 172: 11 bytes, op 0, 9 cells) is framed and read.
        byte[] start = Convert.FromHexString("02CAAC0B" + "00" + "09" + "000102030405060708");
        split = InstanceProtocol.SplitClientMessages([.. start, .. Tick()], out partial, out unknown);
        Assert.Empty(partial);
        Assert.Empty(unknown);
        Assert.Equal([(ushort)0x2ca, (ushort)0x1b], split.Select(m => m.Id));
        (row, payload) = InstanceRulesets.ReadAction(split[0].Bytes);
        Assert.Equal(0xac, row);
        Assert.Equal(start[4..], payload);

        // Phase 6: HeistRewardDisplay component serialization (GhostflameCraftingOutput vat: empty and populated with mod diff).
        var catalog = new ItemCatalog("data");
        var rolls = new ItemRolls(catalog);
        var rng = new Random(42);
        string[] vatComponents = ["Positioned", "BaseEvents", "Animated", "InteractionAction", "HeistRewardDisplay", "StateMachine", "Functions"];
        Assert.True(QuestObject.CanSerialize(vatComponents, haveStateMachine: true));
        byte[] emptyVat = new QuestObject(315, 164, vatComponents) { StateMachine = new StateMachineData([0, 0], 0) }.Blob();
        // Tail: HeistRewardDisplay (00 00 00000000) + StateMachine (02 00 0000 0000) + Tasks (00).
        Assert.Equal("000000000000" + "020000000000" + "00", Convert.ToHexString(emptyVat[^13..]));

        var beltType = catalog.Find("Metadata/Items/Belts/Belt1")!;
        var primaryItem = ItemCatalog.Create(beltType) with { ItemLevel = 84, Intangibility = 37 };
        var secondaryItem = ItemCatalog.Create(beltType) with { ItemLevel = 84, Intangibility = 12 };
        byte[] primaryBytes = primaryItem.Payload();
        byte[] secondaryBytes = secondaryItem.Payload();
        Assert.Equal(37, primaryBytes[^1]);
        byte[] fullVat = new QuestObject(315, 164, vatComponents)
        {
            RewardDisplay = new RewardDisplayData(primaryItem, secondaryItem, OpenAttempts: 1),
            StateMachine = new StateMachineData([1, 0], 0),
        }.Blob();
        string expectedDisplayHex = "0101" + Convert.ToHexString(primaryBytes) + Convert.ToHexString(secondaryBytes) + "01000000";
        Assert.Contains(expectedDisplayHex + "020001000000" + "00", Convert.ToHexString(fullVat));

        // Phase 6: 3-byte C->S 0x008b ("TAKE ALL" on multi-item quest reward offers like #111 / #139).
        split = InstanceProtocol.SplitClientMessages([.. Convert.FromHexString("008B00"), .. Tick()], out partial, out unknown);
        Assert.Empty(partial);
        Assert.Empty(unknown);
        Assert.Equal([(ushort)InstanceNpcs.TakeAllRewardsId, (ushort)0x1b], split.Select(m => m.Id));
        Assert.Equal((byte)0, InstanceNpcs.ReadTakeAllRewards(split[0].Bytes));

        // Phase 6: 8-byte quick-move framing for 0x010e (Chart), 0x010f (Crafting), 0x0115 (Cursed Ducats).
        foreach (var (opcode, hex, expected) in new (ushort, string, InstanceItems.LeagueWindowMove)[]
        {
            (InstanceItems.MissionSlotMoveId, "010E000000090001", new(9, false, true)),
            (InstanceItems.CraftingSlotMoveId, "010F0000000B0101", new(11, true, true)),
            (InstanceItems.SocketStorageMoveId, "01150000000D0101", new(13, true, true)),
        })
        {
            split = InstanceProtocol.SplitClientMessages([.. Convert.FromHexString(hex), .. Tick()], out partial, out unknown);
            Assert.Empty(partial);
            Assert.Empty(unknown);
            Assert.Equal([opcode, (ushort)0x1b], split.Select(m => m.Id));
            Assert.Equal(expected, InstanceItems.ReadLeagueWindowMove(split[0].Bytes));
        }

        // Phase 6: QuestRewardCatalog per-choice RequiredLeagueFlag & Offer.Reclaimable (#139 Cursed Ducats, #111 Voidstones).
        var rewardCatalog = QuestRewardCatalog.Load();
        var cursedOffer = rewardCatalog.Find(139);
        Assert.NotNull(cursedOffer);
        Assert.True(cursedOffer.Reclaimable);
        Assert.Equal([1905, 1906, 1886, 1907, 1908, 1909], cursedOffer.Choices.Select(c => c.RequiredLeagueFlag).ToArray());
        var voidstoneOffer = rewardCatalog.Find(111);
        Assert.NotNull(voidstoneOffer);
        Assert.True(voidstoneOffer.Reclaimable);
        Assert.Equal([219, 220, 708, 709], voidstoneOffer.Choices.Select(c => c.RequiredLeagueFlag).ToArray());
        var campaignOffer = rewardCatalog.Find(1);
        Assert.NotNull(campaignOffer);
        Assert.False(campaignOffer.Reclaimable);

        // Phase 6: Vesper's Allflame Crafting currency resolution & exact two-division Sulphur cost formula.
        var exaltType = catalog.Find("Metadata/Items/Currency/CurrencyAddModToRare")!;
        var bindingType = catalog.Find("Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSockets")!;
        var changelingType = catalog.Find(DeepwaterDucats.Changeling)!;
        var exaltT0 = DeepwaterCrafting.ResolveCurrency(exaltType.Hash, _ => false);
        var exaltT2 = DeepwaterCrafting.ResolveCurrency(exaltType.Hash, f => f is 1876 or 1877);
        Assert.NotNull(exaltT0);
        Assert.NotNull(exaltT2);
        Assert.Equal(2, exaltT0.MaxCopies);
        Assert.Equal(4, exaltT2.MaxCopies);
        Assert.Equal(5310, DeepwaterCrafting.SulphurCost(exaltT2, primaryItem, beltType, hardMode: false));
        var jewelType = catalog.Find("Metadata/Items/Jewels/JewelDex")!;
        var jewelItem = ItemCatalog.Create(jewelType) with { ItemLevel = 84 };
        Assert.Equal(3375, DeepwaterCrafting.SulphurCost(exaltT2, jewelItem, jewelType, hardMode: false));
        var chart67 = ItemCatalog.Create(chart) with { ItemLevel = 67, Chart = new(67, 0, 3) };
        Assert.Equal(742, DeepwaterCrafting.SulphurCost(exaltT2, chart67, chart, hardMode: false));
        Assert.Equal(5625, DeepwaterCrafting.SulphurCost(exaltT2, ItemCatalog.Create(beltType) with { ItemLevel = 67 }, beltType, hardMode: true));
        var changelingRow = DeepwaterCrafting.ResolveCurrency(changelingType.Hash, _ => false);
        Assert.NotNull(changelingRow);
        Assert.Equal(1000, DeepwaterCrafting.SulphurCost(changelingRow, null, null, hardMode: false));
        Assert.Equal(2500, DeepwaterCrafting.SulphurCost(changelingRow, null, null, hardMode: true));
        var bindingRow = DeepwaterCrafting.ResolveCurrency(bindingType.Hash, _ => false);
        Assert.NotNull(bindingRow);
        Assert.True(bindingRow.DisabledInRuthless);

        // Regression: Orb of Chance applies to Normal jewellery (Iron Ring) and still refuses magic-only Flasks.
        var ironRingType = catalog.Find("Metadata/Items/Rings/Ring1")!;
        var ironRing = ItemCatalog.Create(ironRingType) with { ItemLevel = 3 };
        var chanceType = catalog.Find(CurrencyEffects.OrbOfChance)!;
        var chancedRing = DeepwaterCrafting.ApplyCraftCurrency(catalog, rolls, new EssenceCrafting(catalog, rolls),
            new UniqueCatalog(catalog), new ItemDrops(catalog, rolls, "data"), chanceType, ironRing, ironRingType, rng);
        Assert.NotNull(chancedRing);
        Assert.True(chancedRing.Rarity is ItemRarity.Magic or ItemRarity.Rare);
        Assert.Contains(chancedRing.Mods, m => m.Section == ModSection.Explicit);
        var lifeFlaskType = catalog.Find("Metadata/Items/Flasks/FlaskLife1")!;
        Assert.Null(rolls.Chance(ItemCatalog.Create(lifeFlaskType) with { ItemLevel = 3 }, rng));

        // Regression: every Valerie variant resolves an explicit looping idle clip (Coast vs Hub/PseudoHub).
        Assert.Equal(2u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.ValerieTutorial, "1_1_2"));
        Assert.Equal(5u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.ValerieTutorial, DeepwaterModule.HubId));
        Assert.Equal(1u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.Valerie, DeepwaterModule.HubId));
        Assert.Equal(3u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.ValeriePostStory, DeepwaterModule.HubId));
        Assert.Equal(0u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.ValerieCraftingTutorial, DeepwaterModule.HubId));
        Assert.Equal(0u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.ValerieAfterFairgraves, DeepwaterModule.HubId));
        Assert.Equal(0u, DeepwaterProgression.ValerieIdleClip(DeepwaterProgression.ValerieVesperRevive, DeepwaterModule.HubId));

        // Phase 6: All 11 Ducats smoke check.
        var changelingOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.ChangelingHash, null, null, rng);
        Assert.NotNull(changelingOut);
        Assert.Contains(catalog.ByHash(changelingOut.TypeHash)!.Id, DeepwaterDucats.FunctionalDucats);

        var rareBelt = rolls.Roll(ItemCatalog.Create(beltType) with { ItemLevel = 84 }, ItemRarity.Rare, rng);
        var kisharaOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.KisharaHash, rareBelt, beltType, rng);
        Assert.NotNull(kisharaOut);
        Assert.Equal(ItemRarity.Rare, kisharaOut.Rarity);
        Assert.False(kisharaOut.Split);
        Assert.Equal(1, kisharaOut.Mods.Count(m => m.Section == ModSection.Explicit));

        var abyssType = catalog.Find("Metadata/Items/Jewels/JewelAbyssMelee")!;
        var rareAbyss = rolls.Roll(ItemCatalog.Create(abyssType) with { ItemLevel = 84 }, ItemRarity.Rare, rng);
        while (rareAbyss.Mods.Count(m => m.Section == ModSection.Explicit) < 4)
            rareAbyss = rolls.AddAffix(rareAbyss, (2, 2), rng) ?? throw new InvalidOperationException("failed to reach 4 mods on abyss jewel");
        var merrickOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.MerrickHash, rareAbyss, abyssType, rng);
        Assert.NotNull(merrickOut);
        Assert.True(merrickOut.Corrupted);
        Assert.Equal(5, merrickOut.Mods.Count(m => m.Section == ModSection.Explicit));

        var glovesType = catalog.Find("Metadata/Items/Armours/Gloves/GlovesStr1")!;
        var fourSockGloves = ItemCatalog.Create(glovesType) with
        {
            ItemLevel = 84,
            Rarity = ItemRarity.Rare,
            Sockets = [new(SocketColour.Red), new(SocketColour.Red), new(SocketColour.Red), new(SocketColour.Red)],
            Links = [4],
        };
        var katakohiOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.KatakohiHash, fourSockGloves, glovesType, rng);
        Assert.NotNull(katakohiOut);
        int enchantCount = katakohiOut.Mods.Count(m => m.Section == ModSection.Enchant);
        Assert.InRange(enchantCount, 1, 3);
        Assert.Equal(4 - enchantCount, katakohiOut.Sockets.Count);

        var amuletType = catalog.Find("Metadata/Items/Amulets/Amulet1")!;
        var amuletItem = ItemCatalog.Create(amuletType) with { ItemLevel = 84, Rarity = ItemRarity.Rare };
        var ukatoaOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.UkatoaHash, amuletItem, amuletType, rng);
        Assert.NotNull(ukatoaOut);
        Assert.Equal(1, ukatoaOut.Mods.Count(m => m.Section == ModSection.Implicit));
        Assert.True(rolls.HasEldritchImplicit(ukatoaOut));
        var simplexType = catalog.Find("Metadata/Items/Amulets/AmuletE2")!;
        Assert.Null(DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.UkatoaHash, ItemCatalog.Create(simplexType) with { ItemLevel = 84, Rarity = ItemRarity.Rare }, simplexType, rng));

        var strMod = catalog.Mods.Row(0)!;
        var strBelt = ItemCatalog.Create(beltType) with { ItemLevel = 84, Rarity = ItemRarity.Rare, Mods = [new ItemMod(ModSection.Explicit, strMod.Hash, [10])] };
        var genteelOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.GenteelHash, strBelt, beltType, rng);
        Assert.NotNull(genteelOut);
        Assert.NotEqual(strMod.Hash, genteelOut.Mods.Single(m => m.Section == ModSection.Explicit).Hash);

        var openRareBelt = ItemCatalog.Create(beltType) with { ItemLevel = 84, Rarity = ItemRarity.Rare, Mods = [new ItemMod(ModSection.Explicit, strMod.Hash, [10])] };
        var brinehookOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.BrinehookHash, openRareBelt, beltType, rng);
        Assert.NotNull(brinehookOut);
        Assert.Contains(brinehookOut.Mods, m => catalog.Mods.ByHash(m.Hash)?.Families.Contains(1047) == true);

        var rotmotherOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.RotmotherHash, openRareBelt, beltType, rng);
        Assert.NotNull(rotmotherOut);
        Assert.Contains(rotmotherOut.Mods, m => catalog.Mods.ByHash(m.Hash)?.Families.Contains(7814) == true);

        var bodyType = catalog.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!;
        var rareBody = rolls.Roll(ItemCatalog.Create(bodyType) with { ItemLevel = 84 }, ItemRarity.Rare, rng);
        var cyaxanOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.CyaxanHash, rareBody, bodyType, rng);
        Assert.NotNull(cyaxanOut);
        Assert.Contains(cyaxanOut.Mods, m => catalog.Mods.ByHash(m.Hash)?.Domain == 41);

        var telesiaOut = DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.TelesiaHash, chart67, chart, rng);
        Assert.NotNull(telesiaOut?.Chart);
        Assert.Equal(67, telesiaOut.Chart.Value.AreaLevel);

        Assert.Null(DeepwaterDucats.ApplyTzamoto(ItemCatalog.Create(beltType), rng, out bool noGhostDestroyed));
        Assert.False(noGhostDestroyed);
        bool sawSurvive = false, sawDestroy = false;
        for (int i = 0; i < 40 && !(sawSurvive && sawDestroy); i++)
        {
            var tz = DeepwaterDucats.ApplyTzamoto(primaryItem, rng, out bool destroyed);
            if (destroyed) { Assert.Null(tz); sawDestroy = true; }
            else { Assert.NotNull(tz); Assert.Equal(0, tz.Intangibility); sawSurvive = true; }
        }
        Assert.True(sawSurvive && sawDestroy);

        // Phase 6: Cursed Ducats scaling, deduplication, and RunEffects.
        Assert.Equal(6, DeepwaterCursedDucats.All.Count);
        Assert.NotNull(DeepwaterCursedDucats.StatsForCount(1));
        Assert.NotNull(DeepwaterCursedDucats.StatsForCount(2));
        Assert.NotNull(DeepwaterCursedDucats.StatsForCount(3));
        var d0 = ItemCatalog.Create(catalog.Row(DeepwaterCursedDucats.All[0].BaseRow)!);
        var d1 = ItemCatalog.Create(catalog.Row(DeepwaterCursedDucats.All[1].BaseRow)!);
        var cursedGlobal = new Dictionary<uint, int>();
        Assert.Equal(2, DeepwaterCursedDucats.InjectStats([d0, d0, d1], catalog.Mods, cursedGlobal));
        var cursedRun = DeepwaterCursedDucats.EffectsFor(cursedGlobal, rng);
        Assert.Equal(1.4, cursedRun.QuantityFactor, 6);
        Assert.Equal(1.8, cursedRun.RarityFactor, 6);
        Assert.Equal(100, cursedRun.Tankiness);

        // Phase 6: Messages in a Bottle catalog, unique messages, and reward building.
        Assert.Equal(14, DeepwaterBottles.OutcomesFor(hardMode: false).Count);
        Assert.Equal(12, DeepwaterBottles.OutcomesFor(hardMode: true).Count);
        Assert.Equal(11, DeepwaterBottles.UniqueMessages.Count);
        Assert.NotNull(DeepwaterBottles.UniqueMessageRow("Kalandra's Touch"));
        var uniques = new UniqueCatalog(catalog);
        var chainHookOutcome = DeepwaterBottles.OutcomesFor(false).Single(o => o.BaseId == "BottledChainHookOfAngling");
        var chainHookReward = DeepwaterBottles.BuildReward(chainHookOutcome, catalog, uniques, _ => 1.0, 68, rng);
        Assert.NotNull(chainHookReward);
        Assert.Equal(1, chainHookReward.Item.GemVariant);
        var divineOutcome = DeepwaterBottles.OutcomesFor(false).Single(o => o.BaseId == "BottledDivineOrb");
        var divineReward = DeepwaterBottles.BuildReward(divineOutcome, catalog, uniques, _ => 1.0, 68, rng);
        Assert.NotNull(divineReward);
        Assert.Equal("Metadata/Items/Currency/CurrencyModValues", catalog.ByHash(divineReward.Item.TypeHash)!.Id);

        // Phase 7: QuestStates league-flag completion (Q209–211) & Quests.League.EveryCharacter drops LQF 1834.
        Assert.False(QuestStates.Default.Complete("DeepwaterTutorial", _ => false));
        Assert.True(QuestStates.Default.Complete("DeepwaterTutorial", _ => false, f => f == 1823));
        Assert.False(QuestStates.Default.Complete("DeepwaterFairgravesAllflameQuest", _ => false));
        Assert.True(QuestStates.Default.Complete("DeepwaterFairgravesAllflameQuest", _ => false, f => f == 1859));
        Assert.False(QuestStates.Default.Complete("DeepwaterVelkaQuest", _ => false));
        Assert.True(QuestStates.Default.Complete("DeepwaterVelkaQuest", _ => false, f => f == 1888));
        Assert.DoesNotContain(1834, Quests.League.EveryCharacter);

        // Phase 7: AreaTransitionObject optional trailing StateMachine (Boat_AreaTransition_Animate).
        string[] boatTransitionComponents = [.. AreaTransitionObject.ComponentOrder, "StateMachine"];
        Assert.True(AreaTransitionObject.CanSerialize(boatTransitionComponents));
        byte[] boatTransitionBlob = new AreaTransitionObject(259, 213, 0x1234) { StateMachine = new StateMachineData([], 0) }.Blob();
        Assert.Equal("000000", Convert.ToHexString(boatTransitionBlob[^3..]));

        // Phase 7: NPCTalk league-flag opt-in (Valerie #3932 sets LQF 1834; #3955 uses __col17 = 1 manual sentinel).
        var npcCatalog = NpcCatalog.Load();
        var valerieTalks = npcCatalog.TalksOf(valerie).ToDictionary(t => t.Row);
        Assert.Contains(1834, valerieTalks[3932].LeagueFlagsSet);
        Assert.Null(valerieTalks[3955].StartLeagueFlag);

        // Phase 7: Ship upgrades (DeepwaterUpgrades#0–4), turn-in copy-cap progression, and bench stage props.
        Assert.Equal(5, DeepwaterUpgrades.ShipUpgradeRows.Count);
        Assert.All(DeepwaterUpgrades.ShipUpgradeRows, u => Assert.NotEmpty(u.Stats));
        var upgradeStats = new Dictionary<uint, int>();
        Assert.Equal(5, DeepwaterUpgrades.InjectStats(DeepwaterUpgrades.TotalTurnedInLeagueFlags.ToHashSet(), upgradeStats));
        Assert.Equal(1, DeepwaterUpgrades.ExtraLanternsFromStats(upgradeStats));
        var (count1, flags1) = DeepwaterUpgrades.ComputeTurnInFlags(new HashSet<int>(), 0);
        Assert.Equal(1, count1);
        Assert.Contains(1824, flags1);
        Assert.Contains(1829, flags1);
        Assert.Contains(DeepwaterUpgrades.ThreeOutputCraftLeagueFlag, flags1);
        var (count3, flags3) = DeepwaterUpgrades.ComputeTurnInFlags(new HashSet<int> { 1824, 1825, 1829, 1830, 1876 }, 2);
        Assert.Equal(3, count3);
        Assert.Contains(1826, flags3);
        Assert.Contains(1831, flags3);
        Assert.Contains(DeepwaterUpgrades.FourOutputCraftLeagueFlag, flags3);
        Assert.Contains(DeepwaterUpgrades.EndgameCraftLeagueFlag, flags3);
        Assert.Contains(DeepwaterUpgrades.SpecialCraftsUnlockedLeagueFlag, flags3);
        var (count5, flags5) = DeepwaterUpgrades.ComputeTurnInFlags(new HashSet<int> { 1824, 1825, 1826, 1827, 1829, 1830, 1831, 1832, 1876, 1877, 1878, 1818 }, 4);
        Assert.Equal(5, count5);
        Assert.Contains(1828, flags5);
        Assert.Contains(1833, flags5);
        for (int stage = 1; stage <= DeepwaterUpgrades.BenchStageTypes.Length; stage++)
        {
            var comps = DeepwaterUpgrades.BenchStageComponents(stage);
            var sm = DeepwaterUpgrades.BenchStageStateMachine(stage);
            Assert.True(QuestObject.CanSerialize(comps, haveStateMachine: true));
            Assert.NotEmpty(new QuestObject(331, 146, comps) { StateMachine = sm }.Blob());
        }

        // Phase 7: Act 1 Deepwater Fairgraves (1_1_9) & Kishara's Rest bosses (#551, #10582, #10583) + Velka drops & Bloodline.
        Assert.True(QuestObject.CanSerialize(DeepwaterFairgraves.BarrierComponents(), haveStateMachine: false));
        Assert.NotEmpty(DeepwaterFairgraves.BuildBarrierObject(100, 100, 0f, null, null, open: false).Blob());
        Assert.NotEmpty(DeepwaterFairgraves.BuildBarrierObject(100, 100, 0f, null, null, open: true).Blob());
        var monsters = new MonsterCatalog("data");
        foreach (int varietyRow in new[] { 551, DeepwaterVelka.CressieRow, DeepwaterVelka.VelkaRow })
        {
            var monster = monsters.Find(varietyRow.ToString());
            Assert.NotNull(monster);
            Assert.True(monster.Supported);
        }
        Assert.Equal(100, DeepwaterVelka.UniqueDropWeights.Sum(w => w.Weight));
        var stormSapphire = DeepwaterVelka.CreateVelkaUnique(uniques, catalog, "Stormblood Sapphire Flask", rng);
        var stormTopaz = DeepwaterVelka.CreateVelkaUnique(uniques, catalog, "Stormblood Topaz Flask", rng);
        Assert.NotNull(stormSapphire);
        Assert.NotNull(stormTopaz);
        Assert.NotEqual(stormSapphire.TypeHash, stormTopaz.TypeHash);
        Assert.NotNull(DeepwaterVelka.CreateVelkaUnique(uniques, catalog, "Seablister", rng));
        Assert.NotNull(DeepwaterVelka.CreateVelkaUnique(uniques, catalog, "The Crustacean's Call", rng));
        var pearlOne = DeepwaterVelka.CreateVelkaUnique(uniques, catalog, "Pearl of Tsoatha", rng, twoSupportPearl: false);
        var pearlTwo = DeepwaterVelka.CreateVelkaUnique(uniques, catalog, "Pearl of Tsoatha", rng, twoSupportPearl: true);
        Assert.NotNull(pearlOne);
        Assert.NotNull(pearlTwo);
        ushort secondSupportHash = catalog.Mods.ById(DeepwaterVelka.PearlSupportTwoModId)!.Hash;
        Assert.DoesNotContain(pearlOne.Mods, m => m.Hash == secondSupportHash);
        Assert.Contains(pearlTwo.Mods, m => m.Hash == secondSupportHash);
        Assert.True(catalog.Find(DeepwaterVelka.CoursingCurrentSupportId)?.Supported);
        Assert.True(DeepwaterVelka.IsQuestDrop(catalog, ItemCatalog.Create(catalog.Find(DeepwaterVelka.BossAllflameId)!)));
        Assert.False(DeepwaterVelka.IsQuestDrop(catalog, primaryItem));
        Assert.Equal(DeepwaterVelka.BloodlineRow, new DescendancyCatalog().Find(DeepwaterVelka.BloodlineId)?.Index);
        foreach (string objType in new[]
        {
            DeepwaterVelka.DescensionObjectType,
            DeepwaterVelka.BarrierType,
            DeepwaterVelka.FightBarrierType,
            DeepwaterVelka.ArenaTeleporterType,
            DeepwaterVelka.InvisibleLanternType,
            "Metadata/Terrain/Leagues/Deepwater/Objects/CorpseBattery",
            "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterTormentedSpiritEncounter",
            "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterIzaroObject",
        })
        {
            var info = QuestObjectTypes.Find(objType);
            Assert.NotNull(info);
            Assert.True(QuestObject.CanSerialize(info.Components, haveStateMachine: info.Components.Contains("StateMachine")));
        }

        // Polish Part 2: Chart & Border stat parsing (Domain 39 & 40), free lanterns, combat affixes, and DropRoll transforms.
        var borderCellStats = new Dictionary<uint, int>
        {
            [Stat.MapExperienceGainPlusPct] = 150,
            [Stat.MapDeepwaterLeagueResourceFoundPlusPct] = 40,
            [Stat.ChartDoNotConsumeLanternsOnPlacement] = 1,
            [Stat.MapMagicMonsterNumAdditionalModifiers] = 2,
            [Stat.MapRareMonstersTrappedInEssences] = 1,
            [Stat.ChartRareMonstersDropDeadMansSulphur] = 1,
            [Stat.MapScarabDropChancePlusPctFinalFromUberMod] = 75,
            [Stat.MapCurrencyDropChancePlusPctFinalFromUberMod] = 100,
            [Stat.ChartRareMonsterDropXAdditionalChaos] = 1,
            [Stat.ChartRareMonsterDropXAdditionalDivine] = 1,
            [Stat.ChartRareMonsterDropXAdditionalScarab] = 1,
            [Stat.ChartRareMonsterDropSupportGemChancePct] = 20,
        };
        var voyageCell = DeepwaterChartStats.ParseCell(borderCellStats, borderCellStats, voyage: true);
        Assert.Equal(2.5, voyageCell.ExpFactor, 6);
        Assert.Equal(40, voyageCell.SulphurFoundPct);
        Assert.True(voyageCell.FreeLanterns);
        Assert.Equal(2, voyageCell.MagicExtraMods);
        Assert.True(voyageCell.RareTrappedInEssence);
        Assert.True(voyageCell.RareDropSulphur);
        Assert.Equal(1.75, voyageCell.ExtraScarabFactor, 6);
        Assert.Equal(2.0, voyageCell.ExtraCurrencyFactor, 6);
        Assert.NotNull(voyageCell.RareCurrencyDrops);
        Assert.Equal(2, voyageCell.RareCurrencyDrops.Length);
        Assert.Equal(1, voyageCell.RareExtraScarab);
        Assert.Equal(20, voyageCell.RareSupportGemChance);
        // 1×1 Charts do not double-count MapModsOf stats (scarab/currency/magic extra mods stay neutral).
        var chartCell = DeepwaterChartStats.ParseCell(borderCellStats, null, voyage: false);
        Assert.Equal(1.0, chartCell.ExtraScarabFactor, 6);
        Assert.Equal(1.0, chartCell.ExtraCurrencyFactor, 6);
        Assert.Equal(0, chartCell.MagicExtraMods);
        // chart_do_not_consume_lanterns_on_placement prevents lantern consumption only in the free cell.
        DeepwaterCellRules[] lanternRules = [voyageCell, DeepwaterCellRules.Empty];
        Assert.False(DeepwaterChartStats.ConsumesLantern(lanternRules, 0));
        Assert.True(DeepwaterChartStats.ConsumesLantern(lanternRules, 1));
        Assert.True(DeepwaterChartStats.ConsumesLantern(null, 0));

        // MapMonsterEffects wires Chart gt1/gt2 combat affixes (crit, penetration, speed, resists, hexproof, blind).
        var combatAffixes = global::Game.MapMonsterEffects(new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapMonstersCriticalStrikeChancePlusPct] = 300,
            [Stat.MapMonstersCriticalStrikeMultiplierPlus] = 45,
            [Stat.MapMonstersPenetrateElementalResistancesPct] = 12,
            [Stat.MapMonstersAreHexproof] = 1,
            [Stat.MapMonstersCurseEffectOnSelfPlusPctFinal] = -50,
            [Stat.MapMonstersChanceToBlindOnHitPct] = 100,
            [Stat.MapMonstersAdditionalElementalResistance] = 30,
            [Stat.MapMonstersAreaOfEffectPlusPct] = 40,
            [Stat.MapMonstersBaseSpellBlockPct] = 25,
            [Stat.MapMonstersUnaffectedByCurses] = 1,
            [Stat.MapMonstersAvoidElementalAilmentsPct] = 35,
            [Stat.MapMonstersMaimOnHitPctChance] = 20,
            [Stat.MapMonstersSpellsChanceToHinderOnHitPctChance] = 15,
        }));
        Assert.Equal(300, combatAffixes[Stat.CriticalStrikeChancePlusPct]);
        Assert.Equal(45, combatAffixes[Stat.BaseCriticalStrikeMultiplierPlus]);
        Assert.Equal(12, combatAffixes[Stat.ReduceEnemyElementalResistancePct]);
        Assert.Equal(1, combatAffixes[Stat.Hexproof]);
        Assert.Equal(-50, combatAffixes[Stat.MapMonstersCurseEffectOnSelfPlusPctFinal]);
        Assert.Equal(100, combatAffixes[Stat.GlobalChanceToBlindOnHitPct]);
        Assert.Equal(30, combatAffixes[Stat.BaseResistAllElementsPct]);
        Assert.Equal(40, combatAffixes[Stat.BaseSkillAreaOfEffectPlusPct]);
        Assert.Equal(25, combatAffixes[Stat.BaseSpellBlockPct]);
        Assert.Equal(1, combatAffixes[Stat.UnaffectedByCurses]);
        Assert.Equal(35, combatAffixes[Stat.AvoidIgnitePct]);
        Assert.Equal(35, combatAffixes[Stat.BaseAvoidChillPct]);
        Assert.Equal(35, combatAffixes[Stat.BaseAvoidFreezePct]);
        Assert.Equal(35, combatAffixes[Stat.BaseAvoidShockPct]);
        Assert.Equal(20, combatAffixes[Stat.MaimOnHitPct]);
        Assert.Equal(15, combatAffixes[Stat.SpellsChanceToHinderOnHitPct]);

        // Regression checks: truncated 0x2ca compact-uint, orientation >= 4, Diamond Flask class, Synthesised Ukatoa guard,
        // spellcaster cast speed, and self critical strike reduction against extra monster crit multiplier.
        Assert.Throws<InvalidDataException>(() => InstanceRulesets.ReadAction([0x02, 0xca, 0xac, 0x80]));
        Assert.Equal(15, GameServer.Data.Terrain.Generation.DeepwaterGeneration.Connections(15, 5));
        Assert.True(DeepwaterChartStats.IsFlaskClass("UtilityFlaskCritical"));
        Assert.Null(DeepwaterDucats.Apply(catalog, rolls, DeepwaterDucats.UkatoaHash, amuletItem with { Synthesised = true }, amuletType, rng));
        var castEffects = new MonsterModEffects(new Dictionary<uint, int> { [Stat.BaseCastSpeedPlusPct] = 100 });
        Assert.Equal(0.5, castEffects.AttackSeconds(1.0, spell: true), 6);
        Assert.Equal(1.0, castEffects.AttackSeconds(1.0, spell: false), 6);
        Assert.Equal(100, global::Game.SelfCriticalReduction(s => s == Stat.SelfTakeNoExtraDamageFromCriticalStrikes ? 1 : 0));
        var critMonster = new SpawnedMonster("crit", new(0, 0, 1), 60, 8, 100)
        {
            Mods = new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int>
            {
                [Stat.AlwaysCrit] = 1,
                [Stat.BaseCriticalStrikeMultiplierPlus] = 110,
            })),
        };
        var baseHit = DamagePacket.Of(DamageType.Physical, 100, 100);
        Assert.Equal(100, global::Game.MonsterModHit(critMonster, baseHit, 1000, 1000, new Random(1), out bool c1,
            selfCriticalReduction: () => 100).MinTotal, 6);
        Assert.True(c1);
        Assert.Equal(170, global::Game.MonsterModHit(critMonster, baseHit, 1000, 1000, new Random(1), out bool c2,
            selfCriticalReduction: () => 50).MinTotal, 6);
        Assert.True(c2);

        // DropRoll post-roll transforms: equipment->gold, currency->Stacked Decks, no-equipment/no-flask,
        // ring->unique, max-quality flask, fractured, corrupted.
        var chaosType = catalog.Find("Metadata/Items/Currency/CurrencyRerollRare")!;
        var flaskType = catalog.Find("Metadata/Items/Flasks/FlaskLife1")!;
        var ringType = catalog.Find("Metadata/Items/Rings/Ring1")!;
        var goldType = catalog.Find(ItemDrops.GoldId)!;

        // 1) Equipment -> Gold + Currency -> Stacked Decks (splits stacks > MaxStack; leaves Gold and Ducats intact).
        var convertRules = DeepwaterChartStats.ParseCell(new Dictionary<uint, int>
        {
            [Stat.ChartMonsterEquipmentDropsConvertedToGoldPct] = 100,
            [Stat.ChartDroppedCurrencyConvertedToStackedDecks] = 1,
        }, null, voyage: false);
        Assert.True(convertRules.HasTransforms);
        var convertDrops = new List<ItemDrops.Drop>
        {
            new(rareBelt, beltType),
            new(ItemCatalog.Create(chaosType) with { StackSize = 45 }, chaosType),
            new(ItemCatalog.Create(changelingType) with { StackSize = 1 }, changelingType),
            new(ItemCatalog.Create(goldType) with { StackSize = 50 }, goldType),
        };
        var rollConvert = new DropRoll(null!, new MonsterInfo("test", "Test", 75, MonsterRarity.Rare, 0, 0));
        rollConvert.AddTransform(d => DeepwaterChartStats.ApplyDropTransforms(d, catalog, uniques, in convertRules, 75, MonsterRarity.Rare, new Random(7)));
        rollConvert.ApplyTransforms(convertDrops);
        Assert.Equal(ItemDrops.GoldId, convertDrops[0].Type.Id);
        Assert.Equal(DeepwaterChartStats.StackedDeckId, convertDrops[1].Type.Id);
        Assert.Equal((ushort)20, convertDrops[1].Item.StackSize);
        Assert.Equal(DeepwaterDucats.Changeling, convertDrops[2].Type.Id);
        Assert.Equal(ItemDrops.GoldId, convertDrops[3].Type.Id);
        Assert.Equal(45, convertDrops.Where(d => d.Type.Id == DeepwaterChartStats.StackedDeckId).Sum(d => (int)d.Item.StackSize));

        // 2) No-equipment + no-flask strips equipment & flasks while keeping currency.
        var stripRules = DeepwaterChartStats.ParseCell(new Dictionary<uint, int>
        {
            [Stat.ChartMonstersDropNoEquipment] = 1,
            [Stat.ChartMonstersDropNoFlask] = 1,
        }, null, voyage: false);
        var stripDrops = new List<ItemDrops.Drop>
        {
            new(rareBelt, beltType),
            new(ItemCatalog.Create(flaskType), flaskType),
            new(ItemCatalog.Create(chaosType) with { StackSize = 1 }, chaosType),
        };
        DeepwaterChartStats.ApplyDropTransforms(stripDrops, catalog, uniques, in stripRules, 75, MonsterRarity.Normal, new Random(7));
        Assert.Single(stripDrops);
        Assert.Equal(chaosType.Id, stripDrops[0].Type.Id);

        // 3) Ring -> Unique + Max-quality flask + Fractured + Corrupted (preserves Quest Cursed Ducats & Mirrored/Influenced exclusivity).
        var mutateRules = DeepwaterChartStats.ParseCell(new Dictionary<uint, int>
        {
            [Stat.ChartRingToUniqueRingPctChance] = 100,
            [Stat.MapFlasksDropWithMaxQualityChancePct] = 100,
            [Stat.MapDroppedItemsAreFracturedChancePct] = 100,
            [Stat.MapItemsDropCorrupted] = 1,
        }, null, voyage: false);
        var cursedDucatType = catalog.Row(DeepwaterCursedDucats.All[0].BaseRow)!;
        var mutateDrops = new List<ItemDrops.Drop>
        {
            new(ItemCatalog.Create(ringType) with { ItemLevel = 75 }, ringType),
            new(ItemCatalog.Create(flaskType) with { Quality = 0 }, flaskType),
            new(rareBelt with { Corrupted = false, FracturedCount = 0 }, beltType),
            new(ItemCatalog.Create(chaosType) with { StackSize = 1 }, chaosType),
            new(ItemCatalog.Create(cursedDucatType), cursedDucatType),
            new(rareBelt with { Mirrored = true, Corrupted = false, FracturedCount = 0 }, beltType),
            new(rareBelt with { Influences = ItemInfluence.Shaper, Corrupted = false, FracturedCount = 0 }, beltType),
        };
        DeepwaterChartStats.ApplyDropTransforms(mutateDrops, catalog, uniques, in mutateRules, 75, MonsterRarity.Rare, new Random(7));
        Assert.Equal(ItemRarity.Unique, mutateDrops[0].Item.Rarity);
        Assert.Equal("Ring", mutateDrops[0].Type.Class);
        Assert.True(mutateDrops[0].Item.Corrupted);
        Assert.Equal((byte)20, mutateDrops[1].Item.Quality);
        Assert.False(mutateDrops[1].Item.Corrupted);
        Assert.Equal((byte)1, mutateDrops[2].Item.FracturedCount);
        Assert.True(mutateDrops[2].Item.Corrupted);
        Assert.False(mutateDrops[3].Item.Corrupted);
        Assert.False(mutateDrops[4].Item.Corrupted);
        Assert.False(mutateDrops[5].Item.Corrupted);
        Assert.Equal((byte)0, mutateDrops[5].Item.FracturedCount);
        Assert.Equal((byte)0, mutateDrops[6].Item.FracturedCount);
        Assert.True(mutateDrops[6].Item.Corrupted);
    }

    // TriggerableBlockage QuestObjects (FlameBarrier1, VelkaFlameBarrier) must serialize Positioned with dynamic +
    // blocksNoWalker (flags1 = 0x28) so the client never permanently stamps their .ao Hull when opened, and non-playerKill
    // deaths (minions, totems, traps, mines) must still advance Deepwater Fairgraves, drop the Allflame, and open the wall.
    [Fact]
    public async Task Deepwater_Fairgraves_barrier_uses_dynamic_positioned_and_opens_on_non_player_kills()
    {
        // 1) Wire check: FlameBarrier1 carries dynamic + blocksNoWalker (flags1 0x28) and room-line scale (flags0 0x20).
        byte[] closedBlob = DeepwaterFairgraves.BuildBarrierObject(111, 142, 0f, -260f, null, open: false, scale: 1.2f).Blob();
        byte[] openBlob = DeepwaterFairgraves.BuildBarrierObject(111, 142, 0f, -260f, null, open: true, scale: 1.2f).Blob();
        Assert.Equal((byte)0x24, closedBlob[16]); // flags0: 0x20 (scale) | 0x04 (fixedHeight)
        Assert.Equal((byte)0x28, closedBlob[17]); // flags1: 0x20 (dynamic) | 0x08 (blocksNoWalker)
        Assert.Equal(1.2f, BinaryPrimitives.ReadSingleLittleEndian(closedBlob.AsSpan(18, 4)));
        Assert.Equal((byte)0x24, openBlob[16]);
        Assert.Equal((byte)0x28, openBlob[17]);

        // Plain QuestObjects without TriggerableBlockage keep flags1 = 0 unchanged.
        byte[] plainBlob = new QuestObject(10, 20, ["Positioned", "Stats"]).Blob();
        Assert.Equal((byte)0x00, plainBlob[16]);
        Assert.Equal((byte)0x00, plainBlob[17]);

        // 2) End-to-end Deepwater Fairgraves encounter killed by a non-playerKill (minion/totem/trap/mine).
        using var fixture = new MinionUtilityTests.Fixture();
        var deepwaterLifetime = new ModuleLifetime("Deepwater");
        Player? player = null;
        try
        {
            var deepwaterCtx = Context(deepwaterLifetime);
            new DeepwaterModule().Load(deepwaterCtx);

            var level = new ServerLevels.Level(400, 400, [], [], [], [], [], [], [])
            {
                RoomObjects =
                [
                    new PlacedTileObject(DeepwaterFairgraves.FairgravesVariety, "", 114, 109, 0f, float.NaN, 0),
                    new PlacedTileObject(DeepwaterFairgraves.FlameBarrierType, DeepwaterFairgraves.FlameBarrierModel, 111, 142, 0f, -260f, 0, Scale: 1.2f),
                ],
            };
            var layout = new AreaLayout(0xd801, DeepwaterFairgraves.ShipGraveyard, 400, 400, 100, 100, (_, _) => true, []) { Level = level };
            var league = new LeagueRuntime(new GameServer.Core.Accounts.League("Allflame", "Allflame", false, false), new HashSet<string>(["Game", "Deepwater"]));
            var instance = new InstanceState();
            using var wire = new CaptureWire();
            string charName = "DwFg" + Guid.NewGuid().ToString("N")[..8];
            player = new Player(layout, 1, 1)
            {
                Character = { Account = "dw-fg-acct", Name = charName, League = "Allflame" },
                Instance = instance,
                PlayerLife = 1000,
                Pools = new(12, 1000, 100, 2, 0),
                Connection =
                {
                    LockstepClient = false,
                    PlayerSent = true,
                    Session = new(charName, wire.Stream, wire.ServerCiphers),
                },
                LeagueModule = league,
            };
            player.Clock.Start();
            Program.InGame.TryAdd(player, 0);

            await DeepwaterFairgraves.Enter(deepwaterCtx, player);

            // Fairgraves spawned and barrier is active before kill.
            var bossEntry = Assert.Single(player.Area.Monsters, kv => kv.Value.Variety?.Id == DeepwaterFairgraves.FairgravesVariety);
            Assert.True(player.Barrier.Count > 0 || player.StationaryBlockers.Count > 0);
            Assert.False(player.Character.HasQuestFlag(DeepwaterFairgraves.KilledFairgravesFlag));

            // Simulate a minion / totem / trap / mine kill (PlayerKill = false, which emits GameEvents.Kill without MonsterKilled).
            var kill = new KillContext(player, bossEntry.Value, DeepwaterFairgraves.FairgravesVariety, (114, 109))
            {
                PlayerKill = false,
            };
            foreach (var run in GameEvents.Kill.For(player)) run(kill);
            foreach (var after in kill.Afterwards) await after();

            Assert.True(player.Character.HasQuestFlag(DeepwaterFairgraves.KilledFairgravesFlag));
            Assert.Contains(DeepwaterFairgraves.FairgravesSeenLeagueFlag, player.Character.LeagueQuestFlags);
            Assert.Empty(player.DoorBarriers);
            Assert.Empty(player.SightDoorBarriers);
            Assert.Empty(player.Barrier);
            Assert.Empty(player.StationaryBlockers);
            Assert.Contains(instance.Ground.All(), g => g.Item.Item.TypeHash == DeepwaterFairgraves.AllflameItemHash);

            // Verify both 0x02bc Transitionable -> state 2 and 0x01c6 BlockageUpdate(false) were sent on the wire.
            byte[] sent = wire.FinishAndDecrypt();
            byte transIndex = (byte)QuestObject.TransitionableIndex(DeepwaterFairgraves.BarrierComponents());
            Assert.Contains(Enumerable.Range(0, Math.Max(0, sent.Length - 15)),
                i => BinaryPrimitives.ReadUInt16BigEndian(sent.AsSpan(i, 2)) == InstanceEntities.ComponentUpdateId
                    && sent[i + 14] == transIndex
                    && sent[i + 15] == DeepwaterFairgraves.BarrierOpenState);
            Assert.Contains(Enumerable.Range(0, Math.Max(0, sent.Length - 12)),
                i => BinaryPrimitives.ReadUInt16BigEndian(sent.AsSpan(i, 2)) == InstanceEntities.BlockageUpdateId
                    && sent[i + 12] == 0);
        }
        finally
        {
            if (player is not null) { player.Closed = true; Program.InGame.TryRemove(player, out _); }
            deepwaterLifetime.Stop(ex => throw ex);
            GameEventOwners.Release("Deepwater", GameEventOwners.ModuleRank);
        }
    }

    // Committing a Bathysphere extraction starts the hatch-close clip with the outcome locked and BaseCannotBeDamaged
    // active: neither a death tick nor a party member leaving during HatchSeconds fails the run, and the scheduled
    // ride-up removes the protection and delivers remaining live riders to the deck.
    [Fact]
    public async Task Deepwater_Bathysphere_hatch_close_commits_extraction_and_protects_riders()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var deepwaterLifetime = new ModuleLifetime("Deepwater");
        Player? owner = null;
        Player? guest = null;
        try
        {
            var ctx = Context(deepwaterLifetime);
            DeepwaterModule.LoadData();

            var dwAsm = typeof(DeepwaterModule).Assembly;
            var extractionType = dwAsm.GetType("GameServer.Modules.Deepwater.DeepwaterExtraction", throwOnError: true)!;
            var deviceType = extractionType.GetNestedType("Device", BindingFlags.Public | BindingFlags.NonPublic)!;
            var kindEnum = extractionType.GetNestedType("Kind", BindingFlags.Public | BindingFlags.NonPublic)!;
            var runType = dwAsm.GetType("GameServer.Modules.Deepwater.DeepwaterRun", throwOnError: true)!;
            var phaseEnum = runType.GetNestedType("RunPhase", BindingFlags.Public | BindingFlags.NonPublic)!;
            var boardType = dwAsm.GetType("GameServer.Modules.Deepwater.DeepwaterBoard", throwOnError: true)!;
            var cellType = boardType.GetNestedType("Cell", BindingFlags.Public | BindingFlags.NonPublic)!;
            var constantsType = dwAsm.GetType("GameServer.Modules.Deepwater.DeepwaterConstants", throwOnError: true)!;

            string chartArea = (string)constantsType.GetField("ChartArea", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            string inPseudoHub = (string)constantsType.GetField("InPseudoHub", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            double hatchSeconds = (double)extractionType.GetField("HatchSeconds", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            object protectionOwner = extractionType.GetField("ExtractionProtectionOwner", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

            var layout = new AreaLayout(0x9001, chartArea, 400, 400, 100, 100, (_, _) => true, []);
            var league = new LeagueRuntime(new GameServer.Core.Accounts.League("Allflame", "Allflame", false, false), new HashSet<string>(["Game", "Deepwater"]));
            var instance = new InstanceState();
            using var ownerWire = new CaptureWire();
            using var guestWire = new CaptureWire();
            string ownerName = "DwExO" + Guid.NewGuid().ToString("N")[..6];
            string guestName = "DwExG" + Guid.NewGuid().ToString("N")[..6];

            owner = new Player(layout, 1, 1)
            {
                Character = { Account = "dw-ex-o", Name = ownerName, League = "Allflame" },
                Instance = instance,
                PlayerLife = 1000,
                Pools = new(20, 1000, 100, 2, 0),
                Connection = { LockstepClient = false, PlayerSent = true, Session = new(ownerName, ownerWire.Stream, ownerWire.ServerCiphers) },
                LeagueModule = league,
            };
            guest = new Player(layout, 1, 1)
            {
                Character = { Account = "dw-ex-g", Name = guestName, League = "Allflame" },
                Instance = instance,
                PlayerLife = 1000,
                Pools = new(20, 1000, 100, 2, 0),
                Connection = { LockstepClient = false, PlayerSent = true, Session = new(guestName, guestWire.Stream, guestWire.ServerCiphers) },
                LeagueModule = league,
            };
            owner.Clock.Start();
            guest.Clock.Start();
            instance.AddPlayer(owner);
            instance.AddPlayer(guest);
            Program.InGame.TryAdd(owner, 0);
            Program.InGame.TryAdd(guest, 0);

            var board = Activator.CreateInstance(boardType)!;
            boardType.GetProperty("Size")!.SetValue(board, 1);
            boardType.GetProperty("Cells")!.SetValue(board, Array.CreateInstance(cellType, 0));
            boardType.GetProperty("Deck")!.SetValue(board, ((int, int, int, int)?)(200, 200, 320, 320));
            boardType.GetProperty("DeckDefault")!.SetValue(board, ((int, int)?)(260, 260));

            bool? onEndSuccess = null;
            int onEndCount = 0;
            var deckArrivals = new List<string>();
            var bathysphere = Activator.CreateInstance(deviceType)!;
            deviceType.GetProperty("Kind")!.SetValue(bathysphere, Enum.Parse(kindEnum, "Bathysphere"));
            deviceType.GetProperty("Id")!.SetValue(bathysphere, owner.TakeObjectId());
            deviceType.GetProperty("X")!.SetValue(bathysphere, 110);
            deviceType.GetProperty("Y")!.SetValue(bathysphere, 110);
            deviceType.GetProperty("Landed")!.SetValue(bathysphere, 2);
            deviceType.GetField("HatchOpen")!.SetValue(bathysphere, true);

            var run = Activator.CreateInstance(runType)!;
            runType.GetProperty("Voyage")!.SetValue(run, false);
            runType.GetProperty("Board")!.SetValue(run, board);
            runType.GetProperty("Controller")!.SetValue(run, ownerName);
            runType.GetProperty("Level")!.SetValue(run, 20);
            runType.GetProperty("Phase")!.SetValue(run, Enum.Parse(phaseEnum, "Collapsing"));
            runType.GetProperty("Sulphur")!.SetValue(run, 50);
            runType.GetProperty("SulphurCap")!.SetValue(run, 100);
            runType.GetProperty("OnEnd")!.SetValue(run, new Func<IReadOnlyList<Player>, bool, Task>((_, success) => { onEndCount++; onEndSuccess = success; return Task.CompletedTask; }));
            runType.GetProperty("OnDeckArrival")!.SetValue(run, new Func<Player, Task>(p => { deckArrivals.Add(p.Character.Name ?? ""); return Task.CompletedTask; }));
            var devicesList = runType.GetField("Devices")!.GetValue(run)!;
            devicesList.GetType().GetMethod("Add")!.Invoke(devicesList, [bathysphere]);

            var beginMethod = extractionType.GetMethod("BeginBathysphereExtraction", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
            var tickMethod = extractionType.GetMethod("Tick", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
            var failMethod = extractionType.GetMethod("Fail", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
            var takeDueMethod = runType.GetMethod("TakeDue", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;

            // 1) Begin Bathysphere hatch close at t = 10.0: outcome commits immediately and BaseCannotBeDamaged is granted.
            Assert.True(await (Task<bool>)beginMethod.Invoke(null, [ctx, owner, run, bathysphere, 10.0])!);
            Assert.False(await (Task<bool>)beginMethod.Invoke(null, [ctx, guest, run, bathysphere, 10.1])!);
            Assert.True((bool)deviceType.GetField("Closing")!.GetValue(bathysphere)!);
            Assert.Equal(Enum.Parse(phaseEnum, "Ended"), runType.GetProperty("Phase")!.GetValue(run));
            Assert.Equal("success", (string?)runType.GetProperty("Outcome")!.GetValue(run));
            Assert.False((bool)runType.GetProperty("Failed")!.GetValue(run)!);
            Assert.Equal(1, onEndCount);
            Assert.True(onEndSuccess);

            owner.Area.Step(1, 10.0);
            Assert.Equal(1, owner.Area.StatBuff(new EntityId(owner.Id), protectionOwner)?.GetValueOrDefault(Stat.BaseCannotBeDamaged));
            Assert.Equal(1, guest.Area.StatBuff(new EntityId(guest.Id), protectionOwner)?.GetValueOrDefault(Stat.BaseCannotBeDamaged));

            // 2) Death or disconnect during the 1.666s hatch-close hold cannot fail the run.
            bool failedCalled = false;
            guest.PlayerLife = 0;
            await (Task)tickMethod.Invoke(null, [ctx, guest, run, new Func<Player, string, Task>((_, _) => { failedCalled = true; return Task.CompletedTask; })])!;
            Assert.False(failedCalled);
            Assert.False((bool)runType.GetProperty("Failed")!.GetValue(run)!);

            owner.Closed = true; // owner disconnects mid-clip; guest remains in instance
            var failedPlayers = await (Task<IReadOnlyList<Player>>)failMethod.Invoke(null, [ctx, owner, run, "left (disconnect)"])!;
            Assert.Empty(failedPlayers);
            Assert.False((bool)runType.GetProperty("Failed")!.GetValue(run)!);
            Assert.Equal(1, onEndCount);

            // 3) Scheduled ride-up at 10.0 + HatchSeconds completes via the remaining live member and clears protection.
            Assert.Null(takeDueMethod.Invoke(run, [10.0 + hatchSeconds - 0.01]));
            var due = (List<Func<Player, Task>>?)takeDueMethod.Invoke(run, [10.0 + hatchSeconds + 0.01]);
            Assert.NotNull(due);
            foreach (var step in due!) await step(guest);

            owner.Area.Step(2, 12.0);
            Assert.Null(owner.Area.StatBuff(new EntityId(owner.Id), protectionOwner));
            Assert.Null(guest.Area.StatBuff(new EntityId(guest.Id), protectionOwner));
            Assert.Equal([guestName], deckArrivals);
            Assert.True(guest.Character.HasQuestFlag(inPseudoHub));
        }
        finally
        {
            if (owner is not null) { owner.Closed = true; Program.InGame.TryRemove(owner, out _); }
            if (guest is not null) { guest.Closed = true; Program.InGame.TryRemove(guest, out _); }
            deepwaterLifetime.Stop(ex => throw ex);
            GameEventOwners.Release("Deepwater", GameEventOwners.ModuleRank);
        }
    }

    static byte[] Tick()
    {
        byte[] tick = new byte[InstanceProtocol.KnownClientLength(0x1b) ?? throw new InvalidOperationException("0x1b has no fixed length")];
        tick[1] = 0x1b;
        return tick;
    }

    static IModuleContext Context(IModuleLifetime lifetime)
    {
        var context = DispatchProxy.Create<IModuleContext, LoggingContext>();
        ((LoggingContext)(object)context).Lifetime = lifetime;
        return context;
    }

    public class LoggingContext : DispatchProxy
    {
        public IModuleLifetime Lifetime = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_Lifetime" => Lifetime,
            "get_Manifest" => new ModManifest(Lifetime.Id, "0", ModKind.Feature, [], Lifetime.Id + ".dll"),
            "Log" => null,
            _ => throw new NotSupportedException(method.Name),
        };
    }
}
