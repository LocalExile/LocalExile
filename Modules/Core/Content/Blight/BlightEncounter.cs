using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Blight;

/// <summary>A pump's foundation, and the tower that stands on it after a build. <see cref="Row"/> is the BlightTowers row (0: empty).</summary>
public sealed class Spot(uint id, int x, int y)
{
    public uint Id = id;
    public int X = x, Y = y, Row;
    public string? Builder;
    /// <summary>The next of <see cref="BlightEncounter.RaiseSteps"/> to send; 0 when the tower stands.</summary>
    public int Raising;
    public bool Upgrade;
    public double NextFire;
    internal bool? CounterOverride;
    internal SeismicCascade? Seismic;
    /// <summary>The <see cref="NextFire"/> the tower was last shown gathering power for.</summary>
    internal double Gathered;
    /// <summary>Registered GrantedEffects skill ids (0x4100+, disjoint from monster kit 0x4000..0x401f) indexed by Empowering tier 0..3.</summary>
    public ushort[] SkillIds = [];
    /// <summary>Parent EmptyAction* skill id for combo-cast towers (Fireball 1..3, Freezebolt), played via 0x01cd before 0x01ce triggered child.</summary>
    public ushort EmptyActionSkillId;
    /// <summary>Triggered child projectile skill ids indexed by Empowering tier 0..3 for EmptyAction* towers (sent via S→C 0x01ce triggered: true).</summary>
    public ushort[] TriggeredSkillIds = [];
    public ushort ActionSeq = 1;
    /// <summary>Active Empowering aura visual buff instance on this tower (BuffDefinitions 1406).</summary>
    public ushort EmpowerBuffInstance;
    public int EmpowerBuffTier;
    /// <summary>Living friendly monster ids summoned by a Minion/Scout/Sentinel tower on this spot.</summary>
    public readonly List<uint> Minions = [];
}

/// <summary>A spot as one send reads it: copied under the defence's lock, so a tick that raises the tower cannot change it mid-send.</summary>
public readonly record struct SpotView(uint Id, int X, int Y, int Row, int Raising, bool Upgrade);

/// <summary>One active Meteor Tower burning ground zone created by the Burning Ground ring anoint.</summary>
public readonly record struct BurningGroundZone(int X, int Y, double Until, int Dps, double NextTick);

internal readonly record struct LightningStormZone(uint Tower, ushort ImpactSkill, int X, int Y, double Radius, double ImpactRadius,
    double Until, double Interval, double NextStrike, int Damage, int TargetCount, int Shock, bool BypassesImmunity);

internal readonly record struct PendingPetrification(double StartsAt, double Duration, int HitsToBreak, IReadOnlyDictionary<uint, int> Stats);

/// <summary>A Seismic Tower at work: <paramref name="Count"/> waves of <paramref name="Lines"/> cascades.</summary>
internal sealed record SeismicCascade(int Count, int Lines, double Interval, double Start, double Range, int Damage,
    double StunSeconds, string Source)
{
    public int Fired { get; set; }
}

/// <summary>One burst of a cascade, the larger one at its end when <paramref name="Last"/>. A wave hits an enemy once:
/// its bursts share <paramref name="Struck"/>.</summary>
internal sealed record SeismicBurst(Spot Tower, SeismicCascade Wave, (int X, int Y) At, int Step, bool Last, double Due,
    HashSet<uint> Struck);

internal sealed record ShockGroundPatch(uint Id, (int X, int Y) Position, double Until, bool AffectsLightning, int BaseMagnitude, Func<uint, int> Attacker)
{
    public HashSet<uint> Targets { get; } = [];
}

public readonly record struct TowerMeteor(Spot Tower, (int X, int Y) At, double Due, double Radius, int Damage,
    bool BypassesImmunity, bool AlwaysStuns, int BurningDps, int BurningMs, string TowerName);

public enum Phase { Ready, Building, Running, Won, Lost }

/// <summary>One pump defence of an instance. Its state is the instance's: whoever is in the instance sees and drives the same one.</summary>
public sealed class Defence(uint pump, (int X, int Y) cell, float rotation, byte level)
{
    public readonly uint Pump = pump;
    public readonly (int X, int Y) Cell = cell;
    public readonly float Rotation = rotation;
    public readonly byte Level = level;
    public Phase Phase;
    public int Durability, MaxDurability;
    public uint Resource;
    public double StartedAt, EndedAt = double.PositiveInfinity;
    public double EncounterDuration;
    public readonly int[] PumpStates = new int[BlightEncounter.PumpStateNames.Length];
    public byte PumpTransition = 1;
    public int PumpStep;
    public BlightLayout.Plan? Plan;
    /// <summary>The plan the defence will start with, laid ahead.</summary>
    internal BlightLayout.Plan? Laid;
    public readonly Dictionary<uint, Spot> Spots = [];
    /// <summary>The plan's foundations (their indexes) that no open lane runs along yet: not created so far.</summary>
    public readonly HashSet<int> HiddenFoundations = [];
    /// <summary>While <see cref="BlightEncounter.Start"/> still creates the lane markers: a tick must not update them
    /// before that.</summary>
    internal bool Starting;
    internal BlightTowers.TowerLayout? Towers;
    /// <summary>Who is in the area, as of the last tick.</summary>
    internal IReadOnlyList<Player> Viewers = [];
    internal readonly AreaGrid TowerTargets = new();
    internal readonly List<EntityId> NearbyTargets = [];
    internal int Stepping;
    public readonly Dictionary<int, double> LaneNext = [];
    public readonly Dictionary<int, int> LaneSpawned = [];
    public readonly Dictionary<int, int> LaneEncounterTypes = [];
    public readonly Dictionary<int, string> LaneRewards = [];
    public readonly HashSet<int> BossLanes = [];
    public readonly HashSet<int> BossOnlyLanes = [];
    public int MonstersPerLane, FirstWaveMonstersPerLane;
    public readonly Dictionary<uint, (int Lane, MonsterRarity Rarity)> Monsters = [];
    public readonly Dictionary<uint, int> PathIndex = [];
    public readonly HashSet<uint> Resolved = [];
    /// <summary>The monsters whose kill has been counted and paid, apart from <see cref="Resolved"/>: the frame that
    /// finds a monster dead can come before its kill event.</summary>
    public readonly HashSet<uint> Credited = [];
    /// <summary>Kills since the last spawn started of monsters no lane knows: one shot down on its first frame dies
    /// before its spawn has joined it to the lane.</summary>
    public readonly HashSet<uint> KilledEarly = [];
    /// <summary>When a dead monster without a kill event yet was first seen.</summary>
    public readonly Dictionary<uint, double> DeadSince = [];
    // Keep the saved history for loot attribution, but only march and target unresolved lanes.
    internal readonly List<uint> ActiveMonsters = [];
    /// <summary>Monsters that noticed a player and walk on all the same, and the action that stops them.</summary>
    internal readonly Dictionary<uint, double> WalkingOn = [];
    /// <summary>When each lane monster came out; one that has not walked yet stands there since then.</summary>
    internal readonly Dictionary<uint, double> SpawnedAt = [];
    /// <summary>The reward chests of the lanes beaten so far, and the GigaChest or salvaged tower chests a victory
    /// brings.</summary>
    public readonly Dictionary<uint, BlightChestState> Chests = [];
    /// <summary>The lanes whose reward chests have spawned.</summary>
    internal readonly HashSet<int> ChestLanes = [];
    /// <summary>Serializes chest opening batches (cluster opens mutate several chests) across awaited opens.</summary>
    internal readonly SemaphoreSlim ChestOpenGate = new(1, 1);
    /// <summary>Old saves had no lane marker records; the rebuilt markers are sent when the next player enters.</summary>
    internal bool ShowLegacyMarkersOnEnter;
    /// <summary>Minimap icons of the lane portals and pathway beams laid with the plan at <see cref="Start"/>.</summary>
    public readonly List<LanePortalVisual> LanePortals = [];
    /// <summary>Persistent HUD lane ID (first portal object ID) per lane, retained after
    /// <see cref="BlightEncounter.RemoveLaneMarkers"/>.</summary>
    public readonly Dictionary<int, uint> LaneHudIds = [];
    public readonly List<PathSegmentVisual> PathSegments = [];
    internal readonly HashSet<int> ActiveLanes = [];
    internal readonly HashSet<int> DoneLanes = [];
    /// <summary>Timed tower control debuff expiries by (monsterId, statsKey).</summary>
    public readonly Dictionary<(uint MonsterId, string Key), double> TimedControls = [];
    /// <summary>Remaining hits before Stone Gaze petrification breaks for each petrified monster.</summary>
    public readonly Dictionary<uint, int> PetrifyHitsLeft = [];
    internal readonly Dictionary<uint, PendingPetrification> PendingPetrifications = [];
    internal readonly List<LightningStormZone> LightningStorms = [];
    /// <summary>Active Meteor Tower Burning Ground zones.</summary>
    public readonly List<BurningGroundZone> BurningGrounds = [];
    internal readonly List<ShockGroundPatch> ShockGrounds = [];
    public readonly List<TowerMeteor> Meteors = [];
    internal readonly List<SeismicBurst> SeismicBursts = [];
    /// <summary>When the last attack drawn for a tower's minion hits, by the minion's id.</summary>
    internal readonly Dictionary<uint, double> MinionShots = [];
    /// <summary>Objects drawn for the towers' attacks; they do nothing.</summary>
    internal readonly List<TowerVisual> TowerVisuals = [];
    /// <summary>The ring drawn around each tower that works on an area, by the tower's id.</summary>
    internal readonly Dictionary<uint, TowerRing> TowerRings = [];
    /// <summary>The <c>petrified</c> buff instance of each monster a Stone Gaze Tower holds, for the client.</summary>
    internal readonly Dictionary<uint, ushort> StoneBuffs = [];
    /// <summary>Monsters enhanced by Empowering/Imbuing/Smothering towers under Scarab of Invigoration (Buff 2462).</summary>
    public readonly Dictionary<uint, int> EnhancedMonsters = [];
    public readonly Dictionary<uint, ushort> InvigoratedBuffInstances = [];
    public ushort NextTowerBuffInstance = 0x2000;
    /// <summary>Monster loot banked during the defence, burst at the pump when it ends, won or lost.</summary>
    public readonly List<Item> BankedPumpLoot = [];
    /// <summary>The killer of each banked item's monster, by character name (no live Player held): the burst drops
    /// the item as theirs (ground allocation) when they are still in the area.</summary>
    internal readonly Dictionary<Item, string> BankedPumpKillers = new(ReferenceEqualityComparer.Instance);
    /// <summary>Total Blight monsters slain (scales Blightheart GigaChest rewards).</summary>
    public int KilledCount;
    /// <summary>Extra chests at a lane's end for the Blight bosses slain on it (Atlas Notable Blightspawn: "add an
    /// additional Reward to their Lane").</summary>
    public readonly Dictionary<int, int> LaneExtraChests = [];
    [Obsolete("Use LaneExtraChests for the rewards earned by each lane.")]
    public int ExtraBossChests;
    /// <summary>Spawned Sister Cassia NPC entity id and cell beside this pump (0 when not spawned).</summary>
    public uint CassiaId;
    public (int X, int Y) CassiaCell;
    /// <summary>The pump and its foundations were created for the area (its object records give them to whoever joins later).</summary>
    public bool Shown;
    /// <summary>The map is a Blighted one (its own lane tree, 20-HP pump, 5-minute encounter).</summary>
    public bool Blighted;
    /// <summary>The map is a Blight-ravaged (Uber Blighted) map (ilvl 85, 9 anoints, 50% IIQ chest scaling, Stranglegasp drops).</summary>
    public bool UberBlighted;
    /// <summary>The seed the lanes were laid with: the same seed lays the same lanes again after a module reload.</summary>
    public int PlanSeed;
    /// <summary>The lane that opens first (the plan's smallest delay), set with the plan.</summary>
    public int FirstLane;
}

/// <summary>The defences of an instance.</summary>
public sealed class Run
{
    public readonly List<Defence> Defences = [];
    public readonly object Gate = new();
    /// <summary>The area time at which the instance's saved copy is next written.</summary>
    public double NextSave;
}

/// <summary>A defence as it is kept in the instance's ContentState: what a reloaded module needs to carry on (the lanes are laid again from the seed).</summary>
public sealed class SavedDefence
{
    public uint Pump, CassiaId;
    public int CellX, CellY, CassiaX, CassiaY;
    public float Rotation;
    public byte Level;
    public bool Blighted, UberBlighted, Shown;
    public Phase Phase;
    public int Durability, MaxDurability, PumpTransition, PumpStep, MonstersPerLane, PlanSeed, KilledCount;
    public int FirstWaveMonstersPerLane;
    public bool ShowLegacyMarkersOnEnter;
    public uint Resource;
    public double StartedAt, EndedAt = double.PositiveInfinity, EncounterDuration;
    public int[] PumpStates = [];
    public List<SavedSpot> Spots = [];
    public List<int> HiddenFoundations = [];
    public Dictionary<int, double> LaneNext = [];
    public Dictionary<int, int> LaneSpawned = [];
    public Dictionary<int, int> LaneEncounterTypes = [];
    public Dictionary<int, string> LaneRewards = [];
    public Dictionary<int, int> LaneExtraChests = [];
    [Obsolete("Use LaneExtraChests for the rewards earned by each lane.")]
    public int ExtraBossChests;
    public List<int> ChestLanes = [];
    public List<int> BossLanes = [];
    public List<int> BossOnlyLanes = [];
    public List<SavedMonster> Monsters = [];
    public Dictionary<uint, int> PathIndex = [];
    public List<uint> Resolved = [];
    public List<BlightChestState> Chests = [];
    public List<LanePortalVisual> LanePortals = [];
    public Dictionary<int, uint> LaneHudIds = [];
    public List<PathSegmentVisual> PathSegments = [];
    public List<TowerVisual> TowerVisuals = [];
    public Dictionary<uint, TowerRing> TowerRings = [];
    public Dictionary<uint, ushort> StoneBuffs = [];
    public List<(Item Item, string? Killer)>? BankedLoot;
}

/// <summary>A lane-end BlightPortal object (the spawn point icon on the minimap). Its portal is created when the
/// lane's root appears; old saved defences without the flag keep their already-created portal visible.</summary>
public sealed class LanePortalVisual
{
    public int Lane, X, Y, PortalType;
    public uint Id;
    public bool Appeared = true;
    public int Visual = BlightObjectState.PortalOpen;
}

/// <summary>One BlightPathway beam between two lane cells; shared by every lane whose path uses that edge.
/// Pending 1 is the hidden pre-created root (icon hidden) and 2 the appeared root (icon shown).</summary>
public sealed class PathSegmentVisual
{
    public uint Id;
    public int StartX, StartY, EndX, EndY, BeamRow;
    public List<int> Lanes = [];
    public int Visual = BlightObjectState.PathwayInactive;
    public int Pending = BlightObjectState.PathwayPendingShown;
}

public sealed class SavedSpot
{
    public uint Id;
    public int X, Y, Row, Raising;
    public string? Builder;
    public ushort[] SkillIds = [];
    public ushort EmptyActionSkillId;
    public ushort[] TriggeredSkillIds = [];
    public bool Upgrade;
    public double NextFire;
    public bool? CounterOverride;
    public List<uint> Minions = [];
}

public sealed class SavedMonster
{
    public uint Id;
    public int Lane;
    public MonsterRarity Rarity;
}

public sealed class SavedRun
{
    public List<SavedDefence> Defences = [];
}

/// <summary>
/// The Blight pump defence (CoreLeagues row 16) for campaign areas, maps, Blighted maps, and Uber-Blight (Blight-ravaged) maps:
/// manages pump placement, build phase &amp; Fast-Forward (0x0264), lane waves &amp; bosses, all 30 towers, Scarabs, Atlas passives,
/// Fungal Horizons Blightreach buff (2512), Cassia's Pride / Sturdy Construction damage rules, and victory chests/lootsplosion.
/// </summary>
public sealed class BlightEncounter
{
    static readonly string[] BlightTowerCostInputs = ["base_cost", "cost_pct", "doubled"];

    static long ComputeBlightTowerCost(int baseCost, int costPct, int doubled)
    {
        long code = (long)baseCost * Math.Max(0L, 100L + costPct) / 100 * (doubled != 0 ? 2 : 1);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.Of("wave18_blight_tower_cost_live", code, BlightTowerCostInputs,
            [baseCost, costPct, doubled]);
        return (long)Math.Clamp(value, 0, long.MaxValue);
    }

    public const string Content = "Blight";

    /// <summary>Environments row 1190 (<c>BlightEncounter</c>) applied while any Blight defence is active in the instance.</summary>
    const ushort BlightEnvironmentRow = 1190;
    const string BlightEnvironmentKey = "blight";
    const float BlightEnvironmentBlendSeconds = 1.5f;

    /// <summary>The terrain object the defence is built round, written as the capture's create has it.</summary>
    public const string PumpObject = "Metadata/Terrain/Leagues/Blight/Objects/BlightPump";

    /// <summary>Rulesets row of BlightRules, read from the client table; null when the table has no such row.</summary>
    static byte? BlightRulesRow => ClientTables.TableOrEmpty("Rulesets").FirstOrDefault(r => r.TextOrNull("Id") == "BlightRules")
        is { Table: not null } ruleset && ruleset.Index <= byte.MaxValue ? (byte)ruleset.Index : null;

