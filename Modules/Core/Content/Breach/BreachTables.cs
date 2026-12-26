using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Breach;

/// <summary>
/// The numbers, client tables, object metadata, and shared helpers of the Breach ("Brequel") module.
/// Every value says where it comes from: [data] a client table or capture, ESTIMATED a tuned value.
/// </summary>
public static class BreachTables
{
    /// <summary>The Initiator's encounter_state values.</summary>
    public const int Inactive = 0, Expanding = 1, Enraged = 2, ClosingEnraged = 3, Closing = 4;

    /// <summary>Object metadata paths.</summary>
    public const string InitiatorType = "Metadata/MiscellaneousObjects/Brequel/BrequelInitiator";
    public const string StabiliserType = "Metadata/MiscellaneousObjects/Brequel/BrequelStabiliser";
    public const string StabiliserFortressType = "Metadata/MiscellaneousObjects/Brequel/BrequelStabiliserFortress";
    public const string BlockerType = "Metadata/MiscellaneousObjects/Brequel/BrequelBlocker";
    public const string SpawnerType = "Metadata/MiscellaneousObjects/Brequel/BrequelSpawner";
    public const string SpawnerCoverType = "Metadata/MiscellaneousObjects/Brequel/BrequelSpawnerCover";
    public const string StalkFortressType = "Metadata/MiscellaneousObjects/Brequel/BrequelStalkFortress";
    public const string SkillObjectType = "Metadata/MiscellaneousObjects/Brequel/BrequelSkillObject";
    public const string PortalFortressType = "Metadata/MiscellaneousObjects/Brequel/BrequelPortalFortress";
    public const string PortalBossType = "Metadata/MiscellaneousObjects/Brequel/BrequelPortalBoss";
    public const string ChestBaseType = "Metadata/Chests/Breach/BrequelChestBase";
    /// <summary>The Hive Fortress's Breach hands (BreachArm02.ao; transitioned = raised and blocking), the Core variant in
    /// the core room's doorways.</summary>
    public const string ArmBlockageType = "Metadata/Terrain/Leagues/Breach/BreachTower/Objects/BreachTower_ArmBlockage";
    public const string ArmBlockageCoreType = "Metadata/Terrain/Leagues/Breach/BreachTower/Objects/BreachTower_ArmBlockageCore";
    public const string ChayulaFarmerNpcType = "Metadata/NPC/League/Chayula/ChayulaFarmerWild";
    public const string ChayulaFarmerFirstEncounterType = "Metadata/NPC/League/Chayula/ChayulaFarmerWildFirstEncounter";
    public const string MonasteryPortalType = "Metadata/MiscellaneousObjects/Brequel/MonasteryPortal";
    public const string MudFlatsBlockerType = "Metadata/MiscellaneousObjects/Brequel/MudFlatsBlocker";
    public const string ChayulaFarmerMonsterType = "Metadata/Monsters/Breach/NPC/ChayulaFarmer";
    public const string ChayulaFarmerWildMonsterId = "Metadata/Monsters/Breach/NPC/ChayulaFarmerWild";
    public const string DialogueControllerType = "Metadata/Monsters/BreachBossFallenKnight/EshTulDialogueTimerController";
    public const string BirthingSackType = "Metadata/Monsters/BreachBossHandMage/BirthingSack";
    public const string BossDoorType = "Metadata/MiscellaneousObjects/BossForceFieldDoor";
    public const string DescensionObjectType = "Metadata/MiscellaneousObjects/Descendancy/BreachlordDescensionObject";

    /// <summary>Chest AO models (Chests.dat rows 2378..2381 Grasping Coffers).</summary>
    public static readonly string[] BrequelChestModels =
    [
        "Metadata/Chests/Breach/BreachBoxChest01.ao",
        "Metadata/Chests/Breach/BreachBoxChest02.ao",
        "Metadata/Chests/Breach/BreachBoxChest03.ao",
        "Metadata/Chests/Breach/BreachBoxChest04.ao",
    ];

    /// <summary>World area IDs and ExtraTerrainFeatures IDs.</summary>
    public const string MonasteryAreaId = "ChayulaLeague";
    public const string FortressAreaId = "ChayulaLeagueTower";
    public const string BossAreaId = "ChayulaLeagueTowerBoss";
    public const string HiveFeatureRow = "BrequelHiveEncounter";
    public const string SkyHiveFeatureRow = "BrequelSkyHiveEncounter";

    /// <summary>Monster variety IDs for Wild Boss &amp; Pinnacle Bosses.</summary>
    public const string WildBossId = "Metadata/Monsters/Breach/WildBreachBoss";
    public const string WildBossBellId = "Metadata/Monsters/Breach/WildBreachBoss/BellBreach";
    public const string WildBossHandId = "Metadata/Monsters/Breach/WildBreachBoss/HandPortal";
    public const string FallenKnightId = "Metadata/Monsters/BreachBossFallenKnight/FallenKnight";
    public const string HandMageId = "Metadata/Monsters/BreachBossHandMage/HandMage";
    public const string VolatileOrbChaosId = "Metadata/Monsters/BreachBossHandMage/VolatileOrbChaos";
    public const string VolatileOrbLightningId = "Metadata/Monsters/BreachBossHandMage/VolatileOrbLightning";

    /// <summary>Wombgift &amp; boss-key BaseItemType IDs.</summary>
    public const string ProvisioningWombgift = "Metadata/Items/Chayula/EquipmentFruit";
    public const string LavishWombgift = "Metadata/Items/Chayula/CurrencyFruit";
    public const string AncientWombgift = "Metadata/Items/Chayula/UniqueItemFruit";
    public const string MysteriousWombgift = "Metadata/Items/Chayula/MiscFruit";
    public const string HivebrainGlandId = "Metadata/Items/MapFragments/CurrencyBrequelBossKey";

    /// <summary>The clip the Expanding state plays first (1.0 s) and the end clip (2.666 s). A state never follows state
    /// 1 by less than the activate clip.</summary>
    public const double ClipActivate = 1.000, ClipEnd = 2.666;

    /// <summary>How close a player comes to touch it (cells): 15 [data] (BrequelStabiliser interaction_distance_override).</summary>
    public const double TouchRadius = 15;

    /// <summary>How many Breaches of an area may be open at once: 2 (3.29.0 patch note).</summary>
    public const int MaxOpen = 2;

    // The ring (retail 3.30, capture-20261210-153705, 3 Breaches with the max radius 151.5) [capture]: each line carries
    // the timer's radius (start), the kill bar's radius (target) and how long the timer takes to reach it (duration).
    // The kills only move the target and send a line; the timer, the ground the client draws, grows on its own at a
    // speed that depends on the age alone, and catching the kill bar collapses the Breach (poewiki: "fill the bar from
    // killing Hiveborn before the timer catches up"). Kept here as shares of the max radius, so an atlas-sized ring
    // keeps the timing (ESTIMATED: the capture had one size).

    /// <summary>Where the kill bar starts: 37 of 151.5 [capture].</summary>
    public const double KillStart = 37 / 151.5;

