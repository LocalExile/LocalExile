using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Breach;

/// <summary>
/// Monastery of the Keepers (<c>WorldAreas#1923 ChayulaLeague</c>) interactive hub objects, hideout Wombgift Locker
/// station (<c>GraftLocker_Hideout</c>), Ailith (<c>ChayulaFarmerHub</c>/<c>ChayulaFarmerHideout</c>) &amp; The Dreamer
/// (<c>Chayula</c>) dialogue/quest handlers, and the three Brequel quests (<c>ChayulaTutorial</c>,
/// <c>ChayulaFindingBodyParts</c> with <c>BodyPart1..10</c>, and <c>ChayulaJuicingTheTree</c>).
/// </summary>
public static class BreachHub
{
    /// <summary>Monastery of the Keepers (<c>WorldAreas#1923</c>, HASH16 <c>0xcb44</c>).</summary>
    public const string HubAreaId = WaypointCatalog.ChayulaHub;

    public const string TreeTreeType = "Metadata/MiscellaneousObjects/Brequel/TreeTree";
    public const string HubBackDoorBlockerType = "Metadata/MiscellaneousObjects/Brequel/HubBackDoorBlocker";

    /// <summary>Owner token recorded in <c>Player.ModuleWindow</c> while the Genesis Tree window is open.</summary>
    public const string TreeWindow = "breach-tree";

    /// <summary>S→C <c>0x7b</c> OpenUi kind for <c>brequel_skill_tree_window</c> (<c>0x62</c> = 98, args 0,0,0,0).</summary>
    public const byte TreeUiKind = 0x62;

    // NPCs.dat rows for Chayula/Ailith NPCs.
    public const int NpcAilithWildMonster = 771;
    public const int NpcAilithWild = 772;
    public const int NpcAilithFirstEncounter = 773;
    public const int NpcAilithHub = 774;
    public const int NpcAilithHideout = 775;
    public const int NpcAilithWalk = 776;
    public const int NpcDreamer = 779;
    public const int NpcWordOfDreamer = 785;

    // QuestFlags names (client.db QuestFlags rows 3323..3355).
    public const string QfInChayulaLeagueArea = "IsChayulaLeagueArea";
    public const string QfNpcSeen = "ChayulaNPCSeen";
    public const string QfBarrierBurned = "ChayulaNPCBarrierBurned";
    public const string QfPowerGiven = "ChayulaNPCIntroductionPowerGiven";
    public const string QfIntroAboutBarrierSeen = "ChayulaNPCIntroductionAboutBarrierSeen";
    public const string QfIntroSeen = "ChayulaNPCIntroductionSeen";
    public const string QfPowerGrantedSeen = "ChayulaNPCIntroductionPowerGrantedSeen";
    public const string QfGraftWildHeard = "ChayulaGraftWildHeard";
    public const string QfCoastAfterFlameSeen = "Ailith_CoastAfterFlameSeen";
    public const string QfTutorialHiveSpotted = "ChayulaTutorialHiveSpotted";
    public const string QfTutorialHiveCentreSpotted = "ChayulaTutorialHiveCentreSpotted";
    public const string QfTutorialFruitDropped = "ChayulaTutorialFruitDropped";
    public const string QfTutorialAilithCalledIn = "ChayulaTutorialAilithCalledIn";
    public const string QfTutorialFortFailed = "ChayulaTutorialFortFailed";
    public static readonly string[] QfHaveBodyPart =
    [
        "HaveChayulaBodyPart1", "HaveChayulaBodyPart2", "HaveChayulaBodyPart3", "HaveChayulaBodyPart4", "HaveChayulaBodyPart5",
        "HaveChayulaBodyPart6", "HaveChayulaBodyPart7", "HaveChayulaBodyPart8", "HaveChayulaBodyPart9", "HaveChayulaBodyPart10",
    ];

    // Binary-verified LeagueQuestFlags ids (3.29.3c client table at 0x142fcb398).
    public const int LqfGraftLockerUnlocked = 533;         // ChayulaGraftLockerUnlocked (unlocks GraftLocker & GraftLocker_Hideout)
    public const int LqfMonasteryFirstTreeOpen = 535;      // AilithMonasteryFirstTreeOpen
    public const int LqfLeagueAreaUnlocked = 636;          // ChayulaLeagueAreaUnlocked (World panel pin)
    public const int LqfBackroomTreeSeen = 638;            // ChayulaBackroomTreeSeen
    public const int LqfTutorialEncounterComplete = 694;   // ChayulaCompletedTutorialEncounter
    public const int LqfTutorialCompleted = 1586;          // ChayulaNPCTutorialCompleted
    public const int LqfTreeJuicedTurnedInFirst = 1587;    // ChayulaTreeJuicedTurnedIn1..7 (1587..1593)
    public const int LqfTreeJuicedFirst = 1594;            // ChayulaTreeJuiced1..7 (1594..1600)
    public const int LqfTurnInBodyPartFirst = 1601;        // TurnInChayulaBodyPart1..10 (1601..1610)
    public const int LqfTurnInBodyPart9 = 1609;            // Opens HubBackDoorBlocker & TreeTree door_open=1
    public const int LqfTotalBodyPartsFirst = 1611;        // ChayulaTotalBodyPartsTurnedIn1..10 (1611..1620)
    public const int LqfFirstFruitGrown = 1622;            // ChayulaFirstFruitGrown
    public const int LqfEshAndTulDefeated = 1642;          // ChayulaEshAndTulDefeated
    public const int LqfSkyHiveCompleted = 1643;           // ChayulaSkyHiveCompleted

    /// <summary>BaseItemTypes Ids for the 10 Hiveborn Body Part quest items (rows 1629..1638).</summary>
    public static readonly string[] BodyPartItemIds =
    [
        "Metadata/Items/QuestItems/Chayula/BodyPart1",  // Horned Skull
        "Metadata/Items/QuestItems/Chayula/BodyPart2",  // Clasped Skull
        "Metadata/Items/QuestItems/Chayula/BodyPart3",  // Handmouth
        "Metadata/Items/QuestItems/Chayula/BodyPart4",  // Claw Bramble
        "Metadata/Items/QuestItems/Chayula/BodyPart5",  // Severed Limb
        "Metadata/Items/QuestItems/Chayula/BodyPart6",  // Strange Limb
        "Metadata/Items/QuestItems/Chayula/BodyPart7",  // Foul Hand
        "Metadata/Items/QuestItems/Chayula/BodyPart8",  // The Head of Vruun
        "Metadata/Items/QuestItems/Chayula/BodyPart9",  // Breachlord Limbs
        "Metadata/Items/QuestItems/Chayula/BodyPart10", // Spiked Limb
    ];

    static readonly uint[] BodyPartHashes = [.. BodyPartItemIds.Select(InstanceEntities.ObjectTypeHash)];

    static readonly string[] FruitGrownFunctions = ["FruitGrown1", "FruitGrown2", "FruitGrown3", "FruitGrown4", "FruitGrown5"];
    // Exact hub.arm coordinates (Metadata/Terrain/Leagues/Breach/Hub/Rooms/hub.arm, rotation I).
    static readonly (int X, int Y, float Rot, float Z, string Model) TreePlacement =
        (402, 221, -1.309f, -250f, "Metadata/Terrain/Leagues/Breach/Doodads/BreachHandTreeBase.ao");
    static readonly (int X, int Y, float Rot, float Z, string Model) LockerPlacement =
        (345, 257, 0.508459f, -246f, "Metadata/Terrain/Leagues/Breach/Doodads/BreachLocker.ao");
    static readonly (int X, int Y)[] BackDoorBlockerCells =
        [(384, 279), (388, 279), (392, 279), (396, 279), (400, 279), (404, 279)];

