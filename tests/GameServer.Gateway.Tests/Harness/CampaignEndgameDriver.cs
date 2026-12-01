using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modules.Atlas;
using GameServer.Modules.M_questobjects;
using GameServer.Modules.M_vendors;
using GameServer.Modules.Social;
using static Act1Areas;
using static Act2Areas;
using static Act3Areas;
using static Act4Areas;
using static Act5Areas;
using static Act6Areas;
using static Quests;

namespace GameServer.Gateway.Tests.Harness;

/// <summary>
/// Reusable end-to-end simulation driver for Track 2 (real TCP Auth+Gateway wire client) and Track 3
/// (Acts 1–10 Campaign -> Labyrinth -> Epilogue/Kirac -> Atlas -> Core Gameplay -> 2-Client Co-op).
/// </summary>
internal static class CampaignEndgameDriver
{
    const string Tarkleigh = "Metadata/NPC/Act1/Tarkleigh", Nessa = "Metadata/NPC/Act1/Nessa",
        Bestel = "Metadata/NPC/Act1/Bestel", Fairgraves = "Metadata/NPC/Act1/Fairgraves";
    const string BookA1q6 = "Metadata/Items/QuestItems/SkillBooks/Book-a1q6",
        BookA1q7 = "Metadata/Items/QuestItems/SkillBooks/Book-a1q7",
        BookA1q8 = "Metadata/Items/QuestItems/SkillBooks/Book-a1q8",
        BookA1q9 = "Metadata/Items/QuestItems/SkillBooks/Book-a1q9",
        BookA2q5 = "Metadata/Items/QuestItems/SkillBooks/Book-a2q5",
        BookA3q11 = "Metadata/Items/QuestItems/SkillBooks/Book-a3q11v2",
        BookA3q9 = "Metadata/Items/QuestItems/SkillBooks/Book-a3q9",
        BookA4q6 = "Metadata/Items/QuestItems/Act4/Book-a4q6",
        BookA5q3 = "Metadata/Items/QuestItems/Act5/Book-a5q3",
        BookA5q7 = "Metadata/Items/QuestItems/Act5/Book-a5q7",
        BookA6q3 = "Metadata/Items/QuestItems/Act6/Book-a6q3",
        BookA6q4 = "Metadata/Items/QuestItems/Act6/Book-a6q4",
        BookA6q6 = "Metadata/Items/QuestItems/Act6/Book-a6q6",
        BookA6q7 = "Metadata/Items/QuestItems/Act6/Book-a6q7";
    const string Eramir = "Metadata/NPC/Act2/Eramir", Yeena = "Metadata/NPC/Act2/Yeena",
        Greust = "Metadata/NPC/Act2/Greust", Silk = "Metadata/NPC/Act2/Silk",
        Helena = "Metadata/NPC/Act2/HelenaTown";
    const string Maramoa = "Metadata/NPC/Act3/Maramoa", Clarissa = "Metadata/NPC/Act3/ClarissaTown",
        Grigor = "Metadata/NPC/Act3/Grigor", Hargan = "Metadata/NPC/Act3/Hargan",
        Dialla = "Metadata/NPC/Act3/Dialla", Siosa = "Metadata/NPC/Act3/Siosa",
        FairgravesDocks = "Metadata/NPC/Act3/Fairgraves", DiallaTower = "Metadata/NPC/Act3/DiallaTower";
    const string Oyun = "Metadata/NPC/Act4/Oyun", Tasuni = "Metadata/NPC/Act4/Tasuni";
    const string Lani = "Metadata/NPC/Act5/Lani", Vilenta = "Metadata/NPC/Act5/Vilenta",
        UtulaTown = "Metadata/NPC/Act5/Utula";
    const string Tarkleigh6 = "Metadata/NPC/Act6/Tarkleigh", Bestel6 = "Metadata/NPC/Act6/Bestel",
        Lilly6 = "Metadata/NPC/Act6/Lilly", SinTown6 = "Metadata/NPC/Act6/SinTown";
    const string Eramir7 = "Metadata/NPC/Act7/Eramir", Helena7 = "Metadata/NPC/Act7/Helena",
        Yeena7 = "Metadata/NPC/Act7/YeenaTown", Sin7 = "Metadata/NPC/Act7/SinTown",
        Weylam7 = "Metadata/NPC/Act7/Weylam";
    const string Hargan8 = "Metadata/NPC/Act8/Hargan", Maramoa8 = "Metadata/NPC/Act8/Maramoa",
        Clarissa8 = "Metadata/NPC/Act8/ClarissaTown", Sin8 = "Metadata/NPC/Act8/SinTown";
    const string PetarusVanja9 = "Metadata/NPC/Act9/PetarusVanja", Irasha9 = "Metadata/NPC/Act9/Irasha",
        Sin9 = "Metadata/NPC/Act9/SinTown";
    const string Lani10 = "Metadata/NPC/Act10/Lani", Weylam10 = "Metadata/NPC/Act10/Weylam",
        Lilly10 = "Metadata/NPC/Act10/Lilly";

    static string Book(int act, string quest) => $"Metadata/Items/QuestItems/Act{act}/Book-{quest}";
    static int IndexOf(string npc, int row) => Game.Npcs.TalksOf(Game.Npcs.Find(npc)!).First(t => t.Row == row).Index;

    /// <summary>Stage 1: Real TCP Auth + Gateway handshake, lockstep frames, movement, stash, Pantheon, and clean save/disconnect.</summary>
    internal static async Task RunWireAuthGatewayAndControlsAsync(InProcessServerStack stack)
    {
        await using var client = stack.CreateClient();
        var login = await client.LoginAsync("sim_solo_account", "test-pass-123");
        Assert.Equal(LoginServerSession.ResultOk, login.Result);

        var created = await client.CreateCharacterAsync("SimExileOne", "Standard", "DexDefault");
        Assert.Equal(LoginServerSession.ResultOk, created.Result);

        var assign = await client.PlayAsync("SimExileOne");
        Assert.Equal((ushort)stack.GatewayPort, assign.U16_30);
        Assert.Equal(stack.DefaultStartAreaHash, assign.AreaHash);

        var area = await client.ConnectGatewayAsync(assign);
        Assert.Equal(stack.DefaultStartAreaHash, area.AreaHash);
        Assert.True(client.DecryptedWireBytes > 0);

        await client.EnterAreaAndVerifyFramesAsync();

        var live = stack.LivePlayer("SimExileOne");
        Assert.NotNull(live);
        Assert.True(live.Connection.PlayerSent);

        // Real lockstep movement packets (0x18e -> 0x192 -> 0x195) over encrypted TCP.
        await client.SendLockstepMoveStartAsync(6, 0);
        await client.SendLockstepMoveUpdateAsync(10, 0);
        await client.SendLockstepMoveStopAsync();
        await client.SendBindSkillAsync(2, 0x2909);

        // Stash tab request (0x00c7 -> 0x00c8 TabLoaded).
        await client.SendRequestStashTabAsync(0);
        await stack.WaitForOutgoingAsync("SimExileOne", p => p.Id == InstanceStash.TabLoadedId);

        // Unlock Brine King and choose it over the real Pantheon wire packet (0x01ee).
        live.Character.QuestFlags.Add("a6q1-KilledBoss");
        byte brineWire = PantheonCatalog.Default.Wire("TheBrineKing");
        Assert.NotEqual((byte)0, brineWire);
        await client.SendChoosePantheonAsync(brineWire);

        // Send another tick to confirm the connection stayed healthy and lockstep-framed through all inputs.
        long beforeTick2 = client.DecryptedWireBytes;
        await client.SendTickAsync(2);
        await client.WaitForPongWithValidHncAsync(beforeTick2);

        // Clean exit to character select (0x0153 -> 0x02b4 -> 0x02cd -> 0x0026) and verify save persistence in SQLite.
        await client.ExitToCharacterSelectAsync();
        await live.Connection.Ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await client.DisconnectGatewayAsync();

        var saved = CharacterSaves.Load("SimExileOne");
        Assert.NotNull(saved);
    }