    /// <summary>The area header's Blight entry (0x1d), or null when this map's layout holds no pump. The client rolls the encounter
    /// before it lays out the terrain and the server generates the same level. Read from the layout, not from the instance's saved
    /// defences, which the first entry writes after the header is built.</summary>
    public static (byte Row, byte? PreloadGroup)? HeaderRuleset(Player player)
    {
        if (!EligibleArea(player) || BlightRulesRow is not { } row) return null;
        return player.Layout.Level?.RoomObjects.Any(o => o.Type == PumpObject) == true ? (row, null) : null;
    }

    static int AstrolabeTier(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.IsBlightedMap) > 0 || stats.GetValueOrDefault(Stat.IsUberBlightedMap) > 0
            || stats.GetValueOrDefault(Stat.MapAstrolabeBlightMonsterRewardAndDifficulty) <= 0
            ? 0 : Math.Max(0, stats.GetValueOrDefault(Stat.MapAtlasMissionNumCompletedMapsInRegion));

    static bool EligibleArea(Player player)
    {
        if (AllowsRandomLeagueEncounters(player)) return true;
        if (!MapDevices.IsRandomLeagueMapArea(player.Layout.Hash)) return false;
        var stats = AreaStats(player);
        return stats.GetValueOrDefault(Stat.IsBlightedMap) > 0 || stats.GetValueOrDefault(Stat.IsUberBlightedMap) > 0;
    }

    /// <summary>The pump's shared states, in its .ot order.</summary>
    public static readonly string[] PumpStateNames =
        ["ready_to_build", "health", "ui_description", "next_path", "activated", "success", "fail", "build_step", "ready_to_start"];

    const int PumpReadyToBuild = 0, PumpHealth = 1, PumpNextPath = 3, PumpActivated = 4, PumpSuccess = 5,
        PumpFail = 6, PumpBuildStep = 7, PumpReadyToStart = 8;

    /// <summary>The pump's component order (the .ot): the indexes of the components a defence updates.</summary>
    const byte PumpStateMachine = 6, PumpTransitionable = 7, PumpInteraction = 10;

    /// <summary>A foundation's and a tower's StateMachine and Transitionable, in their component order.</summary>
    const byte SpotStateMachine = 11, SpotTransitionable = 12;

    const uint VirtualOnFullLife = Stat.VirtualOnFullLife;

    /// <summary>How many monsters one lane sends in a normal map (scaled by pack size &amp; Blightheart sub-waves).</summary>
    public const int BaseMonstersPerLane = 50;

    /// <summary>Boss-only lanes (Atlas Notable Blightspawn) send repeated Unique Blight Bosses (4 per lane by default).</summary>
    public const int BossOnlyLaneCount = 4;

    /// <summary>How many monsters one lane of a Blighted and of a Blight-ravaged map sends, over the whole time of the
    /// encounter, and in how many waves [estimated].</summary>
    const int BlightedMonstersPerLane = 120, RavagedMonstersPerLane = 150, BlightedWaves = 10;

    /// <summary>The last wave of a Blighted map's lane is out this many seconds before the time is up.</summary>
    const double LastWaveMargin = 2;

    /// <summary>The build phase: 20 s (606 frames) before the first wave starts unless skipped via Fast-Forward (0x0264). A retail
    /// 3.30.0e defence showed a 20.0 s timer in its HUD snapshot and counted down 20 s; the older 758 frames (25 s) was the
    /// first monster of one official defence. ESTIMATED for 3.29.3d: no 3.29 countdown capture. Not a const (it was 758
    /// on main): a compiled mod reads the current value instead of one inlined at its build.</summary>
    public static readonly int BuildFrames = 606;

    /// <summary>The spawn interval per lane, in frames (scaled by Immune Response / Teal Oil spawn rate).</summary>
    public const int FirstLaneFrames = 9, OtherLaneFrames = 22;

    /// <summary>Base Blighted / Blight-ravaged encounter duration in seconds (300s = 5 minutes, reduced by Teal Oil).</summary>
    public const double BaseBlightedDurationSeconds = 300.0;

    // Separate the additional Blightheart wave from the ordinary spawns.
    const int AdditionalWaveDelayFrames = 60;

    /// <summary>The foundations and the towers on them go 44 frames after the defence ends.</summary>
    public const int FoundationsGoFrames = 44;

    static readonly (int Frame, int State, int Value, int Transition)[] PumpTimeline =
    [
        (4, PumpBuildStep, 1, -1), (7, PumpBuildStep, 2, -1), (10, PumpBuildStep, 3, -1), (13, PumpBuildStep, 4, -1), (16, PumpBuildStep, 5, -1),
        (19, PumpBuildStep, 6, -1), (22, PumpBuildStep, 7, -1), (25, PumpBuildStep, 8, -1), (28, PumpBuildStep, 9, -1), (28, PumpNextPath, 1, 2),
        (43, PumpActivated, 2, -1), (58, PumpNextPath, 0, -1), (BuildFrames - 22, -1, 0, 3),
    ];

    /// <summary>Starting resource (710 standard; higher for 20-portal Blighted / Blight-ravaged maps).</summary>
    public const uint StartResource = 710, BlightedStartResource = 1200, UberBlightedStartResource = 1500;

    /// <summary>Fallback pump durability when BlightBalancePerLevel isn't loaded.</summary>
    public const int MapDurability = 10, BlightedMapDurability = 20;

    public const int RaiseSteps = 9;
    const double TowerInterval = 1.0;
    const int PumpReach = 4;
    const string StateKey = "Blight", NoPumps = "[]";

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    const double SaveEvery = 5;

    /// <summary>Instances currently affected by Fungal Horizons' Blightreach buff (BuffDefinitions 2512).</summary>
    static readonly Store<InstanceState, object> BlightreachInstances = new();
    static readonly object BlightreachMarker = new();

    public readonly Store<InstanceState, Run> Runs = new();

    /// <summary>
    /// Reads the instance's authoritative area stats WITHOUT double-counting Atlas passives
    /// (<c>AreaLeagueStats</c> in Atlas.cs adds AtlasStats on top of MapModsOf which already returns KeptAreaStats).
    /// </summary>
    public static IReadOnlyDictionary<uint, int> AreaStats(Player player)
    {
        if (player.Instance?.KeptAreaStats is { Count: > 0 } kept) return kept;
        if (MapModsOf(player) is { } mods && mods.Stats.Count > 0) return mods.Stats;
        return AreaLeagueStats(player);
    }

    /// <summary>Starting Blight tower resource scaled by portal count: 710 floor for 4 or fewer portals,
    /// scaling linearly to 1246 at 10 portals (matching retail MapWorldsDunes 9 lanes / 10 portals).</summary>
    static uint StartResourceFor(Defence d, BlightLayout.Plan plan)
    {
        if (d.UberBlighted) return UberBlightedStartResource;
        if (d.Blighted) return BlightedStartResource;
        int portals = Math.Max(plan.Lanes.Count, d.LanePortals.Count);
        return portals <= 4 ? StartResource : (uint)Math.Round(StartResource + (portals - 4) * (536.0 / 6.0));
    }

    const byte LanePending = 0;

    /// <summary>Whether lane <paramref name="lane"/> has a spawn portal currently open: the defence is Running and
    /// the lane has begun spawning (first monster emerged) but has not finished its quota. The HUD shows
    /// <c>LanePortalActive</c> for every lane during Running, so this narrows the Delirium pause radius to lanes that
    /// are actually delivering monsters; a timed-out lane sets LaneSpawned to its target and stops pausing.</summary>
    static bool LanePortalOpenLocked(Defence d, int lane) =>
        d.Phase == Phase.Running
        && d.LaneSpawned.GetValueOrDefault(lane) is var spawned
        && spawned > 0 && spawned < LaneTargetCount(d, lane);

    public bool IsActivePause(Player player)
    {
        if (player.Instance is not { } instance || !Runs.TryGetValue(instance, out var run)) return false;
        var at = player.Walk.Position(AreaTime(player));
        // ESTIMATED: estimate the enlarged portal radius (100 cells) until the retail boundary is measured.
        const int pauseRadius = 100;
        lock (run.Gate)
            foreach (var defence in run.Defences)
                lock (defence)
                {
                    if (defence.Phase != Phase.Running || defence.Plan is not { } plan) continue;
                    for (int i = 0; i < plan.Lanes.Count; i++)
                    {
                        if (!LanePortalOpenLocked(defence, i)) continue;
                        var end = plan.Lanes[i].End;
                        long dx = at.X - (long)end.X, dy = at.Y - (long)end.Y;
                        if (dx * dx + dy * dy <= pauseRadius * pauseRadius) return true;
                    }
                }
        return false;
    }

    /// <summary>GameEvents.MapOpening: claims "Blight", handles <c>AtlasNode 144</c> (<c>BlightedMap</c>, <c>0xf0bc</c>),
    /// validates <c>MapFragmentMods.__col8</c> fragments on Blighted/Blight-ravaged maps, resolves <c>MapKey.Area</c>,
    /// disables Atlas passives (<c>UsesAtlas = false</c>) and boss options, and enforces <c>map_item_level_override</c>.</summary>
    public static void OnMapOpening(MapOpening request)
    {
        if (request.Campaign) return;
        request.HandledContent.Add(Content);

        var maps = request.Slots.Where(s => s.IsMap).ToList();
        MapDevice.Slot? blightedSlot = null;
        foreach (var s in maps)
            if (s.Mods.Any(m => (BlightTables.InfectedMapModHash != 0 && m.Hash == BlightTables.InfectedMapModHash)
                || (BlightTables.UberInfectedMapModHash != 0 && m.Hash == BlightTables.UberInfectedMapModHash)))
            {
                blightedSlot = s;
                break;
            }
        bool blightedByOpening = request.Opening is { } curOpening
            && (curOpening.Mods.Get(Stat.IsBlightedMap) > 0 || curOpening.Mods.Get(Stat.IsUberBlightedMap) > 0);
        bool hasBlighted = blightedSlot is not null || blightedByOpening;

        if (request.Target == BlightTables.BlightedMapNodeHash && !hasBlighted)
        {
            request.Opening = null;
            request.Reason = "Place a Blighted or Blight-ravaged Map in this device.";
            return;
        }
        if (!hasBlighted) return;

        if (maps.Count > 1)
        {
            request.Opening = null;
            request.Reason = "Only one map can be activated at a time.";
            return;
        }

        if (BlightTables.AllowedBlightedFragments.Count > 0)
        {
            foreach (var extra in request.Slots)
            {
                if (extra.IsMap) continue;
                if (!BlightTables.AllowedBlightedFragments.Contains(extra.BaseRow))
                {
                    request.Opening = null;
                    request.Reason = $"{extra.Name} cannot be used with a Blighted Map.";
                    return;
                }
            }
        }

        MapDevice.Slot? mapSlotOpt = blightedSlot ?? (maps.Count > 0 ? maps[0] : (MapDevice.Slot?)null);
        if (mapSlotOpt is not { } mapSlot)
        {
            // Direct Opening without slots (e.g., synthetic test opening): preserve Area, disable Atlas & BossOption, apply level override.
            if (request.Opening is { } synthetic)
            {
                int ov = synthetic.Mods.Get(Stat.MapItemLevelOverride);
                request.Opening = synthetic with
                {
                    Area = synthetic.Area with { UsesAtlas = false, Level = ov > 0 ? ov : synthetic.Area.Level },
                    BossOption = 0,
                };
            }
            return;
        }

        var atlas = MapDevices.Atlas;
        MapDevice.MapArea? resolvedArea = null;
        if (mapSlot.SourceItem?.MapKey?.Area is ushort keyArea && keyArea != 0 && atlas?.ByHash16(keyArea) is { } keyLayout)
            resolvedArea = new MapDevice.MapArea(keyLayout.Hash16, keyLayout.Id, keyLayout.Name, Math.Max(1, atlas.TierOf(mapSlot.TypeHash) ?? 1));
        else if (MapDevices.AreaOf(mapSlot.TypeHash) is { } legacyArea)
            resolvedArea = legacyArea;
        else if (request.Target != BlightTables.BlightedMapNodeHash && request.Opening?.Area is { } existing
            && (atlas is null || atlas.ByHash16(existing.Hash16) is not { RequiresSpecificItem: true }))
            resolvedArea = existing;
        else if (atlas?.Layouts.Where(l => !l.RequiresSpecificItem).ToList() is { Count: > 0 } normalLayouts)
        {
            var picked = normalLayouts[AreaRng(request.Player).Next(normalLayouts.Count)];
            resolvedArea = new MapDevice.MapArea(picked.Hash16, picked.Id, picked.Name, Math.Max(1, atlas.TierOf(mapSlot.TypeHash) ?? 1));
        }
        else if (request.Opening?.Area is { } fallbackArea)
            resolvedArea = fallbackArea;

        if (resolvedArea is null)
        {
            request.Opening = null;
            request.Reason = "No area is available for this Blighted Map.";
            return;
        }

        var mods = MapDevices.ModsOf(request.Slots, ItemsFor(request.Player).Mods);
        int tier = atlas?.TierOf(mapSlot.TypeHash) ?? resolvedArea.Tier;
        int levelOverride = mods.Get(Stat.MapItemLevelOverride);
        int level = levelOverride > 0 ? levelOverride : MapDevice.MapLevel(Math.Max(1, tier));
        var area = resolvedArea with
        {
            Tier = Math.Max(1, tier),
            UsesAtlas = false,
            Level = level,
        };
        request.Opening = new MapDevice.Opening(area, mods, mapSlot.BaseRow)
        {
            BossOption = 0,
            ContentData = BlightedMapRules.Remember(mods),
        };
        request.Reason = "";
    }

