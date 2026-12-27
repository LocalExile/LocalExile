using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Zana &amp; Eagon Memory Tears storyline (<c>ThreadsOfTheOriginator</c> Part A, states 20–71), Originator Memory Line
/// chains (<c>S→C 0x01a3</c> section <c>0x08</c> BE, <c>0x7b 0x42</c>, <c>C→S 0x0297</c>), the three Incarnation pinnacle
/// fights, <c>EndgameMemoryTearBenevolenceQuest</c> ("Colourful Roses"), the <c>MapWorldsMemoryTear</c> finale, and
/// Originator-influenced maps (<c>MapZanaInfluenced</c>).
/// </summary>
public static partial class MemoryTears
{
    /// <summary>S→C 0x007b kind 0x42: Eagon's Memory Lines Map Device UI (inventory mode 0x5e, MemoryLineMaps1).</summary>
    public const byte MemoryLinesMapDeviceUi = 0x42;

    /// <summary>Sentinel <see cref="MapOpening.Target"/> value set by <c>PortalsFeature.ActivateMemoryLine</c> (C→S 0x0297).</summary>
    public const ushort MemoryLineActivateTarget = 0xFFFF;

    public const string BeginMemoryLineObjectPath = "Metadata/Terrain/EndGame/MapAtlasMemory/Objects/BeginMemoryLineObject";
    public const string MemoryTearTelepadPath = "Metadata/MiscellaneousObjects/Memories_of_Zana/MemoryTearTelepad";
    // Collectable1 is the red rose: its debuff (BuffDefinitions 2555 benevolenceboss_collectable1_debuff, "Fragment of
    // Past Trauma") shows the MemoryOfBenevolenceRed icon; Collectable2's (2556, "Fragment of Renewed Pain") the blue one.
    public const string CollectableRedRosePath = "Metadata/Monsters/AtlasMemories/BenevolenceBoss/Arena/Collectable1";
    public const string CollectableBlueRosePath = "Metadata/Monsters/AtlasMemories/BenevolenceBoss/Arena/Collectable2";
    /// <summary>The held rose's debuff (BuffDefinitions 2555/2556: base_movement_velocity_+%, base_damage_taken_+%):
    /// the red one quickens its bearer, the blue one slows it, both make it take more damage (poewiki: 30% each).</summary>
    const ushort RedRoseDebuff = 2555, BlueRoseDebuff = 2556;
    const int RoseMovePercent = 30, RoseDamageTakenPercent = 30;
    static readonly object RoseDebuffOwner = new();
    /// <summary>Who carries a rose's debuff now: a module unload takes it off them (the area's stat buffs are the
    /// framework's and outlive this module's owner object).</summary>
    static readonly ConcurrentDictionary<Player, byte> RoseDebuffed = new();
    /// <summary>One rose step at a time per instance: a step awaits its sends, and two players' steps interleaved over
    /// the instance's shared rose state.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<InstanceState, SemaphoreSlim> RoseGates = new();
    static SemaphoreSlim RoseGate(InstanceState instance) => RoseGates.GetValue(instance, _ => new SemaphoreSlim(1, 1));
    public const string EagonWildPath = "Metadata/NPC/Epilogue/EagonWild";
    public const string EagonFragmentedMemoryPath = "Metadata/NPC/Epilogue/EagonFragmentedMemory";
    public const string ZanaFragmentedMemoryPath = "Metadata/NPC/Epilogue/ZanaFragmentedMemory";

    public const string CourtyardOfWastingArea = "MapWorldsCourtyardOfWasting";
    public const string ChambersOfImpurityArea = "MapWorldsChambersOfImpurity";
    public const string TheatreOfLiesArea = "MapWorldsTheatreOfLies";
    public const string MomentOfLonelinessArea = "MapWorldsMemoryBoss2";
    public const string MomentOfTraumaArea = "MapWorldsMemoryBoss1";
    public const string MomentOfReverenceArea = "MapWorldsMemoryBoss3";
    public const string MemoryTearArea = "MapWorldsMemoryTear";

    public const string NeglectedFlameVariety = "Metadata/Monsters/AtlasMemory/FragmentOfIgnorance/FragmentOfIgnorance__";
    public const string CardinalOfFearVariety = "Metadata/Monsters/AtlasMemory/FragmentOfAnger";
    public const string DeceitfulGodVariety = "Metadata/Monsters/AtlasMemory/FragmentOfBenevolence";
    public const string IncarnationOfNeglectVariety = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss";
    public const string IncarnationOfNeglectUberVariety = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER";
    public const string IncarnationOfFearVariety = "Metadata/Monsters/AtlasMemory/AngerBoss";
    public const string IncarnationOfFearUberVariety = "Metadata/Monsters/AtlasMemory/AngerBossUBER";
    public const string IncarnationOfDreadVariety = "Metadata/Monsters/AtlasMemory/BenevolenceBoss";
    public const string IncarnationOfDreadUberVariety = "Metadata/Monsters/AtlasMemory/BenevolenceBossUBER";

    // LeagueQuestFlags for ThreadsOfTheOriginator Part A
    public const int LqfEagonWildSpotted = 1480;
    public const int LqfMemoryTearUsed = 1481;
    public const int LqfEagonCoordinatesGiven = 1492;
    public const int LqfEagonHideoutUnlocked = 1493;
    public const int LqfEagonMemoryQuestStartSeen = 1494;

    public const int LqfMemoryLineZana1 = 1474;
    public const int LqfMemoryLineZana2 = 1475;
    public const int LqfMemoryLineZana3 = 1476;
    public const int LqfMemoryLineZana1Quest = 1477;
    public const int LqfMemoryLineZana2Quest = 1478;
    public const int LqfMemoryLineZana3Quest = 1479;
    public const int LqfMemoryLineZana1QuestRepeat = 1558;
    public const int LqfMemoryLineZana2QuestRepeat = 1559;
    public const int LqfMemoryLineZana3QuestRepeat = 1560;
    public const int LqfCourtyardReady = 1568;
    public const int LqfTheatreReady = 1569;
    public const int LqfChambersReady = 1570;

    public const int LqfFirstMinibossDefeated = 1483;
    public const int LqfSecondMinibossDefeated = 1487;
    public const int LqfThirdMinibossDefeated = 1491;
    public const int LqfMemorySiphoned1 = 1565;
    public const int LqfMemorySiphoned2 = 1566;
    public const int LqfMemorySiphoned3 = 1567;

    public const int LqfNeglectDefeated = MapInfluence.LqfNeglectDefeated;
    public const int LqfFearDefeated = MapInfluence.LqfFearDefeated;
    public const int LqfDreadDefeated = MapInfluence.LqfDreadDefeated;
    public const int LqfOriginatorVoidstoneUnlocked = 709;
    public const int LqfAtlasDestructionHasBegun = 1564;
    public const int LqfDestroyingAtlas1 = 1547;
    public const int LqfDestroyingAtlas2 = 1548;

    // QuestFlags for Colourful Roses (Quest 205)
    public const string QfMemoryBossCollectBothRoses = "MemoryBossCollectBothRoses"; // 3319
    public const string QfBlueRoseHeld = "BlueRoseHeld";                             // 3320
    public const string QfRedRoseHeld = "RedRoseHeld";                               // 3321
    public const string QfBlueRoseReturned = "BlueRoseReturned";                     // 3318
    public const string QfRedRoseReturned = "RedRoseReturned";                       // 3322

    // QuestFlags for ThreadsOfTheOriginator Part A encounters
    public const string QfIsMapOwner = "IsMapOwner";
    public const string QfFirstMemoryBossSeen = "FirstMemoryBossSeen";
    public const string QfSecondMemoryBossSeen = "SecondMemoryBossSeen";
    public const string QfThirdMemoryBossSeen = "ThirdMemoryBossSeen";
    public const string QfNeglectMapPortalsActive = "NeglectMapPortalsActive";
    public const string QfEnteredFirstPinnacleBossArea = "EnteredFirstPinnacleBossArea";
    public const string QfFirstMemoryBossPinnacleSeen = "FirstMemoryBossPinnacleSeen";
    public const string QfWitnessZana1 = "WitnessZana1";
    public const string QfAngerMapPortalsActive = "AngerMapPortalsActive";
    public const string QfEnteredSecondPinnacleBossArea = "EnteredSecondPinnacleBossArea";
    public const string QfSecondMemoryBossPinnacleSeen = "SecondMemoryBossPinnacleSeen";
    public const string QfWitnessZana2 = "WitnessZana2";
    public const string QfBenevolenceMapPortalsActive = "BenevolenceMapPortalsActive";
    public const string QfEnteredThirdPinnacleBossArea = "EnteredThirdPinnacleBossArea";
    public const string QfThirdMemoryBossPinnacleSeen = "ThirdMemoryBossPinnacleSeen";
    public const string QfMemoryTearMapPortalsActive = "MemoryTearMapPortalsActive";
    public const string QfMapWorldsMemoryTearEntered = "MapWorldsMemoryTearEntered";
    public const string QfWitnessZana3 = "WitnessZana3";
    public const string QfWitnessZana3_2 = "WitnessZana3_2";

    const string MemoryLinesKey = "atlas.memoryLines";
    const string NextLineIdKey = "atlas.memoryLineNextId";

    public sealed record MemoryLineTypeInfo(
        int Row, string Id, ushort Hash16, int Lqf, string Suffix,
        int MinSteps, int MaxSteps, int FinalAtlasNodeRow, string FinalAreaId, int Tier,
        int? CurrencyItemRow, IReadOnlyList<(uint StatWireKey, int Value)> Stats);

    public sealed record SavedMemoryLine(
        uint LineId, ushort StartNodeHash16, string TypeId, ushort TypeHash16,
        byte CurrentStepIndex, byte TotalSteps, List<string> StepNodeIds, string FinalAreaId, int Tier)
    {
        public List<MemoryAltarReward>? AltarRewards { get; init; }
    }

    public sealed record AreaInfo(string Id, ushort Hash16, string Name, int Level);

    static readonly Dictionary<int, AtlasProgress.Node[]> Neighbours = [];
    static Dictionary<string, MemoryLineTypeInfo> _typesById = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<int, MemoryLineTypeInfo> _typesByCurrencyRow = [];
    static Dictionary<(int Type, int Step), int> _densityByTypeAndStep = [];
    static Dictionary<string, AreaInfo> _areasById = new(StringComparer.OrdinalIgnoreCase);

    static readonly string[] MemoryEncounterAreas =
    [
        CourtyardOfWastingArea, ChambersOfImpurityArea, TheatreOfLiesArea,
        MomentOfLonelinessArea, MomentOfTraumaArea, MomentOfReverenceArea, MemoryTearArea,
    ];

    static readonly string[] FlagMapOwner = [QfIsMapOwner];
    static readonly string[] FlagNone = [];

    // Per-instance tear object tracking (objectId -> tear state)
    sealed class TearInstanceState
    {
        public uint TearObjectId;
        public int TearX, TearY;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool TearUsed;
        public int Stage; // 1, 2, 3, or 4 (repeatable)
    }

    // The tear belongs to the area. SpawnNpc gives each player a private speaker and dialogue.
    enum WildPhase { Idle, Intro, Siphoning, Coordinates, Dismissed }
    sealed class WildEagon(uint id, byte component, TearInstanceState tear, int x, int y)
    {
        public readonly uint Id = id;
        public readonly byte Component = component;
        public readonly TearInstanceState Tear = tear;
        public readonly (int X, int Y) Cell = (x, y);
        public WildPhase Phase;
    }
    static readonly Store<Player, WildEagon> Speakers = new();

    // Per-instance Colourful Roses state inside MapWorldsMemoryBoss3
    public sealed class ColourfulRosesState
    {
        /// <summary>The spot the last rose grew on (RoseSpot): the next one takes another.</summary>
        public (int X, int Y) LastSpot;
        public uint BlueRoseId;
        public int BlueX, BlueY;
        public bool BlueCollected;
        public bool BlueReturned;
        public uint RedRoseId;
        public int RedX, RedY;
        public bool RedCollected;
        public bool RedReturned;
        public bool Initialized;
        /// <summary>The Incarnation's portal phase these roses belong to (1 on): each phase brings a new pair.</summary>
        public int Phase;
        /// <summary>When the delayed rose is due (area time; runtime only: a reload asks again).</summary>
        public double BlueGrowAt, RedGrowAt;
    }

    /// <summary>The instance states the Incarnation of Dread's fight (Game module) and the roses share: set when its
    /// portal phase <paramref name="phase"/> begins, and when both of that phase's roses have been brought to it (which
    /// knocks it down and ends the phase; live 3.30 recording: "Collect the Roses" at each phase's start, the quest gone
    /// and the boss's knockdown line as the second rose is returned).</summary>
    public static string DreadRosePhase(int phase) => Quests.InstanceFlag($"IncarnationOfDread-Roses-{phase}");
    public static string DreadRosesReturned(int phase) => Quests.InstanceFlag($"IncarnationOfDread-RosesReturned-{phase}");
    /// <summary>Set by the fight when portal phase <paramref name="phase"/> ends without both roses (aborted, or its time
    /// ran out): the phase's roses, flags and debuffs go.</summary>
    public static string DreadRosesEnded(int phase) => Quests.InstanceFlag($"IncarnationOfDread-RosesEnded-{phase}");

