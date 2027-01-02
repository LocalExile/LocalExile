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
/// Hive Fortress sub-area (<c>BrequelSkyHiveEncounter</c> -&gt; <c>ChayulaLeagueTower</c>):
/// wired via <see cref="GameEvents.FeatureFilled"/> (same sub-area link pattern as <c>SacredGrove</c>),
/// with map-side <c>BrequelStalkFortress</c> beanstalk, tower corridor guards &amp; Fortress Chests,
/// core Ailith defense (<c>BrequelStabiliserFortress</c> + <c>BrequelBlocker</c> walls + Ailith skills + waves),
/// fortress explosion &amp; timed escape sequence (<see cref="InstanceTimers.MissionTimerType.Brequel"/>),
/// and Hivebrain Gland + Wombgift + Hiveblood rewards.
/// </summary>
public sealed class BreachFortress
{
    const string StateKey = "Breach.Fortress";
    const uint RollSalt = 0x464f5254;
    /// <summary>A Hive Fortress's waves: 24, and Protracted Siege's on top (24 -> 26) [community guides, 3.27].</summary>
    public const int BaseFortressWaves = 24;
    /// <summary>Ailith's 20 segments, as in a Hive (<see cref="BreachHive.MaxAilithHits"/>).</summary>
    const int MaxAilithHits = BreachHive.MaxAilithHits;
    /// <summary>A Fortress wave's kills before the next one starts: "swarms of Hive monsters" (PoE Vault), growing with the
    /// wave. ESTIMATED: no source gives a count (a wave was 8-20 monsters, which played thin and slow).</summary>
    public static int KillsForWave(int wave) => 30 + 2 * Math.Max(1, wave);
    /// <summary>How often packs come, and how many each time; the defence opens with a burst. ESTIMATED.</summary>
    const double WaveSpawnInterval = 1.0;
    const int PacksPerSpawn = 3, OpeningPacks = 8, MaxAlive = 90;
    /// <summary>Retail Hive Fortress barrier radius (cells), matching Map 2 capture (100f).</summary>
    const float FortressBarrierRadius = 100f;
    /// <summary>A raised hand's footprint on the server's walk (cells), as the doorway it fills. ESTIMATED.</summary>
    const int HandBlockSize = 5;
    /// <summary>Clearance around a hand when checking whether a gate intersects the chosen escape path.</summary>
    const int HandClearance = HandBlockSize + 2;
    const int HandClearanceSq = HandClearance * HandClearance;
    /// <summary>Cells between a doorway's hands: at 6 some could be walked through (live 2026-11-30); a hand blocks its
    /// object_size 4 on the client.</summary>
    const int HandSpacing = 3;
    /// <summary>The hand's art (breachtower_armblockage.ot's animated_object; the tile names it too).</summary>
    const string HandModel = "Metadata/Terrain/Leagues/Breach/Doodads/BreachArm02.ao";
    /// <summary>The escape's pulse: a physical hit of this share of the player's maximum life, each pulse, through their
    /// armour and spell block (poewiki "can be mitigated or blocked"; Hive Fortress: "significant physical damage"; the
    /// real amount is unknown; client's GSChayulaFortressCollapseExplosion has physical and chaos spell damage, no fire).
    /// ESTIMATED.</summary>
    const double EscapePulseLifeShare = 0.15;
    /// <summary>How often Ailith's pulse goes out in the escape: 2 s was too fast and 5 s too slow (live 2026-11-30). ESTIMATED.</summary>
    const double EscapePulseSeconds = 3.0;
    /// <summary>How many blasts each pulse scatters over the Fortress's walkable cells, besides the core and every player
    /// inside: the core's blast alone never reached the far corridors (live 2026-11-30). ESTIMATED.</summary>
    const int EscapeBlastsPerPulse = 12;
    /// <summary>SoundEffects rows: BreachBombSucceed (the defence won), BreachBombFail (lost).</summary>
    const ushort BombSucceedSound = 751, BombFailSound = 752;
    /// <summary>MainHive_Breach_Portal.ao's clips: idle_01, close_01.</summary>
    const uint PortalCloseClip = 1;
    const string EndExplosionArt = "Metadata/Effects/Spells/NPC/League/Chayula/ao/explosion_end.ao";
    /// <summary>The end's art over the core room. ESTIMATED.</summary>
    const float EndExplosionScale = 2f;
    const double EscapeSpawnInterval = 1.5;

    public const int PhaseIdle = 0, PhaseDefense = 1, PhaseEscaping = 2, PhaseComplete = 3, PhaseFailed = 4;

