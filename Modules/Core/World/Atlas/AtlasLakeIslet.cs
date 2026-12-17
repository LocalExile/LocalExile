using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using System.Buffers.Binary;
using System.Text.Json;

namespace GameServer.Modules.Atlas;

public static partial class AtlasAnomalies
{
    const uint LakeInventory = 0x7b43;
    const string ReflectionKey = "Atlas/reflection";
    static string LakeInventoryKey(Player p) => ReflectionKey + "/" + p.Id;

    static InventoryItem[] Reflections(Player p) => p.Instance.ContentState.TryGetValue(ReflectionKey, out var saved)
        ? [.. JsonSerializer.Deserialize<CharacterSaves.SavedPlacement[]>(saved, OfferJson)!
            .Select(i => new InventoryItem(i.Id, i.X, i.Y, CharacterSaves.FromSaved(i.Item, ItemsFor(p))))]
        : [];

    // 0x140586130 binds columns 0 and 1 of the given manager-0 inventory. In generated mode
    // (requiresItem=false), empty + writable enables Reflect, remove-only enables taking one.
    static async Task ShowReflection(Player p)
    {
        if (p.Instance.SetState(LakeInventoryKey(p)))
        {
            var choices = Reflections(p);
            await Send(p, InstanceInventories.AddInventory(LakeInventory, new(26, 0x33, 2, 1), items: choices,
                flags: choices.Length == 0 ? (byte)0 : InstanceInventories.FlagNotWritable), "0x00c0 LakeCraftingInventory");
        }
        await Send(p, InstanceWaypoints.OpenUi(LakeUi, LakeInventory), "0x007b LakeCraftingWindow");
    }

    static bool LakeOpen(Player p) => p.Instance.HasState(LakeInventoryKey(p)) && !p.Instance.HasState(BenchKey)
        && Fixtures(p) is [var at] && at.Type == ReflectingMistPath && AtBench(p, at);

    // ClientLakeCrafting.PerformCraft (0x141740880): subtype 0, u32 LE inventory id.
    static async Task<bool> ReflectAtLake(Player p, byte[] bytes)
    {
        if (p.Layout.Id != ReflectingMistArea || bytes is not [_, _, LakeRules, 5, 0, _, _, _, _]) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(5)) != LakeInventory || !LakeOpen(p)
            || p.Instance.ContentState.ContainsKey(ReflectionKey) || ItemsOf(p).Items(PlayerInventories.Cursor).Count != 0) return true;
        var rng = AreaRng(p);
        var catalog = ItemsFor(p);
        // The currency chance is an estimate. Resolve it once when the bench is used.
        if (catalog.Find("Metadata/Items/Currency/ReflectiveMist") is { Supported: true } mist && rng.Next(4) == 0)
        {
            if (!p.Instance.SetState(BenchKey)) return true;
            var location = p.Walk.Position(AreaTime(p));
            var ground = new WorldItemObject(location.X, location.Y, ItemCatalog.Create(mist) with { ItemLevel = 83, StackSize = 1 });
            uint id = p.Instance.Ground.Add(ground, p);
            await SendGroundItem(p, id, ground, "Lake Islet Reflecting Mist currency", justDropped: true);
            await CloseAnomalyBench(p);
            await SendWorldDestroy(p, Fixtures(p)[0].Id, "Reflecting Mist spent");
            return true;
        }
        var rolls = RollsFor(p);
        var pool = catalog.All.Where(t => t.Class is "Ring" or "Amulet" && t.DropLevel <= OfferLevel
            && t.CanBeMirrored && !t.Unmodifiable && !t.Components.Contains("Sockets") && ItemDrops.Droppable(t)).ToArray();
        if (pool.Length == 0) return true;
        // Estimate the base distribution with the regular level-weighted jewellery pool.
        var type = ItemDrops.PickLevelWeighted(pool, OfferLevel, rng);
        var rare = rolls.Roll(ItemCatalog.Create(type) with { ItemLevel = OfferLevel }, ItemRarity.Rare, rng) with { Identified = true };
        if (rolls.ReflectRefusal(rare) != null) return true;
        var (first, second) = rolls.Reflect(rare, rng);
        CharacterSaves.SavedPlacement[] pair =
        [
            new(ItemsOf(p).NewItemId(), 0, 0, CharacterSaves.ToSaved(first, catalog.Mods)),
            new(ItemsOf(p).NewItemId(), 1, 0, CharacterSaves.ToSaved(second, catalog.Mods)),
        ];
        if (!p.Instance.ContentState.TryAdd(ReflectionKey, JsonSerializer.Serialize(pair, OfferJson))) return true;
        await Send(p, InstanceItems.InventoryChange(LakeInventory, 1, [], Reflections(p)), "0x00bf mirrored pair");
        await Send(p, InstanceInventories.InventoryPermissions(LakeInventory, notWritable: true), "0x00c2 select a reflection");
        return true;
    }

    // Ctrl-click (0x14216ed10 → 0x141f9a550) gives the item id, flags, inventory and direction.
    static Task<bool> QuickReflection(Player p, byte[] bytes) =>
        p.Layout.Id == ReflectingMistArea && bytes.Length == 12 && bytes[11] == 0
            && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(7)) == LakeInventory
        ? ChooseReflection(p, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)), quick: true)
        : Task.FromResult(false);

    static async Task<bool> ChooseReflection(Player p, uint item, bool quick)
    {
        if (!LakeOpen(p)) return true;
        var pair = Reflections(p);
        if (pair.FirstOrDefault(i => i.Id == item) is not { } pick) return true;
        var items = ItemsOf(p);
        if (items.Items(PlayerInventories.Cursor).Count != 0) return true;
        byte row = quick ? PlayerInventories.MainInventory : PlayerInventories.Cursor;
        var cell = items.FreeCell(row, 1, 1, ShapeOf);
        if (cell == null && quick && ExpandedInventoryGranted(p))
        {
            row = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(row, 1, 1, ShapeOf);
        }
        if (cell is not { } at)
        {
            await PlayerOf(p).Tell("Not enough room in your inventory for this item.");
            return true;
        }
        if (SpendBench(p.Instance, () => items.Add(row, at.X, at.Y, pick.Item)) is not { } received) return true;
        p.Instance.ContentState.TryRemove(ReflectionKey, out _);
        // The native window holds its inventory after 0xc1. Empty both cells first so it
        // cannot display or request the other reflection after the choice is spent.
        await Send(p, InstanceItems.InventoryChange(LakeInventory, 2, [.. pair.Select(i => i.Id)], []),
            "0x00bf clear both reflections");
        await CloseAnomalyBench(p);
        await Send(p, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], [received]),
            "0x00bf keep one reflection");
        await SendWorldDestroy(p, Fixtures(p)[0].Id, "Reflecting Mist spent");
        await GameEvents.RunInventoryChanged(p, row);
        return true;
    }
}
