using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class TownStabilityTests
{
    static TownWorker Worker(byte job, byte type, ushort wage = 0) => new()
    { WorkerId = job, AssignedJobRow = job, WagePerHour = wage, Skills = [new(type, 1)] };

    [Fact]
    public async Task Input_boundaries_finish_the_last_item_and_keep_the_whole_funded_interval_across_saves()
    {
        VillageData.LoadGameData();
        VillageTownService.Reset();
        try
        {
            foreach (byte job in new[] { VillageData.JobMiningFirst, VillageData.JobSmeltingFirst })
            foreach (long speed in new long[] { 192, 380, 1840, 3500, 10000, 10_000_000 })
            {
                var prod = VillageData.Productions.Single(p => p.JobRow == job);
                byte type = job == VillageData.JobMiningFirst ? VillageData.JobTypeMining : VillageData.JobTypeSmelting;
                var state = new VillageTownState("boundary", "Standard") { LastSimulatedUtc = 1_000_000, TreasuryGold = 10000 };
                state.Workers.Add(Worker(job, type, 360));
                state.Workers.Add(Worker(VillageData.JobFarmingFirst, VillageData.JobTypeFarming));
                state.FarmPlotCropResource[0] = VillageData.ResWheat;
                state.Resources[prod.InputResource!.Value] = 1;
                state.Resources[prod.OutputResource] = 107;
                state.ProductionProgress[prod.Row] = (uint)(prod.BaseProductionTime * 100 - 1);
                double mult = (double)speed / VillageWorkersAndEconomy.JobSpeedLocked(state, job, type);
                var settings = SettlersSettings.Default with { MiningSpeedMultiplier = mult, SmeltingSpeedMultiplier = mult };
                double funded = 0;
                bool Count(VillageTownState s, double seconds, long now) { if (ReferenceEquals(s, state)) funded += seconds; return false; }
                VillageTownService.OnSimulateTick += Count;
                try
                {
                    Assert.True(VillageTownService.SimulateLocked(state, 1_000_001, settings));
                    Assert.Equal(0u, state.Resources[prod.InputResource.Value]);
                    Assert.Equal(108u, state.Resources[prod.OutputResource]);
                    Assert.Equal(0u, state.ProductionProgress[prod.Row]);
                    Assert.Equal(1, funded, 8);
                    Assert.True(state.ProductionProgress[10] > 0);
                    Assert.Equal(0, VillageTownService.ComputeActiveWageSumLocked(state));
                    uint gold = state.TreasuryGold, remainder = state.GoldBurnRemainder;
                    VillageTownService.SimulateLocked(state, 1_000_061, settings);
                    Assert.Equal(gold, state.TreasuryGold);
                    Assert.Equal(remainder, state.GoldBurnRemainder);
                }
                finally { VillageTownService.OnSimulateTick -= Count; }
            }

            // Mining can create feedstock during a smelter's final-input boundary. Only its original ore is due now.
            var feeding = new VillageTownState("feeding", "Standard") { LastSimulatedUtc = 1_500_000, TreasuryGold = 10000 };
            feeding.Workers.Add(Worker(VillageData.JobMiningFirst, VillageData.JobTypeMining));
            feeding.Workers.Add(Worker(VillageData.JobSmeltingFirst, VillageData.JobTypeSmelting));
            var mine = VillageData.Productions.Single(p => p.JobRow == VillageData.JobMiningFirst);
            var smelt = VillageData.Productions.Single(p => p.JobRow == VillageData.JobSmeltingFirst);
            feeding.Resources[VillageData.ResPendingIron] = 10;
            feeding.Resources[VillageData.ResIronOre] = 1;
            feeding.Resources[VillageData.ResRefinedIron] = 107;
            feeding.ProductionProgress[mine.Row] = (uint)(mine.BaseProductionTime * 100 - 1);
            feeding.ProductionProgress[smelt.Row] = (uint)(smelt.BaseProductionTime * 100 - 1);
            VillageTownService.SimulateLocked(feeding, 1_500_001, SettlersSettings.Default with
            {
                MiningSpeedMultiplier = 384d / VillageWorkersAndEconomy.JobSpeedLocked(feeding, VillageData.JobMiningFirst, VillageData.JobTypeMining),
                SmeltingSpeedMultiplier = 192d / VillageWorkersAndEconomy.JobSpeedLocked(feeding, VillageData.JobSmeltingFirst, VillageData.JobTypeSmelting),
            });
            Assert.Equal(9u, feeding.Resources[VillageData.ResPendingIron]);
            Assert.Equal(1u, feeding.Resources[VillageData.ResIronOre]);
            Assert.Equal(108u, feeding.Resources[VillageData.ResRefinedIron]);

            // A completed voyage awaits the operations callback. Its small boundary steps can exhaust the guard;
            // the remaining time must survive both persistence and in-place transaction rollback.
            var limited = new VillageTownState("guard", "Standard") { LastSimulatedUtc = 2_000_000, TreasuryGold = 10000 };
            limited.Ships[0].State = 1; limited.Ships[0].PortRow = 1;
            limited.Ships[0].DepartedUtc = 2_000_000; limited.Ships[0].ArrivalUtc = 2_000_010;
            limited.Ships[0].ElapsedSeconds = 10;
            double total = 0;
            bool FinishVoyage(VillageTownState s, double seconds, long now)
            {
                if (s.Account != "guard") return false;
                total += seconds; s.Ships[0].State = 2; return true;
            }
            VillageTownService.OnSimulateTick += FinishVoyage;
            try
            {
                VillageTownService.SimulateLocked(limited, 2_000_001);
                var stored = VillageTownState.FromStoreSnapshot(limited.ToStoreSnapshot());
                var rollback = new VillageTownState("guard", "Standard");
                rollback.ApplyFromStoreSnapshot(stored.ToStoreSnapshot());
                VillageTownService.SimulateLocked(rollback, 2_000_001);
                Assert.Equal(1, total, 8); // a mutation in the same wall-clock second first drains the old interval
                VillageTownService.SimulateLocked(rollback, 2_000_002);
                Assert.Equal(2, total, 8);
            }
            finally { VillageTownService.OnSimulateTick -= FinishVoyage; }
        }
        finally { VillageTownService.Reset(); }
        await VerifyMutationOrderAcrossReload();
    }

    static async Task VerifyMutationOrderAcrossReload()
    {
        string path = Path.Combine(Path.GetTempPath(), $"town-order-{Guid.NewGuid():N}.db");
        var previousClock = VillageTownService.ClockUtcSeconds;
        using var wire = new SpellTotemExecutionTests.Wire();
        var player = new Player(new(1, "town", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character = { Account = "TownOrder", League = "Standard", Name = "TownOrder" },
            Connection = { LockstepClient = false, Session = new("town-order", wire.Stream, wire.Ciphers) }
        };
        Saves.Open(path);
        try
        {
            async Task<VillageTownState> Run(bool drainFirst, byte[] command, bool concurrent = false, bool disconnect = false,
                bool rewindClock = false)
            {
                VillageTownService.Reset();
                VillageTownService.ClockUtcSeconds = () => 1_003_600;
                var state = VillageTownService.GetState(player);
                state.Workers.Clear(); Array.Clear(state.Resources); Array.Clear(state.ProductionProgress);
                state.TreasuryGold = 100000; state.GoldBurnRemainder = 0;
                state.LastSimulatedUtc = 1_000_000; state.PendingSimulationSeconds = 0;
                byte[] jobs = [1, 6, 2, 7]; byte[] ranks = [4, 4, 3, 3];
                for (int i = 0; i < jobs.Length; i++)
                {
                    var worker = Worker(jobs[i], VillageData.Jobs[jobs[i]].JobType, 360);
                    worker.Skills = [new(VillageData.Jobs[jobs[i]].JobType, ranks[i])];
                    state.Workers.Add(worker);
                }
                state.Resources[0] = 12710; state.Resources[1] = 5040;
                state.Resources[5] = state.Resources[6] = 1;
                state.ProductionProgress[4] = 5986; state.ProductionProgress[3] = 5557;
                state.ProductionProgress[9] = 6683; state.ProductionProgress[8] = 5905;
                VillageTownService.SimulateLocked(state, 1_003_600, SettlersSettings.Default);
                Assert.True(state.PendingSimulationSeconds > 0);
                void Drain()
                {
                    int batches = 0;
                    while (state.PendingSimulationSeconds > 0 && batches++ < 10000)
                        VillageTownService.SimulateLocked(state, 1_003_600, SettlersSettings.Default);
                    Assert.Equal(0, state.PendingSimulationSeconds);
                }
                if (drainFirst) Drain();
                if (rewindClock) VillageTownService.ClockUtcSeconds = () => 1_003_599;
                var context = new CommandContext();
                var original = SynchronizationContext.Current;
                Task<bool[]> request;
                try
                {
                    SynchronizationContext.SetSynchronizationContext(context);
                    request = Task.WhenAll(concurrent
                        ? new[] { VillageWorkersAndEconomy.HandleCommandAsync(player, command),
                            VillageWorkersAndEconomy.HandleCommandAsync(player, new byte[] { 3, 3, 0 }) }
                        : new[] { VillageWorkersAndEconomy.HandleCommandAsync(player, command) });
                }
                finally { SynchronizationContext.SetSynchronizationContext(original); }
                if (!drainFirst)
                {
                    Assert.False(request.IsCompleted); // one bounded batch yielded before changing any worker
                    Assert.True(state.PendingSimulationSeconds > 0);
                    Assert.Equal(jobs, state.Workers.Select(w => w.AssignedJobRow));
                }
                if (disconnect) player.Closed = true;
                await context.Complete(request);
                Assert.All(await request, Assert.True);
                if (disconnect) Assert.Equal(6, state.Workers[1].AssignedJobRow);
                player.Closed = false;
                Drain();
                VillageTownService.Save(state);
                VillageTownService.Reset();
                var reloaded = VillageTownService.GetState(player);
                Assert.Equal(state.Resources, reloaded.Resources);
                Assert.Equal(state.TreasuryGold, reloaded.TreasuryGold);
                return reloaded;
            }
            foreach (byte[] command in new byte[][]
            {
                [3, 1, 0], // idle the iron smelter through the real command parser
                [2, 1], // firing the same worker also waits for older production
                [4, 0, VillageData.ResWheat],
                [0x19, 100, 0, 0, 0], // treasury withdrawal cannot rewrite the funded past
            })
            {
                var reference = await Run(drainFirst: true, command);
                var queued = await Run(drainFirst: false, command);
                Assert.Equal(1470u, reference.Resources[VillageData.ResRefinedIron]);
                Assert.Equal(reference.Resources, queued.Resources);
                Assert.Equal(reference.ProductionProgress, queued.ProductionProgress);
                Assert.Equal(reference.TreasuryGold, queued.TreasuryGold);
                Assert.Equal(reference.GoldBurnRemainder, queued.GoldBurnRemainder);
            }
            var serial = await Run(true, [3, 1, 0], concurrent: true);
            var simultaneous = await Run(false, [3, 1, 0], concurrent: true);
            Assert.Equal(serial.Resources, simultaneous.Resources);
            Assert.Equal(serial.TreasuryGold, simultaneous.TreasuryGold);
            Assert.Equal(serial.Workers.Select(w => w.AssignedJobRow), simultaneous.Workers.Select(w => w.AssignedJobRow));
            var beforeRewind = await Run(true, [3, 1, 0], rewindClock: true);
            var afterRewind = await Run(false, [3, 1, 0], rewindClock: true);
            Assert.Equal(beforeRewind.Resources, afterRewind.Resources);
            Assert.Equal(beforeRewind.ProductionProgress, afterRewind.ProductionProgress);
            Assert.Equal(beforeRewind.TreasuryGold, afterRewind.TreasuryGold);
            Assert.Equal(beforeRewind.GoldBurnRemainder, afterRewind.GoldBurnRemainder);
            await Run(false, [3, 1, 0], disconnect: true);
        }
        finally
        {
            player.Closed = true; VillageTownService.Reset(); VillageTownService.ClockUtcSeconds = previousClock;
            TestEnvironment.ReleaseSaves(path);
        }
    }

    sealed class CommandContext : SynchronizationContext
    {
        readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> work = new();
        readonly SemaphoreSlim ready = new(0);
        public override void Post(SendOrPostCallback callback, object? state)
        { work.Enqueue((callback, state)); ready.Release(); }
        public async Task Complete(Task command)
        {
            using var stop = new CancellationTokenSource();
            try
            {
                int steps = 0;
                while (!command.IsCompleted)
                {
                    var next = ready.WaitAsync(stop.Token);
                    if (await Task.WhenAny(command, next) == command) break;
                    await next;
                    Assert.True(++steps < 10000);
                    Assert.True(work.TryDequeue(out var item));
                    var previous = Current;
                    SetSynchronizationContext(this);
                    try { item.Callback(item.State); }
                    finally { SetSynchronizationContext(previous); }
                }
                await command;
            }
            finally { stop.Cancel(); }
        }
    }

    [Fact]
    public async Task Village_sync_deduplicates_clock_only_changes_but_keeps_forced_entry_and_each_viewer()
    {
        VillageData.LoadGameData();
        string path = Path.Combine(Path.GetTempPath(), $"settlers-wire-{Guid.NewGuid():N}.db");
        var previousClock = VillageTownService.ClockUtcSeconds;
        var outgoing = Program.Outgoing;
        using var firstWire = new SpellTotemExecutionTests.Wire();
        using var secondWire = new SpellTotemExecutionTests.Wire();
        var first = new Player(new(1, "town", 1000, 1000, 100, 100, null, []), 1, 1)
        { Character = { Account = "TownSync", League = "Standard", Name = "TownFirst" },
            Connection = { LockstepClient = false, Session = new("town-first", firstWire.Stream, firstWire.Ciphers) } };
        var second = new Player(first.Layout, 1, 1)
        { Character = { Account = "TownSync", League = "Standard", Name = "TownSecond" },
            Connection = { LockstepClient = false, Session = new("town-second", secondWire.Stream, secondWire.Ciphers) } };
        var sent = new List<Player>();
        Program.Outgoing = (p, bytes) =>
        {
            outgoing?.Invoke(p, bytes);
            if (bytes.Length > 5 && bytes[0] == 2 && bytes[1] == 0xc9 && bytes[2] == InstanceVillage.RulesetRow
                && bytes[3] is >= 0x80 and < 0xc0
                && bytes[5] == (byte)InstanceVillage.ServerOp.FullVillageState) sent.Add(p);
        };
        Saves.Open(path); VillageTownService.Reset();
        try
        {
            long now = 3_000_000;
            VillageTownService.ClockUtcSeconds = () => now;
            var state = VillageTownService.GetState(first);
            int notified = 0;
            VillageTownService.OnStateSynced += (_, _) => { notified++; return Task.CompletedTask; };
            await VillageTownService.SyncStateAsync(first);
            for (int i = 0; i < 8; i++)
            {
                now++; state.LastSimulatedUtc = now;
                await VillageTownService.SyncStateAsync(first);
            }
            Assert.Single(sent);
            Assert.Equal(9, notified);
            state.Resources[VillageData.ResIronOre]++;
            await VillageTownService.SyncStateAsync(first);
            Assert.Equal(2, sent.Count);
            await VillageTownService.SyncFullAsync(first);
            await VillageTownService.SyncFullAsync(first);
            Assert.Equal(4, sent.Count);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => VillageTownService.SyncStateAsync(first)));
            Assert.Equal(4, sent.Count);
            await VillageTownService.SyncStateAsync(second);
            Assert.Same(second, sent[^1]);
            Assert.Equal(5, sent.Count);
        }
        finally
        {
            first.Closed = second.Closed = true;
            Program.Outgoing = outgoing;
            VillageTownService.ClockUtcSeconds = previousClock;
            VillageTownService.Reset();
            TestEnvironment.ReleaseSaves(path);
        }
    }
}
