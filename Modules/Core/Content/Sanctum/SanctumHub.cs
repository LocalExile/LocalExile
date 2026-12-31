using System.Buffers.Binary;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Manages the Forbidden Sanctum hub (<c>SanctumFoyer_Fellshrine</c>, retail <c>church_intro.arm</c> layout)
/// and <c>SanctumFoyer_Start</c> (<c>grand_foyer.arm</c>):
/// spawns the Relic Altar (128, 190), Relic Locker (129, 130), and the airlock door (<c>SanctumAirlockBlocker</c>,
/// 151, 161) alongside Divinia (<c>SanctumNPCAirlock</c> at 142, 133), as <c>church_intro.arm</c> places them.
/// Placing a Forbidden Tome (<c>Metadata/Items/Sanctum/SanctumKey</c>) with Relics in the Relic Altar opens the door
/// (its <c>open</c> state); walking through the open door starts the run, sends the hub's target airlock (mode 0) and
/// hands off to that floor airlock.
/// </summary>
public sealed class SanctumHub
{
    // Retail church_intro.arm coordinates (placement code 0 at origin (46, 46) in the 391x391 grid):
    //   Spawn:                 (44 + 46, 143 + 46) = (90, 189)
    //   Stash:                 (67 + 46, 143 + 46) = (113, 189) angle 0.279523 (placed by StashCatalog)
    //   SanctumRelicDevice:    (82 + 46, 144 + 46) = (128, 190) angle 0
    //   SanctumLocker:         (83 + 46, 84 + 46)  = (129, 130) angle 3.1269
    //   SanctumNPCAirlock:     (96 + 46, 87 + 46)  = (142, 133) angle -2.27165 (placed by NpcCatalog)
    //   SanctumAirlockBlocker: (105 + 46, 115 + 46)= (151, 161) angle -1.5708 scale 1.07 (Shaper door model)
    public static readonly (int X, int Y, float Angle) RelicAltarSpot = (128, 190, 0f);
    public static readonly (int X, int Y, float Angle) RelicLockerSpot = (129, 130, 3.1269f);
    public static readonly (int X, int Y, float Angle) EntranceDoorSpot = (151, 161, 2 * MathF.PI - 1.5708f);
    const string AirlockDoorType = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumAirlockBlocker";
    const string AirlockDoorModel = "Metadata/Terrain/Theopolis/Reliquary/Feature/Shaper_thickwall_open_door_v01_01_shaperdoor.ao";
    public const string FellshrineAreaId = "2_7_3";
    const int LqfDiviniaIntro = 410;
    const int LqfDiviniaSanctumUnlocked = 414;
    public const string FellshrineBlockerType = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFellshrineBlocker";
    public const string FellshrineMarkerType = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFellshrineMarker";
    public const string FellshrineMarker2Type = "Metadata/Terrain/Leagues/Sanctum/Objects/SanctumFellshrineMarker2";
    const string FellshrineBlockerKeyPrefix = "Sanctum.FellshrineBlocker.";
    static readonly StateMachineData FellshrineBlockerStates = new([0], 0, ["open"]);
    static readonly ObjectTypes.TypeOverlay[] FellshrineOverlays =
    [
        new(FellshrineBlockerType, ["Positioned", "BaseEvents", "Animated", "StateMachine"],
            StateMachine: FellshrineBlockerStates, ObjectSize: 0, Blocking: false),
        new(FellshrineMarkerType, ["Positioned", "BaseEvents"], ObjectSize: 0, Blocking: false),
        new(FellshrineMarker2Type, ["Positioned", "BaseEvents"], ObjectSize: 0, Blocking: false),
    ];

    /// <summary>Registers <c>ObjectTypes</c> overlays for Act 7 Fellshrine Ruins Sanctum entrance objects
    /// (<c>sanctum_entrance.arm</c>), owned by <paramref name="module"/> for clean hot-reload.</summary>
    public static void RegisterFellshrineOverlays(IModuleContext module)
    {
        foreach (var overlay in FellshrineOverlays)
            module.Lifetime.Own(ObjectTypes.RegisterOverlay(module.Manifest.Id, overlay));
    }

    sealed class FellshrineState
    {
        public WeakReference<GameArea>? Area;
        public uint BlockerId;
        public int Open;
    }
    /// <summary>Grid distance from the door at which walking through it enters the Sanctum.</summary>
    const int DoorEnterRadius = 6;

    public sealed class HubObjects
    {
        /// <summary>Set before the first await: area population and the player's entry both ask for the objects, and
        /// the second must not spawn a second set while the first is still being created.</summary>
        public bool ObjectsSpawning { get; set; }
        public uint RelicAltarId { get; set; }
        public uint RelicLockerId { get; set; }
        public uint EntranceDoorId { get; set; }
        /// <summary>The doorway's SanctumAirlockTransition (sanctumchurch_airlocktransition's tile object): the hover
        /// outline and "Area transition" label, targetable while the door is open (sanctum_ready 1).</summary>
        public uint DoorwayId { get; set; }
        public StateMachineData? DoorStates { get; set; }
        /// <summary>Each player's own view of the door: it opens for the one whose altar holds a run, not for the others.</summary>
        public System.Runtime.CompilerServices.ConditionalWeakTable<Player, DoorView> Views { get; } = new();
    }

