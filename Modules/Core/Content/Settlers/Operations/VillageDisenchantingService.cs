using System.Numerics;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>
/// Rog's Disenchanting service backed by <c>KalguurDisenchanting1</c> (inventory row 87, 12x10) and
/// <c>village_disenchant_queue</c>, routed exclusively through <see cref="IOperationsHost"/>.
/// <para>
/// Implements the exact decompiled 3.29.3c dust formula (<c>0x1424c6af0</c>) and eligibility checks (<c>0x1424c6970</c>):
/// <c>VillageUniqueDisenchantValues</c> (* 500), explicit mod sum via <c>VillageBalancePerLevelShared.__col6</c>,
/// +2%/quality, +50%/influence, +50%/corrupted implicit, exact 3-segment ilvl multiplier (50..100..500), scaled by
/// <see cref="SettlersSettings.DisenchantingSpeedMultiplier"/> and <see cref="SettlersSettings.DustYieldMultiplier"/>.
/// Intermediate timer advances update in-memory only (<c>persistNow: false</c>); SQLite is written only on item
/// start/completion/removal or disconnect.
/// </para>
/// </summary>
public sealed class VillageDisenchantingService(IOperationsHost host)
{
    const int CorruptedImplicitGenerationType = 5;

    /// <summary>Exact eligibility check (<c>0x1424c6970</c>): disenchantable class, identified, rarity 1..maxRarity, no socketed gems.</summary>
    public static string? CheckEligibility(Item item, ItemCatalog catalog)
    {
        OperationsData.EnsureLoaded();
        var bt = catalog.ByHash(item.TypeHash);
        if (bt is null || !OperationsData.IsDisenchantableClass(bt.Class))
            return "this item cannot be disenchanted";
        if (!item.Identified)
            return "unidentified items cannot be disenchanted";
        int rarity = (int)item.Rarity;
        if (rarity < (int)ItemRarity.Magic || rarity > OperationsData.DisenchantMaxRarity)
            return "only Magic, Rare, or Unique items can be disenchanted";
        foreach (var s in item.Sockets)
            if (s.Gem is not null) return "remove socketed gems before disenchanting";
        return null;
    }

    /// <summary>Exact retail dust formula (<c>0x1424c6af0</c>), optionally scaled by <paramref name="dustYieldMultiplier"/>.</summary>
    public static long ComputeDustValue(Item item, ItemCatalog catalog, bool hardMode = false, double dustYieldMultiplier = 1.0)
    {
        OperationsData.EnsureLoaded();
        long baseDust;
        if (item.Rarity == ItemRarity.Unique)
        {
            float uniqueVal = 1.0f;
            if (TryLookupUniqueValue(item, out var entry))
                uniqueVal = hardMode ? entry.RuthlessValue : entry.Value;
            baseDust = (long)Math.Round(uniqueVal * 500.0);
        }
        else
        {
            long modSum = 0;
            foreach (var mod in item.Mods)
            {
                if (mod.Section != ModSection.Explicit) continue;
                int reqLvl = catalog.Mods.ByHash(mod.Hash)?.Level ?? item.ItemLevel;
                modSum += OperationsData.BalanceForLevel(reqLvl).DisenchantModDustBase;
            }
            baseDust = modSum;
        }

        if (baseDust <= 0) return 0;

        int corruptedImplicits = 0;
        if (item.Corrupted)
        {
            foreach (var mod in item.Mods)
            {
                if (mod.Section != ModSection.Implicit) continue;
                if (catalog.Mods.ByHash(mod.Hash) is { GenerationType: CorruptedImplicitGenerationType })
                    corruptedImplicits++;
            }
        }

        int influenceCount = BitOperations.PopCount((uint)item.Influences);
        int bonusPct = item.Quality * OperationsData.DisenchantBonusPerQuality
            + influenceCount * OperationsData.DisenchantBonusPerInfluence
            + corruptedImplicits * OperationsData.DisenchantBonusPerCorruptedImplicit;

        long retailDust = (((baseDust * (100L + bonusPct)) / 100L) * ItemLevelMultiplier(item.ItemLevel)) / 100L;
        if (retailDust <= 0) return 0;
        return Math.Max(1L, (long)Math.Round(retailDust * Math.Max(0.0, dustYieldMultiplier)));
    }

