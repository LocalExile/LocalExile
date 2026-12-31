using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

static partial class QuestobjectsRules
{
    const string Act6HideoutSwitchType = "Metadata/Terrain/Act6/Area13/Objects/Switch_Hideout";
    const string Act6HideoutDoorType = "Metadata/Terrain/Act6/Area13/Objects/Door_Hideout";
    const string Act6HideoutDoorStateKey = "act6.coralHideoutDoorOpen";

    const string Act8HiddenSwitchType = "Metadata/Terrain/Act8/Area1/Objects/HiddenDoor_Switch";
    const string Act8HiddenDoorType = "Metadata/Terrain/Act8/Area1/Objects/HiddenDoor";
    const string Act8HiddenDoorFallbackModel =
        "Metadata/Terrain/Act8/Area1/Tiles/ramparts_straight_hiddendoor_01_falsewall.ao";
    const string Act8HiddenDoorStateKey = "act8.rampartsHiddenDoorOpen";

    const string SecretDoorViewKeyPrefix = "campaign.secretDoorView.";
    const string CausewayTrapViewKeyPrefix = "campaign.causewayTraps.";

    const string CausewayArrowTrapPrefix = "Metadata/Terrain/Act7/Area10/Traps/CausewayArrowTrap";
    const string CausewayTriggeredArrowTrap = "Metadata/Terrain/Act7/Area10/Traps/CausewayArrowTrap_Triggered";
    const int CausewayBlockingTrapSize = 3; // object_size 4 -> Positioned size 3
    const double CausewayCascadeDelaySeconds = 0.5;
    const double CausewayProximityCooldownSeconds = 2.5;
    const double CausewayActiveRange = 220;
    static readonly IReadOnlyDictionary<uint, int> CausewayMaimStats = new Dictionary<uint, int>
    {
        [Stat.MovementVelocityPlusPct] = -30,
    };

    internal const string Act8ToxicConduitsAreaId = "2_8_2_1";
    const string PusBubbleDaemonType = "Metadata/Monsters/Daemon/DaemonExplodingPusBubbles";
    const int PusBubbleEffectRow = 6443; // DoedreBubbleBurstPus (cluster_burst_spawn_amount = 4)
    const double PusBubbleLifetimeSeconds = 5.0;
    const double PusBubbleCooldownMinSeconds = 4.5;
    const double PusBubbleCooldownMaxSeconds = 6.5;
    const double PusBubbleMoveDistance = 14.0;
    const int PusBubbleMaxActivePerInstance = 4;

    static readonly (double Turn, double At)[] CausewaySingleShot = [(0, 0)];

    sealed record SecretSwitchBinding(uint Id, int X, int Y, int Size, byte TransitionableIndex, int MinimapIconIndex);
    sealed record SecretDoorBinding(uint Id, int X, int Y, float Rotation, float Scale, bool Mirrored,
        string? EffectiveModel, byte TransitionableIndex, bool HasTriggerableBlockage, int MinimapIconIndex);

    sealed class SecretDoorView
    {
        public readonly Lock Gate = new();
        public WeakReference<GameArea>? Area;
        public string StateKey = "";
        public readonly List<SecretSwitchBinding> Switches = [];
        public readonly List<SecretDoorBinding> Doors = [];

        public (SecretSwitchBinding[] Switches, SecretDoorBinding[] Doors) Snapshot()
        {
            lock (Gate) return ([.. Switches], [.. Doors]);
        }
    }

    sealed class CausewayTrapState
    {
        public readonly Lock Gate = new();
        public WeakReference<GameArea>? Area;
        public readonly List<(uint Id, int RoomIndex, AreaPopulation.RoomObject Trap)> Placed = [];
        public Dictionary<int, List<int>> Outgoing = [];
        public HashSet<int> HasIncoming = [];
        public long LoopVersion;

        public uint[] SnapshotIds()
        {
            lock (Gate) return [.. Placed.Select(t => t.Id)];
        }
    }

    sealed class PusBubbleEntry(uint id, double removeAt, WeakReference<GameArea> area)
    {
        public uint Id { get; } = id;
        public double RemoveAt { get; } = removeAt;
        public WeakReference<GameArea> Area { get; } = area;
    }

    sealed class PusBubbleState
    {
        public readonly Lock Gate = new();
        public readonly List<PusBubbleEntry> Active = [];
        public readonly Dictionary<uint, ((int X, int Y) LastPos, double NextAt)> ByPlayer = [];
    }

    static readonly ConditionalWeakTable<Player, SecretDoorView> CampaignSecretDoors = new();
    static readonly ConditionalWeakTable<Player, CausewayTrapState> CausewayDartTraps = new();
    static readonly ConditionalWeakTable<InstanceState, PusBubbleState> PusBubbles = new();
    static long CampaignHazardsGeneration;

    sealed class HazardCleanup(Action onDispose) : IDisposable
    {
        Action? _onDispose = onDispose;
        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }

    internal static void RegisterCampaignHazards(IModuleContext module)
    {
        long gen = Interlocked.Increment(ref CampaignHazardsGeneration);
        module.Lifetime.Own(new HazardCleanup(() => ClearCampaignHazards(gen)));
        RecoverLiveCampaignHazards(gen);
    }

    static void DeferOrRun(GameArea area, Action<GameArea> work)
    {
        if (area.Driven && !area.Owned) area.Defer(work);
        else work(area);
    }

