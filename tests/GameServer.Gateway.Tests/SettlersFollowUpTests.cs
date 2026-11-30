using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Settlers;
using GameServer.Modules.Settlers.Operations;
using GameServer.Modules.Settlers.Town;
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
}
