using GameServer.Core.Protocol.Instance;


/// <summary>
/// Item changes that touch more than one save (the character's items and the account's stash) or one save more than
/// once (a currency item used up and the item it changed). Each runs in one transaction (<see cref="Saves"/>): it is
/// saved whole or not at all, so an item is never lost between its two places, nor counted in both. Checks come before
/// the first change; the handlers in Program.cs send the client what changed afterwards.
/// </summary>
public static class ItemMoves
{
    const byte Cursor = PlayerInventories.Cursor, Main = PlayerInventories.MainInventory;

    /// <summary>An item out of a stash tab onto the empty cursor (C→S 0x28), keeping its id. Null (nothing changes) when
    /// something is held or the item is not in the tab.</summary>
    public static InventoryItem? StashToCursor(AccountStash stash, PlayerInventories items, int tab, uint itemId) => Saves.Atomically(() =>
    {
        if (items.Items(Cursor).Count > 0 || stash.Take(tab, itemId) is not { } taken) return null;
        stash.SetLastTab(tab);   // the player works in this tab: it is on screen
        return items.Put(Cursor, taken with { X = 0, Y = 0 });
    });

    /// <summary>What a Ctrl + click moved between an inventory row and a stash tab: the inventory side (the row, the item id
    /// that left or changed, and what is left of it there: null when all of it moved) and the tab side (stacks that grew,
    /// items that arrived; or the item id that left the tab and what is left of it there).</summary>
    public sealed record Transfer(byte Row, uint InventoryItemId, InventoryItem? LeftInInventory, int Tab,
        IReadOnlyList<InventoryItem> TabChanged, IReadOnlyList<InventoryItem> TabAdded,
        IReadOnlyList<InventoryItem> InventoryChanged, IReadOnlyList<InventoryItem> InventoryAdded, uint TabItemId = 0, InventoryItem? LeftInTab = null)
    {
        public IReadOnlyList<uint> InventoryGone { get; init; } = [];
        /// <summary>The complete stacking result for <see cref="Row"/> on stack withdrawals; null for item moves.</summary>
        public PlayerInventories.Stacking? InventoryStacking { get; init; }
        /// <summary>Further inventory rows changed by the same stacking withdrawal, each with its own result.</summary>
        public IReadOnlyList<InventoryRowChange> ExtraInventory { get; init; } = [];
    }

    /// <summary>A changed destination inventory row with the unchanged <see cref="PlayerInventories.Stacking"/> result
    /// that describes it, so callers use <see cref="PlayerInventories.Stacking.RemovedIds"/> and
    /// <see cref="PlayerInventories.Stacking.AddedItems"/> directly.</summary>
    public sealed record InventoryRowChange(byte Row, PlayerInventories.Stacking Stacking);

    /// <summary>The original six-parameter signature, kept for compiled mods; it forwards expandedAllowed=false.</summary>
    public static Transfer? StashToInventory(AccountStash stash, PlayerInventories items, int tab, uint itemId,
        Func<Item, PlayerInventories.Shape?> shapeOf, bool all = false) =>
        StashToInventory(stash, items, tab, itemId, shapeOf, all, expandedAllowed: false);

