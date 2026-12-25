using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Ritual;

/// <summary>
/// An instance's Ritual: campaign &amp; map placement, guards, tied monsters, circular arena containment, revived waves,
/// combat daemons, Tribute calculation (with Atlas &amp; Scarab modifiers), Blood-filled Vessel capture/injection,
/// Favour window progression, and multiplayer/re-entry replay.
/// </summary>
public sealed class RitualEncounter
{
    public const string InteractableType = "Metadata/Terrain/Leagues/Ritual/RitualRuneInteractable";
    public const string ObjectType = "Metadata/Terrain/Leagues/Ritual/RitualRuneObject";
    public const string LightType = "Metadata/Terrain/Leagues/Ritual/RitualRuneLight";
    public const string PoolType = "Metadata/Terrain/Leagues/Ritual/BloodPool";
    public const string BlockerType = "Metadata/Terrain/Leagues/Ritual/RitualBlocker";
    public const string VesselsContentKey = "ritual.vessels";
    const string MapOwnerFlag = "IsMapOwner";
    const string RitualFoundFlag = "RitualFound",
        RitualProgress1Flag = "RitualFightInProgress1",
        RitualProgress2Flag = "RitualFightInProgress2",
        RitualProgress3Flag = "RitualFightInProgress3";

    /// <summary>An altar's state, as 0x165 carries it: 0 inactive, 1 ready, 2 running, 3 done.</summary>
    public const int Inactive = 0, Ready = 1, Running = 2, Done = 3;

    /// <summary>Wildwood Wisp blessing radius in grid cells: client <c>wisp_zone.ao</c> (<c>pixieDust_U.mat</c> /
    /// <c>skybeam_Update.mat</c> <c>DEBUG RADIUS = 325.0</c> cm) ÷ <see cref="RitualTables.Cell"/> = 29.9 cells.</summary>
    public const double WispBlessingRadiusCells = 30.0;
    public const int WispTributeBonusPct = 100;

    const uint RollSalt = 0x52697475;
    const double ScanSeconds = 0.5;
    const double RevealSeconds = 0.25;
    const ushort WispMoveSkillId = 0x2909;
    const ushort ColdBeamSkillId = 0x4000, DeathlyChillBuffRow = 1711;
    const ushort GoldenShowerSkillId = 0x4001, GamblersGreedBuffRow = 1750;
    const int GoldenShowerEffect = 6838;
    const double DaemonHazardRadius = 12.0;
    const double WispFirstMoveDelaySeconds = 1.5;
    static readonly string[] OwnerFlags = [MapOwnerFlag], NoFlags = [];

    public sealed class CorpseReward(ItemCatalog.BaseType item, int monsterRow)
    {
        public ItemCatalog.BaseType Item { get; } = item;
        public int MonsterRow { get; } = monsterRow;
        public SpawnedMonster? Monster;
        public bool Defeated;
    }

    public sealed class Altar
    {
        public required (int X, int Y) Cell;
        public required float Rotation;
        public required RitualTables.Rune Rune;
        public required List<List<int>> Guards;
        public uint Interactable, Object, Light;
        public int State;
        public bool Shown;
        public bool Bottled;
        public readonly HashSet<uint> Tied = [];
        public readonly HashSet<uint> Dead = [];
        public readonly List<CorpseReward> CorpseRewards = [];
        public readonly List<(string Path, MonsterRarity Rarity)> Credit = [];
        public readonly List<uint> Pools = [];
        public readonly List<(uint Pool, double At)> Faded = [];
        /// <summary>Loot of this altar's run monsters, held until its run ends (<see cref="OnDrops"/>).</summary>
        public readonly List<ItemDrops.Drop> HeldLoot = [];
        /// <summary>True once <see cref="ReleaseHeldLoot"/> has drained <see cref="HeldLoot"/>, so late drops fall directly.</summary>
        public bool LootReleased;
    }

    public sealed class Revived
    {
        public required string Path;
        public required MonsterRarity Rarity;
        public required int N;
    }

    public sealed class Wave
    {
        public required double At;
        public int Spawned;
        public readonly List<uint> Ids = [];
    }

    public sealed class Run
    {
        public required int Altar;
        public required double StartedAt;
        public required List<Revived> Monsters;
        public required List<(double X, double Y)> Order;
        public required Random Rng;
        internal RitualArena Arena = null!;
        public int Next;
        public readonly List<Wave> Waves = [];
        public readonly Dictionary<uint, Revived> Alive = [];
        // Retained SpawnedMonster refs so shattered or removed corpses still preserve the death snapshot.
        public readonly Dictionary<uint, SpawnedMonster> AliveEntities = [];
        public readonly List<uint> Daemons = [];
        public int DaemonsDue;
        public double NextHazardAt;
        internal ColdBeam? Beam;
        internal GoldenShower? Coins;
        public uint Wisp;
        public PlayerWalk? WispWalk;
        public double NextWispMoveAt;
        public readonly HashSet<uint> WispBlessed = [];
        // Reusable per-run scratch buffers (serialized under state.Gate) to avoid 30 Hz tick allocations.
        public readonly List<Player> WispClientsScratch = [];
        public readonly HashSet<uint> WispPresentScratch = [];
        public readonly List<uint> WispGoneScratch = [];
        public uint Blocker;
        public int Killed;

        public (int X, int Y)? WispPosition(double now) => Wisp != 0 ? WispWalk?.Position(now) : null;
    }

    internal sealed record GoldenShower(uint Id, (int X, int Y) Cell, double StartsAt, double EndsAt,
        IReadOnlyDictionary<uint, int> Stats)
    {
        public readonly object Holder = new();
        public readonly HashSet<Player> Affected = [];
    }

    internal sealed record ColdBeam(uint Id, (int X, int Y) Origin, double StartsAt, int Count, double Rotation,
        double DebuffSeconds, IReadOnlyDictionary<uint, int> Damage)
    {
        public readonly Dictionary<uint, double> NextDebuffAt = [];

        public bool Touches((int X, int Y) cell, double now)
        {
            if (now < StartsAt) return false;
            double x = cell.X - Origin.X, y = cell.Y - Origin.Y;
            double angle = Math.IEEERemainder(Math.Atan2(y, x) - (now - StartsAt) * Rotation, Math.Tau / Count);
            // shortcut: two-cell contact half-width until the beam bounds can be calibrated against the client.
            return Math.Abs(Math.Sin(angle)) * Math.Sqrt(x * x + y * y) <= 2;
        }
    }

    public sealed class State
    {
        public readonly List<Altar> Altars = [];
        public readonly Guid DeferredArea = Guid.NewGuid();
        public string Owner = "";
        public int Seed;
        public int Level;
        /// <summary>The rune's mod set for the area's spawns, resolved once in <see cref="Populate"/>: every altar shares
        /// one rune, so every spawn shares one set.</summary>
        public MonsterModSet? ModSet;
        public int Completed;
        public int Tribute;
        public int RerollsUsed;
        public uint ShopRevision;
        // Cached area/Atlas/Scarab stats for this instance.
        public int TributePct;
        public int TributeMorePct;           // Immutable Dogma: map_ritual_tribute_+%_final_from_atlas_keystone
        public int AstrolabeRewardPct;
        public int UniqueTributeMorePct;     // Answered Appeals: map_unique_monster_tribute_multiplier_final_+%
        public int AdditionalRerolls;        // map_ritual_additional_reward_rerolls
        public int FreeRerolls;              // map_ritual_number_of_free_rerolls
        public int RerollCostPctFinal;       // map_ritual_rewards_reroll_cost_+%_final
        public bool CannotReroll;            // map_ritual_cannot_reroll_rewards
        public bool VariableCosts;           // map_ritual_offered_rewards_have_additional_variable_cost
        public bool AllRewardsRevealed;      // map_ritual_all_rewards_revealed
        public int DeferCostPct;             // map_ritual_defer_reward_tribute_cost_+%
        public int DeferSoonerPct;           // map_ritual_deferred_rewards_are_offered_again_+%_sooner
        public int RewardCountPct;           // map_ritual_reward_count_+%
        public int SplinterStackPct;         // map_ritual_offered_ritual_splinter_reward_stack_size_+%
        public int FreeRerollRewardPermyriad;// map_ritual_offered_rewards_from_rerolls_have_permyriad_chance_to_cost_no_tribute
        public int SpawnSpeedPct;            // map_ritual_monster_spawning_speed_+%
        public int MaxAlivePct;              // map_ritual_maximum_monsters_alive_at_once_+%
        public int VesselDropChancePct;      // map_ritual_%_chance_to_drop_vessel_from_final_encounter
        public bool SpawnWisp;               // ritual_altars_spawn_wisp (ScarabRitual2)
        public int FaridunRewardPct;         // map_ritual_faridun_%_chance_faridun_reward (Mirage)
        public bool OpenedWithBloodVessel;
        public int VesselCount;
        public readonly List<(string Path, MonsterRarity Rarity)> VesselMonsters = [];

        public List<RitualFavours.Offer> Offers = [];
        public bool OwnerDeferredApplied;
        public readonly HashSet<uint> ShopSentTo = [];
        // Players the 0x0167 -> 0x0166 entry pair already went out to: via EnterMessages on re-entry /
        // join, via Placed on first entry, or via the Entered safety net on concurrent entry. The pair
        // carries no 0x00c0 stock; stock is sent only when the favour window opens (HandleOpen) or on
        // reroll for players who already received it.
        public readonly HashSet<uint> EntryPairSentTo = [];
        public double Now;
        public uint DirectionBeam;
        public double DirectionBeamUntil;
        public double ScanAt;
        internal int AnchorVersion = -1;
        internal GameArea? AnchorArea;
        internal readonly List<(uint Id, SpawnedMonster Monster)> Candidates = [];
        internal readonly List<uint> PendingDeaths = [];
        public double RevealAt;
        public Run? Run;
        public List<Revived> Revived = [];
        public readonly Dictionary<uint, (int Altar, string Path, MonsterRarity Rarity)> Tie = [];
        public readonly HashSet<uint> Mine = [];
        /// <summary>Every monster spawned by an active altar run, mapped to that altar's index for loot holding.</summary>
        public readonly ConcurrentDictionary<uint, int> MonsterAltar = new();
        public bool Done;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public GameArea? Area;
    }

    readonly ConditionalWeakTable<InstanceState, State> _states = new();
    readonly ConditionalWeakTable<SpawnedMonster, Func<Player, double, int>> _tributeSources = new();
    volatile bool _unloaded;

    public void Clear()
    {
        _unloaded = true;
        lock (_tributeSources)
        {
            foreach (var (monster, capture) in _tributeSources)
                Interlocked.CompareExchange(ref monster.CaptureRitualTribute, null, capture);
            _tributeSources.Clear();
        }
        foreach (var (_, state) in _states)
            if (state.Run?.Coins is { } shower)
                lock (shower.Affected)
                {
                    foreach (var peer in shower.Affected) RetireHeldDebuff(peer, shower.Holder);
                    shower.Affected.Clear();
                }
        _states.Clear();
    }

    public bool IsActivePause(Player player) =>
        player.Instance is { } instance && _states.TryGetValue(instance, out var state) && Volatile.Read(ref state.Run) is not null;

    public State? Of(Player player) => player.Instance is { } instance && _states.TryGetValue(instance, out var state) ? state : null;

    const string AllAltarsCompleteKey = "Ritual/AllAltarsComplete", AltarsKey = "Ritual/altars";
    public bool AllAltarsCompleted(Player player) =>
        player.Instance?.ContentState.ContainsKey(AllAltarsCompleteKey) == true
        || Of(player) is { Done: true, Altars.Count: > 0 };

