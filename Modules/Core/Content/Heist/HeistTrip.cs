using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>A single-use contract instance. The ticket carries the signed wing and the original
/// mission slot; the owner commits payment only after reaching a generated, playable instance.</summary>
static class HeistTrip
{
    const string StateKey = "Heist.contract", Paid = "Heist.signed", Portal = "Heist.portal";
    const string Slot = "Heist.slot", Payload = "Heist.payload", Cost = "Heist.cost";
    static readonly ConditionalWeakTable<MapDevice.Run, HeistContractPlan> Plans = new();

    static HeistContractPlan? Plan(MapDevice.Run? run)
    {
        if (run?.ContentData?.GetValueOrDefault(StateKey) is not { } hex) return null;
        if (Plans.TryGetValue(run, out var existing)) return existing;
        var plan = HeistContractPlan.Restore(run.Area.Id, (byte)run.Area.Level, Convert.FromHexString(hex));
        if (plan is not null) Plans.AddOrUpdate(run, plan);
        return plan;
    }

    public static bool IsOwner(Player player) =>
        string.Equals(MapRunOf(player)?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    public static HeistContractPlan? Current(Player player) =>
        player.Instance.HasState(Paid) ? Plan(MapRunOf(player)) : null;
    public static void MarkPaid(Player player) => player.Instance.SetState(Paid);

    // Extra doorway overlays follow the wing rooms in e.g. the Laboratory and the Courts.
    // The encounter and guard slots address only the initial room placements.
    public static IReadOnlyList<PlacedRoom> Rooms(Player player)
    {
        if (Plan(MapRunOf(player)) is not { } plan || player.Layout.Level?.Records.ElementAtOrDefault(2)?.Rooms is not { } rooms)
            return [];
        return rooms.Count == plan.Route.Rooms.Count ? rooms : rooms.Take(plan.Route.Rooms.Count).ToArray();
    }

    public static (int X, int Y)? Door(Player player, int index)
    {
        var placed = Rooms(player);
        if (Current(player) is not { } plan || index <= 0 || index >= plan.Route.Rooms.Count || index >= placed.Count)
            return null;
        var room = plan.Route.Rooms[index];
        if (room.Entry is not { } entry) return null;
        var origin = plan.Route.Rooms[room.Parent].Origin;
        int Tile(int c, int from, int parent, int width) =>
            3 + 6 * (c - from) + 3 * (Math.Clamp(c, parent, parent + (width - 1) / 6 - 1) - c);
        return ((placed[index].X + Tile(entry.X, room.Origin.X, origin.X, placed[room.Parent].Width)) * 23 + 11,
            (placed[index].Y + Tile(entry.Y, room.Origin.Y, origin.Y, placed[room.Parent].Height)) * 23 + 11);
    }

    static bool Ready(ServerLevels.Level? level, HeistContractPlan plan) =>
        level is { Start: not null, Records.Count: 3 } && level.Records[2].Rooms.Count >= plan.Route.Rooms.Count
        && level.Exits.Count(e => e is { Kind: ExitKind.Teleport, Target: not null, Enabled: true }) == 2;

    public static async Task<bool> Start(IModuleContext module, Player player, HeistContractPlan plan,
        InventoryItem entry, int cost, IReadOnlyDictionary<uint, int> stats)
    {
        var state = plan.State();
        if (player.PendingTransfer is not null || plan.Seed == 0
            || !LevelGenerator.ProvidesLayout(HeistTables.HeistPluginId, state)
            || AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is not { } plugin
            || AreaTransitionCatalog.HashOf(plan.Area) is not { } area
            || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is null) return false;
        uint seed = ServerLevels.PlayableSeed(plan.Area, plan.Seed, plan.AreaLevel, null, 60, [(plugin, state)]);
        if (!Ready(ServerLevels.For(plan.Area, seed, plan.AreaLevel), plan)) return false;
        var destination = new MapDevice.MapArea(area, plan.Area, AreaTransitionCatalog.NameOf(area) ?? plan.Area, 0)
            { Level = plan.AreaLevel };
        var mods = new MapMods(stats) { MapRarity = entry.Item.Rarity, Corrupted = entry.Item.Corrupted };
        var run = new MapDevice.Run(CharacterName(player), destination, mods)
        {
            Atlas = false,
            ContentData = new Dictionary<string, string>
            {
                [StateKey] = Convert.ToHexString(state), [Slot] = entry.Id.ToString(), [Cost] = cost.ToString(),
                [Payload] = Convert.ToHexString(entry.Item.Payload()),
            },
        };
        Plans.Add(run, plan);
        module.Log($"{run.Owner}: signing contract {plan.ContractRow}, {plan.Area} level {plan.AreaLevel}, seed {plan.Seed}, "
            + $"rogue {plan.Wing.Crew[0]}, objective {plan.Objective}, {cost} Markers due on arrival");
        await ChangeArea(player, new PendingTransfer(area, 0, New: true, AtSpawn: true)
        {
            Map = run, Seed = seed, TransitionType = InstanceTransfer.TransitionMapPortal,
        }, "Heist contract");
        return true;
    }

    public static void Register(IModuleContext module)
    {
        var id = module.Manifest.Id;
        InstanceEvents.TerrainPluginStates.Add(id, request => Plan(request.Map) is { } plan
            && request.Area == request.Map!.Area.Hash16 && AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is { } plugin
            ? [(plugin, plan.State())] : null);
        GameEvents.PortalBlocked.Add(id, player => Plan(MapRunOf(player)) is not null);
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            var run = MapRunOf(player);
            if (Plan(run) is not { } plan || run!.ContentData is not { } data
                || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } hub) return;
            if (!Ready(player.Layout.Level, plan) || !HeistWingEncounter.Supported(player, plan)
                || !await AddPortal(player, hub)
                || (!player.Instance.HasState(Paid) && (!IsOwner(player)
                    || !await HeistPlanning.Pay(player, plan, uint.Parse(data[Slot]), data[Payload], int.Parse(data[Cost])))))
            {
                module.Log($"{CharacterName(player)}: contract not admitted in {plan.Area} seed {player.Seed}");
                await PlayerOf(player).Tell("Unable to start that Heist. No payment taken.");
                await Return(player, hub);
            }
        });
        // The world create is queued for a frame. Repeat its standalone entry after the client finishes loading.
        GameEvents.MessagesHandled.Add(id, async (player, messages) =>
        {
            if (messages.Contains(InstanceProtocol.ClientLoadedId) && Current(player) is not null
                && player.Instance.ContentState.TryGetValue(Portal, out var value)
                && uint.TryParse(value, out uint portal) && AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } hub)
                await ListStandingPortal(player, portal, hub, "Heist extraction");
        });
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (Current(player) is null || !player.Instance.ContentState.TryGetValue(Portal, out var value)
                || value != use.TargetId.ToString()) return false;
            if (player.PlayerLife == 0 || player.LeavingArea || player.PendingTransfer is not null
                || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } hub) return true;
            var (x, y) = PortalAt(player);
            if (!await WorldOf(player).WalkUpTo(x, y, 10, at)) return true;
            if (!HeistWingEncounter.CanReturn(player))
            {
                await PlayerOf(player).Tell("Make room in your inventory for the reward before leaving.");
                return true;
            }
            await HeistWingEncounter.Leave(player);
            await Return(player, hub);
            return true;
        });
    }

    static (int X, int Y) PortalAt(Player player)
    {
        var (x, y, _) = player.Layout.Level!.Start!.Value;
        return player.Layout.Near((x + 8, y));
    }

    static async Task<bool> AddPortal(Player player, ushort hub)
    {
        var contents = player.Instance.ContentState;
        if (!contents.TryGetValue(Portal, out var saved) || !uint.TryParse(saved, out uint id)
            || !player.Area.Objects.Has(id))
        {
            var (x, y) = PortalAt(player);
            id = player.Instance.World.TakeObjectId();
            await ListStandingPortal(player, id, hub, "Heist extraction");
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                new MapPortalObject(x, y, -1, MapPortalType, Open: 1, Rotation: player.PortalRotationRadians).Blob()),
                $"0x02bb Heist extraction portal 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false)) return false;
            contents[Portal] = id.ToString();
        }
        return true;
    }

    static async Task Return(Player player, ushort hub) =>
        await ChangeArea(player, new PendingTransfer(hub, 0, false, AtSpawn: true)
            { TransitionType = InstanceTransfer.TransitionMapPortal }, "Heist extraction");
}
