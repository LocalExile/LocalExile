using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>
/// Kingsmarch Atlas Runners (3 map devices backed by <c>KalguurMapping1</c> inventory row 88, 12 slots x 3 devices).
/// <para>
/// Implements exact 3.29.3c T1–T17 simulation formulas from <c>Client/Game.exe</c> (<c>0x1424c7140</c>, <c>0x1424c7580</c>,
/// <c>0x1424c6880</c>), Bandit Lord capture ambush (Sasan in Abandoned Port), and map loot generation into <c>village_reward_items</c>.
/// All state flows exclusively through <see cref="IOperationsHost"/> using <c>town-idle</c>'s exact <c>MapSummaryBlob</c>
/// JSON schema and state enum (<c>3 = Kidnapped</c>), with in-memory progress updates (<c>persistNow: false</c>) during active runs.
/// </para>
/// </summary>
public sealed class VillageMappingService(IOperationsHost host)
{
    // Matches town-idle VillageTownState.TownMapDevice.State enum (0=Idle, 1=Running, 2=Paused/Done, 3=Kidnapped).
    public const int DeviceStateIdle = 0;
    public const int DeviceStateRunning = 1;
    public const int DeviceStateKidnapped = 3;

    // MapDeviceState StateFlags1 (+0x15) bits (live-verified 3.29.3d):
    // bit 0 = isStopped (1 = stopped/idle showing OPEN MAP; 0 = running showing EXIT MAP + SUSPEND MAPPING),
    // bit 1 = pause after current map, bit 2 = failed/lost mapper ack needed.
    public const byte FlagStopped = 0x01;
    public const byte FlagPauseAfterCurrent = 0x02;
    public const byte FlagFailedAckPending = 0x04;

    /// <summary>
    /// Item header flag bit 3 (reader <c>0x1421f2d00</c> → item <c>+0x2b</c>) on the map a device is running.
    /// KalguurMapRunnersWindow::Update (<c>0x14053d426</c>) treats the map in slot X == completed count as the running
    /// one only when the item has <c>+0x2b</c>, <c>+0x2e</c> or <c>+0x30</c> set (the in-use trio the inventory code
    /// also checks at <c>0x1402ca4a4</c>). Without it the window shows no highlight, timer or "Map Completion" tooltip.
    /// Header flags are not saved with the item, so the flag is applied when row 88 is sent.
    /// </summary>
    public const ushort RunningMapHeaderFlag = 0x0008;

    public static Item WithRunningFlag(Item item, bool on) => item with
    {
        HeaderFlags = on ? (ushort)(item.HeaderFlags | RunningMapHeaderFlag)
            : (ushort)(item.HeaderFlags & ~RunningMapHeaderFlag),
    };

    /// <summary>Row 88 items as the client must see them: the running (or kidnapped) device's active map is
    /// flagged.</summary>
    public static IReadOnlyList<InventoryItem> MarkRunningMaps(IReadOnlyList<InventoryItem> items,
        VillageStore.TownSnapshot? snap)
    {
        if (snap is null) return items;
        var active = snap.MapDevices
            .Where(d => d.State is DeviceStateRunning or DeviceStateKidnapped && d.ActiveMapSlot >= 0)
            .Select(d => (X: d.ActiveMapSlot, Y: d.DeviceIndex))
            .ToHashSet();
        if (active.Count == 0) return items;
        return [.. items.Select(i => active.Contains((i.X, i.Y))
            ? i with { Item = WithRunningFlag(i.Item, true) } : i)];
    }

    /// <summary>A running map given a new id by <see cref="SwapRunningMap"/>, to be sent once that commit is
    /// made.</summary>
    sealed record RunningMapSwap(uint OldId, InventoryItem Item);

    /// <summary>
    /// For the mutation that starts or ends a run on (<paramref name="slotX"/>, <paramref name="deviceIdx"/>): gives
    /// that map a new id in the same commit as the device's state (only its saved record changes), so the client takes
    /// the remove + add sent afterwards as the map being replaced, with the running flag on or off. Null, and
    /// <paramref name="next"/> unchanged, when the slot holds no readable map.
    /// </summary>
    static RunningMapSwap? SwapRunningMap(ref VillageStore.TownSnapshot next, int deviceIdx,
        int slotX, ItemCatalog catalog)
    {
        if (slotX < 0 || VillageSharedInventories.RenameSavedMap(next, slotX, deviceIdx, catalog) is not { } renamed)
            return null;
        next = renamed.Next;
        return new(renamed.OldId, renamed.Renamed);
    }

    /// <summary>
    /// One run of a device. Every start gives its map a new id, so a run that ended (or whose map was swapped) while
    /// its outcome was being rolled no longer matches.
    /// </summary>
    readonly record struct MapRun(int Slot, long StartedUtc, uint? MapId)
    {
        public static MapRun Of(VillageStore.TownSnapshot snap, VillageStore.MapDeviceRow dev) => new(
            dev.ActiveMapSlot, dev.MapStartedUtc,
            VillageSharedInventories.SavedMapId(snap, dev.ActiveMapSlot, dev.DeviceIndex));
    }

    static VillageStore.TownSnapshot WithDevice(VillageStore.TownSnapshot snap, VillageStore.MapDeviceRow dev) =>
        snap with
        {
            MapDevices = [.. snap.MapDevices.Where(d => d.DeviceIndex != dev.DeviceIndex).Append(dev)
                .OrderBy(d => d.DeviceIndex)],
        };

    /// <summary>The snapshot without the workers <paramref name="lost"/> picks, and their list indices, highest
    /// first.</summary>
    static (VillageStore.TownSnapshot Next, List<int> Indices) WithoutWorkers(
        VillageStore.TownSnapshot snap, Func<VillageStore.WorkerRow, bool> lost)
    {
        var workers = snap.Workers.ToList();
        var indices = new List<int>();
        for (int i = workers.Count - 1; i >= 0; i--)
        {
            if (!lost(workers[i])) continue;
            indices.Add(i);
            workers.RemoveAt(i);
        }
        return (indices.Count == 0 ? snap : snap with { Workers = workers }, indices);
    }

    static bool IsMapper(VillageStore.WorkerRow worker, int deviceIdx) =>
        worker.Status == 0 && worker.AssignedJob == OperationsData.JobMappingFirst + deviceIdx;

    /// <summary>A run's start or end in row 88: the map's new id. None when the map is not in the row.</summary>
    static RowChange[] RunRows(int deviceIdx, RunningMapSwap? swap, bool running) => swap is null ? [] :
        [new(PlayerInventories.KalguurMapping, [swap.OldId],
            [swap.Item with { Item = WithRunningFlag(swap.Item.Item, running) }],
            $"0x00bf village mapping slot {swap.Item.X} on device {deviceIdx} running={running}")];

