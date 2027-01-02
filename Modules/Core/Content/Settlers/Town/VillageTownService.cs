using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers.Operations;
using GameServer.Storage;
using G = global::Game;

namespace GameServer.Modules.Settlers.Town;

/// <summary>
/// League+account-scoped authoritative manager for Kingsmarch state, single-clock simulation + offline catch-up,
/// SQLite persistence via <see cref="VillageStore"/>, and full/incremental wire sync via <see cref="InstanceVillage"/>.
/// Sibling Settlers subsystems (<c>Operations</c>, <c>MapOres</c>, <c>BossArenas</c>) interact with town state exclusively
/// through this service so there is never split-brain state or unlocked mutation.
/// </summary>
public static class VillageTownService
{
    /// <summary>Upper bound on a single offline catch-up window (30 days) to prevent runaway jumps on skewed clocks.</summary>
    const long MaxOfflineCatchupSeconds = 30L * 24 * 3600;
    /// <summary>When <see cref="SettlersSettings.OfflineCatchupEnabled"/> is false, cap each step to live-tick granularity.</summary>
    const long MaxNoOfflineStepSeconds = 15L;

    static readonly ConcurrentDictionary<TownScope, VillageTownState> States = new();
    static readonly ConcurrentDictionary<Player, byte> OnlinePlayers = new();
    sealed class StatePublication
    {
        public readonly Lock Gate = new();
        public VillageTownState? State;
        public byte[]? Content;
    }
    static readonly RuleTable<Player, StatePublication> Publications = new();
    sealed class MutationQueue { public readonly SemaphoreSlim Gate = new(1, 1); }
    static readonly RuleTable<VillageTownState, MutationQueue> Mutations = new();

    /// <summary>Optional external simulation callback invoked inside the state lock with <c>(state, productiveSeconds, nowUtc)</c>.
    /// Return <c>true</c> only when the handler actually mutated state so idle ticks avoid redundant SQLite writes and <c>0x04</c> syncs.</summary>
    public static event Func<VillageTownState, double, long, bool>? OnSimulateTick;

    /// <summary>Optional async notification fired after a full/incremental state sync for a player (e.g. Kingsmarch visual updates).</summary>
    public static event Func<Player, VillageTownState, Task>? OnStateSynced;

