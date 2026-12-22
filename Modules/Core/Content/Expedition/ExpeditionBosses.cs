using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// All 4 Expedition Logbook bosses plus Olroth's Verisium Altar (Olroth Bloodline, <c>Descendancy[10]</c>):
/// <list type="bullet">
/// <item><b>Medved, Feller of Heroes</b> (<c>MV 9308</c>, surface <c>ExpeditionBossMedved</c> EF 27): unearthed via
/// <see cref="OnDetonationBlast"/> on <c>ExpeditionBossDispenserMedved</c>, full skill kit including Spider Geysers and
/// 70/45/20% Arch-Druid / Fanatic / Cleric cultist weapon-throw phases, <c>QF 2458</c> (<c>MedvedDefeated</c>).</item>
/// <item><b>Vorana, Last to Fall</b> (<c>MV 9243</c>, surface <c>ExpeditionBossVorana</c> EF 28): unearthed via
/// <see cref="OnDetonationBlast"/> on <c>ExpeditionBossDispenserVorana</c>, full combo/lacerate/dash/cyclone/teleport/
/// Volatile Orb kit, <c>QF 2456</c> (<c>VoranaDefeated</c>).</item>
/// <item><b>Uhtred, Covetous Traitor</b> (<c>MV 9240</c>, subterranean <c>ExpeditionArenaUhtred</c> WA 1825): arena
/// laser grid (<c>ExpeditionApparitionBossBeamStart*</c>), sweeps, orbs, cold beams, ground hands, 65/30% mirror
/// intermissions with adds, <c>QF 2457</c> (<c>UhtredDefeated</c>).</item>
/// <item><b>Olroth, Origin of the Fall</b> (<c>MV 9314</c>, subterranean <c>ExpeditionArenaOlroth</c> WA 1826): exact
/// 9-state <c>OlrothFightController</c> (<c>fight 0..8</c>) synced across Olroth, <c>OlrothRelic</c> (<c>MV 9315</c>),
/// and <c>ExpeditionDannigOlroth</c> (<c>MV 9334</c>), two 1%-life immunity phases with 2-click Dynamite/Detonator
/// puzzles (<c>OlrothDynamiteSelectablePhase1/2</c> -> <c>ExpeditionDetonatorOlrothPhase1/2</c>), <c>QF 2541</c>
/// (<c>OlrothAwoken</c>), <c>QF 2455</c> (<c>OlrothDefeated</c>), and <c>OlrothDescensionObject</c> unlocking
/// <c>Olroth Bloodline</c>.</item>
/// </list>
/// </summary>
public static class ExpeditionBosses
{
    public const string FeatureMedved = "ExpeditionBossMedved";
    public const string FeatureVorana = "ExpeditionBossVorana";
    public const string UhtredAreaId = "ExpeditionArenaUhtred";
    public const string OlrothAreaId = "ExpeditionArenaOlroth";

    // Verified MonsterVarieties ids.
    public const string MedvedId = "Metadata/Monsters/LeagueExpedition/Medved/MedvedBoss";
    public const string VoranaId = "Metadata/Monsters/LeagueExpedition/ReaperBoss/ReaperBoss_";
    public const string UhtredId = "Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpedition";
    public const string OlrothId = "Metadata/Monsters/LeagueExpedition/Olroth/Olroth";
    public const string OlrothRelicId = "Metadata/Monsters/LeagueExpedition/Olroth/OlrothRelic";
    public const string OlrothRiFiTotem1Id = "Metadata/Monsters/LeagueExpedition/Olroth/OlrothRiFiTotem1";
    public const string OlrothRiFiTotem2Id = "Metadata/Monsters/LeagueExpedition/Olroth/OlrothRiFiTotem2";
    public const string OlrothDannigId = "Metadata/Monsters/LeagueExpedition/NPC/ExpeditionDannigOlroth";
    const string OlrothDannigFallbackNpcType = "Metadata/NPC/League/Expedition/Saga";

    const string MedvedCultistHealId = "Metadata/Monsters/LeagueExpedition/Medved/BoneCultistMedvedHeal";
    const string MedvedCultistEnrageId = "Metadata/Monsters/LeagueExpedition/Medved/BoneCultistMedvedEnrage";
    const string MedvedCultistExplodeId = "Metadata/Monsters/LeagueExpedition/Medved/BoneCultistMedvedExplode_";
    const string MedvedSpiderId = "Metadata/Monsters/LeagueExpedition/Medved/SummonedSpiderMedved";
    const string VoranaVolatileId = "Metadata/Monsters/LeagueExpedition/ReaperBoss/Objects/VolatileOrb";
    static readonly string[] UhtredAddIds =
    [
        "Metadata/Monsters/LeagueExpedition/Skeletons/ExpeditionSkeletonSwordShieldUhtredBoss",
        "Metadata/Monsters/LeagueExpedition/Zombies/ExpeditionZombieMeleeUhtredBoss",
        "Metadata/Monsters/LeagueExpedition/Golemancer/ExpeditionGolemancerUhtredBoss",
        "Metadata/Monsters/LeagueExpedition/SwordSkeleton/ExpeditionMegaSkeletonUhtredBoss",
    ];
    static readonly string[] OlrothAddIds =
    [
        "Metadata/Monsters/LeagueExpedition/Skeletons/ExpeditionSkeletonSwordShieldUhtredBoss",
        "Metadata/Monsters/LeagueExpedition/Zombies/ExpeditionZombieMeleeUhtredBoss",
        "Metadata/Monsters/LeagueExpedition/Golemancer/ExpeditionGolemancerUhtredBoss",
    ];

    // Verified object types.
    public const string DispenserMedvedType = "Metadata/Terrain/Leagues/Expedition/Tiles/ExpeditionBossDispenserMedved";
    public const string DispenserVoranaType = "Metadata/Terrain/Leagues/Expedition/Tiles/ExpeditionBossDispenserVorana";
    const string SpawnerMedvedType = "Metadata/Terrain/Leagues/Expedition/Tiles/ExpeditionBossSpawner_Medved";
    const string SpawnerVoranaType = "Metadata/Terrain/Leagues/Expedition/Tiles/ExpeditionBossSpawner_Vorana";
    const string UhtredMiddleType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionApparitionArenaMiddle";
    const string UhtredMiddleRealType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionApparitionArenaMiddleReal";
    const string UhtredBeamPrefix = "Metadata/MiscellaneousObjects/Expedition/ExpeditionApparitionBossBeamStart";
    const string UhtredSpawnerType = "Metadata/Monsters/LeagueExpedition/ApparitionBoss/Spawner/ExpeditionApparitionSpawner";

    public const string OlrothControllerType = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/OlrothFightController";
    public const string OlrothSelectable1Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/OlrothDynamiteSelectablePhase1";
    public const string OlrothSelectable2Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/OlrothDynamiteSelectablePhase2";
    public const string OlrothDetonator1Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/ExpeditionDetonatorOlrothPhase1";
    public const string OlrothDetonator2Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/ExpeditionDetonatorOlrothPhase2";
    public const string OlrothExplosive1Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/ExpeditionExplosiveOlrothPhase1";
    public const string OlrothExplosive2Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/ExpeditionExplosiveOlrothPhase2";
    public const string OlrothFuseType = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/ExpeditionExplosiveFuseOlroth";
    public const string OlrothAddSpawner1Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/OlrothAddSpawnerPhase1";
    public const string OlrothAddSpawner2Type = "Metadata/Monsters/LeagueExpedition/Olroth/Objects/OlrothAddSpawnerPhase2";
    public const string OlrothAltarType = "Metadata/MiscellaneousObjects/Descendancy/OlrothDescensionObject";

    // Verified QuestFlags.
    public const string QfOlrothDefeated = "OlrothDefeated";   // 2455
    public const string QfVoranaDefeated = "VoranaDefeated";   // 2456
    public const string QfUhtredDefeated = "UhtredDefeated";   // 2457
    public const string QfMedvedDefeated = "MedvedDefeated";   // 2458
    public const string QfOlrothAwoken = "OlrothAwoken";       // 2541

    // Verified GrantedEffects rows.
    const int GeMedvedMeleeSingle = 594, GeMedvedMeleeDouble = 595, GeMedvedCombo = 8229,
        GeMedvedCombo1 = 7310, GeMedvedCombo2 = 7311, GeMedvedCombo3 = 7312, GeMedvedComboImpact = 7313,
        GeMedvedLeap = 7304, GeMedvedBoulder = 1918, GeMedvedSpiderGeyser = 8230, GeMedvedSpiderRoll = 7314,
        GeMedvedThrowHeal = 1915, GeMedvedThrowEnrage = 1916, GeMedvedThrowExplode = 1917;
    static readonly int[] MedvedEffects =
    [
        GeMedvedMeleeSingle, GeMedvedMeleeDouble, GeMedvedCombo, GeMedvedCombo1, GeMedvedCombo2,
        GeMedvedCombo3, GeMedvedComboImpact, GeMedvedLeap, GeMedvedBoulder, GeMedvedSpiderGeyser,
        GeMedvedSpiderRoll, GeMedvedThrowHeal, GeMedvedThrowEnrage, GeMedvedThrowExplode,
    ];

    const int GeVoranaMelee = 591, GeVoranaDashToTarget = 10532, GeVoranaDualStrike = 8225, GeVoranaLacerate = 7280,
        GeVoranaCombo = 8232, GeVoranaComboLeft = 7282, GeVoranaComboRight = 7284, GeVoranaComboWhirl = 7294,
        GeVoranaDash = 7288, GeVoranaDashSlash = 7290, GeVoranaCyclone = 8223, GeVoranaCycloneImpact = 7292,
        GeVoranaTeleport = 8235, GeVoranaTeleportFast = 8236, GeVoranaOrbExplode = 2704;
    static readonly int[] VoranaEffects =
    [
        GeVoranaMelee, GeVoranaDashToTarget, GeVoranaDualStrike, GeVoranaLacerate, GeVoranaCombo, GeVoranaComboLeft,
        GeVoranaComboRight, GeVoranaComboWhirl, GeVoranaDash, GeVoranaDashSlash, GeVoranaCyclone,
        GeVoranaCycloneImpact, GeVoranaTeleport, GeVoranaTeleportFast,
    ];

    const int GeUhtredBasic = 11958, GeUhtredClose = 11959, GeUhtredSweepLeft = 11960,
        GeUhtredSweepRight = 11961, GeUhtredSweepCombined = 11962, GeUhtredOrbs = 1882,
        GeUhtredOrbExplode = 7266, GeUhtredColdBeam = 5006, GeUhtredBeam = 12056,
        GeUhtredGroundHand = 12045, GeUhtredTeleport = 11948, GeUhtredSubmerge = 11949, GeUhtredEmerge = 11950;
    static readonly int[] UhtredEffects =
    [
        GeUhtredBasic, GeUhtredClose, GeUhtredSweepLeft, GeUhtredSweepRight, GeUhtredSweepCombined,
        GeUhtredOrbs, GeUhtredOrbExplode, GeUhtredColdBeam, GeUhtredBeam, GeUhtredGroundHand,
        GeUhtredTeleport, GeUhtredSubmerge, GeUhtredEmerge,
    ];

    const int GeOlrothMelee = 429, GeOlrothCleave = 12058, GeOlrothCleave1 = 12069, GeOlrothCleave2 = 12070,
        GeOlrothCleave3 = 12071, GeOlrothShrapnel = 12074, GeOlrothThrowOut = 12080, GeOlrothThrowBack = 12081,
        GeOlrothSwordEmbed = 12082, GeOlrothDash1 = 12059, GeOlrothDash2 = 12060, GeOlrothDash3 = 12061,
        GeOlrothPostDashSwing = 12065, GeOlrothPostDashStab = 12066, GeOlrothGroundSlam = 12067,
        GeOlrothSlamSmall = 12119, GeOlrothSlamLarge = 12120;
    static readonly int[] OlrothEffects =
    [
        GeOlrothMelee, GeOlrothCleave, GeOlrothCleave1, GeOlrothCleave2, GeOlrothCleave3, GeOlrothShrapnel,
        GeOlrothThrowOut, GeOlrothThrowBack, GeOlrothSwordEmbed, GeOlrothDash1, GeOlrothDash2, GeOlrothDash3,
        GeOlrothPostDashSwing, GeOlrothPostDashStab, GeOlrothGroundSlam, GeOlrothSlamSmall, GeOlrothSlamLarge,
    ];

    const int GeRelicTriProj = 12116, GeRelicCage = 12049, GeRelicLaser = 12118, GeRelicLaserDaemon = 12117;
    static readonly int[] RelicEffects = [GeRelicTriProj, GeRelicCage, GeRelicLaser, GeRelicLaserDaemon];

    // Verified NPCTextAudio voice lines (Dannig in Olroth arena + 4 bosses).
    const ushort AudioDannigAwakens = 11897;
    const ushort AudioDannigDefeated1 = 11898;
    const ushort AudioDannigDamageFlame1 = 11899;
    const ushort AudioDannigDefeated2 = 11900;
    const ushort AudioDannigDamageFlame2 = 11901;
    const ushort AudioDannigFightEnd = 11902;
    const ushort AudioMedvedIntro = 12544;
    const ushort AudioMedvedSwarm = 12547;
    const ushort AudioMedvedHealer = 12550;
    const ushort AudioMedvedBuff = 12553;
    const ushort AudioVoranaEmerge = 12099;
    const ushort AudioVoranaDefeat = 12135;
    const ushort AudioUhtredIntro = 12173;
    const ushort AudioUhtredDive = 12167;
    const ushort AudioUhtredDeath = 12163;
    const ushort AudioOlrothAssault = 12489;
    const ushort AudioOlrothDoom = 12495;
    const ushort AudioOlrothHold = 12498;
    const ushort AudioOlrothDarkness = 12503;

    const ushort InvulnerabilityBuffRow = 7;
    const ushort MoveSkill = 0x2909;
    // Verified NPCs.dat rows from NPCTextAudio.NPCs (never 0, which resolves to Tarkleigh).
    const ushort DannigNpcRow = 511;
    const ushort VoranaNpcRow = 524;
    const ushort UhtredNpcRow = 526;
    const ushort OlrothNpcRow = 528;
    const ushort MedvedNpcRow = 529;
    const byte DefaultOlrothDescendancyRow = 10;
    const string SaveKey = "Expedition.bosses.v1";

    // Dispenser fallback component order verified from expeditionbossdispensermedved.ot / vorana.ot + ExpeditionShatterDoodad.
    static readonly IReadOnlyList<string> DispenserComponents =
        ["Positioned", "BaseEvents", "Animated", "StateMachine", "TriggerableBlockage", "MinimapIcon"];

    static Dictionary<string, (IReadOnlyList<string> Components, StateMachineData? States)> ObjectDefs =
        new(StringComparer.OrdinalIgnoreCase);
    static volatile bool DataLoaded;

