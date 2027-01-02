using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// The Vaal side areas (WorldAreas <c>IsVaalArea</c>): the way in, the way back, corrupted Domain-5 area mods,
/// co-op instance sharing, and the clickable Vaal Vessel reward chest (<c>Metadata/Chests/SideArea/SideAreaChest</c>).
/// A side area has no WorldAreas connection of its own and every one of its rows is AreaLevel 1, so the transfer carries
/// a <see cref="MapDevice.Run"/> with the scaled level (<c>min(68, parentLevel + 1)</c> in campaign, <c>parentLevel</c>
/// from maps), rolled Domain-5 mods (<c>secret_area</c>) unless Lucid Dreams, and <see cref="MapDevice.Run.ReturnTo"/> pointing
/// back to the parent instance and entrance cell.
/// </summary>
public static partial class VaalSideAreas
{
    public const string VaalVesselType = "Metadata/Chests/SideArea/SideAreaChest";
    const int SideAreaModDomain = 5;
    const string SideAreaModTag = "secret_area";
    const string VaalGemPrefix = "Metadata/Items/Gems/SkillGemVaal";
    const string VaalBreachGemId = "Metadata/Items/Gems/SkillGemVaalPortal";
    static readonly string[] SacrificeLowFragments =
    [
        "Metadata/Items/MapFragments/CurrencyVaalFragment1_2", // Dawn
        "Metadata/Items/MapFragments/CurrencyVaalFragment1_3", // Noon
        "Metadata/Items/MapFragments/CurrencyVaalFragment1_4", // Dusk
    ];
    const string SacrificeMidnightFragment = "Metadata/Items/MapFragments/CurrencyVaalFragment1_1";

    sealed record VesselDef(string Id, string Name, string Model, IReadOnlyList<string> Components, int States);

