using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The map in Eagon's window (inventory <c>MemoryLineMaps1</c>): the active Memory Line's next map, made when he opens
/// it. It names the step's area and can be crafted there. It cannot be taken out or copied, and activating the device
/// uses it up with the scarabs and fragments beside it.
/// </summary>
public static partial class MemoryTears
{
    /// <summary>Owner token in <c>Player.ModuleWindow</c> while Eagon's window is open.</summary>
    const string MemoryMapWindow = "memory-line-map";

    /// <summary>Item content of a Memory Line's map: the line and the step it was made for.</summary>
    const string MemoryMapLine = "memoryMap.line", MemoryMapStep = "memoryMap.step";

    static readonly (byte X, byte Y)[] MemoryMapCells =
        [(MapDevice.TopSlotX, MapDevice.TopSlotY), (0, 1), (1, 0), (1, 1)];

    public static bool IsMemoryMap(Item? item) => item?.ContentData?.ContainsKey(MemoryMapLine) == true;

    static bool IsMapOf(Item item, SavedMemoryLine line) =>
        item.ContentData?.GetValueOrDefault(MemoryMapLine) == line.LineId.ToString()
        && item.ContentData.GetValueOrDefault(MemoryMapStep) == line.CurrentStepIndex.ToString();

    static void RegisterMemoryMap(string owner)
    {
        GameEvents.InventoryPick.Add(owner, (player, pick) => Task.FromResult(
            PlayerInventories.Row(pick.InventoryId) == PlayerInventories.MemoryLineMaps
            && ItemsOf(player).Items(PlayerInventories.MemoryLineMaps)
                .Any(i => i.Id == pick.ItemId && IsMemoryMap(i.Item))));
        GameEvents.InventoryPlacementRefusal.Add(owner, MemoryMapPlacementRefusal);
        GameEvents.RowHoldsItems.Add(owner, (player, row) => row == PlayerInventories.MemoryLineMaps
            && !OnlyCrafting(player) && ItemsOf(player).Items(row).Any(i => IsMemoryMap(i.Item)));
        foreach (ushort click in new[] { InstanceMapDevice.MoveIntoDeviceId, InstanceMapDevice.MoveOutOfDeviceId })
            GameEvents.Packet(click).Add(owner, (player, bytes) =>
                MoveByClick(player, InstanceMapDevice.ReadItemClick(bytes).ItemId));
        GameEvents.CurrencyRefusal.Add(owner, (player, item, currency) => IsMemoryMap(item)
            && ItemsFor(player).ByHash(currency)?.Id is CurrencyEffects.MirrorOfKalandra
                or CurrencyEffects.ReflectingMist or CurrencyEffects.OrbOfChance
            ? "a Memory Line's map cannot be copied or made unique" : null);
        GameEvents.MapItemArea.Add(owner, (player, item) => IsMemoryMap(item)
            && LoadLines(WorldOf(PlayerOf(player)).AccountData).FirstOrDefault() is { } line && IsMapOf(item, line)
            ? MemoryMapArea(player, item, line) : null);
    }

    /// <summary>Whether Eagon's window is open without a trade or a sale. Only then is the row not held, so that
    /// currency can be used on the map. Opening a stash or the bench ends the window.</summary>
    static bool OnlyCrafting(Player player) =>
        player.ModuleWindow == MemoryMapWindow && player.Trade is null && player.Sale is null;

    static void CloseMemoryMapWindow(Player player)
    {
        if (player.ModuleWindow != MemoryMapWindow) return;
        player.ModuleWindow = null;
        player.ModuleWindowAnchor = null;
    }

