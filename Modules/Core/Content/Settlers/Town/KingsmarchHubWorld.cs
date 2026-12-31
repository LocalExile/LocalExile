using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using G = global::Game;

namespace GameServer.Modules.Settlers.Town;

/// <summary>
/// Parses <c>metadata/terrain/leagues/settlers/hubtown/rooms/kingsmarch.arm</c> (room offset <c>(138, 138)</c>, code <c>0</c>)
/// and spawns all 3.29.3c Kingsmarch buildings, props, ships, farms, map devices, disenchanting stations, recombinator,
/// noticeboards, and ambient workers natively via S→C <c>0x02bb</c> with zero client/Frida patches.
/// </summary>
public static class KingsmarchHubWorld
{
    public const string AreaId = "KalguuranSettlersLeague";
    const string ArmPath = "metadata/terrain/leagues/settlers/hubtown/rooms/kingsmarch.arm";
    const int RoomOffsetX = 138;
    const int RoomOffsetY = 138;

    const string Prefix = "Metadata/Terrain/Leagues/Settlers/HubTown/Objects/";
    const string TypeDecoBase = Prefix + "DecoUpgradeBase";
    const string TypeDecoLarge = Prefix + "DecoUpgradeLarge";
    const string TypeDecoAnimated = Prefix + "DecoUpgradeAnimated";
    const string TypeDecoLargeAnimate = Prefix + "DecoUpgradeLargeAnimate";
    const string TypeDecoNpc = Prefix + "DecoUpgradeNPC";
    const string TypeDecoNpcIdle = Prefix + "DecoUpgradeNPCIdle";
    const string TypeDecoAnimalCtrl = Prefix + "DecoUpgradeAnimalController";
    const string TypeSheepUpgradeable = Prefix + "SheepUpgradeable";
    const string TypeDecoShip = Prefix + "DecoUpgradeShip";
    const string TypeFarmingPlot = Prefix + "FarmingPlot";
    const string TypeFarmingInteractable = Prefix + "FarmingPlotInteractable";
    const string TypeMapDevice = Prefix + "MapDevice";
    const string TypeMapDeviceButton = Prefix + "MapDeviceButton";
    const string TypeMapDevicePortal = Prefix + "MapDevicePortal";
    const string TypeDisenchantingWorker = Prefix + "DisenchantingWorker";
    const string TypeDisenchantingItem = Prefix + "DisenchantingItem";
    const string TypeNoticeboard = Prefix + "NoticeboardInteractable";
    const string TypeNoticeboardSmelting = Prefix + "NoticeboardInteractableSmelting";
    const string TypeRecombinatingBench = "Metadata/MiscellaneousObjects/Settlers/RecombinatingBench";
    internal const string RecombinatorWindowPrefix = "settlers.recombinator:";
    const string TypeWorkerController = Prefix + "WorkerController";
    const string TypeTempWorker = Prefix + "TemporaryNPCWorker";

    static readonly HashSet<string> AllManagedTypes = new(StringComparer.Ordinal)
    {
        TypeDecoBase, TypeDecoLarge, TypeDecoAnimated, TypeDecoLargeAnimate,
        TypeDecoNpc, TypeDecoNpcIdle, TypeDecoAnimalCtrl, TypeSheepUpgradeable,
        TypeDecoShip, TypeFarmingPlot, TypeFarmingInteractable,
        TypeMapDevice, TypeMapDeviceButton, TypeMapDevicePortal,
        TypeDisenchantingWorker, TypeDisenchantingItem,
        TypeNoticeboard, TypeNoticeboardSmelting, TypeRecombinatingBench,
        TypeWorkerController, TypeTempWorker,
    };

    public sealed record ArmObject(
        int X,
        int Y,
        float Rotation,
        float? Z,
        string Model,
        string Type,
        IReadOnlyDictionary<string, int> IntParams,
        int AssociatedIndex = -1)
    {
        public float Scale { get; init; } = 1;
        public bool Flipped { get; init; }
        internal DecoBarrier? Barrier { get; init; }
    }

    internal sealed record DecoBarrier(IReadOnlySet<(int X, int Y)> Walk, IReadOnlySet<(int X, int Y)> Sight);

    sealed record TypeSpec(
        string Type,
        IReadOnlyList<string> WireComponents,
        byte StateMachineIndex,
        StateMachineData DefaultStates);

    sealed record InteractableEntry(uint EntityId, int X, int Y, byte ScreenKind, uint Param1, string Label);

    sealed record LiveTrackedObject(uint EntityId, string Type, byte StateMachineIndex, int Index, StateMachineData LastSent);

    sealed record SpawnedRecord(
        uint EntityId,
        ArmObject Arm,
        TypeSpec Spec,
        IReadOnlyDictionary<uint, int> IntVariables,
        StateMachineData CurrentStates);

    sealed class InstanceVisuals
    {
        public readonly Lock Gate = new();
        public bool Built;
        public TownScope? OwnerScope;
        public readonly HashSet<Player> PresentedPlayers = [];
        public readonly List<SpawnedRecord> AllObjects = [];
        public readonly List<(uint Id, DecoBarrier Barrier)> Barriers = [];
        public readonly Dictionary<uint, int> RecordIndexById = [];
        public readonly Dictionary<uint, InteractableEntry> Interactables = [];
        public readonly List<LiveTrackedObject> Ships = [];
        public readonly List<LiveTrackedObject> FarmPlots = [];
        public readonly List<LiveTrackedObject> FarmButtons = [];
        public readonly List<LiveTrackedObject> MapDevices = [];
        public readonly List<LiveTrackedObject> MapButtons = [];
        public readonly List<LiveTrackedObject> MapPortals = [];
        public readonly List<LiveTrackedObject> DisenchantWorkers = [];
        public readonly List<LiveTrackedObject> DisenchantItems = [];
        public readonly List<LiveTrackedObject> TempWorkers = [];
        public LiveTrackedObject? WorkerController;
    }

    static readonly ConditionalWeakTable<GameArea, InstanceVisuals> AreaVisuals = new();
    static readonly ConditionalWeakTable<Player, Dictionary<uint, StateMachineData>> LastMapButtonByPlayer = new();

    static IReadOnlyList<ArmObject> _armObjects = [];
    static IReadOnlyDictionary<string, TypeSpec> _specs = new Dictionary<string, TypeSpec>(StringComparer.Ordinal);

