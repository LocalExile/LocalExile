using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers.Operations;

/// <summary>
/// Account+league-scoped backing for Kingsmarch inventories <c>KalguurDisenchanting1</c> (row 87, 12×10) and
/// <c>KalguurMapping1</c> (row 88, 12×3), aligned with <see cref="VillageStore"/> so every character in the same
/// <c>(Account, League)</c> sees, queues into, processes, and claims from the exact same Kingsmarch grids.
/// <para>
/// Includes idempotent, transactionally atomic migration of any legacy per-character items previously stored in
/// <see cref="PlayerInventories"/> rows 87/88, remapping active disenchant queue IDs cleanly without losing items.
/// </para>
/// </summary>
public static class VillageSharedInventories
{
    /// <summary>Shared Kingsmarch item IDs start at <c>0x70000000</c> — strictly disjoint from per-character IDs
    /// (<c>1..0x3fffffff</c>), personal stash (<c>0x40000000..</c>), guild stash (<c>0x50000000..</c>), and trade stash (<c>0x60000000..</c>).</summary>
    public const uint FirstSharedItemId = 0x70000000u;

    public const byte DisenchantRow = PlayerInventories.KalguurDisenchanting;
    public const byte MappingRow = PlayerInventories.KalguurMapping;

    public sealed record SavedSharedItem(uint Id, byte X, byte Y, string ItemJson);

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static bool IsSharedRow(byte row) => row is DisenchantRow or MappingRow;

    public static (byte Width, byte Height) GridOf(byte row) =>
        row < InstanceInventories.PlayerDefaults.Length
            ? (InstanceInventories.PlayerDefaults[row].Width, InstanceInventories.PlayerDefaults[row].Height)
            : row == MappingRow ? ((byte)12, (byte)3) : ((byte)12, (byte)10);

    public static List<InventoryItem> DeserializeList(IReadOnlyList<SavedSharedItem>? saved, ItemCatalog catalog)
    {
        if (saved is null || saved.Count == 0) return [];
        var list = new List<InventoryItem>(saved.Count);
        for (int i = 0; i < saved.Count; i++)
        {
            var s = saved[i];
            if (OperationsData.DeserializeItem(s.ItemJson, catalog) is { } item)
                list.Add(new InventoryItem(s.Id, s.X, s.Y, item));
        }
        return list;
    }

    // The unread items last logged for a town's row. A row that cannot be read is retried every second.
    static readonly ConcurrentDictionary<(TownScope Town, byte Row), int> UnreadLogged = new();

    /// <summary>
    /// Whether every saved item of a shared row was read. Logs a row with <paramref name="unread"/> items the game data
    /// cannot read when that count changes, and again after the row was read whole in between.
    /// </summary>
    internal static bool RowReadWhole(string account, string league, byte row, int unread)
    {
        if (unread == 0 && UnreadLogged.IsEmpty) return true;
        var key = (TownScope.Of(account, league), row);
        if (unread == 0)
        {
            UnreadLogged.TryRemove(key, out _);
            return true;
        }
        bool logged = UnreadLogged.TryGetValue(key, out int before) && before == unread;
        UnreadLogged[key] = unread;
        if (!logged)
            Console.WriteLine($"[settlers] shared village row {row}: the game data cannot read {unread} saved item(s); "
                + "the row is not rewritten until it can");
        return false;
    }

