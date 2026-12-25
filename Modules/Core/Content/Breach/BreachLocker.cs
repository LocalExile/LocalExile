using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Breach;

/// <summary>
/// The Wombgift Locker (<c>BrequelStorage1</c>, <c>Inventories</c> row 101, <c>InventoryIdKey</c> 63, 24 × 12 grid):
/// account+league-shared deposit, withdraw, drag/drop, Ctrl+click quick-move (<c>C→S 0x010d</c>), item-class
/// validation (<c>BrequelLockerLayout</c> → <c>ItemClasses#96 BrequelFruit</c>), and atomic persistence via
/// <see cref="AccountSharedRow"/>.
/// </summary>
public static class BreachLocker
{
    /// <summary><c>Inventories</c> row 101 (<c>BrequelStorage1</c>, 24 × 12, wire inventory id 102).</summary>
    public const byte LockerRow = 101;

    /// <summary>S→C <c>0x7b</c> OpenUi kind for <c>BrequelLocker</c> (<c>0x64</c> = 100, arg0 = locker entity id).</summary>
    public const byte LockerUiKind = 0x64;

    /// <summary>C→S <c>0x010d</c> (8 bytes): Ctrl+click quick-move between Main/Expanded inventory and
    /// <c>BrequelStorage1</c> (row 101), used from both the Wombgift Locker (<c>0x64</c>) and Genesis Tree (<c>0x62</c>).</summary>
    public const ushort QuickMovePacketId = 0x010d;

    /// <summary>Owner token recorded in <c>Player.ModuleWindow</c> while the Wombgift Locker is open.</summary>
    public const string LockerWindow = "breach-locker";

    /// <summary>Monastery Wombgift Locker object type (<c>hub.arm</c>).</summary>
    public const string GraftLockerType = "Metadata/MiscellaneousObjects/Brequel/GraftLocker";

    /// <summary>Hideout Wombgift Locker station object type.</summary>
    public const string HideoutLockerType = "Metadata/MiscellaneousObjects/Brequel/GraftLocker_Hideout";

    /// <summary>Item class id accepted by the Wombgift Locker (<c>BrequelLockerLayout</c> → <c>ItemClasses#96</c>).</summary>
    public const string WombgiftItemClass = "BrequelFruit";

    /// <summary>Account+league shared backing store for <c>BrequelStorage1</c> (disjoint shared IDs from <c>0x71000000</c>).</summary>
    public static readonly AccountSharedRow Shared = new("brequel.locker.v1", 0x71000000u);

    static HashSet<uint> AcceptedTypeHashes = [];
    static int GridXOffset = 12, GridWidth = 12, GridHeight = 12;

    /// <summary>Loads <c>BrequelLockerLayout</c> and <c>BrequelFruitTypes</c> from <c>client.db</c>.</summary>
    public static void LoadGameData()
    {
        var accepted = new HashSet<uint>();
        var acceptedClasses = new HashSet<int>();
        int xOffset = 12, width = 12, height = 12;

        foreach (var row in ClientTables.TableOrEmpty("BrequelLockerLayout"))
        {
            if (row.IntOrNull("ItemClass") is int cls) acceptedClasses.Add(cls);
            // BrequelLockerLayout row 0 ('Fruit'): __col1 = x offset (12), __col2 = width (12), __col3 = height (12)
            // within the 24 × 12 BrequelStorage1 inventory (columns 0..11 were the removed Fleshgraft half).
            if (row.IntOrNull("__col1") is int x0 and >= 0
                && row.IntOrNull("__col2") is int w and > 0
                && row.IntOrNull("__col3") is int h and > 0)
            {
                xOffset = x0;
                width = w;
                height = h;
            }
        }
        if (acceptedClasses.Count == 0) acceptedClasses.Add(96);

        var bases = ClientTables.TableOrEmpty("BaseItemTypes");
        foreach (var row in bases)
        {
            if (row.IntOrNull("ItemClassesKey") is int cls && acceptedClasses.Contains(cls)
                && row.TextOrNull("Id") is { Length: > 0 } id)
                accepted.Add(InstanceEntities.ObjectTypeHash(id));
        }
        foreach (var row in ClientTables.TableOrEmpty("BrequelFruitTypes"))
        {
            if (row.IntOrNull("BaseItemType") is int b && b >= 0 && b < bases.Count
                && bases[b].TextOrNull("Id") is { Length: > 0 } id)
                accepted.Add(InstanceEntities.ObjectTypeHash(id));
        }

        if (ClientTables.TableOrNull("Inventories") is { } invs && LockerRow < invs.Count)
        {
            int invW = invs[LockerRow].IntOrNull("Width") ?? 24;
            int invH = invs[LockerRow].IntOrNull("Height") ?? 12;
            if (invW > 0 && xOffset + width > invW) xOffset = Math.Max(0, invW - width);
            if (invH > 0 && height > invH) height = invH;
        }

        GridXOffset = xOffset;
        GridWidth = width;
        GridHeight = height;
        AcceptedTypeHashes = accepted;
    }

