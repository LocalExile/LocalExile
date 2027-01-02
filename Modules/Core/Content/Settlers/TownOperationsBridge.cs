using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers.Bosses;
using GameServer.Modules.Settlers.Operations;
using GameServer.Modules.Settlers.Town;
using GameServer.Storage;

namespace GameServer.Modules.Settlers;

/// <summary>
/// Authoritative bridge implementing both <see cref="IOperationsHost"/> and <see cref="IVillageOreSink"/> directly
/// over <see cref="VillageTownService"/> (<see cref="VillageTownState"/> + <see cref="VillageTownState.Gate"/> +
/// <see cref="VillageStore"/>). Eliminates any split-brain cache between Town, Operations, MapOres, and Bosses.
/// </summary>
public sealed class TownOperationsBridge : IOperationsHost, IVillageOreSink
{
    readonly ConcurrentDictionary<TownScope, byte> _dirty = new();
    readonly SaveDatabase? _dbOverride;

    public TownOperationsBridge(SaveDatabase? dbOverride = null) => _dbOverride = dbOverride;

    public Func<SettlersSettings>? SettingsOverride { get; set; }

    public SettlersSettings Settings => SettingsOverride?.Invoke() ?? SettlersModule.Settings;

    public long ClockUtcSeconds => VillageTownService.ClockUtcSeconds();

    public bool UsesAuthoritativeClock => true;

    VillageTownState StateFor(string account, string league) =>
        VillageTownService.GetState(account, league, _dbOverride);

    public void Clear() => _dirty.Clear();

    public void SimulateToNow(string account, string league)
    {
        var state = StateFor(account, league);
        long now = ClockUtcSeconds;
        lock (state.Gate)
        {
            if (VillageTownService.SimulateLocked(state, now, Settings))
            {
                state.Dirty = true;
                _dirty[state.Scope] = 1;
                if (now - state.LastSavedUtc >= 60)
                {
                    VillageTownService.SaveLocked(state, _dbOverride);
                    _dirty.TryRemove(state.Scope, out _);
                }
            }
        }
    }

    public double ConsumePendingMapSeconds(string account, string league, int deviceIndex)
    {
        if (deviceIndex is < 0 or >= VillageData.MapDeviceCount) return 0.0;
        var state = StateFor(account, league);
        lock (state.Gate)
        {
            double sec = state.MapDevices[deviceIndex].PendingFundedSeconds;
            if (sec <= 0.0) return 0.0;
            state.MapDevices[deviceIndex].PendingFundedSeconds = 0.0;
            state.Dirty = true;
            _dirty[state.Scope] = 1;
            return sec;
        }
    }

    public double ConsumePendingDisenchantSeconds(string account, string league)
    {
        var state = StateFor(account, league);
        lock (state.Gate)
        {
            double sec = state.PendingDisenchantSeconds;
            if (sec <= 0.0) return 0.0;
            state.PendingDisenchantSeconds = 0.0;
            state.Dirty = true;
            _dirty[state.Scope] = 1;
            return sec;
        }
    }

    public bool HasActiveWork(string account, string league)
    {
        var state = StateFor(account, league);
        lock (state.Gate)
        {
            for (int i = 0; i < state.Ships.Length; i++)
                if (state.Ships[i].State == VillageShippingService.ShipStateSailing) return true;
            for (int i = 0; i < state.MapDevices.Length; i++)
                if (state.MapDevices[i].State == VillageMappingService.DeviceStateRunning
                    || state.MapDevices[i].PendingFundedSeconds > 0.0) return true;
            if (state.DisenchantQueue.Count > 0 || state.PendingDisenchantSeconds > 0.0) return true;
            return false;
        }
    }

    public VillageStore.TownSnapshot? ReadSnapshot(string account, string league)
    {
        var state = StateFor(account, league);
        lock (state.Gate)
            return state.ToStoreSnapshot();
    }

