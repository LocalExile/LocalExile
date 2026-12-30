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

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Matches town-idle's VillageTownState.MapSummaryBlob (optional CompletedRunIds tracks per-slot reward run_id).
    sealed record MapSummaryBlob(
        uint Elapsed, uint Total, byte F1, byte F2, List<byte> Percents,
        string CurrentMapName, string? Extra,
        double? PendingSec = null, long[]? CompletedRunIds = null);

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
        double PendingFundedSeconds = 0.0,
        long[]? CompletedRunIds = null);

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
        if (await TryStartNextMapAsync(player, account, league, cmd.MapDeviceIndex, clearPause: true))
            await host.SyncFullVillageStateAsync(player);
        return true;
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0d</c>: StopMappingImmediate (Exit Map).</summary>
    public async Task<bool> HandleStopMappingImmediateAsync(Player player, InstanceVillage.StopMappingImmediateCommand cmd)
    {
        if (cmd.MapDeviceIndex >= OperationsData.MapDeviceCount) return true;
        var (account, league) = VillageStore.ScopeOf(player);

        bool stopped = host.MutateSnapshot(account, league, snap =>
        {
            var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == cmd.MapDeviceIndex);
            if (dev is null || dev.State != DeviceStateRunning) return (null, false);
            var summary = ParseSummary(dev.SummaryJson);
            var nextSummary = summary with { CurrentMapName = "", PauseAfterCurrent = false, ElapsedProgress = 0, ProgressTarget = 0, PendingFundedSeconds = 0 };
            var devices = snap.MapDevices.Where(d => d.DeviceIndex != cmd.MapDeviceIndex).ToList();
            devices.Add(dev with
            {
                State = DeviceStateIdle,
                ActiveMapSlot = -1,
                MapStartedUtc = 0,
                MapDurationSeconds = 0,
                SummaryJson = SerializeSummary(nextSummary, running: false),
            });
            devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return (snap with { MapDevices = devices }, true);
        }, persistNow: true);

        if (stopped)
        {
            await Send(player, InstanceVillage.MapDeviceCurrentMapName(cmd.MapDeviceIndex, ""),
                $"0x02c9 village MapDeviceCurrentMapName(device={cmd.MapDeviceIndex}, '')");
            await host.SyncFullVillageStateAsync(player);
        }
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

        await host.LoseAllWorkersOnJobAsync(player, account, league,
            (byte)(OperationsData.JobLostMappingFirst + cmd.MapDeviceIndex),
            (byte)(OperationsData.JobLostMappingFirst + cmd.MapDeviceIndex));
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

    readonly ConcurrentDictionary<(string Account, string League, int DeviceIndex), WeakReference<InstanceState>>
        _banditPortalInstances = new();

    public static string BanditPortalKey(string account, string league, int devIdx) =>
        $"settlers.bandit.portal.{account}\0{league}\0{devIdx}";

    void ClearBanditPortalGuard(Player player, string account, string league, int devIdx)
    {
        string portalKey = BanditPortalKey(account, league, devIdx);
        player.Instance?.ContentState.TryRemove(portalKey, out _);
        if (_banditPortalInstances.TryRemove((account, league, devIdx), out var hubRef)
            && hubRef.TryGetTarget(out var hubInstance))
            hubInstance.ContentState.TryRemove(portalKey, out _);
    }

    /// <summary>Clears stale bandit rescue portal guards for this player's scope on a Kingsmarch hub.</summary>
    public void ReconcilePortalGuards(Player player)
    {
        if (player.Instance is not { } inst) return;
        var (account, league) = VillageStore.ScopeOf(player);
        var snap = host.ReadSnapshot(account, league);
        for (int i = 0; i < OperationsData.MapDeviceCount; i++)
        {
            bool kidnapped = snap?.MapDevices.Any(d =>
                d.DeviceIndex == i && d.BossAmbushPending && d.State == DeviceStateKidnapped) == true;
            if (!kidnapped)
            {
                inst.ContentState.TryRemove(BanditPortalKey(account, league, i), out _);
                if (_banditPortalInstances.TryGetValue((account, league, i), out var hubRef)
                    && (!hubRef.TryGetTarget(out var hub) || ReferenceEquals(hub, inst)))
                    _banditPortalInstances.TryRemove((account, league, i), out _);
            }
        }
    }

    /// <summary>C→S <c>0x02ca</c> subtag <c>0x0f</c>: RescueKidnappedMappers (opens Abandoned Port portal to Sasan).</summary>
    public async Task<bool> HandleRescueMappersAsync(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        int devIdx = FindKidnappedDevice(account, league);
        if (devIdx < 0) return true;
        // Guard against spawning multiple rescue portals for the same kidnapping in one Kingsmarch instance.
        var startInstance = player.Instance;
        if (startInstance is null) return true;
        string portalKey = BanditPortalKey(account, league, devIdx);
        if (!startInstance.ContentState.TryAdd(portalKey, "open")) return true;
        bool opened = false;
        try
        {
            opened = await host.OpenBanditBossPortalAsync(player, devIdx);
            if (opened)
                _banditPortalInstances[(account, league, devIdx)] =
                    new WeakReference<InstanceState>(startInstance);
        }
        finally
        {
            if (!opened)
                startInstance.ContentState.TryRemove(portalKey, out _);
        }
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
        int devIdx = FindKidnappedDevice(account, league);
        if (devIdx < 0) return true;

        await host.LoseAllWorkersOnJobAsync(player, account, league,
            (byte)(OperationsData.JobMappingFirst + devIdx),
            (byte)(OperationsData.JobLostMappingFirst + devIdx));

        host.MutateSnapshot(account, league, snap =>
        {
            var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == devIdx);
            if (dev is null) return (null, false);
            var summary = ParseSummary(dev.SummaryJson) with { CurrentMapName = "", ElapsedProgress = 0, ProgressTarget = 0, FailedAckPending = true };
            var devices = snap.MapDevices.Where(d => d.DeviceIndex != devIdx).ToList();
            devices.Add(dev with
            {
                State = DeviceStateIdle,
                ActiveMapSlot = -1,
                BossAmbushPending = false,
                RansomGold = 0,
                SummaryJson = SerializeSummary(summary, running: false),
            });
            devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return (snap with { MapDevices = devices }, true);
        }, persistNow: true);

        ClearBanditPortalGuard(player, account, league, devIdx);
        await Send(player, InstanceVillage.MapDeviceCurrentMapName((byte)devIdx, ""),
            $"0x02c9 village MapDeviceCurrentMapName(device={devIdx}, '')");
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
            return false;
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
                var step = host.MutateSnapshot<(bool Completed, double Left, DeviceSummary? Summary, VillageStore.MapDeviceRow? Device)>(
                    account,
                    league,
                    snap =>
                    {
                        var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == devIdx);
                        if (dev is null || dev.State != DeviceStateRunning || dev.BossAmbushPending)
                            return (null, (false, 0.0, null, null));

                        // Drain and apply under the same town gate. A second viewer or checkpoint
                        // must see either the funded seconds or the resulting progress, never both.
                        var summary = ParseSummary(dev.SummaryJson);
                        double remaining = carry;
                        if (host.UsesAuthoritativeClock)
                            remaining += host.ConsumePendingMapSeconds(account, league, devIdx);
                        if (remaining <= 0) return (null, (false, 0.0, null, null));
                        summary = summary with { PendingFundedSeconds = 0 };
                        double rate = Math.Max(1.0, summary.ProgressPerSecond);
                        double target = Math.Max(100.0, summary.ProgressTarget);
                        double next = summary.ElapsedProgress + remaining * rate;
                        if (next < target)
                        {
                            var updated = summary with { ElapsedProgress = next };
                            var devices = snap.MapDevices.Where(d => d.DeviceIndex != devIdx).ToList();
                            devices.Add(dev with { SummaryJson = SerializeSummary(updated, running: true) });
                            devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
                            return (snap with { MapDevices = devices }, (false, 0.0, updated, dev));
                        }

                        double usedSec = Math.Max(0.0, (target - summary.ElapsedProgress) / rate);
                        // Transition to Idle inside lock so concurrent ticks cannot double-complete the same map.
                        var devicesDone = snap.MapDevices.Where(d => d.DeviceIndex != devIdx).ToList();
                        devicesDone.Add(dev with { State = DeviceStateIdle, SummaryJson = SerializeSummary(summary, running: false) });
                        devicesDone.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
                        return (snap with { MapDevices = devicesDone }, (true, Math.Max(0.0, remaining - usedSec), summary, dev));
                    },
                    persistNow: false);

                if (step.Summary is null || step.Device is null) break;
                anyChanged = true;
                if (!step.Completed) break;

                carry = step.Left;
                bool canContinue = await CompleteActiveMapAsync(player, account, league, devIdx, step.Device, step.Summary);
                if (!canContinue || carry <= 0) break;
            }
        }

        return anyChanged;
    }

    async Task<bool> TryStartNextMapAsync(Player player, string account, string league, int deviceIdx, bool clearPause)
    {
        OperationsData.EnsureLoaded();
        VillageSharedInventories.EnsureMigrated(player, host);
        var mappers = host.GetWorkersForJob(account, league, (byte)(OperationsData.JobMappingFirst + deviceIdx));
        if (mappers.Count == 0) return false;

        var snapBefore = host.ReadSnapshot(account, league);
        var existingBefore = snapBefore?.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
        if (existingBefore is { State: DeviceStateRunning or DeviceStateKidnapped }) return false;
        int completedCount = existingBefore is not null ? ParseSummary(existingBefore.SummaryJson).CompletionPercents.Length : 0;

        var catalog = ItemsFor(player);
        var sharedMaps = host.GetSharedInventoryItems(account, league, PlayerInventories.KalguurMapping, catalog);
        var queued = sharedMaps
            .Where(i => i.Y == deviceIdx && i.X >= completedCount)
            .OrderBy(i => i.X)
            .FirstOrDefault();
        if (queued is null) return false;

        // Keep completed slots 0..completedCount-1 and the next running map tightly packed from X=0 so
        // KalguurMapRunnersWindow (0x14053d2f0) aligns slot index X 1:1 with CompletionPercents[X].
        if (queued.X != completedCount && completedCount < 12)
        {
            var packed = host.MutateSharedInventory<(InventoryItem? Removed, InventoryItem? Added)>(
                account, league, PlayerInventories.KalguurMapping, catalog, (items, nextId) =>
                {
                    if (items.Any(i => i.Y == deviceIdx && i.X == completedCount))
                        return (false, (null, null));
                    int idx = items.FindIndex(i => i.Id == queued.Id);
                    if (idx < 0) return (false, (null, null));
                    var oldItem = items[idx];
                    items.RemoveAt(idx);
                    var movedNew = new InventoryItem(nextId(), (byte)completedCount, (byte)deviceIdx, oldItem.Item);
                    items.Add(movedNew);
                    return (true, (oldItem, movedNew));
                }, persistNow: true);

            if (packed.Removed is { } movedOld && packed.Added is { } movedNew)
            {
                await VillageSharedInventories.BroadcastRowChangeAsync(
                    player, account, league, PlayerInventories.KalguurMapping,
                    [movedOld.Id], [movedNew],
                    $"0x00bf village mapping pack slot ({movedOld.X}->{completedCount}) on device {deviceIdx}");
                queued = movedNew;
            }
        }

        var (tier, mapName) = ResolveMapInfo(queued.Item, catalog);
        int diffPct = ComputeDifficultyPercent(queued.Item, tier, catalog);
        int teamPower = mappers.Sum(m => OperationsData.WorkerPowerForRank(m.MappingRank));
        var settings = host.Settings;
        int speedStat = VillageData.JobTypes[VillageData.JobTypeMapping].JobSpeedStat is int stat
            ? VillageData.GetBaseStat(stat) : 0;
        var (minPct, maxPct, progressTarget, progressPerSec, deathPct) = ComputeRunOutcome(
            tier, diffPct, teamPower, speedStat, settings.MappingSpeedMultiplier, settings.MappingDeathChanceMultiplier);

        int mapIIQ = queued.Item.Quality;
        foreach (var mod in queued.Item.Mods)
            if (catalog.Mods.ByHash(mod.Hash) is { } def)
                for (int i = 0; i < def.Stats.Count && i < mod.Values.Count; i++)
                    if (def.Stats[i].Id == Stat.MapItemDropQuantityPlusPct) mapIIQ += mod.Values[i];

        long now = host.ClockUtcSeconds;
        long estDurationSec = Math.Max(1, (long)Math.Ceiling(progressTarget / Math.Max(1.0, progressPerSec)));

        bool started = host.MutateSnapshot(account, league, snap =>
        {
            var existing = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
            if (existing is { State: DeviceStateRunning or DeviceStateKidnapped }) return (null, false);
            var prevSummary = existing is not null ? ParseSummary(existing.SummaryJson) : DefaultSummary();
            var nextSummary = new DeviceSummary(
                mapName,
                prevSummary.CompletionPercents,
                clearPause ? false : prevSummary.PauseAfterCurrent,
                prevSummary.FailedAckPending,
                tier,
                mapIIQ,
                minPct,
                maxPct,
                deathPct,
                progressTarget,
                0.0,
                progressPerSec,
                CompletedRunIds: prevSummary.CompletedRunIds);

            var devices = snap.MapDevices.Where(d => d.DeviceIndex != deviceIdx).ToList();
            devices.Add(new VillageStore.MapDeviceRow(
                deviceIdx,
                DeviceStateRunning,
                queued.X,
                now,
                estDurationSec,
                0,
                6,
                false,
                0,
                JsonSerializer.Serialize(mappers.Select(m => m.WorkerId).ToArray()),
                SerializeSummary(nextSummary, running: true)));
            devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return (snap with
            {
                Town = snap.Town with { NextMapRunId = snap.Town.NextMapRunId + 1 },
                MapDevices = devices,
            }, true);
        }, persistNow: true);

        if (started && OperationsSubsystem.IsVillageArea(player))
            await Send(player, InstanceVillage.MapDeviceCurrentMapName((byte)deviceIdx, mapName),
                $"0x02c9 village MapDeviceCurrentMapName(device={deviceIdx}, '{mapName}')");

        return started;
    }

    async Task<bool> CompleteActiveMapAsync(
        Player player,
        string account,
        string league,
        int deviceIdx,
        VillageStore.MapDeviceRow dev,
        DeviceSummary summary)
    {
        var rng = Random.Shared;
        // Completed maps MUST remain in KalguurMapping1 (row 88, slots 0..CompletionPercents.Length-1) until the player
        // claims or discards Mapping rewards; KalguurMapRunnersWindow::Update (0x14053d2f0..0x14053d6da) skips empty
        // slots and never enables the "Click to Take Rewards" button if the completed map item was deleted early.
        bool alreadyKidnapped = FindKidnappedDevice(account, league) >= 0;
        double ambushChance = host.Settings.BossAmbushChanceMultiplier <= 0 || alreadyKidnapped
            ? 0.0
            : Math.Clamp((0.02 + summary.MapTier * 0.0015) * host.Settings.BossAmbushChanceMultiplier, 0.0, 0.85);

        if (ambushChance > 0 && rng.NextDouble() < ambushChance)
        {
            host.MutateSnapshot(account, league, snap =>
            {
                var devices = snap.MapDevices.Where(d => d.DeviceIndex != deviceIdx).ToList();
                devices.Add(dev with
                {
                    State = DeviceStateKidnapped,
                    BossAmbushPending = true,
                    RansomGold = OperationsData.RansomCost,
                    SummaryJson = SerializeSummary(summary, running: false),
                });
                devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
                return (snap with { MapDevices = devices }, true);
            }, persistNow: true);

            await Send(player,
                InstanceVillage.ToastNotificationB((byte)InstanceVillage.ToastKind.MapRunnerLost, (byte)deviceIdx, 1),
                "0x02c9 village ToastNotificationB(MapRunnerLost)");
            return false;
        }

        int lo = Math.Clamp(summary.MinPct, 1, 100);
        int hi = Math.Clamp(Math.Max(lo, summary.MaxPct), 1, 100);
        byte completionPct = (byte)rng.Next(lo, hi + 1);
        bool lostMapper = false;

        if (summary.DeathChancePct > 0 && rng.Next(100) < summary.DeathChancePct)
        {
            var mappers = host.GetWorkersForJob(account, league, (byte)(OperationsData.JobMappingFirst + deviceIdx));
            if (mappers.Count > 0)
            {
                var victim = mappers[rng.Next(mappers.Count)];
                lostMapper = await host.KillWorkerAsync(player, account, league, victim.WorkerId,
                    (byte)(OperationsData.JobLostMappingFirst + deviceIdx));
            }
        }

        var loot = GenerateMapRunLoot(player, summary.MapTier, summary.MapIIQ, completionPct, rng);
        int completedCount = 0;

        host.WithTownTransaction(account, league, () =>
        {
            long runId = host.MutateSnapshot(account, league, snap =>
            {
                var cur = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx) ?? dev;
                var curSummary = ParseSummary(cur.SummaryJson);
                long maxExistingRunId = 0;
                foreach (var r in snap.RewardItems)
                    if (r.SourceKind == VillageRewardsService.SourceMapping
                        && r.SourceIndex == deviceIdx && r.RunId > maxExistingRunId)
                        maxExistingRunId = r.RunId;
                long nextRunId = Math.Max(1, Math.Max(snap.Town.NextMapRunId + 1, maxExistingRunId + 1));
                var nextCompletions = curSummary.CompletionPercents.Append(completionPct).TakeLast(12).ToArray();
                var nextRunIds = AlignAndAppendRunId(
                    curSummary.CompletedRunIds, curSummary.CompletionPercents.Length, nextRunId);
                completedCount = nextCompletions.Length;
                var nextSummary = curSummary with
                {
                    CurrentMapName = "",
                    CompletionPercents = nextCompletions,
                    CompletedRunIds = nextRunIds,
                    FailedAckPending = curSummary.FailedAckPending || lostMapper,
                    ElapsedProgress = 0,
                    ProgressTarget = 0,
                };
                var devices = snap.MapDevices.Where(d => d.DeviceIndex != deviceIdx).ToList();
                devices.Add(cur with
                {
                    State = DeviceStateIdle,
                    ActiveMapSlot = -1,
                    MapStartedUtc = 0,
                    MapDurationSeconds = 0,
                    CompletionPercent = completionPct,
                    SummaryJson = SerializeSummary(nextSummary, running: false),
                });
                devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
                return (snap with
                {
                    Town = snap.Town with { NextMapRunId = nextRunId },
                    MapDevices = devices,
                }, nextRunId);
            }, persistNow: true);

            OperationsSubsystem.Rewards.AddRewards(
                account, league, VillageRewardsService.SourceMapping, deviceIdx, loot, ItemsFor(player).Mods, runId);
        });

        bool pauseAfter = summary.PauseAfterCurrent;
        var mapToastKind = lostMapper
            ? InstanceVillage.ToastKind.MapFailed
            : completionPct == 100
                ? InstanceVillage.ToastKind.MapCompleted
                : InstanceVillage.ToastKind.MapPartiallyCompleted;
        await Send(player, InstanceVillage.ToastNotificationB((byte)mapToastKind,
            (byte)deviceIdx, (byte)Math.Max(0, completedCount - 1)),
            $"0x02c9 village map {deviceIdx} completed {completionPct}%{(lostMapper ? " (mapper lost)" : "")}");
        if (OperationsSubsystem.IsVillageArea(player))
        {
            await Send(player, InstanceVillage.MapDeviceCurrentMapName((byte)deviceIdx, ""),
                $"0x02c9 village MapDeviceCurrentMapName(device={deviceIdx}, completed {completionPct}%)");
            await OperationsSubsystem.Rewards.SyncRewardVisibilityAsync(player);
        }

        if (pauseAfter) return false;
        return await TryStartNextMapAsync(player, account, league, deviceIdx, clearPause: false);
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
        DeviceSummary? summary = null;
        uint? goldSpentAfter = null;
        bool lackedGold = false;

        host.WithTownTransaction(account, league, () =>
        {
            var dev = host.ReadSnapshot(account, league)?.MapDevices
                .FirstOrDefault(d => d.DeviceIndex == devIdx && d.BossAmbushPending && d.State == DeviceStateKidnapped);
            if (dev is null) return;

            if (payRansom && !host.TrySpendPlayerOrTreasuryGoldInTransaction(player, OperationsData.RansomCost, out goldSpentAfter))
            {
                lackedGold = true;
                return;
            }

            long allocatedRunId = 0;
            summary = host.MutateSnapshot<DeviceSummary?>(account, league, snap =>
            {
                var cur = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == devIdx && d.BossAmbushPending && d.State == DeviceStateKidnapped);
                if (cur is null) return (null, null);
                var s = ParseSummary(cur.SummaryJson);
                long maxExistingRunId = 0;
                foreach (var r in snap.RewardItems)
                    if (r.SourceKind == VillageRewardsService.SourceMapping
                        && r.SourceIndex == devIdx && r.RunId > maxExistingRunId)
                        maxExistingRunId = r.RunId;
                long nextRunId = Math.Max(1, Math.Max(snap.Town.NextMapRunId + 1, maxExistingRunId + 1));
                allocatedRunId = nextRunId;
                var nextCompletions = s.CompletionPercents.Append((byte)100).TakeLast(12).ToArray();
                var nextRunIds = AlignAndAppendRunId(s.CompletedRunIds, s.CompletionPercents.Length, nextRunId);
                var next = s with
                {
                    CurrentMapName = "",
                    CompletionPercents = nextCompletions,
                    CompletedRunIds = nextRunIds,
                    ElapsedProgress = 0,
                    ProgressTarget = 0,
                };
                var devices = snap.MapDevices.Where(d => d.DeviceIndex != devIdx).ToList();
                devices.Add(cur with
                {
                    State = DeviceStateIdle,
                    ActiveMapSlot = -1,
                    BossAmbushPending = false,
                    RansomGold = 0,
                    SummaryJson = SerializeSummary(next, running: false),
                });
                devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
                return (snap with
                {
                    Town = snap.Town with { NextMapRunId = nextRunId },
                    MapDevices = devices,
                }, s);
            }, persistNow: true);

            if (summary is not null)
            {
                int tier = Math.Clamp(summary.MapTier, 1, 17);
                var loot = GenerateMapRunLoot(player, tier, summary.MapIIQ + (rescueBonus ? 60 : 0), 100, Random.Shared);
                OperationsSubsystem.Rewards.AddRewards(
                    account, league, VillageRewardsService.SourceMapping, devIdx,
                    loot, ItemsFor(player).Mods, allocatedRunId);
            }
        });

        if (lackedGold) { onInsufficientGold?.Invoke(); return false; }
        if (goldSpentAfter is uint left) onPlayerGoldSpent?.Invoke(left);
        if (summary is not null)
        {
            ClearBanditPortalGuard(player, account, league, devIdx);
            if (rescueBonus)
                await Send(player,
                    InstanceVillage.ToastNotificationB(
                        (byte)InstanceVillage.ToastKind.RescuedAtlasRunners, (byte)devIdx, 0),
                    "0x02c9 village ToastNotificationB(RescuedAtlasRunners)");
        }

        if (OperationsSubsystem.IsVillageArea(player))
        {
            if (summary is not null)
                await Send(player, InstanceVillage.MapDeviceCurrentMapName((byte)devIdx, ""),
                    $"0x02c9 village MapDeviceCurrentMapName(device={devIdx}, '')");
            await OperationsSubsystem.Rewards.SyncRewardVisibilityAsync(player);
            await host.SyncFullVillageStateAsync(player);
        }
        else if (summary is not null)
        {
            await host.SyncFullVillageStateAsync(player);
            foreach (var peer in VillageTownService.OnlinePlayersInScope(TownScope.Of(account, league)))
            {
                if (ReferenceEquals(peer, player) || peer.Closed || peer.LeavingArea
                    || !OperationsSubsystem.IsVillageArea(peer))
                    continue;
                try
                {
                    await Send(peer, InstanceVillage.MapDeviceCurrentMapName((byte)devIdx, ""),
                        $"0x02c9 village MapDeviceCurrentMapName(device={devIdx}, '')");
                    if (peer.Closed || peer.LeavingArea) continue;
                    await OperationsSubsystem.Rewards.SyncRewardVisibilityAsync(peer);
                    if (peer.Closed || peer.LeavingArea) continue;
                    await host.SyncFullVillageStateAsync(peer);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }
        }
        return summary is not null;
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

    int FindKidnappedDevice(string account, string league)
    {
        var snap = host.ReadSnapshot(account, league);
        if (snap is null) return -1;
        foreach (var d in snap.MapDevices)
            if (d.BossAmbushPending && d.State == DeviceStateKidnapped) return d.DeviceIndex;
        return -1;
    }

    /// <summary>Returns the head (slot 0) completed map's <c>run_id</c> for <paramref name="deviceIdx"/>,
    /// falling back to the lowest stored <c>run_id</c> for legacy saves or orphaned reward rows.</summary>
    public long ResolveHeadRunId(int deviceIdx, VillageStore.TownSnapshot snap)
    {
        var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
        if (dev is not null)
        {
            var summary = ParseSummary(dev.SummaryJson);
            if (summary.CompletedRunIds is { Length: > 0 } runIds && summary.CompletionPercents.Length > 0)
                return runIds[0];
        }
        long? minRunId = null;
        foreach (var r in snap.RewardItems)
        {
            if (r.SourceKind != VillageRewardsService.SourceMapping || r.SourceIndex != deviceIdx) continue;
            if (minRunId is null || r.RunId < minRunId.Value) minRunId = r.RunId;
        }
        return minRunId ?? 0;
    }

    static long[] AlignAndAppendRunId(long[]? existingRunIds, int existingPercentCount, long newRunId)
    {
        var aligned = new long[existingPercentCount + 1];
        if (existingRunIds is { Length: > 0 })
        {
            int offset = existingPercentCount - existingRunIds.Length;
            if (offset >= 0)
                Array.Copy(existingRunIds, 0, aligned, offset, existingRunIds.Length);
            else
                Array.Copy(existingRunIds, -offset, aligned, 0, existingPercentCount);
        }
        aligned[existingPercentCount] = newRunId;
        return aligned.Length > 12 ? aligned[^12..] : aligned;
    }

    /// <summary>
    /// Called when the head completed map's reward run for <paramref name="deviceIdx"/> is emptied or discarded:
    /// removes only slot 0 (<c>CompletionPercents[0]</c>, <c>CompletedRunIds[0]</c>, and <c>KalguurMapping1</c> X==0),
    /// shifts remaining queued maps left by 1, and syncs <c>0x00bf</c> + full village state.
    /// </summary>
    public Task OnRewardsEmptiedAsync(Player player, int deviceIdx) =>
        OnRewardsEmptiedAsync(player, deviceIdx, null);

    public async Task OnRewardsEmptiedAsync(Player player, int deviceIdx, long? emptiedRunId)
    {
        if (deviceIdx < 0 || deviceIdx >= OperationsData.MapDeviceCount) return;
        VillageSharedInventories.EnsureMigrated(player, host);
        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);

        var removedIds = new List<uint>();
        var addedItems = new List<InventoryItem>();
        int popCount = 0;

        host.WithTownTransaction(account, league, () =>
        {
            popCount = host.MutateSnapshot(account, league, snap =>
            {
                var dev = snap.MapDevices.FirstOrDefault(d => d.DeviceIndex == deviceIdx);
                if (dev is null) return (null, 0);
                var summary = ParseSummary(dev.SummaryJson);
                if (summary.CompletionPercents.Length == 0) return (null, 0);

                int count = 1;
                if (emptiedRunId == 0)
                {
                    if (summary.CompletedRunIds is { Length: > 0 } ids
                        && ids.Length == summary.CompletionPercents.Length)
                    {
                        count = 0;
                        while (count < ids.Length && ids[count] == 0) count++;
                        if (count == 0) return (null, 0);
                    }
                    else
                    {
                        count = summary.CompletionPercents.Length;
                    }
                }
                else if (emptiedRunId is long rid && summary.CompletedRunIds is { Length: > 0 } ids && ids[0] != rid)
                {
                    return (null, 0);
                }

                var nextPercents = summary.CompletionPercents.Length > count ? summary.CompletionPercents[count..] : [];
                long[]? nextRunIds = null;
                if (summary.CompletedRunIds is { Length: > 0 } runIds)
                {
                    if (runIds.Length == summary.CompletionPercents.Length)
                        nextRunIds = runIds.Length > count ? runIds[count..] : [];
                    else
                        nextRunIds = count >= summary.CompletionPercents.Length ? [] : null;
                }

                var nextSummary = summary with { CompletionPercents = nextPercents, CompletedRunIds = nextRunIds };
                int nextActiveSlot = dev.State is DeviceStateRunning or DeviceStateKidnapped
                    && dev.ActiveMapSlot >= count
                    ? dev.ActiveMapSlot - count
                    : dev.ActiveMapSlot;
                var devices = snap.MapDevices.Where(d => d.DeviceIndex != deviceIdx).ToList();
                devices.Add(dev with
                {
                    ActiveMapSlot = nextActiveSlot,
                    SummaryJson = SerializeSummary(nextSummary, running: dev.State == DeviceStateRunning),
                });
                devices.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
                return (snap with { MapDevices = devices }, count);
            }, persistNow: true);

            if (popCount <= 0) return;

            host.MutateSharedInventory(account, league, PlayerInventories.KalguurMapping, catalog, (items, nextId) =>
            {
                var rowItems = items.Where(i => i.Y == deviceIdx).OrderBy(i => i.X).ToList();
                if (rowItems.Count == 0) return (false, false);

                items.RemoveAll(i => i.Y == deviceIdx);
                foreach (var it in rowItems)
                {
                    removedIds.Add(it.Id);
                    if (it.X >= popCount)
                    {
                        var shifted = new InventoryItem(nextId(), (byte)(it.X - popCount), (byte)deviceIdx, it.Item);
                        items.Add(shifted);
                        addedItems.Add(shifted);
                    }
                }
                return (true, true);
            }, persistNow: true);
        });

        if (removedIds.Count > 0 || addedItems.Count > 0)
        {
            await VillageSharedInventories.BroadcastRowChangeAsync(
                player, account, league, PlayerInventories.KalguurMapping,
                removedIds, addedItems,
                $"0x00bf village mapping popped {popCount} completed slot(s) on device {deviceIdx}");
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
            s.PendingFundedSeconds > 0 ? s.PendingFundedSeconds : null,
            s.CompletedRunIds is { Length: > 0 } ? s.CompletedRunIds : null);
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
                    blob.PendingSec is > 0 ? blob.PendingSec.Value : 0.0,
                    blob.CompletedRunIds);
            }
            return JsonSerializer.Deserialize<DeviceSummary>(json) ?? DefaultSummary();
        }
        catch { return DefaultSummary(); }
    }
}