    /// <summary>
    /// An item out of a stash tab into the main inventory, then the granted expanded backpack (Ctrl + click, C→S 0xe3 /
    /// 0xf5 / 0xf9): a stack fills the main inventory completely first (its stacks of the type, then its free cells) and
    /// sends only the remainder to the expanded backpack in the same transaction, at most one normal inventory stack per
    /// click (all: Ctrl + right click, as much of the clicked stack as fits). What doesn't move stays in the tab; any
    /// other item goes into the first free main-inventory cell, then the expanded backpack, keeping its id. Null (nothing
    /// changes) when it is not there, its type is unknown or both inventories are full. Both booleans are required so
    /// callers must state the cap and the grant explicitly.
    /// </summary>
    public static Transfer? StashToInventory(AccountStash stash, PlayerInventories items, int tab, uint itemId,
        Func<Item, PlayerInventories.Shape?> shapeOf, bool all, bool expandedAllowed)
    {
        if (tab < 0 || tab >= stash.Count || stash.TabType(tab) is not byte prefetchType) return null;
        var prefetched = stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId);
        if (prefetched is null || shapeOf(prefetched.Item) is not { } prefetchShape) return null;
        bool prefetchStack = prefetchShape.MaxStack > 1 || prefetched.Item.StackSize > 1;
        (int Limit, int FullLimit)? limits = prefetchStack ? PlayerInventories.ResolveStackLimits(prefetched.Item, shapeOf) : null;
        return Saves.Atomically(() =>
        {
            if (tab < 0 || tab >= stash.Count || stash.TabType(tab) != prefetchType
                || stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId) is not { } inTab
                || shapeOf(inTab.Item) is not { } shape) return null;
            if (shape.MaxStack > 1 || inTab.Item.StackSize > 1)
            {
                if (limits is not { } resolved || inTab.Item.TypeHash != prefetched.Item.TypeHash
                    || inTab.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack")) return null;
                ushort requested = all ? inTab.Item.StackSize : (ushort)Math.Min(inTab.Item.StackSize, resolved.Limit);
                var main = items.AddStacked(Main, inTab.Item with { StackSize = requested }, shapeOf, resolved);
                int left = main.Left;
                PlayerInventories.Stacking? expanded = null;
                if (left > 0 && expandedAllowed)
                {
                    expanded = items.AddStacked(PlayerInventories.ExpandedInventory,
                        inTab.Item with { StackSize = (ushort)left }, shapeOf, resolved);
                    left = expanded.Left;
                }
                int moved = requested - left;
                if (moved == 0) return null;
                var parts = new List<(byte Row, PlayerInventories.Stacking Stacking)>(2);
                if (main.Any) parts.Add((Main, main));
                if (expanded?.Any == true) parts.Add((PlayerInventories.ExpandedInventory, expanded));
                if (parts.Count == 0)
                    throw new InvalidOperationException($"stack withdrawal moved {moved} of item {itemId} without an inventory change");
                var leftInTab = moved == inTab.Item.StackSize ? null : stash.Shrink(tab, itemId, moved);
                if (leftInTab is null) stash.Take(tab, itemId);
                stash.SetLastTab(tab);
                var first = parts[0];
                return new Transfer(first.Row, 0, null, tab, [], [], first.Stacking.Changed, first.Stacking.Added, itemId, leftInTab)
                {
                    InventoryGone = first.Stacking.Gone,
                    InventoryStacking = first.Stacking,
                    ExtraInventory = [.. parts.Skip(1).Select(p => new InventoryRowChange(p.Row, p.Stacking))],
                };
            }
            byte to = Main;
            var cell = items.FreeCell(to, shape.Width, shape.Height, shapeOf);
            if (cell is null && expandedAllowed)
            {
                to = PlayerInventories.ExpandedInventory;
                cell = items.FreeCell(to, shape.Width, shape.Height, shapeOf);
            }
            if (cell is not { } at || stash.Take(tab, itemId) is not { } taken) return null;
            stash.SetLastTab(tab);
            var placed = items.Put(to, taken with { X = at.X, Y = at.Y });
            return new Transfer(to, 0, null, tab, [], [], [], [placed], itemId);
        });
    }

    /// <summary>
    /// One oil from a blight tab stack into the first free input cell beside the anoint cell (Ctrl + click, C→S 0xf5, while
    /// the anoint cell holds an item: <see cref="AccountStash.AnointInputFor"/>), with a new id.
    /// Null (nothing changes) when the inputs don't apply; <paramref name="full"/> when they apply but are all taken.
    /// </summary>
    public static Transfer? StashToAnointInput(AccountStash stash, int tab, uint itemId,
        Func<Item, PlayerInventories.Shape?> shapeOf, out bool full)
    {
        bool isFull = false;
        var result = Saves.Atomically(() =>
        {
            if (stash.MoveToAnointInput(tab, itemId, shapeOf, out isFull) is not var (placed, left)) return null;
            stash.SetLastTab(tab);
            return new Transfer(Main, 0, null, tab, [], [placed], [], [], itemId, left);
        });
        full = isFull;
        return result;
    }

    /// <summary>
    /// An item out of whichever inventory holds it into a stash tab (Ctrl + click: C→S 0xe0 into the shown tab, 0xe1 into
    /// the tab of its affinity): a stack onto the tab's stacks of its type first, then into free cells (a slotted tab: its
    /// own slot), and what doesn't fit stays in the inventory; any other item into the first free cell (or its slot) with a
    /// stash id. Null with the reason (nothing changes): the tab doesn't hold it, or it is full.
    /// </summary>
    public static Transfer? InventoryToStash(AccountStash stash, PlayerInventories items, int tab,
        uint itemId, Func<Item, PlayerInventories.Shape?> shapeOf, out string why) =>
        InventoryToStash(stash, items, tab, itemId, shapeOf, out why, allowCraftingSlot: false);

    public static Transfer? InventoryToStash(AccountStash stash, PlayerInventories items, int tab,
        uint itemId, Func<Item, PlayerInventories.Shape?> shapeOf, out string why, bool allowCraftingSlot)
    {
        string reason = "";
        var prefetched = items.RowOf(itemId) is byte pfRow ? items.Items(pfRow).FirstOrDefault(i => i.Id == itemId) : null;
        int prefetchTab = -1;
        AccountStash.StackLimits? prefetchLimits = null;
        if (prefetched is not null && tab >= 0 && tab < stash.Count && shapeOf(prefetched.Item) is { } pfShape)
        {
            prefetchTab = stash.UniqueDestination(tab, prefetched.Item);
            if (prefetchTab >= 0) prefetchTab = stash.MapDestination(prefetchTab, prefetched.Item, shapeOf);
            if (prefetchTab >= 0 && (pfShape.MaxStack > 1 || prefetched.Item.Components.Contains("Stack")))
                prefetchLimits = stash.ResolveStackLimits(prefetchTab, prefetched.Item, shapeOf);
        }
        var result = Saves.Atomically(() =>
        {
            if (tab < 0 || tab >= stash.Count) { reason = "no such tab"; return null; }
            if (items.RowOf(itemId) is not byte from || items.Items(from).FirstOrDefault(i => i.Id == itemId) is not { } item)
            { reason = "the item is not in the inventories"; return null; }
            if (from == PlayerInventories.MercenaryTemporary) { reason = "temporary mercenary gear is locked"; return null; }
            // A socketed passive jewel leaves only through the pick-up or a swap, which check the tree it holds up
            // (cluster passives and their Refund Subtree, Passage bypasses) and refresh the tree.
            if (from == PlayerInventories.PassiveJewels) { reason = "take the jewel out of its socket first"; return null; }
            if (item.Item.MercenaryLocked) { reason = "locked mercenary gear cannot be removed"; return null; }
            if (shapeOf(item.Item) is not { } shape) { reason = "unknown item type"; return null; }
            tab = stash.UniqueDestination(tab, item.Item);
            if (tab < 0) { reason = "the item has no collection slot"; return null; }
            // The client drops a map on the map tab itself, and the map tab holds nothing directly: its page does (#477).
            tab = stash.MapDestination(tab, item.Item, shapeOf);
            if (!stash.Holds(tab, item.Item))
            {
                // Direct Ctrl-click (C→S 0x00e0) into a special tab with a crafting/any-item slot (Currency/Essence
                // CraftingSlot, Blight CraftingItem, Delve/Ultimatum GenericSlot*) places the item into the first empty
                // crafting slot when the tab doesn't otherwise hold that item type.
                if (allowCraftingSlot && stash.FreeAnySlot(tab, item.Item) is { } craftingCell)
                {
                    var removedForCraft = items.Remove(from, itemId)!;
                    if (stash.Place(tab, craftingCell.X, craftingCell.Y, removedForCraft, shapeOf, out reason) is not var (craftPlaced, _))
                        throw new InvalidOperationException($"stash tab {tab} refused item {itemId} at crafting slot ({craftingCell.X}, {craftingCell.Y}): {reason}");
                    stash.SetLastTab(tab);
                    return new Transfer(from, itemId, null, tab, [], [craftPlaced], [], []);
                }
                reason = $"the {stash.TypeOf(tab)} tab doesn't hold that item";
                return null;
            }
            if (shape.MaxStack > 1 || item.Item.Components.Contains("Stack"))
            {
                if (prefetched is null || prefetchLimits is not { } resolved || tab != prefetchTab
                    || resolved.TabType != stash.TabType(tab) || item.Item.TypeHash != prefetched.Item.TypeHash
                    || item.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack"))
                { reason = "the item or stash changed"; return null; }
                if (stash.AddStacked(tab, item.Item, shapeOf, out reason, resolved) is not { } stacked) return null;
                if (stacked.Left == item.Item.StackSize) { reason = "the tab is full"; return null; }
                var left = stacked.Left == 0 ? null : items.SetStackSize(from, itemId, stacked.Left);
                if (stacked.Left == 0) items.Remove(from, itemId);
                stash.SetLastTab(tab);
                return new Transfer(from, itemId, left, tab, stacked.Changed, stacked.Added, [], []);
            }
            if (stash.CellFor(tab, item.Item, shapeOf) is not { } cell) { reason = "the tab is full"; return null; }
            var removed = items.Remove(from, itemId)!;
            if (stash.Place(tab, cell.X, cell.Y, removed, shapeOf, out reason) is not var (placed, _))
                throw new InvalidOperationException($"stash tab {tab} refused item {itemId} at its free cell: {reason}");   // CellFor said it fits
            stash.SetLastTab(tab);
            return new Transfer(from, itemId, null, tab, [], [placed], [], []);
        });
        why = result is null && reason == "" ? "refused" : reason;
        return result;
    }

    /// <summary>
    /// Lists an item from <paramref name="sourceRow"/> into a shown merchant <paramref name="tab"/> with
    /// <paramref name="note"/> in one transaction (C→S 0x01a2): the source inventory item is never mutated on refusal,
    /// and any unmoved stack remainder keeps its original note.
    /// </summary>
    public static Transfer? ListInMerchantTab(AccountStash stash, PlayerInventories items, int tab, byte sourceRow,
        uint itemId, string? note, Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        string? normalized = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalized is { Length: > 250 }) normalized = normalized[..250];
        string reason = "";
        var prefetched = items.RowOf(itemId) == sourceRow ? items.Items(sourceRow).FirstOrDefault(i => i.Id == itemId) : null;
        AccountStash.StackLimits? prefetchLimits = null;
        if (prefetched is not null && tab >= 0 && tab < stash.Count && shapeOf(prefetched.Item) is { } pfShape
            && (pfShape.MaxStack > 1 || prefetched.Item.Components.Contains("Stack")))
            prefetchLimits = stash.ResolveStackLimits(tab, prefetched.Item, shapeOf);
        var result = Saves.Atomically(() =>
        {
            if (!stash.IsShownTab(tab) || stash.TabType(tab) != StashRules.Trade)
            { reason = "no merchant tab"; return null; }
            if (items.RowOf(itemId) != sourceRow || items.Items(sourceRow).FirstOrDefault(i => i.Id == itemId) is not { } item)
            { reason = "not in the inventory"; return null; }
            if (sourceRow == PlayerInventories.MercenaryTemporary) { reason = "temporary mercenary gear is locked"; return null; }
            if (item.Item.MercenaryLocked) { reason = "locked mercenary gear cannot be removed"; return null; }
            if (shapeOf(item.Item) is not { } shape) { reason = "unknown item type"; return null; }
            if (!stash.Holds(tab, item.Item)) { reason = $"the {stash.TypeOf(tab)} tab doesn't hold that item"; return null; }
            var listed = item.Item with { Note = normalized };
            if (shape.MaxStack > 1 || listed.Components.Contains("Stack"))
            {
                if (prefetched is null || prefetchLimits is not { } resolved
                    || resolved.TabType != stash.TabType(tab) || listed.TypeHash != prefetched.Item.TypeHash
                    || listed.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack"))
                { reason = "the item or stash changed"; return null; }
                if (stash.AddStacked(tab, listed, shapeOf, out reason, resolved) is not { } stacked) return null;
                if (stacked.Left == listed.StackSize) { reason = "the tab is full"; return null; }
                var left = stacked.Left == 0 ? null : items.SetStackSize(sourceRow, itemId, stacked.Left);
                if (stacked.Left == 0) items.Remove(sourceRow, itemId);
                stash.SetLastTab(tab);
                return new Transfer(sourceRow, itemId, left, tab, stacked.Changed, stacked.Added, [], []);
            }
            if (stash.CellFor(tab, listed, shapeOf) is not { } cell) { reason = "the tab is full"; return null; }
            var removed = items.Remove(sourceRow, itemId)!;
            if (stash.Place(tab, cell.X, cell.Y, removed with { Item = listed }, shapeOf, out reason) is not var (placed, _))
                throw new InvalidOperationException($"stash tab {tab} refused item {itemId} at its free cell: {reason}");
            stash.SetLastTab(tab);
            return new Transfer(sourceRow, itemId, null, tab, [], [placed], [], []);
        });
        why = result is null && reason == "" ? "refused" : reason;
        return result;
    }

    /// <summary>
    /// Quick-places the cursor item into a specialty/Unique/Map stash tab (C→S 0x00e2): routes Unique and Map tabs to
    /// their destination child page, merges stackable items onto existing stacks first, or places non-stackables in the
    /// first matching free cell. Null with reason when refused (nothing changes).
    /// </summary>
    public static Transfer? HeldQuickToStash(AccountStash stash, PlayerInventories items, int tab, uint itemId,
        Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        string reason = "";
        var prefetchedHeld = items.Items(Cursor).FirstOrDefault();
        int prefetchDestination = -1;
        AccountStash.StackLimits? prefetchLimits = null;
        if (prefetchedHeld is not null && (itemId == 0 || prefetchedHeld.Id == itemId)
            && tab >= 0 && tab < stash.Count && shapeOf(prefetchedHeld.Item) is { } pfShape)
        {
            prefetchDestination = stash.UniqueDestination(tab, prefetchedHeld.Item);
            if (prefetchDestination >= 0) prefetchDestination = stash.MapDestination(prefetchDestination, prefetchedHeld.Item, shapeOf);
            if (prefetchDestination >= 0 && (pfShape.MaxStack > 1 || prefetchedHeld.Item.Components.Contains("Stack")))
                prefetchLimits = stash.ResolveStackLimits(prefetchDestination, prefetchedHeld.Item, shapeOf);
        }
        var result = Saves.Atomically(() =>
        {
            if (tab < 0 || tab >= stash.Count) { reason = "no such tab"; return null; }
            if (items.Items(Cursor) is not [var held, ..]) { reason = "nothing held"; return null; }
            if (itemId != 0 && held.Id != itemId) { reason = "cursor item mismatch"; return null; }
            if (shapeOf(held.Item) is not { } shape) { reason = "unknown item type"; return null; }
            int destination = stash.UniqueDestination(tab, held.Item);
            if (destination < 0) { reason = "the item has no collection slot"; return null; }
            destination = stash.MapDestination(destination, held.Item, shapeOf);
            if (!stash.Holds(destination, held.Item)) { reason = $"the {stash.TypeOf(destination)} tab doesn't hold that item"; return null; }
            if (shape.MaxStack > 1 || held.Item.Components.Contains("Stack"))
            {
                if (prefetchedHeld is null || prefetchLimits is not { } resolved || destination != prefetchDestination
                    || resolved.TabType != stash.TabType(destination) || held.Id != prefetchedHeld.Id
                    || held.Item.TypeHash != prefetchedHeld.Item.TypeHash
                    || held.Item.Components.Contains("Stack") != prefetchedHeld.Item.Components.Contains("Stack"))
                { reason = "the item or stash changed"; return null; }
                if (stash.AddStacked(destination, held.Item, shapeOf, out reason, resolved) is not { } stacked) return null;
                if (stacked.Left == held.Item.StackSize) { reason = "the tab is full"; return null; }
                var left = stacked.Left == 0 ? null : items.SetStackSize(Cursor, held.Id, stacked.Left);
                if (stacked.Left == 0) items.Remove(Cursor, held.Id);
                stash.SetLastTab(destination);
                return new Transfer(Cursor, held.Id, left, destination, stacked.Changed, stacked.Added, [], []);
            }
            if (stash.CellFor(destination, held.Item, shapeOf) is not { } cell) { reason = "the tab is full"; return null; }
            var removed = items.Remove(Cursor, held.Id)!;
            if (stash.Place(destination, cell.X, cell.Y, removed, shapeOf, out reason) is not var (placed, _))
                throw new InvalidOperationException($"stash tab {destination} refused cursor item {held.Id} at its free cell: {reason}");
            stash.SetLastTab(destination);
            return new Transfer(Cursor, held.Id, null, destination, [], [placed], [], []);
        });
        why = result is null && reason == "" ? "refused" : reason;
        return result;
    }

    /// <summary>Quick-moves a Heist equipment item between carried inventory (main/expanded) and one of the nine Heist NPC
    /// equipment rows (rows 45..53, kind 0x22; C→S 0x00fd and controller C→S 0x002d).</summary>
    public static BenchMove? MoveHeistNpcEquipment(PlayerInventories items, byte slot, uint itemId, bool intoTarget,
        bool fromExpanded, Func<Item, PlayerInventories.Shape?> shapeOf, Func<byte, Item, byte, bool>? canEquip = null) =>
        MoveHeistNpcEquipment(items, slot, itemId, intoTarget, fromExpanded, shapeOf, out _,
            canEquip is null ? null : (row, item, x, _) => canEquip(row, item, x) ? null : "refused");

    /// <summary>Quick-moves a Heist equipment item between carried inventory (main/expanded) and one of the nine Heist NPC
    /// equipment rows (rows 45..53, kind 0x22; C→S 0x00fd and controller C→S 0x002d). Out of a rogue it goes to the first
    /// free cell of main, then of the expanded inventory when <paramref name="expandedAllowed"/> (as Adiyah's contract
    /// slot does). Null when refused: <paramref name="why"/> is the placement guard's objection, <see cref="NoRoom"/> when
    /// no carried inventory has a free cell, or another reason for the log.</summary>
    public static BenchMove? MoveHeistNpcEquipment(PlayerInventories items, byte slot, uint itemId, bool intoTarget,
        bool fromExpanded, Func<Item, PlayerInventories.Shape?> shapeOf, out string why,
        Func<byte, Item, byte, byte, string?>? refusal = null, bool expandedAllowed = false,
        Func<byte, bool>? sourceHeld = null)
    {
        string reason = "refused";
        var result = Saves.Atomically<BenchMove?>(() =>
        {
            if (slot >= PlayerInventories.HeistNpcEquipmentCount) { reason = "no such rogue"; return null; }
            if (items.Items(Cursor).Count != 0) { reason = "cursor is occupied"; return null; }
            if (items.IsOffered(itemId)) { reason = "item is offered"; return null; }
            if (fromExpanded && !expandedAllowed) { reason = "expanded inventory not granted"; return null; }
            byte targetRow = (byte)(PlayerInventories.HeistNpcEquipmentFirst + slot);
            byte from;
            if (intoTarget)
            {
                byte preferred = fromExpanded ? PlayerInventories.ExpandedInventory : Main;
                if (items.Items(preferred).Any(i => i.Id == itemId)) from = preferred;
                else if (items.RowOf(itemId) is byte src && (src == Main || (src == PlayerInventories.ExpandedInventory && expandedAllowed))) from = src;
                else { reason = "the item is not carried"; return null; }
            }
            else from = targetRow;
            if (sourceHeld?.Invoke(from) == true) { reason = "inventory is held"; return null; }
            if (items.Items(from).FirstOrDefault(i => i.Id == itemId) is not { } item) { reason = "no such item"; return null; }
            if (item.Item.Stolen || item.Item.Reservation is not null) { reason = "item is reserved"; return null; }
            if (shapeOf(item.Item) is not { } shape) { reason = "unknown item type"; return null; }
            if (intoTarget)
            {
                byte? slotX = shape.Class switch
                {
                    "HeistEquipmentTool" => 0,
                    "HeistEquipmentWeapon" => 2,
                    "HeistEquipmentUtility" => 4,
                    "HeistEquipmentReward" => 6,
                    _ => null,
                };
                if (slotX is not byte x) { reason = "not Rogue Equipment"; return null; }
                if (refusal?.Invoke(targetRow, item.Item, x, 0) is { } objection) { reason = objection; return null; }
                bool occupied = items.Items(targetRow).Any(i => shapeOf(i.Item) is { } s && i.X < x + shape.Width && x < i.X + s.Width && i.Y < shape.Height);
                if (occupied) { reason = "the rogue's slot is taken"; return null; }
                if (items.Remove(from, itemId) is not { } taken) return null;
                return new(from, targetRow, items.Put(targetRow, taken with { X = x, Y = 0 }));
            }
            byte to = Main;
            var cell = items.FreeCell(to, shape.Width, shape.Height, shapeOf);
            if (cell is null && expandedAllowed)
            {
                to = PlayerInventories.ExpandedInventory;
                cell = items.FreeCell(to, shape.Width, shape.Height, shapeOf);
            }
            if (cell is not { } free) { reason = NoRoom; return null; }
            if (refusal?.Invoke(to, item.Item, free.X, free.Y) is { } outObjection) { reason = outObjection; return null; }
            if (items.Remove(from, itemId) is not { } outItem) return null;
            return new(from, to, items.Put(to, outItem with { X = free.X, Y = free.Y }));
        });
        why = reason;
        return result;
    }

    /// <summary><see cref="MoveHeistNpcEquipment"/>'s reason when no carried inventory has room for the item.</summary>
    public const string NoRoom = "no room in the inventory";

    /// <summary>Result of a mercenary Ctrl+click quick-move (C→S 0x010c): <see cref="Placed"/> moved from
    /// <see cref="From"/> to <see cref="To"/>, and if an unlocked slot item was swapped out it moved to <see cref="SwappedToRow"/>
    /// as <see cref="SwappedOut"/>. If a locked rolled item was replaced in-place, it was discarded and its id is <see cref="DestroyedId"/>.</summary>
    public sealed record MercenaryMove(byte From, byte To, InventoryItem Placed, InventoryItem? SwappedOut = null,
        byte SwappedToRow = 0, uint? DestroyedId = null);

    /// <summary>Quick-moves an equipment item between carried inventory (main/expanded) and a permanent mercenary row
    /// (rows 95..97, C→S 0x010c). <paramref name="target"/> accepts either roster key 0..3 or <c>Inventories._row</c>
    /// 95..97/107.</summary>
    public static MercenaryMove? MoveMercenaryEquipment(PlayerInventories items, byte target, uint itemId,
        bool toMercenary, bool fromExpanded, bool expandedAllowed, Func<Item, PlayerInventories.Shape?> shapeOf,
        Func<byte, Item, bool>? canEquip = null) => Saves.Atomically<MercenaryMove?>(() =>
    {
        if (PlayerInventories.MercenaryRowForTarget(target) is not byte mercRow
            || !PlayerInventories.IsPermanentMercenaryRow(mercRow)) return null;
        if (toMercenary)
        {
            return items.QuickMoveToMercenary(mercRow, itemId, fromExpanded, expandedAllowed, shapeOf, canEquip)
                is var (fromRow, placed, swapped, swappedToRow, destroyedId)
                ? new MercenaryMove(fromRow, mercRow, placed, swapped, swappedToRow, destroyedId)
                : null;
        }
        return items.QuickMoveFromMercenary(mercRow, itemId, expandedAllowed, shapeOf) is var (toRow, moved)
            ? new MercenaryMove(mercRow, toRow, moved)
            : null;
    });

    /// <summary>A price paid: what it took from the main inventory's stacks and from the stash's (either may be null).</summary>
    public sealed record Price(PlayerInventories.Payment? Inventory, AccountStash.Payment? Stash);

    public sealed record VendorPurchase(IReadOnlyList<Price> Payments, IReadOnlyList<InventoryItem> Bought,
        PlayerInventories.Placement? Equipped = null, PlayerInventories.Placement? Placed = null);

    public sealed record VendorSocketPurchase(IReadOnlyList<Price> Payments, InventoryItem Host, InventoryItem? Displaced);

    public static VendorPurchase? PurchaseVendor(PlayerInventories items, AccountStash? stash, AccountStash gold,
        Item offer, ItemCatalog catalog, Func<Item, PlayerInventories.Shape?> shapeOf, Func<bool> consume,
        byte? destination = null, byte x = 0, byte y = 0, bool expandedAllowed = false, bool ring3Allowed = false, bool resourcePayment = false)
    {
        var bought = offer with { Price = [] };
        var buyLimits = PlayerInventories.ResolveStackLimits(bought, shapeOf);
        return Saves.Atomically<VendorPurchase?>(() =>
        {
        if (resourcePayment != (offer.Price.Count == 0) || offer.Price.Any(p => p.Amount == 0)) return null;
        byte row = destination ?? Main;
        bool equipment = row is >= 1 and <= 11 or 14 or 15 || (row == PlayerInventories.Ring3 && ring3Allowed);
        bool expanded = row == PlayerInventories.ExpandedInventory;
        if (row != Main && row != Cursor && !equipment && !(expanded && expandedAllowed)) return null;
        if (destination is null)
        {
            if (!items.Fits(Main, bought, shapeOf, buyLimits)) return null;
        }
        else if (row == Cursor)
        {
            if (items.Items(Cursor).Count != 0) return null;
        }
        else
        {
            if (items.PreviewPurchase(row, x, y, bought, shapeOf, buyLimits, expandedAllowed, allowDisplace: equipment) is null) return null;
        }
        var costs = offer.Price.GroupBy(p => p.TypeHash).Select(g => (Currency:g.Key, Amount:g.Sum(p => (long)p.Amount))).ToArray();
        foreach (var (currency, amount) in costs)
        {
            if (amount <= 0 || amount > int.MaxValue || catalog.ByHash(currency) is not { } type) return null;
            if (type.Class == ItemDrops.GoldClass ? gold.Gold < amount
                : (long)items.Count(Main,currency) + (stash?.CountOf(currency) ?? 0) < amount) return null;
        }
        if (!consume()) return null;
        var payments = new List<Price>();
        foreach (var (currency, amount) in costs)
            if (catalog.ByHash(currency)!.Class == ItemDrops.GoldClass)
            {
                if (gold.TrySpendGold(amount) is null) throw new InvalidOperationException("Vendor gold changed during purchase");
            }
            else payments.Add(Pay(items,stash,currency,(int)amount)
                ?? throw new InvalidOperationException("Vendor payment changed during purchase"));
        if (destination is null)
        {
            var into = items.AddStacked(Main,bought,shapeOf, buyLimits);
            if (into.Left != 0) throw new InvalidOperationException("Vendor item no longer fits after payment");
            return new(payments,[.. into.Changed, .. into.Added]);
        }
        if (row == Cursor) return new(payments, [items.Add(Cursor, 0, 0, bought)]);
        var placed = items.PlaceIncoming(row, x, y, bought, shapeOf, out var why, buyLimits, expandedAllowed, allowDisplace: equipment)
            ?? throw new InvalidOperationException($"Vendor placement changed during purchase: {why}");
        return new(payments, [placed.Placed], equipment ? placed : null, placed);
        });
    }

    /// <summary>Buys a vendor item and sockets it directly into <paramref name="targetItemId"/>'s <paramref name="socket"/>
    /// (<c>C→S 0x0089</c>) in one transaction, moving any displaced gem onto the empty cursor.</summary>
    public static VendorSocketPurchase? PurchaseAndSocketVendor(PlayerInventories items, AccountStash? stash, AccountStash gold,
        Item offer, ItemCatalog catalog, byte targetRow, uint targetItemId, int socket,
        Func<Item, PlayerInventories.Shape?> shapeOf, Func<bool> consume, out string why)
    {
        string reason = "";
        var result = Saves.Atomically<VendorSocketPurchase?>(() =>
        {
            if (offer.Price.Count == 0 || offer.Price.Any(p => p.Amount == 0)) { reason = "invalid price"; return null; }
            var bought = offer with { Price = [] };
            if (items.PreviewSocketItem(targetRow, targetItemId, socket, bought, shapeOf, out reason) is null) return null;
            var costs = offer.Price.GroupBy(p => p.TypeHash).Select(g => (Currency: g.Key, Amount: g.Sum(p => (long)p.Amount))).ToArray();
            foreach (var (currency, amount) in costs)
            {
                if (amount <= 0 || amount > int.MaxValue || catalog.ByHash(currency) is not { } type) { reason = "invalid price"; return null; }
                if (type.Class == ItemDrops.GoldClass ? gold.Gold < amount
                    : (long)items.Count(Main, currency) + (stash?.CountOf(currency) ?? 0) < amount) { reason = "insufficient currency"; return null; }
            }
            if (!consume()) { reason = "out of stock"; return null; }
            var payments = new List<Price>();
            foreach (var (currency, amount) in costs)
                if (catalog.ByHash(currency)!.Class == ItemDrops.GoldClass)
                {
                    if (gold.TrySpendGold(amount) is null) throw new InvalidOperationException("Vendor gold changed during purchase");
                }
                else payments.Add(Pay(items, stash, currency, (int)amount)
                    ?? throw new InvalidOperationException("Vendor payment changed during purchase"));
            if (items.SocketItem(targetRow, targetItemId, socket, bought, shapeOf, items.NewItemId, out reason) is not var (host, displaced))
                throw new InvalidOperationException($"Vendor socket placement changed during purchase: {reason}");
            return new(payments, host, displaced);
        });
        why = reason;
        return result;
    }

    public sealed record BenchResult(InventoryItem Changed, IReadOnlyList<Price> Payments);

    /// <summary>Where a bench Ctrl + click (C→S 0xe9) moved an item: out of <see cref="From"/>, now <see cref="Placed"/> in
    /// <see cref="To"/>, keeping its id.</summary>
    public sealed record BenchMove(byte From, byte To, InventoryItem Placed);

    /// <summary>
    /// Ctrl + click with the crafting bench open: an item from main or expanded inventory onto the empty bench slot, or
    /// the bench's item into the main (or expanded, when granted) inventory's first free cell. Null (nothing changes)
    /// when the item is not there, the slot is taken or the inventory has no room.
    /// </summary>
    public static BenchMove? MoveToBench(PlayerInventories items, uint itemId, bool intoBench,
        Func<Item, PlayerInventories.Shape?> shapeOf, bool fromExpanded = false, bool expandedAllowed = false) => Saves.Atomically<BenchMove?>(() =>
    {
        byte from;
        if (intoBench)
        {
            byte preferred = fromExpanded ? PlayerInventories.ExpandedInventory : Main;
            if (items.Items(preferred).Any(i => i.Id == itemId)) from = preferred;
            else if (items.RowOf(itemId) is byte src && src is Main or PlayerInventories.ExpandedInventory) from = src;
            else return null;
        }
        else from = PlayerInventories.CraftingBench;
        byte to = intoBench ? PlayerInventories.CraftingBench : Main;
        if (items.Items(from).FirstOrDefault(i => i.Id == itemId) is not { } item || shapeOf(item.Item) is not { } shape) return null;
        if (intoBench && (item.Item.Components.Contains("Quest") || shape.Class == "QuestItem")) return null;
        (byte X, byte Y)? cell;
        if (intoBench) cell = items.Items(to).Count == 0 ? ((byte)0, (byte)0) : null;
        else
        {
            cell = items.FreeCell(to, shape.Width, shape.Height, shapeOf);
            if (cell is null && expandedAllowed)
            {
                to = PlayerInventories.ExpandedInventory;
                cell = items.FreeCell(to, shape.Width, shape.Height, shapeOf);
            }
        }
        if (cell is null || items.Remove(from, itemId) is not { } taken) return null;
        return new(from, to, items.Put(to, taken with { X = cell.Value.X, Y = cell.Value.Y }));
    });

    /// <summary>Ctrl + click between main/expanded inventory and a single-item crafting slot (e.g. HarvestCraftingItem).</summary>
    public static BenchMove? MoveToSlot(PlayerInventories items, byte slotRow, uint itemId, bool intoSlot,
        Func<Item, PlayerInventories.Shape?> shapeOf) => Saves.Atomically<BenchMove?>(() =>
    {
        byte from;
        if (intoSlot)
        {
            if (items.RowOf(itemId) is not byte src
                || src is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return null;
            from = src;
        }
        else from = slotRow;
        byte to = intoSlot ? slotRow : Main;
        if (items.Items(from).FirstOrDefault(i => i.Id == itemId) is not { } item || shapeOf(item.Item) is not { } shape) return null;
        if (intoSlot && (item.Item.Components.Contains("Quest") || shape.Class == "QuestItem")) return null;
        var cell = intoSlot ? (items.Items(to).Count == 0 ? ((byte)0, (byte)0) : null)
            : items.FreeCell(to, shape.Width, shape.Height, shapeOf);
        if (cell is null || items.Remove(from, itemId) is not { } taken) return null;
        return new(from, to, items.Put(to, taken with { X = cell.Value.X, Y = cell.Value.Y }));
    });

    /// <summary>Moves one item from a stash tab into an empty single-item crafting slot (e.g. HarvestCraftingItem).
    /// Rejects oversized stacks (e.g. 5,000/50,000 currency tab stacks) and quest items.</summary>
    public static InventoryItem? StashToSlot(AccountStash stash, PlayerInventories items, int tab, byte slotRow, uint itemId,
        Func<Item, PlayerInventories.Shape?> shapeOf) =>
        Saves.Atomically<InventoryItem?>(() =>
    {
        if (tab < 0 || tab >= stash.Count || items.Items(slotRow).Count > 0) return null;
        if (stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId) is not { } inTab
            || shapeOf(inTab.Item) is not { } shape) return null;
        if (inTab.Item.StackSize > Math.Max((ushort)1, shape.MaxStack)
            || inTab.Item.Components.Contains("Quest") || shape.Class == "QuestItem") return null;
        if (stash.Take(tab, itemId) is not { } taken) return null;
        stash.SetLastTab(tab);
        return items.Put(slotRow, taken with { X = 0, Y = 0 });
    });

    /// <summary>
    /// Ctrl + click with the map device open (C→S 0xe8): a map/fragment from the main inventory into Map1's first free
    /// cell, or a device item back into the inventory. Null when the item is missing, the class is refused, or there is
    /// no room. The item's current inventory wins if the packet's direction flag disagrees.
    /// </summary>
    public static BenchMove? MoveToMapDevice(PlayerInventories items, uint itemId,
        Func<Item, PlayerInventories.Shape?> shapeOf, Player? player = null) => Saves.Atomically<BenchMove?>(() =>
    {
        byte main = Main, device = PlayerInventories.MapDevice;
        byte from;
        InventoryItem item;
        if (items.Items(main).FirstOrDefault(i => i.Id == itemId) is { } inMain) { from = main; item = inMain; }
        else if (items.Items(device).FirstOrDefault(i => i.Id == itemId) is { } inDevice) { from = device; item = inDevice; }
        else return null;
        byte to = from == main ? device : main;
        if (shapeOf(item.Item) is not { } shape) return null;
        if (to == device && !MapDevice.AcceptsItem(item.Item.TypeHash, shape.Class, player)) return null;
        (byte X, byte Y)? cell = null;
        bool scarab = to == device && MapDevice.IsScarab(item.Item.TypeHash);
        if (to == device && player is not null)
        {
            int limit = player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked6thMapDeviceSlot) ? 6
                : player.Character.LeagueQuestFlags.Contains(Quests.League.Unlocked5thMapDeviceSlot) ? 5
                : 4;
            var current = items.Items(device);
            if (current.Count >= limit) return null;
            (byte X, byte Y)[] allowed = limit switch
            {
                6 => [(0, 0), (1, 0), (0, 1), (1, 1), (2, 0), (2, 1)],
                5 => [(0, 0), (1, 0), (0, 1), (1, 1), (2, 0)],
                _ => [(0, 0), (1, 0), (0, 1), (1, 1)],
            };
            // A scarab skips the top (waystone) slot.
            foreach (var c in allowed)
                if (!(scarab && c.X == MapDevice.TopSlotX && c.Y == MapDevice.TopSlotY)
                    && !current.Any(e => e.X == c.X && e.Y == c.Y))
                {
                    cell = c;
                    break;
                }
        }
        else
            cell = scarab
                ? FreeCellBelowTopSlot(items, device, shape, shapeOf)
                : items.FreeCell(to, shape.Width, shape.Height, shapeOf);
        if (cell is not { } targetCell || items.Remove(from, itemId) is not { } taken) return null;
        return new(from, to, items.Put(to, taken with { X = targetCell.X, Y = targetCell.Y }));
    });

    // A scarab's first free Map1 cell other than the top (waystone) slot, in FreeCell's column-major order.
    static (byte X, byte Y)? FreeCellBelowTopSlot(PlayerInventories items, byte device,
        PlayerInventories.Shape shape, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        var grid = InstanceInventories.PlayerDefaults[device];
        var inside = items.Items(device);
        for (int x = 0; x + shape.Width <= grid.Width; x++)
            for (int y = 0; y + shape.Height <= grid.Height; y++)
            {
                if (x <= MapDevice.TopSlotX && MapDevice.TopSlotX < x + shape.Width
                    && y <= MapDevice.TopSlotY && MapDevice.TopSlotY < y + shape.Height) continue;
                if (!inside.Any(i => shapeOf(i.Item) is { } s && i.X < x + shape.Width && x < i.X + s.Width
                    && i.Y < y + shape.Height && y < i.Y + s.Height))
                    return ((byte)x, (byte)y);
            }
        return null;
    }

    /// <summary>
    /// C→S 0xf6: a Voidstone between the main inventory (or the cursor) and AtlasUpgrades1 (row 39, 4×1).
    /// Into the Atlas it sits at <paramref name="slot"/>; back out it takes the first free inventory cell.
    /// Null when the item is missing, the slot is taken, or there is no room.
    /// </summary>
    public static BenchMove? MoveToAtlasUpgrade(PlayerInventories items, uint itemId, byte slot,
        Func<Item, PlayerInventories.Shape?> shapeOf) => Saves.Atomically<BenchMove?>(() =>
    {
        byte main = Main, atlas = PlayerInventories.AtlasUpgrades, cursor = Cursor;
        byte from;
        InventoryItem item;
        if (items.Items(main).FirstOrDefault(i => i.Id == itemId) is { } inMain) { from = main; item = inMain; }
        else if (items.Items(atlas).FirstOrDefault(i => i.Id == itemId) is { } inAtlas) { from = atlas; item = inAtlas; }
        else if (items.Items(cursor).FirstOrDefault(i => i.Id == itemId) is { } held) { from = cursor; item = held; }
        else return null;
        byte to = from == atlas ? main : atlas;
        if (shapeOf(item.Item) is not { } shape) return null;
        (byte X, byte Y)? cell = to == atlas
            ? (slot > 3 || items.Items(to).Any(i => i.X == slot) ? null : ((byte)slot, (byte)0))
            : items.FreeCell(to, shape.Width, shape.Height, shapeOf);
        if (cell is null || items.Remove(from, itemId) is not { } taken) return null;
        return new(from, to, items.Put(to, taken with { X = cell.Value.X, Y = cell.Value.Y }));
    });

    /// <summary>All currencies and the crafted item commit together, including multi-currency flask crafts.</summary>
    public static BenchResult? CraftAtBench(PlayerInventories items, AccountStash stash, BenchCrafting bench,
        int recipe, Random random) => CraftAtBench(items, stash, bench, recipe, random, chanceUnique: null);

    /// <summary>All currencies and the crafted item commit together, with an optional chance-to-unique hook for bench Action 7.</summary>
    public static BenchResult? CraftAtBench(PlayerInventories items, AccountStash stash, BenchCrafting bench,
        int recipe, Random random, Func<Item, Random, Item?>? chanceUnique) => Saves.Atomically<BenchResult?>(() =>
    {
        var targets = items.Items(PlayerInventories.CraftingBench);
        if (targets.Count != 1 || MemoryStrands.Bench(bench, recipe, targets[0].Item, random, chanceUnique) is not { } craft) return null;
        foreach (var (currency, amount) in craft.Costs)
            if (amount < 0 || (long)items.Count(Main, currency) + stash.CountOf(currency) < amount) return null;
        var payments = new List<Price>();
        foreach (var (currency, amount) in craft.Costs)
            if (amount > 0) payments.Add(Pay(items, stash, currency, amount)
                ?? throw new InvalidOperationException("Bench payment changed after validation"));
        var changed = items.Change(PlayerInventories.CraftingBench, targets[0].Id, _ => craft.Item)
            ?? throw new InvalidOperationException("Bench item disappeared after payment");
        return new(changed, payments);
    });

    public sealed record SlotCraft(InventoryItem Changed, IReadOnlyList<Price> Payments);

    /// <summary>The one item in a slot row and every cost commit together.</summary>
    public static SlotCraft? CraftInSlot(PlayerInventories items, AccountStash stash, byte row,
        Func<Item, CraftResult?> craftIt) => Saves.Atomically<SlotCraft?>(() =>
    {
        var targets = items.Items(row);
        if (targets.Count != 1 || craftIt(targets[0].Item) is not { } craft) return null;
        var totals = new Dictionary<uint, long>();
        foreach (var (currency, amount) in craft.Costs)
        {
            if (amount < 0) return null;
            if (amount == 0) continue;
            long sum = totals.GetValueOrDefault(currency) + amount;
            if (sum > int.MaxValue) return null;
            totals[currency] = sum;
        }
        foreach (var (currency, amount) in totals)
            if ((long)items.Count(Main, currency) + stash.CountOf(currency) < amount) return null;
        var payments = new List<Price>();
        foreach (var (currency, amount) in totals)
            payments.Add(Pay(items, stash, currency, (int)amount)
                ?? throw new InvalidOperationException("Craft payment changed after validation"));
        var changed = items.Change(row, targets[0].Id, _ => craft.Item)
            ?? throw new InvalidOperationException("Crafted item disappeared after payment");
        return new(changed, payments);
    });

    /// <summary>
    /// Pays <paramref name="amount"/> of a currency type: from the main inventory's stacks first, the rest from the stash's
    /// (any tab), as a vendor takes it. Null (nothing changes) when the two together hold fewer. Call it inside a
    /// transaction with what the price buys.
    /// </summary>
    static Price? Pay(PlayerInventories items, AccountStash? stash, uint currency, int amount)
    {
        int inInventory = items.Count(Main, currency), inStash = stash?.CountOf(currency) ?? 0;
        if (inInventory + inStash < amount) return null;
        int fromInventory = Math.Min(amount, inInventory);
        var paid = fromInventory > 0 ? items.Pay(Main, currency, fromInventory) : null;
        var fromStash = amount > fromInventory ? stash!.Pay(currency, amount - fromInventory) : null;
        return new Price(paid, fromStash);
    }

    /// <summary>A currency (<see cref="Pay"/>), gold and what they buy, together. Null (nothing changes) when the player holds too little.</summary>
    public static Price? PayCurrency(PlayerInventories items, AccountStash stash, uint currency, int amount, uint gold, Func<bool> commit) =>
        Saves.Atomically<Price?>(() =>
        {
            if (amount <= 0 || stash.Gold < gold || (long)items.Count(Main, currency) + stash.CountOf(currency) < amount) return null;
            var paid = Pay(items, stash, currency, amount) ?? throw new InvalidOperationException("Currency payment changed after validation");
            if (gold > 0 && stash.TrySpendGold(gold) is null) throw new InvalidOperationException("Gold changed after validation");
            if (!commit()) throw new InvalidOperationException("What the payment buys could not be saved");
            return paid;
        });

    /// <summary>As much of a stackable item as fits into the main inventory, and the record of how much, together.</summary>
    public static (int Placed, IReadOnlyList<PlayerInventories.Stacking> Stacks) ReceiveCurrency(PlayerInventories items, Item item, int amount,
        Func<Item, PlayerInventories.Shape?> shapeOf, Func<int, bool> commit) =>
        ReceiveCurrency(items, item, amount, shapeOf, commit, PlayerInventories.ResolveStackLimits(item, shapeOf));

    /// <summary>As <see cref="ReceiveCurrency(PlayerInventories, Item, int, Func{Item, PlayerInventories.Shape?}, Func{int, bool})"/>
    /// with stack limits resolved once by the caller before any transaction (for example a claim limited to one stack).</summary>
    public static (int Placed, IReadOnlyList<PlayerInventories.Stacking> Stacks) ReceiveCurrency(PlayerInventories items, Item item, int amount,
        Func<Item, PlayerInventories.Shape?> shapeOf, Func<int, bool> commit, (int Limit, int FullLimit)? limits)
    {
        var resolved = limits ?? PlayerInventories.ResolveStackLimits(item, shapeOf);
        return Saves.Atomically(() =>
        {
            var stacks = new List<PlayerInventories.Stacking>();
            int placed = 0;
            while (placed < amount)
            {
                int chunk = Math.Min(amount - placed, ushort.MaxValue);
                var into = items.AddStacked(Main, item with { StackSize = (ushort)chunk }, shapeOf, resolved);
                if (into.Any) stacks.Add(into);
                placed += chunk - into.Left;
                if (into.Left > 0) break;
            }
            if (placed > 0 && !commit(placed)) throw new InvalidOperationException("What was received could not be recorded");
            return (placed, (IReadOnlyList<PlayerInventories.Stacking>)stacks);
        });
    }

    /// <summary>
    /// Ctrl + click on a shop item (C→S 0x8a): the price (or nothing, when free) paid (<see cref="Pay"/>: the inventory, then
    /// the stash) and the item into the main inventory (a stack onto stacks of its type, then free cells), together. Null
    /// with the reason (nothing changes) when there is no room or the price can't be paid.
    /// </summary>
    public static (Price? Paid, PlayerInventories.Stacking Into)? BuyToInventory(PlayerInventories items, AccountStash? stash, Item item,
        (uint Currency, int Amount)? price, Func<Item, PlayerInventories.Shape?> shapeOf, out string why)
    {
        // Checked before anything is paid: the room as the inventory is now (paying first could free a cell, never take one).
        var itemLimits = PlayerInventories.ResolveStackLimits(item, shapeOf);
        if (!items.Fits(Main, item, shapeOf, itemLimits)) { why = "no room in the inventory"; return null; }
        string reason = "";
        var result = Saves.Atomically<(Price?, PlayerInventories.Stacking)?>(() =>
        {
            Price? paid = null;
            if (price is var (currency, amount) && (paid = Pay(items, stash, currency, amount)) is null) { reason = "not enough to pay"; return null; }
            var into = items.AddStacked(Main, item, shapeOf, itemLimits);
            if (into.Left > 0) throw new InvalidOperationException("a bought item that fit before the payment didn't after it");
            return (paid, into);
        });
        why = reason;
        return result;
    }

    /// <summary>What <see cref="HeldToStash"/> did. <see cref="Merged"/>: the held stack went onto <see cref="InTab"/>
    /// (same id, larger). <see cref="One"/>: one of the held stack went into an empty cell as <see cref="InTab"/>.
    /// Otherwise the held item is <see cref="InTab"/> and <see cref="Displaced"/> (the one it was dropped on) is held now.
    /// <see cref="Held"/> is what the cursor holds after (null: nothing); <see cref="StashPlacement.Tab"/> is the
    /// destination tab, including a map's hidden child page.</summary>
    public sealed record StashPlacement(InventoryItem InTab, InventoryItem HeldBefore, InventoryItem? Held, InventoryItem? Displaced,
        bool Merged, bool One, int Tab);

    /// <summary>
    /// The held item into a stash tab at (x, y) (C→S 0x2a): onto a stack of its type with room (with <paramref name="one"/>,
    /// one of it), else with <paramref name="one"/> one of the held stack into an empty cell, else the whole item, swapping
    /// the one item it was dropped on onto the cursor. Null with the reason (nothing changes).
    /// </summary>
    public sealed record HeldToStashPrefetch(InventoryItem Held, PlayerInventories.Shape? Shape, int Destination,
        AccountStash.StackLimits? Limits)
    {
        /// <summary>Cursor stack limit for the single item expected to be displaced when ItemStackLimit is active on a
        /// grid tab.</summary>
        public AccountStash.DisplacedStackLimit? DisplacedLimit { get; init; }
    }

    /// <summary>Resolves the held cursor item's destination and stack-limit subscribers outside any transaction; pass the
    /// result to <see cref="HeldToStash(AccountStash, PlayerInventories, int, int, int, bool, Func{Item, PlayerInventories.Shape?}, out string, HeldToStashPrefetch?)"/>
    /// when the caller's own transaction is already open. Forwards <c>x: -1, y: -1</c> (leaving
    /// <c>DisplacedLimit</c> null), so when <c>GameEvents.ItemStackLimit.Any</c> is true on a grid tab, passing this
    /// prefetch to <c>HeldToStash</c> always fails closed on non-merge swaps onto any stack larger than 1.</summary>
    public static HeldToStashPrefetch? PrefetchHeldToStash(AccountStash stash, PlayerInventories items, int tab,
        Func<Item, PlayerInventories.Shape?> shapeOf) =>
        PrefetchHeldToStash(stash, items, tab, -1, -1, shapeOf);

    /// <summary>As the 4-argument <c>PrefetchHeldToStash</c> overload, also resolving the cursor stack limit of the
    /// single item expected to be displaced at (<paramref name="x"/>, <paramref name="y"/>) outside any
    /// transaction.</summary>
    public static HeldToStashPrefetch? PrefetchHeldToStash(AccountStash stash, PlayerInventories items, int tab,
        int x, int y, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        var held = items.Items(Cursor).FirstOrDefault();
        if (held is null) return null;
        var shape = shapeOf(held.Item);
        int destination = -1;
        AccountStash.StackLimits? limits = null;
        AccountStash.DisplacedStackLimit? displacedLimit = null;
        if (shape is not null && tab >= 0 && tab < stash.Count)
        {
            destination = stash.UniqueDestination(tab, held.Item);
            if (destination >= 0) destination = stash.MapDestination(destination, held.Item, shapeOf);
            if (destination >= 0)
            {
                limits = stash.ResolveStackLimits(destination, held.Item, shapeOf);
                if (destination == tab && x >= 0 && y >= 0)
                    displacedLimit = stash.ResolveDisplacedStackLimit(destination, x, y, held.Item, shapeOf);
            }
        }
        return new(held, shape, destination, limits) { DisplacedLimit = displacedLimit };
    }

    public static StashPlacement? HeldToStash(AccountStash stash, PlayerInventories items, int tab, int x, int y, bool one,
        Func<Item, PlayerInventories.Shape?> shapeOf, out string why) =>
        HeldToStash(stash, items, tab, x, y, one, shapeOf, out why,
            PrefetchHeldToStash(stash, items, tab, x, y, shapeOf));

    /// <summary>As <see cref="HeldToStash(AccountStash, PlayerInventories, int, int, int, bool, Func{Item, PlayerInventories.Shape?}, out string)"/>
    /// with the cursor item's destination and stack limits prefetched before any transaction.</summary>
    public static StashPlacement? HeldToStash(AccountStash stash, PlayerInventories items, int tab, int x, int y, bool one,
        Func<Item, PlayerInventories.Shape?> shapeOf, out string why, HeldToStashPrefetch? prefetch)
    {
        string reason = "";
        var prefHeld = prefetch?.Held;
        var prefShape = prefetch?.Shape;
        int prefDestination = prefetch?.Destination ?? -1;
        AccountStash.StackLimits? prefLimits = prefetch?.Limits;
        var result = Saves.Atomically(() =>
        {
            if (items.Items(Cursor) is not [var held, ..]) { reason = "nothing held"; return null; }
            if (held.Item.Reservation is not null || items.IsOffered(held.Id))
            { reason = "held item is reserved or offered"; return null; }
            // A map held over the map tab goes to its page, the same routing the inventory path uses (#382/#605).
            int destination = stash.UniqueDestination(tab, held.Item);
            if (destination < 0) { reason = "the item has no collection slot"; return null; }
            destination = stash.MapDestination(destination, held.Item, shapeOf);
            if (destination != tab)
            {
                if (stash.CellFor(destination, held.Item, shapeOf) is not { } cell)
                { reason = "the tab is full"; return null; }
                (x, y) = (cell.X, cell.Y);
            }
            tab = destination;
            one &= held.Item.StackSize > 1;
            if (prefHeld is null || held.Id != prefHeld.Id || held.Item.TypeHash != prefHeld.Item.TypeHash
                || held.Item.Components.Contains("Stack") != prefHeld.Item.Components.Contains("Stack"))
            { reason = "the item or stash changed"; return null; }
            if (prefShape is not null && (prefLimits is not { } resolved || tab != prefDestination
                || resolved.TabType != stash.TabType(tab)))
            { reason = "the item or stash changed"; return null; }
            if (prefShape is not null)
            {
                var merged = stash.Merge(tab, x, y, held, shapeOf, one ? 1 : int.MaxValue, prefLimits!.Value,
                    out bool tabChanged);
                if (tabChanged) { reason = "the item or stash changed"; return null; }
                if (merged is var (stack, moved))
                    return new StashPlacement(stack, held,
                        items.SetStackSize(Cursor, held.Id, held.Item.StackSize - moved),
                        null, Merged: true, One: one, Tab: tab);
            }
            if (one)
            {
                // Into an empty place only (a slotted tab: its slot), so nothing is swapped out.
                if (!stash.IsFree(tab, x, y, held.Item, shapeOf)) { reason = "something in the way, or the tab doesn't hold it"; return null; }
                var single = new InventoryItem(items.NewItemId(), 0, 0, held.Item with { StackSize = 1 });
                if (stash.Place(tab, x, y, single, shapeOf, out reason) is not (var put, null)) throw new InvalidOperationException($"stash tab {tab}: one item into a free place refused: {reason}");
                return new StashPlacement(put, held, items.SetStackSize(Cursor, held.Id, held.Item.StackSize - 1), null, Merged: false, One: true, Tab: tab);
            }
            // Enforce the cursor stack limit inside Place under the stash lock using CellIn/InTheWay.
            if (stash.Place(tab, x, y, held, shapeOf, out reason, enforceCursorLimit: true,
                prefetch?.DisplacedLimit) is not var (placed, displaced))
                return null;
            stash.SetLastTab(tab);
            if (!ReferenceEquals(items.Remove(Cursor, held.Id), held))
                throw new InvalidOperationException("Stash placement lost the held item during the move.");
            if (displaced is not null) items.Put(Cursor, displaced);
            return new StashPlacement(placed, held, displaced, displaced, Merged: false, One: false, Tab: tab);
        });
        why = reason;
        return result;
    }

    /// <summary>Splits <paramref name="amount"/> off a stash tab's stack onto the empty cursor (C→S 0x7c), as a new
    /// character item, at most the item's max stack (a currency slot holds more). Returns the tab's stack as it is now and
    /// the held part, or null (nothing changes).</summary>
    public static (InventoryItem? Left, InventoryItem Part)? SplitFromStash(AccountStash stash, PlayerInventories items, int tab, uint itemId, int amount,
        Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        if (tab < 0 || tab >= stash.Count || stash.TabType(tab) is not byte prefetchType) return null;
        var prefetched = stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId);
        if (prefetched is null || shapeOf(prefetched.Item) is not { } prefetchShape) return null;
        int prefetchLimit = stash.StackLimit(tab, prefetched.Item, prefetchShape);
        return Saves.Atomically<(InventoryItem?, InventoryItem)?>(() =>
        {
            if (items.Items(Cursor).Count > 0 || tab < 0 || tab >= stash.Count || amount < 1
                || stash.TabType(tab) != prefetchType
                || stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId) is not { } source
                || source.Item.TypeHash != prefetched.Item.TypeHash
                || source.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack")
                || shapeOf(source.Item) is not { } shape) return null;
            amount = Math.Min(amount, prefetchLimit);
            // The whole stack: a plain click on a special tab's item sends it this way (a currency slot, live 2026-10-20). It
            // goes onto the cursor as it is, keeping its id; a bigger slot gives a full stack and keeps the rest.
            if (amount >= source.Item.StackSize)
                return stash.Take(tab, itemId) is { } taken ? (null, items.Put(Cursor, taken with { X = 0, Y = 0 })) : null;
            if (stash.Shrink(tab, itemId, amount) is not { } left) return null;
            var part = items.Put(Cursor, PlayerInventories.Completed(new InventoryItem(items.NewItemId(), 0, 0, source.Item with { StackSize = (ushort)amount }), shape));
            return (left, part);
        });
    }

    /// <summary>Where an item is for <see cref="Use"/>: a stash tab (<paramref name="Tab"/>) or a character
    /// inventory row (<paramref name="Row"/>), and its id.</summary>
    public readonly record struct Spot(int? Tab, byte Row, uint Id);

    /// <summary>A currency item used on an item (C→S 0x71 / Shift 0x72), each in a character inventory or a stash tab (the
    /// currency tab's crafting slot included, live 2026-10-23): one leaves the currency's stack (the last one removes it)
    /// and, together, the target becomes <paramref name="change"/> and/or <paramref name="held"/> goes onto the empty cursor
    /// as a new character item (a Mirror of Kalandra's copy, the target unchanged). Returns the currency's stack as it is now
    /// (null when it is gone), the changed target and the held item, or null (nothing changes) when either item is gone or
    /// something is held while <paramref name="held"/> is set.</summary>
    public static (InventoryItem? Left, InventoryItem? Changed, InventoryItem? Held)? Use(PlayerInventories items, AccountStash stash,
        Spot used, Spot target, Item? change, Item? held) =>
        Saves.Atomically(() => UseInTransaction(items, stash, used, target, change, held, expected: null));

    // The caller owns the transaction so a failure after consumption rolls back before it handles the refusal.
    // freshTargetId gives the changed target a new item id in its cell (a held, repeated currency use).
    internal static (InventoryItem? Left, InventoryItem? Changed, InventoryItem? Held)? UseInTransaction(PlayerInventories items, AccountStash stash,
        Spot used, Spot target, Item? change, Item? held, Item? expected, bool freshTargetId = false)
    {
        if (used == target || change is null && held is null) return null;
        if (!Present(items, stash, used) || Find(items, stash, target) is not { } current
            || expected is not null && !ReferenceEquals(current.Item, expected)) return null;
        if (target.Tab is null && items.IsOffered(target.Id)) return null;
        if (held is not null && items.Items(Cursor).Count > 0) return null;
        if (!TakeOne(items, stash, used, out var left)) return null;
        InventoryItem? changed = null;
        if (change is not null)
        {
            changed = target.Tab is int tab ? stash.Change(tab, target.Id, _ => change, freshTargetId)
                : items.Change(target.Row, target.Id, _ => change, freshTargetId);
            if (changed is null) throw new CurrencyTargetChanged();
        }
        return (left, changed, held is null ? null : items.Add(Cursor, 0, 0, held));
    }

    internal sealed class CurrencyTargetChanged : Exception { }

    /// <summary>A currency item used on two items, the first consumed (an Awakener's Orb's donor, C→S 0x73), each in a
    /// character inventory or a stash tab: one leaves the currency's stack, <paramref name="consumed"/> is gone and
    /// <paramref name="target"/> becomes <paramref name="change"/>, together. Returns the currency's stack as it is now
    /// (null when it is gone), the consumed item and the changed one, or null (nothing changes) when the three are not
    /// distinct, one is gone, or the consumed or the changed item is offered in a trade.</summary>
    public static (InventoryItem? Left, InventoryItem Consumed, InventoryItem Changed)? UseConsuming(PlayerInventories items,
        AccountStash stash, Spot used, Spot consumed, Spot target, Item change) =>
        Saves.Atomically<(InventoryItem?, InventoryItem, InventoryItem)?>(() =>
        {
            if (used == consumed || used == target || consumed == target
                || !Present(items, stash, used) || !Present(items, stash, consumed) || !Present(items, stash, target)) return null;
            if (consumed.Tab is null && items.IsOffered(consumed.Id) || target.Tab is null && items.IsOffered(target.Id)) return null;
            if (!TakeOne(items, stash, used, out var left)) return null;
            // All three were checked above; a failure now would leave the currency spent, so it undoes the whole save.
            var gone = (consumed.Tab is int tab ? stash.Take(tab, consumed.Id) : items.Remove(consumed.Row, consumed.Id))
                ?? throw new InvalidOperationException($"item {consumed.Id} could not be consumed");
            var changed = (target.Tab is int targetTab ? stash.Change(targetTab, target.Id, _ => change) : items.Change(target.Row, target.Id, _ => change))
                ?? throw new InvalidOperationException($"item {target.Id} could not be changed");
            return (left, gone, changed);
        });

    /// <summary>A currency item that destroys its target (a double corruption's fourth outcome): one leaves the currency's
    /// stack and the target is gone, together. Returns the currency's stack as it is now (null when it is gone) and the
    /// destroyed item, or null (nothing changes) when either item is gone or the target is offered in a trade.</summary>
    public static (InventoryItem? Left, InventoryItem Destroyed)? UseAndDestroy(PlayerInventories items, AccountStash stash,
        Spot used, Spot target) =>
        UseAndDestroy(items, stash, used, target, expected: null);

    internal static (InventoryItem? Left, InventoryItem Destroyed)? UseAndDestroy(PlayerInventories items, AccountStash stash,
        Spot used, Spot target, Item? expected) =>
        Saves.Atomically<(InventoryItem?, InventoryItem)?>(() =>
        {
            if (used == target || !Present(items, stash, used) || Find(items, stash, target) is not { } current
                || expected is not null && !ReferenceEquals(current.Item, expected)) return null;
            if (target.Tab is null && items.IsOffered(target.Id)) return null;
            if (!TakeOne(items, stash, used, out var left)) return null;
            // Both were checked above; a failure now would leave the currency spent, so it undoes the whole save.
            var gone = (target.Tab is int tab ? stash.Take(tab, target.Id) : items.Remove(target.Row, target.Id))
                ?? throw new InvalidOperationException($"item {target.Id} could not be destroyed");
            return (left, gone);
        });

    static InventoryItem? Find(PlayerInventories items, AccountStash stash, Spot spot) =>
        spot.Tab is int t
            ? t >= 0 && t < stash.Count ? stash.Inventory(t).Items.FirstOrDefault(i => i.Id == spot.Id) : null
            : items.Items(spot.Row).FirstOrDefault(i => i.Id == spot.Id);

    static bool Present(PlayerInventories items, AccountStash stash, Spot spot) => Find(items, stash, spot) is not null;

    // One currency item leaves its stack, in a stash tab or a character inventory row (the last one removes the stack).
    // False when the stack is gone or offered in a trade; nothing changes then.
    static bool TakeOne(PlayerInventories items, AccountStash stash, Spot used, out InventoryItem? left)
    {
        left = null;
        if (used.Tab is int tab)
        {
            if (tab < 0 || tab >= stash.Count || stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == used.Id) is not { } stack) return false;
            if (stack.Item.StackSize <= 1) return stash.Take(tab, used.Id) is not null;
            return (left = stash.Shrink(tab, used.Id, 1)) is not null;
        }
        if (items.ConsumeOne(used.Row, used.Id) is not { } consumed) return false;
        left = consumed.Left;
        return true;
    }

    /// <summary>
    /// A purchase (C→S 0x88): the price (<paramref name="price"/>: currency type and amount, or null when free) paid from the
    /// main inventory and then the stash, and the item goes to <paramref name="row"/> at its cell, together. Null when the
    /// price can't be paid (nothing changes).
    /// </summary>
    public static (Price? Paid, InventoryItem Bought)? Buy(PlayerInventories items, AccountStash? stash, byte row, InventoryItem item,
        (uint Currency, int Amount)? price) =>
        Saves.Atomically<(Price?, InventoryItem)?>(() =>
        {
            Price? paid = null;
            if (price is var (currency, amount) && (paid = Pay(items, stash, currency, amount)) is null) return null;
            return (paid, items.Put(row, item));
        });

    /// <summary>An Orb of Regret used (C→S 0x58): one leaves its stack and the character has <paramref name="refundPoints"/>
    /// refund points, together. Null when the item is gone (nothing changes).</summary>
    public static PlayerInventories.Consumption? UseForRefundPoint(PlayerInventories items, string character, byte row, uint itemId, ushort refundPoints) =>
        UseForRefundPoint(items, character, row, itemId, refundPoints, freshId: false);

    /// <summary><see cref="UseForRefundPoint(PlayerInventories, string, byte, uint, ushort)"/>; when
    /// <paramref name="freshId"/> is true a remaining stack gets a fresh item id on every use, for the client's held repeat.</summary>
    public static PlayerInventories.Consumption? UseForRefundPoint(PlayerInventories items, string character, byte row, uint itemId, ushort refundPoints, bool freshId) =>
        Saves.Atomically(() =>
        {
            if (items.ConsumeOne(row, itemId, freshId) is not { } taken) return null;
            CharacterSaves.SetRefundPoints(character, refundPoints);
            return taken;
        });

    /// <summary>A Book of Skill used (C→S 0x58): the book is gone and the character has <paramref name="extraPoints"/>
    /// extra passive skill points, together. Null when the item is gone (nothing changes).</summary>
    public static PlayerInventories.Consumption? UseForPassivePoint(PlayerInventories items, string character, byte row, uint itemId, ushort extraPoints) =>
        Saves.Atomically(() =>
        {
            if (items.ConsumeOne(row, itemId) is not { } taken) return null;
            CharacterSaves.SetExtraPassivePoints(character, extraPoints);
            return taken;
        });
}