    public T MutateSnapshot<T>(
        string account,
        string league,
        Func<VillageStore.TownSnapshot, (VillageStore.TownSnapshot? Next, T Result)> mutate,
        bool persistNow = true)
    {
        var state = StateFor(account, league);
        lock (state.Gate)
        {
            var current = state.ToStoreSnapshot();
            var (next, result) = mutate(current);
            if (next is not null)
            {
                if (persistNow && (_dbOverride ?? Saves.Db).InAtomic)
                    RestoreOnRollback(state, () => state.ApplyFromStoreSnapshot(current));
                state.ApplyFromStoreSnapshot(next);
                if (persistNow)
                {
                    VillageTownService.SaveLocked(state, _dbOverride);
                    _dirty.TryRemove(state.Scope, out _);
                }
                else
                {
                    state.Dirty = true;
                    _dirty[state.Scope] = 1;
                }
            }
            return result;
        }
    }

    public void WithTownTransaction(string account, string league, Action work)
    {
        var state = StateFor(account, league);
        lock (state.Gate) (_dbOverride ?? Saves.Db).Atomically(work);
    }

    public void MutateRewardItems(string account, string league,
        Func<IReadOnlyList<VillageStore.RewardItemRow>, List<VillageStore.RewardItemRow>?> change)
    {
        var state = StateFor(account, league);
        var db = _dbOverride ?? Saves.Db;
        lock (state.Gate) db.Atomically(() =>
        {
            if (change(state.RewardItems) is not { } next) return;
            VillageStore.SaveRewardItems(db, state.Account, state.League, next);
            var before = state.RewardItems.ToArray();
            db.OnRollback(() =>
            {
                state.RewardItems.Clear();
                state.RewardItems.AddRange(before);
            });
            state.RewardItems.Clear();
            state.RewardItems.AddRange(next);
        });
    }

    void RestoreOnRollback(VillageTownState state, Action restore)
    {
        bool dirty = state.Dirty;
        long lastSaved = state.LastSavedUtc;
        bool pendingFlush = _dirty.ContainsKey(state.Scope);
        (_dbOverride ?? Saves.Db).OnRollback(() =>
        {
            restore();
            state.Dirty = dirty;
            state.LastSavedUtc = lastSaved;
            if (pendingFlush) _dirty[state.Scope] = 1;
        });
    }

    public void FlushIfDirty(string account, string league)
    {
        var scope = TownScope.Of(account, league);
        if (!_dirty.TryRemove(scope, out _)) return;
        var state = StateFor(account, league);
        lock (state.Gate)
            VillageTownService.SaveLocked(state, _dbOverride);
    }

    public uint GetResource(string account, string league, int resourceId)
    {
        if (resourceId is < 0 or >= VillageData.ResourceCount) return 0u;
        var state = StateFor(account, league);
        lock (state.Gate)
            return state.Resources[resourceId];
    }

    public uint AddResource(string account, string league, int resourceId, long delta)
    {
        uint updated = VillageTownService.AddResource(account, league, resourceId, delta, _dbOverride);
        _dirty.TryRemove(TownScope.Of(account, league), out _);
        return updated;
    }

    public bool TrySpendResources(string account, string league, IReadOnlyList<(int ResourceId, uint Amount)> costs)
    {
        var state = StateFor(account, league);
        var totals = new Dictionary<int, uint>();
        for (int i = 0; i < costs.Count; i++)
        {
            var (rid, amt) = costs[i];
            if (amt == 0) continue;
            totals[rid] = (uint)Math.Min((long)totals.GetValueOrDefault(rid) + amt, uint.MaxValue);
        }
        var db = _dbOverride ?? Saves.Db;
        lock (state.Gate) return db.Atomically(() =>
        {
            uint[] before = [.. state.Resources];
            if (!VillageTownService.TrySpendResourcesLocked(state, totals))
                return false;
            RestoreOnRollback(state, () => before.CopyTo(state.Resources, 0));
            if (state.Dirty)
            {
                // Unflushed production may have supplied the resources being spent.
                VillageTownService.SaveLocked(state, db, changesOnly: true);
                _dirty.TryRemove(state.Scope, out _);
            }
            else
            {
                foreach (int resourceId in totals.Keys)
                    VillageStore.SetResourceBalance(db, state.Account, state.League, resourceId, state.Resources[resourceId]);
            }
            return true;
        });
    }