    /// <summary>Optional time source override for deterministic tests; defaults to <see cref="DateTimeOffset.UtcNow"/>.</summary>
    public static Func<long> ClockUtcSeconds { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Clears cached state and online player tracking on module unload / reload.</summary>
    public static void Reset()
    {
        States.Clear();
        OnlinePlayers.Clear();
        Publications.Clear();
        Mutations.Clear();
        OnSimulateTick = null;
        OnStateSynced = null;
    }

    public static void TrackPlayer(Player player) => OnlinePlayers[player] = 0;
    public static void UntrackPlayer(Player player) => OnlinePlayers.TryRemove(player, out _);

    /// <summary>Returns all tracked online players currently belonging to <paramref name="scope"/>.</summary>
    public static IReadOnlyList<Player> OnlinePlayersInScope(TownScope scope)
    {
        List<Player>? result = null;
        foreach (var player in OnlinePlayers.Keys)
        {
            if (player.Closed || player.LeavingArea) continue;
            if (ScopeOf(player) != scope) continue;
            (result ??= []).Add(player);
        }
        return result ?? (IReadOnlyList<Player>)[];
    }

    public static TownScope ScopeOf(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        return TownScope.Of(account, league);
    }

    /// <summary>Returns the authoritative <see cref="VillageTownState"/> for <paramref name="player"/>, loading from
    /// <see cref="VillageStore"/> or initializing a fresh 3.29 Kingsmarch settlement on first access.</summary>
    public static VillageTownState GetState(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        return GetState(account, league);
    }

    public static VillageTownState GetState(string account, string league, SaveDatabase? db = null)
    {
        var scope = TownScope.Of(account, league);
        return States.GetOrAdd(scope, _ => LoadOrCreate(account, league, db));
    }

    static VillageTownState LoadOrCreate(string account, string league, SaveDatabase? db)
    {
        var snapshot = db is null ? VillageStore.Load(account, league) : VillageStore.Load(db, account, league);
        if (snapshot is not null)
        {
            var loaded = VillageTownState.FromStoreSnapshot(snapshot);
            if (loaded.PendingGoldTransfer is { } pending && Saves.IsOpen && Program.Items.All.Count > 0)
            {
                try
                {
                    var stash = AccountStash.For(pending.StashKey, Program.Items);
                    VillageGoldLedger.ReconcilePendingLocked(loaded, stash, db);
                }
                catch (Exception ex) { Console.WriteLine($"[settlers] pending gold transfer recovery deferred: {ex.Message}"); }
            }
            if (loaded.Recruits.Count == 0)
            {
                VillageWorkersAndEconomy.PopulateRecruitsLocked(loaded, isSuper: false, SettlersModule.Settings, Random.Shared);
                SaveLocked(loaded, db);
            }
            return loaded;
        }

        long now = ClockUtcSeconds();
        var fresh = new VillageTownState(account, league)
        {
            LastSimulatedUtc = now,
            LastRerollUtc = now,
            RerollCostGold = VillageData.RerollCost(false),
            SuperRerollCostGold = VillageData.RerollCost(true),
            ShippingSeed = Random.Shared.NextInt64(1, long.MaxValue),
        };
        VillageWorkersAndEconomy.PopulateRecruitsLocked(fresh, isSuper: false, SettlersModule.Settings, Random.Shared);
        SeedDefaultPortQuotasLocked(fresh, Random.Shared);
        SaveLocked(fresh, db);
        return fresh;
    }

    /// <summary>Generates initial 3.29 favored port quotas (3 slots per destination port 1..6) for a brand-new town.</summary>
    public static void SeedDefaultPortQuotasLocked(VillageTownState state, Random rng)
    {
        Span<byte> chosen = stackalloc byte[VillageData.QuotasPerPort];
        for (int p = 0; p < VillageData.PortCount; p++)
        {
            // Pick 3 distinct non-dust exports (0..14: ores 0..4, bars 5..9, crops 10..14).
            int count = 0;
            while (count < VillageData.QuotasPerPort)
            {
                byte exp = (byte)rng.Next(0, VillageData.ExportCount - 1); // 0..14 (exclude MagicDust=15)
                bool dup = false;
                for (int k = 0; k < count; k++) if (chosen[k] == exp) { dup = true; break; }
                if (dup) continue;
                chosen[count++] = exp;
            }
            for (int q = 0; q < VillageData.QuotasPerPort; q++)
            {
                byte exp = chosen[q];
                uint required = exp switch
                {
                    < 5 => (uint)(rng.Next(4, 15) * 100),    // Ores
                    < 10 => (uint)(rng.Next(2, 10) * 100),   // Bars
                    _ => (uint)(rng.Next(5, 20) * 100),      // Crops
                };
                state.PortQuotas[p][q].ExportRow = exp;
                state.PortQuotas[p][q].RequiredAmount = required;
                state.PortQuotas[p][q].FulfilledAmount = 0;
                state.PortQuotas[p][q].BonusPercent = 30;
            }
        }
    }

    /// <summary>Persists <paramref name="state"/> atomically to SQLite. Caller must hold <see cref="VillageTownState.Gate"/>.</summary>
    public static void SaveLocked(VillageTownState state, SaveDatabase? db = null)
        => SaveLocked(state, db ?? Saves.Db, changesOnly: false);

    internal static void SaveLocked(VillageTownState state, SaveDatabase db, bool changesOnly)
    {
        var snap = state.ToStoreSnapshot();
        if (changesOnly) VillageStore.SaveChanges(db, snap);
        else VillageStore.Save(db, snap);
        state.Dirty = false;
        state.LastSavedUtc = ClockUtcSeconds();
    }

    /// <summary>Acquires <see cref="VillageTownState.Gate"/> and persists to SQLite.</summary>
    public static void Save(VillageTownState state, SaveDatabase? db = null)
    {
        lock (state.Gate) SaveLocked(state, db);
    }

    /// <summary>
    /// Advances the single authoritative simulation clock for <paramref name="state"/> up to <paramref name="nowUtc"/>.
    /// Caller must hold <see cref="VillageTownState.Gate"/>. Returns true if any state changed.
    /// </summary>
    public static bool SimulateLocked(VillageTownState state, long nowUtc, SettlersSettings? settingsOverride = null)
    {
        var settings = settingsOverride ?? SettlersModule.Settings;
        double disenchantRate = state.DisenchantQueue.Count == 0 ? 0 :
            VillageWorkersAndEconomy.JobSpeedLocked(state, VillageData.JobDisenchanting, VillageData.JobTypeDisenchanting)
            * Math.Max(0, settings.DisenchantingSpeedMultiplier);
        bool changed = false;
        if (state.PendingDisenchantSeconds > 0)
        {
            AdvanceDisenchantLocked(state, disenchantRate * state.PendingDisenchantSeconds);
            state.PendingDisenchantSeconds = 0;
            changed = true;
        }
        if (state.LastSimulatedUtc <= 0)
        {
            state.LastSimulatedUtc = nowUtc;
            return true;
        }

        long rawElapsed = nowUtc - state.LastSimulatedUtc;
        if (rawElapsed < 0 || (rawElapsed == 0 && state.PendingSimulationSeconds <= 0)) return changed;

        long dt = settings.OfflineCatchupEnabled
            ? Math.Min(rawElapsed, MaxOfflineCatchupSeconds)
            : Math.Min(rawElapsed, MaxNoOfflineStepSeconds);

        // Unprocessed time from the bounded loop remains separate from the wall clock, including across saves.
        state.LastSimulatedUtc = nowUtc;

        double burnMult = Math.Max(0.0, settings.GoldBurnRateMultiplier);
        double previousPending = state.PendingSimulationSeconds;
        double remainingDt = dt + previousPending;
        double totalProductiveSeconds = 0.0;

        // Event-stepped simulation (mirrors Game::Village::Simulate @ 0x1424c5250):
        // Step to whichever happens first: end of interval, treasury hits 0, or a Mining/Smelting input depletes,
        // so workers whose ore runs out stop burning treasury wages cleanly mid-offline-catchup.
        const int MaxSteps = 64;
        int step;
        for (step = 0; step < MaxSteps && remainingDt > 0; step++)
        {
            long activeWageSum = ComputeActiveWageSumLocked(state);
            double effectiveWagePerHour = activeWageSum * burnMult;

            double maxAffordableDt = remainingDt;
            bool treasuryRunsOut = false;
            if (effectiveWagePerHour > 0.0)
            {
                if (state.TreasuryGold == 0)
                {
                    state.GoldBurnRemainder = 0;
                    break;
                }
                decimal totalUnitsAvailable = (decimal)state.TreasuryGold * 3600m - state.GoldBurnRemainder;
                if (totalUnitsAvailable <= 0m)
                {
                    state.TreasuryGold = 0;
                    state.GoldBurnRemainder = 0;
                    changed = true;
                    break;
                }
                decimal unitsNeeded = (decimal)effectiveWagePerHour * (decimal)remainingDt;
                if (unitsNeeded > totalUnitsAvailable)
                {
                    maxAffordableDt = (double)(totalUnitsAvailable / (decimal)effectiveWagePerHour);
                    treasuryRunsOut = true;
                }
            }

            double nextDepleteDt = EarliestInputDepletionSecondsLocked(state, settings, out int depletedRow, out uint depletedStock);
            double nextShipArrivalDt = EarliestShipArrivalSecondsLocked(state);
            double stepDt = Math.Min(maxAffordableDt, Math.Min(nextDepleteDt, nextShipArrivalDt));
            // Stop charging wages at the end of the queue, even across a long offline interval.
            if (disenchantRate > 0)
            {
                double work = VillageDisenchantingService.RemainingWork(state.DisenchantQueue);
                if (work > 0) stepDt = Math.Min(stepDt, work / disenchantRate);
            }
            if (stepDt <= 0)
            {
                if (treasuryRunsOut)
                {
                    state.TreasuryGold = 0;
                    state.GoldBurnRemainder = 0;
                    changed = true;
                }
                break;
            }

            if (effectiveWagePerHour > 0.0)
            {
                if (treasuryRunsOut && stepDt == maxAffordableDt)
                {
                    state.TreasuryGold = 0;
                    state.GoldBurnRemainder = 0;
                    changed = true;
                }
                else
                {
                    decimal accum = (decimal)effectiveWagePerHour * (decimal)stepDt + state.GoldBurnRemainder;
                    long wholeUnits = (long)Math.Floor(accum);
                    long goldConsumed = wholeUnits / 3600L;
                    uint newRemainder = (uint)(wholeUnits % 3600L);
                    uint previousGold = state.TreasuryGold, previousRemainder = state.GoldBurnRemainder;
                    state.TreasuryGold = goldConsumed >= state.TreasuryGold ? 0u : state.TreasuryGold - (uint)goldConsumed;
                    state.GoldBurnRemainder = state.TreasuryGold == 0 ? 0u : newRemainder;
                    changed |= previousGold != state.TreasuryGold || previousRemainder != state.GoldBurnRemainder;
                }
            }

            if (VillageWorkersAndEconomy.SimulateProductionLocked(state, stepDt, settings,
                stepDt == nextDepleteDt ? depletedRow : -1, depletedStock))
                changed = true;
            if (AdvanceSailingShipsLocked(state, stepDt))
                changed = true;
            if (disenchantRate > 0 && AdvanceDisenchantLocked(state, disenchantRate * stepDt))
                changed = true;
            if (AccumulateFundedMapSecondsLocked(state, stepDt))
                changed = true;

            totalProductiveSeconds += stepDt;
            remainingDt -= stepDt;

            if (treasuryRunsOut && state.TreasuryGold == 0)
                break;
        }

        state.PendingSimulationSeconds = step == MaxSteps ? Math.Max(0, remainingDt) : 0;
        changed |= state.PendingSimulationSeconds != previousPending;

        // Notify external simulation callbacks on the same authoritative clock & cutoff.
        if (OnSimulateTick is { } tickHandlers)
        {
            foreach (Func<VillageTownState, double, long, bool> handler in Delegate.EnumerateInvocationList(tickHandlers))
            {
                try
                {
                    if (handler(state, totalProductiveSeconds, nowUtc))
                        changed = true;
                }
                catch (Exception ex) { Console.WriteLine($"[settlers] OnSimulateTick handler failed: {ex.Message}"); }
            }
        }

        return changed;
    }

    /// <summary>
    /// Advances sailing ships by <paramref name="fundedSeconds"/> (bounded by treasury gold / wage burn),
    /// updating <see cref="TownShip.ElapsedSeconds"/> and <c>0x1424c7c10</c> progress units (<c>TimerElapsed</c>/<c>TimerTotal</c>).
    /// Caller must hold <see cref="VillageTownState.Gate"/>.
    /// </summary>
    public static bool AdvanceSailingShipsLocked(VillageTownState state, double fundedSeconds)
    {
        if (fundedSeconds <= 0.0) return false;
        bool changed = false;
        for (int i = 0; i < state.Ships.Length; i++)
        {
            var s = state.Ships[i];
            if (!s.IsAtSea) continue;
            double totalSec = s.TotalVoyageSeconds;
            uint target = Operations.VillageShippingService.ComputeTravelTime(s.PortRow, 0, 1.0).ProgressTarget;
            double nextElapsed = Math.Min(totalSec, s.ElapsedSeconds + fundedSeconds);
            uint elapsedProg = (uint)Math.Clamp((long)Math.Round(target * (nextElapsed / totalSec)), 0, target);
            if (nextElapsed >= totalSec - 1e-6)
            {
                nextElapsed = totalSec;
                elapsedProg = target;
            }
            if (Math.Abs(nextElapsed - s.ElapsedSeconds) > 1e-9 || s.TimerElapsed != elapsedProg || s.TimerTotal != target)
            {
                s.ElapsedSeconds = nextElapsed;
                s.TimerTotal = target;
                s.TimerElapsed = elapsedProg;
                changed = true;
            }
        }
        return changed;
    }

    static bool AdvanceDisenchantLocked(VillageTownState state, double work)
    {
        if (!VillageDisenchantingService.AdvanceQueue(state.DisenchantQueue, work)) return false;
        (state.DisenchantElapsed, state.DisenchantTotal) =
            VillageDisenchantingService.BuildDisenchantTimer(state.DisenchantQueue);
        return true;
    }

    static bool AccumulateFundedMapSecondsLocked(VillageTownState state, double fundedSeconds)
    {
        if (fundedSeconds <= 0.0) return false;
        bool changed = false;
        for (int i = 0; i < state.MapDevices.Length; i++)
        {
            var d = state.MapDevices[i];
            if (!d.IsRunning) continue;
            d.PendingFundedSeconds += fundedSeconds;
            changed = true;
        }
        return changed;
    }

    static double EarliestShipArrivalSecondsLocked(VillageTownState state)
    {
        double earliest = double.PositiveInfinity;
        for (int i = 0; i < state.Ships.Length; i++)
        {
            var s = state.Ships[i];
            if (!s.IsAtSea) continue;
            double rem = s.TotalVoyageSeconds - s.ElapsedSeconds;
            if (rem <= 1e-6) return 0.001;
            if (rem < earliest) earliest = rem;
        }
        return earliest;
    }

    static double EarliestInputDepletionSecondsLocked(VillageTownState state, SettlersSettings settings,
        out int productionRow, out uint inputStock)
    {
        productionRow = -1;
        inputStock = 0;
        double earliest = double.PositiveInfinity;

        CheckSpilloverDepletionLocked(state, VillageData.JobTypeMining, Math.Max(0.0, settings.MiningSpeedMultiplier),
            ref earliest, ref productionRow, ref inputStock);
        CheckSpilloverDepletionLocked(
            state, VillageData.JobTypeSmelting, Math.Max(0.0, settings.SmeltingSpeedMultiplier),
            ref earliest, ref productionRow, ref inputStock);
        return earliest;
    }

    static void CheckSpilloverDepletionLocked(
        VillageTownState state,
        byte jobType,
        double speedMult,
        ref double earliest,
        ref int productionRow,
        ref uint inputStock)
    {
        if (speedMult <= 0.0) return;

        var prods = VillageData.Productions;
        long spilloverSpeed = 0;
        int firstNonDepleted = -1;

        for (int i = 0; i < prods.Count; i++)
        {
            var prod = prods[i];
            if (prod.Row >= VillageData.ProductionCount
                || prod.InputResource is not int inRes
                || prod.JobRow is not byte jobRow)
                continue;
            if (jobRow >= VillageData.Jobs.Count || VillageData.Jobs[jobRow].JobType != jobType) continue;

            uint stock = state.Resources[inRes];
            long baseSpeed = VillageWorkersAndEconomy.JobSpeedLocked(state, jobRow, jobType);
            long effectiveSpeed = (long)Math.Round(baseSpeed * speedMult);
            if (stock == 0)
                spilloverSpeed += effectiveSpeed;
            else if (firstNonDepleted < 0)
                firstNonDepleted = i;
        }

        if (firstNonDepleted < 0) return;

        for (int i = 0; i < prods.Count; i++)
        {
            var prod = prods[i];
            if (prod.Row >= VillageData.ProductionCount
                || prod.InputResource is not int inRes
                || prod.JobRow is not byte jobRow)
                continue;
            if (jobRow >= VillageData.Jobs.Count || VillageData.Jobs[jobRow].JobType != jobType) continue;

            uint stock = state.Resources[inRes];
            if (stock == 0) continue;

            long baseSpeed = VillageWorkersAndEconomy.JobSpeedLocked(state, jobRow, jobType);
            long effectiveSpeed = (long)Math.Round(baseSpeed * speedMult);
            if (i == firstNonDepleted) effectiveSpeed += spilloverSpeed;
            if (effectiveSpeed <= 0) continue;

            long costPerItem = (long)prod.BaseProductionTime * 100L;
            decimal workRemaining = (decimal)stock * costPerItem - state.ProductionProgress[prod.Row];
            double sec = workRemaining <= 0m ? 0.001 : (double)(workRemaining / effectiveSpeed);
            if (sec < earliest)
            {
                earliest = sec;
                productionRow = prod.Row;
                inputStock = stock;
            }
        }
    }

    /// <summary>
    /// Computes the hourly wage sum of workers actively working right now (matching <c>0x1424c382f</c>).
    /// Idle workers, kidnapped/lost workers, and workers whose station has no pending input/crop/voyage/map do not burn gold.
    /// </summary>
    public static long ComputeActiveWageSumLocked(VillageTownState state)
    {
        long sum = 0;
        for (int i = 0; i < state.Workers.Count; i++)
        {
            var w = state.Workers[i];
            if (IsWorkerActivelyConsumingWagesLocked(state, w))
                sum += w.WagePerHour;
        }
        return sum;
    }

    static bool IsWorkerActivelyConsumingWagesLocked(VillageTownState state, TownWorker worker)
    {
        if (worker.Status != 0) return false;
        byte job = worker.AssignedJobRow;
        if (job == VillageData.JobIdling || job == InstanceVillage.NoneRow || job >= VillageData.Jobs.Count)
            return false;

        var info = VillageData.Jobs[job];
        return info.JobType switch
        {
            VillageData.JobTypeMining =>
                info.SubIndex < 5 && HasAnyResourceLocked(state, VillageData.ResPendingIron, 5),
            VillageData.JobTypeSmelting => info.SubIndex < 5 && HasAnyResourceLocked(state, VillageData.ResIronOre, 5),
            VillageData.JobTypeFarming => info.SubIndex < VillageData.FarmPlotCount
                && state.FarmPlotCropResource[info.SubIndex] is >= VillageData.ResWheat and <= VillageData.ResOrbisfera,
            VillageData.JobTypeDisenchanting => state.DisenchantQueue.Any(r => r.ElapsedSeconds < r.DurationSeconds),
            VillageData.JobTypeMapping => info.SubIndex < VillageData.MapDeviceCount && state.MapDevices[info.SubIndex].IsRunning,
            VillageData.JobTypeShipping => info.SubIndex < VillageData.ShipCount && state.Ships[info.SubIndex].IsAtSea,
            VillageData.JobTypeFishing => true,
            _ => false,
        };
    }

    static bool HasAnyResourceLocked(VillageTownState state, int startIndex, int count)
    {
        for (int i = 0; i < count; i++)
            if (state.Resources[startIndex + i] > 0) return true;
        return false;
    }

    // ---- Cross-subsystem mutation helpers (for @shipping-mapping, @map-ores, @boss-arenas) --------------------------

    /// <summary>
    /// Atomically adds (or subtracts) a resource in <c>VillageResources</c> (<c>0..20</c>), updating both the cached
    /// authoritative state and SQLite <see cref="VillageStore"/>, then syncing any online players in that scope.
    /// </summary>
    public static uint AddResource(string account, string league, int resourceId, long delta, SaveDatabase? db = null)
    {
        if (resourceId is < 0 or >= VillageData.ResourceCount) return 0;
        var state = GetState(account, league, db);
        uint updated;
        lock (state.Gate)
        {
            long next = (long)state.Resources[resourceId] + delta;
            updated = state.Resources[resourceId] = (uint)Math.Clamp(next, 0L, uint.MaxValue);
            SaveLocked(state, db);
        }
        return updated;
    }

    public static async Task<uint> AddResourceAsync(Player player, int resourceId, long delta)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        uint updated = AddResource(account, league, resourceId, delta);
        await SyncStateAsync(player);
        return updated;
    }

