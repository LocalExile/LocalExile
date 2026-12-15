using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>Use the actual gate objects of the tiles, including their rotation and animated model.
/// An outward security door closes only once the wing alarms. A normal door is opened by hand.</summary>
static class HeistBarriers
{
    const string Prefix = "Metadata/Terrain/Leagues/Heist/Objects/Level/";
    static readonly string[] Basic = ["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine", "TriggerableBlockage"];
    static readonly string[] Door = ["Positioned", "Animated", "StateMachine", "BaseEvents", "InteractionAction", "TriggerableBlockage", "MinimapIcon"];
    static readonly string[] Vault = ["Positioned", "BaseEvents", "Animated", "StateMachine", "TriggerableBlockage"];
    // Metadata/MiscellaneousObjects/DoodadEventDrivenBlocking: server_only, so the server creates it; TriggerableBlockage
    // start_blocked = false.
    const string LeavesType = "Metadata/MiscellaneousObjects/DoodadEventDrivenBlocking";
    static readonly string[] LeavesComponents = ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage"];
    // How far (cells, each axis) a door tile's leaves blocker may sit from its door: at the door itself in a doorway
    // tile, about 23 cells off in a vault tile (heistvaultlockpicking_01.tmd).
    const int LeavesReach = 30;
    static readonly string[] Dial = ["Positioned", "BaseEvents", "Animated", "StateMachine", "InteractionAction", "MinimapIcon"];

