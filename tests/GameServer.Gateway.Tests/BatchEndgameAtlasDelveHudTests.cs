using System.Buffers.Binary;
using GameServer.Core.Protocol.Login;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Atlas;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class BatchEndgameAtlasDelveHudTests
{
    [Fact]
    public async Task Atlas_scry_voidstone_delta_uncomplete_and_divine_font_crafting_work()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var data = Program.WorldOf(fixture.Player).AccountData;
        var chateau = AtlasProgress.Find("Chateau")!;
        var alleyways = AtlasProgress.Find("Alleyways")!;

        // Atlas Scrying persistence, Uncomplete, and Voidstone 0x01a5 region-bit delta mapping.
        Assert.Null(AtlasProgress.ScryTarget(data, chateau));
        const byte mainBag = PlayerInventories.MainInventory;
        var bag = Game.ItemsOf(fixture.Player);
        var orb = bag.Add(mainBag, 0, 0, ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyScryingOrb")!) with { ScryingAreaHash = chateau.AreaHashes.First() });
        var compass = bag.Add(mainBag, 1, 0, ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyItemiseSextantModifier")!));
        var scour = bag.Add(mainBag, 2, 0, ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyConvertToNormal")!) with { StackSize = 2 });
        Assert.Equal(orb.Item.ScryingAreaHash, BinaryPrimitives.ReadUInt16LittleEndian(orb.Item.Payload().AsSpan()[^2..]));
        var savedOrb = CharacterSaves.Load(fixture.Player.Character.Name!)!.Inventories[mainBag].Single(i => i.Id == orb.Id);
        Assert.Equal(orb.Item.ScryingAreaHash, CharacterSaves.FromSaved(savedOrb.Item, Program.Items).ScryingAreaHash);
        const uint npc = 123;
        var confirm = new InstanceMapDevice.AtlasScryRequest(chateau.AreaHashes.First(), alleyways.AreaHashes.First(), npc);
        fixture.Player.Use(fixture.Player.Layout with { Id = chateau.Areas.First(), Hash = chateau.AreaHashes.First() });
        fixture.Player.TalkingTo = npc;
        using (var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Atlas"]) })
        {
            host.Start(watch: false);
            Assert.True(host.IsLoaded("Atlas"));
            fixture.Player.LeagueModule = new(new League("atlas-test", "Standard", false, false), new HashSet<string>(["Game", "Atlas"]));
            Task<bool> Use(uint id, ushort hash) => GameEvents.AnyPacket(fixture.Player, InstanceMapDevice.UseItemOnAtlasNodeId,
                new LoginWriter().U16(InstanceMapDevice.UseItemOnAtlasNodeId).U32(PlayerInventories.InventoryId(mainBag)).U32(id).U16(hash).ToArray());
            Task<bool> Confirm() => GameEvents.AnyPacket(fixture.Player, InstanceMapDevice.AtlasScryId,
                new LoginWriter().U16(InstanceMapDevice.AtlasScryId).U16(confirm.FromAreaHash).U16(confirm.ToAreaHash).U32(npc).ToArray());
            Assert.True(await Use(compass.Id, alleyways.Hash16));
            Assert.Contains(bag.Items(mainBag), item => item == compass);
            Assert.True(await Use(orb.Id, chateau.Hash16));
            Assert.True(await Confirm());
            Assert.Null(AtlasProgress.ScryTarget(data, chateau));

            Assert.True(await GameEvents.AllowNpcOption(fixture.Player, new NpcCatalog.Talk(0, 0, 0, "Scry a Map", "", "", [])));
            Assert.True(await Confirm());
            Assert.Null(AtlasProgress.ScryTarget(data, chateau));
            Assert.Contains(bag.Items(mainBag), item => item == orb);
            Assert.True(AtlasProgress.Complete(data, [chateau, alleyways]));
            // A stale request naming a different inventory must leave the actual orb alone.
            Assert.True(await GameEvents.AnyPacket(fixture.Player, InstanceMapDevice.UseItemOnAtlasNodeId,
                new LoginWriter().U16(InstanceMapDevice.UseItemOnAtlasNodeId).U32(PlayerInventories.InventoryId(PlayerInventories.Cursor))
                    .U32(orb.Id).U16(alleyways.Hash16).ToArray()));
            Assert.Contains(bag.Items(mainBag), item => item == orb);
            Assert.True(await Use(orb.Id, alleyways.Hash16));
            Assert.DoesNotContain(bag.Items(mainBag), item => item.Id == orb.Id);
            Assert.Equal(alleyways.Id, AtlasProgress.ScryTarget(data, chateau));
            Assert.True(await Use(orb.Id, alleyways.Hash16)); // Repeated click after it was spent.
            Assert.True(await GameEvents.AnyPacket(fixture.Player, InstanceMapDevice.UseItemTypeOnAtlasNodeId,
                new LoginWriter().U16(InstanceMapDevice.UseItemTypeOnAtlasNodeId).U32(scour.Item.TypeHash)
                    .U32(PlayerInventories.InventoryId(mainBag)).U16(0).U16(0).U8(0).U16(alleyways.Hash16).ToArray()));
            Assert.Null(AtlasProgress.ScryTarget(data, chateau));
            Assert.True(await Use(scour.Id, chateau.Hash16)); // Neither endpoint has a link any more.
            Assert.Equal(1, bag.Items(mainBag).Single(i => i.Id == scour.Id).Item.StackSize);
            Assert.True(await Confirm());
            Assert.True(await Confirm());

            // An eligible map rolls once on boss completion, including when it was already completed on the Atlas.
            var layout = fixture.Player.Layout;
            foreach (int tier in new[] { 13, 14 })
            {
                var player = new Player(layout, 1, 1)
                {
                    Instance = new(), PlayerLife = 1000, LeagueModule = fixture.Player.LeagueModule,
                    Character = { Name = fixture.Player.Character.Name },
                    Connection = { PlayerSent = true, Outbox = (_, _) => Task.CompletedTask },
                };
                var area = new MapDevice.MapArea(layout.Hash, layout.Id, chateau.Name, tier) { Level = 81 };
                player.Instance.OpenedWith(new MapDevice.Run(player.Character.Name!, area, MapMods.None));
                player.Instance.AreaStats(() => new Dictionary<uint, int> { [Stat.MapDropScryingOrbOnCompletionChancePct] = 100 });
                var kill = new MonsterKill(player, new MonsterInfo(chateau.FinalBosses.First(), "Chateau Boss", 81,
                    MonsterRarity.Unique, layout.SpawnX, layout.SpawnY));
                await GameEvents.RunMonsterKilled(kill);
                await GameEvents.RunMonsterKilled(kill);
                var drops = player.Instance.Ground.All().Where(g => g.Item.Item.TypeHash == orb.Item.TypeHash).ToList();
                if (tier == 13) Assert.Empty(drops);
                else Assert.Equal(layout.Hash, Assert.Single(drops).Item.Item.ScryingAreaHash);
            }
        }
        Assert.DoesNotContain(bag.Items(mainBag), item => item.Id == orb.Id);
        Assert.Equal(alleyways.Id, AtlasProgress.ScryTarget(data, chateau));
        MapDevice.MapArea Map(AtlasProgress.Node node) => new(node.AreaHashes.First(), node.Areas.First(), node.Name, 1);
        var destination = new MapOpening(fixture.Player, [], false, new(Map(alleyways), MapMods.None), "");
        AtlasProgress.ApplyScry(destination);
        Assert.Contains(destination.Opening!.Area.DivinationCardArea!, chateau.Areas);
        var original = new MapOpening(fixture.Player, [], false, new(Map(chateau), MapMods.None), "");
        AtlasProgress.ApplyScry(original);
        Assert.Null(original.Opening!.Area.DivinationCardArea);

        Assert.Contains(chateau.Id, AtlasProgress.Completed(data));
        Assert.True(AtlasProgress.CompleteBonus(data, [chateau]));
        Assert.Contains(chateau.Id, AtlasProgress.Completed(data));
        Assert.True(AtlasProgress.Uncomplete(data, chateau));
        Assert.DoesNotContain(chateau.Id, AtlasProgress.Completed(data));
        Assert.DoesNotContain(chateau.Id, AtlasProgress.BonusCompleted(data));
        Assert.False(AtlasProgress.Uncomplete(data, chateau));
        Assert.True(AtlasProgress.Reset(data));
        Assert.Empty(AtlasProgress.ScryPairs(data));

        Assert.Equal([0x01, 0xa5, 0x02, 0x01], AtlasProgress.VoidstoneDeltaMessage(0, true));
        Assert.Equal([0x01, 0xa5, 0x01, 0x00], AtlasProgress.VoidstoneDeltaMessage(1, false));
        Assert.Equal([0x01, 0xa5, 0x03, 0x01], AtlasProgress.VoidstoneDeltaMessage(2, true));
        Assert.Equal([0x01, 0xa5, 0x00, 0x00], AtlasProgress.VoidstoneDeltaMessage(3, false));

        // Labyrinth Divine Font (S->C 0x0246 / 0x02a2, C->S 0x0247 / 0x02a3) in Eternal Ascendancy chamber.
        var outbox = new List<byte[]>();
        var labLayout = new AreaLayout(1, "EndGame_Labyrinth_boss_3_end", 300, 300, 50, 50, (_, _) => true, []);
        var labPlayer = new Player(labLayout, 1, 1)
        {
            Character = { Name = "LabFont" + Guid.NewGuid().ToString("N")[..8] },
            Instance = new(),
            PlayerLife = 1000,
            Connection =
            {
                PlayerSent = true,
                Outbox = (bytes, _) => { outbox.Add([.. bytes]); return Task.CompletedTask; },
            },
            LeagueModule = fixture.Player.LeagueModule,
        };
        labPlayer.Clock.Start();

        // Refused before Izaro is beaten.
        await QuestobjectsRules.UseDivineFont(labPlayer);
        Assert.Empty(outbox);

        // Once Izaro is beaten, Eternal font offers options with 2 remaining uses via S->C 0x0246.
        labPlayer.Instance.SetState(IzaroFights.Beaten);
        await QuestobjectsRules.UseDivineFont(labPlayer);
        byte[] openPacket = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftOptionsId);
        byte optionCount = openPacket[2];
        Assert.True(optionCount >= 2);
        Assert.Equal((byte)2, openPacket[^1]);
        ushort firstHash = BinaryPrimitives.ReadUInt16BigEndian(openPacket.AsSpan(3, 2));

        // Put a Fireball gem in PlayerInventories.CraftingBench (row 16 = StrMasterCrafting).
        var (fireballType, _) = Program.Items.FindGem("Fireball")!.Value;
        var items = Game.ItemsOf(labPlayer);
        var gem = items.Put(PlayerInventories.CraftingBench, new InventoryItem(items.NewItemId(), 0, 0, ItemCatalog.Create(fireballType)));

        // Option 0 is transfigure-gem-of-same-colour: sends S->C 0x02a2 candidate list; repeating 0x0247 must NOT reroll.
        outbox.Clear();
        await QuestobjectsRules.UseDivineFontOption(labPlayer, firstHash);
        byte[] resultList = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftResultOptionsListId);
        Assert.True(BinaryPrimitives.ReadUInt64LittleEndian(resultList.AsSpan(2, 8)) >= 1UL);

        outbox.Clear();
        await QuestobjectsRules.UseDivineFontOption(labPlayer, firstHash);
        byte[] repeatedList = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftResultOptionsListId);
        Assert.Equal(resultList, repeatedList);

        // Swapping the gem in CraftingBench before 0x02a3 must be refused without spending a use,
        // and must not allow rolling a fresh transfigure pool or switching to another recipe on a second gem.
        ushort qualityHash = 0;
        int expectedQualityAdd = 0;
        if (ClientTables.Has("LabyrinthCraftOptions"))
        {
            var offered = new HashSet<ushort>();
            for (int i = 0; i < optionCount; i++)
                offered.Add(BinaryPrimitives.ReadUInt16BigEndian(openPacket.AsSpan(3 + i * 2, 2)));
            foreach (var row in ClientTables.Table("LabyrinthCraftOptions"))
                if (row.Text("Script") == "use_x_gemcutter" && offered.Contains((ushort)(row.IntOrNull("HASH16") ?? 0)))
                {
                    qualityHash = (ushort)row.Int("HASH16");
                    string rawArg = (row.Text("ScriptArgument") ?? "").Trim().Trim('\'');
                    Assert.True(int.TryParse(rawArg, out expectedQualityAdd));
                    break;
                }
        }
        Assert.NotEqual((ushort)0, qualityHash);
        Assert.True(expectedQualityAdd > 2);

        var removedOriginal = items.Remove(PlayerInventories.CraftingBench, gem.Id)!;
        var decoy = items.Put(PlayerInventories.CraftingBench, new InventoryItem(items.NewItemId(), 0, 0, ItemCatalog.Create(fireballType)));
        outbox.Clear();
        await QuestobjectsRules.PickDivineFontResult(labPlayer, 1); // the client's 1-based pick of the first gem
        Assert.DoesNotContain(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceItems.InventoryChangeId);
        byte[] refusedClear = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftResultOptionsListId);
        Assert.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(refusedClear.AsSpan(2, 8)));

        outbox.Clear();
        await QuestobjectsRules.UseDivineFontOption(labPlayer, firstHash);
        byte[] refusedDecoyRoll = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftResultOptionsListId);
        Assert.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(refusedDecoyRoll.AsSpan(2, 8)));

        outbox.Clear();
        await QuestobjectsRules.UseDivineFontOption(labPlayer, qualityHash);
        Assert.DoesNotContain(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceItems.InventoryChangeId);
        Assert.Equal((byte)0, Assert.Single(items.Items(PlayerInventories.CraftingBench)).Item.Quality);

        // Restoring the exact source gem keeps its original pending roll and allows 0x02a3 to swap and spend 1 use.
        items.Remove(PlayerInventories.CraftingBench, decoy.Id);
        items.Put(PlayerInventories.CraftingBench, removedOriginal);
        outbox.Clear();
        await QuestobjectsRules.UseDivineFontOption(labPlayer, firstHash);
        byte[] restoredList = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftResultOptionsListId);
        Assert.Equal(resultList, restoredList);

        outbox.Clear();
        await QuestobjectsRules.PickDivineFontResult(labPlayer, 1); // the client's 1-based pick of the first gem
        Assert.Contains(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceItems.InventoryChangeId);
        byte[] afterPick = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftOptionsId);
        Assert.Equal((byte)1, afterPick[^1]);
        var swapped = Assert.Single(items.Items(PlayerInventories.CraftingBench));
        Assert.NotEqual(gem.Item, swapped.Item);

        // Quality option (use_x_gemcutter) parses single-quoted ScriptArgument (e.g. '8'/'15'), boosts quality, and spends the final use.
        byte qualityBefore = swapped.Item.Quality;
        outbox.Clear();
        await QuestobjectsRules.UseDivineFontOption(labPlayer, qualityHash);
        byte[] afterQuality = Assert.Single(outbox, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceLabyrinth.CraftOptionsId);
        Assert.Equal((byte)0, afterQuality[^1]);
        var qualityGem = Assert.Single(items.Items(PlayerInventories.CraftingBench));
        Assert.Equal((byte)Math.Min(20, qualityBefore + expectedQualityAdd), qualityGem.Item.Quality);
    }

    [Fact]
    public async Task League_achievements_advertise_and_award_active_sets_only()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        Game.LoadAchievementsData();
        try
        {
            var standardLeague = new LeagueRuntime(new League("Standard", "Standard", false, false),
                new HashSet<string>(["Game"]));
            var allflameLeague = new LeagueRuntime(new League("Allflame", "Allflame", false, false),
                new HashSet<string>(["Game"]));
            var ruthlessAllflameLeague = new LeagueRuntime(
                new League("Ruthless Allflame", "Allflame", false, false, Form: "ruthless") { DataSet = "HardMode" },
                new HashSet<string>(["Game"]));

            static Player MakePlayer(AreaLayout layout, LeagueRuntime league, List<byte[]> outbox)
            {
                var p = new Player(layout, 1, 1)
                {
                    Character =
                    {
                        Account = "league-ach-" + Guid.NewGuid().ToString("N"),
                        Name = "Ach" + Guid.NewGuid().ToString("N")[..8],
                    },
                    Instance = new(),
                    PlayerLife = 1000,
                    Connection =
                    {
                        PlayerSent = true,
                        Outbox = (bytes, _) => { outbox.Add([.. bytes]); return Task.CompletedTask; },
                    },
                    LeagueModule = league,
                };
                p.Clock.Start();
                return p;
            }

            List<byte[]> stdOut = [], afOut = [], rafOut = [];
            var stdPlayer = MakePlayer(fixture.Player.Layout, standardLeague, stdOut);
            var afPlayer = MakePlayer(fixture.Player.Layout, allflameLeague, afOut);
            var rafPlayer = MakePlayer(fixture.Player.Layout, ruthlessAllflameLeague, rafOut);

            // Permanent leagues advertise set 2 only; active challenge leagues add set 79 (standard) or 80 (Ruthless).
            Assert.Equal([InstanceAchievements.PermanentAchievementSetId], Game.ActiveAchievementSets(stdPlayer));
            Assert.Equal([InstanceAchievements.PermanentAchievementSetId, InstanceAchievements.DefaultLeagueChallengeSetId],
                Game.ActiveAchievementSets(afPlayer));
            Assert.Equal([InstanceAchievements.PermanentAchievementSetId, InstanceAchievements.DefaultRuthlessChallengeSetId],
                Game.ActiveAchievementSets(rafPlayer));

            // EnterMessages emits S->C 0x0126 for every active set.
            var stdEnter = Game.AchievementEnterMessages(stdPlayer);
            Assert.Single(stdEnter);
            Assert.Equal(InstanceAchievements.PermanentAchievementSetId, stdEnter[0].Bytes[2]);

            var afEnter = Game.AchievementEnterMessages(afPlayer);
            Assert.Equal(2, afEnter.Count);
            Assert.Equal([InstanceAchievements.PermanentAchievementSetId, InstanceAchievements.DefaultLeagueChallengeSetId],
                afEnter.Select(m => m.Bytes[2]).ToArray());

            // Set 79 challenge item is refused on Standard and awarded with set 79 bitset update on Allflame.
            Assert.False(await Game.AwardAchievementItem(stdPlayer, "DeepwaterBeginnerChallenge1_1"));
            Assert.Empty(stdOut);

            Assert.True(await Game.AwardAchievementItem(afPlayer, "DeepwaterBeginnerChallenge1_1"));
            Assert.Contains(afOut, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceAchievements.AchievementItemCompleteId);
            Assert.Contains(afOut, p => BinaryPrimitives.ReadUInt16BigEndian(p) == InstanceAchievements.AchievementProgressId
                && p[2] == InstanceAchievements.DefaultLeagueChallengeSetId);
        }
        finally
        {
            Game.ResetAchievementCache();
        }
    }

    [Fact]
    public async Task Atlas_voidstones_and_unlocks_are_shared_across_account_and_league()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"atlas-shared-{Guid.NewGuid():N}.db");
        string account = "void-acct-" + Guid.NewGuid().ToString("N")[..8];
        string charA = "AtlasA" + Guid.NewGuid().ToString("N")[..6];
        string charB = "AtlasB" + Guid.NewGuid().ToString("N")[..6];
        string charC = "AtlasC" + Guid.NewGuid().ToString("N")[..6];
        try
        {
            Saves.Open(dbPath);
            using var fixture = new TriggeredSummonTests.Fixture();
            using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Atlas"]) };
            host.Start(watch: false);
            var std = new LeagueRuntime(new League("Standard", "Standard", false, false), new HashSet<string>(["Game", "Atlas"]));
            var other = new LeagueRuntime(new League("Other", "Other", false, false), new HashSet<string>(["Game", "Atlas"]));

            using var listenerB = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listenerB.Start();
            using var clientB = new System.Net.Sockets.TcpClient();
            var connectB = clientB.ConnectAsync(System.Net.IPAddress.Loopback, ((System.Net.IPEndPoint)listenerB.LocalEndpoint).Port);
            using var serverB = await listenerB.AcceptTcpClientAsync();
            await connectB;

            Player MakePlayer(string name, string leagueName, LeagueRuntime league, System.Net.Sockets.NetworkStream stream)
            {
                var p = new Player(fixture.Player.Layout, 1, 1)
                {
                    Character = { Account = account, Name = name, League = leagueName },
                    Instance = new(),
                    PlayerLife = 1000,
                    Connection =
                    {
                        PlayerSent = true,
                        Session = new(name, stream, new ConnectionCiphers(new byte[64], false)),
                    },
                    LeagueModule = league,
                };
                p.Clock.Start();
                return p;
            }

            var playerA = MakePlayer(charA, "Standard", std, fixture.Stream);
            var playerB = MakePlayer(charB, "Standard", std, clientB.GetStream());
            var playerC = MakePlayer(charC, "Other", other, fixture.Stream);
            var mavenStone = MapBossFights.Current.Stones[0];
            var elderStone = MapBossFights.Current.Stones[2];
            var bagStone = Game.ItemsOf(playerA).Add(PlayerInventories.MainInventory, 0, 0,
                ItemCatalog.Create(Program.Items.ById(mavenStone.ItemId)!));
            // Simulate legacy per-character row-39 Voidstone on Char A as well.
            Game.ItemsOf(playerA).Add(PlayerInventories.AtlasUpgrades, (byte)elderStone.Slot, 0,
                ItemCatalog.Create(Program.Items.ById(elderStone.ItemId)!));

            // Simulate colliding legacy row-39 Voidstone on Char B for the same slot as Char A's elderStone.
            Game.ItemsOf(playerB).Add(PlayerInventories.AtlasUpgrades, (byte)elderStone.Slot, 0,
                ItemCatalog.Create(Program.Items.ById(elderStone.ItemId)!));

            Assert.True(await AtlasFeature.SocketVoidstone(playerA, bagStone.Id));
            Assert.Empty(Game.ItemsOf(playerA).Items(PlayerInventories.AtlasUpgrades));
            // GrantAtlasUpgrade1 quest flag is persisted live on socket.
            Assert.True(playerA.Character.HasQuestFlag(mavenStone.Flag));

            // Char B sees both shared stones via InventoryItems (0x00c0), redundant legacy slot is deduplicated, and
            // VoidstoneAreaQuestFlags returns the cached zero-alloc array.
            var resolvedB = GameEvents.ResolveInventoryItems(playerB, PlayerInventories.AtlasUpgrades);
            Assert.NotNull(resolvedB);
            Assert.Equal(2, resolvedB!.Count);
            Assert.Empty(Game.ItemsOf(playerB).Items(PlayerInventories.AtlasUpgrades));
            var slotsB = AtlasFeature.SlotsOf(Program.PlayerOf(playerB));
            Assert.Equal([mavenStone.Slot, elderStone.Slot], slotsB.OrderBy(s => s).ToArray());
            var flags1 = AtlasFeature.VoidstoneAreaQuestFlags(playerB);
            var flags2 = AtlasFeature.VoidstoneAreaQuestFlags(playerB);
            Assert.Same(flags1, flags2);
            Assert.Contains(mavenStone.Flag, flags1);
            Assert.Equal(AtlasProgress.VoidstoneMask(slotsB), AtlasFeature.MaskOf(Program.PlayerOf(playerB)));
            int bothStones = (1 << mavenStone.Slot) | (1 << elderStone.Slot);
            Assert.Equal(bothStones, Game.SocketedVoidstoneMask(playerA));
            Assert.Equal(bothStones, Game.SocketedVoidstoneMask(playerB));
            // Unsocketing emits 0x00bf REMOVE from AtlasUpgrades1 BEFORE ADD to MainInventory, and does not duplicate.
            var readerB = serverB.GetStream();
            while (readerB.DataAvailable) _ = readerB.ReadByte();
            var sharedMaven = MapBossFights.VoidstoneItems(Game.ItemsOf(playerB), Game.PersonalStashOf(playerB), Program.Items, charB)
                .Single(i => i.X == mavenStone.Slot);
            Assert.True(await AtlasFeature.SocketVoidstone(playerB, sharedMaven.Id));
            Assert.Contains(Game.ItemsOf(playerB).Items(PlayerInventories.MainInventory), i => i.Id == sharedMaven.Id);
            Assert.Single(AtlasFeature.SlotsOf(Program.PlayerOf(playerA)));
            Assert.Equal(1 << elderStone.Slot, Game.SocketedVoidstoneMask(playerA));
            Assert.Equal(1 << elderStone.Slot, Game.SocketedVoidstoneMask(playerB));
            clientB.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send);
            using var wireBuf = new MemoryStream();
            await readerB.CopyToAsync(wireBuf);
            var wireB = wireBuf.ToArray();
            new ConnectionCiphers(new byte[64], false).Send.Process(wireB);
            byte[] removeHeader = [0x00, 0xBF, 0x00, 0x00, 0x00, 0x00, (byte)PlayerInventories.InventoryId(PlayerInventories.AtlasUpgrades)];
            byte[] addHeader = [0x00, 0xBF, 0x00, 0x00, 0x00, 0x00, (byte)PlayerInventories.InventoryId(PlayerInventories.MainInventory)];
            int removeIdx = wireB.AsSpan().IndexOf(removeHeader);
            int addIdx = wireB.AsSpan().IndexOf(addHeader);
            Assert.True(removeIdx >= 0 && addIdx > removeIdx, $"Expected 0x00bf REMOVE (AtlasUpgrades) before ADD (MainInventory), got remove={removeIdx}, add={addIdx}");
            // Shared multi-boss unlock tracking across characters in the same account+league.
            Assert.Null(MapBossFights.Current.Unlock(Game.PersonalStashOf(playerA), "Metadata/Monsters/AtlasBosses/TheShaperBoss", charA));
            Assert.NotNull(MapBossFights.Current.Unlock(Game.PersonalStashOf(playerB), "Metadata/Monsters/AtlasBosses/TheElder/TheElder", charB));

            // Legacy per-character unlock flags migrate on enter (EnsureVoidstonesMigrated) and do not resurrect after being cleared.
            string legacySolo = "AtlasSolo" + Guid.NewGuid().ToString("N")[..6];
            CharacterSaves.ChangeModuleData(legacySolo, "voidstones", _ => "0");
            MapBossFights.EnsureVoidstonesMigrated(Game.ItemsOf(playerA), Game.PersonalStashOf(playerA), Program.Items, legacySolo);
            Assert.Contains(0, MapBossFights.Socketed(Game.PersonalStashOf(playerA)));
            Assert.True(MapBossFights.Current.SetSocketed(Game.PersonalStashOf(playerA), 0, false, legacySolo));
            Assert.DoesNotContain(0, MapBossFights.Socketed(Game.PersonalStashOf(playerA), legacySolo));
            Assert.Empty(AtlasFeature.SlotsOf(Program.PlayerOf(playerC)));
        }
        finally
        {
            PlayerInventories.Forget(charA);
            PlayerInventories.Forget(charB);
            PlayerInventories.Forget(charC);
            AccountStash.Forget(AccountStash.Key(account, "Standard"));
            AccountStash.Forget(AccountStash.Key(account, "Other"));
            TestEnvironment.ReleaseSaves(dbPath);
        }
    }
}