    static string ScopeKey(Player player) =>
        AccountStash.Key(player.Character.Account ?? CharacterName(player), player.Character.League);

    /// <summary>Migrates any legacy per-character row 101 Wombgifts into the account+league shared store, spilling
    /// overflow items to main/expanded inventory if the shared locker is full.</summary>
    public static bool EnsureMigrated(Player player)
    {
        var inv = ItemsOf(player);
        bool migrated = Shared.MigrateLegacy(inv, LockerRow, PersonalStashOf(player), ItemsFor(player), (shared, old) =>
        {
            var shape = ShapeOf(old.Item) ?? new(1, 1, WombgiftItemClass);
            if (FitsInLocker(shared, old.X, old.Y, shape))
                return (old.X, old.Y);
            return FreeLockerCell(shared, shape);
        });
        if (inv.Items(LockerRow).Count > 0)
        {
            Saves.Atomically(() =>
            {
                var leftover = new List<InventoryItem>(inv.Items(LockerRow));
                for (int i = 0; i < leftover.Count; i++)
                {
                    var old = leftover[i];
                    var shape = ShapeOf(old.Item) ?? new(1, 1, WombgiftItemClass);
                    byte destRow = PlayerInventories.MainInventory;
                    var cell = inv.FreeCell(destRow, shape.Width, shape.Height, ShapeOf);
                    if (cell is null)
                    {
                        destRow = PlayerInventories.ExpandedInventory;
                        cell = inv.FreeCell(destRow, shape.Width, shape.Height, ShapeOf);
                    }
                    if (cell is not { } dest) continue;
                    if (inv.Remove(LockerRow, old.Id) is not { } taken) continue;
                    inv.Add(destRow, dest.X, dest.Y, taken.Item);
                    migrated = true;
                }
            });
        }
        return migrated;
    }
    /// <summary>Returns the current account+league shared Wombgifts in <c>BrequelStorage1</c>.</summary>
    public static IReadOnlyList<InventoryItem> Items(Player player)
    {
        EnsureMigrated(player);
        return Shared.Items(PersonalStashOf(player), ItemsFor(player));
    }

    /// <summary>Whether <paramref name="item"/> is a Wombgift eligible for the Wombgift Locker.</summary>
    public static bool IsWombgift(ItemCatalog catalog, Item item) =>
        AcceptedTypeHashes.Contains(item.TypeHash)
        || catalog.ByHash(item.TypeHash)?.Class == WombgiftItemClass;

    /// <summary><c>GameEvents.InventoryRefusal</c> for <see cref="LockerRow"/>: only Wombgifts (<c>BrequelFruit</c>)
    /// may enter <c>BrequelStorage1</c>.</summary>
    public static string? Refusal(Player player, byte row, Item item) =>
        row == LockerRow && !IsWombgift(ItemsFor(player), item)
            ? "the Wombgift Locker takes only Wombgifts"
            : null;