    public sealed class DoorView
    {
        /// <summary>What this player was last sent (null: nothing yet).</summary>
        public bool? Open;
        /// <summary>The player was inside the door's enter radius last tick (entering triggers once per approach).</summary>
        public bool AtDoor;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<InstanceState, HubObjects> _hubs = new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, FellshrineState> _fellshrine = new();

    /// <summary>Module unload: the hubs' object records go (a reload clears the objects it finds, see EnsureHubObjects).</summary>
    public void Clear()
    {
        _hubs.Clear();
        _fellshrine.Clear();
    }

    public void OnPlayerLeaving(Player player)
    {
        if (player.Closed)
        {
            _fellshrine.Remove(player);
            player.Instance?.ContentState.TryRemove(FellshrineBlockerKeyPrefix + player.Id, out _);
        }
    }

    public void OnTransferResolved(Player player, bool accepted)
    {
        if (accepted || player.Closed)
        {
            _fellshrine.Remove(player);
            player.Instance?.ContentState.TryRemove(FellshrineBlockerKeyPrefix + player.Id, out _);
        }
    }
    readonly SanctumEncounter _encounter;

    public SanctumHub(SanctumEncounter encounter) => _encounter = encounter;

    public HubObjects? Of(Player player) => _hubs.TryGetValue(player.Instance, out var h) ? h : null;

    /// <summary>Spawns the retail interactive objects in <c>SanctumFoyer_Fellshrine</c> / <c>SanctumFoyer_Start</c> (idempotent per instance).</summary>
    public async Task EnsureHubObjects(Player player)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return;

        var hub = _hubs.GetOrCreateValue(player.Instance);
        if (hub.RelicAltarId != 0 || hub.ObjectsSpawning) return;
        hub.ObjectsSpawning = true;

        // A module reload forgets the objects it put in this instance, which keeps them: clear any hub objects already
        // there (the Relic Altar, also its older SanctumMapDevice form, the Locker, the door and its doorway) so one set
        // stands, not one per reload.
        var hubTypes = new[]
        {
            SanctumTables.RelicAltarObjectId, SanctumTables.ClickableObjectId, SanctumTables.RelicLockerObjectId,
            AirlockDoorType, SanctumTables.AirlockTransitionObjectId,
        }.Select(InstanceEntities.ObjectTypeHash).ToHashSet();
        foreach (var (oldId, typeHash, _) in player.Area.Objects.SnapshotCreates())
            if (hubTypes.Contains(typeHash))
                await SendWorldRemoval(player, oldId, $"0x02bd Sanctum hub object 0x{oldId:x} (left over)");

        hub.RelicAltarId = await SpawnHubObject(player, SanctumTables.RelicAltarObjectId,
            RelicAltarSpot.X, RelicAltarSpot.Y, RelicAltarSpot.Angle,
            "Metadata/Terrain/Leagues/Sanctum/Objects/sanctum_relic_altar.ao", "Sanctum Relic Altar");

        hub.RelicLockerId = await SpawnHubObject(player, SanctumTables.RelicLockerObjectId,
            RelicLockerSpot.X, RelicLockerSpot.Y, RelicLockerSpot.Angle,
            "Metadata/Chests/Sanctum/Sanctum_Stash.ao", "Sanctum Relic Locker");

        // Both stand solid (object_size 4, blocking): the server's walking must know them as the client does, or a player
        // walking into one is moved back (rubber-banding by the altar and locker).
        if (hub.RelicAltarId != 0)
            await RegisterStationaryCollision(player, hub.RelicAltarId, SanctumTables.RelicAltarObjectId, RelicAltarSpot.X, RelicAltarSpot.Y,
                RelicAltarSpot.Angle, model: "Metadata/Terrain/Leagues/Sanctum/Objects/sanctum_relic_altar.ao");
        if (hub.RelicLockerId != 0)
            await RegisterStationaryCollision(player, hub.RelicLockerId, SanctumTables.RelicLockerObjectId, RelicLockerSpot.X, RelicLockerSpot.Y,
                RelicLockerSpot.Angle, model: "Metadata/Chests/Sanctum/Sanctum_Stash.ao");

        // Retail church_intro.arm has no portal here: the airlock door, closed until a Forbidden Tome is in the altar.
        (hub.EntranceDoorId, hub.DoorStates) = await SpawnHubObjectWithStates(player, AirlockDoorType,
            EntranceDoorSpot.X, EntranceDoorSpot.Y, EntranceDoorSpot.Angle, AirlockDoorModel, "Sanctum airlock door", scale: 1.07f);

