using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Expedition;

/// <summary>
/// The numbers of the Expedition encounter. Every value says where it comes from: [data] a client table, [capture]
/// measured on two official Expedition map captures (levels 73 and 69, both Faction2), [estimate] a value neither
/// gives.
/// </summary>
public static class ExpeditionTables
{
    /// <summary>The four factions of ExpeditionFactions, in row order [data]: Druids of the Broken Circle, Black Scythe
    /// Mercenaries, Order of the Chalice, Knights of the Sun.</summary>
    public static readonly string[] FactionIds = ["Faction1", "Faction2", "Faction3", "Faction4"];

    public enum MarkerKind { Regular, Elite, Chest, FaridunRegular, FaridunElite }
    public enum ChestTier { Low, Mid, High }

    // [capture] 99 markers in each encounter, of them 9 / 15 / 12 elite (runic) markers.
    public const int Markers = 99;
    public const int LogbookMarkers = 135;
    public const int ElitesMin = 9;
    public const int ElitesMax = 15;
    public const int LogbookElitesMin = 20;
    public const int LogbookElitesMax = 30;
    // [capture] 9 chests, 5 explosives, 6 / 7 remnants: what the level's own row says, and what is used without it.
    public const int Chests = 9;
    public const int Explosives = 5;
    public const int Remnants = 6;
    public const int LogbookChests = 35;
    public const int LogbookExplosives = 18;
    public const int LogbookRemnants = 21;

    /// <summary>One row of <c>ExpeditionBalancePerLevel</c> (<c>__col1 == 0</c> for map/campaign encounters, <c>__col1 == 1</c>
    /// for Logbook areas).</summary>
    public sealed record BalanceRow(int Chests, int Explosives, int Remnants, int Markers, int BossChance,
        int MinSubAreas, int MaxSubAreas, int ArtifactScale);

    static readonly BalanceRow DefaultMapBalance = new(Chests, Explosives, Remnants, Markers, 0, 0, 0, 18000);
    static readonly BalanceRow DefaultLogbookBalance = new(LogbookChests, LogbookExplosives, LogbookRemnants, LogbookMarkers, 2000, 0, 2, 18000);

    /// <summary>
    /// How many chest markers, explosives and remnants this level's map/campaign encounter has [data:
    /// <c>ExpeditionBalancePerLevel</c>, the level's row with <c>__col1 == 0</c>]. Levels above the table's max row
    /// (83, e.g. T17 lvl 84+) clamp to the highest available row instead of falling back to defaults.
    /// </summary>
    public static (int Chests, int Explosives, int Remnants) Balance(int level)
    {
        var row = BalanceFor(level, isLogbook: false);
        return (row.Chests, row.Explosives, row.Remnants);
    }

    /// <summary>Full <c>ExpeditionBalancePerLevel</c> row for map/campaign (<paramref name="isLogbook"/> false,
    /// <c>__col1 == 0</c>) or Logbooks (<paramref name="isLogbook"/> true, <c>__col1 == 1</c>), matching the client's
    /// exact-or-highest-below lookup (<c>FUN_141fc6790</c>) so T17/level 84+ clamps cleanly to row 83.</summary>
    public static BalanceRow BalanceFor(int level, bool isLogbook = false) =>
        LookupBalance(isLogbook ? LogbookBalanceRows : MapBalanceRows, level, isLogbook ? DefaultLogbookBalance : DefaultMapBalance);

    static BalanceRow LookupBalance(SortedDictionary<int, BalanceRow> rows, int level, BalanceRow fallback)
    {
        if (rows.Count == 0) return fallback;
        int target = Math.Max(1, level);
        if (rows.TryGetValue(target, out var exact)) return exact;
        BalanceRow? best = null;
        foreach (var (rowLevel, row) in rows)
        {
            if (rowLevel <= target) best = row;
            else break;
        }
        return best ?? rows.Values.First();
    }

    /// <summary>
    /// Area-level artifact stack multiplier derived from <c>ExpeditionBalancePerLevel.__col11</c>, normalized to T1
    /// white maps (level 68 = 18000 → 1.0×; Act 6 lvl 50 ≈ 0.68×, T6 lvl 73 ≈ 1.31×, T11 lvl 78 ≈ 1.75×, T16+ lvl 83+
    /// ≈ 2.03×). Matches PoE's 3.15.0f–3.29 level scaling of artifact stack sizes.
    /// </summary>
    public static double ArtifactLevelScale(int level) => ArtifactLevelScale(level, isLogbook: false);

    public static double ArtifactLevelScale(int level, bool isLogbook)
    {
        int value = BalanceFor(level, isLogbook).ArtifactScale;
        if (value <= 0 && isLogbook) value = BalanceFor(level, isLogbook: false).ArtifactScale;
        if (value > 0) return Math.Max(0.35, value / 18000.0);
        int clamped = Math.Clamp(level, 1, 83);
        return Math.Max(0.35, (clamped <= 68 ? 0.35 + 0.65 * clamped / 68.0 : 1.0 + 1.03 * (clamped - 68) / 15.0));
    }

    /// <summary>Map-tier hidden life/damage scaling from <c>MonsterMapDifficulty</c> for Logbook regular monsters
    /// (since Logbook <see cref="MapDevice.MapArea"/> runs with <c>TierStats = false</c>).</summary>
    public static (int LifePct, int DamagePct) MapDifficulty(int level)
    {
        var rows = MapDifficultyRows;
        if (rows.Count == 0 || level < MonsterModCatalog.MapLevel) return (0, 0);
        if (rows.TryGetValue(level, out var exact)) return exact;
        var best = (0, 0);
        foreach (var (rowLevel, diff) in rows)
        {
            if (rowLevel <= level) best = diff;
            else break;
        }
        return best;
    }

    // [capture] 27 chests, 6 of them Mid and none High; High chests remain rare (~8%) so LeagueFaction<N>High can appear.
    // The chances below are loot_constants rows (expedition.*); the literals are the fallbacks.
    static readonly LootConstant ChestMid = new("expedition.chest.mid_chance", 0.22);
    static readonly LootConstant ChestHigh = new("expedition.chest.high_chance", 0.08);
    static readonly LootConstant Magic = new("expedition.monster.magic_chance", 0.076);
    static readonly LootConstant Rare = new("expedition.monster.rare_chance", 0.01);
    static readonly LootConstant DirtLarge = new("expedition.dirt.large_chance", 0.05);
    static readonly LootConstant DirtMedium = new("expedition.dirt.medium_chance", 0.15);
    public static double ChestMidChance => ChestMid.Value;
    public static double ChestHighChance => ChestHigh.Value;
    // [capture] 15 magic and 2 rare of the 197 dug-up monsters.
    public static double MagicChance => Magic.Value;
    public static double RareChance => Rare.Value;

    // [capture] distances from the detonator, in cells (the farthest marker is 137.6 cells away).
    public const double MarkerDistMin = 27;
    public const double MarkerDistMax = 125;
    public const double ChestDistMin = 36;
    public const double ChestDistMax = 82;
    public const double RemnantDistMin = 28;
    public const double RemnantDistMax = 100;
    public const double RemnantSepMin = 29;
    public const double MarkerSepMin = 4;

    /// <summary>
    /// The marker's model. The type carries none of its own (<c>object_types</c> <c>ExpeditionMarker</c>:
    /// <c>animated_object</c> is null), so the create names it in the Animated component or the marker is not drawn.
    /// <para>
    /// [capture] the 198 marker creates carry exactly these ten paths: a monster marker <c>monstermarker{,_02,_03}.ao</c>
    /// (54 / 59 / 43), an elite marker <c>elitemarker{,_02,_03}.ao</c> (7 / 9 / 8, and only these carry Positioned's 0x20
    /// scale, (1.5, 1.0, 1.0) in all 24) and a chest marker <c>chestmarker_signpost_{01,02,03}.ao</c> (4 / 7 / 2) or
    /// <c>chestmarker2_{02,03}.ao</c> (2 / 3). [estimate] the variant is drawn uniformly: the captures give the counts,
    /// not the rule.
    /// </para>
    /// </summary>
    public static string MarkerAo(MarkerKind kind, Random rng) => kind switch
    {
        MarkerKind.Elite => MarkerAoDir + EliteMarkerAo[rng.Next(EliteMarkerAo.Length)],
        MarkerKind.Chest => MarkerAoDir + ChestMarkerAo[rng.Next(ChestMarkerAo.Length)],
        MarkerKind.FaridunRegular => MarkersCommonById.TryGetValue("FaridunMonster", out var fm) && fm.Length > 0
            ? fm : MarkerAoDir + MonsterMarkerAo[rng.Next(MonsterMarkerAo.Length)],
        MarkerKind.FaridunElite => MarkersCommonById.TryGetValue("FaridunElite", out var fe) && fe.Length > 0
            ? fe : MarkerAoDir + EliteMarkerAo[rng.Next(EliteMarkerAo.Length)],
        _ => MarkerAoDir + MonsterMarkerAo[rng.Next(MonsterMarkerAo.Length)],
    };