    /// <summary>The dust formula's item level multiplier (<c>0x1424c6af0</c>): 50 below 46, then up to 100 at 68 and
    /// 500.</summary>
    static int ItemLevelMultiplier(int ilvl) => ilvl < 46 ? 50
        : ilvl < 68 ? ((ilvl * 50 - 2300) / 22) + 50
        : Math.Min(500, ((ilvl * 100 - 6800) / 4) + 100);

    // Existing saves express each duration in seconds of work by one rank-5 disenchanter.
    // 0x1424c2e20 and 0x1424c5250 advance the client counter by 100 * worker power per second.
    // A rank-5 power of 0 (missing table) counts as 1, so no duration divides by 0.
    static double WorkPerStoredSecond => Math.Max(1, VillageData.WorkerPower(5)) * 100.0;

    /// <summary>A row with a finite, positive duration and finite progress. Other rows are settled as done
    /// (<see cref="TickAsync"/>) and never timed.</summary>
    static bool IsValid(VillageStore.DisenchantQueueRow row) =>
        double.IsFinite(row.DurationSeconds) && row.DurationSeconds > 0 && double.IsFinite(row.ElapsedSeconds);

    /// <summary>A valid row whose work is done: its dust waits for <see cref="TickAsync"/>.</summary>
    static bool IsCompleted(VillageStore.DisenchantQueueRow row) =>
        IsValid(row) && row.ElapsedSeconds >= row.DurationSeconds;

    /// <summary>A row still being worked: the only rows the client's timer and cell describe.</summary>
    static bool IsPending(VillageStore.DisenchantQueueRow row) =>
        IsValid(row) && row.ElapsedSeconds < row.DurationSeconds;

    /// <summary>
    /// The work an item takes, as the client counts it for the item being disenchanted (0x141769310, its time left; the
    /// total's 0x141769650 divides the state's timer the same way): (100 + 100 for a unique, else 25 per explicit
    /// modifier) * 240 * the item level multiplier of the dust formula (50 below 46, then up to 100 at 68 and 500).
    /// </summary>
    public static double RetailWork(Item item)
    {
        int bonus = item.Rarity == ItemRarity.Unique ? 100
            : 25 * item.Mods.Count(m => m.Section == ModSection.Explicit);
        return (100 + bonus) * 24000 / 100 * (double)ItemLevelMultiplier(item.ItemLevel);
    }

    /// <summary>
    /// The state's two bytes after the disenchant timer: the cell of the item being disenchanted, x then y. The client
    /// packs them into one byte (0x1424c8190: x &amp; 0xf | y &lt;&lt; 4, the village's +0x29e) and the window times
    /// the item in that cell (0x141769310). Left at 0 it timed whatever lay at the top left, and nothing once that item
    /// was done.
    /// </summary>
    public static (byte X, byte Y) CurrentItemCell(IReadOnlyList<VillageStore.DisenchantQueueRow> queue,
        IEnumerable<VillageSharedInventories.SavedSharedItem> items)
    {
        foreach (var row in queue)
        {
            if (!IsPending(row)) continue;
            foreach (var item in items)
                if (item.Id == row.ItemId) return ((byte)(item.X & 0x0f), (byte)(item.Y & 0x0f));
            return (0, 0);
        }
        return (0, 0);
    }

    /// <summary>An item's work in stored seconds (of one rank-5 disenchanter).</summary>
    static double DurationSeconds(Item item) => Math.Max(1.0, RetailWork(item) / WorkPerStoredSecond);

    public static InstanceVillage.TimerState BuildDisenchantTimer(VillageStore.TownSnapshot snap) =>
        BuildDisenchantTimer(snap.DisenchantQueue);