    static Task SendMapNameAsync(Player player, int deviceIdx, string mapName) =>
        TrySendAsync(player, InstanceVillage.MapDeviceCurrentMapName((byte)deviceIdx, mapName),
            $"0x02c9 village MapDeviceCurrentMapName(device={deviceIdx}, '{mapName}')");

    WorkerListChange[] LostWorkers(List<int> lost) => lost.Count == 0 ? [] : [new(host)];

    /// <summary>Tells the player of lost workers by their list indices. The client's next worker command names one by
    /// its index too, so this waits for no other output.</summary>
    static async Task SendLostWorkersAsync(Player player, IReadOnlyList<int> lost)
    {
        foreach (int idx in lost)
            if (idx <= byte.MaxValue)
                await TrySendAsync(player, InstanceVillage.RemoveWorker((byte)idx),
                    $"0x02c9[0x06] village RemoveWorker({idx})");
    }

    static Task TrySendAsync(Player player, byte[] packet, string label) =>
        VillageSharedInventories.TryOutputAsync(player, label, () => Send(player, packet, label));

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Exact match to town-idle's VillageTownState.MapSummaryBlob.
    sealed record MapSummaryBlob(uint Elapsed, uint Total, byte F1, byte F2, List<byte> Percents, string CurrentMapName, string? Extra, double? PendingSec = null);

    // Extra run simulation parameters stored cleanly inside MapSummaryBlob.Extra.
    sealed record MapRunExtra(
        int MapTier,
        int MapIIQ,
        int MinPct,
        int MaxPct,
        int DeathChancePct,
        double ElapsedProgress,
        double ProgressPerSecond);

    sealed record DeviceSummary(
        string CurrentMapName,
        byte[] CompletionPercents,
        bool PauseAfterCurrent,
        bool FailedAckPending,
        int MapTier,
        int MapIIQ,
        int MinPct,
        int MaxPct,
        int DeathChancePct,
        uint ProgressTarget,
        double ElapsedProgress,
        double ProgressPerSecond,
        double PendingFundedSeconds = 0.0);

    /// <summary>Exact map difficulty % (<c>0x1424c7140</c>).</summary>
    public static int ComputeDifficultyPercent(Item mapItem, int tier, ItemCatalog catalog)
    {
        OperationsData.EnsureLoaded();
        int explicitModCount = 0;
        int mapIIQ = mapItem.Quality;
        int bonusFromStats = 0;

        var bonusByStat = OperationsData.MappingBonusStats;
        foreach (var mod in mapItem.Mods)
        {
            if (mod.Section == ModSection.Explicit) explicitModCount++;
            if (catalog.Mods.ByHash(mod.Hash) is not { } def) continue;
            for (int i = 0; i < def.Stats.Count && i < mod.Values.Count; i++)
            {
                uint statId = def.Stats[i].Id;
                int val = mod.Values[i];
                if (val == 0) continue;
                if (statId == Stat.MapItemDropQuantityPlusPct) mapIIQ += val;
                for (int b = 0; b < bonusByStat.Length; b++)
                    if (bonusByStat[b].StatId == statId) bonusFromStats += bonusByStat[b].PercentChance;
            }
        }

        int scaledIIQ = (mapIIQ * (100 + OperationsData.MappingModEffectPct)) / 100;
        int t16Bonus = tier >= 16 && OperationsData.MappingTier16EldritchOrMaven != 0 ? 25 : 0;
        return Math.Max(0, scaledIIQ + bonusFromStats + t16Bonus + explicitModCount * 10);
    }

    /// <summary>Exact T1–T17 completion range, run time, progress rate, and death chance (<c>0x1424c7580</c>, <c>0x1424c6880</c>).</summary>
    public static (int MinPct, int MaxPct, uint ProgressTarget, double ProgressPerSec, int DeathChancePct) ComputeRunOutcome(
        int tier,
        int diffPct,
        int teamPower,
        int mappingSpeedStat,
        double speedMultiplier,
        double deathChanceMultiplier)
    {
        OperationsData.EnsureLoaded();
        var tierRow = OperationsData.MappingTierFor(tier);
        double ratio = Math.Pow((tierRow.BaseDifficulty + 100.0) / (diffPct + 100.0), 0.95)
            * Math.Pow(Math.Max(1.0, teamPower) / Math.Max(1.0, tierRow.BasePower), 1.2)
            * 0.9;

        int pct = (int)Math.Round(ratio * 100.0);
        int minPct = (pct * 50) / 100;
        int maxPct = (pct * 150) / 100;

        int runTimeSec = (int)Math.Max(1, Math.Round(tierRow.BaseTime * Math.Pow(1.0 + diffPct * 0.01, 0.5)));
        uint progressTarget = (uint)(runTimeSec * 100);
        double progressPerSec = Math.Max(1.0, ((teamPower + 100.0) * (100.0 + mappingSpeedStat) / 100.0) * Math.Max(0.01, speedMultiplier));

        int baseDeath = Math.Clamp((int)Math.Round((1.0 - Math.Pow(Math.Max(ratio, 0.0001), 0.25)) * 100.0), 1, 100);
        int scaledDeath = deathChanceMultiplier <= 0 ? 0 : Math.Clamp((int)Math.Round(baseDeath * deathChanceMultiplier), 1, 100);
        return (minPct, maxPct, progressTarget, progressPerSec, scaledDeath);
    }

    // The town can publish or checkpoint between funding the device and resolving its next map.
    // Project only that device's paid seconds. Reading the timer must never consume them.
    internal static uint FundedProgress(Town.TownMapDevice device)
    {
        if (device.PendingFundedSeconds <= 0) return device.TimerElapsed;
        var extra = ParseRunExtra(device.SummaryJson);
        double progress = extra?.ElapsedProgress ?? device.TimerElapsed;
        double rate = extra?.ProgressPerSecond ?? 100.0;
        return (uint)Math.Clamp(Math.Round(progress + rate * device.PendingFundedSeconds), 0, device.TimerTotal);
    }

    public static InstanceVillage.MapDeviceState[] BuildMapDeviceStates(VillageStore.TownSnapshot snap, ulong nowUtc)
    {
        var states = new InstanceVillage.MapDeviceState[OperationsData.MapDeviceCount];
        for (int i = 0; i < states.Length; i++)
            states[i] = new InstanceVillage.MapDeviceState(0, 0, FlagStopped, 0, []);

        foreach (var d in snap.MapDevices)
        {
            if (d.DeviceIndex < 0 || d.DeviceIndex >= states.Length) continue;
            var summary = ParseSummary(d.SummaryJson);
            byte flags1 = BuildFlags1(d.State == DeviceStateRunning, summary.PauseAfterCurrent, summary.FailedAckPending);
            uint target = d.State != DeviceStateRunning ? 0 :
                summary.ProgressTarget > 0 ? summary.ProgressTarget : (uint)Math.Max(0, d.MapDurationSeconds * 100);
            uint elapsed = d.State == DeviceStateRunning
                ? (uint)Math.Clamp(Math.Round(summary.ElapsedProgress + summary.PendingFundedSeconds * summary.ProgressPerSecond), 0, target)
                : 0u;
            states[d.DeviceIndex] = new InstanceVillage.MapDeviceState(
                elapsed,
                target,
                flags1,
                (byte)(summary.PauseAfterCurrent ? 1 : 0),
                summary.CompletionPercents);
        }
        return states;
    }

