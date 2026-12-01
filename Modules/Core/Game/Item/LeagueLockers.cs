using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>
/// Core league lockers that do not own a dedicated content module:
/// Sentinel Locker (<c>SentinelStorage1</c> row 73, 37 × 10, <c>0x7b</c> kind <c>0x40</c>, C→S <c>0x0105</c>, affinity 24),
/// Sanctum Relic Locker (<c>RelicStorage1</c> row 77, 12 × 12, <c>0x7b</c> kind <c>0x46</c>, affinity 25), and
/// Necropolis Locker (<c>NecropolisStorage1</c> row 85, 6 × 5, <c>0x7b</c> kind <c>0x51</c>, C→S <c>0x0108</c>, affinity 26).
/// Also handles clicking manually placed hideout locker decorations for all of them.
/// </summary>
public static class LeagueLockers
{
    public const byte SentinelRow = 73;
    public const byte RelicRow = 77;
    public const byte NecropolisRow = 85;

    public const string SentinelHideoutType = "Metadata/MiscellaneousObjects/Sentinel/SentinelLocker_Hideout";
    public const string SentinelWorldType = "Metadata/MiscellaneousObjects/Sentinel/SentinelLocker";
    public const string SanctumHideoutType = "Metadata/MiscellaneousObjects/Sanctum/SanctumLocker_Hideout";
    public const string NecropolisHideoutType = "Metadata/MiscellaneousObjects/Necropolis/NecropolisLocker_Hideout";
    public const string NecropolisWorldType = "Metadata/MiscellaneousObjects/Necropolis/NecropolisLocker";

    public const string SentinelWindow = "sentinel-locker";
    public const string RelicWindow = "relic-locker";
    public const string NecropolisWindow = "necropolis-locker";

    public readonly record struct Region(int X, int Y, int Width, int Height)
    {
        public bool Holds(int x, int y, int width, int height) =>
            x >= X && y >= Y && (long)x + width <= (long)X + Width && (long)y + height <= (long)Y + Height;
    }

    static Dictionary<uint, Region> SentinelCurrencyRegions = [];
    static Region[] SentinelDroneRegions = [new(0, 0, 12, 10), new(12, 0, 12, 10), new(24, 0, 12, 10)];

    sealed class HideoutState { public uint SentinelLocker; }
    static readonly RuleTable<GameArea, HideoutState> Hideouts = new();

    public static void LoadGameData()
    {
        var bases = ClientTables.TableOrEmpty("BaseItemTypes");
        var currencies = new Dictionary<uint, Region>();
        var drones = new Region[] { new(0, 0, 12, 10), new(12, 0, 12, 10), new(24, 0, 12, 10) };
        foreach (var r in ClientTables.TableOrEmpty("SentinelStorageLayout"))
        {
            int x = r.IntOrNull("__col7") ?? 0;
            int y = r.IntOrNull("__col8") ?? 0;
            int w = Math.Max(1, r.IntOrNull("Width") ?? 1);
            int h = Math.Max(1, r.IntOrNull("Height") ?? 1);
            if (r.IntOrNull("StoredItem") is int baseRow && baseRow >= 0 && baseRow < bases.Count
                && bases[baseRow].TextOrNull("Id") is { Length: > 0 } baseId)
            {
                currencies[InstanceEntities.ObjectTypeHash(baseId)] = new(x, y, w, h);
            }
            else if (r.IntOrNull("DroneType") is int dt && dt is >= 0 and < 3)
            {
                drones[dt] = new(x, y, w, h);
            }
        }
        SentinelCurrencyRegions = currencies;
        SentinelDroneRegions = drones;
    }

    public static Region? SentinelRegionOf(ItemCatalog catalog, Item item)
    {
        if (SentinelCurrencyRegions.TryGetValue(item.TypeHash, out var currencyRegion))
            return currencyRegion;
        if (catalog.ByHash(item.TypeHash) is not { } bt || bt.Class != "SentinelDrone")
            return null;
        if (bt.Id.Contains("SentinelB", StringComparison.OrdinalIgnoreCase)
            || bt.Name.Contains("Pandemonium", StringComparison.OrdinalIgnoreCase))
            return SentinelDroneRegions[1];
        if (bt.Id.Contains("SentinelC", StringComparison.OrdinalIgnoreCase)
            || bt.Name.Contains("Apex", StringComparison.OrdinalIgnoreCase))
            return SentinelDroneRegions[2];
        return SentinelDroneRegions[0];
    }

    public static bool IsRelicItem(ItemCatalog catalog, Item item) =>
        catalog.ByHash(item.TypeHash)?.Class is "SanctumSpecialRelic" or "Relic";