    static readonly byte[] QuestScanRows =
    [
        PlayerInventories.MainInventory,
        PlayerInventories.ExpandedInventory,
        PlayerInventories.Cursor,
    ];

    sealed class HubAreaState
    {
        public uint TreeId;
        public (int X, int Y) TreeAt;
        public int TreeReach;
        public uint LockerId;
        public (int X, int Y) LockerAt;
        public int LockerReach;
        public volatile (uint Id, int X, int Y)[]? BackDoorBlockers;
    }

    sealed class HubState
    {
        public uint TreeId;
        public (int X, int Y) TreeAt;
        public int TreeReach;
        public uint LockerId;
        public (int X, int Y) LockerAt;
        public int LockerReach;
        public bool LockerOpen;
        public bool IsHideoutLocker;
        public readonly List<uint> BackDoorBlockerIds = [];
    }

    sealed class HideoutState { public uint LockerId; }
    sealed class PortalState { public uint Id; public (int X, int Y) At; }
    sealed class CoastIntroState
    {
        public readonly Lock Gate = new();
        public readonly Dictionary<uint, uint> NpcByPlayer = [];
        public (int X, int Y) NpcAt;
        public (int X, int Y) BarrierAt;
        public readonly List<(uint Id, int X, int Y, float Rotation, float? Z, string? Model)> Blockers = [];
        public readonly HashSet<uint> BlockerSentTo = [];
        public bool BlockersInitialized;
    }

    static readonly ConditionalWeakTable<GameArea, HubAreaState> HubAreas = new();
    static readonly ConditionalWeakTable<Player, HubState> States = new();
    static readonly ConditionalWeakTable<GameArea, HideoutState> HideoutLockers = new();
    static readonly ConditionalWeakTable<InstanceState, PortalState> MonasteryPortals = new();
    static readonly ConditionalWeakTable<GameArea, CoastIntroState> CoastIntros = new();
    static readonly ConditionalWeakTable<Player, SemaphoreSlim> CoastNpcGates = new();

    static StateMachineData? TreeStates, LockerStates, HideoutLockerStates, MudFlatsBlockerStates;

    /// <summary>Registers a <c>MonasteryPortal</c> spawned after a completed Breach Hive so clicking it enters
    /// <c>ChayulaLeague</c>.</summary>
    public static void RegisterMonasteryPortal(InstanceState instance, uint id, (int X, int Y) at) =>
        MonasteryPortals.AddOrUpdate(instance, new PortalState { Id = id, At = at });

    static PortalState? ResolveMonasteryPortal(InstanceState instance)
    {
        if (MonasteryPortals.TryGetValue(instance, out var portal))
            return portal.Id != 0 ? portal : null;
        if (!instance.ContentState.TryGetValue("Breach.Hive", out var json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("MonasteryPortalId", out var idEl) && idEl.TryGetUInt32(out uint id) && id != 0)
            {
                int x = root.TryGetProperty("MonasteryPortalX", out var xEl) && xEl.TryGetInt32(out int px) ? px : 0;
                int y = root.TryGetProperty("MonasteryPortalY", out var yEl) && yEl.TryGetInt32(out int py) ? py : 0;
                var restored = new PortalState { Id = id, At = (x, y) };
                MonasteryPortals.AddOrUpdate(instance, restored);
                return restored;
            }
        }
        catch (JsonException) { }
        // Cache sentinel so unrelated clicks don't re-parse JSON; RegisterMonasteryPortal overwrites it on completion.
        MonasteryPortals.AddOrUpdate(instance, new PortalState());
        return null;
    }

    /// <summary><c>GameHooks.AreaStatsComposed</c>: injects <see cref="Stat.MapFirstBrequelEncounter"/> in Act 6
    /// Mud Flats (<c>2_6_4</c>) until <c>ChayulaCompletedTutorialEncounter</c> (<c>LQF 694</c>) is set so
    /// <c>ExtraTerrainFeatures</c> guarantees the first Established Hive.</summary>
    public static void PlanTerrainStats(AreaStatsRequest request, Dictionary<uint, int> stats)
    {
        if (request.Map is not null || stats.ContainsKey(Stat.MapFirstBrequelEncounter)) return;
        string? area = AreaTransitionCatalog.IdOf(request.Area);
        if (area != "2_6_4") return;
        bool completed;
        try
        {
            var online = InGame.Keys.FirstOrDefault(p => !p.Closed
                && string.Equals(CharacterName(p), request.Character, StringComparison.OrdinalIgnoreCase));
            completed = online is not null
                ? online.Character.HasLeagueQuestFlag(LqfTutorialEncounterComplete)
                : CharacterSaves.AccountOf(request.Character) is { } account
                    && AccountStash.For(AccountStash.Key(account, request.League), request.HardMode ? HardModeItems : Items)
                        .LeagueQuestFlags.Contains(LqfTutorialEncounterComplete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            completed = true;
        }
        if (!completed) stats[Stat.MapFirstBrequelEncounter] = 1;
    }

    /// <summary>Loads StateMachine metadata for <c>TreeTree</c>, <c>GraftLocker</c>, <c>GraftLocker_Hideout</c>, and
    /// <c>MudFlatsBlocker</c>.</summary>
    public static void LoadGameData()
    {
        TreeStates = LoadStateMachine(TreeTreeType);
        LockerStates = LoadStateMachine(BreachLocker.GraftLockerType);
        HideoutLockerStates = LoadStateMachine(BreachLocker.HideoutLockerType);
        MudFlatsBlockerStates = LoadStateMachine(BreachTables.MudFlatsBlockerType);
    }

    /// <summary>Clears cached weak-table state on hot-reload.</summary>
    public static void Clear()
    {
        HubAreas.Clear();
        States.Clear();
        HideoutLockers.Clear();
        MonasteryPortals.Clear();
        CoastIntros.Clear();
        CoastNpcGates.Clear();
    }

    static StateMachineData? LoadStateMachine(string type) =>
        ClientTables.TableOrNull("object_types") is { Count: > 0 } types && types.First("type", type) is { } row
            ? ObjectTypes.StateMachine(row, ObjectTypes.SharedStates()) : null;

    /// <summary><c>GameEvents.NpcUsesLeagueFlags</c>: opts Chayula/Ailith NPCs into automatic league-flag
    /// <c>NPCTalk</c> filtering and <c>LeagueFlagsSet</c> application.</summary>
    public static bool UsesLeagueFlags(Player player, NpcCatalog.Npc npc) =>
        npc.Row is (>= NpcAilithWildMonster and <= NpcAilithWalk) or NpcDreamer or NpcWordOfDreamer;

    static bool HasLeagueFlag(Player player, int flag)
    {
        lock (player.Character.LeagueQuestFlags)
            return player.Character.LeagueQuestFlags.Contains(flag);
    }

    /// <summary>Spawns <c>GraftLocker_Hideout</c> on <c>GameEvents.HideoutReady</c> once unlocked (<c>LQF 533</c> or <c>636</c>).</summary>
    public static async Task OnHideoutReadyAsync(IModuleContext module, Player player)
    {
        bool unlocked;
        lock (player.Character.LeagueQuestFlags)
            unlocked = player.Character.LeagueQuestFlags.Contains(LqfGraftLockerUnlocked)
                || player.Character.LeagueQuestFlags.Contains(LqfLeagueAreaUnlocked);
        if (!unlocked)
            return;

        if (await WorldOf(PlayerOf(player)).SpawnHideoutStation(
                HideoutSlot.Small2, BreachLocker.HideoutLockerType, "breach-locker", "Wombgift Locker") is { } lockerId)
        {
            HideoutLockers.GetOrCreateValue(player.Area).LockerId = lockerId;
            module.Log($"{PlayerOf(player).Character}: spawned hideout Wombgift Locker 0x{lockerId:x}");
        }
    }

    public static async Task VisitMonasteryAsync(Player player, string why)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        if (!HasLeagueFlag(player, LqfLeagueAreaUnlocked))
        {
            Console.WriteLine($"[breach] {PlayerOf(player).Character}: Monastery locked ({why}; requires LQF {LqfLeagueAreaUnlocked})");
            return;
        }
        if (AreaTransitionCatalog.HashOf(HubAreaId) is { } monastery && player.Layout.Hash != monastery)
            await ChangeArea(player, new PendingTransfer(monastery, 0, false, AtSpawn: true)
            {
                TransitionType = InstanceTransfer.TransitionWaypoint,
            }, why);
    }

