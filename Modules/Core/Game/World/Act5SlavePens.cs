using System.Globalization;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static CampaignBossHelpers;
using static Game;

/// <summary>
/// Act 5 The Slave Pens (1_5_1) intro script (3.4): the arrival crater effects step 1→2 (+0.75 s) →3 (+4.7 s), the
/// spear-ladder <c>ProximitySpearLadderOnce</c> waits in state 1, steps 2 when Krow dies, 3 as a player comes within
/// 30 cells, falls for 3.3 s and steps 4 while the tower exit <c>tower_v01_01_area_transition.ao</c> appears, the
/// <c>BloodWingIntro</c> plays on approach, and the <c>SlavePensDoubleDoors</c> open when the ambush packs wake then
/// close three seconds later. Runtime state is persisted in <see cref="InstanceState.ContentState"/> so module reloads
/// resume cleanly from the tick loop without duplicating shared objects or stalling ladder transitions.
/// </summary>
public static partial class Game
{
    const string SlavePens = "1_5_1";
    const string SpearLadderType = "Metadata/Terrain/Act5/Area1/Objects/ProximitySpearLadderOnce";
    const string BloodWingIntroType = "Metadata/QuestObjects/Act5/BloodWingIntro";
    const string SlavePensDoorsType = "Metadata/Terrain/Theopolis/SlaveDens/Objects/SlavePensDoubleDoors";
    const string SlavePensStateKey = "Act5SlavePens/State";
    public const string TowerTransitionModel = "tower_v01_01_area_transition.ao";
    public const string LadderStateKey = "slave_pens_ladder_state";
    public static bool SlavePensTowerExitReady(Player player) =>
        player.Instance?.ContentState.TryGetValue(LadderStateKey, out var state) == true && state == "4";

    sealed record SavedSlavePensDoor(uint Id, int X, int Y, byte State, bool Triggered, double CloseAt);
    sealed record SavedSlavePensState(
        byte LadderState,
        double FallEndsAt,
        uint LadderId,
        bool LadderSpawned,
        uint BloodWingId,
        bool BloodWingSpawned,
        bool BloodWingTriggered,
        int IntroSent,
        uint TowerExitId,
        SavedSlavePensDoor[] Doors);

    sealed class SlavePensDoorState(uint id, GlyphQuest.Placement placement, byte state = 1, bool triggered = false, double closeAt = 0)
    {
        public uint Id { get; } = id;
        public GlyphQuest.Placement Placement { get; } = placement;
        public byte State = state;
        public bool Triggered = triggered;
        public double CloseAt = closeAt;
    }

