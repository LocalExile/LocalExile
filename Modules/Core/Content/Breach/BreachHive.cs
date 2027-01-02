using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageType = GameServer.Core.World.DamageType;
using GameServer.Data.Terrain.Generation;
using static GameServer.Modules.Breach.BreachTables;

namespace GameServer.Modules.Breach;

/// <summary>
/// In-map Established Breach Hive encounter (<c>BrequelHiveEncounter</c>, <c>brequel_established.arm</c>,
/// <c>Rulesets#165 EstablishedBrequelEncounterRules</c> &amp; <c>#166 BrequelBarrierRules</c>):
/// Ailith defense (<c>ChayulaFarmerWild</c> / <c>BrequelStabiliser</c>), destructible Hive walls (<c>BrequelBlocker</c>),
/// breakable spawners (<c>BrequelSpawner</c> + <c>BrequelSpawnerCover</c>), wave progression (<c>brequelfort-*</c>),
/// all 10 Ailith encounter skills (<c>BrequelEncounterSkills</c> + <c>BrequelSkillObject</c>), Hive chests,
/// Hiveblood/Wombgift/Hivebrain Gland rewards, and Breach Scarabs (Hive &amp; Incensed Swarm).
/// </summary>
public sealed class BreachHive
{
    internal BreachEncounter? Unstable { get; set; }
    const string StateKey = "Breach.Hive";
    const uint RollSalt = 0x48495645;
    /// <summary>A map Hive's waves: 6 to 8 (3.27 Keepers guides: "4-5 waves in Acts and 6-8 in maps"); Protracted Siege
    /// adds its waves on top. The roll inside the range is ESTIMATED (uniform).</summary>
    const int MapWavesMin = 6, MapWavesMax = 8;
    /// <summary>Campaign Hive waves: Act 6 runs 4–5 waves (retail 2_6_13 observed 5); Act 7+ scales to 5–7 waves
    /// (retail 2_7_11 observed 7). The roll inside each range is ESTIMATED (uniform).</summary>
    const int Act6WavesMin = 4, Act6WavesMax = 5;
    const int Act7PlusWavesMin = 5, Act7PlusWavesMax = 7;

    static (int Min, int Max) CampaignWaveRange(string areaId) =>
        CampaignActOf(areaId) >= 7 ? (Act7PlusWavesMin, Act7PlusWavesMax) : (Act6WavesMin, Act6WavesMax);

    static int CampaignActOf(string areaId)
    {
        if (ClientTables.TableOrNull("WorldAreas") is { Count: > 0 } areas
            && areas.First("Id", areaId)?.IntOrNull("Act") is int act and > 0)
            return act;
        if (areaId.StartsWith("2_", StringComparison.Ordinal))
        {
            int sep = areaId.IndexOf('_', 2);
            if (sep > 2 && int.TryParse(areaId.AsSpan(2, sep - 2), out int parsed))
                return parsed;
        }
        return 6;
    }
    /// <summary>Ailith's health: 20 segments, one lost per hit (3.27 Keepers guides) [community data].</summary>
    public const int MaxAilithHits = 20;
    /// <summary>The waves advance on kills, not on time: a wave's kills before the next one starts. ESTIMATED.</summary>
    public static int KillsForWave(int wave) => 14 + 3 * Math.Max(1, wave);
    const double WaveSpawnInterval = 2.5;

    /// <summary>A wave's kills with <paramref name="active"/> rifts open: each rift past the first two adds a quarter, so
    /// burning more walls and covers before the defence makes the waves bigger ("Break more walls = harder waves, more
    /// monsters, more rewards", 3.27 Hive guides). The share is ESTIMATED.</summary>
    public static int KillsForWave(int wave, int active) =>
        (int)Math.Round(KillsForWave(wave) * (1 + 0.25 * Math.Max(0, active - MinActiveSpawners)));
    /// <summary>The rifts the defence opens even when no cover was burnt before it. ESTIMATED.</summary>
    const int MinActiveSpawners = 2;
    /// <summary>A burnt spawner's purple flame wave: it destroys every wall within 7.5 m (3.27.0c: "destroying all walls
    /// within a 7.5 metre radius"; 10 units a metre, 250/23 units a cell) and chains to the spawners it reaches.</summary>
    const double SpawnerFlameRadius = 75 / (250.0 / 23);
    /// <summary>How close a player walks to burn a wall or a spawner's cover down before the defence: 150 units
    /// (ExecuteGEAL 164, the BrequelBlocker burn: radius 150), in cells.</summary>
    const double WallBurnRadius = 150 / (250.0 / 23) * BurningAuraScale, CoverBurnRadius = WallBurnRadius;
    /// <summary>The burning aura's size: BreachRighteousFire.ao is drawn for 150 units (MiscAnimated BrequelBurningAura), the
    /// burn reached past it (3.27.0c: "the flame aura that burns Breach Hive walls having a visual radius lower than the
    /// actual burn radius"), and in play it covered far more than that. ESTIMATED; the burn follows the drawn size.</summary>
    const float BurningAuraScale = 2.5f;
    /// <summary>Native task GameObjectTasks row 127 BrequelDoodadBurningAura (HASH16 0x2eb4); the 4-byte LE32 body is
    /// the radius parameter the 3.29 constructor 0x141636e70 divides by (150 * 0.092) for the visual scale
    /// (35 ≈ BurningAuraScale 2.5; capture adds use 28 or 35). Strictly never 0x9ac7 SpawnWithEffectPack.</summary>
    const ushort BurningAuraTaskId = 0x2eb4;
    const int BurningAuraTaskRadius = 35;
    static readonly byte[] BurningAuraTaskData = [BurningAuraTaskRadius, 0, 0, 0];
    /// <summary>How far out the spawners stand: past the walls, so their packs come in through the gaps the players
    /// burnt. ESTIMATED.</summary>
    const int SpawnerMinDistance = 50, SpawnerMaxDistance = 255;
    /// <summary>BrequelSpawnerCover's doodad: like BrequelBlocker it has no model of its own (the client logged "Requires an
    /// Animated Object" for each one created without, and drew nothing).</summary>
    const string SpawnerCoverModel = "Metadata/Terrain/Leagues/Breach/Doodads/BreachSpawneBlocker01.ao";
    /// <summary>The map Hive's walls: MiscAnimated BrequelBlocker01..12 are TileableWall01..12.ao, the pieces a Hive's
    /// walls are chained from (the Mud Flats' Hiveborn barrier, MudFlatsBlockerExtras, chains them about 12 cells apart,
    /// each turned along the chain). The map Hive's own layout (brequel_established.arm) holds only the hand and Ailith,
    /// so the server lays the walls: "Hive encounters spawn tons of walls around them" (GGG, 3.27).</summary>
    static readonly string[] WallModels = [.. Enumerable.Range(1, 12).Select(n => $"Metadata/Terrain/Leagues/Breach/Doodads/TileableWall{n:00}.ao")];
    /// <summary>The rings of wall round the hand (cells), each broken into arcs with gaps the Hiveborn come through, and the
    /// cells between two pieces of an arc. ESTIMATED from the client's pieces; the real generator is server-side.</summary>
    static readonly int[] WallRings = [32, 66, 100, 134, 168, 202, 236, 270];
    const double WallPieceSpacing = 11;
    /// <summary>How far past the outer ring a player carries the burning aura (BreachRighteousFire.ao). ESTIMATED.</summary>
    const double AuraZoneMargin = 30;
    /// <summary>Environments LeagueBrequelHiveEncounter: the Hive's weather attachment (Unstable_Breach/weather_attachment.ao,
    /// with the BreachSnapshot, BreachEnvironment and BreachMapEncounter_Scatterers ambient loops), the sound of walking into
    /// a Hive; LeagueBrequelHiveEncounter_Music adds the defence's music (BreachTwoBombEncounter).</summary>
    static (ushort Row, float Seconds)[] DefenceEnvironmentEntries() =>
        HiveMusicEnvRow is { } music && HiveEnvRow is { } env
            ? [(env, (float)EnvSeconds), (music, (float)EnvSeconds)]
            : HiveEnvRow is { } only ? [(only, (float)EnvSeconds)] : [];

    static Task ClearHiveEnvironmentAsync(Player player)
    {
        ushort[]? fallback = DefenceEnvironmentEntries() is { Length: > 0 } entries
            ? [.. entries.Select(e => e.Row)]
            : null;
        return AreaEnvironments.Clear(player, "breach", -1.0f, "0x00df Hive environment override cleared", fallback);
    }

    /// <summary>A pack rises this far (square) from a player at most: inside the wake zone (SharedMonsters, 172).</summary>
    const int HiveWakeMargin = 160;

    /// <summary>How long Ailith cannot lose another segment after losing one. ESTIMATED.</summary>
    public const double AilithImmuneSeconds = 1.5;
    /// <summary>How often a Hiveborn next to Ailith is looked for while she is not immune.</summary>
    const double AilithCheckInterval = 0.25;
    /// <summary>How long the final wave's stragglers may stay once its kills are made. ESTIMATED.</summary>
    const double StragglerSeconds = 20;
    /// <summary>SoundEffects rows: BreachBombSucceed (751), BreachBombFail (752) — parity with <see cref="BreachFortress"/>.</summary>
    const ushort BombSucceedSound = 751, BombFailSound = 752;
    /// <summary>MainHive_Breach_Portal.ao's clips: idle_01 (0), close_01 (1).</summary>
    const uint PortalCloseClip = 1;
    /// <summary>Retail Hive activation delay (proton-20261222-220406 conn=25): clicking BrequelStabiliser sets
    /// interaction_state=1 3.60s before bomb_defence=1 and wave 0/Total.</summary>
    const double DefenseActivationSeconds = 3.6;
    /// <summary>Retail Hive end choreography (proton-20261222-220406 conn=25): final kill -> state=2 (wave 6/6,
    /// bomb_defence=2); +1.7s wall/spawner explosion burst; +2.5s state=3 + barrier shrink 100->0; +3.5s env
    /// clear and state=4 (EstablishedSilentEnd) + loot fountain; +3.3s after state=3 MonasteryPortal.</summary>
    const double HiveWallExplosionSeconds = 1.7;
    const double HiveSuccessStageDelaySeconds = 2.5;
    const double HiveEndEnvClearSeconds = 1.0, MonasteryPortalDelaySeconds = 3.3;
    /// <summary>The retail barrier radius (cells) sent by BrequelBarrierRules: 100.0 in the 3.30 capture.</summary>
    const float HiveBarrierRadius = 100f;

    public const int PhaseIdle = 0, PhaseRunning = 1, PhaseSucceeded = 2, PhaseFailed = 3;