    public static List<SavedSharedItem> SerializeList(IReadOnlyList<InventoryItem> items, ModCatalog? mods)
    {
        var list = new List<SavedSharedItem>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            list.Add(new SavedSharedItem(it.Id, it.X, it.Y, OperationsData.SerializeItem(it.Item, mods)));
        }
        return list;
    }

    /// <summary>
    /// Atomically migrates any legacy per-character items in <see cref="PlayerInventories"/> rows 87/88 into the
    /// account+league shared store, preserving slots where free (or packing into free cells) and remapping any active
    /// <c>village_disenchant_queue</c> item ID. Idempotent and zero-allocation fast-path once migrated.
    /// </summary>
    public static bool EnsureMigrated(Player player, IOperationsHost host)
    {
        var inv = ItemsOf(player);
        var legacyDisCheck = inv.Items(DisenchantRow);
        var legacyMapCheck = inv.Items(MappingRow);
        if (legacyDisCheck.Count == 0 && legacyMapCheck.Count == 0) return false;

        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);
        bool migratedAny = false;

        host.WithTownTransaction(account, league, () =>
        {
            var legacyDis = inv.Items(DisenchantRow).OrderBy(i => i.Y).ThenBy(i => i.X).ToList();
            var legacyMap = inv.Items(MappingRow).OrderBy(i => i.Y).ThenBy(i => i.X).ToList();
            if (legacyDis.Count == 0 && legacyMap.Count == 0) return;

            Dictionary<uint, uint>? remappedDisIds = null;

            if (legacyDis.Count > 0)
            {
                var (wMax, hMax) = GridOf(DisenchantRow);
                host.MutateSharedInventory(account, league, DisenchantRow, catalog, (shared, nextId) =>
                {
                    bool changed = false;
                    foreach (var old in legacyDis)
                    {
                        var (iw, ih) = SizeOf(old.Item, catalog);
                        (byte x, byte y)? dest = FitsWithoutOverlap(shared, old.X, old.Y, iw, ih, wMax, hMax, catalog)
                            ? (old.X, old.Y)
                            : FindFreeCell(shared, iw, ih, wMax, hMax, catalog);
                        if (dest is null) continue; // Grid completely full — keep in legacy row so item is never lost.

                        if (inv.Remove(DisenchantRow, old.Id) is not { } removed) continue;
                        uint newId = nextId();
                        shared.Add(new InventoryItem(newId, dest.Value.x, dest.Value.y, removed.Item));
                        (remappedDisIds ??= [])[removed.Id] = newId;
                        changed = true;
                        migratedAny = true;
                    }
                    return (changed, changed);
                }, persistNow: true);
            }

            if (remappedDisIds is { Count: > 0 })
            {
                host.MutateSnapshot(account, league, snap =>
                {
                    if (snap.DisenchantQueue.Count == 0) return (null, false);
                    var active = snap.DisenchantQueue[0];
                    if (active.ItemId >= FirstSharedItemId || !remappedDisIds.TryGetValue((uint)active.ItemId, out uint newId))
                        return (null, false);
                    var nextQueue = snap.DisenchantQueue.ToList();
                    nextQueue[0] = active with { ItemId = newId };
                    return (snap with { DisenchantQueue = nextQueue }, true);
                }, persistNow: true);
            }

            if (legacyMap.Count > 0)
            {
                var (wMax, hMax) = GridOf(MappingRow);
                host.MutateSharedInventory(account, league, MappingRow, catalog, (shared, nextId) =>
                {
                    bool changed = false;
                    foreach (var old in legacyMap)
                    {
                        var (iw, ih) = SizeOf(old.Item, catalog);
                        (byte x, byte y)? dest = null;
                        if (FitsWithoutOverlap(shared, old.X, old.Y, iw, ih, wMax, hMax, catalog))
                            dest = (old.X, old.Y);
                        else if (old.Y < hMax)
                            dest = FindFreeCellInRow(shared, old.Y, iw, ih, wMax, hMax, catalog);
                        dest ??= FindFreeCell(shared, iw, ih, wMax, hMax, catalog);
                        if (dest is null) continue;

                        if (inv.Remove(MappingRow, old.Id) is not { } removed) continue;
                        uint newId = nextId();
                        shared.Add(new InventoryItem(newId, dest.Value.x, dest.Value.y, removed.Item));
                        changed = true;
                        migratedAny = true;
                    }
                    return (changed, changed);
                }, persistNow: true);
            }

            if (migratedAny && Saves.IsOpen)
                Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
        });

        return migratedAny;
    }

    /// <summary>Builds post-<c>0x0021</c> <c>0x00bf</c> packets populating rows 87/88 from the account+league shared store.</summary>
    public static IEnumerable<(string Log, byte[] Message)> BuildEnterSyncMessages(Player player, IOperationsHost host)
    {
        EnsureMigrated(player, host);
        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);
        var inv = ItemsOf(player);

        var told = new Dictionary<byte, HashSet<uint>>();
        foreach (byte row in new[] { DisenchantRow, MappingRow })
        {
            var items = RowForClient(account, league, row, host, catalog);
            told[row] = [.. items.Select(i => i.Id)];
            if (items.Count == 0) continue;
            uint invId = PlayerInventories.InventoryId(row);
            yield return (
                $"0x00bf shared village row {row} ({items.Count} item(s))",
                InstanceItems.InventoryChange(invId, inv.NextRevision(row), [], items));
        }
        SetSentRows(player, told);
    }

    // The item ids of rows 87/88 each client was sent. The instance holds them as text, so a module reload keeps them.
    static string SentRowsKey(Player player) => $"settlers.shared-rows.{player.Id}";

    static Dictionary<byte, HashSet<uint>>? SentRows(Player player) =>
        player.Instance?.ContentState.TryGetValue(SentRowsKey(player), out string? text) == true
            ? JsonSerializer.Deserialize<Dictionary<byte, HashSet<uint>>>(text) : null;

    static void SetSentRows(Player player, Dictionary<byte, HashSet<uint>> rows)
    {
        if (player.Instance is { } instance)
            instance.ContentState[SentRowsKey(player)] = JsonSerializer.Serialize(rows);
    }

    /// <summary>Drops the record of a player that left for good.</summary>
    internal static void ForgetSentRows(Player player) =>
        player.Instance?.ContentState.TryRemove(SentRowsKey(player), out _);

    // Called before the send: one still under way at a module reload reaches the client ahead of what follows it.
    internal static void RecordSent(Player player, RowChange change)
    {
        if (SentRows(player) is not { } rows) return;
        if (!rows.TryGetValue(change.Row, out var ids)) rows[change.Row] = ids = [];
        ids.ExceptWith(change.Removed);
        ids.UnionWith(change.Added.Select(i => i.Id));
        SetSentRows(player, rows);
    }

    static IReadOnlyList<InventoryItem> RowForClient(string account, string league, byte row, IOperationsHost host,
        ItemCatalog catalog)
    {
        var items = host.GetSharedInventoryItems(account, league, row, catalog);
        return row == MappingRow
            ? VillageMappingService.MarkRunningMaps(items, host.ReadSnapshot(account, league)) : items;
    }

    /// <summary>Tracks a client for the town's changes, and sends it the row changes it missed: those since its entry
    /// messages, during an area change that failed, or around a module reload.</summary>
    internal static async Task TrackAsync(Player player, IOperationsHost host)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        var catalog = ItemsFor(player);
        var now = new Dictionary<byte, IReadOnlyList<InventoryItem>>();
        using var turn = VillageOutput.Commit(host, player, account, league, () =>
        {
            VillageTownService.TrackPlayer(player);
            foreach (byte row in new[] { DisenchantRow, MappingRow })
                now[row] = RowForClient(account, league, row, host, catalog);
            return [];
        }, ownOnly: true);
        // What the client has is known once its earlier output is over; later changes wait behind this turn.
        await turn!.Ready;
        if (SentRows(player) is not { } sent) return;
        foreach (var (row, items) in now)
        {
            var ids = sent.GetValueOrDefault(row) ?? [];
            uint[] removed = [.. ids.Except(items.Select(i => i.Id))];
            InventoryItem[] added = [.. items.Where(i => !ids.Contains(i.Id))];
            if (removed.Length > 0 || added.Length > 0)
                await turn.SendAsync(new RowChange(row, removed, added,
                    $"0x00bf shared village row {row}: changes the client missed"));
        }
    }

    /// <summary>Sends a row change to the acting player and every other client of the town.</summary>
    [Obsolete("A commit's row changes go through VillageOutput.Commit. Kept so compiled mods still load.")]
    public static async Task BroadcastRowChangeAsync(
        Player? actor,
        string account,
        string league,
        byte row,
        IReadOnlyList<uint> removedIds,
        IReadOnlyList<InventoryItem> addedItems,
        string label)
    {
        if (removedIds.Count == 0 && addedItems.Count == 0) return;
        actor ??= VillageTownService.OnlinePlayersInScope(TownScope.Of(account, league)).FirstOrDefault();
        if (actor is null) return;
        using var turn = VillageOutput.Commit(OperationsSubsystem.Host, actor, account, league,
            () => [new RowChange(row, removedIds, addedItems, label)]);
        await turn!.Ready;
        await turn.SendAllAsync();
    }

    /// <summary>Sends what a saved change needs to show. A client that is gone is logged: the change stands, and the
    /// other clients and the caller's next step go on.</summary>
    internal static async Task TryOutputAsync(Player to, string label, Func<Task> send)
    {
        try { await send(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException
            or InvalidOperationException or OperationCanceledException)
        {
            Console.WriteLine($"[settlers] {label} not sent to {CharacterName(to)}: {ex.Message}");
        }
    }

    // Settle the old queue before changing the grid. Save the new queue and inventory together,
    // before any network sends allow another character to tick or move the same item.
    static VillageOutput.Turn? ChangeSharedRow(Player player, byte row, IOperationsHost host,
        VillageDisenchantingService disenchanting, Func<RowChange?> change)
    {
        var (account, league) = VillageStore.ScopeOf(player);
        return VillageOutput.Commit(host, player, account, league, () =>
        {
            if (row == DisenchantRow) host.SimulateToNow(account, league);
            var changed = change();
            if (row == DisenchantRow) disenchanting.ReconcileQueue(player);
            return changed is null ? null : [changed];
        });
    }

    /// <summary>Handles C→S <c>0x0028</c> PickUpItem on shared rows 87/88 atomically between account+league storage and the player's cursor.</summary>
    public static async Task<bool> HandlePickUpAsync(
        Player player,
        InstanceItems.PickUpItem pick,
        IOperationsHost host,
        VillageMappingService mapping,
        VillageDisenchantingService disenchanting)
    {
        if (PlayerInventories.Row(pick.InventoryId) is not byte row || !IsSharedRow(row))
            return false;

        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        EnsureMigrated(player, host);

        var (account, league) = VillageStore.ScopeOf(player);
        var inv = ItemsOf(player);
        var catalog = ItemsFor(player);
        InventoryItem? picked = null;

        using var turn = ChangeSharedRow(player, row, host, disenchanting, () =>
        {
            if (inv.Items(PlayerInventories.Cursor).Count > 0) return null;
            picked = host.MutateSharedInventory<InventoryItem?>(account, league, row, catalog, (items, _) =>
            {
                int idx = items.FindIndex(i => i.Id == pick.ItemId);
                if (idx < 0) return (false, null);
                var target = items[idx];
                if (row == MappingRow && mapping.IsSlotLocked(player, target.Y, target.X))
                    return (false, null);
                items.RemoveAt(idx);
                var cursorItem = target with { X = 0, Y = 0 };
                inv.Put(PlayerInventories.Cursor, cursorItem);
                return (true, cursorItem);
            }, persistNow: true);

            if (picked is not null && Saves.IsOpen)
                Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
            return picked is null ? null : new(row, [picked.Id], [],
                $"0x00bf shared village row {row}: remove item {picked.Id} (picked up)");
        });

        if (picked is null) return true;

        await turn!.Ready;
        await turn.SendAllAsync();
        await Send(player, InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.Cursor),
            inv.NextRevision(PlayerInventories.Cursor), [], [picked]),
            $"0x00bf cursor: add item {picked.Id} (from shared village row {row})");

        if (row == DisenchantRow) await host.SyncFullVillageStateAsync(player);
        else if (row == MappingRow) await mapping.OnInventoryChangedAsync(player);
        return true;
    }

    /// <summary>Handles C→S <c>0x002a</c> PlaceItem on shared rows 87/88.</summary>
    public static async Task<bool> HandlePlaceAsync(
        Player player,
        InstanceItems.PlaceItem place,
        IOperationsHost host,
        VillageMappingService mapping,
        VillageDisenchantingService disenchanting)
    {
        if (PlayerInventories.Row(place.InventoryId) is not byte row || !IsSharedRow(row))
            return false;

        await PlaceCursorIntoSharedRowAsync(player, row, (int)place.X, (int)place.Y, place.A != 0, host, mapping, disenchanting);
        return true;
    }

    /// <summary>Handles C→S <c>0x004a</c> HeldOntoItem on shared rows 87/88 (swaps onto clicked item's cell).</summary>
    public static async Task<bool> HandleItemActionAsync(
        Player player,
        InstanceItems.ItemAction action,
        IOperationsHost host,
        VillageMappingService mapping,
        VillageDisenchantingService disenchanting)
    {
        if (PlayerInventories.Row(action.InventoryId) is not byte row || !IsSharedRow(row))
            return false;

        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        EnsureMigrated(player, host);

        var (account, league) = VillageStore.ScopeOf(player);
        var onto = host.GetSharedInventoryItems(account, league, row, ItemsFor(player))
            .FirstOrDefault(i => i.Id == action.ItemId);
        if (onto is null) return true;

        await PlaceCursorIntoSharedRowAsync(player, row, onto.X, onto.Y, (action.Flags & 0x04) != 0, host, mapping, disenchanting);
        return true;
    }

    /// <summary>
    /// Handles the Ctrl + click quick-moves C→S <c>0x0109</c> (row 87) and <c>0x010a</c> (row 88): an item from the main
    /// or expanded inventory into the first free cell (row 88: the first free unlocked slot of map device
    /// <paramref name="device"/>), or a shared item back into the main and expanded inventories, stacking first.
    /// </summary>
    public static async Task<bool> HandleQuickMoveAsync(
        Player player,
        byte row,
        uint itemId,
        bool fromExpanded,
        bool into,
        byte device,
        IOperationsHost host,
        VillageMappingService mapping,
        VillageDisenchantingService disenchanting)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        EnsureMigrated(player, host);

        var (account, league) = VillageStore.ScopeOf(player);
        var inv = ItemsOf(player);
        var catalog = ItemsFor(player);
        bool expanded = ExpandedInventoryGranted(player);

        if (into)
        {
            byte from = fromExpanded && expanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory;
            var source = inv.Items(from).FirstOrDefault(i => i.Id == itemId);
            if (source is null || inv.IsOffered(source.Id)) return true;
            string? refusal = row == DisenchantRow
                ? disenchanting.ValidatePlacement(player, source.Item)
                : mapping.ValidatePlacement(player, source.Item);
            if (refusal is not null) return true;

            var (iw, ih) = SizeOf(source.Item, catalog);
            var (wMax, hMax) = GridOf(row);
            if (row == MappingRow && device + ih > hMax) return true;
            InventoryItem? placed = null;

            using var turn = ChangeSharedRow(player, row, host, disenchanting, () =>
            {
                placed = host.MutateSharedInventory<InventoryItem?>(account, league, row, catalog, (items, nextId) =>
                {
                    (byte X, byte Y)? cell = row == MappingRow
                        ? FreeMapSlot(player, mapping, items, device, iw, ih, wMax, hMax, catalog)
                        : FindFreeCell(items, iw, ih, wMax, hMax, catalog);
                    if (cell is not { } at || inv.Remove(from, itemId) is not { } removed) return (false, null);
                    var added = new InventoryItem(nextId(), at.X, at.Y, removed.Item);
                    items.Add(added);
                    return (true, added);
                }, persistNow: true);

                if (placed is not null && Saves.IsOpen)
                    Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
                return placed is null ? null : new(row, [], [placed],
                    $"0x00bf shared village row {row}: add item {placed.Id} at ({placed.X}, {placed.Y}) (quick-move)");
            });

            if (placed is null) return true;
            await turn!.Ready;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), inv.NextRevision(from), [itemId], []),
                $"0x00bf row {from}: remove item {itemId} (quick-moved into shared village row {row})");
            await turn.SendAllAsync();
        }
        else
        {
            byte[] targets = expanded
                ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
                : [PlayerInventories.MainInventory];
            IReadOnlyDictionary<byte, PlayerInventories.Stacking>? stacked = null;
            var prefetched = host.GetSharedInventoryItems(account, league, row, catalog).FirstOrDefault(i => i.Id == itemId);
            (int Limit, int FullLimit)? prefetchLimits = prefetched is null ? null : PlayerInventories.ResolveStackLimits(prefetched.Item, ShapeOf);

            using var turn = ChangeSharedRow(player, row, host, disenchanting, () =>
            {
                stacked = host.MutateSharedInventory<IReadOnlyDictionary<byte, PlayerInventories.Stacking>?>(account, league, row, catalog, (items, _) =>
                {
                    int idx = items.FindIndex(i => i.Id == itemId);
                    if (idx < 0) return (false, null);
                    var target = items[idx];
                    if (prefetched is null || prefetchLimits is not { } targetLimits
                        || target.Item.TypeHash != prefetched.Item.TypeHash
                        || target.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack"))
                        return (false, null);
                    if (row == MappingRow && mapping.IsSlotLocked(player, target.Y, target.X)) return (false, null);
                    if (inv.StackAcross(targets, target.Item, ShapeOf, targetLimits, preview: true).Values.Min(s => s.Left) > 0) return (false, null);
                    items.RemoveAt(idx);
                    return (true, inv.StackAcross(targets, target.Item, ShapeOf, targetLimits));
                }, persistNow: true);

                if (stacked is not null && Saves.IsOpen)
                    Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
                return stacked is null ? null : new(row, [itemId], [],
                    $"0x00bf shared village row {row}: remove item {itemId} (quick-move)");
            });

            if (stacked is null) return true;
            await turn!.Ready;
            await turn.SendAllAsync();
            foreach (var (to, st) in stacked)
                if (st.Any)
                    await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), inv.NextRevision(to), st.RemovedIds, st.AddedItems),
                        $"0x00bf row {to}: quick-moved item {itemId} from shared village row {row}");
        }

        if (row == DisenchantRow) await host.SyncFullVillageStateAsync(player);
        else await mapping.OnInventoryChangedAsync(player);
        return true;
    }

    /// <summary>The first free slot of map device <paramref name="device"/> (its grid row) that no active or completed map locks.</summary>
    static (byte X, byte Y)? FreeMapSlot(Player player, VillageMappingService mapping, IReadOnlyList<InventoryItem> items,
        byte device, byte w, byte h, byte maxW, byte maxH, ItemCatalog catalog)
    {
        for (int x = 0; x + w <= maxW; x++)
            if (!mapping.IsSlotLocked(player, device, x) && FitsWithoutOverlap(items, x, device, w, h, maxW, maxH, catalog))
                return ((byte)x, device);
        return null;
    }

    static async Task PlaceCursorIntoSharedRowAsync(
        Player player,
        byte row,
        int x,
        int y,
        bool one,
        IOperationsHost host,
        VillageMappingService mapping,
        VillageDisenchantingService disenchanting)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        EnsureMigrated(player, host);

        var (account, league) = VillageStore.ScopeOf(player);
        var inv = ItemsOf(player);
        var catalog = ItemsFor(player);

        var heldCheck = inv.Items(PlayerInventories.Cursor).FirstOrDefault();
        if (heldCheck is null) return;

        string? refusal = row == DisenchantRow
            ? disenchanting.ValidatePlacement(player, heldCheck.Item)
            : mapping.ValidatePlacement(player, heldCheck.Item);
        if (refusal is not null) return;

        var (iw, ih) = SizeOf(heldCheck.Item, catalog);
        var (wMax, hMax) = GridOf(row);
        if (x < 0 || y < 0 || x + iw > wMax || y + ih > hMax) return;

        InventoryItem? heldBefore = null;
        InventoryItem? placed = null;
        InventoryItem? displaced = null;

        using var turn = ChangeSharedRow(player, row, host, disenchanting, () =>
        {
            var cursor = inv.Items(PlayerInventories.Cursor);
            if (cursor.Count == 0) return null;
            var held = cursor[0];
            if (held.Id != heldCheck.Id) return null;

            var ok = host.MutateSharedInventory(account, league, row, catalog, (items, nextId) =>
            {
                var overlapping = new List<InventoryItem>();
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    var (ew, eh) = SizeOf(it.Item, catalog);
                    if (it.X < x + iw && x < it.X + ew && it.Y < y + ih && y < it.Y + eh)
                        overlapping.Add(it);
                }
                if (overlapping.Count > 1) return (false, false);

                InventoryItem? under = overlapping.Count == 1 ? overlapping[0] : null;
                if (one && held.Item.StackSize > 1 && under is not null) return (false, false);

                if (row == MappingRow && mapping.ValidatePlacementAt(player, (byte)x, (byte)y, under) is not null)
                    return (false, false);

                if (inv.Remove(PlayerInventories.Cursor, held.Id) is not { } removedCursor)
                    return (false, false);

                if (under is not null)
                {
                    items.Remove(under);
                    displaced = under with { X = 0, Y = 0 };
                    inv.Put(PlayerInventories.Cursor, displaced);
                }

                uint newId = nextId();
                placed = new InventoryItem(newId, (byte)x, (byte)y, removedCursor.Item);
                items.Add(placed);
                heldBefore = removedCursor;
                return (true, true);
            }, persistNow: true);

            if (ok && Saves.IsOpen)
                Saves.FlushSession(CharacterName(player), player.Character.Account, player.Character.League);
            return placed is null ? null : new(row, displaced is null ? [] : [displaced.Id], [placed],
                $"0x00bf shared village row {row}: add item {placed.Id} at ({placed.X}, {placed.Y})"
                + (displaced is null ? "" : $", remove item {displaced.Id}"));
        });

        if (placed is null || heldBefore is null) return;

        await turn!.Ready;
        await turn.SendAllAsync();
        await Send(player, InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.Cursor),
            inv.NextRevision(PlayerInventories.Cursor),
            [heldBefore.Id], displaced is null ? [] : [displaced]),
            $"0x00bf cursor: remove item {heldBefore.Id}" + (displaced is null ? "" : $", hold item {displaced.Id}"));

        if (row == DisenchantRow) await host.SyncFullVillageStateAsync(player);
        else if (row == MappingRow) await mapping.OnInventoryChangedAsync(player);
    }

    static (byte W, byte H) SizeOf(Item item, ItemCatalog catalog) =>
        catalog.ByHash(item.TypeHash) is { } bt
            ? (Math.Max((byte)1, bt.Width), Math.Max((byte)1, bt.Height))
            : ((byte)1, (byte)1);

    static bool FitsWithoutOverlap(IReadOnlyList<InventoryItem> items, int x, int y, byte w, byte h, byte maxW, byte maxH, ItemCatalog catalog)
    {
        if (x < 0 || y < 0 || x + w > maxW || y + h > maxH) return false;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var (ew, eh) = SizeOf(it.Item, catalog);
            if (it.X < x + w && x < it.X + ew && it.Y < y + h && y < it.Y + eh)
                return false;
        }
        return true;
    }

    static (byte X, byte Y)? FindFreeCellInRow(IReadOnlyList<InventoryItem> items, byte y, byte w, byte h, byte maxW, byte maxH, ItemCatalog catalog)
    {
        if (y + h > maxH) return null;
        for (int x = 0; x + w <= maxW; x++)
            if (FitsWithoutOverlap(items, x, y, w, h, maxW, maxH, catalog))
                return ((byte)x, y);
        return null;
    }

    static (byte X, byte Y)? FindFreeCell(IReadOnlyList<InventoryItem> items, byte w, byte h, byte maxW, byte maxH, ItemCatalog catalog)
    {
        for (int y = 0; y + h <= maxH; y++)
            for (int x = 0; x + w <= maxW; x++)
                if (FitsWithoutOverlap(items, x, y, w, h, maxW, maxH, catalog))
                    return ((byte)x, (byte)y);
        return null;
    }

    // ---- StandaloneOperationsHost JSON state helper (keeps TownExtraState schema 100% compatible) --------------------

    internal sealed record StandaloneSharedBlob(
        uint NextSharedItemId = FirstSharedItemId,
        List<SavedSharedItem>? DisenchantItems = null,
        List<SavedSharedItem>? MappingItems = null);

    internal static (uint NextId, List<SavedSharedItem> Disenchant, List<SavedSharedItem> Mapping) ReadFromStateJson(string stateJson)
    {
        uint nextId = FirstSharedItemId;
        List<SavedSharedItem> dis = [];
        List<SavedSharedItem> map = [];
        if (string.IsNullOrWhiteSpace(stateJson) || stateJson == "{}") return (nextId, dis, map);
        try
        {
            var blob = JsonSerializer.Deserialize<StandaloneSharedBlob>(stateJson, JsonOpts);
            if (blob is not null)
            {
                nextId = Math.Max(FirstSharedItemId, blob.NextSharedItemId);
                if (blob.DisenchantItems is { Count: > 0 }) dis = [.. blob.DisenchantItems];
                if (blob.MappingItems is { Count: > 0 }) map = [.. blob.MappingItems];
                foreach (var it in dis) if (it.Id >= nextId) nextId = it.Id + 1;
                foreach (var it in map) if (it.Id >= nextId) nextId = it.Id + 1;
            }
        }
        catch (JsonException) { }
        return (nextId, dis, map);
    }

    /// <summary>The id saved for cell (<paramref name="x"/>, <paramref name="y"/>) of the mapping row, readable or
    /// not.</summary>
    internal static uint? SavedMapId(VillageStore.TownSnapshot snap, int x, int y)
    {
        foreach (var saved in ReadFromStateJson(snap.Town.StateJson).Mapping)
            if (saved.X == x && saved.Y == y) return saved.Id;
        return null;
    }

    /// <summary>
    /// For a snapshot mutation: gives the saved map in (<paramref name="x"/>, <paramref name="y"/>) the next shared id,
    /// so the client takes a remove + add as that map being replaced, and moves it to <paramref name="toX"/> when
    /// given. Only that record changes: every other saved entry, one the game data cannot read included, is written
    /// back as it was. Null (nothing changed) when the cell holds no map, another than <paramref name="expectedId"/> or
    /// one that cannot be read, or when any saved entry already holds the target cell.
    /// </summary>
    internal static (VillageStore.TownSnapshot Next, uint OldId, InventoryItem Renamed)? RenameSavedMap(
        VillageStore.TownSnapshot snap, int x, int y, ItemCatalog catalog, uint? expectedId = null, int? toX = null)
    {
        var (nextId, dis, map) = ReadFromStateJson(snap.Town.StateJson);
        int idx = map.FindIndex(i => i.X == x && i.Y == y);
        if (idx < 0 || expectedId is uint id && map[idx].Id != id) return null;
        int cellX = toX ?? x;
        if (cellX != x && map.Exists(i => i.X == cellX && i.Y == y)) return null;
        if (OperationsData.DeserializeItem(map[idx].ItemJson, catalog) is not { } item) return null;
        uint oldId = map[idx].Id;
        map[idx] = map[idx] with { Id = nextId++, X = (byte)cellX };
        string json = WriteIntoStateJson(snap.Town.StateJson, nextId, dis, map);
        return (snap with { Town = snap.Town with { StateJson = json } }, oldId,
            new InventoryItem(map[idx].Id, map[idx].X, map[idx].Y, item));
    }

    internal static string WriteIntoStateJson(string stateJson, uint nextId, List<SavedSharedItem> dis, List<SavedSharedItem> map)
    {
        Dictionary<string, JsonElement> dict;
        try
        {
            dict = !string.IsNullOrWhiteSpace(stateJson) && stateJson != "{}"
                ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stateJson, JsonOpts) ?? []
                : [];
        }
        catch (JsonException) { dict = []; }

        dict["nextSharedItemId"] = JsonSerializer.SerializeToElement(nextId, JsonOpts);
        dict["disenchantItems"] = JsonSerializer.SerializeToElement(dis, JsonOpts);
        dict["mappingItems"] = JsonSerializer.SerializeToElement(map, JsonOpts);
        return JsonSerializer.Serialize(dict, JsonOpts);
    }
}