    public static (byte Slot1Based, byte Flag) GetMapKidnapState(VillageStore.TownSnapshot snap)
    {
        foreach (var d in snap.MapDevices)
            if (d.BossAmbushPending && d.State == DeviceStateKidnapped && d.DeviceIndex is >= 0 and < OperationsData.MapDeviceCount)
                return ((byte)(d.DeviceIndex + 1), 0);
        return (0, 0);
    }

    public string? ValidatePlacement(Player player, Item item)
    {
        var baseType = ItemsFor(player).ByHash(item.TypeHash);
        if (baseType is null) return "unknown item type";
        if (baseType.Class is not (MapDevice.MapClass or MapDevice.MapKeyClass))
            return "only Maps can be placed into Kingsmarch Atlas Runner map devices";
        return null;
    }

    public Task OnInventoryChangedAsync(Player player) => Task.CompletedTask;

    public async Task SyncCurrentMapNamesAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        var snap = host.ReadSnapshot(account, league);
        var names = new string[OperationsData.MapDeviceCount];
        Array.Fill(names, "");
        if (snap is not null)
        {
            foreach (var d in snap.MapDevices)
                if (d.DeviceIndex >= 0 && d.DeviceIndex < names.Length && d.State == DeviceStateRunning)
                    names[d.DeviceIndex] = ParseSummary(d.SummaryJson).CurrentMapName;
        }

