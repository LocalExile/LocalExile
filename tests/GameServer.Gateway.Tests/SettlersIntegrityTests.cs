using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modules.Settlers;
using GameServer.Modules.Settlers.Operations;
using GameServer.Modules.Settlers.Town;
using Xunit;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class SettlersIntegrityTests
{
    static PlayerInventories.Shape? ShapeOf(Item item) => Program.Items.ByHash(item.TypeHash) is { } t
        ? new(t.Width, t.Height, t.Class, t.MaxStack,
            FullStack: t.FullStackRow >= 0 && Program.Items.Row(t.FullStackRow) is { } becomes ? () => ItemCatalog.Create(becomes) : null,
            IsFossil: t.IsFossil)
        : null;

    static byte[] QuickMovePacket(uint itemId, bool intoRecombinator, bool isOutputInventory = false, byte sourceFlag = 0)
    {
        var bytes = new byte[InstanceVillage.RecombinatorQuickMoveLength];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, InstanceVillage.RecombinatorQuickMoveId);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2), itemId);
        bytes[6] = sourceFlag;
        bytes[7] = intoRecombinator ? (byte)1 : (byte)0;
        bytes[8] = isOutputInventory ? (byte)1 : (byte)0;
        return bytes;
    }

    static byte[] UnpredictableExecutePacket() =>
        new LoginWriter().U16(InstanceVillage.RecombinateId).U8(0).U8(0).U8(0).U8(1).U8(1).ToArray();

    static Item MakeRareRing(ItemCatalog catalog)
    {
        var ringBase = catalog.All.First(bt => bt.Class == "Ring");
        var mod = catalog.Mods.All.First(m => m.GenerationType == 1 && m.Level >= 40 && m.WeightFor(ringBase.Tags) > 0);
        return ItemCatalog.Create(ringBase) with
        {
            ItemLevel = 84,
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [new(ModSection.Explicit, mod.Hash, [10])],
        };
    }

    static Player MakePlayer(string account, string name, string league)
    {
        var layout = new AreaLayout(0x235c, "KalguuranSettlersLeague", 300, 300, 100, 100, null, []);
        var player = new Player(layout, 1, 1)
        {
            Instance = new InstanceState(),
            Character = { Account = account, Name = name, League = league },
            PlayerLife = 100,
        };
        player.Connection.Outbox = (_, _) => Task.CompletedTask;
        return player;
    }

    [Fact]
    public async Task Village_rewards_claims_are_store_authoritative_across_concurrent_sessions()
    {
        OperationsData.EnsureLoaded();
        TestEnvironment.OpenOwnSaves("settlers-rewards-integrity");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string account = "RewardAcc" + suffix;
        string league = "Standard";
        string charA = "RewardA" + suffix;
        string charB = "RewardB" + suffix;
        var prevLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        try
        {
            VillageTownService.Reset();
            var bridge = new TownOperationsBridge();
            var rewards = new VillageRewardsService(bridge);
            var catalog = Program.Items;
            var ring = MakeRareRing(catalog);
            var wisdom = ItemCatalog.Create(catalog.Find("Metadata/Items/Currency/CurrencyIdentification")!) with { StackSize = 3 };

            var playerA = MakePlayer(account, charA, league);
            var playerB = MakePlayer(account, charB, league);
            Program.DriveByServer(playerA, charA);
            Program.DriveByServer(playerB, charB);
            var historyB = Program.HistoryFor(playerB.Connection.Session.Ciphers);
            var invA = PlayerInventories.For(charA, catalog);
            var invB = PlayerInventories.For(charB, catalog);
            invA.ClearRow(PlayerInventories.MainInventory);
            invB.ClearRow(PlayerInventories.MainInventory);

            // Seed 1 ring + 1 wisdom stack into Shipping slot 0, then open the reward stash in TWO sessions.
            Assert.Equal(2, rewards.AddRewards(account, league, VillageRewardsService.SourceShipping, 0, [ring, wisdom], catalog.Mods));
            await rewards.HandleOpenRewardInventoryAsync(playerA, new(VillageRewardsService.SourceShipping, 0));
            await rewards.HandleOpenRewardInventoryAsync(playerB, new(VillageRewardsService.SourceShipping, 0));

            // Hosts can supply fresh immutable records representing exactly the same saved rows.
            bridge.MutateSnapshot(account, league, snap =>
                (snap with { RewardItems = snap.RewardItems.Select(r => r with { }).ToArray() }, true), persistNow: false);

            // A refused placement keeps the persisted reward rows and their display order intact.
            var before = VillageStore.Load(account, league)!.RewardItems.ToArray();
            await rewards.HandleTakeRewardToSlotAsync(playerA, new(0, 1, PlayerInventories.InventoryId(PlayerInventories.MainInventory), 99, 0, 0));
            Assert.Equal(before, VillageStore.Load(account, league)!.RewardItems.ToArray());

            // 1. Both sessions Ctrl-click item 1 (the ring). Only the first claim may succeed; total rings granted across both = 1.
            Saves.PinSession(charA, account, league);
            try
            {
                await rewards.HandleTakeRewardCtrlClickAsync(playerA, new(1, 0, 0));
                var saved = SaveRows.LoadCharacter(Saves.Db, charA);
                Assert.Contains(saved!.Inventories![PlayerInventories.MainInventory], i => i.Item.Type == ring.TypeHash);
            }
            finally { Saves.UnpinAndFlushSession(charA, account, league); }
            await rewards.HandleTakeRewardCtrlClickAsync(playerB, new(1, 0, 0));
            var removed = InstanceItems.InventoryChange(0x700, 1, [1], [], NpcShops.Manager);
            Assert.Contains(historyB.Lines(), line => line.EndsWith(Convert.ToHexString(removed), StringComparison.Ordinal));
            int totalRings = invA.Items(PlayerInventories.MainInventory).Count(i => i.Item.TypeHash == ring.TypeHash)
                + invB.Items(PlayerInventories.MainInventory).Count(i => i.Item.TypeHash == ring.TypeHash);
            Assert.Equal(1, totalRings);

            // 2. Both sessions TakeAll for the remaining wisdom stack. Total wisdom granted across both = 3 (not 6).
            await rewards.HandleTakeAllRewardsAsync(playerB, new(0));
            await rewards.HandleTakeAllRewardsAsync(playerA, new(0));
            int totalWisdom = invA.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == wisdom.TypeHash).Sum(i => i.Item.StackSize)
                + invB.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == wisdom.TypeHash).Sum(i => i.Item.StackSize);
            Assert.Equal(3, totalWisdom);
            Assert.False(rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 0));

            // 3. DiscardAll in session A prevents session B from claiming the discarded item via TakeRewardToSlot.
            Assert.Equal(1, rewards.AddRewards(account, league, VillageRewardsService.SourceShipping, 1, [ring], catalog.Mods));
            await rewards.HandleOpenRewardInventoryAsync(playerA, new(VillageRewardsService.SourceShipping, 1));
            await rewards.HandleOpenRewardInventoryAsync(playerB, new(VillageRewardsService.SourceShipping, 1));
            // A storage failure keeps the old shipment visible and lets the same open page retry.
            using (var guard = Saves.Db.Command("CREATE TEMP TRIGGER refuse_reward_delete BEFORE DELETE ON village_reward_items BEGIN SELECT RAISE(ABORT, 'test failure'); END"))
                guard.ExecuteNonQuery();
            try
            {
                await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => rewards.HandleDiscardAllRewardsAsync(playerA));
                Assert.True(rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 1));
            }
            finally
            {
                using var drop = Saves.Db.Command("DROP TRIGGER refuse_reward_delete");
                drop.ExecuteNonQuery();
            }
            await rewards.HandleDiscardAllRewardsAsync(playerA);
            var discardPacket = InstanceItems.InventoryChange(0x708, 1, [1], [], NpcShops.Manager);
            Assert.Contains(Program.HistoryFor(playerA.Connection.Session.Ciphers).Lines(),
                line => line.EndsWith(Convert.ToHexString(discardPacket), StringComparison.Ordinal));
            // A new shipment may contain an identical ring while the previous page is still open.
            Assert.Equal(1, rewards.AddRewards(account, league, VillageRewardsService.SourceShipping, 1, [ring], catalog.Mods));
            await rewards.HandleTakeRewardToSlotAsync(playerB, new(0, 1, PlayerInventories.InventoryId(PlayerInventories.MainInventory), 5, 0, 0));
            await rewards.HandleDiscardAllRewardsAsync(playerB);
            Assert.DoesNotContain(invB.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ring.TypeHash);
            Assert.True(rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 1));

            // 4. Dead player cannot claim rewards; once alive, nearest legitimate single claim succeeds and drains store.
            Assert.Equal(1, rewards.AddRewards(account, league, VillageRewardsService.SourceShipping, 2, [ring], catalog.Mods));
            await rewards.HandleOpenRewardInventoryAsync(playerB, new(VillageRewardsService.SourceShipping, 2));
            playerB.PlayerLife = 0;
            await rewards.HandleTakeRewardCtrlClickAsync(playerB, new(1, 0, 0));
            Assert.True(rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 2));
            Assert.DoesNotContain(invB.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ring.TypeHash);

            playerB.PlayerLife = 100;
            await rewards.HandleTakeRewardToSlotAsync(playerB, new(0, 1, PlayerInventories.InventoryId(PlayerInventories.MainInventory), 6, 0, 0));
            Assert.Single(invB.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ring.TypeHash);
            Assert.False(rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 2));

            // Removing a stale entry on the second reward page uses that page's ID and revision.
            rewards.AddRewards(account, league, VillageRewardsService.SourceMapping, 0,
                Enumerable.Repeat(wisdom, 133).ToArray(), catalog.Mods);
            await rewards.HandleOpenRewardInventoryAsync(playerA, new(VillageRewardsService.SourceMapping, 0));
            await rewards.HandleOpenRewardInventoryAsync(playerB, new(VillageRewardsService.SourceMapping, 0));
            await rewards.HandleTakeRewardCtrlClickAsync(playerA, new(133, 0, 0));
            await rewards.HandleTakeRewardCtrlClickAsync(playerB, new(133, 0, 0));
            var secondPage = InstanceItems.InventoryChange(0x741, 1, [133], [], NpcShops.Manager);
            Assert.Contains(historyB.Lines(), line => line.EndsWith(Convert.ToHexString(secondPage), StringComparison.Ordinal));
        }
        finally
        {
            PlayerInventories.Forget(charA);
            PlayerInventories.Forget(charB);
            AccountStash.Forget(account);
            VillageTownService.Reset();
            if (prevLogic is not null) Program.SetGameLogic(prevLogic);
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    [Fact]
    public async Task Recombinator_commits_output_before_network_sends_and_guards_offered_or_dead_state()
    {
        OperationsData.EnsureLoaded();
        TestEnvironment.OpenOwnSaves("settlers-recomb-integrity");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string account = "RecombAcc" + suffix;
        string league = "Standard";
        string charDrop = "RecombDrop" + suffix;
        string charLive = "RecombLive" + suffix;
        var prevLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var peer = await listener.AcceptTcpClientAsync();
        var brokenStream = peer.GetStream();
        try
        {
            VillageTownService.Reset();
            var bridge = new TownOperationsBridge();
            var recomb = new RecombinatorService(bridge);
            var catalog = Program.Items;
            var ring0 = MakeRareRing(catalog);
            var ring1 = MakeRareRing(catalog);
            var (goldCost, dustCost) = RecombinatorService.ComputeCosts(ring0, ring1, [], predictableMode: false, catalog);
            Assert.True(goldCost > 0 && dustCost > 0);

            bridge.AddResource(account, league, OperationsData.MagicDustResourceRow, dustCost * 4);
            var stash = AccountStash.For(account, catalog);
            stash.AddGold(goldCost * 4);

            // 1. Mid-recombination socket failure during the first Send must NOT lose the crafted result item.
            var dropPlayer = MakePlayer(account, charDrop, league);
            dropPlayer.Connection.Session = new("drop-test", brokenStream, new ConnectionCiphers(new byte[64], isClient: false));
            var dropInv = PlayerInventories.For(charDrop, catalog);
            dropInv.ClearRow(PlayerInventories.RecombinatorInput);
            dropInv.ClearRow(PlayerInventories.RecombinatorOutput);
            dropInv.Add(PlayerInventories.RecombinatorInput, 0, 0, ring0);
            dropInv.Add(PlayerInventories.RecombinatorInput, 4, 0, ring1);

            // A shipment departure and a farming tick are still waiting for the town's periodic checkpoint.
            var town = VillageTownService.GetState(account, league);
            var checkpoint = VillageStore.Load(account, league)!;
            long tickUtc = checkpoint.Town.LastSimulatedUtc + 1;
            int wheatProduction = VillageData.Productions.Single(p => p.OutputResource == VillageData.ResWheat).Row;
            bridge.MutateSnapshot(account, league, snap => (snap with
            {
                Resources = snap.Resources.Select(row => row.ResourceId == VillageData.ResWheat ? row with { Amount = 17 } : row).ToArray(),
            }, true), persistNow: false);
            lock (town.Gate)
            {
                town.LastSimulatedUtc = tickUtc;
                town.ProductionProgress[wheatProduction] = 90;
                var ship = town.Ships[0];
                ship.State = VillageShippingService.ShipStateSailing;
                ship.PortRow = 1;
                ship.DepartedUtc = tickUtc;
                ship.ArrivalUtc = tickUtc + 1800;
            }
            // A failed gold write also rolls back the town's cached dust and the consumed inputs.
            try
            {
                Saves.FailWrite = key => key == account;
                await Assert.ThrowsAsync<IOException>(() => recomb.HandleRecombinateAsync(dropPlayer, UnpredictableExecutePacket()));
            }
            finally { Saves.FailWrite = null; }
            stash = AccountStash.For(account, catalog);
            dropInv = PlayerInventories.For(charDrop, catalog);
            Assert.Equal(goldCost * 4, stash.Gold);
            Assert.Equal(dustCost * 4, bridge.GetResource(account, league, OperationsData.MagicDustResourceRow));
            Assert.True(town.Dirty);
            var rolledBackTown = VillageStore.Load(account, league)!;
            Assert.Equal(checkpoint.Town, rolledBackTown.Town);
            Assert.Equal(checkpoint.Ships[0], rolledBackTown.Ships[0]);
            Assert.Equal(checkpoint.Resources.ToArray(), rolledBackTown.Resources.ToArray());
            Assert.Equal(2, dropInv.Items(PlayerInventories.RecombinatorInput).Count);
            Assert.Empty(dropInv.Items(PlayerInventories.RecombinatorOutput));

            // Dispose the socket stream right before executing so Program.Send throws on the first packet write.
            brokenStream.Dispose();
            peer.Close();

            Saves.PinSession(charDrop, account, league);
            try
            {
                await Assert.ThrowsAnyAsync<Exception>(() => recomb.HandleRecombinateAsync(dropPlayer, UnpredictableExecutePacket()));

                // Read the rows while the client is still in the area, before disconnect cleanup can flush its save.
                var rows = SaveRows.LoadCharacter(Saves.Db, charDrop)!.Inventories;
                Assert.False(rows.ContainsKey(PlayerInventories.RecombinatorInput));
                Assert.Single(rows[PlayerInventories.RecombinatorOutput]);
                Assert.Equal(goldCost * 3, SaveRows.LoadStash(Saves.Db, account)!.Gold);
                var savedTown = VillageStore.Load(account, league)!;
                Assert.Equal((long)dustCost * 3, savedTown.Resources.Single(r => r.ResourceId == OperationsData.MagicDustResourceRow).Amount);
                Assert.Equal(17L, savedTown.Resources.Single(r => r.ResourceId == VillageData.ResWheat).Amount);
                Assert.Equal(tickUtc, savedTown.Town.LastSimulatedUtc);
                Assert.Equal(90u, VillageTownState.FromStoreSnapshot(savedTown).ProductionProgress[wheatProduction]);
                Assert.Equal(VillageShippingService.ShipStateSailing, savedTown.Ships[0].State);
                Assert.Equal(tickUtc + 1800, savedTown.Ships[0].ArrivalUtc);
            }
            finally { Saves.UnpinAndFlushSession(charDrop, account, league); }

            // 2. Offered items cannot be quick-moved into Recombinator; dead players cannot recombinate.
            var livePlayer = MakePlayer(account, charLive, league);
            var liveInv = PlayerInventories.For(charLive, catalog);
            liveInv.ClearRow(PlayerInventories.MainInventory);
            liveInv.ClearRow(PlayerInventories.RecombinatorInput);
            liveInv.ClearRow(PlayerInventories.RecombinatorOutput);

            var offeredRing = liveInv.Add(PlayerInventories.MainInventory, 0, 0, ring0);
            var freeRing = liveInv.Add(PlayerInventories.MainInventory, 1, 0, ring1);
            Assert.NotNull(liveInv.Offer(PlayerInventories.MainInventory, offeredRing.Id, 0, 0, ShapeOf));

            await recomb.HandleQuickMoveAsync(livePlayer, QuickMovePacket(offeredRing.Id, intoRecombinator: true));
            Assert.Empty(liveInv.Items(PlayerInventories.RecombinatorInput));
            Assert.Contains(liveInv.Items(PlayerInventories.MainInventory), i => i.Id == offeredRing.Id);
            liveInv.CancelOffers();

            // 3. Nearest legitimate flow: quick-move both rings in, block while dead, then recombinate while alive and quick-move output back out.
            await recomb.HandleQuickMoveAsync(livePlayer, QuickMovePacket(offeredRing.Id, intoRecombinator: true));
            await recomb.HandleQuickMoveAsync(livePlayer, QuickMovePacket(freeRing.Id, intoRecombinator: true));
            Assert.Equal(2, liveInv.Items(PlayerInventories.RecombinatorInput).Count);

            livePlayer.PlayerLife = 0;
            uint goldBeforeDead = stash.Gold;
            uint dustBeforeDead = bridge.GetResource(account, league, OperationsData.MagicDustResourceRow);
            await recomb.HandleRecombinateAsync(livePlayer, UnpredictableExecutePacket());
            Assert.Equal(2, liveInv.Items(PlayerInventories.RecombinatorInput).Count);
            Assert.Equal(goldBeforeDead, stash.Gold);
            Assert.Equal(dustBeforeDead, bridge.GetResource(account, league, OperationsData.MagicDustResourceRow));

            livePlayer.PlayerLife = 100;
            await recomb.HandleRecombinateAsync(livePlayer, UnpredictableExecutePacket());
            Assert.Empty(liveInv.Items(PlayerInventories.RecombinatorInput));
            var crafted = Assert.Single(liveInv.Items(PlayerInventories.RecombinatorOutput));

            await recomb.HandleQuickMoveAsync(livePlayer, QuickMovePacket(crafted.Id, intoRecombinator: false, isOutputInventory: true));
            Assert.Empty(liveInv.Items(PlayerInventories.RecombinatorOutput));
            Assert.Single(liveInv.Items(PlayerInventories.MainInventory));
        }
        finally
        {
            PlayerInventories.Forget(charDrop);
            PlayerInventories.Forget(charLive);
            AccountStash.Forget(account);
            VillageTownService.Reset();
            if (prevLogic is not null) Program.SetGameLogic(prevLogic);
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}
