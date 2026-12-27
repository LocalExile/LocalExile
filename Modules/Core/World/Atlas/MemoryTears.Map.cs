using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The map in Eagon's window (inventory <c>MemoryLineMaps1</c>): the active Memory Line's next map, made when he opens it.
/// It names the step's area and can be crafted there; it cannot be taken out or copied, and activating it uses it up.
/// </summary>
public static partial class MemoryTears
{
    /// <summary>Owner token in <c>Player.ModuleWindow</c> while Eagon's window is open.</summary>
    const string MemoryMapWindow = "memory-line-map";

    /// <summary>Item content of a Memory Line's map: the line and the step it was made for.</summary>
    const string MemoryMapLine = "memoryMap.line", MemoryMapStep = "memoryMap.step";

    static readonly (byte X, byte Y)[] MemoryMapCells = [(MapDevice.TopSlotX, MapDevice.TopSlotY), (0, 1), (1, 0), (1, 1)];

    public static bool IsMemoryMap(Item? item) => item?.ContentData?.ContainsKey(MemoryMapLine) == true;

    static bool IsMapOf(Item item, SavedMemoryLine line) =>
        item.ContentData?.GetValueOrDefault(MemoryMapLine) == line.LineId.ToString()
        && item.ContentData.GetValueOrDefault(MemoryMapStep) == line.CurrentStepIndex.ToString();

    static void RegisterMemoryMap(string owner)
    {
        GameEvents.InventoryPick.Add(owner, (player, pick) => Task.FromResult(
            PlayerInventories.Row(pick.InventoryId) == PlayerInventories.MemoryLineMaps
            && ItemsOf(player).Items(PlayerInventories.MemoryLineMaps).Any(i => i.Id == pick.ItemId && IsMemoryMap(i.Item))));
        GameEvents.InventoryPlacementRefusal.Add(owner, MemoryMapPlacementRefusal);
        // Currency is used on the map while the window is open; then no stash, shop or trade that could take it is.
        GameEvents.RowHoldsItems.Add(owner, (player, row) => row == PlayerInventories.MemoryLineMaps
            && (player.ModuleWindow != MemoryMapWindow || player.Trade is not null)
            && ItemsOf(player).Items(row).Any(i => IsMemoryMap(i.Item)));
        GameEvents.CurrencyRefusal.Add(owner, (player, item, currency) => IsMemoryMap(item)
            && ItemsFor(player).ByHash(currency)?.Id is CurrencyEffects.MirrorOfKalandra or CurrencyEffects.ReflectingMist
                or CurrencyEffects.OrbOfChance
            ? "a Memory Line's map cannot be copied or made unique" : null);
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
        var (gone, added) = Saves.Atomically(() =>
        {
            var line = LoadLines(data).FirstOrDefault();
            var gone = new List<uint>();
            bool kept = false;
            foreach (var map in items.Items(row).Where(i => IsMemoryMap(i.Item)).ToList())
            {
                if (!kept && line is not null && IsMapOf(map.Item, line)) kept = true;
                else if (items.Remove(row, map.Id) is not null) gone.Add(map.Id);
            }
            if (kept || line is null || NewMemoryMap(player, line) is not { } made) return (gone, (InventoryItem?)null);
            var held = items.Items(row);
            foreach (var (x, y) in MemoryMapCells)
                if (!held.Any(i => i.X == x && i.Y == y)) return (gone, items.Add(row, x, y, made));
            return (gone, null);
        });
        if (gone.Count == 0 && added is null) return;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row),
            gone, added is null ? [] : [added]), $"0x00bf Memory Line map device: {gone.Count} old map(s) out, {(added is null ? "none" : $"item {added.Id}")} in");
    }

    // The base is the line type's tier (MemoryLineType.Tier). [ESTIMATE] It starts as a normal, identified map.
    static Item? NewMemoryMap(Player player, SavedMemoryLine line)
    {
        if (StepArea(line) is not { } area
            || ItemsFor(player).Find($"Metadata/Items/Maps/MapKeyTier{area.Tier}") is not { Supported: true } type) return null;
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

    /// <summary>The affixes, scarabs and fragments the line's map is opened with, or null with the reason in the request.</summary>
    static MapMods? MemoryMapMods(MapOpening request, MapDevice.MapArea area)
    {
        if (request.Slots.Count(s => s.IsMap) > 1)
        {
            request.Reason = "Take your own map out of Eagon's Map Device first.";
            return null;
        }
        if (request.Opening is { } opening) return opening.Mods;
        // The device check plays a map on the selected Atlas layout and refuses it where that layout needs its own key.
        // The memory opens another area, so only a refusal after that check, or one of the fragments, stands.
        if (MapDevices.Check(request.Slots, CharacterName(request.Player), Items.Mods, out _, player: request.Player) is not null) return null;
        if (!MapDevices.Runs.FragmentsAllowed([.. request.Slots.Where(s => !s.IsMap)], area.Level, out string why))
        {
            request.Reason = why;
            return null;
        }
        var mods = MapDevices.Runs.Of(request.Slots, Items.Mods);
        if (mods.FragmentCount == 0
            || global::Game.AtlasStats(request.Player).GetValueOrDefault(Stat.MapDeviceCannotAugmentMapsWithFragments) <= 0) return mods;
        request.Reason = "Unwavering Vision prevents augmenting Maps with Scarabs or Fragments.";
        return null;
    }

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

    /// <summary>The device consumes the other slots; the line's map leaves once the activation succeeded.</summary>
    static void KeepMemoryMap(MapOpening request, bool used)
    {
        request.ConsumeSlots = [.. (request.ConsumeSlots ?? Enumerable.Range(0, request.Slots.Count))
            .Where(i => !IsMemoryMap(request.Slots[i].SourceItem))];
        if (!used) return;
        request.OnActivated.Add(async (player, _) =>
        {
            const byte row = PlayerInventories.MemoryLineMaps;
            var items = ItemsOf(player);
            uint[] gone = [.. items.Items(row).Where(i => IsMemoryMap(i.Item)).Select(i => i.Id).Where(id => items.Remove(row, id) is not null)];
            if (gone.Length > 0)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), gone, []),
                    "0x00bf Memory Line map device: its map was opened");
        });
    }
}