    const string MarkerAoDir = "Metadata/Terrain/Doodads/Leagues/Expedition/";
    static readonly string[] MonsterMarkerAo = ["monstermarker.ao", "monstermarker_02.ao", "monstermarker_03.ao"];
    static readonly string[] EliteMarkerAo = ["elitemarker.ao", "elitemarker_02.ao", "elitemarker_03.ao"];
    static readonly string[] ChestMarkerAo =
        ["chestmarker_signpost_01.ao", "chestmarker_signpost_02.ao", "chestmarker_signpost_03.ao",
         "chestmarker2_02.ao", "chestmarker2_03.ao"];

    /// <summary>An elite marker's uniform scale [capture: Positioned flag 0x20 with (1.5, 1.0, 1.0) in all 24 elite-marker
    /// creates, and in no other Expedition create].</summary>
    public const float EliteMarkerScale = 1.5f;

    /// <summary>One row of <c>ExpeditionRelics</c> (rows 0..13), with any <c>AOSet</c> resolved to concrete <c>.ao</c> files.</summary>
    public sealed record RelicVisual(int Row, string Id, string TagId, string AoFile, string[] ResolvedAos, int MinLevel, int MaxLevel);

    /// <summary>One row of <c>ExpeditionTerrainFeatures</c> (all 14 rows: 4 bosses + 10 subterranean side areas).</summary>
    public sealed record TerrainFeature(int Row, string Id, int ExtraFeatureRow, string ExtraFeatureId,
        int? Faction, int MinLevel, int MaxLevel, int MaxCount, int? AreaRow, string? AreaId,
        IReadOnlySet<int> ExpeditionAreaRows, int Weight, bool IsBoss);

    /// <summary>A typed Logbook chest definition pairing an <c>ExpeditionMarkersCommon</c> marker AO (rows 2..21) with its
    /// <c>Metadata/Chests/LeaguesExpedition/*</c> chest type.</summary>
    public sealed record TypedChestDef(string MarkerId, string MarkerAo, string ChestId, string? HardModeChestId, int Weight);

    /// <summary>Named <c>expedition_*</c> cell boxes parsed from one <c>.arm</c> room file (room-local cell coordinates).</summary>
    public sealed record ArmRegions(IReadOnlyList<(int X0, int Y0, int X1, int Y1)> Obstructed,
        IReadOnlyList<(int X0, int Y0, int X1, int Y1)> NoSpawning,
        IReadOnlyList<(int X0, int Y0, int X1, int Y1)> NoPlacement);

    /// <summary>A room's <c>expedition_*</c> region transformed into world grid cell coordinates.</summary>
    public sealed record WorldBox(int MinX, int MinY, int MaxX, int MaxY, string RoomPath, string? Feature, int RoomIndex)
    {
        public (int X, int Y) Center => ((MinX + MaxX) / 2, (MinY + MaxY) / 2);
        public bool Contains(int x, int y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;

        public bool OverlapsCircle((int X, int Y) center, double radius)
        {
            int cx = Math.Clamp(center.X, MinX, MaxX);
            int cy = Math.Clamp(center.Y, MinY, MaxY);
            double dx = center.X - cx, dy = center.Y - cy;
            return dx * dx + dy * dy < radius * radius;
        }
    }

    /// <summary>The remnant's default model [data: <c>ExpeditionRelics</c> <c>CommonRemnant</c>'s <c>AOFile</c>].</summary>
    public static string RelicAo { get; private set; } = "";

    /// <summary>The Logbook common remnant fallback model [data: <c>ExpeditionRelics</c> <c>CommonRemnantLogbook</c>].</summary>
    public static string RelicLogbookAo { get; private set; } = "";

    /// <summary>All 14 <c>ExpeditionRelics</c> rows (CommonRemnant, CommonRemnantLogbook, and 12 cultural biome remnants).</summary>
    public static IReadOnlyList<RelicVisual> RelicVisuals { get; private set; } = [];

    /// <summary>All 14 <c>ExpeditionTerrainFeatures</c> rows (4 bosses + 10 subterranean side areas).</summary>
    public static IReadOnlyList<TerrainFeature> TerrainFeatures { get; private set; } = [];

    /// <summary>All <c>ExpeditionMarkersCommon</c> AO paths keyed by row <c>Id</c> (including typed chests and Faridun markers).</summary>
    public static IReadOnlyDictionary<string, string> MarkersCommon => MarkersCommonById;

    /// <summary>Active typed chest markers for Logbook encounters (3.29 parity: excludes retired Legion chests).</summary>
    public static IReadOnlyList<TypedChestDef> TypedChests { get; private set; } = [];

    /// <summary>Selects a biome-appropriate remnant <c>.ao</c> for <paramref name="areaId"/> and <paramref name="level"/>
    /// from <c>ExpeditionRelics</c> rows 2..13 keyed by <see cref="RelicTags"/>, falling back to <see cref="RelicLogbookAo"/>
    /// in Logbooks and <see cref="RelicAo"/> in regular maps/campaign.</summary>
    public static string RelicAoFor(string areaId, int level, Random rng, IReadOnlySet<string>? tags = null)
    {
        tags ??= RelicTags(areaId);
        List<RelicVisual>? matched = null;
        foreach (var v in RelicVisuals)
        {
            if (v.Row < 2 || v.ResolvedAos.Length == 0) continue;
            if (level < v.MinLevel || level > v.MaxLevel) continue;
            if (v.TagId.Length > 0 && tags.Contains(v.TagId))
            {
                matched ??= [];
                matched.Add(v);
            }
        }
        if (matched is { Count: > 0 })
        {
            var chosen = matched[rng.Next(matched.Count)];
            return chosen.ResolvedAos[rng.Next(chosen.ResolvedAos.Length)];
        }
        if (tags.Contains("expedition_common_remnant_logbook") && RelicLogbookAo.Length > 0)
            return RelicLogbookAo;
        return RelicAo;
    }

    /// <summary>Picks a Logbook chest marker AO and <c>Chests</c> path for <paramref name="factionId"/> and
    /// <paramref name="tier"/>, mixing faction Saga/artifact chests with typed <c>ExpeditionMarkersCommon</c> chests.</summary>
    public static (string MarkerAo, string ChestId) PickLogbookChest(string factionId, ChestTier tier, bool hardMode, Random rng)
    {
        int factionNum = Math.Max(1, Array.IndexOf(FactionIds, factionId) + 1);
        string sagaChest = $"Metadata/Chests/LeaguesExpedition/LeagueFaction{factionNum}Saga";
        string fallbackChest = ChestPath(factionId, tier);
        // High tier or ~35% of Logbook chests are faction Saga/Artifact chests (ChestLeague.ao / LeagueFaction<N>Saga).
        if (tier == ChestTier.High || rng.Next(100) < 35)
        {
            string leagueAo = MarkersCommonById.TryGetValue("LeagueChest", out var lao) && lao.Length > 0
                ? lao : MarkerAo(MarkerKind.Chest, rng);
            string chest = ChestPathRows.Contains(sagaChest) ? sagaChest : fallbackChest;
            return (leagueAo, chest);
        }
        if (TypedChests.Count > 0)
        {
            int total = 0;
            foreach (var c in TypedChests) total += c.Weight;
            int roll = rng.Next(total);
            foreach (var c in TypedChests)
            {
                if ((roll -= c.Weight) >= 0) continue;
                string preferred = hardMode && c.HardModeChestId is { Length: > 0 } hm && ChestPathRows.Contains(hm)
                    ? hm : c.ChestId;
                string chest = ChestPathRows.Contains(preferred) ? preferred : fallbackChest;
                string ao = c.MarkerAo.Length > 0 ? c.MarkerAo : MarkerAo(MarkerKind.Chest, rng);
                return (ao, chest);
            }
        }
        return (MarkerAo(MarkerKind.Chest, rng), fallbackChest);
    }