    /// <summary>Unlocks the Monastery of the Keepers and Hideout Wombgift Locker on Breach/Hive completion.</summary>
    public static async Task UnlockMonasteryForAsync(Player player)
    {
        var missing = new List<int>();
        lock (player.Character.LeagueQuestFlags)
        {
            if (!player.Character.LeagueQuestFlags.Contains(LqfLeagueAreaUnlocked))
                missing.Add(LqfLeagueAreaUnlocked);
            if (!player.Character.LeagueQuestFlags.Contains(LqfGraftLockerUnlocked))
                missing.Add(LqfGraftLockerUnlocked);
        }
        if (missing.Count > 0)
            await SetLeagueQuestFlags(player, missing);
    }

    static uint? HideoutLockerOf(Player player)
    {
        if (HideoutLockers.TryGetValue(player.Area, out var state) && state.LockerId != 0)
            return state.LockerId;
        foreach (var (id, entry) in player.HideoutEditor.All())
        {
            if (entry.Key == "breach-locker")
            {
                HideoutLockers.GetOrCreateValue(player.Area).LockerId = id;
                return id;
            }
        }
        return null;
    }

    static readonly string[] HubAreaFlag = [QfInChayulaLeagueArea];
    static readonly string[] EmptyAreaFlags = [];

    /// <summary><c>GameEvents.AreaQuestFlags</c>: grants <c>IsChayulaLeagueArea</c> transiently while in the Monastery
    /// without mutating saved character quest flags (zero allocation on combat hot paths).</summary>
    public static IReadOnlyList<string> AreaQuestFlags(Player player) =>
        player.Layout.Id == HubAreaId ? HubAreaFlag : EmptyAreaFlags;

    /// <summary>Called on <c>GameEvents.PlayerEntered</c>: syncs Hiveblood, body-part quest flags, Genesis Tree
    /// state, and spawns the Monastery's interactive objects when in <c>ChayulaLeague</c>.</summary>
    public static async Task OnPlayerEnteredAsync(IModuleContext module, Player player)
    {
        await SyncBodyPartQuestFlagsAsync(player);
        await BreachHiveblood.SyncFruitQuestFlagsAsync(player);
        await BreachHiveblood.SyncAsync(player, "area entered");

        if (PlayerOf(player).AreaId == BreachEncounter.CoastAreaId)
        {
            await EnsureCoastIntroAsync(module, player);
            return;
        }

        if (PlayerOf(player).AreaId != HubAreaId) return;

        bool backDoorOpen;
        lock (player.Character.LeagueQuestFlags)
            backDoorOpen = player.Character.LeagueQuestFlags.Contains(LqfTurnInBodyPart9);

        var areaState = HubAreas.GetOrCreateValue(player.Area);

        // Spawn Monastery world objects once per GameArea instance so re-entering the same area does not duplicate them.
        if (areaState.TreeId == 0 && areaState.LockerId == 0)
        {
            var roomObjects = player.Layout.Level?.RoomObjects ?? [];

            // 1. Genesis Tree (TreeTree) at (402, 221).
            var treeObj = roomObjects.FirstOrDefault(o => o.Type == TreeTreeType);
            var (tx, ty, trot, tz, tmodel) = treeObj is not null
                ? (treeObj.X, treeObj.Y, treeObj.Rotation, treeObj.Z, treeObj.Model)
                : TreePlacement;
            if (await SpawnObjectAsync(module, player, TreeTreeType, tx, ty, trot, tz, tmodel, TreeStates, "door_open", backDoorOpen ? 1 : 0) is { } tree)
                (areaState.TreeId, areaState.TreeAt, areaState.TreeReach) = (tree.Id, (tx, ty), tree.Reach);

            // 2. Wombgift Locker (GraftLocker) at (345, 257).
            var lockerObj = roomObjects.FirstOrDefault(o => o.Type == BreachLocker.GraftLockerType);
            var (lx, ly, lrot, lz, lmodel) = lockerObj is not null
                ? (lockerObj.X, lockerObj.Y, lockerObj.Rotation, lockerObj.Z, lockerObj.Model)
                : LockerPlacement;
            if (await SpawnObjectAsync(module, player, BreachLocker.GraftLockerType, lx, ly, lrot, lz, lmodel, LockerStates, "open", 0) is { } locker)
                (areaState.LockerId, areaState.LockerAt, areaState.LockerReach) = (locker.Id, (lx, ly), locker.Reach);
        }

        // 3. HubBackDoorBlocker (6 cells along y=279): client instantiates no_serialise=true from hub.arm and unblocks
        //    with TurnInChayulaBodyPart9 (LQF 1609); initialize cell IDs once per area synchronously so every co-op
        //    player gets their own per-player blockers matching their own LQF 1609 state.
        var backDoorBlockers = areaState.BackDoorBlockers;
        if (backDoorBlockers is null)
        {
            lock (areaState)
            {
                backDoorBlockers = areaState.BackDoorBlockers;
                if (backDoorBlockers is null)
                {
                    var roomObjects = player.Layout.Level?.RoomObjects ?? [];
                    var blockerCells = roomObjects.Where(o => o.Type == HubBackDoorBlockerType).Select(o => (o.X, o.Y)).ToArray();
                    if (blockerCells.Length == 0) blockerCells = BackDoorBlockerCells;
                    backDoorBlockers = [.. blockerCells.Select(c => (player.TakeObjectId(), c.X, c.Y))];
                    areaState.BackDoorBlockers = backDoorBlockers;
                }
            }
        }

        var state = States.GetOrCreateValue(player);
        state.TreeId = areaState.TreeId;
        state.TreeAt = areaState.TreeAt;
        state.TreeReach = areaState.TreeReach;
        state.LockerId = areaState.LockerId;
        state.LockerAt = areaState.LockerAt;
        state.LockerReach = areaState.LockerReach;
        state.LockerOpen = false;
        state.IsHideoutLocker = false;
        state.BackDoorBlockerIds.Clear();
        if (!backDoorOpen)
        {
            foreach (var (bid, bx, by) in backDoorBlockers)
            {
                player.SetObjectBlocker(bid, bx, by, 5, false, collisionRadius: null,
                    blocks: () => !player.Character.HasLeagueQuestFlag(LqfTurnInBodyPart9), phased: false);
                state.BackDoorBlockerIds.Add(bid);
            }
        }
        else
        {
            foreach (var (bid, _, _) in backDoorBlockers)
                player.RemoveBlocker(bid);
        }

        await BreachGenesisTree.SyncStateAsync(player, "entered Monastery");
    }

