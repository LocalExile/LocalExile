using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition Locker (<c>ExpeditionStorage1</c>, row <c>69</c>, 14 × 9 grid, <c>0x7b</c> kind <c>0x3c</c>, C→S <c>0x0100</c>)
/// and Dannig's Expedition Map slot (<c>ExpeditionMapMission</c>, row <c>41</c>, 1 × 1, <c>0x7b</c> kind <c>0x3b</c>, C→S <c>0x00ff</c>).
/// Uses <c>ExpeditionStorageLayout</c> for exact per-item slots (4 reroll currencies, 16 faction artifacts, and the 10 × 6
/// Expedition Logbook grid at x = 4..13, y = 0..5).
/// </summary>
public static class ExpeditionLocker
{
    public const byte LockerRow = 69;
    public const byte MapMissionRow = 41;
    public const string LockerWindow = "expedition-locker";
    public const string MapWindow = "expedition-map";
    public const string HideoutLockerType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionStash_Hideout";
    public const string TownLockerType = "Metadata/NPC/League/Expedition/TownStash";
    const string MigratedKey = "expedition.locker-migrated";

    /// <summary>One layout slot or grid region inside <c>ExpeditionStorage1</c>.</summary>
    public readonly record struct Region(uint TypeHash, int X, int Y, int Width, int Height, bool IsArtifact)
    {
        public bool Holds(int x, int y, int width, int height) =>
            x >= X && y >= Y && (long)x + width <= (long)X + Width && (long)y + height <= (long)Y + Height;
    }

    public static Dictionary<uint, Region> Regions { get; private set; } = [];
    static uint LogbookHash;

    public static void LoadGameData()
    {
        var bases = ClientTables.TableOrEmpty("BaseItemTypes");
        var regions = new Dictionary<uint, Region>();
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionStorageLayout"))
        {
            if (r.IntOrNull("StoredItem") is not int baseRow || baseRow < 0 || baseRow >= bases.Count) continue;
            if (bases[baseRow].TextOrNull("Id") is not { Length: > 0 } baseId) continue;
            int x = r.IntOrNull("__col4") ?? 0;
            int y = r.IntOrNull("__col5") ?? 0;
            int width = Math.Max(1, r.IntOrNull("Width") ?? 1);
            int height = Math.Max(1, r.IntOrNull("Height") ?? 1);
            bool isArtifact = r.IntOrNull("Currency") is not null;
            uint hash = InstanceEntities.ObjectTypeHash(baseId);
            regions[hash] = new(hash, x, y, width, height, isArtifact);
        }
        LogbookHash = InstanceEntities.ObjectTypeHash(ExpeditionLogbooks.Type);
        Regions = regions;
    }

    public static Region? RegionOf(uint typeHash) =>
        Regions.TryGetValue(typeHash, out var region) ? region : null;

    /// <summary>GameEvents.InventoryRefusal for rows 69 (Expedition Locker) and 41 (Dannig Logbook slot).</summary>
    public static string? Refusal(Player player, byte row, Item item)
    {
        if (row == LockerRow)
            return RegionOf(item.TypeHash) is null
                ? "the Expedition Locker takes only Expedition Logbooks, Artifacts, and Refresh Currencies"
                : null;
        if (row == MapMissionRow)
            return item.TypeHash == LogbookHash
                ? null
                : "only an Expedition Logbook can be placed in the Expedition Map device";
        return null;
    }

    /// <summary>GameEvents.InventoryPlace: refuses manual 0x002a drops into row 69 outside the item's ExpeditionStorageLayout region.</summary>
    public static bool RefusedPlace(IModuleContext module, Player player, InstanceItems.PlaceItem place)
    {
        if (place.InventoryId != PlayerInventories.InventoryId(LockerRow)) return false;
        if (ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault() is not { } held
            || RegionOf(held.Item.TypeHash) is not { } region) return false;
        var shape = ShapeOf(held.Item) ?? new(1, 1, "");
        if (place.X <= int.MaxValue && place.Y <= int.MaxValue
            && region.Holds((int)place.X, (int)place.Y, shape.Width, shape.Height)) return false;
        module.Log($"{PlayerOf(player).Character} <= 0x002a place item {held.Id} in the Expedition Locker at ({place.X}, {place.Y}): refused (outside its slot)");
        return true;
    }