    /// <summary>The TerrainPlugins id of ExpeditionPlugin [data: <c>__col1</c>, 0x086a], null without the table.</summary>
    public static ushort? PluginId { get; private set; }

    /// <summary>The Rulesets row of ExpeditionRules [data: row 116], null without the table.</summary>
    public static byte? RulesetRow { get; private set; }

    /// <summary>The ExpeditionPlugin state of an encounter of this faction: byte 0 is the ExpeditionFactions row shifted
    /// left by two, with bit 1 clear for regular map/campaign encounters and bit 1 set (<c>0x02</c>) for Logbook areas.</summary>
    public static byte[] PluginState(int faction) => PluginState(faction, isLogbook: false);

    public static byte[] PluginState(int faction, bool isLogbook) => [(byte)((faction << 2) | (isLogbook ? 0x02 : 0x00)), 0x00];

    /// <summary>Whether an ExpeditionPlugin state has Logbook mode bit 1 (<c>0x02</c>) set.</summary>
    public static bool IsLogbookState(byte[] state) => state.Length >= 1 && (state[0] & 0x02) != 0;

    /// <summary>Whether <paramref name="areaId"/> is one of the 15 playable Logbook <c>ExpeditionAreas</c> (WA 1810..1824).</summary>
    public static bool IsLogbookArea(string areaId) => LogbookAreaIds.Contains(areaId);

    /// <summary>Whether <paramref name="areaHash"/> is one of the 15 playable Logbook <c>ExpeditionAreas</c>.</summary>
    public static bool IsLogbookAreaHash(ushort areaHash) => LogbookAreaHashes.Contains(areaHash);

    /// <summary>The faction an ExpeditionPlugin state names, or −1.</summary>
    public static int FactionOf(byte[] state) =>
        state.Length >= 1 && state[0] >> 2 is var faction && faction < FactionIds.Length ? faction : -1;

    /// <summary>The <c>ExtraTerrainFeatures</c> row the plugin's state adds to the area's generation: the encounter room
    /// <c>Metadata/Terrain/Leagues/Expedition/encounter.arm</c>, whose one server object line is the detonator.</summary>
    public const string Feature = "ExpeditionEncounter";

    /// <summary>The effect object the blast and the remnant's shockwave are drawn with.</summary>
    public const string EffectType = "Metadata/Effects/ServerEffect";

    // [capture] the .ao the official ServerEffect creates name: a placed explosive, a blast, a destroyed remnant's shockwave.
    const string EffectDir = "Metadata/Effects/Spells/monsters_effects/League_Expedition/";
    public const string PlaceAo = EffectDir + "dynamic_marker/place_explosive_audio.ao";
    public const string BlastAo = EffectDir + "mechanics/explosives/explosive_blast.ao";
    public const string ShockwaveAo = EffectDir + "mechanics/relics/shockwave.ao";

    /// <summary>The one base-data variable the official blast and shockwave creates carry (all 8 of them, the same bytes:
    /// hash a475c34a, flags 0, type 1, then 0a 01); what it names is not known.</summary>
    public static readonly byte[] EffectBaseData = [0xa4, 0x75, 0xc3, 0x4a, 0x00, 0x01, 0x0a, 0x01];

    /// <summary>
    /// What a create of this type carries: the components the client deserializes for it, in the type's own order, and
    /// the type's StateMachine defaults [data: client.db <c>object_types</c> / <c>object_type_shared_states</c>]. Empty
    /// for a type with no row, which <see cref="ExpeditionWire.Object"/> turns into no create rather than a guessed body.
    /// <para>
    /// A <c>Chests</c> row has no <c>.ot</c> of its own and takes its components from the type its <c>InheritsFrom</c>
    /// names: the dug chest <c>Metadata/Chests/LeaguesExpedition/LeagueFaction&lt;N&gt;{Low,Mid}</c> inherits from
    /// <c>Metadata/Chests/LeagueExpedition/ExpeditionChest</c>. The official 43-byte <c>LeagueFaction2Low</c> /
    /// <c>2Mid</c> bodies (12 creates in each capture) fit that read list exactly.
    /// </para>
    /// </summary>
    public static (IReadOnlyList<string> Components, StateMachineData? States) ObjectType(string path) =>
        ObjectTypeRows.TryGetValue(path, out var found) ? found : ([], null);

    /// <summary>
    /// The chest a blast digs up, for this faction and tier [data: <c>Chests</c>
    /// <c>Metadata/Chests/LeaguesExpedition/LeagueFaction&lt;N&gt;&lt;Tier&gt;</c>; capture: both Faction2 captures create
    /// exactly <c>LeagueFaction2Low</c> and <c>LeagueFaction2Mid</c>]. Empty when the tables have no such row, and then no
    /// chest is created.
    /// </summary>
    public static string ChestPath(string factionId, ChestTier tier)
    {
        string id = $"Metadata/Chests/LeaguesExpedition/LeagueFaction{Math.Max(1, Array.IndexOf(FactionIds, factionId) + 1)}{tier}";
        return ChestPathRows.Contains(id) ? id : "";
    }

    /// <summary>
    /// One modifier a remnant can carry: its <c>Mods</c> HASH16 (what the create's ObjectMagicProperties names), its
    /// <c>ExpeditionRelicMods.Categories</c> row (0 monsters, 1 elites, 2 chests, 3 monster rarity), its values and its
    /// stats.
    /// </summary>
    public sealed record RelicMod(string Id, ushort Hash, int Category, IReadOnlyList<int> Values,
        IReadOnlyList<(uint Stat, int Value)> Stats)
    {
        public int GenerationType { get; init; }
        public IReadOnlyList<int> Families { get; init; } = [];
        public int MinimumLevel { get; init; }
        public int MaximumLevel { get; init; } = 100;
        public int GameMode { get; init; }
        internal ModCatalog.Mod? NativeMod { get; init; }
    }

    /// <summary>The modifiers a remnant can roll [data: <c>ExpeditionRelicMods</c>, 141 rows, each naming a <c>Mods</c>
    /// row]. Every one of those mods has a single value (Min = Max), so a remnant's values are the row's own.</summary>
    public static IReadOnlyList<RelicMod> RelicModPool { get; private set; } = [];

    /// <summary>
    /// A remnant's modifiers: one prefix and one suffix before scarab additions, without duplicate modifier families.
    /// Each generation uses the native mod weights for the expedition area tags.
    /// </summary>
    public static IReadOnlyList<RelicMod> RollRelicMods(Random rng) => RollRelicMods(rng, 0, 0);

    public static IReadOnlyList<RelicMod> RollRelicMods(Random rng, int extraPrefixes, int extraSuffixes) =>
        RollRelicMods(rng, extraPrefixes, extraSuffixes, 68, hardMode: false);

    static readonly IReadOnlySet<string> DefaultRelicTags = new HashSet<string>(StringComparer.Ordinal) { "default" };

    internal static IReadOnlyList<(IReadOnlySet<string> Tags, int Weight)> WeightedRelicTags(string areaId)
    {
        var areas = ClientTables.TableOrEmpty("WorldAreas");
        var tags = ClientTables.TableOrEmpty("Tags");
        var expeditionAreas = ClientTables.TableOrEmpty("ExpeditionAreas");
        ClientRow? selected = null;
        foreach (var row in expeditionAreas)
        {
            if (row.IntOrNull("Area") is not int index || index < 0 || index >= areas.Count) continue;
            if (index == 0) selected = row;
            if (areas[index].TextOrNull("Id") != areaId) continue;
            selected = row;
            break;
        }
        if (selected is not { } relicArea) return [(DefaultRelicTags, 1)];

        var tagIndices = relicArea.Ints("Tags").ToArray();
        var weights = relicArea.Ints("__col4").ToArray();
        var result = new List<(IReadOnlySet<string>, int)>(tagIndices.Length);
        for (int i = 0; i < tagIndices.Length; i++)
        {
            int index = tagIndices[i];
            int weight = i < weights.Length ? weights[i] : 1;
            if (weight <= 0 || index < 0 || index >= tags.Count) continue;
            if (tags[index].TextOrNull("Id") is not { Length: > 0 } id) continue;
            result.Add((new HashSet<string>(StringComparer.Ordinal) { "default", id }, weight));
        }
        return result.Count > 0 ? result : [(DefaultRelicTags, 1)];
    }