    static async Task EnsureCoastIntroAsync(IModuleContext module, Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var areaState = CoastIntros.GetOrCreateValue(player.Area);
        var roomObjects = player.Layout.Level?.RoomObjects ?? [];
        var npcLocator = roomObjects.FirstOrDefault(o => o.Type == BreachTables.ChayulaFarmerFirstEncounterType);
        if (npcLocator is null) return;

        // Spawn ChayulaFarmerWildFirstEncounter (NPC #773) privately per player (co-op & re-entry safe, serialized per player).
        var npcGate = CoastNpcGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await npcGate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
            uint existingNpcId;
            lock (areaState.Gate) areaState.NpcByPlayer.TryGetValue(player.Id, out existingNpcId);
            bool haveNpc = existingNpcId != 0;
            if (haveNpc)
                lock (player.Npcs) haveNpc = player.Npcs.ContainsKey(existingNpcId);
            if (!haveNpc && Npcs.Find(BreachTables.ChayulaFarmerFirstEncounterType) is { Supported: true } baseNpc)
            {
                var npc = baseNpc.StateMachine is { } sm ? baseNpc with { StateMachine = sm.Set("emerge", 1) } : baseNpc;
                uint id = await SpawnNpc(player, npc, npcLocator.X, npcLocator.Y, npcLocator.Rotation);
                if (id != 0)
                {
                    lock (areaState.Gate)
                    {
                        areaState.NpcByPlayer[player.Id] = id;
                        areaState.NpcAt = (npcLocator.X, npcLocator.Y);
                    }
                    module.Log($"{PlayerOf(player).Character}: spawned Coast Ailith 0x{id:x} at ({npcLocator.X}, {npcLocator.Y})");
                }
            }
        }
        finally { npcGate.Release(); }

        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;

        // MudFlatsBlocker has server_only = true: allocate shared locator IDs once per area under lock, then send 0x02bb
        // privately (Program.ViewOf scoped to player) to every co-op / re-entering player without ChayulaNPCBarrierBurned
        // so no invisible wall occurs and burned/late-joining peers never receive a shared blocker.
        (uint Id, int X, int Y, float Rotation, float? Z, string? Model)[] blockers;
        bool needSendCreate = false;
        bool barrierBurned = player.Character.HasQuestFlag(QfBarrierBurned);
        lock (areaState.Gate)
        {
            if (!areaState.BlockersInitialized)
            {
                var blockerLocators = roomObjects.Where(o => o.Type == BreachTables.MudFlatsBlockerType).ToArray();
                if (blockerLocators.Length > 0 && areaState.BarrierAt == default)
                    areaState.BarrierAt = (blockerLocators[0].X, blockerLocators[0].Y);
                foreach (var b in blockerLocators)
                    areaState.Blockers.Add((player.TakeObjectId(), b.X, b.Y, b.Rotation, b.Z, b.Model));
                areaState.BlockersInitialized = true;
            }
            blockers = [.. areaState.Blockers];
            if (!barrierBurned && blockers.Length > 0 && !areaState.BlockerSentTo.Contains(player.Id))
                needSendCreate = true;
        }