    /// <summary>Atomically spends <paramref name="amount"/> gold from the player's account gold (flushing pinned stash gold
    /// to SQLite in the same transaction and sending S→C <c>0x02aa</c>).</summary>
    public static async Task<bool> TrySpendGoldAsync(Player player, uint amount, string reason)
    {
        if (amount == 0) return true;
        var stash = G.PersonalStashOf(player);
        uint? after = Saves.Atomically(() =>
        {
            if (stash.TrySpendGold(amount) is not uint left) return (uint?)null;
            Saves.FlushSession(Program.CharacterName(player), player.Character.Account, player.Character.League);
            return left;
        });
        if (after is not uint remaining) return false;
        await Program.Send(player, InstanceEntities.Gold(remaining), $"0x02aa {reason} (-{amount}g, now {remaining}g)");
        return true;
    }

    /// <summary>Atomically deducts <paramref name="amount"/> from the town treasury under lock. Caller must hold <see cref="VillageTownState.Gate"/>.</summary>
    public static bool TrySpendTreasuryGoldLocked(VillageTownState state, uint amount)
    {
        if (amount == 0) return true;
        if (state.TreasuryGold < amount) return false;
        state.TreasuryGold -= amount;
        if (state.TreasuryGold == 0) state.GoldBurnRemainder = 0;
        return true;
    }

