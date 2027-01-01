using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>
/// Kishara's Rest (<c>DeepwaterRooms#29</c> → <c>#30</c>), the two-phase encounter with Cressie, Tamed Behemoth
/// (<c>MonsterVarieties#10582</c>) and Velka, the Tide Witch (<c>MonsterVarieties#10583</c>), her drops, and the
/// Velka Bloodline (<c>Descendancy#15 Brinerot</c> via <c>VelkaDescensionObject</c>).
/// <para>Room <c>#29</c> (<c>Sand_CrashedShip_01.arm</c>, pre-imbuement / Chart): places the permanent
/// <c>VelkaFlameBarrier</c> (<c>Transitionable = 1</c>, blocked) and <c>VelkaPreFight</c> (<c>lantern = 1</c>);
/// approaching <c>VelkaWaterWallSeenTrigger</c> sets <c>QF 3612</c> (<c>DeepwaterSeeVelkaWaterWall</c>) and plays
/// <c>Velka_Taunt</c> (<c>active = 1</c>).</para>
/// <para>Room <c>#30</c> (<c>Sand_CrashedShip_Arena.arm</c>, imbued Voyage level ≥ 83): places
/// <c>VelkaFlameBarrierFight</c>, <c>ArenaTeleporter</c> (3.29.1 arena re-entry), <c>InvisibleLantern</c> (no-drown
/// safe zone), <c>VelkaPreFight</c>, left/right pool locators, and <c>VelkaDescensionObject</c> with its <c>.arm</c>
/// model override (<c>anchor_slam_descendency_object.ao</c>), with the invisible lantern's light task and
/// <c>CentreEelLocator</c> (its client trigger resets the boss music). Crossing into the arena seals the barrier,
/// activates <c>ArenaTeleporter</c>, sets <c>QF 3609</c> and starts VelkaPreFight's intro; Cressie then rises with her
/// Emerge under the NPC (<c>rider = 0</c>) and takes Velka (<c>rider = 1</c>) when it ends. At 60% Cressie life she plays
/// the three dismount actions, Velka leaves (<c>rider = 2</c>) and rises beside her with her own Emerge; the pool swap is
/// Cressie's leap. If Cressie dies first, Velka takes the storm-call stance and calls telegraphed Stormcall
/// (<c>GE#7789</c>) strikes (<c>eel_death = 1</c>). Velka's lines (DeepwaterVelka.Speech.cs) mark each beat. Defeating
/// both, once the last death clip has played, reopens the barrier, sets <c>QF 3608</c>,
/// <c>QF 3624</c> and <c>LQF 1886</c>, drops Velka's guaranteed unique, 8% <c>Coursing Current Support</c>, and
/// first-kill quest items, and activates <c>VelkaDescensionObject</c> (<c>enabled = 1, visible = 1</c>).</para>
/// </summary>
public static partial class DeepwaterVelka
{
    /// <summary><c>DeepwaterRooms</c> row <c>29</c> (<c>SandyCrashedShip1</c>, pre-imbuement barrier) and row <c>30</c>
    /// (<c>SandyCrashedShipArena</c>, boss arena).</summary>
    public const int BarrierRoom = 29, ArenaRoom = 30;
    /// <summary>Minimum area level for Kishara's Rest (<c>#29</c>) on Sandy Charts and for the imbued Voyage boss arena (<c>#30</c>).</summary>
    public const int MinChartRoomLevel = 81, MinArenaLevel = 83;

    // Room #29 / #30 object metadata types (Sand_CrashedShip_01.arm & Sand_CrashedShip_Arena.arm).
    public const string WaterWallTriggerType = "Metadata/MiscellaneousObjects/Deepwater/VelkaWaterWallSeenTrigger";
    public const string BarrierType = "Metadata/NPC/League/Deepwater/VelkaFlameBarrier";
    public const string FightBarrierType = "Metadata/NPC/League/Deepwater/VelkaFlameBarrierFight";
    public const string PreFightType = "Metadata/NPC/League/Deepwater/VelkaPreFight";
    public const string ArenaTeleporterType = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/ArenaTeleporter";
    public const string InvisibleLanternType = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/InvisibleLantern";
    public const string DescensionObjectType = "Metadata/MiscellaneousObjects/Descendancy/VelkaDescensionObject";
    public const string RightEelLocatorType = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/RightEelLocator";
    public const string LeftEelLocatorType = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/LeftEelLocator";
    public const string CentreEelLocatorType = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/CentreEelLocator";
    /// <summary>Room <c>#29</c>'s lantern before the barrier (<c>server_only</c>: it exists only if the server creates it).</summary>
    public const string PrePlacedLanternType = "Metadata/Terrain/Leagues/Deepwater/Objects/PrePlacedLantern";
    /// <summary>The <c>.arm</c> model of <c>CentreEelLocator</c> and <c>PrePlacedLantern</c> (their <c>.ot</c> defaults are a
    /// placeholder chicken and a ghost-flame staff).</summary>
    public const string BlankModel = "Metadata/Effects/misc/blank.ao";

    // Exact .ao model paths from Sand_CrashedShip_01.arm & Sand_CrashedShip_Arena.arm (VelkaDescensionObject MUST override
    // its .ot default SareshBloodlineAscendancy.ao; Barrier/PreFight have no animated_object on their .ot).
    public const string BarrierModel = "Metadata/Effects/Spells/monsters_effects/League_Deepwater/DeepwaterBoss/arenaBarrier.ao";
    public const string PreFightModel = "Metadata/Monsters/LeagueDeepwater/DeepwaterBoss/DeepwaterBossNoClaws.ao";
    public const string DescensionModel = "Metadata/Monsters/LeagueDeepwater/DeepwaterBoss/anchor_slam_descendency_object.ao";
    public const string TeleporterModel = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/generic_cylinder_deepwater_arena.ao";
    public const string InvisibleLanternModel = "Metadata/Terrain/Leagues/Deepwater/Objects/DeepwaterBossArena/DeepwaterBossArenaBlank.ao";

    /// <summary>Boss <c>MonsterVarieties</c> rows and metadata paths.</summary>
    public const int CressieRow = 10582, VelkaRow = 10583;
    public const string CressieVariety = "Metadata/Monsters/DeepwaterLeague/EelBoss";
    public const string VelkaVariety = "Metadata/Monsters/DeepwaterLeague/EelBossRider";
    /// <summary><c>GrantedEffects#7789</c> (<c>GSEelBossStormcallLightningBolt</c>): Velka's Cressie-death enrage strikes.</summary>
    public const int StormcallEffect = 7789;
    /// <summary>Cressie's scripted actions (<c>GrantedEffects</c> rows of <c>MonsterVarieties#10582</c>, EmptyActionSpell):
    /// the pool leap (<c>SliceAndDice</c> → <c>phase1_leap_01</c>) and the three dismount steps (<c>LayTrap</c> →
    /// <c>transition_start_01</c>, <c>Backstab</c> → <c>transition_end_01</c>, <c>OffBackstab</c> → <c>transition_end_02</c>).</summary>
    public const int PoolSwapEffect = 8421, DismountStartEffect = 8422, DismountMiddleEffect = 8423, DismountEndEffect = 8424;

    // QuestFlags (Quest#211 Turning the Tide & quest items).
    public const string WaterWallSeenFlag = "DeepwaterSeeVelkaWaterWall";         // QF 3612
    public const string VesperPowerGivenFlag = "DeepwaterVesperPowerGiven";       // QF 3610
    public const string VelkaSeenFlag = "DeepwaterVelkaSeen";                     // QF 3609
    public const string VelkaDefeatedJustNowFlag = "DeepwaterVelkaDefeatedJustNow"; // QF 3608
    public const string VelkaDefeatedFlag = "DeepwaterVelkaDefeated";             // QF 3624
    public const string HaveBossAllflameFlag = "HaveDeepwaterBossAllflame";       // QF 3607
    public const string HaveUpgradePiece5Flag = "HaveDeepwaterUpgradeItem5";      // QF 3567
    public const string HaveQuestDucat3Flag = "HaveDeepwaterQuestDucat3";         // QF 3631

    // LeagueQuestFlags.
    public const int UpgradePiece5TurnedInLeagueFlag = 1828;     // TurnInDeepwaterUpgradeItem5
    public const int VelkaFlameGivenLeagueFlag = 1885;           // DeepwaterVelkaFlameGiven
    public const int VelkaKilledLeagueFlag = 1886;               // DeepwaterVelkaKilled
    public const int VesperPowerGivenLeagueFlag = 1889;          // DeepwaterVesperPowerGivenLeague

    /// <summary>Velka Bloodline (<c>Descendancy#15 Brinerot</c>).</summary>
    public const string BloodlineId = "Brinerot";
    public const byte BloodlineRow = 15;

    // Boss drops (BaseItemTypes & Mods).
    public const string CoursingCurrentSupportId = "Metadata/Items/Gems/SupportGemCrustaceousGrasp"; // #2457
    public const string BossAllflameId = "Metadata/Items/QuestItems/BossAllflameDeepwater";          // #1537
    public const string ForbiddenScriptureId = "Metadata/Items/QuestItems/Deepwater/DeepwaterUpgradePiece5"; // #5430
    public const string TsoathaDucatId = "Metadata/Items/QuestItems/Deepwater/DeepwaterQuestDucat3"; // #5433
    public const string PearlSupportTwoModId = "UniquePearlSupportTwo";                              // Mods#40344

    /// <summary>Guaranteed Velka unique drop weights (sum = 100; ignores IIQ/IIR). <c>Stormblood</c> splits across
    /// Sapphire Flask (8%) and Topaz Flask (8%); <c>Pearl of Tsoatha</c> (14%) rolls 10/14 1-support and 4/14 2-support.</summary>
    public static readonly (string Name, int Weight)[] UniqueDropWeights =
    [
        ("Seablister", 35),
        ("The Crustacean's Call", 35),
        ("Stormblood Sapphire Flask", 8),
        ("Stormblood Topaz Flask", 8),
        ("Pearl of Tsoatha", 14),
    ];

    /// <summary>Independent chance (%) for Velka to drop <c>Coursing Current Support</c> (ignores IIQ/IIR).</summary>
    public const int CoursingCurrentChancePercent = 8;

    // G: trigger distances, phase timings, pool swap cadence, and enrage stormcall parameters.
    const int WaterWallTriggerRange = 45;     // G: proximity to VelkaWaterWallSeenTrigger in Room #29
    const int ArenaEngageRange = 55;          // G: proximity to CentreEelLocator to start the fight in Room #30
    const int ArenaSafeMinRadius = 120;       // G: covers entire arena from barrier (410,363) to altar (478,527) around InvisibleLantern (446,456)
    const int DismountThresholdPercent = 60;  // Cressie HP % that triggers Phase 2 dismount
    // G: VelkaPreFight's prefight_start_01 before Cressie rises (its splash event is at 4.92 s; the clip length is not in
    // client.db), after which the NPC's queued prefight_end_01 runs with Cressie's Emerge (prefight_end_01, 5.67 s).
    const double IntroSeconds = 5.0;
    const double CressieEmergeFallback = 5.67;   // monster_contact_clips 2512 Emerge, used when the table lacks it
    const double VelkaEmergeFallback = 6.83;     // monster_contact_clips 2513 Emerge
    const double DismountSeconds = 1.5;       // G: dismount beat when the transition actions cannot be played
    const double VelkaDeathSeconds = 4.0;     // monster_contact_clips 2513 Death (death_01)
    const double CressieDeathSeconds = 3.33;  // monster_contact_clips 2512 Death (death_01)
    const int CressieHeight = 11;             // G: the `height` state (SetHeight), VelkaPreFight's z on the same pool in the .arm
    const double VelkaSpawnOffset = 14;       // G: cells from Cressie toward the arena centre where Velka rises
    const double PoolSwapInterval = 14.0;     // G: Cressie pool swap cooldown between Right and Left locators
    const double EnrageGraceSeconds = 3.0;    // G: bounded invulnerable stormcall burst on Cressie death (never soft-locks)
    const double StormcallInterval = 3.5;     // G: cadence between enrage stormcall strikes
    const double StormcallTelegraph = 1.0;    // G: delay between stormcall cast and ground hit
    const double StormcallRadius = 18.0;      // G: hit radius of GSEelBossStormcallLightningBolt
    const int MaxPendingStormcalls = 3;       // G: cap concurrent pending strikes
    const int BarrierHalfWidth = 14;          // G: server walk-barrier half-width along arenaBarrier.ao
    const int BarrierHalfThickness = 2;       // G: server walk-barrier half-thickness

