using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Map Delirium Mirror encounter (<c>Rulesets</c> row 102 <c>AfflictionEncounterRules</c> via S→C <c>0x1d</c> / <c>0x2c9</c>
/// and skip/end button C→S <c>0x260</c>). State belongs to <see cref="InstanceState"/> (per-<see cref="GameArea"/>),
/// safe across re-entry, party join, and module hot-reload.
/// </summary>
public sealed class DeliriumMirrorEncounter
{
    static readonly string[] DeliriumSplinterGainInputs = ["tier_delta", "depth"];

    static int ComputeDeliriumSplinterGain(int tierDelta, int depth)
    {
        int code = (int)Math.Clamp((long)tierDelta * (1 + depth / 35), 1, int.MaxValue);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.Of("wave18_delirium_splinter_gain_live", code, DeliriumSplinterGainInputs,
            [tierDelta, depth]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    public const string MirrorPath = "Metadata/MiscellaneousObjects/Affliction/AfflictionInitiator";
    const string StateKey = "Delirium.Mirror";
    const string VolatilesKey = StateKey + ".Volatiles";
    const int ActivationRadius = 12;
    // The mirror stands at least this far from the arrival: the closest mirror in the official recordings is 89
    // cells away (4 maps), and 80 sits just under it.
    const int MirrorMinDistance = 80;
    // Half-side of the window ReachableWindow floods: the farthest probe the far loop can make is
    // MirrorMinDistance + 15 (95), and AreaLayout.Near can move it up to one more ring (20) in either axis,
    // so no candidate sits more than 115 cells from the arrival in either axis; 120 leaves 5 cells of margin.
    const int ReachWindowRadius = 120;
    const float WaveStart = -1.8f;
    const float OutOfFogGraceSeconds = 5f;
    const int MaxActiveMonsters = 28;
    const int MaxPodActiveHeadroom = 24;
    const int MaxSpawnTotal = 160;
    const double SpawnIntervalSeconds = 2.5;
    const double FogDifficultyInterval = .25;
    readonly string FogDifficultySource = $"delirium-mirror-fog-{Guid.NewGuid():N}";
    readonly string AstrolabeRewardSource = $"delirium-astrolabe-reward-{Guid.NewGuid():N}";
    static readonly Dictionary<MonsterRarity, IReadOnlyDictionary<uint, int>[]> FogDifficulty =
        Enum.GetValues<MonsterRarity>().Distinct().ToDictionary(rarity => rarity, rarity => Enumerable.Range(0, 21).Select(band =>
    {
        double depth = band / 20d;
        return (IReadOnlyDictionary<uint, int>)new Dictionary<uint, int>
        {
            [Stat.MonsterIsInAfflictionFog] = 1,
            [Stat.IsInAfflictionFog] = 1,
            [Stat.MonsterRarityDamagePlusPctFinal] = (int)Math.Round(30 * depth),
            [Stat.DamageTakenPlusPctFinalFromAfflictionDepth] = -LessDamageTakenPct(rarity, depth),
        };
    }).ToArray());
    static int MaxRewardTiles => MirrorRewardPool.Length;

    static readonly string[] FallbackMirrorComponents = ["Positioned", "BaseEvents", "Functions", "Animated", "MinimapIcon", "StateMachine"];
    // AfflictionRewardTypes kinds the mirror offers. 20 (Labyrinth) is in. Out are the kinds whose items other content no
    // longer gives in 3.29: 7 (Abyss), 10 (Breach, 3.27), 15 (Fossils, 3.28), 19 (Talismans), 22 (Legion) and 24 (Catalysts).
    // SimulacrumRewards still pays them for saves that already rolled them: 10, 19 and 22 as currency.
    internal static readonly int[] MirrorRewardPool = [0, 1, 2, 3, 4, 5, 6, 8, 11, 13, 14, 17, 20, 23, 25];
    static readonly uint[] EndgameRewardStats =
    [
        Stat.MapEndgameAfflictionReward1, Stat.MapEndgameAfflictionReward2, Stat.MapEndgameAfflictionReward3,
        Stat.MapEndgameAfflictionReward4, Stat.MapEndgameAfflictionReward5, Stat.MapEndgameAfflictionReward6,
        Stat.MapEndgameAfflictionReward7, Stat.MapEndgameAfflictionReward8, Stat.MapEndgameAfflictionReward9,
    ];
    static readonly string[] DeliriumMonsterIds =
    [
        "AfflictionMinion1", "AfflictionMinion2", "AfflictionMinion3",
        "AfflictionMinion4", "AfflictionMinion5_", "AfflictionMinion6_",
    ];
    const string WildOmniphobia = SimulacrumRules.Omniphobia + "Wild";
    const string WildKosis = SimulacrumRules.Kosis + "Wild";
    static readonly string[] BossVarieties = [WildOmniphobia, WildKosis];

    readonly ConditionalWeakTable<InstanceState, MirrorState> _states = new();
    readonly JsonSerializerOptions _json = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
    IModuleContext _context = null!;
    readonly HashSet<string> _deliriousMercenaryVarieties = new(StringComparer.Ordinal);

    public enum MirrorStage { None = 0, Ready = 1, Active = 2, Ended = 3 }

    public sealed class MirrorState
    {
        public MirrorStage Stage { get; set; }
        public uint EntityId { get; set; }
        public int MirrorX { get; set; }
        public int MirrorY { get; set; }
        public byte Level { get; set; }
        public float OuterElapsed { get; set; }
        public float OutOfFogSeconds { get; set; }
        public int LastTimerSeconds { get; set; }
        public bool FogPaused { get; set; }
        public float PauseTimer { get; set; }
        public int DepthPercent { get; set; }
        public bool IsDeliriousMap { get; set; }
        /// <summary>The one kind of Touch this encounter's monsters carry (<see cref="DeliriumTouches"/>).</summary>
        public int? Touch { get; set; }
        /// <summary>Whether Vengeful Blast is among the modifiers of this encounter's monsters.</summary>
        public bool? Blasts { get; set; }
        /// <summary>Whether Vengeful Grip is among them.</summary>
        public bool? Grips { get; set; }
        /// <summary>Whether Vengeful Bones is among them.</summary>
        public bool? Bones { get; set; }
        /// <summary>Whether Vengeful Stalker is among them.</summary>
        public bool? Stalkers { get; set; }
        /// <summary>Whether Spatial Distortion is among them.</summary>
        public bool? Distortions { get; set; }
        /// <summary>Whether Banishing Flame is among them.</summary>
        public bool? Flames { get; set; }
        /// <summary>Whether Crushing Terror is among them.</summary>
        public bool? Terrors { get; set; }
        /// <summary>Whether Cascading Storm is among them.</summary>
        public bool? Storms { get; set; }
        /// <summary>Whether Vengeful Chase is among them.</summary>
        public bool? Chases { get; set; }
        /// <summary>Whether Vengeful Skyfire is among them.</summary>
        public bool? Skyfires { get; set; }
        /// <summary>Whether Vengeful Soul is among them.</summary>
        public bool? Souls { get; set; }
        public bool DoubleDistanceScaling { get; set; }
        public int Kills { get; set; }
        public int KillPoints { get; set; }
        public int Splinters { get; set; }
        public int SplinterRemainder { get; set; }
        public int Spawned { get; set; }
        public int PodSpawned { get; set; }
        public double NextSpawnAt { get; set; }
        public double LastTickAt { get; set; }
        public int[] Rewards { get; set; } = [];
        public int[] RewardPoints { get; set; } = [];
        public int[] RewardCounts { get; set; } = [];
        public int InitialRewards { get; set; }
        public bool MapCompletionRewardHandled { get; set; }
        public int MapCompletionRewardTypes { get; set; }
        public HashSet<uint> Monsters { get; set; } = [];
        public HashSet<string> SpawnedBosses { get; set; } = [];
        public HashSet<string> RolledBosses { get; set; } = [];
        public int MapTier { get; set; }
        public Dictionary<uint, string> Bosses { get; set; } = [];
        public HashSet<uint> RewardedBosses { get; set; } = [];
        public HashSet<string> RewardedBossVarieties { get; set; } = [];
        public string Why { get; set; } = "";

        [System.Text.Json.Serialization.JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);
        [System.Text.Json.Serialization.JsonIgnore] public object? ShownArea;
        [System.Text.Json.Serialization.JsonIgnore] public byte[]? LastTiles;
        [System.Text.Json.Serialization.JsonIgnore] public bool TilesDirty;
        [System.Text.Json.Serialization.JsonIgnore] public bool SuppressRewardTypes;
        [System.Text.Json.Serialization.JsonIgnore] public bool Spawning;
        internal int DirtyVersion;
        internal int FlushedVersion;
        internal bool Retired;

        // Mark dirty under lock(state) without cloning 9 collections per kill; Flush materializes once per flush.
        internal void Checkpoint()
        {
            if (Retired) return;
            DirtyVersion++;
        }

        internal MirrorState DetachSnapshot()
        {
            var copy = (MirrorState)MemberwiseClone();
            copy.Rewards = [.. Rewards];
            copy.RewardPoints = [.. RewardPoints];
            copy.RewardCounts = [.. RewardCounts];
            copy.Monsters = [.. Monsters];
            copy.SpawnedBosses = [.. SpawnedBosses];
            copy.RolledBosses = [.. RolledBosses];
            copy.Bosses = new(Bosses);
            copy.RewardedBosses = [.. RewardedBosses];
            copy.RewardedBossVarieties = [.. RewardedBossVarieties];
            return copy;
        }
        internal int[] PreviousRewards = [];
        internal readonly List<EntityId> FogCandidates = [];
        internal readonly List<uint> Retire = [];
        [System.Text.Json.Serialization.JsonIgnore] internal GameArea? FogArea;
        [System.Text.Json.Serialization.JsonIgnore] internal readonly Dictionary<SpawnedMonster, (int Band, int Pass)> FogMonsters = [];
        internal int FogPass;
        [System.Text.Json.Serialization.JsonIgnore] internal double NextFogDifficultyAt;

        public void EnsureRewardArrays()
        {
            if (RewardPoints.Length != Rewards.Length) RewardPoints = new int[Rewards.Length];
            if (RewardCounts.Length != Rewards.Length) RewardCounts = new int[Rewards.Length];
        }

        [System.Text.Json.Serialization.JsonIgnore] public AfflictionRuleset.FogRegion[]? Regions { get; set; }

        [System.Text.Json.Serialization.JsonIgnore] public MirrorFogWave Wave { get; set; }

        [System.Text.Json.Serialization.JsonIgnore] public DeliriumVolatiles.VolatileState Volatiles { get; internal set; } = new();

        public bool IsCellInFog(int x, int y)
        {
            if (Stage != MirrorStage.Active) return false;
            if (IsDeliriousMap) return true;
            float dx = x - MirrorX, dy = y - MirrorY;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            float outer = Wave.OuterRadius(OuterElapsed), inner = Wave.InnerRadius(OuterElapsed);
            return outer > inner && dist <= outer && dist >= inner;
        }

        static readonly string[] FogDepthInputs = ["dist", "dist_scale", "outer_elapsed"];

        public int DepthAt(int x, int y)
        {
            if (Stage != MirrorStage.Active) return 0;
            if (IsDeliriousMap) return DepthPercent;
            float dx = x - MirrorX, dy = y - MirrorY;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            float distScale = DoubleDistanceScaling ? 2f : 1f;
            int code = Math.Clamp((int)MathF.Round(dist * distScale / 3.2f) + (int)(OuterElapsed * 0.5f), 5, 100);
            return !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.OfDouble("delirium_fog_depth_pct", code, FogDepthInputs, [dist, distScale, OuterElapsed]), 5, 100);
        }

        public int GoalForTile(int index)
        {
            int completed = index < RewardCounts.Length ? RewardCounts[index] : 0;
            // Explicit server policy calibrated to a retail-like full-map pace: 2.5x the former 18 + 8n curve, so a
            // 600-kill full map pays about 20 rewards instead of 60 and fewer bars unlock.
            return Math.Max(30, 45 + completed * 20);
        }

        public void RecordKill(MonsterRarity rarity, int progressBonusPct, int counterBonusPct = 0) =>
            RecordKill(rarity, progressBonusPct, counterBonusPct, DepthPercent);

        public void RecordKill(MonsterRarity rarity, int progressBonusPct, int counterBonusPct, (int X, int Y) at)
        {
            double dx = (long)at.X - MirrorX, dy = (long)at.Y - MirrorY;
            double distScale = DoubleDistanceScaling ? 2.0 : 1.0;
            int depth = IsDeliriousMap ? DepthPercent : (int)Math.Clamp(Math.Round(Math.Sqrt(dx * dx + dy * dy) * distScale / 3.2), 5, 100);
            RecordKill(rarity, progressBonusPct, counterBonusPct, depth);
        }

        void RecordKill(MonsterRarity rarity, int progressBonusPct, int counterBonusPct, int depth)
        {
            if (Stage != MirrorStage.Active) return;
            int basePoints = rarity switch
            {
                MonsterRarity.Unique => 14,
                MonsterRarity.Rare => 4,
                MonsterRarity.Magic => 2,
                _ => 1,
            };
            int depthBonus = 100 + depth / 2 + Math.Max(0, progressBonusPct);
            int points = (int)Math.Clamp(basePoints * (long)depthBonus * Math.Max(0L, 100L + counterBonusPct) / 10000, 1, int.MaxValue / 100);
            Kills++;
            KillPoints += points;
            if (SuppressRewardTypes) return;
            EnsureRewardArrays();
            int prevTotal = RewardCounts.Sum();
            for (int i = 0; i < Rewards.Length; i++)
            {
                int total = RewardPoints[i] + points;
                int goal = GoalForTile(i);
                while (total >= goal)
                {
                    total -= goal;
                    RewardCounts[i]++;
                    goal = GoalForTile(i);
                }
                RewardPoints[i] = total;
            }
            int nextTotal = RewardCounts.Sum();
            int earned = nextTotal > prevTotal ? ComputeDeliriumSplinterGain(nextTotal - prevTotal, depth)
                : rarity == MonsterRarity.Unique ? 3 : rarity == MonsterRarity.Rare ? 1 : 0;
            Splinters = (int)Math.Min(int.MaxValue, (long)Splinters + earned);

            // Unlock an additional reward tile every 2 tiers of the first reward bar (3, 5, 7, 9, ...), matching retail PoE.
            int baseTiles = Math.Clamp(InitialRewards > 0 ? InitialRewards : 1, 1, MaxRewardTiles);
            int firstCount = RewardCounts.Length > 0 ? RewardCounts[0] : 0;
            int tierUnlocks = !IsDeliriousMap && firstCount >= 3 ? (firstCount - 1) / 2 : 0;
            UnlockRewardTiles(baseTiles + tierUnlocks + MapCompletionRewardTypes, initialCount: 1);
            TilesDirty = true;
        }

        public void UnlockRewardTiles(int desiredTiles, int initialCount = 0)
        {
            if (SuppressRewardTypes) return;
            desiredTiles = Math.Min(MaxRewardTiles, desiredTiles);
            if (desiredTiles > Rewards.Length)
            {
                var list = Rewards.ToList();
                var pts = RewardPoints.ToList();
                var cnts = RewardCounts.ToList();
                int seed = HashCode.Combine(MirrorX, MirrorY, Kills, RewardCounts.Sum());
                while (list.Count < desiredTiles)
                {
                    int pick = MirrorRewardPool[(int)((uint)(seed = unchecked(seed * 31 + 17)) % (uint)MirrorRewardPool.Length)];
                    if (list.Contains(pick)) pick = MirrorRewardPool.First(p => !list.Contains(p));
                    list.Add(pick);
                    pts.Add(0);
                    cnts.Add(initialCount);
                }
                Rewards = [.. list];
                RewardPoints = [.. pts];
                RewardCounts = [.. cnts];
                TilesDirty = true;
            }
        }
    }

    public void Attach(IModuleContext context)
    {
        _context = context;
        GameEvents.BeforeSaveFlush.Add(context.Manifest.Id, () =>
        {
            foreach (var (instance, state) in _states) Flush(instance, state);
        });
        GameEvents.PlayerLeaving.Add(context.Manifest.Id, (player, _) =>
        {
            if (player.Instance is { } instance && _states.TryGetValue(instance, out var state)) Flush(instance, state);
            return Task.CompletedTask;
        });
        _deliriousMercenaryVarieties.Clear();
        if (!ClientTables.Has("MonsterDeathAchievements") || !ClientTables.Has("MonsterVarieties")) return;
        var varieties = ClientTables.Table("MonsterVarieties");
        foreach (var achievement in ClientTables.Table("MonsterDeathAchievements"))
        {
            if (achievement.Text("Id") != "KillAnyMercenaryWhileDelirious") continue;
            foreach (int row in achievement.Ints("MonsterVarietiesKeys"))
                if (varieties.Row(row)?.Text("Id") is { Length: > 0 } id)
                    _deliriousMercenaryVarieties.Add(id);
            break;
        }
    }

    readonly ConditionalWeakTable<SpawnedMonster, object> _spawnedByMirror = new();
    static readonly object MirrorSpawn = new();

    volatile bool unloaded;

    public void Clear()
    {
        unloaded = true;
        foreach (var (instance, state) in _states)
        {
            MirrorState? snapshot;
            DeliriumVolatiles.VolatileState? volatiles = null;
            lock (state)
            {
                // The area keeps the actors across a module reload. Save their triggers and timers
                // once on unload, outside the per-kill snapshot, including on permanent fog maps.
                if (state.Stage == MirrorStage.Active)
                {
                    state.Checkpoint();
                    volatiles = DeliriumVolatiles.Snapshot(state.Volatiles);
                }
                snapshot = state.DirtyVersion != state.FlushedVersion ? state.DetachSnapshot() : null;
                state.FlushedVersion = state.DirtyVersion;
                state.Retired = true;
                if (state.FogArea is { } area)
                {
                    if (area.Owned) ClearFogDifficulty(state);
                    else area.Defer(_ => { lock (state) ClearFogDifficulty(state); });
                }
            }
            if (volatiles is not null) instance.ContentState[VolatilesKey] = JsonSerializer.Serialize(volatiles, _json);
            if (snapshot is not null) instance.ContentState[StateKey] = JsonSerializer.Serialize(snapshot, _json);
        }
        _states.Clear();
        _spawnedByMirror.Clear();
    }

    public static bool IsDeliriousMapStats(IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.MapEndgameFogDepth) > 0) return true;
        for (int i = 0; i < EndgameRewardStats.Length; i++)
            if (stats.GetValueOrDefault(EndgameRewardStats[i]) > 0) return true;
        return false;
    }

    internal static bool SuppressMirrorRewardTypes(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmareHardMode) > 0 && !IsDeliriousMapStats(stats);

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request)
    {
        if (AfflictionRuleset.EncounterRow is null || AfflictionRuleset.TerrainPlugin is not { } plugin
            || request.AreaStats is not { } stats
            || MapDevices.IsUniqueMapArea(request.Area) || request.Map?.Mods.MapRarity == ItemRarity.Unique
            || AreaTransitionCatalog.IdOf(request.Area) is not { } id || SimulacrumRules.IsArena(id)
            || WaypointCatalog.Areas.IsTown(request.Area) || HideoutCatalog.ByArea(request.Area) is not null
            || LabyrinthTrials.InLabyrinth(id)) return null;

        int S(uint stat) => stats.GetValueOrDefault(stat);
        if (!MapDevices.IsMapArea(request.Area))
        {
            // Campaign: the client's WorldAreaLeagueChances give acts 1-4 none and the rest about 8-10%; no mirror for a
            // character of level 72+ in an area below 65 (poewiki Delirium).
            if (!global::Game.AllowsRandomLeagueEncounters(request.Area, id, request.Map)
                || ServerLevels.AreaLevel(id) < 65 && InGame.Keys.FirstOrDefault(p => !p.Closed
                    && string.Equals(CharacterName(p), request.Character, StringComparison.OrdinalIgnoreCase)) is { Pools.Level: >= 72 })
                return null;
        }
        else if (!DeliriumScarabs.Eligible(request.Area, stats) || S(Stat.MapAreaUnderlevelled) > 0) return null;
        if (!IsDeliriousMapStats(stats) && S(Stat.MapAfflictionLeague) <= 0 && S(Stat.MapSpawnAfflictionMirror) <= 0)
        {
            if (S(Stat.MapDisableDeliriumFromChance) > 0) return null;
            var rng = new Random(AreaPopulation.PopulationSeed(request.Area, request.Seed) ^ 0x44656c69);
            if (LeagueChances.Current.Count(id, LeagueChances.Delirium, rng, alternate: request.HardMode,
                increased: S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 ? -100 : S(Stat.MapLeagueBaseChancePlusPctFinal),
                added: AdditionalLeagueChance(id, LeagueChances.Delirium, stats, S(Stat.MapAfflictionEncounterAdditionalChancePct)),
                encounterIncrease: S(Stat.MapAfflictionEncounterChancePlusPct)) <= 0) return null;
        }
        return [(plugin, [0])];
    }

    public static bool IsEligibleMap(Player player) => player.Layout.Walkable is not null
        && AfflictionRuleset.TerrainPlugin is { } plugin && player.Instance?.HasTerrainPlugin(plugin) == true;

    public static bool IsDeliriousMap(Player player) => IsEligibleMap(player)
        && IsDeliriousMapStats(player.Instance!.AreaStats(() => AreaLeagueStats(player)));

    public MirrorState For(Player player) => _states.GetValue(player.Instance, instance =>
    {
        var state = instance.ContentState.TryGetValue(StateKey, out var text)
            ? JsonSerializer.Deserialize<MirrorState>(text, _json) ?? new() : new MirrorState();
        if (state.Stage == MirrorStage.Active && instance.ContentState.TryGetValue(VolatilesKey, out var pods))
            state.Volatiles = JsonSerializer.Deserialize<DeliriumVolatiles.VolatileState>(pods, _json) ?? new();
        // Older in-memory snapshots used transient world ids for the award guard.
        foreach (uint id in state.RewardedBosses)
            if (state.Bosses.TryGetValue(id, out var variety)) state.RewardedBossVarieties.Add(variety);
        if (state.Level == 0)
            state.Level = (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        if (state.MapTier == 0 && MapRunOf(player) is { } tierRun) state.MapTier = tierRun.Area.Tier;
        var stats = instance.AreaStats(() => AreaLeagueStats(player));
        // Previous map snapshots recorded the Simulacrum variety and used only guaranteed slots on scarab maps.
        foreach (string old in new[] { SimulacrumRules.Omniphobia, SimulacrumRules.Kosis })
        {
            if (state.RolledBosses.Remove(old)) state.RolledBosses.Add(old + "Wild");
            if (!state.SpawnedBosses.Remove(old)) continue;
            string key = (stats.GetValueOrDefault(Stat.MapAfflictionContainsBosses) > 0 ? "scarab:" : "") + old + "Wild";
            state.SpawnedBosses.Add(key);
            if (state.RewardedBossVarieties.Remove(old)) state.RewardedBossVarieties.Add(key);
            foreach (uint id in state.Bosses.Keys.ToArray())
                if (state.Bosses[id] == old) state.Bosses[id] = key;
        }
        state.DoubleDistanceScaling = stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0;
        state.SuppressRewardTypes = !state.IsDeliriousMap && SuppressMirrorRewardTypes(stats);
        if (state.SuppressRewardTypes)
        {
            state.OutOfFogSeconds = 0f;
            state.Rewards = [];
            state.EnsureRewardArrays();
            state.InitialRewards = state.MapCompletionRewardTypes = 0;
            state.TilesDirty = true;
        }
        if (stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmareHardMode) > 0)
        {
            state.Splinters = 0;
            state.SplinterRemainder = 0;
        }
        state.Wave = MirrorFogWave.For(state.Level, stats);
        if (state.IsDeliriousMap || IsDeliriousMapStats(stats))
            state.Wave = state.Wave with { NeverDissipates = true };
        return state;
    });

    public MirrorState? Existing(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (_states.TryGetValue(instance, out var state))
        {
            lock (state) return state.Stage != MirrorStage.None ? state : null;
        }
        return instance.ContentState.ContainsKey(StateKey) ? For(player) : null;
    }

    static bool IsActive(MirrorState state) { lock (state) return state.Stage == MirrorStage.Active; }

    // Must be called while holding lock (state).
    void SaveLocked(Player player, MirrorState state) => SaveLocked(player.Instance, state);

    void SaveLocked(InstanceState instance, MirrorState state)
    {
        if (unloaded || state.Retired) return;
        state.DirtyVersion++;
        instance.ContentState[StateKey] = JsonSerializer.Serialize(state, _json);
        state.FlushedVersion = state.DirtyVersion;
    }

    void Flush(InstanceState instance, MirrorState state)
    {
        MirrorState? snapshot;
        int version;
        lock (state)
        {
            if (unloaded || state.Retired || state.DirtyVersion == state.FlushedVersion) return;
            version = state.DirtyVersion;
            snapshot = state.DetachSnapshot();
        }
        string text = JsonSerializer.Serialize(snapshot, _json);
        lock (state)
        {
            if (unloaded || state.Retired || state.DirtyVersion != version || state.FlushedVersion >= version) return;
            instance.ContentState[StateKey] = text;
            state.FlushedVersion = version;
        }
    }

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static IEnumerable<Player> Clients(Player player) =>
        InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance) && Current(c));

    // ---- ruleset & entry ---------------------------------------------------------------------------------------------

    public IEnumerable<(string Log, byte[] Message)> BeforeEnterMessages(Player player)
    {
        if (!IsEligibleMap(player)) return [];
        var state = For(player);
        lock (state)
        {
            if (state.Stage == MirrorStage.None)
            {
                var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
                var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ 0x4166666c);
                if (IsDeliriousMapStats(stats))
                {
                    var rewards = new List<int>(EndgameRewardStats.Length);
                    for (int i = 0; i < EndgameRewardStats.Length; i++)
                    {
                        int val = stats.GetValueOrDefault(EndgameRewardStats[i]);
                        if (val > 0 && val - 1 <= byte.MaxValue)
                            rewards.Add(val - 1);
                    }
                    int depthPercent = Math.Clamp(stats.GetValueOrDefault(Stat.MapEndgameFogDepth), 20, 100);
                    if (rewards.Count == 0)
                    {
                        int fallbackCount = Math.Clamp(depthPercent / 20, 1, 5);
                        while (rewards.Count < fallbackCount)
                        {
                            int pick = MirrorRewardPool[rng.Next(MirrorRewardPool.Length)];
                            if (!rewards.Contains(pick)) rewards.Add(pick);
                        }
                    }
                    state.IsDeliriousMap = true;
                    state.Stage = MirrorStage.Active;
                    state.MapCompletionRewardHandled = global::Game.CurrentMapBossesKilled(player, checkCurrentMonsters: true);
                    state.OuterElapsed = 100f;
                    state.OutOfFogSeconds = 0f;
                    state.FogPaused = false;
                    state.PauseTimer = 0f;
                    state.LastTimerSeconds = 0;
                    state.DepthPercent = depthPercent;
                    state.MirrorX = player.Layout.SpawnX;
                    state.MirrorY = player.Layout.SpawnY;
                    state.EntityId = 0;
                    state.InitialRewards = rewards.Count;
                    state.Rewards = [.. rewards];
                    state.EnsureRewardArrays();
                    state.Wave = state.Wave with { NeverDissipates = true };
                    state.LastTickAt = AreaTime(player);
                    state.NextSpawnAt = state.LastTickAt + SpawnIntervalSeconds;
                    state.Why = $"delirious map ({depthPercent}%)";
                }
                else
                {
                    // A Mirage (recreated area) puts its Delirium Mirror beside the entrance, not 80+ cells out.
                    var spot = stats.GetValueOrDefault(Stat.MapIsDjinnRecreatedArea) > 0
                        ? PickMirrorSpotNearArrival(player, rng)
                        : PickMirrorSpot(player.Layout, rng);
                    int extra = stats.GetValueOrDefault(Stat.MapAfflictionEncounterRewardTypesPlus);
                    if (rng.Next(100) < stats.GetValueOrDefault(Stat.MapDeliriumAdditionalRewardTypeChancePct))
                        extra += 1;
                    if (rng.Next(100) < stats.GetValueOrDefault(Stat.MapDelirium3AdditionalRewardTypesChancePct))
                        extra += 3;
                    int count = state.SuppressRewardTypes ? 0 : Math.Clamp(1 + Math.Max(0, extra), 1, MaxRewardTiles);
                    var rewards = new List<int>(count);
                    while (rewards.Count < count)
                    {
                        int reward = MirrorRewardPool[rng.Next(MirrorRewardPool.Length)];
                        if (!rewards.Contains(reward)) rewards.Add(reward);
                    }
                    state.Stage = MirrorStage.Ready;
                    state.OuterElapsed = WaveStart;
                    state.MirrorX = spot.X;
                    state.MirrorY = spot.Y;
                    state.InitialRewards = count;
                    state.Rewards = [.. rewards];
                    state.EnsureRewardArrays();
                    state.Why = stats.GetValueOrDefault(Stat.MapAfflictionLeague) > 0 ? "forced by map_affliction_league" : "league roll Delirium";
                    Console.WriteLine($"[delirium] mirror area={player.Layout.Id} at ({spot.X}, {spot.Y}): {state.Why}");
                }
            }
            if (!ReferenceEquals(state.ShownArea, player.Area))
            {
                if (!state.IsDeliriousMap)
                {
                    var objects = player.Instance.World.SceneObjects;
                    if (!objects.TryGetValue(StateKey, out var entity))
                        objects[StateKey] = entity = (player.TakeObjectId(), MirrorPath,
                            new QuestObject(state.MirrorX, state.MirrorY, MirrorComponents()) { Awake = true, StateMachine = MirrorStates(false) });
                    state.EntityId = entity.Id;
                }
                else
                {
                    state.EntityId = 0;
                }
                state.Regions = null;
                state.ShownArea = player.Area;
            }
            SaveLocked(player, state);
            if (state.IsDeliriousMap) return [];
            return BuildSnapshotLocked(player, state) is { } snapshot
                ? [($"0x02c9 ruleset AfflictionEncounterRules mode 0 ({state.Stage} on entry)", snapshot)] : [];
        }
    }

    public async Task OnPlayerEntered(Player player)
    {
        if (!IsEligibleMap(player) || Existing(player) is not { } state) return;
        await state.Gate.WaitAsync();
        try
        {
            MirrorStage stage;
            int timerSeconds;
            bool fogPaused;
            float pauseTimer;
            bool isDelirious;
            byte[]? tilesPacket = null;
            lock (state)
            {
                stage = state.Stage;
                timerSeconds = state.SuppressRewardTypes ? 0 : state.LastTimerSeconds;
                fogPaused = state.FogPaused;
                pauseTimer = state.PauseTimer;
                isDelirious = state.IsDeliriousMap;
                if (stage == MirrorStage.Active)
                    tilesPacket = BuildRewardTilesPacketLocked(state);
            }
            if (stage == MirrorStage.Active)
            {
                if (AfflictionRuleset.FogEnvironmentRow is { } fogRow)
                {
                    AreaEnvironments.EnsureState(player, "delirium", (fogRow, 2f));
                    await AreaEnvironments.Sync(player, "0x00df restore Delirium fog on entry");
                }
                await WorldOf(player).RefreshStats();
                if (tilesPacket is not null)
                    await PlayerOf(player).Send(tilesPacket, isDelirious
                        ? "0x02c9 ruleset AfflictionEndGameRules mode 1 (reward tiles on entry)"
                        : "0x02c9 ruleset AfflictionEncounterRules mode 1 (reward tiles on entry)");
                if (!isDelirious && fogPaused && AfflictionRuleset.EncounterPause(pauseTimer, true) is { } pausePacket)
                    await PlayerOf(player).Send(pausePacket, "0x02c9 Delirium fog paused on entry");
                if (!isDelirious && timerSeconds > 0)
                    await PlayerOf(player).Send(InstanceTimers.MissionTimer(InstanceTimers.MissionTimerType.Affliction, (uint)timerSeconds),
                        $"0x0163 Delirium fog timer {timerSeconds}s");
            }
        }
        finally { state.Gate.Release(); }
    }

    // ---- presentation ------------------------------------------------------------------------------------------------

    // Reused per thread by ReachableWindow: the window's walkable cells, the flood's seen set, and the flood
    // queue (window-local indices). Each holds at most (2 * ReachWindowRadius + 1)^2 = 58,081 entries and is
    // allocated once per thread, so a PickMirrorSpot call allocates ~0 after the first call on that thread.
    [ThreadStatic] static bool[]? t_reachWalkable;
    [ThreadStatic] static bool[]? t_reachSeen;
    [ThreadStatic] static int[]? t_reachQueue;

    /// <summary>Mirror 14..29 cells from the arrival cell (the transfer's <c>ArriveAt</c>, else the layout spawn),
    /// on floor reachable from the arrival (a window flooded from it); falls back to the arrival itself.</summary>
    static (int X, int Y) PickMirrorSpotNearArrival(Player player, Random rng)
    {
        var layout = player.Layout;
        var origin = layout.Near(player.ArriveAt ?? (layout.SpawnX, layout.SpawnY));
        var reach = ReachableWindow(layout, origin);
        bool Usable((int X, int Y) cell) => layout.WalkableFor(cell.X, cell.Y, 1) && (reach is not { } r
            || (uint)(cell.X - r.X0) < (uint)r.W && (uint)(cell.Y - r.Y0) < (uint)r.H
            && r.Seen[(cell.Y - r.Y0) * r.W + (cell.X - r.X0)]);
        double baseAngle = rng.NextDouble() * Math.PI * 2;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            double a = baseAngle + attempt * (Math.PI / 6);
            int dist = 14 + (attempt % 4) * 5;
            var candidate = layout.Near((origin.X + (int)Math.Round(Math.Cos(a) * dist),
                origin.Y + (int)Math.Round(Math.Sin(a) * dist)));
            if (Usable(candidate)) return candidate;
        }
        return origin;
    }

    static (int X, int Y) PickMirrorSpot(AreaLayout layout, Random rng)
    {
        // Near alone cannot promise a usable cell: it returns the probe unchanged when no floor is within rings
        // 6..20, and a probe 80+ cells out can sit off the grid or in a wall. A candidate counts only when it is
        // in the window, on floor, and in the arrival's reachability table: one flood from the arrival over the
        // window, with the same walk test (the layout's Walkable, or everything when there is no walk map) and
        // the same 8 neighbours as AreaPopulation.Reachable, so a diagonal squeeze counts the same way there.
        // A point whose only route leaves the window counts as unreachable (safe side: the mirror then falls
        // back to a nearer usable cell instead of standing where the player cannot walk).
        var reach = ReachableWindow(layout);
        bool Reachable((int X, int Y) cell) => reach is { } r
            && (uint)(cell.X - r.X0) < (uint)r.W && (uint)(cell.Y - r.Y0) < (uint)r.H
            && r.Seen[(cell.Y - r.Y0) * r.W + (cell.X - r.X0)];
        double baseAngle = rng.NextDouble() * Math.PI * 2;
        (int X, int Y) best = default;
        long bestDistSq = -1;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            double a = baseAngle + attempt * (Math.PI / 6);
            int dist = MirrorMinDistance + (attempt % 4) * 5;
            var candidate = layout.Near((layout.SpawnX + (int)Math.Round(Math.Cos(a) * dist),
                layout.SpawnY + (int)Math.Round(Math.Sin(a) * dist)));
            if (!Reachable(candidate)) continue;
            long dx = candidate.X - layout.SpawnX, dy = candidate.Y - layout.SpawnY;
            long distSq = dx * dx + dy * dy;
            if (distSq >= (long)MirrorMinDistance * MirrorMinDistance) return candidate;
            if (distSq > bestDistSq) (best, bestDistSq) = (candidate, distSq);
        }
        // No cell 80+ away: the farthest usable one, so the mirror still stands on floor the player can reach.
        if (bestDistSq >= 0) return best;
        // No usable cell that far out at all: the old close placement, 16..31 cells out and at least 8 away,
        // again only on a usable cell.
        for (int attempt = 0; attempt < 24; attempt++)
        {
            double a = baseAngle + attempt * (Math.PI / 6);
            int dist = 16 + (attempt % 4) * 5;
            var candidate = layout.Near((layout.SpawnX + (int)Math.Round(Math.Cos(a) * dist),
                layout.SpawnY + (int)Math.Round(Math.Sin(a) * dist)));
            long dx = candidate.X - layout.SpawnX, dy = candidate.Y - layout.SpawnY;
            if (Reachable(candidate) && dx * dx + dy * dy >= 64) return candidate;
        }
        // Nothing usable anywhere near the arrival: the arrival itself, the one cell the player is known to stand
        // on, so the mirror is at least on floor the player can reach (and within activation range).
        return (layout.SpawnX, layout.SpawnY);
    }

    // One flood from the arrival over the window around it, in window-local coordinates. The walk test and the
    // neighbour rule are AreaPopulation.Reachable's (MonsterPacks.cs): a cell counts when the layout's Walkable
    // says so, and the flood steps to all 8 neighbours, so a diagonal squeeze counts. Differences from Reachable:
    // the window instead of the whole map (a route that leaves the window is not followed), and no area-transition
    // gates (Reachable's localTransitions: there is no gate to cross inside one window, and the mirror only needs
    // the arrival's own floor). Null when the arrival itself is not a walkable cell, as in Reachable.
    static (int X0, int Y0, int W, int H, bool[] Seen)? ReachableWindow(AreaLayout layout, (int X, int Y)? from = null)
    {
        const int diameter = 2 * ReachWindowRadius + 1; // 241
        var (cx, cy) = from ?? (layout.SpawnX, layout.SpawnY);
        int x0 = Math.Max(0, cx - ReachWindowRadius);
        int y0 = Math.Max(0, cy - ReachWindowRadius);
        int x1 = Math.Min(layout.GridW - 1, cx + ReachWindowRadius);
        int y1 = Math.Min(layout.GridH - 1, cy + ReachWindowRadius);
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        if (w <= 0 || h <= 0) return null;
        t_reachWalkable ??= new bool[diameter * diameter];
        t_reachSeen ??= new bool[diameter * diameter];
        t_reachQueue ??= new int[diameter * diameter];
        var walkable = t_reachWalkable;
        var seen = t_reachSeen;
        var queue = t_reachQueue;
        Func<int, int, bool> walk = layout.Walkable ?? ((_, _) => true);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) walkable[y * w + x] = walk(x0 + x, y0 + y);
        int ax = cx - x0, ay = cy - y0;
        if ((uint)ax >= (uint)w || (uint)ay >= (uint)h || !walkable[ay * w + ax]) return null;
        Array.Clear(seen, 0, w * h);
        int head = 0, tail = 0;
        seen[ay * w + ax] = true;
        queue[tail++] = ay * w + ax;
        while (head < tail)
        {
            int i = queue[head++], x = i % w, y = i / w;
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = y + dy;
                if ((uint)ny >= (uint)h) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx;
                    if ((uint)nx >= (uint)w) continue;
                    int j = ny * w + nx;
                    if (seen[j] || !walkable[j]) continue;
                    seen[j] = true;
                    queue[tail++] = j;
                }
            }
        }
        return (x0, y0, w, h, seen);
    }

    static IReadOnlyList<string> MirrorComponents() =>
        QuestObjectTypes.Find(MirrorPath) is { Components.Count: > 0 } info && QuestObject.CanSerialize(info.Components, true)
            ? info.Components
            : FallbackMirrorComponents;

    static StateMachineData MirrorStates(bool interacted)
    {
        var initial = new StateMachineData([0], 0, ["interacted"]);
        return interacted ? initial.Set("interacted", 1) : initial;
    }

    public (uint Id, string Type, QuestObject Object)? EntryObject(Player player)
    {
        if (!IsEligibleMap(player) || Existing(player) is not { } state) return null;
        lock (state)
        {
            if (state.IsDeliriousMap || state.EntityId == 0) return null;
            if (!player.Instance.World.SceneObjects.TryGetValue(StateKey, out var entity)) return null;
            return state.Stage == MirrorStage.Ready ? entity
                : (entity.Id, entity.Type, entity.Object with { StateMachine = MirrorStates(true) });
        }
    }

    // Must be called while holding lock (state).
    static AfflictionRuleset.RewardTile[] BuildTilesLocked(MirrorState state)
    {
        if (state.Stage != MirrorStage.Active || state.Rewards.Length == 0) return [];
        state.EnsureRewardArrays();
        var tiles = new AfflictionRuleset.RewardTile[state.Rewards.Length];
        for (int i = 0; i < state.Rewards.Length; i++)
        {
            uint cur = (uint)Math.Max(0, state.RewardPoints[i]);
            uint max = (uint)state.GoalForTile(i);
            uint cnt = (uint)Math.Max(0, state.RewardCounts[i]);
            tiles[i] = new((byte)state.Rewards[i], cur, max, cnt);
        }
        return tiles;
    }

    // Must be called while holding lock (state).
    static byte[]? BuildRewardTilesPacketLocked(MirrorState state)
    {
        var tiles = BuildTilesLocked(state);
        if (tiles.Length == 0 && !(state.Stage == MirrorStage.Active && state.SuppressRewardTypes)) return null;
        return state.IsDeliriousMap
            ? AfflictionRuleset.RewardTiles(tiles)
            : AfflictionRuleset.EncounterRewardTiles(tiles);
    }

    // Must be called while holding lock (state).
    static byte[]? BuildSnapshotLocked(Player player, MirrorState state)
    {
        bool started = state.Stage is MirrorStage.Active or MirrorStage.Ended;
        bool ended = state.Stage == MirrorStage.Ended;
        // A finite time accelerates the trailing edge to close the encounter. The client draws both normal edges on its own.
        float dissipationTime = ended ? state.OuterElapsed : float.PositiveInfinity;
        var regions = state.Regions ??= MirrorFogRegions.Build(player.Layout, state.MirrorX, state.MirrorY);
        return AfflictionRuleset.EncounterSnapshot(started, ended, state.OuterElapsed,
            state.IsDeliriousMap ? 0f : state.OuterElapsed,
            dissipationTime, state.PauseTimer, state.FogPaused, state.MirrorX, state.MirrorY, state.EntityId,
            regions, BuildTilesLocked(state));
    }

    // ---- activation, tick, kills, skip -------------------------------------------------------------------------------

    public async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (Existing(player) is not { } state) return false;
        uint entityId;
        MirrorStage stage;
        int mirrorX, mirrorY;
        lock (state)
        {
            entityId = state.EntityId;
            stage = state.Stage;
            mirrorX = state.MirrorX;
            mirrorY = state.MirrorY;
        }
        if (entityId == 0 || use.TargetId != entityId) return false;
        if (!Current(player) || player.PlayerLife == 0) return true;
        if (stage != MirrorStage.Ready)
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id),
                $"0x01b1 end action on non-ready Delirium Mirror 0x{entityId:x}");
            return true;
        }
        if (await WorldOf(player).WalkUpTo(mirrorX, mirrorY, ActivationRadius, requestedAt))
            await Activate(player, state);
        return true;
    }

    async Task Activate(Player player, MirrorState state)
    {
        uint entityId = 0;
        byte[]? snap = null;
        await state.Gate.WaitAsync();
        try
        {
            lock (state)
            {
                if (state.Stage != MirrorStage.Ready || !Current(player)) return;
                state.Stage = MirrorStage.Active;
                state.MapCompletionRewardHandled = global::Game.CurrentMapBossesKilled(player, checkCurrentMonsters: true);
                state.OuterElapsed = WaveStart;
                state.OutOfFogSeconds = 0f;
                state.FogPaused = false;
                state.PauseTimer = 0f;
                state.LastTimerSeconds = 0;
                state.DepthPercent = 10;
                state.LastTickAt = AreaTime(player);
                state.NextSpawnAt = state.LastTickAt + SpawnIntervalSeconds;
                state.TilesDirty = false;
                entityId = state.EntityId;
                SaveLocked(player, state);
                snap = BuildSnapshotLocked(player, state);
            }
            if (AfflictionRuleset.FogEnvironmentRow is { } fogRow)
                await AreaEnvironments.Set(player, "delirium", fogRow, 2f, "0x00df blend in Delirium fog");
            int smIdx = MirrorComponents().ToList().IndexOf("StateMachine");
            var animation = smIdx >= 0 && entityId != 0
                ? InstanceEntities.StateMachineUpdate(entityId, (byte)smIdx, MirrorStates(true)) : null;
            if (animation is not null)
                await SendWorldRecord(player, entityId, animation, $"0x02bc Delirium Mirror 0x{entityId:x} interacted = 1");
            foreach (var peer in Clients(player))
            {
                if (snap is not null)
                    await PlayerOf(peer).Send((byte[])snap.Clone(), "0x02c9 ruleset AfflictionEncounterRules mode 0 (mirror activated)");
            }
        }
        finally { state.Gate.Release(); }

        byte[]? startAudio = AfflictionRuleset.StrangeVoiceNpcRow is { } voiceNpc
            && AfflictionRuleset.StartDialogueRow(player.Layout.Id, AreaRng(player)) is { } audioRow
            ? InstanceNpcs.TextAudio(0, voiceNpc, audioRow) : null;
        foreach (var peer in Clients(player))
        {
            await WorldOf(peer).RefreshStats();
            if (startAudio is not null)
                await PlayerOf(peer).Send((byte[])startAudio.Clone(), "0x01c7 Strange Voice Delirium start dialogue");
            await PlayerOf(peer).Tell("The Delirium fog rolls across the map.");
        }
        await SpawnPack(player, state);
    }

    /// <summary>Emits <c>AfflictionRuleset.EncounterPause</c> immediately when Escape-menu pause toggles so the client
    /// pauses or resumes its fog clock in lockstep with the server.</summary>
    public void OnPauseChanged(Player player, bool paused)
    {
        if (!IsEligibleMap(player) || !Current(player) || player.PlayerLife == 0 || Existing(player) is not { } state) return;
        byte[]? pausePacket = null;
        byte[]? hideTimerPacket = null;
        bool pausedNow;
        lock (state)
        {
            if (state.Stage != MirrorStage.Active) return;
            pausedNow = paused || AnyMemberInPausingEncounter(player);
            if (pausedNow == state.FogPaused) return;
            state.FogPaused = pausedNow;
            if (pausedNow && state.LastTimerSeconds != 0)
            {
                state.LastTimerSeconds = 0;
                hideTimerPacket = InstanceTimers.HideMissionTimer(InstanceTimers.MissionTimerType.Affliction);
            }
            if (!state.IsDeliriousMap)
                pausePacket = AfflictionRuleset.EncounterPause(state.PauseTimer, pausedNow);
            SaveLocked(player, state);
        }
        if (pausePacket is not null || hideTimerPacket is not null)
            _ = BroadcastPauseAsync(player, pausePacket, hideTimerPacket, pausedNow);
    }

    static async Task BroadcastPauseAsync(Player player, byte[]? pausePacket, byte[]? hideTimerPacket, bool pausedNow)
    {
        foreach (var peer in Clients(player))
        {
            try
            {
                if (pausePacket is not null)
                    await PlayerOf(peer).Send((byte[])pausePacket.Clone(), pausedNow ? "0x02c9 Delirium fog paused" : "0x02c9 Delirium fog resumed");
                if (hideTimerPacket is not null)
                    await PlayerOf(peer).Send((byte[])hideTimerPacket.Clone(), "0x0163 hide Delirium fog timer");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>The pause sources measure from one player (a box, Essence or beast near them), and the fog ticks for one
    /// player only, so every living party member in the instance is asked.</summary>
    static bool AnyMemberInPausingEncounter(Player player) =>
        Clients(player).Any(c => c.PlayerLife > 0 && IsDeliriumEncounterPaused(c));

    public async Task OnTick(Player player, double dt)
    {
        if (!IsEligibleMap(player) || !Current(player) || player.PlayerLife == 0) return;
        if (!ReferenceEquals(Clients(player).Where(c => c.PlayerLife > 0).MinBy(c => c.Id), player)) return;
        if (Existing(player) is not { } state) return;

        MirrorStage stage;
        int mirrorX, mirrorY;
        lock (state)
        {
            stage = state.Stage;
            mirrorX = state.MirrorX;
            mirrorY = state.MirrorY;
        }

        if (stage == MirrorStage.Ready)
        {
            if (player.Paused) return;
            double now = AreaTime(player);
            foreach (var peer in Clients(player))
            {
                if (peer.PlayerLife == 0) continue;
                var pos = peer.Walk.Position(now);
                long dx = pos.X - mirrorX, dy = pos.Y - mirrorY;
                if (dx * dx + dy * dy <= (long)ActivationRadius * ActivationRadius)
                {
                    await Activate(peer, state);
                    return;
                }
            }
            return;
        }

        if (stage != MirrorStage.Active) return;

        bool playerPaused = player.Paused;
        bool pausedNow = playerPaused || AnyMemberInPausingEncounter(player);
        bool shouldEnd = false;
        bool shouldSpawn = false;
        List<uint>? departed = null;
        byte[]? tilesPacket = null;
        byte[]? pausePacket = null;
        int? timerChange = null;
        double nowTime = AreaTime(player);
        float step = (float)Math.Clamp(dt, 0.0, 0.5);
        var alivePositions = playerPaused ? [] : Clients(player).Where(c => c.PlayerLife > 0).Select(c => c.Walk.Position(nowTime)).ToArray();

        bool isDelirious = false;
        await state.Gate.WaitAsync();
        try
        {
            lock (state)
            {
                if (state.Stage != MirrorStage.Active) return;
                isDelirious = state.IsDeliriousMap;
                ApplyMapCompletionRewardsLocked(player, state);
                state.LastTickAt = nowTime;
                bool pauseChanged = pausedNow != state.FogPaused;
                if (pauseChanged)
                {
                    state.FogPaused = pausedNow;
                    if (pausedNow && state.LastTimerSeconds != 0)
                    {
                        state.LastTimerSeconds = 0;
                        timerChange = 0;
                    }
                    if (!state.IsDeliriousMap)
                        pausePacket = AfflictionRuleset.EncounterPause(state.PauseTimer, pausedNow);
                }
                if (playerPaused)
                {
                    if (pauseChanged || timerChange.HasValue) state.Checkpoint();
                }
                else
                {
                    if (!state.FogPaused)
                        state.OuterElapsed += step;
                    else
                        state.PauseTimer += step;

                    // Once the fog tail passes a generated monster, retire it without awarding a kill.
                    float inner = state.IsDeliriousMap ? 0 : state.Wave.InnerRadius(state.OuterElapsed);
                    state.Retire.Clear();
                    foreach (uint id in state.Monsters)
                    {
                        if ((!player.Area.Monsters.TryGetValue(id, out var m) && !player.Area.DormantMonsters.TryGetValue(id, out m))
                            || m.Dead || m.Life == 0)
                        {
                            state.Retire.Add(id);
                            continue;
                        }
                        if (inner <= 0) continue;
                        var at = m.Walk.Position(nowTime);
                        double dx = (long)at.X - state.MirrorX, dy = (long)at.Y - state.MirrorY;
                        if (dx * dx + dy * dy >= inner * inner) continue;
                        state.Retire.Add(id);
                        (departed ??= []).Add(id);
                    }

                    foreach (uint id in state.Retire) state.Monsters.Remove(id);
                    bool anyInFog = false;
                    int maxDepth = 0;
                    foreach (var pos in alivePositions)
                    {
                        if (state.IsCellInFog(pos.X, pos.Y))
                        {
                            anyInFog = true;
                            maxDepth = Math.Max(maxDepth, state.DepthAt(pos.X, pos.Y));
                        }
                    }
                    if (anyInFog)
                    {
                        state.DepthPercent = Math.Max(state.DepthPercent, maxDepth);
                        state.OutOfFogSeconds = 0f;
                        if (state.LastTimerSeconds != 0)
                        {
                            state.LastTimerSeconds = 0;
                            timerChange = 0;
                        }
                        if (!state.FogPaused && nowTime >= state.NextSpawnAt && state.Monsters.Count < MaxActiveMonsters && state.Spawned < MaxSpawnTotal)
                        {
                            state.NextSpawnAt = nowTime + SpawnIntervalSeconds;
                            shouldSpawn = true;
                        }
                    }
                    else if (state.SuppressRewardTypes && state.LastTimerSeconds != 0)
                    {
                        state.OutOfFogSeconds = 0f;
                        state.LastTimerSeconds = 0;
                        timerChange = 0;
                    }
                    else if (!state.IsDeliriousMap && !state.Wave.NeverDissipates && !state.FogPaused && state.OuterElapsed > 0)
                    {
                        state.OutOfFogSeconds += step;
                        int remaining = Math.Max(0, (int)Math.Ceiling(OutOfFogGraceSeconds - state.OutOfFogSeconds));
                        if (remaining != state.LastTimerSeconds)
                        {
                            state.LastTimerSeconds = remaining;
                            timerChange = remaining;
                        }
                        if (state.OutOfFogSeconds >= OutOfFogGraceSeconds)
                            shouldEnd = true;
                    }

                    bool needSave = timerChange.HasValue || pauseChanged || departed is not null;
                    if (state.TilesDirty)
                    {
                        state.TilesDirty = false;
                        var pkt = BuildRewardTilesPacketLocked(state);
                        if (pkt is not null && (state.LastTiles is null || !state.LastTiles.AsSpan().SequenceEqual(pkt)))
                        {
                            state.LastTiles = pkt;
                            tilesPacket = pkt;
                        }
                        needSave = true;
                    }
                    if (needSave) state.Checkpoint();
                }
            }
            if (!playerPaused && !shouldEnd && nowTime >= state.NextFogDifficultyAt)
            {
                var areaStats = player.Instance.AreaStats(() => AreaLeagueStats(player));
                using var mutation = ProjectileMutation(player);
                lock (state)
                {
                    state.NextFogDifficultyAt = nowTime + FogDifficultyInterval;
                    if (!isDelirious) UpdateFogDifficulty(player, state, nowTime, areaStats);
                    if (DeliriumTouches.Update(player, state, nowTime, IsFogBorn)) state.Checkpoint();
                }
            }
            Flush(player.Instance, state);
        }
        finally { state.Gate.Release(); }

        if (departed is not null)
        {
            using (ProjectileMutation(player, advance: false, phase: "delirium fog tail"))
                departed = RemoveFogMonsters(player, departed);
            foreach (uint id in departed) await SendWorldRemoval(player, id);
        }
        if (shouldEnd)
        {
            await EndEncounter(player, state, byPlayer: false);
            return;
        }
        if (pausePacket is not null)
            foreach (var peer in Clients(player))
                await PlayerOf(peer).Send((byte[])pausePacket.Clone(), pausedNow ? "0x02c9 Delirium fog paused" : "0x02c9 Delirium fog resumed");
        if (timerChange is int sec)
        {
            var pkt = sec > 0
                ? InstanceTimers.MissionTimer(InstanceTimers.MissionTimerType.Affliction, (uint)sec)
                : InstanceTimers.HideMissionTimer(InstanceTimers.MissionTimerType.Affliction);
            foreach (var peer in Clients(player))
                await PlayerOf(peer).Send((byte[])pkt.Clone(), sec > 0 ? $"0x0163 Delirium fog countdown {sec}s" : "0x0163 hide Delirium fog timer");
        }
        if (playerPaused) return;
        if (tilesPacket is not null)
        {
            string log = isDelirious
                ? "0x02c9 ruleset AfflictionEndGameRules mode 1 (reward tiles)"
                : "0x02c9 ruleset AfflictionEncounterRules mode 1 (reward tiles)";
            foreach (var peer in Clients(player))
                await PlayerOf(peer).Send((byte[])tilesPacket.Clone(), log);
        }
        if (shouldSpawn)
            await SpawnPack(player, state);
        await DeliriumVolatiles.Tick(player, state, nowTime, step, _context.Lifetime.IsActive,
            (px, py, podPath) => SpawnPodPack(player, state, (px, py), podPath));
    }

    bool IsFogBorn(SpawnedMonster monster) => _spawnedByMirror.TryGetValue(monster, out _)
        || monster.Variety?.Id.StartsWith("Metadata/Monsters/LeagueAffliction/", StringComparison.Ordinal) == true;

    public void OnHitReceived(Player player, SpawnedMonster monster, MonsterAttack attack, bool blocked)
    {
        if (!blocked && IsEligibleMap(player) && Existing(player) is { } state && IsActive(state))
            DeliriumTouches.OnHit(player, state, monster);
    }

    void UpdateFogDifficulty(Player player, MirrorState state, double now, IReadOnlyDictionary<uint, int> stats)
    {
        state.FogArea = player.Area;
        int pass = ++state.FogPass;
        double radius = state.Wave.OuterRadius(state.OuterElapsed);
        int astrolabeTier = AstrolabeTier(state, stats);
        // AreaGrid bounds wide queries by its live entries. Reuse the buffer and keep the exact
        // moving inner/outer edge checks. Stat application consumes no random draws.
        var candidates = state.FogCandidates;
        candidates.Clear();
        radius = Math.Min(radius, double.Hypot(player.Layout.GridW, player.Layout.GridH));
        if (radius > 0)
            player.Area.Grid.NearWalkers((state.MirrorX, state.MirrorY), (int)Math.Ceiling(radius) + GameArea.WalkSlack, candidates);
        foreach (var id in candidates)
        {
            if (!player.Area.Monsters.TryGetValue(id.Value, out var monster)
                || monster is not { Hostile: true, Dead: false, Life: > 0 } || IsFogBorn(monster)) continue;
            var at = monster.Walk.Position(now);
            if (!state.IsCellInFog(at.X, at.Y)) continue;
            int band = state.DepthAt(at.X, at.Y) / 5;
            bool unchanged = state.FogMonsters.TryGetValue(monster, out var previous) && previous.Band == band;
            state.FogMonsters[monster] = (band, pass);
            if (unchanged) continue;
            IReadOnlyDictionary<uint, int> effects = FogDifficulty[monster.Rarity][band];
            if (astrolabeTier > 0)
            {
                // Deceptive Astrolabe ("Delirium Monster Reward and Difficulty") scales every Delirium monster,
                // including natural map monsters affected by the fog; mirror-spawned monsters carry the same stats in
                // their spawn extras and are excluded above by IsFogBorn. Reward stats are applied at kill time in
                // OnKill (this pass may remove dead monsters' temporary stats before their drops roll).
                effects = new Dictionary<uint, int>(effects)
                {
                    [MonsterModCatalog.EncounterLifeStat] = 30 * astrolabeTier,
                    [Stat.DamagePlusPct] = 20 * astrolabeTier,
                };
            }
            monster.SetTemporaryStats(FogDifficultySource, effects);
        }
        // Only possible exits need a second look. A teleport can precede the grid's next movement pass.
        foreach (var (monster, last) in state.FogMonsters)
        {
            if (last.Pass == pass) continue;
            var at = monster.Walk.Position(now);
            if (monster is { Hostile: true, Dead: false, Life: > 0 } && state.IsCellInFog(at.X, at.Y)
                && player.Area.Monsters.TryGetValue(monster.ObjectId, out var current) && ReferenceEquals(current, monster)) continue;
            monster.RemoveTemporaryStats(FogDifficultySource);
            state.FogMonsters.Remove(monster);
        }
    }

    void ClearFogDifficulty(MirrorState state)
    {
        foreach (var monster in state.FogMonsters.Keys) monster.RemoveTemporaryStats(FogDifficultySource);
        state.FogMonsters.Clear();
        state.FogArea = null;
    }

    static void ApplyMapCompletionRewardsLocked(Player player, MirrorState state, bool checkCurrentMonsters = false)
    {
        if (state.MapCompletionRewardHandled || state.SuppressRewardTypes) return;
        int extra = player.Instance.AreaStats(() => AreaLeagueStats(player))
            .GetValueOrDefault(Stat.MapAfflictionAdditionalRewardOnMapComplete);
        if (extra <= 0 || !global::Game.CurrentMapBossesKilled(player, checkCurrentMonsters)) return;
        state.MapCompletionRewardHandled = true;
        state.MapCompletionRewardTypes = Math.Min(MaxRewardTiles, extra);
        state.UnlockRewardTiles(state.Rewards.Length + state.MapCompletionRewardTypes);
    }

    static readonly ConditionalWeakTable<ItemCatalog, DropSnapshotBases> ClusterJewelBases = [];
    static readonly ConditionalWeakTable<ItemCatalog, DropSnapshotBases> DeliriumOrbBases = [];
    static readonly ConditionalWeakTable<UniqueCatalog, UniqueCatalog.Definition[]> UniqueClusterJewels = [];

    sealed class WeightedBases((string Id, double Weight)[] entries)
    {
        public static readonly WeightedBases Empty = new([]);
        readonly (string Id, double Weight)[] _entries = entries;
        readonly double _total = entries.Sum(e => e.Weight);

        public bool Any => _entries.Length > 0;

        public string Pick(Random rng)
        {
            if (_total <= 0) return _entries[rng.Next(_entries.Length)].Id;
            double roll = rng.NextDouble() * _total;
            for (int i = 0; i < _entries.Length; i++)
            {
                double w = _entries[i].Weight;
                if (roll < w) return _entries[i].Id;
                roll -= w;
            }
            return _entries[^1].Id;
        }
    }

    sealed class DropSnapshotBases
    {
        sealed record Cached(DropDataProvider.Snapshot Snapshot, WeightedBases Bases);
        Cached? _cached;

        public WeightedBases For(ItemCatalog catalog, DropDataProvider.Snapshot snapshot,
            Func<ItemCatalog, DropDataProvider.Snapshot, WeightedBases> build)
        {
            var cached = Volatile.Read(ref _cached);
            if (cached is not null && ReferenceEquals(cached.Snapshot, snapshot)) return cached.Bases;
            var bases = build(catalog, snapshot);
            Volatile.Write(ref _cached, new Cached(snapshot, bases));
            return bases;
        }
    }

    static WeightedBases ClusterBases(Player player) => CachedDropBases(ClusterJewelBases, ItemsFor(player), ClusterBasesOf);

    // No Delirium Orbs drop inside a delirious map (ESTIMATED: project tracker rule, no patch-note source). No client.db
    // mod carries map_delirium_no_delirium_orbs, so this gates on the delirious-map check instead of that stat.
    static WeightedBases OrbBases(Player player) => IsDeliriousMap(player) ? WeightedBases.Empty : CachedDropBases(DeliriumOrbBases, ItemsFor(player), OrbBasesOf);

    static WeightedBases CachedDropBases(ConditionalWeakTable<ItemCatalog, DropSnapshotBases> cache, ItemCatalog catalog,
        Func<ItemCatalog, DropDataProvider.Snapshot, WeightedBases> build)
    {
        var snapshot = DropDataProvider.Default.Current;
        return cache.GetValue(catalog, static _ => new DropSnapshotBases()).For(catalog, snapshot, build);
    }

    static WeightedBases ClusterBasesOf(ItemCatalog catalog, DropDataProvider.Snapshot snapshot)
    {
        var disabled = DisabledBaseIds(snapshot);
        if (!snapshot.RewardPoolsOrEmpty.TryGetValue("delirium_cluster_jewels", out var rows))
            return new([.. catalog.All.Where(t => t.Supported && t.Cluster is not null && !disabled.Contains(t.Id)).Select(t => (t.Id, 1.0))]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<(string Id, double Weight)>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!row.Enabled || row.Weight <= 0 || disabled.Contains(row.EntryId)) continue;
            if (catalog.Find(row.EntryId) is not { Supported: true } || !seen.Add(row.EntryId)) continue;
            entries.Add((row.EntryId, row.Weight));
        }
        return new([.. entries]);
    }

    static WeightedBases OrbBasesOf(ItemCatalog catalog, DropDataProvider.Snapshot snapshot)
    {
        var disabled = DisabledBaseIds(snapshot);
        if (!snapshot.ItemWeights.Keys.Any(key => key.Category == "delirium-orb"))
            return new([.. catalog.All.Where(t => t.Supported && !disabled.Contains(t.Id) && DeliriumOrbs.Obtainable(t.Id)).Select(t => (t.Id, 1.0))]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<(string Id, double Weight)>();
        foreach (var ((category, id), row) in snapshot.ItemWeights)
        {
            if (category != "delirium-orb" || !row.Enabled || row.Weight <= 0 || disabled.Contains(id)) continue;
            if (!DeliriumOrbs.Obtainable(id) || catalog.Find(id) is not { Supported: true } || !seen.Add(id)) continue;
            entries.Add((id, row.Weight));
        }
        return new([.. entries]);
    }

    static HashSet<string> DisabledBaseIds(DropDataProvider.Snapshot snapshot) =>
        [.. snapshot.ItemWeights.Where(pair => !pair.Value.Enabled || pair.Value.Weight <= 0)
            .Select(pair => pair.Key.ItemId)];

    static UniqueCatalog.Definition[] UniqueClusters(Player player)
    {
        var items = ItemsFor(player);
        return UniqueClusterJewels.GetValue(UniquesFor(player),
            uniques => [.. uniques.All.Where(d => items.Find(d.BaseTypeId) is { Supported: true, Cluster: { Size: 0 } })]);
    }

    public void OnDrop(DropRoll drop) => OnDrop(drop, AreaRng(drop.Player));

    public void OnDrop(DropRoll drop, Random rng)
    {
        if (!IsEligibleMap(drop.Player) || Existing(drop.Player) is not { } state) return;
        bool inFog;
        int depth;
        lock (state)
        {
            if (state.Stage != MirrorStage.Active) return;
            // Snapshot the encounter state under its lock: OnTick/EndEncounter mutate Stage, OuterElapsed, Wave and
            // the depth inputs while kill drops roll.
            inFog = state.IsCellInFog(drop.Monster.X, drop.Monster.Y);
            depth = inFog ? Math.Clamp(state.DepthAt(drop.Monster.X, drop.Monster.Y), 0, 100) : 0;
        }
        // The fog gives the monsters in it up to 50% item quantity and up to double their inbuilt item rarity, scaled
        // by the monster's own fog depth (the same DepthAt used for fog difficulty; a Delirious map uses its full
        // encounter depth). Growing linearly with depth is an assumption: the 3.14 manifesto (forum thread 3079632)
        // gives the cap, 3.25.0 may have retuned it without numbers, and 3.30.0 removed the quantity; even across
        // monster rarities, a normal monster with no inbuilt rarity gets the quantity only.
        if (depth > 0)
        {
            double d = depth / 100.0;
            int inbuilt = global::Game.BaselineMonsterIir(drop.Monster.Rarity);
            drop.Quantity *= 1.0 + 0.5 * d;
            drop.Rarity *= (100.0 + inbuilt * (1.0 + d)) / (100.0 + inbuilt);
        }
        // Fog-only drops (boss clusters/unique clusters/orbs and LeagueAffliction clusters): poewiki Delirium says
        // "Enemies killed in the fog in maps can drop Cluster Jewels and Simulacrum Splinters", so a monster outside
        // the fog (or a non-Delirium monster inside it) stops here.
        if (!inFog) return;
        string variety = drop.Monster.VarietyId;
        bool boss = variety is WildOmniphobia or WildKosis or SimulacrumRules.Omniphobia or SimulacrumRules.Kosis;
        if (!boss && !variety.Contains("LeagueAffliction/", StringComparison.Ordinal)) return;
        if (!MapDevices.IsMapArea(drop.Player.Layout.Hash)) return;
        var clusters = ClusterBases(drop.Player);
        var stats = drop.Player.Instance?.AreaStats(() => AreaLeagueStats(drop.Player)) ?? AreaLeagueStats(drop.Player);
        bool unendingNightmare = stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0
            || stats.GetValueOrDefault(Stat.MapDeliriumNoSplinters) > 0;
        if (boss)
        {
            if (clusters.Any)
            {
                drop.RolledItems.Add(clusters.Pick(rng));
                int extraBossClusterPct = stats.GetValueOrDefault(Stat.MapAfflictionUniqueMonstersHavePctChanceToDropClusters);
                if (extraBossClusterPct > 0 && rng.NextDouble() < extraBossClusterPct / 100.0)
                    drop.RolledItems.Add(clusters.Pick(rng));
            }
            var uniqueClusters = UniqueClusters(drop.Player);
            if (uniqueClusters.Length > 0)
            {
                int uniqueClusterBonusPct = Math.Max(0, stats.GetValueOrDefault(Stat.MapDeliriumBossUniqueClusterJewelDropChancePlusPct));
                double uniqueChance = Math.Clamp(0.10 * (100.0 + uniqueClusterBonusPct) / 100.0, 0.0, 1.0);
                if (rng.NextDouble() < uniqueChance)
                {
                    var picked = uniqueClusters[rng.Next(uniqueClusters.Length)];
                    if (UniquesFor(drop.Player).Create(picked, rng) is { } created)
                        drop.Made.Add(created with { ItemLevel = (byte)Math.Clamp(drop.Monster.Level, 1, 100), Identified = false });
                }
            }
            if (!unendingNightmare && stats.GetValueOrDefault(Stat.MapAfflictionUniqueMonstersHavePctChanceToDropDeliriumOrbs) is int bossOrbPct and > 0
                && rng.Next(100) < bossOrbPct)
            {
                var orbs = OrbBases(drop.Player);
                if (orbs.Any) drop.RolledItems.Add(orbs.Pick(rng));
            }
            return;
        }
        if (clusters.Any)
        {
            double baseChance = (drop.Monster.Rarity switch
            {
                MonsterRarity.Unique => 0.25,
                MonsterRarity.Rare => 0.04,
                MonsterRarity.Magic => 0.012,
                _ => 0.004,
            }) + depth * 0.0004;
            double multiplier = 1.0
                + Math.Max(0, stats.GetValueOrDefault(Stat.MapDeliriumMonsterClusterJewelDropChancePermyriad)) / 10_000.0;
            if (rng.NextDouble() < baseChance * multiplier)
                drop.RolledItems.Add(clusters.Pick(rng));
            if (drop.Monster.Rarity == MonsterRarity.Unique
                && stats.GetValueOrDefault(Stat.MapAfflictionUniqueMonstersHavePctChanceToDropClusters) is int uniqClusterPct and > 0
                && rng.NextDouble() < uniqClusterPct / 100.0)
                drop.RolledItems.Add(clusters.Pick(rng));
        }
        if (!unendingNightmare && drop.Monster.Rarity == MonsterRarity.Unique
            && stats.GetValueOrDefault(Stat.MapAfflictionUniqueMonstersHavePctChanceToDropDeliriumOrbs) is int uniqOrbPct and > 0
            && rng.Next(100) < uniqOrbPct)
        {
            var orbs = OrbBases(drop.Player);
            if (orbs.Any) drop.RolledItems.Add(orbs.Pick(rng));
        }
    }

    static int AstrolabeTier(MirrorState state, IReadOnlyDictionary<uint, int> stats) => state.IsDeliriousMap
        || stats.GetValueOrDefault(Stat.MapAstrolabeDeliriumMonsterRewardAndDifficulty) <= 0
            ? 0 : Math.Max(0, stats.GetValueOrDefault(Stat.MapAtlasMissionNumCompletedMapsInRegion));

    public void OnKill(KillContext kill)
    {
        if (!IsEligibleMap(kill.Player) || Existing(kill.Player) is not { } state) return;
        if (!IsActive(state)) return;
        var stats = kill.Player.Instance.KeptAreaStats ?? kill.Player.Instance.AreaStats(() => AreaLeagueStats(kill.Player));
        int bonusPct = stats.GetValueOrDefault(Stat.MapAfflictionRewardProgressOnKillPlusPct);
        lock (state)
        {
            if (!state.IsCellInFog(kill.At.X, kill.At.Y))
            {
                // A tracked mirror monster killed after leaving the fog gets no fog rewards, but must leave the
                // active/quota set (and save) so it does not count toward the 28-monster cap or reload stuck alive.
                if (state.Monsters.Remove(kill.Monster.ObjectId)) state.Checkpoint();
                return;
            }
            DeliriumTouches.OnKill(kill, state, SpawnPodPack);
            if (_deliriousMercenaryVarieties.Contains(kill.VarietyId) && state.IsCellInFog(kill.At.X, kill.At.Y))
            {
                var instance = kill.Player.Instance;
                var recipients = Clients(kill.Player).Where(player =>
                {
                    var position = player.Walk.Position(AreaTime(player));
                    return player.PlayerLife > 0 && state.IsCellInFog(position.X, position.Y);
                }).ToArray();
                kill.Later(async () =>
                {
                    foreach (var player in recipients)
                        if (Current(player) && ReferenceEquals(player.Instance, instance))
                            await global::Game.AwardAchievementItem(player, "DeepwaterCrossContamination1_1");
                });
            }
            string? boss = state.Bosses.GetValueOrDefault(kill.Monster.ObjectId);
            if (boss is null && state.SpawnedBosses.Contains(kill.VarietyId) && Array.IndexOf(BossVarieties, kill.VarietyId) >= 0)
                boss = kill.VarietyId;
            if (boss is not null)
            {
                if (!state.RewardedBossVarieties.Add(boss)) return;
                state.RewardedBosses.Add(kill.Monster.ObjectId);
            }
            bool immediateRewards = state.IsDeliriousMap || stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0;
            int[]? prevCounts = null;
            int prevSplinters = state.Splinters;
            if (immediateRewards)
            {
                state.EnsureRewardArrays();
                if (state.PreviousRewards.Length != state.RewardCounts.Length)
                    state.PreviousRewards = new int[state.RewardCounts.Length];
                state.RewardCounts.CopyTo(state.PreviousRewards, 0);
                prevCounts = state.PreviousRewards;
            }
            int existingRewardTypes = state.Rewards.Length;
            // Deceptive Astrolabe ("Delirium Monster Reward and Difficulty") applies to every in-fog kill, natural map
            // monsters and mirror-spawned monsters alike; the in-fog check above is the gate.
            int astrolabeTier = AstrolabeTier(state, stats);
            int counterBonusPct = stats.GetValueOrDefault(Stat.MapAfflictionRewardKillsPlusPct) + 25 * astrolabeTier;
            if (astrolabeTier > 0 && !state.Monsters.Contains(kill.Monster.ObjectId))
            {
                // Natural fog monsters get the reward half here (drop rolls run after this event); mirror-spawned
                // monsters already carry these two stats from SpawnDeliriumMonsters.
                kill.Monster.SetTemporaryStats(AstrolabeRewardSource, new Dictionary<uint, int>
                {
                    [Stat.MonsterDroppedItemQuantityPlusPct] = 25 * astrolabeTier,
                    [Stat.MonsterDroppedItemRarityPlusPct] = 25 * astrolabeTier,
                });
            }
            state.RecordKill(kill.Monster.Rarity, bonusPct, counterBonusPct, kill.At);
            if (stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0
                || stats.GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmareHardMode) > 0
                || stats.GetValueOrDefault(Stat.MapDeliriumNoSplinters) > 0
                || !MapDevices.IsMapArea(kill.Player.Layout.Hash))
            {
                state.Splinters = 0;
                state.SplinterRemainder = 0;
            }
            else if (state.Splinters > prevSplinters)
            {
                long extraPct = (long)stats.GetValueOrDefault(Stat.MapDeliriumSplinterAmountPlusPct)
                    + (boss is not null ? stats.GetValueOrDefault(Stat.MapDeliriumBossSplinterAmountPlusPct) : 0);
                // Carry hundredths across installments so small increases survive one-splinter kills.
                long scaled = (state.Splinters - (long)prevSplinters) * Math.Max(0, 100 + extraPct) + state.SplinterRemainder;
                state.Splinters = (int)Math.Min(int.MaxValue, prevSplinters + scaled / 100);
                state.SplinterRemainder = (int)(scaled % 100);
            }
            if (boss is not null && !state.SuppressRewardTypes
                && RandomRolls.Chance(stats.GetValueOrDefault(Stat.MapAfflictionPctChanceAdditionalRewardOnAfflictionUniqueMonsterKilled), 100, AreaRng(kill.Player)))
            {
                for (int i = 0; i < existingRewardTypes; i++)
                    state.RewardCounts[i]++;
            }
            if (prevCounts is not null)
            {
                List<int>? dropTypes = null;
                List<int>? dropCounts = null;
                for (int i = 0; i < state.Rewards.Length; i++)
                {
                    int before = i < prevCounts.Length ? prevCounts[i] : 0;
                    int delta = state.RewardCounts[i] - before;
                    if (delta > 0)
                    {
                        (dropTypes ??= []).Add(state.Rewards[i]);
                        (dropCounts ??= []).Add(delta);
                    }
                }
                int splinterDelta = state.Splinters - prevSplinters;
                if (dropTypes is not null || splinterDelta > 0)
                {
                    byte level = state.Level > 0 ? state.Level : (byte)Math.Clamp(ServerLevels.AreaLevel(kill.Player.Layout.Id), 68, 84);
                    int[] typesArr = dropTypes?.ToArray() ?? [];
                    int[] countsArr = dropCounts?.ToArray() ?? [];
                    kill.Later(() => DropTierRewards(kill.Player, level, typesArr, countsArr, splinterDelta));
                }
            }
            state.Monsters.Remove(kill.Monster.ObjectId);
            state.Checkpoint();
        }
    }

    public void OnExperience(ExperienceGain gain)
    {
        if (!IsEligibleMap(gain.Player) || Existing(gain.Player) is not { } state) return;
        int depth;
        lock (state)
        {
            if (state.Stage != MirrorStage.Active) return;
            depth = state.DepthPercent;
        }
        uint pct = (uint)(100 + Math.Clamp(depth / 2, 0, 50));
        gain.Experience = (uint)Math.Min(uint.MaxValue, (ulong)gain.Experience * pct / 100);
    }

    public Dictionary<uint, int> PlayerStats(Player player, Dictionary<uint, int> stats)
    {
        if (!IsEligibleMap(player) || Existing(player) is not { } state || !IsActive(state)) return stats;
        if (StatCatalog.IsClientId(Stat.AffectedByDelirium)) stats[Stat.AffectedByDelirium] = 1;
        if (StatCatalog.IsClientId(Stat.IsInAfflictionFog)) stats[Stat.IsInAfflictionFog] = 1;
        return stats;
    }

    /// <summary>Handles C→S <c>0x0260</c> (skip/end Delirium encounter button on the HUD).</summary>
    public async Task<bool> OnEndRequested(Player player)
    {
        if (!Current(player) || player.PlayerLife == 0 || !IsEligibleMap(player)) return false;
        if (Existing(player) is not { } state || !IsActive(state)) return false;
        if (state.IsDeliriousMap || state.SuppressRewardTypes) return true;
        if (player.Instance.AreaStats(() => AreaLeagueStats(player)).GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0)
        {
            await PlayerOf(player).Tell("The Delirium fog cannot be ended while Unending Nightmare is active.");
            return true;
        }
        await EndEncounter(player, state, byPlayer: true);
        return true;
    }

    async Task DropTierRewards(Player player, byte level, int[] rewardTypes, int[] rewardCounts, int splinters)
    {
        if (!_context.Lifetime.IsActive || !Current(player)) return;
        var loot = DeliriumModule.RollMirrorRewards(player, level, rewardTypes, rewardCounts, splinters);
        if (loot.Count == 0) return;
        await DropLootAt(player, player.Walk.Position(AreaTime(player)), loot);
    }

    static async Task DropLootAt(Player player, (int X, int Y) spot, IReadOnlyList<Item> loot)
    {
        for (int i = 0; i < loot.Count; i++)
        {
            double a = i * 2.399963229728653, r = 2 + Math.Sqrt(i) * 1.4;
            var at = player.Layout.Near((spot.X + (int)Math.Round(Math.Cos(a) * r), spot.Y + (int)Math.Round(Math.Sin(a) * r)));
            if (!player.Layout.WalkableFor(at.X, at.Y, 1)) at = spot;
            var ground = new WorldItemObject(at.X, at.Y, loot[i]);
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground, null, justDropped: true);
        }
    }

    async Task EndEncounter(Player player, MirrorState state, bool byPlayer)
    {
        byte level;
        int[] rewards;
        int[] counts;
        int splinters;
        int kills;
        byte[]? snap;
        List<uint> monsterIds;
        await state.Gate.WaitAsync();
        try
        {
            using var mutation = ProjectileMutation(player);
            lock (state)
            {
                if (state.Stage != MirrorStage.Active) return;
                ApplyMapCompletionRewardsLocked(player, state, checkCurrentMonsters: true);
                state.Stage = MirrorStage.Ended;
                if (!unloaded && !state.Retired) player.Instance.ContentState.TryRemove(VolatilesKey, out _);
                state.FogPaused = false;
                state.LastTimerSeconds = 0;
                state.OutOfFogSeconds = 0f;
                state.EnsureRewardArrays();
                level = state.Level > 0 ? state.Level : (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 68, 84);
                rewards = [.. state.Rewards];
                counts = [.. state.RewardCounts];
                splinters = state.Splinters;
                kills = state.Kills;
                monsterIds = [.. state.Monsters];
                state.Monsters.Clear();
                ClearFogDifficulty(state);
                DeliriumTouches.End(player);
                SaveLocked(player, state);
                snap = BuildSnapshotLocked(player, state);
            }
        }
        finally { state.Gate.Release(); }

        List<uint> gone;
        using (ProjectileMutation(player, advance: false, phase: "delirium end"))
            gone = RemoveFogMonsters(player, monsterIds);

        var hideTimer = InstanceTimers.HideMissionTimer(InstanceTimers.MissionTimerType.Affliction);
        if (AfflictionRuleset.FogEnvironmentRow is { } fogRow)
            await AreaEnvironments.Clear(player, "delirium", -2f, "0x00df blend out Delirium fog", fallbackRows: [fogRow]);
        foreach (var peer in Clients(player))
        {
            await PlayerOf(peer).Send((byte[])hideTimer.Clone(), "0x0163 hide Delirium fog timer (encounter ended)");
            if (snap is not null)
                await PlayerOf(peer).Send((byte[])snap.Clone(), "0x02c9 ruleset AfflictionEncounterRules mode 0 (ended)");
            await DeliriumTouches.Release(peer);
            await WorldOf(peer).RefreshStats();
        }
        await DeliriumVolatiles.Clear(player, state);
        foreach (uint id in gone)
            await SendWorldRemoval(player, id, $"0x02bd Delirium monster 0x{id:x} removed (encounter ended)");

        var loot = player.Instance.AreaStats(() => AreaLeagueStats(player))
            .GetValueOrDefault(Stat.AtlasKeystoneUnendingNightmare) > 0
            ? [] : DeliriumModule.RollMirrorRewards(player, level, rewards, counts, splinters);
        await DropLootAt(player, player.Walk.Position(AreaTime(player)), loot);

        string reason = byPlayer ? "Delirium encounter ended." : "The Delirium fog has dissipated.";
        foreach (var peer in Clients(player))
            await PlayerOf(peer).Tell($"{reason} ({loot.Count} reward item(s) dropped.)");
        _context.Log($"Delirium Mirror {player.Layout.Id} ended (byPlayer={byPlayer}): {kills} kills, {loot.Count} reward items, {gone.Count} fog monsters removed");
    }

    /// <summary>The living Delirium monsters of the encounter leave the area (poewiki Delirium: "Delirium monsters disappear
    /// when they are outside the fog"). Returns the ids that went, for the removal records.</summary>
    // shortcut: all go when the encounter ends, not each as the dissipating fog uncovers it; upgrade with a per-tick fog test.
    static List<uint> RemoveFogMonsters(Player player, IEnumerable<uint> ids)
    {
        List<uint> gone = [];
        foreach (uint id in ids)
        {
            bool dormant = false;
            if (!player.Area.Monsters.TryGetValue(id, out var m))
            {
                if (!player.Area.DormantMonsters.TryGetValue(id, out m)) continue;
                dormant = true;
            }
            if (m.Dead || m.Life == 0) continue;
            m.Life = 0; m.Dead = true; m.Aggro = false; m.ActionGeneration++;
            if (dormant) player.Area.DormantMonsters.Remove(id);
            else player.Area.Monsters.Remove(id);
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            gone.Add(id);
        }
        if (gone.Count > 0) player.Area.MonstersVersion++;
        return gone;
    }

    Task SpawnPack(Player player, MirrorState state) => SpawnPackAt(player, state, null, null);

    async Task SpawnPackAt(Player player, MirrorState state, (int X, int Y)? centreOverride, int? countOverride)
    {
        if (!_context.Lifetime.IsActive || !Current(player)) return;
        lock (state)
        {
            if (state.Spawning || state.Stage != MirrorStage.Active) return;
            state.Spawning = true;
        }
        try { await SpawnPackCore(player, state, centreOverride, countOverride); }
        finally { lock (state) state.Spawning = false; }
    }

    async Task SpawnPackCore(Player player, MirrorState state, (int X, int Y)? centreOverride, int? countOverride)
    {
        var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
        byte level;
        int packSize;
        int spawnedBase;
        double delirious;
        lock (state)
        {
            if (state.Stage != MirrorStage.Active) return;
            level = state.Level > 0 ? state.Level : (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 68, 84);
            packSize = Math.Min(countOverride ?? 5, Math.Min(MaxActiveMonsters - state.Monsters.Count, MaxSpawnTotal - state.Spawned));
            spawnedBase = state.Spawned;
            delirious = Math.Max(0.05, DeliriumScarabs.MonsterDepth(state.DepthPercent,
                stats.GetValueOrDefault(Stat.MapAfflictionEncounterMonsterDepthPlusPct)) / 100.0);
        }
        if (packSize <= 0) return;

        var centre = centreOverride ?? player.Walk.Position(AreaTime(player));
        await SpawnDeliriumMonsters(player, state, stats, level, packSize, spawnedBase, delirious, centre,
            allowBosses: centreOverride is null, isPod: false, podSpec: null);
    }

    /// <summary>Independent pack-pod spawner: reads the pod's granted summon skill (<c>NumberOfMonstersToSummon</c>,
    /// <c>SummonedMonsterRarity</c>, <c>AlternateMinion</c>, <c>SummonSpecificMonstersRadiusPlusPct</c>), does not abort
    /// when periodic <c>state.Spawning</c> is true, and retains headroom above <see cref="MaxActiveMonsters"/>.</summary>
    public Task SpawnPodPack(Player player, MirrorState state, (int X, int Y) centre, string podPath)
    {
        byte level;
        lock (state) level = PackLevel(player, state);
        var specs = DeliriumVolatiles.PodSummonSpecs(SkillsFor(player), podPath, level);
        return SpawnPodPack(player, state, centre, specs.Count > 0 ? specs[AreaRng(player).Next(specs.Count)] : null);
    }

    static byte PackLevel(Player player, MirrorState state) =>
        state.Level > 0 ? state.Level : (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 68, 84);

    /// <summary>The same for a summoning skill that is chosen already.</summary>
    async Task SpawnPodPack(Player player, MirrorState state, (int X, int Y) centre, DeliriumVolatiles.PodSummonSpec? spec)
    {
        if (!_context.Lifetime.IsActive || !Current(player)) return;
        var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
        byte level;
        int angleBase;
        double delirious;
        int activeMonsters;
        lock (state)
        {
            if (state.Stage != MirrorStage.Active) return;
            level = PackLevel(player, state);
            activeMonsters = state.Monsters.Count;
            angleBase = state.PodSpawned;
            delirious = Math.Max(0.05, DeliriumScarabs.MonsterDepth(state.DepthPercent,
                stats.GetValueOrDefault(Stat.MapAfflictionEncounterMonsterDepthPlusPct)) / 100.0);
        }
        int desired = spec?.Count ?? 3;
        int cap = MaxActiveMonsters + MaxPodActiveHeadroom;
        int packSize = activeMonsters < cap ? Math.Min(desired, cap - activeMonsters) : 1;
        if (packSize <= 0) return;

        await SpawnDeliriumMonsters(player, state, stats, level, packSize, angleBase, delirious, centre,
            allowBosses: false, isPod: true, podSpec: spec);
    }

    static string? NextEligibleBossLocked(MirrorState state, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        if (stats.GetValueOrDefault(Stat.MapAfflictionContainsBosses) > 0)
            foreach (string variety in BossVarieties)
                if (!state.SpawnedBosses.Contains("scarab:" + variety)) return "scarab:" + variety;
        if (state.IsDeliriousMap)
        {
            // Roll each eligible natural boss once, scaling the map depth by the Atlas modifier.
            double chance = state.DepthPercent * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.MapAfflictionEncounterBossChancePlusPct) / 100.0);
            if (state.Spawned >= 5 && !state.SpawnedBosses.Contains(WildOmniphobia)
                && state.RolledBosses.Add(WildOmniphobia) && rng.NextDouble() * 100 < chance)
                return WildOmniphobia;
            if (state.Spawned >= 10 && state.MapTier >= 11 && !state.SpawnedBosses.Contains(WildKosis)
                && state.RolledBosses.Add(WildKosis) && rng.NextDouble() * 100 < chance)
                return WildKosis;
            return null;
        }
        int bossChancePct = stats.GetValueOrDefault(Stat.MapAfflictionEncounterBossChancePlusPct);
        if (bossChancePct > 0 && state.DepthPercent >= 40 && state.Spawned >= 4)
        {
            double chance = 0.08 * Math.Max(0, 100 + bossChancePct) / 100.0;
            // Natural boss rolls use the wild varieties and RolledBosses so each boss is rolled once per encounter;
            // the scarab's guaranteed bosses above use separate "scarab:" keys and stay independent of these rolls.
            foreach (string variety in BossVarieties)
            {
                if (state.SpawnedBosses.Contains(variety) || !state.RolledBosses.Add(variety)) continue;
                if (rng.NextDouble() < chance) return variety;
            }
        }
        return null;
    }

    /// <summary>Less damage taken by a fog monster at deliriousness <paramref name="delirious"/> (0..1): poewiki Delirium
    /// table (Prohibited Library), 100% = Unique 80, Rare 90, Magic 100 capped at 96, Normal 96.</summary>
    internal static int LessDamageTakenPct(MonsterRarity rarity, double delirious) => (int)Math.Round(Math.Min(96, rarity switch
    {
        MonsterRarity.Unique => 80,
        MonsterRarity.Rare => 90,
        MonsterRarity.Magic => 100,
        _ => 96,
    } * Math.Clamp(delirious, 0, 1)));

    /// <summary>The demons that a summoning skill brings, each as often as its part of them. Counted at 41 summons of pods and
    /// daemons in the official recordings: 481 brought 42 of AfflictionMinion6_ and 36 of 4, 473 brought 38 of 6_ and 7 of 1,
    /// 482 brought 23 of 2 and 4 of 5_, 483 brought 37 of 4 and 5 of 3.</summary>
    static string[] PodMonsterIds(int alternateMinion)
    {
        return alternateMinion switch
        {
            481 => Of(1, "AfflictionMinion6_", "AfflictionMinion4"),
            473 => Of(6, "AfflictionMinion6_", "AfflictionMinion1"),
            482 => Of(6, "AfflictionMinion2", "AfflictionMinion5_"),
            483 => Of(6, "AfflictionMinion4", "AfflictionMinion3"),
            _ => DeliriumMonsterIds,
        };
        static string[] Of(int often, string most, string other) => [.. Enumerable.Repeat(most, often), other];
    }

    async Task SpawnDeliriumMonsters(Player player, MirrorState state, IReadOnlyDictionary<uint, int> stats,
        byte level, int packSize, int angleSeedBase, double delirious, (int X, int Y) centre,
        bool allowBosses, bool isPod, DeliriumVolatiles.PodSummonSpec? podSpec)
    {
        string[] candidateIds = podSpec is not null ? PodMonsterIds(podSpec.AlternateMinion) : DeliriumMonsterIds;
        var pool = candidateIds
            .Select(id => Monsters.Find("Metadata/Monsters/LeagueAffliction/" + id))
            .OfType<MonsterCatalog.Variety>()
            .Where(v => v.Supported)
            .ToArray();
        if (pool.Length == 0)
            pool = DeliriumMonsterIds
                .Select(id => Monsters.Find("Metadata/Monsters/LeagueAffliction/" + id))
                .OfType<MonsterCatalog.Variety>()
                .Where(v => v.Supported)
                .ToArray();
        if (pool.Length == 0) return;

        var rng = AreaRng(player);
        bool spawnedAny = false;
        int tier = AstrolabeTier(state, stats);
        double podRadiusScale = podSpec is not null ? Math.Clamp((100.0 + podSpec.RadiusPct) / 100.0, 0.25, 2.0) : 1.0;

        for (int i = 0; i < packSize; i++)
        {
            if (!_context.Lifetime.IsActive || !Current(player) || !IsActive(state)) break;
            string? boss = null;
            if (allowBosses)
                lock (state) boss = NextEligibleBossLocked(state, stats, rng);
            var variety = boss is null ? pool[rng.Next(pool.Length)] : Monsters.Find(boss.StartsWith("scarab:", StringComparison.Ordinal) ? boss[7..] : boss);
            if (variety is not { Supported: true }) break;
            variety = variety with { StateMachine = DeliriumModule.MonsterStates(variety.StateMachine), AggroRange = Math.Max(90, variety.AggroRange) };
            int roll = rng.Next(100);
            var rarity = boss is not null ? MonsterRarity.Unique
                : podSpec is not null ? podSpec.Rarity
                : roll < 8 ? MonsterRarity.Rare : roll < 30 ? MonsterRarity.Magic : MonsterRarity.Normal;
            var rolledMods = MonsterModsFor(player, variety, level, rarity, null, true);
            var extraStats = new Dictionary<uint, int>
            {
                [Stat.DamageTakenPlusPctFinalFromAfflictionDepth] = -LessDamageTakenPct(rarity, delirious),
                [Stat.MonsterRarityDamagePlusPctFinal] = (int)Math.Round(30 * delirious),
            };
            if (tier > 0)
            {
                extraStats[MonsterModCatalog.EncounterLifeStat] = 30 * tier;
                extraStats[Stat.DamagePlusPct] = 20 * tier;
                extraStats[Stat.MonsterDroppedItemQuantityPlusPct] = 25 * tier;
                extraStats[Stat.MonsterDroppedItemRarityPlusPct] = 25 * tier;
            }
            if (StatCatalog.IsClientId(Stat.MonsterIsInAfflictionFog)) extraStats[Stat.MonsterIsInAfflictionFog] = 1;
            if (StatCatalog.IsClientId(Stat.IsInAfflictionFog)) extraStats[Stat.IsInAfflictionFog] = 1;
            var extra = new MonsterModSet([], [], new MonsterModEffects(extraStats));
            double a = (angleSeedBase + i) * 2.399963229728653;
            int radius = isPod ? Math.Max(2, (int)Math.Round((6 + rng.Next(10)) * podRadiusScale)) : 26 + rng.Next(24);
            var at = player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(a) * radius),
                centre.Y + (int)Math.Round(Math.Sin(a) * radius)));
            if (!player.Layout.WalkableFor(at.X, at.Y, 1)) at = centre;
            await SpawnMonster(player, variety, level, rarity, at.X, at.Y,
                mods: rolledMods, extraMods: extra, unrisen: false, bulk: true, log: GameServer.Core.Diagnostics.ServerTrace.Packets,
                ownedCurrent: () => _context.Lifetime.IsActive && Current(player) && IsActive(state),
                owned: (spawnedId, monster) =>
                {
                    monster.Aggro = true;
                    lock (state)
                    {
                        if (state.Stage != MirrorStage.Active) return;
                        state.Monsters.Add(spawnedId);
                        _spawnedByMirror.AddOrUpdate(monster, MirrorSpawn);
                        if (isPod) state.PodSpawned++;
                        else state.Spawned++;
                        if (boss is not null)
                        {
                            state.SpawnedBosses.Add(boss);
                            state.Bosses[spawnedId] = boss;
                        }
                        spawnedAny = true;
                    }
                });
        }
        if (spawnedAny)
            lock (state) SaveLocked(player, state);
    }

    static readonly string[] OwnerFlags = ["IsMapOwner"], NoFlags = [];

    /// <summary>Grants the client's IsMapOwner flag to the map owner when an eligible Delirium mirror area is active
    /// so the HUD shows the Delirium fast-forward button even when no other owner-flagged encounter spawned.</summary>
    public IReadOnlyList<string> QuestFlags(Player player) =>
        IsEligibleMap(player) && !IsDeliriousMap(player) && (MapRunOf(player)?.Owner is not { Length: > 0 } owner
            || string.Equals(owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
            ? OwnerFlags : NoFlags;
}
