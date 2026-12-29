using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Real Maven Witnessing, Invitation UI (<c>0x7b 0x52</c> / <c>C→S 0x0298</c>), <c>MavenHub</c> ("The Maven's
/// Crucible") encounter flow, and <c>MavenBoss</c> ("The Maven's Game", Ruleset 112) progression.
/// </summary>
public static class MavenWitnessing
{
    public const string WitnessedDataKey = "atlas.mavenWitnessed";
    public const string MavenHubAreaId = "MavenHub";
    public const string MavenBossAreaId = "MavenBoss";
    public const string MavenObserverNpcId = "Metadata/NPC/Epilogue/MavenBossObserver";
    public const string MavenSpeakerNpcId = "Metadata/NPC/Epilogue/Maven";
    public const string CrucibleDeviceType = "Metadata/Terrain/EndGame/MapAtlasMaven/Objects/MavenBossRushObject";
    public const string CrescentSplinterId = "Metadata/Items/MapFragments/CurrencyMavenKeyFragment";
    public const string MavenWritId = "Metadata/Items/MapFragments/CurrencyMavenKey";
    public const string MavenBossVariety = "Metadata/Monsters/MavenBoss/TheMaven";
    public const string MavenBrainBossVariety = "Metadata/Monsters/MavenBoss/MavenBrainBoss";

    /// <summary>S→C 0x007b screen kind for <c>MavenInvitationMapDeviceScreen</c> (<c>0x140dcbb20</c>).</summary>
    public const byte MavenInvitationUiKind = 0x52;

    /// <summary>Rulesets.dat row 112 (<c>MavenBossFightRules</c>): handles S→C 0x001e ring strings and 0x02c9 sub-ids 0,1,2.</summary>
    public const byte MavenBossRulesetRow = 112;
    static readonly string[] PercentChanceClampedInputs = ["raw_pct"];

    /// <summary>S→C 0x001e ruleset string event opcode (<c>0x1421a44a0</c>).</summary>
    public const ushort RulesetEventId = 0x001e;

    /// <summary>BuffDefinitions rows of her help (<c>maven_boss_heal</c>, <c>maven_quick_guard</c>).</summary>
    public const ushort MavenBossHealBuffRow = 1772, MavenQuickGuardBuffRow = 1789;

    public const int LqfAtlasReady = 1019;
    public const int LqfCompletedAnyMavenFight = 374;
    public const int LqfVoidQuestUnlocked = 426;
    public const int LqfMavenWritUnlocked = 884; // MavenBossQuest
    public const int LqfMavenBossUnlocked = 1075;
    public const int LqfMavenVoidstoneUnlocked = 219;

    // MavenBossRushObject wire components: Positioned(0), BaseEvents(1), Animated(2), InteractionAction(3), StateMachine(4).
    // Preload(5) writes zero wire bytes, so StateMachine sits at component index 4.
    static readonly string[] CrucibleDeviceComponents =
        ["Positioned", "BaseEvents", "Animated", "InteractionAction", "StateMachine"];
    const byte CrucibleStateMachineComponentIndex = 4;
    const int CrucibleDeviceReach = 8;
    const string CrucibleReleaseArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/monster_spawn_direction/spawnDirection.ao";

    static readonly Regex OpenMavenInvitationRegex =
        new(@"open_maven_invitation\s+(\w+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Pre-allocated transient AreaQuestFlags arrays (zero allocation on hot path).
    static readonly string[] FlagsNone = [];
    static readonly string[] FlagsMavenBossArea = ["SeenMavenBoss"];
    static readonly string[] FlagsAtlasPortalsOpen = ["AtlasMavenTemp", "MavenPortalsOpen"];
    static readonly string[] FlagsVoidPortalsOpen = ["AtlasMavenVoidTemp", "MavenPortalsOpen"];
    static readonly string[] FlagsHubAtlasReady = ["AtlasMavenTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubAtlasReadyOwner = ["IsMapOwner", "AtlasMavenTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubAtlasStarted = ["AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubAtlasStartedOwner = ["IsMapOwner", "AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubAtlasComplete = ["AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];
    static readonly string[] FlagsHubAtlasCompleteOwner = ["IsMapOwner", "AtlasMavenTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];
    static readonly string[] FlagsHubVoidReady = ["AtlasMavenVoidTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubVoidReadyOwner = ["IsMapOwner", "AtlasMavenVoidTemp", "InMavenHubArea"];
    static readonly string[] FlagsHubVoidStarted = ["AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubVoidStartedOwner = ["IsMapOwner", "AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted"];
    static readonly string[] FlagsHubVoidComplete = ["AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];
    static readonly string[] FlagsHubVoidCompleteOwner = ["IsMapOwner", "AtlasMavenVoidTemp", "InMavenHubArea", "MavenFightStarted", "MavenFightComplete"];

    static Dictionary<string, int?[]> _mavenDialogs = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<ushort, (string AreaId, string Name, IReadOnlyList<string> FinalBosses)> _worldAreasByHash = [];
    static Dictionary<string, (string[] Counted, string[] Won)> _invitationAchievements = [];
    static HashSet<ushort> _voidWitnessAreaHashes = [];
    static Dictionary<ushort, ushort> _standInWitnessByArea = [];
    static Dictionary<string, ushort> _standInWitnessByBoss = [];
    static Dictionary<string, string> _arenaIdByKey = new(StringComparer.Ordinal);

    /// <summary>One of her heals or guards on a boss, until it ends. <see cref="Shown"/> is set, under the map
    /// state's lock, when its <c>0x01c1</c> passes a carrier's send gate: only a shown buff gets a <c>0x01c2</c>, and
    /// a buff whose entry is gone before then is never sent.</summary>
    sealed class HelpEffect(double until, uint target, SpawnedMonster monster, ushort buffInstance, string statsKey)
    {
        public readonly double Until = until;
        public readonly uint Target = target;
        public readonly SpawnedMonster Monster = monster;
        public readonly ushort BuffInstance = buffInstance;
        public readonly string StatsKey = statsKey;
        public bool Shown;
    }

    sealed class MapWitnessState
    {
        public bool FirstWitness;
        public bool SpectatorSpawned;
        public uint SpectatorId;
        // Whose death earns a witness: the map's own boss, and its citadel's Conqueror (his stand-in area, 0 for none).
        public bool WitnessesMap;
        public ushort ConquerorWitness;
        public bool Active => WitnessesMap || ConquerorWitness != 0;
        public uint BossId;
        public int BossSearchVersion = -1;
        public int BossPhase;
        // Her help to the watched boss: when she may act next, each skill's next ready time, her heals on that boss
        // so far and the effects still running.
        public double NextHelpAt = double.NegativeInfinity;
        public readonly Dictionary<string, double> HelpReadyAt = new(StringComparer.Ordinal);
        public int HealCasts;
        public uint HealTarget;
        public long HelpGeneration;
        public readonly List<HelpEffect> HelpEffects = [];
        public bool ExtraBossesSpawned;
        public bool Completed;
    }

    internal sealed class CrucibleState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public MapBossFights.Invitation? Fight;
        public uint DeviceId;
        public (int X, int Y) Center;
        public bool Started;
        public bool Completed;
        public bool RewardClaimed;
        public HashSet<uint> BossIds = [];
        public List<string> PendingBosses = [];
        public readonly Dictionary<int, (uint Id, bool Grace)> StagedBosses = [];
        public readonly List<CampaignBossHelpers.TimedEffect> ReleaseEffects = [];
        public bool Planned;
        public int NextBossIndex;
        public double NextReleaseAt = double.PositiveInfinity;
        public HashSet<string> CompletedPeers = new(StringComparer.OrdinalIgnoreCase);
        public byte AreaLevel = 73;
        public bool SpectatorSpawned;
        // When the last wipe was announced: the last two deaths of a party can both see nobody alive.
        public double WipeAnnouncedAt = double.NegativeInfinity;
    }

    sealed record SpawnedSpectator(GameArea Area, int Epoch, uint SpectatorId);
    static readonly ConditionalWeakTable<InstanceState, MapWitnessState> MapStates = new();
    static readonly ConditionalWeakTable<InstanceState, CrucibleState> CrucibleStates = new();
    static readonly ConditionalWeakTable<Player, SpawnedSpectator> SpawnedSpectators = new();

    // Set when the module unloads: an area tick may still run until its handlers go, and must not help a boss then.
    static volatile bool _unloaded;
    // One delegate per load: the hook clear compares by reference.
    static readonly Func<ushort, bool> WitnessHook = IsVoidWitnessArea;

    /// <summary>When the Atlas module unloads: drops its witness hook, empties per-player spectator state and ends
    /// her help to every boss.</summary>
    public static void ClearTables()
    {
        _unloaded = true;
        // The Game module outlives this one: its hook would keep this load's assembly alive. Only this load's own hook
        // goes, in case the next load already set its own (one atomic compare, so a hook set in between stays).
        Interlocked.CompareExchange(ref global::Game.IsMavenWitnessableSpecialArea, null, WitnessHook);
        SpawnedSpectators.Clear();
        // Her heal and guard live on Gateway monsters, which outlast this module: take them off before the tables go.
        foreach (var (_, state) in MapStates)
            lock (state)
            {
                foreach (var effect in state.HelpEffects) effect.Monster.RemoveTemporaryStats(effect.StatsKey);
                state.HelpEffects.Clear();
            }
    }

    internal static CrucibleState? CrucibleStateOf(Player player) =>
        player.Instance is { } instance && CrucibleStates.TryGetValue(instance, out var state) ? state : null;

    /// <summary>Loads <c>MavenDialog</c>, the arena copies of bosses, <c>WorldAreas</c> boss mappings (a boss with
    /// several forms once), the <c>MavenFights</c> achievements, and the <c>Void1..6</c> witness hashes with the real
    /// areas that stand in for them.</summary>
    public static void LoadData()
    {
        _unloaded = false;
        var environment = ClientTables.TableOrEmpty("Environments").FirstOrDefault(r => r.Text("Id") == "MavenBossFight");
        fightEnvironment = environment.Table is not null ? checked((ushort)environment.Index) : null;
        var dialogs = new Dictionary<string, int?[]>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("MavenDialog"))
        {
            foreach (var row in ClientTables.Table("MavenDialog"))
            {
                if (row.Text("Id") is not { Length: > 0 } id) continue;
                dialogs[id] =
                [
                    row.IntOrNull("TextAudioT1"),
                    row.IntOrNull("TextAudioT2"),
                    row.IntOrNull("TextAudioT3"),
                    row.IntOrNull("TextAudioT4"),
                    row.IntOrNull("TextAudioT5"),
                    row.IntOrNull("TextAudioT6"),
                ];
            }
        }
        _mavenDialogs = dialogs;

        var varieties = new Dictionary<int, (string Id, string Name)>();
        if (ClientTables.Has("MonsterVarieties"))
        {
            int idx = 0;
            foreach (var v in ClientTables.Table("MonsterVarieties"))
                varieties[idx++] = (v.Text("Id") ?? "", v.Text("Name") ?? "");
        }
        var arenaIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, _) in varieties.Values)
            arenaIds.TryAdd(ArenaKey(id), id);
        _arenaIdByKey = arenaIds;

        var areasByHash = new Dictionary<ushort, (string AreaId, string Name, IReadOnlyList<string> FinalBosses)>();
        var areaLevels = new Dictionary<ushort, int>();
        if (ClientTables.Has("WorldAreas"))
        {
            foreach (var a in ClientTables.Table("WorldAreas"))
            {
                if (a.IntOrNull("HASH16") is not int hashInt || hashInt <= 0) continue;
                ushort hash = (ushort)hashInt;
                string areaId = a.Text("Id") ?? "";
                string name = a.Text("Name") ?? areaId;
                var listed = a.Ints("Bosses_MonsterVarietiesKeys")
                    .Select(b => varieties.GetValueOrDefault(b, (Id: "", Name: "")))
                    .Where(v => v.Id.Length > 0)
                    .ToList();
                // A boss listed in several forms counts once, as its last form.
                var bosses = listed
                    .Where((v, i) => !EarlierBossForms.Contains(v.Id)
                        && !listed.Skip(i + 1).Any(later => later.Name.Length > 0 && later.Name == v.Name))
                    .Select(v => v.Id)
                    .ToList();
                if (areasByHash.TryAdd(hash, (areaId, name, bosses)))
                    areaLevels[hash] = a.IntOrNull("AreaLevel") ?? 0;
            }
        }
        _worldAreasByHash = areasByHash;

        // MavenFights.Achievements1 (every fight: 30 invitations completed with at least 5 explicit mods) and
        // Achievements2 (one per named fight, completed with at least 70% item quantity): see InvitationRolls.
        var achievementIds = ClientTables.TableOrEmpty("AchievementItems").Select(r => r.Text("Id") ?? "").ToList();
        var invitationAchievements = new Dictionary<string, (string[] Counted, string[] Won)>(StringComparer.Ordinal);
        string[] AchievementIds(IEnumerable<int> rows) =>
            [.. rows.Where(r => r >= 0 && r < achievementIds.Count).Select(r => achievementIds[r])
                .Where(id => id.Length > 0)];
        foreach (var row in ClientTables.TableOrEmpty("MavenFights"))
            if (row.Text("Id") is { Length: > 0 } fightId)
                invitationAchievements[fightId] =
                    (AchievementIds(row.Ints("Achievements1")), AchievementIds(row.Ints("Achievements2")));
        _invitationAchievements = invitationAchievements;

        var voidHashes = new HashSet<ushort>();
        if (MapBossFights.Current is { } fights)
        {
            foreach (var inv in fights.Invitations)
                if (inv.IsVoid)
                    voidHashes.UnionWith(inv.WitnessAreaHashes);
        }
        _voidWitnessAreaHashes = voidHashes;
        // Built whole, then swapped in: an out parameter on the field would show readers a half-filled table.
        var standInByArea = StandInWitnessAreas(voidHashes, areasByHash, areaLevels, out var standInByBoss);
        _standInWitnessByBoss = standInByBoss;
        _standInWitnessByArea = standInByArea;
        // Published with a release write, as the unload clears it with an atomic compare: readers see the tables whole.
        Volatile.Write(ref global::Game.IsMavenWitnessableSpecialArea, WitnessHook);
    }

    /// <summary>Earlier forms whose last form goes by another name, so the names do not show that they are one boss:
    /// God's Chosen (The Hallowed Husk), Barthol, the Pure (the Corruptor), Pileah, Corpse Burner (Burning Corpse).
    /// </summary>
    static readonly HashSet<string> EarlierBossForms = new(StringComparer.Ordinal)
    {
        "Metadata/Monsters/Pope/PopeMapBoss2",
        "Metadata/Monsters/Axis/Cleric/BlackguardClericPureBossMap",
        "Metadata/Monsters/MotherOfFlames/MotherOfFlamesBossMap",
    };

    /// <summary>The Twisted and The Elderslayers list stand-in areas nobody stands in (<c>MavenElderGuardian1..4</c>,
    /// <c>MavenAtlasExile1..4</c>, area level 0), each holding one boss. The areas where that boss is really fought
    /// (the Elder guardian maps, the Conqueror arenas of level 68 and 83) witness for the stand-in: their last boss is
    /// the stand-in's boss, or that boss without its <c>Uber</c> suffix. <paramref name="standIns"/> gives the stand-in
    /// by boss, for a Conqueror fought in the citadel of an ordinary map.</summary>
    static Dictionary<ushort, ushort> StandInWitnessAreas(HashSet<ushort> witnessHashes,
        Dictionary<ushort, (string AreaId, string Name, IReadOnlyList<string> FinalBosses)> areas,
        Dictionary<ushort, int> areaLevels, out Dictionary<string, ushort> standIns)
    {
        standIns = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (ushort hash in witnessHashes)
        {
            if (areaLevels.GetValueOrDefault(hash) != 0 || !areas.TryGetValue(hash, out var standIn)
                || standIn.FinalBosses.Count == 0) continue;
            string boss = standIn.FinalBosses[^1];
            standIns.TryAdd(boss, hash);
            if (boss.EndsWith("Uber", StringComparison.Ordinal))
                standIns.TryAdd(boss[..^"Uber".Length], hash);
        }
        var byArea = new Dictionary<ushort, ushort>();
        if (standIns.Count == 0) return byArea;
        foreach (var (hash, area) in areas)
        {
            if (areaLevels.GetValueOrDefault(hash) == 0 || witnessHashes.Contains(hash) || area.FinalBosses.Count == 0)
                continue;
            if (standIns.TryGetValue(area.FinalBosses[^1], out ushort key))
                byArea[hash] = key;
        }
        return byArea;
    }

    /// <summary>The arena copy the Maven stands in her Crucible: the boss's own <c>...Standalone</c> row, spelled with
    /// any case and underscores (<c>TheElderStandalone_</c>, <c>FragmentOfAngerSTANDALONE</c>); for a Conqueror's
    /// <c>...ApparitionUber</c> the <c>...ApparitionStandalone</c> row. A boss with no such row, or one the server
    /// cannot build yet, stays itself.</summary>
    static string ArenaCopyOf(string bossId)
    {
        string key = ArenaKey(bossId);
        if (key.EndsWith("uber", StringComparison.Ordinal)) key = key[..^"uber".Length];
        return _arenaIdByKey.TryGetValue(key + "standalone", out string? copy)
            && global::Game.Monsters.Find(copy) is { Supported: true } ? copy : bossId;
    }

    // The Feared stands the Synthete Nightmare's arena copy (LifeMultiplier 2430) for Venarius, not his own
    // ...Standalone row (400): kept from main (aa4e8a7167).
    const string VenariusBoss = "Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss";
    const string FearedVenariusCopy = "Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerBoss2Standalone";

    static string ArenaKey(string varietyId) => varietyId.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

    public static bool IsVoidWitnessArea(ushort areaHash16) =>
        _voidWitnessAreaHashes.Contains(areaHash16) || _standInWitnessByArea.ContainsKey(areaHash16);

    /// <summary>The witness an area saves: the stand-in of an Elder guardian map or Conqueror arena, else itself.
    /// </summary>
    static ushort WitnessKeyOf(ushort areaHash16) =>
        _standInWitnessByArea.GetValueOrDefault(areaHash16, areaHash16);

    /// <summary>Whether this is the Conqueror of the map's citadel, whom she waits for after the map's boss.</summary>
    internal static bool WatchesConqueror(Player player, string varietyId)
    {
        if (player.Instance is not { } instance || !MapStates.TryGetValue(instance, out var state)) return false;
        lock (state)
            return state.Active && !state.Completed && IsConqueror(state, varietyId);
    }

    static bool IsConqueror(MapWitnessState state, string varietyId) =>
        state.ConquerorWitness != 0 && _standInWitnessByBoss.GetValueOrDefault(varietyId) == state.ConquerorWitness;

    // ---- Witness persistence ----------------------------------------------------------------------------------------

    public static HashSet<ushort> WitnessedAreas(ISavedData data) => [.. ParseHashes(data.Get(WitnessedDataKey))];

    /// <summary>The witnessed areas in the order the Maven witnessed them.</summary>
    static List<ushort> WitnessOrder(ISavedData data) => ParseHashes(data.Get(WitnessedDataKey));

    public static IReadOnlyList<ushort> WitnessedAreaHashes(ISavedData data) =>
        [.. WitnessedAreas(data).Order()];

    public static bool AddWitnessedArea(ISavedData data, ushort areaHash16)
    {
        if (areaHash16 == 0) return false;
        return data.Change(WitnessedDataKey, old =>
        {
            var list = ParseHashes(old);
            if (list.Contains(areaHash16)) return null;
            list.Add(areaHash16);
            return FormatHashes(list);
        });
    }

    public static bool RemoveWitnessedAreas(ISavedData data, IEnumerable<ushort> areaHashes)
    {
        var toRemove = areaHashes.ToHashSet();
        if (toRemove.Count == 0) return false;
        return data.Change(WitnessedDataKey, old =>
        {
            var list = ParseHashes(old);
            return list.RemoveAll(toRemove.Contains) == 0 ? null : FormatHashes(list);
        });
    }

    public static bool ClearWitnessedAreas(ISavedData data) =>
        data.Change(WitnessedDataKey, old => string.IsNullOrEmpty(old) ? null : "");

    static List<ushort> ParseHashes(string? raw)
    {
        var list = new List<ushort>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (ushort.TryParse(part, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out ushort h) && h != 0 && !list.Contains(h))
                list.Add(h);
        return list;
    }

    static string FormatHashes(List<ushort> list) =>
        string.Join(',', list.Select(h => h.ToString("x4", System.Globalization.CultureInfo.InvariantCulture)));

    // ---- MavenFights progression helpers -----------------------------------------------------------------------------

    /// <summary>Returns the currently active <c>Atlas1..5</c> Maven fight based on completion LQFs 979..982.</summary>
    public static MapBossFights.Invitation? ActiveAtlasFight(IReadOnlySet<int> leagueFlags)
    {
        var fights = MapBossFights.Current;
        if (fights is null) return null;
        MapBossFights.Invitation? last = null;
        foreach (var inv in fights.Invitations)
        {
            if (inv.IsVoid) continue;
            last = inv;
            if (inv.CompleteLeagueFlag > 0 && !leagueFlags.Contains(inv.CompleteLeagueFlag))
                return inv;
        }
        return last;
    }

    /// <summary>Counts distinct witnessed normal Atlas maps (<c>AtlasNode.__col28 == 1</c>) currently stored.</summary>
    public static int CountWitnessedAtlasMaps(IReadOnlySet<ushort> witnessedAreas)
    {
        int count = 0;
        foreach (ushort hash in witnessedAreas)
            if (AtlasProgress.FindByAreaHash16(hash) is { IsWitnessable: true })
                count++;
        return count;
    }

    /// <summary>Resolves the player's current Maven dialogue escalation tier (0..5 = T1..T6).</summary>
    public static int CurrentMavenTierIndex(IReadOnlySet<int> leagueFlags)
    {
        int completed = 0;
        for (int lqf = 979; lqf <= 983; lqf++)
            if (leagueFlags.Contains(lqf)) completed++;
        return Math.Clamp(completed, 0, 5);
    }

    /// <summary>Plays a <c>MavenDialog</c> row's <c>NPCTextAudio</c> line at the player's current Maven tier.</summary>
    public static async Task<bool> PlayMavenDialog(Player player, string dialogId, uint speakerObjectId = 0)
    {
        if (!_mavenDialogs.TryGetValue(dialogId, out var tiers)) return false;
        int tier = CurrentMavenTierIndex(player.Character.LeagueQuestFlags);
        int? audioRow = null;
        for (int t = Math.Min(tier, tiers.Length - 1); t >= 0; t--)
            if (tiers[t] is int found and >= 0) { audioRow = found; break; }
        if (audioRow is null)
            audioRow = tiers.FirstOrDefault(r => r is >= 0);
        if (audioRow is not int row) return false;
        int speakerRow = global::Game.Npcs.Find(MavenSpeakerNpcId)?.Row ?? 493;
        await Send(player, InstanceNpcs.TextAudio(speakerObjectId, (ushort)speakerRow, (ushort)row),
            $"0x01c7 MavenDialog {dialogId} (T{tier + 1} → NPCTextAudio {row})");
        return true;
    }

    // ---- Ruleset 112 (MavenBossFightRules) wire packets --------------------------------------------------------------

    /// <summary>S→C 0x001e ruleset string event (<c>0x1421a44a0</c>): <c>u16 0x001e, u32 BE entityId, u16 BE len, ASCII</c>.</summary>
    public static byte[] RulesetEventPacket(uint entityId, string eventName)
    {
        byte[] ascii = Encoding.ASCII.GetBytes(eventName);
        return new LoginWriter()
            .U16(RulesetEventId)
            .U32(entityId)
            .U16(checked((ushort)ascii.Length))
            .Bytes(ascii)
            .ToArray();
    }

    // FUN_141731a60 / 1417318d0: the last four floats are coefficients and time, in radians and seconds.
    public static byte[] MavenBossRingStatePacket(byte state, float angle, float speed, float acceleration, float elapsedSeconds)
    {
        var payload = new BlobWriter().U8(0).U8(state).F32(angle).F32(speed).F32(acceleration).F32(elapsedSeconds).ToArray();
        return InstanceRulesets.Data(MavenBossRulesetRow, payload);
    }

    /// <summary>S→C 0x02c9 Ruleset 112 sub-id 1: stop rings.</summary>
    public static byte[] MavenBossStopRingsPacket() =>
        InstanceRulesets.Data(MavenBossRulesetRow, [1]);

    /// <summary>S→C 0x02c9 Ruleset 112 sub-id 2: start rings.</summary>
    public static byte[] MavenBossStartRingsPacket() =>
        InstanceRulesets.Data(MavenBossRulesetRow, [2]);

    // ---- Transient AreaQuestFlags ------------------------------------------------------------------------------------

    /// <summary>Zero-allocation transient quest flags for <c>MavenHub</c> and <c>MavenBoss</c>.</summary>
    internal static IReadOnlyList<string> TransientAreaFlags(Player player)
    {
        if (player.Layout.Id == MavenBossAreaId)
            return FlagsMavenBossArea;
        if (player.Layout.Id == MavenHubAreaId)
        {
            var run = global::Game.MapRunOf(player);
            bool owner = run is null || string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);
            bool isVoid = CrucibleStates.TryGetValue(player.Instance, out var st)
                ? st.Fight?.IsVoid == true
                : (run is { ItemRow: > 0 } && MapBossFights.Current.InvitationOf(run.ItemRow)?.IsVoid == true);
            bool started = st?.Started == true;
            bool complete = st?.Completed == true;
            if (isVoid)
            {
                if (complete) return owner ? FlagsHubVoidCompleteOwner : FlagsHubVoidComplete;
                if (started) return owner ? FlagsHubVoidStartedOwner : FlagsHubVoidStarted;
                return owner ? FlagsHubVoidReadyOwner : FlagsHubVoidReady;
            }
            if (complete) return owner ? FlagsHubAtlasCompleteOwner : FlagsHubAtlasComplete;
            if (started) return owner ? FlagsHubAtlasStartedOwner : FlagsHubAtlasStarted;
            return owner ? FlagsHubAtlasReadyOwner : FlagsHubAtlasReady;
        }
        if (MapDevice.OpenOf(CharacterName(player)) is { PortalsLeft: > 0, Area.Id: MavenHubAreaId } open)
        {
            bool isVoid = open.ItemRow > 0 && MapBossFights.Current.InvitationOf(open.ItemRow)?.IsVoid == true;
            return isVoid ? FlagsVoidPortalsOpen : FlagsAtlasPortalsOpen;
        }
        return FlagsNone;
    }

    // ---- Kirac open_maven_invitation → 0x7b 0x52 + MavenInvitations slot 0..10 ---------------------------------------

    /// <summary>Handles Kirac's <c>DispatchRulesetEvent("open_maven_invitation &lt;FightId&gt;")</c>:
    /// ensures the invitation item sits in <c>PlayerInventories.MavenInvitations</c> slot <c>0..10</c> and opens the
    /// native Maven Invitation Map Device screen (<c>S→C 0x007b</c> kind <c>0x52</c>, <c>u8 invSlot</c>) so Activate
    /// sends <c>C→S 0x0298</c>.</summary>
    public static async Task<bool> OpenMavenInvitationUi(Player player, string script)
    {
        var match = OpenMavenInvitationRegex.Match(script ?? "");
        if (!match.Success) return false;
        string fightId = match.Groups[1].Value;
        var fight = MapBossFights.Current?.InvitationById(fightId);
        if (fight is null || ItemsFor(player).Row(fight.ItemRow) is not { } type)
            return false;
        if (!InvitationOpenable(fight, player.Character.LeagueQuestFlags))
        {
            Console.WriteLine($"[maven] {player.Connection.Remote} open_maven_invitation {fight.Id}: "
                + "refused, not ready or not the current step");
            return true;
        }

        byte slot = (byte)Math.Clamp(fight.Slot, 0, 10);
        var items = ItemsOf(player);
        var existing = items.Items(PlayerInventories.MavenInvitations).FirstOrDefault(i => i.X == slot);
        if (existing is null)
        {
            var created = items.Put(PlayerInventories.MavenInvitations,
                new InventoryItem(items.NewItemId(), slot, 0, ItemCatalog.Create(type)));
            await Send(player, InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(PlayerInventories.MavenInvitations),
                items.NextRevision(PlayerInventories.MavenInvitations), [], [created]),
                $"0x00bf MavenInvitations slot {slot}: placed {type.Name} ({fight.Id})");
        }
        await Send(player, InstanceWaypoints.OpenUi(MavenInvitationUiKind, slot),
            $"0x007b open MavenInvitationMapDeviceScreen (kind 0x52, slot {slot} {fight.Id})");
        return true;
    }

    // ---- RulesetEvent hook (set_maven_region_flag, maven_dialog:*, open_maven_invitation) -----------------------------

    internal static async Task<bool> OnRulesetEvent(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, string ev)
    {
        if (ev.StartsWith("open_maven_invitation", StringComparison.OrdinalIgnoreCase))
            return await OpenMavenInvitationUi(player, ev);

        if (string.Equals(ev, "set_maven_region_flag", StringComparison.OrdinalIgnoreCase))
        {
            await ActivateFirstWitnessInCurrentMap(player);
            return true;
        }

        if (ev.StartsWith("maven_dialog:", StringComparison.OrdinalIgnoreCase))
        {
            string dialogId = ev["maven_dialog:".Length..].Trim();
            return await PlayMavenDialog(player, dialogId, npcId);
        }

        return false;
    }

    static async Task ActivateFirstWitnessInCurrentMap(Player player)
    {
        var state = MapStates.GetOrCreateValue(player.Instance);
        bool first = !player.Character.LeagueQuestFlags.Contains(EnvoyEncounters.LqfMavenBeacon)
            && !ClientHasQuestFlag(player, "HaveMavenMapDeviceAlteration");
        lock (state)
        {
            state.FirstWitness = first;
            state.WitnessesMap |= first;
        }
        await EnsureMavenSpectatorSpawned(player, state);
        await PlayMavenDialog(player, "MavenBossFightEncounter", state.SpectatorId);
    }

    // ---- AreaRuleset, PlayerEntered, AreaTick, ObjectUse, Kill, MessagesHandled --------------------------------------

    internal static (byte Row, byte? PreloadGroup)? AreaRulesetFor(Player player) =>
        player.Layout.Id == MavenBossAreaId ? (MavenBossRulesetRow, null) : null;

    internal static async Task OnPlayerEntered(Player player)
    {
        await SyncWritAccess(player);
        if (player.Layout.Id == MavenHubAreaId)
        {
            await EnterMavenHub(player);
            return;
        }
        if (player.Layout.Id == MavenBossAreaId)
        {
            await EnterMavenBoss(player);
            return;
        }
        await CheckEnterWitnessedMap(player);
    }

    public static async Task CheckEnterWitnessedMap(Player player)
    {
        var run = global::Game.MapRunOf(player);
        if (run is null) return;
        var lqfs = player.Character.LeagueQuestFlags;
        bool firstWitness = run.Atlas && run.Area.Tier >= 3 && run.Mods.MapRarity != ItemRarity.Unique
            && lqfs.Contains(EnvoyEncounters.LqfEnvoyMavenWarning)
            && !lqfs.Contains(EnvoyEncounters.LqfMavenBeacon)
            && !ClientHasQuestFlag(player, "HaveMavenMapDeviceAlteration");

        bool regularWitness = false;
        ushort conquerorWitness = 0;
        if (run.BossOption == 1 && lqfs.Contains(EnvoyEncounters.LqfMavenBeacon))
        {
            var data = WorldOf(PlayerOf(player)).AccountData;
            var witnessed = WitnessedAreas(data);
            if (!witnessed.Contains(WitnessKeyOf(player.Layout.Hash)))
            {
                if (IsVoidWitnessArea(player.Layout.Hash))
                    regularWitness = true;
                else if (AtlasProgress.OfArea(player.Layout.Id) is { IsWitnessable: true })
                {
                    var activeFight = ActiveAtlasFight(lqfs);
                    if (activeFight is null || run.Area.Tier >= activeFight.MinMapTier)
                        regularWitness = true;
                }
            }
            // A Conqueror of any level counts, whatever his map's tier and witness.
            if (HunterCitadel.BossOf(player) is { } conqueror
                && _standInWitnessByBoss.TryGetValue(conqueror, out ushort standIn) && !witnessed.Contains(standIn))
                conquerorWitness = standIn;
        }

        bool witnessesMap = firstWitness || regularWitness;
        if (!witnessesMap && conquerorWitness == 0) return;
        var state = MapStates.GetOrCreateValue(player.Instance);
        lock (state)
        {
            state.FirstWitness |= firstWitness;
            state.WitnessesMap |= witnessesMap;
            if (conquerorWitness != 0 && state.ConquerorWitness == 0)
            {
                state.ConquerorWitness = conquerorWitness;
                state.Completed = false;
            }
        }
        await EnsureMavenSpectatorSpawned(player, state);
        ushort here = player.Layout.Hash;
        string? comment = witnessesMap ? BossComment(here) : null;
        string encounter = witnessesMap && !IsVoidWitnessArea(here) ? comment ?? "MavenBossFightEncounter"
            : FirstOffAtlasWitness(player, WorldOf(PlayerOf(player)).AccountData) ? "MavenFirstOffAtlassBossEncounter"
            : comment ?? "MavenOffAtlasBossEncounter";
        await PlayMavenDialog(player, encounter, state.SpectatorId);
    }

    /// <summary>Her comment on the map's boss in place of the plain encounter line. Estimated (only the line names say
    /// where they belong): Sirus, The Elder, The Shaper and Kitava by their varieties, "Three." for three different
    /// bosses, "Many!" for any other number above one; none for anything else. Her Merveil comment has no moment: no
    /// area with Merveil can be witnessed.</summary>
    static string? BossComment(ushort areaHash)
    {
        if (!_worldAreasByHash.TryGetValue(areaHash, out var info)) return null;
        var bosses = info.FinalBosses;
        static bool Is(string id, string prefix) => id.Split('/')[^1].StartsWith(prefix, StringComparison.Ordinal);
        if (bosses.Any(b => Is(b, "AtlasExile5"))) return "MavenSirusComment";
        if (bosses.Any(b => Is(b, "TheElder"))) return "MavenElderComment";
        if (bosses.Any(b => Is(b, "TheShaper"))) return "MavenShaperComment";
        if (bosses.Any(b => Is(b, "KitavaFinalMap"))) return "MavenKitavaComment";
        return bosses.Count == 3 ? "MavenTrioFightComment" : bosses.Count > 1 ? "MavenGroupBossFightComment" : null;
    }

    /// <summary>Whether this would be the first boss she witnesses off the Atlas. Estimated: no off-Atlas witness is
    /// saved and no off-Atlas invitation (Void1..6) was ever won, so it can be the first again after a lost
    /// invitation.</summary>
    static bool FirstOffAtlasWitness(Player player, ISavedData data)
    {
        var lqfs = player.Character.LeagueQuestFlags;
        return !WitnessedAreas(data).Any(IsVoidWitnessArea)
            && MapBossFights.Current?.Invitations.Any(f => f.IsVoid && lqfs.Contains(f.CompleteLeagueFlag)) != true;
    }

    static async Task EnsureMavenSpectatorSpawned(Player player, MapWitnessState state)
    {
        if (SpawnedSpectators.TryGetValue(player, out var shown)
            && ReferenceEquals(shown.Area, player.Area) && shown.Epoch == player.ProjectileEpoch)
        {
            if (state.SpectatorId == 0) state.SpectatorId = shown.SpectatorId;
            return;
        }
        uint existingId = 0;
        lock (player.Npcs)
        {
            foreach (var (id, npc) in player.Npcs)
                if (string.Equals(npc.Npc.Id, MavenObserverNpcId, StringComparison.Ordinal)) { existingId = id; break; }
        }
        if (existingId != 0)
        {
            state.SpectatorId = existingId;
            state.SpectatorSpawned = true;
            SpawnedSpectators.AddOrUpdate(player, new SpawnedSpectator(player.Area, player.ProjectileEpoch, existingId));
            return;
        }
        if (global::Game.Npcs.Find(MavenObserverNpcId) is not { Supported: true } observer) return;
        var boss = player.Area.Monsters.Values.FirstOrDefault(m => !m.Dead && m.Rarity == MonsterRarity.Unique);
        var at = boss is not null
            ? player.Layout.Near((boss.Walk.Position(global::Game.AreaTime(player)).X + 6,
                boss.Walk.Position(global::Game.AreaTime(player)).Y - 6))
            : player.Layout.Near((player.Layout.SpawnX + 8, player.Layout.SpawnY));
        uint spawnedId = await global::Game.SpawnNpc(player, observer, at.X, at.Y, 0f);
        if (spawnedId == 0) return;
        lock (state)
        {
            state.SpectatorId = spawnedId;
            state.SpectatorSpawned = true;
        }
        SpawnedSpectators.AddOrUpdate(player, new SpawnedSpectator(player.Area, player.ProjectileEpoch, spawnedId));
    }

    /// <summary>Scales Destructive Play's 1–3 summoned bosses inversely with remaining monsters in the map.</summary>
    public static int DestructivePlayBossCount(int remainingMonsters) =>
        remainingMonsters < 50 ? 3 : remainingMonsters < 120 ? 2 : 1;

    /// <summary>AreaTick binding: releases staggered Maven Crucible waves; in a watched map, helps the boss and
    /// speaks when it changes phase.</summary>
    public static Func<Player, double, Task>? TickBinding(Player player)
    {
        if (player.Layout.Id == MavenHubAreaId)
        {
            return async (p, _) =>
            {
                if (p.Closed || p.LeavingArea) return;
                if (!CrucibleStates.TryGetValue(p.Instance, out var state) || !state.Started) return;
                double now = global::Game.AreaTime(p);
                if (state.Gate.Wait(0))
                {
                    try { await CampaignBossHelpers.ExpireEffects(p, state.ReleaseEffects, now); }
                    finally { state.Gate.Release(); }
                }
                if (state.Completed) return;
                if (state.NextBossIndex >= state.PendingBosses.Count || now < state.NextReleaseAt) return;
                await ReleaseNextCrucibleBosses(p, state, 1, announceDialog: true, requireDueAt: now);
            };
        }
        if (player.Layout.Id == MavenBossAreaId) return null;
        if (global::Game.MapRunOf(player) is null) return null;
        return async (p, _) =>
        {
            if (p.Closed || p.LeavingArea) return;
            // One read: the map state and every help record below name this same instance.
            var instance = p.Instance;
            if (instance is null || !MapStates.TryGetValue(instance, out var state)) return;
            // Before the early return: a help still running when the map's boss dies must still end.
            await ExpireHelpEffects(p, instance, state, AreaTime(p));
            if (!state.Active || state.Completed) return;
            await EnsureMavenSpectatorSpawned(p, state);
            uint cachedBossId;
            int cachedSearchVer;
            lock (state)
            {
                cachedBossId = state.BossId;
                cachedSearchVer = state.BossSearchVersion;
            }

            uint targetKey = 0;
            SpawnedMonster? boss = null;
            AtlasProgress.Node? node = null;
            using (global::Game.ProjectileMutation(p, advance: false))
            {
                if (cachedBossId != 0 && p.Area.Monsters.TryGetValue(cachedBossId, out var cachedBoss)
                    && !cachedBoss.Dead && cachedBoss.Life > 0 && cachedBoss.Rarity == MonsterRarity.Unique)
                {
                    targetKey = cachedBossId;
                    boss = cachedBoss;
                }
                else
                {
                    int ver = p.Area.MonstersVersion;
                    if (cachedBossId == 0 && cachedSearchVer == ver) return;
                    node = AtlasProgress.OfArea(p.Layout.Id);
                    var living = p.Area.SyncLivingMonsters();
                    for (int i = 0; i < living.Count; i++)
                    {
                        var (id, m) = living[i];
                        if (m.Dead || m.Life == 0 || m.Rarity != MonsterRarity.Unique) continue;
                        if (m.Variety is { } v && !IsWatchedBoss(p, state, node, v.Id)) continue;
                        targetKey = id;
                        boss = m;
                        break;
                    }
                    lock (state)
                    {
                        state.BossId = targetKey;
                        state.BossSearchVersion = ver;
                    }
                }
            }
            if (boss is null || boss.MaxLife == 0) return;

            int phase = boss.LifePhases is { } gate ? gate.Completed + (gate.Active ? 1 : 0) : 0;
            bool newPhase;
            lock (state)
            {
                newPhase = targetKey == cachedBossId && phase > state.BossPhase;
                state.BossPhase = phase;
            }
            if (newPhase)
                foreach (var peer in InstancePeers(p))
                    await PlayMavenDialog(peer, "MavenWitnessPhaseTransition", state.SpectatorId);

            if (!state.ExtraBossesSpawned && boss.Life < boss.MaxLife)
            {
                node ??= AtlasProgress.OfArea(p.Layout.Id);
                state.ExtraBossesSpawned = true;
                int extraChance = global::Game.MapModsOf(p)?.Get(Stat.AtlasKeystoneMavenSpawnsExtraMapBossesWhileWitnessingChancePct) ?? 0;
                if (Quantities.HasOverrides)
                    extraChance = (int)Math.Clamp(Quantities.Of("wave13_percent_chance_clamped",
                        Math.Clamp(extraChance, 0, 100), PercentChanceClampedInputs, [extraChance], LeagueFor(p)), 0, 100);
                if (extraChance > 0 && (extraChance >= 100 || global::Game.AreaRng(p).Next(100) < extraChance))
                {
                    var rng = global::Game.AreaRng(p);
                    var supported = MapScarabBosses.Bosses.Where(v => v.Supported).ToArray();
                    var pool = node is { FinalBosses.Count: > 0 }
                        ? supported.Where(v => !node.FinalBosses.Contains(v.Id)).ToArray()
                        : supported;
                    if (pool.Length == 0) pool = supported;
                    if (pool.Length > 0)
                    {
                        int count = DestructivePlayBossCount(global::Game.LivingMonstersLocked(p));
                        var origin = boss.Walk.Position(AreaTime(p));
                        byte lvl = (byte)Math.Clamp(global::Game.MapRunOf(p)?.Area.Level ?? 75, 1, 100);
                        for (int i = 0; i < count; i++)
                        {
                            var chosen = pool[rng.Next(pool.Length)];
                            double angle = 2.0 * Math.PI * i / count;
                            var pos = p.Layout.Near((origin.X + (int)Math.Round(Math.Cos(angle) * 16), origin.Y + (int)Math.Round(Math.Sin(angle) * 16)));
                            uint extraId = await global::Game.SpawnMonster(p, chosen, lvl, MonsterRarity.Unique, pos.X, pos.Y, log: true, alone: false, unrisen: false, bulk: true,
                                owned: (id, _) => AtlasKeystoneMechanics.MarkDestructivePlayBoss(instance, id));
                            if (extraId != 0) AtlasKeystoneMechanics.MarkDestructivePlayBoss(instance, extraId);
                        }
                        await PlayMavenDialog(p, "MavenReleaseBossIntoArena", state.SpectatorId);
                    }
                }
            }

            if (boss.Life < boss.MaxLife) await HelpWatchedBoss(p, instance, state, targetKey, boss);
        };
    }

    /// <summary>Whether a unique is a boss she watches: the citadel's Conqueror, or a final boss of the map or area
    /// (only a listed boss's death is witnessed).</summary>
    static bool IsWatchedBoss(Player player, MapWitnessState state, AtlasProgress.Node? node, string varietyId)
    {
        if (IsConqueror(state, varietyId)) return true;
        if (!state.WitnessesMap) return false;
        if (node is not null) return node.FinalBosses.Contains(varietyId);
        return _worldAreasByHash.TryGetValue(player.Layout.Hash, out var area) && area.FinalBosses.Contains(varietyId);
    }

    // ---- Her help to the boss she watches -------------------------------------------------------------------------

    // The help skills of TheMavenMap (MonsterVarieties 9026) the server can carry out; the guard's cooldown is from
    // GrantedEffectsPerLevel (GrantedEffects 10617 MavenMapQuickGuardAlly, Cooldown 10000). The tendrils, the decay on
    // hit, the clone and the four orb skills need monsters, ground effects or on-hit damage the server does not build
    // yet; they are left out.
    // Estimated (no source, the user's call 2026-12-26): she casts one random help skill that is ready, one at a time,
    // once the boss has lost life; her cast time is 2.5 s (GrantedEffects), so she picks again 2.5 s after a cast.
    const double MavenHelpCastSeconds = 2.5, MavenGuardCooldown = 10.0, MavenGuardSeconds = 3.0, MavenHealSeconds = 2.0;
    // Estimated: the heal is about 20% of the boss's life over 2 s (the user, 2026-12-26): 600% per minute, given to
    // its energy shield too, which buff 1772 maven_boss_heal also regenerates. The client lists no cooldown; poewiki
    // says it grows after every cast, so 10 s after the first heal and 5 s more per heal on the same boss (Estimated,
    // no number anywhere).
    const int MavenHealRegenPerMinutePct = 600;
    const double MavenHealFirstCooldown = 10.0, MavenHealCooldownStep = 5.0;
    // Estimated: the guard's buff 1789 maven_quick_guard holds additional physical damage reduction and all
    // resistances; the client's "absorbs 75% of damage for 3 s" is given as 75 to both, without the absorb cap.
    const int MavenGuardReductionPct = 75;
    const string MavenHealStats = "maven_boss_heal", MavenGuardStats = "maven_quick_guard";
    static readonly Dictionary<uint, int> MavenHealBuffStats = new()
    {
        [Stat.LifeRegenerationRatePerMinutePct] = MavenHealRegenPerMinutePct,
        [Stat.BaseEnergyShieldRegenerationRatePerMinutePct] = MavenHealRegenPerMinutePct,
    };
    static readonly Dictionary<uint, int> MavenGuardBuffStats = new()
    {
        [Stat.BaseAdditionalPhysicalDamageReductionPct] = MavenGuardReductionPct,
        [Stat.ResistAllPct] = MavenGuardReductionPct,
    };

    static async Task HelpWatchedBoss(Player p, InstanceState instance, MapWitnessState state, uint targetKey,
        SpawnedMonster boss)
    {
        double now = AreaTime(p);
        string skill;
        double prevNextHelpAt, prevSkillReadyAt;
        bool hadPrevSkillReady;
        uint prevHealTarget;
        int prevHealCasts;
        long myGen;
        lock (state)
        {
            if (now < state.NextHelpAt) return;
            prevNextHelpAt = state.NextHelpAt;
            prevHealTarget = state.HealTarget;
            prevHealCasts = state.HealCasts;
            if (state.HealTarget != targetKey)
            {
                state.HealTarget = targetKey;
                state.HealCasts = 0;
            }
            bool healReady = now >= state.HelpReadyAt.GetValueOrDefault(MavenHealStats, double.NegativeInfinity);
            bool guardReady = now >= state.HelpReadyAt.GetValueOrDefault(MavenGuardStats, double.NegativeInfinity);
            if (!healReady && !guardReady) return;
            skill = healReady && guardReady ? (global::Game.AreaRng(p).Next(2) == 0 ? MavenHealStats : MavenGuardStats)
                : healReady ? MavenHealStats : MavenGuardStats;
            hadPrevSkillReady = state.HelpReadyAt.TryGetValue(skill, out prevSkillReadyAt);
            state.NextHelpAt = now + MavenHelpCastSeconds;
            state.HelpReadyAt[skill] = now + (skill == MavenHealStats
                ? MavenHealFirstCooldown + MavenHealCooldownStep * state.HealCasts++
                : MavenGuardCooldown);
            myGen = ++state.HelpGeneration;
        }
        bool heal = skill == MavenHealStats;
        double seconds = heal ? MavenHealSeconds : MavenGuardSeconds;
        var effect = new HelpEffect(now + seconds, targetKey, boss, p.NextBuff++, skill);
        // Listed and set under one lock, so an unload (ClearTables) sees every stat to take off, and none comes after.
        lock (state)
        {
            if (_unloaded) return;
            state.HelpEffects.Add(effect);
            boss.SetTemporaryStats(skill, heal ? MavenHealBuffStats : MavenGuardBuffStats);
        }
        // The buff is the area's record, so if this player left meanwhile, or a send fails, another one in the map
        // carries it. Buff.Add fills the fields the row's client behaviour reads: maven_quick_guard (QuickGuardBuff)
        // reads one list word, its remaining absorb, and the client crashes without it.
        byte[] buff = new Buff(heal ? MavenBossHealBuffRow : MavenQuickGuardBuffRow, state.SpectatorId,
            U68: Buff.Seconds(seconds)).Add(targetKey, effect.BuffInstance);
        // Checked at each carrier's send gate: once the effect ended (expiry, unload) before its buff went out, no
        // carrier sends it, so no 0x01c1 can follow its end with nothing left to take it off.
        var carrier = await SendHelpRecord(p, instance, null, targetKey, () =>
        {
            lock (state)
            {
                if (!state.HelpEffects.Contains(effect)) return null;
                effect.Shown = true;
                return buff;
            }
        }, $"0x01c1 Maven {(heal ? "heal" : "guard")} on boss 0x{targetKey:x} for {seconds} s");
        if (carrier is null)
        {
            // Nobody in the map received the buff: clear any phantom Shown flag, take off her stats, and restore
            // cooldown/cast advancement only if this cast still owns the effect and no newer cast took over.
            lock (state)
            {
                effect.Shown = false;
                if (state.HelpEffects.Remove(effect))
                {
                    boss.RemoveTemporaryStats(skill);
                    if (state.HelpGeneration == myGen)
                    {
                        state.NextHelpAt = prevNextHelpAt;
                        state.HealTarget = prevHealTarget;
                        state.HealCasts = prevHealCasts;
                        if (hadPrevSkillReady) state.HelpReadyAt[skill] = prevSkillReadyAt;
                        else state.HelpReadyAt.Remove(skill);
                    }
                }
            }
            return;
        }
        Console.WriteLine($"[maven] {p.Character.Name}: Maven casts {(heal ? "her heal" : "her guard")} "
            + $"on boss 0x{targetKey:x} ({boss.Life}/{boss.MaxLife} life)");
        // After the send: her line only to a player still in this map, and not once the module unloaded.
        if (ReferenceEquals(carrier, p) && !_unloaded && !p.Closed && !p.LeavingArea
            && ReferenceEquals(p.Instance, instance))
            await PlayMavenDialog(p, heal ? "MavenHealSkill" : "MavenGuardSkill", state.SpectatorId);
    }

    static async Task ExpireHelpEffects(Player p, InstanceState instance, MapWitnessState state, double now)
    {
        List<HelpEffect>? due = null;
        lock (state)
        {
            for (int i = state.HelpEffects.Count - 1; i >= 0; i--)
                if (now >= state.HelpEffects[i].Until)
                {
                    (due ??= []).Add(state.HelpEffects[i]);
                    state.HelpEffects.RemoveAt(i);
                }
        }
        if (due is null) return;
        // Every stat comes off before any send, so a send that fails cannot leave one behind.
        foreach (var effect in due) effect.Monster.RemoveTemporaryStats(effect.StatsKey);
        // Shared over the removals, so a carrier whose send failed is not picked again for the next one.
        HashSet<Player>? failed = null;
        // Shown is final now: it is only set under the lock while the effect is listed. A buff never shown gets no
        // 0x01c2, and its own send finds the effect gone at the gate and is dropped.
        foreach (var effect in due)
        {
            if (!effect.Shown) continue;
            failed ??= [];
            byte[] removal = InstanceEntities.RemoveBuff(effect.Target, effect.BuffInstance);
            if (await SendHelpRecord(p, instance, failed, effect.Target, () => removal,
                    $"0x01c2 Maven help buff ended on 0x{effect.Target:x}") is null)
                return;
        }
    }

    /// <summary>Sends one of her help records (a buff or its removal: the area's record) to
    /// <paramref name="preferred"/> if still live in <paramref name="instance"/>, else to another live player there,
    /// moving on to the next one when a send throws or is not delivered (closed session, area left, gate refused).
    /// Every such player joins <paramref name="failed"/> and is skipped from then on, even while its socket still
    /// looks open. <paramref name="record"/> runs at the send gate; null there withdraws the record and stops. Returns
    /// the player that got it, or null when it was withdrawn or no player is left.</summary>
    static async Task<Player?> SendHelpRecord(Player preferred, InstanceState instance, HashSet<Player>? failed,
        uint target, Func<byte[]?> record, string log)
    {
        bool withdrawn = false;
        byte[]? AtGate() => record() is { } bytes ? bytes : Withdraw();
        byte[]? Withdraw()
        {
            withdrawn = true;
            return null;
        }
        while (HelpCarrier(preferred, instance, failed) is { } carrier)
        {
            bool sent;
            try { sent = await global::Game.SendWorldRecord(carrier, target, AtGate, log); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                sent = false;
            }
            if (sent) return carrier;
            if (withdrawn) return null;
            (failed ??= []).Add(carrier);
        }
        return null;
    }

    static Player? HelpCarrier(Player preferred, InstanceState instance, HashSet<Player>? failed)
    {
        if (IsHelpCarrier(preferred, instance, failed)) return preferred;
        foreach (var peer in instance.PlayersExcept(0))
            if (IsHelpCarrier(peer, instance, failed)) return peer;
        return null;
    }

    static bool IsHelpCarrier(Player peer, InstanceState instance, HashSet<Player>? failed) =>
        failed?.Contains(peer) != true && !peer.Closed && !peer.LeavingArea
        && !peer.Connection.WorldOutput.Closed && ReferenceEquals(peer.Instance, instance);

    // ---- Map boss kill: first witness Beacon drop OR regular witness recording ---------------------------------------

    /// <summary>Processes Maven witnessing when a map's final boss dies. Returns true when <paramref name="peer"/>
    /// newly witnessed this map (so the caller can include flag <c>0x04</c> in <c>0x01a4</c>).</summary>
    public static async Task<bool> OnMapBossKilled(Player killer, Player peer, MonsterInfo monster, AtlasProgress.Node? node)
    {
        if (!MapStates.TryGetValue(killer.Instance, out var state))
            return false;
        bool active, firstWitness, witnessesMap, conqueror;
        ushort conquerorWitness;
        uint spectatorId;
        lock (state)
        {
            active = state.Active;
            firstWitness = state.FirstWitness;
            witnessesMap = state.WitnessesMap;
            conquerorWitness = state.ConquerorWitness;
            conqueror = IsConqueror(state, monster.VarietyId);
            spectatorId = state.SpectatorId;
        }
        if (!active) return false;

        if (firstWitness && !peer.Character.LeagueQuestFlags.Contains(EnvoyEncounters.LqfMavenBeacon)
            && !ClientHasQuestFlag(peer, "HaveMavenMapDeviceAlteration"))
        {
            lock (state) state.Completed = true;
            await global::Game.DropQuestItem(peer, EnvoyEncounters.MavenBeaconItem, (monster.X, monster.Y), "The Maven");
            if (!ClientHasQuestFlag(peer, "PickUpMavenAlteration"))
                await SetQuestFlags(peer, ["PickUpMavenAlteration"]);
            await PlayMavenDialog(peer, "MavenBossVictory", spectatorId);
            return false;
        }

        if (!peer.Character.LeagueQuestFlags.Contains(EnvoyEncounters.LqfMavenBeacon))
            return false;

        // A citadel's Conqueror comes after the map's own boss, so that boss does not end her watch there.
        if (!conqueror && !witnessesMap) return false;

        var data = WorldOf(PlayerOf(peer)).AccountData;
        ushort areaHash = conqueror ? conquerorWitness : WitnessKeyOf(killer.Layout.Hash);
        bool firstOffAtlas = IsVoidWitnessArea(areaHash) && FirstOffAtlasWitness(peer, data);
        bool added = AddWitnessedArea(data, areaHash);
        lock (state) state.Completed = conqueror || state.ConquerorWitness == 0;
        if (!added) return false;

        int extraWitnessChance = global::Game.MapModsOf(peer)?.Get(Stat.MapMavenCollectsAdditionalRandomMapChancePct) ?? 0;
        if (extraWitnessChance > 0)
        {
            var rng = global::Game.AreaRng(peer);
            int rolls = extraWitnessChance / 100 + (extraWitnessChance % 100 > 0 && rng.Next(100) < extraWitnessChance % 100 ? 1 : 0);
            if (rolls > 0)
            {
                var witnessed = WitnessedAreas(data);
                int minTier = ActiveAtlasFight(peer.Character.LeagueQuestFlags)?.MinMapTier ?? 0;
                var atlas = global::Game.MapDevices?.Atlas;
                var voidstoneSlots = minTier > 0 ? MapTierGate.VoidstoneSlots(peer) : null;
                var candidates = AtlasProgress.Maps
                    .Where(n => n.IsWitnessable && n.AreaHashes.FirstOrDefault() is ushort ah && ah != 0
                        && !witnessed.Contains(ah)
                        && (minTier == 0
                            || atlas?.ByHash16(ah) is { } layout
                                && MapTierGate.TierOf(voidstoneSlots!, layout) >= minTier))
                    .ToList();
                for (int i = 0; i < rolls && candidates.Count > 0; i++)
                {
                    int idx = rng.Next(candidates.Count);
                    var bonusNode = candidates[idx];
                    candidates.RemoveAt(idx);
                    ushort bonusHash = bonusNode.AreaHashes.FirstOrDefault();
                    if (bonusHash != 0 && AddWitnessedArea(data, bonusHash))
                    {
                        var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
                        await Send(peer, AtlasProgress.NodeMessage(bonusNode,
                            bonus: AtlasProgress.BonusCompleted(data).Contains(bonusNode.Id), witnessed: true,
                            tangleCount: tangle, cleansingCount: cleansing),
                            $"0x01a4 The Most Toys extra Maven witness: {bonusNode.Name} ({bonusNode.Id})");
                    }
                }
            }
        }

        var newlyReady = await EvaluateWitnessThresholds(peer, data);
        if (newlyReady.Count > 0)
        {
            bool isVoid = newlyReady.Any(f => f.IsVoid);
            await PlayMavenDialog(peer, isVoid ? "MavenOffAtlasInvitation" : "MavenInvitationToFight", state.SpectatorId);
            Console.WriteLine(
                $"[maven] {peer.Character.Name}: invitation ready: {string.Join(", ", newlyReady.Select(f => f.Id))}");
        }
        else
        {
            await PlayMavenDialog(peer, firstOffAtlas ? "MavenFirstOffAtlasBossVictory"
                : IsVoidWitnessArea(areaHash) ? "MavenOffAtlasBossVictory" : "MavenBossVictory", state.SpectatorId);
        }
        return true;
    }

    /// <summary>Evaluates <c>Atlas1..5</c> and <c>Void1..6</c> witness thresholds and sets ready LQFs
    /// (<c>1019</c> for Atlas, <c>1100..1104, 1161</c> for Void1..6).</summary>
    public static async Task<List<MapBossFights.Invitation>> EvaluateWitnessThresholds(Player player, ISavedData data)
    {
        var readyNow = new List<MapBossFights.Invitation>();
        var witnessed = WitnessedAreas(data);
        var lqfs = player.Character.LeagueQuestFlags;
        var toSet = new List<int>();

        if (ActiveAtlasFight(lqfs) is { } activeAtlas && !lqfs.Contains(LqfAtlasReady))
        {
            if (CountWitnessedAtlasMaps(witnessed) >= activeAtlas.Count)
            {
                toSet.Add(LqfAtlasReady);
                readyNow.Add(activeAtlas);
            }
        }

        if (MapBossFights.Current is { } fights)
        {
            foreach (var inv in fights.Invitations)
            {
                if (!inv.IsVoid || inv.ReadyLeagueFlag <= 0 || inv.WitnessAreaHashes.Count == 0) continue;
                if (lqfs.Contains(inv.ReadyLeagueFlag)) continue;
                if (inv.WitnessAreaHashes.All(witnessed.Contains))
                {
                    toSet.Add(inv.ReadyLeagueFlag);
                    readyNow.Add(inv);
                }
            }
        }

        if (toSet.Count > 0)
            await SetLeagueQuestFlags(player, toSet);
        return readyNow;
    }

    // ---- MavenHub ("The Maven's Crucible") ---------------------------------------------------------------------------

    static async Task EnterMavenHub(Player player)
    {
        var state = CrucibleStates.GetOrCreateValue(player.Instance);
        var run = global::Game.MapRunOf(player);
        if (state.Fight is null)
        {
            if (PlannedFightOf(run?.ContentData) is { } planned)
            {
                state.Fight = planned.Fight;
                state.PendingBosses = [.. planned.Bosses];
                state.Planned = true;
            }
            else
                state.Fight = InvitationFor(player, run?.ItemRow ?? 0);
            state.AreaLevel = (byte)Math.Clamp(state.Fight?.AreaLevel ?? 73, 68, 85);
            state.Center = FindCrucibleCenter(player);
        }

        if (state.DeviceId == 0)
            state.DeviceId = player.TakeObjectId();
        if (!player.Area.Objects.Has(state.DeviceId))
        {
            int smVal = state.Completed ? (state.RewardClaimed ? 3 : 2) : state.Started ? 1 : 0;
            var device = new QuestObject(state.Center.X, state.Center.Y, CrucibleDeviceComponents)
            {
                StateMachine = new StateMachineData([smVal], 0, ["current_state"]),
                InteractionFlags = smVal is 0 or 2 ? (byte)1 : (byte)0,
                Scale = 1.75f,
            };
            await global::Game.SendWorldCreate(player, state.DeviceId,
                InstanceEntities.CreateObject(state.DeviceId, InstanceEntities.ObjectTypeHash(CrucibleDeviceType), device.Blob()),
                $"0x02bb MavenBossRushObject 0x{state.DeviceId:x} at ({state.Center.X}, {state.Center.Y}) state={smVal}");
            await global::Game.SendWorldRecord(player, state.DeviceId, InstanceProtocol.EnterWakeZone(state.DeviceId), null);
        }

        bool hasObserver;
        lock (player.Npcs)
            hasObserver = player.Npcs.Values.Any(n => string.Equals(n.Npc.Id, MavenObserverNpcId, StringComparison.Ordinal));
        if (!hasObserver && global::Game.Npcs.Find(MavenObserverNpcId) is { Supported: true } observer)
        {
            state.SpectatorSpawned = true;
            var at = player.Layout.Near((state.Center.X, state.Center.Y - 12));
            await global::Game.SpawnNpc(player, observer, at.X, at.Y, 0f);
        }

        if (!state.Started && (run is null || string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)))
            await PrepareCrucibleBosses(player, state);
        await FlushQuestFlags(player, "MavenHub entry");
        if (!state.Started)
            await PlayMavenDialog(player, "MavenIntroMultiBossArena");
    }

    internal static async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != MavenHubAreaId) return false;
        if (!CrucibleStates.TryGetValue(player.Instance, out var state) || state.DeviceId != use.TargetId)
            return false;
        if (state.Completed && state.RewardClaimed) return true;
        if (!state.Completed && state.Started) return true;

        var run = global::Game.MapRunOf(player);
        if (run is not null && !string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
        {
            await PlayerOf(player).Tell(state.Completed
                ? "Only the map owner can claim the Maven's Crucible rewards."
                : "Only the map owner can activate the Maven's Crucible.");
            return true;
        }

        if (!global::Game.TryBeginObjectWalk(player, requestedAt, state.Center.X, state.Center.Y, CrucibleDeviceReach, out var walk))
            return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await global::Game.AreaDelay(player, arrive - now);
        if (!global::Game.PlayerActionCurrent(player, action)) return true;

        if (state.Completed)
        {
            if (!state.RewardClaimed)
                await ClaimCrucibleReward(player, state);
            return true;
        }

        if (state.Started) return true;
        await StartCrucibleFight(player, state);
        return true;
    }

    // Estimated (no client value; the user's number, 2026-12-26, and 2021 forum threads 3047862/3041952: "2 at the
    // start, then more in intervals of a few seconds, kills or not"): the first group is 2 bosses in a fight of 3 or 4
    // and 3 in a fight of 5 or more, then one more every 7 seconds; with no boss alive the next comes at once.
    const double CrucibleReleaseSeconds = 7.0;
    // maven_fight_layout_override: the client shows "releases all Bosses at once" from 10 up (the mods roll 19, 26-28).
    const int MavenFightLayoutReleaseAll = 10;

    internal static async Task StartCrucibleFight(Player player, CrucibleState state)
    {
        await PrepareCrucibleBosses(player, state);
        // One start however many players click at once: the check and the mark go together under the state's gate.
        int count;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Started || state.StagedBosses.Count == 0 || player.Closed || player.LeavingArea) return;
            count = state.StagedBosses.Count;
            state.Started = true;
        }
        finally { state.Gate.Release(); }
        var activeSm = new StateMachineData([1], 0, ["current_state"]);
        var peers = InstancePeers(player);
        if (state.DeviceId != 0)
        {
            var update = InstanceEntities.StateMachineUpdate(state.DeviceId, CrucibleStateMachineComponentIndex, activeSm);
            string log = $"0x02bc MavenBossRushObject 0x{state.DeviceId:x} current_state=1 (started)";
            await global::Game.SendToAreaMembers(peers, peer => global::Game.SendWorldRecord(peer, state.DeviceId, update, log));
        }
        foreach (var peer in peers)
        {
            try { await FlushQuestFlags(peer, "Maven Crucible started"); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }

        // All at once: the Atlas keystone (maven_release_all_bosses_at_once) or an invitation mod "Maven releases all
        // Bosses at once" (MapMonsterAllBossesAtOnceMaven/...Void/...Feared/...Hidden: maven_fight_layout_override).
        var mods = global::Game.MapModsOf(player);
        bool releaseAll = mods?.Get(Stat.MavenReleaseAllBossesAtOnce) > 0
            || mods?.Get(Stat.MavenFightLayoutOverride) >= MavenFightLayoutReleaseAll;
        int initial = releaseAll ? count : count >= 5 ? 3 : 2;
        state.NextReleaseAt = global::Game.AreaTime(player) + CrucibleReleaseSeconds;
        await ReleaseNextCrucibleBosses(player, state, initial, announceDialog: !releaseAll);
        if (releaseAll) await PlayMavenDialog(player, "MavenKeystoneSummonBosses");
    }

    /// <summary>The bosses of the list the server can build. A boss it cannot is left out of the fight with a log line:
    /// the fight goes on with the rest and is won when they die; with none left it does not start.</summary>
    static List<string> BuildableBosses(MapBossFights.Invitation? fight, List<string> bosses)
    {
        var buildable = new List<string>(bosses.Count);
        foreach (string id in bosses)
        {
            if (global::Game.Monsters.Find(id) is { Supported: true } variety && variety.Id == id) buildable.Add(id);
            else Console.WriteLine($"[maven] {fight?.Id ?? "Atlas"}: boss {id} left out, the server cannot build it");
        }
        if (bosses.Count > 0 && buildable.Count == 0)
            Console.WriteLine($"[maven] {fight?.Id ?? "Atlas"}: no boss can be built; the fight will not start");
        return buildable;
    }

    static async Task PrepareCrucibleBosses(Player player, CrucibleState state)
    {
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        await state.Gate.WaitAsync();
        try
        {
            if (!Current() || state.Started) return;
            if (!state.Planned)
            {
                state.PendingBosses = BuildableBosses(state.Fight, ResolveCrucibleBosses(player, state.Fight));
                state.Planned = true;
            }
            int total = state.PendingBosses.Count;
            for (int index = 0; index < total && Current(); index++)
            {
                if (state.StagedBosses.ContainsKey(index)) continue;
                string varietyId = state.PendingBosses[index];
                if (global::Game.Monsters.Find(varietyId) is not { Supported: true } variety || variety.Id != varietyId)
                    continue;
                double angle = Math.Tau * index / total;
                var pos = player.Layout.Near((state.Center.X + (int)Math.Round(Math.Cos(angle) * 14),
                    state.Center.Y + (int)Math.Round(Math.Sin(angle) * 14)));
                int slot = index;
                // Already risen: a buried boss is outside the area's monsters, where neither the stasis nor its release
                // reaches it.
                await global::Game.SpawnMonster(player, variety, state.AreaLevel, MonsterRarity.Unique, pos.X, pos.Y,
                    currentAction: null, log: true, alone: false, unrisen: false, ownedCurrent: Current,
                    noBodyUntilReleased: true,
                    owned: (id, boss) =>
                    {
                        state.StagedBosses.Add(slot, (id, boss.EntranceGrace));
                        boss.EntranceGrace = true;
                        boss.ScriptHeld = true;
                        boss.BusyUntil = double.PositiveInfinity;
                        player.Area.Buffs.Set(id, new(AtlasBosses.MavenStasisBuffRow, id));
                    });
            }
        }
        finally { state.Gate.Release(); }
    }

    static async Task<int> ReleaseNextCrucibleBosses(Player player, CrucibleState state, int maxToSpawn, bool announceDialog,
        double? requireDueAt = null)
    {
        if (maxToSpawn <= 0 || state.Completed) return 0;
        int spawnedCount = 0;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Completed) return 0;
            if (requireDueAt is double dueAt && dueAt < state.NextReleaseAt) return 0;
            while (spawnedCount < maxToSpawn && state.NextBossIndex < state.PendingBosses.Count)
            {
                int index = state.NextBossIndex++;
                if (!state.StagedBosses.Remove(index, out var staged)
                    || !player.Area.Monsters.TryGetValue(staged.Id, out var boss) || boss.Dead) continue;
                double now = global::Game.AreaTime(player);
                boss.EntranceGrace = staged.Grace;
                boss.NonBlocking = false;
                boss.ScriptHeld = false;
                boss.BusyUntil = now;
                player.Area.Buffs.Clear(staged.Id, AtlasBosses.MavenStasisBuffRow, staged.Id);
                state.BossIds.Add(staged.Id);
                spawnedCount++;
                await CampaignBossHelpers.SpawnTimedEffect(player, state.ReleaseEffects, boss.Walk.Position(now),
                    CrucibleReleaseArt, now + 1.5);
            }
            if (spawnedCount > 0 || state.NextBossIndex < state.PendingBosses.Count)
                state.NextReleaseAt = global::Game.AreaTime(player) + CrucibleReleaseSeconds;
        }
        finally
        {
            state.Gate.Release();
        }
        if (spawnedCount > 0 && announceDialog)
            await PlayMavenDialog(player, "MavenReleaseBossIntoArena");
        return spawnedCount;
    }

    /// <summary>The invitation a <c>MavenHub</c> run stands: the map item's own, else the Atlas fight whose turn it is
    /// by the quest flags, ready or not.</summary>
    static MapBossFights.Invitation? InvitationFor(Player player, int itemRow) =>
        (itemRow > 0 ? MapBossFights.Current.InvitationOf(itemRow) : null)
        ?? ActiveAtlasFight(player.Character.LeagueQuestFlags);

    /// <summary>Resolves the boss MonsterVarieties to spawn inside <c>MavenHub</c>: the bosses of the player's
    /// witnessed Atlas maps for <c>Atlas1..5</c> (only those witnessed, even if fewer than required), or the fight's
    /// <c>WitnessAreas</c> bosses for <c>Void1..6</c>.</summary>
    public static List<string> ResolveCrucibleBosses(Player player, MapBossFights.Invitation? fight)
    {
        var bosses = new List<string>();
        if (fight is { IsVoid: true })
        {
            foreach (string boss in MapBossFights.Current.CrucibleWitnesses(fight.ItemRow))
                bosses.Add(fight.Id == "Void5" && boss == VenariusBoss ? FearedVenariusCopy : ArenaCopyOf(boss));
            return bosses;
        }

        int usedMaps = 0;
        var data = WorldOf(PlayerOf(player)).AccountData;
        int need = Math.Max(1, fight?.Count ?? 3);
        foreach (ushort areaHash in WitnessOrder(data))
        {
            if (usedMaps >= need) break;
            if (AtlasProgress.FindByAreaHash16(areaHash) is not { IsWitnessable: true }) continue;
            if (!_worldAreasByHash.TryGetValue(areaHash, out var areaInfo) || areaInfo.FinalBosses.Count == 0) continue;
            usedMaps++;
            // Estimated (client text ClientStrings 5665: the Maven replicates the witnessed boss encounter in her
            // realm): every boss of the map's own fight, itself where it has no arena copy (Liantra beside Bazur in the
            // Tower).
            foreach (string boss in areaInfo.FinalBosses.Select(ArenaCopyOf))
                if (!bosses.Contains(boss, StringComparer.Ordinal))
                    bosses.Add(boss);
        }
        if (usedMaps < need)
            Console.WriteLine($"[maven] {fight?.Id ?? "Atlas"}: {usedMaps} witnessed map(s) for {need} needed; "
                + "the arena holds only those");
        return bosses;
    }

    static async Task CheckCrucibleCompletion(Player player, MonsterInfo monster)
    {
        if (!CrucibleStates.TryGetValue(player.Instance, out var state) || !state.Started || state.Completed)
            return;
        int livingBosses;
        bool pending;
        // BossIds and NextBossIndex change under the gate (ReleaseNextCrucibleBosses); read and change them there too,
        // and release the gate before releasing more bosses or completing the fight, which take it again.
        await state.Gate.WaitAsync();
        try
        {
            if (state.Completed || monster.ObjectId == 0 || !state.BossIds.Remove(monster.ObjectId)) return;
            livingBosses = state.BossIds.Count(id =>
                player.Area.Monsters.TryGetValue(id, out var boss) && global::Game.MonsterLiving(boss));
            pending = state.NextBossIndex < state.PendingBosses.Count;
        }
        finally { state.Gate.Release(); }
        if (pending)
        {
            int released = 0;
            if (livingBosses == 0)
                released = await ReleaseNextCrucibleBosses(player, state, 1, announceDialog: true);
            if (released > 0 || livingBosses > 0) return;
            await state.Gate.WaitAsync();
            try
            {
                if (state.Completed || state.NextBossIndex < state.PendingBosses.Count) return;
                livingBosses = state.BossIds.Count(id =>
                    player.Area.Monsters.TryGetValue(id, out var boss) && global::Game.MonsterLiving(boss));
            }
            finally { state.Gate.Release(); }
        }
        if (livingBosses > 0) return;
        await CompleteCrucibleFight(player, state, (monster.X, monster.Y));
    }

    // The fight an invitation's portals open, fixed when Kirac opens them: the arena stands these bosses however the
    // witnesses change afterwards. Kept in the map run (MapDevice.Run.ContentData), which outlives a reload of this
    // module; an invitation whose 6 portals are used is lost with its witnesses.
    const string PlannedFightKey = "maven.fight", PlannedBossesKey = "maven.bosses";

    /// <summary>The fight and bosses <see cref="PlanInvitation"/> fixed for a run, or null for a run it did not
    /// plan.</summary>
    static (MapBossFights.Invitation? Fight, List<string> Bosses)? PlannedFightOf(
        IReadOnlyDictionary<string, string>? data)
    {
        if (data is null || !data.TryGetValue(PlannedBossesKey, out string? bosses)) return null;
        var fight = data.GetValueOrDefault(PlannedFightKey) is { Length: > 0 } id
            ? MapBossFights.Current?.InvitationById(id) : null;
        return (fight, [.. bosses.Split(',', StringSplitOptions.RemoveEmptyEntries)]);
    }

    /// <summary>MapOpening: an invitation opens only while it is ready and its step is the current one, so a copy
    /// lifted out of the receptacle cannot open a second arena after the first used the witnesses up, nor an Atlas
    /// step already won; and only with a boss the server can build, so an arena that would not start keeps the
    /// invitation in the device. An opening let through carries its fight and bosses into the run.</summary>
    internal static void PlanInvitation(MapOpening request)
    {
        if (request.Opening is not { } opening || opening.Area.Id != MavenHubAreaId) return;
        var player = request.Player;
        var fight = InvitationFor(player, opening.ItemRow);
        var flags = player.Character.LeagueQuestFlags;
        if (!(fight is null ? flags.Contains(LqfAtlasReady) : InvitationOpenable(fight, flags)))
        {
            Console.WriteLine($"[maven] {player.Connection.Remote} opening {fight?.Id ?? "Atlas"}: "
                + "refused, the invitation is not ready");
            request.Opening = null;
            // Server text: the client's MapDeviceWarningNotEnoughCollectedMapsForMaven only covers too few witnesses.
            request.Reason = "This Maven invitation is not ready.";
            return;
        }
        var bosses = BuildableBosses(fight, ResolveCrucibleBosses(player, fight));
        if (bosses.Count == 0)
        {
            request.Opening = null;
            // Server text: no client string covers an arena the server cannot fill.
            request.Reason = "The Maven cannot stand any boss of this invitation yet.";
            return;
        }
        var data = opening.ContentData is null ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(opening.ContentData, StringComparer.Ordinal);
        data[PlannedFightKey] = fight?.Id ?? "";
        data[PlannedBossesKey] = string.Join(',', bosses);
        request.Opening = opening with { ContentData = data };
    }

    /// <summary>What Kirac's options ask (NPCTalk 2313-2323): the invitation's ready mark and the step before it. The
    /// five Atlas steps share one ready mark, and each hides once won, so an Atlas invitation must also be the current
    /// step (<see cref="ActiveAtlasFight"/>).</summary>
    static bool InvitationOpenable(MapBossFights.Invitation fight, IReadOnlySet<int> flags) =>
        (fight.ReadyLeagueFlag <= 0 || flags.Contains(fight.ReadyLeagueFlag))
        && (fight.PrereqLeagueFlag <= 0 || flags.Contains(fight.PrereqLeagueFlag))
        && (fight.IsVoid || ActiveAtlasFight(flags) == fight);

    /// <summary>Opening an invitation uses up its witnesses and its ready mark at once, in every invitation (The
    /// Feared's witnesses are its five fights; an Atlas invitation's are all the Atlas maps witnessed).</summary>
    internal static async Task ConsumeInvitationWitnesses(Player player, MapDevice.OpenMap map)
    {
        if (map.Area.Id != MavenHubAreaId || PlannedFightOf(map.ContentData) is not { } plan) return;
        var (fight, bosses) = plan;
        Console.WriteLine($"[maven] {player.Connection.Remote} opened {fight?.Id ?? "Atlas"}: "
            + $"arena bosses {string.Join(", ", bosses)}");
        var data = WorldOf(PlayerOf(player)).AccountData;
        if (fight is { IsVoid: true })
            RemoveWitnessedAreas(data, fight.WitnessAreaHashes);
        else
            RemoveWitnessedAreas(data,
                [.. WitnessedAreas(data).Where(h => AtlasProgress.FindByAreaHash16(h) is { IsWitnessable: true })]);
        int ready = fight?.ReadyLeagueFlag ?? LqfAtlasReady;
        if (ready > 0 && player.Character.LeagueQuestFlags.Contains(ready))
            await SetLeagueQuestFlags(player, [ready], on: false);
        await AtlasFeature.Refresh(player);
    }

    static async Task ApplyCrucibleBaseCompletion(Player peer)
    {
        // The witnesses and the ready mark went when the portals opened (ConsumeInvitationWitnesses).
        var lqfs = peer.Character.LeagueQuestFlags;
        // Advance base progression LQFs immediately; first-clear passive reward waits until beacon interaction (state 2 -> 3).
        var toSet = new List<int>();
        if (!lqfs.Contains(LqfCompletedAnyMavenFight)) toSet.Add(LqfCompletedAnyMavenFight);
        if (!lqfs.Contains(LqfMavenBossUnlocked)) toSet.Add(LqfMavenBossUnlocked);
        if (!lqfs.Contains(LqfVoidQuestUnlocked)) toSet.Add(LqfVoidQuestUnlocked);
        if (toSet.Count > 0)
            await SetLeagueQuestFlags(peer, toSet);
    }

    // The achievements' own text (Achievements rows 1735 and 1633): "while they have at least 5 Explicit Modifiers",
    // "while they have at least 70% item Quantity".
    const int InvitationAchievementExplicitMods = 5, InvitationAchievementQuantityPct = 70;

    /// <summary>The opened invitation's explicit mod count and item quantity, as its tooltip shows them: the run's
    /// <see cref="MapMods.ExplicitMods"/> are the invitation's own rolled explicits (MapDeviceRecipes "MavenFight"
    /// adds no mods of its own), unscaled. A fight opened without an invitation has neither.</summary>
    static (int ExplicitMods, int Quantity) InvitationRolls(MapMods mods)
    {
        int quantity = 0;
        foreach (var mod in mods.ExplicitMods)
            quantity += mod.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct)
                + mod.GetValueOrDefault(Stat.MapImplicitItemDropQuantityPlusPct)
                + mod.GetValueOrDefault(Stat.MapUnscaledItemDropQuantityPlusPct);
        return (mods.ExplicitMods.Count, quantity);
    }

    internal static async Task CompleteCrucibleFight(Player player, CrucibleState state, (int X, int Y) dropAt)
    {
        // Two last bosses dying at once both reach here: only one completes the fight.
        await state.Gate.WaitAsync();
        try
        {
            if (state.Completed) return;
            state.Completed = true;
        }
        finally { state.Gate.Release(); }
        var fight = state.Fight;
        var run = global::Game.MapRunOf(player);
        string? owner = run?.Owner;
        var (explicitMods, quantity) = InvitationRolls(run?.Mods ?? MapMods.None);
        bool ownerPresent = false;
        bool anyFirstClear = false;
        var peers = InstancePeers(player);

        foreach (var peer in peers)
        {
            try
            {
                string peerName = CharacterName(peer);
                if (!string.IsNullOrEmpty(owner) && string.Equals(owner, peerName, StringComparison.OrdinalIgnoreCase))
                    ownerPresent = true;
                var lqfs = peer.Character.LeagueQuestFlags;
                bool firstClear = fight is { CompleteLeagueFlag: > 0 } && !lqfs.Contains(fight.CompleteLeagueFlag);
                anyFirstClear |= firstClear;

                await ApplyCrucibleBaseCompletion(peer);
                if (!string.IsNullOrEmpty(peerName)) state.CompletedPeers.Add(peerName);
                if (fight is not null && _invitationAchievements.TryGetValue(fight.Id, out var achievements))
                {
                    if (quantity >= InvitationAchievementQuantityPct)
                        foreach (string id in achievements.Won) await global::Game.AwardAchievementItem(peer, id);
                    if (explicitMods >= InvitationAchievementExplicitMods)
                        foreach (string id in achievements.Counted)
                            await global::Game.AdvanceAchievementCounter(peer, id);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
        if (fight is { CompleteLeagueFlag: > 0 } && !string.IsNullOrEmpty(owner) && !ownerPresent)
            anyFirstClear = true;

        state.RewardClaimed = !anyFirstClear;
        int nextSm = anyFirstClear ? 2 : 3;
        var doneSm = new StateMachineData([nextSm], 0, ["current_state"]);

        if (state.DeviceId != 0)
        {
            var update = InstanceEntities.StateMachineUpdate(state.DeviceId, CrucibleStateMachineComponentIndex, doneSm);
            string log = $"0x02bc MavenBossRushObject 0x{state.DeviceId:x} current_state={nextSm} ({(anyFirstClear ? "claimable" : "complete")})";
            await global::Game.SendToAreaMembers(peers, peer => global::Game.SendWorldRecord(peer, state.DeviceId, update, log));
        }

        foreach (var peer in peers)
        {
            try
            {
                await FlushQuestFlags(peer, "Maven Crucible complete");
                await AtlasFeature.SyncTreeFlags(peer);
                await AtlasFeature.Refresh(peer);
                // Estimated from the lines' words (MavenDialog names no trigger): "We've won! The Atlas is ours." only
                // ends The Atlas (Atlas5); every other arena ends on her outro, then her prompt to bring more
                // ("Go get more." .. "Now go retrieve more challengers for the next round!").
                if (fight?.Id == "Atlas5") await PlayMavenDialog(peer, "MavenAllBossesDead");
                else
                {
                    await PlayMavenDialog(peer, "MavenOutroMultiBossArena");
                    await PlayMavenDialog(peer, "MavenPostfightPrompt");
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }

        await DropCrescentSplinters(player, fight, dropAt);
        if (fight?.Id == "Void3" && GameEvents.AllowsLoot(player)
            && global::Game.RollCortexReward(player, state.AreaLevel, AreaRng(player)) is { } cortex)
        {
            var at = player.Layout.Near(dropAt);
            var ground = new WorldItemObject(at.X, at.Y, cortex.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            await global::Game.SendGroundItem(player, id, ground, "The Forgotten drops Cortex", justDropped: true);
        }
    }

    internal static async Task ClaimCrucibleReward(Player player, CrucibleState state)
    {
        if (!state.Completed || state.RewardClaimed) return;
        state.RewardClaimed = true;
        var fight = state.Fight;
        var claimedSm = new StateMachineData([3], 0, ["current_state"]);
        var peers = InstancePeers(player);

        if (state.DeviceId != 0)
        {
            var update = InstanceEntities.StateMachineUpdate(state.DeviceId, CrucibleStateMachineComponentIndex, claimedSm);
            string log = $"0x02bc MavenBossRushObject 0x{state.DeviceId:x} current_state=3 (reward claimed)";
            await global::Game.SendToAreaMembers(peers, peer => global::Game.SendWorldRecord(peer, state.DeviceId, update, log));
        }

        foreach (var peer in peers)
        {
            try
            {
                string peerName = CharacterName(peer);
                if (string.IsNullOrEmpty(peerName) || state.CompletedPeers.Add(peerName))
                    await ApplyCrucibleBaseCompletion(peer);

                var lqfs = peer.Character.LeagueQuestFlags;
                bool firstClear = fight is { CompleteLeagueFlag: > 0 } && !lqfs.Contains(fight.CompleteLeagueFlag);
                if (firstClear)
                {
                    await SetLeagueQuestFlags(peer, [fight!.CompleteLeagueFlag]);
                    ushort nextRespec = (ushort)Math.Min(ushort.MaxValue, global::Game.AtlasRespecPoints(peer) + 2);
                    global::Game.SetAtlasRespecPoints(peer, nextRespec);
                    await AtlasModule.SyncAtlasPassivePoints(peer, $"Maven Crucible {fight.Id} claimed");
                }
                await FlushQuestFlags(peer, "Maven Crucible reward claimed");
                await AtlasFeature.SyncTreeFlags(peer);
                await AtlasFeature.Refresh(peer);
                if (firstClear)
                    await PlayMavenDialog(peer, "MavenPassivesWon");
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    static readonly LootConstant CrescentVoid5 = new("maven.crescent_splinters.void5", 6),
        CrescentVoid = new("maven.crescent_splinters.void_other", 3),
        CrescentAtlas5 = new("maven.crescent_splinters.atlas5", 3),
        CrescentOther = new("maven.crescent_splinters.other", 2);

    static async Task DropCrescentSplinters(Player player, MapBossFights.Invitation? fight, (int X, int Y) at)
    {
        if (!GameEvents.AllowsLoot(player)) return;
        if (ItemsFor(player).Find(CrescentSplinterId) is not { Supported: true } type) return;
        var rng = AreaRng(player);
        int baseCount = fight?.Id switch
        {
            "Void5" => (int)CrescentVoid5.Value + rng.Next(2),
            "Void1" or "Void2" or "Void3" or "Void4" or "Void6" => (int)CrescentVoid.Value + rng.Next(2),
            "Atlas5" => (ushort)CrescentAtlas5.Value,
            _ => (ushort)CrescentOther.Value,
        };
        double iiq = global::Game.MapModsOf(player)?.QuantityFactor ?? 1.0;
        double scaled = baseCount * Math.Max(0.5, iiq) * LeagueFor(player).Rules.ItemDropMultiplier;
        int whole = (int)Math.Floor(scaled) + (rng.NextDouble() < scaled - Math.Floor(scaled) ? 1 : 0);
        int maxStack = Math.Max(1, (int)type.MaxStack);
        var pos = player.Layout.Near(at);
        var groundItems = new List<(uint Id, WorldItemObject Ground)>();
        for (int left = Math.Max(1, whole); left > 0; left -= maxStack)
        {
            var item = ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(left, maxStack) };
            var ground = new WorldItemObject(pos.X, pos.Y, item);
            groundItems.Add((player.Instance.Ground.Add(ground, player), ground));
        }
        foreach (var (id, ground) in groundItems)
            await global::Game.SendGroundItem(player, id, ground,
                $"Maven Crucible drops {ground.Item.StackSize}× Crescent Splinter", justDropped: true);
    }

    // ---- MavenBoss ("The Maven's Game", Ruleset 112) -----------------------------------------------------------------

    static ushort? fightEnvironment;
    static readonly RuleTable<InstanceState, RingMotion> Rings = new();

    // Count stepped frames. The world's stopwatch can advance while nobody is in the instance.
    sealed class RingMotion(long frame)
    {
        const double Rate = Math.PI / 16;
        const double Ramp = 5;
        long since = frame;
        double angle, speed;
        bool spinning;
        double Elapsed(long current) => Math.Max(0, current - since) * (FrameMs / 1000d);

        public bool Turn(long current, bool on)
        {
            if (spinning == on) return false;
            (angle, speed) = At(Elapsed(current));
            since = current;
            spinning = on;
            return true;
        }

        (double Angle, double Speed) At(double seconds)
        {
            double end = spinning ? Rate : 0;
            double t = Math.Min(seconds, Ramp);
            double v = speed + (end - speed) * t / Ramp;
            return ((angle + (speed + v) * t / 2 + (seconds - t) * end) % Math.Tau, v);
        }

        public byte[] Snapshot(long current)
        {
            double elapsed = Elapsed(current);
            double end = spinning ? Rate : 0;
            if (speed == end)
                return MavenBossRingStatePacket((byte)(spinning ? 1 : 0), (float)angle, (float)speed, 0, (float)elapsed);
            if (elapsed >= Ramp)
                return MavenBossRingStatePacket((byte)(spinning ? 1 : 0), (float)At(Ramp).Angle, (float)end, 0, (float)(elapsed - Ramp));

            // A join in a five-second transition: solve the constant angular speed whose line hits both the
            // exact unwrapped current angle at t=elapsed and final angle at t=Ramp (client switches at t=5, 141731710).
            var (_, velocity) = At(elapsed);
            double currentAngle = angle + (speed + velocity) * elapsed / 2;
            double finalAngle = angle + (speed + end) * Ramp / 2;
            double w = (finalAngle - currentAngle) / (Ramp - elapsed);
            double theta0 = (currentAngle - w * elapsed) % Math.Tau;
            return MavenBossRingStatePacket((byte)(spinning ? 2 : 3), (float)theta0, (float)w, 0, (float)elapsed);
        }
    }

    static RingMotion Motion(Player player) => Rings.GetValue(player.Instance, _ => new(player.Area.Frame));

    static async Task EnterMavenBoss(Player player)
    {
        if (!ClientHasQuestFlag(player, "SeenMavenBoss"))
            await SetQuestFlags(player, ["SeenMavenBoss"]);
        await Send(player, Motion(player).Snapshot(player.Area.Frame), "0x02c9 MavenBossFightRules ring motion");
        if (fightEnvironment is ushort row)
        {
            AreaEnvironments.EnsureState(player, MavenBossAreaId, (row, 2f));
            await AreaEnvironments.Sync(player, "0x00df MavenBossFight");
        }
    }

    /// <summary>Handles kills inside <c>MavenHub</c>, <c>MavenBoss</c>, off-Atlas <c>Void1..6</c> boss areas and maps
    /// with a Conqueror's citadel.</summary>
    internal static async Task OnMonsterKilled(Player player, MonsterInfo monster)
    {
        if (player.Layout.Id == MavenHubAreaId)
        {
            await CheckCrucibleCompletion(player, monster);
            return;
        }

        if (player.Layout.Id == MavenBossAreaId)
        {
            if (monster.VarietyId == MavenBossVariety && Motion(player).Turn(player.Area.Frame, true))
            {
                foreach (var peer in InstancePeers(player))
                {
                    await Send(peer, RulesetEventPacket(0, "maven_boss_start_rings"),
                        "0x001e MavenBossFightRules maven_boss_start_rings");
                    await Send(peer, MavenBossStartRingsPacket(),
                        "0x02c9 MavenBossFightRules (112) sub-id 2 start rings");
                }
            }
            else if (monster.VarietyId == MavenBrainBossVariety)
            {
                Motion(player).Turn(player.Area.Frame, false);
                foreach (var peer in InstancePeers(player))
                {
                    await Send(peer, RulesetEventPacket(0, "maven_boss_stop_rings"),
                        "0x001e MavenBossFightRules maven_boss_stop_rings");
                    await Send(peer, MavenBossStopRingsPacket(),
                        "0x02c9 MavenBossFightRules (112) sub-id 1 stop rings");
                    if (!peer.Character.LeagueQuestFlags.Contains(LqfMavenVoidstoneUnlocked))
                        await SetLeagueQuestFlags(peer, [LqfMavenVoidstoneUnlocked]);
                }
            }
            return;
        }

        // Off-Atlas Void1..6 witnessable areas (e.g. Shaper, Elder, Uber Atziri, Chayula, Guardians) have no AtlasNode
        // handled by AtlasModule.CompleteMapOnBossKill — record their Maven witness here when their final boss dies.
        // A citadel's Conqueror dies after his map is complete, so he is recorded here too.
        if (WatchesConqueror(player, monster.VarietyId)
            || IsVoidWitnessArea(player.Layout.Hash) && AtlasProgress.OfArea(player.Layout.Id) is null
                && IsAreaFinalBossKill(player, monster))
        {
            foreach (var peer in InstancePeers(player))
            {
                if (await OnMapBossKilled(player, peer, monster, null))
                    await AtlasFeature.Refresh(peer);
            }
        }
    }

    /// <summary>Every player in the Crucible is dead while bosses are still up.</summary>
    const double WipeAnnounceWindowSeconds = 5.0;

    internal static async Task OnPlayerDied(Player player)
    {
        if (player.Layout.Id != MavenHubAreaId || player.Instance is null
            || !CrucibleStates.TryGetValue(player.Instance, out var state) || !state.Started || state.Completed)
            return;
        var peers = InstancePeers(player);
        if (peers.Any(p => p.PlayerLife > 0)) return;
        double now = AreaTime(player);
        lock (state)
        {
            // One wipe, one line: nobody revives and dies again within this window.
            if (now - state.WipeAnnouncedAt < WipeAnnounceWindowSeconds) return;
            state.WipeAnnouncedAt = now;
        }
        // One peer's lost connection must not keep the line from the others: the window above blocks a retry.
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea) continue;
            try { await PlayMavenDialog(peer, "MavenAllPlayersDead"); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    // 0x1407af500 tests the Writ (0x99d41959) against Player +0x1d0 bit 0x432 before Activate.
    // MavenBossQuest drives the quest tracker separately. The area's EndGameAvailable still comes from Kitava.
    internal static Task SyncWritAccess(Player player)
    {
        var flags = player.Character.LeagueQuestFlags;
        bool quest = flags.Contains(LqfMavenWritUnlocked);
        bool unlocked = flags.Contains(LqfMavenBossUnlocked);
        if (quest && unlocked) return Task.CompletedTask;

        bool startQuest = !quest && (player.Layout.Id == MavenBossAreaId
            || ItemsFor(player).Find(MavenWritId) is { } writ && ItemsOf(player).AnyOwnedItem(i => i.TypeHash == writ.Hash));
        if (startQuest)
            return SetLeagueQuestFlags(player, unlocked ? [LqfMavenWritUnlocked] : [LqfMavenBossUnlocked, LqfMavenWritUnlocked]);

        // Older accounts may have already used the Writ or claimed an invitation reward.
        if (!unlocked && (quest || flags.Contains(LqfCompletedAnyMavenFight)
            || flags.Contains(LqfMavenVoidstoneUnlocked) || AtlasFeature.HasCompletedInvitation(flags)))
            return SetLeagueQuestFlags(player, [LqfMavenBossUnlocked]);
        return Task.CompletedTask;
    }

    internal static Task OnMessagesHandled(Player player, IReadOnlyList<ushort> opcodes) =>
        opcodes.Any(id => id == InstanceMapDevice.MoveId || QuestItems.MovesItems(id))
            ? SyncWritAccess(player) : Task.CompletedTask;

    static bool IsAreaFinalBossKill(Player player, MonsterInfo monster)
    {
        if (!_worldAreasByHash.TryGetValue(player.Layout.Hash, out var info) || info.FinalBosses.Count == 0)
            return false;
        if (!info.FinalBosses.Contains(monster.VarietyId, StringComparer.Ordinal))
            return false;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (m.Dead || m.Life <= 0) continue;
            if (monster.ObjectId != 0 && m.ObjectId == monster.ObjectId) continue;
            if (m.Variety is { Id.Length: > 0 } v && info.FinalBosses.Contains(v.Id, StringComparer.Ordinal))
                return false;
        }
        return true;
    }

    static (int X, int Y) FindCrucibleCenter(Player player)
    {
        if (player.Layout.Level?.RoomObjects is { Count: > 0 } rooms)
        {
            var found = rooms.FirstOrDefault(o =>
                o.Type.Contains("MavenBossRush", StringComparison.OrdinalIgnoreCase)
                || o.Type.Contains("CentrePiece", StringComparison.OrdinalIgnoreCase));
            if (found is not null) return (found.X, found.Y);
        }
        return player.Layout.Near((player.Layout.SpawnX + 12, player.Layout.SpawnY));
    }

    static Task FlushQuestFlags(Player player, string reason) =>
        player.Connection.PlayerSent
            ? global::Game.SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerQuestFlagsUpdate(player.Id, global::Game.PlayerQuestFlags(player)),
                $"0x02bc {reason}")
            : Task.CompletedTask;

    static IEnumerable<Player> InstancePeers(Player player)
    {
        var peers = InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance)
            && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed).ToList();
        return peers.Contains(player) ? peers : [player, .. peers];
    }
}