    sealed class SlavePensRuntime
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Hydrated;
        public uint LadderId;
        public GlyphQuest.Placement? LadderPlacement;
        public byte LadderState = 1;
        public double FallEndsAt;
        public bool LadderSpawned;
        public bool LadderCreating;
        public uint BloodWingId;
        public GlyphQuest.Placement? BloodWingPlacement;
        public bool BloodWingSpawned, BloodWingTriggered;
        public bool BloodWingCreating;
        public readonly List<SlavePensDoorState> Doors = [];
        public readonly HashSet<uint> DoorsCreating = [];
        public int IntroSent = 1;
        public uint TowerExitId;
        sealed class ViewerObjectKeyComparer : IEqualityComparer<(Player Viewer, uint ObjectId)>
        {
            public static readonly ViewerObjectKeyComparer Instance = new();
            public bool Equals((Player Viewer, uint ObjectId) x, (Player Viewer, uint ObjectId) y) =>
                ReferenceEquals(x.Viewer, y.Viewer) && x.ObjectId == y.ObjectId;
            public int GetHashCode((Player Viewer, uint ObjectId) obj) =>
                HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Viewer), obj.ObjectId);
        }

        public readonly HashSet<(Player Viewer, uint ObjectId)> AdmittedCreates = new(ViewerObjectKeyComparer.Instance);
        public readonly HashSet<(Player Viewer, uint ObjectId)> InFlightCreates = new(ViewerObjectKeyComparer.Instance);
        public readonly Dictionary<Player, byte> LadderStateDelivered = new(ReferenceEqualityComparer.Instance);
        public readonly HashSet<Player> InFlightLadderUpdate = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<Player, byte> BloodWingStateDelivered = new(ReferenceEqualityComparer.Instance);
        public readonly HashSet<Player> InFlightBloodWingUpdate = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<(Player Viewer, uint DoorId), byte> DoorStateDelivered = new(ViewerObjectKeyComparer.Instance);
        public readonly HashSet<(Player Viewer, uint DoorId)> InFlightDoorUpdate = new(ViewerObjectKeyComparer.Instance);
        public readonly Dictionary<(Player Viewer, uint EffectId), byte> CraterStateDelivered = new(ViewerObjectKeyComparer.Instance);
        public readonly HashSet<(Player Viewer, uint EffectId)> InFlightCraterUpdate = new(ViewerObjectKeyComparer.Instance);
        public readonly HashSet<Player> TowerExitDelivered = new(ReferenceEqualityComparer.Instance);
        public readonly HashSet<Player> InFlightTowerExit = new(ReferenceEqualityComparer.Instance);
    }

    enum SlavePensPropKind : byte { BloodWing, Door, Crater }

    readonly record struct SlavePensCreateOp(
        uint Id,
        string Type,
        GlyphQuest.Placement Placement,
        byte State,
        bool Shared,
        bool IsLadder,
        bool IsBloodWing,
        bool IsDoor);

    readonly record struct SlavePensLadderSyncOp(Player Member, uint LadderId, byte TargetState, bool NeedsLadderUpdate, bool NeedsTowerExit);

    readonly record struct SlavePensPropSyncOp(Player Member, uint ObjectId, byte Component, byte TargetState, SlavePensPropKind Kind, string Log);

    static readonly RuleTable<InstanceState, SlavePensRuntime> SlavePensRuntimes = new();

    static GlyphQuest.Placement SlavePensPlacement(PlacedTileObject o) =>
        new(o.Type, o.Model, o.X, o.Y, o.Rotation, float.IsNaN(o.Z) ? null : o.Z, o.Code)
        {
            Flipped = o.Mirrored,
            Scale = o.Scale,
        };

    static GlyphQuest.Placement? FindSlavePensObject(Player player, string type)
    {
        if (player.Layout.Level is not { } level) return null;
        foreach (var o in level.RoomObjects)
            if (o.Type == type) return SlavePensPlacement(o);
        foreach (var o in level.TileQuestObjects)
            if (o.Type == type) return SlavePensPlacement(o);
        return null;
    }

    static List<GlyphQuest.Placement> FindSlavePensDoors(Player player)
    {
        List<GlyphQuest.Placement> doors = [];
        if (player.Layout.Level is not { } level) return doors;
        HashSet<(int X, int Y)> seen = [];
        foreach (var o in level.RoomObjects.Concat(level.TileQuestObjects))
        {
            if (o.Type != SlavePensDoorsType || !seen.Add((o.X, o.Y))) continue;
            doors.Add(SlavePensPlacement(o));
        }
        return doors;
    }

    static byte[] SlavePensObjectBlob(QuestObjectTypes.Info info, GlyphQuest.Placement at, byte state)
    {
        string? model = info.OwnModel ? null : (string.IsNullOrEmpty(at.Model) ? info.Model : at.Model);
        return new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, model, TransitionState: state)
        {
            Flipped = at.Flipped,
            Scale = at.Scale,
        }.Blob();
    }

    static bool HasExistingOrPendingCreate(Player player, uint id) =>
        id != 0 && (player.Area.Objects.Has(id)
            || (player.Area.Owned && player.Area.Delta.HasCreateFor(id, player))
            || player.Connection.WorldOutput.HasDirect(id));

    static bool HasExistingOrPendingPrivateCreate(Player player, uint id) =>
        id != 0 && ((player.Area.Owned && player.Area.Delta.HasCreateFor(id, player))
            || player.Connection.WorldOutput.HasDirect(id));

    static void RefreshRetainedPropCreate(Player player, uint objectId, string objectType, GlyphQuest.Placement? at, byte state)
    {
        if (objectId == 0 || at is null) return;
        if (!player.Area.Objects.Has(objectId)) return;
        if (QuestObjectTypes.Find(objectType) is not { } info || !QuestObject.CanSerialize(info.Components)) return;
        var blob = SlavePensObjectBlob(info, at, state);
        player.Area.Objects.ReplaceCreate(objectId,
            InstanceEntities.CreateObject(objectId, InstanceEntities.ObjectTypeHash(objectType), blob));
    }

    static void RefreshRetainedLadderCreate(Player player, SlavePensRuntime runtime)
    {
        if (!runtime.LadderSpawned) return;
        RefreshRetainedPropCreate(player, runtime.LadderId, SpearLadderType, runtime.LadderPlacement, runtime.LadderState);
    }

    static void RefreshRetainedBloodWingCreate(Player player, SlavePensRuntime runtime)
    {
        if (!runtime.BloodWingSpawned) return;
        byte state = runtime.BloodWingTriggered ? (byte)2 : (byte)1;
        RefreshRetainedPropCreate(player, runtime.BloodWingId, BloodWingIntroType, runtime.BloodWingPlacement, state);
    }

    static void RefreshRetainedDoorCreate(Player player, SlavePensDoorState door) =>
        RefreshRetainedPropCreate(player, door.Id, SlavePensDoorsType, door.Placement, door.State);

    static bool PlanCreateOpsForViewerLocked(Player viewer, InstanceState instance, SlavePensRuntime runtime, List<SlavePensCreateOp> ops)
    {
        bool dirty = false;

        // Ladder: initial shared create or per-viewer replay if not already retained/pending/admitted.
        if (!runtime.LadderSpawned && !runtime.LadderCreating
            && (runtime.LadderPlacement ?? FindSlavePensObject(viewer, SpearLadderType)) is { } ladder
            && QuestObjectTypes.Find(SpearLadderType) is { } ladderInfo && QuestObject.CanSerialize(ladderInfo.Components))
        {
            runtime.LadderPlacement = ladder;
            if (runtime.LadderId == 0) runtime.LadderId = instance.World.TakeObjectId();
            if (HasExistingOrPendingCreate(viewer, runtime.LadderId))
            {
                runtime.LadderSpawned = true;
                runtime.AdmittedCreates.Add((viewer, runtime.LadderId));
                if (!runtime.LadderStateDelivered.TryGetValue(viewer, out byte del) || del < runtime.LadderState)
                    runtime.LadderStateDelivered[viewer] = runtime.LadderState;
                dirty = true;
            }
            else
            {
                runtime.LadderCreating = true;
                runtime.InFlightCreates.Add((viewer, runtime.LadderId));
                dirty = true;
                ops.Add(new(runtime.LadderId, SpearLadderType, ladder, runtime.LadderState, Shared: true, IsLadder: true, IsBloodWing: false, IsDoor: false));
            }
        }
        else if (runtime.LadderSpawned && runtime.LadderId != 0
            && runtime.LadderPlacement is { } existingLadder
            && !runtime.AdmittedCreates.Contains((viewer, runtime.LadderId))
            && !runtime.InFlightCreates.Contains((viewer, runtime.LadderId)))
        {
            if (HasExistingOrPendingCreate(viewer, runtime.LadderId))
            {
                runtime.AdmittedCreates.Add((viewer, runtime.LadderId));
                if (!runtime.LadderStateDelivered.TryGetValue(viewer, out byte del) || del < runtime.LadderState)
                    runtime.LadderStateDelivered[viewer] = runtime.LadderState;
            }
            else if (QuestObjectTypes.Find(SpearLadderType) is { } existingLadderInfo && QuestObject.CanSerialize(existingLadderInfo.Components))
            {
                runtime.InFlightCreates.Add((viewer, runtime.LadderId));
                ops.Add(new(runtime.LadderId, SpearLadderType, existingLadder, runtime.LadderState, Shared: false, IsLadder: true, IsBloodWing: false, IsDoor: false));
            }
        }

        // BloodWingIntro: initial shared create or per-viewer replay.
        byte bwState = runtime.BloodWingTriggered ? (byte)2 : (byte)1;
        if (!runtime.BloodWingSpawned && !runtime.BloodWingCreating
            && (runtime.BloodWingPlacement ?? FindSlavePensObject(viewer, BloodWingIntroType)) is { } bw
            && QuestObjectTypes.Find(BloodWingIntroType) is { } bwInfo && QuestObject.CanSerialize(bwInfo.Components))
        {
            runtime.BloodWingPlacement = bw;
            if (runtime.BloodWingId == 0) runtime.BloodWingId = instance.World.TakeObjectId();
            if (HasExistingOrPendingCreate(viewer, runtime.BloodWingId))
            {
                runtime.BloodWingSpawned = true;
                runtime.AdmittedCreates.Add((viewer, runtime.BloodWingId));
                if (!runtime.BloodWingStateDelivered.ContainsKey(viewer))
                    runtime.BloodWingStateDelivered[viewer] = 1;
                dirty = true;
            }
            else
            {
                runtime.BloodWingCreating = true;
                runtime.InFlightCreates.Add((viewer, runtime.BloodWingId));
                dirty = true;
                ops.Add(new(runtime.BloodWingId, BloodWingIntroType, bw, bwState, Shared: true, IsLadder: false, IsBloodWing: true, IsDoor: false));
            }
        }
        else if (runtime.BloodWingSpawned && runtime.BloodWingId != 0
            && runtime.BloodWingPlacement is { } existingBw
            && !runtime.AdmittedCreates.Contains((viewer, runtime.BloodWingId))
            && !runtime.InFlightCreates.Contains((viewer, runtime.BloodWingId)))
        {
            if (HasExistingOrPendingCreate(viewer, runtime.BloodWingId))
            {
                runtime.AdmittedCreates.Add((viewer, runtime.BloodWingId));
                if (!runtime.BloodWingStateDelivered.ContainsKey(viewer))
                    runtime.BloodWingStateDelivered[viewer] = 1;
            }
            else if (QuestObjectTypes.Find(BloodWingIntroType) is { } existingBwInfo && QuestObject.CanSerialize(existingBwInfo.Components))
            {
                runtime.InFlightCreates.Add((viewer, runtime.BloodWingId));
                ops.Add(new(runtime.BloodWingId, BloodWingIntroType, existingBw, bwState, Shared: false, IsLadder: false, IsBloodWing: true, IsDoor: false));
            }
        }

        // SlavePensDoubleDoors: ensure every door placement has a stable persisted ID and is created/replayed.
        if (QuestObjectTypes.Find(SlavePensDoorsType) is { } doorInfo && QuestObject.CanSerialize(doorInfo.Components))
        {
            if (runtime.Doors.Count == 0)
            {
                var doorPlacements = FindSlavePensDoors(viewer);
                foreach (var at in doorPlacements)
                    runtime.Doors.Add(new SlavePensDoorState(instance.World.TakeObjectId(), at, 1));
                if (runtime.Doors.Count > 0) dirty = true;
            }
            foreach (var door in runtime.Doors)
            {
                if (runtime.AdmittedCreates.Contains((viewer, door.Id)) || runtime.InFlightCreates.Contains((viewer, door.Id)))
                    continue;
                if (HasExistingOrPendingCreate(viewer, door.Id))
                {
                    runtime.AdmittedCreates.Add((viewer, door.Id));
                    if (!runtime.DoorStateDelivered.ContainsKey((viewer, door.Id)))
                        runtime.DoorStateDelivered[(viewer, door.Id)] = 1;
                    continue;
                }
                if (runtime.DoorsCreating.Contains(door.Id)) continue;
                bool shared = !viewer.Area.Objects.Has(door.Id)
                    && !runtime.AdmittedCreates.Any(entry => entry.ObjectId == door.Id);
                if (shared) runtime.DoorsCreating.Add(door.Id);
                runtime.InFlightCreates.Add((viewer, door.Id));
                ops.Add(new(door.Id, SlavePensDoorsType, door.Placement, door.State, Shared: shared, IsLadder: false, IsBloodWing: false, IsDoor: true));
            }
        }

        return dirty;
    }

    static void SaveSlavePensStateLocked(InstanceState instance, SlavePensRuntime runtime)
    {
        instance.ContentState[LadderStateKey] = runtime.LadderState.ToString(CultureInfo.InvariantCulture);
        instance.ContentState["slave_pens_intro_state"] = runtime.IntroSent.ToString(CultureInfo.InvariantCulture);
        var saved = new SavedSlavePensState(
            runtime.LadderState,
            runtime.FallEndsAt,
            runtime.LadderId,
            runtime.LadderSpawned,
            runtime.BloodWingId,
            runtime.BloodWingSpawned,
            runtime.BloodWingTriggered,
            runtime.IntroSent,
            runtime.TowerExitId,
            [.. runtime.Doors.Select(d => new SavedSlavePensDoor(d.Id, d.Placement.X, d.Placement.Y, d.State, d.Triggered, d.CloseAt))]);
        instance.ContentState[SlavePensStateKey] = JsonSerializer.Serialize(saved);
    }

    static void HydrateSlavePensRuntimeLocked(Player player, InstanceState instance, SlavePensRuntime runtime)
    {
        if (runtime.Hydrated) return;

        var ladderPlacement = FindSlavePensObject(player, SpearLadderType);
        var bwPlacement = FindSlavePensObject(player, BloodWingIntroType);
        var doorPlacements = FindSlavePensDoors(player);

        if (instance.ContentState.TryGetValue("slave_pens_intro_state", out var introText)
            && byte.TryParse(introText, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte introState))
            runtime.IntroSent = Math.Max(runtime.IntroSent, Math.Clamp((int)introState, 1, 3));

        if (instance.ContentState.TryGetValue(LadderStateKey, out var ladderText)
            && byte.TryParse(ladderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte savedLadderState))
            runtime.LadderState = Math.Clamp(savedLadderState, (byte)1, (byte)4);

        SavedSlavePensState? saved = null;
        if (instance.ContentState.TryGetValue(SlavePensStateKey, out var json))
        {
            try { saved = JsonSerializer.Deserialize<SavedSlavePensState>(json); }
            catch (JsonException) { saved = null; }
        }

        if (saved is not null)
        {
            runtime.LadderState = Math.Max(runtime.LadderState, Math.Clamp(saved.LadderState, (byte)1, (byte)4));
            runtime.FallEndsAt = double.IsFinite(saved.FallEndsAt) ? saved.FallEndsAt : 0;
            runtime.LadderId = saved.LadderId;
            runtime.LadderSpawned = saved.LadderSpawned && saved.LadderId != 0;
            runtime.BloodWingId = saved.BloodWingId;
            runtime.BloodWingSpawned = saved.BloodWingSpawned && saved.BloodWingId != 0;
            runtime.BloodWingTriggered = saved.BloodWingTriggered;
            runtime.IntroSent = Math.Max(runtime.IntroSent, Math.Clamp(saved.IntroSent, 1, 3));
            runtime.TowerExitId = saved.TowerExitId;
            if (saved.Doors is { Length: > 0 })
            {
                foreach (var sd in saved.Doors)
                {
                    if (sd is null || sd.Id == 0) continue;
                    double closeAt = double.IsFinite(sd.CloseAt) ? sd.CloseAt : 0;
                    var placement = doorPlacements.FirstOrDefault(p => p.X == sd.X && p.Y == sd.Y)
                        ?? new GlyphQuest.Placement(SlavePensDoorsType, "", sd.X, sd.Y, 0, null, 0);
                    runtime.Doors.Add(new SlavePensDoorState(sd.Id, placement, sd.State, sd.Triggered, closeAt));
                }
            }
        }

        // Recover shared object IDs from Area.Objects when persisted snapshot pre-dated them or was partially written.
        if (runtime.LadderId == 0 || runtime.BloodWingId == 0 || (runtime.Doors.Count == 0 && doorPlacements.Count > 0))
        {
            var creates = player.Area.Objects.SnapshotCreates();
            uint ladderHash = InstanceEntities.ObjectTypeHash(SpearLadderType);
            uint bwHash = InstanceEntities.ObjectTypeHash(BloodWingIntroType);
            uint doorHash = InstanceEntities.ObjectTypeHash(SlavePensDoorsType);
            HashSet<uint> doorTypes = [doorHash];
            HashSet<int> matchedDoors = [];
            int fallbackDoorIndex = 0;
            foreach (var (id, typeHash, _) in creates)
            {
                if (runtime.LadderId == 0 && typeHash == ladderHash)
                {
                    runtime.LadderId = id;
                    runtime.LadderSpawned = true;
                }
                else if (runtime.BloodWingId == 0 && typeHash == bwHash)
                {
                    runtime.BloodWingId = id;
                    runtime.BloodWingSpawned = true;
                }
                else if (typeHash == doorHash && runtime.Doors.All(d => d.Id != id))
                {
                    GlyphQuest.Placement? matched = null;
                    if (player.Area.Objects.StaticPosition(id, doorTypes) is { } pos)
                    {
                        for (int i = 0; i < doorPlacements.Count; i++)
                        {
                            if (!matchedDoors.Contains(i) && doorPlacements[i].X == pos.X && doorPlacements[i].Y == pos.Y)
                            {
                                matchedDoors.Add(i);
                                matched = doorPlacements[i];
                                break;
                            }
                        }
                    }
                    while (matched is null && fallbackDoorIndex < doorPlacements.Count)
                    {
                        int idx = fallbackDoorIndex++;
                        if (matchedDoors.Add(idx))
                            matched = doorPlacements[idx];
                    }
                    if (matched is not null)
                        runtime.Doors.Add(new SlavePensDoorState(id, matched, 1));
                }
            }
        }

        runtime.LadderPlacement ??= ladderPlacement;
        runtime.BloodWingPlacement ??= bwPlacement;

        // If reloaded after Krow died while state 3 had no valid deadline (legacy state), finish the fall promptly.
        if (runtime.LadderState == 3 && runtime.FallEndsAt <= 0)
            runtime.FallEndsAt = AreaTime(player);

        // Seed existing active players with already-retained shared objects so reload doesn't duplicate creates.
        foreach (var member in instance.PlayersSnapshot)
        {
            if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent || member.Layout.Id != SlavePens) continue;
            if (runtime.LadderSpawned && HasExistingOrPendingCreate(member, runtime.LadderId))
                runtime.AdmittedCreates.Add((member, runtime.LadderId));
            if (runtime.BloodWingSpawned && HasExistingOrPendingCreate(member, runtime.BloodWingId))
                runtime.AdmittedCreates.Add((member, runtime.BloodWingId));
            foreach (var door in runtime.Doors)
                if (HasExistingOrPendingCreate(member, door.Id))
                    runtime.AdmittedCreates.Add((member, door.Id));
            var existingExit = member.Layout.AreaTransitions.FirstOrDefault(e => e.Transition.Model?.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase) == true);
            if (existingExit.Transition is not null)
            {
                if (runtime.TowerExitId == 0) runtime.TowerExitId = existingExit.Id;
                lock (member.Connection.ShownTransitions)
                    if (member.Connection.ShownTransitions.Contains(existingExit.Id))
                        runtime.TowerExitDelivered.Add(member);
            }
        }

        runtime.Hydrated = true;
        SaveSlavePensStateLocked(instance, runtime);
    }

    static void PruneDepartedViewersLocked(InstanceState instance, SlavePensRuntime runtime)
    {
        if (runtime.AdmittedCreates.Count == 0 && runtime.LadderStateDelivered.Count == 0
            && runtime.BloodWingStateDelivered.Count == 0 && runtime.InFlightBloodWingUpdate.Count == 0
            && runtime.DoorStateDelivered.Count == 0 && runtime.InFlightDoorUpdate.Count == 0
            && runtime.CraterStateDelivered.Count == 0 && runtime.InFlightCraterUpdate.Count == 0
            && runtime.TowerExitDelivered.Count == 0 && runtime.InFlightTowerExit.Count == 0
            && runtime.InFlightLadderUpdate.Count == 0)
            return;
        var live = instance.PlayersSnapshot;
        bool IsLive(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && live.Contains(p);
        runtime.AdmittedCreates.RemoveWhere(entry => !IsLive(entry.Viewer));
        foreach (var p in runtime.LadderStateDelivered.Keys.Where(p => !IsLive(p)).ToArray())
            runtime.LadderStateDelivered.Remove(p);
        runtime.InFlightLadderUpdate.RemoveWhere(p => !IsLive(p));
        foreach (var p in runtime.BloodWingStateDelivered.Keys.Where(p => !IsLive(p)).ToArray())
            runtime.BloodWingStateDelivered.Remove(p);
        runtime.InFlightBloodWingUpdate.RemoveWhere(p => !IsLive(p));
        foreach (var key in runtime.DoorStateDelivered.Keys.Where(k => !IsLive(k.Viewer)).ToArray())
            runtime.DoorStateDelivered.Remove(key);
        runtime.InFlightDoorUpdate.RemoveWhere(entry => !IsLive(entry.Viewer));
        foreach (var key in runtime.CraterStateDelivered.Keys.Where(k => !IsLive(k.Viewer)).ToArray())
            runtime.CraterStateDelivered.Remove(key);
        runtime.InFlightCraterUpdate.RemoveWhere(entry => !IsLive(entry.Viewer));
        runtime.TowerExitDelivered.RemoveWhere(p => !IsLive(p));
        runtime.InFlightTowerExit.RemoveWhere(p => !IsLive(p));
    }

    public static async Task OnSlavePensEntered(Player player)
    {
        if (player.Layout.Id != SlavePens || player.Instance is not { } instance) return;
        var runtime = SlavePensRuntimes.GetOrCreateValue(instance);

        List<SlavePensCreateOp> createsToSend = [];
        bool shouldReconcileLadder = false;
        bool shouldReconcileProps = false;

        await runtime.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            if (!instance.ContentState.ContainsKey("slave_pens_intro_started"))
            {
                // First entry: effects were created in state 1 by TransitionEffectInitialState; schedule steps from area time.
                instance.ContentState["slave_pens_intro_started"] = AreaTime(player).ToString("R", CultureInfo.InvariantCulture);
                instance.ContentState["slave_pens_intro_state"] = "1";
            }
            HydrateSlavePensRuntimeLocked(player, instance, runtime);
            PruneDepartedViewersLocked(instance, runtime);

            bool killedBoss = ClientHasQuestFlag(player, "a5q1-KilledBoss");
            bool stateDirty = false;
            double now = AreaTime(player);
            if (killedBoss && runtime.LadderState < 4 && !(runtime.LadderState == 3 && now < runtime.FallEndsAt))
            {
                runtime.LadderState = 4;
                runtime.FallEndsAt = 0;
                RefreshRetainedLadderCreate(player, runtime);
                stateDirty = true;
            }

            stateDirty |= PlanCreateOpsForViewerLocked(player, instance, runtime, createsToSend);
            shouldReconcileLadder = runtime.LadderState >= 2;
            shouldReconcileProps = runtime.IntroSent > 1 || runtime.BloodWingTriggered || runtime.Doors.Any(d => d.State != 1);
            if (stateDirty) SaveSlavePensStateLocked(instance, runtime);
        }
        finally { runtime.Gate.Release(); }

        if (createsToSend.Count > 0)
            await SendSlavePensCreatesAsync(player, instance, runtime, createsToSend);

        if (shouldReconcileProps)
            await ReconcileSlavePensPropsAsync(instance, runtime);

        if (shouldReconcileLadder)
            await ReconcileSlavePensLadderAndExitAsync(instance, runtime, "Slave Pens spear ladder already fallen");
    }

    static async Task SendSlavePensCreatesAsync(Player player, InstanceState instance, SlavePensRuntime runtime, List<SlavePensCreateOp> ops)
    {
        List<(SlavePensCreateOp Op, bool Admitted)> results = new(ops.Count);
        try
        {
            foreach (var op in ops)
            {
                bool admitted = false;
                if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance))
                {
                    if (HasExistingOrPendingCreate(player, op.Id))
                    {
                        admitted = true;
                    }
                    else if (QuestObjectTypes.Find(op.Type) is { } info && QuestObject.CanSerialize(info.Components))
                    {
                        var blob = SlavePensObjectBlob(info, op.Placement, op.State);
                        string label = op.IsLadder ? "ProximitySpearLadderOnce" : op.IsBloodWing ? "BloodWingIntro" : "SlavePensDoubleDoors";
                        string suffix = op.Shared ? "" : " (replay)";
                        string log = $"0x02bb {label} 0x{op.Id:x} state={op.State} at ({op.Placement.X}, {op.Placement.Y}){suffix}";
                        try
                        {
                            if (op.Shared)
                            {
                                admitted = await SendWorldCreate(player, op.Id,
                                    () => InstanceEntities.CreateObject(op.Id, InstanceEntities.ObjectTypeHash(op.Type), blob),
                                    log, wake: true, awaitBirth: false);
                            }
                            else
                            {
                                await Private(player, async () =>
                                {
                                    admitted = await SendWorldCreate(player, op.Id,
                                        () => InstanceEntities.CreateObject(op.Id, InstanceEntities.ObjectTypeHash(op.Type), blob),
                                        log, wake: true, awaitBirth: false);
                                });
                            }
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                        {
                            if (GameServer.Core.Diagnostics.ServerTrace.Packets)
                                Console.WriteLine($"[gateway] Slave Pens create 0x{op.Id:x} for {player.Connection.Remote}: {ex.Message}");
                            admitted = false;
                        }
                    }
                }
                results.Add((op, admitted));
            }
        }
        finally
        {
            await runtime.Gate.WaitAsync();
            try
            {
                bool dirty = false;
                for (int i = 0; i < ops.Count; i++)
                {
                    var op = ops[i];
                    runtime.InFlightCreates.Remove((player, op.Id));
                    if (op.Shared)
                    {
                        if (op.IsLadder) runtime.LadderCreating = false;
                        else if (op.IsBloodWing) runtime.BloodWingCreating = false;
                        else if (op.IsDoor) runtime.DoorsCreating.Remove(op.Id);
                    }
                }
                foreach (var (op, admitted) in results)
                {
                    if (!admitted) continue;
                    runtime.AdmittedCreates.Add((player, op.Id));
                    if (op.IsLadder)
                    {
                        if (!runtime.LadderSpawned)
                        {
                            runtime.LadderSpawned = true;
                            dirty = true;
                        }
                        if (op.Shared && runtime.LadderState > op.State)
                            RefreshRetainedLadderCreate(player, runtime);
                        if (!runtime.LadderStateDelivered.TryGetValue(player, out byte prev) || prev < op.State)
                            runtime.LadderStateDelivered[player] = op.State;
                    }
                    else if (op.IsBloodWing)
                    {
                        if (!runtime.BloodWingSpawned)
                        {
                            runtime.BloodWingSpawned = true;
                            dirty = true;
                        }
                        byte currentBwState = runtime.BloodWingTriggered ? (byte)2 : (byte)1;
                        if (op.Shared && currentBwState != op.State)
                            RefreshRetainedBloodWingCreate(player, runtime);
                        if (!runtime.BloodWingStateDelivered.TryGetValue(player, out byte prevBw) || prevBw < op.State)
                            runtime.BloodWingStateDelivered[player] = op.State;
                    }
                    else if (op.IsDoor)
                    {
                        var door = runtime.Doors.FirstOrDefault(d => d.Id == op.Id);
                        if (door is null)
                        {
                            door = new SlavePensDoorState(op.Id, op.Placement, op.State);
                            runtime.Doors.Add(door);
                            dirty = true;
                        }
                        if (op.Shared && door.State != op.State)
                            RefreshRetainedDoorCreate(player, door);
                        runtime.DoorStateDelivered[(player, op.Id)] = op.State;
                    }
                }
                if (dirty) SaveSlavePensStateLocked(instance, runtime);
            }
            finally { runtime.Gate.Release(); }
        }
    }

    public static async Task OnSlavePensTick(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Layout.Id != SlavePens
            || player.Instance is not { } instance || !IsMonsterRunner(player))
            return;

        // Rebuild runtime inside the tick if cleared by a module reload so state 3 -> 4 and exit delivery never stall.
        var runtime = SlavePensRuntimes.GetOrCreateValue(instance);
        List<(Player Viewer, List<SlavePensCreateOp> Ops)>? retryCreates = null;
        bool shouldReconcileLadder = false;
        bool shouldReconcileProps = false;

        await runtime.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            HydrateSlavePensRuntimeLocked(player, instance, runtime);
            PruneDepartedViewersLocked(instance, runtime);

            double now = AreaTime(player);
            var players = ActivePlayers(player);
            bool stateDirty = false;

            // Crater effects: 1 → 2 at +0.75 s, 2 → 3 at +4.7 s, reconciled per viewer so failed updates or runner departures never stall.
            if (runtime.IntroSent < 3
                && instance.ContentState.TryGetValue("slave_pens_intro_started", out var startedText)
                && double.TryParse(startedText, NumberStyles.Float, CultureInfo.InvariantCulture, out double startedAt))
            {
                double elapsed = now - startedAt;
                byte wanted = elapsed >= 4.7 ? (byte)3 : elapsed >= 0.75 ? (byte)2 : (byte)1;
                if (wanted > runtime.IntroSent)
                {
                    runtime.IntroSent = wanted;
                    stateDirty = true;
                }
            }

            // Spear ladder: 1 → 2 on Krow death, 2 → 3 near (30 cells), 3 → 4 after 3.3 s with the tower exit.
            // Advance state before planning retry creates so newly created/replayed ladders instantiate at the latest state.
            bool anyKilledBoss = players.Any(p => ClientHasQuestFlag(p, "a5q1-KilledBoss"));
            byte previousLadderState = runtime.LadderState;
            if (runtime.LadderState == 1 && anyKilledBoss)
            {
                runtime.LadderState = 2;
                stateDirty = true;
            }
            if (runtime.LadderState == 2)
            {
                var lp = runtime.LadderPlacement ?? FindSlavePensObject(player, SpearLadderType);
                if (lp is null)
                {
                    runtime.LadderState = 4;
                    runtime.FallEndsAt = 0;
                    stateDirty = true;
                }
                else if (players.Any(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), (lp.X, lp.Y)) <= 30))
                {
                    runtime.LadderState = 3;
                    runtime.FallEndsAt = now + 3.3;
                    stateDirty = true;
                }
            }
            if (runtime.LadderState == 3 && now >= runtime.FallEndsAt)
            {
                runtime.LadderState = 4;
                runtime.FallEndsAt = 0;
                stateDirty = true;
            }
            if (runtime.LadderState != previousLadderState)
                RefreshRetainedLadderCreate(player, runtime);
            shouldReconcileLadder = runtime.LadderState >= 2;

            // Retry any shared or per-viewer creates that were rejected on an earlier entry pass.
            foreach (var member in players)
            {
                List<SlavePensCreateOp> memberCreates = [];
                stateDirty |= PlanCreateOpsForViewerLocked(member, instance, runtime, memberCreates);
                if (memberCreates.Count > 0)
                    (retryCreates ??= []).Add((member, memberCreates));
            }

            // BloodWingIntro: 1 → 2 near the entrance (one shared transition for the instance, delivered per-viewer
            // with retry so a rejected send or runner replacement never loses the terminal update).
            if (!runtime.BloodWingTriggered && runtime.BloodWingSpawned && runtime.BloodWingId != 0
                && HasExistingOrPendingCreate(player, runtime.BloodWingId)
                && (runtime.BloodWingPlacement ?? FindSlavePensObject(player, BloodWingIntroType)) is { } bwAt
                && players.Any(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), (bwAt.X, bwAt.Y)) <= 40))
            {
                runtime.BloodWingTriggered = true;
                RefreshRetainedBloodWingCreate(player, runtime);
                stateDirty = true;
            }

            // Double doors: track each door placement independently; open (comp 2 → 5) when nearby ambush packs wake,
            // close again (→ 4) after ~3 s, and reconcile per-viewer until delivery succeeds.
            if (runtime.Doors.Count > 0)
            {
                foreach (var door in runtime.Doors)
                {
                    if (!HasExistingOrPendingCreate(player, door.Id)) continue;
                    if (!door.Triggered && door.CloseAt == 0)
                    {
                        bool ambushAwake = player.Area.Monsters.Values.Any(m => m.Hostile && !m.Dead && m.Life > 0 && !m.Asleep
                            && Distance(m.Walk.Position(now), (door.Placement.X, door.Placement.Y)) <= 45);
                        if (ambushAwake)
                        {
                            door.Triggered = true;
                            door.CloseAt = now + 3.0;
                            stateDirty = true;
                            if (door.State != 5)
                            {
                                door.State = 5;
                                RefreshRetainedDoorCreate(player, door);
                            }
                        }
                    }
                    else if (door.CloseAt > 0 && now >= door.CloseAt)
                    {
                        door.CloseAt = -1;
                        stateDirty = true;
                        if (door.State != 4)
                        {
                            door.State = 4;
                            RefreshRetainedDoorCreate(player, door);
                        }
                    }
                }
            }

            shouldReconcileProps = runtime.IntroSent > 1 || runtime.BloodWingTriggered || runtime.Doors.Any(d => d.State != 1);

            if (stateDirty) SaveSlavePensStateLocked(instance, runtime);
        }
        finally { runtime.Gate.Release(); }

        if (retryCreates is not null)
        {
            foreach (var (viewer, ops) in retryCreates)
                await SendSlavePensCreatesAsync(viewer, instance, runtime, ops);
        }

        if (shouldReconcileProps)
            await ReconcileSlavePensPropsAsync(instance, runtime);

        if (shouldReconcileLadder)
            await ReconcileSlavePensLadderAndExitAsync(instance, runtime, "Slave Pens spear ladder state sync");
    }

    static async Task ReconcileSlavePensPropsAsync(InstanceState instance, SlavePensRuntime runtime)
    {
        List<SlavePensPropSyncOp>? pending = null;
        await runtime.Gate.WaitAsync();
        try
        {
            byte targetCraterState = (byte)Math.Clamp(runtime.IntroSent, 1, 3);
            byte targetBwState = runtime.BloodWingTriggered ? (byte)2 : (byte)1;
            uint bwId = runtime.BloodWingId;
            bool bwSpawned = runtime.BloodWingSpawned && bwId != 0;

            foreach (var member in instance.PlayersSnapshot)
            {
                if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent || member.Layout.Id != SlavePens)
                    continue;

                if (targetCraterState > 1)
                {
                    var craterIds = CachedSlavePensCraterEffectIds(member);
                    foreach (var (effectId, _) in member.Layout.Effects)
                    {
                        if (!craterIds.Contains(effectId)) continue;
                        if ((!runtime.CraterStateDelivered.TryGetValue((member, effectId), out byte delCrater) || delCrater < targetCraterState)
                            && runtime.InFlightCraterUpdate.Add((member, effectId)))
                        {
                            (pending ??= []).Add(new(member, effectId, 3, targetCraterState, SlavePensPropKind.Crater,
                                $"0x02bc Slave Pens crater effect 0x{effectId:x} Transitionable → {targetCraterState}"));
                        }
                    }
                }

                if (bwSpawned && targetBwState > 1)
                {
                    bool bwAdmitted = runtime.AdmittedCreates.Contains((member, bwId)) || HasExistingOrPendingCreate(member, bwId);
                    if (bwAdmitted) runtime.AdmittedCreates.Add((member, bwId));
                    if (bwAdmitted
                        && (!runtime.BloodWingStateDelivered.TryGetValue(member, out byte delBw) || delBw < targetBwState)
                        && runtime.InFlightBloodWingUpdate.Add(member))
                    {
                        (pending ??= []).Add(new(member, bwId, 3, targetBwState, SlavePensPropKind.BloodWing,
                            $"0x02bc BloodWingIntro 0x{bwId:x} Transitionable → {targetBwState} (approach)"));
                    }
                }

                foreach (var door in runtime.Doors)
                {
                    if (door.State == 1) continue;
                    bool doorAdmitted = runtime.AdmittedCreates.Contains((member, door.Id)) || HasExistingOrPendingCreate(member, door.Id);
                    if (doorAdmitted) runtime.AdmittedCreates.Add((member, door.Id));
                    if (doorAdmitted
                        && (!runtime.DoorStateDelivered.TryGetValue((member, door.Id), out byte delDoor) || delDoor != door.State)
                        && runtime.InFlightDoorUpdate.Add((member, door.Id)))
                    {
                        string reason = door.State == 5 ? "ambush packs awake" : "closing";
                        (pending ??= []).Add(new(member, door.Id, 2, door.State, SlavePensPropKind.Door,
                            $"0x02bc SlavePensDoubleDoors 0x{door.Id:x} Transitionable → {door.State} ({reason})"));
                    }
                }
            }
        }
        finally { runtime.Gate.Release(); }

        if (pending is null) return;

        List<(SlavePensPropSyncOp Op, bool Delivered)>? outcomes = null;
        try
        {
            foreach (var op in pending)
            {
                var member = op.Member;
                if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent || !ReferenceEquals(member.Instance, instance))
                    continue;
                bool sent = false;
                try
                {
                    await Private(member, async () =>
                    {
                        sent = await SendWorldRecord(member, op.ObjectId,
                            () => InstanceEntities.TransitionableUpdate(op.ObjectId, op.Component, op.TargetState),
                            op.Log);
                    });
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    if (GameServer.Core.Diagnostics.ServerTrace.Packets)
                        Console.WriteLine($"[gateway] Slave Pens prop update 0x{op.ObjectId:x} for {member.Connection.Remote}: {ex.Message}");
                    sent = false;
                }
                if (sent)
                    (outcomes ??= []).Add((op, true));
            }
        }
        finally
        {
            await runtime.Gate.WaitAsync();
            try
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    var op = pending[i];
                    switch (op.Kind)
                    {
                        case SlavePensPropKind.BloodWing:
                            runtime.InFlightBloodWingUpdate.Remove(op.Member);
                            break;
                        case SlavePensPropKind.Door:
                            runtime.InFlightDoorUpdate.Remove((op.Member, op.ObjectId));
                            break;
                        case SlavePensPropKind.Crater:
                            runtime.InFlightCraterUpdate.Remove((op.Member, op.ObjectId));
                            break;
                    }
                }

                if (outcomes is not null)
                {
                    foreach (var (op, delivered) in outcomes)
                    {
                        if (!delivered) continue;
                        switch (op.Kind)
                        {
                            case SlavePensPropKind.BloodWing:
                                if (!runtime.BloodWingStateDelivered.TryGetValue(op.Member, out byte prevBw) || prevBw < op.TargetState)
                                    runtime.BloodWingStateDelivered[op.Member] = op.TargetState;
                                break;
                            case SlavePensPropKind.Door:
                                runtime.DoorStateDelivered[(op.Member, op.ObjectId)] = op.TargetState;
                                break;
                            case SlavePensPropKind.Crater:
                                if (!runtime.CraterStateDelivered.TryGetValue((op.Member, op.ObjectId), out byte prevCrater) || prevCrater < op.TargetState)
                                    runtime.CraterStateDelivered[(op.Member, op.ObjectId)] = op.TargetState;
                                break;
                        }
                    }
                }
            }
            finally { runtime.Gate.Release(); }
        }
    }

    static async Task ReconcileSlavePensLadderAndExitAsync(InstanceState instance, SlavePensRuntime runtime, string why)
    {
        List<SlavePensLadderSyncOp>? pending = null;
        await runtime.Gate.WaitAsync();
        try
        {
            byte targetState = runtime.LadderState;
            uint ladderId = runtime.LadderId;
            bool ladderSpawned = runtime.LadderSpawned && ladderId != 0;
            foreach (var member in instance.PlayersSnapshot)
            {
                if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent || member.Layout.Id != SlavePens) continue;
                bool ladderAdmitted = ladderSpawned && (runtime.AdmittedCreates.Contains((member, ladderId)) || HasExistingOrPendingCreate(member, ladderId));
                if (ladderAdmitted) runtime.AdmittedCreates.Add((member, ladderId));
                bool needsLadderUpdate = ladderAdmitted
                    && (!runtime.LadderStateDelivered.TryGetValue(member, out byte delivered) || delivered < targetState)
                    && runtime.InFlightLadderUpdate.Add(member);
                bool needsTowerExit = targetState == 4 && SlavePensTowerExitReady(member)
                    && ClientHasQuestFlag(member, "a5q1-KilledBoss")
                    && !runtime.TowerExitDelivered.Contains(member)
                    && runtime.InFlightTowerExit.Add(member);
                if (needsLadderUpdate || needsTowerExit)
                    (pending ??= []).Add(new(member, ladderId, targetState, needsLadderUpdate, needsTowerExit));
            }
        }
        finally { runtime.Gate.Release(); }

        if (pending is null) return;

        List<(Player Member, byte? DeliveredLadderState, bool DeliveredTowerExit, uint? SpawnedTowerExitId)>? outcomes = null;
        try
        {
            foreach (var op in pending)
            {
                var member = op.Member;
                if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent || !ReferenceEquals(member.Instance, instance))
                    continue;
                byte? deliveredLadderState = null;
                bool deliveredTowerExit = false;
                uint? spawnedTowerExitId = null;
                try
                {
                    if (op.NeedsLadderUpdate)
                    {
                        bool sent = false;
                        await Private(member, async () =>
                        {
                            sent = await SendWorldRecord(member, op.LadderId,
                                () => InstanceEntities.TransitionableUpdate(op.LadderId, 3, op.TargetState),
                                $"0x02bc ProximitySpearLadderOnce 0x{op.LadderId:x} Transitionable → {op.TargetState} ({why})");
                        });
                        if (sent) deliveredLadderState = op.TargetState;
                    }
                    if (op.NeedsTowerExit)
                    {
                        await UpdateShownTransitions(member, why);
                        var (delivered, exitId) = await EnsureSlavePensTowerExitDelivered(member, instance, runtime);
                        if (delivered)
                        {
                            deliveredTowerExit = true;
                            spawnedTowerExitId = exitId;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    if (GameServer.Core.Diagnostics.ServerTrace.Packets)
                        Console.WriteLine($"[gateway] Slave Pens delivery for {member.Connection.Remote}: {ex.Message}");
                }
                if (deliveredLadderState is not null || deliveredTowerExit)
                    (outcomes ??= []).Add((member, deliveredLadderState, deliveredTowerExit, spawnedTowerExitId));
            }
        }
        finally
        {
            await runtime.Gate.WaitAsync();
            try
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (pending[i].NeedsLadderUpdate)
                        runtime.InFlightLadderUpdate.Remove(pending[i].Member);
                    if (pending[i].NeedsTowerExit)
                        runtime.InFlightTowerExit.Remove(pending[i].Member);
                }

                if (outcomes is not null)
                {
                    bool dirty = false;
                    foreach (var (member, deliveredState, deliveredExit, exitId) in outcomes)
                    {
                        if (deliveredState is byte s && (!runtime.LadderStateDelivered.TryGetValue(member, out byte prev) || prev < s))
                            runtime.LadderStateDelivered[member] = s;
                        if (deliveredExit)
                        {
                            runtime.TowerExitDelivered.Add(member);
                            if (exitId is uint id and > 0 && runtime.TowerExitId != id)
                            {
                                runtime.TowerExitId = id;
                                dirty = true;
                            }
                        }
                    }
                    if (dirty) SaveSlavePensStateLocked(instance, runtime);
                }
            }
            finally { runtime.Gate.Release(); }
        }
    }

    static bool TryCheckSlavePensTowerExitEligibility(Player player, out (bool Delivered, uint ExitId) result)
    {
        if (!SlavePensTowerExitReady(player) || !ClientHasQuestFlag(player, "a5q1-KilledBoss"))
        {
            result = (false, 0);
            return false;
        }
        var existing = player.Layout.AreaTransitions.FirstOrDefault(e => e.Transition.Model?.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase) == true);
        if (existing.Transition is not null)
        {
            lock (player.Connection.ShownTransitions)
                result = (player.Connection.ShownTransitions.Contains(existing.Id), existing.Id);
            return false;
        }
        result = default;
        return true;
    }

    static Task<(bool Delivered, uint ExitId)> EnsureSlavePensTowerExitDelivered(Player player, InstanceState instance, SlavePensRuntime runtime) =>
        SpawnSlavePensTowerExit(player, instance, runtime);

    static async Task<(bool Delivered, uint ExitId)> SpawnSlavePensTowerExit(Player player, InstanceState instance, SlavePensRuntime runtime)
    {
        if (!TryCheckSlavePensTowerExitEligibility(player, out var existingResult)) return existingResult;
        if (player.Layout.Level is not { } level
            || AreaTransitionCatalog.HashOf("1_5_town") is not ushort destination) return (false, 0);
        PlacedTileObject? record = null;
        foreach (var o in level.Objects.Concat(level.TileQuestObjects))
            if (o.Model.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase)) { record = o; break; }
        if (record is null) return (false, 0);
        var type = string.IsNullOrEmpty(record.Type) ? "Metadata/MiscellaneousObjects/AreaTransition" : record.Type;
        var components = AreaTransitionCatalog.ComponentsOf(type);
        var gate = new AreaTransitionObject(record.X, record.Y, destination, record.Model, Rotation: record.Rotation,
            Height: float.IsNaN(record.Z) ? null : record.Z, Type: type)
        {
            Components = components,
            Flipped = record.Mirrored,
            Scale = record.Scale,
            SourceType = "Metadata/MiscellaneousObjects/AreaTransition",
        };

        uint id;
        await runtime.Gate.WaitAsync();
        try
        {
            if (runtime.TowerExitId == 0)
            {
                runtime.TowerExitId = instance.World.TakeObjectId();
                SaveSlavePensStateLocked(instance, runtime);
            }
            id = runtime.TowerExitId;
        }
        finally { runtime.Gate.Release(); }

        bool created = false;
        if (HasExistingOrPendingPrivateCreate(player, id))
        {
            created = true;
        }
        else
        {
            await Private(player, async () =>
            {
                created = await SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(gate.Type), global::VaalSideAreas.TransitionBlob(player, gate)),
                    $"0x02bb Slave Pens tower exit 0x{id:x} at ({record.X}, {record.Y}) → 1_5_town (spear ladder fell)",
                    wake: true, awaitBirth: false);
            });
        }
        if (!created) return (false, 0);
        player.AddAreaTransition(id, gate);
        lock (player.Connection.ShownTransitions) player.Connection.ShownTransitions.Add(id);
        return (true, id);
    }
}