    /// <summary>Stage 2: Full Acts 1–10 Campaign (QuestSimulator) + Multi-Seed Area/Transition Checks + Labyrinth + Epilogue/Kirac + Atlas.</summary>
    internal static async Task RunCampaignEndgameAndLabyrinthAsync(InProcessServerStack stack)
    {
        // 2a. Full Acts 1–10 campaign through QuestSimulator against CharacterStartQuestState presets.
        var s = new QuestSimulator();
        Play(s, Act1);
        PresetHolds(s, "Act1Complete");
        Assert.Equal((2, 2), (s.PassivePoints, s.RefundPoints));
        Assert.Equal(SouthernForest, s.Area);
        Assert.Empty(s.Carried);

        Play(s, Act2);
        PresetHolds(s, "Act2CompleteEramir", "a3q1-RescuedGirl");
        Assert.Equal((5, 4), (s.PassivePoints, s.RefundPoints));
        Assert.Equal(SarnEncampment, s.Area);
        Assert.Empty(s.Carried);

        Play(s, Act3);
        PresetHolds(s, "Act2CompleteEramir");
        PresetHolds(s, "Act3Complete");
        Assert.Equal((7, 6), (s.PassivePoints, s.RefundPoints));
        Assert.Equal("1_4_town", s.Area);
        Assert.Empty(s.Carried);

        Play(s, Act4);
        PresetHolds(s, "Act4Complete");
        Assert.Equal((8, 8), (s.PassivePoints, s.RefundPoints));
        Assert.Equal(SlavePens, s.Area);
        Assert.Empty(s.Carried);

        Play(s, Act5);
        var states = QuestStates.Default;
        string[] act5Quests = ["a5q1b", "a5q2", "a5q3", "a5q4", "a5q5", "a5q6", "a5q7"];
        Assert.Empty(act5Quests.Where(q => !states.Complete(q, s.Has)).Select(q => $"{q}: {states.Current(q, s.Has)?.Text ?? "not started"}"));
        Assert.Equal((10, 10), (s.PassivePoints, s.RefundPoints));
        Assert.True(s.Has("a5q6-CompletedBoss"));
        Assert.Equal(LioneyesWatchAct6, s.Area);
        Assert.Empty(s.Carried);

        Play(s, Act6);
        string[] act6Quests = ["a6q1", "a6q2", "a6q3", "a6q4", "a6q5", "a6q6", "a6q7"];
        Assert.Empty(act6Quests.Where(q => !states.Complete(q, s.Has)).Select(q => $"{q}: {states.Current(q, s.Has)?.Text ?? "not started"}"));
        Assert.Equal((13, 12), (s.PassivePoints, s.RefundPoints));
        Assert.Equal(BridgeEncampment, s.Area);
        Assert.Empty(s.Carried);

        Play(s, Act7);
        Play(s, Act8);
        Assert.Equal([], PresetFlagsOf("E3EndOfAct8", "a7q|a8q").Where(f => !s.Has(f)).ToArray());
        Assert.Equal(Act8Areas.BloodAqueduct, s.Area);

        Play(s, Act9);
        Assert.False(s.Has(EndGameAvailable));
        Assert.Equal(-30, Penalty(s));
        // Before Act 10 Kitava, Epilogue must stay shut.
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Talk(Lilly10, "Set Sail from Oriath"));
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Enter(Act10Areas.KaruiShores, travel: true));

        Play(s, Act10);
        Assert.True(s.Has(EndGameAvailable));
        Assert.Equal(-60, Penalty(s));
        Assert.Equal([], PresetFlagsOf("EpilogueAtlasDemo", "a7q|a8q|a9q|a10q|A11|EndGameAvailable").Where(f => !s.Has(f)).ToArray());
        string[] lateQuests = [.. Enumerable.Range(7, 4).SelectMany(a => states.QuestsOfAct(a)).Where(q => Regex.IsMatch(q, @"^a\d+q")),
            "a10q3a11", "A11q0"];
        Assert.Equal(29, lateQuests.Distinct().Count());
        Assert.Empty(lateQuests.Where(q => !states.Complete(q, s.Has)).Select(q => $"{q}: {states.Current(q, s.Has)?.Text ?? "not started"}"));
        Assert.Equal((24, 20), (s.PassivePoints, s.RefundPoints));
        Assert.Equal(Act10Areas.KaruiShores, s.Area);
        Assert.Empty(s.Carried);

        // Negative gate checks across acts (Brutus, Merveil, Thaumetic Seal, Dominus, Kitava).
        var gate = new QuestSimulator();
        gate.Set(["a1q1-KilledHillock", GlyphQuest.PlacedGlyphs]).Enter("1_1_7_1", travel: true).Enter(UpperPrison);
        Assert.Throws<QuestSimulator.StepFailed>(() => gate.Enter(PrisonersGate));
        gate.Kill(Act1Monsters.Brutus).Enter(PrisonersGate);
        Assert.Throws<QuestSimulator.StepFailed>(() => gate.Enter(WesternForest));

        // 2b. Multi-seed area generation & transition checks (only runs archive-dependent layout build when game-files.zip is present).
        if (File.Exists(Path.Combine("data", "game-files.zip")))
        {
            foreach (string areaId in new[] { "1_1_1", "1_1_2", "1_1_3", "1_2_1", "2_10_4" })
            {
                ushort hash = AreaTransitionCatalog.HashOf(areaId)!.Value;
                foreach (uint seed in new uint[] { 1, 42 })
                {
                    var layout = AreaLayouts.For(hash, seed);
                    Assert.NotNull(layout);
                    Assert.True(layout.GridW > 0 && layout.GridH > 0);
                }
            }
            var chambers = AreaTransitionCatalog.For(AreaTransitionCatalog.HashOf("2_10_4")!.Value, "2_10_4", 1, []);
            var burnt = Assert.Single(chambers, e => e.Transition.SourceType == Act5Objects.InnocenceToDestroyedCourts);
            Assert.Equal(AreaTransitionCatalog.HashOf("2_10_3"), burnt.Transition.DestinationHash16);
        }

        // 2c. Labyrinth: Trials -> Sarn Plaque -> LabyrinthDay layout (when game-files.zip is present) -> Izaro beaten -> Ascendancy Font.
        if (File.Exists(Path.Combine("data", "game-files.zip")))
        {
            var labListing = LabyrinthDay.Listing(20261201, dated: false).ToList();
            Assert.True(labListing.Count >= 40);
        }

        using var labWire = new PartyFollowerTests.Wire();
        var labPlayer = CreateWirePlayer("SimLabRunner", "1_3_town", id: 1, labWire);
        // Grant all 6 Normal Trials and verify Sarn Plaque unlocks the statue + Labyrinth access.
        foreach (var trial in LabyrinthTrials.Trials.Where(t => LabyrinthTrials.Tier(t) == 1))
            labPlayer.Character.QuestFlags.Add(trial.Flag);
        await QuestobjectsRules.UseSarnPlaque(labPlayer);
        Assert.Contains(Act3Objects.StatueOpened, labPlayer.Character.QuestFlags);
        Assert.Contains(Act3Objects.LabyrinthAccess, labPlayer.Character.QuestFlags);

        // Simulate Normal Labyrinth Ascendancy Chamber with Izaro beaten -> Ascendancy Font grants 2 Ascendancy points.
        var chamberPlayer = CreateWirePlayer("SimLabRunner", "1_Labyrinth_boss_3", id: 2, labWire);
        chamberPlayer.Instance.SetState(IzaroFights.Beaten);
        await QuestobjectsRules.UseAscendancyFont(chamberPlayer);
        Assert.Equal(2, chamberPlayer.Character.MainAscendancy.EarnedPoints);

        // 2d. Epilogue (Act 11) -> Karui Shores -> Kirac -> Atlas progression & Map Device.
        var endgamePlayer = CreateWirePlayer("SimAtlasExile", Act11Areas.KaruiShores, id: 3, labWire, account: "sim_atlas_acc");
        endgamePlayer.Character.QuestFlags.Add(EndGameAvailable);
        var atlasData = Program.WorldOf(endgamePlayer).AccountData;
        var firstMap = AtlasProgress.Maps.First();
        Assert.True(AtlasProgress.Complete(atlasData, [firstMap]));
        Assert.True(AtlasProgress.CompleteBonus(atlasData, [firstMap]));
        AtlasModule.ApplyBonusPoints(endgamePlayer, atlasData);
        Assert.True(endgamePlayer.Character.AtlasPassivePoints >= 1);

        var mapArea = new MapDevice.MapArea(firstMap.Hash16, firstMap.Id, firstMap.Name, 1) { Level = 68 };
        var openedRun = MapDevice.Activate(endgamePlayer.Character.Name!, mapArea, new MapMods(new Dictionary<uint, int>()));
        try
        {
            Assert.NotNull(openedRun);
            Assert.Equal(6, openedRun.PortalsLeft);
            Assert.Equal(5, MapDevice.TakePortal(endgamePlayer.Character.Name!, 0, openedRun.Run)?.Left);
        }
        finally
        {
            MapDevice.Close(endgamePlayer.Character.Name!, openedRun.Run);
        }
    }

    /// <summary>Stage 3: Core gameplay loops (gems, linking, Vaal corruption, Orb of Chance real unique roll,
    /// MonsterMods Vacuous/Modelled cleanup, ordinary totem melee targeting, vendor recipes).</summary>
    internal static async Task RunCoreGameplayAndBugFixesAsync()
    {
        var items = Program.Items;
        var rolls = Program.Rolls;
        var uniques = new UniqueCatalog(items, implicitRolls: rolls);
        var rng = new Random(1337);

        // 3a. MonsterModCatalog: Vacuous is empty and Hexproof / SelfWitherDurationPlusPct / ReflectHexesChancePct are Modelled.
        Assert.Empty(MonsterModCatalog.Vacuous);
        Assert.Contains(Stat.Hexproof, MonsterModCatalog.Modelled);
        Assert.Contains(Stat.SelfWitherDurationPlusPct, MonsterModCatalog.Modelled);
        Assert.Contains(Stat.ReflectHexesChancePct, MonsterModCatalog.Modelled);
        var hexproofMod = items.Mods.All.FirstOrDefault(m => m.Domain == MonsterModCatalog.Domain
            && m.Stats.Any(st => st.Id == Stat.Hexproof) && m.GrantedEffects == 0 && m.MonsterOnDeath.Length == 0 && m.BuffTemplate is null);
        if (hexproofMod is not null)
            Assert.Equal(MonsterModCatalog.Support.Full, MonsterModCatalog.SupportOf(hexproofMod));

        // 3b. Orb of Chance: real unique-item roll weighted by world.db unique_items + unique_weights.
        // Wool Shoes (Metadata/Items/Armours/Boots/BootsInt1) has Wanderlust (T5, high weight ~0.94), so deterministic trials roll Unique!
        var woolShoesType = items.Find("Metadata/Items/Armours/Boots/BootsInt1")!;
        var baseBoots = ItemCatalog.Create(woolShoesType) with { ItemLevel = 12, Quality = 10 };
        Item? rolledUnique = null;
        int rareCount = 0, magicCount = 0;
        for (int attempt = 0; attempt < 500; attempt++)
        {
            var chanced = rolls.Chance(baseBoots, new Random(attempt + 1));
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
        Assert.True(rareCount > 0 && magicCount > 0);
        // Flasks remain refused.
        Assert.Null(rolls.Chance(ItemCatalog.Create(items.Find("Metadata/Items/Flasks/FlaskLife1")!) with { ItemLevel = 5 }, rng));

        // 3c. Gem socketing, leveling, linking (Jeweller/Fusing/Chromatic), and Vaal Orb corruption.
        var bodyType = items.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!;
        var body = ItemCatalog.Create(bodyType) with { ItemLevel = 50, Sockets = [new(SocketColour.Red), new(SocketColour.Red)], Links = [1, 1] };
        var linked = CurrencyEffects.Fusing(body, bodyType, rng);
        Assert.NotNull(linked);
        var fireballType = items.FindGem("Fireball")!.Value;
        var gem = ItemCatalog.Create(fireballType.Type) with { GemVariant = fireballType.Variant.Index, GemExperience = 0 };
        var gemMeta = items.Gem(fireballType.Type)!;
        var leveledGem = CurrencyEffects.ApplyFacetorsLens(gem, gemMeta, gemMeta.ExperienceFor(2));
        Assert.NotNull(leveledGem);
        Assert.True(leveledGem.GemExperience >= gemMeta.ExperienceFor(2));
        var vaalResult = VaalCorruption.Apply(items, rolls, uniques, null, null, body, rng);
        Assert.NotNull(vaalResult);
        Assert.True(vaalResult.Corrupted);

        // 3d. Ordinary player totem melee targeting (not Decoy Totem!): hostile melee monster targets a closer living totem.
        var arenaPlayer = new Player(new AreaLayout(1, "sim_totem_arena", 300, 300, 100, 100, (_, _) => true, []), 10, 1)
        {
            Character = { Name = "SimTotemTester", League = "Standard", ClassRow = 0 },
            Instance = new(),
            Connection = { PlayerSent = true },
            PlayerLife = 1000,
            PlayerMana = 500,
        };
        arenaPlayer.Walk.Teleport(100, 100, 0);
        var ordinaryTotem = new TotemState.Totem(0x5001, 0x0103, (112, 100), maxLife: 200, until: 1000, aura: null)
        {
            DecoyRadius = 0, // Explicitly NOT a Decoy Totem!
            BodySize = 2,
        };
        arenaPlayer.Totems.Place(ordinaryTotem, 2, 10);
        var meleeAttack = new MonsterAttack(0x3188, 1.0, 8, DamagePacket.Of(DamageType.Physical, 50, 50));
        var enemy = new SpawnedMonster("zombie", new(118, 100, 8), 100, 2, 100)
        {
            Attack = meleeAttack,
            Hostile = true,
            Target = arenaPlayer,
        };
        arenaPlayer.Area.Monsters[0x6001] = enemy;
        var plan = Game.PlanMonsterAi(arenaPlayer, new MonsterAiCadence(), now: 10);
        Assert.Empty(plan.DecoySwings);
        var ordinarySwing = Assert.Single(plan.Swings);
        Assert.Same(enemy, ordinarySwing.Monster);
        // Verify TotemTakeHitLocked damages the ordinary totem without touching player life.
        Game.RecomputePoolsAndSpeed(arenaPlayer);
        uint lifeBefore = arenaPlayer.PlayerLife;
        Assert.True(Game.DecoyTakeHitLocked(arenaPlayer, ordinaryTotem, enemy, meleeAttack, 10, 1));
        Assert.True(ordinaryTotem.Life < ordinaryTotem.MaxLife);
        Assert.Equal(lifeBefore, arenaPlayer.PlayerLife);

        // 3e. Vendor RGB chromatic recipe + real flask activation via Game.UseFlask.
        var rgbBody = ItemCatalog.Create(bodyType) with
        {
            ItemLevel = 20,
            Sockets = [new(SocketColour.Red), new(SocketColour.Green), new(SocketColour.Blue)],
            Links = [3],
        };
        var recipeQuote = VendorsRules.VendorSales.Evaluate([new InventoryItem(1, 0, 0, rgbBody)], rng);
        Assert.Contains(recipeQuote.Rewards, r => items.ByHash(r.TypeHash)?.Id == "Metadata/Items/Currency/CurrencyRerollSocketColours");

        using var flaskWire = new PartyFollowerTests.Wire();
        var flaskPlayer = CreateWirePlayer("SimFlaskExile", "1_1_1", id: 11, flaskWire);
        var graniteType = items.Find("Granite Flask")!;
        var graniteUtility = items.UtilityFlaskOf(graniteType)!;
        var flaskInv = Game.ItemsOf(flaskPlayer);
        foreach (var existing in flaskInv.Items(PlayerInventories.Flask).ToArray())
            flaskInv.Remove(PlayerInventories.Flask, existing.Id);
        flaskInv.Add(PlayerInventories.Flask, 0, 0, ItemCatalog.Create(graniteType) with { Charges = graniteUtility.MaxCharges });
        Game.RecomputePoolsAndSpeed(flaskPlayer);
        await Game.UseFlask(flaskPlayer, 0);
        var afterFlask = Assert.Single(flaskInv.Items(PlayerInventories.Flask));
        Assert.True(afterFlask.Item.Charges < graniteUtility.MaxCharges);
    }

    static Player CreateWirePlayer(string name, string areaId, uint id, PartyFollowerTests.Wire wire, string account = "sim_acc")
    {
        ushort hash = AreaTransitionCatalog.HashOf(areaId) ?? 1;
        return new Player(new AreaLayout(hash, areaId, 200, 200, 100, 100, (_, _) => true, []), id, 1)
        {
            Character = { Name = name, Account = account, League = "Standard", ClassRow = 0 },
            Instance = new(),
            Connection =
            {
                LockstepClient = false,
                PlayerSent = true,
                Session = new(name, wire.Stream, wire.Ciphers),
            },
            PlayerLife = 500,
            PlayerMana = 200,
        };
    }

    /// <summary>Stage 4: Real 2-client TCP co-op on the same InProcessServerStack + shared town AreaFrames + real PartyInvite/Accept wire packets.</summary>
    internal static async Task RunTwoClientCoopAsync(InProcessServerStack stack)
    {
        await using var c1 = stack.CreateClient();
        await using var c2 = stack.CreateClient();

        Assert.Equal(LoginServerSession.ResultOk, (await c1.LoginAsync("sim_coop_1", "coop-pass-1")).Result);
        Assert.Equal(LoginServerSession.ResultOk, (await c2.LoginAsync("sim_coop_2", "coop-pass-2")).Result);

        Assert.Equal(LoginServerSession.ResultOk, (await c1.CreateCharacterAsync("CoopLeader", "Standard", "DexDefault")).Result);
        Assert.Equal(LoginServerSession.ResultOk, (await c2.CreateCharacterAsync("CoopMember", "Standard", "IntDefault")).Result);

        var assign1 = await c1.PlayAsync("CoopLeader");
        var assign2 = await c2.PlayAsync("CoopMember");

        var area1 = await c1.ConnectGatewayAsync(assign1);
        var area2 = await c2.ConnectGatewayAsync(assign2);
        // Both characters enter the same town instance!
        Assert.Equal(area1.InstanceId, area2.InstanceId);
        Assert.Equal(area1.AreaHash, area2.AreaHash);

        await c1.EnterAreaAndVerifyFramesAsync();
        await c2.EnterAreaAndVerifyFramesAsync();

        var p1 = stack.LivePlayer("CoopLeader")!;
        var p2 = stack.LivePlayer("CoopMember")!;
        Assert.Same(p1.Instance, p2.Instance);
        Assert.Equal(2, p1.Frames.Players().Length);

        // Real encrypted C->S 0x0093 PartyInvite over TCP from CoopLeader -> CoopMember.
        await c1.SendPartyInviteAsync("CoopMember");
        // InviteHuman sends S->C PartyInfo (invite notification) to CoopMember, then CoopMember sends C->S 0x0095 PartyAccept!
        await stack.WaitForOutgoingAsync("CoopMember", p => p.Id == InstanceSocial.PartyInfoId);
        uint partyId = PartyRoster.PartyOf(p1);
        Assert.NotEqual(0u, partyId);

        stack.ClearOutgoing("CoopLeader");
        stack.ClearOutgoing("CoopMember");
        await c2.SendPartyAcceptAsync(partyId);
        await stack.WaitForOutgoingAsync("CoopLeader", p => p.Id == InstanceSocial.PartyInfoId);
        await stack.WaitForOutgoingAsync("CoopMember", p => p.Id == InstanceSocial.PartyInfoId);
        Assert.Equal(partyId, PartyRoster.PartyOf(p2));

        // Clean disconnect for both clients and verify both saves persisted.
        await Task.WhenAll(c1.ExitToCharacterSelectAsync(), c2.ExitToCharacterSelectAsync());
        await Task.WhenAll(p1.Connection.Ended.Task, p2.Connection.Ended.Task).WaitAsync(TimeSpan.FromSeconds(10));
        await c1.DisconnectGatewayAsync();
        await c2.DisconnectGatewayAsync();

        Assert.NotNull(CharacterSaves.Load("CoopLeader"));
        Assert.NotNull(CharacterSaves.Load("CoopMember"));
    }

    // ---- Acts 1–10 QuestSimulator walkthrough ----

    static void Play(QuestSimulator s, Action<QuestSimulator> act)
    {
        try { act(s); }
        catch (QuestSimulator.StepFailed e) { Assert.Fail($"{e.Message}\nafter: {string.Join(" ", s.Log.TakeLast(12))}"); }
    }

    static void PresetHolds(QuestSimulator s, string presetId, params string[] later)
    {
        var states = QuestStates.Default;
        var preset = states.FindPreset(presetId)!;
        Assert.Equal([], preset.Flags.Where(f => !s.Has(f) && !later.Contains(f)).ToArray());
        Assert.Empty(preset.Quests.Where(q => states.Of(q).Count > 0 && !states.Complete(q, s.Has))
            .Select(q => $"{presetId} {q}: {states.Current(q, s.Has)?.Text ?? "not started"}"));
    }

    static IEnumerable<string> PresetFlagsOf(string presetId, string prefixes) =>
        QuestStates.Default.FindPreset(presetId)!.Flags.Where(f => Regex.IsMatch(f, $"^({prefixes})")
            && f is not ("a7q1-SeenBlockage" or "a7q2-MapClue2" or "a7q4-QuestRewardTaken" or "a7q7-DeliveryClue"));

    static int Penalty(QuestSimulator s)
    {
        var conn = new Player(new AreaLayout(0x1234, "2_10_town", 200, 200, 70, 70, null, []), 1, 1);
        conn.Character.QuestFlags.UnionWith(s.Flags);
        conn.Character.UnearnedQuestFlags.UnionWith(s.Unearned);
        return Game.ResistancePenalty(conn);
    }

    static void Act1(QuestSimulator s)
    {
        s.Enter(Strand).See(Act1Monsters.Hillock).Kill(Act1Monsters.Hillock).Enter(LioneyesWatch)
            .Talk(Tarkleigh, "Introduction").Reward(Tarkleigh, "Hillock Reward");
        s.Talk(Nessa, "Lioneye's Watch").Talk(Bestel, "The Medicine Chest")
            .Enter(Coast).Enter(TidalIsland).Kill(Act1Monsters.Hailrake).PickUp(Act1Items.MedicineChest)
            .Enter(LioneyesWatch, travel: true).Talk(Nessa, "The Medicine Chest")
            .Reward(Nessa, "Medicine Chest Reward 2").Reward(Nessa, "Medicine Chest Reward");
        s.Enter(Coast, travel: true).Enter(MudFlats).Talk(Tarkleigh, "Rhoas");
        foreach (string glyph in GlyphQuest.Glyphs) s.PickUp(glyph, given: true);
        s.Use(GlyphQuest.Wall).Enter(SubmergedPassage).Enter(LioneyesWatch, travel: true)
            .Reward(Tarkleigh, "Glyph Reward 2").Reward(Tarkleigh, "Glyph Reward");
        s.Talk(Tarkleigh, "The Fetid Pool").Enter(MudFlats, travel: true).Enter(FetidPool)
            .See(Act1Monsters.BoneRhoa).See(Act1Monsters.Kadavrus).Kill(Act1Monsters.Kadavrus).Clear()
            .Enter(LioneyesWatch, travel: true).Talk(Tarkleigh, "The Necromancer").Reward(Tarkleigh, "Necromancer Reward").UseItem(BookA1q8);
        s.Talk(Tarkleigh, "Dweller of the Deep").Enter(SubmergedPassage, travel: true).Enter(FloodedDepths)
            .See(Act1Monsters.Dweller).Kill(Act1Monsters.Dweller)
            .Enter(LioneyesWatch, travel: true).Talk(Tarkleigh, "Dweller of the Deep").Reward(Tarkleigh, "Dweller Reward").UseItem(BookA1q7);
        s.Enter(SubmergedPassage, travel: true).Enter("1_1_5").Enter("1_1_6").Enter("1_1_7_1")
            .Enter(LioneyesWatch, travel: true).Talk(Tarkleigh, "Brutus").Talk(Nessa, "Brutus").Reward(Nessa, "Prison Reward")
            .Talk(Tarkleigh, "Reaching the Forest")
            .Enter("1_1_7_1", travel: true).Enter(UpperPrison).Near("Metadata/NPC/Act1/PietyPrison")
            .See(Act1Monsters.Brutus).Kill(Act1Monsters.Brutus).Enter(PrisonersGate)
            .Near("Metadata/NPC/Act1/PietyBlockage")
            .Enter(LioneyesWatch, travel: true).Talk(Tarkleigh, "Brutus").Reward(Tarkleigh, "Brutus Reward");
        s.Enter(PrisonersGate, travel: true).Enter(ShipGraveyard).Talk(Fairgraves, "Introduction").Talk(Fairgraves, "Marooned")
            .Enter(ShipGraveyardCave).OpenChest("Metadata/Chests/QuestChests/Fairgraves/AllFlameSlaveGirl").PickUp(Act1Items.Allflame)
            .Enter(ShipGraveyard).Talk(Fairgraves, "Thank You").Kill(Act1Monsters.Fairgraves)
            .Enter(LioneyesWatch, travel: true).Talk(Bestel, "Captain Fairgraves").Reward(Bestel, "Fairgraves Reward").UseItem(BookA1q6);
        s.Talk(Nessa, "Merveil").Enter(ShipGraveyard, travel: true).Enter("1_1_11_1")
            .Enter(LioneyesWatch, travel: true).Talk(Nessa, "Merveil's Lair").Reward(Nessa, "Merveil Reward")
            .Enter("1_1_11_1", travel: true).Enter(CavernOfAnger)
            .See(Act1Monsters.Merveil).Kill(Act1Monsters.Merveil).Kill(Act1Monsters.MerveilTwisted).Enter(SouthernForest);
    }

    static void Act2(QuestSimulator s)
    {
        s.Enter(ForestEncampment, travel: true).Talk(Silk, "Blocked Passage")
            .Enter(WesternForest, travel: true).See(Act2Monsters.Arteri).Kill(Act2Monsters.Arteri).PickUp(Act2Items.ThaumeticEmblem)
            .Use(Act2Objects.ThaumeticSeal).Enter(PrisonersGate)
            .Enter(LioneyesWatch, travel: true).Talk(Bestel, "Inspirational Poem").Reward(Bestel, "Road Reward").UseItem(BookA1q9);
        s.Enter(ForestEncampment, travel: true).Talk(Yeena, "The Great White Beast")
            .Enter(OldFields, travel: true).Enter(Den).See(Act2Monsters.GreatWhiteBeast).Kill(Act2Monsters.GreatWhiteBeast)
            .Enter(ForestEncampment, travel: true).Talk(Yeena, "The Great White Beast").Reward(Yeena, "Great White Beast Reward");
        s.Enter("1_2_6_1", travel: true).Enter(ChamberOfSins2).Near(Act2Objects.HelenaSins).Near(Act2Objects.PietySins)
            .Kill(Act2Monsters.Fidelitas).Talk(Act2Objects.HelenaSins, "Rescued").OpenChest(Act2Objects.StrangeDevice).PickUp(Act2Items.BalefulGem)
            .Enter(ForestEncampment, travel: true).Talk(Helena, "Rescued").Talk(Greust, "Helena").Reward(Greust, "Blackguard Reward");
        s.Talk(Helena, "Maligaro's Spike").Talk(Silk, "Maligaro's Spike")
            .Enter(WeaversChambers, travel: true).See(Act2Monsters.Weaver).Kill(Act2Monsters.Weaver).PickUp(Act2Items.MaligarosSpike)
            .Enter(ForestEncampment, travel: true).Talk(Silk, "Maligaro's Spike").Reward(Silk, "Maligaro's Spike Reward");
        s.Talk(Yeena, "The Fellshrine Hand").Enter(CryptLevel2, travel: true).OpenChest(Act2Objects.GoldenHandAltar).PickUp(Act2Items.GoldenHand)
            .Enter(ForestEncampment, travel: true).Talk(Yeena, "The Fellshrine Hand").Reward(Yeena, "Fellshrine Reward").UseItem(BookA2q5);
        s.Talk(Helena, "Lorrata").Enter(Wetlands, travel: true).Near(Act2Objects.PoisonTree).Use(Act2Objects.PoisonTree).Enter(VaalRuins);
        s.Enter(ForestEncampment, travel: true).Talk(Eramir, "The Bandit Scourge");
        foreach (var bandit in BanditChoices.All)
            s.Enter(bandit.Area, travel: true).Kill(bandit.Variety).PickUp(BanditChoices.AmuletId(bandit));
        s.Enter(ForestEncampment, travel: true).Talk(Eramir, "Bandit Lords").Talk(Eramir, "Bandit Amulets").Talk(Eramir, "Bandit Amulets")
            .Reward(Eramir, "Take the Apex");
        s.Enter(VaalRuins, travel: true).Use(Act2Objects.AncientSeal).Enter(NorthernForest)
            .Enter(ForestEncampment, travel: true).Talk(Yeena, "The Darkness").Talk(Eramir, "Yeena's Vision")
            .Enter(Caverns, travel: true).Near(Act2Objects.ApexDoor).Use(Act2Objects.ApexDoor).Enter(AncientPyramid).Near(Act2Objects.DarkAltar).Use(Act2Objects.DarkAltar)
            .See(Act2Monsters.VaalOversoul).Kill(Act2Monsters.VaalOversoul);
        // VaalOversoul.Fight opens the City of Sarn exit via instance:VaalOversoulDefeated after the 20 s death animation.
        Assert.True(s.Has("a2q8-KilledShadowMonster") && s.Has("FinishedVaalOversoulQuest"));
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Enter(CityOfSarn));
        s.Set([VaalOversoul.Defeated]).Enter(CityOfSarn).Enter(SarnEncampment);
    }

    static void Act3(QuestSimulator s)
    {
        s.Enter(SarnEncampment, travel: true).Talk(Maramoa, "Clarissa")
            .Enter(CityOfSarn, travel: true).Near(Act3Objects.ClarissaSlums).Kill(Act3Monsters.GuardCaptain).Talk(Act3Objects.ClarissaSlums, "Tolman")
            .Enter(Slums, travel: true).Enter(Crematorium).See(Act3Monsters.PietyEscape).Kill(Act3Monsters.PietyEscape).OpenChest(Act3Objects.TolmanChair).PickUp(Act3Items.TolmansBracelet)
            .Enter(SarnEncampment, travel: true).Talk(Clarissa, "Tolman").Talk(Maramoa, "Clarissa").Reward(Maramoa, "Clarissa Reward")
            .Talk(Clarissa, "Tolman").Reward(Clarissa, "Take Sewer Keys")
            .Enter(Slums, travel: true).Near(Act3Objects.SewerGrating).Use(Act3Objects.SewerGrating).Enter(Sewers);
        s.Enter(SarnEncampment, travel: true).Talk(Hargan, "Introduction").Talk(Hargan, "Victario").Enter(Sewers, travel: true);
        for (int i = 0; i < 3; i++) s.OpenChest(Act3Objects.Stashes[i]).PickUp(Act3Items.Busts[i]);
        s.Enter(SarnEncampment, travel: true).Talk(Hargan, "Victario's Holdfasts").Reward(Hargan, "Platinum Bust Reward").UseItem(BookA3q11);
        s.Talk(Grigor, "The Gemling Queen").Enter(Battlefront, travel: true).OpenChest(Act3Objects.RibbonSpoolChest).PickUp(Act3Items.RibbonSpool)
            .Enter(SolarisTemple2, travel: true).Talk(Dialla, "Introduction").Talk(Dialla, "The Ribbon Spool").Reward(Dialla, "Ribbon Spool Reward");
        s.Talk(Dialla, "The Sewers").Talk(Dialla, "Thaumetic Sulphite")
            .Enter(Docks, travel: true).OpenChest(Act3Objects.SulphiteChest).PickUp(Act3Items.ThaumeticSulphite)
            .Enter(SolarisTemple2, travel: true).Talk(Dialla, "Thaumetic Sulphite").Talk(Dialla, "Infernal Talc").Reward(Dialla, "Take Infernal Talc")
            .Enter(Sewers, travel: true).Near(Act3Objects.BioWall).Use(Act3Objects.BioWall).Enter(EbonyBarracks);
        s.Enter(Marketplace, travel: true).OpenChest(Act3Objects.DecanterChest).PickUp(Act3Items.Decanter)
            .Enter(ImperialGardens, travel: true).OpenChest(Act3Objects.PlumTree).PickUp(Act3Items.Plum)
            .Enter(Docks, travel: true).Talk(FairgravesDocks, "Introduction");
        for (int talks = 0; !s.Has("a3q13-DeliveredItems"); talks++)
        {
            Assert.True(talks < 3, "Fairgraves' \"A Swig of Hope\" did not deliver the plum and the decanter");
            s.Talk(FairgravesDocks, "A Swig of Hope");
        }
        s.Reward(FairgravesDocks, "Swig of Hope Reward");
        s.Enter(SarnEncampment, travel: true).Talk(Maramoa, "General Gravicius").Enter(Battlefront, travel: true).Near(Act3Objects.BridgeBarrier)
            .Enter(EbonyBarracks, travel: true).See(Act3Monsters.Gravicius).Kill(Act3Monsters.Gravicius)
            .Enter(SarnEncampment, travel: true).Talk(Maramoa, "General Gravicius").Reward(Maramoa, "Gravicius Reward");
        s.Talk(Grigor, "Piety").Enter(LunarisTemple2, travel: true).See(Act3Monsters.Piety).Kill(Act3Monsters.Piety).PickUp(Act3Items.TowerKey)
            .Enter(SarnEncampment, travel: true).Talk(Grigor, "Piety").Reward(Grigor, "Piety Reward").UseItem(BookA3q9);
        s.Enter(Library, travel: true).Talk(Siosa, "Introduction").Talk(Siosa, "Four Golden Pages")
            .Use(Act3Objects.LooseCandle).Enter(Archives);
        for (int i = 0; i < 4; i++) s.OpenChest(Act3Objects.BookStands[i]).PickUp(Act3Items.GoldenPages[i]);
        s.Enter(Library).Talk(Siosa, "Four Golden Pages").Talk(Siosa, "Four Golden Pages").Reward(Siosa, "Golden Pages Reward");
        s.Enter(ImperialGardens, travel: true).Use(Act3Objects.EpicDoorLock).Enter(SceptreOfGod).Enter(UpperSceptreOfGod)
            .See(Act3Monsters.Dominus).Kill(Act3Monsters.Dominus).Kill(Act3Monsters.DominusAscendant)
            .Talk(DiallaTower, "Dominus").Talk(DiallaTower, "Highgate").Enter(Aqueduct).Enter("1_4_town");
    }

    static void Act4(QuestSimulator s)
    {
        s.Enter(Aqueduct, travel: true).Enter(Highgate).Talk(Act4Npcs.DiallaTown, "Oyun")
            .Talk(Oyun, "Introduction").Talk(Oyun, "The Red Banner")
            .Enter(DriedLake, travel: true).See(Act4Monsters.Voll).Kill(Act4Monsters.Voll).PickUp(Act4Items.RedBanner)
            .Enter(Highgate, travel: true).Use(Act4Objects.Seal).Talk(Oyun, "The Red Banner").Reward(Oyun, "Red Banner Reward");
        s.Talk(Tasuni, "Deshret").Enter(Mines1).Enter(Mines2).Near(Act4Objects.DeshretSpirit).Use(Act4Objects.DeshretSpirit)
            .Enter(Highgate, travel: true).Talk(Tasuni, "Deshret").Reward(Tasuni, "Deshret Reward").UseItem(BookA4q6);
        s.Talk(Act4Npcs.DiallaTown, "Malachai").Enter(CrystalVeins, travel: true).Near(Act4Npcs.DiallaRapture)
            .Talk(Act4Npcs.DiallaRapture, "The Rapture", 0)
            .Enter(KaomsStronghold, travel: true).See(Act4Monsters.Kaom).Kill(Act4Monsters.Kaom).PickUp(Act4Items.KaomGem)
            .Enter(CrystalVeins, travel: true).Talk(Act4Npcs.DiallaRapture, "The Eye of Fury");
        s.Enter(GrandArena, travel: true).See(Act4Monsters.Daresso).Kill(Act4Monsters.Daresso).PickUp(Act4Items.DaressoGem)
            .Enter(CrystalVeins, travel: true).Talk(Act4Npcs.DiallaRapture, "The Eye of Desire");
        s.Talk(Act4Npcs.DiallaRapture, "The Rapture", 8).Talk(Act4Npcs.DiallaRapture, "The Rapture", 9)
            .Enter(Belly1).Enter(Belly2).See(Act4Monsters.PietyBeast).Kill(Act4Monsters.PietyBeast)
            .Talk(Act4Npcs.PietyBelly, "Nightmare").Talk(Act4Npcs.PietyBelly, "Malachai")
            .Enter(Harvest).Kill(Act4Monsters.Doedre).PickUp(Act4Items.Lungs).Kill(Act4Monsters.Maligaro).PickUp(Act4Items.Heart)
            .Kill(Act4Monsters.Shavronne).PickUp(Act4Items.Entrails)
            .Talk(Act4Npcs.PietyHarvest, "Malachai's Organs", 1).Talk(Act4Npcs.PietyHarvest, "Malachai's Organs", 4);
        s.See(Act4Monsters.Malachai).Kill(Act4Monsters.Malachai).Kill(Act4Monsters.Malachai2)
            .Enter(Highgate, travel: true).Talk(Tasuni, "Malachai", 23).Talk(Act4Npcs.DiallaTownWithered, "Malachai", 4)
            .Talk(Act4Npcs.DiallaTownWithered, "The Rapture Device").Reward(Act4Npcs.DiallaTownWithered, "Rapture Reward");
        s.Enter(Ascent).Near(Act4Objects.ResonatorLever).Use(Act4Objects.ResonatorLever).Enter(SlavePens);
    }

    static void Act5(QuestSimulator s)
    {
        s.See(Act5Monsters.Krow).Kill(Act5Monsters.Krow).Enter(OverseersTower).Talk(Lani, "Overseer Krow").Reward(Lani, "Overseer Reward");
        s.Talk(Vilenta, "Miasmeter").Talk(UtulaTown, "Introduction").Talk(UtulaTown, "Justicar Casticus")
            .Enter(Act5Areas.ControlBlocks, travel: true).OpenChest(Act5Objects.SupplyChest).PickUp(Act5Items.Miasmeter)
            .See(Act5Monsters.Casticus).Kill(Act5Monsters.Casticus).PickUp(Act5Items.EyesOfZeal)
            .Enter(OverseersTower, travel: true).Talk(Vilenta, "Miasmeter").Reward(Vilenta, "Miasmeter Reward")
            .UseItem(BookA5q3).Talk(Lani, "Justicar Casticus").Reward(Lani, "Casticus Reward");
        s.Enter(OriathSquare, travel: true).Use(Act5Objects.TemplarCourtsDoor).Enter(TemplarCourts).Enter(ChamberOfInnocence)
            .See(Act5Monsters.Avarius).Kill(Act5Monsters.Avarius).See(Act5Monsters.Innocence).Kill(Act5Monsters.Innocence)
            .Talk(Act5Npcs.SinInnocence, "Kitava")
            .Enter(OverseersTower, travel: true).Talk(Lani, "High Templar Avarius").Reward(Lani, "Avarius Reward");
        s.Enter(ChamberOfInnocence, travel: true).Talk(Act5Npcs.BannonInnocence, "Rescue")
            .Enter(OverseersTower, travel: true).Talk(Act5Npcs.BannonTown, "Introduction").Talk(Act5Npcs.BannonTown, "Utula")
            .Enter(RuinedSquare, travel: true).See(Act5Monsters.Utula).Kill(Act5Monsters.Utula)
            .Enter(OverseersTower, travel: true).Talk(Act5Npcs.BannonTown, "Utula").Reward(Act5Npcs.BannonTown, "Utula Reward");
        s.Talk(Lani, "Kitava's Torments").Enter(Act5Areas.Reliquary, travel: true)
            .OpenChest(Act5Objects.RelicCases[0]).PickUp(Act5Items.TukohamasTooth)
            .OpenChest(Act5Objects.RelicCases[1]).PickUp(Act5Items.HinekorasHair)
            .OpenChest(Act5Objects.RelicCases[2]).PickUp(Act5Items.ValakosJaw)
            .Enter(OverseersTower, travel: true).Talk(Lani, "Kitava's Torments").Reward(Lani, "Torments Reward").UseItem(BookA5q7);
        s.Enter(TorchedCourts, travel: true).Enter(RuinedSquare, travel: true).Enter(Act5Areas.Ossuary)
            .OpenChest(Act5Objects.PurityBox).PickUp(Act5Items.SignOfPurity)
            .Enter(Act5Areas.CathedralRooftop, travel: true).Use(Act5Objects.ArenaSocket)
            .See(Act5Monsters.Kitava).Kill(Act5Monsters.Kitava)
            .Talk(Act5Npcs.SinKitava, "Kitava").Talk(Act5Npcs.Lilly, "Sail to Wraeclast").Enter(LioneyesWatchAct6, travel: true);
    }

    static void Act6(QuestSimulator s)
    {
        s.Talk(Tarkleigh6, "Introduction").Talk(Tarkleigh6, "Nessa").Talk(SinTown6, "Shavronne of Umbra");
        s.Talk(Lilly6, "Introduction").Talk(Lilly6, "The Twilight Strand").Enter(TwilightStrandAct6).Clear()
            .Enter(LioneyesWatchAct6, travel: true).Talk(Lilly6, "The Twilight Strand").Reward(Lilly6, "Twilight Strand Reward")
            .UseItem(BookA6q4);
        s.Talk(Bestel6, "Bestel's Epic").Enter(CoastAct6, travel: true).Enter(TidalIslandAct6)
            .OpenChest(Act6Objects.BestelChest).PickUp(Act6Items.BestelsManuscript)
            .Enter(LioneyesWatchAct6, travel: true).Talk(Bestel6, "Bestel's Epic").Reward(Bestel6, "Bestel's Epic Reward");
        s.Enter(MudFlatsAct6, travel: true).Near(Act6Npcs.NessaMudFlats).Near(Act6Objects.MudFlatsKaruiDoor)
            .Enter(LioneyesWatchAct6, travel: true).Talk(Tarkleigh6, "The Karui Fortress")
            .Enter(MudFlatsAct6, travel: true).Kill(Act6Monsters.DishonouredQueen).PickUp(Act6Items.EyeOfConquest)
            .Use(Act6Objects.MudFlatsKaruiDoor).Enter(KaruiFortress).Near(Act6Objects.FortressKaruiDoor)
            .See(Act6Monsters.Tukohama).Kill(Act6Monsters.Tukohama).Talk(Act6Npcs.SinTukohama, "Tukohama")
            .Enter(LioneyesWatchAct6, travel: true).Talk(Tarkleigh6, "Tukohama").Reward(Tarkleigh6, "Tukohama Reward").UseItem(BookA6q3);
        s.Enter(Ridge, travel: true).Enter(LowerPrisonAct6).Enter(ShavronnesTower).See(Act6Monsters.Shavronne).Kill(Act6Monsters.Brutus)
            .Kill(Act6Monsters.Shavronne).Talk(Act6Npcs.SinShavronne, "Shavronne")
            .Enter(LioneyesWatchAct6, travel: true).Talk(Tarkleigh6, "Shavronne of Umbra").Reward(Tarkleigh6, "Shavronne Reward");
        s.Talk(Bestel6, "Abberath").Enter(PrisonersGateAct6, travel: true).Near(Act6Npcs.NessaPrisonersGate)
            .See(Act6Monsters.Abberath).Kill(Act6Monsters.Abberath).Kill(Act6Monsters.Abberath2).Talk(Act6Npcs.SinAbberath, "Abberath")
            .Enter(LioneyesWatchAct6, travel: true).Talk(Bestel6, "Abberath").Reward(Bestel6, "Abberath Reward").UseItem(BookA6q7);
        s.Talk(Tarkleigh6, "The Puppet Mistress").Enter(WetlandsAct6, travel: true).See(Act6Monsters.Ryslatha).Kill(Act6Monsters.Ryslatha)
            .Talk(Act6Npcs.SinRyslatha, "Ryslatha")
            .Enter(LioneyesWatchAct6, travel: true).Talk(Tarkleigh6, "The Puppet Mistress").Reward(Tarkleigh6, "Puppet Mistress Reward")
            .UseItem(BookA6q6);
        s.Enter(CavernOfAngerAct6, travel: true).Near(Act6Npcs.NessaMerveilsCaverns)
            .OpenChest(Act6Objects.BlackFlagChest).PickUp(Act6Items.BlackFlag)
            .Enter(Beacon, travel: true).Near(Act6Objects.BeaconCamera);
        // Pushing both fuel carts (Rules.Beacon.cs TickBeacon) sets a6q1-RefueledBeacon before the Ignition Switch can be pulled.
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Use(Act6Objects.BeaconLever));
        s.Set(["a6q1-RefueledBeacon"]).Use(Act6Objects.BeaconLever).Use(Act6Objects.BeaconStatue)
            .Talk(Act6Npcs.WeylamBeacon, "Introduction").Talk(Act6Npcs.WeylamBeacon, "Sail to the Brine King's Reef")
            .Enter(BrineKingsReef, travel: true).See(Act6Monsters.BrineKing).Kill(Act6Monsters.BrineKing)
            .Talk(Act6Npcs.SinBrineKing, "The Brine King").Talk(Act6Npcs.WeylamReef2, "Sail to the Bridge Encampment")
            .Enter(BridgeEncampment, travel: true);
    }

    static void Act7(QuestSimulator s)
    {
        s.Talk(Weylam7, "The Broken Bridge").Talk(Weylam7, "The Silver Locket")
            .Enter(Act7Areas.BrokenBridge, travel: true).OpenChest(Act7Objects.LocketChest).PickUp(Act7Items.SilverLocket)
            .Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Weylam7, "The Silver Locket").Reward(Weylam7, "Silver Locket Reward");
        s.Talk(Sin7, "Inquisitor Maligaro").Talk(Helena7, "Maligaro")
            .Enter(Act7Areas.Crypt, travel: true).OpenChest(Act7Objects.MaligaroMapChest).PickUp(Act7Items.MaligaroMap)
            .Enter(Act7Areas.SinsLevel1, travel: true).Talk(Act7Objects.SilkSins, "Black Venom").Use(Act7Objects.Orrery);
        // Portals module activates Maligaro's Map inside the Reverie Device (MapDeviceUi), consuming the map and setting a7q2-DeliveredItem.
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Enter(Act7Areas.MaligarosSanctum));
        Assert.True(s.Take(Act7Items.MaligaroMap));
        s.Set(["a7q2-DeliveredItem"])
            .Enter(Act7Areas.MaligarosSanctum).See(Act7Monsters.Maligaro)
            .Kill(Act7Monsters.BlackDeath).PickUp(Act7Items.BlackVenom).Kill(Act7Monsters.Maligaro).Talk(Act7Objects.SinMaligaro, "Maligaro")
            .Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Helena7, "Maligaro").Reward(Helena7, "Maligaro Reward");
        s.Enter(Act7Areas.SinsLevel1, travel: true).Talk(Act7Objects.SilkSins, "Black Venom").Reward(Act7Objects.SilkSins, "Black Death Reward")
            .Near(Act7Objects.SinsBarrier).Enter(Act7Areas.SinsLevel2).Use(Act7Objects.PassageCover).Enter(Act7Areas.Den);
        s.Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Eramir7, "Greust")
            .Enter(Act7Areas.AshenFields, travel: true).See(Act7Monsters.Greust).Kill(Act7Monsters.Greust).Talk(Act7Objects.SinRalakesh, "Ralakesh")
            .Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Eramir7, "Ralakesh").Reward(Eramir7, "Ralakesh Reward").UseItem(Book(7, "a7q1"));
        s.Talk(Helena7, "Greust's Necklace").Reward(Helena7, "Take Greust's Necklace")
            .Enter(Act7Areas.NorthernForest, travel: true).Near(Act7Objects.GreustShrine).Use(Act7Objects.GreustShrine)
            .Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Helena7, "Greust's Necklace").Reward(Helena7, "Greust's Necklace Reward");
        s.Talk(Sin7, "Gruthkul").Enter(Act7Areas.DreadThicket, travel: true).See(Act7Monsters.Gruthkul).Kill(Act7Monsters.Gruthkul)
            .Talk(Act7Objects.SinGruthkul, "Gruthkul")
            .Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Eramir7, "Gruthkul").Reward(Eramir7, "Gruthkul Reward").UseItem(Book(7, "a7q9"));
        s.Enter(Act7Areas.VaalCity, travel: true).Near(Act7Objects.TempleWeb).Talk(Act7Objects.YeenaVaalCity, "Fireflies")
            .Enter(Act7Areas.DreadThicket, travel: true);
        for (int n = 0; n < 7; n++) s.OpenChest(Act7Objects.FireflyChests[n]).PickUp(Act7Items.Fireflies[n]);
        s.Enter(Act7Areas.VaalCity, travel: true).Talk(Act7Objects.YeenaVaalCity, "Fireflies");
        s.Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Weylam7, "Kishara's Star")
            .Enter(Act7Areas.Causeway, travel: true).OpenChest(Act7Objects.KisharaStarChest).PickUp(Act7Items.KisharaStar)
            .Enter(Act7Areas.BridgeEncampment, travel: true).Talk(Weylam7, "Kishara's Star").Reward(Weylam7, "Kishara's Star Reward")
            .UseItem(Book(7, "a7q6"));
        s.Talk(Yeena7, "Silk").Enter(Act7Areas.VaalCity, travel: true).Enter(Act7Areas.TempleOfDecay1).Enter(Act7Areas.TempleOfDecay2)
            .See(Act7Monsters.Arakaali).Kill(Act7Monsters.Arakaali).Talk(Act7Objects.SinArakaali, "Arakaali")
            .Enter(Act7Areas.SarnRamparts);
    }

    static void Act8(QuestSimulator s)
    {
        s.Enter(Act8Areas.SarnEncampment, travel: true).Talk(Sin8, "Doedre Darktongue").Talk(Hargan8, "Doedre Darktongue")
            .Enter(Act8Areas.DoedresCesspool, travel: true).See(Act8Monsters.Doedre).Kill(Act8Monsters.Doedre).Talk(Act8Objects.SinDoedre, "Doedre")
            .Enter(Act8Areas.SarnEncampment, travel: true).Talk(Hargan8, "Doedre Darktongue").Reward(Hargan8, "Doedre Reward");
        s.Talk(Hargan8, "The Wings of Vastiri").Enter(Act8Areas.BathHouse, travel: true).See(Act8Monsters.Titucius).Kill(Act8Monsters.Titucius)
            .OpenChest(Act8Objects.TituciusChest).PickUp(Act8Items.WingsOfVastiri)
            .Enter(Act8Areas.SarnEncampment, travel: true).Talk(Hargan8, "The Wings of Vastiri").Reward(Hargan8, "Wings of Vastiri Reward");
        s.Talk(Sin8, "Reflection of Terror").Enter(Act8Areas.HighGardens, travel: true).See(Act8Monsters.Yugul).Kill(Act8Monsters.Yugul)
            .Talk(Act8Objects.SinYugul, "Yugul")
            .Enter(Act8Areas.SarnEncampment, travel: true).Talk(Hargan8, "Yugul").Reward(Hargan8, "Yugul Reward").UseItem(Book(8, "a8q4"));
        s.Talk(Clarissa8, "Reviving Tolman").Enter(Act8Areas.Quay, travel: true).OpenChest(Act8Objects.AnkhChest).PickUp(Act8Items.AnkhOfEternity)
            .Talk(Act8Objects.ClarissaQuay, "The Ankh of Eternity");
        // TolmanEncounter spawns undead waves + Tolman; Clarissa's "Tolman" talk is gated until Tolman falls.
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Talk(Act8Objects.ClarissaQuay, "Tolman"));
        s.See(Act8Monsters.Tolman).Kill(Act8Monsters.Tolman).Talk(Act8Objects.ClarissaQuay, "Tolman")
            .Enter(Act8Areas.SarnEncampment, travel: true).Talk(Clarissa8, "Tolman").Reward(Clarissa8, "Tolman Reward").UseItem(Book(8, "a8q6"));
        s.Talk(Maramoa8, "The Gemling Legion").Enter(Act8Areas.GrainGate, travel: true).See(Act8Monsters.GemlingLegion[3]);
        foreach (string legionnaire in Act8Monsters.GemlingLegion) s.Kill(legionnaire);
        s.Enter(Act8Areas.SarnEncampment, travel: true).Talk(Maramoa8, "The Gemling Legion").Reward(Maramoa8, "Gemling Legion Reward")
            .UseItem(Book(8, "a8q7"));
        s.Talk(Maramoa8, "Solaris and Lunaris").Talk(Maramoa8, "The Moon Orb").Talk(Maramoa8, "The Sun Orb")
            .Enter(Act8Areas.LunarisTemple2, travel: true).See(Act8Monsters.Dusk).Kill(Act8Monsters.Dusk).PickUp(Act8Items.LunarisOrb)
            .Enter(Act8Areas.SolarisTemple2, travel: true).See(Act8Monsters.Dawn).Kill(Act8Monsters.Dawn).PickUp(Act8Items.SolarisOrb)
            .Enter(Act8Areas.HarbourBridge, travel: true).Use(Act8Objects.GoddessFightStarter)
            .Kill(Act8Monsters.Lunaris).Kill(Act8Monsters.Solaris).Talk(Act8Objects.SinSolarisLunaris, "Solaris and Lunaris")
            .Enter(Act8Areas.BloodAqueduct);
    }

    static void Act9(QuestSimulator s)
    {
        s.Enter(Act9Areas.Highgate, travel: true).Talk(PetarusVanja9, "The Storm Blade")
            .Enter(Act9Areas.VastiriDesert, travel: true)
            // GeneralAdusBasiliskEncounters drives the interactive MummyEventChest 3-wave ambush and Storm Blade drop.
            .Set(["a9q3-BeginEncounter", "a9q3-FinishEncounter"]).PickUp(Act9Items.StormBlade, given: true)
            .Enter(Act9Areas.Highgate, travel: true).Talk(PetarusVanja9, "The Storm Blade").Reward(PetarusVanja9, "Storm Blade Reward");
        s.Talk(Sin9, "Shakari").Talk(PetarusVanja9, "Bottled Storm").Reward(PetarusVanja9, "Take Bottled Storm")
            .Enter(Act9Areas.VastiriDesert, travel: true).Near(Act9Objects.SandBarrierSeen).Near(Act9Objects.SandBarrier).Enter(Act9Areas.Oasis)
            .See(Act9Monsters.Shakari).Kill(Act9Monsters.Shakari).Kill(Act9Monsters.Shakari2).Talk(Act9Objects.SinShakari, "Shakari")
            .Enter(Act9Areas.Highgate, travel: true).Talk(Irasha9, "Shakari").Reward(Irasha9, "Shakari Reward").UseItem(Book(9, "a9q5"));
        s.Talk(PetarusVanja9, "The Maraketh Calendar").Enter(Act9Areas.Foothills, travel: true).See(Act9Monsters.Boulderback)
            .Kill(Act9Monsters.Boulderback).PickUp(Act9Items.Calendar)
            .Enter(Act9Areas.Highgate, travel: true).Talk(PetarusVanja9, "The Maraketh Calendar").Reward(PetarusVanja9, "Maraketh Calendar Reward")
            .UseItem(Book(9, "a9q4"));
        s.Talk(Irasha9, "Oyun").Enter(Act9Areas.Quarry, travel: true).See(Act9Monsters.Garukhan).Kill(Act9Monsters.Garukhan)
            .Talk(Act9Objects.SinGarukhan, "Garukhan").PickUp(Act9Items.SekhemaFeather)
            .Enter(Act9Areas.Highgate, travel: true).Talk(Irasha9, "Feather of Sekhema").Reward(Irasha9, "Feather Reward").UseItem(Book(9, "a9q2"));
        s.Talk(Sin9, "The Dark Ember")
            .Enter(Act9Areas.Refinery, travel: true).Kill(Act9Monsters.Adus).OpenChest(Act9Objects.TheurgicPrecipitate).PickUp(Act9Items.TrarthanPowder)
            .Enter(Act9Areas.BoilingLake, travel: true).Kill(Act9Monsters.Basilisk).PickUp(Act9Items.BasiliskAcid)
            .Enter(Act9Areas.Highgate, travel: true).Talk(Sin9, "_take_ingredients_").Talk(Sin9, "The Dark Ember")
            .Enter(Act9Areas.Quarry, travel: true).Talk(Act9Objects.SinQuarry, "The Beast").Enter(Act9Areas.BellyOfTheBeast).Enter(Act9Areas.RottingCore)
            .Talk(Act9Objects.SinCore, "The Dark Ember")
            .Kill(Act9Monsters.DoedreSoul).Kill(Act9Monsters.MaligaroSoul).Kill(Act9Monsters.ShavronneSoul)
            .Talk(Act9Objects.SinCore, "United Trio").Kill(Act9Monsters.DepravedTrinity)
            .Talk(Act9Objects.Lilly, "Oriath").Talk(Act9Objects.Lilly, "Sail to Oriath").Enter(Act10Areas.OriathDocks, travel: true);
    }

    static void Act10(QuestSimulator s)
    {
        s.Talk(Lani10, "Bannon").Enter(Act10Areas.CathedralRooftop, travel: true).Near(Act10Objects.BannonRooftop)
            .See(Act10Monsters.Plaguewing).Kill(Act10Monsters.Plaguewing).Talk(Act10Objects.BannonRooftop, "Thank You")
            .Enter(Act10Areas.OriathDocks, travel: true).Talk(Act10Objects.BannonTown, "Welcome Back").Talk(Lani10, "Bannon").Reward(Lani10, "Bannon Reward");
        s.Talk(Lani10, "Vilenta").Enter(Act10Areas.ControlBlocks, travel: true).See(Act10Monsters.Vilenta).Kill(Act10Monsters.Vilenta)
            .Enter(Act10Areas.OriathDocks, travel: true).Talk(Lani10, "Vilenta").Reward(Lani10, "Vilenta Reward").UseItem(Book(10, "a10q6"));
        s.Talk(Weylam10, "Elixir of Allure").Enter(Act10Areas.Ossuary, travel: true).OpenChest(Act10Objects.ElixirChest).PickUp(Act10Items.Elixir)
            .Enter(Act10Areas.OriathDocks, travel: true).Talk(Weylam10, "Elixir of Allure").Reward(Weylam10, "Elixir of Allure Reward")
            .UseItem(Book(10, "a10q4"));
        s.Talk(Lilly10, "Map to Tsoatha").Enter(Act10Areas.Reliquary, travel: true).OpenChest(Act10Objects.TeardropChest).PickUp(Act10Items.Teardrop)
            .Enter(Act10Areas.OriathDocks, travel: true).Talk(Lilly10, "Map to Tsoatha").Reward(Lilly10, "Tsoatha Reward");
        s.Talk(Act10Objects.BannonTown, "The Staff of Avarius").Enter(Act10Areas.DesecratedChambers, travel: true)
            .See(Act10Monsters.Avarius).Kill(Act10Monsters.Avarius).PickUp(Act10Items.AvariusStaff)
            .Enter(Act10Areas.OriathDocks, travel: true).Talk(Act10Objects.BannonTown, "The Staff of Avarius")
            .Talk(Act10Objects.BannonTown, "The Staff of Avarius").Talk(Lani10, "Innocence").Reward(Lani10, "Innocence Reward");
        s.Talk(Act10Objects.InnocenceTown, "Kitava").Enter(Act10Areas.RavagedSquare, travel: true).Near(Act10Objects.HornBlockage)
            .Talk(Act10Objects.InnocenceSquare, "Kitava").Enter(Act10Areas.Canals).Enter(Act10Areas.FeedingTrough)
            .See(Act10Monsters.Kitava).Talk(Act10Objects.SinTrough, "Kitava").Kill(Act10Monsters.Kitava);
        // KitavaActTen encounter controller awards EndGameAvailable upon completing the multi-phase fight.
        Assert.Throws<QuestSimulator.StepFailed>(() => s.Enter(Act10Areas.OriathDocks));
        s.Set([EndGameAvailable])
            .Enter(Act10Areas.OriathDocks).Talk(Lani10, "Kitava", IndexOf(Lani10, 1415)).Reward(Lani10, "Kitava Reward").UseItem(Book(10, "a10q3"));
        s.Talk(Lilly10, "Set Sail from Oriath").Enter(Act10Areas.KaruiShores, travel: true);
    }
}
