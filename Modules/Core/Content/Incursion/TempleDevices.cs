using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Incursion;

/// <summary>Server-held button currency for the Locus of Corruption and Doryani's Institute (13-items § Temple).
/// Only the map owner gets a live window. A currency item alone is never authority to use the device.</summary>
static class TempleDevices
{
    // Inventories 38 (DONOTUSE5) is an unused crafting inventory, separate from the Vaal Ruins' character charge.
    const byte Row = 38;
    const byte GemUi = 0x1b;
    static readonly uint Inventory = PlayerInventories.InventoryId(Row);

    sealed record Device(PlacedTileObject At, string Currency, int Reach);
    sealed record Window(InstanceState Area, uint Id, Device Device, uint Token);
    static readonly ConditionalWeakTable<Player, Window> Windows = new();

    public static void Register(string owner)
    {
        GameEvents.InventoryPick.Add(owner, (_, pick) => Task.FromResult(pick.InventoryId == Inventory));
        GameEvents.InventoryPlace.Add(owner, (_, place) => Task.FromResult(place.InventoryId == Inventory));
        GameEvents.InventoryItemAction.Add(owner, (_, action) => Task.FromResult(action.InventoryId == Inventory));
        GameEvents.RowHoldsItems.Add(owner, (_, row) => row == Row);
        GameEvents.InventoryRefusal.Add(owner, (_, row, _) => row == Row ? "the Temple altar's slot" : null);
        GameHooks.HeldCurrency.Add(owner, Authorize);
        GameEvents.PlayerLeaving.Add(owner, (player, _) =>
        {
            if (Windows.Remove(player)) Clear(player);
            return Task.CompletedTask;
        });
    }

    static void Clear(Player player)
    {
        var items = ItemsOf(player);
        foreach (var held in items.Items(Row).ToArray())
            if (ItemsFor(player).ByHash(held.Item.TypeHash)?.Id is VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt)
                items.Remove(Row, held.Id);
    }

    internal static bool ActiveOwner(Player player) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.PendingTransfer is null
        && TempleRun.IsTemple(player) && string.Equals(MapRunOf(player)?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<(PlacedTileObject At, QuestObjectTypes.Info Info, string Currency)> Plan(ServerLevels.Level level)
    {
        // Both .ot files have the Vaal Ruins device's exact component order, object_size and built-in model.
        if (QuestObjectTypes.Find("Metadata/Terrain/Act2/Area11Level1/Objects/CorruptionDevice") is not { } altar) yield break;
        foreach (var at in level.RoomObjects)
        {
            string? currency = at.Type switch
            {
                "Metadata/Terrain/Leagues/Incursion/Objects/CorruptionRoomDevice2" => VaalCorruption.TempleCorrupt,
                "Metadata/Terrain/Leagues/Incursion/Objects/GemRoomDevice" => VaalCorruption.TempleGemCorrupt,
                _ => null,
            };
            if (currency is not null) yield return (at, altar with { Type = at.Type }, currency);
        }
    }

    public static async Task Open(Player player, uint id, PlacedTileObject at, int reach, string currency)
    {
        if (!ActiveOwner(player) || player.Instance.ChestOpened(at.X, at.Y) || ItemsFor(player).Find(currency) is not { } type) return;
        var items = ItemsOf(player);
        var held = items.Items(Row);
        if (held.Any(i => ItemsFor(player).ByHash(i.Item.TypeHash)?.Id is not (VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt))) return;
        List<uint> gone = [.. held.Select(i => i.Id)];
        Clear(player);
        var token = items.Add(Row, 0, 0, ItemCatalog.Create(type));
        Windows.AddOrUpdate(player, new(player.Instance, id, new(at, currency, reach), token.Id));
        await Send(player, InstanceItems.InventoryChange(Inventory, items.NextRevision(Row), gone, [token]),
            $"0x00bf {at.Type}: {currency} in row {Row}");
        bool gem = currency == VaalCorruption.TempleGemCorrupt;
        await Send(player, InstanceWaypoints.OpenUi(gem ? GemUi : InstanceWaypoints.IncursionCorruptionUi, gem ? 0u : 1u, Inventory),
            $"0x007b open {at.Type}");
    }

    static Func<Task>? Authorize(Player player, ItemMoves.Spot source, InventoryItem currency)
    {
        if (source.Tab is not null || source.Row != Row || !ActiveOwner(player)
            || !Windows.TryGetValue(player, out var window) || window.Area != player.Instance
            || source.Id != window.Token || currency.Id != source.Id
            || ItemsFor(player).ByHash(currency.Item.TypeHash)?.Id != window.Device.Currency) return null;
        var at = window.Device.At;
        if (window.Area.ChestOpened(at.X, at.Y) || !player.Area.Objects.Has(window.Id)
            || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (at.X, at.Y), window.Device.Reach)) return null;
        return async () =>
        {
            Windows.Remove(player);
            if (window.Area.OpenChest(at.X, at.Y) && player.Instance == window.Area)
                await SendWorldRemoval(player, window.Id, $"{at.Type} spent");
        };
    }
}