    // Done rows stay queued until TickAsync settles their dust (the town can publish in between). They are left out of
    // both counters together, as the cell skips them: the client takes the cell item's work minus the elapsed.
    internal static InstanceVillage.TimerState BuildDisenchantTimer(IReadOnlyList<VillageStore.DisenchantQueueRow> queue)
    {
        double total = 0, elapsed = 0;
        foreach (var row in queue)
        {
            if (!IsPending(row)) continue;
            total += row.DurationSeconds;
            elapsed += Math.Max(0, row.ElapsedSeconds);
        }
        static uint Work(double seconds) => (uint)Math.Clamp(Math.Round(seconds * WorkPerStoredSecond), 0, uint.MaxValue);
        return new(Work(elapsed), Work(total));
    }

    internal static double RemainingWork(IReadOnlyList<VillageStore.DisenchantQueueRow> queue)
    {
        double seconds = 0;
        foreach (var row in queue)
            if (IsPending(row)) seconds += row.DurationSeconds - Math.Max(0, row.ElapsedSeconds);
        return seconds * WorkPerStoredSecond;
    }

    internal static bool AdvanceQueue(List<VillageStore.DisenchantQueueRow> queue, double work)
    {
        double remaining = work / WorkPerStoredSecond;
        bool changed = false;
        for (int i = 0; i < queue.Count && remaining > 0; i++)
        {
            var row = queue[i];
            if (!IsPending(row)) continue;
            double needed = row.DurationSeconds - row.ElapsedSeconds;
            queue[i] = row with
            {
                ElapsedSeconds = remaining + 1e-9 >= needed ? row.DurationSeconds : row.ElapsedSeconds + remaining,
            };
            remaining -= needed;
            changed = true;
        }
        return changed;
    }

    public string? ValidatePlacement(Player player, Item item) => CheckEligibility(item, ItemsFor(player));