    /// <summary>The uber Incarnation's ContentState entries (its fight, Game module, writes them: the same strings): a
    /// phase whose roses its lesser Incarnations carry (none grows on its own), where each fell ("x,y": its rose grows
    /// there), the random rose it asks for outside the phases ("n,blue|red"), and the burst this side names when a
    /// player holds two roses at once ("n,x,y").</summary>
    public static string DreadUberRoses(int phase) => $"IncarnationOfDread-UberRoses-{phase}";
    public static string DreadRoseDrop(int phase, bool blue) => $"IncarnationOfDread-RoseDrop-{phase}-{(blue ? "blue" : "red")}";
    public const string DreadStrayRoseKey = "IncarnationOfDread-StrayRose", DreadRoseBurstKey = "IncarnationOfDread-RoseBurst";

    /// <summary>The uber's random rose: the one asked for (its number), its object and spot, its colour, who holds it,
    /// when it wilts untouched, and whose debuff is still to be cleared after it went.</summary>
    sealed class StrayRoseState
    {
        public string Asked = "";
        public uint Id;
        public int X, Y;
        public bool Blue;
        public uint HeldBy, ClearFor;
        public double WiltAt;
        public int Bursts;
    }
    static readonly Store<InstanceState, StrayRoseState> StrayRoses = new();
    /// <summary>How long a random rose lies untouched before it wilts (chosen).</summary>
    const double StrayRoseLife = 25;

    // Per-instance MemoryTear finale state
    sealed class FinaleInstanceState
    {
        public uint EagonId;
        public uint ZanaId;
        public bool Completed;
    }

    static readonly Store<InstanceState, TearInstanceState> TearInstances = new();
    static readonly Store<InstanceState, ColourfulRosesState> RoseInstances = new();
    const string TearStateKey = "MemoryTears.TearState", TearDropKey = "MemoryTears.TearDrop";

    // Persisted in ContentState so a module reload/save does not forget that the tear was already used or where its
    // object stands (otherwise a second tear object and a duplicate repeatable Memory Thread can be created).
    static TearInstanceState? TearOf(InstanceState instance)
    {
        if (TearInstances.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(TearStateKey, out var saved)) return null;
        var parts = saved.Split(',');
        if (parts.Length != 5 || !uint.TryParse(parts[0], out uint objectId) || !int.TryParse(parts[1], out int x)
            || !int.TryParse(parts[2], out int y) || !int.TryParse(parts[3], out int used) || !int.TryParse(parts[4], out int stage))
            return null;
        var state = TearInstances.GetOrCreateValue(instance);
        state.TearObjectId = objectId;
        state.TearX = x;
        state.TearY = y;
        state.TearUsed = used != 0;
        state.Stage = stage;
        return state;
    }

    static void SaveTear(InstanceState instance, TearInstanceState state) =>
        instance.ContentState[TearStateKey] = string.Join(',', state.TearObjectId, state.TearX, state.TearY,
            state.TearUsed ? "1" : "0", state.Stage);

    /// <summary>The roses' state is kept on the instance too (ContentState, the framework's), which a module reload does
    /// not reset: with only the module's store, a reload in the middle of a phase grew that phase's roses again beside
    /// the ones already in the hall, four roses at once (live 2026-12-05, 14:55). Every rose ever grown in the instance is
    /// listed there as well, so a phase that starts afresh clears whatever an earlier one left.</summary>
    const string RoseStateKey = "MemoryTears.DreadRoses", RoseObjectsKey = "MemoryTears.DreadRoseObjects";

    static ColourfulRosesState? Roses(InstanceState instance)
    {
        if (RoseInstances.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(RoseStateKey, out var saved)) return null;
        var v = saved.Split(',');
        if (v.Length != 12) return null;
        var state = RoseInstances.GetOrCreateValue(instance);
        state.Phase = int.Parse(v[0]);
        state.BlueRoseId = uint.Parse(v[1]); state.BlueX = int.Parse(v[2]); state.BlueY = int.Parse(v[3]);
        state.BlueCollected = v[4] == "1"; state.BlueReturned = v[5] == "1";
        state.RedRoseId = uint.Parse(v[6]); state.RedX = int.Parse(v[7]); state.RedY = int.Parse(v[8]);
        state.RedCollected = v[9] == "1"; state.RedReturned = v[10] == "1";
        state.Initialized = v[11] == "1";
        return state;
    }

    static void SaveRoses(Player player, ColourfulRosesState s)
    {
        if (player.Instance is { } instance) SaveRoses(instance, s);
    }

    static void SaveRoses(InstanceState instance, ColourfulRosesState s)
    {
        static string B(bool b) => b ? "1" : "0";
        instance.ContentState[RoseStateKey] = string.Join(',', s.Phase, s.BlueRoseId, s.BlueX, s.BlueY, B(s.BlueCollected),
            B(s.BlueReturned), s.RedRoseId, s.RedX, s.RedY, B(s.RedCollected), B(s.RedReturned), B(s.Initialized));
    }

    static void ListRoseObject(Player player, uint id)
    {
        if (id == 0 || player.Instance is not { } instance) return;
        instance.ContentState.AddOrUpdate(RoseObjectsKey, $"{id}", (_, list) => $"{list},{id}");
    }

    /// <summary>Every rose the instance grew is taken out of the world (a new phase's start).</summary>
    static async Task ClearRoseObjects(Player player)
    {
        if (player.Instance is not { } instance || !instance.ContentState.TryRemove(RoseObjectsKey, out var list)) return;
        foreach (var part in list.Split(','))
            if (uint.TryParse(part, out var id) && id != 0)
                await global::Game.SendWorldRemoval(player, id, $"0x02bd Rose 0x{id:x} cleared");
    }
    static readonly Store<InstanceState, FinaleInstanceState> FinaleInstances = new();

    public static void LoadData()
    {
        var areas = new Dictionary<string, AreaInfo>(StringComparer.OrdinalIgnoreCase);
        var areaByRow = new Dictionary<int, AreaInfo>();
        if (ClientTables.Has("WorldAreas"))
        {
            int idx = 0;
            foreach (var row in ClientTables.Table("WorldAreas"))
            {
                string id = row.Text("Id") ?? "";
                if (id.Length > 0 && row.IntOrNull("HASH16") is int hash)
                {
                    var info = new AreaInfo(id, (ushort)hash, row.Text("Name") ?? id, row.IntOrNull("AreaLevel") ?? 80);
                    areas[id] = info;
                    areaByRow[idx] = info;
                }
                idx++;
            }
        }
        _areasById = areas;

        var atlasNodeAreas = new Dictionary<int, string>();
        Neighbours.Clear();
        if (ClientTables.Has("AtlasNode"))
        {
            int idx = 0;
            // 0x141f7d860 samples Connections in row order, filtering on +0xe9 (__col28) and +0x7e (Region).
            var maps = AtlasProgress.Maps.Where(n => n.IsWitnessable).ToDictionary(n => n.Row);
            foreach (var row in ClientTables.Table("AtlasNode"))
            {
                if (maps.TryGetValue(idx, out var start))
                    Neighbours[idx] = [.. row.Ints("Connections").Select(maps.GetValueOrDefault)
                        .OfType<AtlasProgress.Node>().Where(n => n.Region == start.Region)];
                int areaRow = row.IntOrNull("Area1") ?? row.IntOrNull("Area2") ?? -1;
                if (areaRow >= 0 && areaByRow.TryGetValue(areaRow, out var info))
                    atlasNodeAreas[idx] = info.Id;
                idx++;
            }
        }

        var byId = new Dictionary<string, MemoryLineTypeInfo>(StringComparer.OrdinalIgnoreCase);
        var byCurrency = new Dictionary<int, MemoryLineTypeInfo>();
        if (ClientTables.Has("MemoryLineType"))
        {
            foreach (var row in ClientTables.Table("MemoryLineType"))
            {
                string id = row.Text("Id") ?? "";
                ushort hash = (ushort)(row.IntOrNull("HASH16") ?? 0);
                int lqf = row.IntOrNull("__col5") ?? 0;
                string suffix = row.Text("Suffix") ?? "";
                int minSteps = Math.Clamp(row.IntOrNull("__col7") ?? 4, 3, byte.MaxValue);
                int maxSteps = Math.Clamp(row.IntOrNull("__col8") ?? minSteps, minSteps, byte.MaxValue);
                int finalNodeRow = row.IntOrNull("FinalAtlasNode") ?? -1;
                if (!atlasNodeAreas.TryGetValue(finalNodeRow, out string? finalArea)) continue;
                int tier = row.IntOrNull("Tier") ?? 16;
                int? currencyRow = row.IntOrNull("CurrencyItem");
                int[] statRows = [.. row.Ints("Stats")];
                int[] statVals = [.. row.Ints("StatValues")];
                var stats = new List<(uint, int)>();
                for (int i = 0; i < Math.Min(statRows.Length, statVals.Length); i++)
                    if (statRows[i] >= 0) stats.Add(((uint)statRows[i] + 1, statVals[i]));
                var info = new MemoryLineTypeInfo(row.Index, id, hash, lqf, suffix, minSteps, maxSteps, finalNodeRow, finalArea, tier, currencyRow, stats);
                if (id.Length > 0) byId[id] = info;
                if (currencyRow is int cr) byCurrency[cr] = info;
            }
        }
        var densityByTypeAndStep = new Dictionary<(int Type, int Step), int>();
        if (ClientTables.Has("MemoryLineModifiers"))
        {
            foreach (var row in ClientTables.Table("MemoryLineModifiers"))
            {
                if (row.IntOrNull("MemoryLineType") is not int type || type < 0
                    || row.IntOrNull("__col1") is not int step || step < 0) continue;
                int[] statRows = [.. row.Ints("Stats")];
                int[] values = [.. row.Ints("StatValues")];
                for (int i = 0; i < Math.Min(statRows.Length, values.Length); i++)
                    if (statRows[i] == (int)Stat.MapZanaInfluenceDoodadDensity - 1)
                        densityByTypeAndStep[(type, step)] = values[i];
            }
        }
        _typesById = byId;
        _densityByTypeAndStep = densityByTypeAndStep;
        _typesByCurrencyRow = byCurrency;
        LoadMemoryAltarMods();
    }