    public static bool IsKingsmarch(Player player) =>
        player.Layout.Id.Equals(AreaId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Loads <c>kingsmarch.arm</c> from <c>data/game-files.zip</c> and caches component/StateMachine specs from <c>client.db</c>.</summary>
    public static void LoadGameData()
    {
        _specs = LoadTypeSpecs();
        _armObjects = LoadArmObjects();
    }

    public static int LoadedObjectCount => _armObjects.Count;

    // ---- AreaGenerated / PlayerEntered: build once per instance, present to every entering/re-entering player ------

    public static Task OnAreaGeneratedAsync(Player player) => EnsureAndPresentAsync(player);
    public static Task OnPlayerEnteredAsync(Player player) => EnsureAndPresentAsync(player);

    /// <summary>Sets <c>visible = 1</c> and arms <c>idle_talking_timer</c> on the 6 Kingsmarch town NPCs.</summary>
    public static async Task SyncKingsmarchNpcsAsync(Player player)
    {
        if (!IsKingsmarch(player)) return;
        List<(uint Id, string NpcId)> npcs;
        lock (player.Npcs)
            npcs = player.Npcs.Select(kv => (kv.Key, kv.Value.Npc.Id)).ToList();

        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            foreach (var (id, npcId) in npcs)
            {
                switch (npcId)
                {
                    // StateMachine component index 6: shared states [visible, idle_talking], shared timer 0 = idle_talking_timer
                    case "Metadata/NPC/League/Kalguur/VillageDannig":
                    case "Metadata/NPC/League/Kalguur/VillageFarmer":
                    case "Metadata/NPC/League/Kalguur/VillageIsla":
                    case "Metadata/NPC/League/Kalguur/VillageRog":
                    case "Metadata/NPC/League/Kalguur/VillageTujen":
                    {
                        var sm = ServerSm([1, 1], 1, null).SetTimer(0, 45f);
                        try { await G.SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, 6, sm), $"0x02bc {npcId.Split('/')[^1]} visible+idle_talking"); }
                        catch { }
                        break;
                    }
                    // StateMachine component index 6: shared states [can_talk, disable_proximity_trigger, visible], 0 shared timers
                    case "Metadata/NPC/League/Kalguur/VillageRecruiter":
                    {
                        var sm = ServerSm([1, 0, 1], 0, null);
                        try { await G.SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, 6, sm), "0x02bc VillageRecruiter visible"); }
                        catch { }
                        break;
                    }
                }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
    }
    public static void OnPlayerLeaving(Player player)
    {
        LastMapButtonByPlayer.Remove(player);
        if (AreaVisuals.TryGetValue(player.Area, out var visuals))
        {
            bool changed;
            lock (visuals.Gate)
            {
                visuals.PresentedPlayers.Remove(player);
                changed = SetDecoBarriersLocked(player, visuals, entering: false);
            }
            if (changed) player.UpdateBarrier();
        }
    }

    // The area replays the creates to late joiners, but each player owns their walk and sight grids.
    // Batch the changes for a single rebuild outside the town locks.
    static bool SetDecoBarriersLocked(Player player, InstanceVisuals visuals, bool entering)
    {
        bool changed = false;
        foreach (var (id, barrier) in visuals.Barriers)
        {
            if (!entering)
                changed |= player.RemoveDoorBarrier(id, barrier.Walk);
            else if (!ReferenceEquals(player.DoorBarrier(id), barrier.Walk))
            {
                player.SetDoorBarrier(id, barrier.Walk, barrier.Sight);
                changed = true;
            }
        }
        return changed;
    }

    static async Task EnsureAndPresentAsync(Player player)
    {
        if (!IsKingsmarch(player) || _armObjects.Count == 0) return;

        var visuals = AreaVisuals.GetOrCreateValue(player.Area);
        var townState = VillageTownService.GetState(player);
        SpawnedRecord[] toPresent = [];
        TownScope? ownerScope = null;
        bool changed;

        lock (townState.Gate)
        {
            VillageTownService.SimulateLocked(townState, VillageTownService.ClockUtcSeconds());

            lock (visuals.Gate)
            {
                if (player.Closed || player.LeavingArea) return;
                if (!visuals.Built)
                {
                    if (!TryRebuildIntoLocked(visuals, player, townState))
                    {
                        int activeWorkerBudget = CountActiveTownWorkersLocked(townState);
                        int tempWorkerOrdinal = 0;

                        foreach (var obj in _armObjects)
                        {
                            if (!_specs.TryGetValue(obj.Type, out var spec)) continue;
                            if (obj.IntParams.TryGetValue("upgrade_type", out int upgType) && upgType > 8)
                                continue;

                            StateMachineData sm = BuildInitialStateMachineLocked(obj, spec.DefaultStates, townState, ref tempWorkerOrdinal, activeWorkerBudget);
                            var intVars = BuildEntityIntVariables(obj);
                            uint id = player.TakeObjectId();
                            var rec = new SpawnedRecord(id, obj, spec, intVars, sm);
                            visuals.RecordIndexById[id] = visuals.AllObjects.Count;
                            visuals.AllObjects.Add(rec);
                            TrackSpawnedLocked(visuals, id, obj, spec, sm);
                        }
                        visuals.OwnerScope = townState.Scope;
                        visuals.Built = true;
                        toPresent = [.. visuals.AllObjects];
                    }
                    else
                    {
                        visuals.OwnerScope ??= townState.Scope;
                    }
                }

                ownerScope = visuals.OwnerScope;
                visuals.PresentedPlayers.Add(player);
                changed = SetDecoBarriersLocked(player, visuals, entering: true);
            }
        }

        if (changed) player.UpdateBarrier();
        if (toPresent.Length > 0)
        {
            // Send creates with ViewOf = null so AreaObjectRecords records them for joiners and hot-reload.
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                foreach (var rec in toPresent)
                {
                    var obj = rec.Arm;
                    bool blocked = obj.Barrier is not null;
                    var qObj = new QuestObject(obj.X, obj.Y, rec.Spec.WireComponents, Rotation: obj.Rotation,
                        Height: obj.Z, Model: string.IsNullOrEmpty(obj.Model) ? null : obj.Model, Blocked: blocked)
                    {
                        Scale = blocked ? obj.Scale : 1f,
                        Flipped = blocked && obj.Flipped,
                        StateMachine = rec.CurrentStates,
                        IntVariables = rec.IntVariables,
                    };
                    byte[] create = InstanceEntities.CreateObject(
                        rec.EntityId, InstanceEntities.ObjectTypeHash(obj.Type), qObj.Blob());
                    string tail = obj.Type.Split('/')[^1];
                    string log = $"0x02bb kingsmarch {tail} 0x{rec.EntityId:x} at ({obj.X}, {obj.Y})";
                    await G.SendWorldCreate(player, rec.EntityId, () => create, log, wake: true, awaitBirth: false);
                }
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        var visualTownState = ownerScope is { } owner && owner != townState.Scope
            ? VillageTownService.GetState(owner.Account, owner.League)
            : townState;
        await SendMapButtonsForViewerAsync(player, visuals, visualTownState);
    }

    // ---- ObjectUse: clicking Kingsmarch interactables opens exact 0x007b windows ------------------------------------

    internal sealed record RecombinatorWindowState(string Window, uint BenchId, int X, int Y);
    sealed class WindowSlot
    {
        public readonly Lock Gate = new();
        public RecombinatorWindowState? Active;
    }

    static readonly ConditionalWeakTable<Player, WindowSlot> OpenRecombinatorWindows = new();

    delegate bool TryResolveRecombinatorBench(out (int X, int Y) anchor);

    internal static string RecombinatorWindow(uint entityId) => $"{RecombinatorWindowPrefix}{entityId}";

    internal static bool IsRecombinatorWindow(string? window) =>
        window is not null && window.StartsWith(RecombinatorWindowPrefix, StringComparison.Ordinal);

    static void ClearModuleWindowToken(Player player)
    {
        // Leave ModuleWindowAnchor untouched: clearing the 24-byte tuple after CAS risks clobbering a concurrent writer;
        // InteractionClose and HideoutEditingFeature ignore the anchor whenever ModuleWindow is null or another token.
        string? current = Volatile.Read(ref player.ModuleWindow);
        while (IsRecombinatorWindow(current))
        {
            string? observed = Interlocked.CompareExchange(ref player.ModuleWindow, null, current);
            if (ReferenceEquals(observed, current)) return;
            current = observed;
        }
    }

    internal static void ClearRecombinatorWindow(Player player)
    {
        if (OpenRecombinatorWindows.TryGetValue(player, out var slot))
        {
            lock (slot.Gate)
            {
                Volatile.Write(ref slot.Active, null);
                ClearModuleWindowToken(player);
            }
            return;
        }
        ClearModuleWindowToken(player);
    }

    internal static void ClearRecombinatorWindowIfCurrent(Player player, RecombinatorWindowState expected)
    {
        if (OpenRecombinatorWindows.TryGetValue(player, out var slot))
        {
            lock (slot.Gate)
            {
                if (!ReferenceEquals(Volatile.Read(ref slot.Active), expected)) return;
                Volatile.Write(ref slot.Active, null);
                Interlocked.CompareExchange(ref player.ModuleWindow, null, expected.Window);
            }
            return;
        }
        Interlocked.CompareExchange(ref player.ModuleWindow, null, expected.Window);
    }

    internal static RecombinatorWindowState SetRecombinatorWindow(Player player, uint entityId, (int X, int Y) anchor)
    {
        string window = RecombinatorWindow(entityId);
        var state = new RecombinatorWindowState(window, entityId, anchor.X, anchor.Y);
        var slot = OpenRecombinatorWindows.GetOrCreateValue(player);
        lock (slot.Gate)
        {
            Volatile.Write(ref slot.Active, state);
            player.ModuleWindowAnchor = (window, anchor.X, anchor.Y);
            Volatile.Write(ref player.ModuleWindow, window);
        }
        return state;
    }

    internal static bool HasCompetingNpcPanel(Player player) => G.HasActiveNpcPanel(player);

    internal static bool HasCompetingPanel(Player player) =>
        player.StashOpen || player.GuildStashOpen || player.TradeStashOpen
        || Volatile.Read(ref player.BenchOpen) || HasCompetingNpcPanel(player);

    internal static bool HasOpenRecombinator(Player player, bool checkOwnership, bool allowRebuildVisuals) =>
        TryValidateOpenRecombinator(player, checkOwnership, allowRebuildVisuals, out _);

    internal static bool TryValidateOpenRecombinator(
        Player player,
        bool checkOwnership,
        bool allowRebuildVisuals,
        out string? refusal)
    {
        if (player.Closed || player.LeavingArea || player.RageRetired || player.PendingTransfer is not null)
        {
            refusal = "cannot use the Recombinator right now";
            return false;
        }
        if (player.PlayerLife == 0)
        {
            refusal = "cannot use the Recombinator while dead";
            return false;
        }
        if (player.Trade is not null)
        {
            refusal = "cannot use the Recombinator while trading";
            return false;
        }
        if (!player.Character.HasLeagueQuestFlag(KaruiShoresIntro.LqfRecombinatorUnlocked))
        {
            refusal = "the Recombinator is not unlocked";
            return false;
        }
        if (HasCompetingPanel(player))
        {
            refusal = "close other panels before using the Recombinator";
            return false;
        }

        string? window = Volatile.Read(ref player.ModuleWindow);
        RecombinatorWindowState? state = OpenRecombinatorWindows.TryGetValue(player, out var slot)
            ? Volatile.Read(ref slot.Active)
            : null;
        if (state is null || !string.Equals(state.Window, window, StringComparison.Ordinal))
        {
            refusal = "the Recombinator is not open";
            return false;
        }

        if (IsKingsmarch(player))
        {
            InstanceVisuals visuals;
            if (allowRebuildVisuals)
            {
                if (!TryGetOrRebuildVisuals(player, out visuals))
                {
                    refusal = "the Recombinator is no longer there";
                    return false;
                }
            }
            else if (!AreaVisuals.TryGetValue(player.Area, out visuals!) || !visuals.Built)
            {
                refusal = "the Recombinator is no longer there";
                return false;
            }

            InteractableEntry? entry;
            lock (visuals.Gate)
                visuals.Interactables.TryGetValue(state.BenchId, out entry);
            if (entry is null || entry.ScreenKind != InstanceVillage.RecombinatorWindowUi
                || (entry.X, entry.Y) != (state.X, state.Y))
            {
                refusal = "the Recombinator is no longer there";
                return false;
            }

            var here = player.Walk.Position(G.AreaTime(player));
            int liveReach = Math.Max(4, player.StationaryInteractionSize(state.BenchId));
            if (!GameServer.Core.World.PlayerWalk.InWalkUpRange(here, (entry.X, entry.Y), liveReach))
            {
                refusal = "you are too far from the Recombinator";
                return false;
            }
            refusal = null;
            return true;
        }

        if (HideoutCatalog.ByArea(player.Layout.Hash) is not null)
        {
            if (checkOwnership && !G.OwnHideout(player))
            {
                refusal = G.IsGuildHideoutInstance(player)
                    ? "you must be a guild officer or leader to use the Recombinator in a guild hideout"
                    : "you must be in Kingsmarch or your own hideout to use the Recombinator";
                return false;
            }

            HideoutCatalog.Doodad? live;
            lock (player.HideoutDoodads)
                live = player.HideoutDoodads.GetValueOrDefault(state.BenchId);
            if (live is null || live.Type != TypeRecombinatingBench
                || (live.X, live.Y) != (state.X, state.Y))
            {
                refusal = "the Recombinator is no longer there";
                return false;
            }

            var here = player.Walk.Position(G.AreaTime(player));
            int liveReach = Math.Max(4, player.StationaryInteractionSize(state.BenchId));
            if (!GameServer.Core.World.PlayerWalk.InWalkUpRange(here, (live.X, live.Y), liveReach))
            {
                refusal = "you are too far from the Recombinator";
                return false;
            }
            refusal = null;
            return true;
        }

        refusal = "you must be in Kingsmarch or your own hideout to use the Recombinator";
        return false;
    }

    public static async Task<bool> OnObjectUseAsync(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!use.InitialPress) return false;
        if (!IsKingsmarch(player))
            return await TryUseHideoutRecombinatorAsync(player, use, requestedAt);
        if (!TryGetOrRebuildVisuals(player, out var visuals)) return false;

        InteractableEntry? entry;
        lock (visuals.Gate)
            visuals.Interactables.TryGetValue(use.TargetId, out entry);
        if (entry is null) return false;

        if (entry.ScreenKind == InstanceVillage.RecombinatorWindowUi)
            return await TryUseKingsmarchRecombinatorAsync(player, use, requestedAt, visuals, entry);

        if (!G.TryBeginObjectWalk(player, requestedAt, entry.X, entry.Y, 4, out var walk))
            return true;

        var area = player.Area;
        var instance = player.Instance;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await G.AreaDelay(player, arrive - now);
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
            || !ReferenceEquals(player.Instance, instance) || !G.PlayerActionCurrent(player, action))
            return true;

        // Sync fresh town state right before opening the window so timers & balances are exact.
        await VillageTownService.TickPlayerAsync(player);
        await Operations.OperationsSubsystem.TickOperationsAsync(player, 0.0);
        await VillageTownService.SyncStateAsync(player);
        await Program.Send(player, InstanceWaypoints.OpenUi(entry.ScreenKind, entry.Param1),
            $"0x007b kingsmarch open {entry.Label} (kind=0x{entry.ScreenKind:x2}, p1={entry.Param1})",
            still: () =>
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
                    || !ReferenceEquals(player.Instance, instance) || !G.PlayerActionCurrent(player, action))
                    return false;
                ClearRecombinatorWindow(player);
                return true;
            });
        return true;
    }

    static Task<bool> TryUseKingsmarchRecombinatorAsync(
        Player player,
        InstanceTransfer.UseSkillOnObject use,
        double requestedAt,
        InstanceVisuals visuals,
        InteractableEntry entry)
    {
        if (use.SkillId != 0x266) return Task.FromResult(false);
        return TryUseRecombinatorCoreAsync(
            player,
            use,
            requestedAt,
            (entry.X, entry.Y),
            checkHideoutOwnership: false,
            "kingsmarch",
            (out (int X, int Y) anchor) =>
            {
                anchor = default;
                if (!IsKingsmarch(player)) return false;
                InteractableEntry? live;
                lock (visuals.Gate)
                    visuals.Interactables.TryGetValue(use.TargetId, out live);
                if (live is null || live.ScreenKind != InstanceVillage.RecombinatorWindowUi) return false;
                anchor = (live.X, live.Y);
                return true;
            });
    }

    static Task<bool> TryUseHideoutRecombinatorAsync(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (use.SkillId != 0x266 || HideoutCatalog.ByArea(player.Layout.Hash) is null) return Task.FromResult(false);

        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads)
            doodad = player.HideoutDoodads.GetValueOrDefault(use.TargetId);
        if (doodad?.Type != TypeRecombinatingBench) return Task.FromResult(false);

        return TryUseRecombinatorCoreAsync(
            player,
            use,
            requestedAt,
            (doodad.X, doodad.Y),
            checkHideoutOwnership: true,
            "hideout",
            (out (int X, int Y) anchor) =>
            {
                anchor = default;
                HideoutCatalog.Doodad? live;
                lock (player.HideoutDoodads)
                    live = player.HideoutDoodads.GetValueOrDefault(use.TargetId);
                if (live is null || live.Type != TypeRecombinatingBench) return false;
                anchor = (live.X, live.Y);
                return true;
            });
    }

    static async Task<bool> TryUseRecombinatorCoreAsync(
        Player player,
        InstanceTransfer.UseSkillOnObject use,
        double requestedAt,
        (int X, int Y) initialPos,
        bool checkHideoutOwnership,
        string logAreaLabel,
        TryResolveRecombinatorBench tryResolveLive)
    {
        if (player.Closed || player.LeavingArea || player.RageRetired || player.PendingTransfer is not null
            || player.PlayerLife == 0
            || player.Trade is not null
            || (checkHideoutOwnership && !G.OwnHideout(player))
            || !player.Character.HasLeagueQuestFlag(KaruiShoresIntro.LqfRecombinatorUnlocked))
            return true;

        int reach = Math.Max(4, player.StationaryInteractionSize(use.TargetId));
        if (!G.TryBeginObjectWalk(player, requestedAt, initialPos.X, initialPos.Y, reach, out var walk))
            return true;

        var area = player.Area;
        var instance = player.Instance;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await G.AreaDelay(player, arrive - now);
        // Movement speed changes (e.g. a flask expiring mid-walk) or frame rounding can extend ArrivesAt without cancelling action.
        while (!player.Closed && !player.LeavingArea && !player.RageRetired && player.PendingTransfer is null
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && player.PlayerLife > 0 && player.Trade is null && G.PlayerActionCurrent(player, action))
        {
            double t = G.AreaTime(player);
            double remaining = player.Walk.ArrivesAt - t;
            if (remaining <= 1e-6) break;
            await G.AreaDelay(player, remaining);
            if (G.AreaTime(player) <= t) break;
        }

        bool Current(bool checkOwnership, out (int X, int Y) anchor)
        {
            anchor = default;
            if (player.Closed || player.LeavingArea || player.RageRetired || player.PendingTransfer is not null
                || !ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance)
                || player.PlayerLife == 0
                || player.Trade is not null
                || (checkOwnership && !G.OwnHideout(player))
                || !G.PlayerActionCurrent(player, action)
                || !player.Character.HasLeagueQuestFlag(KaruiShoresIntro.LqfRecombinatorUnlocked))
                return false;

            if (!tryResolveLive(out var livePos)) return false;

            var here = player.Walk.Position(G.AreaTime(player));
            int liveReach = Math.Max(4, player.StationaryInteractionSize(use.TargetId));
            if (!GameServer.Core.World.PlayerWalk.InWalkUpRange(here, livePos, liveReach))
                return false;

            anchor = livePos;
            return true;
        }

        if (!Current(checkOwnership: checkHideoutOwnership, out _)) return true;

        var request = G.NpcDialogue.ForOption(player);
        await VillageTownService.TickPlayerAsync(player);
        await Operations.OperationsSubsystem.TickOperationsAsync(player, 0.0);
        await VillageTownService.SyncStateAsync(player);
        if (!Current(checkOwnership: checkHideoutOwnership, out _)) return true;

        if (await G.CloseNpcForOtherPanel(player, "0x0084 close NPC dialogue before opening recombinator",
            action, request) is not { } closed) return true;
        if (!Current(checkOwnership: checkHideoutOwnership, out _)) return true;

        // Only guild hideouts can lose ownership mid-flight (via rank demotion/kick); keep personal alt-hideout SQLite lookups outside SendGate.
        bool checkGuildOwnership = checkHideoutOwnership && G.IsGuildHideoutInstance(player);
        bool admitted = false;
        bool benchClosed = false;
        long benchCloseGen = 0;
        bool CanClearBench() => !player.Closed && !player.LeavingArea && !player.RageRetired
            && player.PendingTransfer is null
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && G.NoBenchOpenSince(player, benchCloseGen);
        RecombinatorWindowState? openedState = null;
        try
        {
            await Program.Send(player, InstanceWaypoints.OpenUi(InstanceVillage.RecombinatorWindowUi, 0),
                $"0x007b {logAreaLabel} open Recombinating Bench 0x{use.TargetId:x} (kind=0x{InstanceVillage.RecombinatorWindowUi:x2})",
                still: () =>
                {
                    if (!Current(checkOwnership: checkGuildOwnership, out var liveAnchor)) return false;
                    lock (player.Npcs)
                    {
                        if (!closed.Current() || HasCompetingNpcPanel(player)) return false;
                        openedState = SetRecombinatorWindow(player, use.TargetId, liveAnchor);
                    }
                    // Full barrier pairs with SocialModule.AcceptTradeRequest (write Trade -> barrier -> clear ModuleWindow)
                    // and GuildFeature.SetMemberRank/LeaveOrKick (persist rank/membership -> barrier -> clear ModuleWindow).
                    Interlocked.MemoryBarrier();
                    if (Volatile.Read(ref player.Trade) is not null
                        || (checkGuildOwnership && !G.OwnHideout(player)))
                    {
                        ClearRecombinatorWindowIfCurrent(player, openedState);
                        openedState = null;
                        return false;
                    }
                    bool rejectPostBarrier = false;
                    lock (player.Npcs)
                    {
                        if (!closed.Current() || HasCompetingNpcPanel(player)
                            || Volatile.Read(ref player.Trade) is not null
                            || !ReferenceEquals(Volatile.Read(ref player.ModuleWindow), openedState.Window))
                        {
                            rejectPostBarrier = true;
                        }
                        else
                        {
                            player.StashOpen = false;
                            player.GuildStashOpen = false;
                            player.TradeStashOpen = false;
                            benchCloseGen = G.CloseBenchState(player);
                            benchClosed = true;
                        }
                    }
                    if (rejectPostBarrier)
                    {
                        ClearRecombinatorWindowIfCurrent(player, openedState);
                        openedState = null;
                        return false;
                    }
                    admitted = true;
                    return true;
                });
        }
        catch (Exception ex)
        {
            if (openedState is not null) ClearRecombinatorWindowIfCurrent(player, openedState);
            if (benchClosed && !IsDisconnectError(ex) && player.Connection.Connected && CanClearBench())
            {
                try
                {
                    await G.RefreshBenchBalance(player, clear: true, still: CanClearBench);
                }
                catch (Exception clearEx) when (clearEx is not OutOfMemoryException) { }
            }
            throw;
        }
        if (admitted && openedState is not null
            && (!ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance)
                || (checkGuildOwnership && !G.OwnHideout(player))))
        {
            ClearRecombinatorWindowIfCurrent(player, openedState);
            admitted = false;
        }
        if (benchClosed)
            await G.RefreshBenchBalance(player, clear: true, still: CanClearBench);
        return true;
    }

    static bool IsDisconnectError(Exception ex) =>
        ex is IOException or ObjectDisposedException or SocketException or OperationCanceledException;

    // ---- Live StateMachine updates when town state mutates ----------------------------------------------------------

    public static async Task SyncWorldVisualsAsync(Player player, VillageTownState townState)
    {
        if (!IsKingsmarch(player) || !TryGetOrRebuildVisuals(player, out var visuals))
            return;

        TownScope? ownerScope;
        lock (visuals.Gate)
        {
            visuals.PresentedPlayers.Add(player);
            ownerScope = visuals.OwnerScope;
        }
        if (ownerScope is { } owner && owner != townState.Scope)
        {
            var ownerTownState = VillageTownService.GetState(owner.Account, owner.League);
            await SendMapButtonsForViewerAsync(player, visuals, ownerTownState);
            return;
        }

        var updates = new List<(uint Id, byte SmIdx, StateMachineData Sm, string Log)>();
        var mapButtonSnapshots = new List<(
            uint Id, byte SmIdx, int DevIdx, int Active, int Runners, int Timers, IReadOnlyList<string>? Names)>();

        lock (townState.Gate)
        {
            bool outOfGold = townState.TreasuryGold == 0;
            int idleWorkers = CountWorkersByJobTypeLocked(townState, VillageData.JobTypeIdling);
            int miningWorkers = CountWorkersByJobTypeLocked(townState, VillageData.JobTypeMining);
            int smeltingWorkers = CountWorkersByJobTypeLocked(townState, VillageData.JobTypeSmelting);
            int disenchantWorkers = CountWorkersByJobTypeLocked(townState, VillageData.JobTypeDisenchanting);
            bool haveDisenchantItems = townState.DisenchantQueue.Count > 0 || townState.DisenchantTotal > 0;
            bool isMining = miningWorkers > 0 && HasAnyPendingOreLocked(townState) && !outOfGold;
            bool isSmelting = smeltingWorkers > 0 && HasAnyRawOreLocked(townState) && !outOfGold;
            bool isDisenchanting = disenchantWorkers > 0 && haveDisenchantItems && !outOfGold;
            int activeBudget = CountActiveTownWorkersLocked(townState);

            lock (visuals.Gate)
            {
                // 1. WorkerController (SM idx 2, 8 shared states)
                if (visuals.WorkerController is { } wc)
                {
                    var next = ServerSm(
                        [outOfGold ? 1 : 0, idleWorkers, disenchantWorkers, miningWorkers, smeltingWorkers,
                         haveDisenchantItems ? 1 : 0, isMining ? 1 : 0, isSmelting ? 1 : 0],
                        wc.LastSent.SharedTimers, wc.LastSent.Names);
                    if (!StateEquals(wc.LastSent, next))
                    {
                        visuals.WorkerController = wc with { LastSent = next };
                        updates.Add((wc.EntityId, wc.StateMachineIndex, next, "kingsmarch WorkerController"));
                    }
                }

                // 2. Ships (visible=1, blocking=0, epk=0, depart, num_workers)
                for (int i = 0; i < visuals.Ships.Count; i++)
                {
                    var tracked = visuals.Ships[i];
                    int sIdx = Math.Clamp(tracked.Index, 0, VillageData.ShipCount - 1);
                    var ship = townState.Ships[sIdx];
                    int crew = CountWorkersOnJobLocked(townState, (byte)(VillageData.JobShippingFirst + sIdx));
                    var next = ServerSm([1, 0, 0, ship.IsAtSea ? 1 : 0, crew > 0 ? 1 : 0],
                        tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.Ships[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch ship {sIdx}"));
                    }
                }

                // 3. FarmingPlots (plant, num_workers, out_of_gold)
                for (int i = 0; i < visuals.FarmPlots.Count; i++)
                {
                    var tracked = visuals.FarmPlots[i];
                    int pIdx = Math.Clamp(tracked.Index, 0, VillageData.FarmPlotCount - 1);
                    int plant = CropToPlantState(townState.FarmPlotCropResource[pIdx]);
                    int farmers = CountWorkersOnJobLocked(townState, (byte)(VillageData.JobFarmingFirst + pIdx));
                    var next = ServerSm([plant, farmers, outOfGold ? 1 : 0],
                        tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.FarmPlots[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch farm plot {pIdx}"));
                    }
                }

                // 4. FarmingPlotInteractables (visible=1, blocking=0, epk=0, num_workers, out_of_gold)
                for (int i = 0; i < visuals.FarmButtons.Count; i++)
                {
                    var tracked = visuals.FarmButtons[i];
                    int pIdx = Math.Clamp(tracked.Index, 0, VillageData.FarmPlotCount - 1);
                    int farmers = CountWorkersOnJobLocked(townState, (byte)(VillageData.JobFarmingFirst + pIdx));
                    var next = ServerSm([1, 0, 0, farmers, outOfGold ? 1 : 0],
                        tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.FarmButtons[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch farm button {pIdx}"));
                    }
                }

                // 5. MapDevices (visible=1, blocking=0, epk=0, active)
                for (int i = 0; i < visuals.MapDevices.Count; i++)
                {
                    var tracked = visuals.MapDevices[i];
                    int dIdx = Math.Clamp(tracked.Index, 0, VillageData.MapDeviceCount - 1);
                    int active = MapDeviceActiveState(townState.MapDevices[dIdx]);
                    var next = ServerSm([1, 0, 0, active], tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.MapDevices[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch map device {dIdx}"));
                    }
                }

                // 6. MapDeviceButtons are sent per viewer below with ViewOf = recipient so LqfMappingTalkIsla never
                // overwrites another player's visibility on the shared AreaObjectRecords entity.
                for (int i = 0; i < visuals.MapButtons.Count; i++)
                {
                    var tracked = visuals.MapButtons[i];
                    int dIdx = Math.Clamp(tracked.Index, 0, VillageData.MapDeviceCount - 1);
                    int active = MapDeviceActiveState(townState.MapDevices[dIdx]);
                    int runners = CountWorkersOnJobLocked(townState, (byte)(VillageData.JobMappingFirst + dIdx));
                    mapButtonSnapshots.Add((tracked.EntityId, tracked.StateMachineIndex, dIdx, active, runners,
                        tracked.LastSent.SharedTimers, tracked.LastSent.Names));
                }

                // 7. MapDevicePortals (active)
                for (int i = 0; i < visuals.MapPortals.Count; i++)
                {
                    var tracked = visuals.MapPortals[i];
                    int dIdx = Math.Clamp(tracked.Index, 0, VillageData.MapDeviceCount - 1);
                    int portalActive = townState.MapDevices[dIdx].IsRunning ? 1 : 0;
                    var next = ServerSm([portalActive], tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.MapPortals[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch map portal {dIdx}"));
                    }
                }

                // 8. DisenchantingWorkers & DisenchantingItems (visible, working)
                for (int i = 0; i < visuals.DisenchantWorkers.Count; i++)
                {
                    var tracked = visuals.DisenchantWorkers[i];
                    int vis = disenchantWorkers > i ? 1 : 0;
                    int work = vis == 1 && isDisenchanting ? 1 : 0;
                    var next = ServerSm([vis, work], tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.DisenchantWorkers[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch disenchant worker {i}"));
                    }
                }
                for (int i = 0; i < visuals.DisenchantItems.Count; i++)
                {
                    var tracked = visuals.DisenchantItems[i];
                    int vis = haveDisenchantItems ? 1 : 0;
                    int work = isDisenchanting ? 1 : 0;
                    var next = ServerSm([vis, work], tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.DisenchantItems[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch disenchant item {i}"));
                    }
                }

                // 9. TemporaryNPCWorkers (visible, working)
                for (int i = 0; i < visuals.TempWorkers.Count; i++)
                {
                    var tracked = visuals.TempWorkers[i];
                    int vis = i < activeBudget ? 1 : 0;
                    int work = vis == 1 && !outOfGold ? 1 : 0;
                    var next = ServerSm([vis, work], tracked.LastSent.SharedTimers, tracked.LastSent.Names);
                    if (!StateEquals(tracked.LastSent, next))
                    {
                        visuals.TempWorkers[i] = tracked with { LastSent = next };
                        updates.Add((tracked.EntityId, tracked.StateMachineIndex, next, $"kingsmarch temp worker {i}"));
                    }
                }
            }
        }

        Player[] recipients;
        lock (visuals.Gate)
        {
            foreach (var (id, _, sm, _) in updates)
            {
                if (visuals.RecordIndexById.TryGetValue(id, out int recIdx))
                    visuals.AllObjects[recIdx] = visuals.AllObjects[recIdx] with { CurrentStates = sm };
            }
            recipients = [.. visuals.PresentedPlayers.Where(p => !p.Closed && !p.LeavingArea)];
        }

        if (recipients.Length == 0) return;
        if (updates.Count > 0)
        {
            bool framed = player.Area.Owned && player.Connection.WorldOutput.Started;
            if (framed)
            {
                foreach (var (id, smIdx, sm, log) in updates)
                {
                    try
                    {
                        await G.SendWorldRecord(
                            player, id, InstanceEntities.StateMachineUpdate(id, smIdx, sm), $"0x02bc {log}");
                    }
                    catch (Exception ex) when (ex is IOException
                        or ObjectDisposedException or InvalidOperationException)
                    {
                    }
                }
            }
            else
            {
                foreach (var recipient in recipients)
                {
                    foreach (var (id, smIdx, sm, log) in updates)
                    {
                        try
                        {
                            await G.SendWorldRecord(
                                recipient, id, InstanceEntities.StateMachineUpdate(id, smIdx, sm), $"0x02bc {log}");
                        }
                        catch (Exception ex) when (ex is IOException
                            or ObjectDisposedException or InvalidOperationException)
                        {
                        }
                    }
                }
            }
        }
        if (mapButtonSnapshots.Count > 0)
        {
            foreach (var recipient in recipients)
                await SendMapButtonSnapshotsForViewerAsync(recipient, mapButtonSnapshots);
        }
    }

    static Task SendMapButtonsForViewerAsync(Player player, InstanceVisuals visuals, VillageTownState townState)
    {
        var snapshots = new List<(
            uint Id, byte SmIdx, int DevIdx, int Active, int Runners, int Timers, IReadOnlyList<string>? Names)>();
        lock (townState.Gate)
        {
            lock (visuals.Gate)
            {
                for (int i = 0; i < visuals.MapButtons.Count; i++)
                {
                    var tracked = visuals.MapButtons[i];
                    int dIdx = Math.Clamp(tracked.Index, 0, VillageData.MapDeviceCount - 1);
                    int active = MapDeviceActiveState(townState.MapDevices[dIdx]);
                    int runners = CountWorkersOnJobLocked(townState, (byte)(VillageData.JobMappingFirst + dIdx));
                    snapshots.Add((tracked.EntityId, tracked.StateMachineIndex, dIdx, active, runners,
                        tracked.LastSent.SharedTimers, tracked.LastSent.Names));
                }
            }
        }
        return snapshots.Count == 0 ? Task.CompletedTask : SendMapButtonSnapshotsForViewerAsync(player, snapshots);
    }

    static async Task SendMapButtonSnapshotsForViewerAsync(
        Player recipient,
        List<(uint Id, byte SmIdx, int DevIdx, int Active, int Runners, int Timers,
            IReadOnlyList<string>? Names)> snapshots)
    {
        if (recipient.Closed || recipient.LeavingArea) return;
        int visible = recipient.Character.HasLeagueQuestFlag(KaruiShoresIntro.LqfMappingTalkIsla) ? 1 : 0;
        var cache = LastMapButtonByPlayer.GetOrCreateValue(recipient);
        var toSend = new List<(uint Id, byte SmIdx, int DevIdx, StateMachineData Sm)>();
        lock (cache)
        {
            foreach (var (id, smIdx, dIdx, active, runners, timers, names) in snapshots)
            {
                var next = ServerSm([visible, 0, 0, active, runners], timers, names);
                if (cache.TryGetValue(id, out var prev) && StateEquals(prev, next)) continue;
                toSend.Add((id, smIdx, dIdx, next));
            }
        }
        if (toSend.Count == 0) return;

        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = recipient;
        try
        {
            foreach (var (id, smIdx, dIdx, sm) in toSend)
            {
                if (recipient.Closed || recipient.LeavingArea) break;
                try
                {
                    await G.SendWorldRecord(recipient, id, InstanceEntities.StateMachineUpdate(id, smIdx, sm),
                        $"0x02bc kingsmarch map button {dIdx} (visible={visible})");
                    if (!recipient.Closed && !recipient.LeavingArea)
                        lock (cache) cache[id] = sm;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    // ---- Initial StateMachine & variable builders -------------------------------------------------------------------

    // Mark all server-driven states Overridden (0x02) so FUN_141e42a90 keeps them instead of resetting defaults.
    static readonly IReadOnlySet<int>[] OverriddenCache =
        Enumerable.Range(0, 12).Select(n => (IReadOnlySet<int>)Enumerable.Range(0, n).ToHashSet()).ToArray();

    static StateMachineData ServerSm(int[] states, int sharedTimers, IReadOnlyList<string>? names) =>
        new(states, sharedTimers, names)
        {
            Overridden = (uint)states.Length < (uint)OverriddenCache.Length
                ? OverriddenCache[states.Length]
                : Enumerable.Range(0, states.Length).ToHashSet(),
        };

    static StateMachineData BuildInitialStateMachineLocked(
        ArmObject obj,
        StateMachineData defaults,
        VillageTownState state,
        ref int tempWorkerOrdinal,
        int activeWorkerBudget)
    {
        bool outOfGold = state.TreasuryGold == 0;
        int timers = defaults.SharedTimers;
        var names = defaults.Names;

        switch (obj.Type)
        {
            case TypeDecoShip:
            {
                int sIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.ShipCount - 1);
                var ship = state.Ships[sIdx];
                int crew = CountWorkersOnJobLocked(state, (byte)(VillageData.JobShippingFirst + sIdx));
                return ServerSm([1, 0, 0, ship.IsAtSea ? 1 : 0, crew > 0 ? 1 : 0], timers, names);
            }
            case TypeFarmingPlot:
            {
                int pIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.FarmPlotCount - 1);
                int plant = CropToPlantState(state.FarmPlotCropResource[pIdx]);
                int farmers = CountWorkersOnJobLocked(state, (byte)(VillageData.JobFarmingFirst + pIdx));
                return ServerSm([plant, farmers, outOfGold ? 1 : 0], timers, names);
            }
            case TypeFarmingInteractable:
            {
                int pIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.FarmPlotCount - 1);
                int farmers = CountWorkersOnJobLocked(state, (byte)(VillageData.JobFarmingFirst + pIdx));
                return ServerSm([1, 0, 0, farmers, outOfGold ? 1 : 0], timers, names);
            }
            case TypeMapDevice:
            {
                int dIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.MapDeviceCount - 1);
                int active = MapDeviceActiveState(state.MapDevices[dIdx]);
                return ServerSm([1, 0, 0, active], timers, names);
            }
            case TypeMapDeviceButton:
            {
                int dIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.MapDeviceCount - 1);
                int active = MapDeviceActiveState(state.MapDevices[dIdx]);
                int runners = CountWorkersOnJobLocked(state, (byte)(VillageData.JobMappingFirst + dIdx));
                // Shared AreaObjectRecords stays at visible=0 (Overridden); per-viewer updates send unlock state.
                return ServerSm([0, 0, 0, active, runners], timers, names);
            }
            case TypeMapDevicePortal:
            {
                int dIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.MapDeviceCount - 1);
                return ServerSm([state.MapDevices[dIdx].IsRunning ? 1 : 0], timers, names);
            }
            case TypeDisenchantingWorker:
            {
                int dis = CountWorkersByJobTypeLocked(state, VillageData.JobTypeDisenchanting);
                bool haveItems = state.DisenchantQueue.Count > 0 || state.DisenchantTotal > 0;
                int idx = Math.Max(0, obj.AssociatedIndex);
                int vis = dis > idx ? 1 : 0;
                return ServerSm([vis, vis == 1 && haveItems && !outOfGold ? 1 : 0], timers, names);
            }
            case TypeDisenchantingItem:
            {
                int dis = CountWorkersByJobTypeLocked(state, VillageData.JobTypeDisenchanting);
                bool haveItems = state.DisenchantQueue.Count > 0 || state.DisenchantTotal > 0;
                return ServerSm([haveItems ? 1 : 0, dis > 0 && haveItems && !outOfGold ? 1 : 0], timers, names);
            }
            case TypeTempWorker:
            {
                int ord = tempWorkerOrdinal++;
                int vis = ord < activeWorkerBudget ? 1 : 0;
                return ServerSm([vis, vis == 1 && !outOfGold ? 1 : 0], timers, names);
            }
            case TypeWorkerController:
            {
                int idle = CountWorkersByJobTypeLocked(state, VillageData.JobTypeIdling);
                int dis = CountWorkersByJobTypeLocked(state, VillageData.JobTypeDisenchanting);
                int mine = CountWorkersByJobTypeLocked(state, VillageData.JobTypeMining);
                int smelt = CountWorkersByJobTypeLocked(state, VillageData.JobTypeSmelting);
                bool haveDis = state.DisenchantQueue.Count > 0 || state.DisenchantTotal > 0;
                bool isMin = mine > 0 && HasAnyPendingOreLocked(state) && !outOfGold;
                bool isSme = smelt > 0 && HasAnyRawOreLocked(state) && !outOfGold;
                return ServerSm(
                    [outOfGold ? 1 : 0, idle, dis, mine, smelt, haveDis ? 1 : 0, isMin ? 1 : 0, isSme ? 1 : 0],
                    timers, names);
            }
            default:
            {
                // Keep the decoration's shared blocking state in sync with its TriggerableBlockage.
                int[] values = [.. defaults.SharedStates];
                if (values.Length > 0) values[0] = 1; // visible = 1
                if (values.Length > 1) values[1] = obj.Barrier is null ? 0 : 1;
                return ServerSm(values, timers, names);
            }
        }
    }

    static Dictionary<uint, int> BuildEntityIntVariables(ArmObject obj)
    {
        var vars = new Dictionary<uint, int>();
        foreach (var (k, v) in obj.IntParams)
        {
            if (k.Equals("delete_on_console", StringComparison.OrdinalIgnoreCase)) continue;
            vars[QuestObject.VariableHash(k)] = v;
        }
        return vars;
    }

    static void TrackSpawnedLocked(InstanceVisuals visuals, uint id, ArmObject obj, TypeSpec spec, StateMachineData sm)
    {
        if (obj.Barrier is { } barrier) visuals.Barriers.Add((id, barrier));
        switch (obj.Type)
        {
            case TypeNoticeboard:
            {
                int upg = obj.IntParams.GetValueOrDefault("upgrade_type", 0);
                byte screen = upg == 1 ? InstanceVillage.MineWindowUi : InstanceVillage.TownMapWindowUi;
                string label = upg == 1 ? "Mining Noticeboard" : "Town Map Noticeboard";
                visuals.Interactables[id] = new(id, obj.X, obj.Y, screen, 0, label);
                break;
            }
            case TypeNoticeboardSmelting:
                visuals.Interactables[id] = new(id, obj.X, obj.Y, InstanceVillage.BlackSmithWindowUi, 0, "Smelting Noticeboard");
                break;
            case TypeRecombinatingBench:
                visuals.Interactables[id] = new(id, obj.X, obj.Y, InstanceVillage.RecombinatorWindowUi, 0, "Recombinating Bench");
                break;
            case TypeFarmingInteractable:
            {
                int plotIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.FarmPlotCount - 1);
                visuals.Interactables[id] = new(id, obj.X, obj.Y, InstanceVillage.FarmWindowUi, (uint)plotIdx, $"Farming Plot {plotIdx + 1}");
                visuals.FarmButtons.Add(new(id, obj.Type, spec.StateMachineIndex, plotIdx, sm));
                break;
            }
            case TypeMapDeviceButton:
            {
                int devIdx = Math.Clamp(obj.AssociatedIndex, 0, VillageData.MapDeviceCount - 1);
                visuals.Interactables[id] = new(id, obj.X, obj.Y, InstanceVillage.MapRunnersWindowUi, (uint)devIdx, $"Map Device {devIdx + 1}");
                visuals.MapButtons.Add(new(id, obj.Type, spec.StateMachineIndex, devIdx, sm));
                break;
            }
            case TypeDecoShip:
                visuals.Ships.Add(new(id, obj.Type, spec.StateMachineIndex, Math.Clamp(obj.AssociatedIndex, 0, VillageData.ShipCount - 1), sm));
                break;
            case TypeFarmingPlot:
                visuals.FarmPlots.Add(new(id, obj.Type, spec.StateMachineIndex, Math.Clamp(obj.AssociatedIndex, 0, VillageData.FarmPlotCount - 1), sm));
                break;
            case TypeMapDevice:
                visuals.MapDevices.Add(new(id, obj.Type, spec.StateMachineIndex, Math.Clamp(obj.AssociatedIndex, 0, VillageData.MapDeviceCount - 1), sm));
                break;
            case TypeMapDevicePortal:
                visuals.MapPortals.Add(new(id, obj.Type, spec.StateMachineIndex, Math.Clamp(obj.AssociatedIndex, 0, VillageData.MapDeviceCount - 1), sm));
                break;
            case TypeDisenchantingWorker:
                visuals.DisenchantWorkers.Add(new(id, obj.Type, spec.StateMachineIndex, obj.AssociatedIndex, sm));
                break;
            case TypeDisenchantingItem:
                visuals.DisenchantItems.Add(new(id, obj.Type, spec.StateMachineIndex, obj.AssociatedIndex, sm));
                break;
            case TypeTempWorker:
                visuals.TempWorkers.Add(new(id, obj.Type, spec.StateMachineIndex, visuals.TempWorkers.Count, sm));
                break;
            case TypeWorkerController:
                visuals.WorkerController = new(id, obj.Type, spec.StateMachineIndex, 0, sm);
                break;
        }
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------

    static int CropToPlantState(byte cropResource) => cropResource switch
    {
        VillageData.ResWheat => 1,
        VillageData.ResCorn => 2,
        VillageData.ResPumpkin => 3,
        VillageData.ResGlobulora => 4,
        VillageData.ResOrbisfera => 5,
        _ => 0,
    };

    static int MapDeviceActiveState(TownMapDevice dev) => dev.State switch
    {
        1 when !dev.BossAmbushPending => 1,
        2 or 3 => 2,
        _ => 0,
    };

    // ---- Hot-reload recovery: rebuild InstanceVisuals from GameArea.Objects when the Settlers ALC reloads ----------

    static bool TryGetOrRebuildVisuals(Player player, out InstanceVisuals visuals)
    {
        if (AreaVisuals.TryGetValue(player.Area, out var existing) && existing.Built)
        {
            visuals = existing;
            return true;
        }
        if (_armObjects.Count == 0)
        {
            visuals = null!;
            return false;
        }
        var candidate = AreaVisuals.GetOrCreateValue(player.Area);
        var townState = VillageTownService.GetState(player);
        lock (townState.Gate)
        {
            lock (candidate.Gate)
            {
                if (!candidate.Built && !TryRebuildIntoLocked(candidate, player, townState))
                {
                    visuals = null!;
                    return false;
                }
                candidate.PresentedPlayers.Add(player);
            }
        }
        visuals = candidate;
        return true;
    }

    static bool TryRebuildIntoLocked(InstanceVisuals visuals, Player player, VillageTownState townState)
    {
        var creates = player.Area.Objects.SnapshotCreates();
        if (creates.Count == 0 || _armObjects.Count == 0) return false;

        var candidatesByHash = new Dictionary<uint, List<int>>();
        for (int i = 0; i < _armObjects.Count; i++)
        {
            var obj = _armObjects[i];
            if (!_specs.ContainsKey(obj.Type)) continue;
            if (obj.IntParams.TryGetValue("upgrade_type", out int upgType) && upgType > 8) continue;
            uint hash = InstanceEntities.ObjectTypeHash(obj.Type);
            (candidatesByHash.TryGetValue(hash, out var list) ? list : candidatesByHash[hash] = []).Add(i);
        }

        var usedArm = new bool[_armObjects.Count];
        int activeWorkerBudget = CountActiveTownWorkersLocked(townState);
        int tempWorkerOrdinal = 0;
        int matched = 0;

        foreach (var (id, typeHash, blob) in creates)
        {
            if (!candidatesByHash.TryGetValue(typeHash, out var list)) continue;
            if (!TryReadPositionedXY(blob, out int x, out int y)) continue;

            int armIdx = -1;
            for (int k = 0; k < list.Count; k++)
            {
                int idx = list[k];
                if (usedArm[idx]) continue;
                var arm = _armObjects[idx];
                if (arm.X == x && arm.Y == y) { armIdx = idx; break; }
            }
            if (armIdx < 0) continue;

            usedArm[armIdx] = true;
            var obj = _armObjects[armIdx];
            var spec = _specs[obj.Type];
            StateMachineData sm = BuildInitialStateMachineLocked(obj, spec.DefaultStates, townState, ref tempWorkerOrdinal, activeWorkerBudget);
            var intVars = BuildEntityIntVariables(obj);
            var rec = new SpawnedRecord(id, obj, spec, intVars, sm);
            visuals.RecordIndexById[id] = visuals.AllObjects.Count;
            visuals.AllObjects.Add(rec);
            TrackSpawnedLocked(visuals, id, obj, spec, sm);
            matched++;
        }

        if (matched == 0) return false;
        visuals.Built = true;
        return true;
    }

    static bool TryReadPositionedXY(ReadOnlySpan<byte> blob, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (blob.Length < 10) return false;
        int varCount = blob[1];
        int pos = 2;
        for (int v = 0; v < varCount; v++)
        {
            if (pos + 6 > blob.Length) return false;
            pos += 5; // u32 nameHash + u8 flags
            byte valCount = blob[pos++];
            if (valCount > 0)
            {
                if (pos >= blob.Length) return false;
                byte valType = blob[pos++];
                // QuestObject wire tags (EntityVariableTypes.WireTag): int 8, float 9, entity 1, each 4 bytes per
                // value.
                if (valType is not (1 or 8 or 9)) return false;
                pos += valCount * 4;
            }
        }
        if (pos + 8 > blob.Length) return false;
        x = BinaryPrimitives.ReadInt32LittleEndian(blob[pos..]);
        y = BinaryPrimitives.ReadInt32LittleEndian(blob[(pos + 4)..]);
        return true;
    }

    static int CountWorkersByJobTypeLocked(VillageTownState state, byte jobType)
    {
        int count = 0;
        for (int i = 0; i < state.Workers.Count; i++)
        {
            byte job = state.Workers[i].AssignedJobRow;
            if (job == VillageData.JobIdling || job == InstanceVillage.NoneRow)
            {
                if (jobType == VillageData.JobTypeIdling) count++;
                continue;
            }
            if (job < VillageData.Jobs.Count && VillageData.Jobs[job].JobType == jobType)
                count++;
        }
        return count;
    }

    static int CountWorkersOnJobLocked(VillageTownState state, byte jobRow)
    {
        int count = 0;
        for (int i = 0; i < state.Workers.Count; i++)
            if (state.Workers[i].AssignedJobRow == jobRow) count++;
        return count;
    }

    static int CountActiveTownWorkersLocked(VillageTownState state) =>
        Math.Min(42, Math.Max(4, state.Workers.Count));

    static bool HasAnyPendingOreLocked(VillageTownState state)
    {
        for (int r = VillageData.ResPendingIron; r <= VillageData.ResPendingVerisium; r++)
            if (state.Resources[r] > 0) return true;
        return false;
    }

    static bool HasAnyRawOreLocked(VillageTownState state)
    {
        for (int r = VillageData.ResIronOre; r <= VillageData.ResVerisiumOre; r++)
            if (state.Resources[r] > 0) return true;
        return false;
    }

    static bool StateEquals(StateMachineData a, StateMachineData b)
    {
        if (a.SharedStates.Count != b.SharedStates.Count) return false;
        for (int i = 0; i < a.SharedStates.Count; i++)
            if (a.SharedStates[i] != b.SharedStates[i]) return false;
        if (a.Overridden.Count != b.Overridden.Count) return false;
        for (int i = 0; i < a.SharedStates.Count; i++)
            if (a.Overridden.Contains(i) != b.Overridden.Contains(i)) return false;
        return true;
    }

    // ---- kingsmarch.arm & client.db object_types loading ------------------------------------------------------------

    static Dictionary<string, TypeSpec> LoadTypeSpecs()
    {
        var specs = new Dictionary<string, TypeSpec>(StringComparer.Ordinal);
        try
        {
            var sharedStates = ObjectTypes.SharedStates();
            foreach (var (type, row) in ObjectTypes.All())
            {
                if (!AllManagedTypes.Contains(type)) continue;
                var rawComps = ObjectTypes.Components(row);
                // Brackets is a 0-byte client component (slot17 = ret) not listed in QuestObject.Supported; strip it.
                var wireComps = rawComps.Where(c => c != "Brackets").ToArray();
                int smIdx = Array.IndexOf(wireComps, "StateMachine");
                if (smIdx < 0) continue;
                var sm = ObjectTypes.StateMachine(row, sharedStates);
                if (sm is null || !QuestObject.CanSerialize(wireComps, haveStateMachine: true)) continue;
                specs[type] = new TypeSpec(type, wireComps, (byte)smIdx, sm);
            }
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Console.WriteLine($"[settlers] KingsmarchHubWorld type spec load skipped: {ex.Message}");
        }
        return specs;
    }

    static List<ArmObject> LoadArmObjects()
    {
        byte[]? raw;
        try { raw = GamePack.Default.TryRead(ArmPath); }
        catch { return []; }
        if (raw is null || raw.Length == 0) return [];

        string text = DecodeArmText(raw);
        var parsed = new List<ArmObject>(350);
        var aoSetCache = new Dictionary<string, AoSet?>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || !line.Contains('"')) continue;
            if (TryParseArmLine(line) is { } obj && AllManagedTypes.Contains(obj.Type))
            {
                string resolved = ResolveAoModel(obj.Model, obj.X, obj.Y, parsed.Count, aoSetCache);
                if (resolved != obj.Model) obj = obj with { Model = resolved };
                parsed.Add(DecoCollision(obj) is { } barrier ? obj with { Barrier = barrier } : obj);
            }
        }

        // Associate FarmingPlots -> nearest FarmingPlotInteractable (plot_index 0..5),
        // MapDevices & MapDevicePortals -> nearest MapDeviceButton (map_device_index 0..2),
        // DisenchantingWorkers & DisenchantingItems -> ordinal 0..1.
        var farmButtons = parsed.Where(o => o.Type == TypeFarmingInteractable).ToList();
        var mapButtons = parsed.Where(o => o.Type == TypeMapDeviceButton).ToList();
        int disWorkerIdx = 0, disItemIdx = 0;

        for (int i = 0; i < parsed.Count; i++)
        {
            var o = parsed[i];
            int assoc = -1;
            if (o.Type == TypeDecoShip)
                assoc = o.IntParams.GetValueOrDefault("ship_index", 0);
            else if (o.Type == TypeFarmingInteractable)
                assoc = o.IntParams.GetValueOrDefault("plot_index", 0);
            else if (o.Type == TypeMapDeviceButton)
                assoc = o.IntParams.GetValueOrDefault("map_device_index", 0);
            else if (o.Type == TypeFarmingPlot && farmButtons.Count > 0)
            {
                var nearest = farmButtons.MinBy(b => DistSq(o.X, o.Y, b.X, b.Y))!;
                assoc = nearest.IntParams.GetValueOrDefault("plot_index", 0);
            }
            else if ((o.Type == TypeMapDevice || o.Type == TypeMapDevicePortal) && mapButtons.Count > 0)
            {
                var nearest = mapButtons.MinBy(b => DistSq(o.X, o.Y, b.X, b.Y))!;
                assoc = nearest.IntParams.GetValueOrDefault("map_device_index", 0);
            }
            else if (o.Type == TypeDisenchantingWorker)
                assoc = disWorkerIdx++;
            else if (o.Type == TypeDisenchantingItem)
                assoc = disItemIdx++;

            if (assoc >= 0) parsed[i] = o with { AssociatedIndex = assoc };
        }

        return parsed;
    }

    // These server-only room props do not contribute to the generated terrain. Stamp the same
    // transformed .ao hull as the client's TriggerableBlockage, including the player's clearance.
    static DecoBarrier? DecoCollision(ArmObject obj)
    {
        if (obj.Type is not (TypeDecoBase or TypeDecoLarge or TypeDecoAnimated or TypeDecoLargeAnimate)
            || !_specs.TryGetValue(obj.Type, out var spec) || !spec.WireComponents.Contains("TriggerableBlockage")
            || string.IsNullOrEmpty(obj.Model)) return null;
        var walk = ServerLevels.ModelWalkCells(obj.Model, obj.X, obj.Y, obj.Rotation, obj.Scale, obj.Flipped);
        if (walk.Count == 0) return null;
        var sight = ServerLevels.ModelSightCells(obj.Model, obj.X, obj.Y, obj.Rotation, obj.Scale, obj.Flipped);
        return new(walk, sight);
    }

    // kingsmarch.arm references AOSet wrapper files (e.g. RandomFarmer.ao, RandomDisenchantingItem.ao) that contain
    // no AnimationController; expand weighted AOSets recursively into concrete .ao models so GEAL never logs CRITs.
    static string ResolveAoModel(string model, int x, int y, int ordinal, Dictionary<string, AoSet?> cache)
    {
        if (string.IsNullOrEmpty(model)) return model;
        var rng = new Random(unchecked((x * 73856093) ^ (y * 19349663) ^ (ordinal * 83492791)));
        string current = model;
        for (int depth = 0; depth < 8; depth++)
        {
            if (!cache.TryGetValue(current, out var set))
            {
                set = null;
                try
                {
                    if (GamePack.Default.TryRead(current.ToLowerInvariant()) is { Length: > 0 } raw)
                    {
                        string aoText = DecodeArmText(raw);
                        if (aoText.Contains("AOSet", StringComparison.Ordinal))
                            set = AoSet.Parse(aoText);
                    }
                }
                catch { }
                cache[current] = set;
            }
            if (set is null || set.HasFixed || set.Weighted.Count == 0) break;
            int total = 0;
            foreach (var (child, weight) in set.Weighted)
                if (!string.IsNullOrEmpty(child) && weight > 0) total += weight;
            if (total <= 0) break;
            int roll = rng.Next(total);
            string? picked = null;
            foreach (var (child, weight) in set.Weighted)
            {
                if (string.IsNullOrEmpty(child) || weight <= 0) continue;
                if ((roll -= weight) < 0) { picked = child; break; }
            }
            if (string.IsNullOrEmpty(picked)) break;
            current = picked;
        }
        return current;
    }

    static long DistSq(int x1, int y1, int x2, int y2)
    {
        long dx = x1 - x2, dy = y1 - y2;
        return dx * dx + dy * dy;
    }

    static string DecodeArmText(byte[] raw)
    {
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        if (raw.Length >= 4 && raw[1] == 0 && raw[3] == 0)
            return Encoding.Unicode.GetString(raw);
        return Encoding.UTF8.GetString(raw);
    }

    /// <summary>
    /// Parses one <c>kingsmarch.arm</c> object placement line:
    /// <list type="bullet">
    /// <item>Format 0: <c>rx ry 0 angle qx qy qz qw a b hasZ [z] scale "model.ao" "Metadata/..." paramCount [k=v ...]</c></item>
    /// <item>Format 1: <c>rx ry 1 wx wy angle qx qy qz qw a b hasZ [z] scale "model.ao" "Metadata/..." paramCount [k=v ...]</c></item>
    /// </list>
    /// </summary>
    internal static ArmObject? TryParseArmLine(string line)
    {
        int q1 = line.IndexOf('"');
        if (q1 <= 0) return null;
        int q2 = line.IndexOf('"', q1 + 1);
        if (q2 < 0) return null;
        int q3 = line.IndexOf('"', q2 + 1);
        if (q3 < 0) return null;
        int q4 = line.IndexOf('"', q3 + 1);
        if (q4 < 0) return null;

        string model = line[(q1 + 1)..q2];
        string type = line[(q3 + 1)..q4];
        if (!type.StartsWith("Metadata/", StringComparison.Ordinal)) return null;

        string[] nums = line[..q1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (nums.Length < 11) return null;
        if (!int.TryParse(nums[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rx)) return null;
        if (!int.TryParse(nums[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ry)) return null;
        if (!int.TryParse(nums[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int coordFlag)) return null;

        int cursor = coordFlag == 1 ? 5 : 3; // coordFlag == 1 carries two extra world-unit floats (wx, wy)
        if (nums.Length < cursor + 8) return null;

        if (!float.TryParse(nums[cursor], NumberStyles.Float, CultureInfo.InvariantCulture, out float angle)) return null;
        // After the quaternion: local X flip, reserved, hasZ, optional height, uniform scale.
        bool flipped = int.TryParse(nums[cursor + 5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int flip) && flip != 0;
        int hasZIdx = cursor + 7;
        float? z = null;
        if (hasZIdx < nums.Length && int.TryParse(nums[hasZIdx], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hasZ) && hasZ == 1)
        {
            if (hasZIdx + 1 < nums.Length && float.TryParse(nums[hasZIdx + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float zVal))
                z = zVal;
        }

        // Normalize rotation into [0, 2π) matching TownNpcs.Room.Angle (code 0).
        const float TwoPi = MathF.PI * 2f;
        float rot = angle % TwoPi;
        if (rot < 0f) rot += TwoPi;

        var intParams = new Dictionary<string, int>(StringComparer.Ordinal);
        string tail = line[(q4 + 1)..].Trim();
        if (tail.Length > 0)
        {
            foreach (string tok in tail.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = tok.IndexOf('=');
                if (eq <= 0 || eq >= tok.Length - 1) continue;
                string key = tok[..eq];
                if (int.TryParse(tok[(eq + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
                    intParams[key] = val;
            }
        }

        int scaleIndex = hasZIdx + (z.HasValue ? 2 : 1);
        float scale = scaleIndex < nums.Length
            && float.TryParse(nums[scaleIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale)
            && float.IsFinite(parsedScale) && parsedScale > 0 ? parsedScale : 1f;
        return new ArmObject(rx + RoomOffsetX, ry + RoomOffsetY, rot, z, model, type, intParams)
        {
            Scale = scale,
            Flipped = flipped,
        };
    }
}