    public static bool IsNecropolisItem(ItemCatalog catalog, Item item) =>
        catalog.ByHash(item.TypeHash)?.Class is "NecropolisPack" or "ItemisedCorpse";

    static uint? SentinelLockerOf(Player player)
    {
        if (Hideouts.TryGetValue(player.Area, out var state) && state.SentinelLocker != 0)
            return state.SentinelLocker;
        foreach (var (id, entry) in player.HideoutEditor.All())
        {
            if (entry.Key == "sentinel-locker")
            {
                Hideouts.GetOrCreateValue(player.Area).SentinelLocker = id;
                return id;
            }
        }
        return null;
    }

    public static void Register(IModuleContext module)
    {
        string id = module.Manifest.Id;
        GameEvents.HideoutReady.Add(id, async player =>
        {
            if (await Program.WorldOf(Program.PlayerOf(player)).SpawnHideoutStation(
                    HideoutSlot.Small4, SentinelHideoutType, "sentinel-locker", "Sentinel Locker") is { } lockerId)
                Hideouts.GetOrCreateValue(player.Area).SentinelLocker = lockerId;
        });

        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (SentinelLockerOf(player) is uint sentinelId && use.TargetId == sentinelId)
            {
                var world = Program.WorldOf(player);
                if (await world.WalkUpToStation(sentinelId, at))
                    await world.OpenWindow(SentinelWindow, InstanceWaypoints.SentinelLockerUi, "0x007b open native Sentinel Locker (0x40)");
                return true;
            }
            string? doodadType = null;
            lock (player.HideoutDoodads)
                if (player.HideoutDoodads.TryGetValue(use.TargetId, out var doodad))
                    doodadType = doodad.Type;
            if (doodadType is null) return false;
            (string window, byte ui, string label)? matched = doodadType switch
            {
                SentinelHideoutType or SentinelWorldType => (SentinelWindow, InstanceWaypoints.SentinelLockerUi, "Sentinel Locker"),
                SanctumHideoutType => (RelicWindow, InstanceWaypoints.RelicLockerUi, "Relic Locker"),
                NecropolisHideoutType or NecropolisWorldType => (NecropolisWindow, InstanceWaypoints.NecropolisLockerUi, "Necropolis Locker"),
                _ => null,
            };
            if (matched is not var (win, uiKind, label)) return false;
            var w = Program.WorldOf(player);
            if (await w.WalkUpToStation(use.TargetId, at))
                await w.OpenWindow(win, uiKind, $"0x007b open {label} (0x{uiKind:x2})");
            return true;
        });

        GameEvents.InventoryRefusal.Add(id, Refusal);
        GameEvents.InventoryPick.Add(id, (player, pick) => Task.FromResult(RefusedPick(module, player, pick)));
        GameEvents.InventoryPlace.Add(id, (player, place) => Task.FromResult(RefusedPlace(module, player, place)));
        GameEvents.LockerAffinityStore.Add(id, StoreFromAffinityAsync);
        GameEvents.Packet(InstanceItems.SentinelLockerMoveId).Add(id, (player, bytes) => HandleQuickMoveAsync(module, player, bytes, SentinelRow, "Sentinel Locker"));
        GameEvents.Packet(InstanceItems.NecropolisLockerMoveId).Add(id, (player, bytes) => HandleQuickMoveAsync(module, player, bytes, NecropolisRow, "Necropolis Locker"));
    }

    static string? WindowOf(byte row) => row switch
    {
        SentinelRow => SentinelWindow,
        RelicRow => RelicWindow,
        NecropolisRow => NecropolisWindow,
        _ => null,
    };

    public static bool RefusedPick(IModuleContext module, Player player, InstanceItems.PickUpItem pick)
    {
        if (PlayerInventories.Row(pick.InventoryId) is not byte row || WindowOf(row) is not { } window) return false;
        if (player.ModuleWindow == window && !player.Closed && !player.LeavingArea && player.PlayerLife > 0) return false;
        module.Log($"{Program.PlayerOf(player).Character} <= 0x0028 pick item {pick.ItemId} from {window}: refused (locker not open)");
        return true;
    }

    public static string? Refusal(Player player, byte row, Item item)
    {
        var catalog = Game.ItemsFor(player);
        return row switch
        {
            SentinelRow => SentinelRegionOf(catalog, item) is null ? "the Sentinel Locker takes only Sentinels and Power Cores" : null,
            RelicRow => !IsRelicItem(catalog, item) ? "the Relic Locker takes only Sanctum Relics" : null,
            NecropolisRow => !IsNecropolisItem(catalog, item) ? "the Necropolis Locker takes only Allflame Embers and Itemised Corpses" : null,
            _ => null,
        };
    }

    public static bool RefusedPlace(IModuleContext module, Player player, InstanceItems.PlaceItem place)
    {
        if (PlayerInventories.Row(place.InventoryId) is not byte row || WindowOf(row) is not { } window) return false;
        if (player.ModuleWindow != window || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            module.Log($"{Program.PlayerOf(player).Character} <= 0x002a place into {window}: refused (locker not open)");
            return true;
        }
        if (row != SentinelRow) return false;
        if (Game.ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault() is not { } held
            || SentinelRegionOf(Game.ItemsFor(player), held.Item) is not { } region) return false;
        var shape = Game.ShapeOf(held.Item) ?? new(1, 1, "");
        if (place.X <= int.MaxValue && place.Y <= int.MaxValue
            && region.Holds((int)place.X, (int)place.Y, shape.Width, shape.Height)) return false;
        module.Log($"{Program.PlayerOf(player).Character} <= 0x002a place item {held.Id} in the Sentinel Locker at ({place.X}, {place.Y}): refused (outside its tab region)");
        return true;
    }

    public static async Task<bool> HandleQuickMoveAsync(IModuleContext module, Player player, byte[] bytes, byte lockerRow, string label)
    {
        if (bytes.Length < InstanceItems.LeagueWindowMoveLength) return false;
        var move = InstanceItems.ReadLeagueWindowMove(bytes);
        var modPlayer = Program.PlayerOf(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.ModuleWindow != WindowOf(lockerRow))
        {
            module.Log($"{modPlayer.Character} <= quick-move item {move.ItemId} ({label}): refused (locker not open)");
            return true;
        }
        var items = Game.ItemsOf(player);
        byte from = move.Into
            ? (move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory)
            : lockerRow;
        var it = items.Items(from).FirstOrDefault(i => i.Id == move.ItemId);
        if (it is null)
        {
            module.Log($"{modPlayer.Character} <= quick-move item {move.ItemId} ({label}): refused (not in row {from})");
            return true;
        }
        if (move.Into && Refusal(player, lockerRow, it.Item) is { } reason)
        {
            module.Log($"{modPlayer.Character} <= quick-move item {move.ItemId} into {label}: refused ({reason})");
            return true;
        }
        bool done = move.Into
            ? (await StoreAsync(player, lockerRow, it, from)).Stored
            : await TakeAsync(player, lockerRow, it);
        module.Log($"{modPlayer.Character} <= quick-move item {move.ItemId} {(move.Into ? "into" : "out of")} {label}: {(done ? "moved" : "refused (no room)")}");
        return true;
    }

    public static async Task<LockerAffinityResult?> StoreFromAffinityAsync(Player player, byte affinity, uint itemId)
    {
        byte? lockerRow = affinity switch
        {
            InstanceStash.SentinelLockerAffinity => SentinelRow,
            InstanceStash.RelicLockerAffinity => RelicRow,
            InstanceStash.NecropolisLockerAffinity => NecropolisRow,
            _ => null,
        };
        if (lockerRow is not byte row) return null;
        var items = Game.ItemsOf(player);
        if (items.RowOf(itemId) is not byte from || (from != PlayerInventories.MainInventory && from != PlayerInventories.ExpandedInventory))
            return new(false, 0);
        var it = items.Items(from).FirstOrDefault(i => i.Id == itemId);
        if (it is null || Refusal(player, row, it.Item) is not null)
            return new(false, 0);
        return await StoreAsync(player, row, it, from);
    }

    static Region? TargetRegion(Player player, byte lockerRow, Item item)
    {
        if (lockerRow == SentinelRow) return SentinelRegionOf(Game.ItemsFor(player), item);
        var slot = InstanceInventories.PlayerDefaults[lockerRow];
        return new Region(0, 0, slot.Width, slot.Height);
    }

    public static async Task<LockerAffinityResult> StoreAsync(Player player, byte lockerRow, InventoryItem it, byte from)
    {
        var items = Game.ItemsOf(player);
        if (TargetRegion(player, lockerRow, it.Item) is not { } region) return new(false, 0);
        var shape = Game.ShapeOf(it.Item) ?? new(1, 1, "");
        int maxStack = shape.MaxStack > 1 ? Math.Max((int)shape.MaxStack, lockerRow == SentinelRow ? ushort.MaxValue : shape.MaxStack) : 1;
        var changed = new List<InventoryItem>();
        InventoryItem? placed = null;
        InventoryItem? left = null;
        byte cellX = (byte)region.X;
        Saves.Atomically(() =>
        {
            var live = items.Items(from).FirstOrDefault(i => i.Id == it.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            int count = live.Item.StackSize;
            if (shape.MaxStack > 1)
            {
                foreach (var stack in items.Items(lockerRow)
                    .Where(s => s.Item.TypeHash == live.Item.TypeHash && s.Item.StackSize < maxStack
                        && region.Holds(s.X, s.Y, shape.Width, shape.Height))
                    .ToList())
                {
                    if (count == 0) break;
                    int put = Math.Min(count, maxStack - stack.Item.StackSize);
                    if (items.SetStackSize(lockerRow, stack.Id, stack.Item.StackSize + put) is { } grown)
                    {
                        changed.Add(grown);
                        cellX = grown.X;
                        count -= put;
                    }
                }
            }
            if (count > 0 && FreeCell(items, lockerRow, region, shape) is { } cell && items.Remove(from, live.Id) is { } taken)
            {
                placed = items.Put(lockerRow, taken with { X = cell.X, Y = cell.Y, Item = taken.Item with { StackSize = (ushort)count } });
                cellX = placed.X;
            }
            else if (count == 0)
            {
                if (items.Remove(from, live.Id) is null)
                    throw new InvalidOperationException($"league locker row {lockerRow} refused to remove source item {live.Id}");
            }
            else if (count < live.Item.StackSize)
            {
                left = items.SetStackSize(from, live.Id, count)
                    ?? throw new InvalidOperationException($"league locker row {lockerRow} refused to shrink source item {live.Id}");
            }
        });
        if (changed.Count == 0 && placed is null) return new(false, 0);
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from), [it.Id], left is null ? [] : [left]),
            $"0x00bf inventory {PlayerInventories.InventoryId(from)}: " + (left is null ? $"remove item {it.Id}" : $"stack {it.Id} now {left.Item.StackSize}"));
        List<InventoryItem> added = [.. changed, .. placed is null ? [] : new[] { placed }];
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(lockerRow), items.NextRevision(lockerRow),
                [.. changed.Select(c => c.Id)], added),
            $"0x00bf inventory {PlayerInventories.InventoryId(lockerRow)}: " + string.Join(", ", added.Select(a => $"item {a.Id} at ({a.X}, {a.Y}) x{a.Item.StackSize}")));
        return new(true, cellX);
    }

    static async Task<bool> TakeAsync(Player player, byte lockerRow, InventoryItem it)
    {
        var items = Game.ItemsOf(player);
        var shape = Game.ShapeOf(it.Item) ?? new(1, 1, "");
        int takeCount = shape.MaxStack > 1 ? Math.Min(it.Item.StackSize, shape.MaxStack) : it.Item.StackSize;
        byte to = PlayerInventories.MainInventory;
        var cell = items.FreeCell(to, shape.Width, shape.Height, Game.ShapeOf);
        if (cell is null && Game.ExpandedInventoryGranted(player))
        {
            to = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(to, shape.Width, shape.Height, Game.ShapeOf);
        }
        if (cell is not { } dest) return false;
        InventoryItem? placed = null;
        InventoryItem? left = null;
        Saves.Atomically(() =>
        {
            var live = items.Items(lockerRow).FirstOrDefault(i => i.Id == it.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            if (takeCount >= live.Item.StackSize)
            {
                if (items.Remove(lockerRow, live.Id) is { } taken)
                    placed = items.Put(to, taken with { X = dest.X, Y = dest.Y });
            }
            else
            {
                left = items.SetStackSize(lockerRow, live.Id, live.Item.StackSize - takeCount);
                if (left is not null)
                    placed = items.Add(to, dest.X, dest.Y, live.Item with { StackSize = (ushort)takeCount });
            }
        });
        if (placed is null) return false;
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(lockerRow), items.NextRevision(lockerRow),
                [it.Id], left is null ? [] : [left]),
            $"0x00bf inventory {PlayerInventories.InventoryId(lockerRow)}: take item {it.Id} x{takeCount}");
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(to), items.NextRevision(to), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(to)}: add item {placed.Id} at ({placed.X}, {placed.Y}) x{placed.Item.StackSize}");
        return true;
    }

    static (byte X, byte Y)? FreeCell(PlayerInventories items, byte lockerRow, Region region, PlayerInventories.Shape shape)
    {
        var taken = items.Items(lockerRow).Select(i => (i, s: Game.ShapeOf(i.Item) ?? new(1, 1, ""))).ToList();
        for (int y = region.Y; y + shape.Height <= region.Y + region.Height; y++)
            for (int x = region.X; x + shape.Width <= region.X + region.Width; x++)
                if (!taken.Any(t => t.i.X < x + shape.Width && x < t.i.X + t.s.Width && t.i.Y < y + shape.Height && y < t.i.Y + t.s.Height))
                    return ((byte)x, (byte)y);
        return null;
    }
}
