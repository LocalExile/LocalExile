using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>Room controls and their linked terrain. A trap belongs to a wing and room,
/// even where the same job is present several times on a blueprint.</summary>
static partial class HeistHazards
{
    sealed record Panel(int Job, int Milliseconds);
    sealed record Shape(string[] Parts, StateMachineData States, Panel? Control = null, int Block = 0, int Solid = 0);
    sealed record Site(uint Id, PlacedTileObject Tile, string Name, Shape Shape, Group Group);
    sealed class Group(string key, bool escape, int door = -1)
    {
        public readonly string Key = key;
        public readonly int Door = door;
        public readonly bool Escape = escape;
        public readonly Dictionary<uint, double> NextHit = [];
        public readonly List<Site> Sites = [];
        public readonly List<Trap> Traps = [];
        public Site? Plate;
        public bool Active(InstanceState instance, bool alarm) => (!Escape || alarm) && !instance.HasState(Key);
    }
    sealed class Wing
    {
        public volatile bool Alarm;
        public readonly List<Group> Hazards = [];
        public readonly Dictionary<int, Group> Doors = [];
        public readonly Dictionary<int, Group> Turrets = [];
        public readonly Dictionary<uint, Site> Sites = [];
    }
    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly ConcurrentDictionary<int, Wing> Wings = [];
        public bool Restored;
    }
    static readonly ConditionalWeakTable<InstanceState, Area> Areas = new();

    public static bool TurretsActive(Player p, HeistContractPlan plan, int room) =>
        Areas.TryGetValue(p.Instance, out var area) && area.Wings.TryGetValue(plan.WingIndex, out var wing)
        && wing.Turrets.TryGetValue(room, out var group) && group.Active(p.Instance, wing.Alarm);

    static readonly string[] Marker = ["Positioned", "BaseEvents", "Animated", "MinimapIcon", "StateMachine"];
    static readonly string[] Prop = ["Positioned", "BaseEvents", "Animated", "StateMachine"];
    static readonly string[] Wall = [.. Prop, "TriggerableBlockage"];
    static readonly string[] Lever = ["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine",
        "TriggerableBlockage", "Transitionable"];

    static StateMachineData States(params (string Name, int Value)[] states) =>
        new(states.Select(v => v.Value).ToArray(), 0, states.Select(v => v.Name).ToArray());

    // Component order and shared-state order are part of each terrain type's wire format.
    // Only the placed variants exist in this level's type dictionary.
    static Shape? Describe(string name) => name switch
    {
        "AgilityLaserGridMarker" => new(Marker, States(("heist_lock_type", 6), ("heist_lock_secondary_type", 2),
            ("heist_locked", 2), ("laser_grid", 1), ("heist_alert", 0)), new(6, 2500)),
        "HeistPressurePlate" => new([.. Prop, "ControlZone"], States(("active", 0), ("heist_locked", 2),
            ("heist_lock_type", 6), ("laser_grid", 1), ("heist_alert", 0))),
        "Tripwire" or "Tripwire_Multi" => new([.. Prop, "Pathfinding", "Stats", "Buffs", "Life", "Actor"],
            States(("active", 1), ("heist_locked", 2), ("heist_alert", 0), ("security", 0))),
        "Disarm_LandmineMarker" => new(Marker, States(("heist_lock_type", 5), ("heist_locked", 2),
            ("heist_pick_time", 2500), ("heist_alert", 0), ("pickable", 1), ("disarmed", 0)), new(5, 2500)),
        "Disarm_Landmine" => new(["Positioned", "BaseEvents", "Animated", "Pathfinding", "Stats", "Buffs",
            "Life", "StateMachine", "Actor"], States(("armed", 1), ("explode", 0), ("disarmed", 0))),
        "CounterThaumaturgy_RunicMarker" => new(Marker, States(("heist_lock_type", 4), ("heist_locked", 2),
            ("heist_pick_time", 2500), ("heist_door", 1), ("heist_alert", 0)), new(4, 2500)),
        "CounterThaumaturgy_RunicBlocker" => new([.. Prop, "Stats", "Buffs", "Life"], States(("blocked", 1))),
        "Demolition_Marker" => new(Marker, States(("heist_door", 1), ("heist_lock_type", 3), ("heist_locked", 2),
            ("heist_pick_time", 2500), ("pickable", 1)), new(3, 2500)),
        "Strength_SmashMarker" => new(Marker, States(("heist_lock_type", 11), ("heist_locked", 2),
            ("heist_pick_time", 500)), new(1, 500)),
        "Strength_PushMarker" => new(Marker, States(("heist_lock_type", 12), ("heist_locked", 2),
            ("heist_pick_time", 5000)), new(1, 5000)),
        "Engineer_BridgeMarker" => new([.. Prop, "MinimapIcon"], States(("blight_path_object", 0), ("add_epk", 0),
            ("heist_locked", 2), ("heist_lock_type", 13)), new(8, 2500)),
        "Blocker_General" or "Engineer_BridgeBlocker" => new(Wall, States(), Block: 2),
        "Blocker_Destruction" => new(Prop, States(("blocked", 1), ("burning", 0))),
        "Blocker_Exploding" => new(Prop, States(("blocked", 1))),
        "TurretController" => new(Marker, States(("heist_lock_type", 8), ("heist_locked", 2),
            ("heist_pick_time", 2000), ("heist_alert", 0), ("drill", 2), ("pickable", 1),
            ("turret_controller", 1), ("scorch_epk", 0)), new(8, 2000), Solid: 3),
        "VentIn_NPCCatburglar" or "VentIn_NPCCatburglar_Floor" =>
            new(["Positioned", "StateMachine", "BaseEvents", "Animated"], States(("heist_locked", 2),
                ("heist_lock_type", 6), ("ventrance", 1), ("wall_vent", name.EndsWith("_Floor") ? 0 : 1)), new(6, 2500)),
        "VentOut_NPCCatburglar" or "VentOut_NPCCatburglar_Floor" =>
            new(Prop, States(("vexit", 1), ("wall_vent", name.EndsWith("_Floor") ? 0 : 1))),
        "LeverAttachedTile" => new(Lever, States(), new(-1, 0), 4),
        _ => null,
    };

    static StateMachineData Machine(Site site, bool alarm, bool active, bool cleared)
    {
        var state = site.Shape.States.Set("heist_alert", alarm ? 2 : 0).Set("security", site.Group.Escape ? 1 : 0);
        if (site.Name == "HeistPressurePlate") state = state.Set("active", cleared ? 1 : 0);
        // ventout_npccatburglar.ot plays its climb-out (wall) or emerge (floor) on vexit 0, the way the
        // entrance plays on heist_locked 0.
        if (!active) state = state.Set("heist_locked", 0).Set("pickable", 0).Set("armed", 0)
            .Set("blocked", 0).Set("disarmed", cleared ? 1 : 0).Set("vexit", 0);
        if (!active && site.Name != "HeistPressurePlate") state = state.Set("active", 0);
        // engineer_bridgemarker.ot plays construct.epk only on the change to add_epk 1: the finished job sends it, a
        // re-created marker of a built bridge just carries it.
        if (cleared && site.Name == "Engineer_BridgeMarker") state = state.Set("add_epk", 1);
        return state;
    }

    sealed record Placement(int Room, PlacedTileObject Tile, string Name);

    static IEnumerable<Placement> Placements(Player p, HeistContractPlan plan)
    {
        // The client registers a level object's type only when its own level places it.
        // After a level desync a create of such a type throws "Unknown object type".
        if (p.LevelDesynced) yield break;
        var rooms = HeistTrip.Rooms(p, plan);
        var level = p.Layout.Level!;
        foreach (var tile in level.RoomObjects.Concat(level.TileQuestObjects))
        {
            if (!tile.Type.Contains("/Heist/Objects/Level/", StringComparison.Ordinal)) continue;
            for (int i = 0; i < rooms.Count; i++)
            {
                var room = rooms[i];
                if (tile.X / 23 < room.X || tile.X / 23 >= room.X + room.Width
                    || tile.Y / 23 < room.Y || tile.Y / 23 >= room.Y + room.Height) continue;
                yield return new(i, tile, tile.Type[(tile.Type.LastIndexOf('/') + 1)..]);
                break;
            }
        }
    }

    static int Distance(PlacedTileObject a, PlacedTileObject b) =>
        (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);

    // An Agility doorway owns a vent in its parent room and a vent and lever on the far side.
    // Pair the two ends before looking at room jobs. The entrance can sit in another hazard.
    static Dictionary<Placement, int> LinkedDoors(HeistContractPlan plan, Placement[] tiles)
    {
        var result = new Dictionary<Placement, int>();
        var vents = tiles.Where(t => t.Name.StartsWith("VentIn_", StringComparison.Ordinal)).ToList();
        foreach (var tile in tiles)
        {
            if (tile.Name != "LeverAttachedTile" && !tile.Name.StartsWith("VentOut_", StringComparison.Ordinal)) continue;
            if (tile.Room == 0) continue;
            var room = plan.Route.Rooms[tile.Room];
            result[tile] = tile.Room;
            if (tile.Name == "LeverAttachedTile") continue;
            var entry = vents.Where(v => v.Room == room.Parent).MinBy(v => Distance(v.Tile, tile.Tile));
            if (entry is null) continue;
            result[entry] = tile.Room;
            vents.Remove(entry);
        }
        return result;
    }

    public static async Task Show(Player p, HeistContractPlan plan, bool alarm)
    {
        var instance = p.Instance;
        var area = Areas.GetOrCreateValue(instance);
        await area.Gate.WaitAsync();
        try
        {
            if (instance != p.Instance || p.LeavingArea) return;
            if (!area.Wings.TryGetValue(plan.WingIndex, out var wing))
            {
                wing = new Wing { Alarm = alarm };
                var tiles = Placements(p, plan).ToArray();
                var linked = LinkedDoors(plan, tiles);
                var rooms = new Dictionary<int, Group>();
                var table = ClientTables.Table("HeistRooms");
                foreach (var placement in tiles)
                {
                    var (room, tile, name) = placement;
                    if (Describe(name) is not { } shape) continue;
                    Group? group;
                    if (linked.TryGetValue(placement, out int door))
                    {
                        if (!wing.Doors.TryGetValue(door, out group))
                            wing.Doors[door] = group = new($"Heist.mechanism.{plan.WingIndex}.{door}", false, door);
                    }
                    else
                    {
                        if (name.StartsWith("Vent", StringComparison.Ordinal) || name == "LeverAttachedTile") continue;
                        if (!rooms.TryGetValue(room, out group))
                        {
                            var data = table[plan.Route.Rooms[room].Row];
                            int? entry = data.IntOrNull("HeistJobsKey1"), exit = data.IntOrNull("HeistJobsKey2");
                            if ((entry ?? exit) is not int job || HeistCrew.Slot(plan, job) < 0) continue;
                            rooms[room] = group = new($"Heist.trap.{plan.WingIndex}.{room}", entry is null);
                        }
                        if (name == "TurretController") wing.Turrets[room] = group;
                    }
                    string key = $"{group.Key}.{name}.{tile.X}.{tile.Y}";
                    if (!instance.ContentState.TryGetValue(key, out var existing) || !uint.TryParse(existing, out uint id)
                        || !p.Area.Objects.Has(id)) id = instance.World.TakeObjectId();
                    if (wing.Sites.ContainsKey(id)) continue;
                    var site = new Site(id, tile, name, shape, group);
                    if (!p.Area.Objects.Has(id))
                    {
                        bool active = group.Active(instance, alarm), cleared = instance.HasState(group.Key);
                        byte[] blob = Create(p, plan, site, Machine(site, alarm, active, cleared), active, cleared);
                        if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id,
                            InstanceEntities.ObjectTypeHash(tile.Type), blob),
                            $"Heist terrain {name} wing {plan.WingIndex} room {room} at ({tile.X}, {tile.Y}), active={active}, id=0x{id:x}",
                            wake: true, awaitBirth: false)) continue;
                        instance.ContentState[key] = id.ToString();
                    }
                    wing.Sites[id] = site;
                    group.Sites.Add(site);
                    if (name == "HeistPressurePlate") group.Plate = site;
                }
                BuildTraps(p, plan, wing, tiles);
                foreach (var group in wing.Sites.Values.Select(s => s.Group).Distinct())
                {
                    if (group.Traps.Count != 0 || group.Plate is not null) wing.Hazards.Add(group);
                    await Effects(p, group, group.Active(instance, alarm), instance.HasState(group.Key));
                }
                area.Wings[plan.WingIndex] = wing;
                instance.SetState(Ready(plan));
            }
            foreach (var site in wing.Sites.Values)
                Close(p, site, site.Group.Active(instance, wing.Alarm));
        }
        finally { area.Gate.Release(); }
    }

    // A blocking TriggerableBlockage stamps its model's Hull at the placed angle and scale (a Blocker_General is an
    // invisible_blocker several times its size across the passage), which the small blocker at its centre does not
    // cover: walking for every hull, sight and projectiles only for its proj shapes (invisible_blocker_projectiles).
    static void Close(Player p, Site site, bool active, bool party = false)
    {
        var tile = site.Tile;
        // A blocking Positioned object (turretcontroller.ot: object_size 4, blocking) stays solid whether or not its job
        // is done. The size is object_size - 1, as for the stash.
        if (site.Shape.Solid > 0) HeistBarriers.Block(p, site.Id, tile, site.Shape.Solid, closed: true, party);
        if (site.Shape.Block == 0) return;
        HeistBarriers.Block(p, site.Id, tile, site.Shape.Block, active, party);
        if (!ServerLevels.HasModelHull(tile.Model)) return;
        if (!active) HeistBarriers.Stamp(p, site.Id, ImmutableHashSet<(int, int)>.Empty, ImmutableHashSet<(int, int)>.Empty, party);
        else HeistBarriers.Stamp(p, site.Id, ServerLevels.ModelWalkCells(tile.Model, tile.X, tile.Y, tile.Rotation, tile.Scale, tile.Flip),
            ServerLevels.ModelSightCells(tile.Model, tile.X, tile.Y, tile.Rotation, tile.Scale, tile.Flip), party);
    }

    static byte[] Create(Player p, HeistContractPlan plan, Site site, StateMachineData machine, bool active, bool cleared)
    {
        var tile = site.Tile;
        string? model = string.IsNullOrEmpty(tile.Model) ? null : tile.Model;
        var parts = site.Shape.Parts;
        if (parts.Contains("Life"))
            return new MonsterObject(tile.X, tile.Y, 1, parts, model, StateMachine: machine, Team: 14,
                Skills: Skills(p, plan, site)) { Rotation = tile.Rotation, Scale = tile.Scale, Blocking = false, ActorStance = active ? (byte)1 : (byte)0 }.Blob();
        return new QuestObject(tile.X, tile.Y, parts, tile.Rotation, tile.Z, model, Blocked: active,
            TransitionState: cleared ? (byte)2 : (byte)1)
        {
            StateMachine = machine, InteractionFlags = 1, Scale = tile.Scale, Flipped = tile.Flip,
        }.Blob();
    }

    static Task Change(Player p, Site site, StateMachineData machine, string? note = null) =>
        SendWorldRecord(p, site.Id, InstanceEntities.StateMachineUpdate(site.Id,
            (byte)Array.IndexOf(site.Shape.Parts, "StateMachine"), machine), note);

    static async Task Refresh(Player p, Wing wing, Group group)
    {
        bool active = group.Active(p.Instance, wing.Alarm), cleared = p.Instance.HasState(group.Key);
        foreach (var site in group.Sites)
        {
            if (site.Shape.Block > 0)
            {
                Close(p, site, active, party: true);
                await SendWorldRecord(p, site.Id, InstanceEntities.BlockageUpdate(site.Id, active), null);
                if (site.Shape.Parts == Lever && cleared)
                    await SendWorldRecord(p, site.Id, InstanceEntities.TransitionableUpdate(site.Id,
                        (byte)QuestObject.TransitionableIndex(Lever), 2), null);
            }
            if (site.Shape.Parts.Contains("Actor"))
                await SendWorldRecord(p, site.Id, InstanceProtocol.SetStance(site.Id, active ? (byte)1 : (byte)0), null);
            if (site.Shape.States.SharedStates.Count != 0)
                await Change(p, site, Machine(site, wing.Alarm, active, cleared),
                    site.Shape.Control is null ? null : $"Heist hazard {site.Name} at ({site.Tile.X}, {site.Tile.Y}) active={active}");
        }
        await Effects(p, group, active, cleared);
    }

    public static async Task Lockdown(Player p, HeistContractPlan plan)
    {
        if (!Areas.TryGetValue(p.Instance, out var area)) return;
        await area.Gate.WaitAsync();
        try
        {
            if (!area.Wings.TryGetValue(plan.WingIndex, out var wing) || wing.Alarm) return;
            wing.Alarm = true;
            foreach (var group in wing.Sites.Values.Select(s => s.Group).Distinct())
                if (group.Escape && !p.Instance.HasState(group.Key)) await Refresh(p, wing, group);
        }
        finally { area.Gate.Release(); }
    }

    public static async Task DoorOpened(Player p, int index, int room)
    {
        if (Areas.TryGetValue(p.Instance, out var area) && area.Wings.TryGetValue(index, out var wing)
            && wing.Doors.TryGetValue(room, out var group) && p.Instance.SetState(group.Key))
            await Refresh(p, wing, group);
    }

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        GameEvents.ObjectUse.Add(module.Manifest.Id, (p, use, at) => Use(p, use.TargetId, at, missions));
        GameEvents.Packet(InstanceHeist.BeginJobId).Add(module.Manifest.Id, (p, bytes) =>
            InstanceHeist.TryReadBeginJob(bytes, out uint target)
                ? Use(p, target, AreaTime(p), missions) : Task.FromResult(false));
        GameEvents.AreaTick.Add(module.Manifest.Id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash)
            ? (p, dt) => Tick(p, missions) : null);
    }

    static async Task<bool> Use(Player p, uint id, double at, HeistMissionController missions)
    {
        var instance = p.Instance;
        if (HeistTrip.WingAt(p) is not { } plan) return false;
        var area = Areas.GetOrCreateValue(instance);
        if (!area.Wings.TryGetValue(plan.WingIndex, out var wing))
        {
            await Show(p, plan, missions.For(instance, plan).LockdownFinished);
            if (!area.Wings.TryGetValue(plan.WingIndex, out wing)) return false;
        }
        if (!wing.Sites.TryGetValue(id, out var site)) return false;
        var group = site.Group;
        bool Live() => p.Instance == instance && p.PlayerLife > 0 && !p.LeavingArea && !p.Closed && group.Active(instance, wing.Alarm);
        bool Current() => Live() && HeistTrip.WingAt(p)?.WingIndex == plan.WingIndex;
        if (site.Shape.Control is not { } panel || !Current()
            || !await WorldOf(p).WalkUpTo(site.Tile.X, site.Tile.Y, 9, at) || !Current()) return true;
        if (panel.Job < 0) await Complete(p);
        else await HeistJobs.Begin(p, plan, panel.Job, id, site.Tile.X, site.Tile.Y, panel.Milliseconds, wing.Alarm, Complete,
            states: site.Shape.States);
        return true;

        async Task Complete(Player player)
        {
            if (!Live() || !instance.SetState(group.Key)) return;
            await Refresh(player, wing, group);
            if (group.Door >= 0) await HeistBarriers.OpenRelated(player, plan, group.Door);
        }
    }
}