    sealed class VesselState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Id;
        public int X, Y;
        public float Rotation;
        public float? Z;
        public bool Placed;
        public volatile bool Shown;
        public volatile bool Unlocked;
        public volatile TaskCompletionSource<bool>? CreateCompletion;
        public readonly HashSet<Guid> UnlockedDelivered = [];
        public readonly HashSet<Guid> UnlockInFlight = [];
    }

    sealed class EntranceState
    {
        public readonly ConcurrentDictionary<(int X, int Y), ulong> Instances = new();
        public readonly ConcurrentDictionary<(int X, int Y), TaskCompletionSource<ulong>> InFlight = new();
    }

    static readonly RuleTable<InstanceState, VesselState> Vessels = new();
    static readonly RuleTable<InstanceState, EntranceState> Entrances = new();
    static readonly Lock LookupLock = new();
    static VesselDef? CachedVesselDef;
    static bool VesselDefLoaded;
    static Dictionary<string, (IReadOnlyList<string> Components, StateMachineData? StateMachine)>? CachedObjectTypes;
    static Dictionary<string, HashSet<string>>? CachedSideBosses;
    static readonly string SideBossDefeatedState = Quests.InstanceFlag("vaal-side-boss-defeated");

    /// <summary>Refreshes cached Vaal Vessel and transition object-type metadata on game-data load/reload.</summary>
    public static void LoadGameData()
    {
        lock (LookupLock)
        {
            CachedVesselDef = null;
            VesselDefLoaded = false;
            CachedObjectTypes = null;
            CachedSideBosses = null;
        }
        if (ClientTables.Has("Chests")) _ = ResolveVesselDef();
        if (ClientTables.Has("ObjectTypes")) _ = ResolveTransitionType(AreaTransitionObject.MetadataPath);
    }

    static string EntranceSaveKey(int x, int y) => $"VaalSideArea.entrance.{x}.{y}";

    static VesselDef? ResolveVesselDef()
    {
        if (VesselDefLoaded) return CachedVesselDef;
        lock (LookupLock)
        {
            if (VesselDefLoaded) return CachedVesselDef;
            VesselDefLoaded = true;
            if (!ClientTables.Has("Chests")) return null;
            var row = ClientTables.Table("Chests")
                .FirstOrDefault(r => string.Equals(r.Text("Id"), VaalVesselType, StringComparison.OrdinalIgnoreCase));
            if (row.Table is null) return null;
            string? inheritsFrom = row.TextOrNull("InheritsFrom");
            var types = ObjectTypes.All().ToDictionary(t => t.Type, t => t.Row, StringComparer.OrdinalIgnoreCase);
            if (!types.TryGetValue(VaalVesselType, out var ot)
                && !(inheritsFrom is { Length: > 0 } parent && types.TryGetValue(parent, out ot)))
                return null;
            var components = ObjectTypes.Components(ot);
            if (!QuestObject.CanSerialize(components, haveStateMachine: false)) return null;
            string model = row.Texts("AOFiles").FirstOrDefault(s => !string.IsNullOrEmpty(s))
                ?? "Metadata/Chests/VaalChests/VaalChest.ao";
            // SideAreaChest has transitionable_num_states = 1 in client.db; state 2 is accepted by the 3.29 client
            // matching EnsureVessel.
            int states = Math.Max(2, ot.IntOrNull("transitionable_num_states") ?? 2);
            string name = row.Text("Name") ?? "Vaal Vessel";
            CachedVesselDef = new(VaalVesselType, name, model, components, states);
            return CachedVesselDef;
        }
    }

    static (string Type, StateMachineData? StateMachine) ResolveTransitionType(string? rawType)
    {
        if (string.IsNullOrEmpty(rawType)) return (AreaTransitionObject.MetadataPath, null);
        var map = CachedObjectTypes;
        if (map is null)
        {
            lock (LookupLock)
            {
                if (CachedObjectTypes is null)
                {
                    var shared = ObjectTypes.SharedStates();
                    CachedObjectTypes = ObjectTypes.All().ToDictionary(
                        t => t.Type,
                        t => (ObjectTypes.Components(t.Row), ObjectTypes.StateMachine(t.Row, shared)),
                        StringComparer.OrdinalIgnoreCase);
                }
                map = CachedObjectTypes;
            }
        }
        if (!map.TryGetValue(rawType, out var info)
            || !AreaTransitionObject.CanSerialize(info.Components, AreaTransitionCatalog.HasTransitionable(rawType), allowCustomOrder: false))
            return (AreaTransitionObject.MetadataPath, null);
        StateMachineData? sm = info.Components.Contains("StateMachine")
            ? info.StateMachine ?? new StateMachineData([], 0)
            : null;
        return (rawType, sm);
    }

    static HashSet<string> DesignatedBosses(string areaId)
    {
        var cache = CachedSideBosses;
        if (cache is null)
        {
            lock (LookupLock)
            {
                if (CachedSideBosses is null)
                {
                    var built = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    if (ClientTables.Has("WorldAreas") && ClientTables.Has("MonsterVarieties"))
                    {
                        var varieties = ClientTables.Table("MonsterVarieties");
                        foreach (var area in ClientTables.Table("WorldAreas"))
                        {
                            if (area.Text("Id") is not { Length: > 0 } id) continue;
                            var set = new HashSet<string>(StringComparer.Ordinal);
                            foreach (int row in area.Ints("Bosses_MonsterVarietiesKeys"))
                                if (row >= 0 && row < varieties.Count
                                    && varieties[row].Text("Id") is { Length: > 0 } vid)
                                    set.Add(vid);
                            if (set.Count > 0) built[id] = set;
                        }
                    }
                    CachedSideBosses = built;
                }
                cache = CachedSideBosses;
            }
        }
        return cache!.TryGetValue(areaId, out var bosses) ? bosses : [];
    }

    static bool IsDesignatedSideBoss(string areaId, MonsterCatalog.Variety variety, MapMods? mods)
    {
        if (mods is not null && mods.Get(Stat.MapBossReplacedWithAtziri) > 0)
            return variety.Id == Atziri;
        return (mods is not null && IsBoss(areaId, variety, mods))
            || DesignatedBosses(areaId).Contains(variety.Id);
    }

    static bool DesignatedBossDefeated(InstanceState instance, GameArea area, string areaId, MapMods? mods)
    {
        if (instance.HasState(SideBossDefeatedState)) return true;
        bool replacedWithAtziri = mods is not null && mods.Get(Stat.MapBossReplacedWithAtziri) > 0;
        var ids = replacedWithAtziri ? null : DesignatedBosses(areaId);
        if (!replacedWithAtziri && ids!.Count == 0 && Packs.For(areaId)?.Bosses.Count is null or 0) return false;
        bool found = false;
        foreach (var m in area.Monsters.Values)
        {
            if (!m.Hostile || m.Variety is not { } v || !IsDesignatedSideBoss(areaId, v, mods)) continue;
            found = true;
            if (!m.Dead && m.Life > 0) return false;
        }
        if (!found) return false; // a missing designated boss must not open the vessel early
        instance.SetState(SideBossDefeatedState);
        return true;
    }

    public static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || !AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash))
            return;
        var mods = MapModsOf(player);
        bool matches = kill.Monster.Variety is { } variety
            ? IsDesignatedSideBoss(player.Layout.Id, variety, mods)
            : (mods?.Get(Stat.MapBossReplacedWithAtziri) > 0
                ? kill.VarietyId == Atziri
                : DesignatedBosses(player.Layout.Id).Contains(kill.VarietyId));
        if (matches)
            instance.SetState(SideBossDefeatedState);
    }

    public static Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || !AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash))
            return Task.CompletedTask;
        var mods = MapModsOf(player);
        bool matches = Monsters.Find(kill.Monster.VarietyId) is { } variety
            ? IsDesignatedSideBoss(player.Layout.Id, variety, mods)
            : (mods?.Get(Stat.MapBossReplacedWithAtziri) > 0
                ? kill.Monster.VarietyId == Atziri
                : DesignatedBosses(player.Layout.Id).Contains(kill.Monster.VarietyId));
        if (matches)
            instance.SetState(SideBossDefeatedState);
        return Task.CompletedTask;
    }

    static ((int X, int Y) Cell, float Rotation, float? Z) FindVesselSpot(AreaLayout layout)
    {
        if (layout.Level?.RoomObjects is { Count: > 0 } roomObjects)
        {
            var placed = roomObjects.FirstOrDefault(o =>
                string.Equals(o.Type, VaalVesselType, StringComparison.OrdinalIgnoreCase));
            if (placed is not null)
            {
                float? z = !float.IsNaN(placed.Z) ? placed.Z : null;
                return ((placed.X, placed.Y), placed.Rotation, z);
            }
        }
        if (layout.Level?.Records is { Count: > 0 } records)
        {
            var (monsterPoints, _) = AreaPopulation.LayoutRoomPoints(records);
            var bossPoint = monsterPoints.FirstOrDefault(p =>
                p.Name.StartsWith("mapboss", StringComparison.OrdinalIgnoreCase));
            if (bossPoint is not null)
                return (layout.Near((bossPoint.X + 4, bossPoint.Y)), 0f, null);
        }
        return (layout.Near((layout.SpawnX + 10, layout.SpawnY)), 0f, null);
    }

    static async Task FinishVesselCreate(VesselState state, Player player, bool admitted, bool unlocked)
    {
        TaskCompletionSource<bool>? completion;
        await state.Gate.WaitAsync();
        try
        {
            state.Shown = admitted;
            if (admitted && unlocked) state.UnlockedDelivered.Add(player.VitalsSessionId);
            completion = state.CreateCompletion;
            state.CreateCompletion = null;
        }
        finally { state.Gate.Release(); }
        completion?.TrySetResult(admitted);
    }

    static async Task EnsureVessel(Player player)
    {
        if (player.Instance is not { } instance || ResolveVesselDef() is not { } def) return;
        var state = Vessels.GetOrCreateValue(instance);
        bool create = false, waitCreate = false, opened = false, unlocked = false;
        uint id;
        int x, y;
        float rotation;
        float? z;
        Task<bool>? createTask = null;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Placed)
            {
                var (cell, rotation0, z0) = FindVesselSpot(player.Layout);
                state.X = cell.X;
                state.Y = cell.Y;
                state.Rotation = rotation0;
                state.Z = z0;
                // The shared create outlives the module's RuleTable. Adopt the retained chest on reload
                // so the clients' existing object and blocker keep the same interaction id.
                uint vesselType = InstanceEntities.ObjectTypeHash(def.Id);
                uint retained = player.Area.Objects.SnapshotCreates().FirstOrDefault(c => c.TypeHash == vesselType).Id;
                state.Shown = retained != 0;
                state.Id = state.Shown ? retained : instance.World.TakeObjectId();
                state.Placed = true;
            }
            x = state.X; y = state.Y; rotation = state.Rotation; z = state.Z; id = state.Id;
            opened = instance.ChestOpened(x, y);
            bool bossDefeated = DesignatedBossDefeated(instance, player.Area, player.Layout.Id, MapModsOf(player));
            if (opened || bossDefeated) state.Unlocked = true;
            unlocked = state.Unlocked;
            if (!state.Shown)
            {
                if (state.CreateCompletion is null)
                {
                    state.CreateCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    create = true;
                }
                else
                {
                    waitCreate = true;
                    createTask = state.CreateCompletion.Task;
                }
            }
            RegisterVesselBlocker(player, id, x, y, def);
        }
        finally { state.Gate.Release(); }

        while (true)
        {
            if (create)
            {
                bool ok = false;
                try
                {
                    var blob = new QuestObject(x, y, def.Components, rotation, z, def.Model,
                        TransitionState: (byte)(opened ? def.States : 1), Opened: opened)
                        { InteractionFlags = !opened && unlocked ? (byte)1 : (byte)0 }.Blob();
                    ok = await SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(def.Id), blob),
                        $"0x02bb Vaal Vessel 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
                }
                finally { await FinishVesselCreate(state, player, ok, unlocked); }
                if (!ok) return;
                break;
            }
            if (!waitCreate || createTask is null) break;
            if (await createTask) break;
            // The winning creator's SendWorldCreate was rejected (e.g. closing/unready connection); if this entrant is
            // still eligible, take over creation immediately instead of stranding until a later tick.
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || !ReferenceEquals(player.Instance, instance))
                return;
            create = false;
            waitCreate = false;
            createTask = null;
            await state.Gate.WaitAsync();
            try
            {
                opened = instance.ChestOpened(x, y);
                bool bossDefeated = DesignatedBossDefeated(instance, player.Area, player.Layout.Id, MapModsOf(player));
                if (opened || bossDefeated) state.Unlocked = true;
                unlocked = state.Unlocked;
                if (state.Shown) break;
                if (state.CreateCompletion is null)
                {
                    state.CreateCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    create = true;
                }
                else
                {
                    waitCreate = true;
                    createTask = state.CreateCompletion.Task;
                }
            }
            finally { state.Gate.Release(); }
        }
        if (opened) await EndPortal(player, state);
        bool shouldUnlock;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Unlocked && (instance.ChestOpened(x, y) || DesignatedBossDefeated(instance, player.Area, player.Layout.Id, MapModsOf(player))))
                state.Unlocked = true;
            shouldUnlock = state.Unlocked;
        }
        finally { state.Gate.Release(); }
        if (shouldUnlock)
            await GrantAndBroadcastVesselUnlocked(instance, state);
    }

    /// <summary><see cref="GameEvents.PlayerEntered"/>: spawns the shared Vaal Vessel reward chest and the
    /// player-private way back to the parent instance.</summary>
    public static async Task Entered(Player player)
    {
        if (!AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)) return;
        await EnsureVessel(player);
        if (MapRunOf(player)?.ReturnTo is not { } origin)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Vaal side area {player.Layout.Id}: no origin instance " +
                "(not entered through its entrance), no way back created");
            return;
        }
        var exit = player.Layout.Level?.Exits.FirstOrDefault(e => e.Kind == ExitKind.SideAreaReturn)?.Object;
        (int X, int Y) at = exit is { } placed ? (placed.X, placed.Y) : player.Layout.Near((player.Layout.SpawnX + 6, player.Layout.SpawnY));
        float? height = exit is { } withHeight && !float.IsNaN(withHeight.Z) ? withHeight.Z : null;
        var (resolvedType, sm) = ResolveTransitionType(exit?.Type);
        var components = AreaTransitionCatalog.ComponentsOf(resolvedType);
        var gate = new AreaTransitionObject(at.X, at.Y, origin.Area, exit?.Model, Rotation: exit?.Rotation ?? 0, Height: height, Type: resolvedType)
        {
            Kind = 3,
            Flipped = exit?.Mirrored ?? false, Scale = exit?.Scale ?? 1,
            SourceType = exit?.Type,
            Components = components,
            // A retained unmanaged return-portal Transitionable is opened at its final state; state 1 disables
            // targetable on many transition types.
            TransitionState = components?.Contains("Transitionable") == true ? (byte)2 : null,
            InteractionState = components?.Contains("InteractionAction") == true ? (byte)1 : (byte)0,
            StateMachine = sm,
        };
        await ShowGate(player, gate);
    }

    static async Task ShowGate(Player player, AreaTransitionObject gate)
    {
        uint id = player.TakeObjectId();
        player.AddAreaTransition(id, gate);
        // The normal private transition path rolls back ShownTransitions on rejected output.
        await UpdateShownTransitions(player, "Vaal side area portal");
    }

    static bool HasUnsentReturnGate(Player player)
    {
        lock (player.Connection.ShownTransitions)
            foreach (var (id, gate) in player.Layout.AreaTransitions)
                if ((gate.Kind == 3 || gate.Type == EndPortalType) && !player.Connection.ShownTransitions.Contains(id))
                    return true;
        return false;
    }

    /// <summary>A side-area unique boss or a map boss still stands: the Vaal Vessel (SideAreaChest) stays sealed until
    /// it dies (3.6.5; retail unlocks it with an in-place component update, 3.29 0x02bc comp 3).</summary>
    static bool SideBossAlive(Player player) =>
        player.Instance is not { } instance || !DesignatedBossDefeated(instance, player.Area, player.Layout.Id, MapModsOf(player));

    static bool HasPendingVesselUnlockDeliveries(InstanceState instance, VesselState state)
    {
        foreach (var member in instance.PlayersSnapshot)
        {
            if (member.Closed || member.LeavingArea || !member.Connection.PlayerSent) continue;
            if (!HardcoreProgressBlocked(member) && !ClientHasQuestFlag(member, "DefeatedBoss")) return true;
            if (!state.UnlockedDelivered.Contains(member.VitalsSessionId) && !state.UnlockInFlight.Contains(member.VitalsSessionId)) return true;
        }
        return false;
    }

    // Claim only the current viewer. If one send fails, no later session is left permanently in flight.
    static async Task GrantAndBroadcastVesselUnlocked(InstanceState instance, VesselState state)
    {
        foreach (var member in instance.PlayersSnapshot)
        {
            if (!CurrentViewer(member, instance)) continue;
            Guid session = member.VitalsSessionId;
            bool notify;
            uint vesselId;
            await state.Gate.WaitAsync();
            try
            {
                vesselId = state.Id;
                notify = !state.UnlockedDelivered.Contains(session) && state.UnlockInFlight.Add(session);
            }
            finally { state.Gate.Release(); }
            bool delivered = false;
            try
            {
                if (CurrentViewer(member, instance) && !HardcoreProgressBlocked(member)
                    && !ClientHasQuestFlag(member, "DefeatedBoss"))
                    await SetQuestFlags(member, ["DefeatedBoss"]);
                if (!notify || !CurrentViewer(member, instance) || state.Id != vesselId) continue;
                if (ResolveVesselDef() is not { } def) continue;
                int chestIndex = ComponentIndex(def.Components, "Chest");
                int interactionIndex = ComponentIndex(def.Components, "InteractionAction");
                bool openedNow = instance.ChestOpened(state.X, state.Y);
                if (openedNow)
                {
                    // An already-opened vessel must stay opened with interaction disabled for late viewers.
                    bool chestOk = chestIndex < 0 || await PrivateResult(member, () => SendWorldRecord(member, vesselId,
                        () => InstanceProtocol.ChestUpdate(vesselId, opened: true, locked: false, stage: 0, openerId: 0),
                        $"0x01bd Vaal Vessel 0x{vesselId:x} already opened (late viewer)"));
                    bool interactionOk = chestOk && (interactionIndex < 0 || await PrivateResult(member, () => SendWorldRecord(member, vesselId,
                        () => InstanceEntities.ComponentUpdate(vesselId, (byte)interactionIndex, [0]),
                        $"0x02bc Vaal Vessel 0x{vesselId:x} InteractionAction → 0 (already opened)")));
                    int transitionIndex = ComponentIndex(def.Components, "Transitionable");
                    bool transitionOk = interactionOk && (transitionIndex < 0 || await PrivateResult(member, () => SendWorldRecord(member, vesselId,
                        () => InstanceEntities.TransitionableUpdate(vesselId, (byte)transitionIndex, (byte)def.States),
                        $"0x02bc Vaal Vessel 0x{vesselId:x} Transitionable → {def.States} (already opened)")));
                    delivered = transitionOk;
                }
                else
                {
                    // In-place 0x02bc updates for Chest (no-op/synchronises the chest) and InteractionAction = 1.
                    bool chestOk = chestIndex < 0 || await PrivateResult(member, () => SendWorldRecord(member, vesselId,
                        () => InstanceEntities.ComponentUpdate(vesselId, (byte)chestIndex, [0, 0, 0]),
                        $"0x02bc Vaal Vessel 0x{vesselId:x} unlocked (side-area boss defeated)"));
                    bool interactionOk = chestOk && (interactionIndex < 0 || await PrivateResult(member, () => SendWorldRecord(member, vesselId,
                        () => InstanceEntities.ComponentUpdate(vesselId, (byte)interactionIndex, [1]),
                        $"0x02bc Vaal Vessel 0x{vesselId:x} InteractionAction → 1")));
                    delivered = interactionOk;
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                or System.Net.Sockets.SocketException or OperationCanceledException)
            {
                if (GameServer.Core.Diagnostics.ServerTrace.Packets)
                    Console.WriteLine($"[gateway] Vaal Vessel unlock for {member.Connection.Remote}: {ex.Message}");
            }
            finally
            {
                if (notify)
                {
                    await state.Gate.WaitAsync();
                    try
                    {
                        state.UnlockInFlight.Remove(session);
                        if (delivered && state.Id == vesselId) state.UnlockedDelivered.Add(session);
                    }
                    finally { state.Gate.Release(); }
                }
            }
        }
    }

    static bool CurrentViewer(Player player, InstanceState instance) =>
        ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent;

    static async Task<bool> PrivateResult(Player player, Func<Task<bool>> send)
    {
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try { return await send(); }
        finally { Program.ViewOf.Value = previous; }
    }

    public static async Task Tick(Player player)
    {
        if (!AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash) || player.Instance is not { } instance
            || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        if (HasUnsentReturnGate(player)) await UpdateShownTransitions(player, "Vaal side area portal retry");
        if (!Vessels.TryGetValue(instance, out var state) || !state.Shown)
        {
            if (state?.CreateCompletion is not null) return;
            await EnsureVessel(player);
            if (!Vessels.TryGetValue(instance, out state) || !state.Shown) return;
        }
        if (state.Unlocked)
        {
            bool hasPending;
            await state.Gate.WaitAsync();
            try { hasPending = HasPendingVesselUnlockDeliveries(instance, state); }
            finally { state.Gate.Release(); }
            if (!hasPending) return;
            await GrantAndBroadcastVesselUnlocked(instance, state);
            return;
        }
        if (SideBossAlive(player)) return;
        bool newlyUnlocked = false;
        await state.Gate.WaitAsync();
        try
        {
            if (SideBossAlive(player)) return;
            if (!state.Unlocked)
            {
                state.Unlocked = true;
                newlyUnlocked = true;
            }
        }
        finally { state.Gate.Release(); }
        if (newlyUnlocked && GameServer.Core.Diagnostics.ServerTrace.Packets)
            Console.WriteLine($"[gateway] Vaal Vessel 0x{state.Id:x} unlocked: side-area unique boss defeated");
        await GrantAndBroadcastVesselUnlocked(instance, state);
    }

    static async Task<bool> TryUseVessel(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !Vessels.TryGetValue(instance, out var state)
            || !state.Shown || state.Id != use.TargetId || ResolveVesselDef() is not { } def)
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (instance.ChestOpened(state.X, state.Y))
        {
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, current));
            return true;
        }
        if (SideBossAlive(player) && !instance.ChestOpened(state.X, state.Y))
        {
            int blocked = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, blocked));
            Console.WriteLine($"[gateway] {player.Connection.Remote} Vaal Vessel 0x{state.Id:x}: sealed until the side-area boss dies");
            return true;
        }
        int vesselSize = StationaryCollision.Chest(def.Id).Size;
        if (!TryBeginObjectWalk(player, requestedAt, state.X, state.Y, vesselSize, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, state.X, state.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: state.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        uint vesselId;
        try
        {
            await state.Gate.WaitAsync();
            try
            {
                if (!CurrentViewer(player, instance) || state.Id != use.TargetId || !PlayerActionCurrent(player, action)
                    || player.PlayerLife == 0
                    || !GameServer.Core.World.PlayerWalk.InWalkUpRange(
                        player.Walk.Position(AreaTime(player)), (state.X, state.Y), vesselSize))
                    return true;
                // Recheck the designated boss after the walk-up; a missing/unknown boss keeps the chest sealed.
                if (SideBossAlive(player)) return true;
                if (!instance.OpenChest(state.X, state.Y)) return true;
                RecordOpenedChest(player);
                vesselId = state.Id;
            }
            finally { state.Gate.Release(); }
            // Open in place (no removal/recreation or 0x01b2): retail 3.30 sends S→C 0x01bd (opened=1, locked=0, stage=0).
            // Only send in-place 0x02bc updates for components actually present on the vessel type.
            await ChestAnimations.Open(player, vesselId, locked: false);
            int interactionIndex = ComponentIndex(def.Components, "InteractionAction");
            if (interactionIndex >= 0)
                await SendWorldRecord(player, vesselId,
                    () => InstanceEntities.ComponentUpdate(vesselId, (byte)interactionIndex, [0]),
                    $"0x02bc Vaal Vessel 0x{vesselId:x} InteractionAction → 0 (opened)");
            int transitionableIndex = ComponentIndex(def.Components, "Transitionable");
            if (transitionableIndex >= 0)
                await SendWorldRecord(player, vesselId,
                    () => InstanceEntities.TransitionableUpdate(vesselId, (byte)transitionableIndex, (byte)def.States),
                    $"0x02bc Vaal Vessel 0x{vesselId:x} Transitionable → {def.States} (opened)");
            await DropVesselLoot(player, state, def);
            foreach (var member in instance.PlayersExcept(player.Id).Prepend(player))
                if (member.Instance == instance) await EndPortal(member, state);
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    static int ComponentIndex(IReadOnlyList<string> components, string name)
    {
        for (int i = 0; i < components.Count; i++)
            if (string.Equals(components[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    static void RegisterVesselBlocker(Player player, uint id, int x, int y, VesselDef def)
    {
        StationaryCollision.Chest(def.Id).Place(player, id, x, y,
            actorOrChest: def.Components.Contains("Actor") || def.Components.Contains("Chest"));
    }

    static async Task DropVesselLoot(Player player, VesselState vessel, VesselDef def)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        int level = Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        int charLevel = player.Pools.Level;
        string areaId = player.Layout.Id;
        var rng = AreaRng(player);
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var scale = ContainerLoot.Of(player, areaLevel: level, at: (vessel.X, vessel.Y));
        var chestContext = DropContext.Container(areaId: areaId, leagueId: league.Id, hardMode: league.HardMode);

        var allDrops = new List<ItemDrops.Drop>();

        // 1. Vaal Skill Gem (excluding Breach-only Vaal Breach) and/or a Sacrifice or Mortal fragment.
        var vaalGems = catalog.All
            .Where(t => t.Supported && t.Id.StartsWith(VaalGemPrefix, StringComparison.Ordinal)
                && !string.Equals(t.Id, VaalBreachGemId, StringComparison.Ordinal)
                && t.DropLevel <= level)
            .ToArray();
        var fragments = new List<ItemCatalog.BaseType>();
        var mods = MapModsOf(player);
        bool mortal = mods?.Get(Stat.MapVaalVesselGivesMortalFragment) > 0;
        if (mortal)
        {
            for (int i = 1; i <= 4; i++)
                if (catalog.Find($"Metadata/Items/MapFragments/CurrencyVaalFragment2_{i}") is { Supported: true } frag)
                    fragments.Add(frag);
        }
        else if (level >= 36)
        {
            foreach (string fid in SacrificeLowFragments)
                if (catalog.Find(fid) is { Supported: true } frag) fragments.Add(frag);
            if (level >= 60 && catalog.Find(SacrificeMidnightFragment) is { Supported: true } midnight)
                fragments.Add(midnight);
        }
        bool dropGem, dropFrag;
        if (fragments.Count == 0) { dropGem = true; dropFrag = false; }
        else if (level >= 68 || mortal) { dropGem = true; dropFrag = true; }
        else
        {
            int pick = rng.Next(4);
            dropGem = pick is 0 or 1 or 3;
            dropFrag = pick is 2 or 3;
        }
        if (dropGem && vaalGems.Length > 0)
        {
            var gemType = vaalGems[rng.Next(vaalGems.Length)];
            var gem = ItemCatalog.Create(gemType) with { ItemLevel = (byte)level, Corrupted = true };
            allDrops.Add(new(gem, gemType));
        }
        if (dropFrag && fragments.Count > 0)
        {
            var fragType = fragments[rng.Next(fragments.Count)];
            var frag = ItemCatalog.Create(fragType) with { ItemLevel = (byte)level };
            allDrops.Add(new(frag, fragType));
        }

        // Guaranteed rewards join the whole vessel before its duplication roll.
        if (mods != null)
            AddVesselRewards(allDrops, mods, catalog, RollsFor(player), drops, UniquesFor(player), level, rng);

        // 2. Corrupted rare equipment + area loot.
        double chestQty = Math.Max(1.0, scale.Quantity()) * Math.Max(0, league.Rules.ItemDropMultiplier);
        double chestRar = Math.Max(0, league.Rules.EquipmentRarityMultiplier);
        var corruptedItems = new List<ItemDrops.Drop>();
        int rolls = rng.Next(2, 5);
        for (int i = 0; i < rolls; i++)
            corruptedItems.AddRange(drops.Roll(level, MonsterRarity.Rare, rng,
                increasedRarity: scale.IncreasedRarity() + 100, quantityMultiplier: chestQty,
                rarityMultiplier: chestRar, mapTier: 0, mods: MapModsOf(player), areaId: areaId,
                scarabQuantity: 1, characterLevel: charLevel, areaLevel: level, weights: null,
                context: chestContext, equipmentLevelBonus: 0, categoryMultipliers: scale.Categories));
        if (corruptedItems.Count > 0)
        {
            CorruptDrops(player, corruptedItems, 100, rng);
            allDrops.AddRange(corruptedItems);
        }
        if (drops.Gold(level, MonsterRarity.Rare, rng,
            multiplier: league.Rules.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier,
            increasedRarity: scale.IncreasedRarity(), quantityFactor: scale.GoldQuantity) is { } gold)
            allDrops.Add(gold);

        GameEvents.RunChestDrops(player, "vaal_vessel", def.Id, allDrops);
        if (allDrops.Count == 0) return;
        DuplicateVesselRewards(mods, allDrops, rng);
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>();
        foreach (var drop in ItemDrops.Stacked(allDrops))
        {
            var at = player.Layout.Near((vessel.X + rng.Next(-4, 5), vessel.Y + rng.Next(-4, 5)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            if (id == 0) continue;
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name;
            placed.Add((id, ground, $"Vaal Vessel drops {name}"));
        }
        if (placed.Count > 0)
            await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds,
                ChestAnimations.ChestFountainIntervalSeconds);
    }

    static void DuplicateVesselRewards(MapMods? mods, List<ItemDrops.Drop> drops, Random rng)
    {
        int chance = mods?.Get(Stat.MapVaalSideAreaVaalVesselPctChanceToDuplicateRewards) ?? 0;
        if (chance > 0 && rng.Next(100) < chance) drops.AddRange(drops);
    }

    internal static MonsterModEffects MonsterEffects(MonsterModEffects effects, MapMods mods, bool boss)
    {
        effects = effects.Plus(Stat.UpgradedVaalSideAreaMonsterDamagePlusPctFinal,
            mods.Get(Stat.MapUpgradedVaalSideAreaMonsterDamagePlusPctFinal));
        if (!boss) return effects;
        // A side area has no Atlas map tier. Apply its own Overlord's or unique boss stats here.
        effects = effects.Combine(MapBossEffects(mods));
        return effects.Plus(Stat.VaalSideAreaBossMaximumLifePlusPctFinal, mods.Get(Stat.MapVaalSideAreaBossMaximumLifePlusPctFinal))
            .Plus(Stat.VaalSideAreaBossDamagePlusPctFinal, mods.Get(Stat.MapVaalSideAreaBossDamagePlusPctFinal));
    }

    /// <summary><see cref="GameEvents.ObjectUse"/>: Vaal Vessel opening, entrance of a rolled side area (type 2), and
    /// the way back (type 3). False for every other object and for the Abyssal Depths' own type 2/3 gates.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)
            && await TryUseVessel(player, use, requestedAt))
            return true;

        var gate = player.Layout.AreaTransitions.FirstOrDefault(t => t.Id == use.TargetId).Transition;
        if (gate is null || gate.Kind is not (2 or 3)) return false;
        bool inSideArea = AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash);
        // Only an Endless Nightmare end portal can lead directly between two side areas.
        if (gate.Kind == 2 ? !Entrance(gate) || inSideArea != IsChain(gate) : !inSideArea) return false;
        MapDevice.Origin? origin = gate.Kind == 3 ? MapRunOf(player)?.ReturnTo : null;
        // A way back whose origin is absent is the generic exit's to take.
        if (gate.Kind == 3 && origin is null) return false;
        // The client walks to the gate first; follow it and act once the player is there (a move meanwhile cancels).
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, gate.GridX, gate.GridY, 3, out var walk)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (!PlayerActionCurrent(player, walk.Action)) return true;
        if (!GameServer.Core.World.PlayerWalk.InWalkUpRange(walk.Stop, (gate.GridX, gate.GridY), 3))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Vaal side area gate 0x{use.TargetId:x} out of reach from ({walk.Stop.X}, {walk.Stop.Y})");
            return true;
        }
        if (origin is { } back)
        {
            bool gone = back.Instance != 0 && await AreaInstances.Gone(player, back.Area, back.Instance);
            if (!PlayerActionCurrent(player, walk.Action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            PendingTransfer transfer;
            if (!gone)
                transfer = new PendingTransfer(back.Area, back.Instance, false, ArriveAt: (back.X, back.Y));
            else if (MapDevices.IsMapArea(back.Area))
                transfer = ExpiredMapFallbackTransfer(player);
            else
                transfer = new PendingTransfer(back.Area, 0, false, AtSpawn: true);
            await ChangeArea(player, transfer, "Vaal side area return");
            return true;
        }
        // In: share one side-area instance per parent-instance entrance so co-op party members enter together.
        // Scale campaign Vaal side areas to min(68, parentLevel + 1) and map Vaal side areas to the map's level,
        // attaching 1-2 corrupted Domain-5 mods.
        var parentInstance = player.Instance;
        var entranceKey = (gate.GridX, gate.GridY);
        var entranceState = parentInstance is not null ? Entrances.GetOrCreateValue(parentInstance) : null;
        while (true)
        {
            if (!PlayerActionCurrent(player, walk.Action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            if (entranceState is not null && entranceState.InFlight.TryGetValue(entranceKey, out var pending))
            {
                await pending.Task;
                continue;
            }
            ulong sharedInstance = 0;
            if (entranceState is not null && parentInstance is not null)
            {
                if (!entranceState.Instances.TryGetValue(entranceKey, out sharedInstance)
                    && parentInstance.ContentState.TryGetValue(EntranceSaveKey(gate.GridX, gate.GridY), out var rawId)
                    && ulong.TryParse(rawId, out var savedId))
                    sharedInstance = savedId;
                if (sharedInstance != 0)
                {
                    if (await AreaInstances.Gone(player, gate.DestinationHash16, sharedInstance))
                    {
                        // Expiry must not refresh a chanced area's boss and vessel, or reopen it for currency.
                        if (MapRunOf(player) != null)
                        {
                            await PlayerOf(player).Tell("This Vaal side area has expired.");
                            return true;
                        }
                        entranceState.Instances.TryRemove(new KeyValuePair<(int X, int Y), ulong>(entranceKey, sharedInstance));
                        parentInstance.ContentState.TryRemove(new KeyValuePair<string, string>(EntranceSaveKey(gate.GridX, gate.GridY), sharedInstance.ToString()));
                        sharedInstance = 0;
                    }
                    if (!PlayerActionCurrent(player, walk.Action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                        return true;
                }
            }
            if (sharedInstance != 0)
            {
                await ChangeArea(player, new PendingTransfer(gate.DestinationHash16, sharedInstance, New: false, AtSpawn: true),
                    "Vaal side area entrance (shared)");
                return true;
            }
            TaskCompletionSource<ulong>? created = null;
            if (entranceState is not null)
            {
                created = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!entranceState.InFlight.TryAdd(entranceKey, created))
                    continue;
            }
            void CompleteInFlight(ulong instanceId)
            {
                if (entranceState is null || created is null) return;
                entranceState.InFlight.TryRemove(new KeyValuePair<(int X, int Y), TaskCompletionSource<ulong>>(entranceKey, created));
                created.TrySetResult(instanceId);
            }
            bool handedToTransfer = false;
            try
            {
                if (entranceState is not null && entranceState.Instances.TryGetValue(entranceKey, out ulong raced) && raced != 0)
                {
                    CompleteInFlight(raced);
                    await ChangeArea(player, new PendingTransfer(gate.DestinationHash16, raced, New: false, AtSpawn: true),
                        "Vaal side area entrance (shared)");
                    return true;
                }
                int level = SideLevel(player);
                string sideId = AreaTransitionCatalog.IdOf(gate.DestinationHash16) ?? "";
                var area = new MapDevice.MapArea(gate.DestinationHash16, sideId, AreaTransitionCatalog.NameOf(gate.DestinationHash16) ?? sideId, 0)
                { Level = level };
                var mods = Compose(ItemsFor(player).Mods, MapModsOf(player), GateRoll(player, gate, level));
                var run = new MapDevice.Run(MapOwnerOf(player) ?? CharacterName(player), area, mods,
                    ReturnTo: IsChain(gate) ? MapRunOf(player)?.ReturnTo
                        : new(player.Layout.Hash, player.InstanceNumber, gate.GridX, gate.GridY)) { Atlas = false };
                var transfer = new PendingTransfer(area.Hash16, 0, New: true, AtSpawn: true)
                {
                    Map = run,
                    Done = response =>
                    {
                        ulong inst = response.Ok ? response.Instance : 0;
                        if (inst != 0 && entranceState is not null && parentInstance is not null)
                        {
                            entranceState.Instances[entranceKey] = inst;
                            parentInstance.ContentState[EntranceSaveKey(gate.GridX, gate.GridY)] = inst.ToString();
                        }
                        CompleteInFlight(inst);
                    },
                };
                if (created is not null)
                    _ = player.Connection.Ended.Task.ContinueWith(_ => CompleteInFlight(0), TaskScheduler.Default);
                handedToTransfer = true;
                await ChangeArea(player, transfer, "Vaal side area entrance");
                return true;
            }
            catch
            {
                CompleteInFlight(0);
                throw;
            }
            finally
            {
                if (!handedToTransfer) CompleteInFlight(0);
            }
        }
    }
}