    /// <summary>Ctrl + click while Eagon's window is open. The client sends the same message as with the hideout's map
    /// device open, so the open window says which slots are meant. False when it is not this window.</summary>
    static async Task<bool> MoveByClick(Player player, uint itemId)
    {
        if (player.ModuleWindow != MemoryMapWindow) return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !OnlyCrafting(player)) return true;
        const byte device = PlayerInventories.MemoryLineMaps, main = PlayerInventories.MainInventory;
        var items = ItemsOf(player);
        string why = "not in the inventory or the device";
        var move = Saves.Atomically<(byte From, byte To, InventoryItem Placed)?>(() =>
        {
            byte from = items.Items(device).Any(i => i.Id == itemId) ? device : main, to = from == main ? device : main;
            if (items.Items(from).FirstOrDefault(i => i.Id == itemId) is not { } item
                || ShapeOf(item.Item) is not { } shape) return null;
            (byte X, byte Y)? cell;
            if (to == main)
            {
                why = "the Memory Line's map stays in the device";
                if (IsMemoryMap(item.Item)) return null;
                cell = items.FreeCell(main, shape.Width, shape.Height, ShapeOf);
            }
            else
            {
                why = $"{shape.Class} does not go in the memory line map device";
                if (!PlayerInventories.AcceptsItem(device, item.Item.TypeHash, shape.Class, player)) return null;
                var held = items.Items(device);
                why = "the Memory Line has its own map";
                if (ItemsFor(player).ByHash(item.Item.TypeHash) is { } type && CurrencyEffects.IsMap(type)
                    && held.Any(i => IsMemoryMap(i.Item))) return null;
                cell = null;
                foreach (var (x, y) in MemoryDeviceCells(player))
                    if (!held.Any(i => i.X == x && i.Y == y)) { cell = (x, y); break; }
            }
            why = "no room";
            if (cell is not { } at || items.Remove(from, itemId) is not { } taken) return null;
            return (from, to, items.Put(to, taken with { X = at.X, Y = at.Y }));
        });
        if (move is not { } moved)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Ctrl + click item {itemId} "
                + $"on the Memory Line map device: refused ({why})");
            return true;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
            items.NextRevision(moved.From), [itemId], []),
            $"0x00bf Memory Line map device, Ctrl + click: item {itemId} leaves row {moved.From}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
            items.NextRevision(moved.To), [], [moved.Placed]),
            $"0x00bf Memory Line map device, Ctrl + click: item {itemId} into row {moved.To} "
            + $"at ({moved.Placed.X}, {moved.Placed.Y})");
        await GameEvents.RunInventoryChanged(player, moved.From);
        await GameEvents.RunInventoryChanged(player, moved.To);
        return true;
    }

    /// <summary>The device's cells in the order a click fills them; the last two are unlocked later.</summary>
    static IEnumerable<(byte X, byte Y)> MemoryDeviceCells(Player player)
    {
        foreach (var cell in MemoryMapCells) yield return cell;
        bool sixth = player.Character.HasLeagueQuestFlag(Quests.League.Unlocked6thMapDeviceSlot);
        if (sixth || player.Character.HasLeagueQuestFlag(Quests.League.Unlocked5thMapDeviceSlot)) yield return (2, 0);
        if (sixth) yield return (2, 1);
    }

    static string? MemoryMapPlacementRefusal(InventoryPlacement placement)
    {
        if (placement.Row != PlayerInventories.MemoryLineMaps) return null;
        if (IsMemoryMap(placement.Replaced?.Item)) return "the Memory Line's map stays in the device";
        return ItemsFor(placement.Player).ByHash(placement.Item.TypeHash) is { } type && CurrencyEffects.IsMap(type)
            && ItemsOf(placement.Player).Items(placement.Row).Any(i => IsMemoryMap(i.Item))
            ? "the Memory Line has its own map" : null;
    }

    /// <summary>Puts the active line's map into the device, and takes out one made for another line or step.</summary>
    static async Task PrepareMemoryMap(Player player)
    {
        const byte row = PlayerInventories.MemoryLineMaps;
        var items = ItemsOf(player);
        var data = WorldOf(PlayerOf(player)).AccountData;
        var (gone, added, full) = Saves.Atomically(() =>
        {
            var line = LoadLines(data).FirstOrDefault();
            var gone = new List<uint>();
            bool kept = false;
            foreach (var map in items.Items(row).Where(i => IsMemoryMap(i.Item)).ToList())
            {
                if (!kept && line is not null && IsMapOf(map.Item, line)) kept = true;
                else if (items.Remove(row, map.Id) is not null) gone.Add(map.Id);
            }
            if (kept || line is null || NewMemoryMap(player, line) is not { } made)
                return (gone, (InventoryItem?)null, false);
            var held = items.Items(row);
            foreach (var (x, y) in MemoryMapCells)
                if (!held.Any(i => i.X == x && i.Y == y)) return (gone, items.Add(row, x, y, made), false);
            return (gone, null, true);
        });
        if (gone.Count > 0 || added is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                items.NextRevision(row), gone, added is null ? [] : [added]),
                $"0x00bf Memory Line map device: {gone.Count} old map(s) out, "
                + (added is null ? "none in" : $"item {added.Id} in"));
        if (full)
            await Send(player,
                InstanceChat.ChatLine("Eagon's Map Device is full. Take an item out and speak to him again."),
                "0x0017 chat line: no room for the Memory Line's map, the device is full");
    }

    // The base is the line type's tier (MemoryLineType.Tier). [ESTIMATE] It starts as a normal, identified map.
    static Item? NewMemoryMap(Player player, SavedMemoryLine line)
    {
        if (StepArea(line) is not { } area
            || ItemsFor(player).Find($"Metadata/Items/Maps/MapKeyTier{area.Tier}") is not { Supported: true } type)
            return null;
        return ItemCatalog.Create(type) with
        {
            ItemLevel = (byte)Math.Clamp(area.Level, 1, 100),
            MapKey = new MapKeyData(Area: area.Hash16),
            ContentData = new Dictionary<string, string>
            {
                [MemoryMapLine] = line.LineId.ToString(),
                [MemoryMapStep] = line.CurrentStepIndex.ToString(),
            },
        };
    }

    /// <summary>The area of the line's current step: an Atlas map, or the encounter at its end.</summary>
    static MapDevice.MapArea? StepArea(SavedMemoryLine line)
    {
        int tier = Math.Clamp(line.Tier, 14, 16);
        if (line.CurrentStepIndex >= line.TotalSteps - 1 && _areasById.TryGetValue(line.FinalAreaId, out var final))
            return new(final.Hash16, final.Id, final.Name, tier)
            {
                Level = Math.Max(final.Level, MapDevice.MapLevel(line.Tier)),
                UsesAtlas = true,
            };
        if (line.CurrentStepIndex < line.StepNodeIds.Count
            && AtlasProgress.Find(line.StepNodeIds[line.CurrentStepIndex]) is { } node
            && node.Areas.FirstOrDefault() is { } areaId && _areasById.TryGetValue(areaId, out var step))
            return new(step.Hash16, step.Id, step.Name, tier) { Level = MapDevice.MapLevel(tier), UsesAtlas = true };
        return null;
    }

    /// <summary>The step's area for its map. A Vaal Orb can raise the map's tier.</summary>
    static MapDevice.MapArea? MemoryMapArea(Player player, Item map, SavedMemoryLine line) =>
        StepArea(line) is not { } area ? null
            : ItemsFor(player).ByHash(map.TypeHash) is { } && MapDevices.Atlas?.TierOf(map.TypeHash) is int tier
                && tier > area.Tier
                ? area with { Tier = tier, Level = Math.Max(area.Level, MapDevice.MapLevel(tier)) } : area;

    /// <summary>The map's own mods with the line's stats beside its implicit ones.</summary>
    static MapMods WithLineStats(MapMods map, IReadOnlyDictionary<uint, int> line)
    {
        var stats = map.Stats.ToDictionary();
        var implicits = map.Implicit.ToDictionary();
        foreach (var (id, value) in line)
        {
            stats[id] = stats.GetValueOrDefault(id) + value;
            implicits[id] = implicits.GetValueOrDefault(id) + value;
        }
        return new(stats, map.Quality)
        {
            ExplicitMods = map.ExplicitMods, ExplicitModKinds = map.ExplicitModKinds, Implicit = implicits,
            Fragments = map.Fragments, FragmentCount = map.FragmentCount, ScarabCount = map.ScarabCount,
            ScarabKinds = map.ScarabKinds, MapRarity = map.MapRarity, Corrupted = map.Corrupted,
            AtlasFamilies = map.AtlasFamilies, ContentFlags = map.ContentFlags,
        };
    }

    /// <summary>Leaves the line's map in the device when a Memory Line item beside it is opened.</summary>
    static void KeepMemoryMap(MapOpening request) =>
        request.ConsumeSlots = [.. (request.ConsumeSlots ?? Enumerable.Range(0, request.Slots.Count))
            .Where(i => !IsMemoryMap(request.Slots[i].SourceItem))];
}