        for (int i = 0; i < names.Length; i++)
            await Send(player, InstanceVillage.MapDeviceCurrentMapName((byte)i, names[i]),
                $"0x02c9 village MapDeviceCurrentMapName(device={i}, '{names[i]}')");
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0c</c>: StartMapping.</summary>
    public async Task<bool> HandleStartMappingAsync(Player player, InstanceVillage.StartMappingCommand cmd)
    {
        if (cmd.MapDeviceIndex >= OperationsData.MapDeviceCount) return true;
        var (account, league) = VillageStore.ScopeOf(player);

        // Settle the existing devices before the new one starts accruing funded time.
        host.SimulateToNow(account, league);
        OperationsData.EnsureLoaded();
        VillageSharedInventories.EnsureMigrated(player, host);
        StartedRun? started = null;
        var turn = VillageOutput.Commit(host, player, account, league, () =>
            (started = StartNextMap(account, league, cmd.MapDeviceIndex, ItemsFor(player), clearPause: true))?.Rows);
        if (turn is null) return true;
        using (turn)
        {
            await turn.Ready;
            await turn.SendAllAsync();
            if (OperationsSubsystem.IsVillageArea(player))
                await SendMapNameAsync(player, cmd.MapDeviceIndex, started!.MapName);
        }
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0d</c>: StopMappingImmediate (Exit Map).</summary>
    public async Task<bool> HandleStopMappingImmediateAsync(Player player, InstanceVillage.StopMappingImmediateCommand cmd)
    {
        if (cmd.MapDeviceIndex >= OperationsData.MapDeviceCount) return true;
        var (account, league) = VillageStore.ScopeOf(player);

        var catalog = ItemsFor(player);
        RunningMapSwap? swap = null;
        bool Stop() => host.MutateSnapshot(account, league, snap =>
        {
            var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == cmd.MapDeviceIndex);
            if (dev is null || dev.State != DeviceStateRunning) return (null, false);
            var summary = ParseSummary(dev.SummaryJson) with
            {
                CurrentMapName = "", PauseAfterCurrent = false, ElapsedProgress = 0, ProgressTarget = 0,
                PendingFundedSeconds = 0,
            };
            var next = WithDevice(snap, dev with
            {
                State = DeviceStateIdle,
                ActiveMapSlot = -1,
                MapStartedUtc = 0,
                MapDurationSeconds = 0,
                SummaryJson = SerializeSummary(summary, running: false),
            });
            swap = SwapRunningMap(ref next, cmd.MapDeviceIndex, dev.ActiveMapSlot, catalog);
            return (next, true);
        });
        var turn = VillageOutput.Commit(host, player, account, league, () =>
            Stop() ? RunRows(cmd.MapDeviceIndex, swap, running: false) : null);

        if (turn is null) return true;
        using (turn)
        {
            await turn.Ready;
            await turn.SendAllAsync();
            await SendMapNameAsync(player, cmd.MapDeviceIndex, "");
        }
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0e</c>: SetMappingDelayedStop (pause after current map).</summary>
    public async Task<bool> HandleSetDelayedStopAsync(Player player, InstanceVillage.SetMappingDelayedStopCommand cmd)
    {
        if (cmd.MapDeviceIndex >= OperationsData.MapDeviceCount) return true;
        var (account, league) = VillageStore.ScopeOf(player);

        host.MutateSnapshot(account, league, snap =>
        {
            var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == cmd.MapDeviceIndex)
                ?? new VillageStore.MapDeviceRow(cmd.MapDeviceIndex, DeviceStateIdle, -1, 0, 0, 0, 0, false, 0, "[]", "{}");
            var summary = ParseSummary(dev.SummaryJson) with { PauseAfterCurrent = cmd.Suspend };
            var devices = snap.MapDevices.Where(d => d.DeviceIndex != cmd.MapDeviceIndex).ToList();
            devices.Add(dev with { SummaryJson = SerializeSummary(summary, running: dev.State == DeviceStateRunning) });
            devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return (snap with { MapDevices = devices }, true);
        }, persistNow: true);

        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x1d</c>: AckFailedMapRun.</summary>
    public async Task<bool> HandleAckFailedMapRunAsync(Player player, InstanceVillage.AckFailedMapRunCommand cmd)
    {
        if (cmd.MapDeviceIndex >= OperationsData.MapDeviceCount) return true;
        var (account, league) = VillageStore.ScopeOf(player);

        host.MutateSnapshot(account, league, snap =>
        {
            var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == cmd.MapDeviceIndex);
            if (dev is null) return (null, false);
            var summary = ParseSummary(dev.SummaryJson) with { FailedAckPending = false };
            var devices = snap.MapDevices.Where(d => d.DeviceIndex != cmd.MapDeviceIndex).ToList();
            devices.Add(dev with { SummaryJson = SerializeSummary(summary, running: dev.State == DeviceStateRunning) });
            devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return (snap with { MapDevices = devices }, true);
        }, persistNow: true);

        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>Returns true if the slot (<paramref name="slotX"/>, <paramref name="deviceIdx"/>) holds a completed or active/kidnapped map that cannot be removed or displaced.</summary>
    public bool IsSlotLocked(Player player, int deviceIdx, int slotX)
    {
        if (deviceIdx is < 0 or >= OperationsData.MapDeviceCount) return false;
        var (account, league) = VillageStore.ScopeOf(player);
        var dev = host.ReadSnapshot(account, league)?.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
        if (dev is null) return false;
        int completedCount = ParseSummary(dev.SummaryJson).CompletionPercents.Length;
        if (slotX < completedCount) return true;
        return dev.State is DeviceStateRunning or DeviceStateKidnapped && slotX == dev.ActiveMapSlot;
    }

    public string? ValidatePlacementAt(Player player, byte x, byte y, InventoryItem? replaced)
    {
        if (IsSlotLocked(player, y, x))
            return "cannot overwrite an active or completed Atlas Runner map slot";
        if (replaced is not null && IsSlotLocked(player, replaced.Y, replaced.X))
            return "cannot swap out an active or completed Atlas Runner map";
        return null;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0f</c>: RescueKidnappedMappers (opens Abandoned Port portal to Sasan).</summary>
    public async Task<bool> HandleRescueMappersAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        if (host.ReadSnapshot(account, league) is not { } snap || KidnappedDevice(snap) is not { } dev) return true;
        int devIdx = dev.DeviceIndex;
        // Guard against spawning multiple rescue portals for the same kidnapping in one Kingsmarch instance. The value
        // names the kidnapped run: a rescue ends in Sasan's arena, which cannot clear the key of the instance the
        // portal is in.
        string portalKey = $"settlers.bandit.portal.{devIdx}", kidnapping = $"open:{dev.MapStartedUtc}";
        if (player.Instance is { } here && here.ContentState.TryGetValue(portalKey, out var open) && open == kidnapping)
            return true;
        if (await host.OpenBanditBossPortalAsync(player, devIdx) && player.Instance is not null)
            player.Instance.ContentState[portalKey] = kidnapping;
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x10</c>: PayMapperRansom (<c>50,000</c> gold, atomic with mapper release).</summary>
    public async Task<bool> HandlePayMapperRansomAsync(Player player)
    {
        OperationsData.EnsureLoaded();
        var (account, league) = VillageStore.ScopeOf(player);
        int devIdx = FindKidnappedDevice(account, league);
        if (devIdx < 0) return true;

        bool insufficientGold = false;
        uint? playerGoldAfter = null;
        await ReleaseKidnappedDeviceAsync(player, account, league, devIdx, rescueBonus: false, payRansom: true,
            onInsufficientGold: () => insufficientGold = true,
            onPlayerGoldSpent: left => playerGoldAfter = left);

        if (insufficientGold)
        {
            if (player.Commands is { } cmds) await cmds.Reply($"Need {OperationsData.RansomCost:N0} gold to ransom the kidnapped Atlas Runners.");
            return true;
        }
        if (playerGoldAfter is uint after)
            await Send(player, InstanceEntities.Gold(after), $"0x02aa Kingsmarch mapper ransom (-{OperationsData.RansomCost}g, now {after}g)");
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x11</c>: AbandonKidnappedMappers (loses kidnapped mappers on that device).</summary>
    public async Task<bool> HandleAbandonMappersAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);
        int devIdx = -1;
        RunningMapSwap? swap = null;
        List<int> lost = [];
        // The mappers are lost with the kidnapping they are lost to: a ransom or rescue finds either both or neither.
        bool Abandon() => host.MutateSnapshot(account, league, snap =>
        {
            if (KidnappedDevice(snap) is not { } dev) return (null, false);
            devIdx = dev.DeviceIndex;
            (var next, lost) = WithoutWorkers(snap, w => IsMapper(w, devIdx));
            var summary = ParseSummary(dev.SummaryJson) with { CurrentMapName = "", ElapsedProgress = 0, ProgressTarget = 0, FailedAckPending = true };
            next = WithDevice(next, dev with
            {
                State = DeviceStateIdle,
                ActiveMapSlot = -1,
                BossAmbushPending = false,
                RansomGold = 0,
                SummaryJson = SerializeSummary(summary, running: false),
            });
            swap = SwapRunningMap(ref next, devIdx, dev.ActiveMapSlot, catalog);
            return (next, true);
        });
        var turn = VillageOutput.Commit(host, player, account, league, () =>
            Abandon() ? [.. RunRows(devIdx, swap, running: false), .. LostWorkers(lost)] : null);

        if (turn is null) return true;
        using (turn)
        {
            await SendLostWorkersAsync(player, lost);
            await turn.Ready;
            await turn.SendAllAsync();
            await SendMapNameAsync(player, devIdx, "");
        }
        await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>Called when Sasan, the Bandit Lord is defeated in Abandoned Port — frees kidnapped mappers + bonus loot.</summary>
    public async Task ResolveBanditRescueAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        int devIdx = FindKidnappedDevice(account, league);
        if (devIdx < 0) return;
        await ReleaseKidnappedDeviceAsync(player, account, league, devIdx, rescueBonus: true);
    }

    /// <summary>Advances active map devices in memory (<c>persistNow: false</c>) and flushes SQLite on map completion,
    /// consuming funded online/offline catch-up time bounded by treasury gold from the authoritative town clock.</summary>
    public async Task<bool> TickAsync(Player player, double elapsedSeconds)
    {
        OperationsData.EnsureLoaded();
        var (account, league) = VillageStore.ScopeOf(player);

        if (host.UsesAuthoritativeClock)
        {
            host.SimulateToNow(account, league);
        }
        else if (host.Settings.GoldBurnRateMultiplier > 0 && host.GetTreasuryGold(account, league) == 0)
        {
            elapsedSeconds = 0; // unpaid: only a run that already reached its target settles
        }

        var snapNow = host.ReadSnapshot(account, league);
        if (snapNow is null) return false;
        var activeDevices = snapNow.MapDevices.Where(d => d.State == DeviceStateRunning).Select(d => d.DeviceIndex).ToList();
        if (activeDevices.Count == 0) return false;

        bool anyChanged = false;
        foreach (int devIdx in activeDevices)
        {
            double carry = host.UsesAuthoritativeClock ? 0 : elapsedSeconds;
            // A row holds at most twelve maps. Excess time belongs only to the next map in this row.
            for (int run = 0; run < 12; run++)
            {
                var (advanced, due) = host.MutateSnapshot<(bool, MapRun?)>(account, league, snap =>
                {
                    var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == devIdx);
                    if (dev is null || dev.State != DeviceStateRunning || dev.BossAmbushPending)
                        return (null, (false, null));

                    // Drain and apply under the same town gate. A second viewer or checkpoint
                    // must see either the funded seconds or the resulting progress, never both.
                    var summary = ParseSummary(dev.SummaryJson);
                    double remaining = carry
                        + (host.UsesAuthoritativeClock ? host.ConsumePendingMapSeconds(account, league, devIdx)
                            : summary.PendingFundedSeconds);
                    double rate = Math.Max(1.0, summary.ProgressPerSecond);
                    double target = Math.Max(100.0, summary.ProgressTarget);
                    bool done = summary.ElapsedProgress + remaining * rate >= target;
                    if (remaining <= 0 && !done) return (null, (false, null));

                    // A finished run stays running, its map locked and the time left over kept on it, until its
                    // settlement is saved. One whose save failed is due again on the next tick, after a restart too.
                    summary = done
                        ? summary with
                        {
                            ElapsedProgress = target,
                            PendingFundedSeconds = Math.Max(0.0, remaining
                                - Math.Max(0.0, target - summary.ElapsedProgress) / rate),
                        }
                        : summary with
                        {
                            ElapsedProgress = summary.ElapsedProgress + remaining * rate,
                            PendingFundedSeconds = 0,
                        };
                    return (WithDevice(snap, dev with { SummaryJson = SerializeSummary(summary, running: true) }),
                        (true, done ? MapRun.Of(snap, dev) : null));
                }, persistNow: false);

                if (!advanced) break;
                anyChanged = true;
                if (due is not { } finished) break;
                if (!await SettleRunAsync(player, account, league, devIdx, finished)) break;
                carry = 0; // saved on the next run, which takes it from there
            }
        }

        return anyChanged;
    }