    public uint GetTreasuryGold(string account, string league)
    {
        var state = StateFor(account, league);
        lock (state.Gate)
            return state.TreasuryGold;
    }

    public bool TrySpendPlayerOrTreasuryGoldInTransaction(Player player, uint amount, out uint? playerGoldAfter)
    {
        playerGoldAfter = null;
        if (amount == 0) return true;
        var (account, league) = VillageStore.ScopeOf(player);
        var state = StateFor(account, league);
        var db = _dbOverride ?? Saves.Db;
        lock (state.Gate)
        {
            var stash = PersonalStashOf(player);
            if (stash.TrySpendGold(amount) is uint left)
            {
                playerGoldAfter = left;
                if (Saves.IsOpen) Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
                return true;
            }
            uint beforeTreasury = state.TreasuryGold;
            uint beforeRemainder = state.GoldBurnRemainder;
            if (!VillageTownService.TrySpendTreasuryGoldLocked(state, amount))
                return false;
            if (db.InAtomic)
                RestoreOnRollback(state, () => { state.TreasuryGold = beforeTreasury; state.GoldBurnRemainder = beforeRemainder; });
            VillageTownService.SaveLocked(state, db, changesOnly: true);
            _dirty.TryRemove(state.Scope, out _);
            return true;
        }
    }

    public async Task<bool> TrySpendPlayerOrTreasuryGoldAsync(Player player, uint amount, string reason)
    {
        if (amount == 0) return true;
        var (account, league) = VillageStore.ScopeOf(player);
        uint? leftAfter = null;
        bool ok = false;
        WithTownTransaction(account, league, () => ok = TrySpendPlayerOrTreasuryGoldInTransaction(player, amount, out leftAfter));
        if (!ok) return false;
        if (leftAfter is uint left)
            await Send(player, InstanceEntities.Gold(left), $"0x02aa {reason} (-{amount}g, now {left}g)");
        return true;
    }

    public IReadOnlyList<OperationsWorkerView> GetWorkersForJob(string account, string league, byte villageJobRow)
    {
        var state = StateFor(account, league);
        lock (state.Gate)
        {
            if (state.Workers.Count == 0) return [];
            var list = new List<OperationsWorkerView>();
            for (int i = 0; i < state.Workers.Count; i++)
            {
                var w = state.Workers[i];
                if (w.Status != 0 || w.AssignedJobRow != villageJobRow) continue;
                int dis = 0, map = 0, ship = 0;
                for (int s = 0; s < w.Skills.Count; s++)
                {
                    var sk = w.Skills[s];
                    if (sk.JobTypeRow == OperationsData.JobTypeDisenchanting) dis = Math.Max(dis, sk.Rank);
                    else if (sk.JobTypeRow == OperationsData.JobTypeMapping) map = Math.Max(map, sk.Rank);
                    else if (sk.JobTypeRow == OperationsData.JobTypeShipping) ship = Math.Max(ship, sk.Rank);
                }
                list.Add(new OperationsWorkerView(w.WorkerId, i, w.AssignedJobRow, dis, map, ship, IsAlive: true));
            }
            return list;
        }
    }