    /// <summary>Broadcasts a <c>0x00bf</c> delta for row 101 to <paramref name="actor"/> and any other online
    /// characters in the same <c>(Account, League)</c> scope.</summary>
    public static async Task BroadcastLockerChangeAsync(
        Player actor,
        IReadOnlyList<uint> removedIds,
        IReadOnlyList<InventoryItem> addedItems,
        string label)
    {
        if (removedIds.Count == 0 && addedItems.Count == 0) return;
        uint invId = PlayerInventories.InventoryId(LockerRow);
        string scope = ScopeKey(actor);
        var sent = new HashSet<Player>();

        if (!actor.Closed && !actor.LeavingArea)
        {
            sent.Add(actor);
            await PlayerOf(actor).Send(
                InstanceItems.InventoryChange(invId, ItemsOf(actor).NextRevision(LockerRow), removedIds, addedItems),
                label);
        }

        foreach (var peer in InGame.Keys)
        {
            if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent || !sent.Add(peer)) continue;
            if (!string.Equals(ScopeKey(peer), scope, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                await PlayerOf(peer).Send(
                    InstanceItems.InventoryChange(invId, ItemsOf(peer).NextRevision(LockerRow), removedIds, addedItems),
                    label);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    /// <summary>Handles <c>C→S 0x0028</c> PickUpItem on shared row 101 (<c>BrequelStorage1</c>).</summary>
    public static async Task<bool> HandlePickUpAsync(Player player, InstanceItems.PickUpItem pick)
    {
        if (PlayerInventories.Row(pick.InventoryId) is not byte row || row != LockerRow)
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        EnsureMigrated(player);

        var inv = ItemsOf(player);
        InventoryItem? picked = null;
        Saves.Atomically(() =>
        {
            if (inv.Items(PlayerInventories.Cursor).Count > 0) return;
            picked = Shared.Mutate<InventoryItem?>(PersonalStashOf(player), ItemsFor(player), (shared, _) =>
            {
                int idx = shared.FindIndex(i => i.Id == pick.ItemId);
                if (idx < 0) return (false, null);
                var target = shared[idx];
                shared.RemoveAt(idx);
                var cursorItem = target with { X = 0, Y = 0 };
                inv.Put(PlayerInventories.Cursor, cursorItem);
                return (true, cursorItem);
            });
        });

        if (picked is null) return true;
        await BroadcastLockerChangeAsync(player, [picked.Id], [],
            $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: remove Wombgift {picked.Id} (picked up)");
        await PlayerOf(player).Send(InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.Cursor),
            inv.NextRevision(PlayerInventories.Cursor), [], [picked]),
            $"0x00bf cursor: add Wombgift {picked.Id} (from BrequelStorage1)");
        return true;
    }

    /// <summary>Handles <c>C→S 0x002a</c> PlaceItem on shared row 101 (<c>BrequelStorage1</c>).</summary>
    public static async Task<bool> HandlePlaceAsync(Player player, InstanceItems.PlaceItem place)
    {
        if (PlayerInventories.Row(place.InventoryId) is not byte row || row != LockerRow)
            return false;
        await PlaceCursorIntoLockerAsync(player, (int)place.X, (int)place.Y, place.A != 0);
        return true;
    }

    /// <summary>Handles <c>C→S 0x004a</c> HeldOntoItem on shared row 101 (<c>BrequelStorage1</c>).</summary>
    public static async Task<bool> HandleItemActionAsync(Player player, InstanceItems.ItemAction action)
    {
        if (PlayerInventories.Row(action.InventoryId) is not byte row || row != LockerRow)
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        EnsureMigrated(player);

        var onto = Shared.Items(PersonalStashOf(player), ItemsFor(player)).FirstOrDefault(i => i.Id == action.ItemId);
        if (onto is null) return true;
        await PlaceCursorIntoLockerAsync(player, onto.X, onto.Y, (action.Flags & 0x04) != 0);
        return true;
    }

    static async Task PlaceCursorIntoLockerAsync(Player player, int x, int y, bool one)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        EnsureMigrated(player);

        var inv = ItemsOf(player);
        var catalog = ItemsFor(player);
        var heldCheck = inv.Items(PlayerInventories.Cursor).FirstOrDefault();
        if (heldCheck is null || !IsWombgift(catalog, heldCheck.Item)) return;

        var shape = ShapeOf(heldCheck.Item) ?? new(1, 1, WombgiftItemClass);
        int xEnd = GridXOffset + GridWidth;
        if (x < GridXOffset || y < 0 || x + shape.Width > xEnd || y + shape.Height > GridHeight) return;

        InventoryItem? heldBefore = null;
        InventoryItem? placed = null;
        InventoryItem? displaced = null;

        Saves.Atomically(() =>
        {
            var cursor = inv.Items(PlayerInventories.Cursor);
            if (cursor.Count == 0 || cursor[0].Id != heldCheck.Id) return;
            var held = cursor[0];
            Shared.Mutate(PersonalStashOf(player), catalog, (shared, nextId) =>
            {
                var overlapping = new List<InventoryItem>();
                for (int i = 0; i < shared.Count; i++)
                {
                    var it = shared[i];
                    var es = ShapeOf(it.Item) ?? new(1, 1, WombgiftItemClass);
                    if (it.X < x + shape.Width && x < it.X + es.Width && it.Y < y + shape.Height && y < it.Y + es.Height)
                        overlapping.Add(it);
                }
                if (overlapping.Count > 1) return (false, false);

                InventoryItem? under = overlapping.Count == 1 ? overlapping[0] : null;
                if (one && held.Item.StackSize > 1 && under is not null) return (false, false);
                if (inv.Remove(PlayerInventories.Cursor, held.Id) is not { } removedCursor)
                    return (false, false);

                if (under is not null)
                {
                    shared.Remove(under);
                    displaced = under with { X = 0, Y = 0 };
                    inv.Put(PlayerInventories.Cursor, displaced);
                }

                placed = new InventoryItem(nextId(), (byte)x, (byte)y, removedCursor.Item);
                shared.Add(placed);
                heldBefore = removedCursor;
                return (true, true);
            });
        });

        if (placed is null || heldBefore is null) return;
        uint[] removedIds = displaced is not null ? [displaced.Id] : [];
        await BroadcastLockerChangeAsync(player, removedIds, [placed],
            $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: store Wombgift {placed.Id} at ({placed.X}, {placed.Y})"
            + (displaced is null ? "" : $", remove {displaced.Id}"));
        await PlayerOf(player).Send(InstanceItems.InventoryChange(
            PlayerInventories.InventoryId(PlayerInventories.Cursor),
            inv.NextRevision(PlayerInventories.Cursor),
            [heldBefore.Id], displaced is null ? [] : [displaced]),
            $"0x00bf cursor: remove item {heldBefore.Id}" + (displaced is null ? "" : $", hold item {displaced.Id}"));
    }

    /// <summary>Atomically removes a Wombgift from the shared locker (used by Genesis Tree harvesting).</summary>
    public static InventoryItem? TryConsumeSharedWombgift(Player player, uint itemId) =>
        TryConsumeSharedWombgift(player, itemId, static _ => true);

    /// <summary>Atomically removes a Wombgift from the shared locker only when the current decoded item still
    /// matches <paramref name="match"/>; returns null without mutating otherwise.</summary>
    public static InventoryItem? TryConsumeSharedWombgift(Player player, uint itemId, Func<InventoryItem, bool> match)
    {
        EnsureMigrated(player);
        return Shared.Mutate<InventoryItem?>(PersonalStashOf(player), ItemsFor(player), (shared, _) =>
        {
            int idx = shared.FindIndex(i => i.Id == itemId);
            if (idx < 0 || !match(shared[idx])) return (false, null);
            var taken = shared[idx];
            shared.RemoveAt(idx);
            return (true, taken);
        });
    }

    /// <summary>Restores a previously consumed shared Wombgift if Hiveblood payment fails, broadcasting relocation
    /// or spilling to main/expanded inventory if the locker is full (never saving an overlapping item).</summary>
    public static async Task RestoreSharedWombgiftAsync(Player player, InventoryItem item)
    {
        InventoryItem? restoredInLocker = null;
        bool relocated = false;
        InventoryItem? spilled = null;
        byte spillRow = PlayerInventories.MainInventory;
        var inv = ItemsOf(player);

        Saves.Atomically(() =>
        {
            Shared.Mutate(PersonalStashOf(player), ItemsFor(player), (shared, _) =>
            {
                for (int i = 0; i < shared.Count; i++)
                    if (shared[i].Id == item.Id) return (false, false);
                var shape = ShapeOf(item.Item) ?? new(1, 1, WombgiftItemClass);
                if (FitsInLocker(shared, item.X, item.Y, shape))
                {
                    restoredInLocker = item;
                    shared.Add(item);
                    return (true, true);
                }
                if (FreeLockerCell(shared, shape) is { } free)
                {
                    restoredInLocker = item with { X = free.X, Y = free.Y };
                    relocated = true;
                    shared.Add(restoredInLocker);
                    return (true, true);
                }
                return (false, false);
            });
            if (restoredInLocker is null)
            {
                var shape = ShapeOf(item.Item) ?? new(1, 1, WombgiftItemClass);
                var cell = inv.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf);
                if (cell is null)
                {
                    spillRow = PlayerInventories.ExpandedInventory;
                    cell = inv.FreeCell(spillRow, shape.Width, shape.Height, ShapeOf);
                }
                if (cell is { } dest)
                    spilled = inv.Add(spillRow, dest.X, dest.Y, item.Item);
            }
        });

        if (relocated && restoredInLocker is not null)
        {
            await BroadcastLockerChangeAsync(player, [item.Id], [restoredInLocker],
                $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: relocate restored Wombgift {restoredInLocker.Id} to ({restoredInLocker.X}, {restoredInLocker.Y})");
        }
        else if (spilled is not null)
        {
            await BroadcastLockerChangeAsync(player, [item.Id], [],
                $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: remove Wombgift {item.Id} (locker full on rollback)");
            await PlayerOf(player).Send(
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(spillRow), inv.NextRevision(spillRow), [], [spilled]),
                $"0x00bf inventory {PlayerInventories.InventoryId(spillRow)}: spill Wombgift {spilled.Id} to ({spilled.X}, {spilled.Y})");
        }
    }

    /// <summary><c>C→S 0x010d</c>: Ctrl+click quick-move between Main/Expanded inventory and
    /// <see cref="LockerRow"/> (<c>BrequelStorage1</c>). Works from both the Wombgift Locker (<c>0x64</c>) and the
    /// Genesis Tree side storage (<c>0x62</c>).</summary>
    public static async Task<bool> QuickMoveAsync(IModuleContext module, Player player, InstanceItems.LeagueWindowMove move)
    {
        EnsureMigrated(player);
        var modPlayer = PlayerOf(player);
        var items = ItemsOf(player);
        byte from = move.Into
            ? (move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory)
            : LockerRow;
        string what = $"0x010d Ctrl+click item {move.ItemId} {(move.Into ? "into" : "out of")} BrequelStorage1";
        if (player.ModuleWindow is not (LockerWindow or BreachHub.TreeWindow))
        {
            module.Log($"{modPlayer.Character} <= {what}: refused (the locker is not open)");
            return true;
        }
        var it = move.Into
            ? items.Items(from).FirstOrDefault(i => i.Id == move.ItemId)
            : Shared.Items(PersonalStashOf(player), ItemsFor(player)).FirstOrDefault(i => i.Id == move.ItemId);
        if (it is null)
        {
            module.Log($"{modPlayer.Character} <= {what}: refused (not in row {from})");
            return true;
        }
        if (move.Into && !IsWombgift(ItemsFor(player), it.Item))
        {
            module.Log($"{modPlayer.Character} <= {what}: refused (not a Wombgift)");
            return true;
        }

        bool done = move.Into ? await StoreAsync(player, it, from) : await TakeAsync(player, it);
        module.Log($"{modPlayer.Character} <= {what}: {(done ? "moved" : "refused (no room)")}");
        return true;
    }

    /// <summary>Stash affinity routing (C→S 0x00e1, tab 0xffff, affinity 27): stores a Wombgift directly into
    /// <c>BrequelStorage1</c> (row 101).</summary>
    public static async Task<LockerAffinityResult?> StoreFromAffinityAsync(Player player, byte affinity, uint itemId)
    {
        if (affinity != InstanceStash.BrequelLockerAffinity) return null;
        var items = ItemsOf(player);
        if (items.RowOf(itemId) is not byte from || (from != PlayerInventories.MainInventory && from != PlayerInventories.ExpandedInventory))
            return new(false, 0);
        var it = items.Items(from).FirstOrDefault(i => i.Id == itemId);
        if (it is null || !IsWombgift(ItemsFor(player), it.Item))
            return new(false, 0);
        bool stored = await StoreAsync(player, it, from);
        byte cellX = stored && items.Items(LockerRow).FirstOrDefault(i => i.Id == itemId) is { } placed
            ? placed.X : (byte)GridXOffset;
        return new(stored, cellX);
    }

    static async Task<bool> StoreAsync(Player player, InventoryItem it, byte from)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var shape = ShapeOf(it.Item) ?? new(1, 1, WombgiftItemClass);
        uint removedId = 0;
        InventoryItem? placed = null;

        Saves.Atomically(() =>
        {
            var live = items.Items(from).FirstOrDefault(i => i.Id == it.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            Shared.Mutate(PersonalStashOf(player), catalog, (shared, nextId) =>
            {
                if (FreeLockerCell(shared, shape) is not { } cell) return (false, false);
                if (items.Remove(from, live.Id) is not { } taken) return (false, false);
                removedId = taken.Id;
                placed = new InventoryItem(nextId(), cell.X, cell.Y, taken.Item);
                shared.Add(placed);
                return (true, true);
            });
        });

        if (placed is null || removedId == 0) return false;
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from), [removedId], []),
            $"0x00bf inventory {PlayerInventories.InventoryId(from)}: remove Wombgift {removedId}");
        await BroadcastLockerChangeAsync(player, [], [placed],
            $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: store Wombgift {placed.Id} at ({placed.X}, {placed.Y})");
        return true;
    }

    static async Task<bool> TakeAsync(Player player, InventoryItem it)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var shape = ShapeOf(it.Item) ?? new(1, 1, WombgiftItemClass);
        byte to = PlayerInventories.MainInventory;
        var cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
        if (cell is null && ExpandedInventoryGranted(player))
        {
            to = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(to, shape.Width, shape.Height, ShapeOf);
        }
        if (cell is not { } dest) return false;

        uint removedSharedId = 0;
        InventoryItem? placed = null;
        Saves.Atomically(() =>
        {
            Shared.Mutate(PersonalStashOf(player), catalog, (shared, _) =>
            {
                int idx = shared.FindIndex(i => i.Id == it.Id);
                if (idx < 0) return (false, false);
                var taken = shared[idx];
                shared.RemoveAt(idx);
                removedSharedId = taken.Id;
                placed = items.Put(to, taken with { X = dest.X, Y = dest.Y });
                return (true, true);
            });
        });

        if (placed is null || removedSharedId == 0) return false;
        await BroadcastLockerChangeAsync(player, [removedSharedId], [],
            $"0x00bf inventory {PlayerInventories.InventoryId(LockerRow)}: remove Wombgift {removedSharedId}");
        await PlayerOf(player).Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: add Wombgift {placed.Id} at ({placed.X}, {placed.Y})");
        return true;
    }

    static bool FitsInLocker(IReadOnlyList<InventoryItem> items, int x, int y, PlayerInventories.Shape shape)
    {
        int xEnd = GridXOffset + GridWidth;
        if (x < GridXOffset || y < 0 || x + shape.Width > xEnd || y + shape.Height > GridHeight) return false;
        for (int i = 0; i < items.Count; i++)
        {
            var t = items[i];
            var ts = ShapeOf(t.Item) ?? new(1, 1, WombgiftItemClass);
            if (t.X < x + shape.Width && x < t.X + ts.Width && t.Y < y + shape.Height && y < t.Y + ts.Height)
                return false;
        }
        return true;
    }

    static (byte X, byte Y)? FreeLockerCell(IReadOnlyList<InventoryItem> items, PlayerInventories.Shape shape)
    {
        int xEnd = GridXOffset + GridWidth;
        for (int y = 0; y + shape.Height <= GridHeight; y++)
            for (int x = GridXOffset; x + shape.Width <= xEnd; x++)
                if (FitsInLocker(items, x, y, shape))
                    return ((byte)x, (byte)y);
        return null;
    }
}