    public bool IsOwner(Player player, State state) =>
        string.IsNullOrEmpty(state.Owner) || string.Equals(state.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    /// <summary>Grants <c>IsMapOwner</c> (QuestFlags 2020) to the instance owner so client Buy/Defer/Reroll buttons unlock.</summary>
    public IReadOnlyList<string> QuestFlags(Player player) =>
        Of(player) is { Altars.Count: > 0 } state && IsOwner(player, state) ? OwnerFlags : NoFlags;

    /// <summary>Applies <c>Stat.IsInRitual = 1</c> and active Wildwood Wisp tribute bonus while inside an active Ritual.</summary>
    public void ApplyStats(StatSheet sheet)
    {
        if (Of(sheet.Player) is not { } state || state.Run is not { } run) return;
        var altar = state.Altars[run.Altar];
        double now = AreaTime(sheet.Player);
        var pos = sheet.Player.Walk.Position(now);
        if (Distance(pos, altar.Cell) <= RitualTables.RadiusCells + 6)
            sheet.Add(Stat.IsInRitual, 1);
        if (IsWispBlessed(sheet.Player, run, pos, now))
            sheet.Add(Stat.RitualTributePlusPct, WispTributeBonusPct);
    }

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    public IEnumerable<Player> InstanceClients(Player player)
    {
        var members = InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance) && Current(c)).ToList();
        if (!members.Contains(player)) members.Insert(0, player);
        return members;
    }

    async Task Broadcast(Player player, byte[] message, string log)
    {
        var members = InstanceClients(player).ToList();
        for (int i = 0; i < members.Count; i++) await Send(members[i], message.ToArray(), i == 0 ? log : null);
    }

    // ---- Map Device Opening: Scarabs & Blood-filled Vessels ------------------------------------------------------------

    /// <summary>Handles <c>GameEvents.MapOpening</c>: claims <c>"Ritual"</c> content (silencing unhandled scarab warnings),
    /// validates and extracts up to 4 Blood-filled Vessels (<c>RitualFragment</c>), applies their Ritual stacking bonuses
    /// (+20% spawn speed, +20% max alive; +5% IIQ per vessel is already applied from <c>MapFragmentMods</c> row 247 by
    /// <see cref="MapRunCatalog.Of"/>), and forwards captured monsters to the map run.</summary>
    public void OnMapOpening(MapOpening request)
    {
        if (request.Opening is not { Area.UsesAtlas: true } opening || request.Campaign) return;
        var vessels = new List<RitualEncounterData>();
        bool hasRitualScarab = false;
        foreach (var slot in request.Slots)
        {
            if (slot.IsMap) continue;
            if (slot.BaseId.StartsWith("Metadata/Items/Scarabs/ScarabRitual", StringComparison.Ordinal))
                hasRitualScarab = true;
            if (slot.BaseId == RitualTables.BloodFilledVesselId)
                vessels.Add(slot.SourceItem?.RitualEncounter ?? new RitualEncounterData(opening.Area.Level, 0, []));
        }
        if (hasRitualScarab || vessels.Count > 0)
            request.HandledContent.Add("Ritual");
        if (vessels.Count == 0) return;

        // Blood-filled Vessels cannot open monsterless / boss-only arenas without natural monsters.
        if (opening.Mods.Get(Stat.DisplayMapNoMonsters) > 0 || opening.Mods.Get(Stat.MapMonstrousTreasureNoMonsters) > 0
            || (opening.Area.Id.Contains("Boss", StringComparison.OrdinalIgnoreCase)
                && !opening.Area.Id.StartsWith("MapWorlds", StringComparison.Ordinal)))
        {
            request.Opening = null;
            request.Reason = "Blood-filled Vessels cannot be used on this map.";
            return;
        }

        int n = Math.Min(4, vessels.Count);
        var mods = opening.Mods
            .WithFragmentStat(Stat.MapAreaContainsRituals, 1)
            .WithFragmentStat(Stat.MapRitualMonsterSpawningSpeedPlusPct, 20 * n)
            .WithFragmentStat(Stat.MapRitualMaximumMonstersAliveAtOncePlusPct, 20 * n);

        var content = opening.ContentData is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(opening.ContentData, StringComparer.Ordinal);
        content[VesselsContentKey] = JsonSerializer.Serialize(vessels.Take(n).ToList(), CharacterSaves.Opts);

        request.Opening = opening with
        {
            Mods = mods,
            ContentData = content,
        };
    }

    // ---- Roll & Placement (Maps + Retail Campaign Act 2) ---------------------------------------------------------------

    public static int? ForcedChance(string? setting) => LeagueChances.Forced(setting, "Ritual");

    static (int Count, int ForcedAltars, string Roll) Roll(AreaPopulated area, IReadOnlyDictionary<uint, int> stats, bool isMap)
    {
        var player = area.Player;
        var rng = new Random(unchecked(area.Seed ^ (int)RollSalt));
        // 1. Explicit test override: Game_LEAGUE_CHANCES=Ritual=N (works in both maps and campaign areas!).
        if (ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")) is int forced)
        {
            int c = forced >= 100 ? 1 : forced <= 0 ? 0 : rng.Next(100) < forced ? 1 : 0;
            return (c, 0, $"Game_LEAGUE_CHANCES {forced}%");
        }
        // 2. Retail 3.29 campaign integration: WorldAreas.ModsKeys -> MapActsRitualSpawn (Act 2 Northern Forest & Dread Thicket).
        int campaignForced = RitualTables.CampaignForcedAltars(player.Layout.Id);
        if (!isMap)
        {
            if (campaignForced > 0 && (CampaignForcedFlag(player.Layout.Id) is not { } usedFlag
                || !ClientHasQuestFlag(player, usedFlag)))
                return (1, campaignForced, "campaign MapActsRitualSpawn");
            return (0, 0, "campaign area without Ritual");
        }
        // 3. Map roll via native ExtraTerrainFeatures.LeagueCount (handles WorldAreaLeagueChances, Atlas, Scarabs, Secular Focus).
        AreaInfo info;
        try { info = AreaInfo.Load(GamePack.Default.TryRead, player.Layout.Id, area.Level); }
        catch (Exception e) when (e is ArgumentException or IOException or KeyNotFoundException)
        {
            return (0, 0, $"area row not read ({e.GetType().Name})");
        }
        var byId = stats.ToDictionary(s => (int)s.Key, s => s.Value);
        return (ExtraTerrainFeatures.LeagueCount(info with { Stats = byId, HardMode = LeagueFor(player).HardMode },
            new LevelRandom(unchecked((uint)area.Seed ^ RollSalt), false),
            LeagueChances.Ritual), 0, "the area's roll");
    }

    static string? CampaignForcedFlag(string areaId) => areaId switch
    {
        "1_2_8" => "ForcedRitualUsedNorthernForest",
        "1_2_13" => "ForcedRitualUsedDreadThicket",
        _ => null,
    };

    public string? Populate(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Instance is not { } instance) return "no instance";
        if (_states.TryGetValue(instance, out _)) return "the instance has its Ritual already";
        var layout = player.Layout;
        bool forcedValdo = MapRunOf(player) is { Atlas: false } map
            && map.Mods.Get(Stat.MapAreaContainsRituals) > 0;
        if (!forcedValdo && !AllowsRandomLeagueEncounters(player)) return "random league encounters disabled for area";
        if (layout.Walkable is null || !RitualTables.Loaded) return "no walk map or no Ritual tables";

        bool isMap = MapDevices.IsMapArea(layout.Hash);
        var stats = instance.KeptAreaStats ?? AreaLeagueStats(player) ?? new Dictionary<uint, int>();
        int S(uint name) => stats.GetValueOrDefault(name);

        // Extract any Blood-filled Vessels attached to this map run.
        List<RitualEncounterData> vessels = [];
        if (instance.Map?.ContentData is { } cd && cd.TryGetValue(VesselsContentKey, out string? vJson) && !string.IsNullOrWhiteSpace(vJson))
        {
            try { vessels = JsonSerializer.Deserialize<List<RitualEncounterData>>(vJson, CharacterSaves.Opts) ?? []; }
            catch (JsonException) { }
        }

        var (count, forcedAltars, roll) = forcedValdo
            ? (1, 0, "Valdo map modifier")
            : Roll(area, stats, isMap);
        if (vessels.Count > 0 && count < 1) (count, roll) = (1, "Blood-filled Vessel");
        if (count < 1) return $"the roll gave none ({roll})";

        var rng = new Random(area.Seed ^ (int)RollSalt);
        int level = Math.Clamp((int)area.Level, 1, 100);
        var (lo, hi) = RitualTables.AltarRange(level);
        if (forcedAltars > 0) (lo, hi) = (forcedAltars, forcedAltars);
        else if (S(Stat.MapRitualEncounterCountIsFour) > 0) (lo, hi) = (4, 4);
        else if (S(Stat.MapForcedRitualSpawns) > 0) (lo, hi) = (S(Stat.MapForcedRitualSpawns), S(Stat.MapForcedRitualSpawns));

        var rune = RitualTables.PickRune(level, rng, S(Stat.MapRitualUberRuneTypeWeightingPlusPct), isMap);
        if (rune is null) return "no rune for the level";

        var taken = area.Taken.ToList();
        int wanted = rng.Next(lo, hi + 1);
        var cells = new List<(int X, int Y)>();
        bool atArrival = Environment.GetEnvironmentVariable("Game_ENCOUNTERS_AT_ARRIVAL") == "1";
        for (int attempt = 0; attempt < wanted * 24 && cells.Count < wanted; attempt++)
        {
            (int X, int Y)? at;
            // With Game_ENCOUNTERS_AT_ARRIVAL=1, EncounterSpot pins every call near spawn; use it for the first altar
            // and sample open walkable cells across the map for the remaining altars so all 3-4 place in <5 ms.
            if (atArrival && cells.Count > 0)
            {
                int rx = rng.Next(8, Math.Max(9, layout.GridW - 8));
                int ry = rng.Next(8, Math.Max(9, layout.GridH - 8));
                at = layout.WalkableFor(rx, ry, 2) ? (rx, ry) : null;
            }
            else
            {
                // The cached sites: PopulationSites computes them at most once per AreaPopulated, so the retry loop no
                // longer runs a full-map search on every attempt.
                at = AreaPopulation.EncounterSpot(area, taken, rng);
                if (at is null) break;
            }
            if (at is not { } spot) continue;
            double apart = attempt < wanted * 12 ? RitualTables.SpacingMin : 2 * RitualTables.RadiusCells;
            if (cells.Any(c => Distance(c, spot) < apart)) continue;
            cells.Add(spot);
            taken.Add(spot);
        }
        if (cells.Count == 0) return "no open ground for an altar";

        string owner = instance.Map?.Owner is { Length: > 0 } mapOwner ? mapOwner : CharacterName(player);
        bool immutableDogma = S(Stat.AtlasKeystoneImmutableDogma) != 0;
        bool arbitraryTenets = S(Stat.AtlasKeystoneArbitraryTenets) != 0;
        int astrolabeTier = S(Stat.MapAstrolabeRitualMonsterRewardAndDifficulty) * S(Stat.MapAtlasMissionNumCompletedMapsInRegion);
        // Use the existing Runic Astrolabe tuning for each completed Shaped Region map.
        int astrolabeRewardPct = astrolabeTier * 25;
        var modSet = RitualTables.RuneModSet(rune, level);
        if (astrolabeTier > 0)
        {
            var baseMods = modSet ?? MonsterModSet.None;
            modSet = baseMods with
            {
                Effects = baseMods.Effects
                    .Plus(MonsterModCatalog.EncounterLifeStat, astrolabeTier * 30)
                    .Plus(Stat.DamagePlusPct, astrolabeTier * 20)
                    .Plus(Stat.BaseItemFoundQuantityPlusPct, astrolabeRewardPct)
                    .Plus(Stat.BaseItemFoundRarityPlusPct, astrolabeRewardPct),
            };
        }
        var state = new State
        {
            Owner = owner,
            Seed = area.Seed,
            Level = level,
            ModSet = modSet,
            AstrolabeRewardPct = astrolabeRewardPct,
            TributePct = S(Stat.MapRitualTributePlusPct),
            TributeMorePct = S(Stat.MapRitualTributePlusPctFinalFromAtlasKeystone) + (immutableDogma ? 100 : 0),
            UniqueTributeMorePct = S(Stat.MapUniqueMonsterTributeMultiplierFinalPlusPct),
            AdditionalRerolls = S(Stat.MapRitualAdditionalRewardRerolls),
            FreeRerolls = S(Stat.MapRitualNumberOfFreeRerolls),
            RerollCostPctFinal = S(Stat.MapRitualRewardsRerollCostPlusPctFinal),
            CannotReroll = S(Stat.MapRitualCannotRerollRewards) != 0 || immutableDogma,
            VariableCosts = S(Stat.MapRitualOfferedRewardsHaveAdditionalVariableCost) != 0 || arbitraryTenets,
            AllRewardsRevealed = S(Stat.MapRitualAllRewardsRevealed) != 0,
            DeferCostPct = S(Stat.MapRitualDeferRewardTributeCostPlusPct),
            DeferSoonerPct = S(Stat.MapRitualDeferredRewardsAreOfferedAgainPlusPctSooner),
            RewardCountPct = S(Stat.MapRitualRewardCountPlusPct),
            SplinterStackPct = S(Stat.MapRitualOfferedRitualSplinterRewardStackSizePlusPct),
            FreeRerollRewardPermyriad = S(Stat.MapRitualOfferedRewardsFromRerollsHavePermyriadChanceToCostNoTribute),
            SpawnSpeedPct = S(Stat.MapRitualMonsterSpawningSpeedPlusPct),
            MaxAlivePct = S(Stat.MapRitualMaximumMonstersAliveAtOncePlusPct),
            VesselDropChancePct = S(Stat.MapRitualPctChanceToDropVesselFromFinalEncounter),
            SpawnWisp = S(Stat.RitualAltarsSpawnWisp) > 0,
            FaridunRewardPct = Math.Clamp(S(Stat.MapRitualFaridunPctChanceFaridunReward), 0, 100),
            OpenedWithBloodVessel = vessels.Count > 0,
            VesselCount = vessels.Count,
            Area = player.Area,
        };

        // Resolve captured Blood-filled Vessel monsters by MonsterVarieties HASH16.
        if (vessels.Count > 0)
        {
            var byHash16 = new Dictionary<ushort, MonsterCatalog.Variety>();
            var mvRows = ClientTables.TableOrEmpty("MonsterVarieties");
            for (int r = 0; r < mvRows.Count && r < Monsters.All.Count; r++)
                if (mvRows[r].IntOrNull("HASH16") is int h16 && Monsters.All[r] is { Supported: true } mv)
                    byHash16.TryAdd((ushort)h16, mv);
            foreach (var v in vessels)
                foreach (var m in v.Monsters)
                    if (byHash16.TryGetValue(m.VarietyHash, out var variety))
                        for (int c = 0; c < m.Count; c++)
                            state.VesselMonsters.Add((variety.Id, m.SavedRarity is byte rarity
                                && Enum.IsDefined((MonsterRarity)rarity) ? (MonsterRarity)rarity : MonsterRarity.Normal));
        }

        foreach (var cell in cells) state.Altars.Add(MakeAltar(cell, rune, level, rng));
        // Where the altars stand, kept with the instance's other encounters ("Ambush/boxes", "Essence/monoliths"): a JSON
        // array of { X, Y } cells, absent in instances made before it was written. A Mirage's region takes them in, so all
        // of them stand inside it, as in 3.30 (3.28's Favour multiplier for the altars a Mirage left out is not needed).
        instance.ContentState[AltarsKey] = JsonSerializer.Serialize(cells.Select(c => new { c.X, c.Y }));
        int extraCorpses = S(Stat.MapRitualXAdditionalItemisedCorpsesEncountered);
        if (extraCorpses > 0)
        {
            var catalog = ItemsFor(player);
            var corpses = new List<(ItemCatalog.BaseType Item, int MonsterRow)>();
            foreach (var row in ClientTables.TableOrEmpty("ItemisedCorpse"))
            {
                int monster = row.Int("MonsterVariety");
                if (catalog.Row(row.Int("BaseItem")) is { Supported: true } item && item.DropLevel <= level
                    && (uint)monster < (uint)Monsters.All.Count && Monsters.All[monster].Supported)
                    corpses.Add((item, monster));
            }
            if (corpses.Count > 0)
                foreach (var altar in state.Altars)
                    for (int i = 0; i < extraCorpses; i++)
                    {
                        var (item, monster) = corpses[rng.Next(corpses.Count)];
                        altar.CorpseRewards.Add(new(item, monster));
                    }
        }
        bool isOwner = IsOwner(player, state);
        if (isOwner)
        {
            RitualFavours.AdvanceDeferredArea(state.Owner);
            state.OwnerDeferredApplied = true;
        }
        RitualFavours.EnsureOffers(player, state, includeDeferred: isOwner);
        _states.AddOrUpdate(instance, state);
        Console.WriteLine($"[ritual] {layout.Id}: {roll} gave {count}; level {level}, {state.Altars.Count} altar(s), rune {rune.Id}, offers {state.Offers.Count}"
            + (state.VesselCount > 0 ? $", {state.VesselCount} vessel(s) ({state.VesselMonsters.Count} captured monsters)" : ""));
        return null;
    }

    public IEnumerable<(string Log, byte[] Message)> EnterMessages(Player player)
    {
        if (Of(player) is not { Altars.Count: > 0 } state) return [];
        // Re-entry / join: the state already exists when SendPlayer gathers this list, so the pair goes
        // out here. Mark it so Placed / Entered do not send it again for this player.
        // EnterMessages runs on the joiner's connection, Placed on the populating one: the set is shared, so lock it.
        lock (state.EntryPairSentTo) state.EntryPairSentTo.Add(player.Id);
        return Entry(state);
    }

    static (string Log, byte[] Message)[] Entry(State state)
    {
        int tribute = state.Tribute;
        int completed = state.Completed;
        int altars = state.Altars.Count;
        return
        [
            ($"0x167 Ritual tribute {tribute}", RitualWire.Tribute(tribute)),
            ($"0x166 Ritual favours ({completed}/{altars} done)",
                RitualWire.Favours(tribute, state.RerollsUsed, RitualFavours.BuildRows(state), altars, completed)),
        ];
    }

    public async Task Placed(Player player)
    {
        if (Of(player) is not { } state) return;
        // AreaPopulated runs after SendPlayer, so flush transient AreaQuestFlags (IsMapOwner) for the owner now.
        if (IsOwner(player, state))
            await SendPlayerQuestFlags(player, "0x02bc player quest flags (Ritual owner)");
        await RitualFavours.SyncSavedRewardsInventory(player);
        // First entry only: SendPlayer gathered EnterMessages before PopulateArea created the state, so
        // Entry sent nothing. Send the official pair (0x0167 -> 0x0166, once each) here, without the
        // 0x00c0 stock. Placed runs only when Populate creates the state, so on re-entry / join this
        // never runs; the Add guard is a second lock against a double send.
        bool first;
        lock (state.EntryPairSentTo) first = state.EntryPairSentTo.Add(player.Id);
        if (first)
            foreach (var (log, message) in Entry(state))
                await Send(player, message, log);
    }

    static Altar MakeAltar((int X, int Y) cell, RitualTables.Rune rune, int level, Random rng)
    {
        var pool = RitualTables.GuardPacks(level);
        var guards = new List<List<int>>();
        int packs = pool.Count == 0 ? 0 : rng.Next(RitualTables.GuardPacksMin, RitualTables.GuardPacksMax + 1);
        for (int g = 0; g < packs; g++) guards.Add(RitualTables.RollPack(pool[rng.Next(pool.Count)], rng));
        return new Altar { Cell = cell, Rotation = (float)(rng.NextDouble() * Math.Tau), Rune = rune, Guards = guards };
    }

    // ---- Entering & Re-entry Replay ------------------------------------------------------------------------------------

    public async Task Leaving(Player player)
    {
        if (Of(player) is not { } state) return;
        lock (state.EntryPairSentTo) state.EntryPairSentTo.Remove(player.Id);
        lock (state.ShopSentTo) state.ShopSentTo.Remove(player.Id);
        if (state.Run is null) return;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Run?.Coins is { } shower) await ReleaseShower(player, shower);
            if (state.Run is { } run && !HasLivingParticipant(player, state.Altars[run.Altar], player))
                await Finish(player, state, run, failed: true);
        }
        finally { state.Gate.Release(); }
    }

    bool HasLivingParticipant(Player player, Altar altar, Player? leaving = null) =>
        InstanceClients(player).Any(p => p != leaving && Current(p) && p.PlayerLife > 0
            && Distance(p.Walk.Position(AreaTime(p)), altar.Cell) <= RitualTables.RadiusCells);

    public async Task Entered(Player player)
    {
        if (Of(player) is not { } state || !Current(player)) return;
        await state.Gate.WaitAsync();
        try
        {
            await Sync(player, state);
            if (IsOwner(player, state) && !state.OwnerDeferredApplied)
                await RitualFavours.ApplyOwnerDeferredAsync(player, state, this);
            await RitualFavours.SyncSavedRewardsInventory(player);
            // Safety net only (e.g. concurrent co-op join before Populate published state): send the
            // entry pair (0x0167 -> 0x0166, without 0x00c0 stock) if this player got neither the pair
            // nor a previous shop state.
            bool hasShop;
            lock (state.ShopSentTo) hasShop = state.ShopSentTo.Contains(player.Id);
            bool needPair;
            lock (state.EntryPairSentTo)
                needPair = !hasShop && state.EntryPairSentTo.Add(player.Id);
            if (needPair)
                foreach (var (log, message) in Entry(state))
                    await Send(player, message, log);
            foreach (var altar in state.Altars)
                if (altar.Shown && altar.Interactable != 0 && altar.State >= Ready)
                    await Send(player, RitualWire.AltarState(altar.Interactable, altar.Cell, altar.State),
                        $"0x165 Ritual altar 0x{altar.Interactable:x} state {altar.State}");
            if (state.Run is { } run)
            {
                var runningAltar = state.Altars[run.Altar];
                player.SetRingBlocker(run.Blocker, runningAltar.Cell.X, runningAltar.Cell.Y, RitualTables.RadiusCells);
                if (runningAltar.Rune.Environment is int env)
                {
                    AreaEnvironments.EnsureState(player, "ritual", ((ushort)env, 0f));
                    await AreaEnvironments.Sync(player, $"0xdf Ritual environment {env} on");
                }
                if (run.Wisp != 0 && run.WispWalk is { } wispWalk)
                {
                    double areaNow = AreaTime(player);
                    if (PlayerNearWisp(player, player.Walk.Position(areaNow), wispWalk.Position(areaNow)))
                    {
                        run.WispBlessed.Add(player.Id);
                        player.Area.Buffs.Keep(player.Id, new(RitualTables.WispBuffRow, run.Wisp));
                    }
                    else
                    {
                        run.WispBlessed.Remove(player.Id);
                        player.Area.Buffs.ClearRow(player.Id, RitualTables.WispBuffRow);
                    }
                    await SendCharacterStats(player, PlayerStatChange.Build);
                }
            }
            else
            {
                player.Area.Buffs.ClearRow(player.Id, RitualTables.WispBuffRow);
            }
            await SyncRitualProgressFlags(player, state);
        }
        finally { state.Gate.Release(); }
    }

    async Task Sync(Player player, State state)
    {
        if (ReferenceEquals(state.Area, player.Area)) return;
        bool again = state.Area is not null;
        state.Area = player.Area;
        if (!again) return;
        foreach (var altar in state.Altars)
        {
            if (!altar.Shown || altar.Interactable == 0) continue;
            await CreateAltar(player, altar);
            foreach (uint pool in altar.Pools.Concat(altar.Faded.Select(f => f.Pool)))
                await CreatePool(player, altar, pool, altar.Cell);
        }
        foreach (var (id, (k, _, _)) in state.Tie.Where(t => !MonsterShown(player, t.Key)).ToList())
        {
            state.Tie.Remove(id);
            state.PendingDeaths.Remove(id);
            state.Altars[k].Tied.Remove(id);
            state.Altars[k].Dead.Remove(id);
        }
        if (state.Run is { } run)
        {
            foreach (uint id in run.Alive.Keys.Where(id => !MonsterShown(player, id)).ToList())
            {
                run.Alive.Remove(id);
                run.AliveEntities.Remove(id);
            }
            run.Daemons.Clear();
            if (run.Coins is { } coins)
            {
                await ReleaseShower(coins);
                run.Coins = null;
                run.DaemonsDue = 0;
                run.NextHazardAt = 0;
            }
            if (run.Beam is not null)
            {
                run.Beam = null;
                run.DaemonsDue = 0;
                run.NextHazardAt = 0;
            }
            double areaNow = AreaTime(player);
            var wispCell = run.WispWalk?.Position(areaNow) ?? state.Altars[run.Altar].Cell;
            ClearWispBlessings(player, run);
            await SpawnWisp(player, state, run, wispCell);
            await UpdateWispBlessings(player, run, areaNow);
            await Create(player, run.Blocker, BlockerType, RitualWire.Blocker(state.Altars[run.Altar].Cell, RitualTables.RadiusCells),
                $"0x2bb Ritual blocker 0x{run.Blocker:x}");
        }
    }

    // ---- Tick ----------------------------------------------------------------------------------------------------------

    public async Task Advance(Player runner, double seconds)
    {
        if (runner.Paused || Of(runner) is not { Altars.Count: > 0 } state || !IsMonsterRunner(runner) || !Current(runner)) return;
        if (!await state.Gate.WaitAsync(0)) return;
        try
        {
            if (!Current(runner)) return;
            state.Now += Math.Max(0, seconds);
            if (state.DirectionBeam != 0 && state.Now >= state.DirectionBeamUntil)
                await ClearDirectionBeam(runner, state);
            if (state.Done) return;
            await Sync(runner, state);
            double now = AreaTime(runner);
            if (state.Now >= state.RevealAt && HasUnshownAltar(state.Altars))
            {
                state.RevealAt = state.Now + RevealSeconds;
                var runnerPos = runner.Walk.Position(now);
                for (int k = 0; k < state.Altars.Count; k++)
                {
                    var altar = state.Altars[k];
                    if (!altar.Shown && (Distance(runnerPos, altar.Cell) <= RitualTables.RevealDistance
                        || AnyPeerNear(runner, altar.Cell, RitualTables.RevealDistance)))
                        await Reveal(runner, state, k);
                }
            }
            await Deaths(runner, state);
            for (int k = 0; k < state.Altars.Count; k++)
                if (state.Altars[k].State == Inactive && state.Altars[k].Shown) await CheckReady(runner, state, k);
            if (state.Run is { } run) await RunStep(runner, state, run);
        }
        finally { state.Gate.Release(); }
    }

    static bool HasUnshownAltar(List<Altar> altars)
    {
        for (int i = 0; i < altars.Count; i++)
            if (!altars[i].Shown) return true;
        return false;
    }

    static bool HasShownInactiveAltar(List<Altar> altars)
    {
        for (int i = 0; i < altars.Count; i++)
        {
            var altar = altars[i];
            if (altar.State == Inactive && altar.Shown) return true;
        }
        return false;
    }

    static bool AnyPeerNear(Player runner, (int X, int Y) cell, double maxDistance)
    {
        foreach (var entry in InGame)
        {
            var c = entry.Key;
            if (ReferenceEquals(c, runner) || !c.HasClient || !ReferenceEquals(c.Instance, runner.Instance) || !Current(c)) continue;
            if (Distance(c.Walk.Position(AreaTime(c)), cell) <= maxDistance) return true;
        }
        return false;
    }

    async Task Reveal(Player player, State state, int k)
    {
        var altar = state.Altars[k];
        altar.Shown = true;
        if (!InMap(player.Layout, altar.Cell))
        {
            Console.WriteLine($"[ritual] altar at {altar.Cell} is outside {player.Layout.Id}'s grid; not sent");
            altar.State = Done;
            return;
        }
        altar.Interactable = player.TakeObjectId();
        altar.Object = player.TakeObjectId();
        altar.Light = player.TakeObjectId();
        await CreateAltar(player, altar);
        await SpawnGuards(player, state, k);

        // Campaign & tutorial quest flags on first Ritual sight (all clients in instance).
        foreach (var peer in InstanceClients(player))
        {
            var flags = new List<string>();
            if (!ClientHasQuestFlag(peer, RitualFoundFlag)) flags.Add(RitualFoundFlag);
            if (!ClientHasQuestFlag(peer, "RitualAltarSeen")) flags.Add("RitualAltarSeen");
            if (!ClientHasQuestFlag(peer, RitualProgress1Flag)) flags.Add(RitualProgress1Flag);
            if (CampaignForcedFlag(player.Layout.Id) is { } usedFlag && !ClientHasQuestFlag(peer, usedFlag))
                flags.Add(usedFlag);
            if (flags.Count > 0) await SetQuestFlags(peer, flags);
        }
    }

    static async Task SyncRitualProgressFlags(Player peer, State state)
    {
        if (!Current(peer)) return;
        bool anyShown = false, anyInactive = false, anyReady = false, anyRunning = state.Run is not null;
        for (int i = 0; i < state.Altars.Count; i++)
        {
            var a = state.Altars[i];
            if (!a.Shown) continue;
            anyShown = true;
            if (a.State == Inactive) anyInactive = true;
            else if (a.State == Ready) anyReady = true;
            else if (a.State == Running) anyRunning = true;
        }
        List<string>? toSet = null, toClear = null;
        if (anyShown && !ClientHasQuestFlag(peer, RitualFoundFlag)) (toSet ??= []).Add(RitualFoundFlag);
        if (anyInactive) { if (!ClientHasQuestFlag(peer, RitualProgress1Flag)) (toSet ??= []).Add(RitualProgress1Flag); }
        else if (ClientHasQuestFlag(peer, RitualProgress1Flag)) (toClear ??= []).Add(RitualProgress1Flag);
        if (anyReady) { if (!ClientHasQuestFlag(peer, RitualProgress2Flag)) (toSet ??= []).Add(RitualProgress2Flag); }
        else if (ClientHasQuestFlag(peer, RitualProgress2Flag)) (toClear ??= []).Add(RitualProgress2Flag);
        if (anyRunning) { if (!ClientHasQuestFlag(peer, RitualProgress3Flag)) (toSet ??= []).Add(RitualProgress3Flag); }
        else if (ClientHasQuestFlag(peer, RitualProgress3Flag)) (toClear ??= []).Add(RitualProgress3Flag);
        if (toClear is not null) await SetQuestFlags(peer, toClear, on: false);
        if (toSet is not null) await SetQuestFlags(peer, toSet);
    }

    static async Task CreateAltar(Player player, Altar altar)
    {
        float progress = Progress(altar);
        int enabled = altar.State is Ready or Done ? 1 : 0;
        await Create(player, altar.Interactable, InteractableType,
            RitualWire.Interactable(altar.Cell, altar.Rotation, altar.Rune.Row, progress, altar.State, enabled),
            $"0x2bb Ritual altar 0x{altar.Interactable:x} ({altar.Rune.Id}) at {altar.Cell}");
        await Create(player, altar.Object, ObjectType, RitualWire.Object(altar.Cell, altar.Rotation, altar.Rune.Row, progress, altar.State),
            $"0x2bb Ritual altar object 0x{altar.Object:x}");
        if (altar.Light != 0)
            await Create(player, altar.Light, LightType,
                RitualWire.Light(altar.Cell, altar.Rotation, altar.State, progress > 0 ? LightScale(progress) : null),
                $"0x2bb Ritual altar light 0x{altar.Light:x}");
    }

    static Task Create(Player player, uint id, string type, byte[] blob, string log) =>
        SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob), log,
            wake: (blob[0] & 0x02) == 0, awaitBirth: false);

    static async Task ClearDirectionBeam(Player player, State state)
    {
        if (state.DirectionBeam == 0) return;
        await SendWorldRemoval(player, state.DirectionBeam, "0x2bd Ritual direction beam");
        state.DirectionBeam = 0;
    }

    static Task CreatePool(Player player, Altar altar, uint pool, (int X, int Y) at) =>
        Create(player, pool, PoolType, RitualWire.Pool(at, 0, altar.Interactable), $"0x2bb Ritual BloodPool 0x{pool:x} for 0x{altar.Interactable:x}");

    async Task SpawnGuards(Player player, State state, int k)
    {
        var altar = state.Altars[k];
        if (altar.Guards.Count == 0) return;
        var layout = player.Layout;
        var rng = new Random(HashCode.Combine(state.Seed, altar.Cell.X, altar.Cell.Y, k));
        for (int p = 0; p < altar.Guards.Count; p++)
        {
            var pack = altar.Guards[p];
            (int X, int Y)? spot = null;
            for (int t = 0; t < 20 && spot is null; t++)
            {
                double a = rng.NextDouble() * Math.Tau;
                double r = RitualTables.GuardDistanceMin + rng.NextDouble() * (RitualTables.GuardDistanceMax - RitualTables.GuardDistanceMin);
                var c = ((int)Math.Round(altar.Cell.X + r * Math.Cos(a)), (int)Math.Round(altar.Cell.Y + r * Math.Sin(a)));
                if (Floor(layout, c)) spot = c;
            }
            if (spot is not { } at) continue;
            for (int m = 0; m < pack.Count; m++)
            {
                int row = pack[m];
                var c = Snap(layout, (at.X + rng.Next(-RitualTables.GuardScatter, RitualTables.GuardScatter + 1),
                    at.Y + rng.Next(-RitualTables.GuardScatter, RitualTables.GuardScatter + 1))) ?? at;
                var rarity = m == 0 && rng.Next(4) == 0 ? MonsterRarity.Magic : MonsterRarity.Normal;
                uint id = await Spawn(player, state, row, rarity, c, mine: false, rune: altar.Rune);
                if (id == 0) continue;
                state.Tie[id] = (k, Monsters.All[row].Id, rarity);
                altar.Tied.Add(id);
                state.PendingDeaths.Add(id);
            }
        }
        for (int i = 0; i < altar.CorpseRewards.Count; i++)
        {
            var reward = altar.CorpseRewards[i];
            double angle = rng.NextDouble() * Math.Tau;
            var proposed = ((int)Math.Round(altar.Cell.X + Math.Cos(angle) * RitualTables.GuardDistanceMin),
                (int)Math.Round(altar.Cell.Y + Math.Sin(angle) * RitualTables.GuardDistanceMin));
            var at = Snap(layout, proposed) ?? altar.Cell;
            var variety = Monsters.All[reward.MonsterRow];
            uint id = await SpawnEncounterMonster(player, variety, (byte)Math.Clamp(state.Level, 1, 100),
                MonsterRarity.Rare, at.Item1, at.Item2, state.ModSet ?? MonsterModSet.None, () => Current(player), spawned =>
                {
                    if (player.Area.Monsters.TryGetValue(spawned, out var monster)) reward.Monster = monster;
                });
            if (id == 0) continue;
            state.Tie[id] = (k, variety.Id, MonsterRarity.Rare);
            state.PendingDeaths.Add(id);
            altar.Tied.Add(id);
        }
    }

    static bool ExcludedVariety(string? id) =>
        string.IsNullOrEmpty(id)
        || HarbingerCatalog.IsManagedVariety(id)
        || id.StartsWith("Metadata/Monsters/LeagueBetrayal/", StringComparison.Ordinal)
        || id.Equals("Metadata/Monsters/Totems/BetrayalHealingTotem", StringComparison.Ordinal);

    static bool ExcludedMonster(SpawnedMonster m) =>
        m.Variety is null
        || m.NoRewards
        || m.ExcludedFromRemaining
        || m.LifePhases is not null
        || m.ScriptHeld
        || ExcludedVariety(m.Variety.Id);

    async Task Deaths(Player player, State state)
    {
        int radius = RitualTables.RadiusCells;
        if (state.Now >= state.ScanAt && HasShownInactiveAltar(state.Altars))
        {
            state.ScanAt = state.Now + ScanSeconds;
            // Movement is irrelevant: only the original anchor can bind a monster. Include
            // unrevealed altars and recheck hostility, revival and forgotten anchors on each scan.
            var area = player.Area;
            if (state.AnchorArea != area || state.AnchorVersion != area.MonstersVersion)
            {
                state.Candidates.Clear();
                foreach (var (id, monster) in area.Monsters)
                    foreach (var altar in state.Altars)
                    {
                        if (Math.Abs(monster.SpawnAnchor.X - altar.Cell.X) > radius
                            || Math.Abs(monster.SpawnAnchor.Y - altar.Cell.Y) > radius) continue;
                        state.Candidates.Add((id, monster));
                        break;
                    }
                state.AnchorArea = area;
                state.AnchorVersion = area.MonstersVersion;
            }
            foreach (var (id, m) in state.Candidates)
            {
                if (state.Tie.ContainsKey(id) || state.Mine.Contains(id) || m.Dead || m.Life == 0) continue;
                if (!m.Hostile || m.OwnerId is not null || m.SummonerId is not null || ExcludedMonster(m)) continue;
                int best = -1;
                double bestDistance = double.MaxValue;
                for (int k = 0; k < state.Altars.Count; k++)
                {
                    if (state.Altars[k].State != Inactive || !state.Altars[k].Shown) continue;
                    var cell = state.Altars[k].Cell;
                    if (Math.Abs(m.SpawnAnchor.X - cell.X) > radius || Math.Abs(m.SpawnAnchor.Y - cell.Y) > radius) continue;
                    double d = Distance(m.SpawnAnchor, cell);
                    if (d <= radius && d < bestDistance) (best, bestDistance) = (k, d);
                }
                if (best < 0 || m.Variety is not { } variety) continue;
                state.Tie[id] = (best, variety.Id, m.Rarity);
                state.Altars[best].Tied.Add(id);
                state.PendingDeaths.Add(id);
            }
        }
        List<(int Altar, string Path, MonsterRarity Rarity)>? died = null;
        var pending = state.PendingDeaths;
        int remaining = 0;
        for (int i = 0; i < pending.Count; i++)
        {
            uint id = pending[i];
            if (Alive(player, id)) { pending[remaining++] = id; continue; }
            var (k, path, rarity) = state.Tie[id];
            var altar = state.Altars[k];
            altar.Dead.Add(id);
            if (ExcludedVariety(path)) continue;
            if (player.Area.Monsters.TryGetValue(id, out var monster)
                && (ExcludedMonster(monster) || Distance(monster.Walk.Position(AreaTime(player)), altar.Cell) > radius))
                continue;
            (died ??= []).Add((k, path, rarity));
        }
        if (remaining < pending.Count) pending.RemoveRange(remaining, pending.Count - remaining);
        if (died is not null)
            foreach (var (k, path, rarity) in died) await Credit(player, state, k, path, rarity);

        bool revealCorpse = false;
        foreach (var altar in state.Altars)
            foreach (var reward in altar.CorpseRewards)
                if (!reward.Defeated && reward.Monster is { Dead: true, Life: 0 })
                {
                    reward.Defeated = true;
                    reward.Monster = null;
                    revealCorpse = true;
                }
        if (revealCorpse)
        {
            await RitualFavours.RevealForProgress(player, state, InstanceClients);
            await Broadcast(player, RitualWire.Favours(state.Tribute, state.RerollsUsed, RitualFavours.BuildRows(state),
                state.Altars.Count, state.Completed), "0x166 Ritual corpse favours");
        }
    }

    async Task Credit(Player player, State state, int k, string path, MonsterRarity rarity)
    {
        var altar = state.Altars[k];
        if (!ExcludedVariety(path)) altar.Credit.Add((path, rarity));
        if (!altar.Shown || altar.Interactable == 0) return;
        var rng = new Random(HashCode.Combine(state.Seed, altar.Cell.X, altar.Cell.Y, altar.Dead.Count));
        int radius = RitualTables.RadiusCells;
        for (int t = 0; t < 12; t++)
        {
            double a = rng.NextDouble() * Math.Tau, r = radius * Math.Sqrt(rng.NextDouble());
            var c = ((int)Math.Round(altar.Cell.X + r * Math.Cos(a)), (int)Math.Round(altar.Cell.Y + r * Math.Sin(a)));
            if (!Floor(player.Layout, c)) continue;
            uint pool = player.TakeObjectId();
            await Create(player, pool, PoolType, RitualWire.Pool(c, (float)(rng.NextDouble() * Math.Tau), altar.Interactable),
                $"0x2bb Ritual BloodPool 0x{pool:x} for 0x{altar.Interactable:x}");
            altar.Pools.Add(pool);
            break;
        }
        await SendWorldRecord(player, altar.Light, InstanceEntities.ComponentUpdate(altar.Light, RitualWire.LightPositioned,
            RitualWire.LightScale(LightScale(Progress(altar)))), $"0x2bc Ritual light 0x{altar.Light:x} scale", null);
    }

    async Task CheckReady(Player player, State state, int k)
    {
        var altar = state.Altars[k];
        if (altar.Dead.Count < altar.Tied.Count) return;
        foreach (uint id in altar.Tied)
            if (!altar.Dead.Contains(id)) return;
        if (altar.Tied.Count == 0 && altar.Credit.Count == 0) return;
        altar.State = Ready;
        await Broadcast(player, RitualWire.AltarState(altar.Interactable, altar.Cell, Ready), $"0x165 Ritual altar 0x{altar.Interactable:x} ready");
        await States(player, altar, 1, [1, 1], 1);
        foreach (var peer in InstanceClients(player))
            await SyncRitualProgressFlags(peer, state);
    }

    static async Task States(Player player, Altar altar, byte action, int[] interactable, int state)
    {
        await SendWorldRecord(player, altar.Interactable, InstanceEntities.ComponentUpdate(altar.Interactable,
            RitualWire.InteractableAction, [action]), "0x2bc Ritual interactable 07", null);
        await SendWorldRecord(player, altar.Interactable, InstanceEntities.StateMachineUpdate(altar.Interactable,
            RitualWire.InteractableStates, new StateMachineData(interactable, 0)), "0x2bc Ritual interactable states", null);
        await SendWorldRecord(player, altar.Object, InstanceEntities.StateMachineUpdate(altar.Object,
            RitualWire.ObjectStates, new StateMachineData([state], 0)), "0x2bc Ritual object states", null);
        if (altar.Light != 0)
            await SendWorldRecord(player, altar.Light, InstanceEntities.StateMachineUpdate(altar.Light,
                RitualWire.LightStates, new StateMachineData([state], 0)), "0x2bc Ritual light states", null);
    }

    // ---- Clicking an Altar (Start Ready OR Open Favours on Done) -------------------------------------------------------

    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (Of(player) is not { } state || state.Altars.FirstOrDefault(a => a.Interactable != 0 && a.Interactable == use.TargetId) is not { } altar)
            return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;

        // Clicking a completed altar opens the Ritual Favour window (0x007b kind 0x38 argB = 1).
        if (altar.State == Done)
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            await RitualFavours.HandleOpen(player, this, fromAltar: true);
            return true;
        }

        if (altar.State != Ready || state.Run is not null)
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            return true;
        }
        int size = QuestObjectTypes.Find(InteractableType)?.Size ?? 4;
        if (!TryBeginObjectWalk(player, requestedAt, altar.Cell.X, altar.Cell.Y, size, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                altar.Cell.X, altar.Cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player starts Ritual altar 0x{altar.Interactable:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s",
                still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (!PlayerWalk.InReach(stop, altar.Cell, size, player.Layout.Walkable)) return true;
            await state.Gate.WaitAsync();
            try
            {
                int k = state.Altars.IndexOf(altar);
                if (k >= 0 && altar.State == Ready && state.Run is null && !state.Done) await Start(player, state, k);
            }
            finally { state.Gate.Release(); }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    // ---- Ritual Vessel Bottling (C→S 0x0074 / 0x0079) ------------------------------------------------------------------

    static readonly byte[] CurrencyRows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory];

    public Task<bool> OnUseItemOnObject(Player player, byte[] message) =>
        message.Length != InstanceItems.UseItemOnObjectLength
            ? Task.FromResult(false)
            : BottleAltar(player, InstanceItems.ReadUseItemOnObject(message));

    public Task<bool> OnUseItemTypeOnObject(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemTypeOnObjectLength) return Task.FromResult(false);
        var req = InstanceItems.ReadUseItemTypeOnObject(message);
        if (Of(player) is not { } state || state.Altars.All(a => a.Interactable != req.TargetObjectId))
            return Task.FromResult(false);
        var items = ItemsOf(player);
        foreach (byte row in CurrencyRows)
            if (items.Items(row).FirstOrDefault(i => i.Item.TypeHash == req.TypeHash && items.RowOf(i.Id) == row) is { } stack)
                return BottleAltar(player, new(PlayerInventories.InventoryId(row), stack.Id, req.TargetObjectId));
        return Task.FromResult(true);
    }

    async Task<bool> BottleAltar(Player player, InstanceItems.UseItemOnObject use)
    {
        if (Of(player) is not { } state) return false;
        var altar = state.Altars.FirstOrDefault(a => a.Interactable != 0 && a.Interactable == use.TargetObjectId);
        if (altar is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        var items = ItemsOf(player);
        if (PlayerInventories.Row(use.InventoryId) is not byte row
            || items.Items(row).FirstOrDefault(i => i.Id == use.ItemId) is not { } stack
            || ItemsFor(player).ByHash(stack.Item.TypeHash) is not { Id: RitualTables.RitualVesselId })
            return false;
        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory))
            return true;

        await state.Gate.WaitAsync();
        try
        {
            if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (state.OpenedWithBloodVessel)
            {
                await Send(player, InstanceChat.ChatLine("Ritual Vessels cannot be used in a map opened with a Blood-filled Vessel"),
                    "0x0017 Ritual Vessel blocked (blood vessel map)");
                return true;
            }
            if (altar.State != Done)
            {
                await Send(player, InstanceChat.ChatLine("Ritual Vessels can only be used on a completed Ritual Altar"),
                    "0x0017 Ritual Vessel blocked (not done)");
                return true;
            }
            if (altar.Bottled)
            {
                await Send(player, InstanceChat.ChatLine("Ritual Vessels cannot be used on a Ritual Altar more than once"),
                    "0x0017 Ritual Vessel blocked (already bottled)");
                return true;
            }
            var vesselItem = BuildBloodFilledVessel(player, state, altar);
            if (vesselItem is null) return true;

            byte depositRow = row == PlayerInventories.ExpandedInventory && !ExpandedInventoryGranted(player)
                ? PlayerInventories.MainInventory : row;
            if (ExchangeVessel(items, row, stack, depositRow, vesselItem) is not { } result) return true;
            altar.Bottled = true;

            uint srcInvId = PlayerInventories.InventoryId(row);
            List<uint> removed = [stack.Id];
            List<InventoryItem> added = [];
            if (result.Consumed.Left is { } left) added.Add(left);
            if (result.Placed is { } placed && depositRow == row)
            {
                removed.AddRange(placed.RemovedIds);
                added.AddRange(placed.AddedItems);
            }
            if (result.Placed is null)
                await DropMadeItem(player, vesselItem, altar.Cell, "Ritual Vessel bottling");
            await Send(player, InstanceItems.InventoryChange(srcInvId, items.NextRevision(row), removed, added),
                "0x00bf Ritual Vessel bottled");
            if (result.Placed is { } other && depositRow != row)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(depositRow),
                    items.NextRevision(depositRow), other.RemovedIds, other.AddedItems),
                    "0x00bf Blood-filled Vessel (main)");
            await Send(player, InstanceItems.ItemUsed(stack.Item.TypeHash, srcInvId, stack.Id),
                $"0x0263 Ritual Vessel ({stack.Id}) used");
            await Send(player, InstanceChat.ChatLine("Captured the monsters of this Ritual Altar in a Blood-filled Vessel."),
                "0x0017 Ritual Vessel bottled chat");
        }
        finally { state.Gate.Release(); }
        return true;
    }

    // Consuming the last vessel frees its cell. Check space after consumption, in the same save as the
    // replacement. A null placement retains the ground-drop fallback for a full inventory.
    static (PlayerInventories.Consumption Consumed, PlayerInventories.Stacking? Placed)? ExchangeVessel(
        PlayerInventories items, byte row, InventoryItem stack, byte depositRow, Item vessel)
    {
        var vesselLimits = PlayerInventories.ResolveStackLimits(vessel, ShapeOf);
        return Saves.Atomically<(PlayerInventories.Consumption, PlayerInventories.Stacking?)?>(() =>
        {
            if (!items.Items(row).Contains(stack) || items.ConsumeOne(row, stack.Id) is not { } consumed) return null;
            if (!items.Fits(depositRow, vessel, ShapeOf, vesselLimits)) return (consumed, null);
            var placed = items.AddStacked(depositRow, vessel, ShapeOf, vesselLimits);
            if (placed.Left != 0) throw new InvalidOperationException("Blood-filled Vessel no longer fits");
            return (consumed, placed);
        });
    }

    static Item? BuildBloodFilledVessel(Player player, State state, Altar altar)
    {
        if (ItemsFor(player).Find(RitualTables.BloodFilledVesselId) is not { Supported: true } type) return null;
        var mvRows = ClientTables.TableOrEmpty("MonsterVarieties");
        var counts = new Dictionary<(ushort Hash, MonsterRarity Rarity), int>();
        foreach (var (path, rarity) in altar.Credit)
        {
            if (ExcludedVariety(path)) continue;
            if (Monsters.Find(path) is not { } variety || variety.Row < 0 || variety.Row >= mvRows.Count) continue;
            if (mvRows[variety.Row].IntOrNull("HASH16") is not int hash16) continue;
            var key = ((ushort)hash16, rarity);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        var monsters = counts
            .OrderByDescending(kv => kv.Value)
            .Take(16)
            .Select(kv => new RitualEncounterMonster(kv.Key.Hash, (ushort)Math.Clamp(kv.Value, 1, ushort.MaxValue))
                { SavedRarity = (byte)kv.Key.Rarity })
            .ToList();
        return ItemCatalog.Create(type) with
        {
            ItemLevel = (byte)Math.Clamp(state.Level, 1, 100),
            RitualEncounter = new RitualEncounterData(state.Level, player.Layout.Hash, monsters),
        };
    }

    static async Task DropMadeItem(Player player, Item item, (int X, int Y) at, string source)
    {
        var (x, y) = player.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? player.Layout.Near(at) : at;
        var ground = new WorldItemObject(x, y, item);
        uint id = player.Instance.Ground.Add(ground, player, shared: false);
        if (id == 0) return;
        await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), ground.Blob(justDropped: true)),
            $"0x02bb Blood-filled Vessel 0x{id:x} from {source} at ({x}, {y})", wake: true, awaitBirth: false);
    }

    // ---- Start, Step, Daemons & Finish ---------------------------------------------------------------------------------

    async Task Start(Player player, State state, int k)
    {
        var altar = state.Altars[k];
        var rng = new Random(HashCode.Combine(state.Seed, altar.Cell.X, altar.Cell.Y, state.Completed));
        var monsters = altar.Credit.Select(c => new Revived { Path = c.Path, Rarity = c.Rarity, N = 1 })
            .Concat(state.Revived.Select(m => new Revived { Path = m.Path, Rarity = m.Rarity, N = m.N + 1 }))
            .Concat(state.VesselMonsters.Select(v => new Revived { Path = v.Path, Rarity = v.Rarity, N = 1 }))
            // A Blood-filled Vessel or altar snapshot saved before the capture filter can still contain a Harbinger or Betrayal actor.
            .Where(m => !ExcludedVariety(m.Path))
            .ToList();
        Shuffle(monsters, rng);
        var locators = RitualTables.LocatorsOf(altar.Rune.Ao);
        var order = new List<(double X, double Y)>();
        foreach (string part in altar.Rune.Order)
        {
            var points = locators.Part(part).ToList();
            Shuffle(points, rng);
            order.AddRange(points);
        }
        if (order.Count == 0) order = locators.Outside.Count > 0 ? [.. locators.Outside] : [(0, 0)];
        altar.State = Running;
        var run = new Run
        {
            Altar = k,
            StartedAt = state.Now,
            Monsters = monsters,
            Order = order,
            Rng = rng,
            Blocker = player.TakeObjectId(),
            NextHazardAt = 2.5,
            Arena = new RitualArena(altar.Cell, RitualTables.RadiusCells),
        };
        run.Arena.Map(player.Layout, player.Walk.Position(AreaTime(player)));
        state.Run = run;
        state.Revived = [];
        // Bottled vessel monsters enter once on the first activated altar and revive normally via state.Revived on later altars.
        state.VesselMonsters.Clear();

        // Apply server-side circular arena containment ring, spawn the Wildwood Wisp (if Scarab active),
        // evaluate per-player Wisp proximity blessing, and refresh IsInRitual / RitualTributePlusPct stats.
        foreach (var peer in InstanceClients(player))
            peer.SetRingBlocker(run.Blocker, altar.Cell.X, altar.Cell.Y, RitualTables.RadiusCells);
        await SpawnWisp(player, state, run, altar.Cell);
        await UpdateWispBlessings(player, run, AreaTime(player), refreshStats: false);
        foreach (var peer in InstanceClients(player))
            await SendCharacterStats(peer, PlayerStatChange.Build);

        await Broadcast(player, RitualWire.AltarState(altar.Interactable, altar.Cell, Running), $"0x165 Ritual altar 0x{altar.Interactable:x} starts");
        if (altar.Rune.Environment is int env)
            await AreaEnvironments.Set(player, "ritual", (ushort)env, 0f, $"0xdf Ritual environment {env} on");
        await States(player, altar, 0, [2, 0], 2);
        await Create(player, run.Blocker, BlockerType, RitualWire.Blocker(altar.Cell, RitualTables.RadiusCells), $"0x2bb Ritual blocker 0x{run.Blocker:x}");
        foreach (var peer in InstanceClients(player))
            await SyncRitualProgressFlags(peer, state);
    }

    async Task RunStep(Player player, State state, Run run)
    {
        var altar = state.Altars[run.Altar];
        var layout = player.Layout;
        double t = state.Now - run.StartedAt;
        double areaNow = AreaTime(player);

        // The instance runner can be outside while a party member is still fighting.
        // Re-check on resumed ticks too, before spawning another wave after a death or portal.
        var clients = run.WispClientsScratch;
        FillInstanceClients(player, clients);
        run.Arena.BeginTick();
        bool occupied = false;
        foreach (var peer in clients)
        {
            if (peer.PlayerLife == 0) continue;
            var at = peer.Walk.Position(AreaTime(peer));
            // The ring barrier blocks players at the edge; a player outside it (a late joiner, or one
            // back through a portal) must not hold a dead arena open or pause the survivor recovery.
            if (!run.Arena.Inside(at)) continue;
            occupied = true;
            run.Arena.AddParticipant(at);
        }
        if (run.Arena.Abandoned(state.Now, occupied))
        {
            await Finish(player, state, run, failed: true);
            return;
        }
        if (!occupied) return;
        int previousNext = run.Next, previousAlive = run.Alive.Count;

        // 0. Wildwood Wisp wandering & per-player proximity blessing (updated before kill Tribute evaluation).
        if (run.Wisp != 0 && run.WispWalk is not null)
        {
            await StepWisp(player, state, run, areaNow);
            await UpdateWispBlessings(player, run, areaNow);
        }

        // 1. Daemon spawning and hazards.
        if (altar.Rune.Daemon is { Varieties.Count: > 0, EveryMs: > 0 } daemon)
        {
            bool isColdBeam = daemon.Id is "ColdRotatingBeam" or "ColdRotatingBeamUber";
            bool isGolden = daemon.Id == "Golden";
            if (run.Coins is { } expired && t >= expired.EndsAt)
            {
                await EndShower(player, expired);
                run.Coins = null;
            }
            while (run.DaemonsDue < Math.Max(1, daemon.Max) && t >= run.DaemonsDue * daemon.EveryMs / 1000.0)
            {
                var spots = RitualTables.LocatorsOf(altar.Rune.Ao).Daemon;
                var xy = spots.Count > 0 ? spots[run.Rng.Next(spots.Count)] : (0, 0);
                run.DaemonsDue++;
                if (Snap(layout, RitualTables.LocatorCell(altar.Cell, altar.Rotation, xy), run.Arena) is not { } c) continue;
                int row = daemon.Varieties[run.Rng.Next(daemon.Varieties.Count)];
                if (isColdBeam)
                {
                    run.Beam = await StartColdBeam(player, state, row, c, t);
                    if (run.Beam is { } beam) run.Daemons.Add(beam.Id);
                }
                else if (isGolden)
                {
                    if (run.Coins is null)
                        run.Coins = await StartGoldenShower(player, state, row, c, t, daemon.EveryMs / 1000.0);
                }
                else if (row >= 0 && row < Monsters.All.Count && Monsters.All[row] is { Supported: true } variety
                    && RitualTables.IsMonsterType(variety)
                    && await Spawn(player, state, row, MonsterRarity.Normal, c, mine: true, rune: altar.Rune, altar: run.Altar) is uint monster and not 0)
                {
                    run.Alive[monster] = new Revived { Path = variety.Id, Rarity = MonsterRarity.Normal, N = 1 };
                    if (player.Area.Monsters.TryGetValue(monster, out var spawned)) run.AliveEntities[monster] = spawned;
                }
                else if (await CreateDaemon(player, state, row, c) is uint id and not 0)
                    run.Daemons.Add(id);
            }
            if (run.Beam is { } coldBeam && t >= coldBeam.StartsAt)
                await StepColdBeam(player, altar, coldBeam, t);
            if (run.Coins is { } shower && t >= shower.StartsAt)
                await StepGoldenShower(player, shower);
            if (!isColdBeam && !isGolden && run.Daemons.Count > 0 && t >= run.NextHazardAt)
            {
                double period = Math.Clamp(daemon.EveryMs / 1000.0, 2.5, 6.0);
                run.NextHazardAt = t + period;
                await PulseDaemonHazard(player, state, altar, run);
            }
        }

        // 2. Wave spawning with SpawnSpeed +% and MaxAlive +% (RitualBalancePerLevel + Atlas + Blood-filled Vessels).
        double speedScale = Math.Max(0.25, 1.0 + state.SpawnSpeedPct / 100.0);
        int maxAlive = Math.Max(8, RitualTables.MaxAlive(state.Level) * Math.Max(50, 100 + state.MaxAlivePct) / 100);
        double first = RitualTables.FirstWaveFrames * RitualTables.Frame,
            spacing = RitualTables.WaveSpacingFrames * RitualTables.Frame / speedScale,
            gap = RitualTables.WaveGapFrames * RitualTables.Frame / speedScale;
        if (run.Waves.Count == 0 && t >= first) run.Waves.Add(new Wave { At = t });
        if (run.Waves.Count > 0)
        {
            var wave = run.Waves[^1];
            while (wave.Spawned < RitualTables.WaveSize && run.Next < run.Monsters.Count && run.Alive.Count < maxAlive && t >= wave.At + wave.Spawned * spacing)
            {
                var m = run.Monsters[run.Next];
                run.Next++;
                wave.Spawned++;
                (int X, int Y)? cell = null;
                for (int i = 0; i < run.Order.Count && cell is null; i++)
                    cell = Snap(layout, RitualTables.LocatorCell(altar.Cell, altar.Rotation, run.Order[(run.Next + i) % run.Order.Count]), run.Arena);
                if (cell is not { } at || ExcludedVariety(m.Path) || Monsters.Find(m.Path) is not { Supported: true } variety
                    || !variety.Id.Equals(m.Path, StringComparison.Ordinal)) continue;
                uint id = await Spawn(player, state, variety.Row, m.Rarity, at, mine: true, rune: altar.Rune, altar: run.Altar);
                if (id == 0) continue;
                wave.Ids.Add(id);
                run.Alive[id] = m;
                if (player.Area.Monsters.TryGetValue(id, out var spawned)) run.AliveEntities[id] = spawned;
                if (altar.Pools.Count > 0)
                {
                    uint pool = altar.Pools[0];
                    altar.Pools.RemoveAt(0);
                    await SendWorldRecord(player, pool, InstanceEntities.ComponentUpdate(pool, RitualWire.PoolTransition, [0x02]),
                        $"0x2bc Ritual BloodPool 0x{pool:x} fades", null);
                    altar.Faded.Add((pool, state.Now));
                }
            }
            if (wave.Spawned >= RitualTables.WaveSize && run.Next < run.Monsters.Count)
            {
                int alive = 0;
                for (int i = 0; i < wave.Ids.Count; i++)
                    if (Alive(player, wave.Ids[i])) alive++;
                if (alive <= RitualTables.NextWaveAlive * Math.Max(1, wave.Ids.Count) || t >= wave.At + wave.Spawned * spacing + gap)
                    run.Waves.Add(new Wave { At = t });
            }
        }

        // 3. Revived monster deaths -> Tribute calculation (collected without allocating while nothing died).
        List<(uint Id, Revived Monster)>? died = null;
        foreach (var (id, m) in run.Alive)
        {
            if (Alive(player, id)) continue;
            (died ??= []).Add((id, m));
        }
        if (died is not null)
        {
            foreach (var (id, m) in died)
            {
                run.Alive.Remove(id);
                run.AliveEntities.Remove(id, out var trackedEntity);
                run.Killed++;
                int baseTribute = RitualTables.TributeOf(m.Rarity, m.N);
                int incPct = state.TributePct + (trackedEntity?.RitualTributeAtDeath ?? 0);
                double gained = baseTribute * Math.Max(0, 100 + incPct) / 100.0;
                if (state.TributeMorePct != 0)
                    gained *= Math.Max(0, 100 + state.TributeMorePct) / 100.0;
                if (state.AstrolabeRewardPct > 0)
                    gained *= (100 + state.AstrolabeRewardPct) / 100.0;
                if (m.Rarity == MonsterRarity.Unique && state.UniqueTributeMorePct != 0)
                    gained *= Math.Max(0, 100 + state.UniqueTributeMorePct) / 100.0;
                state.Tribute += (int)gained;
                await Broadcast(player, RitualWire.Tribute(state.Tribute), $"0x167 Ritual tribute {state.Tribute}");
                state.Revived.Add(m);
            }
        }

        // A survivor can leave the ring after spawning. Do not time out a reachable fight.
        bool progress = previousNext != run.Next || previousAlive != run.Alive.Count || died is not null;
        if (run.Arena.CheckSurvivors(state.Now, progress) && run.Alive.Count > 0)
        {
            List<uint>? stranded = null;
            foreach (uint id in run.Alive.Keys)
                if ((player.Area.Monsters.TryGetValue(id, out var m) || player.Area.DormantRoster.TryGetValue(id, out m))
                    && run.Arena.Stranded(id, m.Walk.Position(areaNow)))
                    (stranded ??= []).Add(id);
            if (stranded is not null) await Retire(player, run, stranded);
        }

        if (altar.Faded.Count > 0)
        {
            for (int i = altar.Faded.Count - 1; i >= 0; i--)
            {
                var faded = altar.Faded[i];
                if (state.Now - faded.At < RitualTables.PoolFadeFrames * RitualTables.Frame) continue;
                await SendWorldRemoval(player, faded.Pool, $"0x2bd Ritual BloodPool 0x{faded.Pool:x}");
                altar.Faded.RemoveAt(i);
            }
        }
        if (!HasLivingParticipant(player, altar))
            await Finish(player, state, run, failed: true);
        else if (run.Next >= run.Monsters.Count && run.Alive.Count == 0 && run.Waves.Count > 0 && t >= first)
            await Finish(player, state, run);
    }

    async Task<GoldenShower?> StartGoldenShower(Player player, State state, int row, (int X, int Y) cell,
        double now, double period)
    {
        var catalog = SkillsFor(player);
        byte level = (byte)Math.Clamp(state.Level, 1, 100);
        if (!GolemData.TrySkill(catalog, GoldenShowerEffect, level, out var native)
            || catalog.FindByRow(GoldenShowerSkillId, GoldenShowerEffect, level,
                native.Stats.Select(pair => (pair.Key, pair.Value)).ToArray()) is not { } skill)
            return null;
        uint id = await CreateDaemon(player, state, row, cell, blocking: false, skill: skill);
        return id == 0 ? null : new(id, cell, now + catalog.CastTimeMs(GoldenShowerEffect) / 1000.0,
            now + period, native.Stats);
    }

    static async Task ReleaseShower(Player peer, GoldenShower shower)
    {
        lock (shower.Affected)
            if (!shower.Affected.Remove(peer)) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = peer;
        try { await ReleasePlayerDebuff(peer, shower.Holder); }
        finally { Program.ViewOf.Value = previous; }
    }

    static async Task ReleaseShower(GoldenShower shower)
    {
        Player[] affected;
        lock (shower.Affected) affected = [.. shower.Affected];
        foreach (var peer in affected) await ReleaseShower(peer, shower);
    }

    static async Task EndShower(Player player, GoldenShower shower)
    {
        await ReleaseShower(shower);
        if (player.Area.Objects.Has(shower.Id))
            await SendWorldRemoval(player, shower.Id, $"0x2bd Ritual coin shower 0x{shower.Id:x}");
    }

    async Task StepGoldenShower(Player player, GoldenShower shower)
    {
        foreach (var peer in InstanceClients(player))
        {
            if (!Current(peer) || peer.PlayerLife == 0 || peer.Immune || InGracePeriod(peer)
                || Distance(peer.Walk.Position(AreaTime(peer)), shower.Cell) > DaemonHazardRadius)
            {
                await ReleaseShower(peer, shower);
                continue;
            }
            var previous = Program.ViewOf.Value;
            Program.ViewOf.Value = peer;
            try
            {
                Task hold;
                lock (shower.Affected)
                {
                    if (_unloaded || peer.LeavingArea) continue;
                    shower.Affected.Add(peer);
                    hold = HoldPlayerDebuff(peer, shower.Holder, GamblersGreedBuffRow, shower.Id, shower.Stats);
                }
                await hold;
            }
            finally { Program.ViewOf.Value = previous; }
        }
    }

    async Task<ColdBeam?> StartColdBeam(Player player, State state, int row, (int X, int Y) cell, double now)
    {
        if (row < 0 || row >= Monsters.All.Count
            || Monsters.All[row] is not { Supported: true, GrantedEffects.Count: > 0 } variety) return null;
        int effect = variety.GrantedEffects[0];
        var catalog = SkillsFor(player);
        byte level = (byte)Math.Clamp(state.Level, 1, 100);
        if (!GolemData.TrySkill(catalog, effect, level, out var native)) return null;
        var stats = native.Stats;
        if (stats.GetValueOrDefault(Stat.ArchitectBloodBeamCount) is not (> 0 and var count)
            || stats.GetValueOrDefault(Stat.ArchitectBloodBeamRotationPctPerSecond) is not (> 0 and var rotation)
            || stats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) is not (> 0 and var duration)
            || stats.GetValueOrDefault(Stat.BaseColdDamageToDealPerMinute) is not (> 0 and var damage)
            || catalog.FindByRow(ColdBeamSkillId, effect, level, stats.Select(pair => (pair.Key, pair.Value)).ToArray()) is not { } skill)
            return null;

        uint id = await CreateDaemon(player, state, row, cell, blocking: false, skill: skill);
        return id == 0 ? null : new(id, cell, now + catalog.CastTimeMs(effect) / 1000.0, count,
            rotation * Math.Tau / 100, duration / 1000.0, new Dictionary<uint, int> { [Stat.BaseColdDamageTakenPerMinute] = damage });
    }

    async Task StepColdBeam(Player player, Altar altar, ColdBeam beam, double now)
    {
        foreach (var target in InstanceClients(player))
        {
            if (target.PlayerLife <= 0 || target.Immune || InGracePeriod(target)
                || now < beam.NextDebuffAt.GetValueOrDefault(target.Id)) continue;
            var at = target.Walk.Position(AreaTime(target));
            if (Distance(at, altar.Cell) > RitualTables.RadiusCells || !beam.Touches(at, now)) continue;
            await AddPlayerDebuff(target, DeathlyChillBuffRow, beam.Id, beam.Damage, beam.DebuffSeconds);
            beam.NextDebuffAt[target.Id] = now + beam.DebuffSeconds / 2;
        }
    }

    async Task PulseDaemonHazard(Player player, State state, Altar altar, Run run)
    {
        string id = altar.Rune.Id;
        DamageType dmgType = id.Contains("Fire", StringComparison.OrdinalIgnoreCase) || id.Contains("Apocalyp", StringComparison.OrdinalIgnoreCase) ? DamageType.Fire
            : id.Contains("Cold", StringComparison.OrdinalIgnoreCase) || id.Contains("Glacial", StringComparison.OrdinalIgnoreCase) ? DamageType.Cold
            : id.Contains("Lightning", StringComparison.OrdinalIgnoreCase) || id.Contains("Volatile", StringComparison.OrdinalIgnoreCase) ? DamageType.Lightning
            : id.Contains("Chaos", StringComparison.OrdinalIgnoreCase) || id.Contains("Malevolent", StringComparison.OrdinalIgnoreCase) || id.Contains("Nameless", StringComparison.OrdinalIgnoreCase) ? DamageType.Chaos
            : DamageType.Physical;

        // Pick a hazard strike point near a random inside player (offset slightly so moving players naturally dodge!).
        var targets = InstanceClients(player)
            .Where(c => c.PlayerLife > 0 && !c.Immune && !InGracePeriod(c)
                && Distance(c.Walk.Position(AreaTime(c)), altar.Cell) <= RitualTables.RadiusCells)
            .ToList();
        if (targets.Count == 0) return;
        var chosen = targets[run.Rng.Next(targets.Count)];
        var pPos = chosen.Walk.Position(AreaTime(chosen));
        var strike = (pPos.X + run.Rng.Next(-14, 15), pPos.Y + run.Rng.Next(-14, 15));
        int baseDmg = Math.Max(8, (int)(state.Level * state.Level * 0.14 + state.Level * 4));
        if (altar.Rune.IsUber) baseDmg = baseDmg * 135 / 100;
        foreach (var target in targets)
        {
            if (Distance(target.Walk.Position(AreaTime(target)), strike) > DaemonHazardRadius) continue;
            if (!TrySyntheticEnemyHit(target, dmgType, baseDmg, block: true, spell: true, suppress: true, out var hit)) continue;
            if (hit.Damage > 0)
            {
                var pStats = CharacterPlayerStats(target);
                ApplyPlayerAilmentsLocked(target, DamagePacket.Of(dmgType, baseDmg, baseDmg), hit.Taken,
                    false, hit.Blocked, AreaTime(target), pStats);
            }
            await SendPlayerEnergyShield(target);
            if (hit.Mana != hit.ManaBefore) await SendPlayerMana(target, "ritual daemon mana");
            if (target.PlayerLife == 0) await PlayerDied(target, $"death from Ritual {altar.Rune.Id} daemon");
        }
    }

    // Remove from the objective before despawning so the death scan cannot award
    // Tribute or add these monsters to the next altar's revival pool.
    static async Task Retire(Player player, Run run, IEnumerable<uint> ids)
    {
        bool removed = false;
        foreach (uint id in ids)
        {
            run.Alive.Remove(id);
            run.AliveEntities.Remove(id, out var tracked);
            using (ProjectileMutation(player, advance: false))
            {
                if (!player.Area.Monsters.TryGetValue(id, out var m) && !player.Area.DormantRoster.TryGetValue(id, out m)) continue;
                if (tracked is not null && !ReferenceEquals(m, tracked)) continue;
                m.NoRewards = true;
                m.Dead = true;
                m.Life = 0;
                m.Aggro = false;
                m.ActionGeneration++;
                ClearMonsterAuraCarrier(player.Area, m);
                if (player.Area.Owned) player.Area.Delta.DiscardActions(id);
                removed |= player.Area.Monsters.Remove(id);
                removed |= player.Area.DormantRoster.Remove(id);
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            await SendWorldRemoval(player, id, $"Ritual survivor 0x{id:x} retired");
        }
        if (removed) await SendRemainingMonsters(player);
    }

    async Task Finish(Player player, State state, Run run, bool failed = false)
    {
        var altar = state.Altars[run.Altar];
        if (failed) await Retire(player, run, run.Alive.Keys.ToArray());
        altar.State = Done;
        state.Completed++;

        // Clear circular arena blocker & Wildwood Wisp blessing before clearing state.Run and refreshing stats.
        foreach (var peer in InstanceClients(player))
            peer.RemoveBlocker(run.Blocker);
        ClearWispBlessings(player, run);
        if (run.Coins is { } shower)
        {
            await EndShower(player, shower);
        }

        // Reveal newly unlocked Favour items before broadcasting 0x0166!
        await RitualFavours.RevealForProgress(player, state, InstanceClients);

        await Broadcast(player, RitualWire.AltarState(altar.Interactable, altar.Cell, Done), $"0x165 Ritual altar 0x{altar.Interactable:x} done");
        if (altar.Rune.Environment is int env)
            await AreaEnvironments.Clear(player, "ritual", (float)RitualTables.EndEnvironmentSeconds, $"0xdf Ritual environment {env} off", fallbackRows: [(ushort)env]);
        await Broadcast(player, RitualWire.Favours(state.Tribute, state.RerollsUsed, RitualFavours.BuildRows(state), state.Altars.Count, state.Completed),
            $"0x166 Ritual favours ({state.Completed}/{state.Altars.Count} done)");
        await Broadcast(player, RitualWire.Tribute(state.Tribute), $"0x167 Ritual tribute {state.Tribute}");
        await States(player, altar, 1, [3, 1], 3);
        if (run.Wisp != 0) await SendWorldRemoval(player, run.Wisp, $"0x2bd Ritual wisp 0x{run.Wisp:x}");
        foreach (uint daemon in run.Daemons) await SendWorldRemoval(player, daemon, $"0x2bd Ritual daemon 0x{daemon:x}");
        await SendWorldRemoval(player, run.Blocker, $"0x2bd Ritual blocker 0x{run.Blocker:x}");
        await SendWorldRemoval(player, altar.Light, $"0x2bd Ritual light 0x{altar.Light:x}");
        foreach (uint pool in altar.Pools.Concat(altar.Faded.Select(f => f.Pool)))
            await SendWorldRemoval(player, pool, $"0x2bd Ritual BloodPool 0x{pool:x}");
        await ReleaseHeldLoot(player, altar);
        altar.Pools.Clear();
        altar.Faded.Clear();
        altar.Light = 0;
        run.AliveEntities.Clear();
        run.WispClientsScratch.Clear();
        run.WispPresentScratch.Clear();
        run.WispGoneScratch.Clear();
        state.Run = null;

        // Refresh stats now that state.Run is null so IsInRitual clears immediately.
        foreach (var peer in InstanceClients(player))
            await SendCharacterStats(peer, PlayerStatChange.Build);

        await ClearDirectionBeam(player, state);
        if (state.Altars.Where(a => a.State < Done).MinBy(a => Distance(a.Cell, altar.Cell)) is { } next
            && ClientTables.TableOrEmpty("MiscBeams").FirstOrDefault(r => r.TextOrNull("Id") == "RitualDirectionBeam")
                is { Index: >= 0 and < ushort.MaxValue } beamRow)
        {
            var direction = new BeamEffectObject(altar.Cell.X, altar.Cell.Y, altar.Object,
                next.Cell.X * BeamEffectObject.WorldPerCell, next.Cell.Y * BeamEffectObject.WorldPerCell,
                next.Object, (ushort)beamRow.Index);
            state.DirectionBeam = player.TakeObjectId();
            state.DirectionBeamUntil = state.Now + 6;
            await Create(player, state.DirectionBeam, BeamEffectObject.TypePath, direction.Blob(), "Ritual direction beam");
        }

        // Final altar completion: Sacrificial Due Atlas passive (15% chance to drop a Blood-filled Vessel).
        bool allDone = state.Altars.All(a => a.State >= Done);
        if (allDone)
        {
            state.Done = true;
            if (state.Altars.Count > 0 && MapModsOf(player)?.Get(Stat.MapReliquaryMustCompleteRituals) > 0)
                player.Instance.ContentState.TryAdd(AllAltarsCompleteKey, "1");
            if (!failed && state.VesselDropChancePct > 0 && run.Rng.Next(100) < state.VesselDropChancePct
                && BuildBloodFilledVessel(player, state, altar) is { } vessel)
            {
                altar.Bottled = true;
                await DropMadeItem(player, vessel, altar.Cell, "Sacrificial Due final Ritual altar");
            }
            foreach (var peer in InstanceClients(player))
                if (!ClientHasQuestFlag(peer, "RitualCompleteAll"))
                    await SetQuestFlags(peer, ["RitualCompleteAll"]);
        }
        foreach (var peer in InstanceClients(player))
        {
            await SyncRitualProgressFlags(peer, state);
            if (!ClientHasQuestFlag(peer, "RitualFightComplete"))
                await SetQuestFlags(peer, ["RitualFightComplete"]);
        }
    }

    // ---- Monsters & Daemons --------------------------------------------------------------------------------------------

    /// <summary>GameEvents.Drops: holds the loot of every monster spawned during an active Ritual run (revived wave
    /// monsters, daemons and their summons) until that altar's run ends, when it drops stacked (<see cref="ReleaseHeldLoot"/>).
    /// Pre-activation guards drop normally on kill so skipped altars never lose loot.</summary>
    public void OnDrops(DropRoll drop)
    {
        var player = drop.Player;
        if (_unloaded || Of(player) is not { } state) return;
        if (!global::Game.TryGetMonsterOwner(player, drop.Monster, state.MonsterAltar, out int altar)) return;
        if (altar < 0 || altar >= state.Altars.Count) return;
        var target = state.Altars[altar];
        if (target.State != Running || target.LootReleased) return;
        drop.AddPlacing(drops =>
        {
            lock (target.HeldLoot)
            {
                if (_unloaded || target.LootReleased || target.State != Running) return;
                target.HeldLoot.AddRange(drops);
            }
            drops.Clear();
        });
    }

    async Task ReleaseHeldLoot(Player player, Altar altar)
    {
        List<ItemDrops.Drop> held;
        lock (altar.HeldLoot)
        {
            altar.LootReleased = true;
            held = [.. altar.HeldLoot];
            altar.HeldLoot.Clear();
        }
        if (held.Count == 0 || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        var viewer = InstanceClients(player).FirstOrDefault(GameEvents.AllowsLoot) ?? player;
        if (viewer.Instance is not { } instance) return;
        var stacked = ItemDrops.Stacked(held);
        int i = 0;
        foreach (var drop in stacked)
        {
            double angle = i * 2.399963229728653, radius = 4 + Math.Sqrt(i) * 1.5;
            (int X, int Y) near = ((int)Math.Round(altar.Cell.X + Math.Cos(angle) * radius),
                (int)Math.Round(altar.Cell.Y + Math.Sin(angle) * radius));
            var at = viewer.Layout.Validated(near);
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = instance.Ground.Add(ground, viewer);
            if (id != 0) await SendGroundItem(viewer, id, ground, "Ritual monster loot", justDropped: true);
            i++;
        }
        Console.WriteLine($"[ritual] {held.Count} held item(s) dropped as {stacked.Count} stack(s) at ({altar.Cell.X}, {altar.Cell.Y})");
    }

    async Task<uint> Spawn(Player player, State state, int row, MonsterRarity rarity, (int X, int Y) cell, bool mine, RitualTables.Rune rune,
        int altar = -1)
    {
        var all = Monsters.All;
        if (row < 0 || row >= all.Count || all[row] is not { Supported: true } variety)
        {
            Console.WriteLine($"[ritual] MonsterVarieties row {row} has no supported variety; not spawned");
            return 0;
        }
        if (!InMap(player.Layout, cell)) return 0;
        var instance = player.Instance;
        var area = player.Area;
        var run = mine && state.SpawnWisp ? state.Run : null;
        uint id = await SpawnEncounterMonster(player, variety, (byte)Math.Clamp(state.Level, 1, 100), rarity,
            cell.X, cell.Y, state.ModSet ?? MonsterModSet.None, () => Current(player),
            extraStats: rune.BuffStats.Where(stat => stat.Stat != Stat.LifeRegenerationRatePerMinutePct).ToArray(),
            register: id =>
            {
                if (run is not null && area.Monsters.TryGetValue(id, out var monster))
                {
                    int Capture(Player killer, double now) =>
                        ReferenceEquals(killer.Instance, instance) && Current(killer)
                            && IsWispBlessed(killer, run, killer.Walk.Position(now), now) ? WispTributeBonusPct : 0;
                    lock (_tributeSources)
                    {
                        if (_unloaded) return;
                        Func<Player, double, int> capture = Capture;
                        _tributeSources.AddOrUpdate(monster, capture);
                        monster.CaptureRitualTribute = capture;
                    }
                }
            });
        if (id != 0 && mine)
        {
            state.Mine.Add(id);
            state.MonsterAltar[id] = altar >= 0 ? altar : state.Run?.Altar ?? 0;
        }
        return id;
    }

    static bool PlayerNearWisp(Player player, (int X, int Y) playerPos, (int X, int Y) wispPos) =>
        player.PlayerLife > 0 && Distance(playerPos, wispPos) <= WispBlessingRadiusCells;

    static bool IsWispBlessed(Player player, Run run, (int X, int Y) playerPos, double now) =>
        run.Wisp != 0 && run.WispWalk is { } wispWalk && PlayerNearWisp(player, playerPos, wispWalk.Position(now));

    static void FillInstanceClients(Player player, List<Player> target)
    {
        target.Clear();
        bool hasPlayer = false;
        foreach (var entry in InGame)
        {
            var c = entry.Key;
            if (!c.HasClient || !ReferenceEquals(c.Instance, player.Instance) || !Current(c)) continue;
            if (ReferenceEquals(c, player)) hasPlayer = true;
            target.Add(c);
        }
        if (!hasPlayer) target.Insert(0, player);
    }

    async Task UpdateWispBlessings(Player runner, Run run, double areaNow, bool refreshStats = true)
    {
        if (run.Wisp == 0 || run.WispWalk is not { } wispWalk) return;
        var wispPos = wispWalk.Position(areaNow);
        var clients = run.WispClientsScratch;
        FillInstanceClients(runner, clients);
        bool trackPresent = run.WispBlessed.Count > 0;
        var presentIds = run.WispPresentScratch;
        if (trackPresent) presentIds.Clear();
        for (int i = 0; i < clients.Count; i++)
        {
            var peer = clients[i];
            if (trackPresent) presentIds.Add(peer.Id);
            bool inside = PlayerNearWisp(peer, peer.Walk.Position(AreaTime(peer)), wispPos);
            bool had = run.WispBlessed.Contains(peer.Id);
            if (inside)
            {
                if (!had || !peer.Area.Buffs.Has(peer.Id, RitualTables.WispBuffRow, run.Wisp))
                    peer.Area.Buffs.Set(peer.Id, new(RitualTables.WispBuffRow, run.Wisp));
                if (!had)
                {
                    run.WispBlessed.Add(peer.Id);
                    if (refreshStats) await SendCharacterStats(peer, PlayerStatChange.Build);
                }
            }
            else if (had)
            {
                run.WispBlessed.Remove(peer.Id);
                peer.Area.Buffs.Clear(peer.Id, RitualTables.WispBuffRow, run.Wisp);
                if (refreshStats) await SendCharacterStats(peer, PlayerStatChange.Build);
            }
        }
        if (trackPresent && run.WispBlessed.Count > 0)
        {
            var gone = run.WispGoneScratch;
            gone.Clear();
            foreach (uint id in run.WispBlessed)
                if (!presentIds.Contains(id))
                    gone.Add(id);
            for (int i = 0; i < gone.Count; i++)
            {
                uint id = gone[i];
                run.WispBlessed.Remove(id);
                runner.Area.Buffs.Clear(id, RitualTables.WispBuffRow, run.Wisp);
            }
        }
    }

    void ClearWispBlessings(Player player, Run run)
    {
        if (run.Wisp != 0)
            foreach (uint id in run.WispBlessed)
                player.Area.Buffs.Clear(id, RitualTables.WispBuffRow, run.Wisp);
        FillInstanceClients(player, run.WispClientsScratch);
        for (int i = 0; i < run.WispClientsScratch.Count; i++)
        {
            var peer = run.WispClientsScratch[i];
            peer.Area.Buffs.ClearRow(peer.Id, RitualTables.WispBuffRow);
        }
        run.WispBlessed.Clear();
    }

    async Task StepWisp(Player player, State state, Run run, double areaNow)
    {
        if (run.Wisp == 0 || run.WispWalk is not { } walk || areaNow < run.NextWispMoveAt) return;
        var here = walk.Position(areaNow);
        var altarCell = state.Altars[run.Altar].Cell;
        double maxArenaRadius = Math.Max(16, RitualTables.RadiusCells - 18);

        // Retail Wildwood Wisp gently wanders inside the Ritual arena and drifts away if a player steps dead-center on it.
        (int X, int Y)? crowd = null;
        double closest = 12.0;
        FillInstanceClients(player, run.WispClientsScratch);
        for (int i = 0; i < run.WispClientsScratch.Count; i++)
        {
            var peer = run.WispClientsScratch[i];
            if (peer.PlayerLife == 0) continue;
            var p = peer.Walk.Position(AreaTime(peer));
            double d = Distance(p, here);
            if (d < closest) { closest = d; crowd = p; }
        }

        (int X, int Y)? dest = null;
        for (int attempt = 0; attempt < 16; attempt++)
        {
            double angle;
            if (crowd is { } near && attempt < 8)
                angle = Math.Atan2(here.Y - near.Y, here.X - near.X) + (run.Rng.NextDouble() - 0.5) * Math.PI * 0.75;
            else if (Distance(here, altarCell) > maxArenaRadius * 0.75 && attempt < 8)
                angle = Math.Atan2(altarCell.Y - here.Y, altarCell.X - here.X) + (run.Rng.NextDouble() - 0.5) * Math.PI;
            else
                angle = run.Rng.NextDouble() * Math.Tau;

            double step = 18.0 + run.Rng.NextDouble() * 30.0;
            var candidate = ((int)Math.Round(here.X + step * Math.Cos(angle)), (int)Math.Round(here.Y + step * Math.Sin(angle)));
            if (Floor(player.Layout, candidate) && Distance(candidate, altarCell) <= maxArenaRadius && Distance(candidate, here) >= 10.0)
            {
                dest = candidate;
                break;
            }
        }

        if (dest is not { } target || walk.Order(target.X, target.Y, areaNow) == here)
        {
            run.NextWispMoveAt = areaNow + 1.5;
            return;
        }

        await SendWorldRecord(player, run.Wisp,
            InstanceProtocol.ActionStarted(run.Wisp, here.X, here.Y, target.X, target.Y, WispMoveSkillId,
                player.NextActionSequence(), player.MonsterOrderFlags), null);
        double travel = Distance(here, target) / Math.Max(1.0, walk.Speed);
        run.NextWispMoveAt = areaNow + Math.Clamp(travel, 1.0, 4.0) + 1.2 + run.Rng.NextDouble() * 1.3;
    }

    async Task SpawnWisp(Player player, State state, Run run, (int X, int Y) cell)
    {
        if (!state.SpawnWisp || Monsters.Find("Metadata/Monsters/LeagueRitual/RitualWispDaemon") is not { Supported: true } wisp)
        {
            run.Wisp = 0;
            run.WispWalk = null;
            return;
        }
        var spawnCell = Snap(player.Layout, cell) ?? cell;
        uint id = await CreateDaemon(player, state, wisp.Row, spawnCell, blocking: false);
        run.Wisp = id;
        if (id == 0)
        {
            run.WispWalk = null;
            return;
        }
        double speed = Math.Max(1, wisp.MovementSpeed);
        run.WispWalk = player.NewMonsterWalk(id, spawnCell.X, spawnCell.Y, speed, size: 0, unique: false, throughBodies: true);
        run.NextWispMoveAt = AreaTime(player) + WispFirstMoveDelaySeconds;
    }

    async Task<uint> CreateDaemon(Player player, State state, int row, (int X, int Y) cell, bool blocking = true,
        GrantedSkill? skill = null)
    {
        var all = Monsters.All;
        if (row < 0 || row >= all.Count || all[row] is not { Supported: true } variety || !InMap(player.Layout, cell)) return 0;
        byte level = (byte)Math.Clamp(state.Level, 1, 100);
        bool added;
        lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((variety.Row, level));
        if (added)
        {
            var types = InstanceEntities.MonsterTypes([((ushort)variety.Row, level)], preload: 0);
            string log = $"0x0020 {variety.Id}@{level}";
            // The direct send encrypts its buffer in place, so the entry queued for the frame flush keeps the plaintext
            // and the direct send gets a copy; a player sent one directly is left out of the flush, and peers of an area
            // this connection does not own get copies, as no flush reaches them.
            bool direct = !player.Connection.WorldOutput.Started;
            if (player.Area.Owned) player.Area.Delta.Add(0, types, log, AreaDelta.Kind.Message, except: direct ? player : null);
            if (direct)
            {
                player.Connection.SentMonsterTypes.TryAdd(((ushort)variety.Row, level), 0);
                await Send(player, types.ToArray(), log);
            }
            if (!player.Area.Owned)
                foreach (var peer in InstanceClients(player))
                    if (!ReferenceEquals(peer, player))
                    {
                        peer.Connection.SentMonsterTypes.TryAdd(((ushort)variety.Row, level), 0);
                        await Send(peer, types.ToArray(), log);
                    }
        }
        uint id = player.TakeObjectId();
        state.Mine.Add(id);
        var blob = new MonsterObject(cell.X, cell.Y, 1, variety.ComponentsOrBase, StateMachine: variety.StateMachine,
            Skills: skill is null ? null : [skill])
        {
            Blocking = blocking,
        }.Blob();
        bool created = await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level)), blob),
            $"0x2bb Ritual daemon 0x{id:x} {variety.Id.Split('/')[^1]}", wake: true, awaitBirth: false,
            afterCreation: skill is null ? null : () =>
            [
                InstanceProtocol.ActionStarted(id, cell.X, cell.Y, cell.X + 1, cell.Y, skill.Id,
                    player.NextActionSequence(), player.MonsterOrderFlags)
            ]);
        if (created) return id;
        state.Mine.Remove(id);
        return 0;
    }

    static bool Alive(Player player, uint id) =>
        player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0 || player.Area.DormantRoster.ContainsKey(id);

    // ---- Helpers -------------------------------------------------------------------------------------------------------

    static float Progress(Altar altar) => altar.Tied.Count == 0 ? 0 : (float)altar.Dead.Count / altar.Tied.Count;

    static float LightScale(float progress) => (float)(1 + RitualTables.LightGain * Math.Clamp(progress, 0, 1));

    static bool InMap(AreaLayout layout, (int X, int Y) c) => c.X >= 0 && c.Y >= 0 && c.X < layout.GridW && c.Y < layout.GridH;

    static bool Floor(AreaLayout layout, (int X, int Y) c) => InMap(layout, c) && layout.WalkableFor(c.X, c.Y, 0);

    static (int X, int Y)? Snap(AreaLayout layout, (int X, int Y) c, RitualArena? arena = null)
    {
        bool Valid((int X, int Y) point) => (arena is null || arena.Allows(point)) && Floor(layout, point);
        if (Valid(c)) return c;
        (int D, (int X, int Y) At)? best = null;
        for (int dx = -6; dx <= 6; dx++)
            for (int dy = -6; dy <= 6; dy++)
            {
                var q = (c.X + dx, c.Y + dy);
                int d = dx * dx + dy * dy;
                if (Valid(q) && (best is null || d < best.Value.D)) best = (d, q);
            }
        return best?.At;
    }

    static void Shuffle<T>(List<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