    sealed record StartedRun(RowChange[] Rows, string MapName);

    /// <summary>Starts the device's next queued map, with the paid time left for it, inside the town transaction of the
    /// caller. Null when none starts.</summary>
    StartedRun? StartNextMap(string account, string league, int deviceIdx, ItemCatalog catalog, bool clearPause,
        double fundedSeconds = 0)
    {
        RunningMapSwap? swap = null;
        string mapName = "";

        // The mappers, the queued map, its slot and the completed count are all read by the commit that starts the run.
        bool started = host.MutateSnapshot(account, league, snap =>
        {
            var mappers = host.GetWorkersForJob(account, league, (byte)(OperationsData.JobMappingFirst + deviceIdx));
            if (mappers.Count == 0) return (null, false);
            var existing = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
            if (existing is { State: DeviceStateRunning or DeviceStateKidnapped }) return (null, false);
            var prevSummary = existing is not null ? ParseSummary(existing.SummaryJson) : DefaultSummary();
            int completedCount = prevSummary.CompletionPercents.Length;

            var queued = host.GetSharedInventoryItems(account, league, PlayerInventories.KalguurMapping, catalog)
                .Where(i => i.Y == deviceIdx && i.X >= completedCount).MinBy(i => i.X);
            if (queued is null) return (null, false);

            // Keep completed slots 0..completedCount-1 and the next running map tightly packed from X=0 so
            // KalguurMapRunnersWindow (0x14053d2f0) aligns slot index X 1:1 with CompletionPercents[X]. A run never
            // starts elsewhere: its completion would lock another slot, and its own map could run again.
            if (VillageSharedInventories.RenameSavedMap(snap, queued.X, deviceIdx, catalog, queued.Id, completedCount)
                is not { } placed) return (null, false);
            swap = new(placed.OldId, placed.Renamed);

            (int tier, mapName) = ResolveMapInfo(queued.Item, catalog);
            int diffPct = ComputeDifficultyPercent(queued.Item, tier, catalog);
            int teamPower = mappers.Sum(m => OperationsData.WorkerPowerForRank(m.MappingRank));
            var settings = host.Settings;
            int speedStat = VillageData.JobTypes[VillageData.JobTypeMapping].JobSpeedStat is int stat
                ? VillageData.GetBaseStat(stat) : 0;
            var (minPct, maxPct, progressTarget, progressPerSec, deathPct) = ComputeRunOutcome(
                tier, diffPct, teamPower, speedStat, settings.MappingSpeedMultiplier,
                settings.MappingDeathChanceMultiplier);

            int mapIIQ = queued.Item.Quality;
            foreach (var mod in queued.Item.Mods)
                if (catalog.Mods.ByHash(mod.Hash) is { } def)
                    for (int i = 0; i < def.Stats.Count && i < mod.Values.Count; i++)
                        if (def.Stats[i].Id == Stat.MapItemDropQuantityPlusPct) mapIIQ += mod.Values[i];

            var summary = new DeviceSummary(
                mapName,
                prevSummary.CompletionPercents,
                clearPause ? false : prevSummary.PauseAfterCurrent,
                false,
                tier,
                mapIIQ,
                minPct,
                maxPct,
                deathPct,
                progressTarget,
                0.0,
                progressPerSec,
                fundedSeconds);
            var next = WithDevice(placed.Next, new VillageStore.MapDeviceRow(
                deviceIdx,
                DeviceStateRunning,
                completedCount,
                host.ClockUtcSeconds,
                Math.Max(1, (long)Math.Ceiling(progressTarget / Math.Max(1.0, progressPerSec))),
                0,
                6,
                false,
                0,
                JsonSerializer.Serialize(mappers.Select(m => m.WorkerId).ToArray()),
                SerializeSummary(summary, running: true)));
            return (next with { Town = next.Town with { NextMapRunId = next.Town.NextMapRunId + 1 } }, true);
        });
        return started ? new(RunRows(deviceIdx, swap, running: true), mapName) : null;
    }