    static bool IsHazardOutputFailure(Player player, Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException)
            && (player.Closed || player.LeavingArea || Program.OutputEnded(player)
                || player.Connection.Ended.Task.IsCompleted));

    static void RetirePusBubbleInArea(GameArea area, InstanceState instance, uint id, string reason)
    {
        DeferOrRun(area, a =>
        {
            bool shown = a.Monsters.Remove(id, out var m);
            bool dormant = a.DormantRoster.Remove(id, out var dm);
            if (m is not null) { m.Dead = true; m.Life = 0; m.ActionGeneration++; }
            if (dm is not null) { dm.Dead = true; dm.Life = 0; dm.ActionGeneration++; }
            instance.World.MonsterOrigins.TryRemove(id, out _);
            if (shown || dormant)
                a.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id),
                    $"0x02bd DaemonExplodingPusBubbles 0x{id:x} {reason}");
        });
    }

    static void RecoverLiveCampaignHazards(long generation)
    {
        foreach (var player in InGame.Keys)
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || player.Instance is not { } instance) continue;

            if (SecretDoorConfig(player.Layout.Id) is not null
                && instance.ContentState.TryGetValue(SecretDoorViewKeyPrefix + player.Id, out var doorSaved))
            {
                var p = player;
                var inst = instance;
                var area = player.Area;
                DeferOrRun(area, _ =>
                {
                    if (p.Closed || p.LeavingArea || !ReferenceEquals(p.Area, area)
                        || Volatile.Read(ref CampaignHazardsGeneration) != generation) return;
                    if (RestoreSecretDoorView(p, inst, doorSaved) is { } restored)
                    {
                        CampaignSecretDoors.AddOrUpdate(p, restored);
                        ReapplySecretSwitchBarriers(p, restored);
                        if (!inst.HasState(restored.StateKey))
                            ReapplySecretDoorBarriers(p, restored);
                    }
                });
            }
            else if (player.Layout.Id == Act7Areas.Causeway
                && instance.ContentState.TryGetValue(CausewayTrapViewKeyPrefix + player.Id, out var trapSaved))
            {
                var p = player;
                var area = player.Area;
                DeferOrRun(area, _ =>
                {
                    if (p.Closed || p.LeavingArea || !ReferenceEquals(p.Area, area)
                        || Volatile.Read(ref CampaignHazardsGeneration) != generation) return;
                    if (RestoreCausewayTraps(p, trapSaved) is { } restored)
                    {
                        CausewayDartTraps.AddOrUpdate(p, restored);
                        StartCausewayTrapLoop(p, restored, generation);
                    }
                });
            }
        }
    }

    static void ClearCampaignHazards(long gen)
    {
        Interlocked.CompareExchange(ref CampaignHazardsGeneration, gen + 1, gen);

        foreach (var (player, view) in CampaignSecretDoors)
        {
            var (switches, doors) = view.Snapshot();
            uint[] barrierIds = [.. doors.Select(d => d.Id), .. switches.Select(s => s.Id)];
            if (barrierIds.Length == 0) continue;
            var area = view.Area is { } areaRef && areaRef.TryGetTarget(out var viewArea)
                ? viewArea : player.Area;
            var p = player;
            DeferOrRun(area, _ =>
            {
                if (!ReferenceEquals(p.Area, area)) return;
                bool changed = false;
                foreach (uint barrierId in barrierIds) changed |= p.RemoveDoorBarrier(barrierId);
                if (changed) p.UpdateBarrier();
            });
        }
        CampaignSecretDoors.Clear();

        foreach (var (player, trapState) in CausewayDartTraps)
        {
            Interlocked.Increment(ref trapState.LoopVersion);
            var ids = trapState.SnapshotIds();
            if (ids.Length == 0) continue;
            var area = trapState.Area is { } areaRef && areaRef.TryGetTarget(out var trapArea)
                ? trapArea : player.Area;
            var p = player;
            DeferOrRun(area, _ =>
            {
                if (!ReferenceEquals(p.Area, area)) return;
                bool barrierChanged = false;
                foreach (uint id in ids)
                {
                    p.RemoveBlocker(id);
                    barrierChanged |= p.RemoveDoorBarrier(id);
                }
                if (barrierChanged) p.UpdateBarrier();
            });
        }
        CausewayDartTraps.Clear();

        foreach (var (instance, state) in PusBubbles)
        {
            List<PusBubbleEntry> entries;
            lock (state.Gate)
            {
                entries = [.. state.Active];
                state.Active.Clear();
                state.ByPlayer.Clear();
            }
            foreach (var entry in entries)
            {
                if (!entry.Area.TryGetTarget(out var area)) continue;
                RetirePusBubbleInArea(area, instance, entry.Id, "retired on unload");
            }
        }
        PusBubbles.Clear();
    }

    internal static void OnCampaignHazardsLeaving(Player player)
    {
        if (player.Instance is { } instance && PusBubbles.TryGetValue(instance, out var pus))
            lock (pus.Gate) pus.ByPlayer.Remove(player.Id);
        // Preserve per-player secret-door & Causeway bindings across a pending transfer until the player actually
        // leaves (disconnects or enters a new GameArea) so a cancelled/failed transfer does not strand them.
        if (player.Closed)
        {
            CampaignSecretDoors.Remove(player);
            if (CausewayDartTraps.TryGetValue(player, out var trapState))
                Interlocked.Increment(ref trapState.LoopVersion);
            CausewayDartTraps.Remove(player);
            if (player.Instance is { } inst)
            {
                inst.ContentState.TryRemove(SecretDoorViewKeyPrefix + player.Id, out _);
                inst.ContentState.TryRemove(CausewayTrapViewKeyPrefix + player.Id, out _);
            }
        }
    }

    internal static async Task OnCampaignHazardsTransferFailedAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;

        if (SecretDoorConfig(player.Layout.Id) is not null && player.Instance is { } instance)
        {
            SecretDoorView? view = null;
            if (CampaignSecretDoors.TryGetValue(player, out var existing)
                && existing.Area is { } vArea && vArea.TryGetTarget(out var area) && ReferenceEquals(area, player.Area))
                view = existing;
            else if (instance.ContentState.TryGetValue(SecretDoorViewKeyPrefix + player.Id, out var saved)
                && RestoreSecretDoorView(player, instance, saved) is { } restored)
            {
                view = restored;
                CampaignSecretDoors.AddOrUpdate(player, view);
            }

            if (view is not null)
            {
                ReapplySecretSwitchBarriers(player, view);
                if (instance.HasState(view.StateKey))
                    await ReplaySecretDoorOpenToPlayerAsync(player, view);
                else
                    ReapplySecretDoorBarriers(player, view);
            }
        }

        if (player.Layout.Id == Act7Areas.Causeway && player.Instance is { } cInst)
        {
            CausewayTrapState? trapState = null;
            if (CausewayDartTraps.TryGetValue(player, out var existing)
                && existing.Area is { } areaRef && areaRef.TryGetTarget(out var area)
                && ReferenceEquals(area, player.Area))
                trapState = existing;
            else if (cInst.ContentState.TryGetValue(CausewayTrapViewKeyPrefix + player.Id, out var trapSaved)
                && RestoreCausewayTraps(player, trapSaved) is { } restored)
            {
                trapState = restored;
                CausewayDartTraps.AddOrUpdate(player, trapState);
            }

            if (trapState is { Placed.Count: > 0 })
                StartCausewayTrapLoop(player, trapState, Volatile.Read(ref CampaignHazardsGeneration));
        }
    }

    internal static Task OnCampaignHazardsTransferResolvedAsync(
        Player player, PendingTransfer transfer, ControlResponse result)
    {
        _ = transfer;
        if (!result.Ok && !player.Closed) return Task.CompletedTask;
        CampaignSecretDoors.Remove(player);
        if (CausewayDartTraps.TryGetValue(player, out var trapState))
            Interlocked.Increment(ref trapState.LoopVersion);
        CausewayDartTraps.Remove(player);
        if (player.Instance is { } inst)
        {
            inst.ContentState.TryRemove(SecretDoorViewKeyPrefix + player.Id, out _);
            inst.ContentState.TryRemove(CausewayTrapViewKeyPrefix + player.Id, out _);
        }
        return Task.CompletedTask;
    }

    // ---- Act 6 (2_6_13) Coral Hideout & Act 8 (2_8_1) Sarn Ramparts secret doors ----

    static (string SwitchType, string DoorType, string StateKey)? SecretDoorConfig(string areaId) => areaId switch
    {
        Act6Areas.CavernOfAngerAct6 => (Act6HideoutSwitchType, Act6HideoutDoorType, Act6HideoutDoorStateKey),
        Act7Areas.SarnRamparts => (Act8HiddenSwitchType, Act8HiddenDoorType, Act8HiddenDoorStateKey),
        _ => null,
    };

    static int HazardComponentIndex(IReadOnlyList<string> components, string name)
    {
        for (int i = 0; i < components.Count; i++)
            if (components[i] == name) return i;
        return -1;
    }

    static void SaveSecretDoorView(Player player, SecretDoorView view)
    {
        var (switches, doors) = view.Snapshot();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string swPart = string.Join(";", switches.Select(s =>
            $"{s.Id},{s.X},{s.Y},{s.Size},{s.TransitionableIndex},{s.MinimapIconIndex}"));
        string doorPart = string.Join(";", doors.Select(d =>
            $"{d.Id},{d.X},{d.Y},{d.Rotation.ToString("R", inv)},{d.Scale.ToString("R", inv)},"
                + $"{(d.Mirrored ? 1 : 0)},{d.TransitionableIndex},{(d.HasTriggerableBlockage ? 1 : 0)},"
                + $"{d.MinimapIconIndex},{d.EffectiveModel ?? ""}"));
        player.Instance.ContentState[SecretDoorViewKeyPrefix + player.Id] = $"{view.StateKey}|{swPart}|{doorPart}";
    }

    static SecretDoorView? RestoreSecretDoorView(Player player, InstanceState instance, string saved)
    {
        var sections = saved.Split('|');
        if (sections.Length != 3 || string.IsNullOrEmpty(sections[0])) return null;
        var view = new SecretDoorView { Area = new WeakReference<GameArea>(player.Area), StateKey = sections[0] };
        foreach (var entry in sections[1].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = entry.Split(',');
            if (f.Length == 6 && uint.TryParse(f[0], out uint id) && int.TryParse(f[1], out int x)
                && int.TryParse(f[2], out int y) && int.TryParse(f[3], out int size)
                && byte.TryParse(f[4], out byte trIdx) && int.TryParse(f[5], out int miIdx)
                && ReferenceEquals(player.Area.Delta.ViewerOf(id, player), player))
            {
                view.Switches.Add(new(id, x, y, size, trIdx, miIdx));
            }
        }
        foreach (var entry in sections[2].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = entry.Split(',', 10);
            if (f.Length == 10 && uint.TryParse(f[0], out uint id) && int.TryParse(f[1], out int x)
                && int.TryParse(f[2], out int y)
                && float.TryParse(f[3], System.Globalization.CultureInfo.InvariantCulture, out float rot)
                && float.IsFinite(rot)
                && float.TryParse(f[4], System.Globalization.CultureInfo.InvariantCulture, out float scale)
                && float.IsFinite(scale) && scale > 0f
                && byte.TryParse(f[6], out byte trIdx) && int.TryParse(f[8], out int miIdx)
                && ReferenceEquals(player.Area.Delta.ViewerOf(id, player), player))
            {
                view.Doors.Add(new(id, x, y, rot, scale, f[5] == "1", string.IsNullOrEmpty(f[9]) ? null : f[9],
                    trIdx, f[7] == "1", miIdx));
            }
        }
        if (view.Switches.Count == 0 && view.Doors.Count == 0)
        {
            instance.ContentState.TryRemove(SecretDoorViewKeyPrefix + player.Id, out _);
            return null;
        }
        return view;
    }

    static void ReapplySecretSwitchBarriers(Player player, SecretDoorView view)
    {
        var (switches, _) = view.Snapshot();
        if (switches.Length == 0
            || SecretDoorConfig(player.Layout.Id) is not var (switchType, _, _)
            || QuestObjectTypes.Find(switchType) is not { Static: true } switchInfo)
            return;
        var level = player.Layout.Level ?? ServerLevels.For(player.Layout.Id, player.Seed);
        var roomObjects = level?.RoomObjects;
        foreach (var sw in switches)
        {
            float rot = 0f, scale = 1f;
            string? model = null;
            if (roomObjects is not null)
            {
                for (int i = 0; i < roomObjects.Count; i++)
                {
                    var o = roomObjects[i];
                    if (o.Type == switchType && o.X == sw.X && o.Y == sw.Y)
                    {
                        rot = o.Rotation;
                        scale = float.IsFinite(o.Scale) && o.Scale > 0f ? o.Scale : 1f;
                        model = string.IsNullOrEmpty(o.Model) || o.Model == switchInfo.AnimatedModel
                            ? null : o.Model;
                        break;
                    }
                }
            }
            BarStaticHull(player, sw.Id, switchType, model, sw.X, sw.Y, rot, scale);
        }
    }

    static void ReapplySecretDoorBarriers(Player player, SecretDoorView view)
    {
        if (player.Layout.Walkable is not { } walk || player.Instance.HasState(view.StateKey)) return;
        var (_, doors) = view.Snapshot();
        bool changed = false;
        foreach (var door in doors)
        {
            HashSet<(int X, int Y)> cells = [];
            if (!string.IsNullOrEmpty(door.EffectiveModel))
            {
                foreach (var c in ServerLevels.ModelWalkCells(
                    door.EffectiveModel, door.X, door.Y, door.Rotation, door.Scale, door.Mirrored))
                    if (walk(c.X, c.Y)) cells.Add(c);
            }
            if (cells.Count == 0)
            {
                foreach (var c in LabyrinthTrials.HullCells(door.X, door.Y, door.Rotation, 12, 6))
                    if (walk(c.X, c.Y)) cells.Add(c);
            }
            if (cells.Count > 0)
            {
                player.SetDoorBarrier(door.Id, cells);
                changed = true;
            }
        }
        if (changed) player.UpdateBarrier();
    }

    internal static async Task SpawnCampaignSecretDoorsAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || player.Instance is not { } instance
            || SecretDoorConfig(player.Layout.Id) is not var (switchType, doorType, stateKey))
            return;

        var startArea = player.Area;
        long startGen = Volatile.Read(ref CampaignHazardsGeneration);
        bool StillCurrent() => !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Area, startArea)
            && Volatile.Read(ref CampaignHazardsGeneration) == startGen;

        // PlayerEntered fires once per fresh client area load (private objects are not replayed on re-entry to the
        // same GameArea), so always create fresh private switch/door bindings for this visit.
        var view = new SecretDoorView { Area = new WeakReference<GameArea>(startArea), StateKey = stateKey };
        CampaignSecretDoors.AddOrUpdate(player, view);
        instance.ContentState.TryRemove(SecretDoorViewKeyPrefix + player.Id, out _);

        var level = player.Layout.Level ?? ServerLevels.For(player.Layout.Id, player.Seed);
        if (level is null) return;

        var switches = level.RoomObjects.Where(o => o.Type == switchType).ToList();
        var doors = level.TileQuestObjects.Concat(level.RoomObjects)
            .Where(o => o.Type == doorType)
            .DistinctBy(o => (o.X, o.Y))
            .ToList();
        if (switches.Count == 0 && doors.Count == 0) return;

        bool opened = instance.HasState(stateKey);
        byte state = opened ? (byte)2 : (byte)1;

        if (QuestObjectTypes.Find(switchType) is { } switchInfo && QuestObject.CanSerialize(switchInfo.Components))
        {
            int trIdx = HazardComponentIndex(switchInfo.Components, "Transitionable");
            int miIdx = HazardComponentIndex(switchInfo.Components, "MinimapIcon");
            foreach (var sw in switches)
            {
                if (!StillCurrent()) return;
                uint id = player.TakeObjectId();
                string? model = string.IsNullOrEmpty(sw.Model) || sw.Model == switchInfo.AnimatedModel
                    ? null : sw.Model;
                var blob = new QuestObject(sw.X, sw.Y, switchInfo.Components, sw.Rotation,
                    !float.IsFinite(sw.Z) ? null : sw.Z, model, TransitionState: state)
                {
                    InteractionFlags = opened ? (byte)0 : (byte)1,
                    HideMinimapIcon = opened,
                    Scale = float.IsFinite(sw.Scale) && sw.Scale > 0f ? sw.Scale : 1f,
                    Flipped = sw.Mirrored,
                }.Blob();
                bool sent;
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    sent = await global::Game.SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(switchType), blob),
                        $"0x02bb secret switch 0x{id:x} {switchType.Split('/')[^1]} at ({sw.X}, {sw.Y}), state {state}",
                        wake: true, awaitBirth: false);
                }
                finally { Program.ViewOf.Value = prevView; }
                if (!StillCurrent()) return;
                if (!sent) continue;
                if (switchInfo.Static)
                    BarStaticHull(player, id, switchType, model, sw.X, sw.Y, sw.Rotation,
                        float.IsFinite(sw.Scale) && sw.Scale > 0f ? sw.Scale : 1f);
                lock (view.Gate)
                    view.Switches.Add(new(id, sw.X, sw.Y, switchInfo.Size, (byte)Math.Max(0, trIdx), miIdx));
            }
        }

        if (QuestObjectTypes.Find(doorType) is { } doorInfo && QuestObject.CanSerialize(doorInfo.Components))
        {
            int trIdx = HazardComponentIndex(doorInfo.Components, "Transitionable");
            bool hasBlockage = HazardComponentIndex(doorInfo.Components, "TriggerableBlockage") >= 0;
            int miIdx = HazardComponentIndex(doorInfo.Components, "MinimapIcon");
            foreach (var door in doors)
            {
                if (!StillCurrent()) return;
                uint id = player.TakeObjectId();
                string? effectiveModel = !string.IsNullOrEmpty(door.Model) ? door.Model
                    : doorType == Act8HiddenDoorType ? Act8HiddenDoorFallbackModel : doorInfo.AnimatedModel;
                string? wireModel = string.IsNullOrEmpty(effectiveModel) || effectiveModel == doorInfo.AnimatedModel
                    ? null : effectiveModel;
                float scale = float.IsFinite(door.Scale) && door.Scale > 0f ? door.Scale : 1f;
                var blob = new QuestObject(door.X, door.Y, doorInfo.Components, door.Rotation,
                    !float.IsFinite(door.Z) ? null : door.Z, wireModel, TransitionState: state, Blocked: !opened)
                {
                    InteractionFlags = 0,
                    HideMinimapIcon = opened,
                    Scale = scale,
                    Flipped = door.Mirrored,
                }.Blob();
                bool sent;
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    sent = await global::Game.SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(doorType), blob),
                        $"0x02bb secret door 0x{id:x} {doorType.Split('/')[^1]} at ({door.X}, {door.Y}), state {state}",
                        wake: true, awaitBirth: false);
                }
                finally { Program.ViewOf.Value = prevView; }
                if (!StillCurrent()) return;
                if (!sent) continue;
                lock (view.Gate)
                    view.Doors.Add(new(id, door.X, door.Y, door.Rotation, scale, door.Mirrored, effectiveModel,
                        (byte)Math.Max(0, trIdx), hasBlockage, miIdx));
            }
            if (!StillCurrent()) return;
            bool hasDoors;
            lock (view.Gate) hasDoors = view.Doors.Count > 0;
            if (!opened && instance.HasState(stateKey))
            {
                await ReplaySecretDoorOpenToPlayerAsync(player, view);
                if (!StillCurrent()) return;
            }
            else if (!opened && hasDoors)
                ReapplySecretDoorBarriers(player, view);
        }

        if (!StillCurrent()) return;
        bool hasAny;
        lock (view.Gate) hasAny = view.Switches.Count > 0 || view.Doors.Count > 0;
        if (hasAny)
            SaveSecretDoorView(player, view);
    }

    static SecretDoorView? ResolveSecretDoorView(Player player)
    {
        if (CampaignSecretDoors.TryGetValue(player, out var view)
            && view.Area is { } areaRef && areaRef.TryGetTarget(out var viewArea)
            && ReferenceEquals(viewArea, player.Area))
            return view;
        if (SecretDoorConfig(player.Layout.Id) is not null && player.Instance is { } instance
            && instance.ContentState.TryGetValue(SecretDoorViewKeyPrefix + player.Id, out var saved)
            && RestoreSecretDoorView(player, instance, saved) is { } restored)
        {
            CampaignSecretDoors.AddOrUpdate(player, restored);
            return restored;
        }
        return null;
    }

    internal static async Task<bool> UseCampaignSecretDoorAsync(
        Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (ResolveSecretDoorView(player) is not { } view) return false;

        SecretSwitchBinding? sw = null;
        bool isDoor = false;
        lock (view.Gate)
        {
            for (int i = 0; i < view.Doors.Count; i++)
                if (view.Doors[i].Id == use.TargetId) { isDoor = true; break; }
            if (!isDoor)
                for (int i = 0; i < view.Switches.Count; i++)
                    if (view.Switches[i].Id == use.TargetId) { sw = view.Switches[i]; break; }
        }
        if (isDoor) return true;
        if (sw is null) return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (player.Instance.HasState(view.StateKey)) return true;

        int reach = sw.Size;
        var startArea = player.Area;
        long startGen = Volatile.Read(ref CampaignHazardsGeneration);
        if (!TryBeginObjectWalk(player, requestedAt, sw.X, sw.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await global::Game.SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, sw.X, sw.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                null, still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !ReferenceEquals(player.Area, startArea)
                || Volatile.Read(ref CampaignHazardsGeneration) != startGen
                || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (sw.X, sw.Y), reach))
                return true;

            if (!player.Instance.SetState(view.StateKey)) return true;
            await ApplySecretDoorOpenToInstanceAsync(player, view.StateKey);
        }
        finally
        {
            await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    static async Task ReplaySecretDoorOpenToPlayerAsync(Player peer, SecretDoorView view)
    {
        var (switches, doors) = view.Snapshot();
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = peer;
        try
        {
            foreach (var sw in switches)
            {
                await global::Game.SendWorldRecord(peer, sw.Id,
                    InstanceEntities.TransitionableUpdate(sw.Id, sw.TransitionableIndex, 2),
                    $"0x02bc secret switch 0x{sw.Id:x} opened");
                if (sw.MinimapIconIndex >= 0)
                    await global::Game.SendWorldRecord(peer, sw.Id,
                        InstanceEntities.HideMinimapIcon(sw.Id, (byte)sw.MinimapIconIndex), null);
            }
            foreach (var door in doors)
            {
                peer.RemoveDoorBarrier(door.Id);
                peer.UpdateBarrier();
                await global::Game.SendWorldRecord(peer, door.Id,
                    InstanceEntities.TransitionableUpdate(door.Id, door.TransitionableIndex, 2),
                    $"0x02bc secret door 0x{door.Id:x} opened");
                if (door.HasTriggerableBlockage)
                    await global::Game.SendWorldRecord(peer, door.Id,
                        InstanceEntities.BlockageUpdate(door.Id, false),
                        $"0x01c6 secret door 0x{door.Id:x} unblocked");
                if (door.MinimapIconIndex >= 0)
                    await global::Game.SendWorldRecord(peer, door.Id,
                        InstanceEntities.HideMinimapIcon(door.Id, (byte)door.MinimapIconIndex), null);
            }
        }
        catch (Exception ex) when (IsHazardOutputFailure(peer, ex)) { }
        finally { Program.ViewOf.Value = prevView; }
    }

    static async Task ApplySecretDoorOpenToInstanceAsync(Player triggerer, string stateKey)
    {
        var instance = triggerer.Instance;
        foreach (var peer in instance.PlayersExcept(triggerer.Id).Prepend(triggerer).Distinct())
        {
            if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance)) continue;
            if (ResolveSecretDoorView(peer) is not { } view || view.StateKey != stateKey) continue;
            await ReplaySecretDoorOpenToPlayerAsync(peer, view);
        }
    }

    // ---- Act 7 (2_7_10) Causeway Dart Traps (CausewayArrowTrap*, GrantedEffect 5462) ----

    static bool IsCausewayArrowTrap(string type) =>
        type.StartsWith(CausewayArrowTrapPrefix, StringComparison.Ordinal);

    static LabyrinthTrials.DartVolley? CausewayVolley(string type) =>
        type[(type.LastIndexOf('/') + 1)..] switch
        {
            "CausewayArrowTrap" => new(LabyrinthTrials.ArrowVolleySeconds, 0,
                [.. Enumerable.Range(0, 4).Select(k => (k * Math.PI / 2, 0.0))]),
            "CausewayArrowTrap_Single" => new(LabyrinthTrials.ArrowVolleySeconds, 0, CausewaySingleShot),
            "CausewayArrowTrap_Delayed" => new(LabyrinthTrials.ArrowVolleySeconds,
                LabyrinthTrials.ArrowVolleySeconds / 2, CausewaySingleShot),
            "CausewayArrowTrap_SingleSlow" => new(LabyrinthTrials.ArrowVolleySeconds * 2, 0, CausewaySingleShot),
            "CausewayArrowTrap_SingleSlowOffset" => new(LabyrinthTrials.ArrowVolleySeconds * 2,
                LabyrinthTrials.ArrowVolleySeconds, CausewaySingleShot),
            _ => null,
        };

    static void ApplyCausewayTrapCollision(Player player, uint id, AreaPopulation.RoomObject trap)
    {
        // CausewayArrowTrap.ot is static=true, blocking=false (uses model hull); all 5 blocking variants have
        // blocking=true, object_size=4 (Positioned size 3). All trap bodies block darts as ProjectileWalls.
        player.ProjectileWalls.UnionWith(LabyrinthTrials.HullCells(trap.X, trap.Y, trap.Angle,
            LabyrinthTrials.ArrowTrapProjectileHalf, LabyrinthTrials.ArrowTrapProjectileHalf));
        if (trap.Type == CausewayArrowTrapPrefix)
        {
            string? model = string.IsNullOrEmpty(trap.Model)
                ? "Metadata/Terrain/Labyrinth/Traps/statueturret_circlevine.ao" : trap.Model;
            BarStaticHull(player, id, trap.Type, model, trap.X, trap.Y, trap.Angle, 1f);
        }
        else
        {
            // Nonstatic blocking Causeway trap variants carry ordinary Positioned bodies, so phasing passes through.
            player.SetObjectBlocker(id, trap.X, trap.Y, CausewayBlockingTrapSize, false,
                collisionRadius: null, blocks: null, phased: true);
        }
    }

    const int MaxPendingCausewayCascades = 64;
    const double CausewayCascadeSlotCooldownSeconds = 0.5;

    static (Dictionary<int, List<int>> Outgoing, HashSet<int> HasIncoming) BuildCausewayCascadeGraph(
        List<PlacedLink> links, Dictionary<int, int> byRoomIndex)
    {
        var outgoing = new Dictionary<int, List<int>>();
        var hasIncoming = new HashSet<int>();
        foreach (var link in links)
        {
            if (link.Name is not ("delay" or "delayed" or "next")) continue;
            if (!byRoomIndex.TryGetValue(link.From, out int fromSlot)
                || !byRoomIndex.TryGetValue(link.To, out int toSlot)
                || fromSlot == toSlot)
                continue;
            if (!outgoing.TryGetValue(fromSlot, out var targets)) outgoing[fromSlot] = targets = [];
            if (!targets.Contains(toSlot)) targets.Add(toSlot);
            hasIncoming.Add(toSlot);
        }
        return (outgoing, hasIncoming);
    }

    static CausewayTrapState? RestoreCausewayTraps(Player player, string saved)
    {
        var links = new List<PlacedLink>();
        var all = LabyrinthRoomObjects(player, [], links);
        if (all.Count == 0) return null;

        var trapState = new CausewayTrapState { Area = new WeakReference<GameArea>(player.Area) };
        var byRoomIndex = new Dictionary<int, int>();
        foreach (var entry in saved.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = entry.Split(',');
            if (f.Length != 2 || !uint.TryParse(f[0], out uint id) || !int.TryParse(f[1], out int roomIdx))
                continue;
            if (roomIdx < 0 || roomIdx >= all.Count || !IsCausewayArrowTrap(all[roomIdx].Type))
                continue;
            if (!ReferenceEquals(player.Area.Delta.ViewerOf(id, player), player))
                continue;
            var trap = all[roomIdx];
            byRoomIndex[roomIdx] = trapState.Placed.Count;
            trapState.Placed.Add((id, roomIdx, trap));
            ApplyCausewayTrapCollision(player, id, trap);
        }
        if (trapState.Placed.Count == 0) return null;
        (trapState.Outgoing, trapState.HasIncoming) = BuildCausewayCascadeGraph(links, byRoomIndex);
        return trapState;
    }

    static void StartCausewayTrapLoop(Player player, CausewayTrapState trapState, long generation)
    {
        long loopVersion = Interlocked.Increment(ref trapState.LoopVersion);
        _ = RunCausewayDartTrapsAsync(player, trapState, generation, loopVersion);
    }

    internal static async Task SpawnCausewayDartTrapsAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || player.Layout.Id != Act7Areas.Causeway)
            return;

        var startArea = player.Area;
        long startGen = Volatile.Read(ref CampaignHazardsGeneration);
        bool StillCurrent() => !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Area, startArea)
            && Volatile.Read(ref CampaignHazardsGeneration) == startGen;

        if (CausewayDartTraps.TryGetValue(player, out var previous))
            Interlocked.Increment(ref previous.LoopVersion);
        player.Instance.ContentState.TryRemove(CausewayTrapViewKeyPrefix + player.Id, out _);

        var trapState = new CausewayTrapState { Area = new WeakReference<GameArea>(startArea) };
        CausewayDartTraps.AddOrUpdate(player, trapState);

        var links = new List<PlacedLink>();
        var all = LabyrinthRoomObjects(player, [], links);
        var trapIndexes = new List<int>();
        for (int i = 0; i < all.Count; i++)
            if (IsCausewayArrowTrap(all[i].Type)) trapIndexes.Add(i);
        if (trapIndexes.Count == 0) return;

        var byRoomIndex = new Dictionary<int, int>(trapIndexes.Count);
        foreach (int idx in trapIndexes)
        {
            if (!StillCurrent()) return;
            var trap = all[idx];
            uint id = player.TakeObjectId();
            string? wireShape = trap.Type == CausewayTriggeredArrowTrap ? LabyrinthTrials.TriggeredArrowTrap : null;
            byte[] blob = LabyrinthTrials.ArrowTrapBlob(trap.X, trap.Y, trap.Angle, trap.Model, wireShape);
            bool sent;
            var prevView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                sent = await global::Game.SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(trap.Type), blob),
                    null, wake: true, awaitBirth: false);
            }
            finally { Program.ViewOf.Value = prevView; }
            if (!StillCurrent()) return;
            if (!sent) continue;
            lock (trapState.Gate)
            {
                byRoomIndex[idx] = trapState.Placed.Count;
                trapState.Placed.Add((id, idx, trap));
            }
            ApplyCausewayTrapCollision(player, id, trap);
        }
        if (!StillCurrent()) return;
        (uint Id, int RoomIndex, AreaPopulation.RoomObject Trap)[] placedSnapshot;
        lock (trapState.Gate)
        {
            if (trapState.Placed.Count == 0) return;
            (trapState.Outgoing, trapState.HasIncoming) = BuildCausewayCascadeGraph(links, byRoomIndex);
            placedSnapshot = [.. trapState.Placed];
        }
        player.Instance.ContentState[CausewayTrapViewKeyPrefix + player.Id] =
            string.Join(";", placedSnapshot.Select(t => $"{t.Id},{t.RoomIndex}"));

        Console.WriteLine(
            $"[gateway] {player.Connection.Remote} Act 7 Causeway dart traps: {placedSnapshot.Length} placed");
        StartCausewayTrapLoop(player, trapState, startGen);
    }

    static ProjectileHitResult CausewayArrowHit(
        ProjectileSession session, ProjectileDamage contact, uint id, AreaPopulation.RoomObject trap)
    {
        var player = session.Player;
        if (contact.Target.Id != player.Id || InGracePeriod(player)) return ProjectileHitResult.Miss;
        double now = Math.Max(contact.At / (double)ProjectileRuntime.QuantaPerSecond, AreaTime(player));
        // CausewayArrowTrap (GE 5462 / StatSet 5470): same 15% life / 9% ES / +33% vs players hit as LbArrowTrap,
        // but with global_maim_on_hit (3876) instead of Labyrinth poison + slow.
        if (LabyrinthTrials.ArrowDamage(player.PlayerMaxLife, player.EnergyShield.Maximum) is not int share)
            return ProjectileHitResult.Miss;
        var stats = CharacterPlayerStats(player);
        const GameServer.Core.World.DamageType type = GameServer.Core.World.DamageType.Physical;
        int damage = PlayerHitMitigation.AfterResistance(player.Pools, type, share,
            armourPercent: PlayerHitMitigation.ArmourPercent(player.Pools, type, stats.GetValueOrDefault),
            imbalancedGuard: stats.GetValueOrDefault(Stat.KeystoneSacredBastion) != 0);
        if (TrapHitLocked(player, damage, now) is not uint life) return ProjectileHitResult.Miss;
        session.Enqueue(async () =>
        {
            if (await PresentTrapHit(player, id,
                    $"Causeway dart trap 0x{id:x} at ({trap.X}, {trap.Y})", damage, life))
                await global::Game.AddPlayerDebuff(
                    player, global::Game.MaimedBuffRow, id, CausewayMaimStats, global::Game.MaimSeconds);
        });
        return ProjectileHitResult.Hit;
    }

    static async Task RunCausewayDartTrapsAsync(
        Player player, CausewayTrapState trapState, long generation, long loopVersion)
    {
        bool Alive() => !player.Closed && !player.LeavingArea && !player.RageRetired
            && Volatile.Read(ref CampaignHazardsGeneration) == generation
            && Volatile.Read(ref trapState.LoopVersion) == loopVersion
            && trapState.Area is { } areaRef && areaRef.TryGetTarget(out var area)
            && ReferenceEquals(player.Area, area);

        try
        {
            if (!Alive()) return;
            var skills = SkillsFor(player);
            double speed = ProjectileSpeed.CellsPerSecond(
                skills.Projectile(LabyrinthTrials.ArrowProjectile)?.Speed ?? 0, _ => 0, _ => 0);
            if (speed <= 0) return;

            List<(uint Id, int RoomIndex, AreaPopulation.RoomObject Trap)> placed;
            Dictionary<int, List<int>> outgoing;
            HashSet<int> hasIncoming;
            lock (trapState.Gate)
            {
                placed = [.. trapState.Placed];
                outgoing = trapState.Outgoing;
                hasIncoming = trapState.HasIncoming;
            }
            var presentation = (MonsterProjectilePresentation(
                    skills.Clips(LabyrinthTrials.ArrowProjectile), 1) ?? new())
                with { LaunchHeight = LabyrinthTrials.ArrowLaunchHeight };
            var profile = new ProjectileProfile(LabyrinthTrials.ArrowProjectile)
            {
                Speed = speed, Radius = 1, Count = 1,
            };

            async Task FireTrapAsync(
                uint id, AreaPopulation.RoomObject trap, IReadOnlyList<(double Turn, double At)> shots)
            {
                if (!Alive()) return;
                byte[] anim = InstanceProtocol.ActorAnimation(id, 1, LabyrinthTrials.CastAnimation);
                bool admitted;
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    admitted = await global::Game.SendWorldRecord(player, id, () => anim, null, still: Alive);
                }
                finally { Program.ViewOf.Value = prevView; }
                if (!admitted || !Alive()) return;

                var session = ProjectilesFor(player);
                session.Advance();
                for (int s = 0; s < shots.Count; s++)
                {
                    var (turn, at) = shots[s];
                    double a = trap.Angle + turn;
                    var direction = new ProjectileVector(Math.Sin(a), -Math.Cos(a));
                    var origin = new ProjectileVector(trap.X, trap.Y) + direction * LabyrinthTrials.ArrowForwardCells;
                    var owner = new ProjectileActorKey(id);
                    session.Schedule(session.Runtime.Now + ProjectileRuntime.Time(at), Alive,
                        () => new ProjectileUse(profile, owner, owner, 2, origin, origin + direction * 10)
                        {
                            Payload = new ObjectProjectileOffense($"Causeway dart trap 0x{id:x}",
                                (shot, contact) => CausewayArrowHit(shot, contact, id, trap))
                            {
                                Presentation = presentation, Quiet = true,
                            },
                        });
                }
            }

            var timed = new List<(int Slot, LabyrinthTrials.DartVolley Volley)>();
            var proximity = new List<int>();
            for (int slot = 0; slot < placed.Count; slot++)
            {
                if (CausewayVolley(placed[slot].Trap.Type) is { } volley) timed.Add((slot, volley));
                else if (placed[slot].Trap.Type == CausewayTriggeredArrowTrap && !hasIncoming.Contains(slot))
                    proximity.Add(slot);
            }

            var pendingCascade = new List<(int Slot, double FireAt)>();
            var cascadeQueuedUntil = new double[placed.Count];
            var proximityReadyAt = new double[placed.Count];

            void EnqueueCascade(int sourceSlot, double firedAt)
            {
                if (!outgoing.TryGetValue(sourceSlot, out var nextSlots)) return;
                double fireAt = firedAt + CausewayCascadeDelaySeconds;
                for (int i = 0; i < nextSlots.Count; i++)
                {
                    int targetSlot = nextSlots[i];
                    if (targetSlot == sourceSlot
                        || placed[targetSlot].Trap.Type != CausewayTriggeredArrowTrap)
                        continue;
                    if (pendingCascade.Count >= MaxPendingCausewayCascades)
                        break;
                    if (fireAt < cascadeQueuedUntil[targetSlot])
                        continue;
                    cascadeQueuedUntil[targetSlot] = fireAt + CausewayCascadeSlotCooldownSeconds;
                    pendingCascade.Add((targetSlot, fireAt));
                }
            }

            double start = AreaTime(player) + 1.0;
            var nextTimed = timed.Select(t => start + t.Volley.Delay).ToArray();
            while (Alive())
            {
                double now = AreaTime(player);
                var here = player.Walk.Position(now);

                for (int i = 0; i < timed.Count; i++)
                {
                    if (!Alive()) return;
                    if (now < nextTimed[i]) continue;
                    var (slot, volley) = timed[i];
                    nextTimed[i] = Math.Max(nextTimed[i] + volley.Period, now);
                    var (id, _, trap) = placed[slot];
                    if (Math.Abs(trap.X - here.X) > CausewayActiveRange
                        || Math.Abs(trap.Y - here.Y) > CausewayActiveRange)
                        continue;
                    await FireTrapAsync(id, trap, volley.Shots);
                    if (!Alive()) return;
                    EnqueueCascade(slot, now);
                }

                if (pendingCascade.Count > 0)
                {
                    for (int i = pendingCascade.Count - 1; i >= 0; i--)
                    {
                        if (!Alive()) return;
                        var (slot, fireAt) = pendingCascade[i];
                        if (now < fireAt) continue;
                        pendingCascade.RemoveAt(i);
                        var (id, _, trap) = placed[slot];
                        if (Math.Abs(trap.X - here.X) > CausewayActiveRange
                            || Math.Abs(trap.Y - here.Y) > CausewayActiveRange)
                            continue;
                        await FireTrapAsync(id, trap, CausewaySingleShot);
                        if (!Alive()) return;
                        EnqueueCascade(slot, now);
                    }
                }

                for (int i = 0; i < proximity.Count; i++)
                {
                    if (!Alive()) return;
                    int slot = proximity[i];
                    if (now < proximityReadyAt[slot]) continue;
                    var (id, _, trap) = placed[slot];
                    double dx = here.X - trap.X, dy = here.Y - trap.Y;
                    double dirX = Math.Sin(trap.Angle), dirY = -Math.Cos(trap.Angle);
                    double forward = dx * dirX + dy * dirY;
                    double lateral = Math.Abs(dx * (-dirY) + dy * dirX);
                    if (forward >= 2 && forward <= 45 && lateral <= 6)
                    {
                        proximityReadyAt[slot] = now + CausewayProximityCooldownSeconds;
                        await FireTrapAsync(id, trap, CausewaySingleShot);
                        if (!Alive()) return;
                        EnqueueCascade(slot, now);
                    }
                }

                if (!Alive()) return;
                await AreaDelay(player, 0.05);
            }
        }
        catch (Exception ex) when (IsHazardOutputFailure(player, ex))
        {
            if (!player.Closed)
                Console.WriteLine(
                    $"[gateway] {player.Connection.Remote} Causeway dart traps stopped: {ServerLog.Describe(ex)}");
        }
    }

    // ---- Act 8 (2_8_2_1 & 2_8_2_2) Toxic Pus Bubbles (DaemonExplodingPusBubbles, MV 3896, GE 6443) ----

    static bool PusBurstLineClear(AreaLayout layout, (int X, int Y) from, (int X, int Y) to) =>
        to.X >= 0 && to.Y >= 0 && to.X < layout.GridW && to.Y < layout.GridH
        && (layout.Sight is not { } sight || !ClientPathfinder.LineBelow(from, to, sight, 1));

    static List<(int X, int Y, double Seconds)> ComputePusBubbleBursts((int X, int Y) at, int count, int scatter,
        uint daemonId, ushort sequence, AreaLayout layout)
    {
        var random = new AnimationVariantSelector.NativeRandom([sequence, daemonId]);
        var bursts = new List<(int X, int Y, double Seconds)>(count);
        for (int i = 0; i < count; i++)
            for (int attempt = 0; attempt < 3; attempt++)
            {
                float angle = random.Range(0, 2 * MathF.PI);
                float distance = random.Range(0, (float)(scatter * WorldUnits.PerCell));
                (int X, int Y) cell = (at.X + (int)MathF.Floor(MathF.Sin(angle) * distance * 0.092f),
                    at.Y + (int)MathF.Floor(-MathF.Cos(angle) * distance * 0.092f));
                if (!PusBurstLineClear(layout, at, cell)) continue;
                bursts.Add((cell.X, cell.Y, 2.0 + 0.1 * bursts.Count));
                break;
            }
        return bursts;
    }

    static async Task RunPusBubbleBurstAsync(Player player, InstanceState instance, GameArea area,
        uint daemonId, SpawnedMonster daemon, (int X, int Y) origin, MonsterAttack attack, long generation)
    {
        var activePlayer = player;
        try
        {
            int action = daemon.ActionGeneration;
            var catalog = SkillsFor(player);
            var stats = global::Game.NativeMonsterSkillStats(catalog, PusBubbleEffectRow, daemon.Level);
            int burstCount = Math.Clamp(stats?.GetValueOrDefault(Stat.ClusterBurstSpawnAmount) ?? 4, 1, 16);
            int baseScatter = catalog.ArtVariation(PusBubbleEffectRow) == 1 ? 30 : 10;
            int scatter = Math.Max(1, (int)(baseScatter * daemon.Effects.AreaScaleFactor));
            ushort seq = unchecked((ushort)(daemonId & 0xffff));

            bool triggered = await global::Game.SendMonsterAction(player, daemonId, daemon, action,
                () => InstanceProtocol.InstantAction(daemonId, attack.SkillId, origin.X, origin.Y, origin,
                    sequence: seq, triggered: true),
                $"0x01ce DaemonExplodingPusBubbles 0x{daemonId:x} DoedreBubbleBurstPus at {origin}, seq {seq}");
            if (!triggered) return;

            var bursts = ComputePusBubbleBursts(origin, burstCount, scatter, daemonId, seq, player.Layout);
            if (bursts.Count == 0) return;

            double radius = Math.Max(8.0, attack.AreaRadius) * daemon.Effects.AreaScaleFactor;
            var burstAttack = attack with { AreaRadius = radius, AreaHitsAllPlayers = true };
            double elapsed = 0;
            foreach (var (bx, by, atSeconds) in bursts)
            {
                double wait = atSeconds - elapsed;
                elapsed = atSeconds;
                var livePlayer = global::Game.LiveAreaPlayer(activePlayer, instance);
                if (livePlayer is null || !ReferenceEquals(livePlayer.Area, area)
                    || Volatile.Read(ref CampaignHazardsGeneration) != generation)
                    return;
                activePlayer = livePlayer;
                if (wait > 0) await AreaDelay(livePlayer, wait);
                livePlayer = global::Game.LiveAreaPlayer(livePlayer, instance);
                if (livePlayer is null || !ReferenceEquals(livePlayer.Area, area)
                    || Volatile.Read(ref CampaignHazardsGeneration) != generation)
                    return;
                activePlayer = livePlayer;
                if (daemon.Dead || daemon.ActionGeneration != action
                    || !ReferenceEquals(area.Monsters.GetValueOrDefault(daemonId), daemon))
                    return;
                await global::Game.MonsterAreaHit(
                    livePlayer, daemonId, daemon, burstAttack, action, (bx, by), radius, seq);
            }
        }
        catch (Exception ex) when (IsHazardOutputFailure(activePlayer, ex)) { }
    }

    static bool IsNearLivingDoedre(GameArea area, (int X, int Y) pos, double now)
    {
        foreach (var m in area.Monsters.Values)
            if (!m.Dead && m.Variety?.Id == Act8Monsters.Doedre
                && double.Hypot(m.Walk.Position(now).X - pos.X, m.Walk.Position(now).Y - pos.Y) <= 45)
                return true;
        return false;
    }

    static bool TryClaimPusBubbleTrigger(
        Player runner, Player member, PusBubbleState state, double now, out (int X, int Y) pos)
    {
        pos = default;
        if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent
            || member.PlayerLife == 0 || InGracePeriod(member))
            return false;
        pos = member.Walk.Position(now);
        lock (state.Gate)
        {
            if (!state.ByPlayer.TryGetValue(member.Id, out var prev))
            {
                state.ByPlayer[member.Id] = (pos, now + 2.0);
                return false;
            }
            if (now < prev.NextAt
                || double.Hypot(pos.X - prev.LastPos.X, pos.Y - prev.LastPos.Y) < PusBubbleMoveDistance)
                return false;
            var rng = AreaRng(runner);
            double cooldown = PusBubbleCooldownMinSeconds
                + rng.NextDouble() * (PusBubbleCooldownMaxSeconds - PusBubbleCooldownMinSeconds);
            state.ByPlayer[member.Id] = (pos, now + cooldown);
            return true;
        }
    }

    internal static Task TickPusBubblesAsync(Player player, double seconds)
    {
        _ = seconds;
        string areaId = player.Layout.Id;
        if (areaId is not (Act8ToxicConduitsAreaId or Act8Areas.DoedresCesspool)) return Task.CompletedTask;
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || !IsMonsterRunner(player) || player.Instance is not { } instance
            || Environment.GetEnvironmentVariable("Game_MONSTERS") == "0")
            return Task.CompletedTask;

        var state = PusBubbles.GetOrCreateValue(instance);
        double now = AreaTime(player);

        // 1. Retire expired pus bubbles (~5.0 s lifetime, matching retail t=7909.68 -> 7914.70).
        List<PusBubbleEntry>? expired = null;
        int activeCount;
        lock (state.Gate)
        {
            for (int i = state.Active.Count - 1; i >= 0; i--)
            {
                var e = state.Active[i];
                bool deadOrGone = now >= e.RemoveAt
                    || (!player.Area.Monsters.ContainsKey(e.Id) && !player.Area.DormantRoster.ContainsKey(e.Id));
                if (deadOrGone)
                {
                    (expired ??= []).Add(e);
                    state.Active.RemoveAt(i);
                }
            }
            activeCount = state.Active.Count;
        }

        List<(int X, int Y)>? triggered = null;
        if (activeCount < PusBubbleMaxActivePerInstance && player.Layout.Walkable is not null)
        {
            if (TryClaimPusBubbleTrigger(player, player, state, now, out var pos))
                (triggered ??= []).Add(pos);
            var peers = instance.PlayersExcept(player.Id);
            for (int i = 0; i < peers.Length; i++)
                if (TryClaimPusBubbleTrigger(player, peers[i], state, now, out var peerPos))
                    (triggered ??= []).Add(peerPos);
        }

        if (expired is null && triggered is null) return Task.CompletedTask;
        return ProcessPusBubblesAsync(player, instance, areaId, state, now, activeCount, expired, triggered);
    }

    static async Task ProcessPusBubblesAsync(Player player, InstanceState instance, string areaId,
        PusBubbleState state, double now, int activeCount,
        List<PusBubbleEntry>? expired, List<(int X, int Y)>? triggered)
    {
        var startArea = player.Area;
        long generation = Volatile.Read(ref CampaignHazardsGeneration);
        bool StillCurrent() => !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Area, startArea)
            && Volatile.Read(ref CampaignHazardsGeneration) == generation;

        if (expired is not null)
        {
            foreach (var e in expired)
            {
                bool shown = startArea.Monsters.Remove(e.Id, out var m);
                bool dormant = startArea.DormantRoster.Remove(e.Id, out var dm);
                if (m is not null) { m.Dead = true; m.Life = 0; m.ActionGeneration++; }
                if (dm is not null) { dm.Dead = true; dm.Life = 0; dm.ActionGeneration++; }
                instance.World.MonsterOrigins.TryRemove(e.Id, out _);
                if (shown || dormant)
                {
                    var recipient = global::Game.LiveAreaPlayer(player, instance) ?? player;
                    try
                    {
                        await SendWorldRemoval(recipient, e.Id,
                            $"0x02bd DaemonExplodingPusBubbles 0x{e.Id:x} retired");
                    }
                    catch (Exception ex) when (IsHazardOutputFailure(recipient, ex)) { }
                }
            }
        }

        if (triggered is null || activeCount >= PusBubbleMaxActivePerInstance || !StillCurrent()) return;
        var layout = player.Layout;
        if (layout.Walkable is null || Monsters.Find(PusBubbleDaemonType) is not { Supported: true } variety) return;

        byte areaLevel = (byte)Math.Clamp(ServerLevels.PlayedLevel(areaId, player.Seed), 1, 100);
        var rng = AreaRng(player);
        // ActiveSkills#1029 (ClusterBurst / GE 6443) carries Triggered flag 36, so BossKits.KitFromEffects
        // filters it out and scripted spawns ignore ownedKit. Build GE 6443 via AttackFor + SkillsOf on 0x4000.
        var pusAttack = BossKits.AttackFor(player, variety, areaLevel, PusBubbleEffectRow, 0x4000)
            with { Effect = PusBubbleEffectRow };
        var pusSkills = BossKits.SkillsOf(
            player, variety, areaLevel, [new MonsterKitSkill(PusBubbleEffectRow, pusAttack, 0)]);

        for (int t = 0; t < triggered.Count && activeCount < PusBubbleMaxActivePerInstance; t++)
        {
            if (!StillCurrent()) return;
            var pos = triggered[t];
            // Skip spawning corridor pus bubbles right on top of Doedre inside her boss arena.
            if (areaId == Act8Areas.DoedresCesspool && IsNearLivingDoedre(startArea, pos, now))
                continue;

            int burstCount = Math.Min(rng.Next(1, 3), PusBubbleMaxActivePerInstance - activeCount);
            for (int i = 0; i < burstCount; i++)
            {
                if (!StillCurrent()) return;
                (int X, int Y)? cell = null;
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    double angle = rng.NextDouble() * Math.Tau;
                    double dist = 10.0 + rng.NextDouble() * 16.0;
                    int cx = (int)Math.Round(pos.X + Math.Cos(angle) * dist);
                    int cy = (int)Math.Round(pos.Y + Math.Sin(angle) * dist);
                    if (cx >= 0 && cy >= 0 && cx < layout.GridW && cy < layout.GridH && layout.WalkableFor(cx, cy, 1))
                    {
                        cell = (cx, cy);
                        break;
                    }
                }
                if (cell is not { } at) continue;

                double removeAt = now + PusBubbleLifetimeSeconds;
                uint id = await SpawnMonster(player, variety, areaLevel, MonsterRarity.Normal, at.X, at.Y,
                    bulk: true, nonBlocking: true, scripted: true,
                    ownedCurrent: StillCurrent,
                    owned: (_, d) =>
                    {
                        d.NoRewards = true;
                        d.ExcludedFromRemaining = true;
                        d.DamageImmune = true;
                        d.NonBlocking = true;
                        d.NonTargetable = true;
                        d.ProjectileUntargetable = true;
                        d.ScriptHeld = true;
                        d.Aggro = true;
                        d.ExpiresAt = removeAt;
                    },
                    ownedSkills: pusSkills.Count > 0 ? pusSkills : null);
                if (id == 0) continue;

                var live = global::Game.LiveAreaPlayer(player, instance);
                if (Volatile.Read(ref CampaignHazardsGeneration) != generation
                    || !ReferenceEquals(player.Area, startArea)
                    || live is null || !ReferenceEquals(live.Area, startArea))
                {
                    RetirePusBubbleInArea(startArea, instance, id, "retired after stale spawn");
                    if (!ReferenceEquals(player.Area, startArea))
                        RetirePusBubbleInArea(player.Area, instance, id, "retired after stale spawn");
                    return;
                }

                lock (state.Gate)
                    state.Active.Add(new PusBubbleEntry(id, removeAt, new WeakReference<GameArea>(startArea)));
                activeCount++;

                if (startArea.Monsters.TryGetValue(id, out var daemon))
                    _ = RunPusBubbleBurstAsync(live, instance, startArea, id, daemon, at, pusAttack, generation);
            }
        }
    }
}