    // An old save can have only the active row. Retain its identity and any paid progress, then
    // append missing items in grid order. Moving a new item into an earlier hole cannot pre-empt it.
    // A row whose saved item the game data cannot read keeps its place and paid progress until it can.
    internal bool ReconcileQueue(Player player)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);
        bool hardMode = LeagueFor(player).HardMode;
        return host.MutateSnapshot(account, league, snap =>
        {
            var items = host.GetSharedInventoryItems(account, league, VillageSharedInventories.DisenchantRow, catalog);
            var byId = items.ToDictionary(i => (long)i.Id);
            var unread = VillageSharedInventories.ReadFromStateJson(snap.Town.StateJson).Disenchant
                .Select(i => (long)i.Id).Where(id => !byId.ContainsKey(id)).ToHashSet();
            var queue = new List<VillageStore.DisenchantQueueRow>(items.Count);
            foreach (var row in snap.DisenchantQueue)
                if (unread.Remove(row.ItemId)) queue.Add(row with { SlotIndex = queue.Count });
                else if (byId.Remove(row.ItemId, out var held))
                {
                    // Rows queued under the old estimate take the client's work for their item (their progress kept).
                    // A finished row stays finished, so its dust is still credited, once, without more work or wages.
                    double duration = DurationSeconds(held.Item);
                    double elapsed = IsCompleted(row) ? duration
                        : double.IsFinite(row.ElapsedSeconds) ? Math.Clamp(row.ElapsedSeconds, 0, duration) : 0;
                    queue.Add(row with
                    {
                        SlotIndex = queue.Count,
                        DurationSeconds = duration,
                        ElapsedSeconds = elapsed,
                    });
                }

            foreach (var item in byId.Values.OrderBy(i => i.Y).ThenBy(i => i.X))
            {
                if (CheckEligibility(item.Item, catalog) is not null) continue;
                long baseDust = Math.Max(1, ComputeDustValue(item.Item, catalog, hardMode));
                long dust = Math.Max(1, (long)Math.Round(baseDust * Math.Max(0, host.Settings.DustYieldMultiplier)));
                queue.Add(new(queue.Count, item.Id, dust, 0, DurationSeconds(item.Item), 0));
            }
            return queue.SequenceEqual(snap.DisenchantQueue) ? (null, false) : (snap with { DisenchantQueue = queue }, true);
        });
    }

    public async Task OnInventoryChangedAsync(Player player)
    {
        VillageSharedInventories.EnsureMigrated(player, host);
        var (account, league) = VillageStore.ScopeOf(player);
        host.SimulateToNow(account, league);
        if (ReconcileQueue(player))
            await host.SyncFullVillageStateAsync(player);
    }

    /// <summary>The town advances paid work under its clock lock. Consume completed items and credit dust together.</summary>
    public async Task<bool> TickAsync(Player player, double elapsedSeconds)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        bool changed = false;
        if (host.UsesAuthoritativeClock)
            host.SimulateToNow(account, league);
        else if (elapsedSeconds > 0 && (host.Settings.GoldBurnRateMultiplier <= 0 || host.GetTreasuryGold(account, league) > 0))
        {
            var workers = host.GetWorkersForJob(account, league, OperationsData.JobDisenchanting);
            double rate = workers.Sum(w => OperationsData.WorkerPowerForRank(w.DisenchantRank)) * 100.0
                * Math.Max(0, host.Settings.DisenchantingSpeedMultiplier);
            changed = host.MutateSnapshot(account, league, snap =>
            {
                var queue = snap.DisenchantQueue.ToList();
                return AdvanceQueue(queue, rate * elapsedSeconds) ? (snap with { DisenchantQueue = queue }, true) : (null, false);
            }, persistNow: false);
        }

        if (host.ReadSnapshot(account, league)?.DisenchantQueue.FirstOrDefault() is not { } head
            || IsPending(head)) return changed;

        var catalog = ItemsFor(player);
        var removed = new List<uint>();
        using var turn = VillageOutput.Commit(host, player, account, league, () =>
        {
            // Recheck under the transaction gate in case another character picked up or completed a row.
            if (host.ReadSnapshot(account, league) is not { } currentSnap) return null;
            var completed = new Dictionary<long, VillageStore.DisenchantQueueRow>();
            int completedCount = 0;
            foreach (var row in currentSnap.DisenchantQueue)
            {
                if (IsPending(row)) break;
                completedCount++;
                completed.TryAdd(row.ItemId, row);
            }
            if (completedCount == 0) return null;
            long dust = 0;
            // False only when the grid cannot be read whole (the host refuses): the rows then wait with their items.
            bool read = host.MutateSharedInventory(account, league,
                VillageSharedInventories.DisenchantRow, catalog, (items, _) =>
            {
                items.RemoveAll(item =>
                {
                    if (!completed.TryGetValue(item.Id, out var row)) return false;
                    removed.Add(item.Id);
                    dust += Math.Max(0, row.DustTotal - row.DustGranted);
                    return true;
                });
                return (removed.Count > 0, true);
            });
            if (!read) return null;
            host.MutateSnapshot(account, league, snap =>
            {
                var resources = snap.Resources.ToDictionary(r => r.ResourceId);
                const int id = OperationsData.MagicDustResourceRow;
                var current = resources.GetValueOrDefault(id) ?? new VillageStore.ResourceRow(id, 0, 0);
                resources[id] = current with { Amount = Math.Clamp(current.Amount + dust, 0, uint.MaxValue) };
                var queue = snap.DisenchantQueue.Skip(completedCount).Select((row, i) => row with { SlotIndex = i }).ToList();
                return (snap with { Resources = [.. resources.Values.OrderBy(r => r.ResourceId)], DisenchantQueue = queue }, true);
            });
            changed = true;
            return removed.Count == 0 ? null : [new RowChange(VillageSharedInventories.DisenchantRow, removed, [],
                $"0x00bf village disenchanted {removed.Count} item(s)")];
        });

        if (turn is null) return changed;
        await turn.Ready;
        await turn.SendAllAsync();
        return changed;
    }

    static bool TryLookupUniqueValue(Item item, out OperationsData.UniqueDisenchant entry)
    {
        foreach (uint wordHash in item.NameWords)
            if (OperationsData.UniqueDisenchantByWordHash.TryGetValue(wordHash, out entry!)) return true;
        if (!string.IsNullOrEmpty(item.CustomName) && OperationsData.UniqueDisenchantByName.TryGetValue(item.CustomName, out entry!))
            return true;
        entry = default!;
        return false;
    }
}