    /// <summary>
    /// Settles the finished <paramref name="run"/>: its loot, completion, lost mapper and the map's new id are one
    /// save, with the start of the device's next map and the paid time left for it. False when no map started or the
    /// run is no longer the device's (stopped, or settled by another viewer's tick).
    /// </summary>
    async Task<bool> SettleRunAsync(Player player, string account, string league, int deviceIdx, MapRun run)
    {
        VillageStore.MapDeviceRow? Finished(VillageStore.TownSnapshot snap) => snap.MapDevices.FirstOrDefault(d =>
            d.DeviceIndex == deviceIdx && d.State == DeviceStateRunning && !d.BossAmbushPending) is { } dev
            && MapRun.Of(snap, dev) == run ? dev : null;

        var rng = Random.Shared;
        if (host.ReadSnapshot(account, league) is not { } seen || Finished(seen) is not { } rolled) return false;
        var rolledSummary = ParseSummary(rolled.SummaryJson);
        // The loot is rolled before the town is locked. It is only awarded to the run it was rolled for.
        int lo = Math.Clamp(rolledSummary.MinPct, 1, 100);
        int hi = Math.Clamp(Math.Max(lo, rolledSummary.MaxPct), 1, 100);
        byte completionPct = (byte)rng.Next(lo, hi + 1);
        var loot = GenerateMapRunLoot(player, rolledSummary.MapTier, rolledSummary.MapIIQ, completionPct, rng);
        double ambushChance = host.Settings.BossAmbushChanceMultiplier <= 0
            ? 0.0
            : Math.Clamp((0.02 + rolledSummary.MapTier * 0.0015) * host.Settings.BossAmbushChanceMultiplier, 0.0, 0.85);
        bool ambushRolled = ambushChance > 0 && rng.NextDouble() < ambushChance;

        var catalog = ItemsFor(player);
        VillageSharedInventories.EnsureMigrated(player, host);
        bool ambushed = false, pauseAfter = false;
        double left = 0;
        int completions = 0;
        List<int> lost = [];
        RunningMapSwap? swap = null;
        RowChange[] settled = [];
        StartedRun? started = null;
        bool Settle() => host.MutateSnapshot(account, league, snap =>
        {
            if (Finished(snap) is not { } dev) return (null, false);
            var summary = ParseSummary(dev.SummaryJson);
            left = summary.PendingFundedSeconds;
            pauseAfter = summary.PauseAfterCurrent;
            // One kidnapping at a time.
            if (ambushRolled && KidnappedDevice(snap) is null)
            {
                ambushed = true;
                return (WithDevice(snap, dev with
                {
                    State = DeviceStateKidnapped,
                    BossAmbushPending = true,
                    RansomGold = OperationsData.RansomCost,
                    SummaryJson = SerializeSummary(summary with { PendingFundedSeconds = 0 }, running: false),
                }), true);
            }

            var next = snap;
            var mappers = snap.Workers.Where(w => IsMapper(w, deviceIdx)).ToList();
            if (mappers.Count > 0 && summary.DeathChancePct > 0 && rng.Next(100) < summary.DeathChancePct)
            {
                long victim = mappers[rng.Next(mappers.Count)].WorkerId;
                (next, lost) = WithoutWorkers(next, w => w.WorkerId == victim);
            }
            next = OperationsSubsystem.Rewards.WithRewards(next, VillageRewardsService.SourceMapping,
                deviceIdx, loot, catalog.Mods);

            // Completed maps MUST remain in KalguurMapping1 (row 88, slots 0..CompletionPercents.Length-1) until the
            // player claims or discards Mapping rewards; KalguurMapRunnersWindow::Update (0x14053d2f0..0x14053d6da)
            // skips empty slots and never enables the "Click to Take Rewards" button if the completed map item was
            // deleted early.
            byte[] percents = [.. summary.CompletionPercents.Append(completionPct).TakeLast(12)];
            completions = percents.Length;
            next = WithDevice(next, dev with
            {
                State = DeviceStateIdle,
                ActiveMapSlot = -1,
                MapStartedUtc = 0,
                MapDurationSeconds = 0,
                CompletionPercent = completionPct,
                SummaryJson = SerializeSummary(summary with
                {
                    CurrentMapName = "",
                    CompletionPercents = percents,
                    FailedAckPending = summary.FailedAckPending || lost.Count > 0,
                    ElapsedProgress = 0,
                    ProgressTarget = 0,
                    PendingFundedSeconds = 0,
                }, running: false),
            });
            swap = SwapRunningMap(ref next, deviceIdx, dev.ActiveMapSlot, catalog);
            return (next, true);
        });
        var turn = VillageOutput.Commit(host, player, account, league, () =>
        {
            if (!Settle()) return null;
            settled = RunRows(deviceIdx, swap, running: false);
            if (!ambushed && !pauseAfter)
                started = StartNextMap(account, league, deviceIdx, catalog, clearPause: false, left);
            return [.. settled, .. started?.Rows ?? [], .. LostWorkers(lost)];
        });
        if (turn is null) return false;

        bool inVillage = OperationsSubsystem.IsVillageArea(player);
        using (turn)
        {
            await SendLostWorkersAsync(player, lost);
            await turn.Ready;
            if (ambushed)
            {
                if (inVillage)
                    await TrySendAsync(player, InstanceVillage.ToastNotificationB(1, (byte)deviceIdx, 1),
                        "0x02c9 village ToastNotificationB(MappersKidnapped)");
                return false;
            }

            foreach (var change in settled) await turn.SendAsync(change);
            if (inVillage) await SendMapNameAsync(player, deviceIdx, "");
            await TrySendAsync(player, InstanceVillage.ToastNotificationB(
                completionPct == 100 ? (byte)4 : (byte)5, (byte)deviceIdx, (byte)(completions - 1)),
                $"0x02c9 village map {deviceIdx} completed {completionPct}%");
            if (started is not null)
            {
                foreach (var change in started.Rows) await turn.SendAsync(change);
                if (inVillage) await SendMapNameAsync(player, deviceIdx, started.MapName);
            }
            foreach (var change in turn.Changes.OfType<WorkerListChange>()) await turn.SendAsync(change);
        }
        // The icon check reads the completed count from the state, so the state goes first (the tick's publish
        // afterwards sends nothing unchanged). A failed send must not keep the other devices from their settlement.
        if (inVillage)
            await VillageSharedInventories.TryOutputAsync(player, $"map device {deviceIdx} completion state",
                async () =>
                {
                    await host.SyncFullVillageStateAsync(player);
                    await OperationsSubsystem.Rewards.SyncRewardVisibilityAsync(player);
                });
        return started is not null;
    }

    async Task<bool> ReleaseKidnappedDeviceAsync(
        Player player,
        string account,
        string league,
        int devIdx,
        bool rescueBonus,
        bool payRansom = false,
        Action? onInsufficientGold = null,
        Action<uint>? onPlayerGoldSpent = null)
    {
        if (host.ReadSnapshot(account, league) is not { } seen || KidnappedDevice(seen) is not { } rolled
            || rolled.DeviceIndex != devIdx) return false;
        // A payment that cannot be made rolls no loot. The commit checks it again.
        if (payRansom && !VillageShippingService.CanAffordRansom(host, player, account, league))
        {
            onInsufficientGold?.Invoke();
            return false;
        }
        var rolledSummary = ParseSummary(rolled.SummaryJson);
        var loot = GenerateMapRunLoot(player, Math.Clamp(rolledSummary.MapTier, 1, 17),
            rolledSummary.MapIIQ + (rescueBonus ? 60 : 0), 100, Random.Shared);

        uint? goldSpentAfter = null;
        bool lackedGold = false;
        var catalog = ItemsFor(player);
        RunningMapSwap? swap = null;
        var turn = VillageOutput.Commit(host, player, account, league, () =>
        {
            // Only the kidnapping the loot was rolled for: an abandon or another release may have ended it.
            if (host.ReadSnapshot(account, league) is not { } now || KidnappedDevice(now) is not { } held
                || held.DeviceIndex != devIdx || held.MapStartedUtc != rolled.MapStartedUtc) return null;
            if (payRansom && !host.TrySpendPlayerOrTreasuryGoldInTransaction(player, OperationsData.RansomCost, out goldSpentAfter))
            {
                lackedGold = true;
                return null;
            }
            host.MutateSnapshot(account, league, snap =>
            {
                var dev = KidnappedDevice(snap)!;
                var summary = ParseSummary(dev.SummaryJson);
                var next = WithDevice(snap, dev with
                {
                    State = DeviceStateIdle,
                    ActiveMapSlot = -1,
                    BossAmbushPending = false,
                    RansomGold = 0,
                    SummaryJson = SerializeSummary(summary with
                    {
                        CurrentMapName = "",
                        CompletionPercents = [.. summary.CompletionPercents.Append((byte)100).TakeLast(12)],
                        ElapsedProgress = 0,
                        ProgressTarget = 0,
                        FailedAckPending = false,
                    }, running: false),
                });
                next = OperationsSubsystem.Rewards.WithRewards(next, VillageRewardsService.SourceMapping,
                    devIdx, loot, catalog.Mods);
                swap = SwapRunningMap(ref next, devIdx, dev.ActiveMapSlot, catalog);
                return (next, true);
            });
            return RunRows(devIdx, swap, running: false);
        });

        if (lackedGold) { onInsufficientGold?.Invoke(); return false; }
        if (turn is null) return false;
        if (goldSpentAfter is uint left) onPlayerGoldSpent?.Invoke(left);
        player.Instance?.ContentState.TryRemove($"settlers.bandit.portal.{devIdx}", out _);

        bool inVillage = OperationsSubsystem.IsVillageArea(player);
        async Task SendAsync()
        {
            using (turn)
            {
                await turn.Ready;
                await turn.SendAllAsync();
                if (inVillage) await SendMapNameAsync(player, devIdx, "");
            }
            if (!inVillage) return;
            await host.SyncFullVillageStateAsync(player);
            await OperationsSubsystem.Rewards.SyncRewardVisibilityAsync(player);
        }
        if (!rescueBonus)
        {
            await SendAsync();
            return true;
        }
        // A rescue ends inside the hit that killed Sasan, which can hold this client's send gate: waiting there for an
        // earlier turn that sends to the same client would never end.
        _ = VillageOutput.Detach(() => VillageSharedInventories.TryOutputAsync(player, "mapper rescue", SendAsync));
        return true;
    }