        if (!barrierBurned && blockers.Length > 0)
        {
            var bInfo = needSendCreate ? QuestObjectTypes.Find(BreachTables.MudFlatsBlockerType) : null;
            bool canCreate = bInfo is not null && MudFlatsBlockerStates is not null && QuestObject.CanSerialize(bInfo.Components, true);
            bool sentAll = canCreate;
            foreach (var b in blockers)
            {
                if (canCreate)
                {
                    var blob = new QuestObject(b.X, b.Y, bInfo!.Components, b.Rotation, b.Z, b.Model)
                    {
                        StateMachine = MudFlatsBlockerStates,
                    }.Blob();
                    bool sent;
                    var prevView = Program.ViewOf.Value;
                    Program.ViewOf.Value = player;
                    try
                    {
                        sent = await SendWorldCreate(PlayerOf(player), b.Id,
                            InstanceEntities.CreateObject(b.Id, InstanceEntities.ObjectTypeHash(BreachTables.MudFlatsBlockerType), blob),
                            $"0x02bb MudFlatsBlocker 0x{b.Id:x} at ({b.X}, {b.Y})");
                    }
                    finally { Program.ViewOf.Value = prevView; }
                    if (!sent) sentAll = false;
                }
                player.SetObjectBlocker(b.Id, b.X, b.Y, 5, false, collisionRadius: null,
                    blocks: () => !player.Character.HasQuestFlag(QfBarrierBurned), phased: false);
            }
            if (canCreate && sentAll)
                lock (areaState.Gate) areaState.BlockerSentTo.Add(player.Id);
        }
        // Note: QfNpcSeen is intentionally NOT set here so TickAsync both sets it AND triggers FirstWildCallout even when
        // the player spawns within 85 units of Ailith.
    }

    static async Task<(uint Id, int Reach)?> SpawnObjectAsync(
        IModuleContext module, Player player, string type, int x, int y, float rotation, float? z, string? model,
        StateMachineData? states, string stateName, int stateValue)
    {
        var modPlayer = PlayerOf(player);
        if (QuestObjectTypes.Find(type) is not { } info || states is null || !QuestObject.CanSerialize(info.Components, true))
        {
            module.Log($"{modPlayer.Character}: {type} cannot be serialized ({string.Join(", ", QuestObjectTypes.Find(type)?.Components ?? [])})");
            return null;
        }
        uint id = player.TakeObjectId();
        string? overrideModel = string.IsNullOrEmpty(model) || model == info.AnimatedModel ? null : model;
        var blob = new QuestObject(x, y, info.Components, rotation, z, overrideModel)
        {
            StateMachine = states.Set(stateName, stateValue),
        }.Blob();
        if (!await SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                $"0x02bb {type.Split('/')[^1]} 0x{id:x} at ({x}, {y}), {stateName}={stateValue}"))
            return null;
        await SendWorldRecord(modPlayer, id, InstanceProtocol.EnterWakeZone(id));
        if (info.Blocking)
            player.SetObjectBlocker(id, x, y, Math.Max(1, info.Size), info.ActorOrChest,
                collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(type));
        return (id, info.Size + 4);
    }

    static async Task SetStateAsync(Player player, uint id, string type, StateMachineData? states, string name, int value,
        bool privateView = false)
    {
        if (id == 0 || states is null || QuestObjectTypes.Find(type) is not { } info) return;
        int index = -1;
        for (int i = 0; i < info.Components.Count; i++)
            if (info.Components[i] == "StateMachine") { index = i; break; }
        if (index < 0) return;
        var prevView = privateView ? Program.ViewOf.Value : null;
        if (privateView) Program.ViewOf.Value = player;
        try
        {
            await SendWorldRecord(PlayerOf(player), id, InstanceEntities.StateMachineUpdate(id, (byte)index, states.Set(name, value)),
                $"0x02bc {type.Split('/')[^1]} 0x{id:x} {name}={value}");
        }
        finally
        {
            if (privateView) Program.ViewOf.Value = prevView;
        }
    }

    /// <summary>Handles clicks on the Monastery's <c>TreeTree</c> &amp; <c>GraftLocker</c> and the Hideout's
    /// <c>GraftLocker_Hideout</c>.</summary>
    public static async Task<bool> OnObjectUseAsync(IModuleContext module, Player player, InstanceTransfer.UseSkillOnObject use, double at)
    {
        var modPlayer = PlayerOf(player);
        var world = WorldOf(player);

        // 0. MonasteryPortal spawned beside a completed Breach Hive.
        if (player.Instance is { } inst && ResolveMonasteryPortal(inst) is { } portal && use.TargetId == portal.Id)
        {
            if (!await world.WalkUpTo(portal.At.X, portal.At.Y, 12, at)) return true;
            await VisitMonasteryAsync(player, "MonasteryPortal");
            return true;
        }

        // 1. Hideout Wombgift Locker.
        if (HideoutLockerOf(player) is uint hideoutLocker && use.TargetId == hideoutLocker)
        {
            if (!await world.WalkUpToStation(hideoutLocker, at)) return true;
            var hs = States.GetOrCreateValue(player);
            hs.LockerId = hideoutLocker;
            hs.LockerAt = world.StationAt(hideoutLocker) ?? player.Walk.Position(AreaTime(player));
            hs.LockerReach = 10;
            hs.LockerOpen = true;
            hs.IsHideoutLocker = true;
            player.BenchOpen = false;
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = BreachLocker.LockerWindow;
            player.ModuleWindowAnchor = (BreachLocker.LockerWindow, hs.LockerAt.X, hs.LockerAt.Y);
            await SetStateAsync(player, hideoutLocker, BreachLocker.HideoutLockerType, HideoutLockerStates, "open", 1);
            await OpenLockerUiAsync(module, player, hideoutLocker);
            return true;
        }

        if (modPlayer.AreaId != HubAreaId || !States.TryGetValue(player, out var state)) return false;

        // 2. Monastery Wombgift Locker.
        if (state.LockerId != 0 && use.TargetId == state.LockerId)
        {
            if (!await world.WalkUpTo(state.LockerAt.X, state.LockerAt.Y, state.LockerReach, at)) return true;
            state.LockerOpen = true;
            state.IsHideoutLocker = false;
            player.BenchOpen = false;
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = BreachLocker.LockerWindow;
            player.ModuleWindowAnchor = StandingAnchor(player, BreachLocker.LockerWindow);
            await SetStateAsync(player, state.LockerId, BreachLocker.GraftLockerType, LockerStates, "open", 1);
            await OpenLockerUiAsync(module, player, state.LockerId);
            return true;
        }

        // 3. Monastery Genesis Tree.
        if (state.TreeId != 0 && use.TargetId == state.TreeId)
        {
            if (!await world.WalkUpTo(state.TreeAt.X, state.TreeAt.Y, state.TreeReach, at)) return true;
            // First-time TreeTree gate: require BodyPart1 turn-in unless already opened/completed (prevents soft-locking legacy saves).
            bool treeUnlocked = HasLeagueFlag(player, LqfTurnInBodyPartFirst)
                || HasLeagueFlag(player, LqfMonasteryFirstTreeOpen)
                || HasLeagueFlag(player, LqfTutorialCompleted)
                || CountTurnedInBodyParts(player) > 0;
            if (!treeUnlocked)
            {
                Console.WriteLine($"[breach] {modPlayer.Character}: TreeTree locked (requires BodyPart1 turn-in)");
                return true;
            }
            if (!HasLeagueFlag(player, LqfMonasteryFirstTreeOpen))
                await SetLeagueQuestFlags(player, [LqfMonasteryFirstTreeOpen]);
            await BreachHiveblood.SyncAsync(player, "open Genesis Tree");
            await BreachGenesisTree.SyncStateAsync(player, "open Genesis Tree");
            await BreachGenesisTree.SyncAffinityTabsAsync(player);
            player.BenchOpen = false;
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = TreeWindow;
            player.ModuleWindowAnchor = StandingAnchor(player, TreeWindow);
            await modPlayer.Send(InstanceWaypoints.OpenUi(TreeUiKind),
                $"0x007b open Genesis Tree (kind 0x{TreeUiKind:x2}) at TreeTree 0x{state.TreeId:x}");
            return true;
        }

        return false;
    }

    /// <summary>Where the Monastery's Genesis Tree stands for spawning grown Wombgift rewards, or the player's current
    /// position outside the Monastery.</summary>
    public static (int X, int Y) TreeDropOrigin(Player player) =>
        States.TryGetValue(player, out var state) && state.TreeId != 0
            ? state.TreeAt
            : player.Walk.Position(AreaTime(player));

    /// <summary>Plays <c>TreeTree</c>'s <c>FruitGrown1..5</c> client function (<c>S→C 0x285</c>) with
    /// <c>arg1 = player.Id</c> (<c>IsLocalPlayer(arg1)</c>) when a Wombgift finishes growing in the Monastery.</summary>
    public static async Task NotifyFruitGrownAsync(Player player, int totalHarvested)
    {
        if (player.Closed || player.LeavingArea || PlayerOf(player).AreaId != HubAreaId) return;
        if (!States.TryGetValue(player, out var state) || state.TreeId == 0) return;
        int maxFruit = Math.Clamp((CountTurnedInBodyParts(player) + 1) / 2, 1, FruitGrownFunctions.Length);
        int slot = ((Math.Max(1, totalHarvested) - 1) % maxFruit);
        string fn = FruitGrownFunctions[slot];
        await SendWorldRecord(PlayerOf(player), state.TreeId,
            InstanceEntities.CallFunction(state.TreeId, fn, FunctionArg.Objects(player.Id)),
            $"0x0285 TreeTree 0x{state.TreeId:x} {fn}");
    }

    /// <summary>Sets or clears a <c>ChayulaTutorial*</c> character quest flag when its state changes.</summary>
    public static async Task SetTutorialFlagAsync(Player player, string flag, bool on = true)
    {
        if (player.Closed || player.LeavingArea) return;
        if (player.Character.HasQuestFlag(flag) == on) return;
        await SetQuestFlags(player, [flag], on: on);
    }

    /// <summary>Sets <c>ChayulaTutorialFruitDropped</c> when the Horned Skull (<c>BodyPart1</c>) drops for the player.</summary>
    public static Task NotifyBodyPartDroppedAsync(Player player, Item bodyPart) =>
        bodyPart.TypeHash == BodyPartHashes[0]
            ? SetTutorialFlagAsync(player, QfTutorialFruitDropped, on: true)
            : Task.CompletedTask;

    /// <summary><c>GameEvents.NpcTalkScript</c>: <c>NPCTalk#3820</c> ("Tell Ailith the Truth") calls
    /// <c>easteregg_explode</c> on <c>ChayulaFarmerHub</c> when the dialogue finishes.</summary>
    public static async Task<bool> OnNpcTalkScriptAsync(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        if (talk.Row != 3820 || npcId == 0) return false;
        await BreachTables.CallNpcFunction(player, npcId, "easteregg_explode");
        return true;
    }

    // Walk-away closing measures from where the player stood, not from the object: the tree (size 16) opens from up to 43
    // cells away, past the 22 at which InteractionCloseRange would close the window again on the next tick.
    static (string Owner, int X, int Y) StandingAnchor(Player player, string window)
    {
        var here = player.Walk.Position(AreaTime(player));
        return (window, here.X, here.Y);
    }

    static Task OpenLockerUiAsync(IModuleContext module, Player player, uint lockerId) =>
        PlayerOf(player).Send(InstanceWaypoints.OpenUi(BreachLocker.LockerUiKind, lockerId),
            $"0x007b open Wombgift Locker (kind 0x{BreachLocker.LockerUiKind:x2}, inventory {BreachLocker.LockerRow}) at 0x{lockerId:x}");

    /// <summary>Closes the Wombgift Locker lid when the player walks away, and advances Coast 2_6_2 Ailith intro
    /// proximity / barrier-burn triggers.</summary>
    public static async Task TickAsync(Player player)
    {
        if (PlayerOf(player).AreaId == BreachEncounter.CoastAreaId && CoastIntros.TryGetValue(player.Area, out var coast))
        {
            if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent
                && player.PlayerLife != 0 && !player.Character.HardcoreDeathRecorded)
            {
                bool seen = player.Character.HasQuestFlag(QfNpcSeen);
                bool burned = player.Character.HasQuestFlag(QfBarrierBurned);
                if (!seen || !burned)
                {
                    uint npcId;
                    (int X, int Y) npcAt, barrierAt;
                    lock (coast.Gate)
                    {
                        coast.NpcByPlayer.TryGetValue(player.Id, out npcId);
                        npcAt = coast.NpcAt;
                        barrierAt = coast.BarrierAt;
                    }
                    var pos = player.Walk.Position(AreaTime(player));
                    long ndx = pos.X - npcAt.X, ndy = pos.Y - npcAt.Y;
                    if (npcId != 0 && !seen && ndx * ndx + ndy * ndy <= 85L * 85L
                        && !HardcoreProgressBlocked(player))
                    {
                        await SetTutorialFlagAsync(player, QfNpcSeen);
                        await BreachTables.CallNpcFunction(player, npcId, "FirstWildCallout", FunctionArg.Objects(player.Id));
                    }
                    long bdx = pos.X - barrierAt.X, bdy = pos.Y - barrierAt.Y;
                    if (barrierAt != default && player.Character.HasQuestFlag(QfPowerGiven)
                        && !burned && bdx * bdx + bdy * bdy <= 22L * 22L
                        && !HardcoreProgressBlocked(player))
                    {
                        uint[] blockerIds;
                        lock (coast.Gate)
                            blockerIds = [.. coast.Blockers.Select(b => b.Id)];
                        await SetTutorialFlagAsync(player, QfBarrierBurned);
                        await SetTutorialFlagAsync(player, QfGraftWildHeard);
                        if (npcId != 0)
                            await BreachTables.CallNpcFunction(player, npcId, "AilithBarrierBurnedComment", FunctionArg.Objects(player.Id));
                        // MudFlatsBlocker has Functions: [] — setting tutorial_complete=1 privately triggers doodad_firstfade.epk per player.
                        foreach (uint bid in blockerIds)
                        {
                            player.RemoveBlocker(bid);
                            await SetStateAsync(player, bid, BreachTables.MudFlatsBlockerType, MudFlatsBlockerStates,
                                "tutorial_complete", 1, privateView: true);
                        }
                    }
                }
            }
        }
        if (!States.TryGetValue(player, out var state) || !state.LockerOpen) return;
        var here = player.Walk.Position(AreaTime(player));
        long dx = here.X - state.LockerAt.X, dy = here.Y - state.LockerAt.Y, far = state.LockerReach + 30;
        if (player.ModuleWindow == BreachLocker.LockerWindow && dx * dx + dy * dy <= far * far) return;

        state.LockerOpen = false;
        if (player.ModuleWindow == BreachLocker.LockerWindow)
        {
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        string type = state.IsHideoutLocker ? BreachLocker.HideoutLockerType : BreachLocker.GraftLockerType;
        var sm = state.IsHideoutLocker ? HideoutLockerStates : LockerStates;
        await SetStateAsync(player, state.LockerId, type, sm, "open", 0);
    }

    // The Coast tutorial awaits quest flags and actor functions before the line can start.
    static Task StartCoastDialogue(Player player, uint speaker, uint revision, NpcCatalog.Talk talk, string? finishFlag)
    {
        var option = GameEvents.NpcOptionGuard(player);
        bool Current() => player.TalkingTo == speaker && player.NpcDialogueRevision == revision
            && (option is null || option());

        string name;
        lock (player.Npcs)
        {
            if (!Current() || !player.Npcs.TryGetValue(speaker, out var npc)) return Task.CompletedTask;
            player.NpcFinishFlag = finishFlag;
            player.NpcFinishLeagueFlag = null;
            player.NpcTalkScript = talk;
            if (talk.TextAudio.Count == 0) return Task.CompletedTask;
            player.InNpcTalk = true;
            name = npc.Npc.Name;
        }
        return Program.Send(player, InstanceNpcs.Talk(speaker, (byte)talk.Index),
            $"0x0084 npc 0x{speaker:x} {name} talks: NPCTalk row {talk.Row} \"{talk.Option}\" (index {talk.Index})",
            still: () =>
            {
                lock (player.Npcs)
                    return Current() && player.InNpcTalk && ReferenceEquals(player.NpcTalkScript, talk);
            });
    }

    /// <summary><c>GameEvents.NpcOptionPicked</c> for Ailith (Hub #774, Hideout #775, Wild #771..773) and The Dreamer
    /// (#779). Returns <see langword="false"/> when this handler consumed the dialogue transition (e.g. area transfer),
    /// <see langword="true"/> to let default NPC talk continue.</summary>
    public static async Task<bool> OnNpcOptionPickedAsync(IModuleContext module, Player player, NpcCatalog.Talk talk)
    {
        if (!UsesLeagueFlags(player, new(talk.Npc, "", "", null, null, 1))) return true;
        var modPlayer = PlayerOf(player);

        // 1. Ailith Hideout: "Visit the Monastery" (NPCTalk 3822, GoToBrequelHub()).
        if (talk.Script.Contains("GoToBrequelHub", StringComparison.Ordinal))
        {
            global::Game.EndNpcTalk(player);
            await modPlayer.Send(InstanceNpcs.Talk(0), $"0x0084 end Ailith chat (NPCTalk {talk.Row} GoToBrequelHub)");
            if (AreaTransitionCatalog.HashOf(HubAreaId) is { } monastery && player.Layout.Hash != monastery)
                await ChangeArea(player, new PendingTransfer(monastery, 0, false, AtSpawn: true)
                {
                    TransitionType = InstanceTransfer.TransitionWaypoint,
                }, "Ailith Visit the Monastery");
            return false;
        }

        // 1b. Coast 2_6_2 Ailith (ChayulaFarmerWildFirstEncounter, NPC #773): NPCTalk#3840-3843.
        if (talk.Npc == NpcAilithFirstEncounter)
        {
            uint speaker, revision;
            lock (player.Npcs) (speaker, revision) = (player.TalkingTo, player.NpcDialogueRevision);
            uint npcObjId = 0;
            if (CoastIntros.TryGetValue(player.Area, out var ci))
                lock (ci.Gate) ci.NpcByPlayer.TryGetValue(player.Id, out npcObjId);
            switch (talk.Row)
            {
                case 3840: // About Power
                    await SetTutorialFlagAsync(player, QfPowerGrantedSeen);
                    break;
                case 3841: // The Barrier — NPCTalk#3841 delays ChayulaNPCIntroductionPowerGiven by 4.0s after GrantPower.
                {
                    // Return false to bypass ApplyQuestConversationStart (which would set talk.StartFlag = QF 3326 immediately).
                    await SetTutorialFlagAsync(player, QfIntroAboutBarrierSeen);
                    if (npcObjId != 0)
                        await BreachTables.CallNpcFunction(player, npcObjId, "GrantPower", FunctionArg.Objects(player.Id));
                    var capturedInstance = player.Instance;
                    var capturedArea = player.Area;
                    SendAfter(player, 4.0, async () =>
                    {
                        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                            || !ReferenceEquals(player.Instance, capturedInstance) || player.Area != capturedArea) return;
                        await SetTutorialFlagAsync(player, QfPowerGiven);
                    });
                    await StartCoastDialogue(player, speaker, revision, talk, talk.FinishFlag);
                    return false;
                }
                case 3842: // Introduction — NPCTalk#3842 delays PowerGiven + IntroductionSeen by 4.0s after GrantPower.
                {
                    // Return false to bypass ApplyQuestConversationStart (which would set talk.StartFlag = QF 3330 immediately).
                    if (npcObjId != 0)
                    {
                        await BreachTables.CallNpcFunction(player, npcObjId, "GrantPower", FunctionArg.Objects(player.Id));
                        await BreachTables.CallNpcFunction(player, npcObjId, "GraftWildCallout", FunctionArg.Objects(player.Id));
                    }
                    var capturedInstance = player.Instance;
                    var capturedArea = player.Area;
                    SendAfter(player, 4.0, async () =>
                    {
                        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded
                            || !ReferenceEquals(player.Instance, capturedInstance) || player.Area != capturedArea) return;
                        await SetTutorialFlagAsync(player, QfPowerGiven);
                        await SetTutorialFlagAsync(player, QfIntroSeen);
                    });
                    // Do not set NpcFinishFlag: #3842's FinishFlag is QF 3330 (ChayulaNPCIntroductionSeen), delayed 4.0s.
                    await StartCoastDialogue(player, speaker, revision, talk, null);
                    return false;
                }
                case 3843: // Welcome to the War
                    await SetTutorialFlagAsync(player, QfCoastAfterFlameSeen);
                    break;
            }
            return true;
        }

        // 2. Ailith Hub: "Fertilising the Genesis Tree" (NPCTalk 3793..3799 -> ChayulaTreeJuicedTurnedIn1..7 = 1587..1593).
        if (talk.Npc == NpcAilithHub && talk.Row is >= 3793 and <= 3799)
        {
            int milestoneIndex = talk.Row - 3793; // 0..6
            int turnedInLqf = LqfTreeJuicedTurnedInFirst + milestoneIndex;
            if (!HasLeagueFlag(player, turnedInLqf))
            {
                await SetLeagueQuestFlags(player, [turnedInLqf]);
                await BreachGenesisTree.GrantMilestonePointsAsync(module, player, $"Fertilising milestone {milestoneIndex + 1}");
            }
            return true;
        }

        // 3. Ailith Hub/Hideout: "Gifts for the Genesis Tree" (BodyPart1..10 turn-ins: Hub 3800..3809, Hideout 3823..3832).
        int? bodyPartIndex = talk.Row switch
        {
            >= 3800 and <= 3809 => talk.Row - 3800,
            >= 3823 and <= 3832 => talk.Row - 3823,
            _ => null,
        };
        if (bodyPartIndex is int bpIdx)
        {
            await TurnInBodyPartAsync(module, player, bpIdx);
            return true;
        }

        // 4. Ailith Hub: "The Genesis Tree" (NPCTalk 3810 -> ChayulaNPCTutorialCompleted = 1586).
        if (talk.Row == 3810 && !HasLeagueFlag(player, LqfTutorialCompleted))
        {
            await SetLeagueQuestFlags(player, [LqfTutorialCompleted, LqfGraftLockerUnlocked]);
            await BreachGenesisTree.SyncStateAsync(player, "completed Genesis Tree tutorial");
            return true;
        }

        // 5. Ailith Hub: "Introduction" (NPCTalk 3811 -> unlocks GraftLocker LQF 533).
        if (talk.Row == 3811 && !HasLeagueFlag(player, LqfGraftLockerUnlocked))
        {
            await SetLeagueQuestFlags(player, [LqfGraftLockerUnlocked]);
            return true;
        }

        // 6. The Dreamer (NPC #779) backroom lore -> marks ChayulaBackroomTreeSeen (LQF 638).
        if (talk.Npc == NpcDreamer && !HasLeagueFlag(player, LqfBackroomTreeSeen))
        {
            await SetLeagueQuestFlags(player, [LqfBackroomTreeSeen]);
            return true;
        }

        return true;
    }

    static async Task TurnInBodyPartAsync(IModuleContext module, Player player, int index)
    {
        if (index < 0 || index >= BodyPartItemIds.Length) return;
        int turnInLqf = LqfTurnInBodyPartFirst + index;
        if (HasLeagueFlag(player, turnInLqf)) return;

        // Consume BodyPart{n} from player's inventory if carried.
        var items = ItemsOf(player);
        uint hash = BodyPartHashes[index];
        byte? removedRow = null;
        uint removedId = 0;
        Saves.Atomically(() =>
        {
            foreach (byte row in QuestScanRows)
            {
                if (items.Items(row).FirstOrDefault(i => i.Item.TypeHash == hash) is { } found
                    && items.Remove(row, found.Id) is not null)
                {
                    removedRow = row;
                    removedId = found.Id;
                    break;
                }
            }
        });
        if (removedRow is byte r && removedId != 0)
        {
            await PlayerOf(player).Send(
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(r), items.NextRevision(r), [removedId], []),
                $"0x00bf inventory {PlayerInventories.InventoryId(r)}: turned in BodyPart{index + 1}");
        }

        // Clear the per-character HaveChayulaBodyPart{n} flag.
        if (player.Character.HasQuestFlag(QfHaveBodyPart[index]))
            await SetQuestFlags(player, [QfHaveBodyPart[index]], on: false);

        // Set TurnInChayulaBodyPart{n} and ChayulaTotalBodyPartsTurnedIn{total}.
        var newLeagueFlags = new List<int> { turnInLqf };
        int turnedInCount = CountTurnedInBodyParts(player) + 1;
        lock (player.Character.LeagueQuestFlags)
        {
            for (int c = 1; c <= Math.Min(turnedInCount, BodyPartItemIds.Length); c++)
            {
                int totalFlag = LqfTotalBodyPartsFirst + c - 1;
                if (!player.Character.LeagueQuestFlags.Contains(totalFlag))
                    newLeagueFlags.Add(totalFlag);
            }
        }
        await SetLeagueQuestFlags(player, newLeagueFlags);

        // BodyPart9 (Breachlord Limbs) opens the hidden backroom door to The Dreamer!
        if (turnInLqf == LqfTurnInBodyPart9 && States.TryGetValue(player, out var state))
        {
            foreach (uint bid in state.BackDoorBlockerIds)
                player.RemoveBlocker(bid);
            state.BackDoorBlockerIds.Clear();
            if (state.TreeId != 0)
                await SetStateAsync(player, state.TreeId, TreeTreeType, TreeStates, "door_open", 1);
            module.Log($"{PlayerOf(player).Character}: BodyPart9 turned in — Monastery hidden backroom opened");
        }

        await BreachGenesisTree.GrantMilestonePointsAsync(module, player, $"BodyPart{index + 1} turned in");
    }

    /// <summary>How many of the 10 Hiveborn Body Parts this account/league has turned in to Ailith.</summary>
    public static int CountTurnedInBodyParts(Player player)
    {
        int count = 0;
        lock (player.Character.LeagueQuestFlags)
            for (int i = 0; i < BodyPartItemIds.Length; i++)
                if (player.Character.LeagueQuestFlags.Contains(LqfTurnInBodyPartFirst + i)) count++;
        return count;
    }

    /// <summary>How many of the 7 <c>BrequelFruitQuests</c> Hiveblood milestones have been turned in to Ailith.</summary>
    public static int CountTurnedInFruitQuests(Player player)
    {
        int count = 0;
        lock (player.Character.LeagueQuestFlags)
            for (int i = 0; i < 7; i++)
                if (player.Character.LeagueQuestFlags.Contains(LqfTreeJuicedTurnedInFirst + i)) count++;
        return count;
    }

    /// <summary>Synchronizes <c>HaveChayulaBodyPart1..10</c> character quest flags with items currently in inventory.</summary>
    public static async Task SyncBodyPartQuestFlagsAsync(Player player)
    {
        var items = ItemsOf(player);
        var heldHashes = new HashSet<uint>();
        foreach (byte row in QuestScanRows)
            foreach (var inv in items.Items(row))
                heldHashes.Add(inv.Item.TypeHash);

        List<string>? toSet = null;
        List<string>? toClear = null;
        for (int i = 0; i < BodyPartHashes.Length; i++)
        {
            bool carries = heldHashes.Contains(BodyPartHashes[i]);
            bool hasFlag = player.Character.HasQuestFlag(QfHaveBodyPart[i]);
            if (carries && !hasFlag) (toSet ??= []).Add(QfHaveBodyPart[i]);
            else if (!carries && hasFlag) (toClear ??= []).Add(QfHaveBodyPart[i]);
        }
        if (toSet is { Count: > 0 }) await SetQuestFlags(player, toSet, on: true);
        if (toClear is { Count: > 0 }) await SetQuestFlags(player, toClear, on: false);
    }

    public enum BodyPartSource
    {
        /// <summary>Legacy campaign/encounter source (numeric value preserved for compiled mods).</summary>
        Encounter = 0,
        Vruun = 1,
        Breachlords = 2,
        Hive = 3,
        Unstable = 4,
        Fortress = 5,
    }

    /// <summary>Drop helper called by <c>@breach-world</c> encounters/bosses: if the player still needs any of
    /// <c>BodyPart1..10</c> (neither turned in nor already carried), creates the next eligible quest item; otherwise
    /// returns <see langword="null"/>.</summary>
    public static Item? TryRollBodyPart(Player player, int areaLevel, Random rng, BodyPartSource source = BodyPartSource.Encounter)
    {
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        var carried = new HashSet<uint>();
        foreach (byte row in QuestScanRows)
            foreach (var inv in items.Items(row))
                carried.Add(inv.Item.TypeHash);

        // Encounter is the pre-3.29 deterministic campaign source: it walks the old Encounter body parts (indices 0-6
        // and legacy index 9, i.e. BodyPart10 at level 75+) with the old level gates and returns the first eligible one.
        // Keep it distinct from the 3.29 Hive/Unstable/Fortress activity sources.
        if (source == BodyPartSource.Encounter)
        {
            for (int i = 0; i < BodyPartItemIds.Length; i++)
            {
                var requiredSource = i switch { 7 => BodyPartSource.Vruun, 8 => BodyPartSource.Breachlords, _ => BodyPartSource.Encounter };
                if (requiredSource != source) continue;
                if (HasLeagueFlag(player, LqfTurnInBodyPartFirst + i)) continue;
                if (carried.Contains(BodyPartHashes[i])) continue;

                // Legacy level gates (BodyPart8 = Vruun, BodyPart9 = Breachlords).
                int minLevel = i switch { 0 => 1, <= 3 => 20, <= 6 => 50, <= 8 => 68, _ => 75 };
                if (areaLevel < minLevel) continue;
                if (catalog.ById(BodyPartItemIds[i]) is not { Supported: true } baseType) continue;
                return ItemCatalog.Create(baseType, random: rng) with { ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100) };
            }
            return null;
        }

        bool ordinary = source is BodyPartSource.Hive or BodyPartSource.Unstable;
        bool map = ordinary && MapDevices.IsMapArea(player.Layout.Hash);
        List<ItemCatalog.BaseType> candidates = [];
        for (int i = 0; i < BodyPartItemIds.Length; i++)
        {
            // 3.29 activity gates: Hive/Unstable share parts 1-2, Hive has 3/5 (5 map-only), Unstable has 4/6 (6 map-only),
            // Vruun/Breachlords have 8/9 at level 68+ (their old level gate), Fortress has 10 with no level gate. The old
            // per-level gates for the other parts are kept only on the legacy Encounter source above.
            bool eligible = i switch
            {
                0 or 1 => ordinary,
                2 or 4 => source == BodyPartSource.Hive,
                3 => source == BodyPartSource.Unstable,
                5 => source == BodyPartSource.Hive && map,
                6 => source == BodyPartSource.Unstable && map,
                7 => source == BodyPartSource.Vruun && areaLevel >= 68,
                8 => source == BodyPartSource.Breachlords && areaLevel >= 68,
                9 => source == BodyPartSource.Fortress,
                _ => false,
            };
            if (!eligible || HasLeagueFlag(player, LqfTurnInBodyPartFirst + i)
                || carried.Contains(BodyPartHashes[i])) continue;
            if (catalog.ById(BodyPartItemIds[i]) is not { Supported: true } baseType) continue;

            if (i is 0 or >= 7)
                return ItemCatalog.Create(baseType, random: rng) with { ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100) };
            candidates.Add(baseType);
        }

        // ESTIMATED: use a shared 50% chance for random body parts until original per-encounter rates are available.
        return candidates.Count != 0 && rng.NextDouble() < 0.5
            ? ItemCatalog.Create(candidates[rng.Next(candidates.Count)], random: rng) with { ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100) }
            : null;
    }
}