    /// <summary>What one kill adds to the kill bar: 0.409 of 151.5 × the variety's ExperienceMultiplier / 100 × its rarity
    /// factor [capture: 193 single kills of 10 varieties, e.g. HandSpider (100) 0.409, FingerDemon (105) 0.429, Toothy
    /// (110) 0.450, ElitePale1 (180) 0.736, magic ones twice that].</summary>
    public const double KillStep = 0.409 / 151.5;

    /// <summary>The kill step's rarity factor: magic 2 [capture], rare 9.1 [capture: two rare Toothies, 4.09 each],
    /// unique 20 (ESTIMATED: none in the capture).</summary>
    public static double KillRarityFactor(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Unique => 20,
        MonsterRarity.Rare => 9.1,
        MonsterRarity.Magic => 2,
        _ => 1,
    };

    /// <summary>The timer's speed (radius per second at 151.5) by age: the lines' (target - start) / duration, the same
    /// in all three Breaches whatever their kills [capture].</summary>
    static readonly (double Age, double Speed)[] TimerSpeeds =
        [(0, 4.62), (1.3, 4.29), (2.1, 3.86), (3.3, 3.65), (4.5, 3.60), (6, 3.47), (8, 3.33), (11, 3.25), (13, 3.14),
         (15, 3.0), (19, 2.93), (23, 2.86), (27, 2.80), (31, 2.75), (35, 2.73)];

    /// <summary>The timer's speed <paramref name="age"/> seconds after the touch, as a share of the max radius per second.</summary>
    public static double TimerSpeed(double age)
    {
        var s = TimerSpeeds;
        if (age <= 0) return s[0].Speed / 151.5;
        for (int i = 1; i < s.Length; i++)
            if (age < s[i].Age)
                return (s[i - 1].Speed + (s[i].Speed - s[i - 1].Speed) * (age - s[i - 1].Age) / (s[i].Age - s[i - 1].Age)) / 151.5;
        return s[^1].Speed / 151.5;
    }

    /// <summary>The timer's radius <paramref name="age"/> seconds after the touch, as a share of the max radius: the
    /// speed integrated (retail: 4.4 at 1 s, 13.6 at 3.3 s, 40 at 11 s, 99.5 at 31 s of 151.5) [capture].</summary>
    public static double TimerRadius(double age)
    {
        var s = TimerSpeeds;
        double r = 0;
        for (int i = 1; i < s.Length && age > s[i - 1].Age; i++)
        {
            double to = Math.Min(age, s[i].Age);
            r += (s[i - 1].Speed + TimerSpeed(to) * 151.5) / 2 * (to - s[i - 1].Age);
        }
        if (age > s[^1].Age) r += s[^1].Speed * (age - s[^1].Age);
        return r / 151.5;
    }

    /// <summary>How fast the timer runs up to the kill bar once that is full, as a share of the max radius per second: 11
    /// of 151.5 (the stabilising lines took 2.3-5.6 s for 25-63) [capture]. The enraged line goes out when it gets there.</summary>
    public const double StabiliseSpeed = 11 / 151.5;

    /// <summary>How long state 2 (enraged) lasts at least before state 3 (closing_enraged): 3.6 s [capture:
    /// capture-20261210-153705 Dunes #1 no-boss st=2 to st=3]. A stabilised Breach stays enraged until its
    /// final group is dead.</summary>
    public const double EnragedSeconds = 3.6;

    /// <summary>The environment override's blend time (seconds): 2.0, a fade in. ESTIMATED (Delirium's pattern).</summary>
    public const double EnvSeconds = 2.0;

    /// <summary>How the close runs [capture]: retail sets the hand's encounter_state to 4 and sends a ring line in state 3
    /// (start, target 0, duration, elapsed 0.033), then one in state 4 (elapsed = duration) when the shrink ends; the held
    /// loot starts falling a frame later, and the hand stays. A won Breach always shrinks from 100 over 5 s
    /// (capture-20261210-153705, 3 Breaches; 204414, 4); a failed one from its ground's radius, at most 100, at 20 a
    /// second (204414: 65 over 3.25 s, 104 as 100 over 5 s).</summary>
    public const float CloseRadius = 100, CloseSpeed = 20;

    /// <summary>Where a close shrinks from (the ground, at most <see cref="CloseRadius"/>) and how long it takes.</summary>
    public static (float From, float Seconds) CloseFrom(float ground)
    {
        float from = Math.Min(ground, CloseRadius);
        return (from, from / CloseSpeed);
    }

    /// <summary>How long the held loot takes to fall once the close is done: 4.4 s [capture: 42-133 items in 4.0-4.7 s,
    /// 10 Breaches of 153705 and 204414], one item every 4.4/n s from a frame after the closed line (smaller counts are
    /// not in the captures).</summary>
    public const double LootSeconds = 4.4;

    /// <summary>How many more ticks a falling item that failed to drop is tried (the last at the fall's centre).</summary>
    public const int FallRetries = 2;

    /// <summary>The time between two falling items of <paramref name="count"/>.</summary>
    public static double LootGap(int count) => LootSeconds / Math.Max(1, count);