    /// <summary>Atomically deducts multiple resource costs under lock, or deducts nothing and returns false.</summary>
    public static bool TrySpendResourcesLocked(VillageTownState state, IReadOnlyDictionary<int, uint> costs)
    {
        foreach (var (resId, amount) in costs)
        {
            if (amount == 0) continue;
            if (resId is < 0 or >= VillageData.ResourceCount || state.Resources[resId] < amount)
                return false;
        }
        foreach (var (resId, amount) in costs)
            if (amount > 0) state.Resources[resId] -= amount;
        return true;
    }

    internal static bool SettleMutationLocked(VillageTownState state, long now)
    {
        // Already accrued time remains payable even if UTC moves backwards.
        state.Dirty |= SimulateLocked(state, Math.Max(now, state.LastSimulatedUtc));
        return state.PendingSimulationSeconds <= 0;
    }

    // A command cannot change the configuration used by older productive time. Each batch keeps the simulation's
    // 64-step limit; yielding outside Gate allows ticks and other towns to run. Commands share one account/league queue.
    internal static async Task<bool> MutateAfterCatchupAsync(Player player, VillageTownState state, Func<long, bool> mutate)
    {
        var queue = Mutations.GetOrCreateValue(state);
        await queue.Gate.WaitAsync();
        try
        {
            while (!player.Closed && !player.LeavingArea
                && States.TryGetValue(state.Scope, out var current) && ReferenceEquals(current, state))
            {
                lock (state.Gate)
                {
                    long now = ClockUtcSeconds();
                    if (SettleMutationLocked(state, now)) return mutate(now);
                }
                await Task.Yield();
            }
            return false;
        }
        finally { queue.Gate.Release(); }
    }