    public enum ArenaPhase { Waiting, Intro, Emerging, Phase1, Dismounting, Phase2, Enrage, Victory, Defeated }

    sealed class PlacedObj
    {
        public required uint Id { get; init; }
        public required string Type { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required float Rotation { get; init; }
        public float? Height { get; init; }
        public float Scale { get; init; } = 1f;
        public string? Model { get; init; }
    }

    sealed class BarrierState
    {
        public required DeepwaterBoard.Cell Cell { get; init; }
        public required (int X, int Y) TriggerAt { get; init; }
        public required PlacedObj Barrier { get; init; }
        public required PlacedObj PreFight { get; init; }
        public PlacedObj? Lantern { get; init; }
        public volatile bool Seen;
    }

    sealed class ArenaState
    {
        public required DeepwaterBoard.Cell Cell { get; init; }
        public required PlacedObj Barrier { get; init; }
        public required PlacedObj Teleporter { get; init; }
        public required PlacedObj InvisibleLantern { get; init; }
        public required PlacedObj PreFight { get; init; }
        public required PlacedObj Altar { get; init; }
        public required PlacedObj RightPool { get; init; }
        public required PlacedObj LeftPool { get; init; }
        public required PlacedObj CentreLocator { get; init; }
        public required (int X, int Y) Centre { get; init; }

        public volatile ArenaPhase Phase = ArenaPhase.Waiting;
        public bool PreFightRemoved;
        public bool AltarEnabled;
        public uint CressieId;
        public uint VelkaId;
        public bool CressieDead;
        public bool VelkaDead;
        public int CressiePool = 2; // 2 = Right, 1 = Left
        public double IntroEndsAt;
        public double EmergeEndsAt;
        public double DismountEndsAt;
        // The dismount's step (0 start clip, 1 middle clip + Velka rises, 2 end clip, 3 done) and when the next begins.
        public int DismountStep;
        public double DismountNextAt;
        public double NextPoolSwapAt;
        // A pool leap in flight: where Cressie lands (1 Left, 2 Right; 0 none) and when.
        public int PoolSwapTo;
        public double PoolSwapLandAt;
        public double EnrageGraceEndsAt;
        public bool EnrageGraceCleared;
        public double NextStormcallAt;
        public double VictoryAt;
        public (int X, int Y) LastKillAt;
        public readonly List<(double HitAt, int X, int Y, uint Marker)> PendingStormcalls = [];
        // Players whose death in the arena Velka already remarked on (by player id, cleared when they live again).
        public readonly HashSet<uint> DeadNoted = [];
        // Combat barks: per-pool cooldowns and the gap between any two (area time).
        public readonly Lock BarkGate = new();
        public readonly Dictionary<string, double> BarkReadyAt = new(StringComparer.Ordinal);
        public double NextBarkAt;

        public bool BarrierClosed => Phase is ArenaPhase.Intro or ArenaPhase.Emerging or ArenaPhase.Phase1 or ArenaPhase.Dismounting
            or ArenaPhase.Phase2 or ArenaPhase.Enrage or ArenaPhase.Victory;

        public bool Contains((int X, int Y) at)
        {
            int radius = Math.Max(DeepwaterConstants.BaseLanternRadius, ArenaSafeMinRadius);
            return Near(at, (InvisibleLantern.X, InvisibleLantern.Y), radius)
                || (Phase != ArenaPhase.Waiting && Cell.Contains(at));
        }
    }

    sealed class EncounterState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public BarrierState? Barrier;
        public ArenaState? Arena;
    }

    static readonly ConditionalWeakTable<DeepwaterRun, EncounterState> Encounters = new();

    static Dictionary<string, StateMachineData?> States = [];
    static HashSet<uint> QuestDropHashes = [];

    public static void LoadGameData()
    {
        States = DeepwaterLoot.StatesOf(
            new HashSet<string>(StringComparer.Ordinal)
            {
                PreFightType, ArenaTeleporterType, InvisibleLanternType, DescensionObjectType,
                RightEelLocatorType, LeftEelLocatorType, CentreEelLocatorType,
            });
        DeepwaterBossActions.LoadGameData([CressieVariety, VelkaVariety, DeepwaterFairgraves.FairgravesVariety, DeepwaterFairgraves.CrewVariety]);
        LoadSpeech();
        DeepwaterFairgraves.LoadGameData();
        QuestDropHashes =
        [
            InstanceEntities.ObjectTypeHash(BossAllflameId),
            InstanceEntities.ObjectTypeHash(ForbiddenScriptureId),
            InstanceEntities.ObjectTypeHash(TsoathaDucatId),
        ];
    }

    static bool HasLeagueFlag(Player player, int flag)
    {
        lock (player.Character.LeagueQuestFlags)
            return player.Character.LeagueQuestFlags.Contains(flag);
    }

