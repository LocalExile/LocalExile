using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Settlers;
using GameServer.Modules.Settlers.Operations;
using GameServer.Modules.Settlers.Town;
using GameServer.Storage;
using Xunit;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class SettlersFollowUpTests
{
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

    static Item MakeTier1Map(ItemCatalog catalog)
    {
        var mapBase = catalog.All.First(bt => bt.Class is MapDevice.MapClass or MapDevice.MapKeyClass);
        return ItemCatalog.Create(mapBase) with { ItemLevel = 68, Identified = true };
    }

    [Fact]
    public async Task Offline_catchup_advances_mapping_and_disenchanting_and_enforces_shipping_zero_treasury_cutoff()
    {
        OperationsData.EnsureLoaded();
        TestEnvironment.OpenOwnSaves("settlers-9a-catchup");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string account = "CatchupAcc" + suffix;
        string league = "Standard";
        string charName = "CatchupChar" + suffix;
        var prevClock = VillageTownService.ClockUtcSeconds;
        var prevLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        try
        {
            long now = 1_760_000_000L;
            VillageTownService.ClockUtcSeconds = () => now;
            VillageTownService.Reset();

            var bridge = new TownOperationsBridge
            {
                SettingsOverride = () => SettlersSettings.Default with
                {
                    OfflineCatchupEnabled = true,
                    GoldBurnRateMultiplier = 1.0,
                    BossAmbushChanceMultiplier = 0.0,
                    ShippingRiskMultiplier = 0.0,
                    MappingDeathChanceMultiplier = 0.0,
                },
            };
            OperationsSubsystem.SetHost(bridge);

            var catalog = Program.Items;
            var player = MakePlayer(account, charName, league);
            Program.DriveByServer(player, charName);
            var inv = PlayerInventories.For(charName, catalog);
            inv.ClearRow(PlayerInventories.KalguurDisenchanting);
            inv.ClearRow(PlayerInventories.KalguurMapping);

            // Seed workers: 1 sailor (3600g/hr = 1g/s), 1 mapper (3600g/hr = 1g/s), 1 disenchanter (3600g/hr = 1g/s).
            // Total active wage = 3g/s.
            var state = VillageTownService.GetState(account, league);
            lock (state.Gate)
            {
                state.TreasuryGold = 150; // Exactly 50s of wages at 3g/s!
                state.GoldBurnRemainder = 0;
                state.LastSimulatedUtc = now;
                state.Resources[VillageData.ResRefinedIron] = 10_000;
                state.Workers.Add(new TownWorker
                {
                    WorkerId = state.NextWorkerId++,
                    FirstNameWordKey = VillageData.FirstNames[0].Hash32,
                    LastNameWordKey = VillageData.LastNames[0].Hash32,
                    Name = "Sailor Wage",
                    WagePerHour = 3600,
                    AssignedJobRow = OperationsData.JobShippingFirst,
                    Skills = [new(OperationsData.JobTypeShipping, 5)],
                });
                state.Workers.Add(new TownWorker
                {
                    WorkerId = state.NextWorkerId++,
                    FirstNameWordKey = VillageData.FirstNames[0].Hash32,
                    LastNameWordKey = VillageData.LastNames[0].Hash32,
                    Name = "Mapper Wage",
                    WagePerHour = 3600,
                    AssignedJobRow = OperationsData.JobMappingFirst,
                    Skills = [new(OperationsData.JobTypeMapping, 5)],
                });
                state.Workers.Add(new TownWorker
                {
                    WorkerId = state.NextWorkerId++,
                    FirstNameWordKey = VillageData.FirstNames[0].Hash32,
                    LastNameWordKey = VillageData.LastNames[0].Hash32,
                    Name = "Disenchanter Wage",
                    WagePerHour = 3600,
                    AssignedJobRow = OperationsData.JobDisenchanting,
                    Skills = [new(OperationsData.JobTypeDisenchanting, 5)],
                });
                VillageTownService.SaveLocked(state);
            }

            // 1. Launch ship 0 with a 100s voyage.
            var exports = new uint[OperationsData.ExportCount];
            exports[5] = 1_000; // Crimson Iron Bar
            var (targetProg, _) = VillageShippingService.ComputeTravelTime(1, 0, 1.0);
            bridge.MutateSnapshot(account, league, snap =>
            {
                var ships = snap.Ships.Where(s => s.ShipIndex != 0).ToList();
                ships.Add(new VillageStore.ShipRow(
                    0, VillageShippingService.ShipStateSailing, 1, now, now + 100, 0, 100_000,
                    VillageShippingService.SerializeCargoBlob(exports, 0, targetProg, 0.0), "[]", 0, 0, false));
                ships.Sort((a, b) => a.ShipIndex.CompareTo(b.ShipIndex));
                return (snap with { Ships = ships }, true);
            }, persistNow: true);

            // 2. Queue a map on device 0 and start mapping.
            inv.Add(PlayerInventories.KalguurMapping, 0, 0, MakeTier1Map(catalog));
            await OperationsSubsystem.Mapping.HandleStartMappingAsync(player, new InstanceVillage.StartMappingCommand(0));
            var devBefore = bridge.ReadSnapshot(account, league)!.MapDevices.Single(d => d.DeviceIndex == 0);
            Assert.Equal(VillageMappingService.DeviceStateRunning, devBefore.State);

            // 3. Place an eligible rare ring in row 87 and seed the disenchanting queue.
            inv.Add(PlayerInventories.KalguurDisenchanting, 0, 0, MakeRareRing(catalog));
            await OperationsSubsystem.Disenchanting.OnInventoryChangedAsync(player);
            Assert.Single(bridge.ReadSnapshot(account, league)!.DisenchantQueue);
            double disDuration = bridge.ReadSnapshot(account, league)!.DisenchantQueue[0].DurationSeconds;
            Assert.True(disDuration > 50.0);

            // 4. Jump offline by 3600s (way past the 100s ship ETA!) with only 150g (50s at 3g/s) in treasury.
            now += 3600;
            await OperationsSubsystem.TickOperationsAsync(player, 0.0);

            // Treasury must hit 0, ship MUST NOT resolve for free by raw wall-clock UtcNow (frozen at 50%!).
            var snapMid = bridge.ReadSnapshot(account, league)!;
            Assert.Equal(0L, snapMid.Town.TreasuryGold);
            var shipMid = snapMid.Ships.Single(s => s.ShipIndex == 0);
            Assert.Equal(VillageShippingService.ShipStateSailing, shipMid.State);
            Assert.False(OperationsSubsystem.Rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 0));
            lock (state.Gate)
            {
                Assert.InRange(state.Ships[0].ElapsedSeconds, 49.5, 50.5);
                var wireTimer = state.ToWireSnapshot((ulong)now).ShipTimers[0];
                Assert.InRange(wireTimer.Elapsed, targetProg / 2 - 5, targetProg / 2 + 5);
                Assert.Equal(targetProg, wireTimer.Total);
            }

            // Mapping & Disenchanting MUST have advanced by those exact 50 funded offline seconds, then stopped!
            uint mapElapsedAfter50 = VillageMappingService.BuildMapDeviceStates(snapMid, (ulong)now)[0].Elapsed;
            Assert.True(mapElapsedAfter50 > 0, "Offline catch-up must advance Mapping during funded seconds.");
            double disElapsedAfter50 = snapMid.DisenchantQueue[0].ElapsedSeconds;
            Assert.InRange(disElapsedAfter50, 49.5, 50.5);

            // 5. Another 3600s pass at 0 treasury: ZERO progress on Shipping, Mapping, or Disenchanting!
            now += 3600;
            await OperationsSubsystem.TickOperationsAsync(player, 0.0);
            var snapFrozen = bridge.ReadSnapshot(account, league)!;
            Assert.Equal(VillageShippingService.ShipStateSailing, snapFrozen.Ships.Single(s => s.ShipIndex == 0).State);
            Assert.Equal(mapElapsedAfter50, VillageMappingService.BuildMapDeviceStates(snapFrozen, (ulong)now)[0].Elapsed);
            Assert.Equal(disElapsedAfter50, snapFrozen.DisenchantQueue[0].ElapsedSeconds, 3);

            // 6. Refill treasury with 50,000g and jump 3600s offline: Shipping arrives & awards rewards,
            // Mapping finishes the map & awards rewards, Disenchanting consumes the ring & grants dust!
            lock (state.Gate)
            {
                state.TreasuryGold = 50_000;
                VillageTownService.SaveLocked(state);
            }
            now += 3600;
            await OperationsSubsystem.TickOperationsAsync(player, 0.0);

            var snapDone = bridge.ReadSnapshot(account, league)!;
            Assert.Equal(VillageShippingService.ShipStateReturned, snapDone.Ships.Single(s => s.ShipIndex == 0).State);
            Assert.True(OperationsSubsystem.Rewards.HasAnyRewards(account, league, VillageRewardsService.SourceShipping, 0));
            Assert.True(OperationsSubsystem.Rewards.HasAnyRewards(account, league, VillageRewardsService.SourceMapping, 0));
            Assert.Empty(snapDone.DisenchantQueue);
            Assert.True(bridge.GetResource(account, league, OperationsData.MagicDustResourceRow) > 0);
        }
        finally
        {
            VillageTownService.ClockUtcSeconds = prevClock;
            PlayerInventories.Forget(charName);
            AccountStash.Forget(account);
            VillageTownService.Reset();
            OperationsSubsystem.SetHost(OperationsSubsystem.DefaultHost);
            if (prevLogic is not null) Program.SetGameLogic(prevLogic);
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    [Fact]
    public async Task Shared_rows_87_88_are_account_league_scoped_across_characters_and_migrate_legacy_items()
    {
        OperationsData.EnsureLoaded();
        TestEnvironment.OpenOwnSaves("settlers-9b-shared-rows");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string account = "SharedAcc" + suffix;
        string league = "Standard";
        string otherLeague = "Hardcore";
        string charA = "SharedA" + suffix;
        string charB = "SharedB" + suffix;
        string charHC = "SharedHC" + suffix;
        var prevClock = VillageTownService.ClockUtcSeconds;
        var prevLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        try
        {
            long now = 1_760_100_000L;
            VillageTownService.ClockUtcSeconds = () => now;
            VillageTownService.Reset();

            var bridge = new TownOperationsBridge
            {
                SettingsOverride = () => SettlersSettings.Default with
                {
                    BossAmbushChanceMultiplier = 0.0,
                    MappingDeathChanceMultiplier = 0.0,
                },
            };
            OperationsSubsystem.SetHost(bridge);

            var catalog = Program.Items;
            var playerA = MakePlayer(account, charA, league);
            var playerB = MakePlayer(account, charB, league);
            var playerHC = MakePlayer(account, charHC, otherLeague);
            Program.DriveByServer(playerA, charA);
            Program.DriveByServer(playerB, charB);
            Program.DriveByServer(playerHC, charHC);

            var invA = PlayerInventories.For(charA, catalog);
            var invB = PlayerInventories.For(charB, catalog);
            var invHC = PlayerInventories.For(charHC, catalog);
            invA.ClearRow(PlayerInventories.Cursor);
            invB.ClearRow(PlayerInventories.Cursor);

            // Seed mapper + treasury so Character B can run and claim Character A's queued map.
            var state = VillageTownService.GetState(account, league);
            lock (state.Gate)
            {
                state.TreasuryGold = 50_000;
                state.LastSimulatedUtc = now;
                state.Workers.Add(new TownWorker
                {
                    WorkerId = state.NextWorkerId++,
                    FirstNameWordKey = VillageData.FirstNames[0].Hash32,
                    LastNameWordKey = VillageData.LastNames[0].Hash32,
                    Name = "Shared Mapper",
                    WagePerHour = 100,
                    AssignedJobRow = OperationsData.JobMappingFirst,
                    Skills = [new(OperationsData.JobTypeMapping, 5)],
                });
                VillageTownService.SaveLocked(state);
            }

            // 1. Character A places a ring into row 87 and a map into row 88 via shared place handler (C->S 0x002a).
            var ring = MakeRareRing(catalog);
            var map = MakeTier1Map(catalog);
            invA.Add(PlayerInventories.Cursor, 0, 0, ring);
            Assert.True(await VillageSharedInventories.HandlePlaceAsync(
                playerA,
                new InstanceItems.PlaceItem(PlayerInventories.InventoryId(PlayerInventories.KalguurDisenchanting), 0, 0, 0, 0, 0, 0),
                bridge, OperationsSubsystem.Mapping, OperationsSubsystem.Disenchanting));
            Assert.Empty(invA.Items(PlayerInventories.Cursor));
            Assert.Empty(invA.Items(PlayerInventories.KalguurDisenchanting));

            invA.Add(PlayerInventories.Cursor, 0, 0, map);
            Assert.True(await VillageSharedInventories.HandlePlaceAsync(
                playerA,
                new InstanceItems.PlaceItem(PlayerInventories.InventoryId(PlayerInventories.KalguurMapping), 0, 0, 0, 0, 0, 0),
                bridge, OperationsSubsystem.Mapping, OperationsSubsystem.Disenchanting));
            Assert.Empty(invA.Items(PlayerInventories.Cursor));
            Assert.Empty(invA.Items(PlayerInventories.KalguurMapping));

            // 2. Character B in same account+league gets enter-sync packets for BOTH shared rows, while Hardcore char sees none.
            var syncB = VillageSharedInventories.BuildEnterSyncMessages(playerB, bridge).ToList();
            Assert.Equal(2, syncB.Count);
            Assert.Empty(VillageSharedInventories.BuildEnterSyncMessages(playerHC, bridge));

            var sharedDis = bridge.GetSharedInventoryItems(account, league, PlayerInventories.KalguurDisenchanting, catalog);
            var sharedMap = bridge.GetSharedInventoryItems(account, league, PlayerInventories.KalguurMapping, catalog);
            var placedRing = Assert.Single(sharedDis);
            Assert.True(placedRing.Id >= VillageSharedInventories.FirstSharedItemId);
            Assert.Single(sharedMap);

            // 3. Character B picks up Character A's ring from row 87 onto B's cursor; row 87 is now empty for both A and B.
            Assert.True(await VillageSharedInventories.HandlePickUpAsync(
                playerB,
                new InstanceItems.PickUpItem(PlayerInventories.InventoryId(PlayerInventories.KalguurDisenchanting), placedRing.Id, 0, 0, 0),
                bridge, OperationsSubsystem.Mapping, OperationsSubsystem.Disenchanting));
            Assert.Single(invB.Items(PlayerInventories.Cursor), i => i.Id == placedRing.Id);
            Assert.Empty(bridge.GetSharedInventoryItems(account, league, PlayerInventories.KalguurDisenchanting, catalog));
            invB.ClearRow(PlayerInventories.Cursor);

            // 4. Character B starts and completes Character A's queued map on device 0, then claims rewards & clears completed slot.
            await OperationsSubsystem.Mapping.HandleStartMappingAsync(playerB, new InstanceVillage.StartMappingCommand(0));
            Assert.Equal(VillageMappingService.DeviceStateRunning,
                bridge.ReadSnapshot(account, league)!.MapDevices.Single(d => d.DeviceIndex == 0).State);
            now += 3600;
            await OperationsSubsystem.TickOperationsAsync(playerB, 0.0);
            Assert.True(OperationsSubsystem.Rewards.HasAnyRewards(account, league, VillageRewardsService.SourceMapping, 0));
            await OperationsSubsystem.Rewards.HandleOpenRewardInventoryAsync(playerB, new(VillageRewardsService.SourceMapping, 0));
            await OperationsSubsystem.Rewards.HandleDiscardAllRewardsAsync(playerB);
            Assert.Empty(bridge.GetSharedInventoryItems(account, league, PlayerInventories.KalguurMapping, catalog));

            // 5. Legacy per-character migration: seed colliding (0, 0) items in legacy per-character rows on BOTH charA and charB
            //    plus an active DisenchantQueue referencing charA's legacy item ID!
            var legacyRingA = invA.Add(PlayerInventories.KalguurDisenchanting, 0, 0, ring);
            var legacyMapA = invA.Add(PlayerInventories.KalguurMapping, 0, 0, map);
            var legacyRingB = invB.Add(PlayerInventories.KalguurDisenchanting, 0, 0, ring);
            var legacyMapB = invB.Add(PlayerInventories.KalguurMapping, 0, 0, map);
            bridge.MutateSnapshot(account, league, snap =>
                (snap with { DisenchantQueue = [new VillageStore.DisenchantQueueRow(0, legacyRingA.Id, 500, 0, 120.0, 35.0)] }, true),
                persistNow: true);

            Assert.True(VillageSharedInventories.EnsureMigrated(playerA, bridge));
            Assert.True(VillageSharedInventories.EnsureMigrated(playerB, bridge));
            Assert.False(VillageSharedInventories.EnsureMigrated(playerA, bridge)); // Idempotent second call

            Assert.Empty(invA.Items(PlayerInventories.KalguurDisenchanting));
            Assert.Empty(invA.Items(PlayerInventories.KalguurMapping));
            Assert.Empty(invB.Items(PlayerInventories.KalguurDisenchanting));
            Assert.Empty(invB.Items(PlayerInventories.KalguurMapping));

            // Reload from SQLite after cache reset to prove full persistence and queue ID remapping.
            VillageTownService.Reset();
            var reloadedDis = bridge.GetSharedInventoryItems(account, league, PlayerInventories.KalguurDisenchanting, catalog);
            var reloadedMap = bridge.GetSharedInventoryItems(account, league, PlayerInventories.KalguurMapping, catalog);
            Assert.Equal(2, reloadedDis.Count);
            Assert.Equal(2, reloadedMap.Count);
            Assert.NotEqual((reloadedDis[0].X, reloadedDis[0].Y), (reloadedDis[1].X, reloadedDis[1].Y));
            Assert.NotEqual((reloadedMap[0].X, reloadedMap[0].Y), (reloadedMap[1].X, reloadedMap[1].Y));

            var reloadedQueue = Assert.Single(bridge.ReadSnapshot(account, league)!.DisenchantQueue);
            Assert.Equal(35.0, reloadedQueue.ElapsedSeconds);
            Assert.True(reloadedQueue.ItemId >= VillageSharedInventories.FirstSharedItemId);
            Assert.Contains(reloadedDis, i => i.Id == (uint)reloadedQueue.ItemId);
            Assert.NotEqual(legacyRingA.Id, (uint)reloadedQueue.ItemId);
            Assert.NotEqual(legacyRingB.Id, legacyMapA.Id + legacyMapB.Id + 999999u);
        }
        finally
        {
            VillageTownService.ClockUtcSeconds = prevClock;
            PlayerInventories.Forget(charA);
            PlayerInventories.Forget(charB);
            PlayerInventories.Forget(charHC);
            AccountStash.Forget(account);
            AccountStash.Forget(AccountStash.Key(account, otherLeague));
            VillageTownService.Reset();
            OperationsSubsystem.SetHost(OperationsSubsystem.DefaultHost);
            if (prevLogic is not null) Program.SetGameLogic(prevLogic);
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    sealed class SimulatedCrashException() : Exception("simulated mid-transfer crash");

    [Fact]
    public void Gold_transfers_are_crash_consistent_across_pinned_stash_rollbacks_and_two_phase_recovery()
    {
        OperationsData.EnsureLoaded();
        TestEnvironment.OpenOwnSaves("settlers-9c-gold-crash");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string account = "GoldAcc" + suffix;
        string league = "Standard";
        string charName = "GoldChar" + suffix;
        string splitDir = Path.Combine(Path.GetTempPath(), $"localexile-settlers-9c-split-{suffix}");
        Directory.CreateDirectory(splitDir);
        var prevClock = VillageTownService.ClockUtcSeconds;
        var prevLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        try
        {
            long now = 1_760_200_000L;
            VillageTownService.ClockUtcSeconds = () => now;
            VillageTownService.Reset();

            var catalog = Program.Items;
            var player = MakePlayer(account, charName, league);
            Program.DriveByServer(player, charName);
            var stash = AccountStash.For(account, catalog);
            stash.AddGold(100_000);

            var state = VillageTownService.GetState(account, league);
            lock (state.Gate)
            {
                state.TreasuryGold = 25_000;
                state.LastSimulatedUtc = now;
                VillageTownService.SaveLocked(state);
            }

            // 1. Pinned session: Deposit & Withdraw commit BOTH stash_saves.gold AND village_towns.treasury_gold
            //    immediately on SQLite before UnpinAndFlushSession (zero crash dupe or loss on hard crash).
            Saves.PinSession(charName, account, league);
            try
            {
                var dep = VillageGoldLedger.Deposit(player, 40_000);
                Assert.Equal(40_000u, dep.ActualAmount);
                Assert.Equal(60_000u, dep.PlayerGoldAfter);

                // Inspect raw SQLite rows while still pinned!
                Assert.Equal(60_000u, SaveRows.LoadStash(Saves.Db, account)!.Gold);
                Assert.Equal(65_000L, VillageStore.Load(Saves.Db, account, league)!.Town.TreasuryGold);

                var wdr = VillageGoldLedger.Withdraw(player, 15_000);
                Assert.Equal(15_000u, wdr.ActualAmount);
                Assert.Equal(75_000u, wdr.PlayerGoldAfter);

                Assert.Equal(75_000u, SaveRows.LoadStash(Saves.Db, account)!.Gold);
                Assert.Equal(50_000L, VillageStore.Load(Saves.Db, account, league)!.Town.TreasuryGold);

                // 2. Write failure mid-transaction rolls back BOTH AccountStash and VillageTownState (in-memory and on-disk).
                using (var guard = Saves.Db.Command("CREATE TEMP TRIGGER refuse_town_update BEFORE UPDATE ON village_towns BEGIN SELECT RAISE(ABORT, 'disk full'); END"))
                    guard.ExecuteNonQuery();
                try
                {
                    Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => VillageGoldLedger.Deposit(player, 10_000));
                }
                finally
                {
                    using var drop = Saves.Db.Command("DROP TRIGGER refuse_town_update");
                    drop.ExecuteNonQuery();
                }

                // Total gold strictly conserved (75,000 + 50,000 = 125,000).
                Assert.Equal(75_000u, SaveRows.LoadStash(Saves.Db, account)!.Gold);
                Assert.Equal(50_000L, VillageStore.Load(Saves.Db, account, league)!.Town.TreasuryGold);
                Assert.Equal(75_000u, AccountStash.For(account, catalog).Gold);
                lock (state.Gate) Assert.Equal(50_000u, state.TreasuryGold);
            }
            finally { Saves.UnpinAndFlushSession(charName, account, league); }

            // 3. Two-phase crash recovery across independent databases (AccountStash in Saves.Db, VillageStore in splitDb):
            //    Simulate crashes between Phase 1 -> 2 and Phase 2 -> 3 for BOTH Deposit and Withdraw!
            using var splitDb = new SaveDatabase(Path.Combine(splitDir, "village.db"));
            VillageTownService.Reset();
            var splitState = VillageTownService.GetState(account, league, splitDb);
            lock (splitState.Gate)
            {
                splitState.TreasuryGold = 50_000;
                splitState.LastSimulatedUtc = now;
                VillageTownService.SaveLocked(splitState, splitDb);
            }
            // Total gold invariant = 75,000 (stash) + 50,000 (treasury) = 125,000.

            // 3a. Deposit crashes AFTER Phase 1 (intent written), BEFORE Phase 2 (stash debit) -> rolls back cleanly.
            Assert.Throws<SimulatedCrashException>(() => VillageGoldLedger.DepositTwoPhase(
                splitState, AccountStash.For(account, catalog), splitDb, 20_000, account, charName, account, league, now,
                onAfterPhase1: _ => throw new SimulatedCrashException()));
            VillageTownService.Reset();
            AccountStash.Forget(account);
            var recovered3a = VillageTownService.GetState(account, league, splitDb);
            Assert.Equal(75_000u, AccountStash.For(account, catalog).Gold);
            Assert.Equal(50_000u, recovered3a.TreasuryGold);
            Assert.Null(recovered3a.PendingGoldTransfer);
            // Idempotent re-run:
            lock (recovered3a.Gate) Assert.False(VillageGoldLedger.ReconcilePendingLocked(recovered3a, AccountStash.For(account, catalog), splitDb));
            Assert.Equal(125_000u, AccountStash.For(account, catalog).Gold + recovered3a.TreasuryGold);

            // 3b. Deposit crashes AFTER Phase 2 (stash debited + receipted), BEFORE Phase 3 (treasury credit) -> rolls forward cleanly!
            Assert.Throws<SimulatedCrashException>(() => VillageGoldLedger.DepositTwoPhase(
                recovered3a, AccountStash.For(account, catalog), splitDb, 20_000, account, charName, account, league, now,
                onAfterPhase2: _ => throw new SimulatedCrashException()));
            VillageTownService.Reset();
            AccountStash.Forget(account);
            var recovered3b = VillageTownService.GetState(account, league, splitDb);
            Assert.Equal(55_000u, AccountStash.For(account, catalog).Gold);
            Assert.Equal(70_000u, recovered3b.TreasuryGold);
            Assert.Null(recovered3b.PendingGoldTransfer);
            Assert.Equal(125_000u, AccountStash.For(account, catalog).Gold + recovered3b.TreasuryGold);

            // 3c. Withdraw crashes AFTER Phase 1 (treasury reserved + intent written), BEFORE Phase 2 (stash credit) -> rolls back cleanly!
            Assert.Throws<SimulatedCrashException>(() => VillageGoldLedger.WithdrawTwoPhase(
                recovered3b, AccountStash.For(account, catalog), splitDb, 30_000, account, charName, account, league, now,
                onAfterPhase1: _ => throw new SimulatedCrashException()));
            VillageTownService.Reset();
            AccountStash.Forget(account);
            var recovered3c = VillageTownService.GetState(account, league, splitDb);
            Assert.Equal(55_000u, AccountStash.For(account, catalog).Gold);
            Assert.Equal(70_000u, recovered3c.TreasuryGold);
            Assert.Null(recovered3c.PendingGoldTransfer);
            Assert.Equal(125_000u, AccountStash.For(account, catalog).Gold + recovered3c.TreasuryGold);

            // 3d. Withdraw crashes AFTER Phase 2 (treasury reserved AND stash credited + receipted), BEFORE Phase 3 -> completes cleanly!
            Assert.Throws<SimulatedCrashException>(() => VillageGoldLedger.WithdrawTwoPhase(
                recovered3c, AccountStash.For(account, catalog), splitDb, 30_000, account, charName, account, league, now,
                onAfterPhase2: _ => throw new SimulatedCrashException()));
            VillageTownService.Reset();
            AccountStash.Forget(account);
            var recovered3d = VillageTownService.GetState(account, league, splitDb);
            Assert.Equal(85_000u, AccountStash.For(account, catalog).Gold);
            Assert.Equal(40_000u, recovered3d.TreasuryGold);
            Assert.Null(recovered3d.PendingGoldTransfer);
            Assert.Equal(125_000u, AccountStash.For(account, catalog).Gold + recovered3d.TreasuryGold);
        }
        finally
        {
            VillageTownService.ClockUtcSeconds = prevClock;
            PlayerInventories.Forget(charName);
            AccountStash.Forget(account);
            VillageTownService.Reset();
            OperationsSubsystem.SetHost(OperationsSubsystem.DefaultHost);
            if (prevLogic is not null) Program.SetGameLogic(prevLogic);
            TestEnvironment.ReleaseOwnSaves();
            if (Directory.Exists(splitDir)) Directory.Delete(splitDir, recursive: true);
        }
    }

    [Fact]
    public async Task Kingsmarch_entry_preunlocks_Raulf_and_gold_quest_reward_credits_account_balance()
    {
        TestEnvironment.OpenOwnSaves("settlers-raulf-gold-reward");
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string account = "GoldAcc" + suffix;
        string league = "Standard";
        string charName = "GoldChar" + suffix;
        var prevLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        using var npcLeagueHook = GameEvents.NpcUsesLeagueFlags.Add("Settlers", KaruiShoresIntro.UsesNpcLeagueFlags);
        var player = MakePlayer(account, charName, league);
        player.LeagueModule = new(new GameServer.Core.Accounts.League("settlers-raulf-test", league, false, false),
            new HashSet<string>(["Game", "Settlers", "Vendors"]));
        try
        {
            Program.DriveByServer(player, charName);
            await KaruiShoresIntro.OnPlayerEnteredAsync(player);

            var catalog = Program.Items;
            var inv = PlayerInventories.For(charName, catalog);
            var stash = Game.PersonalStashOf(player);
            Assert.Contains(KaruiShoresIntro.LqfRecruitHired, player.Character.LeagueQuestFlags);
            Assert.Contains(KaruiShoresIntro.LqfRecruitHired, stash.LeagueQuestFlags);

            var raulf = Game.Npcs.Find("Metadata/NPC/League/Kalguur/VillageRecruiter");
            Assert.NotNull(raulf);
            const uint raulfEntityId = 1001u;
            lock (player.Npcs) player.Npcs[raulfEntityId] = new SpawnedNpc(raulf!, 100, 100);
            player.TalkingTo = raulfEntityId;

            Assert.True(await Game.OfferNpcReward(player, 129));
            Assert.Equal(129, player.NpcRewardOffer);
            var rewardEntry = Assert.Single(player.NpcRewardItems);
            Assert.Equal((ushort)2000, rewardEntry.Value.StackSize);
            uint goldBefore = stash.Gold;

            // Socket-claim (C->S 0x0089) must refuse gold rewards without crediting gold or closing the offer.
            uint mainInvId = PlayerInventories.InventoryId(PlayerInventories.MainInventory);
            await VendorsFeature.BuyAndSocketFromShop(player, new InstanceNpcs.BuyAndSocket(rewardEntry.Key, mainInvId, 999u, 0, 0, 0));
            Assert.Equal(goldBefore, stash.Gold);
            Assert.Equal(129, player.NpcRewardOffer);

            // Real NPC reward claim (C->S 0x0088) credits account gold balance directly instead of placing a bag item.
            await VendorsFeature.BuyFromShop(player, new InstanceNpcs.Buy(rewardEntry.Key, mainInvId, 0, 0, 0, 0, 0));
            Assert.Equal(goldBefore + 2000u, stash.Gold);
            Assert.Contains(733, player.Character.LeagueQuestFlags);
            Assert.Contains(733, stash.LeagueQuestFlags);
            Assert.Null(player.NpcRewardOffer);
            Assert.Empty(player.NpcRewardItems);
            Assert.Equal(0u, player.TalkingTo);
            Assert.DoesNotContain(inv.Items(PlayerInventories.MainInventory),
                i => catalog.ByHash(i.Item.TypeHash)?.Class == ItemDrops.GoldClass);

            // Second attempt must be rejected both at the NPC offer layer and atomically in ClaimGold.
            player.TalkingTo = raulfEntityId;
            Assert.False(await Game.OfferNpcReward(player, 129));
            Assert.Null(QuestRewardCatalog.ClaimGold(charName, null, null, stash, 2000u, 733, stash));
            Assert.Equal(goldBefore + 2000u, stash.Gold);

            // Non-row InventoryId (0) via C->S 0x0088 and Ctrl-buy (C->S 0x008a) must also credit Gold quest rewards cleanly.
            foreach (bool useCtrlBuy in new[] { false, true })
            {
                string altSuffix = Guid.NewGuid().ToString("N")[..8];
                string altAccount = "GoldAlt" + altSuffix;
                string altChar = "GoldAltChar" + altSuffix;
                var altPlayer = MakePlayer(altAccount, altChar, league);
                altPlayer.LeagueModule = player.LeagueModule;
                try
                {
                    Program.DriveByServer(altPlayer, altChar);
                    await KaruiShoresIntro.OnPlayerEnteredAsync(altPlayer);
                    var altInv = PlayerInventories.For(altChar, catalog);
                    var altStash = Game.PersonalStashOf(altPlayer);
                    lock (altPlayer.Npcs) altPlayer.Npcs[raulfEntityId] = new SpawnedNpc(raulf!, 100, 100);
                    altPlayer.TalkingTo = raulfEntityId;

                    Assert.True(await Game.OfferNpcReward(altPlayer, 129));
                    var altOffer = Assert.Single(altPlayer.NpcRewardItems);
                    uint altGoldBefore = altStash.Gold;
                    if (useCtrlBuy)
                        await VendorsFeature.CtrlBuyFromShop(altPlayer, new InstanceNpcs.CtrlBuy(altOffer.Key, 0, 0, 0, 0));
                    else
                        await VendorsFeature.BuyFromShop(altPlayer, new InstanceNpcs.Buy(altOffer.Key, 0u, 0, 0, 0, 0, 0));

                    Assert.Equal(altGoldBefore + 2000u, altStash.Gold);
                    Assert.Contains(733, altPlayer.Character.LeagueQuestFlags);
                    Assert.Null(altPlayer.NpcRewardOffer);
                    Assert.Equal(0u, altPlayer.TalkingTo);
                    Assert.DoesNotContain(altInv.Items(PlayerInventories.MainInventory),
                        i => catalog.ByHash(i.Item.TypeHash)?.Class == ItemDrops.GoldClass);
                }
                finally
                {
                    VillageTownService.UntrackPlayer(altPlayer);
                    PlayerInventories.Forget(altChar);
                    AccountStash.Forget(AccountStash.Key(altAccount, league));
                }
            }
        }
        finally
        {
            VillageTownService.UntrackPlayer(player);
            PlayerInventories.Forget(charName);
            AccountStash.Forget(AccountStash.Key(account, league));
            VillageTownService.Reset();
            if (prevLogic is not null) Program.SetGameLogic(prevLogic);
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}