    /// <summary>Settles older work in bounded batches, then mutates, persists and syncs the town.</summary>
    public static async Task<bool> SaveAndSyncAsync(
        Player player,
        Func<VillageTownState, bool> mutate,
        bool syncWorkers = false,
        bool syncRecruits = false,
        bool syncShips = false,
        bool syncQuotas = false)
    {
        var state = GetState(player);
        bool changed = await MutateAfterCatchupAsync(player, state, _ =>
        {
            bool changed = mutate(state);
            if (changed) SaveLocked(state);
            return changed;
        });
        if (!changed) return false;

        if (syncWorkers) await SyncWorkersAsync(player, state);
        if (syncRecruits) await SyncRecruitsAsync(player, state);
        if (syncShips) await SyncShipsAsync(player, state);
        if (syncQuotas) await SyncQuotasAsync(player, state);
        await SyncStateAsync(player, state);
        return true;
    }

    /// <summary>Runs one simulation tick for <paramref name="player"/> and pushes updated state if anything changed.
    /// Keeps tick progress in memory and avoids 1 Hz full-table SQLite rewrites; state flushes on mutations, area leave, or periodic 60s checkpoint.</summary>
    public static async Task TickPlayerAsync(Player player)
    {
        var state = GetState(player);
        long now = ClockUtcSeconds();
        bool changed;
        lock (state.Gate)
        {
            changed = SimulateLocked(state, now);
            if (changed)
            {
                state.Dirty = true;
                if (now - state.LastSavedUtc >= 60)
                    SaveLocked(state);
            }
        }
        if (changed) await SyncStateAsync(player, state);
    }

