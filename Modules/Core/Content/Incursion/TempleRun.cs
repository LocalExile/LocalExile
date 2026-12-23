using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Incursion;

/// <summary>Both Alva and the device carry the same plan in the run, including for a party member entering first.</summary>
static class TempleRun
{
    public const string Chronicle = "Metadata/Items/Incursion/ItemisedTemple";
    const string ContentKey = "Incursion.temple";
    const string InvalidPlan = "This temple plan cannot be opened.";
    const string AlreadyUsed = "You do not have a completed temple plan.";

    public static bool IsTemple(Player player) => MapRunOf(player)?.ContentData?.ContainsKey(ContentKey) == true;

    static MapDevice.MapArea? Destination(IncursionTempleData data)
    {
        if (IncursionTables.TemplePluginId is null || data.AreaLevel is < 1 or > 100
            || data.Rooms is not { Count: IncursionTemple.RoomNodes } || data.Connections >> IncursionTemple.DoorNodes != 0
            || data.Rooms.Any(hash => IncursionTables.RoomMods(hash) is null)
            || IncursionTables.TempleArea((int)data.AreaLevel) is not { } area || !ServerLevels.IsSupported(area.Id)) return null;
        return area;
    }

    // IncursionRooms.Mods has fixed values. Apply each room once as unscaled implicit area stats.
    static MapMods Mods(Player player, IncursionTempleData plan, MapMods source)
    {
        bool hardMode = LeagueFor(player).HardMode;
        var mods = ItemsFor(player).Mods;
        var stats = new Dictionary<uint, int>(source.Stats);
        foreach (ushort hash in plan.Rooms)
            foreach (int row in IncursionTables.RoomMods(hash, hardMode)!)
                if (mods.Row(row) is { } mod)
                    foreach (var stat in mod.Stats)
                        if (stat.Min != 0) stats[stat.Id] = stats.GetValueOrDefault(stat.Id) + stat.Min;
        return new MapMods(stats) { Implicit = stats };
    }