    [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load.")] public const double OpenSeconds = 60;
    [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load.")] public const double RemoveAfter = 5.0;
    [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load.")] public const double WaveMaxDistance = 110;
    [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load.")] public const double RulesetGap = 0.2;

    /// <summary>The held loot's walk around the player: 36 items a turn, 16 cells out, 6 further each turn.
    /// ESTIMATED from the capture's items (10° apart, 10-30 cells from their centre, two turns).</summary>
    public const int LootPerTurn = 36;
    public const double LootRadius = 16, LootTurnStep = 6;

    /// <summary>The walk widens for at most this many turns (40 cells out), then stays on that circle: the captures'
    /// 42-133 items reach the fourth turn at most, and a juiced Breach's hundreds of stacks must not land off screen
    /// or across walls. ESTIMATED.</summary>
    public const int LootMaxTurns = 4;

    /// <summary>How far out the <paramref name="i"/>-th held item falls.</summary>
    public static double LootWalkRadius(int i) => LootRadius + LootTurnStep * (i / LootPerTurn % (LootMaxTurns + 1));

    /// <summary>The <paramref name="i"/>-th held item's angle: <see cref="LootPerTurn"/> a turn; after the widest
    /// turn the walk starts again from the inner circle, each lap turned by a golden-ratio share of a step.</summary>
    public static double LootWalkAngle(int i) =>
        (i % LootPerTurn + i / LootPerTurn / (LootMaxTurns + 1) * 0.6180339887 % 1) * Math.Tau / LootPerTurn;

    /// <summary>When Vruun's three Flesh Bells come, in seconds after him: 0.85, 1.19, 1.58 [capture] (153705, one Breach;
    /// 204414's four came 0.85-5.95 s after him, 0.27-0.35 s apart, so what starts them is not known).</summary>
    public static readonly double[] BellDelays = [0.85, 1.19, 1.58];

    /// <summary>How far out the wave reaches at the full ring (cells): retail 3.30 captures' furthest members stood 300
    /// (201228) and 315 (153705) cells from the hand [capture]; 320 fits the latter's medians. That is well beyond the
    /// drawn ring (<see cref="BreachRulesets.FullRadius"/>), as in both captures: the ring catches up. Those players'
    /// atlas radius passives are unknown, so the spawn code scales it down linearly with a smaller ring (2/3 at the
    /// smallest) and never past it (ESTIMATED).</summary>
    public const double WaveReach = 320;

    /// <summary>The ring of ground the wave spawns on <paramref name="age"/> seconds after the touch (cells from the hand),
    /// out to <paramref name="reach"/>. It moves outward and never comes back, so ground already covered does not refill (except
    /// where the band has no open ground, small or narrow maps, see SpawnWave). Retail 3.30 members' first creates, measured
    /// from the hand whatever the player's position or kills [capture]: 201228 stood 27-65 cells out at 0 s, 100-141 at
    /// 2 s, 193-240 at 10 s and 205-300 from 17 s on; 153705 (3 Breaches) had medians 62-90 at 0-2 s, 121 at 2-4 s, 186-200
    /// at 8-10 s, 239-242 at 14-16 s, 278-294 at 22-24 s, 280-312 later, and no member under ~120 cells after 4 s. Fit to
    /// 153705's medians (rms 9 cells): outer edge reach × (1 - 0.78 e^(-age/10)), inner edge 0.45 of it at the touch
    /// growing to 0.8 within a few seconds.</summary>
    public static (double Inner, double Outer) WaveBand(double age, double reach)
    {
        age = Math.Max(0, age);
        double outer = reach * (1 - 0.78 * Math.Exp(-age / 10));
        return (outer * (0.8 - 0.35 * Math.Exp(-age / 2)), outer);
    }

    /// <summary>How many members one tick spawns at most: 16.</summary>
    public const int MaxWavePerTick = 16;

    /// <summary>The wave's shape: members per second of the open window, the mean of the two touched official Breaches
    /// (281 and 362 members over ~38 s and ~41 s) [data].</summary>
    public static readonly double[] WaveRates = [18, 23, 15, 8, 16, 14, 8.5, 11.5, 13.5, 5, 6.5, 6, 1, 4.5, 7, 8,
        10.5, 26.5, 18.5, 23, 12.5, 3.5, 11.5, 2, 6, 6, 1, 11, 9, 2.5, 0, 6, 1, 2.5, 1.5, 0.5, 0, 0, 0, 0.5, 0.5];

    /// <summary>How many seconds the wave runs: the last measured member is at s40.</summary>
    public static int WaveSeconds => WaveRates.Length;

    /// <summary>How many members the wave has spawned by <paramref name="age"/> seconds after the touch.</summary>
    public static double ExpectedWaveMembers(double age)
    {
        if (age <= 0) return 0;
        int whole = Math.Min((int)age, WaveRates.Length);
        double total = 0;
        for (int i = 0; i < whole; i++) total += WaveRates[i];
        if (whole < WaveRates.Length) total += WaveRates[whole] * (age - whole);
        return total;
    }

    /// <summary>The members' measured rarity mix (both captures: normal 524, magic 108, rare 11 of 643) [data].</summary>
    public const double NormalShare = 524.0 / 643, MagicShare = 108.0 / 643;

    // ---- Cross-subsystem hooks wired by BreachModule.cs (breach-tree) ------------------------------------------------

    /// <summary>Awards raw Hiveblood delta to a player (storage cap, HUD sync, ModuleData persistence).</summary>
    public static Func<Player, int, Task>? AwardHiveblood { get; set; }

    /// <summary>Creates a Wombgift item with BrequelFruit component for the given BaseItemType Id and area level.</summary>
    public static Func<Player, string, int, Random, Item?>? CreateWombgift { get; set; }

    /// <summary>Awards Hiveblood to <paramref name="player"/> when wired (safe no-op fallback if unset).</summary>
    public static async Task GiveHiveblood(Player player, int amount)
    {
        if (amount <= 0 || player.Closed || player.LeavingArea) return;
        if (AwardHiveblood is { } award) await award(player, amount);
    }

    /// <summary>Creates a Wombgift via <see cref="CreateWombgift"/> when wired, falling back to a plain BaseType item.
    /// Null when no base id was rolled, the base is unknown/unsupported, or its DropLevel is above
    /// <paramref name="areaLevel"/>.</summary>
    public static Item? MakeWombgift(Player player, string? baseId, int areaLevel, Random rng)
    {
        if (string.IsNullOrWhiteSpace(baseId)) return null;
        if (ItemsFor(player).ById(baseId) is not { Supported: true } bt || bt.DropLevel > areaLevel) return null;
        if (CreateWombgift is { } factory && factory(player, baseId, areaLevel, rng) is { } created)
            return created;
        return ItemCatalog.Create(bt) with { ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100) };
    }

    /// <summary>Creates a Hivebrain Gland map fragment item (<c>CurrencyBrequelBossKey</c>).</summary>
    public static Item? MakeHivebrainGland(Player player, int areaLevel) =>
        ItemsFor(player).ById(HivebrainGlandId) is { } bt
            ? ItemCatalog.Create(bt) with { ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100) }
            : null;

    // ---- Loaded client.db data ---------------------------------------------------------------------------------------

    /// <summary>Serializable metadata for a Breach world object.</summary>
    public sealed record ObjectSpec(
        string Type,
        IReadOnlyList<string> Components,
        StateMachineData? States,
        int StateMachineIndex,
        int TransitionableIndex,
        int TriggerableBlockageIndex,
        int InteractionActionIndex,
        int ChestIndex,
        bool HasFunctions,
        bool Blocking,
        int Size);

    /// <summary>One row of <c>BrequelEncounterSkills.dat</c> (rows 0..9).</summary>
    public sealed record EncounterSkillRow(
        int Row,
        string DaemonId,
        string Description,
        int ParamA,
        int ParamB);

    /// <summary>The environment's row: BreachArtVariations row 0's Encounter (Environments 1187 LeagueBrequelEncounter).</summary>
    public static ushort? EnvRow { get; private set; }
    /// <summary>The map Hive's environments: its ambient zone (LeagueBrequelHiveEncounter, else the Breach's) and its defence
    /// music (LeagueBrequelHiveEncounter_Music).</summary>
    public static ushort? HiveEnvRow { get; private set; }
    public static ushort? HiveMusicEnvRow { get; private set; }

    /// <summary>Rulesets rows: 164 Expanding, 165 Established, 166 Barrier.</summary>
    public static byte? RulesetRow { get; private set; }
    public static byte? EstablishedRulesetRow { get; private set; }
    public static byte? BarrierRulesetRow { get; private set; }

    /// <summary>ClientLeagueAction row for BrequelActivateEncounterSkill (44).</summary>
    public static int? ActivateSkillActionRow { get; private set; }

    /// <summary>The Initiator's components and StateMachine (kept for backward compatibility).</summary>
    public static (IReadOnlyList<string> Components, StateMachineData States, byte Index)? Initiator { get; private set; }

    /// <summary>All preloaded Breach object specs keyed by metadata path.</summary>
    public static IReadOnlyDictionary<string, ObjectSpec> Objects { get; private set; } = new Dictionary<string, ObjectSpec>(StringComparer.Ordinal);

    /// <summary>The 10 Ailith encounter skills from <c>BrequelEncounterSkills</c>.</summary>
    public static IReadOnlyList<EncounterSkillRow> EncounterSkills { get; private set; } = [];

    /// <summary>Preloaded <c>GameConstants</c> for daemon/monster skill damage effectiveness.</summary>
    public static double SkillDamageBaseEffectiveness { get; private set; }
    public static double SkillDamageIncrementalEffectiveness { get; private set; }

    /// <summary>Preloaded <c>GrantedEffectStatSets</c> effectiveness pairs for Ailith's daemon skills.</summary>
    public static IReadOnlyDictionary<string, (double Base, double Incremental)> AilithSkillEffectiveness { get; private set; }
        = new Dictionary<string, (double Base, double Incremental)>(StringComparer.Ordinal);

    /// <summary>The wave's packs for Unstable Breaches (<c>brequel-*</c>).</summary>
    public static IReadOnlyList<PackCatalog.Pack> Packs { get; private set; } = [];

    /// <summary>The wave's packs for Established Hives &amp; Hive Fortresses (<c>brequelfort-*</c>).</summary>
    public static IReadOnlyList<PackCatalog.Pack> FortPacks { get; private set; } = [];

    static readonly string[] PackIds = ["brequel-neutral", "brequel-chaos", "brequel-physical", "brequel-cold", "brequel-fire", "brequel-lightning"];
    static readonly string[] FortPackIds = ["brequelfort-neutral", "brequelfort-chaos", "brequelfort-physical", "brequelfort-cold", "brequelfort-fire", "brequelfort-lightning"];

    static readonly string[] TrackedObjectTypes =
    [
        InitiatorType,
        StabiliserType,
        StabiliserFortressType,
        BlockerType,
        SpawnerType,
        SpawnerCoverType,
        StalkFortressType,
        SkillObjectType,
        ChestBaseType,
        DialogueControllerType,
        BirthingSackType,
        BossDoorType,
        DescensionObjectType,
        ArmBlockageType,
        ArmBlockageCoreType,
    ];

    static Dictionary<int, int> LifeScales = [];
    static Dictionary<int, int> BossLifeScales = [];

    /// <summary>The life a Breach monster has more at this level (%, BreachLifeScalingPerLevel).</summary>
    public static int LifeScale(int level) => LifeScales.GetValueOrDefault(Math.Clamp(level, 1, 100), 0);

    /// <summary>The life a Breach boss has more at this level (%, BreachBossLifeScalingPerLevel: L68=112, L83=1044).</summary>
    public static int BossLifeScale(int level)
    {
        if (BossLifeScales.Count == 0) return LifeScale(level);
        int clamped = Math.Clamp(level, 68, 90);
        return BossLifeScales.GetValueOrDefault(clamped, 0);
    }

    /// <summary>Finds an object spec, falling back for BrequelStabiliserFortress -&gt; BrequelStabiliser if needed.</summary>
    public static ObjectSpec? Spec(string type)
    {
        if (Objects.TryGetValue(type, out var spec)) return spec;
        if (type == StabiliserFortressType && Objects.TryGetValue(StabiliserType, out spec)) return spec;
        return null;
    }

    /// <summary>Builds this module's game data when it loads.</summary>
    public static void LoadGameData()
    {
        EnvRow = ClientTables.TableOrEmpty("BreachArtVariations").Where(r => r.Index == 0).Select(r => r.IntOrNull("Encounter")).FirstOrDefault()
            is int env and >= 0 and <= ushort.MaxValue ? (ushort)env : null;
        ushort? EnvRowById(string id) => ClientTables.TableOrEmpty("Environments").Where(r => r.TextOrNull("Id") == id)
            .Select(r => (int?)r.Index).FirstOrDefault() is int row and >= 0 and <= ushort.MaxValue ? (ushort)row : null;
        HiveEnvRow = EnvRowById("LeagueBrequelHiveEncounter") ?? EnvRow;
        HiveMusicEnvRow = EnvRowById("LeagueBrequelHiveEncounter_Music");

        byte? FindRuleset(string id) => ClientTables.TableOrEmpty("Rulesets")
            .Where(r => r.TextOrNull("Id") == id)
            .Select(r => (int?)r.Index)
            .FirstOrDefault() is int row and >= 0 and <= byte.MaxValue ? (byte)row : null;

        RulesetRow = FindRuleset("ExpandingBrequelEncounterRules");
        EstablishedRulesetRow = FindRuleset("EstablishedBrequelEncounterRules");
        BarrierRulesetRow = FindRuleset("BrequelBarrierRules");

        ActivateSkillActionRow = ClientTables.TableOrEmpty("ClientLeagueAction")
            .Where(r => r.TextOrNull("Id") == "BrequelActivateEncounterSkill")
            .Select(r => (int?)r.Index)
            .FirstOrDefault();

        var scales = new Dictionary<int, int>();
        foreach (var r in ClientTables.TableOrEmpty("BreachLifeScalingPerLevel"))
            if (r.IntOrNull("Level") is int level && r.IntOrNull("Scale") is int scale) scales[level] = scale;
        LifeScales = scales;

        var bossScales = new Dictionary<int, int>();
        foreach (var r in ClientTables.TableOrEmpty("BreachBossLifeScalingPerLevel"))
            if (r.IntOrNull("MonsterLevel") is int level && r.IntOrNull("LifeMultiplier") is int mult) bossScales[level] = mult;
        BossLifeScales = bossScales;

        Packs = [.. PackIds.Select(id => global::Game.Packs.Find(id)).OfType<PackCatalog.Pack>().Where(p => p.Entries.Count > 0)];
        FortPacks = [.. FortPackIds.Select(id => global::Game.Packs.Find(id)).OfType<PackCatalog.Pack>().Where(p => p.Entries.Count > 0)];
        if (FortPacks.Count == 0) FortPacks = Packs;

        var skills = new List<EncounterSkillRow>();
        foreach (var r in ClientTables.TableOrEmpty("BrequelEncounterSkills"))
        {
            string daemon = r.TextOrNull("Id") ?? "";
            if (daemon.Length == 0) continue;
            skills.Add(new EncounterSkillRow(
                r.Index,
                daemon,
                r.TextOrNull("Description") ?? "",
                r.IntOrNull("__col7") ?? 20,
                r.IntOrNull("__col8") ?? 50));
        }
        EncounterSkills = skills;

        double baseEff = 0, incEff = 0;
        foreach (var r in ClientTables.TableOrEmpty("GameConstants"))
        {
            string? id = r.TextOrNull("Id");
            if (id == "SkillDamageBaseEffectiveness")
                baseEff = r.Real("Value") / r.Real("Divisor");
            else if (id == "SkillDamageIncrementalEffectiveness")
                incEff = r.Real("Value") / r.Real("Divisor");
        }
        SkillDamageBaseEffectiveness = baseEff;
        SkillDamageIncrementalEffectiveness = incEff;

        var ailithEffects = new Dictionary<string, (double Base, double Incremental)>(StringComparer.Ordinal);
        var grantedEffects = ClientTables.TableOrNull("GrantedEffects");
        var statSets = ClientTables.TableOrNull("GrantedEffectStatSets");
        if (grantedEffects is { Count: > 0 } && statSets is { Count: > 0 })
        {
            var wanted = new HashSet<string>(
                [BreachHive.MeteorEffect, BreachHive.SmallMeteorEffect, BreachHive.FreezePulseEffect],
                StringComparer.Ordinal);
            foreach (var effect in grantedEffects)
            {
                string? id = effect.TextOrNull("Id");
                if (id is null || !wanted.Contains(id)) continue;
                int statSetIndex = effect.Int("StatSet1");
                if (statSetIndex >= 0 && statSetIndex < statSets.Count)
                {
                    var stats = statSets[statSetIndex];
                    ailithEffects[id] = (stats.Real("BaseEffectiveness"), stats.Real("IncrementalEffectiveness"));
                }
                if (ailithEffects.Count == wanted.Count) break;
            }
        }
        AilithSkillEffectiveness = ailithEffects;

        var shared = ObjectTypes.SharedStates();
        var types = ClientTables.TableOrNull("object_types");
        var specs = new Dictionary<string, ObjectSpec>(StringComparer.Ordinal);
        foreach (string typePath in TrackedObjectTypes)
        {
            if (QuestObjectTypes.Find(typePath) is not { } info) continue;
            StateMachineData? sm = types is { Count: > 0 } && types.First("type", typePath) is { } row ? ObjectTypes.StateMachine(row, shared) : null;
            if (!QuestObject.CanSerialize(info.Components, sm is not null)) continue;
            var comps = info.Components.ToList();
            specs[typePath] = new ObjectSpec(
                typePath,
                info.Components,
                sm,
                comps.IndexOf("StateMachine"),
                comps.IndexOf("Transitionable"),
                comps.IndexOf("TriggerableBlockage"),
                comps.IndexOf("InteractionAction"),
                comps.IndexOf("Chest"),
                comps.Contains("Functions"),
                info.Blocking,
                info.Size);
        }
        // The Fortress core: the extracted object_types lacks BrequelStabiliserFortress, whose .ot declares these
        // server components in this order (no ControlZone unlike BrequelStabiliser), object_size 5, blocking, with the
        // same two shared states. Its type path must be sent so the client builds the fortress core rather than the
        // normal Hive hand (and updates its StateMachine at the right component index).
        string[] fortressCoreComponents = ["Positioned", "BaseEvents", "Animated", "MinimapIcon", "InteractionAction", "StateMachine"];
        if (QuestObject.CanSerialize(fortressCoreComponents, true))
            specs.TryAdd(StabiliserFortressType, new ObjectSpec(StabiliserFortressType, fortressCoreComponents,
                new StateMachineData([0, 0], 0, ["interaction_state", "bomb_defence"]),
                5, -1, -1, 4, -1, false, true, 5));
        // The Fortress's hands are tile objects the extracted object_types leaves out: their components as
        // breachtower_armblockage.ot declares them (Positioned, BaseEvents, Animated, Transitionable, TriggerableBlockage;
        // Render client-only), object_size 4. TowerBlockageIcon has no Positioned, so the server cannot make it.
        string[] handComponents = ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"];
        if (QuestObject.CanSerialize(handComponents))
            foreach (string hand in new[] { ArmBlockageType, ArmBlockageCoreType })
                specs.TryAdd(hand, new ObjectSpec(hand, handComponents, null, -1, 3, 4, -1, -1, false, false, 3));
        Objects = specs;

        Initiator = specs.TryGetValue(InitiatorType, out var initSpec)
            && initSpec.States is { } initStates
            && initStates.IndexOf("encounter_state") >= 0
            && initSpec.StateMachineIndex >= 0
            ? (initSpec.Components, initStates, (byte)initSpec.StateMachineIndex)
            : null;

        LoadAilithVoices();
        LoadVruunVoices();
    }

    // ---- Ailith wild encounter NPCTextAudio (resolved dynamically by Id from 3.29 client.db) -------------------------

    /// <summary>0-based <c>NPCs</c> row for <c>ChayulaFarmerWild</c> monster (index 771; 314 <c>NPCTextAudio</c> rows
    /// reference 771, 0 reference NPC row 772; <c>ChayulaFarmerWildFirstEncounter</c> is index 773).</summary>
    public static ushort AilithWildNpcRow { get; private set; }
    public static ushort[] AilithFirstPortalInVoices { get; private set; } = [];
    public static ushort[] AilithPortalInVoices { get; private set; } = [];
    public static ushort[] AilithBeingHitVoices { get; private set; } = [];
    public static ushort[] AilithDyingFailVoices { get; private set; } = [];
    public static ushort[] AilithNearSuccessVoices { get; private set; } = [];
    public static ushort[] AilithExplodeSuccessVoices { get; private set; } = [];
    public static ushort[][] AilithSkillVoices { get; private set; } = [];

    static void LoadAilithVoices()
    {
        AilithWildNpcRow = 0;
        foreach (var r in ClientTables.TableOrEmpty("NPCs"))
        {
            if (r.Index is < 0 or > ushort.MaxValue) continue;
            if (r.TextOrNull("Id") == ChayulaFarmerWildMonsterId)
            {
                AilithWildNpcRow = (ushort)r.Index;
                break;
            }
        }
        var byPrefix = new List<(string Id, ushort Row)>();
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
            if (r.Index is >= 0 and <= ushort.MaxValue && r.TextOrNull("Id") is { Length: > 0 } aid
                && aid.StartsWith("Ailith_", StringComparison.Ordinal))
                byPrefix.Add((aid, (ushort)r.Index));

        ushort[] Group(string prefix) =>
            [.. byPrefix.Where(e => e.Id.StartsWith(prefix, StringComparison.Ordinal)).Select(e => e.Row)];

        AilithFirstPortalInVoices = Group("Ailith_Wild_FortFirstTimePortalIn_");
        AilithPortalInVoices = Group("Ailith_Wild_FortPortalIn_");
        AilithBeingHitVoices = Group("Ailith_Wild_FortBeingHit_");
        AilithDyingFailVoices = Group("Ailith_Wild_FortDyingFail_");
        AilithNearSuccessVoices = Group("Ailith_Wild_FortNearSuccess_");
        AilithExplodeSuccessVoices = Group("Ailith_Wild_FortExplodeSuccess_");
        // Skill indices match BrequelEncounterSkills rows 0..7.
        AilithSkillVoices =
        [
            Group("Ailith_AbilityMeteorRain_"),
            Group("Ailith_AbilityPurpleFlameWall_"),
            Group("Ailith_AbilityFreezeHinder_"),
            Group("Ailith_AbilityDecoy_"),
            Group("Ailith_AbilityHeal_"),
            Group("Ailith_AbilityProxShield_"),
            Group("Ailith_AbilityFlameAura_"),
            Group("Ailith_AbilityGraspingMines_"),
        ];
    }

    /// <summary>Emits a random Ailith <c>S→C 0x01c7</c> <c>NPCTextAudio</c> voice line to each ready member using a fresh
    /// packet buffer per recipient (no closure allocation).</summary>
    public static async Task EmitAilithVoiceAsync(IReadOnlyList<Player> members, IReadOnlyDictionary<uint, uint> npcIdsByPlayer,
        ushort[] rows, string label, uint fallbackObjectId = 0)
    {
        if (AilithWildNpcRow == 0 || rows.Length == 0 || members.Count == 0) return;
        ushort row = rows[Random.Shared.Next(rows.Length)];
        foreach (var m in members)
        {
            if (m.Closed || m.LeavingArea || !m.Connection.PlayerSent) continue;
            uint objId = npcIdsByPlayer.TryGetValue(m.Id, out uint id) && id != 0 ? id : fallbackObjectId;
            try
            {
                await Send(m, InstanceNpcs.TextAudio(objId, AilithWildNpcRow, row),
                    $"0x01c7 Ailith {label} (NPCs idx {AilithWildNpcRow}, NPCTextAudio idx {row})");
            }
            catch (Exception e) { Console.WriteLine($"[breach] Ailith voice to {m.Character} failed: {e.Message}"); }
        }
    }

    // ---- Vruun wild boss NPCTextAudio (resolved dynamically by Id from 3.29 client.db) ------------------------------

    public sealed record VruunVoiceBank(ushort NpcRow, IReadOnlyList<ushort> Emerge, IReadOnlyList<ushort> Death);
    static VruunVoiceBank _vruunVoices = new(0, [], []);

    /// <summary>Atomic snapshot of Vruun's <c>NPCs</c> row (783) and emerge/death <c>NPCTextAudio</c> rows.</summary>
    public static VruunVoiceBank VruunVoices => Volatile.Read(ref _vruunVoices);

    internal static void ClearVruunVoices() => Volatile.Write(ref _vruunVoices, new(0, [], []));

    static void LoadVruunVoices()
    {
        ushort npcRow = 0;
        foreach (var r in ClientTables.TableOrEmpty("NPCs"))
        {
            if (r.Index is < 0 or > ushort.MaxValue) continue;
            if (r.TextOrNull("Id") == WildBossId)
            {
                npcRow = (ushort)r.Index;
                break;
            }
        }
        var emerge = new List<ushort>();
        var death = new List<ushort>();
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            if (r.Index is < 0 or > ushort.MaxValue || r.TextOrNull("Id") is not { Length: > 0 } aid) continue;
            if (aid.StartsWith("VruunBoss_Emerge_", StringComparison.Ordinal)) emerge.Add((ushort)r.Index);
            else if (aid.StartsWith("VruunBoss_Death_", StringComparison.Ordinal)) death.Add((ushort)r.Index);
        }
        Volatile.Write(ref _vruunVoices,
            new VruunVoiceBank(npcRow, Array.AsReadOnly(emerge.ToArray()), Array.AsReadOnly(death.ToArray())));
    }

    /// <summary>Emits a random Vruun <c>S→C 0x01c7</c> <c>NPCTextAudio</c> line to each ready member.</summary>
    public static async Task EmitVruunVoiceAsync(IReadOnlyList<Player> members, InstanceState instance, bool emerge)
    {
        var voices = Volatile.Read(ref _vruunVoices);
        var rows = emerge ? voices.Emerge : voices.Death;
        if (voices.NpcRow == 0 || rows.Count == 0 || members is not { Count: > 0 }) return;
        ushort row = rows[Random.Shared.Next(rows.Count)];
        string label = emerge ? "emerge" : "death";
        foreach (var m in members)
        {
            if (m.Closed || m.LeavingArea || !m.Connection.PlayerSent || !ReferenceEquals(m.Instance, instance))
                continue;
            try
            {
                await Send(m, InstanceNpcs.TextAudio(0, voices.NpcRow, row),
                    $"0x01c7 Vruun {label} (NPCs idx {voices.NpcRow}, NPCTextAudio idx {row})");
            }
            catch (Exception e) { Console.WriteLine($"[breach] Vruun voice to {m.Character} failed: {e.Message}"); }
        }
    }

    /// <summary>Sends a localized <c>S→C 0x0018</c> <c>ClientStrings</c> notification resolved by <c>Id</c> from
    /// 3.29 <c>client.db</c>.</summary>
    public static Task SendClientStringNoticeAsync(Player player, string clientStringId,
        IReadOnlyList<(byte Slot, int Value)>? numericArgs = null, IReadOnlyList<string>? stringArgs = null,
        string? log = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        ushort row1 = MissionTrackers.ClientStringRow1Based(clientStringId);
        if (row1 == 0) return Task.CompletedTask;
        return Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.ClientString, row1,
                numericArgs: numericArgs, stringArgs: stringArgs),
            log ?? $"0x0018 ClientString {clientStringId} (row {row1})");
    }

    // ---- Shared world & drop helpers ---------------------------------------------------------------------------------

    public static byte AreaLevel(Player player) =>
        (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.PlayedLevel(player.Layout.Id, player.Seed), 1, 100);

    public static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    public static List<Player> Members(Player player) => [.. player.Instance.PlayersExcept(player.Id).Prepend(player)
        .Where(c => Current(c) && ReferenceEquals(c.Instance, player.Instance)).Distinct()];

    public static async Task Broadcast(List<Player> members, byte[] message, string? log)
    {
        for (int i = 0; i < members.Count; i++)
            try { await Send(members[i], message.ToArray(), i == 0 ? log : null); }
            catch (Exception e) { Console.WriteLine($"[breach] a line to {members[i].Character} failed: {e.Message}"); }
    }

    public static Task DropGroundItem(Player player, (int X, int Y) near, Item item, string log) =>
        DropGroundItem(player, near, item, log, resolved: false);

    public static async Task DropGroundItem(Player player, (int X, int Y) near, Item item, string log, bool resolved)
    {
        var at = resolved ? near : player.Layout.Near(near);
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = player.Instance.Ground.Add(ground, player);
        if (id == 0) return;
        await SendGroundItem(player, id, ground, log, justDropped: true);
    }

    // Original public signature kept for already compiled callers; visual transforms use the separate method below so
    // overload resolution for the original optional-parameter call cannot become ambiguous.
    public static QuestObject? BuildObject(string type, int x, int y, float rotation = 0, string? model = null,
        bool opened = false, bool blocked = false, byte transitionState = 1,
        params (string Name, int Value)[] states) =>
        BuildObjectTransformed(type, x, y, rotation, model, opened, blocked, transitionState, scale: 1, height: null,
            flipped: false, states: states);

    public static QuestObject? BuildObjectTransformed(string type, int x, int y, float rotation, string? model,
        bool opened, bool blocked, byte transitionState,
        float scale, float? height, bool flipped,
        params (string Name, int Value)[] states)
    {
        if (Spec(type) is not { } spec) return null;
        var sm = spec.States;
        if (sm is not null)
            foreach (var (name, value) in states)
                if (sm.IndexOf(name) >= 0) sm = sm.Set(name, value);
        float safeRotation = float.IsFinite(rotation) ? rotation : 0f;
        float safeScale = float.IsFinite(scale) && scale > 0f ? Math.Clamp(scale, 0.01f, 1000f) : 1f;
        float? safeHeight = height is float z && float.IsFinite(z) ? z : null;
        return new QuestObject(x, y, spec.Components, safeRotation,
            Height: safeHeight, Model: model,
            TransitionState: transitionState, Opened: opened, Blocked: blocked)
        {
            StateMachine = sm,
            Scale = safeScale,
            Flipped = flipped,
        };
    }

    /// <summary>Shows a Breach chest opened in place via S→C 0x01bd (<see cref="ChestAnimations.Open"/>) and its
    /// StateMachine's <c>open</c> state: no entity removal/recreation flash, plays the native open animation, and
    /// drops the nameplate.</summary>
    public static async Task<uint> ShowChestOpened(Player player, uint oldId, int x, int y, float rotation, string model)
    {
        await SetObjectStates(player, oldId, ChestBaseType, ("open", 1));
        await global::Game.SendToAreaMembers(Members(player), member => ChestAnimations.Open(member, oldId, openerId: player.Id));
        return oldId;
    }

    // Original public signature kept for already compiled callers; visual transforms use the separate method below.
    public static Task<bool> CreateWorldObject(Player player, uint id, string type, int x, int y,
        float rotation = 0, string? model = null, bool opened = false, bool blocked = false,
        byte transitionState = 1, string? log = null,
        params (string Name, int Value)[] states) =>
        CreateWorldObjectTransformed(player, id, type, x, y, rotation, model, opened, blocked, transitionState, log,
            scale: 1, height: null, flipped: false, states: states);

    public static async Task<bool> CreateWorldObjectTransformed(Player player, uint id, string type, int x, int y,
        float rotation = 0, string? model = null, bool opened = false, bool blocked = false,
        byte transitionState = 1, string? log = null, float scale = 1, float? height = null, bool flipped = false,
        params (string Name, int Value)[] states)
    {
        if (Spec(type) is not { } spec) return false;
        // Chests must be sent with a concrete Chests.dat Id (BreachBoxChest01..04), not the abstract parent BrequelChestBase.
        string wireType = spec.Type;
        string? wireModel = model;
        if (spec.Type == ChestBaseType)
        {
            wireType = model is { Length: > 3 } && model.EndsWith(".ao", StringComparison.OrdinalIgnoreCase)
                ? model[..^3]
                : "Metadata/Chests/Breach/BreachBoxChest01";
            wireModel = null;
        }
        if (BuildObjectTransformed(type, x, y, rotation, wireModel, opened, blocked, transitionState, scale, height, flipped, states) is not { } obj) return false;
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(wireType), obj.Blob());
        await SendWorldCreate(player, id, () => blob, log ?? $"0x02bb Breach {wireType} 0x{id:x} at ({x}, {y})",
            wake: true, awaitBirth: false);
        if (blocked && spec.Size > 0)
            player.SetObjectBlocker(id, x, y, spec.Size, false,
                collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(wireType));
        return true;
    }

    public static Task SetObjectStates(Player runner, uint id, string type, params (string Name, int Value)[] states) =>
        SetObjectStates(runner.Instance, runner.Area, Members(runner), id, type, states);

    internal static async Task SetObjectStates(
        InstanceState instance, GameArea area, IReadOnlyList<Player> members,
        uint id, string type, params (string Name, int Value)[] states)
    {
        if (Spec(type) is not { StateMachineIndex: >= 0, States: { } sm } spec) return;
        foreach (var (name, value) in states)
            if (sm.IndexOf(name) >= 0) sm = sm.Set(name, value);
        var bytes = InstanceEntities.StateMachineUpdate(id, (byte)spec.StateMachineIndex, sm);
        var live = members
            .Where(m => Current(m) && ReferenceEquals(m.Instance, instance) && ReferenceEquals(m.Area, area))
            .ToList();
        await global::Game.SendToAreaMembers(live, member => SendWorldRecord(member, id, bytes.ToArray(), null));
    }

    public static async Task SetObjectBlocked(Player runner, uint id, string type, bool blocked, (int X, int Y)? at = null)
    {
        if (Spec(type) is not { TriggerableBlockageIndex: >= 0 } spec) return;
        // S->C 0x1c6: TriggerableBlockage has no 0x2bc reader (its slot 20 is ret, InstanceEntities.BlockageUpdate).
        var members = Members(runner);
        var bytes = InstanceEntities.BlockageUpdate(id, blocked);
        await global::Game.SendToAreaMembers(members, member => SendWorldRecord(member, id, bytes.ToArray(), null));
        if (blocked)
        {
            if (at is { } pos && spec.Size > 0)
                foreach (var m in members) m.SetObjectBlocker(id, pos.X, pos.Y, spec.Size, false,
                    collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(spec.Type));
        }
        else
        {
            foreach (var m in members) m.RemoveBlocker(id);
        }
    }

    public static async Task SetObjectTransition(Player runner, uint id, string type, byte state)
    {
        if (id == 0 || Spec(type) is not { TransitionableIndex: >= 0 } spec) return;
        var bytes = InstanceEntities.TransitionableUpdate(id, (byte)spec.TransitionableIndex, state);
        string log = $"0x02bc {type.Split('/')[^1]} 0x{id:x} Transitionable={state}";
        await global::Game.SendToAreaMembers(Members(runner), member => SendWorldRecord(member, id, bytes.ToArray(), log));
    }

    public static async Task CallObjectFunction(Player runner, uint id, string type, string function, params FunctionArg[] args)
    {
        if (id == 0 || Spec(type) is not { HasFunctions: true }) return;
        var bytes = InstanceEntities.CallFunction(id, function, args);
        string log = $"0x0285 {type.Split('/')[^1]} 0x{id:x} {function}";
        await global::Game.SendToAreaMembers(Members(runner), member => SendWorldRecord(member, id, bytes.ToArray(), log));
    }

    public static async Task CallMonsterFunction(Player runner, uint id, string function, params FunctionArg[] args)
    {
        if (id == 0 || !runner.Area.Monsters.TryGetValue(id, out var monster) || monster.Variety is not { } variety) return;
        if (!variety.ComponentsOrBase.Contains("Functions")) return;
        var bytes = InstanceEntities.CallFunction(id, function, args);
        string log = $"0x0285 {variety.Id.Split('/')[^1]} 0x{id:x} {function}";
        var live = Members(runner).Where(member => member.Area.Monsters.TryGetValue(id, out var m) && !m.Asleep);
        await global::Game.SendToAreaMembers(live, member => SendWorldRecord(member, id, bytes.ToArray(), log));
    }

    public static async Task CallNpcFunction(Player player, uint npcId, string function, params FunctionArg[] args)
    {
        if (npcId == 0 || player.Closed || player.LeavingArea) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await SendWorldRecord(player, npcId, InstanceEntities.CallFunction(npcId, function, args),
                $"0x0285 npc 0x{npcId:x} {function}");
        }
        finally { Program.ViewOf.Value = previous; }
    }

    public static Task SetMonsterStates(Player runner, uint id, params (string Name, int Value)[] changes) =>
        SetMonsterStates(runner.Instance, runner.Area, id, changes);

    internal static async Task SetMonsterStates(
        InstanceState instance, GameArea area, uint id, params (string Name, int Value)[] changes)
    {
        if (!area.Monsters.TryGetValue(id, out var monster)
            || monster.States is not { } current || monster.Variety is not { } variety) return;
        foreach (var (name, value) in changes)
            if (current.IndexOf(name) >= 0) current = current.Set(name, value);
        var states = monster.States = current;
        if (instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
        int comp = variety.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (comp < 0) return;
        var update = InstanceEntities.StateMachineUpdate(id, (byte)comp, states);
        var live = instance.PlayersExcept(0)
            .Where(m => Current(m) && ReferenceEquals(m.Instance, instance) && ReferenceEquals(m.Area, area)
                && m.Area.Monsters.TryGetValue(id, out var cur) && !cur.Asleep)
            .ToList();
        await global::Game.SendToAreaMembers(live, member => SendWorldRecord(member, id, update.ToArray(), null));
    }

    static readonly LootConstant WombgiftFortress = new("breach.wombgift.base_chance.fortress", 0.35),
        WombgiftLarge = new("breach.wombgift.base_chance.large", 0.40), WombgiftSmall = new("breach.wombgift.base_chance.small", 0.14),
        WombgiftMax = new("breach.wombgift.max_chance", 0.95);

    /// <summary>Commits Hiveblood and ground loot for a Breach Clasped Hand / Grasping Coffer (<c>BrequelChestBase</c>)
    /// synchronously into the instance so deferred wire presentation cannot lose rewards.
    /// <paramref name="isFortress"/> keeps its original public parameter name for named-argument compatibility and marks
    /// the Fortress-style large reward chest (Grasping Coffer in the Breachlord tower/Fortress or a Fortress war chest).</summary>
    public static Task<List<(uint Id, WorldItemObject Ground, string Log)>> PlaceBreachChestRewards(Player player, (int X, int Y) cell, int level,
        BreachAtlas atlas, Random rng, int brokenSpawners = 0, bool isLarge = false, bool isFortress = false) =>
        PlaceBreachChestRewards(player, cell, level, atlas, rng, brokenSpawners, isLarge, isFortress, holdWombgift: null);

    /// <summary>As the overload without <paramref name="holdWombgift"/>; the callback returns true to keep a rolled
    /// Wombgift for the encounter's end instead of dropping it with the chest's other loot.</summary>
    public static async Task<List<(uint Id, WorldItemObject Ground, string Log)>> PlaceBreachChestRewards(Player player, (int X, int Y) cell, int level,
        BreachAtlas atlas, Random rng, int brokenSpawners, bool isLarge, bool isFortress, Func<Item, bool>? holdWombgift)
    {
        // Hiveblood reward (boosted if map_breach_hive_chests_grant_hiveblood_instead_of_gold or large/fortress chest)
        int baseBlood = isFortress ? rng.Next(45, 85) : isLarge ? rng.Next(35, 65) : rng.Next(15, 30);
        if (atlas.HiveChestsGrantHivebloodInsteadOfGold) baseBlood = (int)Math.Round(baseBlood * 1.65);
        await GiveHiveblood(player, atlas.ScaleHiveblood(player, baseBlood, brokenSpawners));

        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>();
        // Wombgift roll
        double baseGiftChance = isFortress ? WombgiftFortress.Value : isLarge ? WombgiftLarge.Value : WombgiftSmall.Value;
        double giftChance = Math.Min(WombgiftMax.Value, baseGiftChance * atlas.WombgiftChanceFactor(brokenSpawners, fortressChest: isFortress));
        if (rng.NextDouble() < giftChance)
        {
            string? giftId = atlas.RollWombgiftBaseId(player, level, rng);
            if (giftId is not null && MakeWombgift(player, giftId, level, rng) is { } gift && holdWombgift?.Invoke(gift) != true)
            {
                var at = player.Layout.Near(cell);
                var ground = new WorldItemObject(at.X, at.Y, gift);
                placed.Add((player.Instance.Ground.Add(ground, player), ground, "Breach chest Wombgift"));
            }
        }

        // Standard container items (respecting Ruthless scarcity; do not leak monster-only BrequelMonsterRarityPct into chests).
        // A chest takes the area's item quantity and rarity and the party bonus, never the player's own (poewiki Chest).
        var rules = LeagueFor(player).Rules;
        var scale = ContainerLoot.Of(player, areaLevel: level, at: cell);
        // Estimated chance until the original Breach-specific rate is known.
        if (isFortress && rng.NextDouble() < BreachGenesisTree.FoulbornBaseChance
            && BreachGenesisTree.FoulbornBreachUnique(player, level, rng) is { } special)
        {
            var at = player.Layout.Near(cell);
            var ground = new WorldItemObject(at.X, at.Y, special);
            placed.Add((player.Instance.Ground.Add(ground, player), ground, "Grasping Coffer Foulborn Breach unique"));
        }

        int rawWant = isFortress || isLarge ? rng.Next(4, 7) : rng.Next(2, 4);
        double quantity = rawWant * scale.Quantity()
            * Math.Max(LootConstants.Get("breach.chest.item_drop_multiplier_floor", 0.2), rules.ItemDropMultiplier);
        // At most ItemDrops.Container's limit, which throws above 2000. A whole quantity draws nothing.
        double fraction = quantity - Math.Floor(quantity);
        int want = Math.Clamp((int)Math.Floor(quantity) + (fraction > 0 && rng.NextDouble() < fraction ? 1 : 0), 1, 2000);
        var items = new List<ItemDrops.Drop>(DropsFor(player).Container(level, want, scale.IncreasedRarity(), rng, null, null,
            out int regular, rules.EquipmentRarityMultiplier, scale.UniqueChanceRatio));
        scale.KeepSoloRate(items, rng, DropsFor(player), level, null, scaledCount: regular);
        int idx = 0;
        foreach (var drop in items)
        {
            double angle = idx * 2.399963229728653, radius = 5 + Math.Sqrt(idx) * 2;
            var near = ((int)Math.Round(cell.X + Math.Cos(angle) * radius), (int)Math.Round(cell.Y + Math.Sin(angle) * radius));
            var at = player.Layout.Near(near);
            // A Grasping Coffer can give a Foulborn unique directly (poewiki "Foulborn unique item"), in a Mirage also the
            // Afarud and Restored Maraketh ones.
            var item = isFortress && drop.Item.Rarity == ItemRarity.Unique && rng.NextDouble() < BreachGenesisTree.FoulbornBaseChance
                && BreachGenesisTree.FoulbornCopy(player, drop.Item, 1, rng, atlas.FaridunSpecialModifiers) is { } foulborn ? foulborn : drop.Item;
            var ground = new WorldItemObject(at.X, at.Y, item);
            placed.Add((player.Instance.Ground.Add(ground, player), ground, "Breach chest drop"));
            idx++;
        }
        return placed;
    }

    public static async Task PresentBreachChestRewards(Player viewer, IReadOnlyList<(uint Id, WorldItemObject Ground, string Log)> placed)
    {
        foreach (var (id, ground, log) in placed)
            await SendGroundItem(viewer, id, ground, log, justDropped: true);
    }

    /// <summary>Drops loot from a Breach Clasped Hand / Grasping Coffer (<c>BrequelChestBase</c>).
    /// <paramref name="isFortress"/> keeps its original name for named-argument compatibility.</summary>
    public static async Task DropBreachChestRewards(Player player, (int X, int Y) cell, int level,
        BreachAtlas atlas, Random rng, int brokenSpawners = 0, bool isLarge = false, bool isFortress = false)
    {
        var placed = await PlaceBreachChestRewards(player, cell, level, atlas, rng, brokenSpawners, isLarge, isFortress);
        await PresentBreachChestRewards(player, placed);
    }
}