    // ---- Wire sync helpers (S→C 0x02c9 subtags 0x00..0x0c) -----------------------------------------------------------

    /// <summary>Sends the full initial Kingsmarch synchronization sequence on area entry (workers, recruits, ships, quotas, full state).</summary>
    public static async Task SyncFullAsync(Player player)
    {
        var state = GetState(player);
        long now = ClockUtcSeconds();
        byte[] workerPkt, recruitPkt;
        byte[][] shipPkts = new byte[VillageData.ShipCount][];
        byte[][] quotaPkts = new byte[VillageData.PortCount][];

        lock (state.Gate)
        {
            if (SimulateLocked(state, now)) SaveLocked(state);
            workerPkt = InstanceVillage.FullWorkerList(state.ToWireWorkers());
            recruitPkt = InstanceVillage.RecruitPool(state.RecruitPoolFlag, state.ToWireRecruits());
            for (int i = 0; i < VillageData.ShipCount; i++)
                shipPkts[i] = state.Ships[i].ToWireUpdate();
            for (int p = 0; p < VillageData.PortCount; p++)
            {
                var slots = new InstanceVillage.PortQuotaSlot[VillageData.QuotasPerPort];
                for (int q = 0; q < VillageData.QuotasPerPort; q++)
                    slots[q] = state.PortQuotas[p][q].ToWire();
                quotaPkts[p] = InstanceVillage.PortQuotas((byte)p, slots);
            }
        }

        await PublishStateAsync(player, state, force: true);
        await Program.Send(player, workerPkt, "0x02c9[0x00] village full worker list");
        await Program.Send(player, recruitPkt, "0x02c9[0x01] village recruit pool");
        for (int i = 0; i < VillageData.ShipCount; i++)
        {
            // Entry clears the transient name even for running devices. The timer and history live in 04.
            await Program.Send(player, InstanceVillage.MapDeviceCurrentMapName((byte)i, ""),
                $"0x02c9[0x0d] clear map device {i} name");
            await Program.Send(player, shipPkts[i], $"0x02c9[0x02] village ship {i} state");
        }
        await Program.Send(player, InstanceVillage.ActiveRewardNotice(0), "0x02c9[0x08] clear active reward notice");
        for (int p = 0; p < VillageData.PortCount; p++)
            await Program.Send(player, quotaPkts[p], $"0x02c9[0x03] village port {p + 1} quotas");

        await NotifyStateSyncedAsync(player, state);
    }