    static List<Item> GenerateMapRunLoot(Player player, int tier, int mapIIQ, int completionPct, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var results = new List<Item>();

        int areaLevel = Math.Clamp(67 + tier, 68, 84);
        double factor = (completionPct / 100.0) * (1.0 + Math.Max(0, mapIIQ) / 150.0);
        int dropCount = Math.Clamp((int)Math.Round((4 + tier * 0.65) * factor), 2, 22);

        var currencyCounts = new Dictionary<uint, (ItemCatalog.BaseType Type, int Count)>();
        int currRolls = Math.Max(2, (int)Math.Round(dropCount * 0.55));
        for (int i = 0; i < currRolls; i++)
        {
            if (RollWeightedCurrency(catalog, areaLevel, rng) is not { } drop) continue;
            if (drop.Type.Class == ItemDrops.GoldClass || !drop.Type.Supported) continue;
            int qty = Math.Max(1, (int)drop.Item.StackSize);
            if (currencyCounts.TryGetValue(drop.Type.Hash, out var cur))
                currencyCounts[drop.Type.Hash] = (drop.Type, cur.Count + qty);
            else
                currencyCounts[drop.Type.Hash] = (drop.Type, qty);
        }
        foreach (var (_, (bt, total)) in currencyCounts)
        {
            int left = total;
            int maxStack = Math.Max(1, (int)bt.MaxStack);
            while (left > 0)
            {
                int stack = Math.Min(left, maxStack);
                results.Add(ItemCatalog.Create(bt) with { StackSize = (ushort)stack });
                left -= stack;
            }
        }

        int scarabRolls = tier >= 11 ? 2 : 1;
        for (int i = 0; i < scarabRolls; i++)
        {
            if (rng.NextDouble() < 0.45 * factor && MapScarab(drops, rng, areaLevel, null) is { } scarab && scarab.Type.Supported)
                results.Add(scarab.Item);
        }

        // The run was in another area, so a mod's quantity for this one (GameHooks.AreaQuantityRarity) is not its own.
        if (rng.NextDouble() < 0.55 * factor && RollMapDropForKill(player, areaLevel, MonsterRarity.Rare, tier, rng, 1.0,
            player.Instance is { } instance ? LootStateOf(instance).Equity : null, ownArea: true) is { } mapDrop && mapDrop.Type.Supported)
            results.Add(mapDrop.Item);

        int gearRolls = Math.Clamp(dropCount - currRolls, 1, 8);
        var gearBases = catalog.All.Where(t =>
            ItemDrops.Droppable(t) && !t.Stackable && t.DropLevel <= areaLevel
            && OperationsData.IsRecombinableClass(t.Class)).ToList();
        var gearIds = gearBases.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var eligibleUniques = uniques.All
            .Where(u => gearIds.Contains(u.BaseTypeId) && drops.IsDropEligibleUnique(u, areaLevel)).ToList();

        for (int i = 0; i < gearRolls && gearBases.Count > 0; i++)
        {
            if (rng.NextDouble() < 0.08 && drops.PickUnique(eligibleUniques, rng) is { } def)
            {
                if (uniques.Create(def, rng) is { } unique && catalog.ByHash(unique.TypeHash) is { Supported: true })
                {
                    results.Add(unique with { ItemLevel = (byte)areaLevel, Identified = true });
                    continue;
                }
            }
            var bt = gearBases[rng.Next(gearBases.Count)];
            var rolled = rolls.Roll(ItemCatalog.Create(bt) with { ItemLevel = (byte)areaLevel }, ItemRarity.Rare, rng);
            results.Add(rolled with { Identified = true });
        }

        return results;
    }

    static VillageStore.MapDeviceRow? KidnappedDevice(VillageStore.TownSnapshot snap) =>
        snap.MapDevices.FirstOrDefault(d => d.BossAmbushPending && d.State == DeviceStateKidnapped);

    int FindKidnappedDevice(string account, string league) =>
        host.ReadSnapshot(account, league) is { } snap && KidnappedDevice(snap) is { } dev ? dev.DeviceIndex : -1;

    /// <summary>
    /// Called when the last mapping reward item for <paramref name="deviceIdx"/> is claimed or discarded:
    /// removes the <c>CompletionPercents.Length</c> completed map items from <c>KalguurMapping1</c> (row 88),
    /// shifts remaining queued maps left, clears <c>CompletionPercents</c>, and syncs <c>0x00bf</c> + full village state.
    /// </summary>
    public async Task OnRewardsEmptiedAsync(Player player, int deviceIdx)
    {
        if (deviceIdx < 0 || deviceIdx >= OperationsData.MapDeviceCount) return;
        VillageSharedInventories.EnsureMigrated(player, host);
        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);