    static readonly ConditionalWeakTable<InstanceState, InstanceBosses> Instances = new();
    static readonly ConditionalWeakTable<Player, HashSet<uint>> ShownObjects = new();
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public sealed class PropRecord
    {
        public uint Id { get; set; }
        public string Type { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public Dictionary<string, int> States { get; set; } = [];
        public bool Blocked { get; set; }
        public bool Removed { get; set; }
        public uint BeamFromId { get; set; }
        public int BeamFromX { get; set; }
        public int BeamFromY { get; set; }
        public uint BeamToId { get; set; }
        public int BeamToX { get; set; }
        public int BeamToY { get; set; }
    }

    public sealed class SurfaceBossState
    {
        public string Kind { get; set; } = ""; // "Medved" or "Vorana"
        public ExpeditionSubareas.Rect RoomRect { get; set; } = new(0, 0, 0, 0);
        public PropRecord Dispenser { get; set; } = new();
        public bool Unearthed { get; set; }
        public uint BossId { get; set; }
        public bool Defeated { get; set; }
        public int PhaseMask { get; set; } // Medved: bit0=70% Heal, bit1=45% Enrage, bit2=20% Explode
        public List<uint> Adds { get; set; } = [];
        public double NextSkillAt { get; set; }
        public double NextSupportAt { get; set; }
        public int SkillCursor { get; set; }
    }

    public sealed class UhtredState
    {
        public ExpeditionSubareas.Rect ArenaRect { get; set; } = new(0, 0, 0, 0);
        public int CenterX { get; set; }
        public int CenterY { get; set; }
        public int BossSpawnX { get; set; }
        public int BossSpawnY { get; set; }
        public List<PropRecord> Beams { get; set; } = [];
        public List<(int X, int Y)> Spawners { get; set; } = [];
        public bool Started { get; set; }
        public uint BossId { get; set; }
        public bool Defeated { get; set; }
        public bool InMirrorPhase { get; set; }
        public int MirrorStage { get; set; }
        public double MirrorEndsAt { get; set; }
        public double NextSkillAt { get; set; }
        public double NextBeamTickAt { get; set; }
        public int ActiveBeamGroup { get; set; }
        public int SkillCursor { get; set; }
        public List<uint> Adds { get; set; } = [];
    }

    public sealed class OlrothState
    {
        public ExpeditionSubareas.Rect ArenaRect { get; set; } = new(0, 0, 0, 0);
        public int BossX { get; set; }
        public int BossY { get; set; }
        public int RelicX { get; set; }
        public int RelicY { get; set; }
        public int Totem1X { get; set; }
        public int Totem1Y { get; set; }
        public float Totem1Rotation { get; set; } = 5.88176f;
        public int Totem2X { get; set; }
        public int Totem2Y { get; set; }
        public float Totem2Rotation { get; set; } = 2.21657f;
        public int DannigX { get; set; }
        public int DannigY { get; set; }
        public PropRecord Controller { get; set; } = new();
        public PropRecord AddSpawner1 { get; set; } = new();
        public PropRecord AddSpawner2 { get; set; } = new();
        public PropRecord Altar { get; set; } = new();
        public List<PropRecord> Selectables1 { get; set; } = [];
        public List<PropRecord> Selectables2 { get; set; } = [];
        public List<PropRecord> Detonators1 { get; set; } = [];
        public List<PropRecord> Detonators2 { get; set; } = [];
        public List<PropRecord> Explosives1 { get; set; } = [];
        public List<PropRecord> Explosives2 { get; set; } = [];
        public List<PropRecord> Fuses1 { get; set; } = [];
        public List<PropRecord> Fuses2 { get; set; } = [];

        /// <summary>Exact retail 9-state machine: 0=pre-revive, 1=Phase1, 2=Imm1Pt1, 3=Imm1Pt2(2-click),
        /// 4=Phase2, 5=Imm2Pt1, 6=Imm2Pt2(2-click), 7=FinalPhase, 8=Dead.</summary>
        public int FightState { get; set; }
        public uint ChosenDetonator1Id { get; set; }
        public uint ChosenDetonator2Id { get; set; }
        public uint BossId { get; set; }
        public uint RelicId { get; set; }
        public uint Totem1Id { get; set; }
        public uint Totem2Id { get; set; }
        public uint DannigId { get; set; }
        public bool DannigIsNpcProp { get; set; }
        public bool Defeated { get; set; }
        public double PhaseStepAt { get; set; }
        public double NextSkillAt { get; set; }
        public double NextRelicAt { get; set; }
        public double SwordLostUntil { get; set; }
        public int SkillCursor { get; set; }
        public List<uint> Adds { get; set; } = [];
    }

    sealed class InstanceBosses
    {
        [JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built { get; set; }
        public byte Level { get; set; } = 83;
        public List<SurfaceBossState> Surface { get; set; } = [];
        public UhtredState? Uhtred { get; set; }
        public OlrothState? Olroth { get; set; }
    }

    sealed class UnloadCleanup : IDisposable
    {
        public void Dispose()
        {
            Instances.Clear();
            ShownObjects.Clear();
        }
    }

    /// <summary>Loads Expedition boss prop component definitions and StateMachine metadata from <c>client.db</c>.</summary>
    public static void LoadData()
    {
        var shared = ObjectTypes.SharedStates();
        var defs = new Dictionary<string, (IReadOnlyList<string>, StateMachineData?)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (type, row) in ObjectTypes.All())
        {
            if (type.Contains("Olroth", StringComparison.OrdinalIgnoreCase)
                || type.Contains("ApparitionBossBeam", StringComparison.OrdinalIgnoreCase)
                || type.Contains("ExpeditionBossDispenser", StringComparison.OrdinalIgnoreCase)
                || type.Equals(OlrothAltarType, StringComparison.OrdinalIgnoreCase)
                || type.Equals(OlrothDannigFallbackNpcType, StringComparison.OrdinalIgnoreCase))
            {
                defs[type] = (ObjectTypes.Components(row), ObjectTypes.StateMachine(row, shared));
            }
        }

        // Verified fallback definitions from expeditionbossdispensermedved.ot & expeditionbossdispenservorana.ot
        // when client.db omits Metadata/Terrain/Leagues/Expedition/Tiles/* rows.
        if (!defs.ContainsKey(DispenserMedvedType))
            defs[DispenserMedvedType] = (DispenserComponents, new StateMachineData([0], 0, ["expedition_detonated"]));
        if (!defs.ContainsKey(DispenserVoranaType))
            defs[DispenserVoranaType] = (DispenserComponents, new StateMachineData([0, 0], 0, ["expedition_detonated", "vorana_explode"]));

        ObjectDefs = defs;
        DataLoaded = true;
    }

    /// <summary>Registers all 4 Expedition boss encounters, Olroth's 2-click Dynamite/Detonator, and Verisium Altar.</summary>
    public static void Register(IModuleContext module)
    {
        if (!DataLoaded) LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new UnloadCleanup());
        GameEvents.AreaGenerated.Add(id, OnAreaGeneratedAsync);
        GameEvents.AreaPopulated.Add(id, OnAreaPopulatedAsync);
        GameEvents.PlayerEntered.Add(id, OnPlayerEnteredAsync);
        GameEvents.ObjectUse.Add(id, OnObjectUseAsync);
        GameEvents.Kill.Add(id, OnKill);
        GameEvents.AreaTick.Add(id, TickFor);
    }

    static bool IsBossHostArea(Player player) =>
        ExpeditionLogbookRun.IsLogbookInstance(player)
        || player.Layout.Id.Equals(UhtredAreaId, StringComparison.OrdinalIgnoreCase)
        || player.Layout.Id.Equals(OlrothAreaId, StringComparison.OrdinalIgnoreCase);

    static InstanceBosses? StateOf(Player player)
    {
        if (player.Instance is not { } instance || !IsBossHostArea(player)) return null;
        if (Instances.TryGetValue(instance, out var existing)) return existing;
        return Instances.GetValue(instance, inst =>
        {
            if (inst.ContentState.TryGetValue(SaveKey, out string? saved))
            {
                try
                {
                    if (JsonSerializer.Deserialize<InstanceBosses>(saved, Json) is { } restored)
                        return restored;
                }
                catch { }
            }
            return new InstanceBosses();
        });
    }

    static void Save(Player player, InstanceBosses state)
    {
        if (player.Instance is { } instance)
            instance.ContentState[SaveKey] = JsonSerializer.Serialize(state, Json);
    }

    // ---- Area lifecycle & prop discovery ---------------------------------------------------------------------------

    static async Task OnAreaGeneratedAsync(Player player)
    {
        if (!IsBossHostArea(player)) return;
        await EnsureBuiltAndPresentAsync(player);
    }