    public static async Task SyncStateAsync(Player player, VillageTownState? existing = null)
    {
        var state = existing ?? GetState(player);
        await PublishStateAsync(player, state, force: false);
        await NotifyStateSyncedAsync(player, state);
    }

    // Typed output admission keeps snapshot/deduplication together in predictive and framed areas.
    static Task PublishStateAsync(Player player, VillageTownState state, bool force)
    {
        var expectedInstance = player.Instance;
        bool StillHere() => player.Connection.Connected && !player.Closed && !player.LeavingArea
            && !Program.OutputEnded(player) && player.Connection.Ended?.Task.IsCompleted != true
            && ReferenceEquals(player.Instance, expectedInstance);
        if (!StillHere()) return Task.CompletedTask;
        return G.SendWorldBatch(player, [], _ =>
        {
            lock (state.Gate)
            {
                var snapshot = state.ToWireSnapshot((ulong)Math.Max(0, ClockUtcSeconds()));
                // Only the clock stamps may differ on an unchanged display; compare the complete native payload.
                var content = InstanceVillage.FullVillageState(snapshot with { StateTimestamp = 0, ServerNowSeconds = 0 });
                var published = Publications.GetOrCreateValue(player);
                lock (published.Gate)
                {
                    if (!force && ReferenceEquals(published.State, state)
                        && published.Content is { } previous && content.AsSpan().SequenceEqual(previous)) return null;
                    published.State = state;
                    published.Content = content;
                }
                return new OutputBatch(OutputRecord.Immediate(InstanceVillage.FullVillageState(snapshot),
                    "0x02c9[0x04] full village state"));
            }
        }, still: StillHere);
    }