    public async Task<bool> KillWorkerAsync(Player? player, string account, string league, long workerId, byte lostJobRow)
    {
        var state = StateFor(account, league);
        bool keepForLostMapping = lostJobRow is >= OperationsData.JobLostMappingFirst
            and < OperationsData.JobLostMappingFirst + OperationsData.MapDeviceCount;
        int workerIdx = -1;
        lock (state.Gate)
        {
            workerIdx = state.Workers.FindIndex(w => w.WorkerId == workerId);
            if (workerIdx < 0) return false;
            if (keepForLostMapping)
                state.Workers[workerIdx].AssignedJobRow = lostJobRow;
            else
                state.Workers.RemoveAt(workerIdx);
            VillageTownService.SaveLocked(state, _dbOverride);
            _dirty.TryRemove(state.Scope, out _);
        }
        if (player is not null && workerIdx <= byte.MaxValue)
        {
            if (keepForLostMapping)
                await Send(player, InstanceVillage.SetWorkerJob((byte)workerIdx, lostJobRow),
                    $"0x02c9[0x07] village SetWorkerJob({workerIdx}, lost={lostJobRow})");
            else
                await Send(player, InstanceVillage.RemoveWorker((byte)workerIdx),
                    $"0x02c9[0x06] village RemoveWorker({workerIdx})");
        }
        return true;
    }

    public async Task<int> LoseAllWorkersOnJobAsync(Player? player, string account, string league, byte villageJobRow, byte lostJobRow)
    {
        var state = StateFor(account, league);
        var removedIndices = new List<int>();
        lock (state.Gate)
        {
            for (int i = state.Workers.Count - 1; i >= 0; i--)
            {
                if (state.Workers[i].Status == 0 && state.Workers[i].AssignedJobRow == villageJobRow)
                {
                    removedIndices.Add(i);
                    state.Workers.RemoveAt(i);
                }
            }
            if (removedIndices.Count == 0) return 0;
            VillageTownService.SaveLocked(state, _dbOverride);
            _dirty.TryRemove(state.Scope, out _);
        }
        if (player is not null)
        {
            foreach (int idx in removedIndices)
                if (idx <= byte.MaxValue)
                    await Send(player, InstanceVillage.RemoveWorker((byte)idx), $"0x02c9[0x06] village RemoveWorker({idx})");
        }
        return removedIndices.Count;
    }

    public Task SyncFullVillageStateAsync(Player player) =>
        VillageTownService.SyncStateAsync(player);

    public async Task<bool> OpenPirateBossPortalAsync(Player player, int shipIndex)
    {
        var at = player.Layout.Near(player.Walk.Position(AreaTime(player)));
        uint? portalId = await SettlersBossCallbacks.OpenBossArenaPortal(player, at, SettlersBossKind.AdmiralValerius);
        return portalId is not null;
    }

    public async Task<bool> OpenBanditBossPortalAsync(Player player, int deviceIndex)
    {
        var at = player.Layout.Near(player.Walk.Position(AreaTime(player)));
        uint? portalId = await SettlersBossCallbacks.OpenBossArenaPortal(player, at, SettlersBossKind.BanditLord);
        return portalId is not null;
    }

    public IReadOnlyList<InventoryItem> GetSharedInventoryItems(string account, string league, byte row, ItemCatalog catalog)
    {
        if (!VillageSharedInventories.IsSharedRow(row)) return [];
        var state = StateFor(account, league);
        lock (state.Gate)
        {
            var source = row == VillageSharedInventories.DisenchantRow ? state.DisenchantItems : state.MappingItems;
            return VillageSharedInventories.DeserializeList(source, catalog);
        }
    }

    public bool HasSharedInventoryItems(string account, string league, byte row)
    {
        if (!VillageSharedInventories.IsSharedRow(row)) return false;
        var state = StateFor(account, league);
        lock (state.Gate)
            return (row == VillageSharedInventories.DisenchantRow ? state.DisenchantItems : state.MappingItems).Count > 0;
    }

