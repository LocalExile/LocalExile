using System.Net.Sockets;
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
    const string MudFlatsBlockerExtrasNoBurnType = "Metadata/MiscellaneousObjects/Brequel/MudFlatsBlockerExtrasNoBurn";
    const string MudFlatsBlockerExtrasType = "Metadata/MiscellaneousObjects/Brequel/MudFlatsBlockerExtras";
    const string OutdoorBrazierOffType = "Metadata/MiscellaneousObjects/Brequel/OutdoorBrazierOff";
    static readonly string[] MudFlatsBlockerExtrasFallbackComponents =
        ["Positioned", "BaseEvents", "Animated", "StateMachine"];
    static readonly string[] BrazierEasterEggLines =
    [
        "EasterEggLineOne", "EasterEggLineTwo", "EasterEggLineThree", "EasterEggLineFour",
        "EasterEggLineFive", "EasterEggLineSix", "EasterEggLineSeven",
    ];
    static readonly (string Type, int Lqf, int X, int Y, float Rot, string Model)[] AcolyteMeditateSpecs =
    [
        ("Metadata/MiscellaneousObjects/Brequel/AcolyteMeditateGather01", LqfTreeJuicedFirst + 0, 407, 161, -3.09614f,
            "Metadata/NPC/League/Breach/AcolytefortheCult/AcolyteMeditating.ao"),
        ("Metadata/MiscellaneousObjects/Brequel/AcolyteMeditateGather02", LqfTreeJuicedFirst + 2, 420, 269, -0.326628f,
            "Metadata/NPC/League/Breach/AcolytefortheCult/AcolyteMeditating.ao"),
        ("Metadata/MiscellaneousObjects/Brequel/AcolyteMeditateGather03", LqfTreeJuicedFirst + 6, 457, 233, -1.18323f,
            "Metadata/NPC/League/Breach/AcolytefortheCult/AcolyteMeditating.ao"),
    ];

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
    static readonly (int X, int Y, float Rot, float? Z, string Model) BrazierPlacement =
        (219, 256, 0.0289996f, null, "Metadata/Terrain/Leagues/Breach/Doodads/BreachHubBrazier_01.ao");
    static readonly (int X, int Y)[] BackDoorBlockerCells =
        [(384, 279), (388, 279), (392, 279), (396, 279), (400, 279), (404, 279)];

    static readonly byte[] QuestScanRows =
    [
        PlayerInventories.MainInventory,
        PlayerInventories.ExpandedInventory,
        PlayerInventories.Cursor,
    ];

    sealed record AcolytePlacement(
        uint Id, string Type, int Lqf, int X, int Y, float Rotation, float? Z, string? Model);

    sealed record AcolyteEntry(
        uint Id, string Type, int Lqf, int X, int Y, float Rotation, float? Z, string? Model, int Exists);

    sealed record CoastBlockerEntry(
        uint Id, string Type, int X, int Y, float Rotation, float? Z,
        string? Model, float Scale, bool Flipped, bool Blocking);

    sealed class HubAreaState
    {
        public readonly SemaphoreSlim SpawnGate = new(1, 1);
        public uint TreeId;
        public (int X, int Y) TreeAt;
        public int TreeReach;
        public uint LockerId;
        public (int X, int Y) LockerAt;
        public int LockerReach;
        public uint BrazierId;
        public (int X, int Y) BrazierAt;
        public int BrazierReach;
        public int BrazierCollisionRegistered;
        public volatile (uint Id, int X, int Y)[]? BackDoorBlockers;
        public volatile AcolytePlacement[]? Acolytes;
    }

    sealed class HubState
    {
        public readonly SemaphoreSlim AcolyteGate = new(1, 1);
        public uint TreeId;
        public (int X, int Y) TreeAt;
        public int TreeReach;
        public uint LockerId;
        public (int X, int Y) LockerAt;
        public int LockerReach;
        public uint BrazierId;
        public (int X, int Y) BrazierAt;
        public int BrazierReach;
        public bool BrazierUsed;
        public bool LockerOpen;
        public bool IsHideoutLocker;
        public WeakReference<GameArea>? AcolyteArea;
        public readonly List<uint> BackDoorBlockerIds = [];
        public readonly List<AcolyteEntry> Acolytes = [];
    }

    sealed class HideoutState { public uint LockerId; }
    sealed class PortalState { public uint Id; public (int X, int Y) At; }
    sealed class CoastIntroState
    {
        public readonly Lock Gate = new();
        public readonly Dictionary<uint, uint> NpcByPlayer = [];
        public (int X, int Y) NpcAt;
        public (int X, int Y) BarrierAt;
        public readonly List<CoastBlockerEntry> Blockers = [];
        public readonly HashSet<uint> BlockerSentTo = [];
        public bool BlockersInitialized;
    }

    static readonly ConditionalWeakTable<GameArea, HubAreaState> HubAreas = new();
    static readonly ConditionalWeakTable<Player, HubState> States = new();
    static readonly ConditionalWeakTable<GameArea, HideoutState> HideoutLockers = new();
    static readonly ConditionalWeakTable<InstanceState, PortalState> MonasteryPortals = new();
    static readonly ConditionalWeakTable<GameArea, CoastIntroState> CoastIntros = new();
    static readonly ConditionalWeakTable<Player, SemaphoreSlim> CoastNpcGates = new();
    const int MaxBrazierLineEntries = 1024;
    static readonly object BrazierLineLock = new();
    static readonly Dictionary<string, LinkedListNode<(string Name, int Line)>> BrazierLineNodes =
        new(StringComparer.OrdinalIgnoreCase);
    static readonly LinkedList<(string Name, int Line)> BrazierLineOrder = new();

    static int NextBrazierLine(string character)
    {
        lock (BrazierLineLock)
            return BrazierLineNodes.TryGetValue(character, out var node)
                ? (node.Value.Line + 1) % BrazierEasterEggLines.Length : 0;
    }

    static void RecordBrazierLine(string character, int line)
    {
        lock (BrazierLineLock)
        {
            if (BrazierLineNodes.TryGetValue(character, out var existing))
            {
                existing.Value = (character, line);
                BrazierLineOrder.Remove(existing);
                BrazierLineOrder.AddLast(existing);
                return;
            }
            while (BrazierLineNodes.Count >= MaxBrazierLineEntries && BrazierLineOrder.First is { } oldest)
            {
                BrazierLineOrder.RemoveFirst();
                BrazierLineNodes.Remove(oldest.Value.Name);
            }
            var node = BrazierLineOrder.AddLast((character, line));
            BrazierLineNodes[character] = node;
        }
    }

    static void RemoveBrazierLine(string character)
    {
        lock (BrazierLineLock)
        {
            if (BrazierLineNodes.Remove(character, out var node))
                BrazierLineOrder.Remove(node);
        }
    }

    static void ClearBrazierLines()
    {
        lock (BrazierLineLock)
        {
            BrazierLineNodes.Clear();
            BrazierLineOrder.Clear();
        }
    }

    static StateMachineData? TreeStates, LockerStates, HideoutLockerStates, MudFlatsBlockerStates;
    static StateMachineData? MudFlatsBlockerExtrasNoBurnStates, MudFlatsBlockerExtrasStates, OutdoorBrazierOffStates;
    static StateMachineData?[] AcolyteMeditateStates = new StateMachineData?[3];
    const string AcolyteStateKeyPrefix = "Breach.Acolytes.";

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

    /// <summary>Loads StateMachine metadata for <c>TreeTree</c>, <c>GraftLocker</c>, <c>GraftLocker_Hideout</c>,
    /// <c>OutdoorBrazierOff</c>, <c>AcolyteMeditateGather01..03</c>, and Coast <c>MudFlatsBlocker*</c>.</summary>
    public static void LoadGameData()
    {
        TreeStates = LoadStateMachine(TreeTreeType);
        LockerStates = LoadStateMachine(BreachLocker.GraftLockerType);
        HideoutLockerStates = LoadStateMachine(BreachLocker.HideoutLockerType);
        MudFlatsBlockerStates = LoadStateMachine(BreachTables.MudFlatsBlockerType);
        MudFlatsBlockerExtrasNoBurnStates = LoadStateMachine(MudFlatsBlockerExtrasNoBurnType);
        MudFlatsBlockerExtrasStates = LoadStateMachine(MudFlatsBlockerExtrasType)
            ?? MudFlatsBlockerExtrasNoBurnStates
            ?? MudFlatsBlockerStates;
        OutdoorBrazierOffStates = LoadStateMachine(OutdoorBrazierOffType);
        var acolytes = new StateMachineData?[AcolyteMeditateSpecs.Length];
        for (int i = 0; i < AcolyteMeditateSpecs.Length; i++)
            acolytes[i] = LoadStateMachine(AcolyteMeditateSpecs[i].Type);
        AcolyteMeditateStates = acolytes;
    }

    internal static Task OnTransferResolvedAsync(Player player, PendingTransfer transfer, ControlResponse result)
    {
        _ = transfer;
        if (result.Ok || player.Closed)
        {
            player.Instance?.ContentState.TryRemove(AcolyteStateKeyPrefix + player.Id, out _);
            if (CoastIntros.TryGetValue(player.Area, out var coastState))
            {
                lock (coastState.Gate)
                {
                    coastState.BlockerSentTo.Remove(player.Id);
                    coastState.NpcByPlayer.Remove(player.Id);
                }
            }
        }
        return Task.CompletedTask;
    }

    internal static Task OnPlayerLeavingAsync(Player player, string why)
    {
        _ = why;
        if (CoastIntros.TryGetValue(player.Area, out var coastState))
        {
            lock (coastState.Gate)
            {
                coastState.BlockerSentTo.Remove(player.Id);
                if (player.Closed) coastState.NpcByPlayer.Remove(player.Id);
            }
        }
        if (player.Closed)
        {
            player.Instance?.ContentState.TryRemove(AcolyteStateKeyPrefix + player.Id, out _);
            RemoveBrazierLine(CharacterName(player));
        }
        return Task.CompletedTask;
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
        ClearBrazierLines();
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
        {
            if (player.Area.Objects.Has(state.LockerId)) return state.LockerId;
            state.LockerId = 0;
        }
        foreach (var (id, entry) in player.HideoutEditor.All())
        {
            if (entry.Key == "breach-locker" && player.Area.Objects.Has(id))
            {
                HideoutLockers.GetOrCreateValue(player.Area).LockerId = id;
                return id;
            }
        }
        return null;
    }

    static bool IsHideoutLockerDoodad(Player player, uint targetId)
    {
        lock (player.HideoutDoodads)
            return player.HideoutDoodads.TryGetValue(targetId, out var doodad)
                && doodad.Type == BreachLocker.HideoutLockerType;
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

        var startArea = player.Area;
        var startInstance = player.Instance;
        bool StillInArea() => !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Area, startArea) && ReferenceEquals(player.Instance, startInstance);

        bool backDoorOpen;
        lock (player.Character.LeagueQuestFlags)
            backDoorOpen = player.Character.LeagueQuestFlags.Contains(LqfTurnInBodyPart9);

        var areaState = HubAreas.GetOrCreateValue(startArea);

        // Spawn Monastery world objects once per GameArea instance; serialize concurrent co-op entry via SpawnGate
        // and check each object individually so a partial departure cannot skip remaining spawns. After a hot-reload,
        // adopt existing shared objects from SnapshotCreates() by metadata hash so we never duplicate them.
        if (areaState.TreeId == 0 || areaState.LockerId == 0 || areaState.BrazierId == 0)
        {
            await areaState.SpawnGate.WaitAsync();
            try
            {
                if (!StillInArea()) return;
                if (areaState.TreeId == 0 || areaState.LockerId == 0 || areaState.BrazierId == 0)
                {
                    var roomObjects = player.Layout.Level?.RoomObjects ?? [];
                    AdoptSharedHubObjects(player, areaState);

                    // 1. Genesis Tree (TreeTree) at (402, 221).
                    if (areaState.TreeId == 0)
                    {
                        var treeObj = roomObjects.FirstOrDefault(o => o.Type == TreeTreeType);
                        var (tx, ty, trot, tz, tmodel) = treeObj is not null
                            ? (treeObj.X, treeObj.Y, treeObj.Rotation, treeObj.Z, treeObj.Model)
                            : TreePlacement;
                        if (await SpawnObjectAsync(module, player, TreeTreeType, tx, ty, trot, tz, tmodel,
                                TreeStates, "door_open", backDoorOpen ? 1 : 0) is { } tree)
                            (areaState.TreeId, areaState.TreeAt, areaState.TreeReach) =
                                (tree.Id, (tx, ty), tree.Reach);
                        if (!StillInArea()) return;
                    }

                    // 2. Wombgift Locker (GraftLocker) at (345, 257).
                    if (areaState.LockerId == 0)
                    {
                        var lockerObj = roomObjects.FirstOrDefault(o => o.Type == BreachLocker.GraftLockerType);
                        var (lx, ly, lrot, lz, lmodel) = lockerObj is not null
                            ? (lockerObj.X, lockerObj.Y, lockerObj.Rotation, lockerObj.Z, lockerObj.Model)
                            : LockerPlacement;
                        if (await SpawnObjectAsync(module, player, BreachLocker.GraftLockerType, lx, ly, lrot, lz,
                                lmodel, LockerStates, "open", 0) is { } locker)
                        {
                            areaState.LockerId = locker.Id;
                            areaState.LockerAt = (lx, ly);
                            areaState.LockerReach = locker.Reach;
                        }
                        if (!StillInArea()) return;
                    }

                    // 2b. Courtyard Strange Flame brazier (OutdoorBrazierOff, server_only/blocking/static)
                    // at (219, 256).
                    if (areaState.BrazierId == 0)
                    {
                        var brazierObj = roomObjects.FirstOrDefault(o => o.Type == OutdoorBrazierOffType);
                        var (brx, bry, brrot, brz, brmodel) = brazierObj is not null
                            ? (brazierObj.X, brazierObj.Y, brazierObj.Rotation,
                                !float.IsFinite(brazierObj.Z) ? (float?)null : brazierObj.Z, brazierObj.Model)
                            : BrazierPlacement;
                        if (await SpawnObjectAsync(module, player, OutdoorBrazierOffType, brx, bry, brrot, brz,
                                brmodel, OutdoorBrazierOffStates, "", 0) is { } brazier)
                        {
                            areaState.BrazierId = brazier.Id;
                            areaState.BrazierAt = (brx, bry);
                            areaState.BrazierReach = brazier.Reach;
                        }
                        if (!StillInArea()) return;
                    }
                }
            }
            finally { areaState.SpawnGate.Release(); }
        }
        if (areaState.BrazierId != 0)
        {
            await EnsureBrazierCollisionAsync(player, areaState);
            if (!StillInArea()) return;
        }

        // 3. HubBackDoorBlocker (6 cells along y=279) & AcolyteMeditateGather01..03 (per-player exists from
        //    ChayulaTreeJuiced1/3/7).
        var backDoorBlockers = areaState.BackDoorBlockers;
        var acolytes = areaState.Acolytes;
        if (backDoorBlockers is null || acolytes is null)
        {
            lock (areaState)
            {
                backDoorBlockers = areaState.BackDoorBlockers;
                if (backDoorBlockers is null)
                {
                    var roomObjects = player.Layout.Level?.RoomObjects ?? [];
                    var blockerCells = roomObjects.Where(o => o.Type == HubBackDoorBlockerType)
                        .Select(o => (o.X, o.Y)).ToArray();
                    if (blockerCells.Length == 0) blockerCells = BackDoorBlockerCells;
                    backDoorBlockers = [.. blockerCells.Select(c => (player.TakeObjectId(), c.X, c.Y))];
                    areaState.BackDoorBlockers = backDoorBlockers;
                }
                acolytes = areaState.Acolytes;
                if (acolytes is null)
                {
                    var roomObjects = player.Layout.Level?.RoomObjects ?? [];
                    var list = new List<AcolytePlacement>(AcolyteMeditateSpecs.Length);
                    foreach (var spec in AcolyteMeditateSpecs)
                    {
                        var found = roomObjects.Where(o => o.Type == spec.Type).ToArray();
                        if (found.Length > 0)
                            foreach (var o in found)
                                list.Add(new(player.TakeObjectId(), spec.Type, spec.Lqf, o.X, o.Y, o.Rotation,
                                    !float.IsFinite(o.Z) ? null : o.Z, o.Model));
                        else
                            list.Add(new(player.TakeObjectId(), spec.Type, spec.Lqf, spec.X, spec.Y,
                                spec.Rot, null, spec.Model));
                    }
                    acolytes = [.. list];
                    areaState.Acolytes = acolytes;
                }
            }
        }

        if (!StillInArea()) return;
        var state = States.GetOrCreateValue(player);
        state.TreeId = areaState.TreeId;
        state.TreeAt = areaState.TreeAt;
        state.TreeReach = areaState.TreeReach;
        state.LockerId = areaState.LockerId;
        state.LockerAt = areaState.LockerAt;
        state.LockerReach = areaState.LockerReach;
        state.BrazierId = areaState.BrazierId;
        state.BrazierAt = areaState.BrazierAt;
        state.BrazierReach = areaState.BrazierReach;
        state.BrazierUsed = false;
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

        // Light the Strange Flame brazier privately for players who have seen the Dreamer's hidden backroom.
        // OutdoorBrazierOff.ot is static=true, blocking=true; RegisterStationaryCollision on create/reload-adopt
        // replays its authored BreachHubBrazier_01.ao static hull to every entrant without overwriting it.
        if (state.BrazierId != 0 && HasLeagueFlag(player, LqfBackroomTreeSeen))
        {
            await CallPrivateFunctionAsync(player, state.BrazierId, "PerClientActivation",
                FunctionArg.Objects(player.Id));
            if (!StillInArea()) return;
        }

        // Spawn AcolyteMeditateGather01..03 privately with each player's ChayulaTreeJuiced1/3/7 exists state.
        // PlayerEntered fires on every fresh client area load (private objects are not replayed across area entries),
        // so serialize with AcolyteGate, clear any stale prior-visit list, and create all 3 acolytes fresh.
        await state.AcolyteGate.WaitAsync();
        try
        {
            if (!StillInArea()) return;
            state.Acolytes.Clear();
            state.AcolyteArea = new WeakReference<GameArea>(startArea);
            if (acolytes.Length > 0)
            {
                foreach (var a in acolytes)
                {
                    if (!StillInArea()) return;
                    int exists = HasLeagueFlag(player, a.Lqf) ? 1 : 0;
                    bool spawned = await SpawnPrivateAcolyteAsync(player, a.Id, a.Type, a.Lqf, a.X, a.Y,
                        a.Rotation, a.Z, a.Model, exists);
                    if (!StillInArea()) return;
                    if (spawned)
                        state.Acolytes.Add(new(a.Id, a.Type, a.Lqf, a.X, a.Y, a.Rotation, a.Z, a.Model, exists));
                }
            }
            if (!StillInArea()) return;
            PersistAcolytes(player, state);
        }
        finally { state.AcolyteGate.Release(); }

        await BreachGenesisTree.SyncStateAsync(player, "entered Monastery");
    }

    static void PersistAcolytes(Player player, HubState state)
    {
        if (player.Closed || player.LeavingArea || player.Instance is not { } instance) return;
        var live = state.Acolytes.Where(a => a.Id != 0).ToArray();
        if (live.Length == 0)
        {
            instance.ContentState.TryRemove(AcolyteStateKeyPrefix + player.Id, out _);
            return;
        }
        instance.ContentState[AcolyteStateKeyPrefix + player.Id] =
            string.Join(";", live.Select(a => $"{a.Type},{a.Id},{a.Exists}"));
    }

    static void RecoverAcolytes(Player player, HubState state)
    {
        if (state.Acolytes.Count > 0 || player.Instance is not { } instance) return;
        if (!instance.ContentState.TryGetValue(AcolyteStateKeyPrefix + player.Id, out var saved)) return;
        var roomObjects = player.Layout.Level?.RoomObjects ?? [];
        var usedRoomIdx = new HashSet<int>();
        foreach (var entry in saved.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = entry.Split(',');
            if (f.Length != 3 || !uint.TryParse(f[1], out uint id) || !int.TryParse(f[2], out int exists)) continue;
            if (!ReferenceEquals(player.Area.Delta.ViewerOf(id, player), player)) continue;
            string type = f[0];
            int specIdx = -1;
            for (int i = 0; i < AcolyteMeditateSpecs.Length; i++)
                if (AcolyteMeditateSpecs[i].Type == type) { specIdx = i; break; }
            if (specIdx < 0) continue;
            var spec = AcolyteMeditateSpecs[specIdx];
            int matchIdx = -1;
            for (int i = 0; i < roomObjects.Count; i++)
                if (!usedRoomIdx.Contains(i) && roomObjects[i].Type == type) { matchIdx = i; break; }
            if (matchIdx >= 0)
            {
                usedRoomIdx.Add(matchIdx);
                var o = roomObjects[matchIdx];
                state.Acolytes.Add(new(id, type, spec.Lqf, o.X, o.Y, o.Rotation,
                    !float.IsFinite(o.Z) ? null : o.Z, o.Model, exists));
            }
            else
            {
                state.Acolytes.Add(new(id, type, spec.Lqf, spec.X, spec.Y, spec.Rot, null, spec.Model, exists));
            }
        }
        if (state.Acolytes.Count > 0)
            state.AcolyteArea = new WeakReference<GameArea>(player.Area);
    }

    static void AdoptSharedHubObjects(Player player, HubAreaState areaState)
    {
        var roomObjects = player.Layout.Level?.RoomObjects ?? [];
        uint treeHash = InstanceEntities.ObjectTypeHash(TreeTreeType);
        uint lockerHash = InstanceEntities.ObjectTypeHash(BreachLocker.GraftLockerType);
        uint brazierHash = InstanceEntities.ObjectTypeHash(OutdoorBrazierOffType);
        foreach (var (id, typeHash, _) in player.Area.Objects.SnapshotCreates())
        {
            if (areaState.TreeId == 0 && typeHash == treeHash)
            {
                var treeObj = roomObjects.FirstOrDefault(o => o.Type == TreeTreeType);
                int reach = (QuestObjectTypes.Find(TreeTreeType)?.Size ?? 15) + 4;
                (areaState.TreeId, areaState.TreeAt, areaState.TreeReach) =
                    (id, treeObj is not null ? (treeObj.X, treeObj.Y) : (TreePlacement.X, TreePlacement.Y), reach);
            }
            else if (areaState.LockerId == 0 && typeHash == lockerHash)
            {
                var lockerObj = roomObjects.FirstOrDefault(o => o.Type == BreachLocker.GraftLockerType);
                int reach = (QuestObjectTypes.Find(BreachLocker.GraftLockerType)?.Size ?? 3) + 4;
                var lockerAt = lockerObj is not null
                    ? (lockerObj.X, lockerObj.Y) : (LockerPlacement.X, LockerPlacement.Y);
                (areaState.LockerId, areaState.LockerAt, areaState.LockerReach) = (id, lockerAt, reach);
            }
            else if (areaState.BrazierId == 0 && typeHash == brazierHash)
            {
                var brazierObj = roomObjects.FirstOrDefault(o => o.Type == OutdoorBrazierOffType);
                int reach = (QuestObjectTypes.Find(OutdoorBrazierOffType)?.Size ?? 2) + 4;
                var brazierAt = brazierObj is not null
                    ? (brazierObj.X, brazierObj.Y) : (BrazierPlacement.X, BrazierPlacement.Y);
                (areaState.BrazierId, areaState.BrazierAt, areaState.BrazierReach) = (id, brazierAt, reach);
            }
        }
    }

    static bool IsOutputFailure(Player player, Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException)
            && (player.Closed || player.LeavingArea || Program.OutputEnded(player)
                || player.Connection.Ended.Task.IsCompleted));

    static async Task EnsureBrazierCollisionAsync(Player player, HubAreaState areaState)
    {
        if (player.Closed || player.LeavingArea || areaState.BrazierId == 0
            || Interlocked.Exchange(ref areaState.BrazierCollisionRegistered, 1) != 0)
            return;
        bool registered = false;
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        try
        {
            var roomObjects = player.Layout.Level?.RoomObjects ?? [];
            var brazierObj = roomObjects.FirstOrDefault(o => o.Type == OutdoorBrazierOffType);
            var (brx, bry, brrot, _, brmodel) = brazierObj is not null
                ? (brazierObj.X, brazierObj.Y, brazierObj.Rotation,
                    !float.IsFinite(brazierObj.Z) ? (float?)null : brazierObj.Z, brazierObj.Model)
                : BrazierPlacement;
            await RegisterStationaryCollision(player, areaState.BrazierId, OutdoorBrazierOffType, brx, bry, brrot,
                model: string.IsNullOrEmpty(brmodel) ? null : brmodel);
            registered = true;
        }
        catch (Exception ex) when (IsOutputFailure(player, ex)) { }
        finally
        {
            if (!registered) Interlocked.Exchange(ref areaState.BrazierCollisionRegistered, 0);
            Program.ViewOf.Value = prevView;
        }
    }

    static HubState? ResolveHubState(Player player)
    {
        if (States.TryGetValue(player, out var existing))
            return existing;
        if (PlayerOf(player).AreaId != HubAreaId) return null;
        var areaState = HubAreas.GetOrCreateValue(player.Area);
        if (areaState.TreeId == 0 && areaState.LockerId == 0 && areaState.BrazierId == 0)
            AdoptSharedHubObjects(player, areaState);
        if (areaState.TreeId == 0 && areaState.LockerId == 0 && areaState.BrazierId == 0) return null;
        var state = States.GetOrCreateValue(player);
        state.TreeId = areaState.TreeId;
        state.TreeAt = areaState.TreeAt;
        state.TreeReach = areaState.TreeReach;
        state.LockerId = areaState.LockerId;
        state.LockerAt = areaState.LockerAt;
        state.LockerReach = areaState.LockerReach;
        state.BrazierId = areaState.BrazierId;
        state.BrazierAt = areaState.BrazierAt;
        state.BrazierReach = areaState.BrazierReach;
        state.AcolyteArea = new WeakReference<GameArea>(player.Area);
        return state;
    }

    static async Task<HubState?> ResolveHubStateAsync(Player player)
    {
        var state = ResolveHubState(player);
        if (state is { BrazierId: not 0 }
            && HubAreas.TryGetValue(player.Area, out var areaState)
            && Volatile.Read(ref areaState.BrazierCollisionRegistered) == 0)
            await EnsureBrazierCollisionAsync(player, areaState);
        return state;
    }

    static async Task EnsureCoastIntroAsync(IModuleContext module, Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var startArea = player.Area;
        // Resolve persisted Coast intro state before allocating fresh IDs so late entrants after a hot-reload reuse
        // the existing blocker IDs and full room transforms.
        var areaState = ResolveCoastIntro(player) ?? CoastIntros.GetOrCreateValue(player.Area);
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

        // MudFlatsBlocker and MudFlatsBlockerExtras* have server_only = true: allocate shared locator IDs once per area
        // under lock, then send 0x02bb privately (Program.ViewOf scoped to player) to every co-op / re-entering player
        // without ChayulaNPCBarrierBurned. Only MudFlatsBlocker and MudFlatsBlockerExtras carry walk blockers;
        // MudFlatsBlockerExtrasNoBurn is visual-only (its .ot Positioned block has no blocking flag).
        CoastBlockerEntry[] blockers;
        bool needSendCreate = false;
        bool barrierBurned = player.Character.HasQuestFlag(QfBarrierBurned);
        lock (areaState.Gate)
        {
            if (!areaState.BlockersInitialized)
            {
                var blockerLocators = roomObjects.Where(o =>
                    o.Type is BreachTables.MudFlatsBlockerType
                        or MudFlatsBlockerExtrasNoBurnType or MudFlatsBlockerExtrasType).ToArray();
                if (areaState.BarrierAt == default && blockerLocators.Length > 0)
                {
                    var main = blockerLocators.FirstOrDefault(
                        o => o.Type == BreachTables.MudFlatsBlockerType) ?? blockerLocators[0];
                    areaState.BarrierAt = (main.X, main.Y);
                }
                foreach (var b in blockerLocators)
                {
                    bool blocking = b.Type != MudFlatsBlockerExtrasNoBurnType;
                    areaState.Blockers.Add(new(player.TakeObjectId(), b.Type, b.X, b.Y, b.Rotation,
                        !float.IsFinite(b.Z) ? null : b.Z, b.Model, b.Scale, b.Mirrored, blocking));
                }
                areaState.BlockersInitialized = true;
            }
            blockers = [.. areaState.Blockers];
            if (!barrierBurned && blockers.Length > 0 && !areaState.BlockerSentTo.Contains(player.Id))
                needSendCreate = true;
        }

        if (!barrierBurned && blockers.Length > 0)
        {
            bool sentAny = false;
            bool sentAll = true;
            foreach (var b in blockers)
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, startArea)) return;
                if (needSendCreate)
                {
                    var comps = BlockerComponents(b.Type);
                    var sm = BlockerStateMachine(b.Type);
                    if (comps is not null && sm is not null && QuestObject.CanSerialize(comps, true))
                    {
                        var blob = new QuestObject(b.X, b.Y, comps, b.Rotation, b.Z, b.Model)
                        {
                            StateMachine = sm,
                            Scale = float.IsFinite(b.Scale) && b.Scale > 0f ? b.Scale : 1f,
                            Flipped = b.Flipped,
                        }.Blob();
                        bool sent;
                        var prevView = Program.ViewOf.Value;
                        Program.ViewOf.Value = player;
                        try
                        {
                            uint typeHash = InstanceEntities.ObjectTypeHash(b.Type);
                            sent = await SendWorldCreate(player, b.Id,
                                () => InstanceEntities.CreateObject(b.Id, typeHash, blob),
                                $"0x02bb {b.Type.Split('/')[^1]} 0x{b.Id:x} at ({b.X}, {b.Y})",
                                wake: true, awaitBirth: false);
                        }
                        finally { Program.ViewOf.Value = prevView; }
                        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, startArea)) return;
                        if (sent) sentAny = true;
                        else sentAll = false;
                    }
                }
                if (b.Blocking)
                    player.SetObjectBlocker(b.Id, b.X, b.Y, 4, false, collisionRadius: null,
                        blocks: () => !player.Character.HasQuestFlag(QfBarrierBurned), phased: false);
            }
            if (needSendCreate && sentAny && sentAll
                && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, startArea))
                lock (areaState.Gate) areaState.BlockerSentTo.Add(player.Id);
        }
        PersistCoastIntro(player, areaState);
        // Note: QfNpcSeen is intentionally NOT set here so TickAsync both sets it AND triggers FirstWildCallout
        // even when the player spawns within 85 units of Ailith.
    }

    const string CoastIntroStateKey = "Breach.CoastIntro";

    static void PersistCoastIntro(Player player, CoastIntroState areaState)
    {
        if (player.Instance is not { } instance) return;
        (int X, int Y) npcAt, barrierAt;
        string blockers;
        lock (areaState.Gate)
        {
            if (!areaState.BlockersInitialized) return;
            npcAt = areaState.NpcAt;
            barrierAt = areaState.BarrierAt;
            blockers = string.Join(";", areaState.Blockers.Select(b =>
                $"{b.Id},{b.Type},{(b.Blocking ? 1 : 0)},{b.X},{b.Y}"));
        }
        instance.ContentState[CoastIntroStateKey] = $"{npcAt.X},{npcAt.Y}|{barrierAt.X},{barrierAt.Y}|{blockers}";
    }

    static void EnsureCoastNpcRecovered(Player player, CoastIntroState state)
    {
        lock (state.Gate)
            if (state.NpcByPlayer.ContainsKey(player.Id)) return;
        uint found = 0;
        lock (player.Npcs)
        {
            foreach (var (nid, npc) in player.Npcs)
                if (npc.Npc.Id == BreachTables.ChayulaFarmerFirstEncounterType)
                {
                    found = nid;
                    break;
                }
        }
        if (found != 0)
            lock (state.Gate) state.NpcByPlayer.TryAdd(player.Id, found);
    }

    static CoastIntroState? ResolveCoastIntro(Player player)
    {
        if (CoastIntros.TryGetValue(player.Area, out var existing))
        {
            EnsureCoastNpcRecovered(player, existing);
            return existing;
        }
        if (player.Instance is not { } instance
            || !instance.ContentState.TryGetValue(CoastIntroStateKey, out var saved))
            return null;
        var parts = saved.Split('|');
        if (parts.Length != 3) return null;
        var np = parts[0].Split(',');
        var bp = parts[1].Split(',');
        if (np.Length != 2 || bp.Length != 2
            || !int.TryParse(np[0], out int nx) || !int.TryParse(np[1], out int ny)
            || !int.TryParse(bp[0], out int bx) || !int.TryParse(bp[1], out int by))
            return null;

        var roomObjects = player.Layout.Level?.RoomObjects ?? [];
        var recovered = CoastIntros.GetOrCreateValue(player.Area);
        lock (recovered.Gate)
        {
            if (!recovered.BlockersInitialized)
            {
                recovered.NpcAt = (nx, ny);
                recovered.BarrierAt = (bx, by);
                var usedRoomIdx = new HashSet<int>();
                foreach (var entry in parts[2].Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var f = entry.Split(',');
                    if (f.Length != 5 || !uint.TryParse(f[0], out uint id)
                        || !int.TryParse(f[3], out int x) || !int.TryParse(f[4], out int y))
                        continue;
                    string type = f[1];
                    bool blocking = f[2] == "1";
                    int matchIdx = -1;
                    for (int i = 0; i < roomObjects.Count; i++)
                        if (!usedRoomIdx.Contains(i) && roomObjects[i].Type == type
                            && roomObjects[i].X == x && roomObjects[i].Y == y)
                        {
                            matchIdx = i;
                            break;
                        }
                    if (matchIdx >= 0)
                    {
                        usedRoomIdx.Add(matchIdx);
                        var o = roomObjects[matchIdx];
                        recovered.Blockers.Add(new(id, type, o.X, o.Y, o.Rotation,
                            !float.IsFinite(o.Z) ? null : o.Z, o.Model, o.Scale, o.Mirrored, blocking));
                    }
                    else
                    {
                        recovered.Blockers.Add(new(id, type, x, y, 0f, null, null, 1f, false, blocking));
                    }
                }
                recovered.BlockersInitialized = true;
            }
        }
        EnsureCoastNpcRecovered(player, recovered);
        return recovered;
    }

    static IReadOnlyList<string>? BlockerComponents(string type) =>
        QuestObjectTypes.Find(type)?.Components
        ?? (type == MudFlatsBlockerExtrasType ? MudFlatsBlockerExtrasFallbackComponents : null);

    static StateMachineData? BlockerStateMachine(string type) => type switch
    {
        BreachTables.MudFlatsBlockerType => MudFlatsBlockerStates,
        MudFlatsBlockerExtrasNoBurnType => MudFlatsBlockerExtrasNoBurnStates,
        MudFlatsBlockerExtrasType => MudFlatsBlockerExtrasStates,
        _ => null,
    };

    static StateMachineData? AcolyteStateMachine(string type)
    {
        for (int i = 0; i < AcolyteMeditateSpecs.Length && i < AcolyteMeditateStates.Length; i++)
            if (AcolyteMeditateSpecs[i].Type == type) return AcolyteMeditateStates[i];
        return null;
    }

    static async Task<bool> SpawnPrivateAcolyteAsync(Player player, uint id, string type, int lqf,
        int x, int y, float rotation, float? z, string? model, int exists)
    {
        if (QuestObjectTypes.Find(type) is not { } info || AcolyteStateMachine(type) is not { } sm
            || !QuestObject.CanSerialize(info.Components, true))
            return false;
        string? overrideModel = string.IsNullOrEmpty(model) || model == info.AnimatedModel ? null : model;
        var blob = new QuestObject(x, y, info.Components, rotation, z, overrideModel)
        {
            StateMachine = sm.Set("exists", exists),
        }.Blob();
        bool sent;
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            sent = await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                $"0x02bb {type.Split('/')[^1]} 0x{id:x} at ({x}, {y}), exists={exists}",
                wake: true, awaitBirth: false);
        }
        finally { Program.ViewOf.Value = prevView; }
        if (!sent) return false;
        if (exists != 0 && info.Blocking)
            // AcolyteMeditateGather01..03 carry block_league_flag (stops phasing).
            player.SetObjectBlocker(id, x, y, Math.Max(1, info.Size), false, collisionRadius: null,
                blocks: () => player.Character.HasLeagueQuestFlag(lqf), phased: false);
        else
            player.RemoveBlocker(id);
        return true;
    }

    static async Task SyncAcolytesAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || PlayerOf(player).AreaId != HubAreaId) return;
        var startArea = player.Area;
        var startInstance = player.Instance;
        bool StillInArea() => !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Area, startArea) && ReferenceEquals(player.Instance, startInstance);

        if (await ResolveHubStateAsync(player) is not { } state) return;
        await state.AcolyteGate.WaitAsync();
        try
        {
            if (!StillInArea()) return;
            if (state.Acolytes.Count == 0) RecoverAcolytes(player, state);
            if (state.Acolytes.Count == 0) return;
            if (state.AcolyteArea is null || !state.AcolyteArea.TryGetTarget(out var area)
                || !ReferenceEquals(area, startArea))
                return;
            bool changed = false;
            for (int i = 0; i < state.Acolytes.Count; i++)
            {
                if (!StillInArea()) break;
                var a = state.Acolytes[i];
                int want = HasLeagueFlag(player, a.Lqf) ? 1 : 0;
                if (a.Id != 0 && want == a.Exists) continue;
                // AcolyteMeditateGather01..03 only run DisableRendering() in create_state_exists_0
                // (no on_state_exists_1), so recreate privately under a fresh id to reveal immediately.
                if (a.Id != 0)
                {
                    var prevView = Program.ViewOf.Value;
                    Program.ViewOf.Value = player;
                    try
                    {
                        await global::Game.TrySendWorldRemoval(player, a.Id,
                            $"0x02bd remove {a.Type.Split('/')[^1]} 0x{a.Id:x}");
                    }
                    finally { Program.ViewOf.Value = prevView; }
                    if (!StillInArea()) break;
                    player.RemoveBlocker(a.Id);
                }
                if (!StillInArea()) break;
                uint freshId = player.TakeObjectId();
                bool spawned = await SpawnPrivateAcolyteAsync(player, freshId, a.Type, a.Lqf, a.X, a.Y,
                    a.Rotation, a.Z, a.Model, want);
                if (!StillInArea()) break;
                state.Acolytes[i] = spawned
                    ? a with { Id = freshId, Exists = want }
                    : a with { Id = 0, Exists = 0 };
                changed = true;
            }
            if (changed && StillInArea()) PersistAcolytes(player, state);
        }
        finally { state.AcolyteGate.Release(); }
    }

    static async Task<bool> CallPrivateFunctionAsync(
        Player player, uint id, string function, params FunctionArg[] args)
    {
        if (id == 0 || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return false;
        byte[] packet = InstanceEntities.CallFunction(id, function, args);
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            return await SendWorldRecord(player, id, () => packet,
                $"0x0285 OutdoorBrazierOff 0x{id:x} {function}");
        }
        finally { Program.ViewOf.Value = prevView; }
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
        var sm = string.IsNullOrEmpty(stateName) ? states : states.Set(stateName, stateValue);
        var blob = new QuestObject(x, y, info.Components, rotation, z, overrideModel)
        {
            StateMachine = sm,
        }.Blob();
        string suffix = string.IsNullOrEmpty(stateName) ? "" : $", {stateName}={stateValue}";
        if (!await SendWorldCreate(modPlayer, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                $"0x02bb {type.Split('/')[^1]} 0x{id:x} at ({x}, {y}){suffix}"))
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
        if (id == 0 || states is null) return;
        var components = BlockerComponents(type);
        if (components is null) return;
        int index = -1;
        for (int i = 0; i < components.Count; i++)
            if (components[i] == "StateMachine") { index = i; break; }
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
        uint? hideoutLocker = HideoutLockerOf(player) is uint l && use.TargetId == l ? l : null;
        if (hideoutLocker is null && IsHideoutLockerDoodad(player, use.TargetId))
            hideoutLocker = use.TargetId;
        if (hideoutLocker is uint lockerId)
        {
            if (!await world.WalkUpToStation(lockerId, at)) return true;
            if (!player.Area.Objects.Has(lockerId)
                || (HideoutLockerOf(player) != lockerId && !IsHideoutLockerDoodad(player, lockerId)))
                return true;
            var hs = States.GetOrCreateValue(player);
            hs.LockerId = lockerId;
            hs.LockerAt = world.StationAt(lockerId) ?? player.Walk.Position(AreaTime(player));
            hs.LockerReach = 10;
            hs.LockerOpen = true;
            hs.IsHideoutLocker = true;
            global::Game.CloseBenchState(player);
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = BreachLocker.LockerWindow;
            player.ModuleWindowAnchor = (BreachLocker.LockerWindow, hs.LockerAt.X, hs.LockerAt.Y);
            await SetStateAsync(player, lockerId, BreachLocker.HideoutLockerType, HideoutLockerStates, "open", 1);
            await OpenLockerUiAsync(module, player, lockerId);
            return true;
        }

        if (modPlayer.AreaId != HubAreaId || await ResolveHubStateAsync(player) is not { } state) return false;

        // 2. Monastery Wombgift Locker.
        if (state.LockerId != 0 && use.TargetId == state.LockerId)
        {
            if (!await world.WalkUpTo(state.LockerAt.X, state.LockerAt.Y, state.LockerReach, at)) return true;
            state.LockerOpen = true;
            state.IsHideoutLocker = false;
            global::Game.CloseBenchState(player);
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
            global::Game.CloseBenchState(player);
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = TreeWindow;
            player.ModuleWindowAnchor = StandingAnchor(player, TreeWindow);
            await modPlayer.Send(InstanceWaypoints.OpenUi(TreeUiKind),
                $"0x007b open Genesis Tree (kind 0x{TreeUiKind:x2}) at TreeTree 0x{state.TreeId:x}");
            return true;
        }

        // 4. Courtyard Strange Flame brazier (OutdoorBrazierOff): cycles EasterEggLineOne..Seven, then disables.
        // OutdoorBrazierOff.ot disables targeting until PerClientActivation (LQF 638 ChayulaBackroomTreeSeen).
        if (state.BrazierId != 0 && use.TargetId == state.BrazierId)
        {
            if (!HasLeagueFlag(player, LqfBackroomTreeSeen)) return true;
            if (!await world.WalkUpTo(state.BrazierAt.X, state.BrazierAt.Y, state.BrazierReach, at)) return true;
            if (!HasLeagueFlag(player, LqfBackroomTreeSeen)) return true;
            if (!state.BrazierUsed)
            {
                state.BrazierUsed = true;
                bool sent = false;
                try
                {
                    int line = NextBrazierLine(modPlayer.Character);
                    sent = await CallPrivateFunctionAsync(player, state.BrazierId,
                        BrazierEasterEggLines[line], FunctionArg.Objects(player.Id));
                    if (sent)
                    {
                        RecordBrazierLine(modPlayer.Character, line);
                        await CallPrivateFunctionAsync(player, state.BrazierId, "disable");
                    }
                }
                finally
                {
                    if (!sent) state.BrazierUsed = false;
                }
            }
            return true;
        }

        return false;
    }

    /// <summary>Where the Monastery's Genesis Tree stands for spawning grown Wombgift rewards, or the player's current
    /// position outside the Monastery.</summary>
    public static (int X, int Y) TreeDropOrigin(Player player) =>
        ResolveHubState(player) is { TreeId: not 0 } state
            ? state.TreeAt
            : player.Walk.Position(AreaTime(player));

    /// <summary>Plays <c>TreeTree</c>'s <c>FruitGrown1..5</c> client function (<c>S→C 0x285</c>) with
    /// <c>arg1 = player.Id</c> (<c>IsLocalPlayer(arg1)</c>) when a Wombgift finishes growing in the Monastery.</summary>
    public static async Task NotifyFruitGrownAsync(Player player, int totalHarvested)
    {
        if (player.Closed || player.LeavingArea || PlayerOf(player).AreaId != HubAreaId) return;
        if (await ResolveHubStateAsync(player) is not { TreeId: not 0 } state) return;
        int maxFruit = Math.Clamp((CountTurnedInBodyParts(player) + 1) / 2, 1, FruitGrownFunctions.Length);
        int slot = ((Math.Max(1, totalHarvested) - 1) % maxFruit);
        string fn = FruitGrownFunctions[slot];
        await SendWorldRecord(PlayerOf(player), state.TreeId,
            InstanceEntities.CallFunction(state.TreeId, fn, FunctionArg.Objects(player.Id)),
            $"0x0285 TreeTree 0x{state.TreeId:x} {fn}");
        await SyncAcolytesAsync(player);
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
        if (player.Layout.Id == BreachEncounter.CoastAreaId
            && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
            && player.PlayerLife != 0 && !player.Character.HardcoreDeathRecorded)
        {
            var startArea = player.Area;
            bool InCoastArea() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, startArea);
            bool seen = player.Character.HasQuestFlag(QfNpcSeen);
            bool burned = player.Character.HasQuestFlag(QfBarrierBurned);
            if ((!seen || !burned) && ResolveCoastIntro(player) is { } coast)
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
                    if (!InCoastArea()) return;
                    await BreachTables.CallNpcFunction(player, npcId, "FirstWildCallout",
                        FunctionArg.Objects(player.Id));
                    if (!InCoastArea()) return;
                }
                long bdx = pos.X - barrierAt.X, bdy = pos.Y - barrierAt.Y;
                if (barrierAt != default && player.Character.HasQuestFlag(QfPowerGiven)
                    && !burned && bdx * bdx + bdy * bdy <= 22L * 22L
                    && !HardcoreProgressBlocked(player))
                {
                    (uint Id, string Type, bool Blocking)[] blockerEntries;
                    lock (coast.Gate)
                        blockerEntries = [.. coast.Blockers.Select(b => (b.Id, b.Type, b.Blocking))];
                    await SetTutorialFlagAsync(player, QfBarrierBurned);
                    if (!InCoastArea()) return;
                    await SetTutorialFlagAsync(player, QfGraftWildHeard);
                    if (!InCoastArea()) return;
                    if (npcId != 0)
                    {
                        await BreachTables.CallNpcFunction(player, npcId, "AilithBarrierBurnedComment",
                            FunctionArg.Objects(player.Id));
                        if (!InCoastArea()) return;
                    }
                    // Setting tutorial_complete=1 privately triggers doodad_firstfade.epk on MudFlatsBlocker and
                    // DisableRendering() on all MudFlatsBlockerExtras* pieces per player.
                    foreach (var (bid, btype, blocking) in blockerEntries)
                    {
                        if (!InCoastArea()) return;
                        if (blocking) player.RemoveBlocker(bid);
                        await SetStateAsync(player, bid, btype, BlockerStateMachine(btype),
                            "tutorial_complete", 1, privateView: true);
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
            if (ResolveCoastIntro(player) is { } ci)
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
                    await SendNpcPage(player, speaker, revision, talk, talk.FinishFlag);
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
                    await SendNpcPage(player, speaker, revision, talk, null);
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

        // 6. The Dreamer (NPC #779) backroom lore -> marks ChayulaBackroomTreeSeen (LQF 638) and lights the brazier.
        if (talk.Npc == NpcDreamer && !HasLeagueFlag(player, LqfBackroomTreeSeen))
        {
            await SetLeagueQuestFlags(player, [LqfBackroomTreeSeen]);
            if (await ResolveHubStateAsync(player) is { BrazierId: not 0 } hubState)
                await CallPrivateFunctionAsync(player, hubState.BrazierId, "PerClientActivation",
                    FunctionArg.Objects(player.Id));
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