    internal static IReadOnlySet<string> PickRelicTags(IReadOnlyList<(IReadOnlySet<string> Tags, int Weight)> choices, Random rng)
    {
        if (choices.Count == 0) return DefaultRelicTags;
        if (choices.Count == 1) return choices[0].Tags;
        int total = 0;
        for (int i = 0; i < choices.Count; i++) total += choices[i].Weight;
        int roll = rng.Next(total);
        for (int i = 0; i < choices.Count; i++)
        {
            roll -= choices[i].Weight;
            if (roll < 0) return choices[i].Tags;
        }
        return choices[^1].Tags;
    }

    internal static IReadOnlySet<string> RelicTags(string areaId) => WeightedRelicTags(areaId)[0].Tags;

    public static IReadOnlyList<RelicMod> RollRelicMods(Random rng, int extraPrefixes, int extraSuffixes,
        int level, bool hardMode, IReadOnlySet<string>? tags = null)
    {
        tags ??= DefaultRelicTags;
        var chosen = new List<RelicMod>();
        var families = new HashSet<int>();
        foreach (var (generation, count) in new[] { (1, 1 + Math.Max(0, extraPrefixes)), (2, 1 + Math.Max(0, extraSuffixes)) })
            for (int i = 0; i < count; i++)
            {
                var available = RelicModPool.Where(m => m.GenerationType == generation
                    && (m.GameMode == 0 || m.GameMode == (hardMode ? 2 : 1))
                    && level >= m.MinimumLevel && level <= m.MaximumLevel && !chosen.Any(c => c.Hash == m.Hash)
                    && !m.Families.Any(families.Contains))
                    .Select(m => (Mod: m, Weight: m.NativeMod?.WeightFor(tags) ?? 0))
                    .Where(m => m.Weight > 0).ToArray();
                int total = available.Sum(m => m.Weight);
                if (total == 0) break;
                int roll = rng.Next(total);
                var mod = available.First(m => (roll -= m.Weight) < 0).Mod;
                chosen.Add(mod);
                families.UnionWith(mod.Families);
            }
        return chosen;
    }

    /// <summary>The stat pairs of these mods, summed by stat: what the <c>0x74 03</c> summary carries for the covered
    /// remnants [capture: with 1 remnant covered the summary is its two mods' pairs (600 → 15, 14364 → 80), with 2 covered
    /// the two remnants' sums (30 / 160)].</summary>
    public static IReadOnlyList<(uint Stat, int Value)> SumStats(IEnumerable<RelicMod> mods)
    {
        var sums = new SortedDictionary<uint, int>();
        foreach (var mod in mods)
            foreach (var (stat, value) in mod.Stats)
                sums[stat] = sums.GetValueOrDefault(stat) + value;
        return [.. sums.Where(s => s.Value != 0).Select(s => (s.Key, s.Value))];
    }

    // [estimate] the dirt: 1.32 × the markers' count, 5% large and 15% medium.
    public const double DirtPerMarker = 1.32;
    public static double DirtLargeChance => DirtLarge.Value;
    public static double DirtMediumChance => DirtMedium.Value;

    // [estimate] the reveal within 250 cells of the detonator; [capture] the start within 50 (47.0 / 49.0 / 47.4).
    public const double RevealDist = 250;
    public const double StartDist = 50;
    // [capture] a placement is clamped to 90 cells from the chain's end, with a pole every 17.5 cells or less.
    public const double PlaceRange = 90;
    public const double PoleGap = 17.5;
    // [capture] a blast digs every marker within 30 cells.
    public const double BlastRadius = 30;

    // [capture] the chain, in frames at 30 fps: the first fuse burns 13 frames after the detonation, each next step 6
    // frames later; the first blast is 4 frames after its explosive lights, the others 91; a dug chest is ready 16 frames
    // after its blast.
    public const int FirstFuseFrames = 13;
    public const int StepFrames = 6;
    public const int FirstBlastFrames = 4;
    public const int BlastFrames = 91;
    public const int ChestReadyFrames = 16;
    public const double FramesPerSecond = 30;

    /// <summary>An excavated chest's base container drop count by tier: Low 3-5, Mid 5-8, High 8-12.</summary>
    public static (int Min, int Max) ChestItems(ChestTier tier) => tier switch
    {
        ChestTier.Low => ((int)LootConstants.Get("expedition.chest.low_min", 3), (int)LootConstants.Get("expedition.chest.low_max", 5)),
        ChestTier.Mid => ((int)LootConstants.Get("expedition.chest.mid_min", 5), (int)LootConstants.Get("expedition.chest.mid_max", 8)),
        _ => ((int)LootConstants.Get("expedition.chest.high_min", 8), (int)LootConstants.Get("expedition.chest.high_max", 12)),
    };

    /// <summary>One cell in world units (250 / 23, the client's own).</summary>
    public const double Cell = 250.0 / 23.0;

    /// <summary>The world point a fuse's Beam end carries: the cell's centre [capture: all 38 fuse creates; a fuse
    /// of the level-73 capture names (11353.3, 13212.0), which is (1044.5, 1215.5) × 250 / 23, the pole at
    /// (1044, 1215)].</summary>
    public static (float X, float Y) BeamPos((int X, int Y) cell) =>
        ((float)((cell.X + 0.5) * Cell), (float)((cell.Y + 0.5) * Cell));

    /// <summary>A <c>MonsterPacks</c> row of the league: its size range and its <c>MonsterPackEntries</c> (the
    /// MonsterVarieties row and the weight of each).</summary>
    public sealed record Pack(string Id, int MinCount, int MaxCount, IReadOnlyList<(int Variety, int Weight)> Members);

    /// <summary>The packs a regular marker raises [data: the <c>expedition-fodder1</c> to <c>5</c> rows of MonsterPacks, with
    /// their entries]. The *low and subarea rows are other content's.</summary>
    public static IReadOnlyList<Pack> RegularPacks { get; private set; } = [];

    /// <summary>The packs an elite marker raises for a faction [data: the faction's <c>expedition-&lt;faction id&gt;-elite&lt;n&gt;</c>
    /// rows of MonsterPacks, named after ExpeditionFactions.Id; the tables carry no tag that links a pack to a faction].</summary>
    public static IReadOnlyList<Pack> ElitePacks(string factionId) =>
        ElitePackRows.GetValueOrDefault(factionId) ?? [];

    /// <summary>The packs a Faridun Logbook marker raises (<c>expedition-faridun-*</c> with non-empty entries).</summary>
    public static IReadOnlyList<Pack> FaridunPacks { get; private set; } = [];

    /// <summary>Every MonsterVarieties row an encounter of this faction can raise, for the 0x20 monster types.</summary>
    public static IReadOnlyList<int> VarietiesOf(string factionId) => VarietiesOf(factionId, includeFaridun: false);

    public static IReadOnlyList<int> VarietiesOf(string factionId, bool includeFaridun)
    {
        IEnumerable<Pack> packs = RegularPacks.Concat(ElitePacks(factionId));
        if (includeFaridun && FaridunPacks.Count > 0) packs = packs.Concat(FaridunPacks);
        return [.. packs.SelectMany(p => p.Members).Select(m => m.Variety).Distinct()];
    }

    static Dictionary<string, IReadOnlyList<Pack>> ElitePackRows = [];

    /// <summary>An Expedition faction leader's NPCs row and <c>NPCTextAudio</c> rows for approach, detonation, and completion.</summary>
    public sealed record FactionVoice(ushort NpcRow, ushort[] Approach, ushort[] Detonate, ushort[] Complete);

    /// <summary>Gwennen's Act 6 Coast tutorial <c>NPCTextAudio</c> rows (resolved dynamically by <c>Id</c> from 3.29 <c>client.db</c>).</summary>
    public sealed record GwennenTutorialVoices(
        ushort NpcRow,
        ushort[] Shout,
        ushort[] FirstExplosive,
        ushort[] SecondExplosive,
        ushort[] ThirdExplosive,
        ushort[] Detonating,
        ushort[] MonstersAppearing,
        ushort[] AllMonstersDead);

    public static GwennenTutorialVoices? GwennenTutorial { get; private set; }

    /// <summary>Faction leader voice lines keyed by <c>ExpeditionFactions.Id</c>, resolved by Id from client tables.</summary>
    public static IReadOnlyDictionary<string, FactionVoice> FactionVoices { get; private set; } =
        new Dictionary<string, FactionVoice>(StringComparer.Ordinal);