        using var turn = VillageOutput.Commit(host, player, account, league, () =>
        {
            // A run can have settled since the last reward was claimed: its loot is not collected yet.
            if (host.ReadSnapshot(account, league) is not { } snapNow || snapNow.RewardItems.Any(r =>
                r.SourceKind == VillageRewardsService.SourceMapping && r.SourceIndex == deviceIdx)) return null;
            // The completed maps leave the row first: when the row cannot be read whole the host changes nothing, and
            // the device keeps its completions (clearing them alone would turn the completed maps into queued ones).
            var current = snapNow.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
            int count = current is null ? 0 : ParseSummary(current.SummaryJson).CompletionPercents.Length;
            if (count == 0) return null;
            var removedIds = new List<uint>();
            var shiftedItems = new List<InventoryItem>();

            bool read = host.MutateSharedInventory(account, league,
                PlayerInventories.KalguurMapping, catalog, (items, nextId) =>
            {
                var rowItems = items.Where(i => i.Y == deviceIdx).OrderBy(i => i.X).ToList();
                if (rowItems.Count == 0) return (false, true);

                items.RemoveAll(i => i.Y == deviceIdx);
                foreach (var it in rowItems)
                {
                    removedIds.Add(it.Id);
                    if (it.X >= count)
                    {
                        var shifted = new InventoryItem(nextId(), (byte)(it.X - count), (byte)deviceIdx, it.Item);
                        items.Add(shifted);
                        shiftedItems.Add(shifted);
                    }
                }
                return (true, true);
            }, persistNow: true);
            if (!read) return null;

            host.MutateSnapshot(account, league, snap =>
            {
                // A kidnapped device's map moves with the queue too (its release completes the map in that slot).
                bool shifts = current!.State is DeviceStateRunning or DeviceStateKidnapped
                    && current.ActiveMapSlot >= count;
                return (WithDevice(snap, current with
                {
                    ActiveMapSlot = shifts ? current.ActiveMapSlot - count : current.ActiveMapSlot,
                    SummaryJson = SerializeSummary(ParseSummary(current.SummaryJson) with { CompletionPercents = [] },
                        running: current.State == DeviceStateRunning),
                }), true);
            });
            // The shifted queue is sent again: a device still running keeps its running map's flag (and its timer).
            return [new RowChange(PlayerInventories.KalguurMapping, removedIds,
                MarkRunningMaps(shiftedItems, host.ReadSnapshot(account, league)),
                $"0x00bf village mapping cleared {count} completed map(s) on device {deviceIdx}")];
        });
        if (turn is not null)
        {
            await turn.Ready;
            await turn.SendAllAsync();
        }

        if (OperationsSubsystem.IsVillageArea(player))
            await host.SyncFullVillageStateAsync(player);
    }

    static readonly Regex TierNumberRegex = new(@"Tier\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static (int Tier, string Name) ResolveMapInfo(Item item, ItemCatalog catalog)
    {
        OperationsData.EnsureLoaded();
        var bt = catalog.ByHash(item.TypeHash);
        string name = bt?.Name ?? "Map";

        // 1. Authoritative 3.29 client.db tables (MapKeys.dat + Maps.dat).
        if (OperationsData.TryGetMapTier(item.TypeHash, out int tableTier))
            return (Math.Clamp(tableTier, 1, 17), name);

        if (item.TypeHash == OperationsData.SpecialTier17MapHash) return (17, name);

        if (bt is not null)
        {
            // 2. Explicit tier encoded in BaseItemTypes Id or Name (e.g. MapKeyTier1 / "Map (Tier 1)").
            if (TryParseTierNumber(bt.Id, out int idTier)) return (idTier, name);
            if (TryParseTierNumber(bt.Name, out int nameTier)) return (nameTier, name);
            if (bt.DropLevel >= 84) return (17, name);
            if (bt.DropLevel >= 68) return (Math.Clamp(bt.DropLevel - 67, 1, 17), name);
        }

        return (Math.Clamp(item.ItemLevel >= 68 ? item.ItemLevel - 67 : 1, 1, 17), name);
    }

    static bool TryParseTierNumber(string? text, out int tier)
    {
        tier = 0;
        if (string.IsNullOrEmpty(text)) return false;
        var m = TierNumberRegex.Match(text);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out int parsed)) return false;
        tier = Math.Clamp(parsed, 1, 17);
        return true;
    }

    static byte BuildFlags1(bool running, bool pauseAfterCurrent, bool failedAckPending)
    {
        byte f = 0;
        if (!running) f |= FlagStopped;
        if (pauseAfterCurrent) f |= FlagPauseAfterCurrent;
        if (failedAckPending) f |= FlagFailedAckPending;
        return f;
    }

    static string SerializeSummary(DeviceSummary s, bool running)
    {
        var extra = new MapRunExtra(s.MapTier, s.MapIIQ, s.MinPct, s.MaxPct, s.DeathChancePct, s.ElapsedProgress, s.ProgressPerSecond);
        uint elapsed = (uint)Math.Clamp((long)Math.Round(s.ElapsedProgress), 0, Math.Max(0, s.ProgressTarget));
        var blob = new MapSummaryBlob(
            elapsed,
            s.ProgressTarget,
            BuildFlags1(running, s.PauseAfterCurrent, s.FailedAckPending),
            (byte)(s.PauseAfterCurrent ? 1 : 0),
            [.. s.CompletionPercents],
            s.CurrentMapName,
            JsonSerializer.Serialize(extra, JsonOpts),
            s.PendingFundedSeconds > 0 ? s.PendingFundedSeconds : null);
        return JsonSerializer.Serialize(blob, JsonOpts);
    }

    static DeviceSummary DefaultSummary() => new("", [], false, false, 1, 0, 50, 100, 1, 0, 0, 100);

    static MapRunExtra? ParseRunExtra(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}") return null;
        try { return JsonSerializer.Deserialize<MapRunExtra>(json, JsonOpts); }
        catch (JsonException) { return null; }
    }

    static DeviceSummary ParseSummary(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}") return DefaultSummary();
        try
        {
            var blob = JsonSerializer.Deserialize<MapSummaryBlob>(json, JsonOpts);
            if (blob is not null && (blob.Percents is not null || blob.CurrentMapName is not null || blob.Extra is not null))
            {
                var extra = ParseRunExtra(blob.Extra);
                return new DeviceSummary(
                    blob.CurrentMapName ?? "",
                    blob.Percents?.ToArray() ?? [],
                    (blob.F1 & FlagPauseAfterCurrent) != 0 || blob.F2 != 0,
                    (blob.F1 & FlagFailedAckPending) != 0,
                    extra?.MapTier ?? 1,
                    extra?.MapIIQ ?? 0,
                    extra?.MinPct ?? 50,
                    extra?.MaxPct ?? 100,
                    extra?.DeathChancePct ?? 1,
                    blob.Total,
                    extra?.ElapsedProgress ?? blob.Elapsed,
                    extra?.ProgressPerSecond ?? 100.0,
                    blob.PendingSec is > 0 ? blob.PendingSec.Value : 0.0);
            }
            return JsonSerializer.Deserialize<DeviceSummary>(json) ?? DefaultSummary();
        }
        catch { return DefaultSummary(); }
    }
}