    public static bool Opening(MapOpening request)
    {
        if (!request.Slots.Any(s => s.BaseId == Chronicle)) return false;
        if (request.Opening is not { } opening) return true;
        if (request.Campaign || request.Slots.Count != 1 || request.Slots[0].SourceItem?.IncursionTemple is not { } data
            || Destination(data) is not { } area)
        {
            request.Opening = null;
            request.Reason = InvalidPlan;
            return true;
        }
        var content = opening.ContentData?.ToDictionary() ?? [];
        content[ContentKey] = JsonSerializer.Serialize(data);
        request.Opening = opening with { Area = area, Mods = Mods(request.Player, data, opening.Mods), ContentData = content };
        return true;
    }

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        if (IncursionTables.TemplePluginId is not { } plugin
            || request.Map?.ContentData?.GetValueOrDefault(ContentKey) is not { } text) return null;
        try
        {
            if (JsonSerializer.Deserialize<IncursionTempleData>(text) is not { } data
                || Destination(data)?.Hash16 != request.Area || data.AreaLevel != request.Map.Area.Level) return null;
            return [(plugin, IncursionTempleGeneration.EncodeState(data.Rooms, data.Connections))];
        }
        catch (JsonException) { return null; }
    }

    // While a device is opening, reject a second redemption even from a replacement connection.
    static readonly ConcurrentDictionary<string, byte> Redemption = new(StringComparer.OrdinalIgnoreCase);

    public static async Task Redeem(Player player, bool itemise, Func<Task> playOpening)
    {
        string name = CharacterName(player);
        if (!Redemption.TryAdd(name, 0)) return;
        try { await UsePlan(player, itemise, playOpening); }
        finally { Redemption.TryRemove(name, out _); }
    }

    static async Task UsePlan(Player player, bool itemise, Func<Task> playOpening)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.PendingTransfer is not null) return;
        var world = WorldOf(player);
        var saved = IncursionEncounter.ReadTemplePlan(player);
        if (IncursionTemple.FromJson(saved) is not { IsOpen: true } temple)
        {
            await PlayerOf(player).Tell(AlreadyUsed);
            return;
        }

        int level = temple.AreaLevel;
        var data = temple.ItemData(level, AreaRng(player), randomizeTiers: false);
        if (Destination(data) is not { } area
            || IncursionTemple.Create(Guid.NewGuid().ToString(), level) is not { } next)
        {
            await PlayerOf(player).Tell(InvalidPlan);
            return;
        }

        // Snapshot best legacy CharacterData plan BEFORE AccountData.Change so cross-character redemption matches ReadTemplePlan.
        string? legacyPlan = IncursionEncounter.ReadBestLegacyTemplePlan(CharacterName(player), player.Character.League);
        bool Reset() => world.AccountData.Change(IncursionEncounter.TempleKey,
            old => (old ?? legacyPlan) == saved ? next.ToJson() : null);
        if (!itemise)
        {
            var content = new Dictionary<string, string> { [ContentKey] = JsonSerializer.Serialize(data) };
            var mods = Mods(player, data, MapMods.None);
            await world.NpcClose("Alva opens the Temple of Atzoatl");
            // Use the device's shared portals in a hideout or the Karui Shores. An existing map keeps its portals.
            bool available = MapDeviceHere(player) is { Campaign: false }
                && (OwnHideout(player) || player.Layout.Id == MapDevice.EndgameTownArea)
                && await MissionDeviceAvailable(player);
            if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || IncursionEncounter.ReadTemplePlan(player) != saved) return;
            if (available && MapDevice.OpenPortalsFromDevice is { } open)
            {
                if (await open(player, area, mods, content, MapDevice.PortalCount) is not { } opened)
                {
                    await PlayerOf(player).Tell(InvalidPlan);
                    return;
                }
                if (!Reset())
                {
                    MapDevice.Close(opened.Owner, opened.Run);
                    await PlayerOf(player).Tell(AlreadyUsed);
                    return;
                }
                await IncursionEncounter.SyncTempleFlags(player, false);
                await playOpening();
                return;
            }
            var at = player.Walk.Position(AreaTime(player));
            var run = new MapDevice.Run(CharacterName(player), area, mods,
                ReturnTo: new(player.Layout.Hash, player.InstanceNumber, at.X, at.Y))
            {
                Atlas = false,
                DirectEntry = true,
                ContentData = content,
            };
            await playOpening();
            // TravelToAsync queues the transfer. Only its completion knows whether the destination accepted it.
            await world.TravelToAsync(new PendingTransfer(area.Hash16, 0, New: true, AtSpawn: true)
            {
                Map = run,
                TransitionType = InstanceTransfer.TransitionMapPortal,
                Done = response => { if (response.Ok && response.Area == area.Hash16) Reset(); },
            }, "Temple of Atzoatl");
            return;
        }

        if (ItemsFor(player).Find(Chronicle) is not { Supported: true } type)
        {
            await PlayerOf(player).Tell(InvalidPlan);
            return;
        }
        var item = ItemCatalog.Create(type, random: AreaRng(player)) with
        {
            ItemLevel = (byte)level, Identified = true, IncursionTemple = data,
        };
        const byte row = PlayerInventories.MainInventory;
        var items = ItemsOf(player);
        InventoryItem? placed = null;
        var refusal = Saves.Atomically<string?>(() =>
        {
            if (items.FreeCell(row, type.Width, type.Height, ShapeOf) is not { } cell) return "Your inventory is full.";
            if (!Reset()) return AlreadyUsed;
            placed = items.Add(row, cell.X, cell.Y, item);
            return null;
        });
        if (refusal is not null)
        {
            await PlayerOf(player).Tell(refusal);
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
            items.NextRevision(row), [], [placed!]), "Chronicle of Atzoatl");
        await world.NpcClose("Alva itemises the temple");
        await IncursionEncounter.SyncTempleFlags(player, false);
    }
}