    /// <summary>What meeting a faction's leader in an encounter records [data]: the faction's league quest flag
    /// (ExpeditionFactions <c>__col3</c>: 1093 Gwennen, 1094 Tujen, 1095 Rog, 1092 Dannig), the same id HideoutNPCs
    /// <c>__col6</c> gates the leader's hideout NPC by, and the leader's QuestFlags row (ExpeditionNPCs <c>__col5</c>:
    /// Met-Gwennen, Met-Tujen, Met-Rog, Met-Dannig), which the other leaders' dialogue about them needs.</summary>
    public sealed record FactionMeeting(int? LeagueFlag, string? MetFlag);

    /// <summary>The <see cref="FactionMeeting"/> of each faction, keyed by <c>ExpeditionFactions.Id</c>.</summary>
    public static IReadOnlyDictionary<string, FactionMeeting> Meetings { get; private set; } =
        new Dictionary<string, FactionMeeting>(StringComparer.Ordinal);

    /// <summary>The WorldAreas Id of an area's HASH16 (what a new instance's request names), null for none.</summary>
    public static string? AreaId(ushort hash) => AreaIds.GetValueOrDefault(hash);

    static Dictionary<ushort, string> AreaIds = [];
    static HashSet<string> LogbookAreaIds = new(StringComparer.OrdinalIgnoreCase);
    static HashSet<ushort> LogbookAreaHashes = [];
    static SortedDictionary<int, BalanceRow> MapBalanceRows = [];
    static SortedDictionary<int, BalanceRow> LogbookBalanceRows = [];
    static SortedDictionary<int, (int LifePct, int DamagePct)> MapDifficultyRows = [];
    static Dictionary<string, string> MarkersCommonById = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, (IReadOnlyList<string>, StateMachineData?)> ObjectTypeRows = [];
    static HashSet<string> ChestPathRows = [];
    static readonly ConcurrentDictionary<string, ArmRegions> ArmRegionCache = new(StringComparer.OrdinalIgnoreCase);

    static readonly HashSet<string> ArmourClasses = new(StringComparer.Ordinal) { "Body Armour", "Helmet", "Gloves", "Boots", "Shield" };
    static readonly HashSet<string> JewelleryClasses = new(StringComparer.Ordinal) { "Ring", "Amulet", "Belt" };

    /// <summary>Cached per-catalog reward base-type pools so chest and Runic monster drop rolling performs O(1) array indexing.
    /// Aligns with 3.29 source parity (PR #1949): Incubators, Timeless Splinters, and Abyss Jewels are excluded from Expedition,
    /// while all 9 Expedition Ward armour bases (<c>ward_armour</c>) are explicitly included.</summary>
    public sealed class RewardPools
    {
        public ItemCatalog.BaseType?[][] Artifacts { get; }
        public ItemCatalog.BaseType?[] Rerolls { get; }
        public ItemCatalog.BaseType? StackedDeck { get; }
        public ItemCatalog.BaseType? DeliriumSplinter { get; }
        public ItemCatalog.BaseType? RitualSplinter { get; }
        public ItemCatalog.BaseType[] Essences { get; }
        public ItemCatalog.BaseType[] BlightOils { get; }
        public ItemCatalog.BaseType[] BreachSplinters { get; }
        public ItemCatalog.BaseType[] AtziriFragments { get; }
        public ItemCatalog.BaseType[] Catalysts { get; }
        public ItemCatalog.BaseType[] Talismans { get; }
        public ItemCatalog.BaseType[] HarbingerCurrency { get; }
        public ItemCatalog.BaseType[] VaalGems { get; }
        public ItemCatalog.BaseType[] WardBases { get; }
        public ItemCatalog.BaseType[] Armour { get; }
        public ItemCatalog.BaseType[] Jewellery { get; }
        public ItemCatalog.BaseType[] Weapons { get; }
        public ItemCatalog.BaseType[] Equipment { get; }

        static readonly HashSet<string> HarbingerItemIds = new(StringComparer.Ordinal)
        {
            "Metadata/Items/Currency/CurrencyRemoveModShard",
            "Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSocketsShard",
            "Metadata/Items/Currency/CurrencyRerollMapTypeShard",
            "Metadata/Items/Currency/CurrencyUpgradeMapTierShard",
            "Metadata/Items/Currency/CurrencyStrongboxQualityShard",
            "Metadata/Items/Currency/CurrencyRerollUniqueShard",
            "Metadata/Items/Currency/CurrencyRerollRareShard",
            "Metadata/Items/Currency/CurrencyAddModToRareShard",
            "Metadata/Items/Currency/CurrencyUpgradeMagicToRareShard",
            "Metadata/Items/Currency/CurrencyUpgradeMapTier",
            "Metadata/Items/Currency/CurrencyRerollUnique",
            "Metadata/Items/Currency/CurrencyRerollMapType",
            "Metadata/Items/Currency/CurrencyStrongboxQuality",
            "Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSockets",
            "Metadata/Items/Currency/CurrencyRemoveMod",
        };