    /// <summary>Credits auto-collected Expedition artifacts directly into <c>ExpeditionStorage1</c> (row 69) at their
    /// layout cells, syncing S→C 0x00bf live when the player is in-game.</summary>
    public static async Task CreditArtifactsToLockerAsync(Player player, IReadOnlyDictionary<uint, int> amounts)
    {
        if (amounts.Count == 0) return;
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var removed = new List<uint>();
        var added = new List<InventoryItem>();
        Saves.Atomically(() =>
        {
            foreach (var (hash, quantity) in amounts)
            {
                if (quantity <= 0 || RegionOf(hash) is not { } region) continue;
                if (catalog.ByHash(hash) is not { Supported: true } baseType) continue;
                AddToLockerLocked(items, baseType, region, quantity, removed, added);
            }
        });
        if (removed.Count == 0 && added.Count == 0) return;
        if (player.Connection.PlayerSent && !player.Closed && !player.LeavingArea)
        {
            try
            {
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(LockerRow), items.NextRevision(LockerRow), removed, added),
                    $"0x00bf Expedition Locker: credited {added.Count} artifact stack(s)");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    /// <summary>Mirrors any pre-existing <c>expedition.artifacts</c> JSON balances into <c>ExpeditionStorage1</c> (row 69)
    /// once per league stash so players keep artifacts collected before the locker was wired.</summary>
    public static async Task SyncLegacyBalancesToLockerAsync(Player player)
    {
        var stash = PersonalStashOf(player);
        if (stash.ModuleData(MigratedKey) == "1") return;
        var catalog = ItemsFor(player);
        var pools = ExpeditionTables.RewardsFor(catalog);
        var items = ItemsOf(player);
        var toCredit = new Dictionary<uint, int>();
        foreach (var faction in pools.Artifacts)
        {
            foreach (var art in faction)
            {
                if (art is null) continue;
                long saved = ExpeditionArtifacts.Balance(player, art.Hash);
                if (saved <= 0) continue;
                long inLocker = items.Items(LockerRow).Where(i => i.Item.TypeHash == art.Hash).Sum(i => (long)i.Item.StackSize);
                if (saved > inLocker)
                    toCredit[art.Hash] = (int)Math.Min(ushort.MaxValue, saved - inLocker);
            }
        }
        stash.ChangeModuleData(MigratedKey, _ => "1");
        if (toCredit.Count > 0)
            await CreditArtifactsToLockerAsync(player, toCredit);
    }

    static void AddToLockerLocked(PlayerInventories items, ItemCatalog.BaseType baseType, Region region, int count,
        List<uint> removed, List<InventoryItem> added)
    {
        const int lockerMaxStack = ushort.MaxValue;
        int remaining = count;
        var existing = items.Items(LockerRow)
            .FirstOrDefault(s => s.Item.TypeHash == baseType.Hash && s.X == region.X && s.Y == region.Y);
        if (existing is not null)
        {
            int room = Math.Max(0, lockerMaxStack - existing.Item.StackSize);
            int put = Math.Min(remaining, room);
            if (put > 0 && items.SetStackSize(LockerRow, existing.Id, existing.Item.StackSize + put) is { } grown)
            {
                removed.Add(existing.Id);
                added.Add(grown);
                remaining -= put;
            }
        }
        else if (remaining > 0)
        {
            int put = Math.Min(remaining, lockerMaxStack);
            var created = ItemCatalog.Create(baseType) with { StackSize = (ushort)put };
            var placed = items.Add(LockerRow, (byte)region.X, (byte)region.Y, created);
            added.Add(placed);
            remaining -= put;
        }
    }

    /// <summary>C→S 0x0100: Ctrl + click into or out of the open Expedition Locker (row 69).</summary>
    public static async Task<bool> HandleLockerMoveAsync(IModuleContext module, Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceItems.LeagueWindowMoveLength) return false;
        await QuickMoveAsync(module, player, InstanceItems.ReadLeagueWindowMove(bytes));
        return true;
    }