        // Retail's doorway object, from the church's airlock-transition tile (nearest the door), else at the door.
        var level = player.Layout.Level;
        var doorway = (level?.TileQuestObjects ?? []).Concat(level?.RoomObjects ?? [])
            .Where(o => o.Type == SanctumTables.AirlockTransitionObjectId)
            .MinBy(o => (long)(o.X - EntranceDoorSpot.X) * (o.X - EntranceDoorSpot.X) + (long)(o.Y - EntranceDoorSpot.Y) * (o.Y - EntranceDoorSpot.Y));
        hub.DoorwayId = doorway is not null
            ? await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.AirlockTransitionObjectId, doorway.X, doorway.Y, doorway.Rotation,
                "Sanctum hub doorway", model: string.IsNullOrEmpty(doorway.Model) ? null : doorway.Model)
            : await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.AirlockTransitionObjectId,
                EntranceDoorSpot.X, EntranceDoorSpot.Y, EntranceDoorSpot.Angle, "Sanctum hub doorway");
        Console.WriteLine($"[sanctum] hub doorway 0x{hub.DoorwayId:x} " +
            (doorway is not null ? $"from tile object at ({doorway.X}, {doorway.Y}) {doorway.Model}" : "at the door (no tile object)"));
        await SyncDoor(player, hub);
    }

    /// <summary>Opens the airlock door while a run is active or a Forbidden Tome sits in the Relic Altar; walking
    /// through the open door starts the run (consuming the tome and Relics) and opens the Sanctum Map.</summary>
    public async Task OnTick(Player player)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash) || Of(player) is not { EntranceDoorId: not 0 } hub) return;
        var view = hub.Views.GetOrCreateValue(player);
        await SyncDoor(player, hub, view);
        if (view.Open != true) { view.AtDoor = false; return; }

        var pos = player.Walk.Position(AreaTime(player));
        long dx = pos.X - EntranceDoorSpot.X, dy = pos.Y - EntranceDoorSpot.Y;
        bool atDoor = dx * dx + dy * dy <= DoorEnterRadius * DoorEnterRadius;
        if (atDoor && !view.AtDoor)
        {
            view.AtDoor = true;
            await OpenSanctumMapFromHub(player);
        }
        else if (!atDoor) view.AtDoor = false;
    }

    /// <summary>Shows <paramref name="player"/> the door as their own altar has it: sent to them alone, so in a shared
    /// Foyer each player sees it open only for their own run (the world keeps it closed for newcomers).</summary>
    async Task SyncDoor(Player player, HubObjects hub, DoorView? view = null)
    {
        if (hub.DoorStates is null || hub.EntranceDoorId == 0) return;
        view ??= hub.Views.GetOrCreateValue(player);
        // Locked until a Forbidden Tome is in the Relic Altar (an unfinished run continues through Divinia's Sanctum Map).
        bool open = FindAltarTome(player) is { } tome && SanctumTome.HoldsRun(tome.Item)
            && _encounter.LoadRun(player) is { Active: true };
        if (open == view.Open) return;
        view.Open = open;
        // Set() marks the state server-owned (flag 0x02) so the client keeps "closed" instead of its own default.
        var states = hub.DoorStates.Set("open", open ? 1 : 0);
        var info = QuestObjectTypes.Find(AirlockDoorType);
        int smIndex = info is null ? 3 : info.Components.ToList().IndexOf("StateMachine");
        // 0x02bc is not an EntityMessage: as this player's own world record it stays ordered behind the frame's queued
        // records instead of overtaking them on the socket.
        await SendOwnWorldRecord(player, InstanceEntities.StateMachineUpdate(hub.EntranceDoorId, (byte)Math.Max(0, smIndex), states),
            open ? "0x02bc Sanctum airlock door open" : "0x02bc Sanctum airlock door closed");
        if (hub.DoorwayId != 0) await SanctumEncounter.SendObjectStateTo(player, hub.DoorwayId, "sanctum_ready", open ? 1 : 0);
    }

    /// <summary>The Forbidden Tome in the Relic Altar's tome slot (<c>CurrentSanctumRun1</c>), if any.</summary>
    static InventoryItem? FindAltarTome(Player player) => SanctumTome.InAltar(player);

    public Task OnAreaPopulated(AreaPopulated area) => EnsureHubObjects(area.Player);

    /// <summary>Spawns hub objects and sends the hub's target airlock for an active run (never opens the map in the
    /// Foyer). In Act 7 Fellshrine Ruins (<c>2_7_3</c>), spawns the authored <c>sanctum_entrance.arm</c> blocker and
    /// markers.</summary>
    public async Task OnPlayerEntered(Player player)
    {
        if (player.Layout.Id == FellshrineAreaId)
        {
            await EnsureFellshrineEntranceAsync(player);
            return;
        }
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return;
        await EnsureHubObjects(player);
        // The Relic Locker and the Altar's first slots need SanctumIntroSeenRelicDevice (the client re-checks it).
        await SanctumRelicSlots.OnSanctumReached(player);

        var run = _encounter.LoadRun(player);
        if (run is { Active: true } && SanctumWire.TargetAirlockHash(run) is { } airlock)
            await SanctumWire.SendHubAirlock(player, airlock);
    }

    static bool IsFellshrineSanctumOpen(Player player)
    {
        lock (player.Character.LeagueQuestFlags)
        {
            var lqfs = player.Character.LeagueQuestFlags;
            return lqfs.Contains(LqfDiviniaIntro)
                || lqfs.Contains(LqfDiviniaSanctumUnlocked)
                || lqfs.Contains(SanctumRelicSlots.IntroComplete)
                || lqfs.Contains(SanctumRelicSlots.SeenRelicDevice);
        }
    }

    static int ComponentIndex(IReadOnlyList<string> components, string name)
    {
        for (int i = 0; i < components.Count; i++)
            if (components[i] == name) return i;
        return -1;
    }

    async Task EnsureFellshrineEntranceAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var startArea = player.Area;
        var startInstance = player.Instance;
        bool StillInArea() => !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
            && ReferenceEquals(player.Area, startArea) && ReferenceEquals(player.Instance, startInstance);

        int open = IsFellshrineSanctumOpen(player) ? 1 : 0;
        var state = new FellshrineState { Area = new WeakReference<GameArea>(startArea), Open = open };
        _fellshrine.AddOrUpdate(player, state);
        startInstance?.ContentState.TryRemove(FellshrineBlockerKeyPrefix + player.Id, out _);

        var roomObjects = player.Layout.Level?.RoomObjects;
        if (roomObjects is null || roomObjects.Count == 0) return;

        foreach (var o in roomObjects)
        {
            if (!StillInArea()) return;
            bool isBlocker = o.Type == FellshrineBlockerType;
            if (!isBlocker && o.Type is not (FellshrineMarkerType or FellshrineMarker2Type)) continue;
            if (QuestObjectTypes.Find(o.Type) is not { } info
                || !QuestObject.CanSerialize(info.Components, isBlocker))
                continue;

            uint id = player.TakeObjectId();
            string? model = isBlocker && !string.IsNullOrEmpty(o.Model) && o.Model != info.AnimatedModel
                ? o.Model : null;
            var obj = new QuestObject(o.X, o.Y, info.Components, o.Rotation,
                !float.IsFinite(o.Z) ? null : o.Z, model)
            {
                StateMachine = isBlocker ? FellshrineBlockerStates.Set("open", open) : null,
                Scale = float.IsFinite(o.Scale) && o.Scale > 0f ? o.Scale : 1f,
                Flipped = o.Mirrored,
            };
            byte[] packet = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(o.Type), obj.Blob());
            string label = isBlocker
                ? $"0x02bb SanctumFellshrineBlocker 0x{id:x} at ({o.X}, {o.Y}), open={open}"
                : $"0x02bb {o.Type.Split('/')[^1]} 0x{id:x} at ({o.X}, {o.Y})";
            bool sent;
            var prevView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                sent = await SendWorldCreate(player, id, () => packet, label, wake: true, awaitBirth: false);
            }
            finally { Program.ViewOf.Value = prevView; }
            if (!StillInArea()) return;
            if (sent && isBlocker)
            {
                state.BlockerId = id;
                state.Open = open;
                if (startInstance is { } inst)
                    inst.ContentState[FellshrineBlockerKeyPrefix + player.Id] = $"{id},{open}";
            }
        }
    }

    /// <summary>Live-transitions Act 7 Fellshrine Ruins <c>SanctumFellshrineBlocker</c> (<c>open: 0 -&gt; 1</c>) once
    /// Divinia / Sanctum unlock flags are granted while the player is in <c>2_7_3</c>.</summary>
    public Task SyncFellshrineEntranceAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || player.Layout.Id != FellshrineAreaId)
            return Task.CompletedTask;
        if (!_fellshrine.TryGetValue(player, out var state)
            || state.Area is null || !state.Area.TryGetTarget(out var area) || !ReferenceEquals(area, player.Area))
        {
            uint savedId = 0;
            int savedOpen = 0;
            if (player.Instance is { } instance
                && instance.ContentState.TryGetValue(FellshrineBlockerKeyPrefix + player.Id, out var saved))
            {
                var f = saved.Split(',');
                if (f.Length == 2 && uint.TryParse(f[0], out uint parsedId) && int.TryParse(f[1], out int parsedOpen)
                    && ReferenceEquals(player.Area.Delta.ViewerOf(parsedId, player), player))
                {
                    savedId = parsedId;
                    savedOpen = parsedOpen;
                }
            }
            state = new FellshrineState
            {
                Area = new WeakReference<GameArea>(player.Area),
                BlockerId = savedId,
                Open = savedOpen,
            };
            _fellshrine.AddOrUpdate(player, state);
        }
        if (state.BlockerId == 0) return Task.CompletedTask;

        int want = IsFellshrineSanctumOpen(player) ? 1 : 0;
        return want == state.Open ? Task.CompletedTask : SendFellshrineOpenAsync(player, state, want);
    }

    static bool IsOutputFailure(Player player, Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException)
            && (player.Closed || player.LeavingArea || Program.OutputEnded(player)
                || player.Connection.Ended.Task.IsCompleted));

    static async Task SendFellshrineOpenAsync(Player player, FellshrineState state, int want)
    {
        var startArea = player.Area;
        var startInstance = player.Instance;
        var info = QuestObjectTypes.Find(FellshrineBlockerType);
        int smIndex = info is null ? 3 : ComponentIndex(info.Components, "StateMachine");
        byte[] packet = InstanceEntities.StateMachineUpdate(state.BlockerId, (byte)Math.Max(0, smIndex),
            FellshrineBlockerStates.Set("open", want));
        bool admitted;
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            admitted = await SendWorldRecord(player, state.BlockerId, () => packet,
                $"0x02bc SanctumFellshrineBlocker 0x{state.BlockerId:x} open={want}");
        }
        catch (Exception ex) when (IsOutputFailure(player, ex)) { return; }
        finally { Program.ViewOf.Value = prevView; }
        if (admitted && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
            && ReferenceEquals(player.Area, startArea) && ReferenceEquals(player.Instance, startInstance))
        {
            state.Open = want;
            if (startInstance is { } inst)
                inst.ContentState[FellshrineBlockerKeyPrefix + player.Id] = $"{state.BlockerId},{want}";
        }
    }

    /// <summary>Handles clicking the Relic Altar, Relic Locker, or Sanctum Entrance Door in the Foyer.</summary>
    public async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return false;
        if (Of(player) is not { } hub) return false;

        if (use.TargetId == hub.RelicAltarId)
        {
            await OpenRelicAltarWindow(player, hub.RelicAltarId);
            return true;
        }

        if (use.TargetId == hub.RelicLockerId)
        {
            // The Game module's Relic Locker window: its locker rules (Relics only, window open) guard every move.
            await WorldOf(player).OpenWindow(LeagueLockers.RelicWindow, InstanceWaypoints.RelicLockerUi, "0x007b open Relic Locker (0x46)");
            return true;
        }

        if (use.TargetId == hub.EntranceDoorId || (use.TargetId == hub.DoorwayId && hub.DoorwayId != 0))
        {
            await OpenSanctumMapFromHub(player);
            return true;
        }

        return false;
    }

    async Task OpenRelicAltarWindow(Player player, uint objectId)
    {
        global::Game.CloseBenchState(player);
        player.ModuleWindow = SanctumWire.RelicAltarWindow;
        var here = player.Walk.Position(AreaTime(player));
        player.ModuleWindowAnchor = (SanctumWire.RelicAltarWindow, here.X, here.Y);
        await SanctumWire.OpenRelicAltar(player, objectId);
    }

    /// <summary>Sends the hub's target airlock and hands off to that airlock (the Foyer never opens <c>SanctumMapWindow</c>).</summary>
    public async Task OpenSanctumMapFromHub(Player player, uint objectId = 0)
    {
        _ = objectId;
        if (player.LeavingArea) return;
        var run = _encounter.LoadRun(player);
        if (run is null || !run.Active)
            run = await TryStartNewRunFromHub(player);
        if (run is null || !run.Active)
            return;

        if (run.IsInBeyond)
        {
            await _encounter.EnterBeyond(player, run);
            return;
        }

        // Never skip an already-entered uncleared room (or a cleared Floor 4 boss waiting on Beyond): resume it in-place and preserve pending RoomAureus.
        if (run.CurrentStage >= 0 && (!run.CurrentRoomCleared
            || (run.NextRoomChoices().Count == 0 && run.CurrentFloor + 1 >= SanctumRun.FloorCount))
            && run.CurrentNode() is { } activeNode)
        {
            await _encounter.EnterRoom(player, run, activeNode, newInstance: false);
            return;
        }

        if (run.CurrentRoomCleared && run.NextRoomChoices().Count == 0 && run.CurrentFloor + 1 < SanctumRun.FloorCount)
            _encounter.AdvanceToNextFloor(player, run);
        if (SanctumWire.TargetAirlockHash(run) is not { } airlock)
            return;

        await SanctumWire.SendHubAirlock(player, airlock);
        await ChangeArea(player, new PendingTransfer(airlock, 0, New: true, AtSpawn: true),
            $"Enter Sanctum airlock 0x{airlock:x4} (floor {run.CurrentFloor + 1}, {Math.Clamp(run.NextRoomChoices().Count, 1, 3)} door(s))");
    }

    /// <summary>Re-sends the hub door's open state for this player after a run/tome change.</summary>
    public Task RefreshDoor(Player player) => Of(player) is { } hub ? SyncDoor(player, hub) : Task.CompletedTask;

    bool AltarWindowOpen(Player player) =>
        SanctumTables.IsSanctumFoyerArea(player.Layout.Hash) && Of(player) is { RelicAltarId: not 0 }
        && player.ModuleWindow == SanctumWire.RelicAltarWindow && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;

    static bool IsAltarRow(byte row) =>
        row is SanctumRelics.RelicAltarInventoryId or SanctumRelics.SpecialRelicInventoryId or SanctumRelics.CurrentRunInventoryId;

    /// <summary>Guards manual <c>0x0028</c> picks out of the Relic Altar rows (76, 78, 82) unless the altar window is open in the Foyer.</summary>
    public bool RefusedAltarPick(Player player, InstanceItems.PickUpItem pick)
    {
        if (PlayerInventories.Row(pick.InventoryId) is not byte row || !IsAltarRow(row)) return false;
        if (!AltarWindowOpen(player)) return true;
        if (row == SanctumRelics.CurrentRunInventoryId)
            _encounter.FlushRun(player, notify: false);
        return false;
    }

    /// <summary>
    /// Guards manual <c>0x002a</c> placements into the Relic Altar grid (<c>Relics1</c>), Special Relic slot
    /// (<c>SanctumSpecialRelic1</c>), and Tome slot (<c>CurrentSanctumRun1</c>) against locked cells, missing flags,
    /// wrong item types, or a closed altar window.
    /// </summary>
    public bool RefusedAltarPlace(Player player, InstanceItems.PlaceItem place)
    {
        if (PlayerInventories.Row(place.InventoryId) is not byte row || !IsAltarRow(row)) return false;
        if (!AltarWindowOpen(player)) return true;

        var held = ItemsOf(player).Items(PlayerInventories.Cursor).FirstOrDefault();
        if (held is null) return false;
        if (place.X > int.MaxValue || place.Y > int.MaxValue) return true;
        if (RefusedAltarPlacement(player, row, held.Item, (int)place.X, (int)place.Y, replacedId: 0)) return true;
        if (row == SanctumRelics.CurrentRunInventoryId && ItemsOf(player).Items(row).Count != 0)
            _encounter.FlushRun(player, notify: false);
        return false;
    }

    /// <summary>Guards <c>0x004a</c> item actions/swaps onto existing items in the Relic Altar rows (76, 78, 82) with the same checks as <see cref="RefusedAltarPlace"/>.</summary>
    public bool RefusedAltarItemAction(Player player, InstanceItems.ItemAction action)
    {
        if (PlayerInventories.Row(action.InventoryId) is not byte row || !IsAltarRow(row)) return false;
        if (!AltarWindowOpen(player)) return true;

        var inv = ItemsOf(player);
        var held = inv.Items(PlayerInventories.Cursor).FirstOrDefault();
        var target = inv.Items(row).FirstOrDefault(i => i.Id == action.ItemId);
        if (held is null || target is null) return true;
        if (RefusedAltarPlacement(player, row, held.Item, target.X, target.Y, replacedId: target.Id)) return true;
        if (row == SanctumRelics.CurrentRunInventoryId)
            _encounter.FlushRun(player, notify: false);
        return false;
    }

    bool RefusedAltarPlacement(Player player, byte row, Item item, int px, int py, uint replacedId)
    {
        var catalog = ItemsFor(player);
        var shape = ShapeOf(item) ?? new(1, 1, "");

        if (row == SanctumRelics.CurrentRunInventoryId)
            return !(SanctumTome.IsTome(item) || SanctumTome.IsResearch(item));

        if (row == SanctumRelics.SpecialRelicInventoryId)
            return catalog.ByHash(item.TypeHash)?.Class != "SanctumSpecialRelic"
                || !SanctumRelicSlots.IsSpecialRelicSlotUnlocked(player);

        if (catalog.ByHash(item.TypeHash)?.Class != "Relic") return true;
        if (item.Rarity == ItemRarity.Unique)
        {
            foreach (var existing in ItemsOf(player).Items(SanctumRelics.RelicAltarInventoryId))
            {
                if (existing.Item.Rarity != ItemRarity.Unique || existing.Id == replacedId) continue;
                var es = ShapeOf(existing.Item) ?? new(1, 1, "");
                bool overlaps = px < existing.X + es.Width && px + shape.Width > existing.X
                    && py < existing.Y + es.Height && py + shape.Height > existing.Y;
                if (!overlaps) return true;
            }
        }
        return !SanctumRelicSlots.IsAltarRectUnlocked(player, px, py, shape.Width, shape.Height);
    }

    // Native C→S 0x0106 selectors (FUN_140311390 / FUN_1403113c0 / FUN_140311590):
    // 0 = Main/Expanded inventory, 1 = RelicStorage1 (row 77), 2 = Relics1 (row 76), 3 = CurrentSanctumRun1 (row 82).
    const byte SelectorInventory = 0, SelectorLocker = 1, SelectorAltar = 2, SelectorRunTome = 3;

    static bool IsAllowedQuickMovePair(byte sourceSelector, byte targetSelector) =>
        (sourceSelector, targetSelector) is
            (SelectorInventory, SelectorLocker) or (SelectorLocker, SelectorInventory)
            or (SelectorInventory, SelectorAltar) or (SelectorAltar, SelectorInventory)
            or (SelectorInventory, SelectorRunTome) or (SelectorRunTome, SelectorInventory);

    /// <summary>
    /// C→S 0x0106 (9 bytes: u16 opcode, u32 BE item id, u8 fromExpanded, u8 sourceSelector, u8 targetSelector):
    /// Ctrl+click of a Forbidden Tome/Research Tome or Relic between player inventory and the Relic Altar or Relic Locker,
    /// with native selector, open-window, unlocked <c>RelicInventoryLayout</c> cell, flag 1030, ownership, and
    /// in-transaction space validation.
    /// </summary>
    public async Task<bool> OnRelicAltarMove(Player player, byte[] bytes)
    {
        if (bytes.Length < 9) return true;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;

        uint itemId = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2));
        bool fromExpanded = bytes[6] != 0;
        byte sourceSelector = bytes[7];
        byte targetSelector = bytes[8];
        if (itemId == 0 || !IsAllowedQuickMovePair(sourceSelector, targetSelector)) return true;
        if (fromExpanded && (sourceSelector != SelectorInventory || !ExpandedInventoryGranted(player))) return true;

        bool touchesLocker = sourceSelector == SelectorLocker || targetSelector == SelectorLocker;
        bool touchesAltar = sourceSelector is SelectorAltar or SelectorRunTome || targetSelector is SelectorAltar or SelectorRunTome;
        if (touchesLocker && player.ModuleWindow != LeagueLockers.RelicWindow)
        {
            Console.WriteLine("[sanctum] <= 0x0106 quick-move refused: Relic Locker window is not open");
            return true;
        }
        if (touchesAltar && (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)
            || Of(player) is not { RelicAltarId: not 0 } || player.ModuleWindow != SanctumWire.RelicAltarWindow))
        {
            Console.WriteLine("[sanctum] <= 0x0106 quick-move refused: Relic Altar window is not open");
            return true;
        }

        var inv = ItemsOf(player);
        var catalog = ItemsFor(player);
        bool expandedGranted = ExpandedInventoryGranted(player);

        byte actualFrom = 0;
        byte actualTo = 0;
        InventoryItem? placed = null;
        bool refusedNoRoom = false;

        if (sourceSelector == SelectorRunTome)
            _encounter.FlushRun(player, notify: false);

        Saves.Atomically(() =>
        {
            if (inv.IsOffered(itemId)) return;
            if (inv.RowOf(itemId) is not byte from) return;
            bool sourceMatches = sourceSelector switch
            {
                SelectorInventory => from == (fromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory),
                SelectorLocker => from == SanctumRelics.RelicLockerInventoryId,
                SelectorAltar => from is SanctumRelics.RelicAltarInventoryId or SanctumRelics.SpecialRelicInventoryId,
                SelectorRunTome => from == SanctumRelics.CurrentRunInventoryId,
                _ => false,
            };
            if (!sourceMatches) return;

            var live = inv.Items(from).FirstOrDefault(i => i.Id == itemId);
            if (live is null) return;
            string? itemClass = catalog.ByHash(live.Item.TypeHash)?.Class;
            bool isTome = SanctumTome.IsTome(live.Item) || SanctumTome.IsResearch(live.Item);
            bool isSpecialRelic = itemClass == "SanctumSpecialRelic";
            bool isRegularRelic = itemClass == "Relic";

            // Validate item legality for the selector pair.
            bool pairIsTome = sourceSelector == SelectorRunTome || targetSelector == SelectorRunTome;
            if (pairIsTome)
            {
                if (!isTome) return;
            }
            else if (!isRegularRelic && !isSpecialRelic)
            {
                return;
            }

            var shape = ShapeOf(live.Item) ?? new(1, 1, "");
            byte to;
            (byte X, byte Y)? cell = null;

            switch (targetSelector)
            {
                case SelectorRunTome:
                    to = SanctumRelics.CurrentRunInventoryId;
                    if (inv.Items(to).Count == 0) cell = (0, 0);
                    break;

                case SelectorAltar:
                    if (isSpecialRelic)
                    {
                        if (!SanctumRelicSlots.IsSpecialRelicSlotUnlocked(player)) return;
                        to = SanctumRelics.SpecialRelicInventoryId;
                        if (inv.Items(to).Count == 0) cell = (0, 0);
                    }
                    else
                    {
                        to = SanctumRelics.RelicAltarInventoryId;
                        if (live.Item.Rarity == ItemRarity.Unique
                            && inv.Items(to).Any(i => i.Item.Rarity == ItemRarity.Unique))
                            return;
                        cell = SanctumRelicSlots.FindFreeUnlockedAltarCell(player, inv, shape, ShapeOf);
                    }
                    break;

                case SelectorLocker:
                    to = SanctumRelics.RelicLockerInventoryId;
                    cell = inv.FreeCell(to, shape.Width, shape.Height, ShapeOf);
                    break;

                case SelectorInventory:
                    to = PlayerInventories.MainInventory;
                    cell = inv.FreeCell(to, shape.Width, shape.Height, ShapeOf);
                    if (cell is null && expandedGranted)
                    {
                        to = PlayerInventories.ExpandedInventory;
                        cell = inv.FreeCell(to, shape.Width, shape.Height, ShapeOf);
                    }
                    break;

                default:
                    return;
            }

            if (cell is not { } dest)
            {
                refusedNoRoom = true;
                return;
            }

            if (inv.Remove(from, live.Id) is not { } taken) return;
            actualFrom = from;
            actualTo = to;
            placed = inv.Put(to, taken with { X = dest.X, Y = dest.Y });
        });

        if (placed is null)
        {
            if (refusedNoRoom)
                Console.WriteLine($"[sanctum] <= 0x0106 quick-move item {itemId} ({sourceSelector}->{targetSelector}): refused (no room or locked altar slots)");
            return true;
        }

        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(actualFrom), inv.NextRevision(actualFrom), [itemId], []),
            $"0x00bf inventory {PlayerInventories.InventoryId(actualFrom)}: relic quick-move out item {itemId}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(actualTo), inv.NextRevision(actualTo), [], [placed]),
            $"0x00bf inventory {PlayerInventories.InventoryId(actualTo)}: relic quick-move in item {placed.Id} at ({placed.X}, {placed.Y})");
        Console.WriteLine($"[sanctum] <= 0x0106 relic quick-move item {itemId} row {actualFrom} -> row {actualTo} " +
            $"(selectors {sourceSelector}->{targetSelector}, expanded={fromExpanded})");
        if (actualFrom == SanctumRelics.CurrentRunInventoryId || actualTo == SanctumRelics.CurrentRunInventoryId)
            await RefreshDoor(player);
        return true;
    }

    /// <summary>Handles Divinia's dialogue options in the Forbidden Sanctum hub without suppressing normal dialogue text.</summary>
    public async Task<bool> OnNpcOption(NpcOption talk)
    {
        var player = talk.Player;
        if (player.Layout.Id == FellshrineAreaId)
        {
            await SyncFellshrineEntranceAsync(player);
            return false;
        }
        if (!SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return false;

        string opt = talk.Option ?? "";
        if (opt.Equals("Relic Reward", StringComparison.OrdinalIgnoreCase))
        {
            await SanctumRelicSlots.OnFreeRelicTaken(player);
            return false; // Let Divinia's reward offer (NPCTalk#2903, offer 122) play normally.
        }
        if (opt.Equals("Offer Relic", StringComparison.OrdinalIgnoreCase))
        {
            await SanctumRelicSlots.OnFreeRelicTaken(player);
            await WorldOf(player).NpcClose($"0x0084 close Divinia dialogue ({opt})");
            if (_encounter.LoadRun(player) is { Active: true })
                await OpenSanctumMapFromHub(player);
            else
                await OpenRelicAltarWindow(player, Of(player)?.RelicAltarId ?? 0);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Starts a new 3.29 Forbidden Sanctum run ONLY when the player provides a Forbidden Tome
    /// (<c>Metadata/Items/Sanctum/SanctumKey</c>) in the Relic Altar (<c>CurrentSanctumRun1</c>) or inventory.
    /// Consumes the Forbidden Tome (and any equipped Unique Relic) and syncs the inventory removal to the client.
    /// </summary>
    public async Task<SanctumRun?> TryStartNewRunFromHub(Player player)
    {
        var inv = ItemsOf(player);
        // Retail: the tome must be in the Relic Altar's tome slot, not just carried.
        var tome = FindAltarTome(player);

        // A Research tome carries its own run: continue it. Only consume a Research tome when it positively decodes
        // to a failed or completed run; never delete a tome whose run JSON failed to deserialize.
        if (tome is not null && SanctumTome.HoldsRun(tome.Item))
        {
            var decoded = _encounter.LoadRun(player) ?? SanctumTome.RunOf(tome.Item);
            if (decoded is null)
            {
                Console.WriteLine($"[sanctum] altar research tome 0x{tome.Id:x} could not be decoded; preserving tome");
                return null;
            }
            if (decoded.Active) return decoded;
            if (!decoded.Failed && !decoded.Completed) return null;
            try
            {
                Saves.Atomically(() =>
                {
                    if (SanctumTome.ReplaceInSave(player, tome, null) is not null)
                        throw new SanctumTome.AbortSave();
                });
                await SanctumTome.Notify(player, tome.Id, null);
            }
            catch (SanctumTome.AbortSave) { }
            return null;
        }

        if (tome is null)
        {
            return null;
        }

        int areaLevel = Math.Clamp((int)tome.Item.ItemLevel, 68, 83);
        var (bonuses, uniqueName, uniqueEntry) = SanctumRelics.CollectRelics(player);

        // Unique Relics with a Sanctum area level restriction (e.g. The Original Scripture = 83, The Broken Censer = 75)
        // require a Tome of at least that level; reject at the Altar before consuming the relic or tome.
        int minAreaLevel = SanctumRelics.UniqueRelicStat(uniqueName, Stat.LocalUniqueRelicSanctumLevelRestriction);
        if (minAreaLevel <= 0 && string.Equals(uniqueName, SanctumTables.OriginalScriptureName, StringComparison.OrdinalIgnoreCase))
            minAreaLevel = 83;
        if (minAreaLevel > 0 && areaLevel < minAreaLevel)
            return null;

        var run = SanctumRun.CreateNew(areaLevel, bonuses, uniqueName, Random.Shared);
        // Retail: the Forbidden Tome becomes "Sanctum Archives Research", which carries this run, and the Unique Relic in
        // the altar is used up. One save: if the tome cannot take the run, the relic stays.
        byte usedRow = 0;
        InventoryItem? placed = null;
        if (SanctumTome.Carrying(tome.Item, run) is { } research)
        {
            try
            {
                placed = Saves.Atomically(() =>
                {
                    if (uniqueEntry is not null)
                    {
                        usedRow = inv.Items(SanctumRelics.SpecialRelicInventoryId).Any(e => e.Id == uniqueEntry.Id)
                            ? SanctumRelics.SpecialRelicInventoryId : SanctumRelics.RelicAltarInventoryId;
                        if (inv.Remove(usedRow, uniqueEntry.Id) is null) throw new SanctumTome.AbortSave();
                    }
                    return SanctumTome.ReplaceInSave(player, tome, research) ?? throw new SanctumTome.AbortSave();
                });
            }
            catch (SanctumTome.AbortSave) { placed = null; }
        }
        if (placed is null)
        {
            return null;
        }
        if (uniqueEntry is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(usedRow), inv.NextRevision(usedRow), [uniqueEntry.Id], []),
                $"0x00bf consume Unique Relic '{uniqueName}' from inventory {usedRow}");
        await _encounter.AdoptTome(player, tome.Id, placed, run);
        await SanctumRelicSlots.OnIntroCompleted(player);

        return run;
    }

    static async Task<uint> SpawnHubObject(Player player, string typePath, int x, int y, float rotation, string? model, string label) =>
        (await SpawnHubObjectWithStates(player, typePath, x, y, rotation, model, label)).Id;

    static async Task<(uint Id, StateMachineData? States)> SpawnHubObjectWithStates(Player player, string typePath, int x, int y,
        float rotation, string? model, string label, float scale = 1f)
    {
        uint id = player.TakeObjectId();
        var info = QuestObjectTypes.Find(typePath);
        if (info is null) return (0, null);

        var types = ClientTables.TableOrNull("object_types");
        var shared = ObjectTypes.SharedStates();
        StateMachineData? sm = types is { Count: > 0 } && types.First("type", typePath) is { } row
            ? ObjectTypes.StateMachine(row, shared)
            : null;

        if (!QuestObject.CanSerialize(info.Components, sm is not null)) return (0, null);

        var obj = new QuestObject(x, y, info.Components, rotation, Model: model) { StateMachine = sm, Scale = scale };
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(typePath), obj.Blob());
        await SendWorldCreate(player, id, () => blob, $"0x02bb {label} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
        await SanctumEncounter.EnableInteraction(player, id, info.Components, label);
        return (id, sm);
    }
}