    public sealed class SpawnPoint
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    public sealed class FortressWall
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Destroyed { get; set; }
    }

    /// <summary>A Breach hand in a doorway (<see cref="ArmBlockageType"/>).</summary>
    public sealed class FortressHand
    {
        public uint Id { get; set; }
        public string Type { get; set; } = ArmBlockageType;
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Core { get; set; }
        public bool Blocked { get; set; }
        /// <summary>The doorway it closes (a TowerPathNodeJoin): its hands rise and fall together.</summary>
        public int GateX { get; set; }
        public int GateY { get; set; }
    }

    public sealed class FortressChest
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public string Model { get; set; } = BrequelChestModels[0];
        public bool Opened { get; set; }
        public bool Bonus { get; set; }
    }

    public sealed class FortressSkill
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int SkillRow { get; set; }
        public bool Ready { get; set; } = true;
        public double CooldownUntil { get; set; }
    }

    public sealed class FortressState
    {
        public bool WholeArea { get; set; }
        public int SubX0 { get; set; }
        public int SubY0 { get; set; }
        public int SubX1 { get; set; }
        public int SubY1 { get; set; }
        public int CoreX { get; set; }
        public int CoreY { get; set; }
        public int AilithX { get; set; }
        public int AilithY { get; set; }
        public int ExitX { get; set; }
        public int ExitY { get; set; }
        public uint StalkId { get; set; }
        public int StalkX { get; set; }
        public int StalkY { get; set; }
        public float StalkRot { get; set; }
        public float StalkScale { get; set; } = 1f;
        public float? StalkHeight { get; set; }
        public bool StalkFlipped { get; set; }
        public uint StabiliserId { get; set; }
        /// <summary>The core's room placement, and the 2x visual scale live 2026-12-19 showed the Hive Fortress core
        /// model and its minimap marker needed (the .arm line itself is 1; the model is the main landmark of the arena).</summary>
        public float CoreRotation { get; set; }
        public float CoreScale { get; set; } = 2f;
        public bool CoreFlipped { get; set; }
        public float? CoreHeight { get; set; }
        public uint AilithId { get; set; }
        /// <summary>The Ailith NPC position at the map-side Fortress entrance (the stalk).</summary>
        public int StalkAilithX { get; set; }
        public int StalkAilithY { get; set; }
        public float StalkAilithRot { get; set; }
        public int Phase { get; set; }
        public int Wave { get; set; }
        public int TotalWaves { get; set; } = BaseFortressWaves;
        /// <summary>Kills and spawns of the current wave (see <see cref="BreachHive.HiveState.WaveKills"/>).</summary>
        public int WaveKills { get; set; }
        public int WaveSpawned { get; set; }
        /// <summary>The kills' Hiveblood, paid only once the players escape (3.29: no Hiveblood or Wombgifts on failure).
        /// The Fortress keeps banking per-kill Hiveblood on top of its completion reward (unlike the Hive's fixed
        /// <see cref="BreachAtlas.DefenceHiveblood"/> payout, whose <see cref="BreachHive.HiveState.PendingHiveblood"/>
        /// is now legacy-only).</summary>
        public int PendingHiveblood { get; set; }
        public int HitsTaken { get; set; }
        public int MaxHits { get; set; } = MaxAilithHits;
        public int Kills { get; set; }
        public int IndirectKills { get; set; }
        public bool Enraged { get; set; }
        public int? EnrageStartingWave { get; set; }
        public HashSet<uint> EnragedMonsterIds { get; set; } = [];
        internal bool EnrageActive => Enraged || EnrageStartingWave <= Wave;
        public double ShieldUntil { get; set; }
        /// <summary>Ailith's Decoy (the Hiveborn go for it instead of her) and Enhanced Flame, as in a Hive.</summary>
        public double DecoyUntil { get; set; }
        public int DecoyX { get; set; }
        public int DecoyY { get; set; }
        [JsonIgnore] internal TotemState.Totem? DecoyTarget;
        public Dictionary<uint, double> AuraUntilByPlayer { get; set; } = [];
        public double NextAuraTickAt { get; set; }
        public double WaveStartedAt { get; set; }
        public double NextSpawnAt { get; set; }
        public double NextHitAt { get; set; }
        [Obsolete("Hive Fortress escape no longer uses a fixed timer.")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double EscapeEndsAt { get; set; }
        public bool EnvironmentOn { get; set; }
        public List<FortressWall> Walls { get; set; } = [];
        public List<FortressHand> Hands { get; set; } = [];
        public double NextPulseAt { get; set; }
        public List<FortressChest> Chests { get; set; } = [];
        /// <summary>Where the waves come from: the core room's TowerPathNodeJoin points (breachtower core_01..05.arm, eight
        /// a room), the corridors' ends at the edge of the core over the abyss.</summary>
        public List<SpawnPoint> SpawnPoints { get; set; } = [];
        public List<BreachHive.FlameWall> FlameWalls { get; set; } = [];
        /// <summary>The loot its monsters dropped, held until the Fortress ends (<see cref="OnDrops"/>).</summary>
        [JsonIgnore] public List<ItemDrops.Drop> HeldLoot { get; } = [];
        /// <summary>True once <see cref="ReleaseHeldLoot"/> has drained <see cref="HeldLoot"/>, so late drops fall directly.</summary>
        [JsonIgnore] internal bool LootReleased;
        /// <summary>Held loot preserved across a module hot-reload (<see cref="Clear"/>).</summary>
        [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal List<Item>? SavedLoot { get; set; }
        /// <summary>The Fortress ended (escaped or failed) but its loot (and, escaped, its rewards) falls only once every
        /// player is back out on the map, not inside the Fortress.</summary>
        public bool PayoutPending { get; set; }
        public bool RewardsPending { get; set; }
        /// <summary>True once at least one defender reached the exit gate or took the exit transition during escape.</summary>
        public bool EscaperReachedExit { get; set; }
        /// <summary>Vruun of the last wave: the defence ends only once he is dead too.</summary>
        public uint BossId { get; set; }
        /// <summary>Whether his life bar is up: only while a player is inside the Fortress.</summary>
        public bool BossBarShown { get; set; }
        /// <summary>When the last wave's kills were made (its stragglers go after <see cref="StragglerSeconds"/>).</summary>
        public double FinalKillsMetAt { get; set; }
        public double NextFlameWallTickAt { get; set; }
        public double BombardUntil { get; set; }
        public double NextMeteorAt { get; set; }
        public List<FortressSkill> Skills { get; set; } = [];
        public List<uint> Monsters { get; set; } = [];
        public HashSet<uint> CreditedDeaths { get; set; } = [];
        [JsonIgnore] internal readonly BreachCheckpoint<FortressState> Checkpoint = new();
        [JsonIgnore] internal SemaphoreSlim Gate => Checkpoint.Gate;
        [JsonIgnore] internal BreachAtlas? Atlas;
        [JsonIgnore] internal bool ObjectsCreated;
        [JsonIgnore] internal ConcurrentDictionary<uint, byte> AllMonsterIds { get; } = new();
        /// <summary>Escape chase pack monster ids (silenced along with their summons, never added to <see cref="AllMonsterIds"/>).</summary>
        [JsonIgnore] internal ConcurrentDictionary<uint, byte> EscapeMonsterIds { get; } = new();
        [JsonIgnore] internal List<(uint Id, SpawnedMonster Monster)> PendingKills { get; } = [];
        [JsonIgnore] internal HashSet<uint> SpottedPlayers { get; } = [];
        [JsonIgnore] internal HashSet<uint> CentreSpottedPlayers { get; } = [];
        [JsonIgnore] internal Dictionary<uint, uint> AilithNpcByPlayer { get; } = [];
        [JsonIgnore] internal Dictionary<uint, uint> StalkAilithNpcByPlayer { get; } = [];
        [JsonIgnore] internal double NextHitVoiceAt { get; set; }
        [JsonIgnore] internal bool NearSuccessVoicePlayed { get; set; }
        [JsonIgnore] internal HashSet<uint> EscapingInside { get; } = [];
        /// <summary>Where each defender was last seen inside a started Fortress (<see cref="TeleportedOut"/>).</summary>
        [JsonIgnore] internal Dictionary<uint, (int X, int Y)> LastInside { get; } = [];
    }

    readonly ConditionalWeakTable<InstanceState, FortressState> _fortresses = new();
    readonly JsonSerializerOptions _json = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    volatile bool _unloaded;

    const float MaxFortressScale = 1000f;
    static float FiniteRotation(float value) => float.IsFinite(value) ? value : 0f;
    static float FiniteScale(float value, float fallback, double multiplier = 1d)
    {
        if (!float.IsFinite(value) || value <= 0f) return fallback;
        double scaled = value * multiplier;
        if (!double.IsFinite(scaled) || scaled <= 0d) return fallback;
        return (float)Math.Clamp(scaled, 0.01d, MaxFortressScale);
    }
    static float? FiniteHeight(float? value) => value is float z && float.IsFinite(z) ? z : null;

    // Transform values persisted in ContentState must be finite and usable by the JSON/object wire; layout records,
    // legacy saves and malformed transform data are normalized before Save/Flush and again after Restore.
    static void SanitizeTransforms(FortressState state)
    {
        state.CoreRotation = FiniteRotation(state.CoreRotation);
        state.CoreScale = FiniteScale(state.CoreScale, 2f);
        state.CoreHeight = FiniteHeight(state.CoreHeight);
        state.StalkRot = FiniteRotation(state.StalkRot);
        state.StalkScale = FiniteScale(state.StalkScale, 1f);
        state.StalkHeight = FiniteHeight(state.StalkHeight);
        state.StalkAilithRot = FiniteRotation(state.StalkAilithRot);
        foreach (var wall in state.Walls) wall.Rotation = FiniteRotation(wall.Rotation);
        foreach (var chest in state.Chests) chest.Rotation = FiniteRotation(chest.Rotation);
        foreach (var hand in state.Hands) hand.Rotation = FiniteRotation(hand.Rotation);
    }

    public void Clear()
    {
        _unloaded = true;
        foreach (var (instance, current) in _fortresses)
            current.Checkpoint.Flush(instance, StateKey, _json, retire: true, normalize: SanitizeTransforms);
        _fortresses.Clear();
    }

    public FortressState? Of(InstanceState instance)
    {
        if (_unloaded) return null;
        if (_fortresses.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(StateKey, out var text)) return null;
        return _fortresses.GetValue(instance, _ =>
        {
            var restored = JsonSerializer.Deserialize<FortressState>(text, _json) ?? new();
            SanitizeTransforms(restored);
            foreach (uint id in restored.Monsters) restored.AllMonsterIds.TryAdd(id, 0);
            return restored;
        });
    }

    public bool IsActivePause(Player player) =>
        player.Instance is { } instance && _fortresses.TryGetValue(instance, out var f)
        && f.Phase is PhaseDefense or PhaseEscaping;

    internal void Flush(InstanceState? instance)
    {
        if (instance is null)
        {
            foreach (var (owner, current) in _fortresses)
                current.Checkpoint.Flush(owner, StateKey, _json, normalize: SanitizeTransforms);
        }
        else if (_fortresses.TryGetValue(instance, out var current))
            current.Checkpoint.Flush(instance, StateKey, _json, normalize: SanitizeTransforms);
    }

    void Save(InstanceState instance, FortressState state)
    {
        if (_unloaded) return;
        SanitizeTransforms(state);
        state.Checkpoint.Save(instance, StateKey, JsonSerializer.Serialize(state, _json));
    }

    void SavePreservingHeldLoot(InstanceState instance, FortressState state)
    {
        lock (state.HeldLoot)
        {
            if (state.HeldLoot.Count > 0)
            {
                var combined = new List<Item>(state.SavedLoot ?? []);
                combined.AddRange(ItemDrops.Stacked(state.HeldLoot).Select(d => d.Item));
                state.SavedLoot = combined;
                state.HeldLoot.Clear();
            }
        }
        Save(instance, state);
    }

    static BreachAtlas AtlasOf(Player player, FortressState state) => state.Atlas ??= BreachAtlas.From(player);

    /// <summary>Whether this terrain holds a Fortress (a record of an empty Fortress, or a Fortress itself). The 0x1d header reader reads this answer.</summary>
    public static bool HasFortress(Player player, out DoodadRecord? subRecord, out bool wholeArea)
    {
        subRecord = player.Layout.Level?.Records.FirstOrDefault(r => r.FeatureRow == SkyHiveFeatureRow);
        wholeArea = player.Layout.Id == FortressAreaId && subRecord is null;
        return subRecord is not null || wholeArea;
    }

    bool InSubArea(FortressState f, (int X, int Y) pos) =>
        f.WholeArea || (pos.X >= f.SubX0 && pos.X < f.SubX1 && pos.Y >= f.SubY0 && pos.Y < f.SubY1);

    public async Task AreaGenerated(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not null) return;
        if (!HasFortress(player, out var subRec, out bool whole)) return;

        var layout = player.Layout;
        var level = layout.Level;
        var atlas = BreachAtlas.From(player);
        var rng = new Random(unchecked((int)(player.Seed ^ RollSalt)));

        int x0 = whole ? 0 : subRec!.X * 23;
        int y0 = whole ? 0 : subRec!.Y * 23;
        int x1 = whole ? layout.GridW : (subRec!.X + subRec.W) * 23;
        int y1 = whole ? layout.GridH : (subRec!.Y + subRec.H) * 23;

        bool InRect(PlacedTileObject o) => whole || (o.X >= x0 && o.X < x1 && o.Y >= y0 && o.Y < y1);
        var subObjs = level?.RoomObjects.Where(InRect).ToList() ?? [];

        var coreStab = subObjs.FirstOrDefault(o => o.Type is StabiliserFortressType or StabiliserType);
        var ailithObj = subObjs.FirstOrDefault(o => o.Type is ChayulaFarmerWildMonsterId or ChayulaFarmerNpcType);
        var core = coreStab is not null ? (coreStab.X, coreStab.Y) : layout.Near(((x0 + x1) / 2, (y0 + y1) / 2));
        var ailith = ailithObj is not null ? (ailithObj.X, ailithObj.Y) : layout.Near((core.X, core.Y + 14));

        // Find map-side BrequelStalkFortress beanstalk (from brequel_sky_fortress_entrance.arm)
        var stalkObj = level?.RoomObjects.FirstOrDefault(o => o.Type == StalkFortressType);
        // Find return/exit transition inside the sub-area
        var exitGate = layout.AreaTransitions.FirstOrDefault(t =>
            t.Transition.Feature == SkyHiveFeatureRow && InSubArea(new FortressState { WholeArea = whole, SubX0 = x0, SubY0 = y0, SubX1 = x1, SubY1 = y1 }, (t.Transition.GridX, t.Transition.GridY)));
        var exitCell = exitGate.Transition is not null ? (exitGate.Transition.GridX, exitGate.Transition.GridY) : (layout.SpawnX, layout.SpawnY);

        var state = new FortressState
        {
            WholeArea = whole,
            SubX0 = x0, SubY0 = y0, SubX1 = x1, SubY1 = y1,
            CoreX = core.X, CoreY = core.Y,
            CoreRotation = FiniteRotation(coreStab?.Rotation ?? 0f),
            CoreScale = FiniteScale(coreStab?.Scale ?? 1f, 2f, 2d),
            CoreFlipped = coreStab?.Flip ?? false,
            CoreHeight = FiniteHeight(coreStab?.Z),
            AilithX = ailith.X, AilithY = ailith.Y,
            ExitX = exitCell.Item1, ExitY = exitCell.Item2,
            StabiliserId = instance.World.TakeObjectId(),
            AilithId = instance.World.TakeObjectId(),
            TotalWaves = Math.Clamp(BaseFortressWaves + atlas.HivesAdditionalWaves, 4, 30),
            Atlas = atlas,
        };

        if (stalkObj is not null)
        {
            state.StalkId = instance.World.TakeObjectId();
            state.StalkX = stalkObj.X;
            state.StalkY = stalkObj.Y;
            state.StalkRot = FiniteRotation(stalkObj.Rotation);
            state.StalkScale = FiniteScale(stalkObj.Scale, 1f);
            state.StalkFlipped = stalkObj.Flip;
            state.StalkHeight = FiniteHeight(stalkObj.Z);
            // The entrance room's own Ailith (Metadata/NPC/League/Chayula/ChayulaFarmerWild), nearest the stalk.
            var entranceAilith = level?.RoomObjects.Where(o => o.Type == ChayulaFarmerNpcType && !InRect(o))
                .OrderBy(o => double.Hypot(o.X - stalkObj.X, o.Y - stalkObj.Y)).FirstOrDefault();
            var spot = entranceAilith is not null ? (entranceAilith.X, entranceAilith.Y) : layout.Near((stalkObj.X + 24, stalkObj.Y + 24));
            state.StalkAilithX = spot.Item1;
            state.StalkAilithY = spot.Item2;
            state.StalkAilithRot = entranceAilith?.Rotation ?? 0;
        }

        // The Breach hands: a row across each doorway, at the rooms' corridor joins (TowerPathNodeJoin, where the waves
        // came from too). The tiles' own hands (towerthickwall_*_door.tmd) came out of the sub-tile placement 150-200 cells
        // from any doorway, on unwalkable cells (live 2026-11-30, /fortwave hands), so they stood unseen and closed nothing.
        var gates = new List<(int X, int Y)>();
        foreach (var join in subObjs.Where(o => o.Type.EndsWith("TowerPathNodeJoin", StringComparison.OrdinalIgnoreCase)))
        {
            (int X, int Y) g = layout.Near((join.X, join.Y));
            if (double.Hypot(g.X - core.X, g.Y - core.Y) <= 60 || gates.Any(o => double.Hypot(o.X - g.X, o.Y - g.Y) < 25)) continue;
            gates.Add(g);
            bool core1 = double.Hypot(g.X - core.X, g.Y - core.Y) <= 240;
            foreach (var (hx, hy, rot) in HandsAcross(layout, g))
                state.Hands.Add(new FortressHand
                {
                    Id = instance.World.TakeObjectId(),
                    Type = core1 ? ArmBlockageCoreType : ArmBlockageType, X = hx, Y = hy, Rotation = rot,
                    Core = core1, GateX = g.X, GateY = g.Y,
                });
        }

        // Core BrequelBlocker walls from core_01..05.arm (cap at 24 so we keep creation snappy)
        var wallObjs = subObjs.Where(o => o.Type == BlockerType).Take(24).ToList();
        foreach (var w in wallObjs)
        {
            state.Walls.Add(new FortressWall
            {
                Id = instance.World.TakeObjectId(),
                X = w.X,
                Y = w.Y,
                Rotation = w.Rotation,
            });
        }

        // The waves' entries: the core room's corridor joins (within its room round the core).
        // core_01..05.arm put them ~170 cells out at the room's edges (and one at the centre, skipped): the old 120-cell cut
        // kept only the centre's, so the waves rose round the core (live 2026-11-30). Sources: the Hiveborn come from rifts
        // that can reach Ailith, from several directions at once.
        foreach (var join in subObjs.Where(o => o.Type.EndsWith("TowerPathNodeJoin", StringComparison.OrdinalIgnoreCase)
                     && double.Hypot(o.X - core.X, o.Y - core.Y) is > 60 and <= 240))
        {
            var cell = layout.Near((join.X, join.Y));
            state.SpawnPoints.Add(new SpawnPoint { X = cell.X, Y = cell.Y });
        }

        // Fortress chests scattered along TowerPathNode rooms & corridors
        // Each on its own node, on the walkway itself: a random offset put coffers off the path over the abyss, out of
        // reach, or two on one node (live 2026-11-30: often not clickable).
        var pathNodes = subObjs.Where(o => o.Type.Contains("TowerPathNode", StringComparison.OrdinalIgnoreCase)
                && double.Hypot(o.X - core.X, o.Y - core.Y) > 40)
            .OrderBy(_ => rng.Next()).ToList();
        int chestCount = Math.Clamp(6 + atlas.AdditionalChests, 4, 12);
        var taken = new List<(int X, int Y)>();
        for (int i = 0; i < chestCount; i++)
        {
            (int X, int Y) spot;
            var node = pathNodes.Select(n => { (int X, int Y) c = layout.Near((n.X, n.Y)); return c; })
                .FirstOrDefault(c => layout.WalkableFor(c.Item1, c.Item2, 1) && taken.All(t => double.Hypot(t.X - c.Item1, t.Y - c.Item2) > 12), (-1, -1));
            if (node.Item1 >= 0)
            {
                spot = node;
                taken.Add(spot);
            }
            else
            {
                double angle = i * Math.Tau / chestCount;
                spot = layout.Near(((int)Math.Round(core.X + Math.Cos(angle) * (40 + rng.Next(45))),
                    (int)Math.Round(core.Y + Math.Sin(angle) * (40 + rng.Next(45)))));
            }
            state.Chests.Add(new FortressChest
            {
                Id = instance.World.TakeObjectId(),
                X = spot.X,
                Y = spot.Y,
                Rotation = (float)(rng.NextDouble() * Math.Tau),
                Model = BrequelChestModels[i % BrequelChestModels.Length],
            });
        }

        // Ailith encounter skill objects around the fortress core
        const int skillCount = 4;
        var skillPool = EncounterSkills.Count > 0 ? EncounterSkills.Select(s => s.Row).ToList() : [.. Enumerable.Range(0, 10)];
        for (int i = 0; i < skillCount; i++)
        {
            double angle = i * Math.Tau / skillCount;
            var spot = layout.Near(((int)Math.Round(core.X + Math.Cos(angle) * 18),
                (int)Math.Round(core.Y + Math.Sin(angle) * 18)));
            state.Skills.Add(new FortressSkill
            {
                Id = instance.World.TakeObjectId(),
                X = spot.X,
                Y = spot.Y,
                SkillRow = atlas.HiveSkillsAreAllEnrageMonsters ? 9 : skillPool[rng.Next(skillPool.Count)],
                Ready = true,
            });
        }

        SanitizeTransforms(state);
        _fortresses.AddOrUpdate(instance, state);
        Save(instance, state);
        await PresentObjects(player, state);
        await PopulateCorridorGuards(player, state, pathNodes, atlas, rng);
        Console.WriteLine($"[breach] Hive Fortress built in {layout.Id}: core=({core.X},{core.Y}), walls={state.Walls.Count}, chests={state.Chests.Count}, waves={state.TotalWaves}, hands={state.Hands.Count} ({state.Hands.Count(h => h.Core)} core)");
    }

    public async Task Enter(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } state) return;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.ObjectsCreated) await PresentObjects(player, state);
            await EnsureFortressAiliths(player, state);
            SyncBlockers(player, state);
            if (state.EnvironmentOn)
            {
                ushort? env = state.Phase == PhaseEscaping ? (FortressEnragedEnvRow ?? EnvRow) : EnvRow;
                if (env is { } activeEnv)
                    AreaEnvironments.EnsureState(player, "breach", (activeEnv, (float)EnvSeconds));
            }
            await AreaEnvironments.Sync(player, "0x00df Fortress environment sync on entry");
            await SendFortressRulesetUpdate([player], state);
        }
        finally { state.Gate.Release(); }
    }

    static async Task EnsureFortressAiliths(Player member, FortressState state)
    {
        if (state.Phase is PhaseIdle or PhaseDefense or PhaseEscaping)
            await BreachHive.EnsureAilithNpcAsync(member, state.AilithNpcByPlayer, (state.AilithX, state.AilithY));
        if (state.StalkAilithX != 0 || state.StalkAilithY != 0)
            await BreachHive.EnsureAilithNpcAsync(member, state.StalkAilithNpcByPlayer, (state.StalkAilithX, state.StalkAilithY), state.StalkAilithRot);
    }

    static void SyncBlockers(Player player, FortressState state)
    {
        if (state.Phase < PhaseEscaping && Spec(StabiliserFortressType) is { Size: > 0 } stabSpec)
            player.SetObjectBlocker(state.StabiliserId, state.CoreX, state.CoreY, stabSpec.Size, false,
                collisionRadius: null, blocks: null, phased: true);
        if (Spec(BlockerType) is { Size: > 0 } wallSpec)
            foreach (var wall in state.Walls)
                if (!wall.Destroyed) player.SetObjectBlocker(wall.Id, wall.X, wall.Y, wallSpec.Size, false,
                    collisionRadius: null, blocks: null, phased: true);
        foreach (var hand in state.Hands)
            if (hand.Blocked) player.SetObjectBlocker(hand.Id, hand.X, hand.Y, HandBlockSize, false,
                collisionRadius: null, blocks: null, phased: true);
    }

    async Task PresentObjects(Player player, FortressState state)
    {
        state.ObjectsCreated = true;
        SanitizeTransforms(state);
        // Ailith from the start: at the Fortress core where she is defended, and at the entrance on the map, at the spot
        // brequel_sky_fortress_entrance.arm gives her (beside the stalk, not inside it).
        var members = Members(player);
        if (!members.Contains(player)) members.Insert(0, player);
        foreach (var member in members)
            await EnsureFortressAiliths(member, state);
        if (state.StalkId != 0)
            await CreateWorldObjectTransformed(player, state.StalkId, StalkFortressType, state.StalkX, state.StalkY,
                FiniteRotation(state.StalkRot),
                scale: float.IsFinite(state.StalkScale) && state.StalkScale > 0f ? state.StalkScale : 1f,
                height: FiniteHeight(state.StalkHeight), flipped: state.StalkFlipped,
                states: [("fortress_complete", state.Phase is PhaseEscaping or PhaseComplete ? 1 : 0)]);

        await CreateWorldObjectTransformed(player, state.StabiliserId, StabiliserFortressType, state.CoreX, state.CoreY,
            FiniteRotation(state.CoreRotation), blocked: state.Phase < PhaseEscaping,
            log: $"0x02bb Hive Fortress Core Stabiliser 0x{state.StabiliserId:x} at ({state.CoreX}, {state.CoreY})",
            scale: float.IsFinite(state.CoreScale) && state.CoreScale > 0f ? state.CoreScale : 2f,
            height: FiniteHeight(state.CoreHeight), flipped: state.CoreFlipped,
            states: [
                ("interaction_state", state.Phase == PhaseIdle ? 0 : 1),
                ("bomb_defence", state.Phase switch { PhaseDefense => 1, PhaseEscaping or PhaseComplete => 2, PhaseFailed => 3, _ => 0 }),
            ]);

        foreach (var wall in state.Walls.Where(w => !w.Destroyed))
            await CreateWorldObject(player, wall.Id, BlockerType, wall.X, wall.Y, wall.Rotation,
                blocked: true, states: [("destroyed", 0), ("breakable_by_players", 1)]);

        foreach (var chest in state.Chests)
            await CreateWorldObject(player, chest.Id, ChestBaseType, chest.X, chest.Y, chest.Rotation,
                model: chest.Model, opened: chest.Opened, states: [("open", chest.Opened ? 1 : 0)]);

        if (state.Phase < PhaseComplete)
        {
            foreach (var hand in state.Hands)
            {
                await CreateWorldObject(player, hand.Id, hand.Type, hand.X, hand.Y, hand.Rotation,
                    model: HandModel, blocked: hand.Blocked, transitionState: hand.Blocked ? (byte)2 : (byte)1);
                if (hand.Blocked) player.SetObjectBlocker(hand.Id, hand.X, hand.Y, HandBlockSize, false,
                    collisionRadius: null, blocks: null, phased: true);
            }
        }

        foreach (var pad in state.Skills)
            await CreateWorldObject(player, pad.Id, SkillObjectType, pad.X, pad.Y,
                states: [
                    ("activated", 0),
                    ("brequel_skill_row_index_plus_one", pad.SkillRow + 1),
                    ("ready", pad.Ready && state.Phase == PhaseDefense ? 1 : 0),
                ]);
    }

    async Task PopulateCorridorGuards(Player player, FortressState state, List<PlacedTileObject> pathNodes, BreachAtlas atlas, Random rng)
    {
        if (FortPacks.Count == 0) return;
        byte level = AreaLevel(player);
        var extra = atlas.BuildMonsterMods(level, isBoss: false);
        var layout = player.Layout;
        bool Open(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1);

        int guardPacks = Math.Min(10, Math.Max(4, pathNodes.Count / 4));
        using (HoldMonstersRemaining(player))
        {
            for (int i = 0; i < guardPacks; i++)
            {
                var anchor = pathNodes.Count > 0 && pathNodes[rng.Next(pathNodes.Count)] is var node
                    ? (node.X, node.Y)
                    : layout.Near(((int)Math.Round(state.CoreX + Math.Cos(i * Math.Tau / guardPacks) * 55),
                        (int)Math.Round(state.CoreY + Math.Sin(i * Math.Tau / guardPacks) * 55)));
                var pack = FortPacks[rng.Next(FortPacks.Count)];
                var rarity = atlas.RollPackRarity(rng);
                var spawns = AreaPopulation.AtPacks([(pack, anchor.Item1, anchor.Item2, rarity)], Open,
                    v => Monsters.Find(v.ToString()) is { Supported: true }, rng.Next(), 1.0);
                foreach (var spawn in spawns)
                {
                    if (Monsters.Find(spawn.Variety.ToString()) is not { Supported: true } variety || variety.Id == WildBossId) continue;
                    uint id = await SpawnMonster(player, BreachEncounter.Risen(variety), level, spawn.Rarity, spawn.X, spawn.Y,
                        alone: false, extraMods: extra, bulk: true);
                    if (id != 0) { state.Monsters.Add(id); state.AllMonsterIds.TryAdd(id, 0); }
                }
            }
        }
        await SendRemainingMonsters(player);
    }

    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } state) return false;
        bool isCore = use.TargetId == state.StabiliserId;
        var chest = state.Chests.FirstOrDefault(c => c.Id == use.TargetId);
        var skill = state.Skills.FirstOrDefault(s => s.Id == use.TargetId);
        var wall = state.Walls.FirstOrDefault(w => w.Id == use.TargetId);
        if (!isCore && chest is null && skill is null && wall is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;

        (int X, int Y) cell = isCore ? (state.CoreX, state.CoreY)
            : chest is not null ? (chest.X, chest.Y)
            : skill is not null ? (skill.X, skill.Y)
            : (wall!.X, wall.Y);
        int reach = isCore ? 15 : 8;
        if (!TryBeginObjectWalk(player, requestedAt, cell.X, cell.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, cell.X, cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        await state.Gate.WaitAsync();
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (isCore && state.Phase == PhaseIdle)
                await StartFortressDefense(player, state);
            else if (chest is not null && !chest.Opened)
                await OpenFortressChest(player, state, chest);
            else if (skill is not null && state.Phase == PhaseDefense)
                await ActivateFortressSkill(player, state, skill);
            else if (wall is not null && !wall.Destroyed)
            {
                wall.Destroyed = true;
                await CallObjectFunction(player, wall.Id, BlockerType, "ExplodeOut", FunctionArg.Objects(player.Id));
                await SetObjectStates(player, wall.Id, BlockerType, ("destroyed", 1), ("breakable_by_players", 0));
                await SetObjectBlocked(player, wall.Id, BlockerType, blocked: false);
            }
            Save(instance, state);
        }
        finally
        {
            pendingKills = BreachHive.DrainPendingKills(state.PendingKills);
            state.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        await BreachHive.FinishKills(player, pendingKills);
        return true;
    }

    async Task StartFortressDefense(Player player, FortressState state)
    {
        double now = AreaTime(player);
        state.Phase = PhaseDefense;
        state.Wave = 1;
        state.WaveKills = 0;
        state.WaveSpawned = 0;
        state.FinalKillsMetAt = 0;
        state.EscaperReachedExit = false;
        state.EscapingInside.Clear();
        state.LastInside.Clear();
        state.WaveStartedAt = now;
        state.NextSpawnAt = now;
        state.NextHitAt = now + 2.0;
        var members = Members(player);
        if (!state.EnvironmentOn && EnvRow is { } env)
        {
            await AreaEnvironments.Set(player, "breach", env, (float)EnvSeconds, "0x00df Fortress environment override");
            state.EnvironmentOn = true;
        }

        await SetObjectStates(player, state.StabiliserId, StabiliserFortressType, ("interaction_state", 1), ("bomb_defence", 1));
        if (Monsters.Find(ChayulaFarmerWildMonsterId) is { Supported: true } ailithVariety)
        {
            uint aid = await SpawnMonster(player, ailithVariety, AreaLevel(player), MonsterRarity.Unique, state.AilithX, state.AilithY,
                alone: false, friendly: true, scripted: true, owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
            if (aid != 0)
            {
                state.AilithId = aid;
                foreach (var member in members)
                    await EnsureFortressAiliths(member, state);
                await SetMonsterStates(player, aid, ("exists", 1), ("bomb_defence", 1), ("number_of_hits", 0), ("total_number_of_hits", state.MaxHits));
            }
        }
        foreach (var pad in state.Skills)
        {
            pad.Ready = true;
            await SetObjectStates(player, pad.Id, SkillObjectType,
                ("activated", 0), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 1));
        }
        await SendFortressRulesetUpdate(members, state);
        await EmitAilithVoiceAsync(members, state.AilithNpcByPlayer,
            AilithFortressPortalInVoices.Length > 0 ? AilithFortressPortalInVoices : AilithPortalInVoices,
            "fortress start", state.AilithId);
        foreach (var m in members)
        {
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialAilithCalledIn, on: true);
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: false);
        }
        Console.WriteLine($"[breach] Hive Fortress core defense started ({state.TotalWaves} waves)");
    }

    public async Task Step(Player runner, double seconds)
    {
        if (runner.Instance is not { } instance || Of(instance) is not { } state || !Current(runner) || runner.Paused
            || !IsMonsterRunner(runner)) return;
        if (state.Phase is PhaseComplete or PhaseFailed && !state.PayoutPending) return;
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        if (!await state.Gate.WaitAsync(0)) return;
        try
        {
            double now = AreaTime(runner);
            var members = Members(runner);
            var memberPositions = new (int X, int Y)[members.Count];
            var memberInside = new bool[members.Count];
            for (int i = 0; i < members.Count; i++)
            {
                var pos = members[i].Walk.Position(now);
                memberPositions[i] = pos;
                memberInside[i] = InSubArea(state, pos);
            }
            var atlas = AtlasOf(runner, state);
            bool dirty = false;

            if (state.Phase == PhaseIdle)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m.PlayerLife == 0) continue;
                    var (mx, my) = memberPositions[i];
                    double dist = double.Hypot(state.CoreX - mx, state.CoreY - my);
                    if (dist <= 85 && state.SpottedPlayers.Add(m.Id))
                    {
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfNpcSeen);
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialHiveSpotted);
                    }
                    if (dist <= 32 && state.CentreSpottedPlayers.Add(m.Id))
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialHiveCentreSpotted);
                }
            }

            if (state.Phase is PhaseComplete or PhaseFailed)
            {
                // Embedded Fortresses wait until everyone exits back to the map; standalone WholeArea pays immediately.
                bool anyInside = false;
                if (!state.WholeArea)
                    for (int i = 0; i < memberInside.Length; i++) if (memberInside[i]) { anyInside = true; break; }
                if (members.Count == 0 || anyInside) return;
                bool pay = state.RewardsPending;
                int banked = 0;
                if (pay)
                {
                    state.RewardsPending = false;
                    banked = state.PendingHiveblood;
                    state.PendingHiveblood = 0;
                    // Publish the claimed reward balance before external drops while leaving PayoutPending set for held loot.
                    SavePreservingHeldLoot(instance, state);
                }
                if (state.Phase == PhaseComplete)
                    await BreachHive.ClearMonsters(runner, state.Monsters, state.AllMonsterIds);
                if (pay)
                    await PayCompletion(runner, members, state, atlas, banked);
                await ReleaseHeldLoot(members, state);
                state.PayoutPending = false;
                Save(instance, state);
                return;
            }

            await SyncBossBar(runner, members, state, now);

            if (state.Phase is PhaseIdle or PhaseDefense)
            {
                // Auto-burn core walls on player proximity
                for (int w = 0; w < state.Walls.Count; w++)
                {
                    var wall = state.Walls[w];
                    if (wall.Destroyed) continue;
                    Player? breaker = null;
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i].PlayerLife <= 0) continue;
                        var (mx, my) = memberPositions[i];
                        if (double.Hypot(wall.X - mx, wall.Y - my) <= 8) { breaker = members[i]; break; }
                    }
                    if (breaker is not null)
                    {
                        wall.Destroyed = true;
                        await CallObjectFunction(runner, wall.Id, BlockerType, "ExplodeOut", FunctionArg.Objects(breaker.Id));
                        await SetObjectStates(runner, wall.Id, BlockerType, ("destroyed", 1), ("breakable_by_players", 0));
                        await SetObjectBlocked(runner, wall.Id, BlockerType, blocked: false);
                        dirty = true;
                    }
                }
            }

            if (state.Phase == PhaseDefense)
            {
                // Death inside the Fortress fails the defence (party members outside on the map do not fail it), and so
                // does teleporting out of a Mirage's Fortress.
                bool deadInside = false;
                for (int i = 0; i < members.Count; i++)
                    if (members[i].PlayerLife == 0 && memberInside[i]) { deadInside = true; break; }
                if (deadInside)
                {
                    await Fail(runner, members, state);
                    Save(instance, state);
                    return;
                }
                if (TeleportedOut(runner, members, state, now))
                {
                    await Fail(runner, members, state);
                    Save(instance, state);
                    return;
                }
                foreach (var pad in state.Skills)
                {
                    // "Destroy the Hive walls around Ailith (this skill is removed at wave 4)" [data, BrequelEncounterSkills]
                    if (pad.SkillRow == 8 && state.Wave >= 4)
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
                        await SetObjectStates(runner, pad.Id, SkillObjectType,
                            ("activated", 0), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 1));
                        dirty = true;
                    }
                }
                BreachHive.UpdateAilithDecoy(runner, state.Monsters, (state.DecoyX, state.DecoyY),
                    state.DecoyUntil, now, ref state.DecoyTarget);
                if (now < state.BombardUntil && now >= state.NextMeteorAt)
                {
                    state.NextMeteorAt = now + BreachHive.MeteorInterval;
                    await BreachHive.DropMeteor(runner, state.Monsters, state.PendingKills, (state.CoreX, state.CoreY), AreaLevel(runner),
                        atlas, AreaRng(runner));
                }
                if (state.FlameWalls.Count > 0 && now >= state.NextFlameWallTickAt)
                {
                    state.NextFlameWallTickAt = now + 1.0;
                    await BreachHive.BurnFlameWalls(runner, state.FlameWalls, state.Monsters, state.PendingKills,
                        BreachHive.FlameBurnHit(AreaLevel(runner), atlas), AreaRng(runner));
                }
                if (state.AuraUntilByPlayer.Count > 0 && now >= state.NextAuraTickAt)
                {
                    state.NextAuraTickAt = now + 1.0;
                    foreach (uint id in state.AuraUntilByPlayer.Keys.Where(id => state.AuraUntilByPlayer[id] <= now).ToArray())
                        state.AuraUntilByPlayer.Remove(id);
                    var burn = BreachHive.FlameBurnHit(AreaLevel(runner), atlas);
                    for (int i = 0; i < members.Count; i++)
                    {
                        var m = members[i];
                        if (m.PlayerLife == 0 || !state.AuraUntilByPlayer.ContainsKey(m.Id)) continue;
                        var at = memberPositions[i];
                        await BreachHive.DamageMonstersNear(runner, state.Monsters, state.PendingKills, at, 28, burn, AreaRng(runner));
                        // The Enhanced Flame burns the Fortress walls near its bearer down too.
                        foreach (var wall in state.Walls.Where(w => !w.Destroyed && double.Hypot(w.X - at.X, w.Y - at.Y) <= 28))
                        {
                            wall.Destroyed = true;
                            await CallObjectFunction(runner, wall.Id, BlockerType, "ExplodeOut", FunctionArg.Objects(m.Id));
                            await SetObjectStates(runner, wall.Id, BlockerType, ("destroyed", 1), ("breakable_by_players", 0));
                            await SetObjectBlocked(runner, wall.Id, BlockerType, blocked: false);
                            dirty = true;
                        }
                    }
                }
                if (state.ShieldUntil > 0 && now >= state.ShieldUntil)
                {
                    state.ShieldUntil = 0;
                    if (state.AilithId != 0) await SetMonsterStates(runner, state.AilithId, ("shielded", 0));
                    await SendFortressRulesetUpdate(members, state);
                    dirty = true;
                }
                // A steady swarm: packs keep coming while the wave lasts (up to MaxAlive), not only its kill quota (the defence
                // stalled between kills, live 2026-11-30); the last wave alone stops at its quota.
                bool lastWave = state.Wave >= state.TotalWaves;
                if (now >= state.NextSpawnAt && (!lastWave || state.WaveSpawned < KillsForWave(state.Wave)))
                {
                    // Three packs a second, from different entries; the first wave opens with a burst.
                    int packs = state.Wave == 1 && state.WaveSpawned == 0 ? OpeningPacks : PacksPerSpawn;
                    bool any = false;
                    for (int i = 0; i < packs && (!lastWave || state.WaveSpawned < KillsForWave(state.Wave)); i++)
                        any |= await SpawnFortressWave(runner, state, atlas);
                    if (any) state.NextSpawnAt = now + WaveSpawnInterval;
                    dirty = true;
                }
                if (now >= state.NextHitAt)
                {
                    state.NextHitAt = now + 0.25;
                    if (state.ShieldUntil <= now && state.DecoyUntil <= now)
                    {
                        int near = state.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0
                            && double.Hypot(m.Walk.Position(now).X - state.AilithX, m.Walk.Position(now).Y - state.AilithY) <= 10);
                        if (near > 0)
                        {
                            // One segment per hit, then Ailith's immunity window.
                            state.HitsTaken += 1;
                            state.NextHitAt = now + BreachHive.AilithImmuneSeconds;
                            if (state.AilithId != 0) await SetMonsterStates(runner, state.AilithId, ("number_of_hits", state.HitsTaken));
                            if (state.HitsTaken >= state.MaxHits)
                                await Fail(runner, members, state);
                            else if (now >= state.NextHitVoiceAt)
                            {
                                state.NextHitVoiceAt = now + 8.0;
                                await EmitAilithVoiceAsync(members, state.AilithNpcByPlayer,
                                    AilithFortressBeingHitVoices.Length > 0
                                        ? AilithFortressBeingHitVoices : AilithBeingHitVoices,
                                    "fortress being hit", state.AilithId);
                            }
                            await SendFortressRulesetUpdate(members, state);
                            dirty = true;
                        }
                    }
                }

                if (state.Phase == PhaseDefense && state.WaveKills >= KillsForWave(state.Wave))
                {
                    if (state.Wave < state.TotalWaves)
                    {
                        state.Wave++;
                        state.WaveStartedAt = now;
                        state.WaveKills = 0;
                        state.WaveSpawned = 0;
                        await SendFortressRulesetUpdate(members, state);
                        if (!state.NearSuccessVoicePlayed && state.Wave >= state.TotalWaves - 1)
                        {
                            state.NearSuccessVoicePlayed = true;
                            await EmitAilithVoiceAsync(members, state.AilithNpcByPlayer,
                                AilithFortressNearSuccessVoices.Length > 0
                                    ? AilithFortressNearSuccessVoices : AilithNearSuccessVoices,
                                "fortress near success", state.AilithId);
                        }
                        dirty = true;
                    }
                    else
                    {
                        // The last wave is done: lingering trash goes after StragglerSeconds, then the escape starts.
                        // Vruun does not spawn in the Fortress (nor in a Hive); Beyond content in the map is unaffected.
                        int alive = state.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0
                            && double.Hypot(m.Walk.Position(now).X - state.CoreX, m.Walk.Position(now).Y - state.CoreY) <= 100);
                        if (state.FinalKillsMetAt == 0) { state.FinalKillsMetAt = now; dirty = true; }
                        if (alive > 0 && now - state.FinalKillsMetAt >= StragglerSeconds)
                        {
                            await BreachHive.ClearMonsters(runner, state.Monsters, state.AllMonsterIds);
                            alive = 0;
                        }
                        if (alive == 0)
                        {
                            await TriggerExplosionAndEscape(runner, members, state, atlas);
                            dirty = true;
                        }
                    }
                }
            }
            else if (state.Phase == PhaseEscaping)
            {
                if (now >= state.NextPulseAt)
                {
                    state.NextPulseAt = now + EscapePulseSeconds;
                    // Ailith's pulse from the core (explosion_end.ao, ChannelEnd_Nova: "Ailith is still just pulsing", the
                    // forum), and its physical hit on whoever is inside. Wave_Hard.ao, used first, is a defence wave's start stinger.
                    await ShowEscapeBlasts(runner, members, state, now);
                    await PulseEscapers(members, state, now);
                }
                if (now >= state.NextSpawnAt)
                {
                    state.NextSpawnAt = now + EscapeSpawnInterval;
                    await SpawnFortressWave(runner, state, atlas, escape: true);
                }
                // Teleporting out is no escape: it fails the Fortress.
                if (TeleportedOut(runner, members, state, now))
                {
                    await Fail(runner, members, state);
                    Save(instance, state);
                    return;
                }
                // Track defenders inside the Fortress and verify at least one genuinely reaches the exit gate or takes the exit transition.
                bool anyoneInsideFar = false;
                bool deadInsideEscape = false;
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    var pos = memberPositions[i];
                    if (memberInside[i])
                    {
                        if (m.PlayerLife == 0) deadInsideEscape = true;
                        state.EscapingInside.Add(m.Id);
                        if (double.Hypot(pos.X - state.ExitX, pos.Y - state.ExitY) <= 16)
                        {
                            if (!state.EscaperReachedExit) { state.EscaperReachedExit = true; dirty = true; }
                        }
                        else
                        {
                            anyoneInsideFar = true;
                        }
                    }
                    else if (state.EscapingInside.Remove(m.Id))
                    {
                        if (!state.EscaperReachedExit) { state.EscaperReachedExit = true; dirty = true; }
                    }
                }
                // Dying inside the Fortress fails the escape (retail sends no MissionTimer or fixed timeout).
                if (deadInsideEscape)
                {
                    await Fail(runner, members, state);
                    Save(instance, state);
                    return;
                }
                if (state.EscaperReachedExit && !anyoneInsideFar)
                {
                    state.Phase = PhaseComplete;
                    await LowerEscapeHands(runner, members, state);
                    await BreachHive.RemovePlayerNpcsAsync(members, state.AilithNpcByPlayer, "Fortress Ailith");
                    await SendFortressRulesetUpdate(members, state);
                    if (state.EnvironmentOn)
                    {
                        await AreaEnvironments.Clear(runner, "breach", -1.0f, "0x00df Fortress environment override cleared");
                        state.EnvironmentOn = false;
                    }
                    if (state.WholeArea)
                    {
                        int banked = state.PendingHiveblood;
                        state.PendingHiveblood = 0;
                        state.RewardsPending = false;
                        state.PayoutPending = true;
                        SavePreservingHeldLoot(instance, state);
                        await BreachHive.ClearMonsters(runner, state.Monsters, state.AllMonsterIds);
                        await PayCompletion(runner, members, state, atlas, banked);
                        if (members.Count > 0) await ReleaseHeldLoot(members, state);
                        state.PayoutPending = false;
                    }
                    else
                    {
                        state.RewardsPending = true;
                        state.PayoutPending = true;
                    }
                    dirty = true;
                }
            }

            if (dirty || state.Checkpoint.Dirty) Save(instance, state);
        }
        finally
        {
            pendingKills = BreachHive.DrainPendingKills(state.PendingKills);
            state.Gate.Release();
        }
        await BreachHive.FinishKills(runner, pendingKills);
    }

    /// <summary>How near the exit gate a defender was last seen inside when they leave by it. The tick samples a defender
    /// walking out a few cells short of the gate; one who stands farther away left another way.</summary>
    const double ExitGateReach = 40;

    /// <summary>
    /// True when, in a Mirage, a living defender seen inside the started Fortress is now outside it, last seen far from
    /// the exit gate: they teleported out with the Mirage's Return to Entrance hotkey, which counts as a failure (poewiki
    /// "Mirage", Breach). Only a Mirage has that hotkey, so a Fortress elsewhere never fails this way, nor does one whose
    /// exit gate did not spawn.
    /// </summary>
    bool TeleportedOut(Player runner, List<Player> members, FortressState state, double now)
    {
        if (!IsRecreatedArea(runner) || state.WholeArea || !InSubArea(state, (state.ExitX, state.ExitY))) return false;
        bool teleported = false;
        foreach (var m in members)
        {
            var pos = m.Walk.Position(now);
            if (InSubArea(state, pos)) state.LastInside[m.Id] = pos;
            else if (state.LastInside.Remove(m.Id, out var last) && m.PlayerLife > 0
                && double.Hypot(last.X - state.ExitX, last.Y - state.ExitY) > ExitGateReach)
                teleported = true;
        }
        return teleported;
    }

    /// <summary>Keeps a Wombgift rolled by a corridor chest opened before the Fortress ends with its held loot, so it
    /// falls only when the Fortress ends; false once the encounter has ended.</summary>
    bool TryHoldWombgift(Player player, FortressState state, Item gift)
    {
        if (ItemsFor(player).ByHash(gift.TypeHash) is not { } type) return false;
        lock (state.HeldLoot)
        {
            if (_unloaded || state.LootReleased || state.Phase is not (PhaseIdle or PhaseDefense or PhaseEscaping)) return false;
            state.HeldLoot.Add(new ItemDrops.Drop(gift, type));
            ItemDrops.Drop[] held = [.. state.HeldLoot];
            Item[] prior = [.. state.SavedLoot ?? []];
            if (!state.Checkpoint.Publish(0,
                copy => copy.SavedLoot = [.. prior, .. ItemDrops.Stacked(held).Select(d => d.Item)], items: true))
            {
                state.HeldLoot.RemoveAt(state.HeldLoot.Count - 1);
                return false;
            }
        }
        return true;
    }

    /// <summary>The Fortress's completion rewards, once the players have escaped: the kills' banked Hiveblood, the
    /// completion Hiveblood, two Wombgifts and independent Gland and body-part rolls, dropped where each player stands.</summary>
    static async Task PayCompletion(Player runner, List<Player> members, FortressState state, BreachAtlas atlas, int banked)
    {
        var rng = AreaRng(runner);
        byte level = AreaLevel(runner);
        int baseBlood = BreachAtlas.DefenceHiveblood(280 + state.Wave * 30, level, fortress: true);
        foreach (var m in members)
        {
            var at = m.Walk.Position(AreaTime(m));
            int totalBlood = banked + atlas.ScaleHiveblood(m, baseBlood, enragedBonus: state.EnrageActive);
            await GiveHiveblood(m, totalBlood);
            await EmitHivebloodPopupAsync(m, at.X, at.Y, state.StabiliserId, totalBlood);
            int gifts = atlas.RollWombgiftQuantity(2, rng);
            for (int g = 0; g < gifts; g++)
            {
                string? giftId = atlas.RollWombgiftBaseId(m, level, rng);
                if (giftId is not null && MakeWombgift(m, giftId, level, rng) is { } gift)
                    await DropGroundItem(m, at, gift, "Hive Fortress Wombgift");
            }
            // ESTIMATED: estimated Gland chance until observed drop rates are available.
            if (rng.NextDouble() < 0.30 && MakeHivebrainGland(m, level) is { } gland)
                await DropGroundItem(m, at, gland, "Hive Fortress Hivebrain Gland");
            if (BreachHub.TryRollBodyPart(m, level, rng, BreachHub.BodyPartSource.Fortress) is { } bodyPart)
            {
                await DropGroundItem(m, at, bodyPart, "Hive Fortress quest body part");
                await BreachHub.NotifyBodyPartDroppedAsync(m, bodyPart);
            }
            await BreachGenesisTree.DropMirageFoulborn(m, atlas, at, level, rng, "Mirage Hive Fortress Foulborn unique");
        }
        Console.WriteLine($"[breach] Hive Fortress escaped: {banked} banked Hiveblood and completion rewards paid (kills={state.Kills}) indirect={state.IndirectKills}");
    }

    /// <summary>Fails the Fortress (Ailith fell, a player died, or the escape ran out): its monsters' loot stays, the banked
    /// Hiveblood and every completion reward are lost, and the state stays failed, so the Fortress cannot be run again.</summary>
    async Task Fail(Player runner, List<Player> members, FortressState state)
    {
        var area = runner.Area;
        var instance = runner.Instance;
        List<Player> LiveAreaMembers() => instance.PlayersExcept(0)
            .Where(p => Current(p) && ReferenceEquals(p.Instance, instance)
                && ReferenceEquals(p.Area, area)).ToList();
        state.PendingKills.Clear();
        state.PayoutPending = !state.WholeArea;
        await Broadcast(members, InstanceProtocol.PlaySoundEffect(0, BombFailSound), "0x01c9 BreachBombFail");
        await EmitAilithVoiceAsync(members, state.AilithNpcByPlayer, AilithDyingFailVoices,
            "fortress fail", state.AilithId);
        await LowerEscapeHands(runner, members, state);
        await BreachHive.RemovePlayerNpcsAsync(members, state.AilithNpcByPlayer, "Fortress Ailith");
        await BreachHive.ClearFlameWalls(runner, state.FlameWalls);
        state.Phase = PhaseFailed;
        if (state.PendingHiveblood > 0)
            Console.WriteLine($"[breach] Hive Fortress failed: {state.PendingHiveblood} Hiveblood forfeited");
        state.PendingHiveblood = 0;
        if (state.BossId != 0)
        {
            uint bossId = state.BossId;
            state.BossId = 0;
            if (state.BossBarShown)
            {
                state.BossBarShown = false;
                try { await SetMonsterStates(instance, area, bossId, ("boss_life_bar", 0)); }
                catch (Exception e)
                {
                    Console.WriteLine($"[breach] Hive Fortress failed to hide boss bar for 0x{bossId:x}: {e.Message}");
                }
            }
            bool dismissed = false;
            try
            {
                await BreachBosses.DismissWildBoss(instance, area, bossId);
                dismissed = true;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[breach] Hive Fortress failed to dismiss Vruun 0x{bossId:x}: {e.Message}");
            }
            if (!dismissed)
            {
                try { await BreachBosses.RetireWildBossIfLoaded(instance, area, bossId); }
                catch (Exception e)
                {
                    Console.WriteLine($"[breach] Hive Fortress failed to retire Vruun 0x{bossId:x}: {e.Message}");
                }
            }
            bool removed = area.Monsters.Remove(bossId, out var boss)
                || area.DormantRoster.Remove(bossId, out boss);
            if (removed && boss is not null)
            {
                boss.Dead = true;
                boss.Life = 0;
                boss.Aggro = false;
                boss.ActionGeneration++;
            }
            if (removed || !dismissed)
            {
                instance.World.MonsterOrigins.TryRemove(bossId, out _);
                area.Buffs.Removed(bossId);
                await BreachBosses.SendRemovalToMembers(instance, area, LiveAreaMembers(), bossId, bossId);
            }
        }
        await SetObjectStates(
            instance, area, LiveAreaMembers(), state.StabiliserId, StabiliserFortressType, ("bomb_defence", 3));
        if (state.AilithId != 0) await SetMonsterStates(instance, area, state.AilithId, ("bomb_defence", 3));
        foreach (var m in members)
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: true);
        // As BreachHive.FailDefense: Step stops at PhaseFailed, so nothing would clear these later.
        foreach (var pad in state.Skills)
        {
            pad.Ready = false;
            await SetObjectStates(instance, area, LiveAreaMembers(), pad.Id, SkillObjectType, ("ready", 0));
        }
        if (state.EnvironmentOn)
        {
            await AreaEnvironments.Clear(runner, "breach", -1.0f, "0x00df Fortress environment override cleared");
            state.EnvironmentOn = false;
        }
        await BreachHive.ClearMonsters(runner, state.Monsters, state.AllMonsterIds);
        if (state.WholeArea && members.Count > 0)
            await ReleaseHeldLoot(members, state);
        await SendFortressRulesetUpdate(members, state);
    }

    /// <summary>Test support (the fortwaves mod's /fortwave escape): the defence won now, straight into the escape.</summary>
    public async Task DevStartEscape(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not { Phase: PhaseDefense } state) return;
        await state.Gate.WaitAsync();
        try
        {
            await BreachHive.ClearMonsters(player, state.Monsters, state.AllMonsterIds);
            await TriggerExplosionAndEscape(player, Members(player), state, AtlasOf(player, state));
            Save(instance, state);
        }
        finally { state.Gate.Release(); }
    }

    async Task TriggerExplosionAndEscape(Player runner, List<Player> members, FortressState state, BreachAtlas atlas)
    {
        await BreachHive.ClearFlameWalls(runner, state.FlameWalls);
        double now = AreaTime(runner);
        state.Phase = PhaseEscaping;
        state.EscaperReachedExit = false;
        state.EscapingInside.Clear();
        state.LastInside.Clear();
        foreach (var m in members)
            if (m.PlayerLife > 0 && InSubArea(state, m.Walk.Position(now))) state.EscapingInside.Add(m.Id);
        await SetObjectStates(runner, state.StabiliserId, StabiliserFortressType, ("interaction_state", 1), ("bomb_defence", 2));
        await SetObjectBlocked(runner, state.StabiliserId, StabiliserFortressType, blocked: false);
        if (state.AilithId != 0)
            await SetMonsterStates(runner, state.AilithId, ("bomb_defence", 2), ("shielded", 0));
        if (state.StalkId != 0)
            await SetObjectStates(runner, state.StalkId, StalkFortressType, ("fortress_complete", 1));

        uint explodeOrigin = state.AilithId != 0 ? state.AilithId : state.StabiliserId;
        foreach (var wall in state.Walls.Where(w => !w.Destroyed))
        {
            wall.Destroyed = true;
            await CallObjectFunction(runner, wall.Id, BlockerType, "ExplodeOutFinal", FunctionArg.Objects(explodeOrigin));
            await SetObjectStates(runner, wall.Id, BlockerType, ("destroyed", 2), ("breakable_by_players", 0));
            await SetObjectBlocked(runner, wall.Id, BlockerType, blocked: false);
        }
        foreach (var pad in state.Skills)
        {
            pad.Ready = false;
            await SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0));
        }

        // Native EstablishedBrequelEncounterRules state=2 (Escape the Hive Fortress); retail sends no MissionTimer.
        await SendFortressRulesetUpdate(members, state);
        if (FortressEnragedEnvRow is { } enragedEnv)
        {
            await AreaEnvironments.Set(runner, "breach", enragedEnv, 1.0f, "0x00df Fortress enraged environment");
            state.EnvironmentOn = true;
        }
        if (Monsters.Find(FortressExplosionDaemonId) is { Supported: true } explosionDaemon)
        {
            uint eid = await SpawnMonster(runner, explosionDaemon, AreaLevel(runner), MonsterRarity.Normal,
                state.CoreX, state.CoreY, alone: false, friendly: true, scripted: true,
                placement: MonsterPlacement.Established, log: false,
                owned: (_, m) => { m.DamageImmune = true; m.ExcludedFromRemaining = true; m.NoRewards = true; });
            if (eid != 0)
            {
                state.Monsters.Add(eid);
                state.AllMonsterIds.TryAdd(eid, 0);
            }
        }
        await EmitAilithVoiceAsync(members, state.AilithNpcByPlayer,
            AilithFortressEscapeVoices.Length > 0 ? AilithFortressEscapeVoices : AilithExplodeSuccessVoices,
            "fortress escape", state.AilithId);

        // The Breach hands close every way out but one (PoE Vault: "All paths except one path will be blocked"),
        // and Ailith's pulses and the Hiveborn keep coming until the players are out.
        await RaiseEscapeHands(runner, members, state);
        // The core's end, as the client data has it: the Hive portal's close_01 (BrequelStabiliser.ot's server script
        // on_state_bomb_defence_2 = PlayAnimation(close_01): the state alone plays nothing on the client), and
        // MiscAnimated BrequelEndExplosion (explosion_end.ao: the pulse and the wave) at the core.
        await SendWorldRecord(runner, state.StabiliserId, InstanceProtocol.AnimationUpdate(state.StabiliserId, 0, PortalCloseClip, 1f),
            "Hive Fortress portal close_01");
        await BreachHive.ShowArt(runner, (state.CoreX, state.CoreY), EndExplosionArt, 8.0, EndExplosionScale);
        // SoundEffects BreachBombSucceed: the defence won (the client's own sound for bomb_defence 2).
        await Broadcast(members, InstanceProtocol.PlaySoundEffect(0, BombSucceedSound), "0x01c9 BreachBombSucceed");
        state.NextPulseAt = now + EscapePulseSeconds;
        state.NextSpawnAt = now + 1.0;

        foreach (var m in members)
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: false);
        Console.WriteLine("[breach] Hive Fortress core destroyed; escape sequence started");
    }

    /// <summary>One pack of the current wave; false when no pack could be placed (the next tick tries again).
    /// <paramref name="escape"/>: a pack of the escape chase, which gives no rewards and no kill credit.</summary>
    async Task<bool> SpawnFortressWave(Player runner, FortressState state, BreachAtlas atlas, bool escape = false)
    {
        if (FortPacks.Count == 0) return false;
        int alive = state.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
        if (alive >= MaxAlive) return false;
        var rng = AreaRng(runner);
        var layout = runner.Layout;
        // A cell the core walks to, 25-60 cells out: a random point on a circle round the core mostly fell outside the
        // Fortress's corridors, and most packs of a wave never spawned (live 2026-11-30: 10 monsters in 57 s).
        var reach = _reach.GetValue(state, _ => layout.Walkable is { } w
            ? AreaPopulation.Reachable(layout.GridW, layout.GridH, w, (state.CoreX, state.CoreY)) : null);
        (int X, int Y)? found = null;
        // From one of the corridor entries round the core, when the layout gave them: at the entry, or along its corridor
        // towards the core until a player's wake zone (172 cells, a square) takes it. A pack born outside every wake zone is
        // asleep on the client and the server alike and stands where it rose (live 2026-11-30: the entries on the room's
        // axes are 170-200 cells out, so some packs never came).
        double now = AreaTime(runner);
        var players = Members(runner).Select(m => m.Walk.Position(now)).ToArray();
        bool Awake(int x, int y) => players.Any(p => Math.Max(Math.Abs(x - p.X), Math.Abs(y - p.Y)) <= WakeMargin);
        foreach (var entry in state.SpawnPoints.OrderBy(_ => rng.Next()))
        {
            for (double t = 0; t <= 0.9 && found is null; t += 0.05)
            {
                int x = (int)Math.Round(entry.X + (state.CoreX - entry.X) * t), y = (int)Math.Round(entry.Y + (state.CoreY - entry.Y) * t);
                if (x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1)
                    && (reach is null || reach[y * layout.GridW + x]) && (players.Length == 0 || Awake(x, y)))
                    found = (x, y);
            }
            if (found is not null) break;
        }
        for (int attempt = 0; attempt < 24 && found is null; attempt++)
        {
            double angle = rng.NextDouble() * Math.Tau, dist = 25 + rng.NextDouble() * 35;
            int x = (int)Math.Round(state.CoreX + Math.Cos(angle) * dist), y = (int)Math.Round(state.CoreY + Math.Sin(angle) * dist);
            if (x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1)
                && (reach is null || reach[y * layout.GridW + x])) found = (x, y);
        }
        if (found is not { } anchor) return false;
        var pack = FortPacks[rng.Next(FortPacks.Count)];
        var rarity = state.Wave >= state.TotalWaves - 1 && rng.Next(3) == 0 ? MonsterRarity.Rare : atlas.RollPackRarity(rng);
        byte level = AreaLevel(runner);
        bool enraged = state.EnrageActive;
        var extra = atlas.BuildMonsterMods(level, isBoss: false, enraged: enraged);
        bool Open(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1)
            && (reach is null || reach[y * layout.GridW + x]);
        var spawns = AreaPopulation.AtPacks([(pack, anchor.X, anchor.Y, rarity)], Open,
            v => Monsters.Find(v.ToString()) is { Supported: true }, rng.Next(), MapModsOf(runner)?.PackSizeFactor ?? 1.0);
        int made = 0;
        using (HoldMonstersRemaining(runner))
        {
            foreach (var spawn in spawns)
            {
                if (Monsters.Find(spawn.Variety.ToString()) is not { Supported: true } variety || variety.Id == WildBossId) continue;
                // The Hiveborn come for the defence at once (aggressive from their spawn), with minimap_icon baked into 0x02bb.
                var hunter = Hunter(variety);
                uint id = await SpawnMonster(runner, hunter, level, spawn.Rarity, spawn.X, spawn.Y,
                    alone: false, extraMods: extra, bulk: true, shape: o => BreachHive.WithMinimapIcon(hunter, o),
                    owned: escape ? (_, m) => m.NoRewards = true : null);
                if (id != 0)
                {
                    state.Monsters.Add(id);
                    if (escape) state.EscapeMonsterIds.TryAdd(id, 0);
                    else state.AllMonsterIds.TryAdd(id, 0);
                    state.WaveSpawned++; made++;
                    if (enraged) state.EnragedMonsterIds.Add(id);
                    if (runner.Area.Monsters.TryGetValue(id, out var mon)) mon.Aggro = true;
                }
            }
        }
        await SendRemainingMonsters(runner);
        return made > 0;
    }

    readonly ConditionalWeakTable<FortressState, bool[]?> _reach = new();

    /// <summary>A pack rises this far (square) from a player at most: inside the wake zone (SharedMonsters, 172) with room
    /// for the pack's spread.</summary>
    const int WakeMargin = 160;

    /// <summary>How far a wave's Hiveborn notice and keep chasing: across the whole Fortress. They come from the core room's
    /// edge entries ~170-200 cells out, past the usual aggro (60-110) and leash (2x) ranges, so they stood there and walked
    /// back home (live 2026-11-30). ESTIMATED.</summary>
    const int HunterAggroRange = 320;

    static readonly ConditionalWeakTable<MonsterCatalog.Variety, MonsterCatalog.Variety> Hunters = new();

    /// <summary>A wave monster: risen (no emerge), and hunting across the Fortress.</summary>
    internal static MonsterCatalog.Variety Hunter(MonsterCatalog.Variety variety) =>
        // Its red minimap dot from birth (BreachEncounter.Marked): some wave monsters showed none (live 2026-11-30).
        Hunters.GetValue(variety, v => BreachEncounter.Marked(v) with { AggroRange = HunterAggroRange, MinAgroRange = 0 });

    async Task ActivateFortressSkill(Player player, FortressState state, FortressSkill pad)
    {
        if (!pad.Ready) return;
        double now = AreaTime(player);
        var atlas = AtlasOf(player, state);
        pad.Ready = false;
        pad.CooldownUntil = now + 14.0;
        await SetObjectStates(player, pad.Id, SkillObjectType,
            ("activated", 1), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 0));

        var rng = AreaRng(player);
        int level = AreaLevel(player);
        var origin = (pad.X, pad.Y);
        await BreachHive.ShowAilithSkill(player, pad.SkillRow, (state.CoreX, state.CoreY), origin, (state.AilithX, state.AilithY), state.AilithId, state.Monsters);
        if (pad.SkillRow >= 0 && pad.SkillRow < AilithSkillVoices.Length)
            await EmitAilithVoiceAsync(Members(player), state.AilithNpcByPlayer,
                AilithSkillVoices[pad.SkillRow], $"fortress skill {pad.SkillRow}", state.AilithId);
        switch (pad.SkillRow)
        {
            case 4: // Heal Ailith
                state.HitsTaken = Math.Max(0, state.HitsTaken - BreachHive.AilithHealSegments);
                if (state.AilithId != 0)
                {
                    await SetMonsterStates(player, state.AilithId, ("number_of_hits", state.HitsTaken));
                    await CallMonsterFunction(player, state.AilithId, "HealAilith");
                }
                await SendFortressRulesetUpdate(Members(player), state);
                break;
            case 5: // Shield Ailith
                state.ShieldUntil = now + 10.0;
                if (state.AilithId != 0) await SetMonsterStates(player, state.AilithId, ("shielded", 1));
                await SendFortressRulesetUpdate(Members(player), state);
                break;
            case 8: // Wall Destruction (removed at wave 4, see Step)
                if (state.Wave >= 4) break;
                uint wallSource = state.AilithId != 0 ? state.AilithId : player.Id;
                foreach (var w in state.Walls.Where(w => !w.Destroyed))
                {
                    w.Destroyed = true;
                    await CallObjectFunction(player, w.Id, BlockerType, "ExplodeOut", FunctionArg.Objects(wallSource));
                    await SetObjectStates(player, w.Id, BlockerType, ("destroyed", 1), ("breakable_by_players", 0));
                    await SetObjectBlocked(player, w.Id, BlockerType, blocked: false);
                }
                break;
            case 9: // Enrage Hiveborn
                state.EnrageStartingWave ??= state.Wave + 1;
                break;
            case 0: // Bombard the Hiveborn: a meteor shower (Step drops the meteors)
                state.BombardUntil = now + BreachHive.BombardSeconds;
                state.NextMeteorAt = now;
                break;
            case 1: // Conjure a wall of the Dreamer's Flame: stands, burning, until the defence ends
                await BreachHive.RaiseFlameWall(player, state.FlameWalls, origin, (state.CoreX, state.CoreY));
                state.NextFlameWallTickAt = now;
                break;
            case 2: // Freeze and Hinder the Hiveborn: GSChayulaSkillFreezePulse, a real freeze as in the Hive
                await BreachHive.DamageMonstersNear(player, state.Monsters, state.PendingKills, (state.CoreX, state.CoreY), 65,
                    BreachHive.AilithSkillHit(BreachHive.FreezePulseEffect, level, atlas), rng, freezeSeconds: BreachHive.PulseFreezeSeconds);
                break;
            case 3: // Distract the Hiveborn with a Decoy (its daemon also casts the freeze pulse)
                state.DecoyX = pad.X;
                state.DecoyY = pad.Y;
                state.DecoyUntil = now + 10.0;
                await BreachHive.DamageMonstersNear(player, state.Monsters, state.PendingKills, origin, 30,
                    BreachHive.AilithSkillHit(BreachHive.FreezePulseEffect, level, atlas), rng, slowSeconds: 2.0);
                break;
            case 6: // Gain an Enhanced Flame: burns around the players while it lasts
                if (state.AuraUntilByPlayer.Count == 0)
                    state.NextAuraTickAt = now + 0.5;
                state.AuraUntilByPlayer[player.Id] = now + 12.0;
                break;
            case 7: // Summons Grasping Hands (its daemon's skill is the freeze pulse)
                await BreachHive.DamageMonstersNear(player, state.Monsters, state.PendingKills, origin, 55,
                    BreachHive.AilithSkillHit(BreachHive.FreezePulseEffect, level, atlas), rng, slowSeconds: 4.0);
                break;
        }
    }

    async Task OpenFortressChest(Player player, FortressState state, FortressChest chest)
    {
        if (chest.Opened) return;
        chest.Opened = true;
        chest.Id = await ShowChestOpened(player, chest.Id, chest.X, chest.Y, chest.Rotation, chest.Model);
        var atlas = AtlasOf(player, state);
        int dropLevel = AreaLevel(player);
        var placed = await PlaceBreachChestRewards(player, (chest.X, chest.Y), dropLevel, atlas, AreaRng(player),
            brokenSpawners: 0, isLarge: chest.Bonus, isFortress: true, holdWombgift: gift => TryHoldWombgift(player, state, gift));
        if (placed.Count > 0)
            await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds,
                viewer => PresentBreachChestRewards(viewer, placed));
    }

    public async Task<bool> OnActivateEncounterSkill(Player player, uint targetOrIndex)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } state || state.Phase != PhaseDefense) return false;
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        await state.Gate.WaitAsync();
        try
        {
            // Only the pad the client named, as in a Hive.
            var pad = state.Skills.FirstOrDefault(s => s.Id == targetOrIndex)
                ?? state.Skills.FirstOrDefault(s => s.Ready && (uint)s.SkillRow == targetOrIndex);
            if (pad is null) return false;
            if (!pad.Ready) return true;
            await ActivateFortressSkill(player, state, pad);
            Save(instance, state);
        }
        finally
        {
            pendingKills = BreachHive.DrainPendingKills(state.PendingKills);
            state.Gate.Release();
        }
        await BreachHive.FinishKills(player, pendingKills);
        return true;
    }

    /// <summary><c>GameEvents.LeagueContentBlockedAt</c>: the Fortress's interior takes no other league's content (an
    /// Eater or Exarch altar a kill there rolled stood among the Hive's walls).</summary>
    public bool BlocksContentAt(Player player, (int X, int Y) at) =>
        player.Instance is { } instance && Of(instance) is { WholeArea: false } state && InSubArea(state, at);

    /// <summary>The Fortress's monsters drop nothing where they die: their loot is kept and falls in one burst where the
    /// players stand once the Fortress ends (PoE Vault's Keepers guide: "Loot dropped by monsters in a Fortress will be
    /// collected by the game invisibly, and will drop back inside the Map in one giant loot explosion upon completion"; a
    /// failed one gives its monsters' loot too, GGG 3.27).</summary>
    public void OnDrops(DropRoll drop)
    {
        if (drop.Player.Instance is not { } instance || Of(instance) is not { } state) return;
        // Escape chase packs and their summons drop nothing, even if they die as PhaseEscaping finishes.
        bool isEscape = global::Game.MonsterOwnedBy(drop.Player, drop.Monster, id => state.EscapeMonsterIds.ContainsKey(id));
        if (isEscape)
        {
            drop.Cancel = true;
            drop.AddPlacing(drops => drops.Clear());
            return;
        }
        bool owned = global::Game.MonsterOwnedBy(drop.Player, drop.Monster,
            id => state.AllMonsterIds.ContainsKey(id) || (state.BossId != 0 && id == state.BossId));
        // Nothing drops inside the Fortress during the escape sequence; leave unrelated map monsters outside an embedded
        // Fortress untouched (e.g. party members or DoTs killing monsters on the map).
        if (state.Phase == PhaseEscaping)
        {
            if (owned || state.WholeArea || InSubArea(state, (drop.Monster.X, drop.Monster.Y)))
            {
                drop.Cancel = true;
                drop.AddPlacing(drops => drops.Clear());
            }
            return;
        }
        if (state.Phase is PhaseComplete or PhaseFailed && !state.PayoutPending) return;
        if (!owned) return;
        AtlasOf(drop.Player, state).ApplyAstrolabeReward(drop);
        drop.AddPlacing(drops =>
        {
            lock (state.HeldLoot)
            {
                if (_unloaded || state.LootReleased || (state.Phase is PhaseComplete or PhaseFailed && !state.PayoutPending)) return;
                state.HeldLoot.AddRange(drops);
                ItemDrops.Drop[] held = [.. state.HeldLoot];
                Item[] prior = [.. state.SavedLoot ?? []];
                if (!state.Checkpoint.Publish(0,
                    copy => copy.SavedLoot = [.. prior, .. ItemDrops.Stacked(held).Select(d => d.Item)], items: true)) return;
            }
            drops.Clear();
        });
    }

    /// <summary>Drops the loot the Fortress's monsters left, around where an eligible player stands.</summary>
    static async Task ReleaseHeldLoot(List<Player> members, FortressState state)
    {
        List<ItemDrops.Drop> held;
        List<Item>? saved;
        lock (state.HeldLoot)
        {
            if (!state.Checkpoint.Publish(0, copy => copy.SavedLoot = null, items: true)) return;
            state.LootReleased = true;
            held = [.. state.HeldLoot];
            state.HeldLoot.Clear();
            saved = state.SavedLoot;
            state.SavedLoot = null;
        }
        if (members.Count == 0 || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var player = members.FirstOrDefault(GameEvents.AllowsLoot) ?? members[0];
        var extras = new List<Item>();
        if (saved is { Count: > 0 })
        {
            var catalog = ItemsFor(player);
            foreach (var item in saved)
                if (catalog.ByHash(item.TypeHash) is { } type) held.Add(new ItemDrops.Drop(item, type));
                else extras.Add(item);
        }
        if (held.Count == 0 && extras.Count == 0) return;
        var at = player.Walk.Position(AreaTime(player));
        var stacked = ItemDrops.Stacked(held);
        foreach (var drop in stacked) await DropGroundItem(player, at, drop.Item, "Hive Fortress monster loot");
        foreach (var item in extras) await DropGroundItem(player, at, item, "Hive Fortress monster loot");
        Console.WriteLine($"[breach] Hive Fortress: {held.Count + extras.Count} held item(s) of its monsters dropped as {stacked.Count + extras.Count} stack(s) at ({at.X}, {at.Y})");
    }

    /// <summary>Raises the hands of every doorway but those of one way out: a random door of the core room, then the
    /// shortest way from it to the exit; the rest close.</summary>
    static async Task RaiseEscapeHands(Player runner, List<Player> members, FortressState state)
    {
        if (state.Hands.Count == 0) return;
        var open = EscapeRoute(runner.Layout, state, AreaRng(runner));
        foreach (var hand in state.Hands)
        {
            hand.Blocked = !open.Contains(hand);
            if (!hand.Blocked) continue;
            await SetObjectTransition(runner, hand.Id, hand.Type, 2);
            await SetObjectBlocked(runner, hand.Id, hand.Type, blocked: true);
            foreach (var m in members) m.SetObjectBlocker(hand.Id, hand.X, hand.Y, HandBlockSize, false,
                collisionRadius: null, blocks: null, phased: true);
        }
        Console.WriteLine($"[breach] Hive Fortress escape: {state.Hands.Count(h => h.Blocked)} of {state.Hands.Count} hand(s) raised, {open.Count} left open");
    }

    /// <summary>The escape's end (out, or failed): unblocks and removes raised hands so they no longer hold anyone in.</summary>
    static async Task LowerEscapeHands(Player runner, List<Player> members, FortressState state)
    {
        foreach (var hand in state.Hands.Where(h => h.Blocked))
        {
            hand.Blocked = false;
            await SetObjectBlocked(runner, hand.Id, hand.Type, blocked: false);
            await global::Game.SendToAreaMembers(members, member => SendWorldRemoval(member, hand.Id, null));
            foreach (var m in members) m.RemoveBlocker(hand.Id);
        }
    }

    /// <summary>A row of hands across the doorway at <paramref name="gate"/>: across the corridor's narrow side (the walkable
    /// span through the gate, measured both ways), one every <see cref="HandSpacing"/> cells.</summary>
    static List<(int X, int Y, float Rotation)> HandsAcross(AreaLayout layout, (int X, int Y) gate)
    {
        int Span(int dx, int dy, out int lo, out int hi)
        {
            lo = 0; hi = 0;
            while (lo < 30 && layout.WalkableFor(gate.X - dx * (lo + 1), gate.Y - dy * (lo + 1), 1)) lo++;
            while (hi < 30 && layout.WalkableFor(gate.X + dx * (hi + 1), gate.Y + dy * (hi + 1), 1)) hi++;
            return lo + hi + 1;
        }
        int sx = Span(1, 0, out int xl, out int xh), sy = Span(0, 1, out int yl, out int yh);
        // Across the narrower span: a corridor runs along the other.
        bool acrossX = sx <= sy;
        int lo = acrossX ? xl : yl, hi = acrossX ? xh : yh;
        float rotation = acrossX ? 0 : MathF.PI / 2;
        var hands = new List<(int, int, float)>();
        for (int o = -lo; o <= hi; o += HandSpacing)
            hands.Add(acrossX ? (gate.X + o, gate.Y, rotation) : (gate.X, gate.Y + o, rotation));
        if (hands.Count == 0) hands.Add((gate.X, gate.Y, rotation));
        return hands;
    }

    /// <summary>The hands left open: those of the doorways on the way from a random core-room door to the exit. Tries each
    /// core door (in a random order) with the others closed, opens every gate with any hand within <see cref="HandClearance"/>
    /// of the path, and verifies a walkable <see cref="WayOut"/> remains with all closed hands raised.</summary>
    public static HashSet<FortressHand> EscapeRoute(AreaLayout layout, FortressState state, Random rng)
    {
        var coreGates = state.Hands.Where(h => h.Core).Select(h => (h.GateX, h.GateY)).Distinct().OrderBy(_ => rng.Next()).ToList();
        List<(int X, int Y)?> tries = coreGates.Count > 0 ? [.. coreGates.Select(g => ((int, int)?)g)] : [null];
        foreach (var door in tries)
        {
            var closedCore = state.Hands.Where(h => h.Core && (h.GateX, h.GateY) != door).ToList();
            if (WayOut(layout, state, closedCore) is not { } path) continue;
            var openGates = new HashSet<(int X, int Y)>();
            if (door is { } d) openGates.Add(d);
            foreach (var h in state.Hands)
            {
                var gate = (h.GateX, h.GateY);
                if (openGates.Contains(gate)) continue;
                foreach (var c in path)
                {
                    int dx = c.X - h.X, dy = c.Y - h.Y;
                    if (dx * dx + dy * dy <= HandClearanceSq)
                    {
                        openGates.Add(gate);
                        break;
                    }
                }
            }
            var allClosed = state.Hands.Where(h => !openGates.Contains((h.GateX, h.GateY))).ToList();
            if (WayOut(layout, state, allClosed) is not null)
                return state.Hands.Where(h => openGates.Contains((h.GateX, h.GateY))).ToHashSet();
        }
        return [.. state.Hands];   // no way found: leave all open rather than trap the players
    }

    /// <summary>A walk from the core to the exit within the Fortress, around the given closed hands (BFS on the grid with
    /// pre-stamped closed-hand footprints for O(1) cell checks).</summary>
    public static List<(int X, int Y)>? WayOut(AreaLayout layout, FortressState state, List<FortressHand> closed)
    {
        int x0 = state.WholeArea ? 0 : Math.Max(0, state.SubX0), y0 = state.WholeArea ? 0 : Math.Max(0, state.SubY0);
        int x1 = state.WholeArea ? layout.GridW : Math.Min(layout.GridW, state.SubX1);
        int y1 = state.WholeArea ? layout.GridH : Math.Min(layout.GridH, state.SubY1);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0) return null;
        const int Unvisited = -1, BlockedCell = -2;
        var from = new int[w * h];
        Array.Fill(from, Unvisited);
        int r2 = HandBlockSize * HandBlockSize;
        foreach (var hand in closed)
        {
            int hx0 = Math.Max(x0, hand.X - HandBlockSize), hx1 = Math.Min(x1 - 1, hand.X + HandBlockSize);
            int hy0 = Math.Max(y0, hand.Y - HandBlockSize), hy1 = Math.Min(y1 - 1, hand.Y + HandBlockSize);
            for (int gy = hy0; gy <= hy1; gy++)
            {
                int dy = gy - hand.Y;
                int rowOffset = (gy - y0) * w;
                for (int gx = hx0; gx <= hx1; gx++)
                {
                    int dx = gx - hand.X;
                    if (dx * dx + dy * dy <= r2)
                        from[rowOffset + (gx - x0)] = BlockedCell;
                }
            }
        }
        (int X, int Y) start = layout.Near((state.CoreX, state.CoreY + 20));
        (int X, int Y) goal = (state.ExitX, state.ExitY);
        if (start.X < x0 || start.Y < y0 || start.X >= x1 || start.Y >= y1) return null;
        int s0 = (start.Y - y0) * w + start.X - x0;
        if (from[s0] == BlockedCell || !layout.WalkableFor(start.X, start.Y, 1)) return null;
        var queue = new Queue<(int X, int Y)>();
        from[s0] = s0;
        queue.Enqueue(start);
        (int X, int Y)? end = null;
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            if (Math.Abs(c.X - goal.X) <= 8 && Math.Abs(c.Y - goal.Y) <= 8) { end = c; break; }
            int ci = (c.Y - y0) * w + c.X - x0;
            foreach (var (dx, dy) in Steps)
            {
                int nx = c.X + dx, ny = c.Y + dy;
                if (nx < x0 || ny < y0 || nx >= x1 || ny >= y1) continue;
                int i = (ny - y0) * w + nx - x0;
                if (from[i] != Unvisited || !layout.WalkableFor(nx, ny, 1)) continue;
                from[i] = ci;
                queue.Enqueue((nx, ny));
            }
        }
        if (end is not { } e) return null;
        var path = new List<(int X, int Y)>();
        int at = (e.Y - y0) * w + e.X - x0;
        while (true)
        {
            path.Add((at % w + x0, at / w + y0));
            if (from[at] == at) break;
            at = from[at];
        }
        return path;
    }

    static readonly (int, int)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>The escape pulse's art over the whole Fortress: at the core, on every player inside, and at random walkable
    /// cells the core reaches inside the Fortress.</summary>
    async Task ShowEscapeBlasts(Player runner, List<Player> members, FortressState state, double now)
    {
        await BreachHive.ShowArt(runner, (state.CoreX, state.CoreY), EndExplosionArt, 4.0, EndExplosionScale * 1.5f);
        foreach (var m in members)
        {
            var at = m.Walk.Position(now);
            if (m.PlayerLife > 0 && InSubArea(state, at)) await BreachHive.ShowArt(runner, at, EndExplosionArt, 4.0, EndExplosionScale);
        }
        var layout = runner.Layout;
        var reach = _reach.GetValue(state, _ => layout.Walkable is { } w
            ? AreaPopulation.Reachable(layout.GridW, layout.GridH, w, (state.CoreX, state.CoreY)) : null);
        int x0 = state.WholeArea ? 0 : Math.Max(0, state.SubX0), y0 = state.WholeArea ? 0 : Math.Max(0, state.SubY0);
        int x1 = state.WholeArea ? layout.GridW : Math.Min(layout.GridW, state.SubX1), y1 = state.WholeArea ? layout.GridH : Math.Min(layout.GridH, state.SubY1);
        if (x1 <= x0 || y1 <= y0) return;
        var rng = AreaRng(runner);
        int shown = 0;
        for (int attempt = 0; attempt < EscapeBlastsPerPulse * 20 && shown < EscapeBlastsPerPulse; attempt++)
        {
            int x = rng.Next(x0, x1), y = rng.Next(y0, y1);
            if (!layout.WalkableFor(x, y, 1) || (reach is not null && !reach[y * layout.GridW + x])) continue;
            await BreachHive.ShowArt(runner, (x, y), EndExplosionArt, 4.0, EndExplosionScale);
            shown++;
        }
    }

    async Task PulseEscapers(List<Player> members, FortressState state, double now)
    {
        foreach (var target in members)
        {
            if (target.PlayerLife == 0 || target.Immune || InGracePeriod(target) || !InSubArea(state, target.Walk.Position(now))) continue;
            int amount = (int)Math.Max(1, target.PlayerMaxLife * EscapePulseLifeShare);
            if (!TrySyntheticEnemyHit(target, DamageType.Physical, amount, block: true, spell: true, suppress: false, out var hit)) continue;
            if (hit.Damage > 0)
                ApplyPlayerAilmentsLocked(target, DamagePacket.Of(DamageType.Physical, amount, amount), hit.Taken,
                    false, hit.Blocked, AreaTime(target), CharacterPlayerStats(target));
            await SendWorldRecord(target, target.Id, PlayerLifeUpdate(target), null);
            await SendPlayerEnergyShield(target);
            if (hit.Mana != hit.ManaBefore) await SendPlayerMana(target, "Hive Fortress escape pulse mana");
            if (target.PlayerLife > 0) await SendRage(target);
            Console.WriteLine($"[breach] Hive Fortress escape pulse: {amount} physical, {hit.Damage} taken, life {target.PlayerLife}");
            if (target.PlayerLife == 0) await PlayerDied(target, "death in the collapsing Hive Fortress");
        }
    }

    /// <summary>How long the last wave's stragglers may stay once its kills are made. ESTIMATED.</summary>
    const double StragglerSeconds = 20;

    static bool BossAlive(Player runner, FortressState state) =>
        state.BossId != 0 && runner.Area.Monsters.TryGetValue(state.BossId, out var boss) && !boss.Dead && boss.Life > 0;

    /// <summary>Vruun's life bar is up only while a player is inside the Fortress: it stayed on the screen out on the map.</summary>
    async Task SyncBossBar(Player runner, List<Player> members, FortressState state, double now)
    {
        if (state.BossId == 0) return;
        bool show = BossAlive(runner, state) && members.Any(m => InSubArea(state, m.Walk.Position(now)));
        if (show == state.BossBarShown) return;
        state.BossBarShown = show;
        await SetMonsterStates(runner, state.BossId, ("boss_life_bar", show ? 1 : 0));
    }

    public Task OnMonsterKilled(MonsterKill kill)
    {
        if (_unloaded || kill.Player.Instance is not { } instance || Of(instance) is not { } state
            || !state.AllMonsterIds.ContainsKey(kill.Monster.ObjectId)) return Task.CompletedTask;
        return CreditDeath(kill, instance, state, indirect: false);
    }

    internal async Task CreditDeath(MonsterKill kill, InstanceState instance, FortressState state, bool indirect)
    {
        var player = kill.Player;
        await state.Gate.WaitAsync();
        try
        {
            if (_unloaded || !_fortresses.TryGetValue(instance, out var current) || current != state
                || state.Phase is PhaseComplete or PhaseFailed || !state.AllMonsterIds.ContainsKey(kill.Monster.ObjectId)) return;
            var actor = ReferenceEquals(player.Instance, instance) && Current(player)
                ? player
                : instance.PlayersExcept(0).FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && Current(p));
            if (actor is null || !state.CreditedDeaths.Add(kill.Monster.ObjectId)) return;
            if (indirect) state.IndirectKills++;
            BreachHive.ScheduleCorpseRemoval(actor, kill.Monster.ObjectId);
            state.Kills++;
            if (state.Phase == PhaseDefense) state.WaveKills++;
            var atlas = AtlasOf(actor, state);
            int baseBlood = kill.Monster.Rarity switch { MonsterRarity.Unique => 50, MonsterRarity.Rare => 20, MonsterRarity.Magic => 7, _ => 3 };
            bool enraged = state.EnragedMonsterIds.Remove(kill.Monster.ObjectId);
            state.PendingHiveblood += atlas.ScaleHiveblood(actor, baseBlood, enragedBonus: enraged);
            var counts = (state.Kills, state.WaveKills, state.IndirectKills, state.PendingHiveblood);
            var credited = new HashSet<uint>(state.CreditedDeaths);
            var enragedIds = new HashSet<uint>(state.EnragedMonsterIds);
            state.Checkpoint.Publish(0, copy =>
            {
                (copy.Kills, copy.WaveKills, copy.IndirectKills, copy.PendingHiveblood) = counts;
                copy.CreditedDeaths = credited;
                copy.EnragedMonsterIds = enragedIds;
            });
        }
        finally { state.Gate.Release(); }
    }

    static async Task SendFortressRulesetUpdate(List<Player> members, FortressState state)
    {
        uint wireState = state.Phase switch
        {
            PhaseDefense => BreachRulesets.EstablishedActive,
            PhaseEscaping => BreachRulesets.EstablishedFortressEscape,
            PhaseComplete => BreachRulesets.EstablishedSucceeded,
            PhaseFailed => BreachRulesets.EstablishedFailed,
            _ => BreachRulesets.EstablishedInactive,
        };
        if (BreachRulesets.EstablishedState(wireState, state.CoreX, state.CoreY, isSkyFortress: true) is { } st)
            await Broadcast(members, st, $"0x02c9 EstablishedBrequelEncounterRules (Fortress) state={wireState}");
        if (BreachRulesets.EstablishedWave(state.Phase == PhaseDefense ? Math.Max(0, state.Wave - 1) : 0,
                state.Phase == PhaseDefense ? state.TotalWaves : 0) is { } wv)
            await Broadcast(members, wv, null);
        int remaining = Math.Max(0, state.MaxHits - state.HitsTaken);
        bool shielded = members.Count > 0 && state.ShieldUntil > AreaTime(members[0]);
        if (BreachRulesets.EstablishedHealth(remaining, state.MaxHits, shielded) is { } hp)
            await Broadcast(members, hp, null);
        if (BreachRulesets.EstablishedOverlay(state.Phase == PhaseDefense) is { } ov)
            await Broadcast(members, ov, null);
        if (state.Phase == PhaseDefense)
        {
            if (BreachRulesets.BarrierRadius(state.CoreX, state.CoreY,
                    FortressBarrierRadius, FortressBarrierRadius, 1f, 1f) is { } br)
                await Broadcast(members, br, null);
            if (BreachRulesets.BarrierActive(true) is { } ba)
                await Broadcast(members, ba, null);
        }
        else if (state.Phase == PhaseComplete)
        {
            if (BreachRulesets.BarrierRadius(state.CoreX, state.CoreY, FortressBarrierRadius, 0f, 1f, 0f) is { } br)
                await Broadcast(members, br, null);
            if (BreachRulesets.BarrierActive(false) is { } ba)
                await Broadcast(members, ba, null);
        }
        else if (state.Phase is PhaseEscaping or PhaseFailed)
        {
            if (BreachRulesets.BarrierActive(false) is { } ba)
                await Broadcast(members, ba, null);
        }
    }
}
