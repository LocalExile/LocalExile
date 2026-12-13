using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>A wing's doors and its escape route marker. The door tiles bring their door objects as tile objects
/// (HeistDoor_01.tmd: Level/Door_Basic with ClickToOpen/Door.ao; the NPC door tiles: Level/Door_NPC*; the side rooms:
/// Door_Emerge), which the level already lists. They are created once per instance, closed, and keep their state across
/// re-entry. A click door opens for anyone; a job door (HeistDoors In row) waits for the hired rogue's job; an escape
/// door (Out row, "security") stands open until lockdown closes it, then wants the rogue's job again; the guards' side
/// doors open at lockdown.</summary>
static class HeistWingDoors
{
    enum Kind { Click, Job, Emerge }
    sealed record Def(Kind Kind, string[] Components, string[] Names, int[] Values, string? Model);
    sealed class Door(uint id, string type, Def def, string? model, int x, int y, float rotation, float? z, float scale, bool flip)
    {
        public readonly uint Id = id;
        public readonly string Type = type;
        public readonly Def Def = def;
        public readonly string? Model = model;
        public readonly int X = x, Y = y;
        public readonly float Rotation = rotation, Scale = scale;
        public readonly float? Z = z;
        public readonly bool Flip = flip;
        public int Job = -1, Level = 1;
        public bool Security;
        public StateMachineData Machine = new([], 0);
        public bool Open;
        public byte MachineIndex => (byte)Array.IndexOf(Def.Components, "StateMachine");
    }
    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<uint, Door> Doors = [];
        public (uint Id, StateMachineData Machine)? Marker;
        public bool Created, Lockdown;
    }
    static readonly ConditionalWeakTable<InstanceState, State> States = new();

    // The door types' read components and shared states as their .ot files define them (scripts/re/ot_components.py);
    // client.db's object_types lists none of them, so they are spelled out here.
    const string IronGate = "Metadata/Terrain/Doodads/Labyrinth/irongate.ao";
    static readonly string[] NpcParts =
        ["Positioned", "Animated", "StateMachine", "BaseEvents", "InteractionAction", "TriggerableBlockage", "MinimapIcon"];
    static readonly string[] NpcStates = ["heist_locked", "heist_door", "security", "heist_alert", "hazard_out", "opened"];
    static Def Npc(params (string Name, int Value)[] extra) => new(Kind.Job, NpcParts,
        [.. NpcStates, .. extra.Select(e => e.Name)], [2, 0, 0, 0, 0, 0, .. extra.Select(e => e.Value)], IronGate);
    static Def Pickable(int lockType, params (string, int)[] extra) =>
        Npc([("heist_pick_time", 2500), ("pickable", 0), ("heist_lock_type", lockType), .. extra]);
    static readonly string[] EmergeParts = ["Positioned", "BaseEvents", "Animated", "StateMachine", "TriggerableBlockage"];
    static readonly Dictionary<string, Def> Defs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Door_Basic"] = new(Kind.Click,
            ["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine", "TriggerableBlockage"],
            ["open", "heist_door"], [0, 0], null),
        ["Door_Emerge"] = new(Kind.Emerge, EmergeParts, ["heist_alert"], [0], IronGate),
        ["SideDoor_Emerge"] = new(Kind.Emerge, EmergeParts, ["heist_alert"], [0], IronGate),
        ["Door_NPCLockpicker"] = Pickable(0),
        ["Door_NPCDetection"] = Pickable(2),
        ["Door_NPCEngineer"] = Pickable(8, ("drill", 0)),
        ["Door_NPCExplosive"] = Pickable(3),
        ["Door_NPCMagic"] = Pickable(4),
        ["Door_NPCMindControl"] = Pickable(15),
        ["Door_NPCTrapDisarm"] = Pickable(5),
        ["Door_NPCStrengthSlide"] = Pickable(12, ("strength_slide", 0)),
        ["Door_NPCStrength"] = Npc(("heist_lock_type", 1), ("door_has_closed", 0)),
        ["Door_NPCCatBurglar"] = Npc(("heist_lock_type", 6)),
        ["Door_NPCInfiltration"] = Npc(("heist_lock_type", 7)),
        ["Door_NPCExplosiveWall"] = new(Kind.Job,
            ["Positioned", "BaseEvents", "Animated", "StateMachine", "TriggerableBlockage", "InteractionAction", "MinimapIcon"],
            ["heist_locked", "heist_door", "security", "heist_alert", "pickable", "opened", "heist_lock_type", "heist_pick_time"],
            [2, 0, 0, 0, 0, 0, 3, 2500],
            "Metadata/Terrain/Leagues/Heist/ControlBlocks/Tiles/Doors/NPCExplosiveWall/NPCDoorExplosiveWall.ao"),
    };

    // EscapeRouteMarker.ot: MinimapIcon HeistEscapeRoute (the ladder), shared state heist_alert. No tile or room places
    // it, so it stands on the wing's escape route gate (Entrance rooms' "teleport1-HeistEscapeRouteLabel" ladder).
    const string MarkerType = "Metadata/MiscellaneousObjects/Heist/EscapeRouteMarker";
    static readonly string[] MarkerParts = ["Positioned", "Animated", "StateMachine", "MinimapIcon", "BaseEvents"];
    const string EscapeLabel = "HeistEscapeRouteLabel";

    static HeistMissionController? _missions;

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        _missions = missions;
        GameEvents.PlayerEntered.Add(module.Manifest.Id, Enter);
        GameEvents.ObjectUse.Add(module.Manifest.Id, Use);
    }

    static string Short(string type) => type[(type.LastIndexOf('/') + 1)..];
    static bool LockedDown(Player p) => _missions is { } m && HeistWingEncounter.LockedDown(p, m);

    static IEnumerable<Player> Members(Player player) => player.Instance.PlayersExcept(player.Id).Prepend(player)
        .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, player.Instance)).Distinct();

    static async Task Enter(Player p)
    {
        if (HeistTrip.Current(p) is not { } plan || p.Layout.Level is not { } level) return;
        var state = States.GetOrCreateValue(p.Instance);
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Created)
            {
                state.Created = true;
                Create(p, plan, level, state);
                state.Lockdown = LockedDown(p);
                foreach (var door in state.Doors.Values)
                {
                    Settle(door, state.Lockdown);
                    var d = door;
                    await SendWorldCreate(p, d.Id, () => InstanceEntities.CreateObject(d.Id, InstanceEntities.ObjectTypeHash(d.Type),
                        Blob(d)), $"Heist door {Short(d.Type)}", wake: true, awaitBirth: false);
                }
                if (state.Marker is { } created)
                {
                    uint id = created.Id;
                    var marker = level.Exits.First(e => e.Label == EscapeLabel).Object;
                    var machine = created.Machine.Set("heist_alert", state.Lockdown ? 2 : 0);
                    state.Marker = (id, machine);
                    var obj = new QuestObject(marker.X, marker.Y, MarkerParts, 0, float.IsNaN(marker.Z) ? null : marker.Z)
                        { StateMachine = machine };
                    await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MarkerType),
                        obj.Blob()), "Heist escape route marker", wake: true, awaitBirth: false);
                }
            }
            lock (p.DoorBarriers)
            {
                foreach (var door in state.Doors.Values) Block(p, door);
                p.UpdateBarrier();
            }
        }
        finally { state.Gate.Release(); }
    }

    // A create whose type hash the client's object-type register lacks throws "Unknown object type serialized by
    // server" and kills the client. The register is built from the client's dat tables (0x141ec8170: MonsterVarieties,
    // Chests, NPCs, Projectiles, Characters, Pet, MiscObjects, HideoutDoodads) plus the types of the tiles the client
    // loads, so a wing's door tile objects are known there. EscapeRouteMarker is in no table and no tile: it stays
    // uncreated until its registration is found.
    static HashSet<string>? _registered;
    static bool Registered(string type) =>
        (_registered ??= [.. ObjectTypes.All().Select(t => t.Type)]).Contains(type);

    // Each door tile's object, matched to the route doorway it stands in (HeistTrip.Door) for its HeistDoors row.
    static void Create(Player p, HeistContractPlan plan, ServerLevels.Level level, State state)
    {
        var doorways = new List<(int X, int Y, int Row)>();
        for (int i = 1; i < plan.Route.Rooms.Count; i++)
            if (HeistTrip.Door(p, i) is { } at) doorways.Add((at.X, at.Y, plan.Route.Rooms[i].Door));
        var table = ClientTables.Table("HeistDoors");
        foreach (var o in level.TileQuestObjects)
        {
            if (!Defs.TryGetValue(Short(o.Type), out var def)) continue;
            string? model = o.Model is { Length: > 0 } m && m.EndsWith(".ao", StringComparison.OrdinalIgnoreCase) ? m : def.Model;
            var door = new Door(p.Instance.World.TakeObjectId(), o.Type, def, model, o.X, o.Y, o.Rotation,
                float.IsNaN(o.Z) ? null : o.Z, o.Scale, o.Flip)
            { Machine = new StateMachineData(def.Values, 0, def.Names) };
            if (def.Kind == Kind.Job)
            {
                // The doorway's HeistDoors row: In rows name the job in HeistJobsKey1, Out ("security") rows in
                // HeistJobsKey2. Otherwise the door's own heist_lock_type (HeistLockType.HeistJobsKey).
                var near = doorways.Where(d => Math.Abs(d.X - o.X) <= 34 && Math.Abs(d.Y - o.Y) <= 34)
                    .OrderBy(d => Math.Abs(d.X - o.X) + Math.Abs(d.Y - o.Y)).Select(d => (int?)d.Row).FirstOrDefault();
                if (near is int row && table.ElementAtOrDefault(row) is { Table: not null } r
                    && (r.IntOrNull("HeistJobsKey1") ?? r.IntOrNull("HeistJobsKey2")) is int job)
                {
                    door.Job = job;
                    door.Security = r.Text("__col4") == "security";
                }
                else if (door.Machine.TryGet("heist_lock_type", out int lockType)
                    && ClientTables.Table("HeistLockType").ElementAtOrDefault(lockType) is { Table: not null } lt
                    && lt.IntOrNull("HeistJobsKey") is int lockJob)
                    door.Job = lockJob;
                door.Level = plan.Wing.Jobs.Where(j => j.Row == door.Job).Select(j => (int)j.Level).DefaultIfEmpty(1).First();
            }
            state.Doors[door.Id] = door;
        }
        if (Registered(MarkerType) && level.Exits.Any(e => e.Label == EscapeLabel))
            state.Marker = (p.Instance.World.TakeObjectId(), new StateMachineData([0], 0, ["heist_alert"]));
    }

    // The door's shared states and whether it stands open, for a door in its first state or after lockdown.
    // Escape doors stand open (security = 1, unlocked: door_npcbase.ot opens them on construction) and close at
    // heist_alert 2; then they lock again for the rogue (Estimated: the client shows them targetable at heist_locked 2).
    // The guards' side doors open at heist_alert 2. Ordinary click doors keep their state.
    static void Settle(Door door, bool lockdown)
    {
        int alert = lockdown ? 2 : 0;
        switch (door.Def.Kind)
        {
            case Kind.Emerge:
                door.Machine = door.Machine.Set("heist_alert", alert);
                door.Open = lockdown;
                break;
            case Kind.Job when door.Security:
                if (!door.Machine.TryGet("security", out int s) || s == 0)
                {
                    door.Machine = door.Machine.Set("security", 1).Set("heist_locked", 0);
                    door.Open = true;
                }
                if (lockdown && door.Machine.TryGet("heist_alert", out int a) && a != 2)
                {
                    door.Machine = door.Machine.Set("heist_alert", 2).Set("heist_locked", 2);
                    door.Open = false;
                }
                break;
            case Kind.Job:
                if (lockdown) door.Machine = door.Machine.Set("heist_alert", 2);
                break;
        }
    }

    static byte[] Blob(Door door) =>
        new QuestObject(door.X, door.Y, door.Def.Components, door.Rotation, door.Z, door.Model, Blocked: !door.Open)
        {
            StateMachine = door.Machine,
            InteractionFlags = (byte)(door.Def.Kind == Kind.Emerge ? 0 : 1),
            Scale = door.Scale,
            Flipped = door.Flip,
        }.Blob();

    // Closed doors close their Hull's cells to the server's walk and sight (as CampaignDoors), since the object is sent
    // with a dynamic Positioned and blocks only through TriggerableBlockage. Call under lock (player.DoorBarriers).
    static void Block(Player player, Door door)
    {
        if (door.Open)
        {
            player.DoorBarriers.Remove(door.Id);
            player.SightDoorBarriers.Remove(door.Id);
            return;
        }
        var cells = door.Model is { } model ? ServerLevels.ModelWalkCells(model, door.X, door.Y, door.Rotation, door.Scale, door.Flip) : [];
        if (cells.Count == 0 && player.Layout.Walkable is { } walk)
        {
            var (halfX, halfY) = LabyrinthTrials.DoorHull(door.Model ?? "");
            cells = LabyrinthTrials.HullCells(door.X, door.Y, door.Rotation, halfX, halfY).Where(c => walk(c.X, c.Y)).ToHashSet();
        }
        if (cells.Count == 0) return;
        player.DoorBarriers[door.Id] = cells;
        if (door.Model is { } m && ServerLevels.HasModelHull(m))
            player.SightDoorBarriers[door.Id] = ServerLevels.ModelSightCells(m, door.X, door.Y, door.Rotation, door.Scale, door.Flip);
        else player.SightDoorBarriers.Remove(door.Id);
    }

    // Sends the door's new states to the area (recorded, so late joiners and re-entries see them) and updates every
    // member's walk. Call under the state's gate.
    static async Task Changed(Player p, Door door, bool wasOpen)
    {
        await SendWorldRecord(p, door.Id, InstanceEntities.StateMachineUpdate(door.Id, door.MachineIndex, door.Machine),
            $"Heist door {Short(door.Type)} states");
        if (wasOpen == door.Open) return;
        await SendWorldRecord(p, door.Id, InstanceEntities.BlockageUpdate(door.Id, !door.Open), $"Heist door {Short(door.Type)} blockage");
        foreach (var member in Members(p))
            lock (member.DoorBarriers)
            {
                Block(member, door);
                member.UpdateBarrier();
            }
    }

    /// <summary>Lockdown (HeistWingGuards.Populate): escape doors close and lock, the side doors open for the guards and
    /// the escape marker turns to heist_alert 2. Once per instance.</summary>
    public static async Task Lockdown(Player p)
    {
        if (p.Instance is not { } instance || !States.TryGetValue(instance, out var state)) return;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Created || state.Lockdown) return;
            state.Lockdown = true;
            foreach (var door in state.Doors.Values)
            {
                bool was = door.Open;
                var before = door.Machine;
                Settle(door, true);
                if (!ReferenceEquals(before, door.Machine) || was != door.Open) await Changed(p, door, was);
            }
            if (state.Marker is { } marker)
            {
                var machine = marker.Machine.Set("heist_alert", 2);
                state.Marker = (marker.Id, machine);
                await SendWorldRecord(p, marker.Id, InstanceEntities.StateMachineUpdate(marker.Id, 2, machine),
                    "Heist escape route marker states");
            }
        }
        finally { state.Gate.Release(); }
    }

    static async Task<bool> Use(Player p, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (p.Instance is not { } instance || !States.TryGetValue(instance, out var state)
            || !state.Doors.TryGetValue(use.TargetId, out var door)) return false;
        if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || door.Open || door.Def.Kind == Kind.Emerge) return true;
        // The rogue works for the contract's owner (HeistProgress, the hired crew).
        if (door.Def.Kind == Kind.Job && !HeistTrip.IsOwner(p)) return true;
        int size = 3;
        if (!TryBeginObjectWalk(p, at, door.X, door.Y, size, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(p, p.Id, InstanceProtocol.ActionStarted(p.Id, here.X, here.Y, door.X, door.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: door.Id), null, still: () => PlayerActionCurrent(p, action));
        if (arrive > now) await AreaDelay(p, arrive - now);
        bool job = false;
        await state.Gate.WaitAsync();
        try
        {
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || !ReferenceEquals(p.Instance, instance) || door.Open
                || !PlayerActionCurrent(p, action) || !PlayerWalk.InWalkUpRange(p.Walk.Position(AreaTime(p)), (door.X, door.Y), size))
                return true;
            if (door.Def.Kind == Kind.Job) job = true;
            else await Open(p, door);
        }
        finally
        {
            state.Gate.Release();
            await SendWorldRecord(p, p.Id, InstanceProtocol.ActionEnded(p.Id), null, still: () => PlayerActionCurrent(p, action));
        }
        if (job) await RogueJob(p, state, door);
        return true;
    }

    // Call under the gate. A click door: open = 1 plays its open animation (door.ao removes its blocking halfway);
    // an NPC door: heist_locked = 0 plays its job's open animation (door_npcbase.ot on_state_heist_locked_0).
    static Task Open(Player p, Door door)
    {
        bool was = door.Open;
        door.Machine = door.Def.Kind == Kind.Click ? door.Machine.Set("open", 1)
            : door.Machine.Set("heist_locked", 0).Set("opened", 1);
        door.Open = true;
        return Changed(p, door, was);
    }

    // The hired rogue opens a job door with the door's job: it walks over and works it for heist_pick_time (2500 ms;
    // Estimated for the door types without one), scaled by the contract's objective completion time. A crew below the
    // job's level cannot. The job raises the alert a little (Estimated: 0.1 of the bar, scaled by the contract's alert).
    static async Task RogueJob(Player p, State state, Door door)
    {
        if (HeistTrip.Current(p) is not { } plan || door.Job < 0 || _missions is not { } missions) return;
        var instance = p.Instance;
        byte crew = plan.Wing.Crew[0];
        if (HeistProgress.EffectiveJobLevel(p, HeistProgress.Load(p), crew, (byte)door.Job) < door.Level)
        {
            await PlayerOf(p).Send(InstanceChat.ChatLine(JobRequirement(door.Job, door.Level)), "Heist job requirement");
            return;
        }
        int ms = door.Machine.TryGet("heist_pick_time", out int pick) && pick > 0 ? pick : 2500;
        double seconds = Math.Clamp(ms / 1000.0 * Math.Max(0, 100
            + HeistWingEncounter.Bonus(p, plan, Stat.HeistContractObjectiveCompletionTimePlusPct)) / 100, 0.1, 30);
        var outcome = await HeistRogueJob.Run(p, door.Job, door.Id, (door.X, door.Y), 3, seconds, still: () => !door.Open);
        if (outcome != HeistRogueJob.Outcome.Done) return;
        await state.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(p.Instance, instance) || door.Open) return;
            await Open(p, door);
        }
        finally { state.Gate.Release(); }
        float alert = 0.1f * Math.Max(0, 100 + HeistWingEncounter.Bonus(p, plan, Stat.HeistContractAlertLevelPlusPct)) / 100;
        await missions.RaiseAlert(p, alert);
    }

    // HeistElementRequiresJob "{0} Requires {1}" with the door's name and ItemDisplayHeistJobRequirement "Level {0} in {1}".
    static string JobRequirement(int job, int level)
    {
        string Text(string id, string fallback) => ClientTables.TableOrEmpty("ClientStrings")
            .FirstOrDefault(r => r.Text("Id") == id) is { Table: not null } row && row.Text("Text") is { } text ? text : fallback;
        string jobName = ClientTables.Table("HeistJobs")[job].Text("Name") ?? "";
        string requirement = string.Format(Text("ItemDisplayHeistJobRequirement", "Level {0} in {1}"), level, jobName);
        return string.Format(Text("HeistElementRequiresJob", "{0} Requires {1}"), Text("ObjectDisplayTextDoor", "Door"), requirement);
    }
}
