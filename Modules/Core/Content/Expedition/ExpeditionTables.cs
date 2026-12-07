using GameServer.Core;
using GameServer.Core.Protocol.Instance;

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

    public enum MarkerKind { Regular, Elite, Chest }
    public enum ChestTier { Low, Mid, High }

    // [capture] 99 markers in each encounter, of them 9 / 15 / 12 elite (runic) markers.
    public const int Markers = 99;
    public const int ElitesMin = 9;
    public const int ElitesMax = 15;
    // [capture] 9 chests, 5 explosives, 6 / 7 remnants: what the level's own row says, and what is used without it.
    public const int Chests = 9;
    public const int Explosives = 5;
    public const int Remnants = 6;

    /// <summary>
    /// How many chest markers, explosives and remnants this level's encounter has [data: <c>ExpeditionBalancePerLevel</c>,
    /// the level's row with <c>__col1</c> 0; a logbook's own row is <c>__col1</c> 1]. The columns are read off the
    /// captures: at level 69 the row is <c>0, 9, 10, 5, 6, 6, 72, …</c> and the capture has 9 chest markers, 5 explosives
    /// (its first <c>0x74 00</c> state 1 carries 5 left) and 6 remnants (its <c>0x74 03</c> total); at level 73 the row is
    /// <c>0, 9, 10, 5, 7, 7, 72, …</c> and the capture has 9, 5 and 7. So <c>__col2</c> = chests, <c>__col4</c> =
    /// explosives, <c>__col5</c> = remnants.
    /// </summary>
    public static (int Chests, int Explosives, int Remnants) Balance(int level) =>
        BalanceRows.TryGetValue(Math.Clamp(level, 1, 100), out var row) ? row : (Chests, Explosives, Remnants);

    /// <summary>
    /// Area-level artifact stack multiplier derived from <c>ExpeditionBalancePerLevel.__col11</c> (maps/campaign row,
    /// <c>__col1 == 0</c>), normalized to T1 white maps (level 68 = 18000 → 1.0×; Act 6 lvl 50 ≈ 0.68×, T6 lvl 73 ≈ 1.31×,
    /// T11 lvl 78 ≈ 1.75×, T16 lvl 83 ≈ 2.03×). Matches PoE's 3.15.0f–3.29 level scaling of artifact stack sizes.
    /// </summary>
    public static double ArtifactLevelScale(int level)
    {
        int clamped = Math.Clamp(level, 1, 83);
        if (ArtifactScaleRows.TryGetValue(clamped, out int value) && value > 0)
            return Math.Max(0.35, value / 18000.0);
        // Fallback linear curve if ExpeditionBalancePerLevel is absent in a synthetic test.
        return Math.Max(0.35, (clamped <= 68 ? 0.35 + 0.65 * clamped / 68.0 : 1.0 + 1.03 * (clamped - 68) / 15.0));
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

    /// <summary>The remnant's model [data: <c>ExpeditionRelics</c> <c>CommonRemnant</c>'s <c>AOFile</c>; capture: all 13
    /// remnant creates name it in their Animated component].</summary>
    public static string RelicAo { get; private set; } = "";

    /// <summary>The TerrainPlugins id of ExpeditionPlugin [data: <c>__col1</c>, 0x086a], null without the table.</summary>
    public static ushort? PluginId { get; private set; }

    /// <summary>The Rulesets row of ExpeditionRules [data: row 116], null without the table.</summary>
    public static byte? RulesetRow { get; private set; }

    /// <summary>The ExpeditionPlugin state of an encounter of this faction: byte 0 is the ExpeditionFactions row shifted
    /// left by two, with bits 0 and 1 clear for the plain encounter row [capture: the Faction2 maps' 0x1d sends
    /// <c>04 00</c>]; see LevelGenerator.LeaguePluginFeature.</summary>
    public static byte[] PluginState(int faction) => [(byte)(faction << 2), 0x00];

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

    internal static IReadOnlySet<string> RelicTags(string areaId)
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
        if (selected is not { } relicArea) return DefaultRelicTags;

        var result = new HashSet<string>(DefaultRelicTags, StringComparer.Ordinal);
        foreach (int index in relicArea.Ints("Tags"))
            if (index >= 0 && index < tags.Count && tags[index].TextOrNull("Id") is { Length: > 0 } id)
                result.Add(id);
        return result;
    }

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

    /// <summary>Every MonsterVarieties row an encounter of this faction can raise, for the 0x20 monster types.</summary>
    public static IReadOnlyList<int> VarietiesOf(string factionId) =>
        [.. RegularPacks.Concat(ElitePacks(factionId)).SelectMany(p => p.Members).Select(m => m.Variety).Distinct()];

    static Dictionary<string, IReadOnlyList<Pack>> ElitePackRows = [];

    /// <summary>An Expedition faction leader's NPCs row and <c>NPCTextAudio</c> rows for approach, detonation, and completion.</summary>
    public sealed record FactionVoice(ushort NpcRow, ushort[] Approach, ushort[] Detonate, ushort[] Complete);

    /// <summary>Faction leader voice lines keyed by <c>ExpeditionFactions.Id</c>, resolved by Id from client tables.</summary>
    public static IReadOnlyDictionary<string, FactionVoice> FactionVoices { get; private set; } =
        new Dictionary<string, FactionVoice>(StringComparer.Ordinal);

    /// <summary>The WorldAreas Id of an area's HASH16 (what a new instance's request names), null for none.</summary>
    public static string? AreaId(ushort hash) => AreaIds.GetValueOrDefault(hash);

    static Dictionary<ushort, string> AreaIds = [];
    static Dictionary<int, (int, int, int)> BalanceRows = [];
    static Dictionary<int, int> ArtifactScaleRows = [];
    static Dictionary<string, (IReadOnlyList<string>, StateMachineData?)> ObjectTypeRows = [];
    static HashSet<string> ChestPathRows = [];

    static readonly HashSet<string> ArmourClasses = new(StringComparer.Ordinal) { "Body Armour", "Helmet", "Gloves", "Boots", "Shield" };
    static readonly HashSet<string> JewelleryClasses = new(StringComparer.Ordinal) { "Ring", "Amulet", "Belt" };

    /// <summary>Cached per-catalog reward base-type pools so chest drop rolling performs only O(1) array indexing.</summary>
    public sealed class RewardPools
    {
        public ItemCatalog.BaseType?[][] Artifacts { get; }
        public ItemCatalog.BaseType?[] Rerolls { get; }
        public ItemCatalog.BaseType? StackedDeck { get; }
        public ItemCatalog.BaseType? DeliriumSplinter { get; }
        public ItemCatalog.BaseType? RitualSplinter { get; }
        public ItemCatalog.BaseType[] Incubators { get; }
        public ItemCatalog.BaseType[] Essences { get; }
        public ItemCatalog.BaseType[] Fossils { get; }
        public ItemCatalog.BaseType[] BlightOils { get; }
        public ItemCatalog.BaseType[] BreachSplinters { get; }
        public ItemCatalog.BaseType[] LegionSplinters { get; }
        public ItemCatalog.BaseType[] AtziriFragments { get; }
        public ItemCatalog.BaseType[] Catalysts { get; }
        public ItemCatalog.BaseType[] HeistContracts { get; }
        public ItemCatalog.BaseType[] AbyssJewels { get; }
        public ItemCatalog.BaseType[] Talismans { get; }
        public ItemCatalog.BaseType[] Armour { get; }
        public ItemCatalog.BaseType[] Jewellery { get; }
        public ItemCatalog.BaseType[] Weapons { get; }
        public ItemCatalog.BaseType[] Equipment { get; }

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

            var incubators = new List<ItemCatalog.BaseType>();
            var essences = new List<ItemCatalog.BaseType>();
            var fossils = new List<ItemCatalog.BaseType>();
            var oils = new List<ItemCatalog.BaseType>();
            var breach = new List<ItemCatalog.BaseType>();
            var legion = new List<ItemCatalog.BaseType>();
            var atziri = new List<ItemCatalog.BaseType>();
            var catalysts = new List<ItemCatalog.BaseType>();
            var heist = new List<ItemCatalog.BaseType>();
            var abyss = new List<ItemCatalog.BaseType>();
            var talismans = new List<ItemCatalog.BaseType>();
            var armour = new List<ItemCatalog.BaseType>();
            var jewellery = new List<ItemCatalog.BaseType>();
            var weapons = new List<ItemCatalog.BaseType>();
            var equipment = new List<ItemCatalog.BaseType>();

            foreach (var t in catalog.All)
            {
                if (!t.Supported) continue;
                if (t.Class == "IncubatorStackable") incubators.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal)
                    && !t.Name.StartsWith("Deafening ", StringComparison.Ordinal)) essences.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyDelveCrafting", StringComparison.Ordinal)) fossils.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/Mushrune", StringComparison.Ordinal)) oils.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyBreach", StringComparison.Ordinal)
                    && t.Id.EndsWith("Shard", StringComparison.Ordinal)) breach.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyLegion", StringComparison.Ordinal)
                    && t.Id.EndsWith("Shard", StringComparison.Ordinal)) legion.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/MapFragments/CurrencyVaalFragment1_", StringComparison.Ordinal)) atziri.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Currency/CurrencyJewelleryQuality", StringComparison.Ordinal)) catalysts.Add(t);
                else if (t.Class == "HeistContract" && !t.Id.Contains("QuestContracts", StringComparison.Ordinal)) heist.Add(t);
                else if (t.Class == "AbyssJewel") abyss.Add(t);
                else if (t.Id.StartsWith("Metadata/Items/Amulets/Talismans/Talisman", StringComparison.Ordinal)) talismans.Add(t);

                if (ItemDrops.Droppable(t) && ItemDrops.EquipmentClasses.Contains(t.Class))
                {
                    equipment.Add(t);
                    if (ArmourClasses.Contains(t.Class)) armour.Add(t);
                    else if (JewelleryClasses.Contains(t.Class)) jewellery.Add(t);
                    else if (t.Components.Contains("Weapon")) weapons.Add(t);
                }
            }

            Incubators = [.. incubators];
            Essences = [.. essences];
            Fossils = [.. fossils];
            BlightOils = [.. oils];
            BreachSplinters = [.. breach];
            LegionSplinters = [.. legion];
            AtziriFragments = [.. atziri];
            Catalysts = [.. catalysts];
            HeistContracts = [.. heist];
            AbyssJewels = [.. abyss];
            Talismans = [.. talismans];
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
        RelicAo = ClientTables.TableOrEmpty("ExpeditionRelics").FirstOrDefault(r => r.TextOrNull("Id") == "CommonRemnant")
            is { Table: not null } relic ? relic.TextOrNull("AOFile") ?? "" : "";
        PluginId = ClientTables.TableOrEmpty("TerrainPlugins").FirstOrDefault(r => r.TextOrNull("Id") == "ExpeditionPlugin")
            is { Table: not null } plugin && plugin.IntOrNull("__col1") is int id ? (ushort)id : null;
        RulesetRow = ClientTables.TableOrEmpty("Rulesets").FirstOrDefault(r => r.TextOrNull("Id") == "ExpeditionRules")
            is { Table: not null } ruleset && ruleset.Index <= byte.MaxValue ? (byte)ruleset.Index : null;
        var areaIds = new Dictionary<ushort, string>();
        foreach (var area in ClientTables.TableOrEmpty("WorldAreas"))
            if (area.IntOrNull("HASH16") is int hash && area.TextOrNull("Id") is { Length: > 0 } areaId) areaIds.TryAdd((ushort)hash, areaId);
        AreaIds = areaIds;
        (BalanceRows, ArtifactScaleRows) = BuildBalanceRows();
        ObjectTypeRows = BuildObjectTypeRows();
        ChestPathRows = BuildChestPathRows();
        RelicModPool = BuildRelicModPool();
        var packs = BuildPacks();
        RegularPacks = [.. packs.Where(p => System.Text.RegularExpressions.Regex.IsMatch(p.Id, "^expedition-fodder[1-5]$"))];
        ElitePackRows = FactionIds.ToDictionary(f => f, f => (IReadOnlyList<Pack>)[.. packs.Where(p =>
            p.Id.StartsWith($"expedition-{f.ToLowerInvariant()}-elite", StringComparison.Ordinal))]);
        FactionVoices = BuildFactionVoices();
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

    static (Dictionary<int, (int, int, int)>, Dictionary<int, int>) BuildBalanceRows()
    {
        var rows = new Dictionary<int, (int, int, int)>();
        var scales = new Dictionary<int, int>();
        foreach (var r in ClientTables.TableOrEmpty("ExpeditionBalancePerLevel"))
            if (r.IntOrNull("Level") is int level && (r.IntOrNull("__col1") ?? 1) == 0)
            {
                rows.TryAdd(level, (r.IntOrNull("__col2") ?? Chests, r.IntOrNull("__col4") ?? Explosives, r.IntOrNull("__col5") ?? Remnants));
                if (r.IntOrNull("__col11") is int col11) scales.TryAdd(level, col11);
            }
        return (rows, scales);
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
                && id.StartsWith("Metadata/Chests/LeaguesExpedition/LeagueFaction", StringComparison.Ordinal))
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