    public T MutateSharedInventory<T>(
        string account,
        string league,
        byte row,
        ItemCatalog catalog,
        Func<List<InventoryItem>, Func<uint>, (bool Changed, T Result)> mutate,
        bool persistNow = true)
    {
        var state = StateFor(account, league);
        var db = _dbOverride ?? Saves.Db;
        lock (state.Gate)
        {
            var savedList = row == VillageSharedInventories.DisenchantRow ? state.DisenchantItems : state.MappingItems;
            var beforeSaved = savedList.ToArray();
            uint beforeNextId = state.NextSharedItemId;
            var items = VillageSharedInventories.DeserializeList(savedList, catalog);
            uint nextId = Math.Max(VillageSharedInventories.FirstSharedItemId, state.NextSharedItemId);
            foreach (var it in items) if (it.Id >= nextId) nextId = it.Id + 1;

            var (changed, result) = mutate(items, () => nextId++);
            if (!changed) return result;

            if (persistNow && db.InAtomic)
            {
                RestoreOnRollback(state, () =>
                {
                    savedList.Clear();
                    savedList.AddRange(beforeSaved);
                    state.NextSharedItemId = beforeNextId;
                });
            }

            savedList.Clear();
            savedList.AddRange(VillageSharedInventories.SerializeList(items, catalog.Mods));
            state.NextSharedItemId = nextId;

            if (persistNow)
            {
                VillageTownService.SaveLocked(state, _dbOverride);
                _dirty.TryRemove(state.Scope, out _);
            }
            else
            {
                state.Dirty = true;
                _dirty[state.Scope] = 1;
            }
            return result;
        }
    }

    /// <summary>
    /// <see cref="IVillageOreSink"/> entry point called by <c>MapOres</c> (all 6 ore/dust encounters + Refiner's Bargain).
    /// Updates the authoritative <see cref="VillageTownState"/> + SQLite and pushes a live sync when applicable.
    /// </summary>
    public void GrantResource(Player player, VillageResourceKind resource, long amount, string source)
    {
        if (amount <= 0) return;
        GrantResourceDeferredSync(player, resource, amount, source);
        if (!player.Closed && !player.LeavingArea)
        {
            if (source.StartsWith("map-ore:", StringComparison.Ordinal))
                _ = KaruiShoresIntro.OnStrangeOreDiscoveredAsync(player, cleared: true);
            if (KaruiShoresIntro.NeedsVillageRuleset(player))
                _ = VillageTownService.SyncStateAsync(player);
        }
    }

    /// <inheritdoc />
    public void GrantResourceDeferredSync(Player player, VillageResourceKind resource, long amount, string source)
    {
        if (amount <= 0) return;
        var (account, league) = VillageStore.ScopeOf(player);
        AddResource(account, league, (int)resource, amount);
    }

    static bool OutputLive(Player player) => !player.Closed && !player.LeavingArea
        && !Program.OutputEnded(player) && player.Connection.Ended?.Task.IsCompleted != true;

    /// <inheritdoc />
    public async Task SyncResourceStateAsync(Player player, string source)
    {
        var expectedInstance = player.Instance;
        if (!OutputLive(player)) return;
        if (source.StartsWith("map-ore:", StringComparison.Ordinal))
            await KaruiShoresIntro.OnStrangeOreDiscoveredAsync(player, cleared: true);
        if (OutputLive(player) && ReferenceEquals(player.Instance, expectedInstance)
            && KaruiShoresIntro.NeedsVillageRuleset(player))
            await VillageTownService.SyncStateAsync(player);
    }

    /// <summary>
    /// Advances sailing ship countdown timers in <c>0x1424c7c10</c> progress units (<c>((dist/20) + 100) * 6000</c>)
    /// strictly by <paramref name="productiveSeconds"/> (bounded by treasury gold — never wall clock) in memory
    /// without forcing a per-second SQLite write.
    /// </summary>
    public bool OnSimulateTickLocked(VillageTownState state, double productiveSeconds, long nowUtc)
    {
        VillageTownService.AdvanceSailingShipsLocked(state, productiveSeconds);
        return false;
    }
}