    public sealed class WallObj
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Destroyed { get; set; }
        /// <summary>Its doodad (BrequelBlocker has no model of its own: the room that places it names one).</summary>
        public string? Model { get; set; }
    }

    public sealed class SpawnerObj
    {
        public uint SpawnerId { get; set; }
        public uint CoverId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        /// <summary>Its cover burnt by a player before the defence: counts towards the rewards.</summary>
        public bool Broken { get; set; }
        /// <summary>Open (a rift): the defence's packs come out of the active spawners only.</summary>
        public bool Active { get; set; }
    }

    public sealed class SkillPad
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int SkillRow { get; set; }
        public bool Ready { get; set; } = true;
        public bool Activated { get; set; }
        public double CooldownUntil { get; set; }
    }

    public sealed class HiveChest
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public string Model { get; set; } = BrequelChestModels[0];
        public bool Opened { get; set; }
    }

    public sealed class HiveState
    {
        public int CentreX { get; set; }
        public int CentreY { get; set; }
        public int AilithX { get; set; }
        public int AilithY { get; set; }
        public uint StabiliserId { get; set; }
        public uint AilithId { get; set; }
        public int Phase { get; set; }
        public int Wave { get; set; }
        public int TotalWaves { get; set; } = MapWavesMin;
        /// <summary>Kills of the current wave, and the members it has spawned: non-final waves keep spawning up to the
        /// alive cap until <see cref="WaveKills"/> meets the quota; the final wave stops at its quota.</summary>
        public int WaveKills { get; set; }
        public int WaveSpawned { get; set; }
        /// <summary>When the final wave's kills were made (stragglers go after <see cref="StragglerSeconds"/>).</summary>
        public double FinalKillsMetAt { get; set; }
        /// <summary>Legacy banked Hiveblood from saves/mods created before the 3.29 fixed defence payout: new kills no
        /// longer add to it (the successful defence pays <see cref="BreachAtlas.DefenceHiveblood"/> instead), but an old
        /// save's value is still paid on success and forfeited on failure. Kept public for save/mod compatibility.</summary>
        public int PendingHiveblood { get; set; }
        /// <summary>Legacy banked Wombgifts from saves made when kills rolled Wombgifts; new runs roll Wombgifts only
        /// from completion, and a failed Hive still forfeits any legacy banked ones.</summary>
        public List<string> PendingWombgifts { get; set; } = [];
        public int HitsTaken { get; set; }
        public int MaxHits { get; set; } = MaxAilithHits;
        public int BrokenSpawners { get; set; }
        public int Kills { get; set; }
        public int IndirectKills { get; set; }
        public bool EnragedWave { get; set; }
        public int? EnrageStartingWave { get; set; }
        public HashSet<uint> EnragedMonsterIds { get; set; } = [];
        internal bool EnrageActive => EnragedWave || EnrageStartingWave <= Wave;
        public double ShieldUntil { get; set; }
        public Dictionary<uint, double> AuraUntilByPlayer { get; set; } = [];
        public double DecoyUntil { get; set; }
        public int DecoyX { get; set; }
        public int DecoyY { get; set; }
        [JsonIgnore] internal TotemState.Totem? DecoyTarget;
        public double WaveStartedAt { get; set; }
        public double NextSpawnAt { get; set; }
        public double NextAilithHitAt { get; set; }
        public double NextAuraTickAt { get; set; }
        public bool EnvironmentOn { get; set; }
        public List<WallObj> Walls { get; set; } = [];
        public List<SpawnerObj> Spawners { get; set; } = [];
        public List<SkillPad> Skills { get; set; } = [];
        public List<HiveChest> Chests { get; set; } = [];
        public List<FlameWall> FlameWalls { get; set; } = [];
        public double NextFlameWallTickAt { get; set; }
        /// <summary>Bombard the Hiveborn's meteor shower: meteors fall until <see cref="BombardUntil"/>.</summary>
        public double BombardUntil { get; set; }
        public double NextMeteorAt { get; set; }
        public List<uint> Monsters { get; set; } = [];
        public HashSet<uint> CreditedDeaths { get; set; } = [];
        /// <summary>Monsters Ailith's skills killed under <see cref="Gate"/>, finished by <see cref="FinishKills"/> once it is
        /// free (Game.MonsterKilled runs OnMonsterKilled, which takes the Gate).</summary>
        [JsonIgnore] internal List<(uint Id, SpawnedMonster Monster)> PendingKills { get; } = [];
        [JsonIgnore] internal readonly BreachCheckpoint<HiveState> Checkpoint = new();
        [JsonIgnore] internal SemaphoreSlim Gate => Checkpoint.Gate;
        [JsonIgnore] internal BreachAtlas? Atlas;
        [JsonIgnore] internal bool ObjectsCreated;
        /// <summary>Players inside the Hive's burning-aura zone before the defence: persisted across hot-reload so
        /// tasks added before reload are cleanly reconciled when a player leaves or defence begins.</summary>
        public HashSet<uint> AuraPlayers { get; set; } = [];
        /// <summary>Per-viewer task delivery state so late joiners receive active peer burning auras privately after peer creation.</summary>
        [JsonIgnore] internal HashSet<(uint Viewer, uint Target)> AuraShown { get; } = [];
        /// <summary>The players inside the Hive's zone before the defence, who have its environment.</summary>
        [JsonIgnore] internal HashSet<uint> EnvPlayers { get; } = [];
        /// <summary>The loot the defence's monsters dropped, held until it ends (<see cref="OnDrops"/>).</summary>
        [JsonIgnore] internal List<ItemDrops.Drop> HeldLoot { get; } = [];
        /// <summary>True once <see cref="ReleaseHeldLoot"/> has drained <see cref="HeldLoot"/>, so late drops fall directly.</summary>
        [JsonIgnore] internal bool LootReleased;
        /// <summary>Held loot preserved across a module hot-reload (<see cref="Clear"/>).</summary>
        [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal List<Item>? SavedLoot { get; set; }
        /// <summary>Per cell: whether the area's arrival walks to it (<see cref="ReachOf"/>).</summary>
        [JsonIgnore] internal bool[]? Reach;
        [JsonIgnore] internal ConcurrentDictionary<uint, byte> AllMonsterIds { get; } = new();
        [JsonIgnore] internal HashSet<uint> SpottedPlayers { get; } = [];
        [JsonIgnore] internal HashSet<uint> CentreSpottedPlayers { get; } = [];
        [JsonIgnore] internal Dictionary<uint, uint> WildAilithByPlayer { get; } = [];
        public Dictionary<uint, uint> AilithNpcByPlayer { get; set; } = [];
        [JsonIgnore] internal double NextBeingHitVoiceAt;
        [JsonIgnore] internal bool NearSuccessVoiceSent;
        public bool Stage2Incomplete { get; set; }
        /// <summary>Hive end stage: 1 = state 2 (final kill), 2 = wall/spawner burst, 3 = state 3 + barrier shrink,
        /// 4 = env clear + state 4 + wild Ailith.</summary>
        public int SuccessStage { get; set; }
        /// <summary>Area time of the final kill; all end-stage offsets are measured from it.</summary>
        public double SuccessStartedAt { get; set; }
        /// <summary>Players whose first-Hive dialogue is still due at the silent end.</summary>
        public HashSet<uint> FirstCompletionPlayerIds { get; set; } = [];
        /// <summary>Area time the stabiliser activation delay ends; 0 when no activation is pending.</summary>
        public double DefenseStartAt { get; set; }
        public uint MonasteryPortalId { get; set; }
        public int MonasteryPortalX { get; set; }
        public int MonasteryPortalY { get; set; }
    }

    static Dictionary<uint, bool> TutorialDoneMap(IReadOnlyList<Player> members, HiveState hive)
    {
        var result = new Dictionary<uint, bool>(members.Count);
        foreach (var m in members) result[m.Id] = !hive.FirstCompletionPlayerIds.Contains(m.Id);
        return result;
    }

    static void ConsumeFirstCompletionIds(HiveState hive, IEnumerable<Player> members)
    {
        foreach (var m in members) hive.FirstCompletionPlayerIds.Remove(m.Id);
    }

    static void MarkHiveObjectsCleared(HiveState hive)
    {
        foreach (var wall in hive.Walls) wall.Destroyed = true;
        foreach (var sp in hive.Spawners) sp.Broken = true;
        foreach (var pad in hive.Skills) pad.Ready = false;
    }

    readonly ConditionalWeakTable<InstanceState, HiveState> _hives = new();
    readonly JsonSerializerOptions _json = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    volatile bool _unloaded;

    public void Clear()
    {
        _unloaded = true;
        foreach (var (instance, current) in _hives)
            current.Checkpoint.Flush(instance, StateKey, _json, retire: true);
        _hives.Clear();
    }

    public HiveState? Of(InstanceState instance)
    {
        if (_unloaded) return null;
        if (_hives.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(StateKey, out var text)) return null;
        return _hives.GetValue(instance, _ =>
        {
            var restored = JsonSerializer.Deserialize<HiveState>(text, _json) ?? new();
            if (restored.Phase == PhaseSucceeded && restored.SuccessStage == 0)
            {
                // Legacy saves: success was already in its final silent-end stage.
                restored.SuccessStage = 4;
                restored.SuccessStartedAt = 0;
            }
            foreach (uint id in restored.Monsters) restored.AllMonsterIds.TryAdd(id, 0);
            if (restored.MonasteryPortalId != 0)
                BreachHub.RegisterMonasteryPortal(instance, restored.MonasteryPortalId, (restored.MonasteryPortalX, restored.MonasteryPortalY));
            return restored;
        });
    }

    public bool IsActivePause(Player player) =>
        player.Instance is { } instance && _hives.TryGetValue(instance, out var hive) && hive.Phase == PhaseRunning;

    internal void Flush(InstanceState? instance)
    {
        if (instance is null)
        {
            foreach (var (owner, current) in _hives)
                current.Checkpoint.Flush(owner, StateKey, _json);
        }
        else if (_hives.TryGetValue(instance, out var current))
            current.Checkpoint.Flush(instance, StateKey, _json);
    }

    bool TrySave(InstanceState instance, HiveState hive, bool clearLoot = false) =>
        !_unloaded && hive.Checkpoint.Save(instance, StateKey, JsonSerializer.Serialize(hive, _json), clearLoot);

    void Save(InstanceState instance, HiveState hive) => TrySave(instance, hive);

    static BreachAtlas AtlasOf(Player player, HiveState hive) => hive.Atlas ??= BreachAtlas.From(player);

    /// <summary>Whether this instance holds a Hive, or whether Populate places it. The 0x1d header is built
    /// before PopulateArea, so the header reader reads this answer without waiting for Populate. A placed state wins.
    /// The manual fallback when the record is absent does not place if EncounterSpot is not found (header and placement can drift).</summary>
    public bool HasHive(Player player)
    {
        if (player.Instance is not { } instance) return false;
        if (Of(instance) is not null) return true;
        var layout = player.Layout;
        if (layout.Id is FortressAreaId or BossAreaId or MonasteryAreaId) return false;
        if (!AllowsRandomLeagueEncounters(player)) return false;
        var level = layout.Level;
        if (HoldsRoomHive(layout)) return true;
        if (!MapDevices.IsMapArea(layout.Hash)) return false;
        if (level?.Records.Any(r => r.FeatureRow == HiveFeatureRow) == true) return true;
        // Manual fallback when the record is absent: when the map forces a ground Hive (not an empty Fortress),
        // or when Dimensional Foothold (OnlyBreachHives) converted a successful Breach roll into a Hive.
        if (level?.Records.Any(r => r.FeatureRow == SkyHiveFeatureRow) == true) return false;
        var atlas = BreachAtlas.From(player);
        if (atlas.HiveIsAlwaysSkyFortress) return false;
        if (atlas.ContainsBreachHive) return true;
        return atlas.OnlyBreachHives && !atlas.OnlyUnstableBreaches
            && (Unstable is not null
                ? Unstable.RolledDimensionalFootholdHive(player)
                : BreachEncounter.RolledDimensionalFootholdHive(
                    player, BreachEncounter.LoadAreaInfoUncached));
    }

    /// <summary><c>GameEvents.LeagueContentBlockedAt</c> (3.29.2: "Abysses no longer spawn inside Breach Hive encounters"):
    /// the Hive's purple area once placed; before Populate has run (module order), the outer wall ring's reach round its
    /// centre, or, when the centre is not known before placement (a map's manual fallback), the whole area. Only real
    /// spots count: the player-level AllowsRandomLeagueEncounters asks at the area's spawn for area-wide blocks (a
    /// Fortress interior), and a Hive never blocks the rest of its area.</summary>
    public bool BlocksContentAt(Player player, (int X, int Y) at)
    {
        if (player.Instance is not { } instance || at == (player.Layout.SpawnX, player.Layout.SpawnY)) return false;
        if (Of(instance) is { } hive) return double.Hypot(at.X - hive.CentreX, at.Y - hive.CentreY) <= AreaRadius(hive);
        // HasHive asks AllowsRandomLeagueEncounters(player), which comes back here at the spawn and returns above.
        if (!HasHive(player)) return false;
        if (PlannedCentre(player.Layout) is not { } centre) return true;
        // The outer ring wanders up to 2 + 10 + 5 cells out (WallRings jitter and amplitudes).
        return double.Hypot(at.X - centre.X, at.Y - centre.Y) <= WallRings[^1] + 17 + 15;
    }

    /// <summary>The centre Populate will take from the layout: the Hive record's stabiliser (or the record's middle), or a
    /// unique room's stabiliser; null when Populate picks a free spot.</summary>
    static (int X, int Y)? PlannedCentre(AreaLayout layout)
    {
        if (layout.Level is not { } level) return null;
        if (level.Records.FirstOrDefault(r => r.FeatureRow == HiveFeatureRow) is { } rec)
        {
            int x0 = rec.X * 23, y0 = rec.Y * 23, x1 = (rec.X + rec.W) * 23, y1 = (rec.Y + rec.H) * 23;
            return level.RoomObjects.FirstOrDefault(o => (o.Type == StabiliserType || o.Type == StabiliserFortressType)
                && o.X >= x0 && o.X < x1 && o.Y >= y0 && o.Y < y1) is { } stab ? (stab.X, stab.Y) : layout.Near(((x0 + x1) / 2, (y0 + y1) / 2));
        }
        return RoomStabiliser(layout) is { } hand ? (hand.X, hand.Y) : null;
    }

    internal static bool HoldsRoomHive(AreaLayout layout) => RoomStabiliser(layout) is not null;

    // In maps as well as acts, brequel_established.arm can be a unique room in the primary tile graph.
    // It has no separate feature record. Its hand marks the rolled Hive and anchors the defence.
    static PlacedTileObject? RoomStabiliser(AreaLayout layout)
    {
        if (layout.Level is not { } level || level.RoomObjects.FirstOrDefault(o => o.Type == StabiliserType) is not { } hand)
            return null;
        if (MapDevices.IsMapArea(layout.Hash))
            return level.Records.Any(r => r.FeatureRow == SkyHiveFeatureRow) ? null : hand;
        // Campaign Hives start at the Act 6 Mud Flats.
        return layout.Id.StartsWith("2_", StringComparison.Ordinal) && layout.Id is not ("2_6_1" or "2_6_2" or "2_6_3")
            ? hand : null;
    }

    public async Task Populate(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Instance is not { } instance || Of(instance) is not null) return;
        var layout = player.Layout;
        if (layout.Walkable is null || !HasHive(player)) return;

        var atlas = BreachAtlas.From(player);
        var level = layout.Level;
        DoodadRecord? hiveRecord = level?.Records.FirstOrDefault(r => r.FeatureRow == HiveFeatureRow);

        var rng = new Random(unchecked(area.Seed ^ (int)RollSalt));
        (int X, int Y) centre;
        (int X, int Y) ailithCell;

        if (hiveRecord is { } rec && level is not null)
        {
            int x0 = rec.X * 23, y0 = rec.Y * 23, x1 = (rec.X + rec.W) * 23, y1 = (rec.Y + rec.H) * 23;
            var stabObj = level.RoomObjects.FirstOrDefault(o =>
                (o.Type == StabiliserType || o.Type == StabiliserFortressType)
                && o.X >= x0 && o.X < x1 && o.Y >= y0 && o.Y < y1);
            var npcObj = level.RoomObjects.FirstOrDefault(o =>
                (o.Type == ChayulaFarmerWildMonsterId || o.Type == ChayulaFarmerNpcType)
                && o.X >= x0 && o.X < x1 && o.Y >= y0 && o.Y < y1);
            centre = stabObj is not null ? (stabObj.X, stabObj.Y) : layout.Near(((x0 + x1) / 2, (y0 + y1) / 2));
            ailithCell = npcObj is not null ? (npcObj.X, npcObj.Y) : layout.Near((centre.X, centre.Y + 12));
        }
        else if (RoomStabiliser(layout) is { } stab && level is not null)
        {
            var npcObj = level.RoomObjects.FirstOrDefault(o =>
                (o.Type == ChayulaFarmerWildMonsterId || o.Type == ChayulaFarmerNpcType) && Math.Abs(o.X - stab.X) <= 40 && Math.Abs(o.Y - stab.Y) <= 40);
            centre = (stab.X, stab.Y);
            ailithCell = npcObj is not null ? (npcObj.X, npcObj.Y) : layout.Near((centre.X, centre.Y + 12));
        }
        else
        {
            if (AreaPopulation.EncounterSpot(area, area.Taken.ToList(), rng) is not { } spot) return;
            centre = spot;
            ailithCell = layout.Near((spot.X, spot.Y + 12));
        }

        int totalWaves;
        if (MapDevices.IsMapArea(layout.Hash))
        {
            totalWaves = Math.Clamp(rng.Next(MapWavesMin, MapWavesMax + 1) + atlas.HivesAdditionalWaves, 3, 14);
        }
        else
        {
            var (minWaves, maxWaves) = CampaignWaveRange(layout.Id);
            totalWaves = rng.Next(minWaves, maxWaves + 1);
        }
        var hive = new HiveState
        {
            CentreX = centre.X,
            CentreY = centre.Y,
            AilithX = ailithCell.X,
            AilithY = ailithCell.Y,
            StabiliserId = instance.World.TakeObjectId(),
            AilithId = instance.World.TakeObjectId(),
            TotalWaves = totalWaves,
            Atlas = atlas,
        };

        // The Hive's walls (BrequelBlocker): a hive of chambers round the hand. Rings of tileable wall wander in and out,
        // broken into arcs with gaps; walls run out between neighbouring rings, so each ring is cut into cells the
        // Hiveborn find their way through. Pieces on unwalkable ground are left out.
        var rings = new List<Func<double, double>>();
        foreach (int ring in WallRings)
        {
            double baseRadius = ring + rng.Next(-2, 3);
            double amp1 = 4 + rng.NextDouble() * 6, amp2 = 2 + rng.NextDouble() * 3, ph1 = rng.NextDouble() * Math.Tau, ph2 = rng.NextDouble() * Math.Tau;
            int lobes1 = rng.Next(2, 5), lobes2 = rng.Next(5, 9);
            rings.Add(a => baseRadius + amp1 * Math.Sin(lobes1 * a + ph1) + amp2 * Math.Sin(lobes2 * a + ph2));
        }
        void AddWall(double px, double py, double rotation)
        {
            int wx = (int)Math.Round(px), wy = (int)Math.Round(py);
            if (!Reachable(layout, hive, wx, wy)) return;
            hive.Walls.Add(new WallObj
            {
                Id = instance.World.TakeObjectId(), X = wx, Y = wy,
                Rotation = (float)((rotation % Math.Tau + Math.Tau) % Math.Tau), Model = WallModels[rng.Next(WallModels.Length)],
            });
        }
        (double X, double Y) On(Func<double, double> ring, double a) => (centre.X + Math.Cos(a) * ring(a), centre.Y + Math.Sin(a) * ring(a));
        for (int r = 0; r < rings.Count; r++)
        {
            var ring = rings[r];
            double mean = WallRings[r];
            int pieces = (int)Math.Round(Math.Tau * mean / WallPieceSpacing);
            double step = Math.Tau / pieces, start = rng.NextDouble() * Math.Tau;
            int k = 0;
            while (k < pieces)
            {
                // Arcs of 3-7 pieces, then a gap of 2-4: the walls stand apart over a wide area.
                int arc = rng.Next(3, 8);
                for (int a = 0; a < arc && k < pieces; a++, k++)
                {
                    double angle = start + k * step;
                    var (px, py) = On(ring, angle);
                    var (nx, ny) = On(ring, angle + 0.01);
                    AddWall(px, py, Math.Atan2(ny - py, nx - px));
                }
                // A wider gap between arcs: the walls stand apart rather than closing the ring.
                k += rng.Next(2, 5);
            }
            // The walls between this ring and the next: one every 40 cells or so round it, each a run of pieces outward.
            if (r + 1 >= rings.Count) continue;
            var outer = rings[r + 1];
            int spokes = Math.Max(2, (int)Math.Round(Math.Tau * mean / 90));
            double spokeStart = rng.NextDouble() * Math.Tau;
            for (int sIdx = 0; sIdx < spokes; sIdx++)
            {
                double angle = spokeStart + sIdx * Math.Tau / spokes + (rng.NextDouble() - 0.5) * 0.25;
                double from = ring(angle) + WallPieceSpacing * 0.6, to = outer(angle) - WallPieceSpacing * 0.6;
                for (double d = from; d <= to + 0.1; d += WallPieceSpacing)
                    AddWall(centre.X + Math.Cos(angle) * d, centre.Y + Math.Sin(angle) * d, angle);
            }
        }

        // 3.27.0c: "Increased the breakable Hive pack spawners by 40% in Maps." The base of 5 (7 in maps) is ESTIMATED.
        int spawnerBase = MapDevices.IsMapArea(layout.Hash) ? 7 : 5;
        int spawnerCount = Math.Clamp((int)Math.Round(spawnerBase * Math.Max(0.5, 1.0 + atlas.BreakableSpawnersPct / 100.0)), 3, 14);
        for (int i = 0; i < spawnerCount; i++)
        {
            double angle = (i + 0.5) * Math.Tau / spawnerCount + (rng.NextDouble() - 0.5) * 0.4;
            double dist = SpawnerMinDistance + rng.NextDouble() * (SpawnerMaxDistance - SpawnerMinDistance);
            // Out along its angle, then back towards the hand until the ground is reachable.
            (int X, int Y)? found = null;
            for (double d = dist; d >= SpawnerMinDistance * 0.5 && found is null; d -= 4)
            {
                int sx = (int)Math.Round(centre.X + Math.Cos(angle) * d), sy = (int)Math.Round(centre.Y + Math.Sin(angle) * d);
                if (Reachable(layout, hive, sx, sy)) found = (sx, sy);
            }
            if (found is not { } at) continue;
            if (hive.Spawners.Any(o => double.Hypot(o.X - at.X, o.Y - at.Y) < 20)) continue;
            hive.Spawners.Add(new SpawnerObj
            {
                SpawnerId = instance.World.TakeObjectId(),
                CoverId = instance.World.TakeObjectId(),
                X = at.X,
                Y = at.Y,
                Rotation = (float)angle,
            });
        }

        // A Hive at the map's edge loses the rifts that fell outside it: at least three stand on reachable ground nearer in.
        for (int attempt = 0; attempt < 200 && hive.Spawners.Count < 3; attempt++)
        {
            double angle = rng.NextDouble() * Math.Tau, dist = 30 + rng.NextDouble() * 50;
            int sx = (int)Math.Round(centre.X + Math.Cos(angle) * dist), sy = (int)Math.Round(centre.Y + Math.Sin(angle) * dist);
            if (!Reachable(layout, hive, sx, sy) || hive.Spawners.Any(o => double.Hypot(o.X - sx, o.Y - sy) < 20)) continue;
            hive.Spawners.Add(new SpawnerObj { SpawnerId = instance.World.TakeObjectId(), CoverId = instance.World.TakeObjectId(), X = sx, Y = sy, Rotation = (float)angle });
        }

        // Plan Ailith encounter skill objects (BrequelSkillObject), scaled by Protracted Siege & Incensed Swarm
        int skillCount = Math.Clamp((int)Math.Round(4 * Math.Max(0.5, 1.0 + atlas.HiveNumberOfSkillsPct / 100.0)), 2, 10);
        var pool = EncounterSkills.Count > 0 ? EncounterSkills.Select(s => s.Row).ToList() : [.. Enumerable.Range(0, 10)];
        for (int i = 0; i < skillCount; i++)
        {
            double angle = i * Math.Tau / skillCount + 0.3;
            double dist = 16 + rng.NextDouble() * 10;
            var at = layout.Near(((int)Math.Round(centre.X + Math.Cos(angle) * dist),
                (int)Math.Round(centre.Y + Math.Sin(angle) * dist)));
            // ScarabBreachNew5 (Incensed Swarm): all Ailith skills become Enrage Hiveborn (row 9)
            int skillRow = atlas.HiveSkillsAreAllEnrageMonsters ? 9 : pool[rng.Next(pool.Count)];
            hive.Skills.Add(new SkillPad
            {
                Id = instance.World.TakeObjectId(),
                X = at.X,
                Y = at.Y,
                SkillRow = skillRow,
                Ready = true,
            });
        }

        // No wall stands on a spawner, a skill object or Ailith's way to the hand.
        hive.Walls.RemoveAll(w => hive.Spawners.Any(sp => double.Hypot(w.X - sp.X, w.Y - sp.Y) < 8)
            || hive.Skills.Any(pad => double.Hypot(w.X - pad.X, w.Y - pad.Y) < 7)
            || double.Hypot(w.X - hive.AilithX, w.Y - hive.AilithY) < 8);
        Console.WriteLine($"[breach] Hive walls: {hive.Walls.Count} pieces in {WallRings.Length} rings");

        _hives.AddOrUpdate(instance, hive);
        Save(instance, hive);
        await PresentHiveObjects(player, hive);
        Console.WriteLine($"[breach] Hive placed in {layout.Id} at ({centre.X}, {centre.Y}): {totalWaves} waves, {hive.Spawners.Count} spawners, {skillCount} Ailith skills");
    }

    public async Task Enter(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive) return;
        await hive.Gate.WaitAsync();
        try
        {
            if (!hive.ObjectsCreated) await PresentHiveObjects(player, hive);
            bool clearedEnvironment = false;
            if (hive.Phase == PhaseRunning || (hive.Phase == PhaseSucceeded && hive.SuccessStage < 3))
                await EnsureAilithNpcAsync(player, hive.AilithNpcByPlayer, (hive.AilithX, hive.AilithY));
            else if (hive.Phase == PhaseSucceeded && hive.SuccessStage >= 4)
            {
                if (hive.EnvironmentOn || hive.Stage2Incomplete)
                {
                    if (hive.EnvironmentOn)
                    {
                        bool hasHiveEnvRows = DefenceEnvironmentEntries() is { Length: > 0 } env
                            && env.Any(e => e.Row != 0);
                        await ClearHiveEnvironmentAsync(player);
                        hive.EnvironmentOn = false;
                        hive.Stage2Incomplete = true;
                        clearedEnvironment = hasHiveEnvRows;
                        Save(instance, hive);
                    }
                    var reconcileMembers = Members(player);
                    if (!reconcileMembers.Contains(player)) reconcileMembers.Insert(0, player);
                    var delivered = await SwapToWildAilithAsync(reconcileMembers, hive,
                        TutorialDoneMap(reconcileMembers, hive), emitSuccessVoice: false);
                    ConsumeFirstCompletionIds(hive, delivered);
                    bool pruned = PruneStaleAilithNpcs(instance, hive);
                    bool wasStage2Incomplete = hive.Stage2Incomplete;
                    if (hive.Stage2Incomplete || pruned)
                    {
                        hive.Stage2Incomplete = false;
                        Save(instance, hive);
                    }
                    if (wasStage2Incomplete || clearedEnvironment)
                    {
                        var others = reconcileMembers.Where(m => m.Id != player.Id).ToList();
                        if (others.Count > 0)
                            await SendHiveRulesetUpdate(others, hive);
                    }
                }
                else
                {
                    if (hive.AilithNpcByPlayer.ContainsKey(player.Id))
                    {
                        await RemoveAilithNpc([player], hive, clearRemaining: false);
                        Save(instance, hive);
                    }
                    uint wildId = await EnsureWildAilithAsync(player, hive, portalIn: false);
                    if (wildId != 0)
                    {
                        await CallNpcFunction(player, wildId, "BecomeInteractable");
                        bool deliveredComment = hive.FirstCompletionPlayerIds.Contains(player.Id)
                            && await TryCallNpcFunction(player, wildId, "AfterFirstHiveDefeatedComment",
                                FunctionArg.Objects(player.Id));
                        if (deliveredComment && hive.FirstCompletionPlayerIds.Remove(player.Id))
                            Save(instance, hive);
                    }
                }
            }
            else if (hive.Phase == PhaseFailed && hive.EnvironmentOn)
            {
                bool hasHiveEnvRows = DefenceEnvironmentEntries() is { Length: > 0 } env && env.Any(e => e.Row != 0);
                await ClearHiveEnvironmentAsync(player);
                hive.EnvironmentOn = false;
                clearedEnvironment = hasHiveEnvRows;
                Save(instance, hive);
            }
            SyncBlockers(player, hive);
            if (hive.EnvironmentOn && hive.Phase < PhaseSucceeded && DefenceEnvironmentEntries() is { Length: > 0 } entries)
                AreaEnvironments.EnsureState(player, "breach", entries);
            if (!clearedEnvironment)
                await AreaEnvironments.Sync(player, "0x00df Hive environment and music");
            await SendHiveRulesetUpdate([player], hive);
        }
        finally { hive.Gate.Release(); }
    }

    static void SyncBlockers(Player player, HiveState hive)
    {
        if (hive.Phase < PhaseSucceeded && Spec(StabiliserType) is { Size: > 0 } stabSpec)
            player.SetObjectBlocker(hive.StabiliserId, hive.CentreX, hive.CentreY, stabSpec.Size, false,
                collisionRadius: null, blocks: null, phased: true);
        if (Spec(BlockerType) is { Size: > 0 } wallSpec)
            foreach (var wall in hive.Walls)
                if (!wall.Destroyed) player.SetObjectBlocker(wall.Id, wall.X, wall.Y, wallSpec.Size, false,
                    collisionRadius: null, blocks: null, phased: true);
        if (Spec(SpawnerCoverType) is { Size: > 0 } coverSpec)
            foreach (var sp in hive.Spawners)
                if (!sp.Broken) player.SetObjectBlocker(sp.CoverId, sp.X, sp.Y, coverSpec.Size, false,
                    collisionRadius: null, blocks: null, phased: true);
    }

    async Task PresentHiveObjects(Player player, HiveState hive)
    {
        hive.ObjectsCreated = true;
        var members = Members(player);
        if (!members.Contains(player)) members.Insert(0, player);

        await CreateWorldObject(player, hive.StabiliserId, StabiliserType, hive.CentreX, hive.CentreY,
            blocked: hive.Phase < PhaseSucceeded,
            log: $"0x02bb Hive Stabiliser 0x{hive.StabiliserId:x} at ({hive.CentreX}, {hive.CentreY})",
            states: [
                ("interaction_state", hive.Phase == PhaseIdle && hive.DefenseStartAt <= 0 ? 0 : 1),
                ("bomb_defence", hive.Phase),
            ]);

        foreach (var wall in hive.Walls)
        {
            if (wall.Destroyed) continue;
            await CreateWorldObject(player, wall.Id, BlockerType, wall.X, wall.Y, wall.Rotation, model: wall.Model ?? WallModels[0],
                blocked: true, states: [("destroyed", 0), ("breakable_by_players", hive.Phase == PhaseIdle ? 1 : 0)]);
        }

        foreach (var sp in hive.Spawners)
        {
            bool open = sp.Broken || sp.Active;
            await CreateWorldObject(player, sp.SpawnerId, SpawnerType, sp.X, sp.Y, sp.Rotation,
                states: [("spawning", open ? 2 : 1), ("spawned", open ? 1 : 0)]);
            await CreateWorldObject(player, sp.CoverId, SpawnerCoverType, sp.X, sp.Y, sp.Rotation, model: SpawnerCoverModel,
                blocked: !open,
                states: [("destroyed", open ? 2 : 0), ("minimap_icon_visible", 1)]);
        }

        foreach (var pad in hive.Skills)
        {
            await CreateWorldObject(player, pad.Id, SkillObjectType, pad.X, pad.Y,
                states: [
                    ("activated", pad.Activated ? 1 : 0),
                    ("brequel_skill_row_index_plus_one", pad.SkillRow + 1),
                    ("ready", pad.Ready && hive.Phase == PhaseRunning ? 1 : 0),
                ]);
        }

        await SendHiveRulesetUpdate(members, hive);
    }

    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive) return false;

        bool isStabiliser = use.TargetId == hive.StabiliserId;
        var skillPad = hive.Skills.FirstOrDefault(s => s.Id == use.TargetId);
        var spawner = hive.Spawners.FirstOrDefault(s => s.CoverId == use.TargetId || s.SpawnerId == use.TargetId);
        var chest = hive.Chests.FirstOrDefault(c => c.Id == use.TargetId);
        var wall = hive.Walls.FirstOrDefault(w => w.Id == use.TargetId);
        if (!isStabiliser && skillPad is null && spawner is null && chest is null && wall is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;

        (int X, int Y) cell = isStabiliser ? (hive.CentreX, hive.CentreY)
            : skillPad is not null ? (skillPad.X, skillPad.Y)
            : spawner is not null ? (spawner.X, spawner.Y)
            : chest is not null ? (chest.X, chest.Y)
            : (wall!.X, wall.Y);
        int reach = isStabiliser ? 15 : 8;
        if (!TryBeginObjectWalk(player, requestedAt, cell.X, cell.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, cell.X, cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        await hive.Gate.WaitAsync();
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (isStabiliser && hive.Phase == PhaseIdle)
                await BeginDefenseActivation(player, hive);
            else if (skillPad is not null && hive.Phase == PhaseRunning)
                await ExecuteAilithSkill(player, hive, skillPad);
            else if (spawner is not null && !spawner.Broken && hive.Phase == PhaseIdle)
                await BreakSpawner(player, hive, spawner, player.Id);
            else if (wall is not null && !wall.Destroyed && hive.Phase == PhaseIdle)
                await DestroyWall(player, hive, wall, player.Id);
            else if (chest is not null && !chest.Opened)
                await OpenHiveChest(player, hive, chest);
            Save(instance, hive);
        }
        finally
        {
            pendingKills = DrainPendingKills(hive.PendingKills);
            hive.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        await FinishKills(player, pendingKills);
        return true;
    }

    /// <summary>Handles C-&gt;S <c>BrequelActivateEncounterSkill</c> (ClientLeagueAction#44) when triggered via hotkey/UI.</summary>
    public async Task<bool> OnActivateEncounterSkill(Player player, uint targetOrIndex)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive || hive.Phase != PhaseRunning) return false;
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        await hive.Gate.WaitAsync();
        try
        {
            // Only the pad the client named (its object id, or a skill row): another ready pad used to fire in its place,
            // so a key pressed during a cooldown spent the other skills one by one.
            var pad = hive.Skills.FirstOrDefault(s => s.Id == targetOrIndex)
                ?? hive.Skills.FirstOrDefault(s => s.Ready && (uint)s.SkillRow == targetOrIndex);
            if (pad is null) return false;
            if (!pad.Ready) return true;
            await ExecuteAilithSkill(player, hive, pad);
            Save(instance, hive);
        }
        finally
        {
            pendingKills = DrainPendingKills(hive.PendingKills);
            hive.Gate.Release();
        }
        await FinishKills(player, pendingKills);
        return true;
    }

    /// <summary>Starts the retail activation animation and delay: the stabiliser shows interaction_state=1, then
    /// <see cref="DefenseActivationSeconds"/> later <see cref="StartDefense"/> begins the wave defence.</summary>
    async Task BeginDefenseActivation(Player player, HiveState hive)
    {
        if (hive.Phase != PhaseIdle || hive.DefenseStartAt > 0) return;
        hive.DefenseStartAt = AreaTime(player) + DefenseActivationSeconds;
        if (player.Instance is { } instance) Save(instance, hive);
        await SetObjectStates(player, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", 0));
    }

    async Task StartDefense(Player player, HiveState hive)
    {
        double now = AreaTime(player);
        hive.DefenseStartAt = 0;
        hive.Phase = PhaseRunning;
        hive.Wave = 1;
        hive.WaveKills = 0;
        hive.WaveSpawned = 0;
        hive.FinalKillsMetAt = 0;
        hive.WaveStartedAt = now;
        hive.NextSpawnAt = now + 0.5;
        hive.NextAilithHitAt = now + 2.0;

        var members = Members(player);
        if (!hive.EnvironmentOn && DefenceEnvironmentEntries() is { Length: > 0 } entries)
        {
            await AreaEnvironments.SetMany(player, "breach", entries, "0x00df Hive environment and music on");
            hive.EnvironmentOn = true;
        }
        hive.EnvPlayers.Clear();
        await SyncBurningAuras(player, members, hive, now);

        await SetObjectStates(player, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", PhaseRunning));

        // Remove any idle wild Ailith NPC before spawning the combat ally monster at the same cell.
        await RemoveWildAilithsAsync(members, hive);

        // Spawn Ailith (ChayulaFarmerWild) as defendable ally at the Hive core
        if (Monsters.Find(ChayulaFarmerWildMonsterId) is { Supported: true } ailithVariety)
        {
            uint aid = await SpawnMonster(player, ailithVariety, AreaLevel(player), MonsterRarity.Unique,
                hive.AilithX, hive.AilithY, alone: false, friendly: true, scripted: true,
                owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
            if (aid != 0)
            {
                hive.AilithId = aid;
                foreach (var member in members)
                    await EnsureAilithNpcAsync(member, hive.AilithNpcByPlayer, (hive.AilithX, hive.AilithY));
                await SetMonsterStates(player, aid, ("exists", 1), ("bomb_defence", PhaseRunning),
                    ("number_of_hits", 0), ("total_number_of_hits", hive.MaxHits), ("shielded", 0));
            }
        }

        // Enable all Ailith encounter skill pads
        foreach (var pad in hive.Skills)
        {
            pad.Ready = true;
            pad.Activated = false;
            await SetObjectStates(player, pad.Id, SkillObjectType,
                ("activated", 0), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 1));
        }

        // The rifts open: every spawner whose cover was burnt, and at least MinActiveSpawners of them. The walls no longer
        // burn at a touch (3.27: "Once the encounter begins, walking near the hive walls or attacking them will no longer
        // destroy them"); the waves and Ailith's skills take them down from now on.
        foreach (var sp in hive.Spawners.Where(s => s.Broken)) sp.Active = true;
        var rngStart = AreaRng(player);
        foreach (var sp in hive.Spawners.Where(s => !s.Active).OrderBy(_ => rngStart.Next())
                     .Take(Math.Max(0, MinActiveSpawners - hive.Spawners.Count(s => s.Active))).ToList())
            await OpenRift(player, sp);
        foreach (var sp in hive.Spawners)
            await SetObjectStates(player, sp.SpawnerId, SpawnerType, ("spawning", sp.Active ? 2 : 1), ("spawned", sp.Active ? 1 : 0));
        foreach (var wall in hive.Walls.Where(w => !w.Destroyed))
            await SetObjectStates(player, wall.Id, BlockerType, ("breakable_by_players", 0));

        await SendHiveRulesetUpdate(members, hive);
        bool firstTime = members.Any(m => !m.Character.HasLeagueQuestFlag(BreachHub.LqfTutorialEncounterComplete));
        foreach (var m in members)
        {
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialAilithCalledIn, on: true);
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: false);
        }
        // Note: chayulafarmer.ot's on_start_Emerge already plays Ailith_Wild_FortPortalIn_Random / TutorialFortPortInOne+Two
        // (speaker ChayulaFarmerWild monster row 771). Because the server spawns the monster directly with exists=1 (no Emerge
        // clip), EmitAilithVoiceAsync runs here without double-voice; remove/guard it if switched to Emerge playback.
        await EmitAilithVoiceAsync(members, hive.AilithNpcByPlayer,
            firstTime && AilithFirstPortalInVoices.Length > 0 ? AilithFirstPortalInVoices : AilithPortalInVoices,
            firstTime ? "FortFirstTimePortalIn" : "FortPortalIn", fallbackObjectId: hive.AilithId);
        Console.WriteLine($"[breach] Hive defense started in {player.Layout.Id} ({hive.TotalWaves} waves)");
    }

    public async Task Step(Player runner, double seconds)
    {
        if (runner.Instance is not { } instance || Of(instance) is not { } hive || !Current(runner) || runner.Paused
            || !IsMonsterRunner(runner)) return;
        if (hive.Phase is PhaseSucceeded or PhaseFailed && !hive.EnvironmentOn && !hive.Stage2Incomplete) return;
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        if (!await hive.Gate.WaitAsync(0)) return;
        try
        {
            if (hive.Phase == PhaseIdle && hive.DefenseStartAt > 0 && AreaTime(runner) >= hive.DefenseStartAt)
            {
                try { await StartDefense(runner, hive); }
                finally { if (!_unloaded) Save(instance, hive); }
                if (_unloaded || !Current(runner)) return;
            }
            if (hive.Phase == PhaseSucceeded)
            {
                if (_unloaded || !Current(runner)) return;
                double sinceSuccess = AreaTime(runner) - hive.SuccessStartedAt;
                if (hive.SuccessStage == 1 && sinceSuccess >= HiveWallExplosionSeconds)
                {
                    bool visualsDone = await SendHiveSuccessVisualsAsync(runner, hive);
                    if (_unloaded || !Current(runner)) return;
                    Save(instance, hive);
                    if (visualsDone)
                    {
                        hive.SuccessStage = 2;
                        Save(instance, hive);
                    }
                }
                if (hive.SuccessStage == 2 && sinceSuccess >= HiveSuccessStageDelaySeconds)
                {
                    var stage3Members = Members(runner);
                    hive.SuccessStage = 3;
                    try
                    {
                        await SendHiveRulesetUpdate(stage3Members, hive);
                        if (_unloaded) return;
                        await RemoveAilithNpc(stage3Members, hive, clearRemaining: false);
                    }
                    catch
                    {
                        hive.SuccessStage = 2;
                        throw;
                    }
                    if (_unloaded) return;
                    Save(instance, hive);
                    if (!Current(runner)) return;
                }
                if (hive.SuccessStage == 3
                    && sinceSuccess >= HiveSuccessStageDelaySeconds + HiveEndEnvClearSeconds)
                {
                    if (hive.EnvironmentOn)
                    {
                        await ClearHiveEnvironmentAsync(runner);
                        if (_unloaded) return;
                        hive.EnvironmentOn = false;
                        Save(instance, hive);
                        if (!Current(runner)) return;
                    }
                    var reconcileMembers = Members(runner);
                    if (!reconcileMembers.Contains(runner)) reconcileMembers.Insert(0, runner);
                    hive.SuccessStage = 4;
                    List<Player> delivered;
                    try
                    {
                        await SendHiveRulesetUpdate(reconcileMembers, hive);
                        if (_unloaded) return;
                        delivered = await SwapToWildAilithAsync(reconcileMembers, hive,
                            TutorialDoneMap(reconcileMembers, hive), emitSuccessVoice: true);
                    }
                    catch
                    {
                        hive.SuccessStage = 3;
                        throw;
                    }
                    if (_unloaded) return;
                    ConsumeFirstCompletionIds(hive, delivered);
                    PruneStaleAilithNpcs(instance, hive);
                    hive.Stage2Incomplete = false;
                    Save(instance, hive);
                    if (!Current(runner)) return;
                }
                if (hive.SuccessStage >= 4 && (hive.EnvironmentOn || hive.Stage2Incomplete))
                {
                    if (hive.EnvironmentOn)
                    {
                        await ClearHiveEnvironmentAsync(runner);
                        if (_unloaded) return;
                        hive.EnvironmentOn = false;
                        Save(instance, hive);
                        if (!Current(runner)) return;
                    }
                    var reconcileMembers = Members(runner);
                    if (!reconcileMembers.Contains(runner)) reconcileMembers.Insert(0, runner);
                    await SendHiveRulesetUpdate(reconcileMembers, hive);
                    if (_unloaded) return;
                    var delivered = await SwapToWildAilithAsync(reconcileMembers, hive,
                        TutorialDoneMap(reconcileMembers, hive), emitSuccessVoice: false);
                    if (_unloaded) return;
                    ConsumeFirstCompletionIds(hive, delivered);
                    PruneStaleAilithNpcs(instance, hive);
                    hive.Stage2Incomplete = false;
                    Save(instance, hive);
                }
                return;
            }
            if (hive.Phase == PhaseFailed)
            {
                if (hive.EnvironmentOn)
                {
                    await ClearHiveEnvironmentAsync(runner);
                    hive.EnvironmentOn = false;
                    Save(instance, hive);
                }
                return;
            }
            double now = AreaTime(runner);
            var members = Members(runner);
            var memberPositions = new (int X, int Y)[members.Count];
            for (int i = 0; i < members.Count; i++)
                memberPositions[i] = members[i].Walk.Position(now);
            var atlas = AtlasOf(runner, hive);
            bool dirty = false;

            // Track ChayulaTutorial Hive spotting and wild Ailith portal-in while idle
            if (hive.Phase == PhaseIdle)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m.PlayerLife == 0) continue;
                    var (mx, my) = memberPositions[i];
                    double dist = double.Hypot(hive.CentreX - mx, hive.CentreY - my);
                    if (dist <= 85 && hive.SpottedPlayers.Add(m.Id))
                    {
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfNpcSeen);
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialHiveSpotted);
                    }
                    if (dist <= 32 && hive.CentreSpottedPlayers.Add(m.Id))
                    {
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialHiveCentreSpotted);
                        uint wildId = await EnsureWildAilithAsync(m, hive, portalIn: true);
                        bool tutorialDone = m.Character.HasLeagueQuestFlag(BreachHub.LqfTutorialEncounterComplete);
                        if (wildId != 0 && !tutorialDone)
                        {
                            var capturedMember = m;
                            uint capturedWildId = wildId;
                            var capturedInstance = runner.Instance;
                            var capturedArea = runner.Area;
                            // Wait for chayulafarmerwild.ot's 1.2s PortalIn emerge clip before playing her pre-Hive comment.
                            SendAfter(capturedMember, 1.2, async () =>
                            {
                                if (_unloaded || capturedMember.Closed || capturedMember.LeavingArea
                                    || capturedMember.PlayerLife == 0 || !capturedMember.Connection.PlayerSent
                                    || hive.Phase != PhaseIdle
                                    || !ReferenceEquals(capturedMember.Instance, capturedInstance) || capturedMember.Area != capturedArea) return;
                                await CallNpcFunction(capturedMember, capturedWildId, "BeforeFirstHiveDefeatedComment", FunctionArg.Objects(capturedMember.Id));
                            });
                        }
                    }
                }
            }

            await SyncBurningAuras(runner, members, hive, now);

            // Before the defence a player burns the walls and the spawners' covers by walking up to them (the flare aura):
            // each burn shows the aura's wave at the player, with its sound.
            if (hive.Phase is PhaseIdle)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m.PlayerLife == 0 || !hive.AuraPlayers.Contains(m.Id)) continue;
                    var (mx, my) = memberPositions[i];
                    List<WallObj>? burnt = null;
                    for (int w = 0; w < hive.Walls.Count; w++)
                    {
                        var wall = hive.Walls[w];
                        if (!wall.Destroyed && double.Hypot(wall.X - mx, wall.Y - my) <= WallBurnRadius)
                            (burnt ??= []).Add(wall);
                    }
                    if (burnt is null) continue;
                    foreach (var wall in burnt) await DestroyWall(runner, hive, wall, m.Id);
                    dirty = true;
                }
                for (int s = 0; s < hive.Spawners.Count; s++)
                {
                    var sp = hive.Spawners[s];
                    if (sp.Broken) continue;
                    Player? breaker = null;
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i].PlayerLife == 0) continue;
                        var (mx, my) = memberPositions[i];
                        if (double.Hypot(sp.X - mx, sp.Y - my) <= CoverBurnRadius) { breaker = members[i]; break; }
                    }
                    if (breaker is not null)
                    {
                        await BreakSpawner(runner, hive, sp, breaker.Id);
                        dirty = true;
                    }
                }
            }

            if (hive.Phase == PhaseRunning)
            {
                // Refresh skill pad cooldowns (except Wall Destruction which is permanently removed at Wave 4)
                foreach (var pad in hive.Skills)
                {
                    if (pad.SkillRow == 8 && hive.Wave >= 4)
                    {
                        if (pad.Ready)
                        {
                            pad.Ready = false;
                            await SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0));
                            dirty = true;
                        }
                        continue;
                    }
                    if (!pad.Ready && pad.CooldownUntil > 0 && now >= pad.CooldownUntil)
                    {
                        pad.Ready = true;
                        pad.Activated = false;
                        await SetObjectStates(runner, pad.Id, SkillObjectType,
                            ("activated", 0), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 1));
                        dirty = true;
                    }
                }

                UpdateAilithDecoy(runner, hive.Monsters, (hive.DecoyX, hive.DecoyY), hive.DecoyUntil, now, ref hive.DecoyTarget);

                // Clear Ailith shield when expired
                if (hive.ShieldUntil > 0 && now >= hive.ShieldUntil)
                {
                    hive.ShieldUntil = 0;
                    if (hive.AilithId != 0) await SetMonsterStates(runner, hive.AilithId, ("shielded", 0));
                    await SendHiveRulesetUpdate(members, hive);
                    dirty = true;
                }

                // Bombard the Hiveborn's meteor shower
                if (now < hive.BombardUntil && now >= hive.NextMeteorAt)
                {
                    hive.NextMeteorAt = now + MeteorInterval;
                    await DropMeteor(runner, hive.Monsters, hive.PendingKills, (hive.CentreX, hive.CentreY), AreaLevel(runner), atlas,
                        AreaRng(runner));
                }

                // The Dreamer's Flame walls burn what stands in them
                if (hive.FlameWalls.Count > 0 && now >= hive.NextFlameWallTickAt)
                {
                    hive.NextFlameWallTickAt = now + FlameWallTickSeconds;
                    await BurnFlameWalls(runner, hive.FlameWalls, hive.Monsters, hive.PendingKills,
                        FlameBurnHit(AreaLevel(runner), atlas), AreaRng(runner));
                }

                // Enhanced Flame Aura periodic burn around players
                if (hive.AuraUntilByPlayer.Count > 0 && now >= hive.NextAuraTickAt)
                {
                    hive.NextAuraTickAt = now + 1.0;
                    foreach (uint id in hive.AuraUntilByPlayer.Keys.Where(id => hive.AuraUntilByPlayer[id] <= now).ToArray())
                        hive.AuraUntilByPlayer.Remove(id);
                    var burn = FlameBurnHit(AreaLevel(runner), atlas);
                    for (int i = 0; i < members.Count; i++)
                    {
                        var m = members[i];
                        if (m.PlayerLife == 0 || !hive.AuraUntilByPlayer.ContainsKey(m.Id)) continue;
                        var at = memberPositions[i];
                        await DamageHiveMonstersNear(runner, hive, at, 28, burn, AreaRng(runner));
                        // The Enhanced Flame burns the Hive walls near its bearer down too.
                        foreach (var wall in hive.Walls.Where(w => !w.Destroyed && double.Hypot(w.X - at.X, w.Y - at.Y) <= 28).ToList())
                        {
                            await DestroyWall(runner, hive, wall, m.Id);
                            dirty = true;
                        }
                    }
                }

                // Non-final waves keep spawning up to the alive cap until their kills are made; the final wave stops at its quota
                // (refilling only if empty). The quota grows with the open rifts.
                int quota = KillsForWave(hive.Wave, hive.Spawners.Count(s => s.Active));
                bool lastWave = hive.Wave >= hive.TotalWaves;
                bool needFinalRefill = lastWave && hive.WaveKills < quota
                    && !hive.Monsters.Any(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
                if (now >= hive.NextSpawnAt && (!lastWave || hive.WaveSpawned < quota || needFinalRefill))
                {
                    hive.NextSpawnAt = now + WaveSpawnInterval;
                    // A pack from every second open rift: the more were opened, the faster the Hiveborn come.
                    int packs = Math.Max(1, (hive.Spawners.Count(s => s.Active) + 1) / 2);
                    for (int i = 0; i < packs && (!lastWave || hive.WaveSpawned < quota || (needFinalRefill && i == 0)); i++)
                        await SpawnWavePack(runner, hive, atlas);
                    dirty = true;
                }

                // Check monsters hitting Ailith
                if (now >= hive.NextAilithHitAt)
                {
                    hive.NextAilithHitAt = now + AilithCheckInterval;
                    bool shielded = hive.ShieldUntil > now;
                    bool decoyActive = hive.DecoyUntil > now;
                    var defendTarget = (hive.AilithX, hive.AilithY);
                    int attackers = 0;
                    foreach (uint id in hive.Monsters)
                    {
                        if (!runner.Area.Monsters.TryGetValue(id, out var mon) || mon.Dead || mon.Life == 0) continue;
                        var pos = mon.Walk.Position(now);
                        if (double.Hypot(pos.X - defendTarget.Item1, pos.Y - defendTarget.Item2) <= 10)
                            attackers++;
                    }
                    if (attackers > 0 && !shielded && !decoyActive)
                    {
                        // One segment per hit, then a short immunity before the next one can land.
                        hive.HitsTaken += 1;
                        hive.NextAilithHitAt = now + AilithImmuneSeconds;
                        if (hive.AilithId != 0)
                            await SetMonsterStates(runner, hive.AilithId, ("number_of_hits", hive.HitsTaken));
                        await SendHiveRulesetUpdate(members, hive);
                        dirty = true;
                        if (hive.HitsTaken >= hive.MaxHits)
                        {
                            await FailDefense(runner, members, hive);
                            dirty = true;
                        }
                        else if (now >= hive.NextBeingHitVoiceAt)
                        {
                            hive.NextBeingHitVoiceAt = now + 7.0;
                            await EmitAilithVoiceAsync(members, hive.AilithNpcByPlayer,
                                AilithBeingHitVoices, "FortBeingHit", fallbackObjectId: hive.AilithId);
                        }
                    }
                }

                // Wave advancement: a wave ends when its kills are made
                if (hive.Phase == PhaseRunning && hive.WaveKills >= quota)
                {
                    if (hive.Wave < hive.TotalWaves)
                    {
                        hive.Wave++;
                        await AdvanceHiveStructure(runner, hive);
                        hive.WaveStartedAt = now;
                        hive.WaveKills = 0;
                        hive.WaveSpawned = 0;
                        await SendHiveRulesetUpdate(members, hive);
                        if (hive.Wave >= hive.TotalWaves && !hive.NearSuccessVoiceSent)
                        {
                            hive.NearSuccessVoiceSent = true;
                            await EmitAilithVoiceAsync(members, hive.AilithNpcByPlayer,
                                AilithNearSuccessVoices, "FortNearSuccess", fallbackObjectId: hive.AilithId);
                        }
                        dirty = true;
                    }
                    else
                    {
                        // The final wave is done once its kills are made and no Hiveborn is left standing; stragglers go after StragglerSeconds.
                        int alive = hive.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
                        if (hive.FinalKillsMetAt == 0) { hive.FinalKillsMetAt = now; dirty = true; }
                        if (alive > 0 && now - hive.FinalKillsMetAt >= StragglerSeconds)
                        {
                            await ClearMonsters(runner, hive.Monsters, hive.AllMonsterIds);
                            alive = 0;
                        }
                        if (alive == 0)
                        {
                            await SucceedDefense(runner, members, hive, atlas);
                            dirty = true;
                        }
                    }
                }
            }

            if (dirty || hive.Checkpoint.Dirty) Save(instance, hive);
        }
        finally
        {
            pendingKills = DrainPendingKills(hive.PendingKills);
            hive.Gate.Release();
        }
        await FinishKills(runner, pendingKills);
    }

    public Task OnMonsterKilled(MonsterKill kill)
    {
        if (_unloaded || kill.Player.Instance is not { } instance || Of(instance) is not { } hive
            || !hive.AllMonsterIds.ContainsKey(kill.Monster.ObjectId)) return Task.CompletedTask;
        return CreditDeath(kill, instance, hive, indirect: false);
    }

    internal async Task CreditDeath(MonsterKill kill, InstanceState instance, HiveState hive, bool indirect)
    {
        var player = kill.Player;
        await hive.Gate.WaitAsync();
        try
        {
            if (_unloaded || !_hives.TryGetValue(instance, out var current) || current != hive
                || hive.Phase is PhaseSucceeded or PhaseFailed || !hive.AllMonsterIds.ContainsKey(kill.Monster.ObjectId)) return;
            var actor = ReferenceEquals(player.Instance, instance) && Current(player)
                ? player
                : instance.PlayersExcept(0).FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && Current(p));
            if (actor is null || !hive.CreditedDeaths.Add(kill.Monster.ObjectId)) return;
            if (indirect) hive.IndirectKills++;
            ScheduleCorpseRemoval(actor, kill.Monster.ObjectId);
            hive.Kills++;
            if (hive.Phase == PhaseRunning) hive.WaveKills++;
            hive.EnragedMonsterIds.Remove(kill.Monster.ObjectId);
            var counts = (hive.Kills, hive.WaveKills, hive.IndirectKills, hive.PendingHiveblood);
            var credited = new HashSet<uint>(hive.CreditedDeaths);
            var enragedIds = new HashSet<uint>(hive.EnragedMonsterIds);
            var gifts = new List<string>(hive.PendingWombgifts);
            hive.Checkpoint.Publish(0, copy =>
            {
                (copy.Kills, copy.WaveKills, copy.IndirectKills, copy.PendingHiveblood) = counts;
                copy.CreditedDeaths = credited;
                copy.EnragedMonsterIds = enragedIds;
                copy.PendingWombgifts = gifts;
            });
        }
        finally { hive.Gate.Release(); }
    }

    async Task SpawnWavePack(Player runner, HiveState hive, BreachAtlas atlas)
    {
        if (FortPacks.Count == 0 || hive.Spawners.Count == 0) return;
        int alive = hive.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
        if (alive >= 42) return;
        var rng = AreaRng(runner);
        var open = hive.Spawners.Where(s => s.Active).ToList();
        if (open.Count == 0) open = hive.Spawners;
        var spawner = open[rng.Next(open.Count)];
        // The pack rises on the rift's way in to the hand, but inside the wake zone of a player: a pack farther out (the
        // rifts stand up to 255 cells out) slept where it rose and never came (live 2026-11-30).
        double now = AreaTime(runner);
        var players = Members(runner).Where(m => m.PlayerLife > 0).Select(m => m.Walk.Position(now)).ToArray();
        (int X, int Y) anchor = (spawner.X, spawner.Y);
        for (double t = 0; t <= 0.95; t += 0.05)
        {
            int x = (int)Math.Round(spawner.X + (hive.CentreX - spawner.X) * t), y = (int)Math.Round(spawner.Y + (hive.CentreY - spawner.Y) * t);
            if (!Reachable(runner.Layout, hive, x, y)) continue;
            anchor = (x, y);
            if (players.Length == 0 || players.Any(p => Math.Max(Math.Abs(x - p.X), Math.Abs(y - p.Y)) <= HiveWakeMargin)) break;
        }
        var pack = FortPacks[rng.Next(FortPacks.Count)];
        var rarity = hive.Wave >= hive.TotalWaves && rng.Next(3) == 0 ? MonsterRarity.Rare : atlas.RollPackRarity(rng);
        byte level = AreaLevel(runner);
        bool enraged = hive.EnrageActive;
        var extra = atlas.BuildMonsterMods(level, isBoss: false, brokenSpawners: hive.BrokenSpawners, enraged: enraged);
        var layout = runner.Layout;
        bool Open(int x, int y) => Reachable(layout, hive, x, y);
        var spawns = AreaPopulation.AtPacks([(pack, anchor.X, anchor.Y, rarity)], Open,
            v => Monsters.Find(v.ToString()) is { Supported: true }, rng.Next(), MapModsOf(runner)?.PackSizeFactor ?? 1.0);
        using (HoldMonstersRemaining(runner))
        {
            foreach (var spawn in spawns)
            {
                if (Monsters.Find(spawn.Variety.ToString()) is not { Supported: true } variety || variety.Id == WildBossId) continue;
                // The Hiveborn come for the defence at once and hunt the players across the walls, with minimap_icon baked
                // into 0x02bb.
                var risen = BreachFortress.Hunter(variety);
                uint id = await SpawnMonster(runner, risen, level, spawn.Rarity, spawn.X, spawn.Y,
                    alone: false, extraMods: extra, bulk: true, shape: o => WithMinimapIcon(risen, o), owned: (_, m) => m.Aggro = true);
                if (id == 0) continue;
                hive.Monsters.Add(id);
                hive.AllMonsterIds.TryAdd(id, 0);
                if (enraged) hive.EnragedMonsterIds.Add(id);
                hive.WaveSpawned++;
                if (runner.Area.Monsters.TryGetValue(id, out var mon))
                {
                    mon.Aggro = true;
                    mon.SummonerId = hive.StabiliserId;
                }
            }
        }
        await SendRemainingMonsters(runner);
    }

    /// <summary>A wall of the Dreamer's Flame: it stands, burning the Hiveborn in it, until the encounter ends (3.27.0
    /// Hotfix 6: "Conjure a wall of the Dreamer's Flame is now removed when the Breach Hive encounter ends").</summary>
    public sealed class FlameWall
    {
        public uint Art { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
    }

    /// <summary>How far a flame wall's segment burns from its point, and how often. ESTIMATED (no numbers in the client data).</summary>
    const double FlameWallRadius = 9, FlameWallTickSeconds = 1.0;
    /// <summary>A wall's segments (ChayulaFlameWallSegment.ot, one flamewall.ao each), their spacing, and how far out from
    /// the centre it stands, across the Hiveborn's way in. ESTIMATED.</summary>
    const int FlameWallSegments = 9, FlameWallSpacing = 6, FlameWallOut = 30;
    /// <summary>flamewall.ao's clips: its rig (fxRIG.amd) has one animation, animationPreSet (0), and the .ao's views follow
    /// it: end (1, the dissolve), loop (2), start (3, the eruption). Clip 1 was sent as the loop, so the wall dissolved as it
    /// rose and nothing showed (live 2026-11-30). As ChayulaFlameWallSegment.ot: start, then loop while active, end at the
    /// close (with FlameWall_Erupt, _Loop and _Dissolve).</summary>
    const uint FlameWallEndClip = 1, FlameWallLoopClip = 2, FlameWallStartClip = 3;
    const double FlameWallStartSeconds = 1.0, FlameWallEndSeconds = 2.5;

    /// <summary>Raises a flame wall across the way from <paramref name="centre"/> towards <paramref name="at"/>: a line of
    /// burning segments that stays until <see cref="ClearFlameWalls"/>.</summary>
    internal static async Task RaiseFlameWall(Player runner, List<FlameWall> walls, (int X, int Y) at, (int X, int Y) centre)
    {
        double dx = at.X - centre.X, dy = at.Y - centre.Y, len = Math.Max(1, double.Hypot(dx, dy));
        dx /= len; dy /= len;
        double mx = centre.X + dx * FlameWallOut, my = centre.Y + dy * FlameWallOut;
        float rotation = (float)Math.Atan2(dx, -dy);
        var instance = runner.Instance;
        var area = runner.Area;
        for (int i = 0; i < FlameWallSegments; i++)
        {
            double off = (i - (FlameWallSegments - 1) / 2.0) * FlameWallSpacing;
            var cell = ((int)Math.Round(mx - dy * off), (int)Math.Round(my + dx * off));
            uint id = runner.TakeObjectId();
            var blob = new EffectObject(cell.Item1, cell.Item2, FlameWallArt)
            {
                Flags0 = EffectObject.FixedRotation, Rotation = rotation, AnimatedFlags = 9, AnimationId = FlameWallStartClip,
            }.Blob();
            await global::Game.SendToAreaMembers(Members(runner), member => SendWorldCreate(member, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                i == 0 ? $"0x02bb Breach flame wall ({FlameWallSegments} segments) at ({(int)mx}, {(int)my})" : null, wake: true, awaitBirth: false));
            uint segment = id;
            SendAfter(runner, FlameWallStartSeconds, async () =>
            {
                if (instance is not null && global::Game.LiveAreaPlayer(runner, instance) is { } live && live.Area == area
                    && walls.Any(w => w.Art == segment))
                    await global::Game.SendToAreaMembers(Members(live), member => SendWorldRecord(member, segment,
                        InstanceProtocol.AnimationUpdate(segment, 0, FlameWallLoopClip, 1f), null));
            });
            walls.Add(new FlameWall { Art = id, X = cell.Item1, Y = cell.Item2 });
        }
    }

    /// <summary>Each standing flame wall burns the encounter's monsters near it, once a <see cref="FlameWallTickSeconds"/>.</summary>
    internal static async Task BurnFlameWalls(Player runner, List<FlameWall> walls, List<uint> monsters,
        List<(uint Id, SpawnedMonster Monster)> pending, DamagePacket burn, Random rng)
    {
        foreach (var wall in walls.ToList())
            await DamageMonstersNear(runner, monsters, pending, (wall.X, wall.Y), FlameWallRadius, burn, rng);
    }

    /// <summary>Bakes <c>minimap_icon = 1</c> into a defence wave monster's initial <c>0x02bb</c> create blob while
    /// preserving <see cref="MonsterStates.DefaultVisibleStates"/> (so BrequelMonster.ot's red minimap dot shows without
    /// an extra <c>0x02bc</c> per monster).</summary>
    internal static MonsterObject WithMinimapIcon(MonsterCatalog.Variety variety, MonsterObject monster)
    {
        var sm = MonsterStates.DefaultVisibleStates(variety, monster.StateMachine);
        if (sm is not null && sm.IndexOf("minimap_icon") >= 0)
            sm = sm.Set("minimap_icon", 1);
        return ReferenceEquals(sm, monster.StateMachine) ? monster : monster with { StateMachine = sm };
    }

    /// <summary>Takes every flame wall down (the encounter ended).</summary>
    internal static async Task ClearFlameWalls(Player runner, List<FlameWall> walls)
    {
        var all = walls.ToList();
        walls.Clear();
        if (all.Count == 0) return;
        // Each segment dissolves (its end clip), then goes.
        var members = Members(runner);
        foreach (var wall in all)
            await global::Game.SendToAreaMembers(members, member => SendWorldRecord(member, wall.Art,
                InstanceProtocol.AnimationUpdate(wall.Art, 0, FlameWallEndClip, 1f), null));
        var instance = runner.Instance;
        var area = runner.Area;
        SendAfter(runner, FlameWallEndSeconds, async () =>
        {
            if (instance is null || global::Game.LiveAreaPlayer(runner, instance) is not { } live || live.Area != area) return;
            var liveMembers = Members(live);
            foreach (var wall in all)
                await global::Game.SendToAreaMembers(liveMembers, member => SendWorldRemoval(member, wall.Art, null));
        });
    }

    /// <summary>The Ailith the players see: the NPC (Metadata/NPC/League/Chayula/ChayulaFarmerWild, the Ailith the client draws
    /// in the Monastery), created already existing, at the defended monster's cell. The monster Ailith (ChayulaFarmer.ot) keeps
    /// the defence (hits, shield, states) while the per-player NPC renders her reliably.</summary>
    internal static async Task<uint> ShowAilithNpc(Player player, (int X, int Y) at, float rotation = 0)
    {
        if (Npcs.Find(ChayulaFarmerNpcType) is not { Supported: true } npc) return 0;
        // Through the NPC system (as a town NPC): she is clickable and her talks (Wild #771-773, BreachHub) answer.
        return await SpawnNpc(player, npc with { StateMachine = npc.StateMachine?.Set("exists", 1) }, at.X, at.Y, rotation);
    }

    /// <summary>Ensures a per-player Ailith NPC exists for <paramref name="member"/>, tracking its private object id.</summary>
    internal static async Task<uint> EnsureAilithNpcAsync(Player member, Dictionary<uint, uint> byPlayer, (int X, int Y) at, float rotation = 0)
    {
        if (member.Closed || member.LeavingArea) return 0;
        if (byPlayer.TryGetValue(member.Id, out uint existing) && existing != 0)
        {
            lock (member.Npcs)
                if (member.Npcs.ContainsKey(existing)) return existing;
        }
        uint npcId = await ShowAilithNpc(member, at, rotation);
        if (npcId != 0) byPlayer[member.Id] = npcId;
        return npcId;
    }

    /// <summary>Removes per-player private NPCs tracked in <paramref name="byPlayer"/> and clears their collision blockers.</summary>
    internal static async Task RemovePlayerNpcsAsync(IReadOnlyList<Player> members, Dictionary<uint, uint> byPlayer, string label,
        bool clearRemaining = true)
    {
        if (byPlayer.Count == 0) return;
        foreach (var member in members)
        {
            if (!byPlayer.Remove(member.Id, out uint npcId) || npcId == 0) continue;
            bool had, wasTalking;
            lock (member.Npcs)
            {
                had = member.Npcs.Remove(npcId);
                wasTalking = EndNpcTalk(member, npcId);
            }
            member.RemoveBlocker(npcId);
            if ((!had && !wasTalking) || member.Closed || member.LeavingArea) continue;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = member;
            try
            {
                if (wasTalking)
                    await Send(member, InstanceNpcs.Talk(0), $"0x0084 end {label} 0x{npcId:x} talk before removal");
                if (had)
                    await SendWorldRemoval(member, npcId, $"0x02bd remove {label} 0x{npcId:x}");
            }
            catch (Exception ex) when (IsOutputFailure(member, ex)) { }
            finally { Program.ViewOf.Value = previousView; }
        }
        if (clearRemaining) byPlayer.Clear();
    }

    // ---- Ailith's skills on screen ----------------------------------------------------------------------------------

    /// <summary>The art each Ailith skill shows, from the client's own Chayula effects (MiscAnimated rows 7884-7945 and the
    /// League_Chayula folders): the skills used to deal their damage with nothing drawn.</summary>
    const string FlameWallArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/HiveEncounter/ChayulaSkills/PurpleFlameWall/flamewall.ao";
    const string FreezePulseArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/FreezePulse/freeze_pulse.ao";
    internal const int AilithHealSegments = 6;
    internal static void UpdateAilithDecoy(Player runner, IReadOnlyList<uint> monsters,
        (int X, int Y) at, double until, double now, ref TotemState.Totem? decoy)
    {
        if (until <= now) return;
        if (decoy is null || decoy.Until != until)
        {
            if (decoy is not null) decoy.Until = now;
            decoy = new(runner.TakeObjectId(), 0, at, 1, until, null)
            {
                EncounterDecoy = true,
                BodySize = 2,
                DecoyRadius = 30,
            };
        }
        TauntToEncounterDecoy(runner, decoy, monsters, now);
    }

    const string DecoyArt = "Metadata/NPC/League/Chayula/ChayulaFarmerClone.ao";
    const string HealArt = "Metadata/Effects/Spells/NPC/League/Chayula/ao/beamcontact.ao";
    const string ShieldArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/AilithShield/ailithshield_01.ao";
    const string EnhancedFlameArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/DoodadBurner/AOs/BreachRighteousFire.ao";
    const string GraspingHandArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/GraftSystem/Active_UulNetol_01/AOs/UG01_BreachArm.ao";
    /// <summary>MiscAnimated BreaquelBurnWave (ExecuteGEAL 164's effect as it burns the BrequelBlockers it reaches): its
    /// sound is DoodadBurner/WaveEffect/Activate.ogg.</summary>
    const string BurnWaveArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/DoodadBurner/AOs/BreachBurn_Wave.ao";
    const string EnrageArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/Wave/AOs/Wave_Hard.ao";

    /// <summary>Draws <paramref name="ao"/> at <paramref name="at"/> (or on <paramref name="parent"/>) for
    /// <paramref name="seconds"/>.</summary>
    internal static async Task ShowArt(Player runner, (int X, int Y) at, string ao, double seconds, float scale = 1f, uint parent = 0)
    {
        if (runner.Closed || runner.LeavingArea) return;
        uint id = runner.TakeObjectId();
        var blob = new EffectObject(at.X, at.Y, ao) { Scale = scale, Flags0 = EffectObject.FixedRotation, Parent = parent }.Blob();
        await global::Game.SendToAreaMembers(Members(runner), member => SendWorldCreate(member, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            null, wake: true, awaitBirth: false));
        var instance = runner.Instance;
        SendAfter(runner, seconds, async () =>
        {
            if (instance is not null && global::Game.LiveAreaPlayer(runner, instance) is { } live)
                await global::Game.SendToAreaMembers(Members(live), member => SendWorldRemoval(member, id, null));
        });
    }

    /// <summary>Where the living <paramref name="monsters"/> within <paramref name="radius"/> of <paramref name="centre"/>
    /// stand, at most <paramref name="max"/> of them (where a skill's meteors or hands land).</summary>
    static List<(int X, int Y)> MonsterSpots(Player runner, List<uint> monsters, (int X, int Y) centre, double radius, int max)
    {
        double now = AreaTime(runner);
        var spots = new List<(int X, int Y)>();
        foreach (uint id in monsters)
        {
            if (spots.Count >= max) break;
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var p = m.Walk.Position(now);
            if (double.Hypot(p.X - centre.X, p.Y - centre.Y) <= radius) spots.Add(p);
        }
        return spots;
    }

    /// <summary>BreachRighteousFire.ao's clips: its rig (fxRIG.amd) has animationPreSet (0), then the views RF_start_01 (1,
    /// the flare up, with Activate and the Idle loop), RF_end_01 (2, the fade) and RF_burn_01 (3, a pulse).</summary>
    const uint FlameEndClip = 2, FlameBurnClip = 3;
    /// <summary>The Enhanced Flame's size: its burn reaches 28 cells (the aura's tick), so it is drawn that wide (the art is
    /// 150 units at scale 1, about 14 cells; drawn at 1 it sat under the player's own effects, live 2026-11-30).</summary>
    const float EnhancedFlameScale = 2f;

    /// <summary>Gain an Enhanced Flame: the purple flame round the player for <paramref name="seconds"/>, pulsing each second as
    /// it burns (the aura's tick), then fading.</summary>
    static async Task ShowEnhancedFlame(Player player, double seconds)
    {
        if (player.Closed || player.LeavingArea) return;
        uint id = player.TakeObjectId();
        var at = player.Walk.Position(AreaTime(player));
        var instance = player.Instance;
        var area = player.Area;
        var blob = new EffectObject(at.X, at.Y, EnhancedFlameArt) { Flags0 = EffectObject.FixedRotation, Parent = player.Id, Scale = EnhancedFlameScale }.Blob();
        await global::Game.SendToAreaMembers(Members(player), member => SendWorldCreate(member, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            $"0x02bb Breach Enhanced Flame 0x{id:x} on 0x{player.Id:x} for {seconds:0} s", wake: true, awaitBirth: false));
        for (int t = 1; t < (int)seconds - 1; t++)
            SendAfter(player, t, async () =>
            {
                if (!player.Closed && !player.LeavingArea && player.Area == area && ReferenceEquals(player.Instance, instance))
                    await global::Game.SendToAreaMembers(Members(player), member => SendWorldRecord(member, id,
                        InstanceProtocol.AnimationUpdate(id, 0, FlameBurnClip, 1f), null));
            });
        SendAfter(player, seconds - 1.7, async () =>
        {
            if (!player.Closed && !player.LeavingArea && player.Area == area && ReferenceEquals(player.Instance, instance))
                await global::Game.SendToAreaMembers(Members(player), member => SendWorldRecord(member, id,
                    InstanceProtocol.AnimationUpdate(id, 0, FlameEndClip, 1f), null));
        });
        SendAfter(player, seconds, async () =>
        {
            if (instance is not null && global::Game.LiveAreaPlayer(player, instance) is { } live && live.Area == area)
                await global::Game.SendToAreaMembers(Members(live), member => SendWorldRemoval(member, id, null));
        });
    }

    /// <summary>Shows Ailith's skill <paramref name="row"/> (BrequelEncounterSkills) used from the pad at
    /// <paramref name="pad"/>, the encounter's centre at <paramref name="centre"/>. Hive and Fortress share it.</summary>
    internal static async Task ShowAilithSkill(Player player, int row, (int X, int Y) centre, (int X, int Y) pad,
        (int X, int Y) ailithAt, uint ailithId, List<uint> monsters)
    {
        switch (row)
        {
            case 2: await ShowArt(player, centre, FreezePulseArt, 2.5); break;
            case 3:
                await ShowArt(player, pad, DecoyArt, 10.0);
                await ShowArt(player, pad, FreezePulseArt, 2.5, 0.4f);
                break;
            case 4: await ShowArt(player, ailithAt, HealArt, 2.0, parent: ailithId); break;
            case 5: await ShowArt(player, ailithAt, ShieldArt, 10.0, parent: ailithId); break;
            case 6: await ShowEnhancedFlame(player, 12.0); break;
            case 7:
                foreach (var at in MonsterSpots(player, monsters, pad, 55, 6)) await ShowArt(player, at, GraspingHandArt, 3.0);
                break;
            case 8: await ShowArt(player, centre, BurnWaveArt, 3.0); break;
            case 9: await ShowArt(player, centre, EnrageArt, 2.5); break;
        }
    }

    async Task ExecuteAilithSkill(Player player, HiveState hive, SkillPad pad)
    {
        if (!pad.Ready) return;
        double now = AreaTime(player);
        var atlas = AtlasOf(player, hive);
        int level = AreaLevel(player);
        pad.Ready = false;
        pad.Activated = true;
        pad.CooldownUntil = now + 14.0;
        await SetObjectStates(player, pad.Id, SkillObjectType,
            ("activated", 1), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 0));

        var origin = (pad.X, pad.Y);
        var rng = AreaRng(player);
        await ShowAilithSkill(player, pad.SkillRow, (hive.CentreX, hive.CentreY), origin, (hive.AilithX, hive.AilithY), hive.AilithId, hive.Monsters);
        switch (pad.SkillRow)
        {
            case 0: // ChayulaFirestormDaemon: Bombard the Hiveborn, a shower of small meteors (Step drops them)
                hive.BombardUntil = now + BombardSeconds;
                hive.NextMeteorAt = now;
                break;
            case 1: // ChayulaFlameWallDaemon: Conjure a wall of the Dreamer's Flame (stands until the encounter ends)
                await RaiseFlameWall(player, hive.FlameWalls, origin, (hive.CentreX, hive.CentreY));
                hive.NextFlameWallTickAt = now;
                break;
            case 2: // ChayulaFreezePulseDaemon: Freeze and Hinder the Hiveborn (GSChayulaSkillFreezePulse: 40-60% cold + chaos)
                await DamageHiveMonstersNear(player, hive, (hive.CentreX, hive.CentreY), 65, AilithSkillHit(FreezePulseEffect, level, atlas), rng,
                    freezeSeconds: PulseFreezeSeconds);
                break;
            case 3: // ChayulaDecoyTotemDaemon: Distract the Hiveborn with a Decoy (its daemon also has GSChayulaSkillFreezePulse)
                hive.DecoyX = pad.X;
                hive.DecoyY = pad.Y;
                hive.DecoyUntil = now + 10.0;
                await DamageHiveMonstersNear(player, hive, origin, 30, AilithSkillHit(FreezePulseEffect, level, atlas), rng, slowSeconds: 2.0);
                break;
            case 4: // ChayulaAilithHealDaemon: Heal Ailith
                hive.HitsTaken = Math.Max(0, hive.HitsTaken - AilithHealSegments);
                if (hive.AilithId != 0)
                {
                    await SetMonsterStates(player, hive.AilithId, ("number_of_hits", hive.HitsTaken));
                    await CallMonsterFunction(player, hive.AilithId, "HealAilith");
                }
                await SendHiveRulesetUpdate(Members(player), hive);
                break;
            case 5: // ChayulaAilithShieldDaemon: Grant Ailith a Shield
                hive.ShieldUntil = now + 10.0;
                if (hive.AilithId != 0) await SetMonsterStates(player, hive.AilithId, ("shielded", 1));
                await SendHiveRulesetUpdate(Members(player), hive);
                break;
            case 6: // ChayulaEnhancedFlameAuraDaemon: Gain an Enhanced Flame
                if (hive.AuraUntilByPlayer.Count == 0)
                    hive.NextAuraTickAt = now + 0.5;
                hive.AuraUntilByPlayer[player.Id] = now + 12.0;
                break;
            case 7: // ChayulaMinefieldDaemon: Summons Grasping Hands (its daemon's skill is GSChayulaSkillFreezePulse)
                await DamageHiveMonstersNear(player, hive, origin, 55, AilithSkillHit(FreezePulseEffect, level, atlas), rng, slowSeconds: 4.0);
                break;
            case 8: // ChayulaWallDestructionDaemon: Destroy the Hive walls around Ailith
                uint wallSource = hive.AilithId != 0 ? hive.AilithId : player.Id;
                foreach (var w in hive.Walls.Where(w => !w.Destroyed))
                    await DestroyWall(player, hive, w, wallSource);
                pad.CooldownUntil = double.MaxValue;
                break;
            case 9: // ChayulaEnrageHivebornDameon: Enrage the Hiveborn
                hive.EnrageStartingWave ??= hive.Wave + 1;
                break;
        }
        if (pad.SkillRow >= 0 && pad.SkillRow < AilithSkillVoices.Length)
            await EmitAilithVoiceAsync(Members(player), hive.AilithNpcByPlayer,
                AilithSkillVoices[pad.SkillRow], $"Ability{pad.SkillRow}", fallbackObjectId: hive.AilithId);
    }

    /// <summary>Each new wave opens one more rift and takes two walls down (BrequelBlocker's ExplodeOut: "the ruleset ...
    /// destroys some doodads each wave"; 3.27 guides: each wave can "Destroy more walls; Add new rifts"). The counts are
    /// ESTIMATED.</summary>
    async Task AdvanceHiveStructure(Player runner, HiveState hive)
    {
        var rng = AreaRng(runner);
        if (hive.Spawners.Where(s => !s.Active).OrderBy(_ => rng.Next()).FirstOrDefault() is { } rift)
        {
            await OpenRift(runner, rift);
            await SetObjectStates(runner, rift.SpawnerId, SpawnerType, ("spawning", 2), ("spawned", 1));
        }
        uint source = hive.AilithId != 0 ? hive.AilithId : runner.Id;
        foreach (var wall in hive.Walls.Where(w => !w.Destroyed).OrderBy(_ => rng.Next()).Take(2).ToList())
            await DestroyWall(runner, hive, wall, source);
    }

    /// <summary>The burning aura on every living player within reach of the Hive before its defence, and off again for
    /// anyone who leaves, dies or once the defence starts. Tracks per-viewer delivery because <c>AreaObjectRecords</c>
    /// excludes player entities from replay, ensuring late joiners and hot-reloaded clients reconcile cleanly.</summary>
    async Task SyncBurningAuras(Player runner, List<Player> members, HiveState hive, double now)
    {
        double zone = WallRings[^1] + AuraZoneMargin;
        bool auraSetChanged = false;
        var removedTargets = new HashSet<uint>();
        foreach (var m in members)
        {
            var (mx, my) = m.Walk.Position(now);
            bool inside = hive.Phase == PhaseIdle && m.PlayerLife > 0 && double.Hypot(hive.CentreX - mx, hive.CentreY - my) <= zone;
            if (inside)
            {
                if (hive.AuraPlayers.Add(m.Id)) auraSetChanged = true;
            }
            else if (hive.AuraPlayers.Remove(m.Id))
            {
                auraSetChanged = true;
                removedTargets.Add(m.Id);
            }
            // The Hive's environment (its ambient sound) for whoever walks into its zone before the defence.
            if (hive.Phase != PhaseIdle || HiveEnvRow is not { } env) continue;
            if (inside && hive.EnvPlayers.Add(m.Id))
                await Send(m, InstanceEnvironments.Data((env, EnvSeconds)), "0x00df Hive environment (entered its zone)");
            else if (!inside && m.PlayerLife > 0 && hive.EnvPlayers.Remove(m.Id))
                await Send(m, AreaEnvironments.BuildPacket(m), "0x00df Hive environment (left its zone)");
        }
        var memberIds = members.Select(static m => m.Id).ToHashSet();
        foreach (uint gone in hive.AuraPlayers.Where(id => !memberIds.Contains(id)).ToList())
        {
            if (hive.AuraPlayers.Remove(gone))
            {
                auraSetChanged = true;
                removedTargets.Add(gone);
            }
        }
        hive.AuraShown.RemoveWhere(pair => !memberIds.Contains(pair.Viewer));

        // Deliver missing adds and pending removals privately per ready viewer (late joiners + hot-reload reconciliation).
        foreach (var viewer in members)
        {
            if (viewer.Closed || viewer.LeavingArea || !viewer.Connection.PlayerSent) continue;
            foreach (uint targetId in hive.AuraPlayers)
            {
                if (!memberIds.Contains(targetId) || !hive.AuraShown.Add((viewer.Id, targetId))) continue;
                await SendPrivateTask(viewer, targetId,
                    InstanceEntities.AddTask(targetId, BurningAuraTaskId, BurningAuraTaskData),
                    $"0x02c2 BrequelDoodadBurningAura task on player 0x{targetId:x} (param {BurningAuraTaskRadius})");
            }
            foreach (uint targetId in removedTargets)
            {
                bool wasShown = hive.AuraShown.Remove((viewer.Id, targetId));
                if (!wasShown && !memberIds.Contains(targetId)) continue;
                await SendPrivateTask(viewer, targetId,
                    InstanceEntities.RemoveTask(targetId, BurningAuraTaskId),
                    $"0x02c5 BrequelDoodadBurningAura task removed from 0x{targetId:x}");
            }
            foreach (var stale in hive.AuraShown.Where(p => p.Viewer == viewer.Id && !hive.AuraPlayers.Contains(p.Target)).ToList())
            {
                hive.AuraShown.Remove(stale);
                await SendPrivateTask(viewer, stale.Target,
                    InstanceEntities.RemoveTask(stale.Target, BurningAuraTaskId),
                    $"0x02c5 BrequelDoodadBurningAura task removed from 0x{stale.Target:x}");
            }
        }

        hive.EnvPlayers.RemoveWhere(id => !memberIds.Contains(id));
        if (auraSetChanged && runner.Instance is { } instance)
            Save(instance, hive);
    }

    static async Task SendPrivateTask(Player viewer, uint targetId, byte[] packet, string log)
    {
        var previousView = ViewOf.Value;
        ViewOf.Value = viewer;
        try { await SendWorldRecord(viewer, targetId, packet, log); }
        finally { ViewOf.Value = previousView; }
    }

    public async Task Leave(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive) return;
        await hive.Gate.WaitAsync();
        try
        {
            hive.AuraShown.RemoveWhere(p => p.Viewer == player.Id);
            hive.EnvPlayers.Remove(player.Id);
            if (!hive.AuraPlayers.Remove(player.Id)) return;
            foreach (var other in Members(player).Where(m => m.Id != player.Id && m.Connection.PlayerSent))
            {
                hive.AuraShown.Remove((other.Id, player.Id));
                await SendPrivateTask(other, player.Id,
                    InstanceEntities.RemoveTask(player.Id, BurningAuraTaskId),
                    $"0x02c5 BrequelDoodadBurningAura task removed from departing 0x{player.Id:x}");
            }
            Save(instance, hive);
        }
        finally { hive.Gate.Release(); }
    }

    /// <summary>A spawner's cover burns and its rift opens, without the reward a player's burn earns.</summary>
    static async Task OpenRift(Player player, SpawnerObj sp)
    {
        sp.Active = true;
        await SetObjectStates(player, sp.CoverId, SpawnerCoverType, ("destroyed", 1), ("minimap_icon_visible", 1));
        await SetObjectBlocked(player, sp.CoverId, SpawnerCoverType, blocked: false);
        await SetObjectStates(player, sp.CoverId, SpawnerCoverType, ("destroyed", 2), ("minimap_icon_visible", 1));
    }

    async Task BreakSpawner(Player player, HiveState hive, SpawnerObj sp, uint sourceId)
    {
        if (sp.Broken) return;
        sp.Broken = true;
        hive.BrokenSpawners++;
        var atlas = AtlasOf(player, hive);
        await CallObjectFunction(player, sp.CoverId, SpawnerCoverType, "ExplodeOut", FunctionArg.Objects(sourceId));
        await SetObjectStates(player, sp.CoverId, SpawnerCoverType, ("destroyed", 1), ("minimap_icon_visible", 1));
        await SetObjectBlocked(player, sp.CoverId, SpawnerCoverType, blocked: false);
        await SetObjectStates(player, sp.SpawnerId, SpawnerType, ("spawning", 2), ("spawned", 1));
        await SetObjectStates(player, sp.CoverId, SpawnerCoverType, ("destroyed", 2), ("minimap_icon_visible", 1));

        // Explosive burn AoE on breaking a spawner (scaled by map_breach_hive_breakable_spawners_area_of_effect_+%)
        double radius = 25.0 * Math.Max(0.5, 1.0 + atlas.BreakableSpawnersAoePct / 100.0);
        int dmg = SkillDamage(AreaLevel(player), atlas, baseDmg: 300);
        await DamageHiveMonstersNear(player, hive, (sp.X, sp.Y), radius, dmg);
        await GiveHiveblood(player, atlas.ScaleHiveblood(player, 20, hive.BrokenSpawners));

        // The purple flame wave: the walls within its reach go, and the spawners it reaches burn in turn.
        await ShowArt(player, (sp.X, sp.Y), BurnWaveArt, 2.0);
        double flame = SpawnerFlameRadius * Math.Max(0.5, 1.0 + atlas.BreakableSpawnersAoePct / 100.0);
        foreach (var wall in hive.Walls.Where(w => !w.Destroyed && double.Hypot(w.X - sp.X, w.Y - sp.Y) <= flame).ToList())
            await DestroyWall(player, hive, wall, sourceId);
        foreach (var next in hive.Spawners.Where(o => !o.Broken && double.Hypot(o.X - sp.X, o.Y - sp.Y) <= flame).ToList())
            await BreakSpawner(player, hive, next, sourceId);
    }

    async Task DestroyWall(Player player, HiveState hive, WallObj wall, uint sourceId)
    {
        if (wall.Destroyed) return;
        wall.Destroyed = true;
        await CallObjectFunction(player, wall.Id, BlockerType, "ExplodeOut", FunctionArg.Objects(sourceId));
        await SetObjectStates(player, wall.Id, BlockerType, ("destroyed", 1), ("breakable_by_players", 0));
        await SetObjectBlocked(player, wall.Id, BlockerType, blocked: false);
    }

    static bool PruneStaleAilithNpcs(InstanceState instance, HiveState hive)
    {
        if (hive.AilithNpcByPlayer.Count == 0) return false;
        var presentIds = instance.PlayersSnapshot.Select(p => p.Id).ToHashSet();
        bool pruned = false;
        foreach (uint id in hive.AilithNpcByPlayer.Keys.ToArray())
            if (!presentIds.Contains(id)) { hive.AilithNpcByPlayer.Remove(id); pruned = true; }
        return pruned;
    }

    /// <summary>Takes the defence's Ailith NPC (<see cref="ShowAilithNpc"/>) away when the defence ends: the idle wild Ailith
    /// (<see cref="EnsureWildAilithAsync"/>) stands there after it.</summary>
    static Task RemoveAilithNpc(IReadOnlyList<Player> members, HiveState hive, bool clearRemaining = true) =>
        RemovePlayerNpcsAsync(members, hive.AilithNpcByPlayer, "defence Ailith", clearRemaining);

    static Task RemoveWildAilithsAsync(IReadOnlyList<Player> members, HiveState hive) =>
        RemovePlayerNpcsAsync(members, hive.WildAilithByPlayer, "idle wild Ailith");

    static async Task<uint> EnsureWildAilithAsync(Player member, HiveState hive, bool portalIn)
    {
        if (member.Closed || member.LeavingArea) return 0;
        if (hive.WildAilithByPlayer.TryGetValue(member.Id, out uint existing))
        {
            lock (member.Npcs)
                if (member.Npcs.ContainsKey(existing)) return existing;
        }
        if (global::Game.Npcs.Find(ChayulaFarmerNpcType) is not { Supported: true } baseNpc) return 0;
        // chayulafarmerwild.ot: create_state_exists_0 disables rendering (only PortalIn's on_emerge_portal_01 re-enables it),
        // so direct spawns without PortalIn must create with exists = 1 to remain visible.
        var npc = baseNpc.StateMachine is { } sm
            ? baseNpc with { StateMachine = sm.Set("exists", portalIn ? 0 : 1) }
            : baseNpc;
        uint npcId = await global::Game.SpawnNpc(member, npc, hive.AilithX, hive.AilithY, 0f);
        hive.WildAilithByPlayer[member.Id] = npcId;
        if (portalIn)
            await CallNpcFunction(member, npcId, "PortalIn");
        return npcId;
    }

    /// <summary>The defence's monsters drop nothing where they die: their loot is kept and falls at the hand when the last
    /// wave is done (or the Hive fails: GGG 3.27, "Failing a Hive ... will now drop all the loot of the monsters you had
    /// killed up to that point").</summary>
    public void OnDrops(DropRoll drop)
    {
        if (drop.Player.Instance is not { } instance || Of(instance) is not { Phase: PhaseRunning } hive) return;
        if (!global::Game.MonsterOwnedBy(drop.Player, drop.Monster,
                id => hive.AllMonsterIds.ContainsKey(id) || (hive.StabiliserId != 0 && id == hive.StabiliserId))) return;
        AtlasOf(drop.Player, hive).ApplyAstrolabeReward(drop);
        drop.AddPlacing(drops =>
        {
            lock (hive.HeldLoot)
            {
                if (_unloaded || hive.LootReleased || hive.Phase != PhaseRunning) return;
                hive.HeldLoot.AddRange(drops);
                ItemDrops.Drop[] held = [.. hive.HeldLoot];
                Item[] prior = [.. hive.SavedLoot ?? []];
                if (!hive.Checkpoint.Publish(0,
                    copy => copy.SavedLoot = [.. prior, .. ItemDrops.Stacked(held).Select(d => d.Item)], items: true)) return;
            }
            drops.Clear();
        });
    }

    /// <summary>The cells a player can walk to from the area's arrival: walkable cells beyond the map's edge (islands the
    /// walk map has outside the play area) are not, and nothing of the Hive goes there (live 2026-11-30: a Hive near the
    /// edge put its rifts and packs outside the map).</summary>
    static bool[]? ReachOf(AreaLayout layout, HiveState hive) =>
        hive.Reach ??= AreaPopulation.Reachable(layout.GridW, layout.GridH, (x, y) => layout.WalkableFor(x, y, 1), (layout.SpawnX, layout.SpawnY));

    static bool Reachable(AreaLayout layout, HiveState hive, int x, int y) =>
        x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1)
        && (ReachOf(layout, hive) is not { } reach || reach[y * layout.GridW + x]);

    static bool CommitHiveDrop(Player? owner, InstanceState? hiveInstance, AreaLayout hiveLayout, (int X, int Y) near, Item item, string log,
        List<(uint Id, WorldItemObject Item, string Log)> placed)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || hiveInstance is null) return false;
        if (owner is not null && (!GameEvents.AllowsLoot(owner) || !ReferenceEquals(owner.Instance, hiveInstance))) return false;
        var at = hiveLayout.Near(near);
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = hiveInstance.Ground.Add(ground, owner, shared: true);
        if (id == 0) return false;
        placed.Add((id, ground, log));
        return true;
    }

    static Player? SelectInInstanceOwner(Player runner, List<Player> members, InstanceState? hiveInstance) =>
        hiveInstance is null ? null
            : members.FirstOrDefault(m => ReferenceEquals(m.Instance, hiveInstance) && GameEvents.AllowsLoot(m))
                ?? (ReferenceEquals(runner.Instance, hiveInstance) && GameEvents.AllowsLoot(runner) ? runner : null)
                ?? (ReferenceEquals(runner.Instance, hiveInstance) ? runner : null)
                ?? members.FirstOrDefault(m => ReferenceEquals(m.Instance, hiveInstance));

    static async Task ReleaseHeldLoot(Player runner, List<Player> members, HiveState hive,
        List<(uint Id, WorldItemObject Item, string Log)>? placed,
        InstanceState? hiveInstance = null, AreaLayout? hiveLayout = null, GameArea? hiveArea = null)
    {
        hiveInstance ??= runner.Instance;
        hiveLayout ??= runner.Layout;
        hiveArea ??= runner.Area;
        List<ItemDrops.Drop> held;
        List<Item>? saved;
        lock (hive.HeldLoot)
        {
            if (!hive.Checkpoint.Publish(0, copy => copy.SavedLoot = null, items: true)) return;
            hive.LootReleased = true;
            held = [.. hive.HeldLoot];
            hive.HeldLoot.Clear();
            saved = hive.SavedLoot;
            hive.SavedLoot = null;
        }
        await CommitDrainedHeldLoot(runner, members, hive, held, saved, placed, hiveInstance, hiveLayout, hiveArea);
    }

    static async Task CommitDrainedHeldLoot(Player runner, List<Player> members, HiveState hive,
        List<ItemDrops.Drop> held, List<Item>? saved,
        List<(uint Id, WorldItemObject Item, string Log)>? placed,
        InstanceState? hiveInstance, AreaLayout hiveLayout, GameArea? hiveArea = null)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var inInstanceOwner = SelectInInstanceOwner(runner, members, hiveInstance);
        var catalogPlayer = inInstanceOwner ?? runner;
        var extras = new List<Item>();
        if (saved is { Count: > 0 })
        {
            var catalog = ItemsFor(catalogPlayer);
            foreach (var item in saved)
                if (catalog.ByHash(item.TypeHash) is { } type) held.Add(new ItemDrops.Drop(item, type));
                else extras.Add(item);
        }
        if (held.Count == 0 && extras.Count == 0) return;
        var stacked = ItemDrops.Stacked(held);
        var target = placed ?? [];
        foreach (var drop in stacked) CommitHiveDrop(inInstanceOwner, hiveInstance, hiveLayout, (hive.CentreX, hive.CentreY), drop.Item, "Breach Hive monster loot", target);
        foreach (var item in extras) CommitHiveDrop(inInstanceOwner, hiveInstance, hiveLayout, (hive.CentreX, hive.CentreY), item, "Breach Hive monster loot", target);
        if (placed is null && target.Count > 0)
        {
            if (inInstanceOwner is not null)
            {
                try { await PresentDrops(inInstanceOwner, target, 0, 0); }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
            }
            else if (hiveInstance is not null)
                PublishRetainedSharedDrops(hiveArea ?? hiveInstance.World.Area, hiveInstance, target);
        }
        Console.WriteLine($"[breach] Hive: {held.Count + extras.Count} held item(s) of its monsters dropped as {stacked.Count + extras.Count} stack(s) at the hand ({hive.CentreX}, {hive.CentreY})");
    }

    async Task SucceedDefense(Player runner, List<Player> members, HiveState hive, BreachAtlas atlas)
    {
        var hiveArea = runner.Area;
        var hiveInstance = runner.Instance;
        var hiveLayout = runner.Layout;
        // Snapshot first-completion gating BEFORE unlocking Monastery or setting LqfTutorialEncounterComplete.
        List<Player> tutorialMembers = members.Contains(runner) ? members : [runner, .. members];
        bool spawnMonasteryPortal = tutorialMembers.Any(m => !m.Character.HasLeagueQuestFlag(BreachHub.LqfTutorialEncounterComplete));
        var tutorialDoneByPlayer = new Dictionary<uint, bool>(tutorialMembers.Count);
        foreach (var m in tutorialMembers)
            tutorialDoneByPlayer[m.Id] = m.Character.HasLeagueQuestFlag(BreachHub.LqfTutorialEncounterComplete);

        // Stage 1 (t = 0.0 s): commit the win and emit state=2. The wall burst, state 3 and state 4 follow in Step
        // from SuccessStartedAt so they survive hot reload.
        await ClearFlameWalls(runner, hive.FlameWalls);
        if (_unloaded) return;
        hive.Phase = PhaseSucceeded;
        hive.Stage2Incomplete = true;
        hive.SuccessStage = 1;
        hive.SuccessStartedAt = AreaTime(runner);
        hive.FirstCompletionPlayerIds.Clear();
        foreach (var m in tutorialMembers)
            if (!tutorialDoneByPlayer[m.Id]) hive.FirstCompletionPlayerIds.Add(m.Id);
        List<ItemDrops.Drop> drainedHeld;
        List<Item>? drainedSaved;
        bool wasLootReleased;
        lock (hive.HeldLoot)
        {
            wasLootReleased = hive.LootReleased;
            hive.LootReleased = true;
            drainedHeld = [.. hive.HeldLoot];
            hive.HeldLoot.Clear();
            drainedSaved = hive.SavedLoot;
            hive.SavedLoot = null;
        }
        int legacyBlood = hive.PendingHiveblood;
        hive.PendingHiveblood = 0;
        var legacyGifts = hive.PendingWombgifts.ToList();
        hive.PendingWombgifts.Clear();
        // First completion only: reserve & persist MonasteryPortal immediately alongside PhaseSucceeded; publish
        // 3.3 s after state=3.
        ReservedPortal? portal = spawnMonasteryPortal && !_unloaded ? ReserveMonasteryPortal(runner, hive) : null;
        if (hiveInstance is not null)
        {
            if (!TrySave(hiveInstance, hive, clearLoot: true))
            {
                hive.Phase = PhaseRunning;
                hive.Stage2Incomplete = false;
                hive.SuccessStage = 0;
                hive.SuccessStartedAt = 0;
                hive.FirstCompletionPlayerIds.Clear();
                if (portal is not null)
                {
                    hive.MonasteryPortalId = 0;
                    hive.MonasteryPortalX = 0;
                    hive.MonasteryPortalY = 0;
                }
                hive.PendingHiveblood = legacyBlood;
                hive.PendingWombgifts.AddRange(legacyGifts);
                lock (hive.HeldLoot)
                {
                    hive.LootReleased = wasLootReleased;
                    hive.HeldLoot.AddRange(drainedHeld);
                    hive.SavedLoot = drainedSaved;
                }
                return;
            }
            if (portal is { } savedPortal)
                BreachHub.RegisterMonasteryPortal(hiveInstance, savedPortal.Id, savedPortal.At);
        }
        static async Task SendCosmetic(Func<Task> send)
        {
            try { await send(); }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
        }
        bool portalScheduled = false;
        try
        {
            // Pre-commit ALL ground loot into instance.Ground BEFORE any transport await so disconnect, area exit, or hot-reload never loses items.
            // No chests: a completed Hive pays out directly (Grasping Coffers belong to the Hive Fortress's corridors).
            var rng = AreaRng(runner);
            byte level = AreaLevel(runner);
            var placed = new List<(uint Id, WorldItemObject Item, string Log)>();
            await CommitDrainedHeldLoot(runner, members, hive, drainedHeld, drainedSaved, placed, hiveInstance, hiveLayout);
            await PayDrainedBankedRewards(runner, members, (hive.CentreX, hive.CentreY), rng, level, legacyBlood: 0, legacyGifts, placed, hiveInstance, hiveLayout);
            int baseBlood = BreachAtlas.DefenceHiveblood(140 + hive.Wave * 25 + hive.BrokenSpawners * 20, level);
            List<(Player Member, Item BodyPart)>? droppedBodyParts = null;
            foreach (var m in members)
            {
                if (!ReferenceEquals(m.Instance, hiveInstance)) continue;
                int gifts = rng.NextDouble() < 0.5 * atlas.WombgiftChanceFactor(hive.BrokenSpawners, enragedBonus: hive.EnrageActive) ? 2 : 1;
                for (int g = 0; g < gifts; g++)
                {
                    string? giftId = atlas.RollWombgiftBaseId(m, level, rng);
                    if (giftId is not null && MakeWombgift(m, giftId, level, rng) is { } gift)
                        CommitHiveDrop(m, hiveInstance, hiveLayout, (hive.CentreX, hive.CentreY), gift, "Breach Hive completion Wombgift", placed);
                }
                if (BreachHub.TryRollBodyPart(m, level, rng, BreachHub.BodyPartSource.Hive) is { } bodyPart
                    && CommitHiveDrop(m, hiveInstance, hiveLayout, (hive.CentreX, hive.CentreY), bodyPart, "Breach Hive quest body part", placed))
                    (droppedBodyParts ??= []).Add((m, bodyPart));
                if (atlas.FaridunSpecialModifiers && rng.NextDouble() < BreachGenesisTree.MirageFoulbornChance.Value
                    && BreachGenesisTree.MirageFoulbornUnique(m, level, rng) is { } unique)
                    CommitHiveDrop(m, hiveInstance, hiveLayout, (hive.CentreX, hive.CentreY), unique, "Mirage Breach Hive Foulborn unique", placed);
            }
            foreach (var m in members)
            {
                int completionBlood = atlas.ScaleHiveblood(m, baseBlood, hive.BrokenSpawners, hive.EnrageActive);
                if (legacyBlood > 0)
                    await SendCosmetic(() => GiveHiveblood(m, legacyBlood));
                await SendCosmetic(() => GiveHiveblood(m, completionBlood));
                await SendCosmetic(() => EmitHivebloodPopupAsync(m, hive.CentreX, hive.CentreY,
                    hive.StabiliserId, legacyBlood + completionBlood));
            }

            await SendCosmetic(() => SetObjectStates(runner, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", PhaseSucceeded)));
            await SendCosmetic(() => SetObjectBlocked(runner, hive.StabiliserId, StabiliserType, blocked: false));
            if (hive.AilithId != 0)
                await SendCosmetic(() => SetMonsterStates(runner, hive.AilithId, ("bomb_defence", PhaseSucceeded), ("shielded", 0)));
            await SendCosmetic(() => SendHiveRulesetUpdate(members, hive));

            // Unlock Monastery flags & record first-completion flags immediately so reload/exit cannot lose progress.
            foreach (var m in tutorialMembers)
            {
                await SendCosmetic(() => BreachHub.UnlockMonasteryForAsync(m));
                await SendCosmetic(() => BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: false));
                if (!tutorialDoneByPlayer[m.Id])
                    await SendCosmetic(() => SetLeagueQuestFlags(m, [BreachHub.LqfTutorialEncounterComplete]));
            }

            if (droppedBodyParts is not null)
                foreach (var (m, bodyPart) in droppedBodyParts)
                    // Early flag commit is intentional for hot-reload/exit durability once the drop is committed to ground.
                    await SendCosmetic(() => BreachHub.NotifyBodyPartDroppedAsync(m, bodyPart));

            var liveOccupants = (hiveInstance is not null
                    ? hiveInstance.PlayersSnapshot.Concat(members)
                    : members)
                .Append(runner)
                .Where(m => !m.Closed && !m.LeavingArea && ReferenceEquals(m.Area, hiveArea))
                .DistinctBy(m => m.Id)
                .ToList();
            var lootPlayer = liveOccupants.FirstOrDefault(m => GameEvents.AllowsLoot(m) && m.HasClient && m.Frames.Running)
                ?? liveOccupants.FirstOrDefault(m => GameEvents.AllowsLoot(m))
                ?? runner;
            bool headless = !liveOccupants.Any(m => m.HasClient && m.Frames.Running);
            if (headless)
            {
                var hiveMembers = liveOccupants;
                bool silentEndAndSwapDone = false;
                List<Player>? headlessDelivered = null;
                try
                {
                    bool visualsDone = false;
                    if (hiveMembers.Count > 0)
                    {
                        var visualRunner = hiveMembers.FirstOrDefault(m => Current(m)) ?? runner;
                        visualsDone = await SendHiveSuccessVisualsAsync(visualRunner, hive);
                    }
                    if (visualsDone && !_unloaded)
                    {
                        MarkHiveObjectsCleared(hive);
                        hive.SuccessStage = 3;
                        await SendHiveRulesetUpdate(hiveMembers, hive);
                        if (hive.EnvironmentOn)
                        {
                            var envViewer = hiveMembers.FirstOrDefault();
                            if (envViewer is not null)
                            {
                                try
                                {
                                    await ClearHiveEnvironmentAsync(envViewer);
                                    hive.EnvironmentOn = false;
                                }
                                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
                                    or ObjectDisposedException or OperationCanceledException) { }
                            }
                        }
                        bool silentEndOk = true;
                        hive.SuccessStage = 4;
                        try { await SendHiveRulesetUpdate(hiveMembers, hive); }
                        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
                            or ObjectDisposedException or OperationCanceledException) { silentEndOk = false; }
                        try
                        {
                            headlessDelivered = await SwapToWildAilithAsync(hiveMembers, hive, tutorialDoneByPlayer);
                            silentEndAndSwapDone = silentEndOk;
                        }
                        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
                    }
                    if (placed.Count > 0)
                    {
                        var headlessLootViewer = (!lootPlayer.Closed && !lootPlayer.LeavingArea
                                && ReferenceEquals(lootPlayer.Area, hiveArea) && GameEvents.AllowsLoot(lootPlayer))
                            ? lootPlayer
                            : hiveMembers.FirstOrDefault(GameEvents.AllowsLoot)
                                ?? hiveMembers.FirstOrDefault();
                        if (headlessLootViewer is not null)
                        {
                            try { await PresentDrops(headlessLootViewer, placed, 0, 0); }
                            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
                        }
                        else if (hiveInstance is not null)
                            PublishRetainedSharedDrops(hiveArea, hiveInstance, placed);
                    }
                    if (portal is { } p)
                    {
                        try
                        {
                            var portalViewer = hiveMembers.FirstOrDefault();
                            if (portalViewer is not null)
                                await PublishMonasteryPortalAsync(portalViewer, p);
                        }
                        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
                    }
                }
                finally
                {
                    portalScheduled = true;
                    if (portal is { } p && !hiveArea.Objects.Has(p.Id))
                        PublishSharedCreate(hiveArea, p.Id, p.Create, p.Log, wake: false);
                    if (hiveInstance is not null)
                    {
                        if (silentEndAndSwapDone)
                        {
                            PruneStaleAilithNpcs(hiveInstance, hive);
                            hive.Stage2Incomplete = false;
                        }
                        if (headlessDelivered is not null)
                            ConsumeFirstCompletionIds(hive, headlessDelivered);
                        Save(hiveInstance, hive);
                    }
                    else
                    {
                        if (silentEndAndSwapDone) hive.Stage2Incomplete = false;
                        if (headlessDelivered is not null)
                            ConsumeFirstCompletionIds(hive, headlessDelivered);
                    }
                }
            }
            else if (hiveInstance is { } liveInstance)
            {
                if (!_unloaded)
                {
                    // The wall burst, state 3 and state 4 are advanced by Step from SuccessStartedAt, so they
                    // survive a module reload or a missing timer. Publish the first-completion portal 3.3 s after
                    // state 3.
                    if (portal is { } p)
                    {
                        CommitAfter(hiveArea, HiveSuccessStageDelaySeconds + MonasteryPortalDelaySeconds, here =>
                        {
                            if (!here.Objects.Has(p.Id)) p.AddTo(here.Delta);
                        });
                        portalScheduled = true;
                    }
                }
                else if (portal is { } p)
                {
                    portalScheduled = true;
                    if (!hiveArea.Objects.Has(p.Id))
                        PublishSharedCreate(hiveArea, p.Id, p.Create, p.Log, wake: false);
                }
                if (placed.Count > 0)
                {
                    var dropViewer = (lootPlayer.HasClient && lootPlayer.Frames.Running && !lootPlayer.Closed
                        && !lootPlayer.LeavingArea && ReferenceEquals(lootPlayer.Area, hiveArea) && GameEvents.AllowsLoot(lootPlayer))
                        ? lootPlayer
                        : liveOccupants.FirstOrDefault(m => m.HasClient && m.Frames.Running && GameEvents.AllowsLoot(m))
                        ?? liveOccupants.FirstOrDefault(m => m.HasClient && m.Frames.Running)
                        ?? (ReferenceEquals(runner.Area, hiveArea) && ReferenceEquals(runner.Instance, liveInstance)
                            && !runner.Closed && !runner.LeavingArea ? runner : null);
                    if (dropViewer is null)
                        PublishRetainedSharedDrops(hiveArea, liveInstance, placed);
                    else if (_unloaded)
                    {
                        try { await PresentDrops(dropViewer, placed, 0, 0); }
                        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
                    }
                    else
                    {
                        try
                        {
                            await PresentDrops(dropViewer, placed,
                                HiveSuccessStageDelaySeconds + HiveEndEnvClearSeconds,
                                ChestAnimations.ChestFountainIntervalSeconds,
                                maxSpreadSeconds: Math.Min(ChestAnimations.MaxFountainSpreadSeconds,
                                    MonasteryPortalDelaySeconds - HiveEndEnvClearSeconds - 0.1));
                        }
                        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
                    }
                }
            }
        }
        finally
        {
            if (portal is { } reserved && !portalScheduled && !hiveArea.Objects.Has(reserved.Id))
                PublishSharedCreate(hiveArea, reserved.Id, reserved.Create, reserved.Log, wake: false);
        }
        Console.WriteLine($"[breach] Hive succeeded in {runner.Layout.Id} (kills={hive.Kills}, brokenSpawners={hive.BrokenSpawners}, portal={portal is not null}) indirect={hive.IndirectKills}");
    }

    /// <summary>The +1.7 s visual burst: only walls and covers still standing explode, every spawner shows
    /// spawning=3, pads clear, the portal closes and the success sound plays. Marks the removed objects on success so
    /// a reload or late entrant does not replay them.</summary>
    async Task<bool> SendHiveSuccessVisualsAsync(Player runner, HiveState hive)
    {
        static async Task TrySend(Func<Task> send)
        {
            try { await send(); }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
                or ObjectDisposedException or OperationCanceledException)
            {
            }
        }
        if (_unloaded || !Current(runner)) return false;
        uint explodeOrigin = hive.AilithId != 0 ? hive.AilithId : hive.StabiliserId;
        var standingWalls = hive.Walls.Where(w => !w.Destroyed).ToList();
        foreach (var wall in standingWalls)
        {
            await TrySend(() => CallObjectFunction(runner, wall.Id, BlockerType, "ExplodeOutFinal",
                FunctionArg.Objects(explodeOrigin)));
            await TrySend(() => SetObjectStates(runner, wall.Id, BlockerType,
                ("destroyed", 2), ("breakable_by_players", 0)));
            await TrySend(() => SetObjectBlocked(runner, wall.Id, BlockerType, blocked: false));
            if (_unloaded || !Current(runner)) return false;
            wall.Destroyed = true;
        }
        foreach (var sp in hive.Spawners)
        {
            if (!sp.Broken)
            {
                await TrySend(() => CallObjectFunction(runner, sp.CoverId, SpawnerCoverType, "ExplodeOut",
                    FunctionArg.Objects(explodeOrigin)));
                await TrySend(() => SetObjectStates(runner, sp.CoverId, SpawnerCoverType,
                    ("destroyed", 2), ("minimap_icon_visible", 1)));
                await TrySend(() => SetObjectBlocked(runner, sp.CoverId, SpawnerCoverType, blocked: false));
                if (_unloaded || !Current(runner)) return false;
                sp.Broken = true;
            }
            await TrySend(() => SetObjectStates(runner, sp.SpawnerId, SpawnerType, ("spawning", 3)));
            if (_unloaded || !Current(runner)) return false;
        }
        foreach (var pad in hive.Skills)
        {
            await TrySend(() => SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0)));
            if (_unloaded || !Current(runner)) return false;
            pad.Ready = false;
        }
        await TrySend(() => global::Game.SendToAreaMembers(Members(runner), member => SendWorldRecord(member,
            hive.StabiliserId, InstanceProtocol.AnimationUpdate(hive.StabiliserId, 0, PortalCloseClip, 1f),
            "Breach Hive portal close_01")));
        await TrySend(() => Broadcast(Members(runner), InstanceProtocol.PlaySoundEffect(0, BombSucceedSound),
            "0x01c9 BreachBombSucceed"));
        return !_unloaded && Current(runner);
    }

    async Task<List<Player>> SwapToWildAilithAsync(IReadOnlyList<Player> members, HiveState hive,
        IReadOnlyDictionary<uint, bool> tutorialDoneByPlayer, bool emitSuccessVoice = true)
    {
        await RemoveAilithNpc(members, hive, clearRemaining: false);
        List<(Player Member, uint WildId)> spawned = [];
        foreach (var m in members)
        {
            uint wildId;
            try { wildId = await EnsureWildAilithAsync(m, hive, portalIn: false); }
            catch (Exception ex) when (IsOutputFailure(m, ex)) { continue; }
            if (wildId == 0) continue;
            try { await CallNpcFunction(m, wildId, "BecomeInteractable"); }
            catch (Exception ex) when (IsOutputFailure(m, ex)) { continue; }
            spawned.Add((m, wildId));
        }
        if (emitSuccessVoice)
            await EmitAilithVoiceAsync(members, hive.WildAilithByPlayer,
                AilithExplodeSuccessVoices, "FortExplodeSuccess", fallbackObjectId: hive.StabiliserId);
        List<Player> delivered = [];
        foreach (var (m, wildId) in spawned)
        {
            if (!tutorialDoneByPlayer.TryGetValue(m.Id, out bool wasDone) || wasDone) continue;
            bool sent;
            try
            {
                sent = await TryCallNpcFunction(m, wildId, "AfterFirstHiveDefeatedComment", FunctionArg.Objects(m.Id));
            }
            catch (Exception ex) when (IsOutputFailure(m, ex)) { continue; }
            if (sent) delivered.Add(m);
        }
        return delivered;
    }

    static void PublishRetainedSharedDrops(GameArea hiveArea, InstanceState hiveInstance,
        List<(uint Id, WorldItemObject Item, string Log)> placed)
    {
        foreach (var (id, item, log) in placed)
        {
            if (hiveInstance.Ground.Origin(id).Shared
                && ReferenceEquals(hiveInstance.Ground.Get(id), item)
                && !hiveArea.Objects.Has(id))
            {
                byte[] create = InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
                    GroundBlob(hiveInstance.Ground, id, item, justDropped: hiveArea.Driven),
                    headerU32: uint.MaxValue);
                PublishSharedCreate(hiveArea, id, create, log, wake: hiveArea.Driven);
            }
        }
    }

    static void PublishSharedCreate(GameArea area, uint id, byte[] create, string log, bool wake)
    {
        if (area.Driven)
        {
            void Emit(GameArea here)
            {
                if (here.Objects.Has(id)) return;
                here.Delta.Add(id, create, log, AreaDelta.Kind.Create);
                if (wake) here.Delta.Add(id, InstanceProtocol.EnterWakeZone(id));
            }
            if (area.Owned) Emit(area);
            else area.Defer(Emit);
        }
        else if (!area.Objects.Has(id))
            area.Objects.RecordSharedCreate(id, create, log);
    }

    readonly record struct ReservedPortal(uint Id, (int X, int Y) At, byte[] Create, string Log)
    {
        public void AddTo(AreaDelta delta) =>
            delta.Add(Id, Create, Log, AreaDelta.Kind.Create);
    }

    ReservedPortal? ReserveMonasteryPortal(Player runner, HiveState hive)
    {
        if (hive.MonasteryPortalId != 0 || runner.Instance is not { } instance) return null;
        if (QuestObjectTypes.Find(MonasteryPortalType) is not { } info || !QuestObject.CanSerialize(info.Components, false)) return null;
        var at = runner.Layout.Near((hive.AilithX + 10, hive.AilithY));
        uint id = instance.World.TakeObjectId();
        var blob = new QuestObject(at.X, at.Y, info.Components, 0f, Model: info.AnimatedModel) { Awake = true }.Blob();
        var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MonasteryPortalType), blob);
        string log = $"0x02bb MonasteryPortal 0x{id:x} at ({at.X}, {at.Y})";
        hive.MonasteryPortalId = id;
        hive.MonasteryPortalX = at.X;
        hive.MonasteryPortalY = at.Y;
        return new ReservedPortal(id, at, create, log);
    }

    static Task PublishMonasteryPortalAsync(Player runner, ReservedPortal portal) =>
        global::Game.SendToAreaMembers(Members(runner), m => SendWorldCreate(m, portal.Id,
            () => (byte[])portal.Create.Clone(), portal.Log, wake: true, awaitBirth: false));

    /// <summary>Pays legacy banked Hiveblood and Wombgifts (if any, from an older save) to every member once on the
    /// ground at <paramref name="at"/>. Clears them, so a second completion pays nothing.</summary>
    internal static Task PayBankedRewards(Player runner, List<Player> members, HiveState hive, (int X, int Y) at, Random rng, byte level) =>
        PayBankedRewards(runner, members, hive, at, rng, level, placed: null);

    internal static Task PayBankedRewards(Player runner, List<Player> members, HiveState hive, (int X, int Y) at, Random rng, byte level,
        List<(uint Id, WorldItemObject Item, string Log)>? placed) =>
        PayBankedRewardsCore(runner, members, hive, at, rng, level, placed, runner.Instance, runner.Layout, runner.Area);

    static Task PayBankedRewardsCore(Player runner, List<Player> members, HiveState hive, (int X, int Y) at, Random rng, byte level,
        List<(uint Id, WorldItemObject Item, string Log)>? placed, InstanceState? hiveInstance, AreaLayout hiveLayout, GameArea? hiveArea = null)
    {
        int legacyBlood = hive.PendingHiveblood;
        hive.PendingHiveblood = 0;
        var gifts = hive.PendingWombgifts.ToList();
        hive.PendingWombgifts.Clear();
        return PayDrainedBankedRewards(runner, members, at, rng, level, legacyBlood, gifts, placed, hiveInstance, hiveLayout, hiveArea);
    }

    static async Task PayDrainedBankedRewards(Player runner, List<Player> members, (int X, int Y) at, Random rng, byte level,
        int legacyBlood, List<string> gifts,
        List<(uint Id, WorldItemObject Item, string Log)>? placed, InstanceState? hiveInstance, AreaLayout hiveLayout, GameArea? hiveArea = null)
    {
        var inInstanceOwner = SelectInInstanceOwner(runner, members, hiveInstance);
        var catalogPlayer = inInstanceOwner ?? runner;
        var target = placed ?? [];
        foreach (string giftId in gifts)
            if (MakeWombgift(catalogPlayer, giftId, level, rng) is { } gift)
                CommitHiveDrop(inInstanceOwner, hiveInstance, hiveLayout, at, gift, "Breach Hive kill Wombgift", target);
        if (legacyBlood > 0)
            foreach (var member in members)
            {
                try { await GiveHiveblood(member, legacyBlood); }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
            }
        if (placed is null && target.Count > 0)
        {
            if (inInstanceOwner is not null)
            {
                try { await PresentDrops(inInstanceOwner, target, 0, 0); }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException) { }
            }
            else if (hiveInstance is not null)
                PublishRetainedSharedDrops(hiveArea ?? hiveInstance.World.Area, hiveInstance, target);
        }
    }

    async Task FailDefense(Player runner, List<Player> members, HiveState hive)
    {
        var hiveArea = runner.Area;
        var hiveInstance = runner.Instance;
        var hiveLayout = runner.Layout;
        // Emit FortDyingFail BEFORE RemoveAilithNpc so every client gets a live non-zero Ailith entity ID.
        await EmitAilithVoiceAsync(members, hive.AilithNpcByPlayer,
            AilithDyingFailVoices, "FortDyingFail", fallbackObjectId: hive.AilithId);
        await RemoveAilithNpc(members, hive);
        await ClearFlameWalls(runner, hive.FlameWalls);
        hive.PendingKills.Clear();
        // 3.29: a failed Hive keeps the loot its monsters already dropped, but none of its Hiveblood or Wombgifts.
        if (hive.PendingHiveblood > 0)
            Console.WriteLine($"[breach] Hive failed: {hive.PendingHiveblood} legacy banked Hiveblood forfeited");
        hive.PendingHiveblood = 0;
        if (hive.PendingWombgifts.Count > 0)
            Console.WriteLine($"[breach] Hive failed: {hive.PendingWombgifts.Count} Wombgift(s) forfeited");
        hive.PendingWombgifts.Clear();
        hive.Phase = PhaseFailed;
        await ReleaseHeldLoot(runner, members, hive, placed: null, hiveInstance, hiveLayout, hiveArea);
        await SetObjectStates(runner, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", PhaseFailed));
        if (hive.AilithId != 0)
            await SetMonsterStates(runner, hive.AilithId, ("bomb_defence", PhaseFailed), ("shielded", 0));
        foreach (var sp in hive.Spawners)
            await SetObjectStates(runner, sp.SpawnerId, SpawnerType, ("spawning", 3));
        foreach (var pad in hive.Skills)
        {
            pad.Ready = false;
            await SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0));
        }
        if (hive.EnvironmentOn && SelectInInstanceOwner(runner, members, hiveInstance) is { } envOwner)
        {
            await ClearHiveEnvironmentAsync(envOwner);
            hive.EnvironmentOn = false;
        }
        await Broadcast(members, InstanceProtocol.PlaySoundEffect(0, BombFailSound), "0x01c9 BreachBombFail");
        await SendHiveRulesetUpdate(members, hive);
        await ClearMonsters(runner, hive.Monsters, hive.AllMonsterIds);
        foreach (var m in members)
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: true);
        Console.WriteLine($"[breach] Hive defense failed in {runner.Layout.Id} at wave {hive.Wave}/{hive.TotalWaves}");
    }

    /// <summary>Keeps a Wombgift rolled by a Hive chest opened during the defence with the Hive's held loot, so it falls
    /// only when the defence ends; false when the chest is opened outside an active defence.</summary>
    bool TryHoldWombgift(Player player, HiveState hive, Item gift)
    {
        if (ItemsFor(player).ByHash(gift.TypeHash) is not { } type) return false;
        lock (hive.HeldLoot)
        {
            if (_unloaded || hive.LootReleased || hive.Phase != PhaseRunning) return false;
            hive.HeldLoot.Add(new ItemDrops.Drop(gift, type));
            ItemDrops.Drop[] held = [.. hive.HeldLoot];
            Item[] prior = [.. hive.SavedLoot ?? []];
            if (!hive.Checkpoint.Publish(0,
                copy => copy.SavedLoot = [.. prior, .. ItemDrops.Stacked(held).Select(d => d.Item)], items: true))
            {
                hive.HeldLoot.RemoveAt(hive.HeldLoot.Count - 1);
                return false;
            }
        }
        return true;
    }

    async Task OpenHiveChest(Player player, HiveState hive, HiveChest chest)
    {
        if (chest.Opened) return;
        chest.Opened = true;
        chest.Id = await ShowChestOpened(player, chest.Id, chest.X, chest.Y, chest.Rotation, chest.Model);
        var atlas = AtlasOf(player, hive);
        int dropLevel = AreaLevel(player);
        int brokenSpawners = hive.BrokenSpawners;
        var placed = await PlaceBreachChestRewards(player, (chest.X, chest.Y), dropLevel, atlas, AreaRng(player),
            brokenSpawners: brokenSpawners, isLarge: true, isFortress: false,
            holdWombgift: gift => TryHoldWombgift(player, hive, gift));
        if (placed.Count > 0)
            await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds,
                viewer => PresentBreachChestRewards(viewer, placed));
    }

    /// <summary>The granted effects whose damage the client data gives: Ailith's meteors (Bombard) and the freeze pulse
    /// her Freeze, Decoy and Grasping Hands daemons cast.</summary>
    internal const string MeteorEffect = "GSChayulaSkillMeteorLarge", FreezePulseEffect = "GSChayulaSkillFreezePulse",
        SmallMeteorEffect = "GSChayulaSkillMeteorSmall";

    /// <summary>Bombard the Hiveborn is a meteor shower (its daemon's GTChayulaSkillMeteorShower drops
    /// GSChayulaSkillMeteorSmall again and again): one meteor a <see cref="MeteorInterval"/> for
    /// <see cref="BombardSeconds"/>, each on a Hiveborn in range. The length and rate are ESTIMATED.</summary>
    internal const double BombardSeconds = 5.0, MeteorInterval = 0.25;

    /// <summary>How long Ailith's Breach Thread freezes the Hiveborn its Freeze Pulse hits. The wiki gives no duration
    /// ("temporarily inflicts Freeze and Hinder"): the earlier 3 s stall is kept. ESTIMATED. Hinder is left out: a monster
    /// has no general timed movement-speed debuff to apply.</summary>
    internal const double PulseFreezeSeconds = 3.0;
    const double BombardRange = 75, MeteorRadius = 15;
    const string SmallMeteorArt = "Metadata/Effects/Spells/NPC/League/Chayula/spawnedskill_meteor/150_meteor.ao";

    /// <summary>One meteor of the shower: on a random living monster within <see cref="BombardRange"/> of
    /// <paramref name="centre"/> (a random point when none), hitting what stands within <see cref="MeteorRadius"/>.</summary>
    internal static async Task DropMeteor(Player runner, List<uint> monsters, List<(uint Id, SpawnedMonster Monster)> pending,
        (int X, int Y) centre, int level, BreachAtlas atlas, Random rng)
    {
        var spots = MonsterSpots(runner, monsters, centre, BombardRange, 64);
        (int X, int Y) at = spots.Count > 0 ? spots[rng.Next(spots.Count)]
            : runner.Layout.Near((centre.X + rng.Next(-40, 41), centre.Y + rng.Next(-40, 41)));
        await ShowArt(runner, at, SmallMeteorArt, 2.0);
        await DamageMonstersNear(runner, monsters, pending, at, MeteorRadius, AilithSkillHit(SmallMeteorEffect, level, atlas), rng);
    }

    /// <summary>A daemon skill's damage effectiveness at <paramref name="level"/>, as GolemCatalog computes monster skills:
    /// (SkillDamageBaseEffectiveness + SkillDamageIncrementalEffectiveness x (level - 1)) x the stat set's
    /// BaseEffectiveness x (1 + its IncrementalEffectiveness)^(level - 1) [data, preloaded in <see cref="BreachTables.LoadGameData"/>].</summary>
    static double Effectiveness(string effectId, int level)
    {
        if (!AilithSkillEffectiveness.TryGetValue(effectId, out var set)) return 0;
        int l = Math.Max(1, level) - 1;
        return (SkillDamageBaseEffectiveness + SkillDamageIncrementalEffectiveness * l)
            * set.Base * Math.Pow(1 + set.Incremental, l);
    }

    /// <summary>An Ailith skill's hit from its granted effect's float stats: the meteor's 80-120% chaos, the pulse's 40-60%
    /// cold and 40-60% chaos, of <see cref="Effectiveness"/>, raised by the Atlas's Hive skill damage.</summary>
    internal static DamagePacket AilithSkillHit(string effectId, int level, BreachAtlas atlas)
    {
        double e = Effectiveness(effectId, level) * Math.Max(0.25, 1.0 + atlas.HiveSkillDamagePct / 100.0);
        return effectId is MeteorEffect or SmallMeteorEffect
            ? DamagePacket.Of(DamageType.Chaos, 0.8 * e, 1.2 * e)
            : DamagePacket.Of(DamageType.Cold, 0.4 * e, 0.6 * e).Add(DamageType.Chaos, new(0.4 * e, 0.6 * e));
    }

    /// <summary>A second of the Dreamer's Flame (Enhanced Flame, the flame wall): "significant damage over time" (the
    /// guides) with no number in the client data, so half a small meteor's chaos hit (GSChayulaSkillMeteorSmall) a second:
    /// about 16-24 thousand at area level 83, a Hiveborn burnt down in a few seconds. ESTIMATED.</summary>
    internal static DamagePacket FlameBurnHit(int level, BreachAtlas atlas)
    {
        var meteor = AilithSkillHit(SmallMeteorEffect, level, atlas)[DamageType.Chaos];
        return DamagePacket.Of(DamageType.Chaos, meteor.Min / 2, meteor.Max / 2);
    }

    /// <summary>Hits the Hive's monsters within <paramref name="radius"/> with <paramref name="hit"/>, rolled for each and
    /// reduced by its resistances (a spell, not critical).</summary>
    static Task DamageHiveMonstersNear(Player runner, HiveState hive, (int X, int Y) centre, double radius, DamagePacket hit,
        Random rng, double slowSeconds = 0, double freezeSeconds = 0) =>
        DamageMonstersNear(runner, hive.Monsters, hive.PendingKills, centre, radius, hit, rng, slowSeconds, freezeSeconds);

    /// <summary>As <see cref="DamageHiveMonstersNear(Player, HiveState, (int X, int Y), double, DamagePacket, Random, double)"/>
    /// for any encounter's monsters (the Hive Fortress's too).</summary>
    internal static async Task DamageMonstersNear(Player runner, List<uint> monsters, List<(uint Id, SpawnedMonster Monster)> pending,
        (int X, int Y) centre, double radius, DamagePacket hit, Random rng, double slowSeconds = 0,
        double freezeSeconds = 0)
    {
        double now = AreaTime(runner);
        foreach (uint id in monsters.ToList())
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var pos = m.Walk.Position(now);
            if (double.Hypot(pos.X - centre.X, pos.Y - centre.Y) > radius) continue;
            int damage = MonsterDamage(m, hit.Roll(rng), critical: false, attack: false, default).Damage;
            await DamageMonster(runner, pending, id, m, damage, now, slowSeconds, freezeSeconds);
        }
    }

    /// <summary>As above with a fixed (ESTIMATED) amount, for the effects without numbers in the client data.</summary>
    internal static async Task DamageMonstersNear(Player runner, List<uint> monsters, List<(uint Id, SpawnedMonster Monster)> pending,
        (int X, int Y) centre, double radius, int damage, double slowSeconds = 0)
    {
        double now = AreaTime(runner);
        foreach (uint id in monsters.ToList())
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var pos = m.Walk.Position(now);
            if (double.Hypot(pos.X - centre.X, pos.Y - centre.Y) > radius) continue;
            await DamageMonster(runner, pending, id, m, damage, now, slowSeconds);
        }
    }

    static async Task DamageMonster(Player runner, List<(uint Id, SpawnedMonster Monster)> pending, uint id, SpawnedMonster m,
        int damage, double now, double slowSeconds, double freezeSeconds = 0)
    {
        // A real freeze (the client shows it and the monster stands still), through the monster's own ailment rules: its
        // immunity and freeze threshold still apply. Not the player's hit, so no freeze credit goes to the player.
        if (freezeSeconds > 0)
        {
            m.Ailments.Freeze(freezeSeconds, now, static _ => 0, name => m.Effects[name]);
            global::Game.ApplyHinderLocked(m, now, seconds: 6);
        }
        if (slowSeconds > 0) m.BusyUntil = Math.Max(m.BusyUntil, now + slowSeconds * 0.5);
        uint dealt = (uint)Math.Min(m.Life, (uint)Math.Max(1, damage));
        m.Life -= dealt;
        await SendWorldRecord(runner, id, InstanceProtocol.LifeUpdate(id, m.Life), null);
        if (m.Life == 0)
        {
            m.Dead = true;
            m.Aggro = false;
            m.ActionGeneration++;
            CleanupDeadMonsterLocked(runner.Area, id, m);
            pending.Add((id, m));
        }
    }

    /// <summary>The damage of a breakable spawner's burst (no numbers in the client data). ESTIMATED.</summary>
    internal static int SkillDamage(int areaLevel, BreachAtlas atlas, int baseDmg)
    {
        double levelScale = 1.0 + Math.Max(0, areaLevel - 68) * 0.12;
        double atlasScale = Math.Max(0.25, 1.0 + atlas.HiveSkillDamagePct / 100.0);
        return Math.Max(1, (int)Math.Round(baseDmg * levelScale * atlasScale));
    }

    static async Task DamageHiveMonstersNear(Player runner, HiveState hive, (int X, int Y) centre, double radius, int damage, double slowSeconds = 0)
    {
        double now = AreaTime(runner);
        foreach (uint id in hive.Monsters.ToList())
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var pos = m.Walk.Position(now);
            if (double.Hypot(pos.X - centre.X, pos.Y - centre.Y) > radius) continue;
            await DamageMonster(runner, hive.PendingKills, id, m, damage, now, slowSeconds);
        }
    }

    /// <summary>The kills Ailith's skills made, through the normal kill path (rewards, experience, drops, the remaining
    /// count), as DamageAuras finishes its own. Call it with the encounter's Gate free.</summary>
    internal static (uint Id, SpawnedMonster Monster)[]? DrainPendingKills(List<(uint Id, SpawnedMonster Monster)> pending)
    {
        if (pending.Count == 0) return null;
        var kills = pending.ToArray();
        pending.Clear();
        return kills;
    }

    internal static async Task FinishKills(Player runner, (uint Id, SpawnedMonster Monster)[]? kills)
    {
        if (kills is null) return;
        foreach (var (id, m) in kills) await MonsterKilled(runner, id, m, byHit: false);
    }

    /// <summary>Breach monsters dissolve after they die, so a Hive or Fortress defence (hundreds of kills) does not leave its
    /// corpses lying around: removes the dead monster from the area and every client a few seconds after the kill, unless a
    /// skill consumed the corpse first or the runner has left the area.</summary>
    internal const double CorpseLingerSeconds = 4;

    internal static void ScheduleCorpseRemoval(Player player, uint id)
    {
        var instance = player.Instance;
        var area = player.Area;
        SendAfter(player, CorpseLingerSeconds, async () =>
        {
            if (instance is null || global::Game.LiveAreaPlayer(player, instance) is not { } live || live.Area != area) return;
            if (!area.Monsters.TryGetValue(id, out var m) || !m.Dead) return;
            area.Monsters.Remove(id);
            instance.World.MonsterOrigins.TryRemove(id, out _);
            await global::Game.SendToAreaMembers(Members(live), member => SendWorldRemoval(member, id, null));
        });
    }

    /// <summary>Removes the encounter's living monsters from the area (a failed defense) and forgets their ids.</summary>
    internal static async Task ClearMonsters(Player runner, List<uint> monsters, ConcurrentDictionary<uint, byte> allIds)
    {
        var area = runner.Area;
        using (HoldMonstersRemaining(runner))
        {
            foreach (uint id in monsters)
            {
                if (!area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
                m.Life = 0;
                m.Dead = true;
                m.Aggro = false;
                m.ActionGeneration++;
                area.Monsters.Remove(id);
                runner.Instance.World.MonsterOrigins.TryRemove(id, out _);
                await SendWorldRemoval(runner, id, null);
            }
        }
        monsters.Clear();
        allIds.Clear();
        await SendRemainingMonsters(runner);
    }

    /// <summary>The Hive's structural footprint (cells), used only for content blocking. The visual barrier's wire
    /// radius is fixed at <see cref="HiveBarrierRadius"/>; walls and spawners can stand farther out.</summary>
    static float AreaRadius(HiveState hive)
    {
        double far = 60;
        foreach (var sp in hive.Spawners) far = Math.Max(far, double.Hypot(sp.X - hive.CentreX, sp.Y - hive.CentreY));
        foreach (var w in hive.Walls) far = Math.Max(far, double.Hypot(w.X - hive.CentreX, w.Y - hive.CentreY));
        return (float)(far + 15);
    }

    static async Task SendHiveRulesetUpdate(List<Player> members, HiveState hive)
    {
        uint wireState = hive.Phase switch
        {
            PhaseRunning => BreachRulesets.EstablishedActive,
            PhaseSucceeded => hive.SuccessStage >= 4
                ? BreachRulesets.EstablishedSilentEnd
                : hive.SuccessStage == 3
                    ? BreachRulesets.EstablishedSucceeded
                    : BreachRulesets.EstablishedFortressEscape,
            PhaseFailed => BreachRulesets.EstablishedFailed,
            _ => BreachRulesets.EstablishedInactive,
        };
        if (BreachRulesets.EstablishedState(wireState, hive.CentreX, hive.CentreY, isSkyFortress: false) is { } st)
            await Broadcast(members, st, $"0x02c9 EstablishedBrequelEncounterRules state={wireState}");
        if (hive.Phase == PhaseRunning)
        {
            if (BreachRulesets.EstablishedWave(Math.Max(0, hive.Wave - 1), hive.TotalWaves) is { } wv)
                await Broadcast(members, wv, null);
        }
        else if (hive.Phase == PhaseSucceeded && hive.SuccessStage <= 2)
        {
            if (BreachRulesets.EstablishedWave(hive.TotalWaves, hive.TotalWaves) is { } wv)
                await Broadcast(members, wv, null);
        }
        else if (hive.Phase != PhaseSucceeded && BreachRulesets.EstablishedWave(0, 0) is { } wv)
            await Broadcast(members, wv, null);
        int remaining = Math.Max(0, hive.MaxHits - hive.HitsTaken);
        bool shielded = members.Count > 0 && hive.ShieldUntil > AreaTime(members[0]);
        if (BreachRulesets.EstablishedHealth(remaining, hive.MaxHits, shielded) is { } hp)
            await Broadcast(members, hp, null);
        if (BreachRulesets.EstablishedOverlay(hive.Phase == PhaseRunning) is { } ov)
            await Broadcast(members, ov, null);
        // The purple area shows from the start, before Ailith is called, as it does in the game.
        if (hive.Phase is PhaseIdle or PhaseRunning)
        {
            if (BreachRulesets.BarrierRadius(hive.CentreX, hive.CentreY, HiveBarrierRadius, HiveBarrierRadius,
                    0f, 0f) is { } br)
                await Broadcast(members, br, null);
            if (BreachRulesets.BarrierActive(true) is { } ba)
                await Broadcast(members, ba, null);
        }
        else if (hive.Phase == PhaseSucceeded)
        {
            if (hive.SuccessStage <= 2)
            {
                if (BreachRulesets.BarrierRadius(hive.CentreX, hive.CentreY, HiveBarrierRadius, HiveBarrierRadius,
                        0f, 0f) is { } br)
                    await Broadcast(members, br, null);
                if (BreachRulesets.BarrierActive(true) is { } ba)
                    await Broadcast(members, ba, null);
            }
            else if (hive.SuccessStage == 3)
            {
                if (BreachRulesets.BarrierActive(true) is { } ba)
                    await Broadcast(members, ba, null);
                float shrinkElapsed = BreachRulesets.Rate;
                if (members.Count > 0)
                {
                    double elapsed = AreaTime(members[0]) - (hive.SuccessStartedAt + HiveSuccessStageDelaySeconds);
                    shrinkElapsed = (float)Math.Clamp(elapsed + BreachRulesets.Rate, BreachRulesets.Rate, 1.0);
                }
                if (BreachRulesets.BarrierRadius(hive.CentreX, hive.CentreY, HiveBarrierRadius, 0f, 1f,
                        shrinkElapsed) is { } shrink)
                    await Broadcast(members, shrink, null);
            }
            else if (BreachRulesets.BarrierActive(false) is { } ba)
                await Broadcast(members, ba, null);
        }
        else if (hive.Phase == PhaseFailed && BreachRulesets.BarrierActive(false) is { } ba)
            await Broadcast(members, ba, null);
    }
}