    static bool Near((int X, int Y) a, (int X, int Y) b, double distance)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy <= distance * distance;
    }

    static QuestObjectTypes.Info? Info(string type)
    {
        if (QuestObjectTypes.Find(type) is not { } info) return null;
        bool hasSm = States.GetValueOrDefault(type) is not null || info.Components.Contains("StateMachine");
        return QuestObject.CanSerialize(info.Components, hasSm) ? info : null;
    }

    static StateMachineData? BaseStates(string type) =>
        States.GetValueOrDefault(type) ?? (QuestObjectTypes.Find(type)?.Components.Contains("StateMachine") == true
            ? new StateMachineData([], 0) : null);

    // ---- eligibility & pure helpers (public for Part 3 & Gateway tests) ----

    /// <summary>Whether this player may enter the imbued Kishara's Rest boss arena (<c>#29 → #30</c>) in a Voyage at
    /// <paramref name="areaLevel"/>: requires level ≥ 83 and Vesper's barrier power (<c>LQF 1889</c> or <c>QF 3610</c>).</summary>
    public static bool CanEnterArena(Player player, int areaLevel) =>
        areaLevel >= MinArenaLevel
        && (HasLeagueFlag(player, VesperPowerGivenLeagueFlag) || ClientHasQuestFlag(player, VesperPowerGivenFlag));

    /// <summary>Rolls one guaranteed Velka unique name from <see cref="UniqueDropWeights"/> (ignores IIQ/IIR).</summary>
    public static string RollVelkaUniqueName(Random random)
    {
        int total = 0;
        for (int i = 0; i < UniqueDropWeights.Length; i++) total += UniqueDropWeights[i].Weight;
        int roll = random.Next(Math.Max(1, total));
        for (int i = 0; i < UniqueDropWeights.Length; i++)
        {
            if ((roll -= UniqueDropWeights[i].Weight) < 0) return UniqueDropWeights[i].Name;
        }
        return UniqueDropWeights[^1].Name;
    }

    /// <summary>Creates a Velka unique item by name, resolving <c>Stormblood Sapphire Flask</c> vs
    /// <c>Stormblood Topaz Flask</c> and applying <c>Pearl of Tsoatha</c>'s 10/14 1-support vs 4/14 2-support split
    /// (stripping <c>UniquePearlSupportTwo</c> on the 1-support roll).</summary>
    public static Item? CreateVelkaUnique(UniqueCatalog uniques, ItemCatalog items, string uniqueName, Random random,
        bool? twoSupportPearl = null)
    {
        if (uniques.Find(uniqueName) is not { } def) return null;
        if (uniques.Create(def, random) is not { } item) return null;
        if (def.Name.Equals("Pearl of Tsoatha", StringComparison.OrdinalIgnoreCase))
        {
            bool keepTwo = twoSupportPearl ?? random.Next(14) < 4;
            if (!keepTwo && items.Mods.ById(PearlSupportTwoModId) is { } secondSupport)
            {
                var filtered = item.Mods.Where(m => m.Hash != secondSupport.Hash).ToList();
                if (filtered.Count != item.Mods.Count) item = item with { Mods = filtered };
            }
        }
        return item;
    }

    /// <summary>Whether <paramref name="item"/> is one of Velka's non-Dredge first-kill quest drops (or any quest item
    /// that must not be marked Dredge on pickup).</summary>
    public static bool IsQuestDrop(ItemCatalog catalog, Item item) =>
        QuestDropHashes.Contains(item.TypeHash)
        || (catalog.ByHash(item.TypeHash) is { } bt && bt.Components.Contains("Quest"));

    /// <summary>Syncs Velka's quest-item flags (<c>QF 3607</c> for <c>Velka's Allflame</c>,
    /// <c>QF 3567</c> for <c>Forbidden Scripture</c>, <c>QF 3631</c> for <c>Ducat of Tsoatha's Gift</c>) from the
    /// player's carried inventories.</summary>
    public static async Task SyncVelkaQuestFlags(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        uint allflameHash = InstanceEntities.ObjectTypeHash(BossAllflameId);
        uint scriptureHash = InstanceEntities.ObjectTypeHash(ForbiddenScriptureId);
        uint ducatHash = InstanceEntities.ObjectTypeHash(TsoathaDucatId);
        bool hasAllflame = false, hasScripture = false, hasDucat = false;
        foreach (var (_, entry) in QuestItems.Carried(ItemsOf(player)))
        {
            uint h = entry.Item.TypeHash;
            if (h == allflameHash) hasAllflame = true;
            else if (h == scriptureHash) hasScripture = true;
            else if (h == ducatHash) hasDucat = true;
        }

        List<string>? qfOn = null, qfOff = null;
        void WantQf(string flag, bool want)
        {
            bool has = player.Character.HasQuestFlag(flag);
            if (want && !has) (qfOn ??= []).Add(flag);
            else if (!want && has) (qfOff ??= []).Add(flag);
        }
        WantQf(HaveBossAllflameFlag, hasAllflame && !HasLeagueFlag(player, VelkaFlameGivenLeagueFlag));
        WantQf(HaveUpgradePiece5Flag, hasScripture && !HasLeagueFlag(player, UpgradePiece5TurnedInLeagueFlag));
        WantQf(HaveQuestDucat3Flag, hasDucat);

        if (qfOn is null && qfOff is null) return;
        if (qfOn is not null) await SetQuestFlags(player, qfOn, on: true);
        if (qfOff is not null) await SetQuestFlags(player, qfOff, on: false);
    }

    /// <summary>Sets <c>Velka's Allflame</c> pickup flag (<c>QF 3607</c>) when a player picks up
    /// <see cref="BossAllflameId"/>.</summary>
    public static async Task OnQuestItemPickup(IModuleContext module, Player player, Item item)
    {
        if (item.TypeHash == InstanceEntities.ObjectTypeHash(BossAllflameId))
        {
            if (!ClientHasQuestFlag(player, HaveBossAllflameFlag))
            {
                await SetQuestFlags(player, [HaveBossAllflameFlag]);
                await SayAllflameRetrieved(player);
            }
            module.Log($"{CharacterName(player)}: picked up Velka's Allflame (QF 3607)");
        }
    }

    // ---- plan & spawn ----

    /// <summary>Plans Kishara's Rest (<c>#29</c> barrier or <c>#30</c> arena) once at <c>StartRun</c> when the run's
    /// board contains either room. Zero cost when absent.</summary>
    internal static void Plan(Player player, DeepwaterRun run, Action<string> log)
    {
        var barrierCell = run.Board.Cells.FirstOrDefault(c => c.Room == BarrierRoom);
        var arenaCell = run.Board.Cells.FirstOrDefault(c => c.Room == ArenaRoom);
        if (barrierCell is null && arenaCell is null) return;

        var roomObjects = player.Layout.Level?.RoomObjects ?? [];
        var enc = new EncounterState();

        if (barrierCell is not null)
        {
            var trigger = FindOrPlace(roomObjects, barrierCell, WaterWallTriggerType, 316, 251, 0f, null, null);
            var barrier = FindOrPlaceObj(player, roomObjects, barrierCell, BarrierType, 420, 359, -0.458992f, -96f, BarrierModel, forceModel: false);
            var preFight = FindOrPlaceObj(player, roomObjects, barrierCell, PreFightType, 477, 428, -1.61045f, 15.625f, PreFightModel, forceModel: false);
            // Sand_CrashedShip_01.arm: PrePlacedLantern at (434, 414) with the blank model (an unseen light with its
            // DeepwaterLantern minimap icon in front of the barrier).
            var lantern = FindOrPlaceObj(player, roomObjects, barrierCell, PrePlacedLanternType, 434, 414, 0f, null, BlankModel, forceModel: true);
            enc.Barrier = new BarrierState
            {
                Cell = barrierCell,
                TriggerAt = (trigger.X, trigger.Y),
                Barrier = barrier,
                PreFight = preFight,
                Lantern = Info(PrePlacedLanternType) is not null ? lantern : null,
            };
            log($"Allflame Kishara's Rest (#29 barrier): trigger ({trigger.X}, {trigger.Y}), barrier 0x{barrier.Id:x} at ({barrier.X}, {barrier.Y}), VelkaPreFight 0x{preFight.Id:x} at ({preFight.X}, {preFight.Y}), PrePlacedLantern 0x{lantern.Id:x} at ({lantern.X}, {lantern.Y})");
        }

        if (arenaCell is not null)
        {
            var barrier = FindOrPlaceObj(player, roomObjects, arenaCell, FightBarrierType, 410, 363, -0.444627f, null, BarrierModel, forceModel: false);
            var teleporter = FindOrPlaceObj(player, roomObjects, arenaCell, ArenaTeleporterType, 411, 343, 2.79516f, null, TeleporterModel, forceModel: false);
            var lantern = FindOrPlaceObj(player, roomObjects, arenaCell, InvisibleLanternType, 446, 456, -0.395142f, null, InvisibleLanternModel, forceModel: false);
            var preFight = FindOrPlaceObj(player, roomObjects, arenaCell, PreFightType, 481, 433, -2.01426f, 11f, PreFightModel, forceModel: false);
            // CRITICAL: VelkaDescensionObject.ot defaults to SareshBloodlineAscendancy.ao; always pass the .arm override!
            var altar = FindOrPlaceObj(player, roomObjects, arenaCell, DescensionObjectType, 478, 527, -0.219186f, -12f, DescensionModel, forceModel: true);
            var rightPool = FindOrPlaceObj(player, roomObjects, arenaCell, RightEelLocatorType, 481, 433, 0f, 20f, null, forceModel: false);
            var leftPool = FindOrPlaceObj(player, roomObjects, arenaCell, LeftEelLocatorType, 407, 466, 0f, 20f, null, forceModel: false);
            // CentreEelLocator (blank model, z 11): its client ProximityTrigger resets the DeepwaterBoss music parameter.
            var centre = FindOrPlaceObj(player, roomObjects, arenaCell, CentreEelLocatorType, 449, 471, -0.404933f, 11f, BlankModel, forceModel: true);
            enc.Arena = new ArenaState
            {
                Cell = arenaCell,
                Barrier = barrier,
                Teleporter = teleporter,
                InvisibleLantern = lantern,
                PreFight = preFight,
                Altar = altar,
                RightPool = rightPool,
                LeftPool = leftPool,
                CentreLocator = centre,
                Centre = (centre.X, centre.Y),
                LastKillAt = (centre.X, centre.Y),
            };
            log($"Allflame Kishara's Rest (#30 arena): barrier 0x{barrier.Id:x} at ({barrier.X}, {barrier.Y}), teleporter 0x{teleporter.Id:x} at ({teleporter.X}, {teleporter.Y}), lantern ({lantern.X}, {lantern.Y}), centre ({centre.X}, {centre.Y}), altar 0x{altar.Id:x} at ({altar.X}, {altar.Y})");
        }

        Encounters.AddOrUpdate(run, enc);
    }

    static (int X, int Y, float Rotation, float? Height, float Scale, string? Model) FindOrPlace(
        IReadOnlyList<PlacedTileObject> roomObjects, DeepwaterBoard.Cell cell, string type,
        float fallbackX, float fallbackY, float fallbackRot, float? fallbackZ, string? fallbackModel)
    {
        for (int i = 0; i < roomObjects.Count; i++)
        {
            var o = roomObjects[i];
            if (o.Type == type && cell.Contains((o.X, o.Y)))
            {
                float? z = float.IsNaN(o.Z) ? fallbackZ : o.Z;
                float scale = o.Scale > 0f && !float.IsNaN(o.Scale) ? o.Scale : 1f;
                string? model = string.IsNullOrEmpty(o.Model) ? fallbackModel : o.Model;
                return (o.X, o.Y, o.Rotation, z, scale, model);
            }
        }
        var (px, py, angle) = AreaObjects.Place(cell.Placed, fallbackX, fallbackY, fallbackRot);
        return (px, py, angle, fallbackZ, 1f, fallbackModel);
    }

    static PlacedObj FindOrPlaceObj(Player player, IReadOnlyList<PlacedTileObject> roomObjects, DeepwaterBoard.Cell cell,
        string type, float fallbackX, float fallbackY, float fallbackRot, float? fallbackZ, string? fallbackModel, bool forceModel)
    {
        var (x, y, rot, z, scale, model) = FindOrPlace(roomObjects, cell, type, fallbackX, fallbackY, fallbackRot, fallbackZ, fallbackModel);
        var info = QuestObjectTypes.Find(type);
        string? effectiveModel = forceModel
            ? (string.IsNullOrEmpty(model) ? fallbackModel : model)
            : (info is { OwnModel: true } && (string.IsNullOrEmpty(model) || model == info.AnimatedModel) ? null : model);
        return new PlacedObj
        {
            Id = player.TakeObjectId(),
            Type = type,
            X = x,
            Y = y,
            Rotation = rot,
            Height = z,
            Scale = scale,
            Model = effectiveModel,
        };
    }

    /// <summary>Creates Kishara's Rest objects on <paramref name="player"/> at entry/re-entry in their current state.</summary>
    internal static async Task Show(Player player, DeepwaterRun run)
    {
        if (!Encounters.TryGetValue(run, out var enc)) return;
        await enc.Gate.WaitAsync();
        try
        {
            if (enc.Barrier is { } b)
            {
                await CreateObject(player, b.Barrier, transitionState: 1, blocked: true, states: null, hideMinimap: false);
                SetBarrierCells(player, b.Barrier, blocked: true);
                var pfStates = BaseStates(PreFightType)?.Set("active", b.Seen ? 1 : 0).Set("lantern", 1);
                await CreateObject(player, b.PreFight, transitionState: 1, blocked: false, states: pfStates, hideMinimap: true);
                if (b.Lantern is { } pre)
                {
                    await CreateObject(player, pre, transitionState: 1, blocked: false, states: null, hideMinimap: false,
                        tasks: LightTask(player, pre));
                    if (Info(PrePlacedLanternType) is { Blocking: true } preInfo)
                        player.SetObjectBlocker(pre.Id, pre.X, pre.Y, Math.Max(1, preInfo.Size), preInfo.ActorOrChest,
                            collisionRadius: null, blocks: null, phased: true);
                }
            }

            if (enc.Arena is { } a)
            {
                bool closed = a.BarrierClosed;
                await CreateObject(player, a.Barrier, transitionState: (byte)(closed ? 2 : 1), blocked: closed, states: null, hideMinimap: false);
                SetBarrierCells(player, a.Barrier, blocked: closed);

                var tpStates = BaseStates(ArenaTeleporterType)?.Set("active", closed ? 1 : 0);
                await CreateObject(player, a.Teleporter, transitionState: 1, blocked: false, states: tpStates, hideMinimap: !closed);

                // The arena's light for the client: the DeepwaterLantern task normal lanterns carry, lit at full radius.
                var lanternStates = BaseStates(InvisibleLanternType);
                await CreateObject(player, a.InvisibleLantern, transitionState: 1, blocked: false, states: lanternStates, hideMinimap: true,
                    tasks: LightTask(player, a.InvisibleLantern));

                var centreStates = BaseStates(CentreEelLocatorType);
                await CreateObject(player, a.CentreLocator, transitionState: 1, blocked: false, states: centreStates, hideMinimap: true);

                var rightStates = BaseStates(RightEelLocatorType)?.Set("splash", closed && !a.CressieDead && a.CressiePool == 2 ? 1 : 0);
                await CreateObject(player, a.RightPool, transitionState: 1, blocked: false, states: rightStates, hideMinimap: true);

                var leftStates = BaseStates(LeftEelLocatorType)?.Set("splash", closed && !a.CressieDead && a.CressiePool == 1 ? 1 : 0);
                await CreateObject(player, a.LeftPool, transitionState: 1, blocked: false, states: leftStates, hideMinimap: true);

                if (!a.PreFightRemoved)
                {
                    bool started = a.Phase is ArenaPhase.Intro or ArenaPhase.Emerging;
                    int pfActive = started ? 2 : 0;
                    int pfLantern = started ? 2 : 1;
                    var pfStates = BaseStates(PreFightType)?.Set("active", pfActive).Set("lantern", pfLantern);
                    await CreateObject(player, a.PreFight, transitionState: 1, blocked: false, states: pfStates, hideMinimap: true);
                }

                var altarStates = BaseStates(DescensionObjectType)
                    ?.Set("enabled", a.AltarEnabled ? 1 : 0)
                    .Set("visible", a.AltarEnabled ? 1 : 0);
                await CreateObject(player, a.Altar, transitionState: 1, blocked: false, states: altarStates, hideMinimap: !a.AltarEnabled);
                if (a.AltarEnabled && Info(DescensionObjectType) is { Blocking: true } altarInfo)
                    player.SetObjectBlocker(a.Altar.Id, a.Altar.X, a.Altar.Y, Math.Max(1, altarInfo.Size), altarInfo.ActorOrChest,
                        collisionRadius: null, blocks: null, phased: true);
            }
        }
        finally { enc.Gate.Release(); }
    }

    /// <summary>The <c>DeepwaterLantern</c> light task (<see cref="DeepwaterConstants.LanternTask"/>) with the data a newly
    /// placed lantern carries (<c>DeepwaterLanterns.TryAdd</c>: a 1, rate 0, b 1, rate 0, full radius for good).</summary>
    static IReadOnlyList<(ushort Id, byte[] Data)> LightTask(Player player, PlacedObj o) =>
        [(DeepwaterConstants.LanternTask, new DeepwaterRun.Lantern(o.Id, o.X, o.Y, 1, 0, 1, 0, AreaTime(player), 0, 0).TaskData())];

    static async Task CreateObject(Player player, PlacedObj o, byte transitionState, bool blocked, StateMachineData? states, bool hideMinimap,
        IReadOnlyList<(ushort Id, byte[] Data)>? tasks = null)
    {
        if (Info(o.Type) is not { } info) return;
        var obj = new QuestObject(o.X, o.Y, info.Components, o.Rotation, o.Height, o.Model,
            TransitionState: transitionState, Blocked: blocked)
        {
            Scale = o.Scale,
            StateMachine = states,
            HideMinimapIcon = hideMinimap,
            Tasks = tasks ?? [],
        };
        var modPlayer = PlayerOf(player);
        if (!await global::Game.SendWorldCreate(modPlayer, o.Id,
            InstanceEntities.CreateObject(o.Id, InstanceEntities.ObjectTypeHash(o.Type), obj.Blob()),
            $"0x02bb Allflame Velka {o.Type.Split('/')[^1]} 0x{o.Id:x} at ({o.X}, {o.Y})"))
            return;
        await global::Game.SendWorldRecord(modPlayer, o.Id, InstanceProtocol.EnterWakeZone(o.Id));
    }

    static async Task SendObjectStates(Player player, PlacedObj o, StateMachineData states, string what)
    {
        if (Info(o.Type) is not { } info) return;
        int index = info.Components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        await global::Game.SendWorldRecord(PlayerOf(player), o.Id, InstanceEntities.StateMachineUpdate(o.Id, (byte)index, states),
            $"0x02bc Allflame Velka {o.Type.Split('/')[^1]} 0x{o.Id:x}: {what}");
    }

    static async Task SetFightBarrier(Player player, PlacedObj barrier, bool closed)
    {
        if (Info(barrier.Type) is not { } info) return;
        int tIdx = QuestObject.TransitionableIndex(info.Components);
        byte state = (byte)(closed ? 2 : 1);
        var members = DeepwaterLoot.Members(player).ToList();
        foreach (var member in members)
            SetBarrierCells(member, barrier, closed);
        await DeepwaterLoot.SendAbout(members, barrier.Id, async member =>
        {
            if (tIdx >= 0)
                await global::Game.SendWorldRecord(PlayerOf(member), barrier.Id,
                    InstanceEntities.TransitionableUpdate(barrier.Id, (byte)tIdx, state),
                    $"0x02bc Allflame VelkaFlameBarrierFight 0x{barrier.Id:x} -> state {state}");
            await global::Game.SendWorldRecord(PlayerOf(member), barrier.Id,
                InstanceEntities.BlockageUpdate(barrier.Id, closed),
                $"0x01c6 Allflame VelkaFlameBarrierFight 0x{barrier.Id:x} blocked={closed}");
        });
    }

    static void SetBarrierCells(Player player, PlacedObj barrier, bool blocked)
    {
        if (!blocked)
        {
            if (player.RemoveDoorBarrier(barrier.Id)) player.UpdateBarrier();
            return;
        }
        if (player.Layout.Walkable is not { } walk) return;
        var cells = new HashSet<(int X, int Y)>();
        double cos = Math.Cos(barrier.Rotation), sin = Math.Sin(barrier.Rotation);
        for (int u = -BarrierHalfWidth; u <= BarrierHalfWidth; u++)
            for (int v = -BarrierHalfThickness; v <= BarrierHalfThickness; v++)
            {
                int cx = barrier.X + (int)Math.Round(u * cos - v * sin);
                int cy = barrier.Y + (int)Math.Round(u * sin + v * cos);
                if (walk(cx, cy)) cells.Add((cx, cy));
            }
        if (cells.Count > 0)
        {
            player.SetDoorBarrier(barrier.Id, cells);
            player.UpdateBarrier();
        }
    }

    static async Task BossStates(Player player, uint id, params (string Name, int Value)[] changes)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var boss) || boss.States is not { } current || boss.Variety is not { } variety) return;
        foreach (var (name, value) in changes) current = current.Set(name, value);
        var states = boss.States = current;
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
        int component = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (component < 0) return;
        await global::Game.SendToAreaMembers(
            DeepwaterLoot.Members(player).Where(m => m.Area.Monsters.TryGetValue(id, out var mo) && !mo.Asleep),
            member => global::Game.SendWorldRecord(member, id,
                InstanceEntities.StateMachineUpdate(id, (byte)component, states), null));
    }

    // ---- no-drown arena safe zone (hot path: O(1), 0 alloc) ----

    /// <summary>Whether <paramref name="at"/> is inside Kishara's Rest boss arena's <c>InvisibleLantern</c> light
    /// (called from <c>DeepwaterRun.InLight</c> so players never drown inside the boss arena). Zero allocations.</summary>
    internal static bool InArenaLight(DeepwaterRun run, (int X, int Y) at) =>
        Encounters.TryGetValue(run, out var enc)
        && ((enc.Arena is { } arena && arena.Contains(at))
            // Room #29's PrePlacedLantern lights its circle as a placed lantern does (full radius, never shrinking).
            || (enc.Barrier?.Lantern is { } pre && Near(at, (pre.X, pre.Y), DeepwaterConstants.BaseLanternRadius)));

    // ---- tick ----

    /// <summary>Per tick inside an Allflame run: handles Room <c>#29</c> water-wall discovery (<c>QF 3612</c> + taunt)
    /// and Room <c>#30</c> arena engage, Cressie emerge, 60% Phase 2 dismount, pool swaps, Cressie-death Stormcall
    /// enrage, and Victory. Zero allocations when the run has no Kishara's Rest cell or after completion.</summary>
    internal static async Task Tick(IModuleContext module, Player player, DeepwaterRun run)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        if (!Encounters.TryGetValue(run, out var enc)) return;
        // A run that ended (a death after the last blow) still completes a victory already won.
        if (run.Phase == DeepwaterRun.RunPhase.Ended && enc.Arena is not { Phase: ArenaPhase.Victory }) return;

        bool needBarrier = enc.Barrier is { Seen: false };
        bool needArena = enc.Arena is { Phase: not ArenaPhase.Defeated };
        if (!needBarrier && !needArena) return;

        double now = AreaTime(player);
        var playerAt = player.Walk.Position(now);

        // Quick distance pre-filter before taking the semaphore (0 allocs on idle ticks).
        if (needBarrier && !needArena && (player.PlayerLife == 0 || !Near(playerAt, enc.Barrier!.TriggerAt, WaterWallTriggerRange)))
            return;
        if (!needBarrier && needArena && enc.Arena!.Phase == ArenaPhase.Waiting
            && (player.PlayerLife == 0 || !Near(playerAt, enc.Arena.Centre, ArenaEngageRange)))
            return;

        if (!enc.Gate.Wait(0)) return;
        try
        {
            if (enc.Barrier is { Seen: false } b && player.PlayerLife > 0 && Near(playerAt, b.TriggerAt, WaterWallTriggerRange))
                await TriggerWaterWall(module, player, b);

            if (enc.Arena is { Phase: not ArenaPhase.Defeated } a)
                await StepArena(module, player, run, a, playerAt, now);
        }
        finally { enc.Gate.Release(); }
    }

    static async Task TriggerWaterWall(IModuleContext module, Player player, BarrierState b)
    {
        b.Seen = true;
        var taunt = BaseStates(PreFightType)?.Set("active", 1).Set("lantern", 1);
        var members = DeepwaterLoot.Members(player).ToList();
        foreach (var member in members)
            if (!ClientHasQuestFlag(member, WaterWallSeenFlag))
                await SetQuestFlags(member, [WaterWallSeenFlag]);
        if (taunt is not null)
            await DeepwaterLoot.SendAbout(members, b.PreFight.Id, member =>
                SendObjectStates(member, b.PreFight, taunt, "active=1 (Velka_Taunt)"));
        module.Log($"{CharacterName(player)}: saw Velka's water wall in Kishara's Rest (#29); set {WaterWallSeenFlag} (QF 3612)");
    }

    static async Task StepArena(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, (int X, int Y) playerAt, double now)
    {
        if (a.Phase is not (ArenaPhase.Waiting or ArenaPhase.Victory)) await NotePlayerDeath(player, a, playerAt);
        switch (a.Phase)
        {
            case ArenaPhase.Waiting:
                if (player.PlayerLife == 0 || !Near(playerAt, a.Centre, ArenaEngageRange)) return;
                await BeginArenaIntro(module, player, a, now);
                return;

            case ArenaPhase.Intro:
                if (now < a.IntroEndsAt) return;
                await StartEmerge(module, player, run, a, now);
                return;

            case ArenaPhase.Emerging:
                if (now < a.EmergeEndsAt) return;
                await StartPhase1(module, player, run, a, now);
                return;

            case ArenaPhase.Phase1:
                await StepPhase1(module, player, run, a, now);
                return;

            case ArenaPhase.Dismounting:
                await StepDismounting(module, player, run, a, now);
                return;

            case ArenaPhase.Phase2:
                await StepPhase2(module, player, run, a, now);
                return;

            case ArenaPhase.Enrage:
                await StepEnrage(module, player, run, a, now);
                return;

            case ArenaPhase.Victory:
                if (now >= a.VictoryAt) await CompleteVictory(module, player, run, a);
                return;
        }
    }

    /// <summary>True while Kishara's Rest boss arena barrier is sealed and the Velka/Cressie encounter is active.</summary>
    internal static bool IsBossFightActive(DeepwaterRun run) =>
        Encounters.TryGetValue(run, out var enc) && enc.Arena is { BarrierClosed: true };

    static async Task BeginArenaIntro(IModuleContext module, Player player, ArenaState a, double now)
    {
        a.Phase = ArenaPhase.Intro;
        a.IntroEndsAt = now + IntroSeconds;
        await SetFightBarrier(player, a.Barrier, closed: true);
        await AreaEnvironments.Set(player, DeepwaterConstants.EnvKey, DeepwaterConstants.EnvBossEncounter,
            DeepwaterConstants.EnvTransitionSeconds, "0x00df Deepwater boss arena environment");

        var tpOn = BaseStates(ArenaTeleporterType)?.Set("active", 1);
        var pfIntro = BaseStates(PreFightType)?.Set("active", 2).Set("lantern", 2);
        var rightSplash = BaseStates(RightEelLocatorType)?.Set("splash", 1);
        var members = DeepwaterLoot.Members(player).ToList();
        foreach (var member in members)
            if (!ClientHasQuestFlag(member, VelkaSeenFlag))
                await SetQuestFlags(member, [VelkaSeenFlag]);
        if (tpOn is not null)
            await DeepwaterLoot.SendAbout(members, a.Teleporter.Id,
                member => SendObjectStates(member, a.Teleporter, tpOn, "active=1"));
        if (pfIntro is not null)
            await DeepwaterLoot.SendAbout(members, a.PreFight.Id,
                member => SendObjectStates(member, a.PreFight, pfIntro, "active=2, lantern=2 (emerge)"));
        if (rightSplash is not null)
            await DeepwaterLoot.SendAbout(members, a.RightPool.Id,
                member => SendObjectStates(member, a.RightPool, rightSplash, "splash=1"));
        module.Log($"{CharacterName(player)}: entered Kishara's Rest boss arena (#30); barrier sealed, ArenaTeleporter active, {VelkaSeenFlag} set");
    }

    static MonsterModSet? BossMods(DeepwaterRun run, ArenaState a) =>
        (run.CellMods is { } cm && a.Cell.Index < cm.Length ? cm[a.Cell.Index] : null)
            ?? run.RunMods ?? DeepwaterMonsters.ModsFor(run.Level, null);

    /// <summary>Cressie's scripted actions on her actor (the AI never picks them): the pool leap and the three dismount
    /// steps, each only when her rig has the clip for its pool.</summary>
    static List<MonsterKitSkill> CressieScriptedKit(Player player, MonsterCatalog.Variety variety, byte level)
    {
        List<MonsterKitSkill> kit = [];
        foreach (var (effect, pool) in new[] { (PoolSwapEffect, "SliceAndDice"), (DismountStartEffect, "LayTrap"),
            (DismountMiddleEffect, "Backstab"), (DismountEndEffect, "OffBackstab") })
            if (DeepwaterBossActions.ClipSeconds(CressieVariety, pool) is double seconds)
                kit.Add(DeepwaterBossActions.ScriptedEntry(player, variety, level, effect, seconds));
        return kit;
    }

    /// <summary>The end of VelkaPreFight's <c>prefight_start_01</c>: Cressie is created on the right pool without her rider
    /// (<c>rider = 0</c>; the NPC on the same locator is the rider meanwhile) and rises with her Emerge action
    /// (<c>prefight_end_01</c>), held busy and untouchable until it has played.</summary>
    static async Task StartEmerge(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        if (Monsters.Find(CressieRow.ToString()) is not { Supported: true } cressieVariety)
        {
            module.Log($"{CharacterName(player)}: {CressieVariety} (#{CressieRow}) is not supported; aborting arena seal");
            await RemovePreFight(player, a);
            a.Phase = ArenaPhase.Defeated;
            await SetFightBarrier(player, a.Barrier, closed: false);
            return;
        }

        byte level = (byte)Math.Clamp(run.Level, 1, 100);
        uint id = await SpawnMonster(player, cressieVariety, level,
            MonsterRarity.Unique, a.RightPool.X, a.RightPool.Y, log: true, alone: false, unrisen: false,
            rotation: a.PreFight.Rotation, extraMods: BossMods(run, a), extraKit: CressieScriptedKit(player, cressieVariety, level),
            owned: (_, m) => DeepwaterBossActions.Hold(m), placement: MonsterPlacement.Established, instanceOwned: true,
            shape: o => o with
            {
                StateMachine = (o.StateMachine ?? cressieVariety.StateMachine)?.Set("rider", 0).Set("pool", 2).Set("phase", 1)
                    .Set("velkaalive", 1).Set("height", CressieHeight),
            });
        if (id == 0) return;

        a.CressieId = id;
        a.CressiePool = 2;
        bool played = false;
        double seconds = DeepwaterBossActions.ClipSeconds(CressieVariety, "Emerge") ?? CressieEmergeFallback;
        if (player.Area.Monsters.TryGetValue(id, out var boss))
        {
            DeepwaterBossActions.Hold(boss);
            RegisterBarks(boss, a);
            if (global::Game.Emerges?.SkillId is ushort emerge)
                played = await DeepwaterBossActions.Play(player, id, boss, emerge, (a.RightPool.X, a.RightPool.Y),
                    (a.RightPool.X, a.RightPool.Y), seconds, "Emerge (prefight_end_01)");
        }
        a.EmergeEndsAt = now + (played ? seconds : 0.25);
        a.Phase = ArenaPhase.Emerging;
        module.Log($"{CharacterName(player)}: Cressie 0x{id:x} rises at RightEelLocator ({a.RightPool.X}, {a.RightPool.Y}) (rider=0, Emerge {(played ? $"{seconds:0.00} s" : "not played")})");
    }

    static async Task RemovePreFight(Player player, ArenaState a)
    {
        if (a.PreFightRemoved) return;
        a.PreFightRemoved = true;
        await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), a.PreFight.Id, member =>
            global::Game.SendWorldRemoval(PlayerOf(member), a.PreFight.Id, $"0x02bd remove VelkaPreFight 0x{a.PreFight.Id:x}"));
    }

    /// <summary>Cressie's Emerge has played (the client's <c>on_end_Emerge</c> sets <c>rider = 1</c> itself): the server's
    /// <c>rider = 1</c>, the pre-fight NPC goes, the life bar shows and the AI takes her.</summary>
    static async Task StartPhase1(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        a.Phase = ArenaPhase.Phase1;
        a.NextPoolSwapAt = now + PoolSwapInterval;
        if (!player.Area.Monsters.TryGetValue(a.CressieId, out var boss) || boss.Dead)
        {
            await RemovePreFight(player, a);
            return;
        }
        boss.LifePhases = new([DismountThresholdPercent]);
        DeepwaterBossActions.Release(player, boss);
        await BossStates(player, a.CressieId, ("boss_life_bar", 1), ("rider", 1), ("pool", 2), ("phase", 1), ("velkaalive", 1));
        await RemovePreFight(player, a);
        await SayLine(player, a.CressieId, "Velka_Emerge_B");
        module.Log($"{CharacterName(player)}: Phase 1 started — Cressie 0x{a.CressieId:x} with mounted Velka (rider=1)");
    }

    static async Task StepPhase1(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        bool dead, dismount = false;
        (int X, int Y) cressieAt = a.Centre;
        dead = !player.Area.Monsters.TryGetValue(a.CressieId, out var cressie) || cressie.Dead || cressie.Life == 0;
        if (dead)
        {
            // Defensive: if Cressie somehow died before dismount (e.g., dev command), spawn Velka directly in Enrage so fight never soft-locks.
            CressieDied(a, cressieAt);
            await ClearPoolSplashes(player, a);
            await SpawnVelka(module, player, run, a, enrageAtOnce: true, now);
            return;
        }

        cressieAt = cressie!.Walk.Position(now);
        // A pool leap lands before anything else: the dismount waits for her to be in a pool.
        if (a.PoolSwapTo != 0)
        {
            if (now < a.PoolSwapLandAt) return;
            await LandCressie(module, player, a, now);
        }

        if (cressie.LifePhases is { Active: false } phases)
            dismount = phases.Begin(cressie.Life, cressie.MaxLife);
        else if ((ulong)cressie.Life * 100 <= (ulong)Math.Max(1u, cressie.MaxLife) * DismountThresholdPercent)
            dismount = true;

        if (dismount)
        {
            await BeginDismount(module, player, run, a, cressie, now);
            return;
        }

        if (now >= a.NextPoolSwapAt)
            await SwapCressiePool(module, player, a, now);
    }

    /// <summary>60% Cressie: the three dismount actions on her (<c>transition_start_01</c>, <c>transition_end_01</c>,
    /// <c>transition_end_02</c>), Velka leaving the saddle (<c>rider = 2</c>) as the middle one starts and rising beside
    /// Cressie with her own Emerge (<c>transition_end_01</c>, 6.83 s) and the Transform lines. Both are untouchable until
    /// the longer of the two has played. Without the actions, the previous short beat.</summary>
    static async Task BeginDismount(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, SpawnedMonster cressie, double now)
    {
        a.Phase = ArenaPhase.Dismounting;
        DeepwaterBossActions.Hold(cressie);
        var at = cressie.Walk.Position(now);
        if (KitEntry(cressie, DismountStartEffect) is { } start
            && await DeepwaterBossActions.Play(player, a.CressieId, cressie, start.Attack.SkillId, at, a.Centre, start.Attack.Seconds,
                "dismount start (transition_start_01)"))
        {
            a.DismountStep = 0;
            a.DismountNextAt = now + start.Attack.Seconds;
            a.DismountEndsAt = double.PositiveInfinity;
            module.Log($"{CharacterName(player)}: Phase 2 dismount begins — Cressie 0x{a.CressieId:x} transition_start_01");
            return;
        }
        // Fallback: no dismount actions on the actor.
        a.DismountStep = 3;
        a.DismountEndsAt = now + DismountSeconds;
        await BossStates(player, a.CressieId, ("rider", 2), ("phase", 2));
        await SpawnVelka(module, player, run, a, enrageAtOnce: false, now);
    }

    static MonsterKitSkill? KitEntry(SpawnedMonster m, int effect) => DeepwaterBossActions.KitEntry(m, effect);

    static async Task StepDismounting(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        player.Area.Monsters.TryGetValue(a.CressieId, out var cressie);
        switch (a.DismountStep)
        {
            case 0:
            {
                if (now < a.DismountNextAt) return;
                // The middle clip: Velka leaves the saddle and rises beside Cressie.
                double middle = 0;
                if (cressie is { Dead: false } && KitEntry(cressie, DismountMiddleEffect) is { } mid
                    && await DeepwaterBossActions.Play(player, a.CressieId, cressie, mid.Attack.SkillId, cressie.Walk.Position(now), a.Centre,
                        mid.Attack.Seconds, "dismount middle (transition_end_01)"))
                    middle = mid.Attack.Seconds;
                await BossStates(player, a.CressieId, ("rider", 2), ("phase", 2));
                double velkaSeconds = await SpawnVelka(module, player, run, a, enrageAtOnce: false, now, rise: true);
                a.DismountStep = 1;
                a.DismountNextAt = now + middle;
                a.DismountEndsAt = now + Math.Max(middle + (cressie is null ? 0 : KitEntry(cressie, DismountEndEffect)?.Attack.Seconds ?? 0), velkaSeconds);
                if (a.DismountEndsAt <= now) a.DismountEndsAt = now + DismountSeconds;
                return;
            }
            case 1:
            {
                if (a.VelkaId == 0 && !a.VelkaDead) await SpawnVelka(module, player, run, a, enrageAtOnce: false, now, rise: true);
                if (now < a.DismountNextAt) return;
                a.DismountStep = 2;
                if (cressie is { Dead: false } && KitEntry(cressie, DismountEndEffect) is { } end)
                    await DeepwaterBossActions.Play(player, a.CressieId, cressie, end.Attack.SkillId, cressie.Walk.Position(now), a.Centre,
                        end.Attack.Seconds, "dismount end (transition_end_02)");
                return;
            }
            default:
            {
                if (a.VelkaId == 0 && !a.VelkaDead) await SpawnVelka(module, player, run, a, enrageAtOnce: false, now);
                if (a.VelkaId == 0 && !a.VelkaDead) return;
                if (now < a.DismountEndsAt) return;
                if (cressie is { Dead: false })
                {
                    cressie.LifePhases?.Finish();
                    DeepwaterBossActions.Release(player, cressie);
                }
                if (a.VelkaId != 0 && player.Area.Monsters.TryGetValue(a.VelkaId, out var velka) && !velka.Dead && velka.EntranceGrace)
                {
                    DeepwaterBossActions.Release(player, velka);
                    await BossStates(player, a.VelkaId, ("boss_life_bar", 1));
                }
                a.Phase = ArenaPhase.Phase2;
                a.NextPoolSwapAt = now + PoolSwapInterval;
                module.Log($"{CharacterName(player)}: Phase 2 — Cressie 0x{a.CressieId:x} and Velka 0x{a.VelkaId:x} fight");
                await CheckDualBossState(module, player, run, a, now);
                return;
            }
        }
    }

    /// <summary>Spawns Velka (once). <paramref name="rise"/>: the dismount's — beside Cressie, held while her Emerge plays;
    /// returns the seconds it plays (0 otherwise). Without it (Cressie died first) she stands at the arena's centre.</summary>
    static async Task<double> SpawnVelka(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, bool enrageAtOnce, double now,
        bool rise = false)
    {
        if (a.VelkaId != 0) return 0;
        if (Monsters.Find(VelkaRow.ToString()) is not { Supported: true } velkaVariety)
        {
            module.Log($"{CharacterName(player)}: {VelkaVariety} (#{VelkaRow}) is not supported");
            a.VelkaDead = true;
            if (a.CressieDead) await CompleteVictory(module, player, run, a);
            return 0;
        }

        var spawnAt = player.Layout.Near(a.Centre);
        if (rise && player.Area.Monsters.TryGetValue(a.CressieId, out var cressie) && !cressie.Dead)
        {
            var from = cressie.Walk.Position(now);
            double dx = a.Centre.X - from.X, dy = a.Centre.Y - from.Y, len = Math.Sqrt(dx * dx + dy * dy);
            spawnAt = len < 1 ? player.Layout.Near(from)
                : player.Layout.Near((from.X + (int)Math.Round(dx / len * VelkaSpawnOffset), from.Y + (int)Math.Round(dy / len * VelkaSpawnOffset)));
        }
        byte level = (byte)Math.Clamp(run.Level, 1, 100);
        // Her Stormcall strike (GS, no clip of its own) on her actor, so the enrage can draw it as a triggered action.
        List<MonsterKitSkill> extra = [DeepwaterBossActions.ScriptedEntry(player, velkaVariety, level, StormcallEffect, 1.0)];
        uint id = await SpawnMonster(player, velkaVariety, level,
            MonsterRarity.Unique, spawnAt.X, spawnAt.Y, log: true, alone: false, unrisen: false,
            extraMods: BossMods(run, a), extraKit: extra,
            owned: (_, m) => { if (rise) DeepwaterBossActions.Hold(m); else m.Aggro = true; },
            placement: MonsterPlacement.Proposed, instanceOwned: true);
        if (id == 0) return 0;

        a.VelkaId = id;
        double seconds = 0;
        if (player.Area.Monsters.TryGetValue(id, out var velka))
        {
            RegisterBarks(velka, a);
            if (rise)
            {
                DeepwaterBossActions.Hold(velka);
                double clip = DeepwaterBossActions.ClipSeconds(VelkaVariety, "Emerge") ?? VelkaEmergeFallback;
                if (global::Game.Emerges?.SkillId is ushort emerge
                    && await DeepwaterBossActions.Play(player, id, velka, emerge, spawnAt, a.Centre, clip, "Emerge (transition_end_01)"))
                    seconds = clip;
                await SayLine(player, id, "Velka_Transform_A");
                await SayLine(player, id, "Velka_Transform_B", delayMs: 3500); // G: after the first line
            }
        }
        if (!rise) await BossStates(player, id, ("boss_life_bar", 1));
        module.Log($"{CharacterName(player)}: Velka, the Tide Witch 0x{id:x} spawned at ({spawnAt.X}, {spawnAt.Y}){(rise ? $", rising ({seconds:0.00} s)" : "")}");
        if (enrageAtOnce) await BeginEnrage(module, player, a, now);
        return seconds;
    }

    static async Task StepPhase2(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        if (await CheckDualBossState(module, player, run, a, now)) return;
        if (a.CressieDead) return;
        if (a.PoolSwapTo != 0)
        {
            if (now >= a.PoolSwapLandAt) await LandCressie(module, player, a, now);
            return;
        }
        if (now >= a.NextPoolSwapAt)
            await SwapCressiePool(module, player, a, now);
    }

    static void CressieDied(ArenaState a, (int X, int Y) at)
    {
        a.CressieDead = true;
        a.LastKillAt = at;
        a.PoolSwapTo = 0;
    }

    /// <summary>Velka has fallen: her death line, by whether Cressie fell before her (G: <c>Velka_Death_3/4</c> "Cressie!
    /// No… I'm…sorry…" then, else <c>Velka_Death</c> / <c>_2</c>).</summary>
    static async Task VelkaDied(Player player, ArenaState a, (int X, int Y) at)
    {
        a.VelkaDead = true;
        a.LastKillAt = at;
        await SayVelkaDeath(player, a.VelkaId, a.CressieDead);
    }

    /// <summary>Both are down: the victory waits for the last one's death clip (Velka's <c>death_01</c> 4.0 s, Cressie's
    /// 3.33 s) before the barrier fades, the anchor slams and the loot drops.</summary>
    static async Task ScheduleVictory(Player player, ArenaState a, double now, bool velkaLast)
    {
        if (a.Phase is ArenaPhase.Victory or ArenaPhase.Defeated) return;
        a.Phase = ArenaPhase.Victory;
        a.VictoryAt = now + (velkaLast ? VelkaDeathSeconds : CressieDeathSeconds);
        await GrantKill(player);
        await ClearStormcalls(player, a);
        // DeepwaterEelBoss.ot client Function death2: the boss music's ending (SetGlobalAudioParam( DeepwaterBoss, 2 )),
        // called on Cressie (alive or a corpse), the only one of the two whose .ot has it.
        await DeepwaterClientCalls.CallOnMonster(player, a.CressieId, DeepwaterClientCalls.EelBossType, "death2", "Allflame Cressie");
    }

    static async Task<bool> CheckDualBossState(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        bool cressieDead, velkaDead;
        (int X, int Y) cressieAt = a.LastKillAt, velkaAt = a.LastKillAt;
        cressieDead = a.CressieDead || a.CressieId == 0 || !player.Area.Monsters.TryGetValue(a.CressieId, out var c) || c.Dead || c.Life == 0;
        if (!cressieDead && player.Area.Monsters.TryGetValue(a.CressieId, out var cb)) cressieAt = cb.Walk.Position(now);
        velkaDead = a.VelkaDead || a.VelkaId == 0 || !player.Area.Monsters.TryGetValue(a.VelkaId, out var v) || v.Dead || v.Life == 0;
        if (!velkaDead && player.Area.Monsters.TryGetValue(a.VelkaId, out var vb)) velkaAt = vb.Walk.Position(now);

        bool velkaLast = false;
        if (cressieDead && !a.CressieDead)
        {
            CressieDied(a, cressieAt);
            await ClearPoolSplashes(player, a);
        }
        if (velkaDead && !a.VelkaDead)
        {
            velkaLast = true;
            await VelkaDied(player, a, velkaAt);
            if (!a.CressieDead && a.CressieId != 0)
                await BossStates(player, a.CressieId, ("velkaalive", 0));
        }

        if (a.CressieDead && a.VelkaDead)
        {
            await ScheduleVictory(player, a, now, velkaLast);
            return true;
        }
        if (a.CressieDead && !a.VelkaDead && a.Phase != ArenaPhase.Enrage)
        {
            await BeginEnrage(module, player, a, now);
            return true;
        }
        return false;
    }

    /// <summary>Cressie fell while Velka lives: her line, the storm-call stance (<c>ChangeToStance2</c>:
    /// <c>phase2_storm_call_start_01</c>) and a bounded run of Stormcall strikes, each telegraphed where it will land.</summary>
    static async Task BeginEnrage(IModuleContext module, Player player, ArenaState a, double now)
    {
        a.Phase = ArenaPhase.Enrage;
        a.EnrageGraceEndsAt = now + EnrageGraceSeconds;
        a.EnrageGraceCleared = false;
        a.NextStormcallAt = now + 0.5;
        double stance = 0;
        if (player.Area.Monsters.TryGetValue(a.VelkaId, out var velka) && !velka.Dead)
        {
            velka.EntranceGrace = true;
            // The stance action only when her rig has its clip (the pool is in monster_contact_clips).
            if (DeepwaterBossActions.BasicAction("ChangeToStance2") is ushort skill
                && DeepwaterBossActions.ClipSeconds(VelkaVariety, "ChangeToStance2") is double clip)
            {
                var at = velka.Walk.Position(now);
                if (await DeepwaterBossActions.Play(player, a.VelkaId, velka, skill, at, at, clip, "ChangeToStance2 (storm call)"))
                {
                    stance = clip;
                    a.NextStormcallAt = now + clip;
                }
            }
        }
        await BossStates(player, a.VelkaId, ("eel_death", 1), ("stormcall", 1));
        await SayLine(player, a.VelkaId, "Velka_CressieDeath");
        await SayLine(player, a.VelkaId, "Velka_StormCall", delayMs: 2500); // G: after the cry for Cressie
        module.Log($"{CharacterName(player)}: Cressie defeated while Velka 0x{a.VelkaId:x} lives — Velka enters Stormcall enrage (eel_death=1, {EnrageGraceSeconds:0.0}s grace{(stance > 0 ? $", stance {stance:0.00} s" : "")})");
    }

    static async Task StepEnrage(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, double now)
    {
        bool velkaDead;
        (int X, int Y) velkaAt = a.LastKillAt;
        velkaDead = a.VelkaDead || a.VelkaId == 0 || !player.Area.Monsters.TryGetValue(a.VelkaId, out var v) || v.Dead || v.Life == 0;
        if (!velkaDead && player.Area.Monsters.TryGetValue(a.VelkaId, out var vb))
        {
            velkaAt = vb.Walk.Position(now);
            if (!a.EnrageGraceCleared && now >= a.EnrageGraceEndsAt)
            {
                vb.EntranceGrace = false;
                a.EnrageGraceCleared = true;
            }
        }
        if (velkaDead)
        {
            if (!a.VelkaDead) await VelkaDied(player, a, velkaAt);
            await ScheduleVictory(player, a, now, velkaLast: true);
            return;
        }

        // Resolve any telegraphed Stormcall strikes that have reached impact time.
        if (a.PendingStormcalls.Count > 0)
        {
            for (int i = a.PendingStormcalls.Count - 1; i >= 0; i--)
            {
                var strike = a.PendingStormcalls[i];
                if (now < strike.HitAt) continue;
                a.PendingStormcalls.RemoveAt(i);
                await ResolveStormcallHit(player, run, a, strike);
            }
        }

        // Schedule next Stormcall strike around an alive player in the arena.
        if (now >= a.NextStormcallAt && a.PendingStormcalls.Count < MaxPendingStormcalls)
        {
            a.NextStormcallAt = now + StormcallInterval;
            await CastStormcall(player, a, now);
        }
    }

    static string? StormArt(string id) => global::Game.Art is { } art ? art.Animated(id, 0) : null;

    /// <summary>One Stormcall strike: aimed where a living player in the arena stands now, telegraphed there by the Storm
    /// Call marker art until it lands. A strike the client can neither telegraph nor draw is not cast at all, so no damage
    /// lands with nothing drawn.</summary>
    static async Task CastStormcall(Player player, ArenaState a, double now)
    {
        var members = DeepwaterLoot.Members(player).Where(m => m.PlayerLife > 0).ToList();
        if (members.Count == 0) return;
        var targetMember = members[AreaRng(player).Next(members.Count)];
        var targetAt = targetMember.Walk.Position(now);
        if (!a.Contains(targetAt)) return;
        if (!player.Area.Monsters.TryGetValue(a.VelkaId, out var velka) || velka.Dead) return;

        string? marker = StormArt("storm_call_loop");
        bool drawn = DeepwaterBossActions.KitSkill(velka, StormcallEffect) is not null || StormArt("storm_call_impact") is not null;
        if (marker is null || !drawn) return;

        uint markerId = player.TakeObjectId();
        await global::Game.SendWorldCreate(player, markerId, InstanceEntities.CreateObject(markerId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(targetAt.X, targetAt.Y, marker) { Flags0 = EffectObject.FixedRotation }.Blob()),
            $"0x02bb Allflame Velka Stormcall marker 0x{markerId:x} at ({targetAt.X}, {targetAt.Y})");
        await global::Game.SendWorldRecord(player, markerId, InstanceProtocol.EnterWakeZone(markerId), null);
        a.PendingStormcalls.Add((now + StormcallTelegraph, targetAt.X, targetAt.Y, markerId));
    }

    static async Task ClearStormcalls(Player player, ArenaState a)
    {
        foreach (var strike in a.PendingStormcalls)
            if (strike.Marker != 0)
                await global::Game.SendWorldRemoval(player, strike.Marker, null);
        a.PendingStormcalls.Clear();
    }

    static async Task ResolveStormcallHit(Player player, DeepwaterRun run, ArenaState a, (double HitAt, int X, int Y, uint Marker) strike)
    {
        if (strike.Marker != 0)
            await global::Game.SendWorldRemoval(player, strike.Marker, null);
        if (!player.Area.Monsters.TryGetValue(a.VelkaId, out var velka) || velka.Dead) return;
        (int X, int Y) at = (strike.X, strike.Y);

        // The bolt as the client draws it: GSEelBossStormcallLightningBolt as a triggered action of Velka's (S→C 0x1ce,
        // flag 0x80) at the point, else the Storm Call impact art. Neither: no damage.
        bool drawn = false;
        if (DeepwaterBossActions.KitSkill(velka, StormcallEffect) is ushort bolt)
        {
            await global::Game.SendWorldRecord(player, a.VelkaId,
                InstanceProtocol.InstantAction(a.VelkaId, bolt, at.X, at.Y, triggered: true),
                $"0x01ce Allflame Velka 0x{a.VelkaId:x} Stormcall bolt 0x{bolt:x4} at ({at.X}, {at.Y})");
            drawn = true;
        }
        else if (StormArt("storm_call_impact") is { } impact)
        {
            uint impactId = player.TakeObjectId();
            await global::Game.SendWorldCreate(player, impactId, InstanceEntities.CreateObject(impactId,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, impact) { Flags0 = EffectObject.FixedRotation }.Blob()),
                $"0x02bb Allflame Velka Stormcall impact 0x{impactId:x} at ({at.X}, {at.Y})");
            await global::Game.SendWorldRecord(player, impactId, InstanceProtocol.EnterWakeZone(impactId), null);
            global::Game.SendAfter(player, 1.5, () => global::Game.SendWorldRemoval(player, impactId, null));
            drawn = true;
        }
        if (!drawn) return;

        // The hit as before: her own (scaled) attack, else the skill's own at her level. The Stormcall kit entry only puts
        // the skill on her actor and deals nothing.
        MonsterAttack? attack = velka.Attack is { Damage.IsZero: false } own ? own : null;
        if (attack is null && velka.Variety is { } variety)
            attack = BossKits.AttackFor(player, variety, (byte)Math.Clamp(run.Level, 1, 100), StormcallEffect, 0x4000);
        if (attack is null || attack.Damage.IsZero) return;

        foreach (var member in DeepwaterLoot.Members(player))
        {
            if (member.PlayerLife == 0) continue;
            await ArenaHazards.Hit(member, a.VelkaId, velka, attack,
                pos => Near(pos, at, StormcallRadius),
                () => a.Phase == ArenaPhase.Enrage);
        }
    }

    /// <summary>The pool leap (<c>EASEelBossPoolSwap</c>, <c>phase1_leap_01</c> 2.33 s) when Cressie is idle, aimed at the
    /// other pool; she lands there when the clip ends (<see cref="LandCressie"/>). Without the action, the old teleport.</summary>
    static async Task SwapCressiePool(IModuleContext module, Player player, ArenaState a, double now)
    {
        a.NextPoolSwapAt = now + PoolSwapInterval;
        int nextPool = a.CressiePool == 2 ? 1 : 2;
        var dest = nextPool == 1 ? a.LeftPool : a.RightPool;
        if (!player.Area.Monsters.TryGetValue(a.CressieId, out var cressie) || cressie.Dead || cressie.Invulnerable) return;
        if (cressie.Busy(now))
        {
            // Mid-swing: try again shortly rather than cut the swing.
            a.NextPoolSwapAt = Math.Min(a.NextPoolSwapAt, now + 1.0);
            return;
        }
        if (KitEntry(cressie, PoolSwapEffect) is { } leap
            && await DeepwaterBossActions.Play(player, a.CressieId, cressie, leap.Attack.SkillId, cressie.Walk.Position(now), (dest.X, dest.Y),
                leap.Attack.Seconds, "pool leap (phase1_leap_01)"))
        {
            a.PoolSwapTo = nextPool;
            a.PoolSwapLandAt = now + leap.Attack.Seconds;
            if (a.Phase == ArenaPhase.Phase1) await SayLine(player, a.CressieId, "Velka_EelRiderLeap");
            return;
        }
        a.PoolSwapTo = nextPool;
        await LandCressie(module, player, a, now);
    }

    static async Task LandCressie(IModuleContext module, Player player, ArenaState a, double now)
    {
        int nextPool = a.PoolSwapTo;
        a.PoolSwapTo = 0;
        if (nextPool == 0) return;
        var dest = nextPool == 1 ? a.LeftPool : a.RightPool;
        if (!player.Area.Monsters.TryGetValue(a.CressieId, out var cressie) || cressie.Dead) return;
        cressie.Walk.Teleport(dest.X, dest.Y, now);
        a.CressiePool = nextPool;
        var leftSplash = BaseStates(LeftEelLocatorType)?.Set("splash", nextPool == 1 ? 1 : 0);
        var rightSplash = BaseStates(RightEelLocatorType)?.Set("splash", nextPool == 2 ? 1 : 0);
        await global::Game.SendToAreaMembers(DeepwaterLoot.Members(player), member =>
            global::Game.SendWorldRecord(PlayerOf(member), a.CressieId,
                InstanceProtocol.Teleport(a.CressieId, dest.X, dest.Y,
                    worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 Cressie pool swap -> {(nextPool == 1 ? "Left" : "Right")} ({dest.X}, {dest.Y})"));
        if (leftSplash is not null)
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), a.LeftPool.Id,
                member => SendObjectStates(member, a.LeftPool, leftSplash, $"splash={(nextPool == 1 ? 1 : 0)}"));
        if (rightSplash is not null)
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), a.RightPool.Id,
                member => SendObjectStates(member, a.RightPool, rightSplash, $"splash={(nextPool == 2 ? 1 : 0)}"));
        await BossStates(player, a.CressieId, ("pool", nextPool));
        // DeepwaterEelBoss.ot's "Pool Leap" client Function eel_dive re-attaches her rider (DetachAllOfType + AddAttached of
        // DeepwaterBossNoClaws.ao), so only while Velka rides (Phase 1: rider = 1), as she dives into the new pool (G: the
        // moment; decouple_rider, its pair, is not called: what DecoupleAttachedAO leaves behind is not known).
        if (a.Phase == ArenaPhase.Phase1)
            await DeepwaterClientCalls.CallOnMonster(player, a.CressieId, DeepwaterClientCalls.EelBossType, "eel_dive", "Allflame Cressie");
        module.Log($"{CharacterName(player)}: Cressie 0x{a.CressieId:x} swapped to pool {nextPool} ({dest.X}, {dest.Y})");
    }

    static async Task ClearPoolSplashes(Player player, ArenaState a)
    {
        var leftOff = BaseStates(LeftEelLocatorType)?.Set("splash", 0);
        var rightOff = BaseStates(RightEelLocatorType)?.Set("splash", 0);
        if (leftOff is not null)
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), a.LeftPool.Id,
                member => SendObjectStates(member, a.LeftPool, leftOff, "splash=0"));
        if (rightOff is not null)
            await DeepwaterLoot.SendAbout(DeepwaterLoot.Members(player), a.RightPool.Id,
                member => SendObjectStates(member, a.RightPool, rightOff, "splash=0"));
    }

    /// <summary>A player who died in the arena while a boss stands gets Velka's remark (<c>Velka_PlayerDies_*</c>), once
    /// per death.</summary>
    static async Task NotePlayerDeath(Player player, ArenaState a, (int X, int Y) playerAt)
    {
        if (player.PlayerLife > 0)
        {
            if (a.DeadNoted.Count > 0) a.DeadNoted.Remove(player.Id);
            return;
        }
        if (!a.Contains(playerAt) || !a.DeadNoted.Add(player.Id)) return;
        uint speaker = a.VelkaId != 0 && !a.VelkaDead ? a.VelkaId : a.CressieId != 0 && !a.CressieDead ? a.CressieId : 0;
        if (speaker != 0) await SayLine(player, speaker, "Velka_PlayerDies");
    }

    // ---- kill hook & victory ----

    /// <summary><c>GameEvents.MonsterKilled</c>: handles Cressie / Velka death transitions at once and schedules Victory
    /// for the end of the last one's death clip.
    /// Short-circuits on non-Unique kills or runs without a Kishara's Rest arena (0 allocations).</summary>
    internal static async Task OnMonsterKilled(IModuleContext module, MonsterKill kill, DeepwaterRun run)
    {
        if (kill.Monster.Rarity != MonsterRarity.Unique) return;
        if (!Encounters.TryGetValue(run, out var enc) || enc.Arena is not { Phase: not ArenaPhase.Defeated } a) return;
        uint id = kill.Monster.ObjectId;
        if (id == 0 || (id != a.CressieId && id != a.VelkaId)) return;

        await enc.Gate.WaitAsync();
        try
        {
            if (a.Phase is ArenaPhase.Defeated or ArenaPhase.Victory) return;
            double now = AreaTime(kill.Player);
            bool velkaLast = false;
            if (id == a.CressieId)
            {
                if (a.CressieDead) return;
                CressieDied(a, (kill.Monster.X, kill.Monster.Y));
                await ClearPoolSplashes(kill.Player, a);
                if (a.VelkaId == 0)
                {
                    await SpawnVelka(module, kill.Player, run, a, enrageAtOnce: true, now);
                    return;
                }
            }
            else if (id == a.VelkaId)
            {
                if (a.VelkaDead) return;
                velkaLast = true;
                await VelkaDied(kill.Player, a, (kill.Monster.X, kill.Monster.Y));
                if (!a.CressieDead && a.CressieId != 0)
                    await BossStates(kill.Player, a.CressieId, ("velkaalive", 0));
            }

            if (a.CressieDead && a.VelkaDead)
                await ScheduleVictory(kill.Player, a, now, velkaLast);
            else if (a.CressieDead && !a.VelkaDead && a.Phase != ArenaPhase.Enrage)
                await BeginEnrage(module, kill.Player, a, now);
        }
        finally { enc.Gate.Release(); }
    }

    /// <summary>The kill's quest and league flags, for every member here (at the last blow: one who leaves during the death
    /// clip keeps the credit).</summary>
    static async Task GrantKill(Player player)
    {
        var members = DeepwaterLoot.Members(player).ToList();
        RecordBloodlineDefeat(player, Descendancies.Find(BloodlineId)?.Index ?? BloodlineRow, members);
        foreach (var member in members)
        {
            await SetQuestFlags(member, [VelkaDefeatedJustNowFlag, VelkaDefeatedFlag]);
            if (!HasLeagueFlag(member, VelkaKilledLeagueFlag))
                await SetLeagueQuestFlags(member, [VelkaKilledLeagueFlag]);
        }
    }

    static async Task CompleteVictory(IModuleContext module, Player player, DeepwaterRun run, ArenaState a)
    {
        if (a.Phase == ArenaPhase.Defeated) return;
        a.Phase = ArenaPhase.Defeated;
        a.AltarEnabled = true;
        await ClearStormcalls(player, a);

        var members = DeepwaterLoot.Members(player).ToList();
        await SetFightBarrier(player, a.Barrier, closed: false);
        await ClearPoolSplashes(player, a);
        if (run.Phase != DeepwaterRun.RunPhase.Ended)
        {
            ushort restoreEnv = run.CollapseState > 0
                ? (run.Voyage ? DeepwaterConstants.EnvVoyageEscape : DeepwaterConstants.EnvChartEscape)
                : (run.Voyage ? DeepwaterConstants.EnvVoyageEncounter : DeepwaterConstants.EnvChartEncounter);
            await AreaEnvironments.Set(player, DeepwaterConstants.EnvKey, restoreEnv,
                DeepwaterConstants.EnvTransitionSeconds, "0x00df Deepwater post-boss environment");
        }

        var tpOff = BaseStates(ArenaTeleporterType)?.Set("active", 0);
        var altarOn = BaseStates(DescensionObjectType)?.Set("enabled", 1).Set("visible", 1);
        int altarSize = Math.Max(1, Info(DescensionObjectType)?.Size ?? 3);

        bool altarActorOrChest = Info(DescensionObjectType)?.ActorOrChest == true;
        foreach (var member in members)
            member.SetObjectBlocker(a.Altar.Id, a.Altar.X, a.Altar.Y, altarSize, altarActorOrChest,
                collisionRadius: null, blocks: null, phased: true);
        if (tpOff is not null)
            await DeepwaterLoot.SendAbout(members, a.Teleporter.Id,
                member => SendObjectStates(member, a.Teleporter, tpOff, "active=0"));
        if (altarOn is not null)
            await DeepwaterLoot.SendAbout(members, a.Altar.Id,
                member => SendObjectStates(member, a.Altar, altarOn, "enabled=1, visible=1 (Velka Bloodline)"));

        await GrantKill(player);
        await DropVictoryLoot(module, player, run, a, members);
        module.Log($"{CharacterName(player)}: Velka & Cressie defeated — barrier reopened, {VelkaDefeatedJustNowFlag}/{VelkaDefeatedFlag}/LQF {VelkaKilledLeagueFlag} set, VelkaDescensionObject 0x{a.Altar.Id:x} activated");
    }

    static async Task DropVictoryLoot(IModuleContext module, Player player, DeepwaterRun run, ArenaState a, List<Player> members)
    {
        var catalog = ItemsFor(player);
        var uniques = UniquesFor(player);
        var random = AreaRng(player);
        int level = Math.Clamp(run.Level, 1, 100);
        var dropAt = player.Layout.Near(a.LastKillAt);

        // 1. Guaranteed unique + independent 8% Coursing Current Support (ignores IIQ/IIR; marked Dredge on pickup).
        var dredgeDrops = new List<ItemDrops.Drop>(2);
        string uniqueName = RollVelkaUniqueName(random);
        if (CreateVelkaUnique(uniques, catalog, uniqueName, random) is { } uniqueItem
            && catalog.ByHash(uniqueItem.TypeHash) is { } uniqueBase)
        {
            dredgeDrops.Add(new(uniqueItem with { ItemLevel = (byte)Math.Clamp(level + 2, 1, 100), Identified = false }, uniqueBase));
        }
        else module.Log($"{CharacterName(player)}: Velka unique '{uniqueName}' could not be created");

        if (random.Next(100) < CoursingCurrentChancePercent
            && catalog.Find(CoursingCurrentSupportId) is { Supported: true } gemType)
        {
            dredgeDrops.Add(new(ItemCatalog.Create(gemType) with { ItemLevel = (byte)level }, gemType));
        }

        if (dredgeDrops.Count > 0)
            await DeepwaterLoot.Drop(player, dropAt.X, dropAt.Y, 4, "Velka, the Tide Witch", dredgeDrops);

        // 2. First-kill quest drops (private per eligible member, NOT Dredge: BossAllflameDeepwater, Forbidden Scripture,
        //    Ducat of Tsoatha's Gift).
        uint allflameHash = InstanceEntities.ObjectTypeHash(BossAllflameId);
        uint scriptureHash = InstanceEntities.ObjectTypeHash(ForbiddenScriptureId);
        uint ducatHash = InstanceEntities.ObjectTypeHash(TsoathaDucatId);
        var allflameType = catalog.Find(BossAllflameId) is { Supported: true } af ? af : null;
        var scriptureType = catalog.Find(ForbiddenScriptureId) is { Supported: true } sc ? sc : null;
        var ducatType = catalog.Find(TsoathaDucatId) is { Supported: true } du ? du : null;
        var allQuestNames = new List<string>();

        foreach (var member in members)
        {
            var memberDrops = new List<ItemDrops.Drop>(3);
            if (allflameType is not null
                && !HasLeagueFlag(member, VelkaFlameGivenLeagueFlag)
                && !ClientHasQuestFlag(member, HaveBossAllflameFlag)
                && !CarriesHash(member, allflameHash))
                memberDrops.Add(new(ItemCatalog.Create(allflameType) with { ItemLevel = (byte)level }, allflameType));

            if (scriptureType is not null
                && DeepwaterUpgrades.VesperAwake(member)
                && !HasLeagueFlag(member, UpgradePiece5TurnedInLeagueFlag)
                && !ClientHasQuestFlag(member, HaveUpgradePiece5Flag)
                && !CarriesHash(member, scriptureHash))
                memberDrops.Add(new(ItemCatalog.Create(scriptureType) with { ItemLevel = (byte)level }, scriptureType));

            if (ducatType is not null
                && !ClientHasQuestFlag(member, HaveQuestDucat3Flag)
                && !DeepwaterCursedDucats.Carries(member, ducatHash))
                memberDrops.Add(new(ItemCatalog.Create(ducatType) with { ItemLevel = (byte)level }, ducatType));

            if (memberDrops.Count == 0) continue;
            await DropPrivateQuestItems(member, dropAt.X, dropAt.Y, memberDrops);
            foreach (var d in memberDrops) allQuestNames.Add(d.Type.Name);
        }

        module.Log($"{CharacterName(player)}: Velka drops: {string.Join(", ", dredgeDrops.Select(d => d.Type.Name).Concat(allQuestNames))}");
    }

    static bool CarriesHash(Player player, uint typeHash) =>
        DeepwaterProgression.CarriesQuestItem(player, typeHash);

    static async Task DropPrivateQuestItems(Player member, int x, int y, IReadOnlyList<ItemDrops.Drop> drops)
    {
        if (!GameEvents.AllowsLoot(member)) return;
        for (int i = 0; i < drops.Count; i++)
        {
            double angle = i * 2.399963229728653 + 0.7;
            var at = member.Layout.Near((x + (int)Math.Round(Math.Cos(angle) * 5), y + (int)Math.Round(Math.Sin(angle) * 5)));
            var ground = new WorldItemObject(at.X, at.Y, drops[i].Item);
            // Quest items stay private to each eligible player (matching DeepwaterFairgraves.DropAllflame).
            uint id = member.Instance.Ground.Add(ground, member, shared: false);
            string name = ItemsFor(member).ByHash(ground.Item.TypeHash)?.Name ?? drops[i].Type.Name;
            await SendGroundItem(member, id, ground, $"Velka quest drop {name}", justDropped: true);
        }
    }

    // ---- object interaction (ArenaTeleporter & VelkaDescensionObject) ----

    /// <summary><c>C→S 0x24</c> on <c>ArenaTeleporter</c> (re-enter sealed arena) or <c>VelkaDescensionObject</c>
    /// (open Velka Bloodline <c>Descendancy#15 Brinerot</c> selector, matching <c>OshabiEncounter.cs</c> verbatim).
    /// Returns <c>false</c> for unrelated objects.</summary>
    internal static async Task<bool> Use(IModuleContext module, Player player, DeepwaterRun run,
        InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!Encounters.TryGetValue(run, out var enc) || enc.Arena is not { } a) return false;
        bool isTeleporter = use.TargetId == a.Teleporter.Id;
        bool isAltar = !isTeleporter && use.TargetId == a.Altar.Id;
        if (!isTeleporter && !isAltar) return false;

        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || run.Failed)
        {
            await DeepwaterLoot.EndAction(player);
            return true;
        }

        Task End(int action) => global::Game.SendWorldRecord(player, player.Id,
            InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));

        if (isTeleporter)
        {
            if (!a.BarrierClosed) { await End(player.ActionCount); return true; }
            int tpReach = Math.Max(1, Info(ArenaTeleporterType)?.Size ?? 6) + 2;
            if (!TryBeginObjectWalk(player, requestedAt, a.Teleporter.X, a.Teleporter.Y, tpReach, out var tpWalk)) return true;
            var (action, now, here, stop, arrive) = tpWalk;
            if (!use.Started)
                await global::Game.SendWorldRecord(player, player.Id,
                    InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, a.Teleporter.X, a.Teleporter.Y,
                        use.SkillId, use.Sequence, use.Flags, targetObjectId: a.Teleporter.Id), null,
                    still: () => PlayerActionCurrent(player, action));
            if (arrive > now) await AreaDelay(player, arrive - now);
            try
            {
                if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || !a.BarrierClosed
                    || !PlayerWalk.InWalkUpRange(stop, (a.Teleporter.X, a.Teleporter.Y), tpReach)) return true;
                var to = player.Layout.Near(a.Centre);
                BumpPlayerAction(player);
                if (await global::Game.FadeTeleportPlayer(player, to, $"Allflame ArenaTeleporter 0x{a.Teleporter.Id:x}"))
                {
                    await GameEvents.RunLocalGateUsed(player);
                    module.Log($"{CharacterName(player)}: used ArenaTeleporter 0x{a.Teleporter.Id:x} -> ({to.X}, {to.Y})");
                }
            }
            finally { await End(action); }
            return true;
        }

        // VelkaDescensionObject -> Velka Bloodline (Descendancy#15 Brinerot), matching OshabiEncounter.cs verbatim.
        if (!a.AltarEnabled) { await End(player.ActionCount); return true; }
        int altarReach = Math.Max(0, StationaryCollision.Resolve(DescensionObjectType).Size);
        if (!TryBeginObjectWalk(player, requestedAt, a.Altar.X, a.Altar.Y, altarReach, out var walk)) return true;
        {
            var (action, now, here, stop, arrive) = walk;
            if (!use.Started)
                await global::Game.SendWorldRecord(player, player.Id,
                    InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, a.Altar.X, a.Altar.Y,
                        use.SkillId, use.Sequence, use.Flags, targetObjectId: a.Altar.Id), null,
                    still: () => PlayerActionCurrent(player, action));
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (PlayerActionCurrent(player, action) && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                && !run.Failed && a.AltarEnabled && PlayerWalk.InWalkUpRange(stop, (a.Altar.X, a.Altar.Y), altarReach))
            {
                byte row = Descendancies.Find(BloodlineId)?.Index ?? BloodlineRow;
                await TryOpenBloodlineAltar(player, row);
            }
            await End(action);
            return true;
        }
    }

    // ---- diagnostics ----

    /// <summary>Kishara's Rest state for <c>/state</c>, or <c>null</c> when this run has no Velka room.</summary>
    internal static JsonObject? State(DeepwaterRun run)
    {
        if (!Encounters.TryGetValue(run, out var enc)) return null;
        var obj = new JsonObject();
        if (enc.Barrier is { } b)
        {
            obj["barrierRoom"] = new JsonObject
            {
                ["seen"] = b.Seen,
                ["triggerX"] = b.TriggerAt.X,
                ["triggerY"] = b.TriggerAt.Y,
                ["barrierId"] = b.Barrier.Id,
                ["preFightId"] = b.PreFight.Id,
            };
        }
        if (enc.Arena is { } a)
        {
            obj["arena"] = new JsonObject
            {
                ["phase"] = a.Phase.ToString(),
                ["barrierClosed"] = a.BarrierClosed,
                ["cressieId"] = a.CressieId,
                ["cressieDead"] = a.CressieDead,
                ["cressiePool"] = a.CressiePool,
                ["velkaId"] = a.VelkaId,
                ["velkaDead"] = a.VelkaDead,
                ["altarId"] = a.Altar.Id,
                ["altarEnabled"] = a.AltarEnabled,
                ["teleporterId"] = a.Teleporter.Id,
            };
        }
        return obj;
    }
}