    static async Task OnAreaPopulatedAsync(AreaPopulated area)
    {
        var player = area.Player;
        if (!DataLoaded) LoadData();
        if (StateOf(player) is not { } state || player.Instance is not { } instance) return;

        await state.Gate.WaitAsync();
        try
        {
            if (!state.Built)
            {
                BuildBossRoomsLocked(player, instance, state);
                state.Built = true;
            }

            if (state.Uhtred is { } uhtred)
            {
                if (uhtred.Defeated)
                    await StripBossDuplicatesLocked(player, UhtredId, keepId: 0);
                else if (!uhtred.Started)
                {
                    if (await StripBossDuplicatesLocked(player, UhtredId, keepId: 0) is { } pos)
                    {
                        uhtred.BossSpawnX = pos.X;
                        uhtred.BossSpawnY = pos.Y;
                    }
                }
                else
                    await StripBossDuplicatesLocked(player, UhtredId, keepId: uhtred.BossId);
            }

            if (state.Olroth is { } olroth)
            {
                if (olroth.Defeated)
                    await StripBossDuplicatesLocked(player, OlrothId, keepId: 0);
                else
                    await EnsureOlrothIdleActorsLocked(player, state, olroth);
            }

            Save(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task OnPlayerEnteredAsync(Player player)
    {
        if (!IsBossHostArea(player)) return;
        await EnsureBuiltAndPresentAsync(player);
    }

    static async Task EnsureBuiltAndPresentAsync(Player player)
    {
        if (!DataLoaded) LoadData();
        if (StateOf(player) is not { } state || player.Instance is not { } instance) return;

        await state.Gate.WaitAsync();
        try
        {
            if (!state.Built)
            {
                BuildBossRoomsLocked(player, instance, state);
                state.Built = true;
                Save(player, state);
            }
            await PresentAllPropsLocked(player, state);
            if (state.Olroth is { } olroth && player.Instance.World.Populated)
            {
                if (!olroth.Defeated)
                    await EnsureOlrothIdleActorsLocked(player, state, olroth);
                if (olroth.DannigIsNpcProp && olroth.DannigId != 0
                    && ObjectDefs.TryGetValue(OlrothDannigFallbackNpcType, out var dannigDef)
                    && QuestObject.CanSerialize(dannigDef.Components)
                    && !HasObject(player, olroth.DannigId))
                {
                    var spot = WalkableNear(player, (olroth.DannigX, olroth.DannigY));
                    var obj = new QuestObject(spot.X, spot.Y, dannigDef.Components, Rotation: 0f) { Awake = true };
                    byte[] blob = InstanceEntities.CreateObject(olroth.DannigId, InstanceEntities.ObjectTypeHash(OlrothDannigFallbackNpcType), obj.Blob());
                    ShownObjects.GetOrCreateValue(player).Add(olroth.DannigId);
                    await SendWorldCreate(player, olroth.DannigId, () => blob, $"Olroth arena Dannig 0x{olroth.DannigId:x}", wake: false, awaitBirth: false);
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    static void BuildBossRoomsLocked(Player player, InstanceState instance, InstanceBosses state)
    {
        state.Level = (byte)Math.Clamp(MapRunOf(player)?.Area.Level ?? Packs.For(player.Layout.Id)?.AreaLevel ?? 83, 1, 100);
        var level = player.Layout.Level;
        var roomObjects = level?.RoomObjects ?? [];

        // 1) Surface bosses (Medved EF 27, Vorana EF 28) via AreaExits.FeatureRooms.
        if (level is not null)
        {
            foreach (var fr in AreaExits.FeatureRooms(level.Records))
            {
                if (fr.Feature != FeatureMedved && fr.Feature != FeatureVorana) continue;
                bool isMedved = fr.Feature == FeatureMedved;
                var rect = new ExpeditionSubareas.Rect(fr.CellRect.X0, fr.CellRect.Y0, fr.CellRect.X1, fr.CellRect.Y1);
                string spawnerType = isMedved ? SpawnerMedvedType : SpawnerVoranaType;
                string dispenserType = isMedved ? DispenserMedvedType : DispenserVoranaType;
                var spawner = roomObjects.FirstOrDefault(o =>
                    (o.Type.Equals(spawnerType, StringComparison.OrdinalIgnoreCase)
                     || o.Type.Equals(dispenserType, StringComparison.OrdinalIgnoreCase))
                    && rect.Contains(o.X, o.Y, margin: 16));
                var center = spawner is not null ? (spawner.X, spawner.Y) : player.Layout.Near(rect.Center);

                var disp = new PropRecord
                {
                    Id = instance.World.TakeObjectId(),
                    Type = dispenserType,
                    X = center.Item1,
                    Y = center.Item2,
                    Rotation = spawner?.Rotation ?? 0f,
                    Blocked = true,
                    States = isMedved
                        ? new Dictionary<string, int> { ["expedition_detonated"] = 0 }
                        : new Dictionary<string, int> { ["expedition_detonated"] = 0, ["vorana_explode"] = 0 },
                };
                state.Surface.Add(new SurfaceBossState
                {
                    Kind = isMedved ? "Medved" : "Vorana",
                    RoomRect = rect,
                    Dispenser = disp,
                });
                Console.WriteLine($"[expedition] boss: registered surface {fr.Feature} chamber at ({disp.X}, {disp.Y}) rect=({rect.X0},{rect.Y0})-({rect.X1},{rect.Y1})");
            }
        }

        // 2) Subterranean Uhtred (WA 1825) & Olroth (WA 1826) from Logbook subareas OR standalone area entry.
        ExpeditionSubareas.Rect? uhtredRect = null;
        ExpeditionSubareas.Rect? olrothRect = null;

        if (player.Layout.Id.Equals(UhtredAreaId, StringComparison.OrdinalIgnoreCase))
            uhtredRect = new(0, 0, player.Layout.GridW, player.Layout.GridH);
        else if (player.Layout.Id.Equals(OlrothAreaId, StringComparison.OrdinalIgnoreCase))
            olrothRect = new(0, 0, player.Layout.GridW, player.Layout.GridH);
        else
        {
            foreach (var sub in ExpeditionSubareas.RoomsOf(player))
            {
                if (sub.WorldAreaRow == ExpeditionSubareas.WaUhtredArena) uhtredRect = sub.SubRect;
                else if (sub.WorldAreaRow == ExpeditionSubareas.WaOlrothArena) olrothRect = sub.SubRect;
            }
        }

        if (uhtredRect is not null)
            state.Uhtred = BuildUhtredLocked(player, instance, uhtredRect, roomObjects);
        if (olrothRect is not null)
            state.Olroth = BuildOlrothLocked(player, instance, olrothRect, roomObjects);
    }

    static UhtredState BuildUhtredLocked(Player player, InstanceState instance,
        ExpeditionSubareas.Rect rect, IReadOnlyList<PlacedTileObject> roomObjects)
    {
        var inside = roomObjects.Where(o => rect.Contains(o.X, o.Y, margin: 12)).ToArray();
        var mid = inside.FirstOrDefault(o => o.Type.Equals(UhtredMiddleRealType, StringComparison.OrdinalIgnoreCase))
            ?? inside.FirstOrDefault(o => o.Type.Equals(UhtredMiddleType, StringComparison.OrdinalIgnoreCase));
        var center = mid is not null ? (mid.X, mid.Y) : player.Layout.Near(rect.Center);

        var uhtred = new UhtredState
        {
            ArenaRect = rect,
            CenterX = center.Item1,
            CenterY = center.Item2,
            BossSpawnX = center.Item1,
            BossSpawnY = center.Item2,
        };

        foreach (var o in inside)
        {
            if (o.Type.StartsWith(UhtredBeamPrefix, StringComparison.OrdinalIgnoreCase))
            {
                uhtred.Beams.Add(new PropRecord
                {
                    Id = instance.World.TakeObjectId(),
                    Type = o.Type,
                    X = o.X,
                    Y = o.Y,
                    Rotation = o.Rotation,
                    States = new Dictionary<string, int> { ["beambone"] = 0 },
                });
            }
            else if (o.Type.Equals(UhtredSpawnerType, StringComparison.OrdinalIgnoreCase))
            {
                uhtred.Spawners.Add((o.X, o.Y));
            }
        }
        if (uhtred.Spawners.Count == 0)
            uhtred.Spawners.Add((center.Item1 - 24, center.Item2));

        Console.WriteLine($"[expedition] boss: registered Uhtred arena at ({uhtred.CenterX}, {uhtred.CenterY}), {uhtred.Beams.Count} beam emitters, {uhtred.Spawners.Count} spawners");
        return uhtred;
    }

    static OlrothState BuildOlrothLocked(Player player, InstanceState instance,
        ExpeditionSubareas.Rect rect, IReadOnlyList<PlacedTileObject> roomObjects)
    {
        var inside = roomObjects.Where(o => rect.Contains(o.X, o.Y, margin: 16)).ToArray();

        var ctrlObj = inside.FirstOrDefault(o => o.Type.Equals(OlrothControllerType, StringComparison.OrdinalIgnoreCase));
        var altarObj = inside.FirstOrDefault(o => o.Type.Equals(OlrothAltarType, StringComparison.OrdinalIgnoreCase));
        var spawner1Obj = inside.FirstOrDefault(o => o.Type.Equals(OlrothAddSpawner1Type, StringComparison.OrdinalIgnoreCase));
        var spawner2Obj = inside.FirstOrDefault(o => o.Type.Equals(OlrothAddSpawner2Type, StringComparison.OrdinalIgnoreCase));

        var center = ctrlObj is not null ? (ctrlObj.X, ctrlObj.Y) : player.Layout.Near(rect.Center);
        var bossAt = player.Layout.Near((center.Item1 + 25, center.Item2 + 13));
        var relicAt = player.Layout.Near((center.Item1 + 51, center.Item2 + 36));
        var totem1At = (X: center.Item1 + 21, Y: center.Item2 + 34, Rot: 5.88176f);
        var totem2At = (X: center.Item1 - 36, Y: center.Item2 - 15, Rot: 2.21657f);
        var dannigAt = player.Layout.Near((center.Item1 - 38, center.Item2 + 10));

        // Prefer exact olroth_arena.arm marker offsets and placed room points when present.
        if (ctrlObj is not null)
        {
            bossAt = player.Layout.Near((ctrlObj.X + 25, ctrlObj.Y + 13));
            relicAt = player.Layout.Near((ctrlObj.X + 51, ctrlObj.Y + 36));
            var pathMarkers = inside
                .Where(o => o.Type.EndsWith("DannigOlrothPathMarker", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(o => o.X)
                .ToArray();
            if (pathMarkers.Length > 0) dannigAt = player.Layout.Near((pathMarkers[0].X, pathMarkers[0].Y));
        }

        if (player.Layout.Level is { } lvl)
        {
            foreach (var rec in lvl.Records)
                foreach (var room in rec.Rooms)
                {
                    if (room.Orientation is < 0 or > 7) continue;
                    foreach (var p in room.Room.Points)
                    {
                        if (string.IsNullOrEmpty(p.Name)) continue;
                        if (!p.Name.Equals(OlrothRiFiTotem1Id, StringComparison.OrdinalIgnoreCase)
                            && !p.Name.Equals(OlrothRiFiTotem2Id, StringComparison.OrdinalIgnoreCase)
                            && !p.Name.Equals(OlrothRelicId, StringComparison.OrdinalIgnoreCase))
                            continue;
                        var (px, py, angle) = AreaObjects.Place(room, p.X, p.Y, p.Angle);
                        if (!rect.Contains(px, py, margin: 16)) continue;
                        if (p.Name.Equals(OlrothRiFiTotem1Id, StringComparison.OrdinalIgnoreCase))
                            totem1At = (px, py, angle);
                        else if (p.Name.Equals(OlrothRiFiTotem2Id, StringComparison.OrdinalIgnoreCase))
                            totem2At = (px, py, angle);
                        else if (p.Name.Equals(OlrothRelicId, StringComparison.OrdinalIgnoreCase))
                            relicAt = player.Layout.Near((px, py));
                    }
                }
        }

        var altarAt = altarObj is not null ? (altarObj.X, altarObj.Y) : player.Layout.Near((bossAt.X + 36, bossAt.Y + 6));

        var olroth = new OlrothState
        {
            ArenaRect = rect,
            BossX = bossAt.X,
            BossY = bossAt.Y,
            RelicX = relicAt.X,
            RelicY = relicAt.Y,
            Totem1X = totem1At.X,
            Totem1Y = totem1At.Y,
            Totem1Rotation = totem1At.Rot,
            Totem2X = totem2At.X,
            Totem2Y = totem2At.Y,
            Totem2Rotation = totem2At.Rot,
            DannigX = dannigAt.X,
            DannigY = dannigAt.Y,
            Controller = new PropRecord
            {
                Id = instance.World.TakeObjectId(),
                Type = OlrothControllerType,
                X = center.Item1,
                Y = center.Item2,
                States = new Dictionary<string, int> { ["fight"] = 0 },
            },
            AddSpawner1 = new PropRecord
            {
                Id = instance.World.TakeObjectId(),
                Type = OlrothAddSpawner1Type,
                X = spawner1Obj?.X ?? (center.Item1 - 47),
                Y = spawner1Obj?.Y ?? (center.Item2 + 31),
                Rotation = spawner1Obj?.Rotation ?? 0.92f,
                States = new Dictionary<string, int> { ["exploded"] = 0, ["active"] = 0 },
            },
            AddSpawner2 = new PropRecord
            {
                Id = instance.World.TakeObjectId(),
                Type = OlrothAddSpawner2Type,
                X = spawner2Obj?.X ?? (center.Item1 + 48),
                Y = spawner2Obj?.Y ?? (center.Item2 - 33),
                Rotation = spawner2Obj?.Rotation ?? -2.27f,
                States = new Dictionary<string, int> { ["exploded"] = 0, ["active"] = 0 },
            },
            Altar = new PropRecord
            {
                Id = instance.World.TakeObjectId(),
                Type = OlrothAltarType,
                X = altarAt.Item1,
                Y = altarAt.Item2,
                Rotation = altarObj?.Rotation ?? -1.26f,
                States = new Dictionary<string, int> { ["enabled"] = 0, ["visible"] = 0 },
            },
        };

        void CollectPhaseProps(
            string selType, string detType, string expType,
            List<PropRecord> sels, List<PropRecord> dets, List<PropRecord> exps, List<PropRecord> fuses,
            (int Dx, int Dy)[] defaultDets, (int Dx, int Dy)[] defaultExps)
        {
            foreach (var o in inside.Where(o => o.Type.Equals(selType, StringComparison.OrdinalIgnoreCase)))
                sels.Add(new PropRecord
                {
                    Id = instance.World.TakeObjectId(), Type = selType, X = o.X, Y = o.Y, Rotation = o.Rotation,
                    States = new Dictionary<string, int> { ["placed"] = 0, ["abandoned"] = 0 },
                });
            foreach (var o in inside.Where(o => o.Type.Equals(detType, StringComparison.OrdinalIgnoreCase)))
                dets.Add(new PropRecord
                {
                    Id = instance.World.TakeObjectId(), Type = detType, X = o.X, Y = o.Y, Rotation = o.Rotation,
                    States = new Dictionary<string, int> { ["placed"] = 0, ["activated"] = 0, ["abandoned"] = 0 },
                });
            foreach (var o in inside.Where(o => o.Type.Equals(expType, StringComparison.OrdinalIgnoreCase)))
                exps.Add(new PropRecord
                {
                    Id = instance.World.TakeObjectId(), Type = expType, X = o.X, Y = o.Y, Rotation = o.Rotation,
                    States = new Dictionary<string, int> { ["placed"] = 0, ["activated"] = 0, ["abandoned"] = 0 },
                });

            // Fallback positions if running in a synthetic/non-arm test layout.
            if (dets.Count == 0)
                foreach (var (dx, dy) in defaultDets)
                    dets.Add(new PropRecord
                    {
                        Id = instance.World.TakeObjectId(), Type = detType, X = center.Item1 + dx, Y = center.Item2 + dy,
                        States = new Dictionary<string, int> { ["placed"] = 0, ["activated"] = 0, ["abandoned"] = 0 },
                    });
            if (sels.Count == 0)
                foreach (var d in dets)
                    sels.Add(new PropRecord
                    {
                        Id = instance.World.TakeObjectId(), Type = selType, X = d.X, Y = d.Y, Rotation = d.Rotation,
                        States = new Dictionary<string, int> { ["placed"] = 0, ["abandoned"] = 0 },
                    });
            if (exps.Count == 0)
                foreach (var (dx, dy) in defaultExps)
                    exps.Add(new PropRecord
                    {
                        Id = instance.World.TakeObjectId(), Type = expType, X = center.Item1 + dx, Y = center.Item2 + dy,
                        States = new Dictionary<string, int> { ["placed"] = 0, ["activated"] = 0, ["abandoned"] = 0 },
                    });

            // Build fuse Beam links from first detonator to each explosive (re-anchored when a specific detonator is clicked).
            if (dets.Count > 0)
            {
                var anchor = dets[0];
                foreach (var exp in exps)
                {
                    fuses.Add(new PropRecord
                    {
                        Id = instance.World.TakeObjectId(),
                        Type = OlrothFuseType,
                        X = anchor.X,
                        Y = anchor.Y,
                        BeamFromId = anchor.Id,
                        BeamFromX = anchor.X,
                        BeamFromY = anchor.Y,
                        BeamToId = exp.Id,
                        BeamToX = exp.X,
                        BeamToY = exp.Y,
                        States = new Dictionary<string, int> { ["placed"] = 0, ["activated"] = 0 },
                    });
                }
            }
        }

        CollectPhaseProps(OlrothSelectable1Type, OlrothDetonator1Type, OlrothExplosive1Type,
            olroth.Selectables1, olroth.Detonators1, olroth.Explosives1, olroth.Fuses1,
            [(-36, -3), (48, 13)], [(-24, 64), (26, 38), (-41, 28)]);
        CollectPhaseProps(OlrothSelectable2Type, OlrothDetonator2Type, OlrothExplosive2Type,
            olroth.Selectables2, olroth.Detonators2, olroth.Explosives2, olroth.Fuses2,
            [(-29, -44), (22, -41)], [(27, 64), (42, -28), (-30, -14)]);

        Console.WriteLine($"[expedition] boss: registered Olroth arena at ({olroth.BossX}, {olroth.BossY}), relic ({olroth.RelicX}, {olroth.RelicY}), altar ({olroth.Altar.X}, {olroth.Altar.Y}), P1 dets={olroth.Detonators1.Count} exps={olroth.Explosives1.Count}, P2 dets={olroth.Detonators2.Count} exps={olroth.Explosives2.Count}");
        return olroth;
    }

    // ---- Surface Boss Unearthing (Medved EF 27 & Vorana EF 28) -----------------------------------------------------

    /// <summary>
    /// Called by <c>ExpeditionEncounter</c> when an Expedition explosive detonates at (<paramref name="x"/>, <paramref name="y"/>)
    /// with blast radius <paramref name="radius"/>. Unearths Medved (<c>EF 27</c>) or Vorana (<c>EF 28</c>) when the blast
    /// overlaps their sealed chamber (<c>expedition_obstructed</c>).
    /// </summary>
    public static async Task OnDetonationBlast(Player player, int x, int y, int radius)
    {
        if (!DataLoaded) LoadData();
        if (StateOf(player) is not { } state || player.Instance is not { } instance) return;

        await state.Gate.WaitAsync();
        try
        {
            if (!state.Built)
            {
                BuildBossRoomsLocked(player, instance, state);
                state.Built = true;
            }

            bool dirty = false;
            foreach (var surface in state.Surface)
            {
                if (surface.Unearthed || surface.Defeated) continue;
                int reach = Math.Max(8, radius + 4);
                bool hitsRoom = surface.RoomRect.OverlapsCircle(x, y, reach)
                    || Dist((x, y), (surface.Dispenser.X, surface.Dispenser.Y)) <= reach + 15;
                if (!hitsRoom) continue;

                if (!await SpawnSurfaceBossLocked(player, state, surface)) continue;
                surface.Unearthed = true;
                surface.Dispenser.Blocked = false;
                surface.Dispenser.States["expedition_detonated"] = 1;
                if (surface.Kind == "Vorana")
                    surface.Dispenser.States["vorana_explode"] = 1;
                Save(player, state);
                await BroadcastPropUpdateLocked(player, surface.Dispenser, unblock: true);
                dirty = false;
            }
            if (dirty) Save(player, state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task<bool> SpawnSurfaceBossLocked(Player player, InstanceBosses state, SurfaceBossState surface)
    {
        bool isMedved = surface.Kind == "Medved";
        string varietyId = isMedved ? MedvedId : VoranaId;
        int[] effects = isMedved ? MedvedEffects : VoranaEffects;

        var spawned = await EnsureScriptedBossAsync(player, varietyId, state.Level,
            (surface.Dispenser.X, surface.Dispenser.Y), surface.Dispenser.Rotation, effects,
            shape: obj =>
            {
                if (obj.StateMachine is { } sm)
                {
                    // ExpeditionMonsterEmergeNoMonster sets DisableRendering() on emerge=1 and EnableRendering() on
                    // effect=1: spawn with emerge=0, effect=1, glowboost=0 so Medved & Vorana render cleanly.
                    sm = sm.Set("emerge", 0).Set("effect", 1).Set("glowboost", 0).Set("active", 1).Set("boss_life_bar", 1);
                    if (isMedved) sm = sm.Set("point_light", 1);
                    else sm = sm.Set("appear", 1);
                    return obj with { StateMachine = sm };
                }
                return obj;
            });
        if (spawned is not var (bossId, boss)) return false;

        surface.BossId = bossId;
        boss.Aggro = true;
        double now = AreaTime(player);
        surface.NextSkillAt = now + 2.0;
        surface.NextSupportAt = now + 5.0;

        await EnsureBossBarAsync(player, bossId, boss);
        if (isMedved)
        {
            await SetBossStatesAsync(player, bossId, ("effect", 1), ("active", 1), ("point_light", 1), ("boss_life_bar", 1));
            await SpeakLineAsync(player, bossId, MedvedNpcRow, AudioMedvedIntro);
            await BroadcastTellAsync(player, "Medved, Feller of Heroes breaks free from the unearthed chamber!");
        }
        else
        {
            await SetBossStatesAsync(player, bossId, ("effect", 1), ("active", 1), ("appear", 1), ("boss_life_bar", 1));
            await SpeakLineAsync(player, bossId, VoranaNpcRow, AudioVoranaEmerge);
            await BroadcastTellAsync(player, "Vorana, Last to Fall erupts from the shattered tomb!");
        }
        Console.WriteLine($"[expedition] boss: unearthed {surface.Kind} 0x{bossId:x} at ({surface.Dispenser.X}, {surface.Dispenser.Y}), level {state.Level}");
        return true;
    }

    // ---- Object Presentation & Click Handling (Olroth 2-Click Dynamite/Detonator + Verisium Altar) -----------------

    static IEnumerable<PropRecord> AllProps(InstanceBosses state)
    {
        foreach (var s in state.Surface) yield return s.Dispenser;
        if (state.Uhtred is { } u)
            foreach (var b in u.Beams) yield return b;
        if (state.Olroth is { } o)
        {
            yield return o.Controller;
            yield return o.AddSpawner1;
            yield return o.AddSpawner2;
            yield return o.Altar;
            foreach (var p in o.Selectables1) yield return p;
            foreach (var p in o.Selectables2) yield return p;
            foreach (var p in o.Detonators1) yield return p;
            foreach (var p in o.Detonators2) yield return p;
            foreach (var p in o.Explosives1) yield return p;
            foreach (var p in o.Explosives2) yield return p;
            foreach (var p in o.Fuses1) yield return p;
            foreach (var p in o.Fuses2) yield return p;
        }
    }

    static async Task PresentAllPropsLocked(Player player, InstanceBosses state)
    {
        if (player.Closed || player.LeavingArea) return;
        var shown = ShownObjects.GetOrCreateValue(player);
        foreach (var prop in AllProps(state))
        {
            if (prop.Id == 0 || prop.Removed) continue;
            if (prop.Blocked)
                player.SetObjectBlocker(prop.Id, prop.X, prop.Y, 12, false,
                    collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(prop.Type));
            if (HasObject(player, prop.Id)) continue;
            if (BuildPropCreatePacket(prop) is not { } blob) continue;
            shown.Add(prop.Id);
            await SendWorldCreate(player, prop.Id, () => blob,
                $"Expedition boss prop {prop.Type[(prop.Type.LastIndexOf('/') + 1)..]} 0x{prop.Id:x}",
                wake: false, awaitBirth: false);
        }
    }

    static byte[]? BuildPropCreatePacket(PropRecord prop)
    {
        if (prop.Type.Equals(OlrothFuseType, StringComparison.OrdinalIgnoreCase))
        {
            if (prop.BeamFromId == 0 || prop.BeamToId == 0) return null;
            var (_, baseStates) = ExpeditionTables.ObjectType(OlrothFuseType);
            int[] values = BuildStateValues(baseStates, prop.States);
            var beam = new ExpeditionWire.Beam(
                new(prop.BeamFromId, (prop.BeamFromX, prop.BeamFromY)), ExpeditionWire.BeamDetonator,
                new(prop.BeamToId, (prop.BeamToX, prop.BeamToY)), ExpeditionWire.BeamExplosive);
            byte[]? fuseBlob = ExpeditionWire.Object(OlrothFuseType, (prop.X, prop.Y), prop.Rotation,
                stateValues: values, beam: beam);
            return fuseBlob is null ? null : InstanceEntities.CreateObject(prop.Id, InstanceEntities.ObjectTypeHash(prop.Type), fuseBlob);
        }

        if (!ObjectDefs.TryGetValue(prop.Type, out var def)) return null;
        var sm = ApplyStates(def.States, prop.States);
        if (!QuestObject.CanSerialize(def.Components, sm is not null)) return null;
        var obj = new QuestObject(prop.X, prop.Y, def.Components, prop.Rotation, Blocked: prop.Blocked)
        {
            Awake = true,
            StateMachine = sm,
        };
        return InstanceEntities.CreateObject(prop.Id, InstanceEntities.ObjectTypeHash(prop.Type), obj.Blob());
    }

    static StateMachineData? ApplyStates(StateMachineData? template, Dictionary<string, int> values)
    {
        if (template is null) return null;
        var current = template;
        foreach (var (k, v) in values) current = current.Set(k, v);
        return current;
    }

    static int[] BuildStateValues(StateMachineData? template, Dictionary<string, int> values)
    {
        if (template is null) return [];
        var sm = ApplyStates(template, values)!;
        return [.. sm.SharedStates];
    }

    static async Task BroadcastPropUpdateLocked(Player runner, PropRecord prop, bool unblock = false)
    {
        byte[]? statePacket = null;
        if (prop.Type.Equals(OlrothFuseType, StringComparison.OrdinalIgnoreCase))
        {
            var (_, baseStates) = ExpeditionTables.ObjectType(OlrothFuseType);
            statePacket = ExpeditionWire.StateUpdate(prop.Id, OlrothFuseType, BuildStateValues(baseStates, prop.States), overridden: false);
        }
        else if (ObjectDefs.TryGetValue(prop.Type, out var def) && def.States is not null)
        {
            int idx = ComponentIndex(def.Components, "StateMachine");
            if (idx >= 0)
                statePacket = InstanceEntities.StateMachineUpdate(prop.Id, (byte)idx, ApplyStates(def.States, prop.States)!);
        }

        byte[]? blockagePacket = unblock ? InstanceEntities.BlockageUpdate(prop.Id, false) : null;
        if (unblock) ClearBlockerForAll(runner, prop.Id);
        await Shared(runner, async member =>
        {
            if (member.Closed || member.LeavingArea) return;
            if (statePacket is not null)
                await SendWorldRecord(member, prop.Id, statePacket, null);
            if (blockagePacket is not null)
                await SendWorldRecord(member, prop.Id, blockagePacket, null);
        });
    }

    static async Task BroadcastPropRemovalLocked(Player runner, PropRecord prop)
    {
        if (prop.Removed) return;
        prop.Removed = true;
        ClearShownForAll(runner, prop.Id);
        await Shared(runner, member => member.Closed || member.LeavingArea
            ? Task.CompletedTask
            : SendWorldRemoval(member, prop.Id, null));
    }

    static async Task<bool> OnObjectUseAsync(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!IsBossHostArea(player) || StateOf(player) is not { } state || state.Olroth is not { } olroth)
            return false;

        // 1) Verisium Altar (Olroth Bloodline selector) once Olroth is defeated.
        if (olroth.Altar.Id == use.TargetId)
        {
            if (olroth.FightState < 8 && !olroth.Defeated) return true;
            return await HandleOlrothAltarClickAsync(player, olroth.Altar, use, requestedAt);
        }

        // 2) Olroth Phase 1 & 2 2-click Dynamite/Detonator puzzle (states 3 and 6).
        if (olroth.FightState == 3)
        {
            if (olroth.Selectables1.FirstOrDefault(s => !s.Removed && s.Id == use.TargetId) is { } sel1)
                return await HandleOlrothSelectableClickAsync(player, state, olroth, phase: 1, sel1, use, requestedAt);
            if (olroth.Detonators1.FirstOrDefault(d => !d.Removed && d.Id == use.TargetId) is { } det1)
                return await HandleOlrothDetonatorClickAsync(player, state, olroth, phase: 1, det1, use, requestedAt);
        }
        else if (olroth.FightState == 6)
        {
            if (olroth.Selectables2.FirstOrDefault(s => !s.Removed && s.Id == use.TargetId) is { } sel2)
                return await HandleOlrothSelectableClickAsync(player, state, olroth, phase: 2, sel2, use, requestedAt);
            if (olroth.Detonators2.FirstOrDefault(d => !d.Removed && d.Id == use.TargetId) is { } det2)
                return await HandleOlrothDetonatorClickAsync(player, state, olroth, phase: 2, det2, use, requestedAt);
        }
        return false;
    }

    static async Task<bool> HandleOlrothAltarClickAsync(Player player, PropRecord altar,
        InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        int reach = Math.Max(3, StationaryCollision.Resolve(OlrothAltarType).Size);
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, altar.X, altar.Y, reach, out var walk))
            return true;

        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, altar.X, altar.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: altar.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;

        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerWalk.InWalkUpRange(stop, (altar.X, altar.Y), reach))
        {
            byte bloodlineRow = Descendancies.Find("Olroth")?.Index ?? DefaultOlrothDescendancyRow;
            await TryOpenBloodlineAltar(player, bloodlineRow);
        }
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    static async Task<bool> HandleOlrothSelectableClickAsync(Player player, InstanceBosses state, OlrothState olroth,
        int phase, PropRecord selectable, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, selectable.X, selectable.Y, 6, out var walk))
            return true;

        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, selectable.X, selectable.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: selectable.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;

        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerWalk.InWalkUpRange(stop, (selectable.X, selectable.Y), 8))
        {
            await state.Gate.WaitAsync();
            try { await PlaceOlrothDynamiteLocked(player, state, olroth, phase, selectable); }
            finally { state.Gate.Release(); }
        }
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    static async Task<bool> HandleOlrothDetonatorClickAsync(Player player, InstanceBosses state, OlrothState olroth,
        int phase, PropRecord detonator, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, detonator.X, detonator.Y, 6, out var walk))
            return true;

        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, detonator.X, detonator.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: detonator.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;

        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerWalk.InWalkUpRange(stop, (detonator.X, detonator.Y), 8))
        {
            await state.Gate.WaitAsync();
            try { await DetonateOlrothExplosivesLocked(player, state, olroth, phase, detonator); }
            finally { state.Gate.Release(); }
        }
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    /// <summary>Click 1 of Olroth's 2-click Dynamite/Detonator puzzle: commits the chosen detonator and explosives to <c>placed=2</c>.</summary>
    static async Task PlaceOlrothDynamiteLocked(Player player, InstanceBosses state, OlrothState olroth, int phase, PropRecord clicked)
    {
        int expectedState = phase == 1 ? 3 : 6;
        if (olroth.FightState != expectedState) return;
        uint alreadyChosen = phase == 1 ? olroth.ChosenDetonator1Id : olroth.ChosenDetonator2Id;
        if (alreadyChosen != 0) return;

        var sels = phase == 1 ? olroth.Selectables1 : olroth.Selectables2;
        var dets = phase == 1 ? olroth.Detonators1 : olroth.Detonators2;
        var exps = phase == 1 ? olroth.Explosives1 : olroth.Explosives2;
        var fuses = phase == 1 ? olroth.Fuses1 : olroth.Fuses2;

        // Pick the co-located detonator matching the clicked selectable.
        var chosen = dets.OrderBy(d => Dist((d.X, d.Y), (clicked.X, clicked.Y))).FirstOrDefault();
        if (chosen is null) return;

        if (phase == 1) olroth.ChosenDetonator1Id = chosen.Id;
        else olroth.ChosenDetonator2Id = chosen.Id;

        // Commit every in-memory transition and persist before awaiting broadcasts so a socket drop cannot soft-lock Click 1.
        var toRemoveIds = new List<uint>();
        foreach (var s in sels)
            if (!s.Removed) { s.Removed = true; toRemoveIds.Add(s.Id); }
        foreach (var d in dets)
        {
            if (d.Id == chosen.Id) d.States["placed"] = 2;
            else
            {
                d.States["abandoned"] = 1;
                if (!d.Removed) { d.Removed = true; toRemoveIds.Add(d.Id); }
            }
        }
        foreach (var e in exps) e.States["placed"] = 2;
        var reanchoredFuses = new List<PropRecord>();
        foreach (var f in fuses)
        {
            f.States["placed"] = 2;
            if (f.BeamFromId != chosen.Id)
            {
                if (!f.Removed && f.Id != 0) toRemoveIds.Add(f.Id);
                f.Id = player.Instance.World.TakeObjectId();
                f.Removed = false;
                f.X = chosen.X;
                f.Y = chosen.Y;
                f.BeamFromId = chosen.Id;
                f.BeamFromX = chosen.X;
                f.BeamFromY = chosen.Y;
                reanchoredFuses.Add(f);
            }
        }
        Save(player, state);

        foreach (uint oldId in toRemoveIds)
        {
            ClearShownForAll(player, oldId);
            await Shared(player, member => member.Closed || member.LeavingArea
                ? Task.CompletedTask
                : SendWorldRemoval(member, oldId, null));
        }
        await BroadcastPropUpdateLocked(player, chosen);
        foreach (var e in exps)
            await BroadcastPropUpdateLocked(player, e);
        foreach (var f in fuses)
        {
            if (reanchoredFuses.Contains(f))
            {
                if (BuildPropCreatePacket(f) is { } fuseBlob)
                {
                    MarkShownForAll(player, f.Id);
                    await Shared(player, member => HasObject(member, f.Id)
                        ? Task.CompletedTask
                        : SendWorldCreate(member, f.Id, () => fuseBlob, $"Olroth re-anchored fuse 0x{f.Id:x}", wake: false, awaitBirth: false));
                }
            }
            else
            {
                await BroadcastPropUpdateLocked(player, f);
            }
        }

        await BroadcastTellAsync(player, "Explosives placed! Activate the Detonator to blast the Triskelion Flame!");
        Console.WriteLine($"[expedition] olroth: phase {phase} Click 1 placed detonator 0x{chosen.Id:x} at ({chosen.X}, {chosen.Y})");
    }

    /// <summary>Click 2 of Olroth's 2-click Dynamite/Detonator puzzle: detonates explosives, shatters Relic shield, advances fight state.</summary>
    static async Task DetonateOlrothExplosivesLocked(Player player, InstanceBosses state, OlrothState olroth, int phase, PropRecord detonator)
    {
        int expectedState = phase == 1 ? 3 : 6;
        if (olroth.FightState != expectedState) return;
        uint chosenId = phase == 1 ? olroth.ChosenDetonator1Id : olroth.ChosenDetonator2Id;
        if (chosenId == 0 || chosenId != detonator.Id) return;

        var exps = phase == 1 ? olroth.Explosives1 : olroth.Explosives2;
        var fuses = phase == 1 ? olroth.Fuses1 : olroth.Fuses2;
        var addSpawner = phase == 1 ? olroth.AddSpawner1 : olroth.AddSpawner2;

        // Commit state transition, vulnerability restore, and persistence before awaiting broadcasts.
        detonator.States["activated"] = 1;
        foreach (var f in fuses) f.States["activated"] = 1;
        foreach (var e in exps) e.States["activated"] = 1;
        addSpawner.States["active"] = 0;
        addSpawner.States["exploded"] = 2;
        SpawnedMonster? boss = null;
        bool clearedBoss = olroth.BossId != 0 && player.Area.Monsters.TryGetValue(olroth.BossId, out boss);
        if (clearedBoss && boss is not null)
        {
            SetBossInvulnerable(player, olroth.BossId, boss, false);
            boss.LifePhases?.Finish();
            if (phase >= 2) boss.LifePhases = null;
        }
        int nextFight = phase == 1 ? 4 : 7;
        olroth.FightState = nextFight;
        olroth.Controller.States["fight"] = nextFight;
        olroth.NextSkillAt = AreaTime(player) + 1.4;
        Save(player, state);

        await BroadcastPropUpdateLocked(player, detonator);
        foreach (var f in fuses)
            await BroadcastPropUpdateLocked(player, f);
        foreach (var e in exps)
            await BroadcastPropUpdateLocked(player, e);
        await BroadcastPropUpdateLocked(player, addSpawner);
        if (olroth.RelicId != 0)
            await SetBossStatesAsync(player, olroth.RelicId, ("exploded", phase), ("skills", 0));
        if (clearedBoss)
            await SetBossStatesAsync(player, olroth.BossId, ("invulnerable", 0));
        await SetOlrothFightStateLocked(player, state, olroth, nextFight);

        await SpeakLineAsync(player, olroth.BossId, OlrothNpcRow, phase == 1 ? AudioOlrothDoom : AudioOlrothHold);
        await BroadcastTellAsync(player, phase == 1
            ? "The explosives shatter the Triskelion Flame's ward! Olroth is vulnerable once more!"
            : "The Triskelion Flame is crippled! Finish Olroth!");
        Console.WriteLine($"[expedition] olroth: phase {phase} Click 2 detonated 0x{detonator.Id:x} -> fight={nextFight}, relic.exploded={phase}");
    }

    // ---- Main Tick Loop (all 4 boss controllers) -------------------------------------------------------------------

    static Func<Player, double, Task>? TickFor(Player player) =>
        IsBossHostArea(player) ? StepBossesAsync : null;

    static async Task StepBossesAsync(Player runner, double seconds)
    {
        if (runner.Closed || runner.LeavingArea || runner.Paused || !IsMonsterRunner(runner)) return;
        if (StateOf(runner) is not { } state || !state.Built) return;
        if (!await state.Gate.WaitAsync(0)) return;
        try
        {
            double now = AreaTime(runner);
            bool dirty = false;

            foreach (var surface in state.Surface)
            {
                if (!surface.Unearthed || surface.Defeated) continue;
                dirty |= surface.Kind == "Medved"
                    ? await StepMedvedLocked(runner, state, surface, now)
                    : await StepVoranaLocked(runner, state, surface, now);
            }

            if (state.Uhtred is { Defeated: false } uhtred)
                dirty |= await StepUhtredLocked(runner, state, uhtred, now);

            if (state.Olroth is { Defeated: false } olroth)
                dirty |= await StepOlrothLocked(runner, state, olroth, now);

            if (dirty) Save(runner, state);
        }
        finally { state.Gate.Release(); }
    }

    // ---- 1. Medved, Feller of Heroes (MV 9308) ---------------------------------------------------------------------

    static async Task<bool> StepMedvedLocked(Player runner, InstanceBosses state, SurfaceBossState s, double now)
    {
        if (s.BossId == 0 || !runner.Area.Monsters.TryGetValue(s.BossId, out var boss) || boss.Dead || boss.Life == 0)
            return false;

        TrimDeadAdds(runner, s.Adds);
        var target = NearestPlayer(runner, boss.Walk.Position(now), 140);
        if (target is null) return false;

        bool dirty = false;
        double hpPct = boss.MaxLife > 0 ? (double)boss.Life * 100.0 / boss.MaxLife : 0;

        // Cultist weapon-throw phases at 70% (Heal), 45% (Enrage), 20% (Explode).
        if ((s.PhaseMask & 1) == 0 && hpPct <= 70)
        {
            s.PhaseMask |= 1;
            dirty = true;
            await TriggerMedvedCultistPhaseLocked(runner, state, s, boss, now, GeMedvedThrowHeal, MedvedCultistHealId, AudioMedvedHealer, "Medved summons a Cleric of the Broken Circle to mend his wounds!");
        }
        else if ((s.PhaseMask & 2) == 0 && hpPct <= 45)
        {
            s.PhaseMask |= 2;
            dirty = true;
            await TriggerMedvedCultistPhaseLocked(runner, state, s, boss, now, GeMedvedThrowEnrage, MedvedCultistEnrageId, AudioMedvedBuff, "Medved summons a Fanatic of the Broken Circle!");
        }
        else if ((s.PhaseMask & 4) == 0 && hpPct <= 20)
        {
            s.PhaseMask |= 4;
            dirty = true;
            await SetBossStatesAsync(runner, s.BossId, ("explodebuff", 1));
            await TriggerMedvedCultistPhaseLocked(runner, state, s, boss, now, GeMedvedThrowExplode, MedvedCultistExplodeId, AudioMedvedBuff, "Medved summons an Arch-Druid of the Broken Circle!");
        }

        // Cultist support pulse: Heal cultist mends Medved; Enrage/Explode cultists empower Medved.
        if (now >= s.NextSupportAt)
        {
            s.NextSupportAt = now + 4.0;
            bool hasHealer = false, hasEnrage = false;
            foreach (uint addId in s.Adds)
            {
                if (!runner.Area.Monsters.TryGetValue(addId, out var m) || m.Dead) continue;
                if (m.Variety?.Id == MedvedCultistHealId)
                {
                    hasHealer = true;
                    await SetBossStatesAsync(runner, addId, ("epk1", 2), ("epk2", 2), ("epk3", 2));
                }
                else if (m.Variety?.Id == MedvedCultistEnrageId)
                {
                    hasEnrage = true;
                    await SetBossStatesAsync(runner, addId, ("epk1", 2), ("epk2", 2), ("epk3", 2));
                }
            }
            await SetBossStatesAsync(runner, s.BossId, ("glowboost", hasEnrage ? 1 : 0));
            if (hasHealer && boss.Life < boss.MaxLife)
            {
                uint heal = Math.Max(1u, boss.MaxLife / 25);
                boss.Life = (uint)Math.Min(boss.MaxLife, boss.Life + heal);
                await BroadcastLifeUpdateAsync(runner, s.BossId, boss.Life);
            }
        }

        if (now < s.NextSkillAt || now < boss.BusyUntil) return dirty;

        var pos = boss.Walk.Position(now);
        var tPos = target.Walk.Position(now);
        double dist = Dist(pos, tPos);
        bool enraged = s.Adds.Any(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Variety?.Id == MedvedCultistEnrageId);
        double dmgScale = enraged ? 1.25 : 1.0;

        int pick = s.SkillCursor++ % 6;
        if (dist > 34)
        {
            // Leap impact gap-closer or boulder throw at long range.
            if (pick % 2 == 0)
            {
                await PlayBossSkillAsync(runner, s.BossId, boss, MedvedEffects, GeMedvedLeap, tPos, now, 1.0, target.Id);
                var land = WalkableNear(runner, tPos);
                await TeleportBossAsync(runner, s.BossId, boss, land, now);
                var atk = BuildBossAttack(runner, boss, MedvedEffects, GeMedvedLeap, scale: 1.45 * dmgScale, range: 26);
                await HitCircleAsync(runner, s.BossId, boss, atk, land, 22, () => !boss.Dead);
            }
            else
            {
                var boulder = BuildBossAttack(runner, boss, MedvedEffects, GeMedvedBoulder, scale: 1.25 * dmgScale, range: 65,
                    projectile: new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/MedvedBossThrownWeapon", 520, Lobbed: true, 3) { AreaRadius = 12 });
                LaunchBossSwing(runner, s.BossId, boss, boulder, now, area: true, radius: 12);
            }
            s.NextSkillAt = now + (enraged ? 1.8 : 2.3);
            return false;
        }

        switch (pick)
        {
            case 0:
            case 3:
                // 3-hit Combo Attack + Impact slam.
                await PlayBossSkillAsync(runner, s.BossId, boss, MedvedEffects, GeMedvedCombo, tPos, now, 1.1, target.Id);
                var comboAtk = BuildBossAttack(runner, boss, MedvedEffects, GeMedvedComboImpact, scale: 1.35 * dmgScale, range: 24);
                await HitConeAsync(runner, s.BossId, boss, comboAtk, pos, Math.Atan2(tPos.Y - pos.Y, tPos.X - pos.X), Math.PI / 3, 24, () => !boss.Dead);
                break;
            case 1:
                // Spider Geyser: spawns Arachnid Familiar adds around player.
                await PlayBossSkillAsync(runner, s.BossId, boss, MedvedEffects, GeMedvedSpiderGeyser, tPos, now, 1.0, target.Id);
                await SpeakLineAsync(runner, s.BossId, MedvedNpcRow, AudioMedvedSwarm);
                if (s.Adds.Count < 8 && Monsters.Find(MedvedSpiderId) is { Supported: true } spiderVar)
                {
                    var rng = AreaRng(runner);
                    for (int i = 0; i < 3 && s.Adds.Count < 8; i++)
                    {
                        var spot = WalkableNear(runner, (tPos.X + rng.Next(-14, 15), tPos.Y + rng.Next(-14, 15)));
                        uint aid = await SpawnMonster(runner, spiderVar, state.Level, MonsterRarity.Normal, spot.X, spot.Y, alone: false,
                            owned: (_, m) => m.Aggro = true);
                        if (aid != 0) s.Adds.Add(aid);
                    }
                }
                break;
            case 2:
                // Double melee cleave.
                var dbl = BuildBossAttack(runner, boss, MedvedEffects, GeMedvedMeleeDouble, scale: 1.15 * dmgScale, range: 22);
                LaunchBossSwing(runner, s.BossId, boss, dbl, now, area: true, radius: 16);
                break;
            case 4:
                // Boulder throw.
                var rock = BuildBossAttack(runner, boss, MedvedEffects, GeMedvedBoulder, scale: 1.3 * dmgScale, range: 60,
                    projectile: new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/MedvedBossThrownWeapon", 500, Lobbed: true, 3) { AreaRadius = 11 });
                LaunchBossSwing(runner, s.BossId, boss, rock, now, area: true, radius: 11);
                break;
            default:
                // Step closer + melee hit.
                if (dist > 14) await MoveBossAsync(runner, s.BossId, boss, tPos, now);
                else
                {
                    var melee = BuildBossAttack(runner, boss, MedvedEffects, GeMedvedMeleeSingle, scale: 1.05 * dmgScale, range: 18);
                    LaunchBossSwing(runner, s.BossId, boss, melee, now);
                }
                break;
        }
        s.NextSkillAt = now + (enraged ? 1.7 : 2.2);
        return false;
    }

    static async Task TriggerMedvedCultistPhaseLocked(Player runner, InstanceBosses state, SurfaceBossState s,
        SpawnedMonster boss, double now, int throwEffect, string cultistId, ushort audioRow, string announce)
    {
        var pos = boss.Walk.Position(now);
        var rng = AreaRng(runner);
        var spot = WalkableNear(runner, (pos.X + rng.Next(-16, 17), pos.Y + rng.Next(-16, 17)));
        await PlayBossSkillAsync(runner, s.BossId, boss, MedvedEffects, throwEffect, spot, now, 0.9);
        await SpeakLineAsync(runner, s.BossId, MedvedNpcRow, audioRow);
        if (Monsters.Find(cultistId) is { Supported: true } cultistVar)
        {
            uint cid = await SpawnMonster(runner, cultistVar, state.Level, MonsterRarity.Rare, spot.X, spot.Y, alone: false,
                shape: obj => obj.StateMachine is { } sm
                    ? obj with { StateMachine = sm.Set("emerge", 0).Set("effect", 1).Set("glowboost", 0).Set("epk1", 1).Set("epk2", 1).Set("epk3", 1) }
                    : obj,
                owned: (_, m) => m.Aggro = true);
            if (cid != 0)
            {
                s.Adds.Add(cid);
                await SetBossStatesAsync(runner, cid, ("effect", 1), ("epk1", 1));
            }
        }
        await BroadcastTellAsync(runner, announce);
    }

    // ---- 2. Vorana, Last to Fall (MV 9243) -------------------------------------------------------------------------

    static async Task<bool> StepVoranaLocked(Player runner, InstanceBosses state, SurfaceBossState s, double now)
    {
        if (s.BossId == 0 || !runner.Area.Monsters.TryGetValue(s.BossId, out var boss) || boss.Dead || boss.Life == 0)
            return false;

        TrimDeadAdds(runner, s.Adds);
        var target = NearestPlayer(runner, boss.Walk.Position(now), 140);
        if (target is null) return false;

        // Volatile Orbs detonate when reaching a player.
        if (now >= s.NextSupportAt)
        {
            s.NextSupportAt = now + 0.6;
            for (int i = s.Adds.Count - 1; i >= 0; i--)
            {
                uint orbId = s.Adds[i];
                if (!runner.Area.Monsters.TryGetValue(orbId, out var orb) || orb.Dead || orb.Variety?.Id != VoranaVolatileId) continue;
                var oPos = orb.Walk.Position(now);
                var pHit = NearestPlayer(runner, oPos, 11);
                if (pHit is not null)
                {
                    var blast = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaOrbExplode, scale: 1.15, range: 16, physToColdPct: 50, forceSpell: true);
                    await HitCircleAsync(runner, orbId, orb, blast, oPos, 14, () => true);
                    await DespawnMonsterAsync(runner, orbId);
                    s.Adds.RemoveAt(i);
                }
            }
        }

        if (now < s.NextSkillAt || now < boss.BusyUntil) return false;

        var pos = boss.Walk.Position(now);
        var tPos = target.Walk.Position(now);
        double dist = Dist(pos, tPos);
        int pick = s.SkillCursor++ % 7;

        if (dist > 32)
        {
            // Fast teleport or dash-slash closure (use DTTExpeditionVorana anim=DodgeForward, never anim-less GAVoranaDash).
            if (pick % 2 == 0)
            {
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaDashToTarget, tPos, now, 0.85, target.Id);
                var dest = WalkableNear(runner, tPos);
                await TeleportBossAsync(runner, s.BossId, boss, dest, now);
                var slash = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaDashSlash, scale: 1.35, range: 20);
                await HitSegmentAsync(runner, s.BossId, boss, slash, pos, dest, 10, () => !boss.Dead);
            }
            else
            {
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaTeleportFast, tPos, now, 0.6, target.Id);
                var flank = WalkableNear(runner, (tPos.X + (pos.X < tPos.X ? -8 : 8), tPos.Y));
                await TeleportBossAsync(runner, s.BossId, boss, flank, now);
            }
            s.NextSkillAt = now + 1.6;
            return false;
        }

        switch (pick)
        {
            case 0:
                // Dual Strike twin cleave.
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaDualStrike, tPos, now, 0.8, target.Id);
                var dual = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaDualStrike, scale: 1.25, range: 22);
                await HitConeAsync(runner, s.BossId, boss, dual, pos, Math.Atan2(tPos.Y - pos.Y, tPos.X - pos.X), Math.PI / 3.5, 22, () => !boss.Dead);
                break;
            case 1:
                // Lacerate twin slash waves (play DualStrike animation; GAExpeditionVoranaLacerate has Animation=NULL -> GroundSlam).
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaDualStrike, tPos, now, 0.9, target.Id);
                var lac = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaLacerate, scale: 1.2, range: 36);
                await HitConeAsync(runner, s.BossId, boss, lac, pos, Math.Atan2(tPos.Y - pos.Y, tPos.X - pos.X), Math.PI / 4, 34, () => !boss.Dead);
                break;
            case 2:
                // Combo Attack (Left -> Right -> Whirl).
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaCombo, tPos, now, 1.1, target.Id);
                var whirl = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaComboWhirl, scale: 1.4, range: 22);
                await HitCircleAsync(runner, s.BossId, boss, whirl, pos, 20, () => !boss.Dead);
                break;
            case 3:
                // Cyclone spin toward player + impact.
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaCyclone, tPos, now, 1.15, target.Id);
                var stepTo = WalkableNear(runner, ((pos.X + tPos.X) / 2, (pos.Y + tPos.Y) / 2));
                await MoveBossAsync(runner, s.BossId, boss, stepTo, now);
                var cyc = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaCycloneImpact, scale: 1.3, range: 20);
                await HitCircleAsync(runner, s.BossId, boss, cyc, stepTo, 18, () => !boss.Dead);
                break;
            case 4:
                // Spawn Vorana Volatile homing orbs (play SpellBuff teleport cast rather than non-ReaperBoss GE 1919).
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaTeleportFast, tPos, now, 0.8, target.Id);
                if (s.Adds.Count < 4 && Monsters.Find(VoranaVolatileId) is { Supported: true } orbVar)
                {
                    var rng = AreaRng(runner);
                    for (int i = 0; i < 2 && s.Adds.Count < 4; i++)
                    {
                        var spot = WalkableNear(runner, (pos.X + rng.Next(-10, 11), pos.Y + rng.Next(-10, 11)));
                        uint oid = await SpawnMonster(runner, orbVar, state.Level, MonsterRarity.Normal, spot.X, spot.Y, alone: false,
                            owned: (_, m) => m.Aggro = true);
                        if (oid != 0) s.Adds.Add(oid);
                    }
                }
                break;
            case 5:
                // Teleport strike.
                await PlayBossSkillAsync(runner, s.BossId, boss, VoranaEffects, GeVoranaTeleport, tPos, now, 0.75, target.Id);
                await TeleportBossAsync(runner, s.BossId, boss, WalkableNear(runner, tPos), now);
                var strike = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaDashSlash, scale: 1.25, range: 18);
                await HitCircleAsync(runner, s.BossId, boss, strike, tPos, 16, () => !boss.Dead);
                break;
            default:
                var melee = BuildBossAttack(runner, boss, VoranaEffects, GeVoranaMelee, scale: 1.05, range: 18);
                LaunchBossSwing(runner, s.BossId, boss, melee, now);
                break;
        }
        s.NextSkillAt = now + 1.85;
        return false;
    }

    // ---- 3. Uhtred, Covetous Traitor (MV 9240, WA 1825) ------------------------------------------------------------

    static async Task<bool> StepUhtredLocked(Player runner, InstanceBosses state, UhtredState u, double now)
    {
        if (!runner.Instance.World.Populated) return false;
        // Trigger fight when a player enters Uhtred's arena rect.
        var challenger = ActivePlayers(runner).FirstOrDefault(p =>
            p.PlayerLife > 0 && u.ArenaRect.Contains(p.Walk.Position(now).X, p.Walk.Position(now).Y, margin: 4)
            && Dist(p.Walk.Position(now), (u.CenterX, u.CenterY)) <= 90);

        if (!u.Started)
        {
            if (challenger is null) return false;
            var spawned = await EnsureScriptedBossAsync(runner, UhtredId, state.Level,
                (u.BossSpawnX, u.BossSpawnY), 1.57f, UhtredEffects,
                shape: obj => obj.StateMachine is { } sm
                    ? obj with { StateMachine = sm.Set("emerge", 1).Set("visible", 1).Set("fightstarted", 1).Set("point_light", 1).Set("boss_life_bar", 1) }
                    : obj);
            if (spawned is not var (bossId, spawnedBoss)) return false;

            u.Started = true;
            u.BossId = bossId;
            spawnedBoss.Aggro = true;
            spawnedBoss.LifePhases = new LifePhaseGate([65, 30]);
            u.NextSkillAt = now + 1.8;
            u.NextBeamTickAt = now + 5.0;
            await EnsureBossBarAsync(runner, bossId, spawnedBoss);
            await SetBossStatesAsync(runner, bossId, ("emerge", 1), ("visible", 1), ("fightstarted", 1), ("point_light", 1), ("boss_life_bar", 1));
            await SpeakLineAsync(runner, bossId, UhtredNpcRow, AudioUhtredIntro);
            await BroadcastTellAsync(runner, "Uhtred, Covetous Traitor rises within the Precursor Shrine!");
            Console.WriteLine($"[expedition] boss: Uhtred 0x{bossId:x} awakened at ({u.BossSpawnX}, {u.BossSpawnY})");
            return true;
        }

        if (u.BossId == 0 || !runner.Area.Monsters.TryGetValue(u.BossId, out var boss) || boss.Dead || boss.Life == 0)
            return false;

        if (u.MirrorStage >= 2 && !u.InMirrorPhase) boss.LifePhases = null;
        else boss.LifePhases ??= RestoreUhtredLifePhases(u);
        TrimDeadAdds(runner, u.Adds);

        // Mirror intermission at 65% and 30% HP.
        if (!u.InMirrorPhase && boss.LifePhases is { } uhtredPhases && uhtredPhases.Begin(boss.Life, boss.MaxLife))
        {
            u.InMirrorPhase = true;
            u.MirrorStage++;
            u.MirrorEndsAt = now + 12.0;
            await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, GeUhtredSubmerge, (u.CenterX, u.CenterY), now, 1.0);
            SetBossInvulnerable(runner, u.BossId, boss, true);
            await SetBossStatesAsync(runner, u.BossId, ("visible", 0));
            await SpeakLineAsync(runner, u.BossId, UhtredNpcRow, AudioUhtredDive);
            await SpawnUhtredMirrorAddsLocked(runner, state, u);
            await ActivateUhtredBeamsLocked(runner, u, (u.MirrorStage % 4) + 1);
            await BroadcastTellAsync(runner, "Uhtred slips into the mirror! Defeat his guardians and evade the cosmic beams!");
            return true;
        }

        if (u.InMirrorPhase)
        {
            if (now >= u.NextBeamTickAt)
            {
                u.NextBeamTickAt = now + 1.6;
                await DamageUhtredBeamLanesLocked(runner, u, boss);
            }
            if (u.Adds.Count == 0 || now >= u.MirrorEndsAt)
            {
                u.InMirrorPhase = false;
                SetBossInvulnerable(runner, u.BossId, boss, false);
                boss.LifePhases?.Finish();
                if (u.MirrorStage >= 2) boss.LifePhases = null;
                u.NextSkillAt = now + 1.5;
                Save(runner, state);
                await ActivateUhtredBeamsLocked(runner, u, 0);
                await TeleportBossAsync(runner, u.BossId, boss, (u.CenterX, u.CenterY), now);
                await SetBossStatesAsync(runner, u.BossId, ("visible", 1));
                await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, GeUhtredEmerge, (u.CenterX, u.CenterY), now, 1.0);
                return false;
            }
            return false;
        }

        if (challenger is null || now < u.NextSkillAt || now < boss.BusyUntil) return false;

        var pos = boss.Walk.Position(now);
        var tPos = challenger.Walk.Position(now);
        int pick = u.SkillCursor++ % 6;

        switch (pick)
        {
            case 0:
                // Basic / Close cosmic projectile burst.
                var proj = BuildBossAttack(runner, boss, UhtredEffects, Dist(pos, tPos) < 22 ? GeUhtredClose : GeUhtredBasic,
                    scale: 1.1, range: 65, physToColdPct: 60, forceSpell: true,
                    projectile: new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/ExpeditionApparitionBossOrbProjectile", 520, Lobbed: false, 2) { Count = 3 });
                LaunchBossSwing(runner, u.BossId, boss, proj, now);
                break;
            case 1:
                // Sweep Projectiles Left / Right / Combined.
                int sweepGe = (u.SkillCursor % 3) switch { 0 => GeUhtredSweepLeft, 1 => GeUhtredSweepRight, _ => GeUhtredSweepCombined };
                await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, sweepGe, tPos, now, 1.05, challenger.Id);
                var sweepAtk = BuildBossAttack(runner, boss, UhtredEffects, sweepGe, scale: 1.25, range: 65, physToColdPct: 70, forceSpell: true);
                await HitConeAsync(runner, u.BossId, boss, sweepAtk, pos, Math.Atan2(tPos.Y - pos.Y, tPos.X - pos.X), Math.PI / 2.5, 52, () => !boss.Dead);
                break;
            case 2:
                // Cosmic Orbs explosion around target (pass challenger.Id for apparitionboss.ot GetTarget().GetLocation()).
                await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, GeUhtredOrbs, tPos, now, 1.0, challenger.Id);
                var orbAtk = BuildBossAttack(runner, boss, UhtredEffects, GeUhtredOrbExplode, scale: 1.35, range: 55, physToColdPct: 75, forceSpell: true);
                await HitCircleAsync(runner, u.BossId, boss, orbAtk, tPos, 18, () => !boss.Dead);
                break;
            case 3:
                // Cold Beam + brief arena laser grid activation.
                await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, GeUhtredColdBeam, tPos, now, 1.2, challenger.Id);
                int group = (u.SkillCursor % 4) + 1;
                await ActivateUhtredBeamsLocked(runner, u, group);
                var beamAtk = BuildBossAttack(runner, boss, UhtredEffects, GeUhtredBeam, scale: 1.4, range: 70, physToColdPct: 80, forceSpell: true);
                await HitSegmentAsync(runner, u.BossId, boss, beamAtk, pos, tPos, 8, () => !boss.Dead);
                await ActivateUhtredBeamsLocked(runner, u, 0);
                break;
            case 4:
                // Ground Hand slam at player position.
                await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, GeUhtredGroundHand, tPos, now, 0.95, challenger.Id);
                var handAtk = BuildBossAttack(runner, boss, UhtredEffects, GeUhtredGroundHand, scale: 1.4, range: 60, physToColdPct: 50, forceSpell: true);
                await HitCircleAsync(runner, u.BossId, boss, handAtk, tPos, 15, () => !boss.Dead);
                break;
            default:
                // Teleport reposition across arena.
                var rng = AreaRng(runner);
                var dest = WalkableNear(runner, (u.CenterX + rng.Next(-28, 29), u.CenterY + rng.Next(-28, 29)));
                await PlayBossSkillAsync(runner, u.BossId, boss, UhtredEffects, GeUhtredTeleport, dest, now, 0.75);
                await TeleportBossAsync(runner, u.BossId, boss, dest, now);
                break;
        }
        u.NextSkillAt = now + 2.0;
        return false;
    }

    static async Task SpawnUhtredMirrorAddsLocked(Player runner, InstanceBosses state, UhtredState u)
    {
        var rng = AreaRng(runner);
        int want = Math.Min(6, Math.Max(3, u.Spawners.Count));
        for (int i = 0; i < want && u.Adds.Count < 8; i++)
        {
            var pt = u.Spawners[i % u.Spawners.Count];
            string addId = UhtredAddIds[rng.Next(UhtredAddIds.Length)];
            if (Monsters.Find(addId) is not { Supported: true } variety) continue;
            var spot = WalkableNear(runner, (pt.X + rng.Next(-5, 6), pt.Y + rng.Next(-5, 6)));
            uint aid = await SpawnMonster(runner, variety, state.Level, MonsterRarity.Magic, spot.X, spot.Y, alone: false,
                owned: (_, m) => m.Aggro = true);
            if (aid != 0) u.Adds.Add(aid);
        }
    }

    static async Task ActivateUhtredBeamsLocked(Player runner, UhtredState u, int group)
    {
        u.ActiveBeamGroup = group;
        foreach (var b in u.Beams)
        {
            int stateVal = group == 0 ? 0 : group;
            if (b.States.GetValueOrDefault("beambone") == stateVal) continue;
            b.States["beambone"] = stateVal;
            await BroadcastPropUpdateLocked(runner, b);
        }
    }

    static async Task DamageUhtredBeamLanesLocked(Player runner, UhtredState u, SpawnedMonster boss)
    {
        if (u.ActiveBeamGroup == 0 || u.Beams.Count == 0) return;
        var atk = BuildBossAttack(runner, boss, UhtredEffects, GeUhtredBeam, scale: 0.95, range: 120, physToColdPct: 80, forceSpell: true);
        foreach (var b in u.Beams.Take(6))
            await HitSegmentAsync(runner, u.BossId, boss, atk, (b.X, b.Y), (b.X + 110, b.Y), 5, () => !boss.Dead);
    }

    // ---- 4. Olroth, Origin of the Fall (MV 9314, WA 1826, exact 9-state 0..8) --------------------------------------

    static async Task EnsureOlrothIdleActorsLocked(Player runner, InstanceBosses state, OlrothState o)
    {
        if (o.BossId == 0 || !runner.Area.Monsters.ContainsKey(o.BossId))
        {
            var spawned = await EnsureScriptedBossAsync(runner, OlrothId, state.Level,
                (o.BossX, o.BossY), 3.14f, OlrothEffects,
                shape: obj => obj.StateMachine is { } sm
                    ? obj with { StateMachine = sm.Set("fight", o.FightState).Set("awake", o.FightState > 0 ? 1 : 0).Set("point_light", o.FightState > 0 ? 1 : 0).Set("boss_life_bar", o.FightState is > 0 and < 8 ? 1 : 0) }
                    : obj);
            if (spawned is var (bid, boss))
            {
                o.BossId = bid;
                boss.LifePhases = RestoreOlrothLifePhases(o);
                if (o.FightState is 0 or 2 or 3 or 5 or 6) SetBossInvulnerable(runner, bid, boss, true);
            }
        }
        if (o.RelicId == 0 || !runner.Area.Monsters.ContainsKey(o.RelicId))
        {
            var relic = await EnsureScriptedBossAsync(runner, OlrothRelicId, state.Level,
                (o.RelicX, o.RelicY), 0f, RelicEffects,
                shape: obj => obj.StateMachine is { } sm
                    ? obj with { StateMachine = sm.Set("fight", o.FightState).Set("awake", o.FightState > 0 ? 1 : 0) }
                    : obj);
            if (relic is var (rid, relicMonster))
            {
                o.RelicId = rid;
                relicMonster.NoRewards = true;
                SetBossInvulnerable(runner, rid, relicMonster, true);
            }
        }
        // Spawn OlrothRiFiTotem1 & OlrothRiFiTotem2 so client globals.rifitotem1 / globals.rifitotem2 are bound for
        // relic.ot's on_state_fight_2 / on_state_fight_5 PlayBeam(OlrothRelicJewelActivationBeam, this, rifitotem1/2).
        o.Totem1Id = await EnsureOlrothTotemLocked(runner, state.Level, OlrothRiFiTotem1Id, o.Totem1Id,
            (o.Totem1X, o.Totem1Y), o.Totem1Rotation, active: o.FightState >= 2, exploded: o.FightState >= 4);
        o.Totem2Id = await EnsureOlrothTotemLocked(runner, state.Level, OlrothRiFiTotem2Id, o.Totem2Id,
            (o.Totem2X, o.Totem2Y), o.Totem2Rotation, active: o.FightState >= 5, exploded: o.FightState >= 7);
        if (o.DannigId == 0 || (!runner.Area.Monsters.ContainsKey(o.DannigId) && !o.DannigIsNpcProp))
        {
            if (Monsters.Find(OlrothDannigId) is { Supported: true } dannigVar)
            {
                var spot = WalkableNear(runner, (o.DannigX, o.DannigY));
                uint did = await SpawnMonster(runner, dannigVar, state.Level, MonsterRarity.Normal, spot.X, spot.Y,
                    alone: false, scripted: true, placement: MonsterPlacement.Established, instanceOwned: true,
                    shape: obj =>
                    {
                        var shaped = obj with { Team = 0 };
                        if (shaped.StateMachine is { } sm)
                            shaped = shaped with { StateMachine = sm.Set("fight", o.FightState).Set("encounter", 1) };
                        return shaped;
                    });
                if (did != 0 && runner.Area.Monsters.TryGetValue(did, out var dm))
                {
                    o.DannigId = did;
                    o.DannigIsNpcProp = false;
                    SetBossInvulnerable(runner, did, dm, true);
                }
            }
            else if (ObjectDefs.TryGetValue(OlrothDannigFallbackNpcType, out var dannigDef)
                && QuestObject.CanSerialize(dannigDef.Components))
            {
                // ExpeditionDannigOlroth carries SectorEvents (not yet supported by MonsterObject.CanSerialize):
                // spawn visible Saga Dannig (NPCs[511]) at Dannig's arena spot so he is present and voices fight lines 11897..11902.
                var spot = WalkableNear(runner, (o.DannigX, o.DannigY));
                if (o.DannigId == 0) o.DannigId = runner.Instance.World.TakeObjectId();
                o.DannigIsNpcProp = true;
                var obj = new QuestObject(spot.X, spot.Y, dannigDef.Components, Rotation: 0f) { Awake = true };
                byte[] blob = InstanceEntities.CreateObject(o.DannigId, InstanceEntities.ObjectTypeHash(OlrothDannigFallbackNpcType), obj.Blob());
                if (!HasObject(runner, o.DannigId))
                {
                    MarkShownForAll(runner, o.DannigId);
                    await Shared(runner, member => HasObject(member, o.DannigId)
                        ? Task.CompletedTask
                        : SendWorldCreate(member, o.DannigId, () => blob, $"Olroth arena Dannig 0x{o.DannigId:x}", wake: false, awaitBirth: false));
                }
            }
        }
    }

    static async Task<uint> EnsureOlrothTotemLocked(Player runner, byte level, string varietyId, uint currentId,
        (int X, int Y) at, float rotation, bool active, bool exploded)
    {
        if (currentId != 0 && runner.Area.Monsters.ContainsKey(currentId))
        {
            await StripBossDuplicatesLocked(runner, varietyId, keepId: currentId);
            return currentId;
        }
        await StripBossDuplicatesLocked(runner, varietyId, keepId: 0);
        if (Monsters.Find(varietyId) is not { Supported: true } variety) return 0;
        var spot = WalkableNear(runner, at);
        uint id = await SpawnMonster(runner, variety, level, MonsterRarity.Normal, spot.X, spot.Y,
            log: false, alone: false, unrisen: false, rotation: rotation,
            scripted: true, nonBlocking: true, placement: MonsterPlacement.Established, instanceOwned: true,
            shape: obj => obj.StateMachine is { } sm
                ? obj with { StateMachine = sm.Set("active", active ? 1 : 0).Set("exploded", exploded ? 1 : 0) }
                : obj);
        if (id != 0 && runner.Area.Monsters.TryGetValue(id, out var totem))
        {
            totem.NoRewards = true;
            SetBossInvulnerable(runner, id, totem, true);
        }
        return id;
    }

    static async Task SetOlrothFightStateLocked(Player runner, InstanceBosses state, OlrothState o, int fight)
    {
        o.FightState = fight;
        o.Controller.States["fight"] = fight;
        await BroadcastPropUpdateLocked(runner, o.Controller);

        if (o.BossId != 0 && runner.Area.Monsters.ContainsKey(o.BossId))
            await SetBossStatesAsync(runner, o.BossId, ("fight", fight));
        if (o.RelicId != 0 && runner.Area.Monsters.ContainsKey(o.RelicId))
            await SetBossStatesAsync(runner, o.RelicId, ("fight", fight));
        if (o.DannigId != 0 && runner.Area.Monsters.ContainsKey(o.DannigId))
            await SetBossStatesAsync(runner, o.DannigId, ("fight", fight));
        if (fight == 2 && o.Totem1Id != 0 && runner.Area.Monsters.ContainsKey(o.Totem1Id))
            await SetBossStatesAsync(runner, o.Totem1Id, ("active", 1));
        else if (fight == 4 && o.Totem1Id != 0 && runner.Area.Monsters.ContainsKey(o.Totem1Id))
            await SetBossStatesAsync(runner, o.Totem1Id, ("exploded", 1));
        else if (fight == 5 && o.Totem2Id != 0 && runner.Area.Monsters.ContainsKey(o.Totem2Id))
            await SetBossStatesAsync(runner, o.Totem2Id, ("active", 1));
        else if (fight == 7 && o.Totem2Id != 0 && runner.Area.Monsters.ContainsKey(o.Totem2Id))
            await SetBossStatesAsync(runner, o.Totem2Id, ("exploded", 1));
    }

    static async Task<bool> StepOlrothLocked(Player runner, InstanceBosses state, OlrothState o, double now)
    {
        if (!runner.Instance.World.Populated) return false;
        var challenger = ActivePlayers(runner).FirstOrDefault(p =>
            p.PlayerLife > 0 && o.ArenaRect.Contains(p.Walk.Position(now).X, p.Walk.Position(now).Y, margin: 8)
            && Dist(p.Walk.Position(now), (o.BossX, o.BossY)) <= 95);

        if (o.BossId == 0 && challenger is not null)
            await EnsureOlrothIdleActorsLocked(runner, state, o);

        if (o.BossId == 0 || !runner.Area.Monsters.TryGetValue(o.BossId, out var boss) || boss.Dead || boss.Life == 0)
            return false;

        if (o.FightState >= 7) boss.LifePhases = null;
        else boss.LifePhases ??= RestoreOlrothLifePhases(o);
        TrimDeadAdds(runner, o.Adds);

        switch (o.FightState)
        {
            // State 0: Pre-revive -> wake Olroth & Relic when player approaches.
            case 0:
            {
                if (challenger is null || Dist(challenger.Walk.Position(now), (o.BossX, o.BossY)) > 65)
                    return false;
                foreach (var member in ActivePlayers(runner))
                    if (!ClientHasQuestFlag(member, QfOlrothAwoken))
                        await SetQuestFlags(member, [QfOlrothAwoken]);

                SetBossInvulnerable(runner, o.BossId, boss, false);
                boss.Aggro = true;
                await EnsureBossBarAsync(runner, o.BossId, boss);
                await SetBossStatesAsync(runner, o.BossId, ("awake", 1), ("point_light", 1), ("boss_life_bar", 1));
                if (o.RelicId != 0)
                    await SetBossStatesAsync(runner, o.RelicId, ("awake", 1), ("point_light", 1));
                await SetOlrothFightStateLocked(runner, state, o, 1);
                await SpeakLineAsync(runner, o.DannigId, DannigNpcRow, AudioDannigAwakens);
                await BroadcastTellAsync(runner, "Olroth, Origin of the Fall awakens!");
                o.NextSkillAt = now + 1.8;
                Console.WriteLine($"[expedition] olroth: fight 0 -> 1 (awoken, boss 0x{o.BossId:x})");
                return true;
            }

            // State 1 (Phase 1) & State 4 (Phase 2): combat until 1% HP LifePhaseGate triggers immunity.
            case 1:
            case 4:
            {
                if (boss.LifePhases is { } olrothPhases && olrothPhases.Begin(boss.Life, boss.MaxLife))
                {
                    int next = o.FightState == 1 ? 2 : 5;
                    SetBossInvulnerable(runner, o.BossId, boss, true);
                    await SetBossStatesAsync(runner, o.BossId, ("invulnerable", 1));
                    if (o.RelicId != 0)
                        await SetBossStatesAsync(runner, o.RelicId, ("skills", 1));
                    await SetOlrothFightStateLocked(runner, state, o, next);

                    var spawner = next == 2 ? o.AddSpawner1 : o.AddSpawner2;
                    spawner.States["active"] = 1;
                    await BroadcastPropUpdateLocked(runner, spawner);
                    await SpawnOlrothPhaseAddsLocked(runner, state, o, spawner);

                    o.PhaseStepAt = now + 6.5;
                    o.NextRelicAt = now + 1.5;
                    await SpeakLineAsync(runner, o.DannigId, DannigNpcRow, next == 2 ? AudioDannigDefeated1 : AudioDannigDefeated2);
                    await BroadcastTellAsync(runner, next == 2
                        ? "The Triskelion Flame shields and restores Olroth! Survive its barrage!"
                        : "The Triskelion Flame surges again to restore Olroth!");
                    Console.WriteLine($"[expedition] olroth: fight {(next == 2 ? 1 : 4)} -> {next} (immunity pt1)");
                    return true;
                }
                if (challenger is not null)
                    await StepOlrothCombatLocked(runner, o, boss, challenger, now, phase: o.FightState == 1 ? 1 : 2);
                return false;
            }

            // State 2 (Immunity 1 pt1) & State 5 (Immunity 2 pt1): Relic heals Olroth + casts lasers/orbs, then enables 2-click Dynamite!
            case 2:
            case 5:
            {
                if (boss.Life < boss.MaxLife)
                {
                    uint step = Math.Max(1u, boss.MaxLife / 10);
                    boss.Life = (uint)Math.Min(boss.MaxLife, boss.Life + step);
                    await BroadcastLifeUpdateAsync(runner, o.BossId, boss.Life);
                }
                if (challenger is not null && now >= o.NextRelicAt)
                {
                    o.NextRelicAt = now + 2.2;
                    await CastOlrothRelicSkillLocked(runner, o, challenger, now);
                }
                if (boss.Life >= boss.MaxLife && now >= o.PhaseStepAt)
                {
                    int next = o.FightState == 2 ? 3 : 6;
                    await RevealOlrothDynamiteStageLocked(runner, state, o, phase: next == 3 ? 1 : 2);
                    await SetOlrothFightStateLocked(runner, state, o, next);
                    await SpeakLineAsync(runner, o.DannigId, DannigNpcRow, next == 3 ? AudioDannigDamageFlame1 : AudioDannigDamageFlame2);
                    await BroadcastTellAsync(runner, next == 3
                        ? "Dannig: \"We cannot defeat him directly. Place and detonate the explosives to damage the Flame!\""
                        : "Dannig: \"Use the explosives again! Damage the Triskelion Flame!\"");
                    Console.WriteLine($"[expedition] olroth: fight {(next == 3 ? 2 : 5)} -> {next} (2-click dynamite ready)");
                    return true;
                }
                return false;
            }

            // State 3 (Immunity 1 pt2) & State 6 (Immunity 2 pt2): Relic continues pressuring players while awaiting 2-click Dynamite->Detonator.
            case 3:
            case 6:
            {
                if (challenger is not null && now >= o.NextRelicAt)
                {
                    o.NextRelicAt = now + 2.6;
                    await CastOlrothRelicSkillLocked(runner, o, challenger, now);
                }
                return false;
            }

            // State 7 (Final Phase): Olroth is killable (LifePhaseGate Completed == 2) and uses full lethal kit.
            case 7:
            {
                if (challenger is not null)
                    await StepOlrothCombatLocked(runner, o, boss, challenger, now, phase: 3);
                return false;
            }
        }
        return false;
    }

    static async Task RevealOlrothDynamiteStageLocked(Player runner, InstanceBosses state, OlrothState o, int phase)
    {
        var sels = phase == 1 ? o.Selectables1 : o.Selectables2;
        var dets = phase == 1 ? o.Detonators1 : o.Detonators2;
        var exps = phase == 1 ? o.Explosives1 : o.Explosives2;
        var fuses = phase == 1 ? o.Fuses1 : o.Fuses2;

        foreach (var s in sels) { s.States["placed"] = 1; await BroadcastPropUpdateLocked(runner, s); }
        foreach (var d in dets) { d.States["placed"] = 1; await BroadcastPropUpdateLocked(runner, d); }
        foreach (var e in exps) { e.States["placed"] = 1; await BroadcastPropUpdateLocked(runner, e); }
        foreach (var f in fuses) { f.States["placed"] = 1; await BroadcastPropUpdateLocked(runner, f); }
    }

    static async Task SpawnOlrothPhaseAddsLocked(Player runner, InstanceBosses state, OlrothState o, PropRecord spawner)
    {
        var rng = AreaRng(runner);
        for (int i = 0; i < 4 && o.Adds.Count < 8; i++)
        {
            string addId = OlrothAddIds[rng.Next(OlrothAddIds.Length)];
            if (Monsters.Find(addId) is not { Supported: true } variety) continue;
            var spot = WalkableNear(runner, (spawner.X + rng.Next(-8, 9), spawner.Y + rng.Next(-8, 9)));
            uint aid = await SpawnMonster(runner, variety, state.Level, MonsterRarity.Magic, spot.X, spot.Y, alone: false,
                owned: (_, m) => m.Aggro = true);
            if (aid != 0) o.Adds.Add(aid);
        }
    }

    static async Task CastOlrothRelicSkillLocked(Player runner, OlrothState o, Player target, double now)
    {
        if (o.RelicId == 0 || !runner.Area.Monsters.TryGetValue(o.RelicId, out var relic)) return;
        var rPos = relic.Walk.Position(now);
        var tPos = target.Walk.Position(now);
        int pick = o.SkillCursor++ % 3;
        switch (pick)
        {
            case 0:
                await SetBossStatesAsync(runner, o.RelicId, ("skills", 1));
                await PlayBossSkillAsync(runner, o.RelicId, relic, RelicEffects, GeRelicTriProj, tPos, now, 0.9, target.Id);
                var tri = BuildBossAttack(runner, relic, RelicEffects, GeRelicTriProj, scale: 1.0, range: 95, physToFirePct: 100, forceSpell: true);
                await HitConeAsync(runner, o.RelicId, relic, tri, rPos, Math.Atan2(tPos.Y - rPos.Y, tPos.X - rPos.X), Math.PI / 4, 85, () => true);
                break;
            case 1:
                // Relic.act has no SpellAreaOfEffect clip (IonCannonCage anim=22); pulse relic.ot skills=3 telegraph instead.
                await SetBossStatesAsync(runner, o.RelicId, ("skills", 3));
                var cage = BuildBossAttack(runner, relic, RelicEffects, GeRelicCage, scale: 1.1, range: 95, physToFirePct: 100, forceSpell: true);
                await HitCircleAsync(runner, o.RelicId, relic, cage, tPos, 16, () => true);
                break;
            default:
                await SetBossStatesAsync(runner, o.RelicId, ("skills", 2));
                await PlayBossSkillAsync(runner, o.RelicId, relic, RelicEffects, GeRelicLaser, tPos, now, 1.1, target.Id);
                var laser = BuildBossAttack(runner, relic, RelicEffects, GeRelicLaser, scale: 1.15, range: 110, physToFirePct: 100, forceSpell: true);
                await HitSegmentAsync(runner, o.RelicId, relic, laser, rPos, tPos, 7, () => true);
                break;
        }
    }

    static async Task StepOlrothCombatLocked(Player runner, OlrothState o, SpawnedMonster boss, Player target, double now, int phase)
    {
        // Sword return after ThrowOut -> SwordEmbed -> ThrowBack.
        if (o.SwordLostUntil > 0 && now >= o.SwordLostUntil)
        {
            o.SwordLostUntil = 0;
            var pos = boss.Walk.Position(now);
            var tPos = target.Walk.Position(now);
            await PlayBossSkillAsync(runner, o.BossId, boss, OlrothEffects, GeOlrothThrowBack, tPos, now, 0.8, target.Id);
            await SetBossStatesAsync(runner, o.BossId, ("sword_lost", 0));
            var backAtk = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothThrowBack, scale: 1.35, range: 65, physToColdPct: 50);
            await HitSegmentAsync(runner, o.BossId, boss, backAtk, tPos, pos, 8, () => !boss.Dead);
            o.NextSkillAt = now + 1.2;
            return;
        }

        if (now < o.NextSkillAt || now < boss.BusyUntil) return;

        var bPos = boss.Walk.Position(now);
        var pPos = target.Walk.Position(now);
        double dist = Dist(bPos, pPos);
        double phaseScale = phase == 3 ? 1.25 : phase == 2 ? 1.12 : 1.0;
        double cd = phase == 3 ? 1.55 : phase == 2 ? 1.75 : 2.0;

        int pick = o.SkillCursor++ % 6;
        if (dist > 34)
        {
            // Dash combo gap-closer (Dash1 -> Dash2 -> Dash3 + PostDashSwing/Stab).
            int dashGe = phase >= 3 ? GeOlrothDash3 : phase == 2 ? GeOlrothDash2 : GeOlrothDash1;
            await PlayBossSkillAsync(runner, o.BossId, boss, OlrothEffects, dashGe, pPos, now, 0.95, target.Id);
            var dest = WalkableNear(runner, pPos);
            await TeleportBossAsync(runner, o.BossId, boss, dest, now);
            var dashAtk = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothPostDashSwing, scale: 1.35 * phaseScale, range: 22, physToColdPct: 40);
            await HitSegmentAsync(runner, o.BossId, boss, dashAtk, bPos, dest, 10, () => !boss.Dead);
            await HitCircleAsync(runner, o.BossId, boss, dashAtk, dest, 16, () => !boss.Dead);
            o.NextSkillAt = now + cd;
            return;
        }

        switch (pick)
        {
            case 0:
            case 3:
                // 3-stage Cleave + Shrapnel wave.
                int cleaveGe = phase == 3 ? GeOlrothCleave3 : phase == 2 ? GeOlrothCleave2 : GeOlrothCleave1;
                await PlayBossSkillAsync(runner, o.BossId, boss, OlrothEffects, GeOlrothCleave, pPos, now, 1.05, target.Id);
                var cleaveAtk = BuildBossAttack(runner, boss, OlrothEffects, cleaveGe, scale: 1.3 * phaseScale, range: 30, physToColdPct: 50);
                await HitConeAsync(runner, o.BossId, boss, cleaveAtk, bPos, Math.Atan2(pPos.Y - bPos.Y, pPos.X - bPos.X), Math.PI / 3, 28, () => !boss.Dead);
                if (phase >= 2)
                {
                    var shrap = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothShrapnel, scale: 1.0 * phaseScale, range: 45, physToColdPct: 50);
                    await HitConeAsync(runner, o.BossId, boss, shrap, bPos, Math.Atan2(pPos.Y - bPos.Y, pPos.X - bPos.X), Math.PI / 2.2, 42, () => !boss.Dead);
                }
                break;
            case 1:
                // Sword ThrowOut -> SwordEmbed (sword_lost=1) -> ThrowBack after 2.2s.
                await PlayBossSkillAsync(runner, o.BossId, boss, OlrothEffects, GeOlrothThrowOut, pPos, now, 0.9, target.Id);
                await SetBossStatesAsync(runner, o.BossId, ("sword_lost", 1));
                o.SwordLostUntil = now + 2.2;
                var throwAtk = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothThrowOut, scale: 1.25 * phaseScale, range: 60, physToColdPct: 50);
                await HitSegmentAsync(runner, o.BossId, boss, throwAtk, bPos, pPos, 8, () => !boss.Dead);
                break;
            case 2:
                // Ground Slam + Small/Large aftershocks.
                await PlayBossSkillAsync(runner, o.BossId, boss, OlrothEffects, GeOlrothGroundSlam, pPos, now, 1.15, target.Id);
                var slamAtk = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothGroundSlam, scale: 1.5 * phaseScale, range: 26, physToColdPct: 50);
                await HitCircleAsync(runner, o.BossId, boss, slamAtk, bPos, 24, () => !boss.Dead);
                var aftershock = BuildBossAttack(runner, boss, OlrothEffects, phase >= 2 ? GeOlrothSlamLarge : GeOlrothSlamSmall, scale: 1.15 * phaseScale, range: 40, physToColdPct: 60, forceSpell: true);
                await HitRingAsync(runner, o.BossId, boss, aftershock, bPos, 18, phase >= 2 ? 40 : 30, () => !boss.Dead);
                break;
            case 4:
                // Dash + PostDashStab.
                await SpeakLineAsync(runner, o.BossId, OlrothNpcRow, AudioOlrothAssault);
                await PlayBossSkillAsync(runner, o.BossId, boss, OlrothEffects, GeOlrothDash2, pPos, now, 0.9, target.Id);
                var dest2 = WalkableNear(runner, pPos);
                await TeleportBossAsync(runner, o.BossId, boss, dest2, now);
                var stab = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothPostDashStab, scale: 1.3 * phaseScale, range: 20, physToColdPct: 40);
                await HitCircleAsync(runner, o.BossId, boss, stab, dest2, 16, () => !boss.Dead);
                break;
            default:
                // Directional Knockback Melee.
                if (dist > 16) await MoveBossAsync(runner, o.BossId, boss, pPos, now);
                else
                {
                    var melee = BuildBossAttack(runner, boss, OlrothEffects, GeOlrothMelee, scale: 1.1 * phaseScale, range: 18);
                    LaunchBossSwing(runner, o.BossId, boss, melee, now);
                }
                break;
        }
        o.NextSkillAt = now + cd;
    }

    // ---- Kill Handler (defeat QuestFlags, Olroth fight=8 + Verisium Altar reveal, Expedition Boss Rewards) ---------

    static void OnKill(KillContext kill)
    {
        if (kill.Monster.Rarity != MonsterRarity.Unique) return;
        var player = kill.Player;
        if (!IsBossHostArea(player) || StateOf(player) is not { } state) return;

        string vid = kill.VarietyId;
        if (vid != MedvedId && vid != VoranaId && vid != UhtredId && vid != OlrothId) return;

        var instance = player.Instance;
        uint killedId = kill.Monster.ObjectId;
        // Snapshot who was present at the kill while still in the area lock; the Verisium Altar admits only them.
        if (vid == OlrothId && state.Olroth is { } olroth && olroth.BossId == killedId)
            RecordBloodlineDefeat(player, Descendancies.Find("Olroth")?.Index ?? DefaultOlrothDescendancyRow);
        kill.Later(() => HandleBossKilledAsync(instance, state, vid, killedId, kill.At));
    }

    static async Task HandleBossKilledAsync(InstanceState instance, InstanceBosses state, string varietyId, uint killedId, (int X, int Y) at)
    {
        var player = InGame.Keys.FirstOrDefault(c => ReferenceEquals(c.Instance, instance) && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent);
        string? defeatFlag = null;
        string? factionId = null;
        string bossTitle = "";
        List<uint> addsToClear = [];

        await state.Gate.WaitAsync();
        try
        {
            if (varietyId == MedvedId && state.Surface.FirstOrDefault(s => s.Kind == "Medved" && s.Unearthed && !s.Defeated && s.BossId == killedId) is { } medved)
            {
                medved.Defeated = true;
                defeatFlag = QfMedvedDefeated;
                factionId = "Faction1"; // Druids of the Broken Circle
                bossTitle = "Medved, Feller of Heroes";
                addsToClear = [.. medved.Adds];
                medved.Adds.Clear();
            }
            else if (varietyId == VoranaId && state.Surface.FirstOrDefault(s => s.Kind == "Vorana" && s.Unearthed && !s.Defeated && s.BossId == killedId) is { } vorana)
            {
                vorana.Defeated = true;
                defeatFlag = QfVoranaDefeated;
                factionId = "Faction2"; // Black Scythe Mercenaries
                bossTitle = "Vorana, Last to Fall";
                addsToClear = [.. vorana.Adds];
                vorana.Adds.Clear();
                if (player is not null)
                    await SpeakLineAsync(player, vorana.BossId, VoranaNpcRow, AudioVoranaDefeat);
            }
            else if (varietyId == UhtredId && state.Uhtred is { Defeated: false } uhtred && uhtred.BossId == killedId)
            {
                uhtred.Defeated = true;
                uhtred.InMirrorPhase = false;
                if (player is not null)
                    await ActivateUhtredBeamsLocked(player, uhtred, 0);
                defeatFlag = QfUhtredDefeated;
                factionId = "Faction3"; // Order of the Chalice
                bossTitle = "Uhtred, Covetous Traitor";
                addsToClear = [.. uhtred.Adds];
                uhtred.Adds.Clear();
                if (player is not null)
                    await SpeakLineAsync(player, uhtred.BossId, UhtredNpcRow, AudioUhtredDeath);
            }
            else if (varietyId == OlrothId && state.Olroth is { Defeated: false } olroth && olroth.BossId == killedId)
            {
                olroth.Defeated = true;
                olroth.FightState = 8;
                olroth.Controller.States["fight"] = 8;
                olroth.Altar.States["enabled"] = 1;
                olroth.Altar.States["visible"] = 1;
                defeatFlag = QfOlrothDefeated;
                factionId = "Faction4"; // Knights of the Sun
                bossTitle = "Olroth, Origin of the Fall";
                addsToClear = [.. olroth.Adds];
                olroth.Adds.Clear();

                if (player is not null)
                {
                    await SetOlrothFightStateLocked(player, state, olroth, 8);
                    await SpeakLineAsync(player, olroth.BossId, OlrothNpcRow, AudioOlrothDarkness);
                    await SpeakLineAsync(player, olroth.DannigId, DannigNpcRow, AudioDannigFightEnd);
                    await BroadcastPropUpdateLocked(player, olroth.Altar);
                }
                Console.WriteLine($"[expedition] olroth: fight -> 8 (dead), revealed Verisium Altar 0x{olroth.Altar.Id:x} at ({olroth.Altar.X}, {olroth.Altar.Y})");
            }

            if (defeatFlag is null) return;
            instance.ContentState[SaveKey] = JsonSerializer.Serialize(state, Json);
        }
        finally { state.Gate.Release(); }

        if (player is null) return;

        foreach (uint addId in addsToClear)
            await DespawnMonsterAsync(player, addId);

        foreach (var member in ActivePlayers(player))
        {
            if (member.Closed || member.LeavingArea) continue;
            if (!ClientHasQuestFlag(member, defeatFlag))
                await SetQuestFlags(member, [defeatFlag]);
        }
        await AwardBossBonusRewardsAsync(player, state.Level, at, factionId!, bossTitle);

        if (varietyId == OlrothId)
            await BroadcastTellAsync(player, "Olroth, Origin of the Fall has been defeated! Approach the Verisium Altar to claim the Olroth Bloodline.");
        else
            await BroadcastTellAsync(player, $"{bossTitle} has been defeated!");
    }

    static LifePhaseGate? RestoreUhtredLifePhases(UhtredState u) =>
        u.MirrorStage >= 2 ? null
        : u.MirrorStage == 1 ? new LifePhaseGate([30])
        : new LifePhaseGate([65, 30]);

    static LifePhaseGate? RestoreOlrothLifePhases(OlrothState o) =>
        o.FightState >= 7 ? null
        : o.FightState >= 4 ? new LifePhaseGate([1])
        : new LifePhaseGate([1, 1]);

    static async Task AwardBossBonusRewardsAsync(Player player, byte level, (int X, int Y) at,
        string factionId, string bossTitle)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        double leagueDropMult = Math.Max(0.0, LeagueFor(player).Rules.ItemDropMultiplier);
        if (leagueDropMult <= 0) return;

        var rng = AreaRng(player);
        var catalog = ItemsFor(player);

        // 1) Generous faction artifacts (lesser, greater, grand, exceptional) shared once per distinct party account.
        var pools = ExpeditionTables.RewardsFor(catalog);
        int fIdx = Math.Clamp(Array.IndexOf(ExpeditionTables.FactionIds, factionId), 0, ExpeditionTables.FactionIds.Length - 1);
        var artifacts = new Dictionary<uint, int>();
        double scale = ExpeditionTables.ArtifactLevelScale(level, isLogbook: true) * leagueDropMult;
        if (pools.Artifacts[fIdx] is { } factionArts)
            foreach (var art in factionArts)
                if (art is not null)
                {
                    int amount = (int)Math.Round((14 + rng.Next(12)) * scale);
                    if (amount > 0) artifacts[art.Hash] = amount;
                }
        if (artifacts.Count > 0)
            await ExpeditionEncounter.AwardArtifactsToPartyAsync(player, artifacts, at);

        var drops = new List<Item>();

        // 2) Guaranteed reroll currency stack (2..4, scaled for Ruthless).
        if (pools.Rerolls[fIdx] is { Supported: true } rerollType)
        {
            int stack = Math.Clamp((int)Math.Round((2 + rng.Next(3)) * leagueDropMult), 0, rerollType.MaxStack);
            if (stack > 0)
                drops.Add(ItemCatalog.Create(rerollType) with { StackSize = (ushort)stack, ItemLevel = level });
        }

        // 3) Guaranteed Ward base item (Rare) at boss level (scaled for Ruthless).
        var wardBases = ExpeditionSubareas.WardBasesFor(catalog);
        if (wardBases.Length > 0 && (leagueDropMult >= 1.0 || rng.NextDouble() < leagueDropMult))
        {
            var eligible = wardBases.Where(t => t.DropLevel <= level).ToArray();
            if (eligible.Length == 0) eligible = wardBases;
            var wardType = eligible[rng.Next(eligible.Length)];
            var (sockets, links) = catalog.DropSockets(wardType, level, rng);
            var rolled = ItemCatalog.Create(wardType, sockets, links, random: rng) with { ItemLevel = level };
            rolled = RollsFor(player).Roll(rolled, ItemRarity.Rare, rng) with { Identified = false };
            drops.Add(rolled);
        }

        // 4) High chance (35%, scaled for Ruthless) to drop an Expedition Logbook at area level.
        if (ExpeditionLogbooks.Ready && rng.NextDouble() < 0.35 * leagueDropMult
            && ExpeditionLogbooks.Create(level, rng, fourImplicits: rng.NextDouble() < 0.25) is { } logbook)
            drops.Add(logbook);

        for (int i = 0; i < drops.Count; i++)
        {
            double angle = i * 2.399963229728653, radius = 3 + Math.Sqrt(i) * 1.5;
            var dropAt = player.Layout.Near(((int)Math.Round(at.X + Math.Cos(angle) * radius),
                                             (int)Math.Round(at.Y + Math.Sin(angle) * radius)));
            var ground = new WorldItemObject(dropAt.X, dropAt.Y, drops[i]);
            uint gid = player.Instance.Ground.Add(ground, player);
            await Shared(player, member => SendGroundItem(member, gid, ground, $"{bossTitle} reward", justDropped: true));
        }
    }

    // ---- Boss Kit & Combat Helpers (Public Gateway APIs only, matching SettlersBosses) -----------------------------

    static ushort SkillSlot(int[] effects, int effect)
    {
        int idx = Array.IndexOf(effects, effect);
        return (ushort)(0x4000 + Math.Max(0, idx));
    }

    static IReadOnlyList<GrantedSkill> BuildBossSkills(Player player, MonsterCatalog.Variety variety, byte level, int[] effects)
    {
        var catalog = SkillsFor(player);
        var list = new List<GrantedSkill>(effects.Length);
        for (int i = 0; i < effects.Length; i++)
        {
            int effect = effects[i];
            ushort slot = (ushort)(0x4000 + i);
            int rank = catalog.MaxLevelAt(effect, level);
            var atk = BossKits.AttackFor(player, variety, level, effect, slot);
            if (catalog.FindByRow(slot, effect, rank, MonsterActionSkillStats(player, effect, rank, atk)) is { } granted)
                list.Add(granted);
        }
        return list;
    }

    static MonsterAttack BuildBossAttack(Player player, SpawnedMonster boss, int[] effects, int effect,
        double scale = 1.0, double range = 30, int physToColdPct = 0, int physToFirePct = 0,
        bool? forceSpell = null, SkillCatalog.MonsterProjectileInfo? projectile = null)
    {
        ushort slot = SkillSlot(effects, effect);
        var variety = boss.Variety!;
        var atk = BossKits.AttackFor(player, variety, boss.Level, effect, slot);
        DamagePacket damage = atk.Damage;
        if (damage.IsZero)
        {
            var (min, max) = Monsters.BaseDamage(variety, boss.Level) ?? (160, 240);
            damage = DamagePacket.Of(DamageType.Physical, min, max);
        }
        if (scale != 1.0) damage = damage.Scale(scale);
        if (physToColdPct > 0) damage = ConvertPhysical(damage, DamageType.Cold, physToColdPct);
        if (physToFirePct > 0) damage = ConvertPhysical(damage, DamageType.Fire, physToFirePct);
        return atk with
        {
            SkillId = slot,
            Range = Math.Max(atk.Range, range),
            Damage = damage,
            Spell = forceSpell ?? atk.Spell,
            Scripted = true,
            Ranged = projectile is not null || atk.Ranged,
            Projectile = projectile ?? atk.Projectile,
        };
    }

    static DamagePacket ConvertPhysical(DamagePacket packet, DamageType to, int percent)
    {
        int pct = Math.Clamp(percent, 0, 100);
        if (pct == 0) return packet;
        var physical = packet[DamageType.Physical];
        if (physical.Max <= 0) return packet;
        var converted = physical.Scale(pct / 100.0);
        return packet.Select((type, range) => type == DamageType.Physical ? range.Scale(1.0 - pct / 100.0) : range)
            .Add(to, converted);
    }

    static async Task<(int X, int Y)?> StripBossDuplicatesLocked(Player player, string varietyId, uint keepId)
    {
        (int X, int Y)? foundAt = null;
        if (varietyId is not (MedvedId or VoranaId or UhtredId or OlrothId)
            && Monsters.Find(varietyId) is { BossHealthBar: false } variety)
        {
            var held = player.Instance.World.HeldBackMonsters;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                if (held[i].Variety != variety.Row) continue;
                foundAt ??= (held[i].X, held[i].Y);
                held.RemoveAt(i);
            }
        }
        foreach (var (existingId, existing) in player.Area.Monsters.ToArray())
        {
            if (existing.Variety?.Id != varietyId || existingId == keepId) continue;
            foundAt ??= existing.Walk.Position(AreaTime(player));
            await DespawnMonsterAsync(player, existingId);
        }
        return foundAt;
    }

    static async Task<(uint Id, SpawnedMonster Monster)?> EnsureScriptedBossAsync(
        Player player, string varietyId, byte level, (int X, int Y) fallbackAt, float fallbackRotation,
        int[] skillEffects, Func<MonsterObject, MonsterObject>? shape = null)
    {
        uint? preservedLife = null;
        var spawnAt = fallbackAt;
        float rotation = fallbackRotation;

        // HeldBackAt already skips Unique and BossHealthBar varieties; avoid mutating the frame-confined list off-frame for them.
        if (varietyId is not (MedvedId or VoranaId or UhtredId or OlrothId)
            && Monsters.Find(varietyId) is { BossHealthBar: false } targetVar)
        {
            var held = player.Instance.World.HeldBackMonsters;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                if (held[i].Variety != targetVar.Row) continue;
                spawnAt = (held[i].X, held[i].Y);
                held.RemoveAt(i);
            }
        }

        (uint Id, SpawnedMonster Monster)? kept = null;
        foreach (var (existingId, existing) in player.Area.Monsters.ToArray())
        {
            if (existing.Variety?.Id != varietyId) continue;
            bool hasKit = player.Instance.World.MonsterOrigins.TryGetValue(existingId, out var orig)
                && orig.Object.Skills is { Count: > 0 };
            if (existing.Scripted && hasKit && kept is null)
            {
                kept = (existingId, existing);
                continue;
            }
            if (kept is null)
            {
                spawnAt = existing.Walk.Position(AreaTime(player));
                if (existing.Life > 0 && existing.Life < existing.MaxLife) preservedLife = existing.Life;
                if (orig is not null) rotation = orig.Object.Rotation;
            }
            await DespawnMonsterAsync(player, existingId);
        }
        if (kept is not null) return kept;

        if (Monsters.Find(varietyId) is not { Supported: true } variety) return null;
        var skills = BuildBossSkills(player, variety, level, skillEffects);
        var spot = WalkableNear(player, spawnAt);
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, spot.X, spot.Y,
            log: true, alone: false, unrisen: false, rotation: rotation,
            ownedSkills: skills, scripted: true, placement: MonsterPlacement.Established,
            instanceOwned: true, shape: shape);
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var boss)) return null;
        if (preservedLife is uint savedLife && savedLife > 0 && savedLife < boss.MaxLife)
            boss.Life = savedLife;
        return (id, boss);
    }

    static async Task DespawnMonsterAsync(Player player, uint id)
    {
        if (player.Area.Monsters.Remove(id, out var m))
        {
            m.Dead = true;
            m.Life = 0;
            m.ActionGeneration++;
        }
        player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        await Shared(player, member => SendWorldRemoval(PlayerOf(member), id, null));
    }

    static async Task SetBossStatesAsync(Player player, uint bossId, params (string Name, int Value)[] changes)
    {
        if (!player.Area.Monsters.TryGetValue(bossId, out var boss) || boss.States is not { } current || boss.Variety is not { } variety)
            return;
        foreach (var (name, value) in changes) current = current.Set(name, value);
        boss.States = current;
        if (player.Instance.World.MonsterOrigins.TryGetValue(bossId, out var origin))
            player.Instance.World.MonsterOrigins[bossId] = origin with { Object = origin.Object with { StateMachine = current } };
        int comp = ComponentIndex(variety.ComponentsOrBase, "StateMachine");
        if (comp < 0) return;
        await Shared(player, async member =>
        {
            if (!member.Area.Monsters.TryGetValue(bossId, out var m) || m.Asleep) return;
            await SendWorldRecord(member, bossId, InstanceEntities.StateMachineUpdate(bossId, (byte)comp, current), null);
        });
    }

    static void SetBossInvulnerable(Player player, uint bossId, SpawnedMonster boss, bool on)
    {
        boss.DamageImmune = on;
        if (on) player.Area.Buffs.Set(bossId, new(InvulnerabilityBuffRow, bossId));
        else player.Area.Buffs.Clear(bossId, InvulnerabilityBuffRow, bossId);
    }

    static async Task BroadcastLifeUpdateAsync(Player runner, uint monsterId, uint life)
    {
        byte[] packet = InstanceProtocol.LifeUpdate(monsterId, life);
        await Shared(runner, member => member.Closed || member.LeavingArea
            ? Task.CompletedTask
            : SendWorldRecord(member, monsterId, packet, null));
    }

    static async Task EnsureBossBarAsync(Player runner, uint bossId, SpawnedMonster boss)
    {
        if (boss.Variety is not { BossHealthBar: true }) return;
        boss.BossBarShown = true;
        foreach (var p in ActivePlayers(runner))
            if (MonsterShown(p, bossId) && !MonsterAsleep(p, bossId))
                await ShowBossLifeBar(bossId, boss, p);
    }

    static async Task MoveBossAsync(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) goal, double now)
    {
        int generation = ++boss.ActionGeneration;
        boss.SwingGeneration = null;
        await SendMonsterAction(runner, bossId, boss, generation, () =>
        {
            double at = AreaTime(runner);
            var here = boss.Walk.Position(at);
            boss.Walk.Order(goal.X, goal.Y, at);
            return InstanceProtocol.ActionStarted(bossId, here.X, here.Y, goal.X, goal.Y, MoveSkill, runner.NextActionSequence(), runner.MonsterOrderFlags);
        }, null);
        boss.BusyUntil = Math.Max(boss.BusyUntil, now + 0.45);
    }

    static async Task TeleportBossAsync(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) dest, double now)
    {
        var safe = WalkableNear(runner, dest);
        boss.Walk.Teleport(safe.X, safe.Y, now);
        await Shared(runner, member => SendWorldRecord(PlayerOf(member), bossId, InstanceProtocol.Teleport(bossId, safe.X, safe.Y, worldZ: InstanceProtocol.FollowTerrainZ), null));
    }

    static async Task<bool> PlayBossSkillAsync(Player runner, uint bossId, SpawnedMonster boss,
        int[] effects, int effect, (int X, int Y) aim, double now, double busySeconds, uint? targetObjectId = null)
    {
        var pos = boss.Walk.Position(now);
        boss.Walk.Order(pos.X, pos.Y, now);
        int generation = ++boss.ActionGeneration;
        boss.SwingGeneration = null;
        boss.BusyUntil = Math.Max(boss.BusyUntil, now + Math.Max(0.35, busySeconds));
        ushort slot = SkillSlot(effects, effect);
        return await SendMonsterAction(runner, bossId, boss, generation,
            () => [.. InstanceProtocol.ActionStarted(bossId, pos.X, pos.Y, aim.X, aim.Y, slot, runner.NextActionSequence(), 0x0408, targetObjectId: targetObjectId),
                   .. InstanceProtocol.ActionEnded(bossId)],
            null);
    }

    static void LaunchBossSwing(Player runner, uint bossId, SpawnedMonster boss, MonsterAttack attack, double now,
        bool area = false, double radius = 0, double recoverySeconds = 0.25)
    {
        var pos = boss.Walk.Position(now);
        boss.Walk.Order(pos.X, pos.Y, now);
        int action = ++boss.ActionGeneration;
        boss.SwingGeneration = null;
        boss.BusyUntil = Math.Max(boss.BusyUntil, now + Math.Max(0.35, attack.Seconds) + recoverySeconds);
        _ = RunBossSwingSafeAsync(runner, bossId, boss, action, attack, area, radius);
    }

    static async Task RunBossSwingSafeAsync(Player runner, uint bossId, SpawnedMonster boss, int action, MonsterAttack attack, bool area, double radius)
    {
        try { await MonsterSwing(runner, bossId, boss, action, attack, area, radius); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[expedition] boss swing 0x{bossId:x} failed: {ex.Message}"); }
    }

    static async Task HitPlayerAsync(Player target, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<bool> stillValid)
    {
        MonsterHitOutcome? outcome = null;
        await SendWorldRecord(target, sourceId, [], null, atGate: () =>
        {
            if (!CurrentGameWork || !stillValid() || target.Closed || target.LeavingArea || target.Paused || InGracePeriod(target)) return null;
            double now = Math.Max(AreaTime(target), ProjectileWorldTime(target));
            foreach (var g in target.Golems.All.Values.Concat(target.Reservations.Fighters.Values).Concat(target.Summons.Fighters.Values).ToArray())
                if (!g.Monster.Dead && inside(g.Monster.Walk.Position(now)))
                    GolemTakeHitLocked(target, g, sourceId, source, attack, now, area: true);
            if (target.PlayerLife == 0 || !inside(target.Walk.Position(now))) return null;
            outcome = CommitMonsterHitLocked(target, sourceId, source, attack, now, target.Walk.Position(now),
                source.Walk.Position(now), false, target.NextActionSequence(), areaHit: true);
            return outcome?.HitPacket;
        });
        if (outcome is not null)
            await PresentMonsterHit(target, sourceId, outcome);
    }

    static async Task HitPlayersAsync(Player runner, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<bool> stillValid)
    {
        foreach (var target in ActivePlayers(runner))
            await HitPlayerAsync(target, sourceId, source, attack, inside, stillValid);
    }

    static Task HitCircleAsync(Player runner, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) center, double radius, Func<bool> stillValid) =>
        HitPlayersAsync(runner, sourceId, source, attack, at => Dist(at, center) <= radius, stillValid);

    static Task HitRingAsync(Player runner, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) center, double innerRadius, double outerRadius, Func<bool> stillValid) =>
        HitPlayersAsync(runner, sourceId, source, attack, at =>
        {
            double d = Dist(at, center);
            return d >= innerRadius && d <= outerRadius;
        }, stillValid);

    static Task HitConeAsync(Player runner, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) origin, double facingAngle, double halfAngleRad, double maxRange, Func<bool> stillValid) =>
        HitPlayersAsync(runner, sourceId, source, attack, at =>
        {
            double d = Dist(at, origin);
            if (d <= 4.0) return true;
            if (d > maxRange) return false;
            double angle = Math.Atan2(at.Y - origin.Y, at.X - origin.X);
            return Math.Abs(Math.IEEERemainder(angle - facingAngle, Math.Tau)) <= halfAngleRad;
        }, stillValid);

    static Task HitSegmentAsync(Player runner, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) to, double halfWidth, Func<bool> stillValid)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double lenSq = dx * dx + dy * dy;
        return HitPlayersAsync(runner, sourceId, source, attack, at =>
        {
            if (lenSq < 1.0) return Dist(at, from) <= halfWidth;
            double t = Math.Clamp(((at.X - from.X) * dx + (at.Y - from.Y) * dy) / lenSq, 0.0, 1.0);
            double px = from.X + dx * t, py = from.Y + dy * t;
            double ex = at.X - px, ey = at.Y - py;
            return ex * ex + ey * ey <= halfWidth * halfWidth;
        }, stillValid);
    }

    static async Task SpeakLineAsync(Player runner, uint speakerId, ushort npcRow, ushort audioRow)
    {
        if (audioRow == 0 || npcRow == 0) return;
        byte[] packet = InstanceNpcs.TextAudio(speakerId, npcRow, audioRow);
        foreach (var member in ActivePlayers(runner))
            if (!member.Closed && !member.LeavingArea)
                await Send(member, [.. packet], null);
    }

    static async Task BroadcastTellAsync(Player runner, string text)
    {
        foreach (var member in ActivePlayers(runner))
            if (!member.Closed && !member.LeavingArea)
                await PlayerOf(member).Tell(text);
    }

    static void TrimDeadAdds(Player runner, List<uint> adds)
    {
        for (int i = adds.Count - 1; i >= 0; i--)
            if (!runner.Area.Monsters.TryGetValue(adds[i], out var m) || m.Dead || m.Life == 0)
                adds.RemoveAt(i);
    }

    static Player? NearestPlayer(Player runner, (int X, int Y) from, double maxRange)
    {
        double now = AreaTime(runner);
        Player? best = null;
        double bestDist = maxRange;
        foreach (var p in ActivePlayers(runner))
        {
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || InGracePeriod(p)) continue;
            double d = Dist(p.Walk.Position(now), from);
            if (d <= bestDist) { bestDist = d; best = p; }
        }
        return best;
    }

    static (int X, int Y) WalkableNear(Player player, (int X, int Y) at) =>
        player.Layout.Walkable is { } w && w(at.X, at.Y) ? at : player.Layout.Near(at);

    static int ComponentIndex(IReadOnlyList<string> components, string name)
    {
        for (int i = 0; i < components.Count; i++)
            if (components[i] == name) return i;
        return -1;
    }

    static Player[] ActivePlayers(Player player) =>
        [.. InGame.Keys.Where(c => ReferenceEquals(c.Instance, player.Instance) && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent)];

    static void ClearBlockerForAll(Player runner, uint objectId)
    {
        foreach (var member in ActivePlayers(runner))
            member.RemoveBlocker(objectId);
    }

    static void ClearShownForAll(Player runner, uint objectId)
    {
        foreach (var member in ActivePlayers(runner))
            if (ShownObjects.TryGetValue(member, out var shown)) shown.Remove(objectId);
    }

    static bool MarkShownForAll(Player runner, uint objectId)
    {
        bool any = false;
        foreach (var member in ActivePlayers(runner))
            if (ShownObjects.GetOrCreateValue(member).Add(objectId)) any = true;
        return any;
    }

    static bool HasObject(Player player, uint objectId) =>
        player.Area.Objects.Has(objectId) || player.Connection.WorldOutput.Has(objectId);

    static bool Framed(Player player) =>
        player.Area.Owned && player.Connection.WorldOutput.Started;

    static async Task Shared(Player runner, Func<Player, Task> send)
    {
        if (Framed(runner))
        {
            try { await send(runner); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            return;
        }
        foreach (var member in ActivePlayers(runner))
        {
            try { await send(member); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static double Dist((int X, int Y) a, (int X, int Y) b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