    public static async Task QuickMoveAsync(IModuleContext module, Player player, InstanceItems.LeagueWindowMove move)
    {
        var modPlayer = PlayerOf(player);
        var items = ItemsOf(player);
        byte from = move.Into
            ? (move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory)
            : LockerRow;
        string what = $"0x0100 Ctrl + click item {move.ItemId} {(move.Into ? "into" : "out of")} the Expedition Locker";
        var it = items.Items(from).FirstOrDefault(i => i.Id == move.ItemId);
        string? why = it is null ? $"not in row {from}" : null;
        if (why is null && move.Into && RegionOf(it!.Item.TypeHash) is null)
            why = "only Expedition Logbooks, Artifacts, and Refresh Currencies go into the Expedition Locker";
        if (why is not null)
        {
            module.Log($"{modPlayer.Character} <= {what}: refused ({why})");
            return;
        }
        bool done = move.Into ? (await StoreAsync(player, it!, from)).Stored : await TakeAsync(player, it!);
        module.Log($"{modPlayer.Character} <= {what}: {(done ? "moved" : "refused (no room)")}");
    }

    /// <summary>C→S 0x00ff: Ctrl + click a Logbook into or out of Dannig's Expedition Map slot (row 41).</summary>
    public static async Task<bool> HandleMapMoveAsync(IModuleContext module, Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceItems.LeagueWindowMoveLength) return false;
        var move = InstanceItems.ReadLeagueWindowMove(bytes);
        var modPlayer = PlayerOf(player);
        var items = ItemsOf(player);
        byte from = move.Into
            ? (move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory)
            : MapMissionRow;
        var it = items.Items(from).FirstOrDefault(i => i.Id == move.ItemId);
        if (it is null) return true;
        if (move.Into)
        {
            if (it.Item.TypeHash != LogbookHash) return true;
            var existing = items.Items(MapMissionRow).FirstOrDefault();
            InventoryItem? placed = null, swapped = null;
            Saves.Atomically(() =>
            {
                if (items.Remove(from, it.Id) is not { } taken) return;
                var prev = existing is null ? null : items.Remove(MapMissionRow, existing.Id);
                placed = items.Put(MapMissionRow, taken with { X = 0, Y = 0 });
                if (prev is not null) swapped = items.Put(from, prev with { X = it.X, Y = it.Y });
            });
            if (placed is null) return true;
            await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from),
                    [it.Id], swapped is null ? [] : [swapped]),
                $"0x00bf inventory {PlayerInventories.InventoryId(from)}: remove Logbook {it.Id}");
            await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(MapMissionRow), items.NextRevision(MapMissionRow),
                    existing is null ? [] : [existing.Id], [placed]),
                $"0x00bf ExpeditionMapMission: place Logbook {placed.Id}");
            return true;
        }
        var shape = ShapeOf(it.Item) ?? new(1, 1, "");
        byte to = PlayerInventories.MainInventory;
        var cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
        if (cell is null && ExpandedInventoryGranted(player))
        {
            to = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
        }
        if (cell is not { } dest) return true;
        InventoryItem? moved = null;
        Saves.Atomically(() =>
        {
            if (items.Remove(MapMissionRow, it.Id) is { } taken)
                moved = items.Put(to, taken with { X = dest.X, Y = dest.Y });
        });
        if (moved is null) return true;
        await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(MapMissionRow), items.NextRevision(MapMissionRow), [moved.Id], []),
            $"0x00bf ExpeditionMapMission: remove Logbook {moved.Id}");
        await modPlayer.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to), [], [moved]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: return Logbook {moved.Id}");
        return true;
    }

    /// <summary>Stash affinity routing (C→S 0x00e1, tab 0xffff, affinity 23): stores an Expedition item from Main/Expanded
    /// inventory directly into <c>ExpeditionStorage1</c> (row 69).</summary>
    public static async Task<LockerAffinityResult?> StoreFromAffinityAsync(Player player, byte affinity, uint itemId)
    {
        if (affinity != InstanceStash.ExpeditionLockerAffinity) return null;
        var items = ItemsOf(player);
        if (items.RowOf(itemId) is not byte from || (from != PlayerInventories.MainInventory && from != PlayerInventories.ExpandedInventory))
            return new(false, 0);
        var it = items.Items(from).FirstOrDefault(i => i.Id == itemId);
        if (it is null || RegionOf(it.Item.TypeHash) is null)
            return new(false, 0);
        return await StoreAsync(player, it, from);
    }

    /// <summary>Moves an Expedition item from <paramref name="from"/> into its <c>ExpeditionStorageLayout</c> slot in row 69.</summary>
    public static async Task<LockerAffinityResult> StoreAsync(Player player, InventoryItem it, byte from)
    {
        var items = ItemsOf(player);
        if (RegionOf(it.Item.TypeHash) is not { } region) return new(false, 0);
        var shape = ShapeOf(it.Item) ?? new(1, 1, "");
        bool stackable = shape.MaxStack > 1 || region.IsArtifact;
        int maxStack = stackable ? ushort.MaxValue : 1;
        var changed = new List<InventoryItem>();
        InventoryItem? placed = null;
        InventoryItem? left = null;
        byte cellX = (byte)region.X;
        Saves.Atomically(() =>
        {
            var live = items.Items(from).FirstOrDefault(i => i.Id == it.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            int count = live.Item.StackSize;
            if (stackable)
            {
                foreach (var stack in items.Items(LockerRow)
                    .Where(s => s.Item.TypeHash == live.Item.TypeHash && s.Item.StackSize < maxStack
                        && region.Holds(s.X, s.Y, shape.Width, shape.Height))
                    .ToList())
                {
                    if (count == 0) break;
                    int put = Math.Min(count, maxStack - stack.Item.StackSize);
                    if (items.SetStackSize(LockerRow, stack.Id, stack.Item.StackSize + put) is { } grown)
                    {
                        changed.Add(grown);
                        cellX = grown.X;
                        count -= put;
                    }
                }
            }
            if (count > 0 && FreeCell(items, region, shape) is { } cell && items.Remove(from, live.Id) is { } taken)
            {
                placed = items.Put(LockerRow, taken with { X = cell.X, Y = cell.Y, Item = taken.Item with { StackSize = (ushort)count } });
                cellX = placed.X;
            }
            else if (count == 0)
            {
                if (items.Remove(from, live.Id) is null)
                    throw new InvalidOperationException($"expedition locker store refused to remove source item {live.Id}");
            }
            else if (count < live.Item.StackSize)
            {
                left = items.SetStackSize(from, live.Id, count)
                    ?? throw new InvalidOperationException($"expedition locker store refused to shrink source item {live.Id}");
            }
        });
        if (changed.Count == 0 && placed is null) return new(false, 0);
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from), [it.Id], left is null ? [] : [left]),
            $"0x00bf inventory {PlayerInventories.InventoryId(from)}: " + (left is null ? $"remove item {it.Id}" : $"stack {it.Id} now {left.Item.StackSize}"));
        List<InventoryItem> added = [.. changed, .. placed is null ? [] : new[] { placed }];
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(LockerRow), items.NextRevision(LockerRow),
                [.. changed.Select(c => c.Id)], added),
            $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: " + string.Join(", ", added.Select(a => $"item {a.Id} at ({a.X}, {a.Y}) x{a.Item.StackSize}")));
        return new(true, cellX);
    }

    static async Task<bool> TakeAsync(Player player, InventoryItem it)
    {
        var items = ItemsOf(player);
        var shape = ShapeOf(it.Item) ?? new(1, 1, "");
        int takeCount = shape.MaxStack > 1 ? Math.Min(it.Item.StackSize, shape.MaxStack) : it.Item.StackSize;
        byte to = PlayerInventories.MainInventory;
        var cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
        if (cell is null && ExpandedInventoryGranted(player))
        {
            to = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
        }
        if (cell is not { } dest) return false;
        InventoryItem? placed = null;
        InventoryItem? left = null;
        Saves.Atomically(() =>
        {
            var live = items.Items(LockerRow).FirstOrDefault(i => i.Id == it.Id);
            if (live is null) return;
            if (takeCount >= live.Item.StackSize)
            {
                if (items.Remove(LockerRow, live.Id) is { } taken)
                    placed = items.Put(to, taken with { X = dest.X, Y = dest.Y });
            }
            else
            {
                left = items.SetStackSize(LockerRow, live.Id, live.Item.StackSize - takeCount);
                if (left is not null)
                    placed = items.Add(to, dest.X, dest.Y, live.Item with { StackSize = (ushort)takeCount });
            }
        });
        if (placed is null) return false;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(LockerRow), items.NextRevision(LockerRow),
                [it.Id], left is null ? [] : [left]),
            $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: take item {it.Id} x{takeCount}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: add item {placed.Id} at ({placed.X}, {placed.Y}) x{placed.Item.StackSize}");
        return true;
    }

    static (byte X, byte Y)? FreeCell(PlayerInventories items, Region region, PlayerInventories.Shape shape)
    {
        var taken = items.Items(LockerRow).Select(i => (i, s: ShapeOf(i.Item) ?? new(1, 1, ""))).ToList();
        for (int y = region.Y; y + shape.Height <= region.Y + region.Height; y++)
            for (int x = region.X; x + shape.Width <= region.X + region.Width; x++)
                if (!taken.Any(t => t.i.X < x + shape.Width && x < t.i.X + t.s.Width && t.i.Y < y + shape.Height && y < t.i.Y + t.s.Height))
                    return ((byte)x, (byte)y);
        return null;
    }

    /// <summary>Counts total available units of an Expedition currency/artifact across Expedition Locker (row 69),
    /// Main Inventory, Expanded Inventory, and Personal Stash.</summary>
    public static long AvailableCurrency(Player player, uint typeHash)
    {
        var items = ItemsOf(player);
        long total = items.Items(LockerRow).Where(i => i.Item.TypeHash == typeHash).Sum(i => (long)i.Item.StackSize);
        total += items.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == typeHash).Sum(i => (long)i.Item.StackSize);
        if (ExpandedInventoryGranted(player))
            total += items.Items(PlayerInventories.ExpandedInventory).Where(i => i.Item.TypeHash == typeHash).Sum(i => (long)i.Item.StackSize);
        total += PersonalStashOf(player).CountOf(typeHash);
        return total;
    }

    /// <summary>Spends <paramref name="amount"/> units of an Expedition currency/artifact from Expedition Locker (row 69)
    /// first, then Main/Expanded inventory, then Personal Stash, syncing all modified inventories to the client.</summary>
    public static async Task<bool> TrySpendCurrencyAsync(Player player, uint typeHash, int amount)
    {
        if (amount <= 0) return true;
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        bool expanded = ExpandedInventoryGranted(player);
        PlayerInventories.Payment? lockerPay = null, mainPay = null, expPay = null;
        AccountStash.Payment? stashPay = null;
        bool paid = false;
        Saves.Atomically(() =>
        {
            int fromLocker = (int)Math.Min(amount, items.Items(LockerRow).Where(i => i.Item.TypeHash == typeHash).Sum(i => (long)i.Item.StackSize));
            int rem = amount - fromLocker;
            int fromMain = (int)Math.Min(rem, items.Items(PlayerInventories.MainInventory).Where(i => i.Item.TypeHash == typeHash).Sum(i => (long)i.Item.StackSize));
            rem -= fromMain;
            int fromExp = expanded ? (int)Math.Min(rem, items.Items(PlayerInventories.ExpandedInventory).Where(i => i.Item.TypeHash == typeHash).Sum(i => (long)i.Item.StackSize)) : 0;
            rem -= fromExp;
            if (rem > 0 && stash.CountOf(typeHash) < rem) return;

            if (fromLocker > 0) lockerPay = items.Pay(LockerRow, typeHash, fromLocker);
            if (fromMain > 0) mainPay = items.Pay(PlayerInventories.MainInventory, typeHash, fromMain);
            if (fromExp > 0) expPay = items.Pay(PlayerInventories.ExpandedInventory, typeHash, fromExp);
            if (rem > 0) stashPay = stash.Pay(typeHash, rem);
            paid = true;
        });
        if (!paid) return false;
        await SendPaymentRowAsync(player, items, LockerRow, lockerPay);
        await SendPaymentRowAsync(player, items, PlayerInventories.MainInventory, mainPay);
        await SendPaymentRowAsync(player, items, PlayerInventories.ExpandedInventory, expPay);
        if (stashPay is not null) await SendStashPayment(player, stash, stashPay);
        return true;
    }

    static async Task SendPaymentRowAsync(Player player, PlayerInventories items, byte row, PlayerInventories.Payment? pay)
    {
        if (pay is null || (pay.Removed.Count == 0 && pay.Changed.Count == 0)) return;
        await Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row),
                [.. pay.Removed, .. pay.Changed.Select(c => c.Id)], pay.Changed),
            $"0x00bf inventory {PlayerInventories.InventoryId(row)}: Expedition payment");
    }
}