    sealed record Shape(string[] Components, StateMachineData States, int Job, int TimeMs, bool Security = false);
    sealed record Site(uint Id, PlacedTileObject Tile, Shape Shape, string Key, int Wing, int Room)
    {
        public bool Blocks => Shape.Components.Contains("TriggerableBlockage");
        public uint Seal;
        public int Variant;
        // The door tile's DoodadEventDrivenBlocking (at the door's spot; a vault's stands 23 cells in front of it): the
        // swung-open leaves an opened door keeps solid, created on the client and blocked while the door is open.
        public PlacedTileObject? Leaves;
        public uint LeavesId;
    }
    sealed class Area
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly ConcurrentDictionary<uint, Site> Sites = [];
    }
    static readonly ConditionalWeakTable<InstanceState, Area> Areas = new();

    static StateMachineData States(params (string Name, int Value)[] list) =>
        new(list.Select(v => v.Value).ToArray(), 0, list.Select(v => v.Name).ToArray());

    static Shape? Describe(HeistContractPlan plan, string name, int room)
    {
        if (name == "Door_Basic")
            return new(Basic, States(("open", 0), ("heist_door", 1)), -1, 0);
        if (name == "Vault")
            return new(Vault, States(("heist_locked", 1), ("demolition", 0)), -1, 0);
        if (name is "VaultLockpicking" or "VaultDemolition" or "VaultEngineering")
        {
            int job = name switch { "VaultLockpicking" => 0, "VaultDemolition" => 3, _ => 8 };
            if (HeistCrew.Slot(plan, job) < 0) return null;
            var state = States(("heist_locked", 2), ("heist_lock_type", job), ("heist_pick_time", 2500),
                ("open", 0), ("heist_alert", 0), ("pickable", 1));
            if (job == 8) state = Extra(state, "drill", 1);
            return new(Dial, state, job, 2500);
        }
        int type = name switch
        {
            "Door_NPCLockpicker" => 0, "Door_NPCStrength" => 1, "Door_NPCDetection" => 2, "Door_NPCExplosive" => 3,
            "Door_NPCMagic" => 4, "Door_NPCTrapDisarm" => 5, "Door_NPCCatburglar" => 6, "Door_NPCInfiltration" => 7,
            "Door_NPCEngineer" => 8, "Door_NPCStrengthSlide" => 12, "Door_NPCMindControl" => 15,
            _ => -1,
        };
        if (type < 0) return null;
        int skill = type switch { 12 => 1, 15 => 4, _ => type };
        if (HeistCrew.Slot(plan, skill) < 0) return null;
        bool security = room > 0 && HeistCrew.Job(plan, room, escaping: true) == skill;
        var states = States(("heist_locked", 2), ("heist_door", 1), ("security", security ? 1 : 0),
            ("heist_alert", 0), ("hazard_out", 0), ("opened", 0));
        if (type is not (1 or 6 or 7))
            states = Extra(Extra(states, "heist_pick_time", 2500), "pickable", 1);
        states = Extra(states, "heist_lock_type", type);
        if (type == 1) states = Extra(states, "door_has_closed", 0);
        if (type == 8) states = Extra(states, "drill", 0);
        if (type == 12) states = Extra(states, "strength_slide", 0);
        return new(Door, states, skill, 2500, security);
    }

    static StateMachineData Extra(StateMachineData states, string name, int value) =>
        new([.. states.SharedStates, value], 0, [.. states.Names!, name]);

    static StateMachineData Machine(Player p, HeistContractPlan plan, Shape shape, bool alarm, bool closed, bool blasted = false,
        bool swapped = true)
    {
        var machine = shape.States.Set("heist_alert", alarm ? 2 : 0);
        if (blasted) machine = machine.Set("demolition", 1);
        // Door_NPCStrength.ot swaps its open/close model for Smashable_StrengthDoor.ao (the only one with the smash
        // animation) in on_state_door_has_closed_1, which a created object does not run: the door is created with 0 and
        // gets 1 right after (a security door only once the alarm has closed it).
        if (swapped && (!shape.Security || alarm)) machine = machine.Set("door_has_closed", 1);
        if (shape.Security && alarm)
        {
            int slot = HeistCrew.Slot(plan, shape.Job);
            if (slot >= 0 && slot < plan.Wing.Crew.Count)
            {
                byte hired = plan.Wing.Crew[slot];
                int ms = HeistJobs.NominalMs(shape.Job, shape.TimeMs, true, key => HeistCrew.Bonus(p, plan, key, hired), true);
                machine = machine.Set("heist_pick_time", ms);
            }
        }
        return closed ? machine : machine.Set("open", 1).Set("opened", 1).Set("heist_locked", 0).Set("pickable", 0);
    }

    // Collision is per player. Only the activating player sends the shared
    // blockage and state updates, once, after each local pathfinder agrees.
    internal static void Block(Player p, uint id, PlacedTileObject tile, int size, bool closed, bool party = false)
    {
        if (size == 0) return;
        void Apply(Player member)
        {
            if (closed) member.SetBlocker(id, tile.X, tile.Y, size);
            else member.RemoveBlocker(id);
        }
        foreach (var member in Members(p, party)) Apply(member);
    }

    // p, and with party every other member still in p's instance.
    static IEnumerable<Player> Members(Player p, bool party)
    {
        yield return p;
        if (!party || p.Frames.MemberCount <= 1) yield break;
        foreach (var peer in p.Frames.Players())
            if (peer != p && peer.Instance == p.Instance && !peer.Closed && !peer.LeavingArea) yield return peer;
    }

    /// <summary>Closes a barrier's hull cells to the members' walk and sight under <paramref name="id"/>, or with no
    /// cells opens them again (a door, a hazard's blocker).</summary>
    internal static void Stamp(Player p, uint id, IReadOnlySet<(int X, int Y)> walk, IReadOnlySet<(int X, int Y)> sight, bool party = false)
    {
        foreach (var member in Members(p, party))
            lock (member.DoorBarriers)
            {
                if (walk.Count > 0)
                {
                    member.DoorBarriers[id] = walk;
                    member.SightDoorBarriers[id] = sight;
                }
                else if (!member.DoorBarriers.Remove(id) & !member.SightDoorBarriers.Remove(id)) continue;
                member.UpdateBarrier();
            }
    }

    // The 5-cell blocker covers only the doorway's centre: a closed door also closes its model's Hull cells to every
    // member's walk and sight, as CampaignDoors does. The tile's frame and walls are in its own walkability; an open door
    // keeps its swung leaves closed (the tile's event-driven blocker, same spot and angle), from the "open" animation's
    // remove_blocking event on (see Update).
    static (HashSet<(int X, int Y)> Walk, HashSet<(int X, int Y)> Sight) Cells(Site site, bool closed) =>
        (closed ? site.Tile : site.Leaves) is { Model.Length: > 0 } tile && ServerLevels.HasModelHull(tile.Model)
            ? (ServerLevels.ModelWalkCells(tile.Model, tile.X, tile.Y, tile.Rotation, tile.Scale, tile.Flip),
                ServerLevels.ModelSightCells(tile.Model, tile.X, tile.Y, tile.Rotation, tile.Scale, tile.Flip))
            : ([], []);

    // leaves: false frees an opened doorway without closing its leaves yet (a plain door's, see Update).
    static void Wall(Player p, Site site, bool closed, bool party = false, bool leaves = true)
    {
        var (walk, sight) = closed || leaves ? Cells(site, closed) : ([], []);
        Block(p, site.Id, site.Tile, 5, closed, party);
        Stamp(p, site.Id, walk, sight, party);
    }

    const string Runes = Prefix + "Door_NPCMagicComseticRunes";
    static StateMachineData SealState(Site site, int stage) =>
        States(("unlocking", stage), ("faction_variant", site.Variant));

    // Door_NPCMagic is the blocking tile. Its independent seal has the same
    // orientation and a faction-specific model. Variant order follows the
    // Templar, robot and science animation event names in the seal OT.
    static async Task Seal(Player p, HeistContractPlan plan, Site site, bool closed)
    {
        if (site.Seal != 0 || site.Tile.Type != Prefix + "Door_NPCMagic") return;
        string key = site.Key + ".seal";
        (site.Variant, string model) = ClientTables.Table("HeistAreas")[plan.Biome].Text("Id") switch
        {
            "Reliquary" or "RobotTunnels" => (1, "Automaton"),
            "Dungeon" or "Library" => (2, "Thaumaturgy"),
            _ => (0, "Templar"),
        };
        if (uint.TryParse(p.Instance.ContentState.GetValueOrDefault(key), out uint old) && p.Area.Objects.Has(old))
        {
            site.Seal = old;
            // A module reload cancels any in-flight job.
            await UpdateSeal(p, site, closed ? 0 : 2);
            return;
        }
        var tile = site.Tile;
        var obj = new QuestObject(tile.X, tile.Y, ["Positioned", "BaseEvents", "Animated", "StateMachine"],
            tile.Rotation, tile.Z, $"Metadata/Effects/Environment/League_Heist/Magik_Seal_Door/{model}_Seal.ao")
        {
            StateMachine = SealState(site, closed ? 0 : 2), Flipped = tile.Flip, Scale = tile.Scale,
        };
        uint id = p.Instance.World.TakeObjectId();
        if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(Runes),
            obj.Blob()), $"Heist {model} magic seal on door {site.Id}", wake: true, awaitBirth: false)) return;
        p.Instance.ContentState[key] = id.ToString();
        site.Seal = id;
    }

    static Task UpdateSeal(Player p, Site site, int stage) => site.Seal == 0 ? Task.CompletedTask :
        SendWorldRecord(p, site.Seal, InstanceEntities.StateMachineUpdate(site.Seal, 3, SealState(site, stage)),
            $"Heist seal {site.Seal} unlocking {stage}");

    public static Task Working(Player p, uint id, bool active) =>
        Areas.TryGetValue(p.Instance, out var area) && area.Sites.TryGetValue(id, out var site)
        && !p.Instance.HasState(site.Key) ? UpdateSeal(p, site, active ? 1 : 0) : Task.CompletedTask;

    // A rogue's ram (HeistJobs.Ram) runs through the doorway: the client drops a charge whose line meets a closed
    // door, so the doorway frees as the charge starts, and the door still breaks (its smash) as the rogue reaches it.
    public static async Task<bool> FreeDoorway(Player p, uint id)
    {
        if (!Areas.TryGetValue(p.Instance, out var area) || !area.Sites.TryGetValue(id, out var site)
            || !site.Blocks || p.Instance.HasState(site.Key)) return false;
        await Blockage(p, site, false, leaves: false);
        return true;
    }

    // Re-blocks a closed doorway if an in-flight ram fails or aborts before the door breaks.
    public static async Task RestoreDoorway(Player p, uint id)
    {
        if (!Areas.TryGetValue(p.Instance, out var area) || !area.Sites.TryGetValue(id, out var site)
            || !site.Blocks || p.Instance.HasState(site.Key)) return;
        await Blockage(p, site, true);
    }

    public static async Task Show(Player p, HeistContractPlan plan, bool alarm)
    {
        var instance = p.Instance;
        var area = Areas.GetOrCreateValue(instance);
        await area.Gate.WaitAsync();
        try
        {
            if (instance != p.Instance || p.LeavingArea || p.Closed) return;
            var layout = p.Layout.Level!;
            var doors = new Dictionary<(int X, int Y), int>();
            for (int i = 1; i < plan.Route.Rooms.Count; i++)
                if (HeistTrip.Door(p, plan, i) is { } at) doors[at] = i;
            // A desynced client's level never registered these types (HeistHazards.Placements).
            var tiles = layout.TileQuestObjects.Where(o => !p.LevelDesynced && o.Type.StartsWith(Prefix, StringComparison.Ordinal)
                && HeistTrip.WingAt(p, (o.X, o.Y))?.WingIndex == plan.WingIndex).ToArray();
            foreach (var tile in tiles)
            {
                string name = tile.Type[Prefix.Length..];
                int room = doors.GetValueOrDefault((tile.X, tile.Y), -1);
                if (Describe(plan, name, room) is not { } shape) continue;
                if (shape.Components == Vault && !tiles.Any(t => t.Type.StartsWith(Prefix + "Vault", StringComparison.Ordinal)
                    && t.Type != tile.Type && Describe(plan, t.Type[Prefix.Length..], -1) is not null)) continue;
                string key = $"Heist.door.{plan.WingIndex}.{tile.X}.{tile.Y}.{name}";
                bool closed = !instance.HasState(key) && (!shape.Security || alarm);
                if (!instance.ContentState.TryGetValue(key, out var old) || !uint.TryParse(old, out uint id)
                    || !p.Area.Objects.Has(id))
                {
                    var obj = new QuestObject(tile.X, tile.Y, shape.Components, tile.Rotation, tile.Z, tile.Model, Blocked: closed)
                    {
                        InteractionFlags = 1,
                        StateMachine = Machine(p, plan, shape, alarm, closed, instance.HasState(key + Blasted), swapped: false),
                    };
                    id = instance.World.TakeObjectId();
                    if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(tile.Type), obj.Blob()),
                        $"Heist {name} wing {plan.WingIndex} at ({tile.X}, {tile.Y}), closed={closed}, id=0x{id:x}", wake: true, awaitBirth: false))
                        continue;
                    instance.ContentState[key] = id.ToString();
                    var swapped = Machine(p, plan, shape, alarm, closed, instance.HasState(key + Blasted));
                    if (!swapped.SharedStates.SequenceEqual(obj.StateMachine.SharedStates))
                        await SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id,
                            (byte)Array.IndexOf(shape.Components, "StateMachine"), swapped), $"Heist door {id} swaps to its smashable model");
                }
                var site = area.Sites.GetOrAdd(id, new Site(id, tile, shape, key, plan.WingIndex, room)
                {
                    Leaves = layout.TileEventBlockers.Where(b => Math.Abs(b.X - tile.X) <= LeavesReach && Math.Abs(b.Y - tile.Y) <= LeavesReach)
                        .MinBy(b => (b.X - tile.X) * (b.X - tile.X) + (b.Y - tile.Y) * (b.Y - tile.Y)),
                });
                if (site.Blocks && site.Leaves is { } leaves)
                {
                    string leavesKey = key + ".leaves";
                    if (instance.ContentState.TryGetValue(leavesKey, out var oldLeaves) && uint.TryParse(oldLeaves, out uint leavesId)
                        && p.Area.Objects.Has(leavesId))
                        site.LeavesId = leavesId;
                    else
                    {
                        var obj = new QuestObject(leaves.X, leaves.Y, LeavesComponents, leaves.Rotation, leaves.Z, leaves.Model, Blocked: !closed);
                        leavesId = instance.World.TakeObjectId();
                        if (await SendWorldCreate(p, leavesId, () => InstanceEntities.CreateObject(leavesId, InstanceEntities.ObjectTypeHash(LeavesType), obj.Blob()),
                            $"Heist door leaves {leaves.Model} at ({leaves.X}, {leaves.Y}), blocked={!closed}, id=0x{leavesId:x}", wake: true, awaitBirth: false))
                        {
                            instance.ContentState[leavesKey] = leavesId.ToString();
                            site.LeavesId = leavesId;
                        }
                    }
                }
                if (site.Blocks) Wall(p, site, closed);
                await Seal(p, plan, site, closed);
            }
        }
        finally { area.Gate.Release(); }
        await HeistHazards.Show(p, plan, alarm);
        await HeistSecurity.Show(p, plan);
    }

    static async Task Update(Player p, HeistContractPlan plan, Site site, bool alarm, bool closed)
    {
        // An opening door starts its animation first and frees its doorway (closing its leaves) at the animation's
        // remove_blocking event, as retail does; a closing door (lockdown) blocks at once (no event for it in the data).
        // A plain door is "transparent until it finishes its animation" on retail (the user's observation; no event
        // for it in the data): its doorway frees at the click and its leaves block once the open clip ends (the rig's
        // length; its remove_blocking time without the rig).
        bool blasted = p.Instance.HasState(site.Key + Blasted), plain = site.Shape.Components == Basic;
        int delay = closed || !site.Blocks || plain ? 0 : OpenEventMs(site, blasted);
        int settle = closed || site.LeavesId == 0 || !plain ? delay
            : HeistAnimations.ClipMs(site.Tile.Model, "open") ?? OpenEventMs(site, blasted);
        if (delay == 0) await Blockage(p, site, closed, leaves: settle == 0);
        await UpdateSeal(p, site, closed ? 0 : 2);
        byte index = (byte)Array.IndexOf(site.Shape.Components, "StateMachine");
        await SendWorldRecord(p, site.Id, InstanceEntities.StateMachineUpdate(site.Id, index, Machine(p, plan, site.Shape, alarm, closed, blasted)),
            $"Heist door {site.Id} {(closed ? "closed" : "opened")}{(delay > 0 ? $", doorway frees in {delay} ms" : closed ? "" : ", doorway free")}"
            + (settle > delay ? $", leaves block at {settle} ms" : ""));
        if (delay > 0) FreeLater(p, p.Instance, site, delay, leaves: settle == delay);
        if (settle > delay) FreeLater(p, p.Instance, site, settle, leaves: true);
    }

    static async Task Blockage(Player p, Site site, bool closed, bool leaves = true)
    {
        if (!site.Blocks) return;
        // Swung leaves that would close on a member standing in them (a vault's leaf lands ~23 cells off the vault,
        // where a player waits beside the dial) shut them in on the client: the doorway frees now and the leaves
        // wait until nobody stands there.
        if (!closed && leaves && site.LeavesId != 0 && Underfoot(p, Cells(site, false).Walk))
        {
            await Blockage(p, site, false, leaves: false);
            FreeLater(p, p.Instance, site, LeavesRetryMs, leaves: true);
            return;
        }
        Wall(p, site, closed, party: true, leaves);
        await SendWorldRecord(p, site.Id, InstanceEntities.BlockageUpdate(site.Id, closed), null);
        if (site.LeavesId != 0 && (closed || leaves))
            await SendWorldRecord(p, site.LeavesId, InstanceEntities.BlockageUpdate(site.LeavesId, !closed), null);
    }

    // How often closing leaves look again for a member standing in them (Estimated).
    const int LeavesRetryMs = 500;

    // A member's body (its cell and the cells around it) touches one of the cells.
    static bool Underfoot(Player p, IReadOnlySet<(int X, int Y)> cells)
    {
        if (cells.Count == 0) return false;
        const int reach = LivingCollision.PlayerSize + 1;
        foreach (var member in Members(p, party: true))
        {
            var (x, y) = member.Walk.Position(AreaTime(member));
            for (int dy = -reach; dy <= reach; dy++)
                for (int dx = -reach; dx <= reach; dx++)
                    if (cells.Contains((x + dx, y + dy))) return true;
        }
        return false;
    }

    // The door state is already saved as open: whoever enters later gets the open blocking from Show. The wait is the
    // area's time (a pause holds it; the area's end or a module reload drops it). If the opener left meanwhile, a party
    // member still in the instance sends it.
    static void FreeLater(Player p, InstanceState instance, Site site, int delay, bool leaves) =>
        _ = AreaFrames.Start(async () =>
        {
            await AreaDelay(p, delay / 1000.0);
            static bool Here(Player m, InstanceState i) => m.Instance == i && !m.Closed && !m.LeavingArea;
            var sender = Here(p, instance) ? p : p.Frames.Players().FirstOrDefault(m => Here(m, instance));
            if (sender is null) return;
            try { await Blockage(sender, site, false, leaves); }
            // The connection closed meanwhile: nothing left to send to.
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException) { }
            catch (Exception e) { Console.WriteLine($"[heist] door {site.Id} could not free its doorway: {e}"); }
        });

    // A vault opened from its demolition dial is blown open (Vault.ot: demolition = 1 plays detonate_01).
    const string Blasted = ".blasted";

    // The animation the door's StateMachine plays as it unlocks (Door_NPCBase.ot on_state_heist_locked_0: demolition for
    // lock type 3, engineer for 8, else open; Vault.ot: detonate_01 when demolished) and its remove_blocking time; the
    // "open" animation's when that one has none, else at once.
    static int OpenEventMs(Site site, bool blasted)
    {
        int type = site.Shape.States.Names is { } names && Array.IndexOf([.. names], "heist_lock_type") is >= 0 and var at
            ? site.Shape.States.SharedStates[at] : -1;
        // Door_NPCStrength.ot plays smash, Door_NPCStrengthSlide.ot str_door_end_01, Door_NPCBase.ot demolition (3) or
        // engineer (8), otherwise open.
        string animation = site.Shape.Components == Vault ? (blasted ? "detonate_01" : "open")
            : site.Shape.Components == Door ? type switch
            {
                1 => "smash", 12 => "str_door_end_01", 3 => "demolition", 8 => "engineer", _ => "open",
            } : "open";
        return HeistAnimations.EventMs(site.Tile.Model, animation, "remove_blocking")
            ?? HeistAnimations.EventMs(site.Tile.Model, "open", "remove_blocking") ?? 0;
    }

    public static async Task Lockdown(Player p, HeistContractPlan plan)
    {
        // A countdown can expire in an empty wing immediately after a reload.
        if (!Areas.TryGetValue(p.Instance, out var area) || !area.Sites.Values.Any(s => s.Wing == plan.WingIndex))
            await Show(p, plan, false);
        await HeistHazards.Lockdown(p, plan);
        if (!Areas.TryGetValue(p.Instance, out area)) return;
        foreach (var site in area.Sites.Values)
            if (site.Wing == plan.WingIndex && site.Shape.Security && !p.Instance.HasState(site.Key))
                await Update(p, plan, site, true, true);
    }

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        HeistHazards.Register(module, missions);
        HeistSecurity.Register(module, missions);
        GameEvents.ObjectUse.Add(module.Manifest.Id, (p, use, at) => Use(p, use.TargetId, at, missions));
        GameEvents.Packet(InstanceHeist.BeginJobId).Add(module.Manifest.Id, (p, bytes) =>
            InstanceHeist.TryReadBeginJob(bytes, out uint target)
                ? Use(p, target, AreaTime(p), missions) : Task.FromResult(false));
    }

    public static async Task OpenRelated(Player p, HeistContractPlan plan, int room)
    {
        if (!Areas.TryGetValue(p.Instance, out var area)) return;
        foreach (var site in area.Sites.Values)
            if (site.Wing == plan.WingIndex && site.Room == room && !site.Shape.Security && p.Instance.SetState(site.Key))
                await Update(p, plan, site, false, false);
    }

    static async Task<bool> Use(Player p, uint id, double at, HeistMissionController missions)
    {
        var instance = p.Instance;
        if (HeistTrip.Current(p) is null || HeistTrip.WingAt(p) is not { } plan) return false;
        if (!Areas.TryGetValue(instance, out var area))
        {
            // A module reload retains the world creates and their instance-owned ids.
            await Show(p, plan, missions.For(p, plan).LockdownFinished);
            if (!Areas.TryGetValue(instance, out area)) return false;
        }
        if (!area.Sites.TryGetValue(id, out var site)) return false;
        if (plan.WingIndex != site.Wing || p.PlayerLife == 0
            || instance.HasState(site.Key) || site.Shape.Components == Vault) return true;
        var mission = missions.For(p, plan);
        if (site.Shape.Security && !mission.LockdownFinished) return true;
        if (!await WorldOf(p).WalkUpTo(site.Tile.X, site.Tile.Y, 9, at)) return true;
        bool Live() => p.Instance == instance && p.PlayerLife > 0 && !p.LeavingArea && !p.Closed && !instance.HasState(site.Key);
        bool Current() => Live() && HeistTrip.WingAt(p)?.WingIndex == plan.WingIndex;
        if (!Current()) return true;
        if (site.Shape.Job >= 0)
            await HeistJobs.Begin(p, plan, site.Shape.Job, id, site.Tile.X, site.Tile.Y, site.Shape.TimeMs,
                mission.LockdownFinished, Complete, states: site.Shape.States, securityDoor: site.Shape.Security);
        else await Complete(p);
        return true;

        async Task Complete(Player player)
        {
            if (!Live() || !instance.SetState(site.Key)) return;
            await Update(player, plan, site, mission.LockdownFinished, false);
            if (site.Room > 0) await HeistHazards.DoorOpened(player, site.Wing, site.Room);
            if (site.Shape.Components == Dial)
                foreach (var door in area.Sites.Values)
                    if (door.Wing == site.Wing && door.Shape.Components == Vault && instance.SetState(door.Key))
                    {
                        if (site.Shape.Job == 3) instance.SetState(door.Key + Blasted);
                        await Update(player, plan, door, mission.LockdownFinished, false);
                    }
        }
    }
}