    public static async Task SyncWorkersAsync(Player player, VillageTownState? existing = null)
    {
        var state = existing ?? GetState(player);
        byte[] pkt;
        lock (state.Gate) pkt = InstanceVillage.FullWorkerList(state.ToWireWorkers());
        await Program.Send(player, pkt, "0x02c9[0x00] village full worker list");
    }

    public static async Task SyncRecruitsAsync(Player player, VillageTownState? existing = null)
    {
        var state = existing ?? GetState(player);
        byte[] pkt;
        lock (state.Gate) pkt = InstanceVillage.RecruitPool(state.RecruitPoolFlag, state.ToWireRecruits());
        await Program.Send(player, pkt, "0x02c9[0x01] village recruit pool");
    }

    public static async Task SyncShipsAsync(Player player, VillageTownState? existing = null)
    {
        var state = existing ?? GetState(player);
        byte[][] pkts = new byte[VillageData.ShipCount][];
        lock (state.Gate)
        {
            for (int i = 0; i < VillageData.ShipCount; i++)
                pkts[i] = state.Ships[i].ToWireUpdate();
        }
        for (int i = 0; i < VillageData.ShipCount; i++)
            await Program.Send(player, pkts[i], $"0x02c9[0x02] village ship {i} update");
    }

    public static async Task SyncQuotasAsync(Player player, VillageTownState? existing = null)
    {
        var state = existing ?? GetState(player);
        byte[][] pkts = new byte[VillageData.PortCount][];
        lock (state.Gate)
        {
            for (int p = 0; p < VillageData.PortCount; p++)
            {
                var slots = new InstanceVillage.PortQuotaSlot[VillageData.QuotasPerPort];
                for (int q = 0; q < VillageData.QuotasPerPort; q++)
                    slots[q] = state.PortQuotas[p][q].ToWire();
                pkts[p] = InstanceVillage.PortQuotas((byte)p, slots);
            }
        }
        for (int p = 0; p < VillageData.PortCount; p++)
            await Program.Send(player, pkts[p], $"0x02c9[0x03] village port {p + 1} quotas");
    }

    public static Task SendToastAsync(Player player, byte a, byte b, byte c, bool kindB = false)
    {
        byte[] pkt = kindB ? InstanceVillage.ToastNotificationB(a, b, c) : InstanceVillage.ToastNotificationA(a, b, c);
        return Program.Send(player, pkt, $"0x02c9[{(kindB ? "0x0c" : "0x0b")}] village toast ({a}, {b}, {c})");
    }

    /// <summary>Broadcasts a full state sync to all tracked online players belonging to <paramref name="scope"/>.</summary>
    public static async Task BroadcastStateToScopeAsync(TownScope scope)
    {
        if (!States.TryGetValue(scope, out var state)) return;
        foreach (var player in OnlinePlayers.Keys)
        {
            if (player.Closed || player.LeavingArea) continue;
            if (ScopeOf(player) != scope) continue;
            try { await SyncStateAsync(player, state); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    static async Task NotifyStateSyncedAsync(Player player, VillageTownState state)
    {
        if (OnStateSynced is not { } handlers) return;
        foreach (Func<Player, VillageTownState, Task> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { await handler(player, state); }
            catch (Exception ex) { Console.WriteLine($"[settlers] OnStateSynced handler failed: {ex.Message}"); }
        }
    }
}