        public RewardPools(ItemCatalog catalog)
        {
            Artifacts = new ItemCatalog.BaseType?[FactionIds.Length][];
            Rerolls = new ItemCatalog.BaseType?[FactionIds.Length];
            for (int f = 0; f < FactionIds.Length; f++)
                Artifacts[f] = new ItemCatalog.BaseType?[4];

            var npcs = ClientTables.TableOrEmpty("ExpeditionNPCs");
            foreach (var npc in npcs)
                if (npc.IntOrNull("Faction") is int faction && (uint)faction < Rerolls.Length
                    && npc.IntOrNull("RerollItem") is int baseRow && catalog.Row(baseRow) is { Supported: true } type)
                    Rerolls[faction] = type;
            foreach (var row in ClientTables.TableOrEmpty("ExpeditionCurrency"))
                if (row.IntOrNull("NPC") is int npc && npcs.Row(npc)?.IntOrNull("Faction") is int faction
                    && (uint)faction < Artifacts.Length && row.IntOrNull("Tier") is int tier && tier is >= 1 and <= 4
                    && row.IntOrNull("BaseItemType") is int baseRow && catalog.Row(baseRow) is { Supported: true } type)
                    Artifacts[faction][tier - 1] = type;
            StackedDeck = catalog.Find("Metadata/Items/DivinationCards/DivinationCardDeck") is { Supported: true } sd ? sd : null;
            DeliriumSplinter = catalog.Find("Metadata/Items/Currency/CurrencyAfflictionShard") is { Supported: true } ds ? ds : null;
            RitualSplinter = catalog.Find("Metadata/Items/Currency/CurrencyRitualSplinter") is { Supported: true } rs ? rs : null;

            var essences = new List<ItemCatalog.BaseType>();
            var oils = new List<ItemCatalog.BaseType>();
            var breach = new List<ItemCatalog.BaseType>();
            var atziri = new List<ItemCatalog.BaseType>();
            var catalysts = new List<ItemCatalog.BaseType>();
            var talismans = new List<ItemCatalog.BaseType>();
            var harbinger = new List<ItemCatalog.BaseType>();
            var vaalGems = new List<ItemCatalog.BaseType>();
            var wardBases = new List<ItemCatalog.BaseType>();
            var armour = new List<ItemCatalog.BaseType>();
            var jewellery = new List<ItemCatalog.BaseType>();
            var weapons = new List<ItemCatalog.BaseType>();
            var equipment = new List<ItemCatalog.BaseType>();

            foreach (var t in catalog.All)
            {
                if (!t.Supported) continue;
                if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal)
                    && !t.Name.StartsWith("Deafening ", StringComparison.Ordinal)) essences.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/Mushrune", StringComparison.Ordinal)) oils.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyBreach", StringComparison.Ordinal)
                    && t.Id.EndsWith("Shard", StringComparison.Ordinal)) breach.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/MapFragments/CurrencyVaalFragment1_", StringComparison.Ordinal)) atziri.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyJewelleryQuality", StringComparison.Ordinal)) catalysts.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Amulets/Talismans/Talisman", StringComparison.Ordinal)) talismans.Add(t);
                else if (HarbingerItemIds.Contains(t.Id)) harbinger.Add(t);
                else if (t.Class == "Active Skill Gem" && t.Name.StartsWith("Vaal ", StringComparison.Ordinal)) vaalGems.Add(t);

                bool isWardArmour = t.Tags.Contains("ward_armour") && ItemDrops.EquipmentClasses.Contains(t.Class);
                if (isWardArmour) wardBases.Add(t);

                if ((isWardArmour || ItemDrops.Droppable(t)) && ItemDrops.EquipmentClasses.Contains(t.Class))
                {
                    equipment.Add(t);
                    if (ArmourClasses.Contains(t.Class)) armour.Add(t);
                    else if (JewelleryClasses.Contains(t.Class)) jewellery.Add(t);
                    else if (t.Components.Contains("Weapon")) weapons.Add(t);
                }
            }

            Essences = [.. essences];
            BlightOils = [.. oils];
            BreachSplinters = [.. breach];
            AtziriFragments = [.. atziri];
            Catalysts = [.. catalysts];
            Talismans = [.. talismans];
            HarbingerCurrency = [.. harbinger];
            VaalGems = [.. vaalGems];
            WardBases = [.. wardBases];
            Armour = [.. armour];
            Jewellery = [.. jewellery];
            Weapons = [.. weapons];
            Equipment = [.. equipment];
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemCatalog, RewardPools> RewardPoolCache = new();
    public static RewardPools RewardsFor(ItemCatalog catalog) => RewardPoolCache.GetValue(catalog, static c => new RewardPools(c));

    /// <summary>Builds this module's game data (its module's LoadData).</summary>
    public static void LoadGameData()
    {
        RewardPoolCache.Clear();
        ArmRegionCache.Clear();
        RelicVisuals = BuildRelicVisuals();
        RelicAo = RelicVisuals.FirstOrDefault(r => r.Id == "CommonRemnant")?.AoFile ?? "";
        RelicLogbookAo = RelicVisuals.FirstOrDefault(r => r.Id == "CommonRemnantLogbook")?.AoFile ?? RelicAo;
        PluginId = ClientTables.TableOrEmpty("TerrainPlugins").FirstOrDefault(r => r.TextOrNull("Id") == "ExpeditionPlugin")
            is { Table: not null } plugin && plugin.IntOrNull("__col1") is int id ? (ushort)id : null;
        RulesetRow = ClientTables.TableOrEmpty("Rulesets").FirstOrDefault(r => r.TextOrNull("Id") == "ExpeditionRules")
            is { Table: not null } ruleset && ruleset.Index <= byte.MaxValue ? (byte)ruleset.Index : null;
        var areaIds = new Dictionary<ushort, string>();
        var worldAreas = ClientTables.TableOrEmpty("WorldAreas");
        foreach (var area in worldAreas)
            if (area.IntOrNull("HASH16") is int hash && area.TextOrNull("Id") is { Length: > 0 } areaId) areaIds.TryAdd((ushort)hash, areaId);
        AreaIds = areaIds;
        var logbookIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var logbookHashes = new HashSet<ushort>();
        foreach (var row in ClientTables.TableOrEmpty("ExpeditionAreas"))
        {
            if (row.Index <= 0 || row.IntOrNull("Area") is not int waIndex || waIndex <= 0 || waIndex >= worldAreas.Count) continue;
            var wa = worldAreas[waIndex];
            if (wa.TextOrNull("Id") is { Length: > 0 } waId) logbookIds.Add(waId);
            if (wa.IntOrNull("HASH16") is int h) logbookHashes.Add((ushort)h);
        }
        LogbookAreaIds = logbookIds;
        LogbookAreaHashes = logbookHashes;
        (MapBalanceRows, LogbookBalanceRows) = BuildBalanceRows();
        MapDifficultyRows = BuildMapDifficultyRows();
        TerrainFeatures = BuildTerrainFeatures(worldAreas);
        MarkersCommonById = BuildMarkersCommon();
        TypedChests = BuildTypedChests(MarkersCommonById);
        ObjectTypeRows = BuildObjectTypeRows();
        ChestPathRows = BuildChestPathRows();
        RelicModPool = BuildRelicModPool();
        var packs = BuildPacks();
        RegularPacks = [.. packs.Where(p => System.Text.RegularExpressions.Regex.IsMatch(p.Id, "^expedition-fodder[1-5]$"))];
        ElitePackRows = FactionIds.ToDictionary(f => f, f => (IReadOnlyList<Pack>)[.. packs.Where(p =>
            p.Id.StartsWith($"expedition-{f.ToLowerInvariant()}-elite", StringComparison.Ordinal))]);
        FaridunPacks = [.. packs.Where(p =>
            p.Id.StartsWith("expedition-faridun-", StringComparison.Ordinal) && p.Members.Count > 0 && p.MaxCount > 0)];
        FactionVoices = BuildFactionVoices();
        Meetings = BuildMeetings();
    }

    static Dictionary<string, FactionMeeting> BuildMeetings()
    {
        var questFlags = ClientTables.TableOrEmpty("QuestFlags");
        var npcs = ClientTables.TableOrEmpty("ExpeditionNPCs");
        var result = new Dictionary<string, FactionMeeting>(StringComparer.Ordinal);
        foreach (var faction in ClientTables.TableOrEmpty("ExpeditionFactions"))
        {
            if (faction.TextOrNull("Id") is not { Length: > 0 } id) continue;
            int? leagueFlag = faction.IntOrNull("__col3") is int lf and > 1 and <= Quests.League.Count ? lf : null;
            string? metFlag = null;
            foreach (var npc in npcs)
                if (npc.IntOrNull("Faction") == faction.Index && npc.IntOrNull("__col5") is int row)
                {
                    metFlag = questFlags.Row(row)?.TextOrNull("Id");
                    break;
                }
            if (leagueFlag is not null || metFlag is not null) result[id] = new(leagueFlag, metFlag);
        }
        return result;
    }

    static Dictionary<string, FactionVoice> BuildFactionVoices()
    {
        var npcById = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("NPCs"))
            if (r.TextOrNull("Id") is { Length: > 0 } id && r.Index is >= 0 and <= ushort.MaxValue)
                npcById.TryAdd(id, (ushort)r.Index);
        var audio = new List<(string Id, ushort Row)>();
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
            if (r.TextOrNull("Id") is { Length: > 0 } aid && r.Index is >= 0 and <= ushort.MaxValue)
                audio.Add((aid, (ushort)r.Index));
        ushort[] Match(params string[] prefixes) =>
            [.. audio.Where(a => prefixes.Any(p => a.Id.StartsWith(p, StringComparison.Ordinal))).Select(a => a.Row)];
        ushort NpcRow(params string[] ids)
        {
            foreach (string id in ids)
                if (npcById.TryGetValue(id, out ushort row)) return row;
            return 0;
        }
        var result = new Dictionary<string, FactionVoice>(StringComparer.Ordinal);
        void Add(string faction, ushort npcRow, ushort[] approach, ushort[] detonate, ushort[] complete)
        {
            if (npcRow != 0) result[faction] = new(npcRow, approach, detonate, complete);
        }
        Add("Faction1", NpcRow("Metadata/Monsters/LeagueExpedition/NPC/ExpeditionGwennen_", "Metadata/NPC/League/Expedition/Gambler"),
            Match("GwennenApproachShout"),
            Match("GwennenDetonating", "GwennenOrderHirelingDetonate"),
            Match("GwennenEncounterComplete"));
        ushort gwennenRow = NpcRow("Metadata/Monsters/LeagueExpedition/NPC/ExpeditionGwennen_", "Metadata/NPC/League/Expedition/Gambler");
        if (gwennenRow != 0)
        {
            ushort[] Exact(params string[] ids) =>
                [.. audio.Where(a => ids.Contains(a.Id, StringComparer.Ordinal)).Select(a => a.Row)];
            GwennenTutorial = new(
                gwennenRow,
                Exact("GwennenTutorialShout"),
                Exact("GwennenTutorialPlayerPlacesFirstExplosive"),
                Exact("GwennenTutorialPlayerPlacesSecondExplosive"),
                Exact("GwennenTutorialPlayerPlacesThirdExplosive"),
                Exact("GwennenTutorialDetonating"),
                Exact("GwennenTutorialMonstersAppearing", "GwennenTutorialMoreMonstersAppearing"),
                Exact("GwennenTutorialAllMonstersDead"));
        }
        Add("Faction2", NpcRow("Metadata/Monsters/LeagueExpedition/NPC/ExpeditionTujen", "Metadata/NPC/League/Expedition/Haggler"),
            Match("TujenApproachShout"),
            Match("TujenHittingDetonator", "TujenOrderingSquire"),
            Match("TujenEncounterComplete"));
        Add("Faction3", NpcRow("Metadata/Monsters/LeagueExpedition/NPC/ExpeditionRog", "Metadata/NPC/League/Expedition/Dealer"),
            Match("RogFirstApproachShout", "RogSubsequentApproachShout"),
            Match("RogHitsDetonator", "RogOrdersHirelingHitDetonator"),
            Match("RogEncounterComplete"));
        Add("Faction4", NpcRow("Metadata/Monsters/LeagueExpedition/NPC/ExpeditionDannig", "Metadata/NPC/League/Expedition/Saga"),
            Match("DannigApproachShout"),
            Match("DannigDoingDetonation", "DannigOrdersSquireDetonate"),
            Match("DannigEncounterComplete"));
        return result;
    }

    static (SortedDictionary<int, BalanceRow>, SortedDictionary<int, BalanceRow>) BuildBalanceRows()
    {
        var mapRows = new SortedDictionary<int, BalanceRow>();
        var logbookRows = new SortedDictionary<int, BalanceRow>();
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionBalancePerLevel"))
        {
            if (r.IntOrNull("Level") is not int level) continue;
            int mode = r.IntOrNull("__col1") ?? -1;
            if (mode is not (0 or 1)) continue;
            bool logbook = mode == 1;
            var row = new BalanceRow(
                Chests: r.IntOrNull("__col2") ?? (logbook ? LogbookChests : Chests),
                Explosives: r.IntOrNull("__col4") ?? (logbook ? LogbookExplosives : Explosives),
                Remnants: r.IntOrNull("__col5") ?? (logbook ? LogbookRemnants : Remnants),
                Markers: r.IntOrNull("__col7") ?? (logbook ? LogbookMarkers : Markers),
                BossChance: r.IntOrNull("__col8") ?? 0,
                MinSubAreas: r.IntOrNull("__col9") ?? 0,
                MaxSubAreas: r.IntOrNull("__col10") ?? 0,
                ArtifactScale: r.IntOrNull("__col11") ?? 0);
            (logbook ? logbookRows : mapRows).TryAdd(level, row);
        }
        return (mapRows, logbookRows);
    }

    static SortedDictionary<int, (int LifePct, int DamagePct)> BuildMapDifficultyRows()
    {
        var rows = new SortedDictionary<int, (int, int)>();
        foreach (var r in ClientTables.TableOrEmpty("MonsterMapDifficulty"))
        {
            if (r.IntOrNull("MapLevel") is not int level) continue;
            int life = (int)Math.Round(r.RealOrNull("LifePercentIncrease") ?? 0);
            int damage = (int)Math.Round(r.RealOrNull("DamagePercentIncrease") ?? 0);
            rows[level] = (life, damage);
        }
        return rows;
    }

    static List<TerrainFeature> BuildTerrainFeatures(ClientTable worldAreas)
    {
        var extraFeatures = ClientTables.TableOrEmpty("ExtraTerrainFeatures");
        var list = new List<TerrainFeature>();
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionTerrainFeatures"))
        {
            if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
            int efRow = r.IntOrNull("ExtraFeature") ?? -1;
            string efId = efRow >= 0 && efRow < extraFeatures.Count ? extraFeatures[efRow].TextOrNull("Id") ?? "" : "";
            int? areaRow = r.IntOrNull("Area");
            string? areaId = areaRow is int ar && ar >= 0 && ar < worldAreas.Count ? worldAreas[ar].TextOrNull("Id") : null;
            var expAreas = r.Ints("ExpeditionAreas").ToHashSet();
            list.Add(new TerrainFeature(
                Row: r.Index,
                Id: id,
                ExtraFeatureRow: efRow,
                ExtraFeatureId: efId,
                Faction: r.IntOrNull("ExpeditionFaction"),
                MinLevel: r.IntOrNull("MinLevel") ?? 1,
                MaxLevel: r.IntOrNull("MaxLevel") ?? 100,
                MaxCount: Math.Max(1, r.IntOrNull("__col5") ?? 1),
                AreaRow: areaRow,
                AreaId: areaId,
                ExpeditionAreaRows: expAreas,
                Weight: Math.Max(0, r.IntOrNull("__col8") ?? 0),
                IsBoss: (r.IntOrNull("__col9") ?? 0) != 0));
        }
        return list;
    }

    static List<RelicVisual> BuildRelicVisuals()
    {
        var tags = ClientTables.TableOrEmpty("Tags");
        var list = new List<RelicVisual>();
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionRelics"))
        {
            if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
            int tagRow = r.IntOrNull("ItemTag") ?? -1;
            string tagId = tagRow >= 0 && tagRow < tags.Count ? tags[tagRow].TextOrNull("Id") ?? "" : "";
            string aoFile = r.TextOrNull("AOFile") ?? "";
            string[] resolved = ResolveAoSet(aoFile);
            list.Add(new RelicVisual(
                Row: r.Index,
                Id: id,
                TagId: tagId,
                AoFile: aoFile,
                ResolvedAos: resolved,
                MinLevel: r.IntOrNull("MinLevel") ?? 1,
                MaxLevel: r.IntOrNull("MaxLevel") ?? 100));
        }
        return list;
    }

    /// <summary>If <paramref name="aoPath"/> is an <c>AOSetParent</c> wrapper (e.g. <c>vaalrelic_set.ao</c>), expands its
    /// member <c>.ao</c> paths from <see cref="GamePack"/> so the client receives concrete animated object models.</summary>
    static string[] ResolveAoSet(string aoPath)
    {
        if (string.IsNullOrWhiteSpace(aoPath)) return [];
        if (!aoPath.EndsWith("_set.ao", StringComparison.OrdinalIgnoreCase)) return [aoPath];
        try
        {
            if (File.Exists(GamePack.DefaultFile) && GamePack.Default.TryRead(aoPath.ToLowerInvariant()) is { } bytes)
            {
                string text = TerrainText.Decode(bytes);
                if (text.Contains("AOSet", StringComparison.Ordinal))
                {
                    var members = new List<string>();
                    foreach (string rawLine in text.Split('\n'))
                    {
                        string line = rawLine.Trim();
                        if (!line.StartsWith("ao", StringComparison.OrdinalIgnoreCase)) continue;
                        int q1 = line.IndexOf('"');
                        int q2 = q1 >= 0 ? line.IndexOf('"', q1 + 1) : -1;
                        if (q1 < 0 || q2 <= q1) continue;
                        string inner = line[(q1 + 1)..q2].Trim();
                        int sp = inner.IndexOf(' ');
                        string candidate = sp >= 0 ? inner[(sp + 1)..].Trim() : inner;
                        if (candidate.EndsWith(".ao", StringComparison.OrdinalIgnoreCase))
                            members.Add(candidate);
                    }
                    if (members.Count > 0) return [.. members];
                }
            }
        }
        catch { /* Fall back to raw path when game-files.zip is unavailable in unit tests. */ }
        return [aoPath];
    }

    static Dictionary<string, string> BuildMarkersCommon()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionMarkersCommon"))
            if (r.TextOrNull("Id") is { Length: > 0 } id && r.TextOrNull("AOFile") is { Length: > 0 } ao)
                map[id] = ao;
        return map;
    }

    static List<TypedChestDef> BuildTypedChests(Dictionary<string, string> markers)
    {
        // Pairs ExpeditionMarkersCommon rows 2..21 (excluding retired LegionChest and FossilChest for 3.29 parity) with Chests rows.
        (string MarkerId, string Chest, string? HardModeChest, int Weight)[] defs =
        [
            ("CurrencyChest", "Metadata/Chests/LeaguesExpedition/Currency", "Metadata/Chests/LeaguesExpedition/HardModeCurrency", 18),
            ("ArmourChest", "Metadata/Chests/LeaguesExpedition/Armour", "Metadata/Chests/LeaguesExpedition/HardModeArmour", 12),
            ("WeaponChest", "Metadata/Chests/LeaguesExpedition/Weapons", "Metadata/Chests/LeaguesExpedition/HardModeWeapons", 10),
            ("TrinketChest", "Metadata/Chests/LeaguesExpedition/Trinkets", "Metadata/Chests/LeaguesExpedition/HardModeTrinkets", 12),
            ("DivCardChest", "Metadata/Chests/LeaguesExpedition/DivinationCards", null, 10),
            ("MapChest", "Metadata/Chests/LeaguesExpedition/Maps", "Metadata/Chests/LeaguesExpedition/HardModeMaps", 10),
            ("FragmentChest", "Metadata/Chests/LeaguesExpedition/Fragments", null, 9),
            ("EssenceChest", "Metadata/Chests/LeaguesExpedition/Essence", null, 9),
            ("BlightChest", "Metadata/Chests/LeaguesExpedition/Blight", null, 7),
            ("DeliriumChest", "Metadata/Chests/LeaguesExpedition/Delirium", null, 7),
            ("RitualChest", "Metadata/Chests/LeaguesExpedition/Ritual", null, 6),
            ("HarbingerChest", "Metadata/Chests/LeaguesExpedition/Harbinger", null, 7),
            ("HeistChest", "Metadata/Chests/LeaguesExpedition/Heist", null, 6),
            ("GemChest", "Metadata/Chests/LeaguesExpedition/Gems", "Metadata/Chests/LeaguesExpedition/HardModeGems", 7),
            ("UniqueChest", "Metadata/Chests/LeaguesExpedition/Uniques", null, 5),
        ];
        var list = new List<TypedChestDef>(defs.Length);
        foreach (var (markerId, chest, hmChest, weight) in defs)
            if (markers.TryGetValue(markerId, out var ao) && ao.Length > 0)
                list.Add(new TypedChestDef(markerId, ao, chest, hmChest, weight));
        return list;
    }

    static readonly ArmRegions EmptyArmRegions = new([], [], []);

    /// <summary>Parses <c>expedition_obstructed</c>, <c>expedition_no_spawning</c>, and <c>expedition_no_placement</c>
    /// boxes from an <c>.arm</c> room file in <see cref="GamePack"/> (cached per path).</summary>
    public static ArmRegions ReadArmRegions(string armPath)
    {
        if (string.IsNullOrWhiteSpace(armPath)) return EmptyArmRegions;
        return ArmRegionCache.GetOrAdd(armPath, static path =>
        {
            try
            {
                if (!File.Exists(GamePack.DefaultFile) || GamePack.Default.TryRead(path.ToLowerInvariant()) is not { } bytes)
                    return EmptyArmRegions;
                string text = TerrainText.Decode(bytes);
                List<(int, int, int, int)>? obstructed = null, noSpawning = null, noPlacement = null;
                foreach (string rawLine in text.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (!line.StartsWith("expedition_", StringComparison.Ordinal)) continue;
                    string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5
                        || !int.TryParse(parts[1], out int x0) || !int.TryParse(parts[2], out int y0)
                        || !int.TryParse(parts[3], out int x1) || !int.TryParse(parts[4], out int y1))
                        continue;
                    switch (parts[0])
                    {
                        case "expedition_obstructed":
                            (obstructed ??= []).Add((x0, y0, x1, y1));
                            break;
                        case "expedition_no_spawning":
                            (noSpawning ??= []).Add((x0, y0, x1, y1));
                            break;
                        case "expedition_no_placement":
                            (noPlacement ??= []).Add((x0, y0, x1, y1));
                            break;
                    }
                }
                if (obstructed is null && noSpawning is null && noPlacement is null) return EmptyArmRegions;
                return new ArmRegions(obstructed ?? [], noSpawning ?? [], noPlacement ?? []);
            }
            catch { return EmptyArmRegions; }
        });
    }

    /// <summary>Collects all transformed <c>expedition_*</c> room boxes from the primary surface records of
    /// <paramref name="layout"/> (skipping secondary subterranean subarea records).</summary>
    public static (List<WorldBox> Obstructed, List<WorldBox> NoSpawning, List<WorldBox> NoPlacement) CollectLayoutRegions(AreaLayout layout)
    {
        var obstructed = new List<WorldBox>();
        var noSpawning = new List<WorldBox>();
        var noPlacement = new List<WorldBox>();
        if (layout.Level?.Records is not { Count: > 0 } records) return (obstructed, noSpawning, noPlacement);
        int roomIndex = 0;
        foreach (var record in records)
        {
            if (record.FeatureWorldArea >= 0) continue;
            foreach (var room in record.Rooms)
            {
                int idx = roomIndex++;
                var regions = ReadArmRegions(room.Room.Path);
                static WorldBox Transform(PlacedRoom placed, (int X0, int Y0, int X1, int Y1) box, int idx)
                {
                    var p0 = AreaObjects.Place(placed, box.X0, box.Y0, 0);
                    var p1 = AreaObjects.Place(placed, box.X1, box.Y1, 0);
                    return new WorldBox(Math.Min(p0.X, p1.X), Math.Min(p0.Y, p1.Y),
                        Math.Max(p0.X, p1.X), Math.Max(p0.Y, p1.Y), placed.Room.Path, placed.Feature, idx);
                }
                foreach (var b in regions.Obstructed) obstructed.Add(Transform(room, b, idx));
                foreach (var b in regions.NoSpawning) noSpawning.Add(Transform(room, b, idx));
                foreach (var b in regions.NoPlacement) noPlacement.Add(Transform(room, b, idx));
            }
        }
        return (obstructed, noSpawning, noPlacement);
    }

    static Dictionary<string, (IReadOnlyList<string>, StateMachineData?)> BuildObjectTypeRows()
    {
        var shared = ObjectTypes.SharedStates();
        var rows = new Dictionary<string, (IReadOnlyList<string>, StateMachineData?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (type, row) in ObjectTypes.All())
            if (type.Contains("Expedition", StringComparison.OrdinalIgnoreCase) || type == EffectType)
                rows[type] = (ObjectTypes.Components(row), ObjectTypes.StateMachine(row, shared));
        // The Chests rows of this league: each one's components are its InheritsFrom type's.
        foreach (var chest in ClientTables.TableOrEmpty("Chests"))
            if (chest.TextOrNull("Id") is { Length: > 0 } id
                && id.Contains("Expedition", StringComparison.OrdinalIgnoreCase)
                && !rows.ContainsKey(id)
                && chest.TextOrNull("InheritsFrom") is { Length: > 0 } parent
                && rows.TryGetValue(parent, out var inherited))
                rows[id] = inherited;
        return rows;
    }

    static HashSet<string> BuildChestPathRows()
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("Chests"))
            if (r.TextOrNull("Id") is { Length: > 0 } id
                && id.StartsWith("Metadata/Chests/LeaguesExpedition/", StringComparison.Ordinal))
                paths.Add(id);
        return paths;
    }

    static List<RelicMod> BuildRelicModPool()
    {
        var pool = new List<RelicMod>();
        var nativeMods = ClientTables.TableOrEmpty("Mods");
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionRelicMods"))
        {
            if (r.IntOrNull("Mod") is not int row || Items.Mods.Row(row) is not { } mod) continue;
            var categories = r.Ints("Categories");
            var values = mod.Stats.Select(s => s.Min).ToList();
            var stats = new List<(uint, int)>();
            for (int i = 0; i < mod.Stats.Count; i++) stats.Add((mod.Stats[i].Id, values[i]));
            pool.Add(new RelicMod(mod.Id, mod.Hash, categories.Length > 0 ? categories[0] : 0, values, stats)
            {
                GenerationType = mod.GenerationType,
                Families = mod.Families,
                MinimumLevel = mod.Level,
                MaximumLevel = mod.MaxLevel,
                GameMode = row >= 0 && row < nativeMods.Count ? nativeMods[row].IntOrNull("GameMode") ?? 0 : 0,
                NativeMod = mod,
            });
        }
        return pool;
    }

    /// <summary>The league's MonsterPacks rows (their Id starts with <c>expedition-</c>) with their entries.</summary>
    static List<Pack> BuildPacks()
    {
        var entries = new Dictionary<int, List<(int, int)>>();
        foreach (var e in ClientTables.TableOrEmpty("MonsterPackEntries"))
            if (e.IntOrNull("MonsterPacksKey") is int pack && e.IntOrNull("MonsterVarietiesKey") is int variety)
            {
                if (!entries.TryGetValue(pack, out var list)) entries[pack] = list = [];
                list.Add((variety, Math.Max(1, e.IntOrNull("Weight") ?? 1)));
            }
        var packs = new List<Pack>();
        foreach (var r in ClientTables.TableOrEmpty("MonsterPacks"))
            if (r.TextOrNull("Id") is { } id && id.StartsWith("expedition-", StringComparison.Ordinal) && entries.TryGetValue(r.Index, out var members))
                packs.Add(new Pack(id, Math.Max(1, r.Int("MinCount")), Math.Max(r.Int("MinCount"), r.Int("MaxCount")), members));
        return packs;
    }
}
