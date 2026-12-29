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
    public const byte DealRow = 42;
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

    /// <summary>One of the 16 <c>ExpeditionCurrency.dat</c> artifacts: its 0-based row in <c>ExpeditionCurrency.dat</c>
    /// (used by S→C <c>0x028b</c> auto-loot popups) and its 0..15 balance slot (<c>factionRow * 4 + (tier - 1)</c>,
    /// used by S→C <c>0x028a</c> for both the Expedition Locker and Expedition vendor sidebars).</summary>
    public readonly record struct CurrencyMeta(byte CurrencyRow, int FactionIndex, int Tier, int BalanceSlot, uint TypeHash);

    public static Dictionary<uint, Region> Regions { get; private set; } = [];
    public static Dictionary<uint, CurrencyMeta> CurrenciesByHash { get; private set; } = [];
    static CurrencyMeta?[] CurrencySlots = new CurrencyMeta?[InstanceExpedition.CurrencySlotCount];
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
        var currencies = new Dictionary<uint, CurrencyMeta>();
        var slots = new CurrencyMeta?[InstanceExpedition.CurrencySlotCount];
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionCurrency"))
        {
            if (r.IntOrNull("BaseItemType") is not int baseRow || baseRow < 0 || baseRow >= bases.Count) continue;
            if (bases[baseRow].TextOrNull("Id") is not { Length: > 0 } baseId) continue;
            int tier = r.IntOrNull("Tier") ?? 0;
            int faction = r.IntOrNull("NPC") ?? -1;
            if (tier is < 1 or > 4 || faction is < 0 or > 3) continue;
            int slot = faction * 4 + (tier - 1);
            uint hash = InstanceEntities.ObjectTypeHash(baseId);
            var meta = new CurrencyMeta((byte)r.Index, faction, tier, slot, hash);
            currencies[hash] = meta;
            slots[slot] = meta;
        }
        LogbookHash = InstanceEntities.ObjectTypeHash(ExpeditionLogbooks.Type);
        Regions = regions;
        CurrenciesByHash = currencies;
        CurrencySlots = slots;
    }

    public static Region? RegionOf(uint typeHash) =>
        Regions.TryGetValue(typeHash, out var region) ? region : null;

    public static CurrencyMeta? CurrencyOf(uint typeHash) =>
        CurrenciesByHash.TryGetValue(typeHash, out var meta) ? meta : null;

    public static bool IsArtifact(uint typeHash) =>
        CurrenciesByHash.ContainsKey(typeHash) || (RegionOf(typeHash)?.IsArtifact ?? false);

    /// <summary>GameEvents.InventoryRefusal for rows 69 (Expedition Locker), 41 (Dannig Logbook slot), and 42 (Rog Deal slot).</summary>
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
        if (row == DealRow)
            return "items cannot be placed into Rog's crafting window manually";
        return null;
    }

    static string? WindowOf(byte row) => row switch
    {
        LockerRow => LockerWindow,
        MapMissionRow => MapWindow,
        _ => null,
    };

    /// <summary>GameEvents.InventoryPick: refuses picks from row 42 (Rog Deal slot) unconditionally, and from row 69 or row 41 unless the matching window is open.</summary>
    public static bool RefusedPick(IModuleContext module, Player player, InstanceItems.PickUpItem pick)
    {
        if (PlayerInventories.Row(pick.InventoryId) is not byte row) return false;
        if (row == DealRow)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x0028 pick item {pick.ItemId} from ExpeditionDeal1: refused (use Rog's Deal window)");
            return true;
        }
        if (WindowOf(row) is not { } window) return false;
        if (player.ModuleWindow == window && !player.Closed && !player.LeavingArea && player.PlayerLife > 0) return false;
        module.Log($"{PlayerOf(player).Character} <= 0x0028 pick item {pick.ItemId} from {window}: refused (window not open)");
        return true;
    }

    /// <summary>GameEvents.InventoryPlace: refuses manual 0x002a drops into row 42 unconditionally, and into row 69/41 when closed or outside its ExpeditionStorageLayout region.</summary>
    public static bool RefusedPlace(IModuleContext module, Player player, InstanceItems.PlaceItem place)
    {
        if (PlayerInventories.Row(place.InventoryId) is not byte row) return false;
        if (row == DealRow)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x002a place into ExpeditionDeal1: refused (items enter via Rog's Deal shop)");
            return true;
        }
        if (WindowOf(row) is not { } window) return false;
        if (player.ModuleWindow != window || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x002a place into {window}: refused (window not open)");
            return true;
        }
        if (row != LockerRow) return false;
        if (ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault() is not { } held
            || RegionOf(held.Item.TypeHash) is not { } region) return false;
        var shape = ShapeOf(held.Item) ?? new(1, 1, "");
        if (place.X <= int.MaxValue && place.Y <= int.MaxValue
            && region.Holds((int)place.X, (int)place.Y, shape.Width, shape.Height)) return false;
        module.Log($"{PlayerOf(player).Character} <= 0x002a place item {held.Id} in the Expedition Locker at ({place.X}, {place.Y}): refused (outside its slot)");
        return true;
    }

    /// <summary>GameEvents.InventoryPlace: enforces <see cref="RefusedPlace"/> and converts valid manual artifact
    /// drops into row 69 directly into <see cref="ExpeditionArtifacts"/> balances (supporting Shift single-unit place).</summary>
    public static async Task<bool> HandlePlaceAsync(IModuleContext module, Player player, InstanceItems.PlaceItem place)
    {
        if (RefusedPlace(module, player, place)) return true;
        if (PlayerInventories.Row(place.InventoryId) != LockerRow) return false;
        var items = ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).FirstOrDefault() is not { } held
            || !IsArtifact(held.Item.TypeHash)
            || RegionOf(held.Item.TypeHash) is null)
            return false;

        int credited = 0;
        InventoryItem? left = null;
        Saves.Atomically(() =>
        {
            var live = items.Items(PlayerInventories.Cursor).FirstOrDefault(i => i.Id == held.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            int have = Math.Max(1, (int)live.Item.StackSize);
            int put = place.A != 0 && have > 1 ? 1 : have;
            if (put >= have)
            {
                if (items.Remove(PlayerInventories.Cursor, live.Id) is null) return;
            }
            else
            {
                left = items.SetStackSize(PlayerInventories.Cursor, live.Id, have - put);
                if (left is null) return;
            }
            ExpeditionArtifacts.Credit(player, new Dictionary<uint, int> { [live.Item.TypeHash] = put });
            credited = put;
        });
        if (credited <= 0) return true;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [held.Id], left is null ? [] : [left]),
            $"0x00bf cursor: deposited artifact item {held.Id} x{credited}" + (left is null ? "" : $" ({left.Item.StackSize} left)"));
        await SendBalancesAsync(player, $"0x028a Expedition artifact placed (+{credited})");
        return true;
    }

    /// <summary>GameEvents.InventoryItemAction: enforces window-open, DealRow, and ExpeditionStorageLayout region guards
    /// on C→S 0x004a drops onto existing items, and converts valid artifact drops directly into <see cref="ExpeditionArtifacts"/>.</summary>
    public static async Task<bool> HandleItemActionAsync(IModuleContext module, Player player, InstanceItems.ItemAction action)
    {
        if (PlayerInventories.Row(action.InventoryId) is not byte row) return false;
        if (row == DealRow)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x004a action on item {action.ItemId} in ExpeditionDeal1: refused (items enter via Rog's Deal shop)");
            return true;
        }
        if (WindowOf(row) is not { } window) return false;
        if (player.ModuleWindow != window || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            module.Log($"{PlayerOf(player).Character} <= 0x004a action on item {action.ItemId} in {window}: refused (window not open)");
            return true;
        }
        if (row != LockerRow) return false;

        var items = ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).FirstOrDefault() is not { } held
            || items.Items(LockerRow).FirstOrDefault(i => i.Id == action.ItemId) is not { } target
            || RegionOf(held.Item.TypeHash) is not { } region)
            return true;

        var shape = ShapeOf(held.Item) ?? new(1, 1, "");
        if (!region.Holds(target.X, target.Y, shape.Width, shape.Height))
        {
            module.Log($"{PlayerOf(player).Character} <= 0x004a action item {held.Id} onto {target.Id} in the Expedition Locker at ({target.X}, {target.Y}): refused (outside its slot)");
            return true;
        }
        if (IsArtifact(held.Item.TypeHash))
        {
            var place = new InstanceItems.PlaceItem(action.InventoryId, target.X, target.Y, (byte)(OneOf(action) ? 1 : 0), action.B, 0, 0);
            return await HandlePlaceAsync(module, player, place);
        }
        return false;
    }

    /// <summary>Builds S→C <c>0x028a</c> carrying all 16 Expedition artifact balances from <see cref="ExpeditionArtifacts"/>.</summary>
    public static byte[] BuildBalancesPacket(Player player)
    {
        var saved = ExpeditionArtifacts.AllBalances(player);
        Span<ushort> slots = stackalloc ushort[InstanceExpedition.CurrencySlotCount];
        for (int i = 0; i < slots.Length; i++)
        {
            if (CurrencySlots[i] is { } meta && saved.TryGetValue(meta.TypeHash, out long amount) && amount > 0)
                slots[i] = (ushort)Math.Min(ushort.MaxValue, amount);
        }
        return InstanceExpedition.CurrencyBalances(slots);
    }

    static bool CanSend(Player player) =>
        !player.Closed && !player.LeavingArea && (player.Connection.PlayerSent || Outgoing is not null);

    /// <summary>Sends S→C <c>0x028a</c> with all 16 Expedition artifact balances so the Expedition Locker and
    /// Dannig/Tujen/Gwennen/Rog vendor sidebars stay up to date.</summary>
    public static async Task SendBalancesAsync(Player player, string reason = "0x028a Expedition artifact balances")
    {
        if (!CanSend(player)) return;
        try { await Send(player, BuildBalancesPacket(player), reason); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
    }

    /// <summary>Migrates any legacy artifact item stacks out of <c>ExpeditionStorage1</c> (row 69) into
    /// <see cref="ExpeditionArtifacts"/> (preserving <c>max(saved, inLocker)</c> so nothing is lost or double-counted)
    /// and syncs all 16 balances to the client via S→C <c>0x028a</c>.</summary>
    public static async Task SyncBalancesAsync(Player player)
    {
        ReconcileLegacyLockerArtifacts(player, out var removedFromLocker);
        if (removedFromLocker.Count > 0 && CanSend(player))
        {
            var items = ItemsOf(player);
            try
            {
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(LockerRow), items.NextRevision(LockerRow), removedFromLocker, []),
                    $"0x00bf Expedition Locker: migrated {removedFromLocker.Count} legacy artifact stack(s) to currency balances");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
        await SendBalancesAsync(player);
    }

    internal static void ReconcileLegacyLockerArtifacts(Player player, out List<uint> removedIds)
    {
        removedIds = [];
        var items = ItemsOf(player);
        bool anyLegacy = false;
        foreach (var stack in items.Items(LockerRow))
        {
            if (IsArtifact(stack.Item.TypeHash) && !items.IsOffered(stack.Id))
            {
                anyLegacy = true;
                break;
            }
        }
        if (!anyLegacy) return;

        var stash = PersonalStashOf(player);
        List<uint> committed = [];
        Saves.Atomically(() =>
        {
            var legacyStacks = items.Items(LockerRow)
                .Where(i => IsArtifact(i.Item.TypeHash) && !items.IsOffered(i.Id))
                .ToList();
            if (legacyStacks.Count == 0) return;

            var removed = new List<uint>(legacyStacks.Count);
            var byHash = new Dictionary<uint, long>();
            foreach (var stack in legacyStacks)
            {
                if (items.Remove(LockerRow, stack.Id) is not { } taken) continue;
                removed.Add(taken.Id);
                byHash[taken.Item.TypeHash] = byHash.GetValueOrDefault(taken.Item.TypeHash) + taken.Item.StackSize;
            }
            if (byHash.Count == 0) return;

            // Pre-migration dual-write mirrored ExpeditionArtifacts once; post-migration stacks are uncredited.
            bool alreadyMigrated = stash.ModuleData(MigratedKey) == "2";
            var toCredit = new Dictionary<uint, int>();
            foreach (var (hash, inLocker) in byHash)
            {
                long delta = alreadyMigrated ? inLocker : inLocker - ExpeditionArtifacts.Balance(player, hash);
                if (delta > 0)
                    toCredit[hash] = (int)Math.Min(int.MaxValue, delta);
            }
            if (toCredit.Count > 0)
                ExpeditionArtifacts.Credit(player, toCredit);
            if (!alreadyMigrated)
                stash.ChangeModuleData(MigratedKey, _ => "2");
            committed = removed;
        });
        removedIds = committed;
    }

    /// <summary>Credits auto-collected Expedition artifacts into <see cref="ExpeditionArtifacts"/> (and any non-artifact
    /// Expedition reroll currencies into row 69), emits PoE's native S→C <c>0x028b</c>
    /// <c>ExpeditionCurrencyAutoLoot</c> popup and loot sound when <paramref name="popupCell"/> is provided, and then
    /// syncs S→C <c>0x028a</c>.</summary>
    public static async Task AwardArtifactsAsync(Player player, IReadOnlyDictionary<uint, int> amounts, (int X, int Y)? popupCell = null)
    {
        if (amounts.Count == 0) return;
        var artifactCredits = new Dictionary<uint, int>();
        var autoLoot = new List<InstanceExpedition.AutoLootEntry>();
        var lockerItems = new Dictionary<uint, int>();

        foreach (var (hash, quantity) in amounts)
        {
            if (quantity <= 0) continue;
            if (CurrencyOf(hash) is { } meta)
            {
                artifactCredits[hash] = checked(artifactCredits.GetValueOrDefault(hash) + quantity);
                autoLoot.Add(new(meta.CurrencyRow, (ushort)Math.Min(ushort.MaxValue, quantity)));
            }
            else if (IsArtifact(hash))
            {
                artifactCredits[hash] = checked(artifactCredits.GetValueOrDefault(hash) + quantity);
            }
            else if (RegionOf(hash) is not null)
            {
                lockerItems[hash] = checked(lockerItems.GetValueOrDefault(hash) + quantity);
            }
        }

        if (artifactCredits.Count > 0)
        {
            ExpeditionArtifacts.Credit(player, artifactCredits);
            if (popupCell is { } cell && autoLoot.Count > 0 && CanSend(player))
            {
                try
                {
                    await Send(player,
                        InstanceExpedition.CurrencyAutoLoot(autoLoot, cell.X, cell.Y),
                        $"0x028b Expedition auto-loot popup: {autoLoot.Count} currency type(s) at ({cell.X}, {cell.Y})");
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            }
            await SendBalancesAsync(player, $"0x028a Expedition artifacts credited ({artifactCredits.Values.Sum()})");
        }

        if (lockerItems.Count > 0)
            await CreditItemsToLockerRowAsync(player, lockerItems);
    }

    static async Task CreditItemsToLockerRowAsync(Player player, IReadOnlyDictionary<uint, int> amounts)
    {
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
        if (CanSend(player))
        {
            try
            {
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(LockerRow), items.NextRevision(LockerRow), removed, added),
                    $"0x00bf Expedition Locker: credited {added.Count} item stack(s)");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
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
        string what = $"0x0100 Ctrl + click item {move.ItemId} {(move.Into ? "into" : "out of")} the Expedition Locker";
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.ModuleWindow != LockerWindow)
        {
            module.Log($"{modPlayer.Character} <= {what}: refused (the locker is not open)");
            return;
        }
        var items = ItemsOf(player);
        byte from = move.Into
            ? (move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory)
            : LockerRow;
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
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.ModuleWindow != MapWindow)
        {
            module.Log($"{modPlayer.Character} <= 0x00ff map move item {move.ItemId}: refused (Expedition Map not open)");
            return true;
        }
        var items = ItemsOf(player);
        byte from = move.Into
            ? (move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory)
            : MapMissionRow;
        var it = items.Items(from).FirstOrDefault(i => i.Id == move.ItemId);
        if (it is null) return true;
        if (move.Into)
        {
            if (it.Item.TypeHash != LogbookHash) return true;
            InventoryItem? existing = null, placed = null, swapped = null;
            Saves.Atomically(() =>
            {
                var live = items.Items(from).FirstOrDefault(i => i.Id == it.Id);
                if (live is null || items.IsOffered(live.Id)) return;
                existing = items.Items(MapMissionRow).FirstOrDefault();
                if (existing is not null && items.IsOffered(existing.Id)) { existing = null; return; }
                if (items.Remove(from, live.Id) is not { } taken) return;
                var prev = existing is null ? null : items.Remove(MapMissionRow, existing.Id);
                placed = items.Put(MapMissionRow, taken with { X = 0, Y = 0 });
                if (prev is not null) swapped = items.Put(from, prev with { X = live.X, Y = live.Y });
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
            var live = items.Items(MapMissionRow).FirstOrDefault(i => i.Id == it.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            if (items.Remove(MapMissionRow, live.Id) is { } taken)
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

    /// <summary>Moves an Expedition item from <paramref name="from"/> into the Expedition Locker: artifacts credit
    /// <see cref="ExpeditionArtifacts"/> and sync S→C <c>0x028a</c>; reroll currencies and logbooks go into row 69.</summary>
    public static async Task<LockerAffinityResult> StoreAsync(Player player, InventoryItem it, byte from)
    {
        var items = ItemsOf(player);
        if (RegionOf(it.Item.TypeHash) is not { } region) return new(false, 0);
        if (IsArtifact(it.Item.TypeHash))
        {
            int credited = 0;
            Saves.Atomically(() =>
            {
                var live = items.Items(from).FirstOrDefault(i => i.Id == it.Id);
                if (live is null || items.IsOffered(live.Id)) return;
                if (items.Remove(from, live.Id) is not { } taken) return;
                credited = Math.Max(1, (int)taken.Item.StackSize);
                ExpeditionArtifacts.Credit(player, new Dictionary<uint, int> { [taken.Item.TypeHash] = credited });
            });
            if (credited <= 0) return new(false, 0);
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(from), items.NextRevision(from), [it.Id], []),
                $"0x00bf inventory {PlayerInventories.InventoryId(from)}: deposit artifact item {it.Id} x{credited}");
            await SendBalancesAsync(player, $"0x028a Expedition artifact deposited (+{credited})");
            return new(true, (byte)region.X);
        }
        var shape = ShapeOf(it.Item) ?? new(1, 1, "");
        int maxStack = Math.Max(1, (int)shape.MaxStack);
        var changed = new List<InventoryItem>();
        InventoryItem? placed = null;
        InventoryItem? left = null;
        byte cellX = (byte)region.X;
        Saves.Atomically(() =>
        {
            var live = items.Items(from).FirstOrDefault(i => i.Id == it.Id);
            if (live is null || items.IsOffered(live.Id)) return;
            int count = live.Item.StackSize;
            if (maxStack > 1)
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
            if (count > 0 && FreeCell(items, region, shape) is { } cell)
            {
                int put = Math.Min(count, maxStack);
                if (put == live.Item.StackSize)
                {
                    if (items.Remove(from, live.Id) is not { } taken) return;
                    placed = items.Put(LockerRow, taken with { X = cell.X, Y = cell.Y });
                    cellX = placed.X;
                    return;
                }
                placed = items.Add(LockerRow, cell.X, cell.Y, live.Item with { StackSize = (ushort)put });
                cellX = placed.X;
                count -= put;
            }
            if (count == 0)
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
            if (live is null || items.IsOffered(live.Id)) return;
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

    static long UnofferedCount(PlayerInventories items, byte row, uint typeHash) =>
        items.Items(row).Where(i => i.Item.TypeHash == typeHash && !items.IsOffered(i.Id)).Sum(i => (long)i.Item.StackSize);

    /// <summary>Counts total available units of an Expedition currency/artifact across <see cref="ExpeditionArtifacts"/>
    /// (for the 16 artifacts) or Expedition Locker row 69 (for reroll currencies), plus Main/Expanded Inventory and Personal Stash.</summary>
    public static long AvailableCurrency(Player player, uint typeHash)
    {
        var items = ItemsOf(player);
        long inLocker = UnofferedCount(items, LockerRow, typeHash);
        long total = IsArtifact(typeHash)
            ? (PersonalStashOf(player).ModuleData(MigratedKey) == "2"
                ? ExpeditionArtifacts.Balance(player, typeHash) + inLocker
                : Math.Max(ExpeditionArtifacts.Balance(player, typeHash), inLocker))
            : inLocker;
        total += UnofferedCount(items, PlayerInventories.MainInventory, typeHash);
        if (ExpandedInventoryGranted(player))
            total += UnofferedCount(items, PlayerInventories.ExpandedInventory, typeHash);
        total += PersonalStashOf(player).CountOf(typeHash);
        return total;
    }

    internal sealed class SpendReceipt
    {
        public bool AccountChanged;
        public int AccountSpent;
        public List<uint> MigratedIds = [];
        public List<(byte Row, PlayerInventories.Payment Payment)> InventoryPayments = [];
        public List<AccountStash.Payment> StashPayments = [];
    }

    /// <summary>Atomically spends all <paramref name="prices"/> inside an existing <see cref="Saves.Atomically"/> transaction,
    /// returning false (without mutating anything) when any currency cannot be paid from unoffered stacks/balances.</summary>
    internal static bool TrySpendInTransaction(Player player, IReadOnlyList<(uint TypeHash, uint Amount)> prices, SpendReceipt receipt)
    {
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        bool expanded = ExpandedInventoryGranted(player);
        var totals = new Dictionary<uint, long>();
        foreach (var (typeHash, amount) in prices)
            if (amount > 0) totals[typeHash] = checked(totals.GetValueOrDefault(typeHash) + amount);
        if (totals.Count == 0) return true;

        var plan = new List<(uint Hash, bool IsArt, int FromAccount, int FromLocker, int FromMain, int FromExp, int FromStash)>();
        foreach (var (typeHash, rawAmount) in totals)
        {
            if (rawAmount > int.MaxValue) return false;
            int rem = (int)rawAmount;
            bool isArtifact = IsArtifact(typeHash);
            int fromAccount = 0, fromLocker = 0;
            if (isArtifact)
            {
                long accountHave = ExpeditionArtifacts.Balance(player, typeHash);
                fromAccount = (int)Math.Min(rem, Math.Max(0, accountHave));
                rem -= fromAccount;
            }
            else
            {
                fromLocker = (int)Math.Min(rem, UnofferedCount(items, LockerRow, typeHash));
                rem -= fromLocker;
            }
            int fromMain = (int)Math.Min(rem, UnofferedCount(items, PlayerInventories.MainInventory, typeHash));
            rem -= fromMain;
            int fromExp = expanded ? (int)Math.Min(rem, UnofferedCount(items, PlayerInventories.ExpandedInventory, typeHash)) : 0;
            rem -= fromExp;
            if (rem > 0 && stash.CountOf(typeHash) < rem) return false;
            plan.Add((typeHash, isArtifact, fromAccount, fromLocker, fromMain, fromExp, rem));
        }

        foreach (var p in plan)
        {
            if (p.FromAccount > 0)
            {
                int spent = ExpeditionArtifacts.SpendUpTo(player, p.Hash, p.FromAccount);
                if (spent != p.FromAccount) throw new InvalidOperationException($"Expedition artifact spend mismatch for {p.Hash}.");
                receipt.AccountChanged = true;
                receipt.AccountSpent += spent;
            }
            if (p.FromLocker > 0)
            {
                var pay = items.Pay(LockerRow, p.Hash, p.FromLocker)
                    ?? throw new InvalidOperationException($"Expedition locker payment failed for {p.Hash}.");
                receipt.InventoryPayments.Add((LockerRow, pay));
            }
            if (p.FromMain > 0)
            {
                var pay = items.Pay(PlayerInventories.MainInventory, p.Hash, p.FromMain)
                    ?? throw new InvalidOperationException($"Main inventory Expedition payment failed for {p.Hash}.");
                receipt.InventoryPayments.Add((PlayerInventories.MainInventory, pay));
            }
            if (p.FromExp > 0)
            {
                var pay = items.Pay(PlayerInventories.ExpandedInventory, p.Hash, p.FromExp)
                    ?? throw new InvalidOperationException($"Expanded inventory Expedition payment failed for {p.Hash}.");
                receipt.InventoryPayments.Add((PlayerInventories.ExpandedInventory, pay));
            }
            if (p.FromStash > 0)
            {
                var pay = stash.Pay(p.Hash, p.FromStash)
                    ?? throw new InvalidOperationException($"Stash Expedition payment failed for {p.Hash}.");
                receipt.StashPayments.Add(pay);
            }
        }
        return true;
    }

    internal static async Task SendSpendReceiptAsync(Player player, SpendReceipt receipt)
    {
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        if (receipt.MigratedIds.Count > 0 && CanSend(player))
        {
            try
            {
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(LockerRow), items.NextRevision(LockerRow), receipt.MigratedIds, []),
                    $"0x00bf Expedition Locker: migrated {receipt.MigratedIds.Count} legacy artifact stack(s)");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
        if (receipt.AccountChanged)
            await SendBalancesAsync(player, $"0x028a Expedition artifact payment (-{receipt.AccountSpent})");
        foreach (var (row, pay) in receipt.InventoryPayments)
            await SendPaymentRowAsync(player, items, row, pay);
        foreach (var pay in receipt.StashPayments)
            await SendStashPayment(player, stash, pay);
    }

    /// <summary>Spends <paramref name="amount"/> units of an Expedition currency/artifact from <see cref="ExpeditionArtifacts"/>
    /// (for the 16 artifacts) or Expedition Locker row 69 (for reroll currencies) first, then Main/Expanded inventory,
    /// then Personal Stash, syncing S→C <c>0x028a</c> and all modified inventories to the client.</summary>
    public static async Task<bool> TrySpendCurrencyAsync(Player player, uint typeHash, int amount)
    {
        if (amount <= 0) return true;
        var receipt = new SpendReceipt();
        if (IsArtifact(typeHash))
            ReconcileLegacyLockerArtifacts(player, out receipt.MigratedIds);

        bool paid = false;
        Saves.Atomically(() =>
        {
            paid = TrySpendInTransaction(player, [(typeHash, (uint)amount)], receipt);
        });
        if (!paid)
        {
            if (receipt.MigratedIds.Count > 0)
                await SendSpendReceiptAsync(player, new SpendReceipt { MigratedIds = receipt.MigratedIds, AccountChanged = true });
            return false;
        }
        await SendSpendReceiptAsync(player, receipt);
        return true;
    }

    static async Task SendPaymentRowAsync(Player player, PlayerInventories items, byte row, PlayerInventories.Payment? pay)
    {
        if (pay is null || (pay.Removed.Count == 0 && pay.Changed.Count == 0) || !CanSend(player)) return;
        try
        {
            await Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row),
                    [.. pay.Removed, .. pay.Changed.Select(c => c.Id)], pay.Changed),
                $"0x00bf inventory {PlayerInventories.InventoryId(row)}: Expedition payment");
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
    }
}