    public static void Register(string owner)
    {
        ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(
            BeginMemoryLineObjectPath,
            ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "Animated", "MinimapIcon"],
            new StateMachineData([1, 1], 0, ["active", "targetable"]),
            ObjectSize: 3,
            Blocking: false,
            Model: "Metadata/Effects/Environment/Memories_of_Zana/Memory_tear.ao"));

        GameEvents.AreaQuestFlags.Add(owner, TransientAreaFlags);
        GameEvents.MapOpening.Add(owner, OnMapOpening);
        GameEvents.PlayerEntered.Add(owner, OnPlayerEntered);
        MemoryPetals.Register(owner);
        GameEvents.ObjectUse.Add(owner, OnObjectUse);
        GameEvents.MonsterKilled.Add(owner, kill => OnMonsterKilled(kill.Player, kill.Monster));
        GameEvents.Kill.Add(owner, kill =>
        {
            if (kill.PlayerKill) return;
            if (!IsTrackedMemoryMonster(kill.VarietyId)) return;
            var monster = global::Game.ModMonster(kill.Monster, kill.At);
            kill.Later(() => OnMonsterKilled(kill.Player, monster));
        });
        GameEvents.AreaTick.Add(owner, player =>
            player.Layout.Id is MomentOfReverenceArea or "MapWorldsMemoryBoss3_Uber"
                ? (p, _) => TickColourfulRoses(p)
                : null);
        GameEvents.AreaTick.Add(owner, player => MapDevice.ForInstance(player)?.ContentData?.ContainsKey("memory.tearStage") == true
            ? (p, _) => TickWildEagon(p) : null);
        GameEvents.PlayerLeaving.Add(owner, (player, _) =>
        {
            Speakers.Remove(player);
            return ReleaseRoses(player, leaving: true);
        });
        GameEvents.RulesetEvent.Add(owner, OnRulesetEvent);
        GameEvents.NpcOptionPicked.Add(owner, OnNpcOptionPicked);
        RegisterMemoryMap(owner);
    }

    static bool IsTrackedMemoryMonster(string varietyId) => varietyId is
        NeglectedFlameVariety or CardinalOfFearVariety or DeceitfulGodVariety
        or IncarnationOfNeglectVariety or IncarnationOfNeglectUberVariety
        or IncarnationOfFearVariety or IncarnationOfFearUberVariety
        or IncarnationOfDreadVariety or IncarnationOfDreadUberVariety;

    static IReadOnlyList<string> TransientAreaFlags(Player player)
    {
        if (MemoryEncounterAreas.Contains(player.Layout.Id, StringComparer.OrdinalIgnoreCase)
            || (MapDevice.ForInstance(player) is { } run
                && string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)))
            return FlagMapOwner;
        return FlagNone;
    }

    // ---- Saved Memory Lines (S→C 0x01a3 section 0x08) ------------------------------------------------------------------

    // The client reconstructs all nodes, including the last, from four zero-extended 32-bit words.
    // A dead end clears the whole line (0x141f7da70), then 0x14077f0d0 dereferences the cleared type.
    static List<string>? Walk(uint id, AtlasProgress.Node start, ushort typeHash, int steps)
    {
        var rng = new TinyMt(id, start.Hash16, typeHash, (uint)steps);
        var path = new List<string>(steps) { start.Id };
        var current = start;
        while (path.Count < steps)
        {
            AtlasProgress.Node? next = null;
            uint count = 0;
            foreach (var node in Neighbours[current.Row])
                if (!path.Contains(node.Id) && rng.Pick(++count) == 0)
                    next = node;
            if (next is null) return null;
            path.Add(next.Id);
            current = next;
        }
        // 0x1407c0f80 substitutes FinalAtlasNode at display time. The device opens FinalAreaId at that index.
        return path;
    }

    static SavedMemoryLine? BuildLine(ISavedData data, MemoryLineTypeInfo type, ushort? startHash,
        int steps, HashSet<uint> used, SavedMemoryLine? saved = null)
    {
        var start = startHash is ushort hash ? AtlasProgress.FindByHash16(hash) : null;
        if (start is not { IsWitnessable: true }) start = AtlasProgress.Maps.FirstOrDefault(n => n.IsWitnessable);
        if (start is null) return null;
        int total = Math.Clamp(steps, type.MinSteps, type.MaxSteps);
        byte current = saved is not null && saved.CurrentStepIndex < total ? saved.CurrentStepIndex : (byte)0;
        SavedMemoryLine? Try(uint id)
        {
            if (id == 0 || used.Contains(id) || Walk(id, start, type.Hash16, total) is not { } path) return null;
            return new(id, start.Hash16, type.Id, type.Hash16, current, (byte)total, path, type.FinalAreaId, type.Tier)
            {
                AltarRewards = saved?.AltarRewards
            };
        }

        if (saved is not null && Try(saved.LineId) is { } valid) return valid;
        // Keep the selected map and progress. Bound the search even if the graph has no long enough path.
        SavedMemoryLine? line = null;
        data.Change(NextLineIdKey, old =>
        {
            uint.TryParse(old, out uint id);
            for (int attempt = 0; attempt < 256; attempt++)
            {
                if (++id == 0) id = 1;
                line = Try(id);
                if (line is not null) return id.ToString();
            }
            return null;
        });
        return line;
    }

    public static List<SavedMemoryLine> LoadLines(ISavedData data) => Saves.Atomically(() =>
    {
        var lines = new List<SavedMemoryLine>();
        string? json = data.Get(MemoryLinesKey);
        if (string.IsNullOrWhiteSpace(json) || _typesById.Count == 0) return lines;
        JsonElement[]? saved;
        try { saved = JsonSerializer.Deserialize<JsonElement[]>(json); }
        catch (JsonException) { return lines; }
        if (saved is null) return lines;

        var used = new HashSet<uint>();
        bool changed = false;
        foreach (var entry in saved)
        {
            // A field outside its wire range must not hide other active lines on this account.
            SavedMemoryLine? old;
            try { old = entry.Deserialize<SavedMemoryLine>(); }
            catch (JsonException) { continue; }
            if (old?.TypeId is null || !_typesById.TryGetValue(old.TypeId, out var type)) continue;
            if (BuildLine(data, type, old.StartNodeHash16, old.TotalSteps, used, old) is not { } line) continue;
            used.Add(line.LineId);
            lines.Add(line);
            changed |= old with { StepNodeIds = line.StepNodeIds } != line
                || old.StepNodeIds is null || !old.StepNodeIds.SequenceEqual(line.StepNodeIds);
        }
        if (changed || lines.Count != saved.Length) SaveLines(data, lines);
        return lines;
    });

    public static void SaveLines(ISavedData data, IReadOnlyList<SavedMemoryLine> lines) =>
        data.Change(MemoryLinesKey, _ => JsonSerializer.Serialize(lines));

    public static IReadOnlyList<AtlasProgress.MemoryLineWire> ActiveLinesWire(ISavedData data) =>
        [.. LoadLines(data).Select(l => new AtlasProgress.MemoryLineWire(
            l.LineId, l.StartNodeHash16, l.TypeHash16, l.CurrentStepIndex, l.TotalSteps))];

    public static Task SendMemoryLines(Player player)
    {
        var modPlayer = PlayerOf(player);
        var data = WorldOf(modPlayer).AccountData;
        var slots = AtlasFeature.SlotsOf(modPlayer);
        var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
        var lines = ActiveLinesWire(data);
        return Send(player, AtlasProgress.MemoryLinesMessage(lines, AtlasProgress.VoidstoneMask(slots), tangle, cleansing,
            AtlasProgress.ScryPairs(data)),
            $"0x01a3 Atlas memory lines ({lines.Count} active)");
    }

    public static SavedMemoryLine? CreateLine(ISavedData data, string typeId, AtlasProgress.Node? startNode = null, int? stepCountOverride = null)
    {
        if (!_typesById.TryGetValue(typeId, out var type)) return null;
        return Saves.Atomically(() =>
        {
            var lines = LoadLines(data);
            var created = BuildLine(data, type, startNode?.Hash16, stepCountOverride ?? Random.Shared.Next(type.MinSteps, type.MaxSteps + 1),
                lines.Select(l => l.LineId).ToHashSet());
            if (created is null) return null;
            lines.RemoveAll(l => l.TypeId == type.Id);
            lines.Add(created);
            SaveLines(data, lines);
            return created;
        });
    }

    /// <summary>Creates a repeatable Originator Memory Line when applying a Memory Thread (4687..4689) via C→S 0x0075/0x0076.</summary>
    public static (SavedMemoryLine Line, int UnlockLqf)? CreateLineFromThread(ISavedData data, AtlasProgress.Node startNode, int currencyItemRow)
    {
        if (!startNode.IsWitnessable || !_typesByCurrencyRow.TryGetValue(currencyItemRow, out var type)) return null;
        var line = CreateLine(data, type.Id, startNode);
        return line is null ? null : (line, type.Lqf);
    }

    // ---- Memory Tear Qualification & Map Opening -----------------------------------------------------------------------

    /// <summary>Determines which Memory Tear story stage (1, 2, 3, or 4 repeatable) a map of <paramref name="tier"/> qualifies for, or 0 if none.</summary>
    public static int EligibleTearStage(Player player, int tier)
    {
        if (!player.Character.HasQuestFlag(Quests.EndGameAvailable)) return 0;
        var lqfs = player.Character.LeagueQuestFlagsSnapshot();
        if (tier >= 14 && !lqfs.Contains(LqfEagonCoordinatesGiven) && !lqfs.Contains(LqfNeglectDefeated))
            return 1;
        if (tier >= 15 && lqfs.Contains(LqfNeglectDefeated) && !lqfs.Contains(LqfFearDefeated)
            && !lqfs.Contains(LqfMemoryLineZana2Quest) && !lqfs.Contains(LqfSecondMinibossDefeated))
            return 2;
        if (tier >= 16 && lqfs.Contains(LqfFearDefeated) && !lqfs.Contains(LqfDreadDefeated)
            && !lqfs.Contains(LqfMemoryLineZana3Quest) && !lqfs.Contains(LqfThirdMinibossDefeated))
            return 3;
        if (tier >= 16 && lqfs.Contains(LqfAtlasDestructionHasBegun))
            return 4;
        return 0;
    }

    static void OnMapOpening(MapOpening request)
    {
        if (request.Campaign) return;
        var player = request.Player;
        var data = WorldOf(PlayerOf(player)).AccountData;

        // 1. Handle C→S 0x0297 Memory Line device activation or MemoryLine items placed in the Map Device.
        bool isMemoryDevice = request.Target == MemoryLineActivateTarget;
        var memoryMap = request.Slots.FirstOrDefault(s => IsMemoryMap(s.SourceItem));
        var memoryItem = request.Slots.FirstOrDefault(s => s.Class == MapDevice.MemoryLineClass);
        if (memoryItem.Class == MapDevice.MemoryLineClass)
        {
            ResolveMemoryLineItemOpening(request, memoryItem);
            if (memoryMap.SourceItem is not null) KeepMemoryMap(request);
            return;
        }
        if (isMemoryDevice && (request.Opening is null || memoryMap.SourceItem is not null))
        {
            ResolveActiveOriginatorMemoryOpening(request, data, memoryMap);
            return;
        }

        if (request.Opening is not { } opening) return;

        // 2. Originator's Memories (MapZanaInfluenced): ensure implicit/mod Zana influence carries petal stats.
        if (opening.Mods.Get(Stat.MapZanaInfluence) > 0)
        {
            // The device already includes the item's implicit. Fragment values add to that roll.
            var mods = opening.Mods;
            if (mods.Get(Stat.MapZanaInfluenceDoodadDensity) == 0)
                mods = mods.WithFragmentStat(Stat.MapZanaInfluenceDoodadDensity, 5);
            if (mods.Get(Stat.DropZanaInfluencePetalsOnDeath) == 0)
                mods = mods.WithFragmentStat(Stat.DropZanaInfluencePetalsOnDeath, 1);
            opening = opening with { Mods = mods };
            request.Opening = opening;
        }

        // 3. Memory Tear spawns in qualifying T14+/T15+/T16+ normal Atlas maps.
        if (opening.Area.UsesAtlas && opening.Mods.MapRarity != ItemRarity.Unique)
        {
            int stage = EligibleTearStage(player, opening.Area.Tier);
            int tearBonusPct = opening.Mods.Get(Stat.MapAtlasMemoryTearChancePlusPct)
                + global::Game.AtlasStats(player).GetValueOrDefault(Stat.MapAtlasMemoryTearChancePlusPct);
            double tearChance = 25.0 * Math.Max(0, 100 + tearBonusPct) / 100.0;
            bool spawnTear = stage is 1 or 2 or 3
                || (stage == 4 && (opening.Mods.Get(Stat.MapSpawnMemoryLineInitiator) > 0
                    || LoadLines(data).Count == 0 && Random.Shared.NextDouble() * 100.0 < tearChance));
            if (spawnTear)
            {
                var content = opening.ContentData is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(opening.ContentData, StringComparer.Ordinal);
                content["memory.tearStage"] = stage.ToString();
                request.Opening = opening with
                {
                    Mods = opening.Mods.WithFragmentStat(Stat.MapSpawnMemoryLineInitiator, 1),
                    ContentData = content,
                };
            }
        }
    }

    static void ResolveMemoryLineItemOpening(MapOpening request, MapDevice.Slot slot)
    {
        var layout = (global::Game.SelectedAtlasLayout(request.Player) is { } accId ? MapDevices.Atlas?.Find(accId) : null)
            ?? MapDevices.Atlas?.Selected(CharacterName(request.Player))
            ?? MapDevices.Atlas?.Default;
        if (layout is null)
        {
            request.Reason = "No Atlas layout is available for this Memory Line.";
            return;
        }
        int tier = 16;
        var area = new MapDevice.MapArea(layout.Hash16, layout.Id, $"{layout.Name} ({slot.Name})", tier)
        {
            Level = MapDevice.MapLevel(tier),
            UsesAtlas = true,
        };
        var extraStats = new Dictionary<uint, int>
        {
            [Stat.MapZanaInfluence] = 1,
            [Stat.MapZanaInfluenceDoodadDensity] = 6,
            [Stat.DropZanaInfluencePetalsOnDeath] = 1,
            [Stat.MemoryLineStepCount] = 4,
            [Stat.MapItemDropQuantityPlusPct] = 40,
            [Stat.MapPackSizePlusPct] = 20,
        };
        if (slot.BaseId.Contains("Alva", StringComparison.OrdinalIgnoreCase))
            extraStats[Stat.MapIncursionLeague] = 1;
        else if (slot.BaseId.Contains("Kirac", StringComparison.OrdinalIgnoreCase))
            extraStats[Stat.MemoryLineNumberOfShrines] = 4;
        var mods = new MapMods(extraStats) { Implicit = extraStats, MapRarity = ItemRarity.Rare };
        request.Opening = new MapDevice.Opening(area, mods, slot.BaseRow)
        {
            ContentData = new Dictionary<string, string> { ["memory.itemId"] = slot.BaseId },
        };
        request.Reason = "";
    }

    static void ResolveActiveOriginatorMemoryOpening(MapOpening request, ISavedData data, MapDevice.Slot map)
    {
        var lines = LoadLines(data);
        if (lines.Count == 0)
        {
            request.Opening = null;
            request.Reason = "You have no active Originator Memory Line. Speak to Eagon or find a Memory Tear in T14+ maps.";
            return;
        }
        var active = lines[0];
        bool isFinal = active.CurrentStepIndex >= active.TotalSteps - 1;
        if (map.SourceItem is { } made && !IsMapOf(made, active))
        {
            request.Opening = null;
            request.Reason = "This map belongs to another step of your Memory Line. Speak to Eagon again.";
            return;
        }
        if ((map.SourceItem is { } own ? MemoryMapArea(request.Player, own, active) : StepArea(active)) is not { } area)
        {
            request.Opening = null;
            request.Reason = "Unable to resolve the next area in your Memory Line.";
            return;
        }
        if (map.SourceItem is null && request.Slots.Count > 0)
        {
            // Without its map the line would open and the scarabs would be used up for nothing.
            request.Opening = null;
            request.Reason =
                "The Memory Line's map is not in Eagon's Map Device. Take an item out and speak to him again.";
            return;
        }
        // The device checked the map, its scarabs and fragments against the step's area. Its refusal and reason stand.
        if (map.SourceItem is not null && request.Opening is null) return;
        var extraStats = new Dictionary<uint, int>
        {
            [Stat.MapZanaInfluence] = 1,
            [Stat.MapZanaInfluenceDoodadDensity] = 6,
            [Stat.DropZanaInfluencePetalsOnDeath] = 1,
            [Stat.MapItemDropQuantityPlusPct] = 35,
            [Stat.MapPackSizePlusPct] = 15,
        };
        if (_typesById.TryGetValue(active.TypeId, out var typeInfo))
        {
            foreach (var (statKey, statVal) in typeInfo.Stats)
                extraStats[statKey] = extraStats.GetValueOrDefault(statKey) + statVal;

            if (_densityByTypeAndStep.TryGetValue((typeInfo.Row, active.CurrentStepIndex), out var density))
                extraStats[Stat.MapZanaInfluenceDoodadDensity] = density;
        }
        foreach (var reward in active.AltarRewards ?? [])
            extraStats[reward.Stat] = extraStats.GetValueOrDefault(reward.Stat) + reward.Value;

        var opening = request.Opening is { } mapped ? mapped with { Mods = WithLineStats(mapped.Mods, extraStats) }
            : new(area, new MapMods(extraStats) { Implicit = extraStats, MapRarity = ItemRarity.Rare });
        request.Opening = opening with
        {
            // Twist of Fate rerolls the map, but the line still leads to its own area.
            Area = opening.Area.Hash16 == area.Hash16 ? opening.Area : area,
            ContentData = new Dictionary<string, string>(opening.ContentData ?? new Dictionary<string, string>())
            {
                ["memory.lineId"] = active.LineId.ToString(),
                ["memory.typeId"] = active.TypeId,
                ["memory.step"] = active.CurrentStepIndex.ToString(),
                ["memory.final"] = isFinal ? "1" : "0",
            },
        };
        if (request.Slots.Count == 0) request.ConsumeSlots = [];
        request.OnActivated.Add((player, _) =>
        {
            CloseMemoryMapWindow(player);
            return Task.CompletedTask;
        });
        request.Reason = "";
    }

    // ---- Ruleset Events (Eagon Hideout dialogues) ----------------------------------------------------------------------

    static async Task<bool> OnRulesetEvent(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, string ev)
    {
        if (string.Equals(ev, "open_memory_line", StringComparison.OrdinalIgnoreCase))
        {
            var (talkingTo, window) = (player.TalkingTo, player.ModuleWindow);
            await PrepareMemoryMap(player);
            await SendMemoryLines(player);
            // The player can leave, or start something else, while these are sent.
            if (player.Closed || player.LeavingArea || player.TalkingTo != talkingTo || player.ModuleWindow != window)
                return true;
            player.ModuleWindow = MemoryMapWindow;
            player.ModuleWindowAnchor = null;
            await Send(player, InstanceWaypoints.OpenUi(MemoryLinesMapDeviceUi, npcId),
                $"0x007b open Eagon Memory Lines Map Device (NPCTalk {talk.Row})");
            return true;
        }
        if (string.Equals(ev, "open_memory_boss_quest", StringComparison.OrdinalIgnoreCase))
        {
            await OpenMemoryBossQuest(player, talk);
            return true;
        }
        return false;
    }

    internal static async Task<bool> OpenMemoryBossQuest(Player player, NpcCatalog.Talk? talk = null)
    {
        var lqfs = player.Character.LeagueQuestFlagsSnapshot();
        (string AreaId, string PortalQf, string Label)? chosen = talk?.Row switch
        {
            3686 => (MomentOfLonelinessArea, QfNeglectMapPortalsActive, "Moment of Loneliness"),
            3687 => (MomentOfTraumaArea, QfAngerMapPortalsActive, "Moment of Trauma"),
            3688 => (MomentOfReverenceArea, QfBenevolenceMapPortalsActive, "Moment of Reverence"),
            3689 => (MemoryTearArea, QfMemoryTearMapPortalsActive, "Memory Tear"),
            _ => ResolveBossQuestByFlags(lqfs),
        };
        if (chosen is null || !_areasById.TryGetValue(chosen.Value.AreaId, out var areaInfo))
        {
            await PlayerOf(player).Tell("Eagon has no Memory encounter ready to open right now.");
            return false;
        }
        var mapArea = new MapDevice.MapArea(areaInfo.Hash16, areaInfo.Id, areaInfo.Name, 16)
        {
            Level = areaInfo.Level,
            UsesAtlas = false,
        };
        bool opened = false;
        if (MapDevice.OpenPortalsFromDevice is { } opener)
            opened = await opener(player, mapArea, MapMods.None, new Dictionary<string, string> { ["memory.bossQuest"] = areaInfo.Id }, MapDevice.PortalCount) is not null;
        if (!opened)
        {
            var (px, py) = player.Layout.Near((player.Layout.SpawnX + 8, player.Layout.SpawnY));
            opened = await global::Game.SpawnCustomPortal(player, px, py, areaInfo.Hash16,
                new PortalOptions(UsesLeft: MapDevice.PortalCount, SpawnReturnPortal: true, Owner: CharacterName(player))) is not null;
        }
        if (!opened) return false;
        if (!ClientHasQuestFlag(player, chosen.Value.PortalQf))
            await SetQuestFlags(player, [chosen.Value.PortalQf]);
        await PlayerOf(player).Tell($"Eagon opens portals to {chosen.Value.Label}.");
        return true;
    }

    static (string AreaId, string PortalQf, string Label)? ResolveBossQuestByFlags(HashSet<int> lqfs)
    {
        if (lqfs.Contains(LqfDreadDefeated) && !lqfs.Contains(LqfAtlasDestructionHasBegun))
            return (MemoryTearArea, QfMemoryTearMapPortalsActive, "Memory Tear");
        if (lqfs.Contains(LqfThirdMinibossDefeated) && !lqfs.Contains(LqfDreadDefeated))
            return (MomentOfReverenceArea, QfBenevolenceMapPortalsActive, "Moment of Reverence");
        if (lqfs.Contains(LqfSecondMinibossDefeated) && !lqfs.Contains(LqfFearDefeated))
            return (MomentOfTraumaArea, QfAngerMapPortalsActive, "Moment of Trauma");
        if (lqfs.Contains(LqfFirstMinibossDefeated) && !lqfs.Contains(LqfNeglectDefeated))
            return (MomentOfLonelinessArea, QfNeglectMapPortalsActive, "Moment of Loneliness");
        return null;
    }

    // ---- PlayerEntered: Memory Tear Spawns, Boss Arenas, Colourful Roses, Zana Finale ----------------------------------

    static async Task OnPlayerEntered(Player player)
    {
        // Legacy migration: earlier builds swapped 1492/1493; characters that already received coordinates (1492)
        // must also keep Eagon unlocked in their hideout (HideoutNPCs[15] requires 1493).
        if (!HardcoreProgressBlocked(player)
            && player.Character.HasLeagueQuestFlag(LqfEagonCoordinatesGiven)
            && !player.Character.HasLeagueQuestFlag(LqfEagonHideoutUnlocked))
            await SetLeagueQuestFlags(player, [LqfEagonHideoutUnlocked]);

        string areaId = player.Layout.Id;
        var run = MapDevice.ForInstance(player);

        // 1. Memory Tear spawn inside a qualifying map
        if (run?.ContentData is { } content && content.TryGetValue("memory.tearStage", out string? stageStr)
            && int.TryParse(stageStr, out int stage) && stage > 0)
        {
            await SpawnMemoryTearEncounter(player, stage);
        }

        // 2. Miniboss areas (Courtyard of Wasting / Chambers of Impurity / Theatre of Lies)
        if (areaId == CourtyardOfWastingArea && !ClientHasQuestFlag(player, QfFirstMemoryBossSeen))
            await SetQuestFlags(player, [QfFirstMemoryBossSeen]);
        else if (areaId == ChambersOfImpurityArea && !ClientHasQuestFlag(player, QfSecondMemoryBossSeen))
            await SetQuestFlags(player, [QfSecondMemoryBossSeen]);
        else if (areaId == TheatreOfLiesArea && !ClientHasQuestFlag(player, QfThirdMemoryBossSeen))
            await SetQuestFlags(player, [QfThirdMemoryBossSeen]);

        // 3. Incarnation Pinnacle Arenas
        if (areaId is MomentOfLonelinessArea or "MapWorldsMemoryBoss2_Uber")
        {
            if (ClientHasQuestFlag(player, QfNeglectMapPortalsActive))
                await SetQuestFlags(player, [QfNeglectMapPortalsActive], on: false);
            await SetQuestFlags(player, [QfEnteredFirstPinnacleBossArea, QfFirstMemoryBossPinnacleSeen]);
        }
        else if (areaId is MomentOfTraumaArea or "MapWorldsMemoryBoss1_Uber")
        {
            if (ClientHasQuestFlag(player, QfAngerMapPortalsActive))
                await SetQuestFlags(player, [QfAngerMapPortalsActive], on: false);
            await SetQuestFlags(player, [QfEnteredSecondPinnacleBossArea, QfSecondMemoryBossPinnacleSeen]);
        }
        else if (areaId is MomentOfReverenceArea or "MapWorldsMemoryBoss3_Uber")
        {
            if (ClientHasQuestFlag(player, QfBenevolenceMapPortalsActive))
                await SetQuestFlags(player, [QfBenevolenceMapPortalsActive], on: false);
            await SetQuestFlags(player, [QfEnteredThirdPinnacleBossArea, QfThirdMemoryBossPinnacleSeen]);
            // Nobody arrives holding a rose (a bearer who left let it go: ReleaseRoses).
            ClearRoseDebuff(player);
            var held = new[] { QfBlueRoseHeld, QfRedRoseHeld }.Where(f => ClientHasQuestFlag(player, f)).ToList();
            if (held.Count > 0) await SetQuestFlags(player, held, on: false);
            if (player.Instance is { } entered) await ShowLyingRoses(player, entered);
            // Colourful Roses belongs to the fight, not the arrival: TickColourfulRoses starts it once Dread is fought.
            if (player.Instance is not { } roseInstance || Roses(roseInstance) is not { Initialized: true })
            {
                var stale = new[] { QfMemoryBossCollectBothRoses, QfBlueRoseHeld, QfRedRoseHeld, QfBlueRoseReturned, QfRedRoseReturned }
                    .Where(f => ClientHasQuestFlag(player, f)).ToList();
                if (stale.Count > 0) await SetQuestFlags(player, stale, on: false);
            }
        }

        // 4. MapWorldsMemoryTear Finale
        if (areaId == MemoryTearArea)
            await EnterMemoryTearFinale(player);
    }

    static async Task SpawnMemoryTearEncounter(Player player, int stage)
    {
        if (player.Instance is not { } instance) return;
        var state = TearOf(instance) ?? TearInstances.GetOrCreateValue(instance);
        await state.Gate.WaitAsync();
        try
        {
            state.Stage = stage;
            SaveTear(instance, state);
            var (ex, ey) = player.Layout.Near((player.Layout.SpawnX + 18, player.Layout.SpawnY + 6));
            var (tx, ty) = player.Layout.Near((ex + 8, ey));
            if ((!state.TearUsed || NeedsCoordinates(player, state)) && !Speakers.TryGetValue(player, out _)
                && global::Game.Npcs.Find(EagonWildPath) is { Supported: true, Components: { } components } npc
                && components.ToList().IndexOf("StateMachine") is int index and >= 0)
            {
                var initial = state.TearUsed ? WildPhase.Coordinates
                    : NeedsIntro(player, state) ? WildPhase.Intro
                    : WildPhase.Idle;
                uint id = await global::Game.SpawnNpc(player, npc with { StateMachine = WildStates(initial) }, ex, ey, 0f);
                var speaker = new WildEagon(id, (byte)index, state, ex, ey) { Phase = initial };
                Speakers.AddOrUpdate(player, speaker);
            }
            if (state.TearUsed || (state.TearObjectId != 0 && player.Area.Objects.Has(state.TearObjectId))) return;

            // Spawn BeginMemoryLineObject (Memory Tear rift)
            if (QuestObjectTypes.Find(BeginMemoryLineObjectPath) is { } tearInfo)
            {
                var tearSm = new StateMachineData([1, 1], 0, ["active", "targetable"]);
                if (QuestObject.CanSerialize(tearInfo.Components, haveStateMachine: true))
                {
                    uint tearId = player.TakeObjectId();
                    var obj = new QuestObject(tx, ty, tearInfo.Components, Rotation: 0f)
                    {
                        StateMachine = tearSm,
                        Model = tearInfo.AnimatedModel,
                    };
                    if (!await global::Game.SendWorldCreate(player, tearId,
                        () => InstanceEntities.CreateObject(tearId, InstanceEntities.ObjectTypeHash(BeginMemoryLineObjectPath), obj.Blob()),
                        $"0x02bb create Memory Tear 0x{tearId:x} at ({tx}, {ty})", wake: true)) return;
                    state.TearObjectId = tearId;
                    state.TearX = tx;
                    state.TearY = ty;
                    SaveTear(instance, state);
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    // BeginMemoryLineObject.ot requires EagonMemoryQuestStartSeen (1494) before the first tear label is clickable.
    // Keep Eagon targetable (011) on first encounter until NPCTalk 3670/3671 grants 1494.
    static bool NeedsIntro(Player player, TearInstanceState tear) => tear.Stage == 1
        && !tear.TearUsed
        && !player.Character.HasLeagueQuestFlag(LqfEagonMemoryQuestStartSeen);

    static bool NeedsCoordinates(Player player, TearInstanceState tear) => tear.Stage == 1
        && player.Character.HasLeagueQuestFlag(LqfMemoryTearUsed)
        && !player.Character.HasLeagueQuestFlag(LqfEagonCoordinatesGiven);

    static StateMachineData WildStates(WildPhase phase) => new(
        [
            phase is WildPhase.Idle or WildPhase.Intro ? 0 : 1,
            phase == WildPhase.Dismissed ? 0 : 1,
            phase is WildPhase.Intro or WildPhase.Coordinates ? 1 : 0,
        ],
        0, ["siphon", "activated", "targetable"]);

    static async Task SetWildPhase(Player player, WildEagon speaker, WildPhase phase, bool playApproachVoice = true)
    {
        if (speaker.Phase == phase || speaker.Phase == WildPhase.Dismissed) return;
        speaker.Phase = phase;
        var previous = ViewOf.Value;
        ViewOf.Value = player;
        try
        {
            await global::Game.SendWorldRecord(player, speaker.Id,
                InstanceEntities.StateMachineUpdate(speaker.Id, speaker.Component, WildStates(phase)), $"EagonWild {phase}");
        }
        finally { ViewOf.Value = previous; }
        if (phase != WildPhase.Siphoning) return;
        if (!player.Character.HasLeagueQuestFlag(LqfEagonWildSpotted))
            await SetLeagueQuestFlags(player, [LqfEagonWildSpotted]);
        if (!playApproachVoice) return;
        string line = speaker.Tear.Stage == 1 ? "EagonWildApproachTear" : "EagonApproachTear_Random";
        await VoiceLines.Play(PlayerOf(player), EagonWildPath, line, speaker.Id);
    }

    static async Task TickWildEagon(Player player)
    {
        if (!Speakers.TryGetValue(player, out var speaker) || speaker.Phase is WildPhase.Coordinates or WildPhase.Dismissed
            || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var tear = speaker.Tear;
        if (!tear.TearUsed)
        {
            if (speaker.Phase == WildPhase.Intro)
            {
                if (player.Character.HasLeagueQuestFlag(LqfEagonWildSpotted)
                    || global::Game.Dist(player.Walk.Position(AreaTime(player)), speaker.Cell) > 15) return;
                if (!tear.Gate.Wait(0)) return;
                try
                {
                    if (!player.Character.HasLeagueQuestFlag(LqfEagonWildSpotted))
                        await SetLeagueQuestFlags(player, [LqfEagonWildSpotted]);
                }
                finally { tear.Gate.Release(); }
                return;
            }
            if (speaker.Phase != WildPhase.Idle
                || global::Game.Dist(player.Walk.Position(AreaTime(player)), speaker.Cell) > 15) return;
        }
        if (!tear.Gate.Wait(0)) return;
        try
        {
            await SetWildPhase(player, speaker, tear.TearUsed ? WildPhase.Dismissed : WildPhase.Siphoning);
        }
        finally { tear.Gate.Release(); }
    }

    static bool IsMapOwnerForTear(Player player) =>
        MapDevice.ForInstance(player) is not { } run || string.IsNullOrEmpty(run.Owner)
        || string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    static async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance) return false;

        // 1. Clicking BeginMemoryLineObject (Memory Tear rift)
        if (TearOf(instance) is { TearObjectId: not 0 } tear && use.TargetId == tear.TearObjectId)
        {
            // Only the map owner has IsMapOwner (required by NPCTalk 3672 "Thread Coordinates") and owns the shared tear;
            // BeginMemoryLineObject.ot also gates the first tear on EagonMemoryQuestStartSeen (LQF 1494 from NPCTalk 3671).
            if (tear.TearUsed || !IsMapOwnerForTear(player) || NeedsIntro(player, tear))
            {
                await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
                return true;
            }
            if (!TryBeginObjectWalk(player, requestedAt, tear.TearX, tear.TearY, 4, out var walk)) return true;
            var (action, now, here, _, arrive) = walk;
            if (!use.Started)
                await global::Game.SendWorldRecord(player, player.Id,
                    InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, tear.TearX, tear.TearY,
                        use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                    null, still: () => PlayerActionCurrent(player, action));
            if (arrive > now) await AreaDelay(player, arrive - now);
            await tear.Gate.WaitAsync();
            try
            {
                if (!PlayerActionCurrent(player, action) || tear.TearUsed || !IsMapOwnerForTear(player)
                    || NeedsIntro(player, tear) || player.PlayerLife == 0) return true;
                if (tear.Stage == 4)
                {
                    if (!instance.ContentState.ContainsKey(TearDropKey))
                    {
                        string line = PickWeightedMemoryLine(instance.AreaStats(() => global::Game.AreaLeagueStats(player)),
                            global::Game.AreaRng(player));
                        if (!_typesById.TryGetValue(line, out var type) || type.CurrencyItemRow is not int row
                            || ItemsFor(player).All.FirstOrDefault(t => t.Row == row && t.Supported) is not { } thread) return true;
                        var at = player.Layout.Near((tear.TearX, tear.TearY));
                        var ground = new WorldItemObject(at.X, at.Y, ItemCatalog.Create(thread));
                        uint id = instance.Ground.Add(ground, player);
                        // Idempotent stage-4 drop: the persisted key records the already-committed ground item so a
                        // reload or a failed send cannot create a second repeatable Memory Thread.
                        instance.ContentState[TearDropKey] = id.ToString();
                        await global::Game.SendGroundItem(player, id, ground, $"Memory Tear drops {thread.Name}", justDropped: true);
                    }
                }
                else if (await ActivateMemoryTearChain(player, tear.Stage) is null) return true;
                if (Speakers.TryGetValue(player, out var speaker))
                    await SetWildPhase(player, speaker, WildPhase.Siphoning);
                tear.TearUsed = true;
                SaveTear(instance, tear);
                if (QuestObjectTypes.Find(BeginMemoryLineObjectPath) is { } tearInfo)
                {
                    int smIdx = tearInfo.Components.ToList().IndexOf("StateMachine");
                    if (smIdx >= 0)
                    {
                        var opened = new StateMachineData([2, 0], 0, ["active", "targetable"]);
                        await global::Game.SendWorldRecord(player, tear.TearObjectId,
                            InstanceEntities.StateMachineUpdate(tear.TearObjectId, (byte)smIdx, opened),
                            $"0x02bc Memory Tear 0x{tear.TearObjectId:x} opened (active=2)");
                    }
                }
                // The first tear unlocks Thread Coordinates. Its conversation dismisses him.
                if (speaker is not null)
                    await SetWildPhase(player, speaker, NeedsCoordinates(player, tear) ? WildPhase.Coordinates : WildPhase.Dismissed);
            }
            finally
            {
                tear.Gate.Release();
                await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                    still: () => PlayerActionCurrent(player, action));
            }
            return true;
        }

        // 2. Clicking Blue/Red Rose directly in Moment of Reverence (fallback alongside walk-over pickup)
        if (use.TargetId != 0 && Roses(instance) is { } clicked
            && (use.TargetId == clicked.BlueRoseId || use.TargetId == clicked.RedRoseId))
        {
            if (player.PlayerLife == 0) return true;
            var gate = RoseGate(instance);
            await gate.WaitAsync();
            try
            {
                // Under the gate, as the walk-over pickup (TickColourfulRoses): the player and the state may have
                // changed meanwhile.
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
                if (Roses(instance) is not { } roses || use.TargetId != roses.BlueRoseId && use.TargetId != roses.RedRoseId)
                    return true;
                bool isBlue = use.TargetId == roses.BlueRoseId;
                // A rose someone holds, or one already given back, is not there to take (nor to burst).
                if (isBlue ? roses.BlueCollected : roses.RedCollected) return true;
                // Holding the uber's random rose, touching a phase rose bursts both (TickStrayRose).
                if (StrayRoses.TryGetValue(instance, out var stray) && stray.HeldBy == player.Id)
                {
                    var (px, py) = player.Walk.Position(AreaTime(player));
                    await BurstRoses(player, instance, stray, px, py);
                    return true;
                }
                await TryCollectRose(player, roses, isBlue);
            }
            finally { gate.Release(); }
            return true;
        }

        // 3. Clicking ZanaFragmentedMemory in MapWorldsMemoryTear finale
        if (FinaleInstances.TryGetValue(instance, out var finale) && use.TargetId == finale.ZanaId && !finale.Completed)
        {
            await CompleteMemoryTearFinale(player, finale);
            return true;
        }

        return false;
    }

    /// <summary>Activates the next Memory Line chain when a player opens a Memory Tear in a map.</summary>
    public static async Task<SavedMemoryLine?> ActivateMemoryTearChain(Player player, int stage)
    {
        var data = WorldOf(PlayerOf(player)).AccountData;
        var currentNode = AtlasProgress.OfArea(player.Layout.Id);
        string? typeId = stage switch
        {
            1 => "MemoryLineZana1Quest",
            2 => "MemoryLineZana2Quest",
            3 => "MemoryLineZana3Quest",
            _ => PickWeightedMemoryLine(player.Instance?.AreaStats(() => global::Game.AreaLeagueStats(player)) ?? global::Game.AtlasStats(player)),
        };
        if (typeId is null) return null;
        var line = CreateLine(data, typeId, currentNode);
        if (line is null) return null;
        var lqfsToSet = new List<int> { LqfMemoryTearUsed };
        if (stage == 1) lqfsToSet.Add(LqfEagonMemoryQuestStartSeen);
        if (_typesById.TryGetValue(typeId, out var typeInfo) && typeInfo.Lqf > 0)
            lqfsToSet.Add(typeInfo.Lqf);
        var missing = lqfsToSet.Where(f => !player.Character.HasLeagueQuestFlag(f)).Distinct().ToList();
        if (missing.Count > 0) await SetLeagueQuestFlags(player, missing);
        await SendMemoryLines(player);
        await PlayerOf(player).Tell($"Memory Tear stabilized: Originator's Memory {typeId} added to Eagon's Map Device.");
        return line;
    }

    /// <summary>Selects a repeatable Originator Memory Line weighted by Atlas <c>Anger</c>/<c>Benevolence</c>/<c>Ignorance</c> chance passives.</summary>
    public static string PickWeightedMemoryLine(IReadOnlyDictionary<uint, int> atlasStats, Random? rng = null)
    {
        (string Id, int Weight)[] lines =
        [
            ("MemoryLineZana1", Math.Max(0, 100 + atlasStats.GetValueOrDefault(Stat.MapAtlasMemoryIgnoranceBossChancePlusPct))),
            ("MemoryLineZana2", Math.Max(0, 100 + atlasStats.GetValueOrDefault(Stat.MapAtlasMemoryAngerBossChancePlusPct))),
            ("MemoryLineZana3", Math.Max(0, 100 + atlasStats.GetValueOrDefault(Stat.MapAtlasMemoryBenevolenceBossChancePlusPct))),
        ];
        int total = lines[0].Weight + lines[1].Weight + lines[2].Weight;
        if (total <= 0) return lines[(rng ?? Random.Shared).Next(lines.Length)].Id;
        int roll = (rng ?? Random.Shared).Next(total);
        foreach (var (id, w) in lines)
        {
            if (roll < w) return id;
            roll -= w;
        }
        return lines[0].Id;
    }

    // ---- Eagon NPCTalk Progression -------------------------------------------------------------------------------------

    static async Task<bool> OnNpcOptionPicked(Player player, NpcCatalog.Talk talk)
    {
        // Eagon (707/708/709/714) heard league flags (NPCTalk col 15) advance Eagon's conversation chains like Kirac's.
        if (talk.Npc is >= 707 and <= 714 && talk.RewardOffer is null && talk.HeardLeagueFlags.Count > 0)
        {
            var missing = talk.HeardLeagueFlags.Where(f => f > 1 && !player.Character.HasLeagueQuestFlag(f)).ToList();
            if (missing.Count > 0) await SetLeagueQuestFlags(player, missing);
        }
        // EagonWild NPCTalk 3670/3671 ("Introduction" / "Zana's Memories"): 3671 grants LQF 1494 (making the first
        // tear label clickable) and its own Script plays EagonWildApproachTear; shift Eagon to Siphoning without repeating it.
        if (talk.Row is 3670 or 3671)
        {
            if (!player.Character.HasLeagueQuestFlag(LqfEagonWildSpotted))
                await SetLeagueQuestFlags(player, [LqfEagonWildSpotted]);
            if (talk.Row == 3670 && !player.Character.HasLeagueQuestFlag(LqfEagonHideoutUnlocked))
                await SetLeagueQuestFlags(player, [LqfEagonHideoutUnlocked]);
            if (talk.Row == 3671 && Speakers.TryGetValue(player, out var introSpeaker))
            {
                await introSpeaker.Tear.Gate.WaitAsync();
                try
                {
                    if (introSpeaker.Phase == WildPhase.Intro)
                        await SetWildPhase(player, introSpeaker, WildPhase.Siphoning, playApproachVoice: false);
                }
                finally { introSpeaker.Tear.Gate.Release(); }
            }
        }
        // EagonWild NPCTalk 3672 ("Thread Coordinates"): sets LQF 1492 and ensures Chain 1 exists.
        if (talk.Row == 3672)
        {
            var data = WorldOf(PlayerOf(player)).AccountData;
            if (LoadLines(data).Count == 0 && !player.Character.HasLeagueQuestFlag(LqfNeglectDefeated))
                await ActivateMemoryTearChain(player, 1);
            if (!player.Character.HasLeagueQuestFlag(LqfEagonCoordinatesGiven))
                await SetLeagueQuestFlags(player, [LqfEagonCoordinatesGiven]);
            if (Speakers.TryGetValue(player, out var speaker))
            {
                await speaker.Tear.Gate.WaitAsync();
                try { await SetWildPhase(player, speaker, WildPhase.Dismissed); }
                finally { speaker.Tear.Gate.Release(); }
            }
        }
        // EagonFragmentedMemory finale interaction inside MapWorldsMemoryTear
        if (player.Layout.Id == MemoryTearArea && talk.Npc is 712 or 713 or 720
            && player.Instance is { } inst && FinaleInstances.TryGetValue(inst, out var finale) && !finale.Completed)
        {
            await CompleteMemoryTearFinale(player, finale);
        }
        return true;
    }

    // ---- Colourful Roses (Quest 205: EndgameMemoryTearBenevolenceQuest) ------------------------------------------------

    public static async Task<ColourfulRosesState> InitColourfulRoses(Player player, int phase)
    {
        var instance = player.Instance;
        var state = instance is null ? new ColourfulRosesState() : Roses(instance) ?? RoseInstances.GetOrCreateValue(instance);
        if (state.Initialized && state.Phase == phase) return state;
        // Every rose an earlier phase grew goes with it (one never brought back, one still fading).
        await ClearRoseObjects(player);
        state.BlueRoseId = state.RedRoseId = 0;
        state.BlueCollected = state.BlueReturned = state.RedCollected = state.RedReturned = false;
        state.BlueGrowAt = state.RedGrowAt = 0;
        state.Initialized = true;
        state.Phase = phase;

        // A new phase starts afresh for everyone in the instance: no rose held or returned, no debuff.
        foreach (var peer in RoseParty(player))
        {
            var clear = new[] { QfBlueRoseHeld, QfRedRoseHeld, QfBlueRoseReturned, QfRedRoseReturned }
                .Where(f => ClientHasQuestFlag(peer, f)).ToList();
            if (clear.Count > 0) await SetQuestFlags(peer, clear, on: false);
            ClearRoseDebuff(peer);
            if (!ClientHasQuestFlag(peer, QfMemoryBossCollectBothRoses))
                await SetQuestFlags(peer, [QfMemoryBossCollectBothRoses]);
        }

        // A rose phase takes the random rose away (and its debuff).
        if (instance is not null) await DropStrayRose(player, StrayRoses.GetOrCreateValue(instance));
        // The uber's roses grow where its lesser Incarnations fall (TickColourfulRoses).
        if (UberPhase(player, phase)) { SaveRoses(player, state); return state; }
        // One rose at a time: the blue first, the red once the blue is back with the boss (TryReturnHeldRose); each
        // grows RoseDelay later (TickColourfulRosesLocked), so the phase's dodging lasts (live 2026-12-10).
        SaveRoses(player, state);
        return state;
    }

    static bool UberPhase(Player player, int phase) => player.Instance?.ContentState.ContainsKey(DreadUberRoses(phase)) == true;

    /// <summary>The uber's dropped roses grow where their bearers fell, once each.</summary>
    static async Task GrowDroppedRoses(Player player, ColourfulRosesState state)
    {
        if (player.Instance is not { } instance) return;
        foreach (bool blue in new[] { true, false })
        {
            if ((blue ? state.BlueRoseId : state.RedRoseId) != 0
                || !instance.ContentState.TryGetValue(DreadRoseDrop(state.Phase, blue), out var drop)) continue;
            var v = drop.Split(',');
            if (v.Length != 2 || !int.TryParse(v[0], out int x) || !int.TryParse(v[1], out int y)) continue;
            uint rose = await SpawnRoseEntity(player, blue ? CollectableBlueRosePath : CollectableRedRosePath, x, y,
                blue ? "Blue Rose (Neglect's)" : "Red Rose (Fear's)");
            if (blue) { state.BlueRoseId = rose; state.BlueX = x; state.BlueY = y; }
            else { state.RedRoseId = rose; state.RedX = x; state.RedY = y; }
            SaveRoses(player, state);
        }
    }

    /// <summary>Where a rose grows: round the hall's ArenaMiddle marker (242 276 in arena.arm, where the boss channels),
    /// at a random angle. The room has no rose markers, so the spot is chosen.</summary>
    static (int X, int Y) RoseSpot(Player player, ColourfulRosesState? state)
    {
        // The hall's rose spots: each rose takes one of them at random, not the last one's.
        if (player.Layout.Id is MomentOfReverenceArea or "MapWorldsMemoryBoss3_Uber")
        {
            var rng = global::Game.AreaRng(player);
            var pick = RoseSpots[rng.Next(RoseSpots.Length)];
            if (state is not null && pick == state.LastSpot)
                pick = RoseSpots[(Array.IndexOf(RoseSpots, pick) + 1 + rng.Next(RoseSpots.Length - 1)) % RoseSpots.Length];
            if (state is not null) state.LastSpot = pick;
            return player.Layout.Near(pick);
        }
        var middle = (player.Layout.Level?.RoomObjects ?? []).FirstOrDefault(o => o.Type == "Metadata/MiscellaneousObjects/ArenaMiddle");
        var (mx, my) = middle is not null ? (middle.X, middle.Y) : (player.Layout.SpawnX + 20, player.Layout.SpawnY);
        double angle = global::Game.AreaRng(player).NextDouble() * Math.Tau;
        return player.Layout.Near(((int)Math.Round(mx + Math.Cos(angle) * RoseDistance),
            (int)Math.Round(my + Math.Sin(angle) * RoseDistance)));
    }

    /// <summary>Where the Moment of Reverence's roses grow: spread over the hall, clear of its walls (placed and played
    /// live, 2026-12-10); a spot round the middle put them in the walls or beside the boss.</summary>
    static readonly (int X, int Y)[] RoseSpots =
    [
        (303, 238), (262, 204), (178, 311), (218, 344), (210, 306), (263, 250), (294, 279),
        (260, 308), (210, 247), (190, 223), (282, 328), (188, 269), (242, 320), (238, 233),
    ];

    /// <summary>Each rose grows RoseDelay after the phase starts or the last one is returned, so the phase's dodging
    /// lasts (kept by TickColourfulRosesLocked); the boss takes a returned rose's colour a moment (chosen, live
    /// 2026-12-10).</summary>
    const double RoseDelay = 5, RoseTintSeconds = 3;

    static async Task<uint> SpawnRoseEntity(Player player, string path, int x, int y, string label)
    {
        var info = QuestObjectTypes.Find(path);
        IReadOnlyList<string> components = info?.Components ?? ["Positioned", "BaseEvents", "Animated", "Functions", "StateMachine"];
        var sm = new StateMachineData([0, 0], 0, ["delete", "collected"]);
        if (!QuestObject.CanSerialize(components, haveStateMachine: true)) return 0;
        uint id = player.TakeObjectId();
        var obj = new QuestObject(x, y, components, Rotation: 0f) { StateMachine = sm };
        await global::Game.SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(path), obj.Blob()),
            $"0x02bb create {label} 0x{id:x} at ({x}, {y})", wake: true);
        ListRoseObject(player, id);
        await GrowRose(player, id);
        return id;
    }

    // rose_01/02.ao: fxRIG.amd's one clip (animationPreSet, 0), then its views in order: grow 1 (the light on, the "Start"
    // sound, Zana's callout), idle 2 (looping: the petal trail towards the nearest player, rose_petals_0N.epk, and the
    // whispers), wilt 3 (its default_animation: the rose drops away), collect 4 (the pickup flash and sound). A rose
    // created with no clip played its default, wilt, and faded as it appeared.
    const uint RoseGrowClip = 1, RoseIdleClip = 2, RoseCollectClip = 4;
    const double RoseGrowSeconds = 1;
    const double RoseDistance = 32;

    /// <summary>A returned rose plays its delete and leaves the world: the state alone left it standing in the hall
    /// (live 2026-12-05: a returned rose beside the next one).</summary>
    const double RoseRemoveAfter = 1.5;

    /// <summary>The boss takes the returned rose's colour a moment: the rose debuff's visual (BuffVisuals
    /// benevolenceboss_collectable1/2_debuff: collect_skin_01/02_boss.epk) on it for <see cref="RoseTintSeconds"/>.</summary>
    static void TintDread(Player player, bool blue)
    {
        if (player.Instance is null) return;
        var boss = player.Area.Monsters.FirstOrDefault(m => !m.Value.Dead && m.Value.Variety?.Id is { } v
            && v.StartsWith("Metadata/Monsters/AtlasMemory/BenevolenceBoss", StringComparison.Ordinal)
            && !v.Contains("ChaosBall", StringComparison.Ordinal) && !v.Contains("EmberTendril", StringComparison.Ordinal)).Key;
        if (boss == 0) return;
        ushort row = blue ? BlueRoseDebuff : RedRoseDebuff;
        // A timed buff: the area's buffs expire it on the server too, across a reload.
        player.Area.Buffs.Set(boss, BuffRows.Spec(row, boss, new Dictionary<uint, int>(), RoseTintSeconds));
    }

    static void RemoveRoseAfter(Player player, uint id)
    {
        if (id == 0 || player.Instance is not { } instance) return;
        global::Game.SendAfter(player, RoseRemoveAfter, () =>
        {
            // Whoever is still there removes it: the one who returned it may have left meanwhile.
            if (global::Game.LiveAreaPlayer(player, instance) is not { } live) return Task.CompletedTask;
            instance.ContentState.AddOrUpdate(RoseObjectsKey, "", (_, list) =>
                string.Join(',', list.Split(',').Where(part => part != $"{id}")));
            return global::Game.SendWorldRemoval(live, id, $"0x02bd Rose 0x{id:x} returned");
        });
    }

    /// <summary>Everyone the roses' quest belongs to: the live players of <paramref name="player"/>'s instance, and it.</summary>
    static IEnumerable<Player> RoseParty(Player player)
    {
        var peers = player.Instance?.PlayersExcept(player.Id).Where(p => !p.Closed && !p.LeavingArea) ?? [];
        return player.Closed || player.LeavingArea ? peers : peers.Prepend(player);
    }

    /// <summary>A module unload takes the rose debuffs off whoever carries one.</summary>
    public static IDisposable CleanupOnUnload() => new RoseCleanup();

    sealed class RoseCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var player in RoseDebuffed.Keys.ToArray())
                if (!player.Closed) ClearRoseDebuff(player);
            RoseDebuffed.Clear();
        }
    }

    /// <summary>A rose bearer who leaves or dies lets it go: the rose stands where it grew, to be picked up again, its
    /// debuff goes, and a player who stays loses the held flag.</summary>
    static async Task ReleaseRoses(Player player, bool leaving)
    {
        ClearRoseDebuff(player);
        if (player.Instance is not { } instance) return;
        var gate = RoseGate(instance);
        await gate.WaitAsync();
        try
        {
            var others = instance.PlayersExcept(player.Id).Where(p => !p.Closed && !p.LeavingArea).ToArray();
            var sender = others.FirstOrDefault() ?? (leaving ? null : player);
            if (StrayRoses.TryGetValue(instance, out var stray) && stray.HeldBy == player.Id)
            {
                stray.HeldBy = 0;
                if (sender is not null && stray.Id != 0) await ShowRoseAgain(sender, stray.Id, stray.Blue);
            }
            if (Roses(instance) is not { Initialized: true } state) return;
            foreach (bool blue in new[] { true, false })
            {
                if (!ClientHasQuestFlag(player, blue ? QfBlueRoseHeld : QfRedRoseHeld)
                    || (blue ? state.BlueReturned : state.RedReturned)) continue;
                if (blue) state.BlueCollected = false; else state.RedCollected = false;
                if (sender is not null) await ShowRoseAgain(sender, blue ? state.BlueRoseId : state.RedRoseId, blue);
                // Cleared for a player who leaves as well: back in the hall it would still be "holding" the rose.
                await SetQuestFlags(player, [blue ? QfBlueRoseHeld : QfRedRoseHeld], on: false);
            }
            SaveRoses(instance, state);
        }
        finally { gate.Release(); }
    }

    /// <summary>On arrival, every rose still lying in the hall is shown uncollected again (delete 0, collected 0, its idle
    /// clip): a bearer alone in the instance who left released it with nobody there to show it, and the area's object
    /// records still replayed it collected, a rose nobody could see or click.</summary>
    static async Task ShowLyingRoses(Player player, InstanceState instance)
    {
        var gate = RoseGate(instance);
        await gate.WaitAsync();
        try
        {
            if (Roses(instance) is { Initialized: true } roses)
            {
                if (roses.BlueRoseId != 0 && !roses.BlueCollected && !roses.BlueReturned)
                    await ShowRoseAgain(player, roses.BlueRoseId, blue: true);
                if (roses.RedRoseId != 0 && !roses.RedCollected && !roses.RedReturned)
                    await ShowRoseAgain(player, roses.RedRoseId, blue: false);
            }
            if (StrayRoses.TryGetValue(instance, out var stray) && stray.Id != 0 && stray.HeldBy == 0)
                await ShowRoseAgain(player, stray.Id, stray.Blue);
        }
        finally { gate.Release(); }
    }

    static async Task ShowRoseAgain(Player player, uint id, bool blue)
    {
        if (id == 0) return;
        await UpdateRoseState(player, id, blue ? CollectableBlueRosePath : CollectableRedRosePath, delete: 0, collected: 0);
        await PlayRoseClip(player, id, RoseIdleClip);
    }

    /// <summary>A portal phase that ended without both roses (aborted, or out of time): its roses go, and every player's
    /// rose flags and debuffs with them.</summary>
    static async Task EndRosePhase(Player player, InstanceState instance, ColourfulRosesState state)
    {
        await ClearRoseObjects(player);
        state.BlueRoseId = state.RedRoseId = 0;
        state.BlueReturned = state.RedReturned = true;
        SaveRoses(player, state);
        foreach (var peer in RoseParty(player))
        {
            ClearRoseDebuff(peer);
            var clear = new[] { QfBlueRoseHeld, QfRedRoseHeld, QfMemoryBossCollectBothRoses }
                .Where(f => ClientHasQuestFlag(peer, f)).ToList();
            if (clear.Count > 0) await SetQuestFlags(peer, clear, on: false);
        }
    }

    static async Task GrowRose(Player player, uint id)
    {
        if (id == 0 || player.Instance is not { } instance) return;
        await PlayRoseClip(player, id, RoseGrowClip);
        global::Game.SendAfter(player, RoseGrowSeconds, () =>
            // Only a rose still lying in the hall turns to its idle clip, sent by whoever is still there.
            RoseLying(instance, id) && global::Game.LiveAreaPlayer(player, instance) is { } live
                ? PlayRoseClip(live, id, RoseIdleClip)
                : Task.CompletedTask);
    }

    /// <summary>Whether rose <paramref name="id"/> still lies uncollected in the instance (a phase rose or the random one).</summary>
    static bool RoseLying(InstanceState instance, uint id) =>
        Roses(instance) is { } roses && (id == roses.BlueRoseId && !roses.BlueCollected || id == roses.RedRoseId && !roses.RedCollected)
        || StrayRoses.TryGetValue(instance, out var stray) && stray.Id == id && stray.HeldBy == 0;

    static Task PlayRoseClip(Player player, uint id, uint clip) =>
        global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, clip, 1f), null);

    static async Task TickColourfulRoses(Player player)
    {
        if (player.Closed || player.LeavingArea || player.Instance is not { } instance) return;
        if (player.PlayerLife == 0)
        {
            // A bearer who died drops the rose.
            // A module reload forgets RoseDebuffed: the held flags still say who carried one.
            if (RoseDebuffed.ContainsKey(player) || ClientHasQuestFlag(player, QfBlueRoseHeld)
                || ClientHasQuestFlag(player, QfRedRoseHeld))
                await ReleaseRoses(player, leaving: false);
            return;
        }
        var gate = RoseGate(instance);
        await gate.WaitAsync();
        try { await TickColourfulRosesLocked(player, instance); }
        finally { gate.Release(); }
    }

    static async Task TickColourfulRosesLocked(Player player, InstanceState instance)
    {
        var (px, py) = player.Walk.Position(AreaTime(player));
        bool holdingStray = await TickStrayRose(player, instance, px, py);
        // The roses and the quest come with the Incarnation's portal phases, a new pair each phase.
        int phase = 0;
        while (instance.HasState(DreadRosePhase(phase + 1))) phase++;
        if (phase == 0) return;
        if (Roses(instance) is not { Initialized: true } state || state.Phase != phase)
            state = await InitColourfulRoses(player, phase);
        if (state.BlueReturned && state.RedReturned) return;
        if (instance.HasState(DreadRosesEnded(phase))) { await EndRosePhase(player, instance, state); return; }
        if (UberPhase(player, phase)) await GrowDroppedRoses(player, state);
        else if (!state.BlueReturned && state.BlueRoseId == 0)
        {
            double now = AreaTime(player);
            if (state.BlueGrowAt <= 0) state.BlueGrowAt = now + RoseDelay;
            else if (now >= state.BlueGrowAt)
            {
                state.BlueGrowAt = 0;
                var (rx, ry) = RoseSpot(player, state);
                state.BlueX = rx; state.BlueY = ry;
                state.BlueRoseId = await SpawnRoseEntity(player, CollectableBlueRosePath, rx, ry, "Blue Rose");
                SaveRoses(player, state);
            }
        }
        else if (state.BlueReturned && !state.RedReturned && state.RedRoseId == 0)
        {
            double now = AreaTime(player);
            if (state.RedGrowAt <= 0) state.RedGrowAt = now + RoseDelay;
            else if (now >= state.RedGrowAt)
            {
                state.RedGrowAt = 0;
                var (rx, ry) = RoseSpot(player, state);
                state.RedX = rx; state.RedY = ry;
                state.RedRoseId = await SpawnRoseEntity(player, CollectableRedRosePath, rx, ry, "Red Rose");
                SaveRoses(player, state);
            }
        }
        if (holdingStray) return;

        // Picked up standing on it, given back at the boss: with the roses RoseDistance from the middle, 12 and 24 let a
        // rose be picked up 20 cells from the boss and given back in the same step (live 2026-12-05, 15:10: held 30 ms).
        const int PickupRadiusSq = 6 * 6;
        const int ReturnRadiusSq = 12 * 12;

        bool holdingBlue = ClientHasQuestFlag(player, QfBlueRoseHeld);
        bool holdingRed = ClientHasQuestFlag(player, QfRedRoseHeld);

        if (!holdingBlue && !holdingRed)
        {
            if (state.BlueRoseId != 0 && !state.BlueCollected && DistSq(px, py, state.BlueX, state.BlueY) <= PickupRadiusSq)
                await TryCollectRose(player, state, isBlue: true);
            else if (state.RedRoseId != 0 && !state.RedCollected && DistSq(px, py, state.RedX, state.RedY) <= PickupRadiusSq)
                await TryCollectRose(player, state, isBlue: false);
        }
        else
        {
            var boss = player.Area.Monsters.Values.FirstOrDefault(m =>
                !m.Dead && m.Life > 0 && m.Variety is { Id: IncarnationOfDreadVariety or IncarnationOfDreadUberVariety });
            if (boss is not null)
            {
                var (bx, by) = boss.Walk.Position(AreaTime(player));
                if (DistSq(px, py, bx, by) <= ReturnRadiusSq)
                    await TryReturnHeldRose(player, state);
            }
        }
    }

    /// <summary>The uber's random rose (asked for by its fight outside the rose phases): it grows round the middle, is
    /// picked up as a phase rose is (its debuff), and given back at the boss; untouched it wilts. Touching it with a rose
    /// already in hand, or a rose with it, bursts both on the player (the fight's RoseBurst). True while this player
    /// holds it.</summary>
    static async Task<bool> TickStrayRose(Player player, InstanceState instance, int px, int py)
    {
        if (!StrayRoses.TryGetValue(instance, out var stray) && !instance.ContentState.ContainsKey(DreadStrayRoseKey)) return false;
        stray ??= StrayRoses.GetOrCreateValue(instance);
        double now = AreaTime(player);
        if (stray.ClearFor == player.Id) { ClearRoseDebuff(player); stray.ClearFor = 0; }
        instance.ContentState.TryGetValue(DreadStrayRoseKey, out var asked);
        // The fight is over (or a module reload lost the ask): the rose goes.
        if (asked is null) { if (stray.Id != 0) await DropStrayRose(player, stray); stray.Asked = ""; return false; }
        if (asked != stray.Asked)
        {
            await DropStrayRose(player, stray);
            stray.Asked = asked;
            stray.Blue = asked.EndsWith(",blue", StringComparison.Ordinal);
            (stray.X, stray.Y) = RoseSpot(player, null);
            stray.WiltAt = now + StrayRoseLife;
            stray.Id = await SpawnRoseEntity(player, stray.Blue ? CollectableBlueRosePath : CollectableRedRosePath,
                stray.X, stray.Y, stray.Blue ? "random Blue Rose" : "random Red Rose");
            return false;
        }
        if (stray.Id == 0) return false;
        if (stray.HeldBy == 0 && now >= stray.WiltAt) { await DropStrayRose(player, stray); return false; }

        const int PickupRadiusSq = 6 * 6, ReturnRadiusSq = 12 * 12;
        bool holdingPhaseRose = ClientHasQuestFlag(player, QfBlueRoseHeld) || ClientHasQuestFlag(player, QfRedRoseHeld);
        if (stray.HeldBy == 0)
        {
            if (DistSq(px, py, stray.X, stray.Y) > PickupRadiusSq) return false;
            if (holdingPhaseRose) { await BurstRoses(player, instance, stray, px, py); return false; }
            stray.HeldBy = player.Id;
            await PlayRoseClip(player, stray.Id, RoseCollectClip);
            await UpdateRoseState(player, stray.Id, stray.Blue ? CollectableBlueRosePath : CollectableRedRosePath, delete: 0, collected: 1);
            SetRoseDebuff(player, stray.Blue);
            return true;
        }
        if (stray.HeldBy != player.Id) return false;
        // Held into a phase rose lying in the hall: both burst.
        if (Roses(instance) is { Initialized: true } roses
            && (roses.BlueRoseId != 0 && !roses.BlueCollected && DistSq(px, py, roses.BlueX, roses.BlueY) <= PickupRadiusSq
                || roses.RedRoseId != 0 && !roses.RedCollected && DistSq(px, py, roses.RedX, roses.RedY) <= PickupRadiusSq))
        {
            await BurstRoses(player, instance, stray, px, py);
            return false;
        }
        var boss = player.Area.Monsters.Values.FirstOrDefault(m =>
            !m.Dead && m.Life > 0 && m.Variety is { Id: IncarnationOfDreadVariety or IncarnationOfDreadUberVariety });
        if (boss is not null)
        {
            var (bx, by) = boss.Walk.Position(now);
            if (DistSq(px, py, bx, by) <= ReturnRadiusSq) { await DropStrayRose(player, stray); return false; }
        }
        return true;
    }

    /// <summary>The random rose goes (wilted, given back, burst, or a rose phase began); whoever held it loses its debuff.</summary>
    static async Task DropStrayRose(Player player, StrayRoseState stray)
    {
        if (stray.HeldBy == player.Id) ClearRoseDebuff(player);
        else if (stray.HeldBy != 0) stray.ClearFor = stray.HeldBy;
        stray.HeldBy = 0;
        if (stray.Id == 0) return;
        await UpdateRoseState(player, stray.Id, stray.Blue ? CollectableBlueRosePath : CollectableRedRosePath, delete: 1, collected: 1);
        RemoveRoseAfter(player, stray.Id);
        stray.Id = 0;
    }

    static async Task BurstRoses(Player player, InstanceState instance, StrayRoseState stray, int px, int py)
    {
        await DropStrayRose(player, stray);
        instance.ContentState[DreadRoseBurstKey] = $"{++stray.Bursts},{px},{py}";
    }

    public static async Task<bool> TryCollectRose(Player player, ColourfulRosesState state, bool isBlue)
    {
        if (ClientHasQuestFlag(player, QfBlueRoseHeld) || ClientHasQuestFlag(player, QfRedRoseHeld)) return false;
        if (isBlue ? state.BlueCollected : state.RedCollected) return false;
        // The red is not there before the blue is back; the uber's both are, and either may go first.
        if (!isBlue && !state.BlueReturned && !UberPhase(player, state.Phase)) return false;
        if (isBlue) state.BlueCollected = true; else state.RedCollected = true;

        uint roseId = isBlue ? state.BlueRoseId : state.RedRoseId;
        string path = isBlue ? CollectableBlueRosePath : CollectableRedRosePath;
        if (roseId != 0) await PlayRoseClip(player, roseId, RoseCollectClip);
        await UpdateRoseState(player, roseId, path, delete: 0, collected: 1);
        await SetQuestFlags(player, [isBlue ? QfBlueRoseHeld : QfRedRoseHeld]);
        SetRoseDebuff(player, isBlue);
        SaveRoses(player, state);
        return true;
    }

    public static async Task<bool> TryReturnHeldRose(Player player, ColourfulRosesState state)
    {
        bool holdingBlue = ClientHasQuestFlag(player, QfBlueRoseHeld);
        bool holdingRed = ClientHasQuestFlag(player, QfRedRoseHeld);
        if (!holdingBlue && !holdingRed) return false;

        if (holdingBlue && !state.BlueReturned)
        {
            state.BlueReturned = true;
            await UpdateRoseState(player, state.BlueRoseId, CollectableBlueRosePath, delete: 1, collected: 1);
            RemoveRoseAfter(player, state.BlueRoseId);
            await SetQuestFlags(player, [QfBlueRoseHeld], on: false);
            await SetQuestFlags(player, [QfBlueRoseReturned]);
            // The red grows only now: never two roses in the hall at once (the uber's lies where its bearer fell).
            TintDread(player, blue: true);
        }
        else if (holdingRed && !state.RedReturned)
        {
            state.RedReturned = true;
            await UpdateRoseState(player, state.RedRoseId, CollectableRedRosePath, delete: 1, collected: 1);
            RemoveRoseAfter(player, state.RedRoseId);
            await SetQuestFlags(player, [QfRedRoseHeld], on: false);
            await SetQuestFlags(player, [QfRedRoseReturned]);
            TintDread(player, blue: false);
        }

        ClearRoseDebuff(player);
        SaveRoses(player, state);
        if (state.BlueReturned && state.RedReturned)
        {
            // The quest is the whole party's: it goes for everyone in the instance.
            foreach (var peer in RoseParty(player))
                if (ClientHasQuestFlag(peer, QfMemoryBossCollectBothRoses))
                    await SetQuestFlags(peer, [QfMemoryBossCollectBothRoses], on: false);
            player.Instance?.SetState(DreadRosesReturned(state.Phase));
        }
        return true;
    }

    /// <summary>The bearer's debuff while it holds a rose: the client's buff (its icon and text) and its stats.</summary>
    static void SetRoseDebuff(Player player, bool blue)
    {
        ClearRoseDebuff(player);
        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseMovementVelocityPlusPct] = blue ? -RoseMovePercent : RoseMovePercent,
            [Stat.BaseDamageTakenPlusPct] = RoseDamageTakenPercent,
        };
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(blue ? BlueRoseDebuff : RedRoseDebuff, player.Id, stats));
        player.Area.SetStatBuff(new EntityId(player.Id), RoseDebuffOwner, stats);
        RoseDebuffed[player] = 0;
    }

    static void ClearRoseDebuff(Player player)
    {
        player.Area.Buffs.Clear(player.Id, RedRoseDebuff, player.Id);
        player.Area.Buffs.Clear(player.Id, BlueRoseDebuff, player.Id);
        player.Area.RemoveStatBuff(new EntityId(player.Id), RoseDebuffOwner);
        RoseDebuffed.TryRemove(player, out _);
    }

    static async Task UpdateRoseState(Player player, uint roseId, string path, int delete, int collected)
    {
        if (roseId == 0) return;
        var components = QuestObjectTypes.Find(path)?.Components ?? ["Positioned", "BaseEvents", "Animated", "Functions", "StateMachine"];
        int smIdx = components.ToList().IndexOf("StateMachine");
        if (smIdx < 0) return;
        var sm = new StateMachineData([delete, collected], 0, ["delete", "collected"]);
        await global::Game.SendWorldRecord(player, roseId, InstanceEntities.StateMachineUpdate(roseId, (byte)smIdx, sm),
            $"0x02bc Rose 0x{roseId:x} state delete={delete} collected={collected}");
    }

    static int DistSq(int x1, int y1, int x2, int y2)
    {
        int dx = x1 - x2, dy = y1 - y2;
        return dx * dx + dy * dy;
    }

    // ---- Memory Tear Finale (MapWorldsMemoryTear) ----------------------------------------------------------------------

    static async Task EnterMemoryTearFinale(Player player)
    {
        if (ClientHasQuestFlag(player, QfMemoryTearMapPortalsActive))
            await SetQuestFlags(player, [QfMemoryTearMapPortalsActive], on: false);
        await SetQuestFlags(player, [QfMapWorldsMemoryTearEntered, QfWitnessZana3]);

        if (player.Instance is not { } instance) return;
        var state = FinaleInstances.GetOrCreateValue(instance);
        if (state.EagonId == 0)
        {
            var (ex, ey) = player.Layout.Near((player.Layout.SpawnX + 14, player.Layout.SpawnY));
            var (zx, zy) = player.Layout.Near((ex + 6, ey));
            if (global::Game.Npcs.Find(EagonFragmentedMemoryPath) is { Supported: true } eagon)
            {
                var sm = (eagon.StateMachine ?? new StateMachineData([0], 0, ["disappear"])).Set("disappear", 0);
                state.EagonId = await global::Game.SpawnNpc(player, eagon with { StateMachine = sm }, ex, ey, 0f);
            }
            if (QuestObjectTypes.Find(ZanaFragmentedMemoryPath) is { } zanaInfo
                && QuestObject.CanSerialize(zanaInfo.Components, haveStateMachine: true))
            {
                uint zid = player.TakeObjectId();
                var zObj = new QuestObject(zx, zy, zanaInfo.Components, Rotation: MathF.PI)
                {
                    StateMachine = new StateMachineData([0], 0, ["disappear"]),
                };
                await global::Game.SendWorldCreate(player, zid,
                    () => InstanceEntities.CreateObject(zid, InstanceEntities.ObjectTypeHash(ZanaFragmentedMemoryPath), zObj.Blob()),
                    $"0x02bb create ZanaFragmentedMemory 0x{zid:x} at ({zx}, {zy})", wake: true);
                state.ZanaId = zid;
            }
        }
        // Let interacting with EagonFragmentedMemory or ZanaFragmentedMemory complete the finale;
        // if neither entity could spawn in this environment, complete immediately as fallback.
        if (state.EagonId == 0 && state.ZanaId == 0)
            await CompleteMemoryTearFinale(player, state);
    }

    static async Task CompleteMemoryTearFinale(Player player, FinaleInstanceState state)
    {
        if (state.Completed) return;
        state.Completed = true;
        if (state.EagonId != 0 && player.TalkingTo == state.EagonId)
        {
            player.TalkingTo = 0;
            player.InNpcTalk = false;
            await Send(player, InstanceNpcs.Talk(0), "0x0084 close EagonFragmentedMemory dialogue");
        }
        if (state.EagonId != 0 && global::Game.Npcs.Find(EagonFragmentedMemoryPath) is { Components: { } eagonComponents } eagon)
        {
            int smIdx = eagonComponents.ToList().IndexOf("StateMachine");
            if (smIdx >= 0)
            {
                var sm = (eagon.StateMachine ?? new StateMachineData([0], 0, ["disappear"])).Set("disappear", 1);
                var previous = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    await global::Game.SendWorldRecord(player, state.EagonId,
                        InstanceEntities.StateMachineUpdate(state.EagonId, (byte)smIdx, sm),
                        $"0x02bc EagonFragmentedMemory 0x{state.EagonId:x} disappear=1");
                }
                finally { Program.ViewOf.Value = previous; }
            }
        }
        if (state.ZanaId != 0 && QuestObjectTypes.Find(ZanaFragmentedMemoryPath) is { } zanaInfo)
        {
            int smIdx = zanaInfo.Components.ToList().IndexOf("StateMachine");
            if (smIdx >= 0)
                await global::Game.SendWorldRecord(player, state.ZanaId,
                    InstanceEntities.StateMachineUpdate(state.ZanaId, (byte)smIdx, new StateMachineData([1], 0, ["disappear"])),
                    $"0x02bc ZanaFragmentedMemory 0x{state.ZanaId:x} disappear=1");
        }
        await SetQuestFlags(player, [QfWitnessZana3_2]);
        var unlockLqfs = new[] { LqfAtlasDestructionHasBegun, LqfDestroyingAtlas1, LqfDestroyingAtlas2 }
            .Where(f => !player.Character.HasLeagueQuestFlag(f)).ToList();
        if (unlockLqfs.Count > 0)
            await SetLeagueQuestFlags(player, unlockLqfs);
        await PlayerOf(player).Tell("Zana's fragmented memory dissipates. Speak to Eagon in your Hideout to receive your first Astrolabe.");
    }

    // ---- Boss Kill & Memory Line Step Completion -----------------------------------------------------------------------

    /// <summary>Called when a map's final boss dies: advances any active Originator Memory Line step.</summary>
    public static async Task OnMapCompleted(Player player, AtlasProgress.Node node, MonsterInfo? boss)
    {
        if (global::Game.MapRunOf(player) is not { ContentData: { } content } run
            || !string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)
            || !content.TryGetValue("memory.lineId", out string? lineIdStr) || !uint.TryParse(lineIdStr, out uint lineId)
            || !content.TryGetValue("memory.step", out string? stepStr) || !byte.TryParse(stepStr, out byte step))
            return;

        var data = WorldOf(PlayerOf(player)).AccountData;
        int? readyLqf = null;
        bool offerReward = false;
        bool changed = Saves.Atomically(() =>
        {
            var lines = LoadLines(data);
            int idx = lines.FindIndex(l => l.LineId == lineId);
            if (idx < 0) return false;
            var line = lines[idx];
            if (line.CurrentStepIndex != step) return false;
            if (line.CurrentStepIndex + 1 >= line.TotalSteps)
            {
                lines.RemoveAt(idx);
            }
            else
            {
                byte nextStep = (byte)(line.CurrentStepIndex + 1);
                lines[idx] = line with { CurrentStepIndex = nextStep };
                offerReward = node.IsNormalMap;
                if (nextStep == line.TotalSteps - 1)
                {
                    readyLqf = line.FinalAreaId switch
                    {
                        CourtyardOfWastingArea => LqfCourtyardReady,
                        ChambersOfImpurityArea => LqfChambersReady,
                        TheatreOfLiesArea => LqfTheatreReady,
                        _ => null,
                    };
                }
            }
            SaveLines(data, lines);
            return true;
        });

        if (!changed) return;
        if (readyLqf is int lqf && !player.Character.HasLeagueQuestFlag(lqf))
            await SetLeagueQuestFlags(player, [lqf]);
        await SendMemoryLines(player);
        if (offerReward)
            await SpawnMemoryAltar(player, boss is not null ? (boss.X, boss.Y) : player.Walk.Position(AreaTime(player)), lineId, step);
    }

    static async Task OnMonsterKilled(Player player, MonsterInfo monster)
    {
        string vid = monster.VarietyId;
        var data = WorldOf(PlayerOf(player)).AccountData;

        switch (vid)
        {
            case NeglectedFlameVariety:
                await CompleteMinibossChain(player, data, CourtyardOfWastingArea,
                    [LqfFirstMinibossDefeated, LqfMemorySiphoned1],
                    [LqfMemoryLineZana1Quest, LqfMemoryLineZana1QuestRepeat, LqfCourtyardReady]);
                break;

            case CardinalOfFearVariety:
                await CompleteMinibossChain(player, data, ChambersOfImpurityArea,
                    [LqfSecondMinibossDefeated, LqfMemorySiphoned2],
                    [LqfMemoryLineZana2Quest, LqfMemoryLineZana2QuestRepeat, LqfChambersReady]);
                break;

            case DeceitfulGodVariety:
                await CompleteMinibossChain(player, data, TheatreOfLiesArea,
                    [LqfThirdMinibossDefeated, LqfMemorySiphoned3],
                    [LqfMemoryLineZana3Quest, LqfMemoryLineZana3QuestRepeat, LqfTheatreReady]);
                break;

            case IncarnationOfNeglectVariety:
            case IncarnationOfNeglectUberVariety:
                if (!player.Character.HasLeagueQuestFlag(LqfNeglectDefeated))
                    await SetLeagueQuestFlags(player, [LqfNeglectDefeated]);
                await SetQuestFlags(player, [QfWitnessZana1]);
                break;

            case IncarnationOfFearVariety:
            case IncarnationOfFearUberVariety:
                if (!player.Character.HasLeagueQuestFlag(LqfFearDefeated))
                    await SetLeagueQuestFlags(player, [LqfFearDefeated]);
                await SetQuestFlags(player, [QfWitnessZana2]);
                break;

            case IncarnationOfDreadVariety:
            case IncarnationOfDreadUberVariety:
                var dreadLqfs = new[] { LqfDreadDefeated, LqfOriginatorVoidstoneUnlocked }
                    .Where(f => !player.Character.HasLeagueQuestFlag(f)).ToList();
                if (dreadLqfs.Count > 0) await SetLeagueQuestFlags(player, dreadLqfs);
                if (ClientHasQuestFlag(player, QfMemoryBossCollectBothRoses))
                    await SetQuestFlags(player, [QfMemoryBossCollectBothRoses], on: false);
                break;
        }
    }

    static async Task CompleteMinibossChain(Player player, ISavedData data, string finalAreaId, int[] setLqfs, int[] clearLqfs)
    {
        Saves.Atomically(() =>
        {
            var lines = LoadLines(data);
            if (lines.RemoveAll(l => string.Equals(l.FinalAreaId, finalAreaId, StringComparison.OrdinalIgnoreCase)) > 0)
                SaveLines(data, lines);
        });
        var toSet = setLqfs.Where(f => !player.Character.HasLeagueQuestFlag(f)).ToList();
        if (toSet.Count > 0) await SetLeagueQuestFlags(player, toSet, on: true);
        var toClear = clearLqfs.Where(f => player.Character.HasLeagueQuestFlag(f)).ToList();
        if (toClear.Count > 0) await SetLeagueQuestFlags(player, toClear, on: false);
        await SendMemoryLines(player);
    }
}