    static double Frames(int frames) => frames * Program.FrameMs / 1000.0;
    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    internal static List<Player> Members(Player player)
    {
        var members = InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance) && Current(c)).ToList();
        if (!members.Contains(player) && Current(player)) members.Insert(0, player);
        return members;
    }

    public static byte LevelOf(Player player)
    {
        int overrideLvl = AreaStats(player).GetValueOrDefault(Stat.MapItemLevelOverride);
        if (overrideLvl > 0) return (byte)Math.Clamp(overrideLvl, 1, 100);
        return (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
    }

    static bool Framed(Player player) => player.Area.Owned && player.Connection.WorldOutput.Started;

    internal static Task Shared(Player player, Func<Player, Task> send) => TryShared(player, async member =>
    {
        var delivery = send(member);
        // The chest and encounter callbacks also pass creates through the Task-only delegate.
        if (delivery is Task<bool> admitted) return await admitted;
        await delivery;
        return true;
    });

    /// <summary>Publish once through a live framed viewer, then to each viewer still on direct output.
    /// A rejected frame write leaves the next framed viewer free to try.</summary>
    internal static async Task<bool> TryShared(Player player, Func<Player, Task<bool>> send)
    {
        if (player.Instance is not { } instance) return false;
        var peers = instance.PlayersSnapshot;
        bool scoped = Program.ViewOf.Value is not null;
        bool accepted = false, framedAccepted = false;
        HashSet<Player>? rejected = null;
        // AreaDelta.Add installs the shared create before the frame flushes. RecordDirect can then reuse it.
        for (int pass = 0; pass < 2; pass++)
        for (int i = -1; i < peers.Length; i++)
        {
            var member = i < 0 ? player : peers[i];
            if (i >= 0 && member == player || member.Instance != instance || !Current(member)
                || !member.CanPublishToArea || member.Connection.WorldOutput.Closed) continue;
            bool framed = !scoped && Framed(member);
            if (pass == 0 && !framed) continue;
            if (framed && (framedAccepted || rejected?.Contains(member) == true)) continue;
            // A viewer can join frames during a direct write, before that write is available for replay.
            // Once a direct send succeeds, catch up each such viewer on the existing object sequence.
            // A new broadcast create would replace it and forget the viewers who already got their copy.
            bool catchUp = framed && accepted;
            bool delivered;
            try
            {
                if (catchUp) Program.ViewOf.Value = member;
                delivered = await send(member);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                or OperationCanceledException || e is InvalidOperationException
                && (!Current(member) || member.Connection.WorldOutput.Closed)) { delivered = false; }
            finally { if (catchUp) Program.ViewOf.Value = null; }
            if (!delivered)
            {
                if (pass == 0) (rejected ??= []).Add(member);
                continue;
            }
            accepted = true;
            if (framed && !catchUp) framedAccepted = true;
            if (pass == 0) break;
        }
        return accepted;
    }

    static Task Update(Player player, uint id, Func<byte[]> make, string log) => Shared(player, member => SendWorldRecord(member, id, make(), log));
    static Task Remove(Player player, uint id, string log) => Shared(player, member => SendWorldRemoval(member, id, log));

    static bool IsOutputFailure(Player member, Exception e) =>
        e is IOException or SocketException or ObjectDisposedException
        || ((e is OperationCanceledException or InvalidOperationException)
            && (member.LeavingArea || Program.OutputEnded(member)
                || member.Connection.Ended?.Task.IsCompleted == true));

    static async Task Tell(Player player, Func<byte[]> make, string log)
    {
        foreach (var member in Members(player))
        {
            try { await Send(member, make(), log); }
            catch (Exception e) when (IsOutputFailure(member, e)) { }
        }
    }

    static async Task RegisterType(Player player, int row, byte level, string log)
    {
        bool added;
        lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((row, level));
        if (!added) return;
        foreach (var member in Members(player))
        {
            member.Connection.SentMonsterTypes.TryAdd(((ushort)row, level), 0);
            try { await Send(member, InstanceEntities.MonsterTypes([((ushort)row, level)], preload: 0), log); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    // ---- The instance's defences, kept with the instance ----------------------------------------------------------------------

    public void OnPlayerHit(Player player, uint targetId, SpawnedMonster target, double now)
    {
        if (!target.TemporaryStats.ContainsKey(BlightTowers.PetrifiedStatsKey) || Of(player) is not { } run) return;
        lock (run.Gate)
            foreach (var defence in run.Defences)
                if (BlightTowers.RecordPetrifyHit(defence, targetId, target, now)) break;
    }

    Run? Of(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (Runs.TryGetValue(instance, out var run)) return run;
        if (!instance.ContentState.TryGetValue(StateKey, out var text) || text == NoPumps) return null;
        try { return Runs.GetValue(instance, _ => Restore(player, text)); }
        catch (JsonException e)
        {
            Console.WriteLine($"[blight] {player.Layout.Id}: the saved defences cannot be read ({e.Message}); the instance starts them anew");
            instance.ContentState.TryRemove(StateKey, out _);
            return null;
        }
    }

    public bool AllPumpsDefended(Player player)
    {
        if (Of(player) is not { } run) return false;
        lock (run.Gate)
            return run.Defences.Count > 0 && run.Defences.All(defence => defence.Phase == Phase.Won);
    }

    /// <summary>Whether an area can hold a pump defence (either an eligible map/campaign area whose generated level places a BlightPump).</summary>
    public bool MayHaveDefence(Player player) =>
        Of(player) is not null
        || (EligibleArea(player)
            && (MapDevices.IsMapArea(player.Layout.Hash) || (player.Layout.Level?.RoomObjects.Any(o => o.Type == PumpObject) ?? false)));

    Run? Place(Player player)
    {
        if (player.Instance is null) return null;
        var pumps = player.Layout.Level?.RoomObjects.Where(o => o.Type == PumpObject && !player.Layout.InFeatureArea(o.X, o.Y))
            .Select(o => (o.X, o.Y, o.Rotation)).ToList() ?? [];
        var stats = AreaStats(player);
        bool blighted = stats.GetValueOrDefault(Stat.IsUberBlightedMap) > 0 || stats.GetValueOrDefault(Stat.IsBlightedMap) > 0;
        if (pumps.Count == 0)
        {
            if (blighted)
            {
                var center = player.Layout.Near((player.Layout.GridW / 2, player.Layout.GridH / 2));
                pumps.Add((center.X, center.Y, 0f));
            }
            else
            {
                player.Instance.ContentState[StateKey] = NoPumps;
                return null;
            }
        }
        return Place(player, pumps);
    }

    static (int X, int Y, float Rotation) SelectSingleBlightedPump(Player player, IReadOnlyList<(int X, int Y, float Rotation)> candidates, byte level)
    {
        int cx = player.Layout.GridW / 2, cy = player.Layout.GridH / 2;
        var ordered = candidates
            .OrderBy(p => (long)(p.X - cx) * (p.X - cx) + (long)(p.Y - cy) * (p.Y - cy))
            .ToList();
        bool Walkable(int x, int y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH && player.Layout.WalkableFor(x, y, 1);
        foreach (var cand in ordered)
        {
            var probeRng = new Random(HashCode.Combine(player.Seed, cand.X, cand.Y));
            if (BlightLayout.Pick(BlightTables.Topologies, level, probeRng, blighted: true) is { } topo
                && BlightLayout.HasWay(BlightTables.Nodes, topo, (cand.X, cand.Y), Walkable, probeRng))
                return cand;
        }
        return ordered[0];
    }

    /// <summary>The instance's defences, one at each of <paramref name="pumps"/> (honoring Blighted/Uber-Blighted,
    /// single-pump selection on Blighted/Blight-ravaged maps, BlightBalancePerLevel durability, Sturdy Construction 2x,
    /// and Valdo's 1 durability).</summary>
    public Run Place(Player player, IEnumerable<(int X, int Y, float Rotation)> pumps)
    {
        byte level = LevelOf(player);
        var stats = AreaStats(player);
        bool uberBlighted = stats.GetValueOrDefault(Stat.IsUberBlightedMap) > 0 || stats.GetValueOrDefault(Stat.IsBlightedMap) >= 9;
        bool blighted = uberBlighted || stats.GetValueOrDefault(Stat.IsBlightedMap) > 0;
        var list = pumps.ToList();
        if (blighted)
        {
            if (list.Count == 0)
            {
                var center = player.Layout.Near((player.Layout.GridW / 2, player.Layout.GridH / 2));
                list.Add((center.X, center.Y, 0f));
            }
            else if (list.Count > 1)
            {
                list = [SelectSingleBlightedPump(player, list, level)];
            }
        }
        var balance = BlightTables.BalanceFor(level, blighted, uberBlighted);
        int baseDurability = balance.PumpDurability > 0 ? balance.PumpDurability : (blighted ? BlightedMapDurability : MapDurability);
        if (stats.GetValueOrDefault(Stat.MapInchorPumpHasDoubleDurability) > 0) baseDurability *= 2;
        if (stats.GetValueOrDefault(Stat.MapIchorPumpOneDurability) > 0) baseDurability = 1;
        double duration = blighted
            ? Math.Max(60.0, BaseBlightedDurationSeconds - Math.Max(0, stats.GetValueOrDefault(Stat.MapBlightedMapEncounterDurationMinusSec)))
            : 0.0;

        return Runs.GetValue(player.Instance, _ =>
        {
            var run = new Run();
            foreach (var (x, y, rotation) in list)
            {
                var d = new Defence(player.Instance.World.TakeObjectId(), (x, y), rotation, level)
                {
                    Blighted = blighted,
                    UberBlighted = uberBlighted,
                    MaxDurability = baseDurability,
                    Durability = baseDurability,
                    EncounterDuration = duration,
                };
                d.PumpStates[PumpHealth] = d.Durability;
                d.PumpStates[PumpReadyToStart] = 1;
                run.Defences.Add(d);
            }
            return run;
        });
    }

    Run Restore(Player player, string text)
    {
        var saved = JsonSerializer.Deserialize<SavedRun>(text, Json) ?? new();
        var run = new Run();
        foreach (var s in saved.Defences)
        {
            var d = new Defence(s.Pump, (s.CellX, s.CellY), s.Rotation, s.Level)
            {
                Phase = s.Phase, Durability = s.Durability, MaxDurability = s.MaxDurability, Resource = s.Resource, StartedAt = s.StartedAt,
                EndedAt = s.EndedAt, EncounterDuration = s.EncounterDuration, PumpTransition = (byte)s.PumpTransition, PumpStep = s.PumpStep,
                MonstersPerLane = s.MonstersPerLane, FirstWaveMonstersPerLane = s.FirstWaveMonstersPerLane,
                Shown = s.Shown, Blighted = s.Blighted,
                UberBlighted = s.UberBlighted, PlanSeed = s.PlanSeed, CassiaId = s.CassiaId, CassiaCell = (s.CassiaX, s.CassiaY),
                KilledCount = s.KilledCount,
                ShowLegacyMarkersOnEnter = s.ShowLegacyMarkersOnEnter,
            };
            Array.Copy(s.PumpStates, d.PumpStates, Math.Min(s.PumpStates.Length, d.PumpStates.Length));
            foreach (var p in s.Spots)
            {
                var spot = new Spot(p.Id, p.X, p.Y)
                {
                    Row = p.Row, Raising = p.Raising, Builder = p.Builder, Upgrade = p.Upgrade, NextFire = p.NextFire,
                    CounterOverride = p.CounterOverride,
                    SkillIds = p.SkillIds ?? [], EmptyActionSkillId = p.EmptyActionSkillId, TriggeredSkillIds = p.TriggeredSkillIds ?? [],
                };
                if (p.Minions is { Count: > 0 }) spot.Minions.AddRange(p.Minions);
                d.Spots[p.Id] = spot;
            }
            d.HiddenFoundations.UnionWith(s.HiddenFoundations);
            foreach (var (lane, at) in s.LaneNext) d.LaneNext[lane] = at;
            foreach (var (lane, n) in s.LaneSpawned) d.LaneSpawned[lane] = n;
            foreach (var (lane, et) in s.LaneEncounterTypes) d.LaneEncounterTypes[lane] = et;
            foreach (var (lane, rw) in s.LaneRewards) d.LaneRewards[lane] = rw;
            foreach (var (lane, n) in s.LaneExtraChests) d.LaneExtraChests[lane] = n;
#pragma warning disable CS0618 // Older saves paid one extra chest per boss lane in lane order.
            if (d.LaneExtraChests.Count == 0 && s.ExtraBossChests > 0)
                foreach (int lane in s.BossLanes.Order().Take(s.ExtraBossChests)) d.LaneExtraChests[lane] = 1;
            d.ExtraBossChests = Math.Max(s.ExtraBossChests, d.LaneExtraChests.Values.Sum());
#pragma warning restore CS0618
            d.ChestLanes.UnionWith(s.ChestLanes);
            d.BossLanes.UnionWith(s.BossLanes);
            d.BossOnlyLanes.UnionWith(s.BossOnlyLanes);
            foreach (var m in s.Monsters) d.Monsters[m.Id] = (m.Lane, m.Rarity);
            foreach (var (id, i) in s.PathIndex) d.PathIndex[id] = i;
            d.Resolved.UnionWith(s.Resolved);
            foreach (uint id in d.Monsters.Keys) if (!d.Resolved.Contains(id)) d.ActiveMonsters.Add(id);
            foreach (var c in s.Chests) d.Chests[c.Id] = c;
            foreach (var (lane, id) in s.LaneHudIds) d.LaneHudIds[lane] = id;
            foreach (var p in s.LanePortals)
            {
                d.LanePortals.Add(new LanePortalVisual
                {
                    Lane = p.Lane, X = p.X, Y = p.Y, PortalType = p.PortalType, Id = p.Id,
                    Appeared = p.Appeared, Visual = p.Visual,
                });
                if (p.Id != 0) d.LaneHudIds.TryAdd(p.Lane, p.Id);
            }
            foreach (var seg in s.PathSegments) d.PathSegments.Add(new PathSegmentVisual
            {
                Id = seg.Id, StartX = seg.StartX, StartY = seg.StartY, EndX = seg.EndX, EndY = seg.EndY,
                BeamRow = seg.BeamRow, Lanes = [.. seg.Lanes], Visual = seg.Visual, Pending = seg.Pending,
            });
            d.TowerVisuals.AddRange(s.TowerVisuals);
            foreach (var (tower, ring) in s.TowerRings) d.TowerRings[tower] = ring;
            foreach (var (id, buff) in s.StoneBuffs)
            {
                d.StoneBuffs[id] = buff;
                d.NextTowerBuffInstance = Math.Max(d.NextTowerBuffInstance, buff);
            }
            if (s.BankedLoot is not null)
                foreach (var (item, killer) in s.BankedLoot)
                {
                    d.BankedPumpLoot.Add(item);
                    if (killer is not null) d.BankedPumpKillers[item] = killer;
                }
            if (d.Phase != Phase.Ready) d.Plan = MakePlan(player, d);
            if (d.Plan is { } restoredPlan && player.Instance is { } restoredInstance)
            {
                bool invalidMarkers = d.LanePortals.Any(p => p.Lane < 0 || p.Lane >= restoredPlan.Lanes.Count
                        || p.X != restoredPlan.Lanes[p.Lane].End.X || p.Y != restoredPlan.Lanes[p.Lane].End.Y)
                    || d.PathSegments.Any(seg => seg.Lanes.Count == 0
                        || seg.Lanes.Any(lane => lane < 0 || lane >= restoredPlan.Lanes.Count));
                if (invalidMarkers)
                {
                    // Rebuild stale visuals against the plan actually restored before any tick indexes them.
                    var shown = d.LanePortals.Where(p => p.Lane >= 0 && p.Lane < restoredPlan.Lanes.Count && p.Appeared)
                        .Select(p => p.Lane).ToHashSet();
                    d.LanePortals.Clear();
                    d.LaneHudIds.Clear();
                    d.PathSegments.Clear();
                    AddLaneMarkersLocked(restoredInstance, d, restoredPlan, appeared: false,
                        pending: BlightObjectState.PathwayPendingHidden);
                    foreach (var portal in d.LanePortals)
                        if (shown.Contains(portal.Lane)) portal.Appeared = true;
                    foreach (var segment in d.PathSegments)
                        if (segment.Lanes.Any(shown.Contains)) segment.Pending = BlightObjectState.PathwayPendingShown;
                    d.ShowLegacyMarkersOnEnter = true;
                }
                // Old saves predate the lane markers: default them to already-appeared markers from the restored plan so
                // restored Building/Running defences still show their portals and pathways.
                else if (d.Phase is Phase.Building or Phase.Running
                    && d.LanePortals.Count == 0 && d.PathSegments.Count == 0)
                {
                    AddLaneMarkersLocked(restoredInstance, d, restoredPlan, appeared: true,
                        pending: BlightObjectState.PathwayPendingShown);
                    d.ShowLegacyMarkersOnEnter = true;
                }
            }
            run.Defences.Add(d);
        }
        return run;
    }

    // Snapshot the potentially large item lists only at module unload, outside the periodic tick.
    internal void SaveForReload()
    {
        foreach (var (instance, run) in Runs)
            Save(instance, run, includeLoot: true);
    }

    static void Save(Player player, Run run)
    {
        if (player.Instance is { } instance) Save(instance, run, includeLoot: false);
    }

    static void Save(InstanceState instance, Run run, bool includeLoot)
    {
        var saved = new SavedRun();
        lock (run.Gate)
            foreach (var d in run.Defences)
                lock (d)
                    saved.Defences.Add(new SavedDefence
                    {
                        Pump = d.Pump, CassiaId = d.CassiaId, CassiaX = d.CassiaCell.X, CassiaY = d.CassiaCell.Y,
                        CellX = d.Cell.X, CellY = d.Cell.Y, Rotation = d.Rotation, Level = d.Level, Blighted = d.Blighted,
                        UberBlighted = d.UberBlighted, Shown = d.Shown, Phase = d.Phase, Durability = d.Durability,
                        MaxDurability = d.MaxDurability, PumpTransition = d.PumpTransition, PumpStep = d.PumpStep,
                        MonstersPerLane = d.MonstersPerLane, FirstWaveMonstersPerLane = d.FirstWaveMonstersPerLane,
                        PlanSeed = d.PlanSeed, Resource = d.Resource, StartedAt = d.StartedAt,
                        EndedAt = d.EndedAt, EncounterDuration = d.EncounterDuration,
                        KilledCount = d.KilledCount, PumpStates = [.. d.PumpStates],
                        ShowLegacyMarkersOnEnter = d.ShowLegacyMarkersOnEnter,
                        Spots = [.. d.Spots.Values.Select(s => new SavedSpot
                        {
                            Id = s.Id, X = s.X, Y = s.Y, Row = s.Row, Raising = s.Raising, Builder = s.Builder,
                            SkillIds = [.. s.SkillIds], EmptyActionSkillId = s.EmptyActionSkillId, TriggeredSkillIds = [.. s.TriggeredSkillIds],
                            Upgrade = s.Upgrade, NextFire = s.NextFire, Minions = [.. s.Minions],
                            CounterOverride = s.CounterOverride,
                        })],
                        HiddenFoundations = [.. d.HiddenFoundations],
                        LaneNext = new(d.LaneNext), LaneSpawned = new(d.LaneSpawned), LaneEncounterTypes = new(d.LaneEncounterTypes),
                        LaneRewards = new(d.LaneRewards), LaneExtraChests = new(d.LaneExtraChests),
#pragma warning disable CS0618 // A reload can also return to the previous module.
                        ExtraBossChests = d.ExtraBossChests,
#pragma warning restore CS0618
                        ChestLanes = [.. d.ChestLanes],
                        BossLanes = [.. d.BossLanes], BossOnlyLanes = [.. d.BossOnlyLanes],
                        PathIndex = new(d.PathIndex), Resolved = [.. d.Resolved],
                        Monsters = [.. d.Monsters.Select(m => new SavedMonster { Id = m.Key, Lane = m.Value.Lane, Rarity = m.Value.Rarity })],
                        Chests = [.. d.Chests.Values],
                        LanePortals = [.. d.LanePortals.Select(p => new LanePortalVisual
                        {
                            Lane = p.Lane, X = p.X, Y = p.Y, PortalType = p.PortalType, Id = p.Id, Appeared = p.Appeared, Visual = p.Visual,
                        })],
                        LaneHudIds = new(d.LaneHudIds),
                        PathSegments = [.. d.PathSegments.Select(seg => new PathSegmentVisual
                        {
                            Id = seg.Id, StartX = seg.StartX, StartY = seg.StartY, EndX = seg.EndX, EndY = seg.EndY,
                            BeamRow = seg.BeamRow, Lanes = [.. seg.Lanes], Visual = seg.Visual, Pending = seg.Pending,
                        })],
                        TowerVisuals = [.. d.TowerVisuals], TowerRings = new(d.TowerRings),
                        StoneBuffs = new(d.StoneBuffs),
                        BankedLoot = includeLoot && d.BankedPumpLoot.Count > 0
                            ? [.. d.BankedPumpLoot.Select(i => (i, d.BankedPumpKillers.GetValueOrDefault(i)))] : null,
                    });
        instance.ContentState[StateKey] = JsonSerializer.Serialize(saved, Json);
    }

    // ---- Showing the defences ---------------------------------------------------------------------------------------------------

    public async Task Enter(Player player)
    {
        var run = Of(player) ?? Place(player);
        if (run is null) return;
        await BlightCassia.SyncAnointingMigration(player);
        bool autoPumpFlag = ClientHasQuestFlag(player, BlightTables.QuestFlagIds.Received)
            || ClientHasQuestFlag(player, BlightTables.QuestFlagIds.Complete)
            || ClientHasQuestFlag(player, BlightTables.QuestFlagIds.AnointingUnlocked);
        List<Defence> defences;
        lock (run.Gate) defences = [.. run.Defences];
        bool changed = false;
        foreach (var d in defences)
        {
            bool first, showMarkers;
            List<SpotView> spots;
            List<BlightChestState> chests;
            lock (d)
            {
                first = !d.Shown;
                showMarkers = first || d.ShowLegacyMarkersOnEnter;
                if (d.ShowLegacyMarkersOnEnter) changed = true;
                d.ShowLegacyMarkersOnEnter = false;
                d.Shown = true;
                spots = [.. d.Spots.Values.Select(View)];
                chests = [.. d.Chests.Values];
            }
            if (first)
            {
                changed = true;
                // A Blighted map's 20 lanes take 0.1 to 0.2 s to lay: while the area loads, not at the click.
                if (d.Blighted && d.Phase == Phase.Ready)
                {
                    d.PlanSeed = HashCode.Combine(player.Seed, d.Cell.X, d.Cell.Y);
                    d.Laid = MakePlan(player, d);
                }
                await ShowPump(player, d);
                await BlightCassia.SpawnNearPump(player, d, Members);
                foreach (var spot in spots) await ShowSpot(player, d, spot);
            }
            else
            {
                // Register existing wild Cassia in late-joining or returning player's Npcs dictionary.
                await BlightCassia.SpawnNearPump(player, d, Members);
            }
            if (showMarkers) await ShowLaneMarkers(player, d);
            if (autoPumpFlag || d.Blighted || d.UberBlighted || d.CassiaId == 0)
                await BlightCassia.EnsurePumpLeagueFlag(player);
            foreach (var chest in chests)
                await BlightChests.ShowChest(player, chest, Shared, Members);
            bool running, activeEnv;
            uint resource;
            double buildLeft;
            lock (d)
            {
                running = d.Phase != Phase.Ready; activeEnv = d.Phase is Phase.Building or Phase.Running; resource = d.Resource;
                buildLeft = d.Phase == Phase.Building ? d.StartedAt + Frames(BuildFrames) - AreaTime(player) : 0;
            }
            if (running)
            {
                await Send(player, InstanceBlight.Resource(resource), $"0x026a Blight resource {resource}");
                await SendHudSnapshotTo(player, d, AreaTime(player));
                if (buildLeft >= 1) await Send(player, BuildTimer(buildLeft), BuildTimerLog(buildLeft));
            }
            if (activeEnv)
            {
                AreaEnvironments.EnsureState(player, BlightEnvironmentKey, (BlightEnvironmentRow, BlightEnvironmentBlendSeconds));
                await AreaEnvironments.Sync(player, "0x00df Blight encounter environment (joiner)");
            }
        }
        if (changed) Save(player, run);
    }

    static SpotView View(Spot s) => new(s.Id, s.X, s.Y, s.Row, s.Raising, s.Upgrade);

    async Task ShowPump(Player player, Defence d)
    {
        byte[] blob;
        lock (d) blob = PumpBlob(d);
        uint type = InstanceEntities.ObjectTypeHash(PumpObject);
        await Shared(player, member => SendWorldCreate(member, d.Pump, () => InstanceEntities.CreateObject(d.Pump, type, blob),
            $"Blight pump 0x{d.Pump:x} at {d.Cell}", wake: true, awaitBirth: false));
    }

    /// <summary>The variety of a BlightTowers row (the foundation for row 0), when its create can be written.</summary>
    static MonsterCatalog.Variety? VarietyOf(int row) =>
        BlightTables.Towers.ElementAtOrDefault(row) is { Variety: >= 0 } t && Monsters.Find(t.Variety.ToString()) is { Supported: true, StateMachine: not null } v ? v : null;

    static (List<GrantedSkill> Skills, ushort[] TierSkills, ushort EmptyActionId, ushort[] TriggeredTierSkills) BuildTowerSkills(
        Player player, MonsterCatalog.Variety variety, byte level)
    {
        var skills = new List<GrantedSkill>();
        var tierSkills = new ushort[4];
        ushort emptyActionId = 0;
        var triggeredTierSkills = new ushort[4];
        if (variety.GrantedEffects is not { Count: > 0 } effects) return (skills, tierSkills, emptyActionId, triggeredTierSkills);
        var catalog = SkillsFor(player);
        ushort nextId = 0x4100; // Disjoint from player gem skill IDs (0x0103..0x0142) and PR #1618 lifted monster kit IDs (0x4000..0x401f).
        foreach (int effectRow in effects)
        {
            if (catalog.FindByRow(nextId, effectRow, level) is not { } granted) continue;
            skills.Add(granted);
            string effectId = catalog.EffectId(effectRow) ?? "";
            int tier = effectId.EndsWith("_buff3", StringComparison.Ordinal) ? 3
                : effectId.EndsWith("_buff2", StringComparison.Ordinal) ? 2
                : effectId.EndsWith("_buff1", StringComparison.Ordinal) ? 1 : 0;

            if (effectId.StartsWith("EmptyAction", StringComparison.Ordinal))
            {
                if (emptyActionId == 0) emptyActionId = granted.Id;
            }
            else if (effectId == "BlightTowerLightningStormTriggered")
                Array.Fill(triggeredTierSkills, granted.Id);
            else if (effectId.Contains("FreezeProjectile", StringComparison.Ordinal)
                || effectId.Contains("TowerFireball", StringComparison.Ordinal))
            {
                // Child projectile skills for EmptyAction* towers (Freezebolt & Fireball Mk I..III), dispatched via S→C 0x01ce triggered: true.
                if (triggeredTierSkills[tier] == 0) triggeredTierSkills[tier] = granted.Id;
            }
            else if (!effectId.StartsWith("GeometrySpellBlightTowerFireballExplode", StringComparison.Ordinal)
                && !effectId.EndsWith("Triggered", StringComparison.Ordinal))
            {
                if (tierSkills[tier] == 0) tierSkills[tier] = granted.Id;
            }
            nextId++;
        }
        // Fill higher empowering tiers from lower tiers when a tower only has a single base skill (e.g. Empowering Mk I..III).
        for (int t = 1; t < 4; t++)
        {
            if (tierSkills[t] == 0) tierSkills[t] = tierSkills[t - 1];
            if (triggeredTierSkills[t] == 0) triggeredTierSkills[t] = triggeredTierSkills[t - 1];
        }
        // Only keep EmptyActionSkillId for combo towers that actually dispatch a child triggered projectile (Fireball/Freezebolt),
        // not towers like LightningStormTower whose primary tiered skills (BlightTowerLightningStorm[_buff1..3]) fire directly.
        if (triggeredTierSkills[0] == 0 || variety.Id == "Metadata/Monsters/LeagueBlight/BlightTowerLightningStormRank4") emptyActionId = 0;
        return (skills, tierSkills, emptyActionId, triggeredTierSkills);
    }

    async Task ShowSpot(Player player, Defence d, SpotView spot)
    {
        if (VarietyOf(spot.Row) is not { } variety) return;
        byte level = d.Level;
        await RegisterType(player, variety.Row, level, $"0x0020 monster type {variety.Id}@{level}");
        bool done;
        lock (d) done = d.Phase is Phase.Won or Phase.Lost;
        var states = SpotStates(variety, spot, done);
        var (skills, tierSkills, emptyActionId, triggeredTierSkills) = spot.Row > 0
            ? BuildTowerSkills(player, variety, level)
            : ([], [], (ushort)0, []);
        if (skills.Count > 0)
            lock (d)
                if (d.Spots.TryGetValue(spot.Id, out var liveSpot))
                {
                    liveSpot.SkillIds = tierSkills;
                    liveSpot.EmptyActionSkillId = emptyActionId;
                    liveSpot.TriggeredSkillIds = triggeredTierSkills;
                }
        uint life = (uint)Math.Max(1, Monsters.BaseLife(variety, level) ?? 1);
        var blob = new MonsterObject(spot.X, spot.Y, life, variety.ComponentsOrBase, StateMachine: states, TransitionState: variety.TransitionStates,
            Team: 0, Skills: skills.Count > 0 ? skills : null, Stats: [(Stat.MaximumLife, (int)life)]) { LifeData = variety.LifeData }.Blob();
        uint type = InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level));
        await Shared(player, member => SendWorldCreate(member, spot.Id, () => InstanceEntities.CreateObject(spot.Id, type, blob),
            $"Blight {variety.Name} 0x{spot.Id:x}", wake: true, awaitBirth: false));
        if (done) return;
        // A defence that ended during the create sent encounter_done before a client had the object: send it again.
        lock (d)
            if (d.Phase is not (Phase.Won or Phase.Lost) || !d.Spots.ContainsKey(spot.Id)) return;
        states = SpotStates(variety, spot, done: true);
        await Update(player, spot.Id, () => InstanceEntities.StateMachineUpdate(spot.Id, SpotStateMachine, states),
            $"Blight 0x{spot.Id:x} encounter_done=1");
    }

    // encounter_done (BlightTower.ot shared state) once the defence is over, so the client no longer offers the tower
    // menu; a tower still rising then stands built, never a partial step with build_pending.
    static StateMachineData SpotStates(MonsterCatalog.Variety variety, SpotView spot, bool done = false)
    {
        var s = variety.StateMachine!;
        if (done) s = s.Set("encounter_done", 1);
        if (spot.Row == 0) return s;
        int step = spot.Raising;
        if (!done && step is > 0 and < RaiseSteps)
            return s.Set("show_segments", step).Set("building", 1).Set("build_pending", 1);
        return s.Set("show_segments", 8).Set("building", spot.Upgrade ? 0 : 1).Set("show_effects", 1).Set("tower_active", 1);
    }

    // ---- Lane portals and pathways on the minimap ------------------------------------------------------------------------------

    const double LanePathPieceLength = 10; // cells: MiscBeams' BlightPathVariation base length (100 / 10 per cell)
    const double LanePathMinTurnCosine = 0.7; // break a beam where the lane turns more than ~45 degrees

    static int PortalTypeFor(int encounterTypeRow) => BlightWaves.ImmuneFamilyOf(encounterTypeRow) switch
    {
        TowerFamily.Cold => 1,
        TowerFamily.Lightning => 2,
        TowerFamily.Physical => 3,
        TowerFamily.Minion => 4,
        TowerFamily.Fire => 5,
        _ => 0,
    };

    /// <summary>Allocates the lane-end portals and pathway beams from the plan. Pathway pieces are pre-created hidden
    /// (pending 1) so each root can grow in when its lane opens; a portal is created when its root appears.</summary>
    async Task CreateLaneMarkers(Player player, Defence d)
    {
        if (d.Plan is not { } plan || player.Instance is not { } instance) return;
        lock (d)
        {
            if (d.LanePortals.Count > 0 || d.PathSegments.Count > 0) return;
            AddLaneMarkersLocked(instance, d, plan, appeared: false, pending: BlightObjectState.PathwayPendingHidden);
        }
        await ShowLaneMarkers(player, d);
    }

    static void AddLaneMarkersLocked(InstanceState instance, Defence d, BlightLayout.Plan plan,
        bool appeared, int pending)
    {
        var junctions = JunctionCells(plan.Lanes);
        var byEdge = new Dictionary<((int X, int Y) A, (int X, int Y) B), PathSegmentVisual>();
        for (int lane = 0; lane < plan.Lanes.Count; lane++)
        {
            var end = plan.Lanes[lane].End;
            uint portalId = instance.World.TakeObjectId();
            d.LanePortals.Add(new LanePortalVisual
            {
                Lane = lane,
                X = end.X,
                Y = end.Y,
                PortalType = PortalTypeFor(d.LaneEncounterTypes.GetValueOrDefault(lane, -1)),
                Id = portalId,
                Appeared = appeared,
                Visual = BlightObjectState.PortalOpen,
            });
            d.LaneHudIds.TryAdd(lane, portalId);
            foreach (var (from, to) in SplitLanePath(plan.Lanes[lane].Path, junctions))
            {
                var key = OrderedEdge(from, to);
                if (!byEdge.TryGetValue(key, out var segment))
                {
                    segment = new PathSegmentVisual
                    {
                        Id = instance.World.TakeObjectId(),
                        StartX = from.X,
                        StartY = from.Y,
                        EndX = to.X,
                        EndY = to.Y,
                        BeamRow = BlightPathwayObject.FirstBeamRow + (d.PathSegments.Count % 10),
                        Visual = BlightObjectState.PathwayInactive,
                        Pending = pending,
                    };
                    byEdge[key] = segment;
                    d.PathSegments.Add(segment);
                }
                if (!segment.Lanes.Contains(lane)) segment.Lanes.Add(lane);
            }
        }
    }

    /// <summary>Path-tree cells where lanes meet, split or end; pieces break there so shared trunks deduplicate and
    /// beams join at branch points instead of one lane's chord passing through another lane's junction.</summary>
    static HashSet<(int X, int Y)> JunctionCells(IReadOnlyList<BlightLayout.Lane> lanes)
    {
        var neighbours = new Dictionary<(int X, int Y), HashSet<(int X, int Y)>>();
        void Add((int X, int Y) a, (int X, int Y) b)
        {
            if (!neighbours.TryGetValue(a, out var set)) neighbours[a] = set = [];
            set.Add(b);
        }
        foreach (var lane in lanes)
            for (int i = 0; i + 1 < lane.Path.Count; i++)
            {
                Add(lane.Path[i], lane.Path[i + 1]);
                Add(lane.Path[i + 1], lane.Path[i]);
            }
        return [.. neighbours.Where(kv => kv.Value.Count != 2).Select(kv => kv.Key)];
    }

    static ((int X, int Y) A, (int X, int Y) B) OrderedEdge((int X, int Y) from, (int X, int Y) to) =>
        (from.X, from.Y).CompareTo((to.X, to.Y)) <= 0 ? (from, to) : (to, from);

    static IEnumerable<((int X, int Y) From, (int X, int Y) To)> SplitLanePath(IReadOnlyList<(int X, int Y)> path,
        IReadOnlySet<(int X, int Y)> junctions)
    {
        if (path.Count < 2) yield break;
        int start = 0;
        while (start < path.Count - 1)
        {
            int end = start + 1;
            while (end + 1 < path.Count)
            {
                // Stop at a junction before extending: checking only after advancing let a straight run pass through a
                // shared junction, so the next lane no longer shared an edge with it to deduplicate the trunk.
                if (junctions.Contains(path[end])) break;
                long dx = path[end + 1].X - path[start].X, dy = path[end + 1].Y - path[start].Y;
                if (dx * dx + dy * dy > LanePathPieceLength * LanePathPieceLength + 0.01) break;
                long ax = path[end].X - path[start].X, ay = path[end].Y - path[start].Y;
                long bx = path[end + 1].X - path[end].X, by = path[end + 1].Y - path[end].Y;
                double al = Math.Sqrt((double)(ax * ax + ay * ay)), bl = Math.Sqrt((double)(bx * bx + by * by));
                if (al > 0 && bl > 0 && (ax * bx + ay * by) / (al * bl) < LanePathMinTurnCosine) break;
                end++;
            }
            if (path[start] != path[end]) yield return (path[start], path[end]);
            start = end;
        }
    }

    /// <summary>Sends creates for the portal/pathway objects saved on the defence (first entry, Start, or a restore).
    /// Hidden pathway pieces are pre-created pending 1; portals exist only once their lane's root appeared.</summary>
    async Task ShowLaneMarkers(Player player, Defence d)
    {
        List<LanePortalVisual> portals;
        List<PathSegmentVisual> segments;
        lock (d)
        {
            if (d.LanePortals.Count == 0 && d.PathSegments.Count == 0) return;
            portals = [.. d.LanePortals.Where(p => p.Appeared)];
            segments = [.. d.PathSegments];
        }
        foreach (var portal in portals)
        {
            uint id = portal.Id;
            int x = portal.X, y = portal.Y, lane = portal.Lane, type = portal.PortalType, visual = portal.Visual;
            await Shared(player, member => SendWorldCreate(member, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BlightPortalObject.TypePath),
                    new BlightPortalObject(x, y, 0, type, visual).Blob()),
                $"Blight portal 0x{id:x} lane {lane} at ({x},{y})", wake: true, awaitBirth: false));
        }
        foreach (var segment in segments)
        {
            uint id = segment.Id;
            int sx = segment.StartX, sy = segment.StartY, ex = segment.EndX, ey = segment.EndY;
            int beamRow = segment.BeamRow, visual = segment.Visual, pending = segment.Pending;
            await Shared(player, member => SendWorldCreate(member, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BlightPathwayObject.TypePath),
                    new BlightPathwayObject(sx, sy, ex, ey, (ushort)beamRow, visual, pending).Blob()),
                $"Blight pathway 0x{id:x} ({sx},{sy})->({ex},{ey}) pending {pending}", wake: true, awaitBirth: false));
        }
    }

    /// <summary>Lane roots grow out while the pump builds and the fight runs: at <c>StartedAt + lane.Delay</c> its
    /// portal opens and any pathway pieces not yet shown switch pending 1 → 2 (the .ot appear animation and minimap
    /// icon). Shared trunk pieces and the foundations along them appear with the first lane that uses them. The lane's
    /// waves still start at <c>StartedAt + BuildFrames + lane.Delay</c>.</summary>
    async Task UpdateLaneRoots(Player player, Defence d, double now, bool broadcastHud = true)
    {
        if (d.Plan is not { } plan) return;
        List<LanePortalVisual> portals = [];
        List<PathSegmentVisual> segments = [];
        List<SpotView> spots = [];
        lock (d)
        {
            if (d.Phase is not (Phase.Building or Phase.Running) || player.Instance is not { } instance) return;
            foreach (var portal in d.LanePortals)
            {
                if (portal.Lane < 0 || portal.Lane >= plan.Lanes.Count || portal.Appeared
                    || now + 1e-6 < d.StartedAt + plan.Lanes[portal.Lane].Delay) continue;
                portal.Appeared = true;
                portals.Add(portal);
                foreach (var segment in d.PathSegments)
                {
                    if (segment.Pending == BlightObjectState.PathwayPendingShown || !segment.Lanes.Contains(portal.Lane)) continue;
                    segment.Pending = BlightObjectState.PathwayPendingShown;
                    segments.Add(segment);
                }
            }
            foreach (int i in d.HiddenFoundations.Count > 0 ? d.HiddenFoundations.Order().ToList() : [])
            {
                if (now + 1e-6 < d.StartedAt + plan.FoundationDelays.ElementAtOrDefault(i)) continue;
                d.HiddenFoundations.Remove(i);
                if (i >= plan.Foundations.Count) continue;
                var (x, y) = plan.Foundations[i];
                var spot = new Spot(instance.World.TakeObjectId(), x, y);
                d.Spots[spot.Id] = spot;
                d.Towers = null;
                spots.Add(View(spot));
            }
        }
        foreach (var portal in portals)
        {
            uint id = portal.Id;
            int x = portal.X, y = portal.Y, lane = portal.Lane, type = portal.PortalType, visual = portal.Visual;
            await Shared(player, member => SendWorldCreate(member, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BlightPortalObject.TypePath),
                    new BlightPortalObject(x, y, 0, type, visual).Blob()),
                $"Blight portal 0x{id:x} lane {lane} at ({x},{y})", wake: true, awaitBirth: false));
        }
        foreach (var segment in segments)
        {
            uint id = segment.Id;
            int visual = segment.Visual, pending = segment.Pending;
            await Update(player, id, () => InstanceEntities.StateMachineUpdate(id, BlightObjectState.PathwayStateMachineIndex,
                BlightObjectState.PathwayStates(visual, pending)), $"Blight pathway 0x{id:x} pending {pending}");
        }
        foreach (var spot in spots) await ShowSpot(player, d, spot);
        if (portals.Count > 0)
        {
            List<InstanceBlight.BlightLaneHud> laneUpdates = [];
            bool newStaggeredLane = false;
            lock (d)
            {
                var seen = new HashSet<int>();
                foreach (var portal in portals)
                {
                    if (!seen.Add(portal.Lane)) continue;
                    if (plan.Lanes[portal.Lane].Delay > 0) newStaggeredLane = true;
                    laneUpdates.Add(BuildLaneHudLocked(d, portal.Lane, now));
                }
            }
            if (broadcastHud && laneUpdates.Count > 0) await BroadcastLaneUpdates(player, laneUpdates);
            if (newStaggeredLane) await BlightCassia.Say(player, BlightCassia.NewLaneVoice, Members);
        }
    }

    /// <summary>Whether all monsters of a lane came and none is left to fight. Call it with <paramref name="d"/>
    /// locked; <paramref name="fights"/> is asked about the ones not resolved yet.</summary>
    static bool LaneBeaten(Defence d, int lane, Func<uint, bool> fights) =>
        LaneTargetCount(d, lane) is > 0 and var target && d.LaneSpawned.GetValueOrDefault(lane) >= target
        && !d.Monsters.Any(m => m.Value.Lane == lane && !d.Resolved.Contains(m.Key) && fights(m.Key));

    /// <summary>Updates each pathway beam's visual state (inactive/active/complete) from the lanes that use it.</summary>
    async Task UpdateLaneMarkers(Player player, Defence d)
    {
        List<(uint Id, int Visual, int Pending)> updates = [];
        List<InstanceBlight.BlightLaneHud> activatedLanes = [];
        lock (d)
        {
            if (d.Plan is not { } plan || d.PathSegments.Count == 0) return;
            for (int lane = 0; lane < plan.Lanes.Count; lane++)
            {
                bool active = d.LaneSpawned.GetValueOrDefault(lane) > 0;
                bool complete = LaneBeaten(d, lane, _ => true);
                bool wasActive = d.ActiveLanes.Contains(lane);
                if (active && !complete)
                {
                    d.ActiveLanes.Add(lane);
                    if (!wasActive) activatedLanes.Add(BuildLaneHudLocked(d, lane, AreaTime(player)));
                }
                else d.ActiveLanes.Remove(lane);
                if (complete) d.DoneLanes.Add(lane); else d.DoneLanes.Remove(lane);
            }
            foreach (var segment in d.PathSegments)
            {
                bool anyActive = segment.Lanes.Any(d.ActiveLanes.Contains);
                bool allDone = segment.Lanes.Count > 0 && segment.Lanes.All(d.DoneLanes.Contains);
                // There is no on_state_visual_1 event in BlightPathway.ot: an active piece that becomes inactive
                // again (a shared trunk while another lane is still pending) goes through visual 3 to restore the
                // inactive icon, and visual 3 -> 2 is handled by on_state_visual_2 if that lane later starts.
                int desired = anyActive ? BlightObjectState.PathwayActive
                    : allDone || segment.Visual == BlightObjectState.PathwayActive ? BlightObjectState.PathwayComplete
                    : BlightObjectState.PathwayInactive;
                if (segment.Visual == desired) continue;
                segment.Visual = desired;
                updates.Add((segment.Id, desired, segment.Pending));
            }
        }
        foreach (var (id, visual, pending) in updates)
        {
            var states = BlightObjectState.PathwayStates(visual, pending);
            await Update(player, id, () => InstanceEntities.StateMachineUpdate(id, BlightObjectState.PathwayStateMachineIndex, states),
                $"Blight pathway 0x{id:x} visual {visual}");
        }
        if (activatedLanes.Count > 0) await BroadcastLaneUpdates(player, activatedLanes);
    }

    /// <summary>Spawns the reward chests of the lanes beaten by now.</summary>
    async Task SpawnLaneChests(Player player, Defence d, Run run, double now)
    {
        List<int> beaten;
        lock (d) beaten = [.. d.DoneLanes.Except(d.ChestLanes)];
        if (beaten.Count == 0 || !await BlightChests.SpawnLaneChests(player, d, beaten, Shared, Members)) return;
        await BroadcastHudSnapshot(player, d, now);
        Save(player, run);
    }

    /// <summary>Removes the lane portal and pathway objects when the defence ends.</summary>
    async Task RemoveLaneMarkers(Player player, Defence d)
    {
        List<uint> ids;
        lock (d)
        {
            if (d.LanePortals.Count == 0 && d.PathSegments.Count == 0) return;
            ids = [.. d.LanePortals.Select(p => p.Id), .. d.PathSegments.Select(segment => segment.Id)];
            d.LanePortals.Clear();
            d.PathSegments.Clear();
            d.ActiveLanes.Clear();
            d.DoneLanes.Clear();
        }
        foreach (uint id in ids)
            await Remove(player, id, $"Blight lane marker 0x{id:x} goes");
    }

    public static byte[] PumpBlob(Defence d)
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);
        w.I32(d.Cell.X).I32(d.Cell.Y).F32(d.Rotation).U16(1).U8(1).U8(0);
        w.Stats([(VirtualOnFullLife, 1)]).U32(0).F32(3f).U8(1);
        w.U16(0);
        Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);
        w.U8(0x40);
        new StateMachineData(d.PumpStates, 0).Write(w);
        w.U8(d.PumpTransition).U8(0).U8((byte)(d.PumpStates[PumpReadyToStart] != 0 && d.Phase == Phase.Ready ? 1 : 0)).U8(0);
        return w.ToArray();

        static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);
    }

    // ---- Telling the instance ----------------------------------------------------------------------------------------------------

    async Task SendPumpStates(Player player, Defence d, string why)
    {
        int[] states;
        lock (d) states = [.. d.PumpStates];
        await Update(player, d.Pump, () => InstanceEntities.StateMachineUpdate(d.Pump, PumpStateMachine, new StateMachineData(states, 0)), $"Blight pump 0x{d.Pump:x} {why}");
    }

    Task SendPumpTransition(Player player, Defence d, byte to)
    {
        lock (d) d.PumpTransition = to;
        return Update(player, d.Pump, () => InstanceEntities.TransitionableUpdate(d.Pump, PumpTransitionable, to), $"Blight pump 0x{d.Pump:x} Transitionable {to}");
    }

    internal static Task SendResource(Player player, Defence d)
    {
        uint total;
        lock (d) total = d.Resource;
        return Tell(player, () => InstanceBlight.Resource(total), $"0x026a Blight resource {total}");
    }

    static InstanceBlight.BlightLaneHud BuildLaneHudLocked(Defence d, int lane, double now)
    {
        uint laneId = d.LaneHudIds.TryGetValue(lane, out uint savedId) && savedId != 0 ? savedId : (uint)lane;
        int portalCount = 0;
        bool appeared = false;
        foreach (var p in d.LanePortals)
        {
            if (p.Lane != lane) continue;
            if (portalCount == 0 && p.Id != 0) laneId = p.Id;
            portalCount++;
            if (p.Appeared) appeared = true;
        }
        byte portals = (byte)Math.Clamp(portalCount, 1, byte.MaxValue);
        bool isBoss = d.BossLanes.Contains(lane);
        int encRowRaw = d.LaneEncounterTypes.TryGetValue(lane, out int er) ? er : -1;
        byte encRow = encRowRaw is >= 0 and < byte.MaxValue ? (byte)encRowRaw : InstanceBlight.NoRow;
        bool over = d.Phase is Phase.Won or Phase.Lost && now > d.EndedAt && d.Chests.Values.All(c => c.Opened);
        byte laneState = d.Phase switch
        {
            _ when over => InstanceBlight.LaneHidden,
            Phase.Won => LaneChestStateLocked(d, lane),
            Phase.Running or Phase.Lost when d.ChestLanes.Contains(lane) => LaneChestStateLocked(d, lane),
            Phase.Lost => InstanceBlight.LaneHidden,
            Phase.Building => appeared ? InstanceBlight.LanePortalInactive : LanePending,
            Phase.Running => !appeared ? LanePending
                : d.ActiveLanes.Contains(lane) || d.LaneSpawned.GetValueOrDefault(lane) > 0
                    || now >= d.LaneNext.GetValueOrDefault(lane, double.MaxValue)
                    ? InstanceBlight.LanePortalActive : InstanceBlight.LanePortalInactive,
            _ => LanePending,
        };
        byte rewardRow = InstanceBlight.NoRow;
        if (laneState is InstanceBlight.LaneChestClosed or InstanceBlight.LaneChestOpen)
        {
            string rewardId = d.LaneRewards.GetValueOrDefault(lane, "");
            int? rewardRowRaw = BlightTables.RewardTypes
                .FirstOrDefault(r => string.Equals(r.Id, rewardId, StringComparison.OrdinalIgnoreCase))?.Row;
            if (rewardRowRaw is >= 0 and < byte.MaxValue) rewardRow = (byte)rewardRowRaw.Value;
        }
        return new(laneId, laneState, portals, isBoss,
            BossActive: isBoss && laneState == InstanceBlight.LanePortalActive, encRow, rewardRow);
    }

    static List<InstanceBlight.BlightLaneHud> BuildAllLaneHudsLocked(Defence d, double now)
    {
        var lanes = new List<InstanceBlight.BlightLaneHud>();
        if (d.Plan is not { } plan) return lanes;
        for (int i = 0; i < plan.Lanes.Count; i++)
            lanes.Add(BuildLaneHudLocked(d, i, now));
        return lanes;
    }

    static byte[]? BuildHudSnapshot(Defence d, double now)
    {
        BlightLayout.Plan? plan;
        Phase phase;
        uint hp, maxHp, resource;
        float ffSeconds;
        var lanes = new List<InstanceBlight.BlightLaneHud>();
        int minX, minY, maxX, maxY;
        bool over;
        lock (d)
        {
            plan = d.Plan;
            if (plan is null) return null;
            phase = d.Phase;
            hp = (uint)Math.Max(0, d.Durability);
            maxHp = (uint)Math.Max(1, d.MaxDurability);
            resource = d.Resource;
            ffSeconds = phase == Phase.Building ? (float)Math.Max(0, (d.StartedAt + Frames(BuildFrames)) - now) : 0f;
            minX = maxX = d.Cell.X;
            minY = maxY = d.Cell.Y;
            // Nothing is left to show once the chests are open. They come just after the end.
            over = phase is Phase.Won or Phase.Lost && now > d.EndedAt && d.Chests.Values.All(c => c.Opened);
            for (int i = 0; i < plan.Lanes.Count; i++)
            {
                foreach (var (lx, ly) in plan.Lanes[i].Path)
                {
                    if (lx < minX) minX = lx; if (lx > maxX) maxX = lx;
                    if (ly < minY) minY = ly; if (ly > maxY) maxY = ly;
                }
                lanes.Add(BuildLaneHudLocked(d, i, now));
            }
        }
        byte hudState = phase switch
        {
            _ when over => InstanceBlight.StateEnded,
            Phase.Ready => InstanceBlight.StateIdle,
            Phase.Won => InstanceBlight.StateVictory,
            Phase.Lost => InstanceBlight.StateDefeat,
            _ => InstanceBlight.StateActive,
        };
        return InstanceBlight.HudSnapshot(lanes, hp, maxHp,
            minX - 24, minY - 24, maxX + 24, maxY + 24,
            resource, hudState, ffSeconds);
    }

    static byte LaneChestStateLocked(Defence d, int lane)
    {
        bool anyForLane = false;
        foreach (var chest in d.Chests.Values)
        {
            if (chest.Lane != lane) continue;
            anyForLane = true;
            if (!chest.Opened) return InstanceBlight.LaneChestClosed;
        }
        return anyForLane ? InstanceBlight.LaneChestOpen : InstanceBlight.LaneChestClosed;
    }

    /// <summary>The on-screen build countdown. Retail sends this Generic mission timer once, in the same frame as the start
    /// snapshot (3.30.0e capture: 0x016b <c>01 00000014</c>, ours 0x0163);
    /// the client counts it down by itself. 0 hides it (fast-forward).</summary>
    static byte[] BuildTimer(double seconds) =>
        InstanceTimers.MissionTimer(InstanceTimers.MissionTimerType.Generic, (uint)Math.Round(seconds));

    static string BuildTimerLog(double seconds) => $"0x0163 mission timer Blight build: {Math.Round(seconds)} s";

    static Task SendHudSnapshotTo(Player player, Defence d, double now) =>
        BuildHudSnapshot(d, now) is { } snap
            ? Send(player, snap, $"0x0269 Blight HUD snapshot (phase={d.Phase}, hp={d.Durability}/{d.MaxDurability})")
            : Task.CompletedTask;

    static Task BroadcastHudSnapshot(Player player, Defence d, double now) =>
        BuildHudSnapshot(d, now) is { } snap
            ? Tell(player, () => snap, $"0x0269 Blight HUD snapshot (phase={d.Phase}, hp={d.Durability}/{d.MaxDurability})")
            : Task.CompletedTask;

    static Task BroadcastLaneUpdates(Player player, IReadOnlyList<InstanceBlight.BlightLaneHud> lanes) =>
        lanes.Count > 0
            ? Tell(player, () => InstanceBlight.LaneUpdates(lanes), $"0x0268 Blight lane updates ({lanes.Count})")
            : Task.CompletedTask;

    static Task BroadcastAllLaneUpdates(Player player, Defence d, double now)
    {
        List<InstanceBlight.BlightLaneHud> lanes;
        lock (d) lanes = BuildAllLaneHudsLocked(d, now);
        return BroadcastLaneUpdates(player, lanes);
    }

    // ---- Starting & Fast-Forward -------------------------------------------------------------------------------------------------

    public async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (Of(player) is not { } run) return false;
        Defence? d;
        lock (run.Gate) d = run.Defences.FirstOrDefault(x => x.Pump == use.TargetId);
        if (d is null) return await BlightChests.UseChest(player, run, use, requestedAt, Shared, Members, Save,
            onChestOpened: (p, ownerDefence) =>
            {
                double t = AreaTime(p);
                bool over;
                lock (ownerDefence)
                    over = ownerDefence.Phase is Phase.Won or Phase.Lost
                        && t > ownerDefence.EndedAt
                        && ownerDefence.Chests.Values.All(c => c.Opened);
                return over ? BroadcastHudSnapshot(p, ownerDefence, t) : BroadcastAllLaneUpdates(p, ownerDefence, t);
            });
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)) return true;
        bool ready;
        lock (d) ready = d.Phase == Phase.Ready;
        if (!ready)
        {
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, current));
            return true;
        }
        int reach = Math.Max(0, StationaryCollision.Resolve(PumpObject).Size);
        if (!TryBeginObjectWalk(player, requestedAt, d.Cell.X, d.Cell.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, d.Cell.X, d.Cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: d.Pump), null,
                still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), d.Cell, reach)) return true;
            await Start(player, d);
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    /// <summary>C→S 0x0264: Fast-Forward button — skips remaining build-phase timer on any Building defence in the instance.</summary>
    public async Task<bool> FastForward(Player player, byte[] bytes)
    {
        if (Of(player) is not { } run) return false;
        double now = AreaTime(player);
        List<Defence> skipped = [];
        lock (run.Gate)
            foreach (var d in run.Defences)
                lock (d)
                {
                    if (d.Phase != Phase.Building || d.Plan is not { } plan) continue;
                    double remaining = Math.Max(0, (d.StartedAt + Frames(BuildFrames)) - now);
                    d.Phase = Phase.Running;
                    d.StartedAt -= remaining;
                    for (int lane = 0; lane < plan.Lanes.Count; lane++)
                        d.LaneNext[lane] = Math.Max(now, d.LaneNext.GetValueOrDefault(lane) - remaining);
                    skipped.Add(d);
                }
        if (skipped.Count > 0)
        {
            Save(player, run);
            foreach (var d in skipped) await BroadcastHudSnapshot(player, d, now);
            await Tell(player, () => BuildTimer(0), BuildTimerLog(0));
        }
        return skipped.Count > 0;
    }

    BlightLayout.Plan? MakePlan(Player player, Defence d)
    {
        var rng = new Random(d.PlanSeed);
        bool Walkable(int x, int y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH && player.Layout.WalkableFor(x, y, 1);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (BlightLayout.Pick(BlightTables.Topologies, d.Level, rng, d.Blighted) is not { } topology) break;
            var plan = BlightLayout.Lay(BlightTables.Nodes, topology, d.Cell, Walkable, rng);
            if (plan.Lanes.Count > 0)
            {
                d.FirstLane = plan.Lanes.Select((l, i) => (l.Delay, i)).Min().i;
                return plan;
            }
        }
        // Tight indoor Blighted maps may fail to lay the 20-portal BlightedMapTree1; fall back to standard BlightTopologies so the pump always starts.
        if (d.Blighted)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (BlightLayout.Pick(BlightTables.Topologies, d.Level, rng, blighted: false) is not { } topology) break;
                var plan = BlightLayout.Lay(BlightTables.Nodes, topology, d.Cell, Walkable, rng);
                if (plan.Lanes.Count > 0)
                {
                    d.FirstLane = plan.Lanes.Select((l, i) => (l.Delay, i)).Min().i;
                    return plan;
                }
            }
        }
        return null;
    }

    public async Task Start(Player player, Defence d)
    {
        double now = AreaTime(player);
        var stats = AreaStats(player);
        lock (d)
        {
            if (d.Phase != Phase.Ready) return;
            if (d.Laid is null) d.PlanSeed = HashCode.Combine(player.Seed, d.Cell.X, d.Cell.Y);
        }
        var laid = d.Laid ?? MakePlan(player, d);
        lock (d)
        {
            if (d.Phase != Phase.Ready) return;
            if (laid is not { } plan)
            {
                Console.WriteLine($"[blight] {player.Layout.Id}: pump 0x{d.Pump:x} at {d.Cell} has no walkable lane; the defence does not start");
                return;
            }
            d.Plan = plan;
            d.Phase = Phase.Building;
            d.Starting = true;
            d.Resource = StartResourceFor(d, plan);
            d.StartedAt = now;
            d.PumpStates[PumpReadyToStart] = 0;
            // The only state that takes the pump's own click away (its .ot), also for whoever comes in later.
            d.PumpStates[PumpReadyToBuild] = 1;
            d.PumpStates[PumpActivated] = 1;
            d.PumpStep = 0;
            int pack = Math.Max(10, 100 + stats.GetValueOrDefault(Stat.MapBlightEncounterPackSizePlusPctFinal));
            int subWaves = Math.Max(0, stats.GetValueOrDefault(Stat.MapBlightHasXSubWaves));
            int baseCount = d.UberBlighted ? RavagedMonstersPerLane
                : d.Blighted ? BlightedMonstersPerLane : BaseMonstersPerLane;
            d.MonstersPerLane = Math.Max(1, baseCount * pack / 100 + subWaves * 10);
            if (!d.Blighted && stats.GetValueOrDefault(Stat.MapGigaBlightEncounters) > 0)
            {
                d.FirstWaveMonstersPerLane = d.MonstersPerLane;
                d.MonstersPerLane += d.FirstWaveMonstersPerLane;
            }

            var laneRng = new Random(d.PlanSeed ^ 0x517cc1b7);
            int bossOnlyCount = Math.Max(0, stats.GetValueOrDefault(Stat.MapBlightHasXBossLanes));
            int extraBosses = Math.Max(0, stats.GetValueOrDefault(Stat.MapBlightUpToXAdditionalBosses));
            d.LaneEncounterTypes.Clear();
            var laneTypes = BlightWaves.PickLaneTypes(plan.Lanes.Count, bossOnlyCount, laneRng, out var bossOnly);
            d.BossOnlyLanes.Clear();
            d.BossOnlyLanes.UnionWith(bossOnly);

            d.LaneRewards.Clear();
            foreach (var (lane, reward) in BlightChests.PickLaneRewards(plan.Lanes.Count, Program.LeagueFor(player).HardMode, stats, laneRng))
                d.LaneRewards[lane] = reward;
            if (stats.GetValueOrDefault(Stat.MapBlightFaridunAdditionalSpecialLane) > 0)
            {
                // The Afarud lane takes a lane whose reward is not Blight's, so the guaranteed oil lane stays (a single lane keeps it).
                static bool Oils(string? reward) => reward is "Blight" or "HardModeBlight";
                var open = Enumerable.Range(0, plan.Lanes.Count).Where(l => !Oils(d.LaneRewards.GetValueOrDefault(l))).ToList();
                int faridunLane = BlightWaves.AddFaridunLane(laneTypes, bossOnly, open.Count > 0 ? open : [.. Enumerable.Range(0, plan.Lanes.Count)], laneRng);
                if (faridunLane >= 0 && !Oils(d.LaneRewards.GetValueOrDefault(faridunLane)))
                    d.LaneRewards[faridunLane] = bossOnly.Contains(faridunLane) ? "FaridunBossWave" : "Faridun";
            }
            foreach (var (lane, encType) in laneTypes)
                d.LaneEncounterTypes[lane] = encType;

            d.BossLanes.Clear();
            d.BossLanes.UnionWith(BlightWaves.PickBossLanes(plan.Lanes.Count, d.Level, d.Blighted, d.UberBlighted, extraBosses, d.BossOnlyLanes, laneRng));

            for (int lane = 0; lane < plan.Lanes.Count; lane++)
                d.LaneNext[lane] = now + Frames(BuildFrames) + plan.Lanes[lane].Delay;
            d.HiddenFoundations.UnionWith(Enumerable.Range(0, plan.Foundations.Count));
        }
        try
        {
            await CreateLaneMarkers(player, d);
            lock (d) if (d.Plan is { } activePlan)
            {
                uint updated = StartResourceFor(d, activePlan);
                if (updated != d.Resource) d.Resource = updated;
            }
            await SendPumpStates(player, d, "activated");
            await Update(player, d.Pump, () => InstanceEntities.ComponentUpdate(d.Pump, PumpInteraction, [0]),
                $"Blight pump 0x{d.Pump:x} InteractionAction 0");
            await UpdateLaneRoots(player, d, now, broadcastHud: false);
            await SendResource(player, d);
            await BroadcastHudSnapshot(player, d, now);
        }
        finally
        {
            lock (d) d.Starting = false;
        }
        await Tell(player, () => BuildTimer(Frames(BuildFrames)), BuildTimerLog(Frames(BuildFrames)));
        await AreaEnvironments.Set(player, BlightEnvironmentKey, BlightEnvironmentRow, BlightEnvironmentBlendSeconds,
            "0x00df Blight encounter environment");
        await BlightCassia.Say(player, BlightCassia.StartVoice, Members);
        foreach (var member in Members(player))
            await BlightCassia.GrantFlags(member, [BlightTables.QuestFlagIds.Received, BlightTables.QuestFlagIds.Started]);
        if (Of(player) is { } run) Save(player, run);
    }

    // ---- The tick --------------------------------------------------------------------------------------------------------------

    public async Task Step(Player player)
    {
        if (!Current(player) || player.Paused || Of(player) is null || !IsMonsterRunner(player)) return;
        await Tick(player, AreaTime(player));
    }

    public Task Tick(Player player) => Tick(player, AreaTime(player));

    public async Task Tick(Player player, double now)
    {
        if (Of(player) is not { } run) return;
        // the pump's area, captured before any await: the loot explosion lands there even if the player left meanwhile
        PumpArea pump = new(player.Area, player.Instance, player.Layout);
        List<Defence> defences;
        lock (run.Gate) defences = [.. run.Defences];
        foreach (var d in defences)
        {
            if (Interlocked.CompareExchange(ref d.Stepping, 1, 0) != 0) continue;
            try
            {
                Phase phase;
                bool showLegacyMarkers;
                lock (d)
                {
                    if (d.Starting) continue;
                    phase = d.Phase;
                    showLegacyMarkers = d.ShowLegacyMarkersOnEnter;
                    d.ShowLegacyMarkersOnEnter = false;
                }
                if (phase is Phase.Ready) continue;
                if (showLegacyMarkers) await ShowLaneMarkers(player, d);
                await Timeline(player, d, now);
                if (phase is Phase.Won or Phase.Lost)
                {
                    // Cleanup may have lost its last viewer before it could remove every effect.
                    if (d.TowerVisuals.Count > 0 || d.StoneBuffs.Count > 0)
                        await BlightTowerVisuals.Step(player, d, double.PositiveInfinity);
                    if (d.TowerRings.Count > 0) await BlightTowerVisuals.Rings(player, d, null, now);
                    await RemoveFoundations(player, d, now);
                    continue;
                }
                await UpdateLaneRoots(player, d, now);
                await Settle(player, d, now, pump);
                await RaiseTowers(player, d, now);
                if (d.Phase == Phase.Running)
                {
                    await Spawn(player, d, now);
                    await March(player, d, now);
                    await UpdateLaneMarkers(player, d);
                    await SpawnLaneChests(player, d, run, now);
                    await BlightTowers.StepTowers(player, d, now, Members, VarietyOf, Update);
                    await CheckEnd(player, d, now, pump);
                }
                else if (d.Phase == Phase.Building)
                {
                    await BlightTowers.StepTowers(player, d, now, Members, VarietyOf, Update);
                    if (now >= d.StartedAt + Frames(BuildFrames))
                    {
                        bool enteredRunning = false;
                        lock (d)
                        {
                            if (d.Phase == Phase.Building) { d.Phase = Phase.Running; enteredRunning = true; }
                        }
                        if (enteredRunning) await BroadcastAllLaneUpdates(player, d, now);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref d.Stepping, 0);
            }
        }
        if (now >= run.NextSave)
        {
            run.NextSave = now + SaveEvery;
            Save(player, run);
        }
    }

    async Task Timeline(Player player, Defence d, double now)
    {
        while (true)
        {
            bool changed = false;
            int transition = -1;
            lock (d)
            {
                if (d.Phase is Phase.Won or Phase.Lost || d.PumpStep >= PumpTimeline.Length || now < d.StartedAt + Frames(PumpTimeline[d.PumpStep].Frame)) break;
                int frame = PumpTimeline[d.PumpStep].Frame;
                while (d.PumpStep < PumpTimeline.Length && PumpTimeline[d.PumpStep].Frame == frame)
                {
                    var entry = PumpTimeline[d.PumpStep++];
                    if (entry.State >= 0 && d.PumpStates[entry.State] != entry.Value) { d.PumpStates[entry.State] = entry.Value; changed = true; }
                    if (entry.Transition >= 0) transition = entry.Transition;
                }
            }
            if (changed) await SendPumpStates(player, d, "timeline");
            if (transition >= 0) await SendPumpTransition(player, d, (byte)transition);
        }
    }

    /// <summary>How long a dead monster waits for its kill event; one removed without a kill has none.</summary>
    const double KillEventSeconds = 1;

    async Task Settle(Player player, Defence d, double now, PumpArea pump)
    {
        List<(uint Id, SpawnedMonster M, MonsterRarity Rarity)> leaked = [];
        lock (d)
        {
            foreach (uint id in d.ActiveMonsters)
            {
                if (d.Resolved.Contains(id)) continue;
                if (!player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0)
                {
                    // A lane's chests come with its last monster: a boss's kill has to be counted first.
                    if (d.Credited.Contains(id)
                        || !d.DeadSince.TryAdd(id, now) && now - d.DeadSince[id] >= KillEventSeconds)
                        d.Resolved.Add(id);
                    continue;
                }
                var (x, y) = m.Walk.Position(now);
                if (Math.Max(Math.Abs(x - d.Cell.X), Math.Abs(y - d.Cell.Y)) <= PumpReach) leaked.Add((id, m, d.Monsters[id].Rarity));
            }
            if (d.ActiveMonsters.Count + d.Resolved.Count > d.Monsters.Count)
                d.ActiveMonsters.RemoveAll(d.Resolved.Contains);
        }
        foreach (var (id, m, rarity) in leaked)
        {
            int loss = rarity == MonsterRarity.Unique ? BlightWaves.BossDurabilityLoss : 1;
            lock (d)
            {
                // One killed during the sends for the monsters before it reached nothing.
                if (d.Phase is Phase.Won or Phase.Lost || m.Dead || m.Life == 0 || !d.Resolved.Add(id)) continue;
                d.Durability = Math.Max(0, d.Durability - loss);
                d.PumpStates[PumpHealth] = d.Durability;
            }
            await RemoveMonster(player, id, m);
            await SendPumpStates(player, d, $"health {d.Durability}");
            await Tell(player, () => InstanceBlight.PumpDurability((byte)Math.Clamp(d.Durability, 0, byte.MaxValue)),
                $"0x0266 Blight pump durability {d.Durability}");
            if (d.Durability == 0) { await Finish(player, d, now, pump, won: false); return; }
        }
    }

    static async Task RemoveMonster(Player player, uint id, SpawnedMonster m, double delaySeconds = 0)
    {
        using (ProjectileMutation(player))
        {
            if (m.Dead || !player.Area.Monsters.ContainsKey(id)) return;
            m.Dead = true;
            m.Aggro = false;
            m.Life = 0;
            m.ActionGeneration++;
            player.Area.Monsters.Remove(id);
        }
        if (delaySeconds > 0)
        {
            await Shared(player, member =>
            {
                RemoveAfterDelay(member, id, delaySeconds, $"Blight monster 0x{id:x} leaves after animation");
                return Task.CompletedTask;
            });
        }
        else
        {
            await Remove(player, id, $"Blight monster 0x{id:x} leaves the fight");
        }
        await SendRemainingMonsters(player);
    }

    static int LaneWaveCount(Defence d, int lane, int monsters) =>
        d.BossOnlyLanes.Contains(lane) ? Math.Min(monsters, BossOnlyLaneCount) : monsters;

    static int LaneTargetCount(Defence d, int lane) =>
        LaneWaveCount(d, lane, d.FirstWaveMonstersPerLane)
        + LaneWaveCount(d, lane, d.MonstersPerLane - d.FirstWaveMonstersPerLane);

    /// <summary>When monster <paramref name="index"/> (from 0) of a Blighted map's lane comes, in seconds after the
    /// build time. The lane sends its monsters in waves, evenly from its opening until the time is up. Faster spawning
    /// (<paramref name="rate"/>) shortens the usual time. A Teal Oil has both faster spawning and less time (30% and
    /// 50 s): they are one effect, not two.</summary>
    internal static double WaveTime(double open, double duration, int total, int index, double step, double rate)
    {
        int perWave = Math.Max(1, (total + BlightedWaves - 1) / BlightedWaves), waves = (total + perWave - 1) / perWave;
        double usual = (BaseBlightedDurationSeconds - LastWaveMargin - open) / rate;
        double span = Math.Max(0, Math.Min(usual, duration - LastWaveMargin - open));
        step = Math.Min(step / rate, span / Math.Max(1, total));
        double every = waves > 1 ? (span - (perWave - 1) * step) / (waves - 1) : 0;
        return open + index / perWave * every + index % perWave * step;
    }

    async Task Spawn(Player player, Defence d, double now)
    {
        if (d.Plan is not { } plan) return;
        var rng = AreaRng(player);
        var stats = AreaStats(player);
        int astrolabe = AstrolabeTier(stats);
        int playerDamageTaken = stats.GetValueOrDefault(Stat.MapBlightMonstersDamageTakenFromPlayerSourcesPlusPctFinal);
        if (playerDamageTaken == 0 && stats.GetValueOrDefault(Stat.AtlasKeystoneCassiasPride) > 0) playerDamageTaken = -75;
        MonsterModSet? laneDamage = playerDamageTaken == 0 ? null : new([], [], new MonsterModEffects(
            new Dictionary<uint, int> { [Stat.BlightMonstersDamageTakenFromPlayerSourcesPlusPctFinal] = playerDamageTaken }));
        if (astrolabe > 0)
        {
            laneDamage ??= MonsterModSet.None;
            laneDamage = laneDamage with { Effects = laneDamage.Effects
                .Plus(MonsterModCatalog.EncounterLifeStat, astrolabe * 30)
                .Plus(Stat.DamagePlusPct, astrolabe * 20) };
        }
        // What a Soul Conduit raised belonged to no lane: no tower shot at it and it outlived the defence.
        var rareMods = laneDamage ?? MonsterModSet.None;
        rareMods = rareMods with { Effects = rareMods.Effects.Plus(Stat.MonsterRaisesAfterDeath, -1) };
        double spawnRateFactor = Math.Max(0.25, 1.0 + stats.GetValueOrDefault(Stat.MapBlightEncounterSpawnRatePlusPct) / 100.0);
        // If a Blighted/Blight-ravaged timer has elapsed (300s - Teal Oil), stop spawning new wave monsters.
        bool timedOut = d.EncounterDuration > 0 && now >= d.StartedAt + Frames(BuildFrames) + d.EncounterDuration;

        for (int lane = 0; lane < plan.Lanes.Count; lane++)
        {
            int index, encType, totalPerLane;
            bool hasBoss, bossOnly;
            lock (d)
            {
                totalPerLane = LaneTargetCount(d, lane);
                if (timedOut) { d.LaneSpawned[lane] = totalPerLane; continue; }
                if (now < d.LaneNext.GetValueOrDefault(lane) || d.LaneSpawned.GetValueOrDefault(lane) >= totalPerLane) continue;
                double baseStep = Frames(lane == d.FirstLane ? FirstLaneFrames : OtherLaneFrames);
                if (d.BossOnlyLanes.Contains(lane)) baseStep *= 4.0;
                index = d.LaneSpawned.GetValueOrDefault(lane) + 1;
                double next = d.EncounterDuration > 0
                    ? d.StartedAt + Frames(BuildFrames) + WaveTime(plan.Lanes[lane].Delay, d.EncounterDuration,
                        totalPerLane, index, baseStep, spawnRateFactor)
                    : d.LaneNext[lane] + baseStep / spawnRateFactor;
                d.LaneNext[lane] = Math.Max(next, now);
                encType = d.LaneEncounterTypes.GetValueOrDefault(lane, 0);
                hasBoss = d.BossLanes.Contains(lane);
                bossOnly = d.BossOnlyLanes.Contains(lane);
            }
            var rarity = BlightWaves.RarityFor(index, totalPerLane, hasBoss, bossOnly, rng);
            if (BlightWaves.VarietyFor(encType, lane, index, rarity) is not { } variety)
            {
                lock (d) d.LaneSpawned[lane] = totalPerLane;
                continue;
            }
            var end = plan.Lanes[lane].End;
            uint? ownedLife = rarity == MonsterRarity.Unique ? BlightWaves.ComputeBossLife(variety, d.Level, stats) : null;
            if (ownedLife is uint bossLife && astrolabe != 0)
                ownedLife = (uint)Math.Clamp(Math.Round(bossLife * (1.0 + astrolabe * 0.30)), 1, uint.MaxValue);
            // Set blight_boss=1 on Unique Blight Bosses; leave shape=null on normal/magic/rare lane monsters so
            // PR #1618 S5 MonsterStates.DefaultVisibleStates and S6 MonsterKitHooks.ApplyStateTransitions apply unhindered.
            Func<MonsterObject, MonsterObject>? bossShape = rarity == MonsterRarity.Unique && variety.StateMachine?.IndexOf("blight_boss") >= 0
                ? m => m with { StateMachine = m.StateMachine?.Set("blight_boss", 1) }
                : null;
            lock (d) d.KilledEarly.Clear();
            uint id = await SpawnMonster(player, variety, d.Level, rarity, end.X, end.Y,
                log: rarity == MonsterRarity.Unique, alone: false,
                extraMods: rarity == MonsterRarity.Rare ? rareMods : laneDamage, instanceOwned: true,
                ownedMaximumLife: ownedLife, shape: bossShape);
            if (id == 0) continue;
            // A lane monster has no home to leash back to: it walks to the pump and only stops to fight on the way
            // (poewiki Blight league). Its anchor at the lane's end walked it back there for good (CanLeashReturn).
            using (ProjectileMutation(player))
                if (player.Area.Monsters.TryGetValue(id, out var spawned)) spawned.ForgetSpawnAnchor();
            int gained = 0;
            lock (d)
            {
                d.LaneSpawned[lane] = index;
                if (index == LaneWaveCount(d, lane, d.FirstWaveMonstersPerLane))
                    d.LaneNext[lane] = Math.Max(d.LaneNext[lane], now + Frames(AdditionalWaveDelayFrames));
                d.Monsters[id] = (lane, rarity);
                d.ActiveMonsters.Add(id);
                d.SpawnedAt[id] = now;
                d.PathIndex[id] = plan.Lanes[lane].Path.Count - 1;
                if (d.KilledEarly.Contains(id)) gained = CreditLocked(player, d, id);
            }
            if (gained > 0) await SendResource(player, d);
        }
    }

    async Task March(Player player, Defence d, double now)
    {
        if (d.Plan is not { } plan) return;
        List<(uint Id, (int X, int Y) From, (int X, int Y) To)> orders = [];
        lock (d)
            foreach (uint id in d.ActiveMonsters)
            {
                var info = d.Monsters[id];
                if (d.Resolved.Contains(id) || !d.PathIndex.TryGetValue(id, out int index) || index < 0) continue;
                // Finish the current action and show any pending swing before returning to the lane.
                if (!player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0
                    || now < m.Walk.ArrivesAt || m.Busy(now)) continue;
                if (m.Aggro && !WalksOn(d, id, m, now)) continue;
                if (m.Ailments.ActionFactor(now) <= 0 || m.Effects[Stat.ActionSpeedMinusPct] >= 100) continue;
                var path = plan.Lanes[info.Lane].Path;
                var from = m.Walk.Position(now);
                if (NextLaneStep(path, index, from, now - m.Walk.ArrivesAt) is not int next) continue;
                d.PathIndex[id] = next;
                m.ActionGeneration++;
                m.Walk.Order(path[next].X, path[next].Y, now);
                orders.Add((id, from, path[next]));
            }
        foreach (var (id, from, to) in orders)
            await Update(player, id, () => InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, player.MonsterOrderFlags),
                "Blight enemy walks its lane");
    }

    /// <summary>Seconds a monster that has noticed a player stands without an action before it walks its lane on
    /// [estimated].</summary>
    const double StandingSeconds = 2;

    /// <summary>Seconds a monster fights from one place before it walks its lane on between its attacks
    /// [estimated].</summary>
    const double StandingFightSeconds = 10;

    /// <summary>Whether a monster that has noticed a player walks its lane on. One that could neither reach nor lose
    /// them stood there for good, and one that shot at them out of the towers' reach fought there for good: the
    /// defence never ended. The next attack of the first stops it again.</summary>
    static bool WalksOn(Defence d, uint id, SpawnedMonster m, double now)
    {
        if (d.WalkingOn.TryGetValue(id, out double since))
        {
            if (m.BusyUntil <= since) return true;
            d.WalkingOn.Remove(id);
        }
        double stood = Math.Max(m.Walk.ArrivesAt, d.SpawnedAt.GetValueOrDefault(id));
        bool fought = now - stood >= StandingFightSeconds;
        if (!fought && !(now - Math.Max(stood, m.BusyUntil) >= StandingSeconds)) return false;
        d.WalkingOn[id] = fought ? double.PositiveInfinity : now;
        return true;
    }

    /// <summary>Seconds a last-leg monster stands short of the pump before it is ordered on again,
    /// so one blocked by bodies is not re-ordered every tick [estimated].</summary>
    const double LastLegRetrySeconds = 1;

    /// <summary>The lane cell a monster at <paramref name="from"/> walks to next,
    /// 8 cells on from <paramref name="index"/>; null when it gets no order. On its last leg (index 0) a monster that
    /// has stood short of the pump for <see cref="LastLegRetrySeconds"/> walks on to it.</summary>
    internal static int? NextLaneStep(IReadOnlyList<(int X, int Y)> path, int index, (int X, int Y) from,
        double idleSeconds)
    {
        static bool Near((int X, int Y) a, (int X, int Y) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) < 3;
        if (path.Count == 0 || index < 0 || index == 0 && (Near(path[0], from) || !(idleSeconds >= LastLegRetrySeconds))) return null;  // NaN waits
        int next = Math.Max(0, Math.Min(index, path.Count - 1) - 8);
        while (next > 0 && Near(path[next], from)) next = Math.Max(0, next - 8);
        return next;
    }

    async Task CheckEnd(Player player, Defence d, double now, PumpArea pump)
    {
        lock (d)
            if (d.Plan is not { Lanes.Count: > 0 } plan
                || Enumerable.Range(0, plan.Lanes.Count)
                    .Any(l => d.LaneSpawned.GetValueOrDefault(l) < LaneTargetCount(d, l))
                || !d.Monsters.Keys.All(d.Resolved.Contains)) return;
        // A Blighted Map has no other monsters than the lanes' and what those summoned. They fall with the last lane,
        // as a tower's kills.
        KeyValuePair<uint, SpawnedMonster>[] summoned = !d.Blighted ? []
            : [.. pump.Area.Monsters.Where(m => m.Value.Hostile && !m.Value.Dead)];
        lock (d) summoned = [.. summoned.Where(m => !d.Monsters.ContainsKey(m.Key))];
        try { await Finish(player, d, now, pump, won: true); }
        finally
        {
            // Finish marks the defence won before it sends anything. No later tick will get another chance.
            if (summoned.Length != 0) await ClearSummons(player, pump, summoned);
        }
    }

    /// <summary>The area, instance and layout of a defence's pump, as they were when its tick started.</summary>
    readonly record struct PumpArea(GameArea Area, InstanceState Instance, AreaLayout Layout);

    static async Task ClearSummons(Player player, PumpArea pump, KeyValuePair<uint, SpawnedMonster>[] summoned)
    {
        bool Here(Player p) => Current(p) && p.CanPublishToArea && p.Instance == pump.Instance && p.Area == pump.Area;
        bool CanHit(Player p) => Here(p) && !p.RageRetired && p.PlayerLife > 0 && !p.Paused;
        bool Alive(uint id, SpawnedMonster m) => !m.Dead && m.Hostile
            && pump.Area.Monsters.TryGetValue(id, out var current) && current == m;
        static bool OutputFailure(Player p, Exception e) =>
            e is IOException or SocketException or ObjectDisposedException
            || (!Current(p) || p.Connection.WorldOutput.Closed)
                && e is OperationCanceledException or InvalidOperationException;

        // A wait can outlive the driver. Start each hit and retirement on the pump's current frame, even if
        // everyone left and a new party entered in between. Run can itself fall back to the pool on shutdown.
        Task OnPump(Func<Task> work) => pump.Area.Driven && !pump.Area.Owned
            ? pump.Instance.World.Frames.Run(() => OnPump(work)) : work();
        Player? Pick(Predicate<Player> eligible) =>
            eligible(player) ? player : Array.Find(pump.Instance.PlayersSnapshot, eligible);
        bool removedInFrame = false;
        foreach (var (id, m) in summoned)
        {
            await OnPump(async () =>
            {
                if (!Alive(id, m) || Pick(CanHit) is not { } actor) return;
                try
                {
                    await HitMonsterFromSource(actor, id, m, int.MaxValue / 4, "the end of the Blight",
                        playerSource: false, log: false);
                }
                catch (Exception e) when (OutputFailure(actor, e)) { }
            });
            await OnPump(() => Retire(id, m));
        }
        // A direct send may fail or lose its viewer. SendRemainingMonsters coalesces duplicate counts.
        if (removedInFrame) await OnPump(async () =>
        {
            var remaining = Pick(p => Here(p) && Framed(p)) ?? Pick(Here);
            if (remaining is null) return;
            try { await SendRemainingMonsters(remaining); }
            catch (Exception e) when (OutputFailure(remaining, e)) { }
        });

        async Task Retire(uint id, SpawnedMonster m)
        {
            if (!Alive(id, m)) return;
            var framed = Pick(p => Here(p) && Framed(p));
            var direct = Pick(p => Here(p) && !Framed(p));
            var viewer = framed ?? direct;
            using (viewer is null ? null : ProjectileMutation(viewer))
            {
                if (!Alive(id, m)) return;
                m.NoRewards = true;
                m.Dead = true;
                m.Aggro = false;
                m.Life = 0;
                m.ActionGeneration++;
                pump.Area.Monsters.Remove(id);
                pump.Instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            const string reason = "Blight summon leaves";
            // A viewer can start receiving frames between the snapshot and delivery. Queue one area removal
            // even if several viewers make that transition while their direct sends are pending.
            bool removedShared = false;
            void RemoveShared()
            {
                if (removedShared) return;
                pump.Area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id), reason);
                removedShared = true;
                removedInFrame = true;
            }
            if (viewer is null || framed is not null) RemoveShared();
            if (direct is null) return;

            // The first direct viewer may now be framed or gone. Check every viewer on the pump's own roster.
            var peers = pump.Instance.PlayersSnapshot;
            await SendTo(direct);
            foreach (var peer in peers)
                if (peer != direct) await SendTo(peer);

            Task SendTo(Player peer) => OnPump(async () =>
            {
                if (!Here(peer) || pump.Area.Monsters.ContainsKey(id)) return;
                if (Framed(peer))
                {
                    RemoveShared();
                    return;
                }
                var stay = peer.Registration;
                try { await SendWorldRemoval(peer, id, reason, still: () => Here(peer) && peer.Registration == stay); }
                catch (Exception e) when (OutputFailure(peer, e)) { }
            });
        }
    }

    async Task Finish(Player player, Defence d, double now, PumpArea pump, bool won)
    {
        List<(uint Id, SpawnedMonster M)> left = [];
        List<int> beaten = [];
        lock (d)
        {
            if (d.Phase is Phase.Won or Phase.Lost) return;
            // A lane whose last monster fell as the pump did was beaten all the same.
            if (!won && d.Plan is { } plan)
                beaten = [.. Enumerable.Range(0, plan.Lanes.Count).Where(lane => !d.ChestLanes.Contains(lane)
                    && LaneBeaten(d, lane, id => player.Area.Monsters.TryGetValue(id, out var m)
                        && !m.Dead && m.Life != 0))];
            d.Phase = won ? Phase.Won : Phase.Lost;
            d.EndedAt = now;
            d.PumpStates[PumpNextPath] = 0;
            d.PumpStates[PumpActivated] = 3;
            d.PumpStates[won ? PumpSuccess : PumpFail] = 1;
            foreach (var id in d.Monsters.Keys.Where(id => !d.Resolved.Contains(id)).ToArray())
            {
                d.Resolved.Add(id);
                if (player.Area.Monsters.TryGetValue(id, out var m)) left.Add((id, m));
            }
            d.ActiveMonsters.Clear();
        }
        try
        {
            if (won) BlightChests.BankPumpUniques(player, d);
            await BlightTowers.CleanupDefence(player, d, Members);
            await MarkSpotsDone(player, d);
            foreach (var (id, m) in left)
            {
                bool sentFailed = false;
                if (!won && m.States is { } cur && cur.IndexOf("encounter_failed") >= 0 && m.Variety is { } v)
                {
                    var comps = v.ComponentsOrBase;
                    int smIdx = -1;
                    for (int cIdx = 0; cIdx < comps.Count; cIdx++)
                        if (comps[cIdx] == "StateMachine") { smIdx = cIdx; break; }
                    if (smIdx >= 0)
                    {
                        var failed = cur.Set("encounter_failed", 1);
                        m.States = failed;
                        await Update(player, id, () => InstanceEntities.StateMachineUpdate(id, (byte)smIdx, failed),
                            $"Blight monster 0x{id:x} encounter_failed=1");
                        sentFailed = true;
                    }
                }
                await RemoveMonster(player, id, m, delaySeconds: sentFailed ? 0.6 : 0);
            }
            await RemoveLaneMarkers(player, d);
            await SendPumpStates(player, d, won ? "success" : "fail");
            await SendPumpTransition(player, d, 4);
            // Before the HUD goes out: it shows the lanes whose chests have come.
            if (!won) await BlightChests.SpawnLaneChests(player, d, beaten, Shared, Members);
            await BroadcastAllLaneUpdates(player, d, now);
            await Tell(player, () => InstanceBlight.EncounterState(won ? InstanceBlight.StateVictory : InstanceBlight.StateDefeat),
                $"0x0267 Blight encounter {(won ? "victory" : "defeat")}");
        }
        // the phase is already final, so no later tick gets here again: a failed send above must not keep the bank
        finally { await BlightChests.BurstPumpLoot(player, d, pump.Area, pump.Instance, pump.Layout); }
        var stats = AreaStats(player);
        var members = Members(player);
        if (won)
        {
            await BlightChests.SpawnVictoryChests(player, d, Shared, Members);
            // Fungal Horizons: grant Blightreach buff (BuffDefinitions 2512) so remaining map drops convert to Blighted maps!
            if (stats.GetValueOrDefault(Stat.MapBlightTouchedBuffOnBlightEncounterComplete) > 0 && player.Instance is { } inst)
            {
                BlightreachInstances.AddOrUpdate(inst, BlightreachMarker);
                foreach (var member in members)
                {
                    ushort buffInst = member.NextBuff++;
                    if (buffInst == 0) buffInst = member.NextBuff++;
                    await SendWorldRecord(member, member.Id, InstanceEntities.AddBuff(member.Id, buffInst, BlightTowers.BlightreachBuffRow),
                        "0x01c1 Fungal Horizons Blightreach buff 2512");
                }
            }
            var winFlags = new List<string>
            {
                BlightTables.QuestFlagIds.Success,
                BlightTables.QuestFlagIds.Complete,
                BlightTables.QuestFlagIds.QuestComplete,
                BlightTables.QuestFlagIds.AnointingUnlocked,
            };
            if (d.Level >= 68) winFlags.Add(BlightTables.QuestFlagIds.EndgameUnlocked);
            foreach (var member in members)
            {
                await BlightCassia.EnsureAnointingLeagueFlag(member);
                if (ClientHasQuestFlag(member, BlightTables.QuestFlagIds.Tutorial))
                    await SetQuestFlags(member, [BlightTables.QuestFlagIds.Tutorial], on: false);
                await BlightCassia.GrantFlags(member, winFlags);
            }
        }
        else
        {
            foreach (var member in members) await BlightCassia.GrantFlags(member, [BlightTables.QuestFlagIds.Failed]);
        }
        uint cassiaId;
        lock (d) cassiaId = d.CassiaId;
        if (cassiaId != 0)
        {
            foreach (var member in members)
            {
                if (member.TalkingTo == cassiaId && !member.Closed && !member.LeavingArea)
                    await Send(member, InstanceNpcs.Talk(member.TalkingTo), $"0x0084 Cassia 0x{cassiaId:x}: options refreshed");
            }
        }
        await BlightCassia.Say(player, won ? BlightCassia.VictoryVoice : BlightCassia.FailureVoice, Members);
        if (Of(player) is { } run)
        {
            bool anyActive = false;
            lock (run.Gate)
                foreach (var other in run.Defences)
                    lock (other)
                        if (other.Phase is Phase.Building or Phase.Running) { anyActive = true; break; }
            if (!anyActive)
                await AreaEnvironments.Clear(player, BlightEnvironmentKey, -BlightEnvironmentBlendSeconds,
                    "0x00df clear Blight encounter environment", fallbackRows: [BlightEnvironmentRow]);
            Save(player, run);
        }
    }

    /// <summary>Clears the defence's ground a moment after it ends, won or lost: the empty foundations and the towers.
    /// Templar Ingenuity's salvaged towers are chests of their own and stay
    /// (<see cref="BlightChests.SpawnVictoryChests"/>).</summary>
    async Task RemoveFoundations(Player player, Defence d, double now)
    {
        List<(uint Id, int Row)> go;
        lock (d)
        {
            if (now < d.EndedAt + Frames(FoundationsGoFrames)) return;
            go = [.. d.Spots.Select(s => (s.Key, s.Value.Row))];
            d.Spots.Clear();
            if (go.Count > 0) d.Towers = null;
        }
        foreach (var (id, row) in go)
            await Remove(player, id, $"Blight {(row > 0 ? "tower" : "foundation")} 0x{id:x} goes");
        if (go.Count > 0 && Of(player) is { } run) Save(player, run);
    }

    // ---- Kills, Damage Scaling & Drops -------------------------------------------------------------------------------------------

    /// <summary>GameEvents.OutgoingDamage: applies Sturdy Construction's increased damage taken to lane monsters.</summary>
    public DamagePacket OnOutgoingDamage(Player player, IReadOnlyDictionary<uint, int> playerStats, SpawnedMonster target, DamagePacket rolled)
    {
        if (Of(player) is not { } run) return rolled;
        bool isBlightMonster = false;
        lock (run.Gate)
            foreach (var d in run.Defences)
                lock (d)
                    if (d.Monsters.ContainsKey(target.ObjectId)) { isBlightMonster = true; break; }
        if (!isBlightMonster) return rolled;

        var stats = AreaStats(player);
        int sturdyTakePct = stats.GetValueOrDefault(Stat.MapBlightMonstersTakePlusPctDamage);
        return sturdyTakePct == 0 ? rolled : rolled.Scale(Math.Max(0.1, 1.0 + sturdyTakePct / 100.0));
    }

    /// <summary>GameEvents.Drops: scales Blight monster drops (Atlas IIQ + Scarab of Invigoration), banks the drops for
    /// the pump's loot explosion, drops anointed items on bosses (if stat active), and converts maps under
    /// Blightreach.</summary>
    public void OnDrops(DropRoll roll)
    {
        var player = roll.Player;
        var inst = player.Instance;
        if (inst is null) return;

        // 1. Fungal Horizons Blightreach buff: convert dropped regular maps into Blighted Maps for the rest of the area.
        if (BlightreachInstances.TryGetValue(inst, out _))
        {
            var stats = AreaStats(player);
            int convPct = stats.GetValueOrDefault(Stat.MapDropChanceToConvertToBlightMapPct);
            int chance = convPct > 0 ? convPct : 100;
            bool blooming = stats.GetValueOrDefault(Stat.MapBlightMapsDropAsUberBlightMaps) > 0;
            bool randomAnoints = stats.GetValueOrDefault(Stat.MapBlightedMapsDropWithRandomAnoints) > 0;
            var modCatalog = ItemsFor(player).Mods;
            roll.Changes.Add((drop, rng) =>
            {
                if (!CurrencyEffects.IsMap(drop.Item, drop.Type) || rng.Next(100) >= chance) return [drop];
                bool uber = blooming && drop.Item.ItemLevel >= 81;
                return [drop with { Item = BlightChests.MakeBlightedMap(drop.Item, uber, randomAnoints, rng, modCatalog) }];
            });
        }

        // 2. Blight defence monster drop scaling & lootsplosion banking.
        if (Of(player) is not { } run) return;
        Defence? owner = null;
        int enhanced = 0;
        lock (run.Gate)
            foreach (var d in run.Defences)
                lock (d)
                    if (global::Game.MonsterOwnedBy(player, roll.Monster, id => d.Monsters.ContainsKey(id)))
                    {
                        owner = d;
                        enhanced = d.EnhancedMonsters.GetValueOrDefault(roll.Monster.ObjectId);
                        break;
                    }
        if (owner is null) return;

        var areaStats = AreaStats(player);
        int monsterIiq = areaStats.GetValueOrDefault(Stat.MapBlightMonsterItemQuantityPlusPct);
        if (monsterIiq > 0) roll.Quantity *= 1.0 + monsterIiq / 100.0;
        int astrolabe = AstrolabeTier(areaStats);
        double astrolabeReward = 1.0 + astrolabe * 0.25;
        roll.Quantity *= astrolabeReward;
        roll.Rarity *= astrolabeReward;
        if (enhanced > 0)
        {
            roll.Quantity *= 1 + enhanced * (LootConstants.Get("blight.enhanced_monster.quantity_multiplier", 1.5) - 1);
            roll.Rarity *= 1 + enhanced * (LootConstants.Get("blight.enhanced_monster.rarity_multiplier", 1.5) - 1);
        }
        // Blight bosses drop X anointed items (map_blight_bosses_drop_X_anointed_items).
        if (roll.Monster.Rarity == MonsterRarity.Unique)
        {
            int anointedDrops = areaStats.GetValueOrDefault(Stat.MapBlightBossesDropXAnointedItems);
            if (anointedDrops > 0)
            {
                var rng = AreaRng(player);
                for (int i = 0; i < anointedDrops; i++)
                    if (BlightAnointing.RollRandomAnointedJewellery(player, owner.Level, rng) is { } jew)
                        roll.Made.Add(jew);
            }
        }
        roll.AddPlacing(drops => BankPumpLoot(owner, drops, player));
    }

    /// <summary>Banks every drop of a Blighted monster killed while the defence runs, for the pump's loot explosion
    /// (<see cref="BlightChests.BurstPumpLoot"/>); nothing drops at the corpse. poewiki Blight (game content):
    /// "Completing or failing a Blight encounter will cause items that would have dropped from defeated Blighted
    /// monsters to drop from the pump in a loot explosion."</summary>
    public static void BankPumpLoot(Defence owner, List<ItemDrops.Drop> drops, Player? killer)
    {
        lock (owner)
        {
            if (owner.Phase != Phase.Running) return;
            foreach (var drop in drops)
            {
                owner.BankedPumpLoot.Add(drop.Item);
                if (killer?.Character.Name is { } name) owner.BankedPumpKillers[drop.Item] = name;
            }
            drops.Clear();
        }
    }

    [Obsolete("Blight credits kills through GameEvents.Kill.")]
    public async Task Killed(KillContext kill)
    {
        if (Credit(kill) is { } paid) await SendResource(kill.Player, paid);
    }

    /// <summary>A kill (the player's, a minion's or a tower's): grants its Blight resource, counts it and rolls a
    /// Blightspawn boss's extra chest, all with the kill itself. Returns the defence whose resource grew.</summary>
    internal Defence? Credit(KillContext kill)
    {
        var player = kill.Player;
        if (Of(player) is not { } run) return null;
        uint id = kill.Monster.ObjectId;
        lock (run.Gate)
        {
            foreach (var d in run.Defences)
                lock (d)
                    if (d.Monsters.ContainsKey(id)) return CreditLocked(player, d, id) > 0 ? d : null;
            foreach (var d in run.Defences)
                lock (d)
                    if (d.Phase == Phase.Running) d.KilledEarly.Add(id);
        }
        return null;
    }

    static int CreditLocked(Player player, Defence d, uint id)
    {
        if (!d.Credited.Add(id)) return 0;
        var (lane, rarity) = d.Monsters[id];
        // Counted here: the lane's chests spawn as soon as its last monster is dead.
        if (rarity == MonsterRarity.Unique && AreaRng(player).Next(100) < AreaStats(player)
                .GetValueOrDefault(Stat.MapBlightBossesHavePctChanceToAddAdditionalReward))
        {
            d.LaneExtraChests[lane] = d.LaneExtraChests.GetValueOrDefault(lane) + 1;
#pragma warning disable CS0618 // Keep the aggregate visible to compiled mods.
            d.ExtraBossChests++;
#pragma warning restore CS0618
        }
        var balance = BlightTables.BalanceFor(d.Level, d.Blighted, d.UberBlighted);
        var resource = balance.KillResource.Count > 0 ? balance.KillResource : BlightTables.KillResource;
        int gained = (int)rarity < resource.Count ? resource[(int)rarity] : 0;
        d.Resource += (uint)gained;
        d.KilledCount++;
        return gained;
    }

    // ---- Towers ----------------------------------------------------------------------------------------------------------------

    public async Task<bool> Build(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceBlight.TowerBuildLength) return true;
        var (target, row) = InstanceBlight.ReadTowerBuild(bytes);
        if (Of(player) is not { } run) return false;
        Defence? d = null;
        lock (run.Gate)
            foreach (var x in run.Defences)
                lock (x)
                    if (x.Spots.ContainsKey(target)) { d = x; break; }
        if (d is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        var tables = BlightTables.Towers;
        if (row >= tables.Count || VarietyOf((int)row) is null) return true;
        var stats = AreaStats(player);
        var wanted = tables[(int)row];
        // Enforce BlightTowersPerLevel MinLevel (Chilling/Flame lvl 1, Minion lvl 6, Shocking lvl 11, Empowering/Seismic lvl 15)
        // unless map_can_have_underlevelled_blight overrides it.
        if (wanted.MinLevel > d.Level && stats.GetValueOrDefault(Stat.MapCanHaveUnderlevelledBlight) <= 0)
            return true;

        long cost = ComputeBlightTowerCost(
            wanted.Cost, stats.GetValueOrDefault(Stat.MapBlightTowerCostPlusPct),
            stats.GetValueOrDefault(Stat.MapBlightTowerCostDoubled) > 0 ? 1 : 0);
        uint counterStat = BlightTowers.CounterOverrideStat(wanted.Id);
        bool counterOverride = counterStat != 0 && global::Game.CharacterPlayerStats(player).GetValueOrDefault(counterStat) > 0;
        uint oldId;
        SpotView built;
        Spot upgradedSpot;
        lock (d)
        {
            if (!d.Spots.TryGetValue(target, out var spot)) return true;
            var current = tables[spot.Row];
            if (d.Phase is not (Phase.Building or Phase.Running) || spot.Raising != 0 || !current.Next.Contains((int)row) || d.Resource < cost) return true;
            d.Resource -= (uint)cost;
            oldId = spot.Id;
            d.Spots.Remove(oldId);
            d.Towers = null;
            spot.Upgrade = spot.Row > 0;
            spot.Row = (int)row;
            spot.Builder = CharacterName(player);
            spot.Seismic = null;
            spot.CounterOverride = counterOverride;
            spot.Raising = spot.Upgrade ? RaiseSteps : 1;
            spot.SkillIds = [];
            spot.EmptyActionSkillId = 0;
            spot.TriggeredSkillIds = [];
            spot.EmpowerBuffInstance = 0;
            spot.EmpowerBuffTier = 0;
            spot.Id = player.Instance.World.TakeObjectId();
            d.Spots[spot.Id] = spot;
            built = View(spot);
            upgradedSpot = spot;
        }
        await BlightTowers.DismissSpotMinions(player, d, upgradedSpot);
        await SendResource(player, d);
        await ShowSpot(player, d, built);
        await Remove(player, oldId, $"Blight 0x{oldId:x} replaced by tower 0x{built.Id:x}");
        await BlightCassia.GrantFlags(player, [BlightTables.QuestFlagIds.TowerBuilt]);
        Save(player, run);
        return true;
    }

    /// <summary>Every foundation and tower left gets encounter_done = 1 when the defence ends (no more building or
    /// upgrading); a tower still rising stands built, in the live state too, so no later raising step reopens its
    /// construction.</summary>
    async Task MarkSpotsDone(Player player, Defence d)
    {
        List<(SpotView View, MonsterCatalog.Variety Variety)> spots = [];
        lock (d)
            foreach (var spot in d.Spots.Values)
            {
                spot.Raising = 0;
                if (VarietyOf(spot.Row) is { } variety) spots.Add((View(spot), variety));
            }
        foreach (var (view, variety) in spots)
        {
            var states = SpotStates(variety, view, done: true);
            await Update(player, view.Id, () => InstanceEntities.StateMachineUpdate(view.Id, SpotStateMachine, states),
                $"Blight 0x{view.Id:x} encounter_done=1");
        }
    }

    async Task RaiseTowers(Player player, Defence d, double now)
    {
        List<(SpotView View, MonsterCatalog.Variety Variety)> raising = [];
        lock (d)
        {
            // MarkSpotsDone stood every tower at the end: a step now would reopen construction (as a loss in this
            // tick's Settle could).
            if (d.Phase is Phase.Won or Phase.Lost) return;
            foreach (var spot in d.Spots.Values.Where(s => s.Raising != 0))
                if (VarietyOf(spot.Row) is { } variety) raising.Add((View(spot), variety));
        }
        foreach (var (view, variety) in raising)
        {
            StateMachineData states;
            lock (d)
            {
                if (d.Phase is Phase.Won or Phase.Lost) return;
                if (!d.Spots.TryGetValue(view.Id, out var spot) || spot.Raising != view.Raising) continue;
                states = SpotStates(variety, View(spot));
                spot.Raising = view.Raising < RaiseSteps ? view.Raising + 1 : 0;
                if (spot.Raising == 0)
                {
                    spot.NextFire = now + TowerInterval;
                    d.Towers = null;
                }
            }
            await Update(player, view.Id, () => InstanceEntities.StateMachineUpdate(view.Id, SpotStateMachine, states),
                $"Blight tower 0x{view.Id:x} raising {view.Raising}/{RaiseSteps}");
        }
    }

    /// <summary>Clears static Blightreach instance state on module unload.</summary>
    public static void ClearBlightreach() => BlightreachInstances.Clear();

    /// <summary>Whether Fungal Horizons' Blightreach buff is currently active in <paramref name="instance"/>.</summary>
    public static bool HasBlightreach(InstanceState? instance) => instance is not null && BlightreachInstances.TryGetValue(instance, out _);
}
