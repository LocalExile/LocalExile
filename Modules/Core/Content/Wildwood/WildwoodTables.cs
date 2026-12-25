using GameServer.Core;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Wildwood;

/// <summary>
/// Read-only lookup tables for the Viridian Wildwood built from <c>ClientTables</c>, <c>Monsters</c>, and <c>Items</c>.
/// Strictly excludes 3.23 NPC rooms (<c>__col5 != 0</c>, rows 0–2) and King in the Mists rooms (rows 20–21) from core 3.29 rolls.
/// </summary>
public static class WildwoodTables
{
    public sealed record FeatureRoom(byte Row, int DustColor, string ArmPath, string ExtraTags, bool IsNpc, bool IsBoss);

    public sealed record BuffSpec(
        string TemplateId,
        ushort BuffRow,
        ushort VisualRow,
        string Name,
        IReadOnlyList<(uint StatKey, int Value)> Stats,
        IReadOnlyList<(uint StatKey, int Value)> HardmodeStats,
        string? AltarType = null);

    public static ushort? PluginId { get; private set; }
    public static byte? RulesetRow { get; private set; }
    public static int LeagueRow { get; private set; } = -1;
    public static ushort WildwoodAreaHash { get; private set; }
    public static int WildwoodWorldAreaRow { get; private set; } = -1;

    public static IReadOnlyList<FeatureRoom> AllFeatureRooms { get; private set; } = [];
    public static IReadOnlyList<FeatureRoom> CoreFeatureRooms { get; private set; } = [];
    public static IReadOnlyDictionary<byte, FeatureRoom> FeatureRoomByRow { get; private set; } = new Dictionary<byte, FeatureRoom>();
    public static IReadOnlyDictionary<string, FeatureRoom> FeatureRoomByPath { get; private set; } = new Dictionary<string, FeatureRoom>(StringComparer.OrdinalIgnoreCase);

    public static ushort DarknessDebuffRow { get; private set; } = 2328;
    public static ushort DarknessDebuffVisual { get; private set; } = 2080;

    public static IReadOnlyList<BuffSpec> EffigyBuffs { get; private set; } = [];
    public static IReadOnlyList<BuffSpec> ProcessionBuffs { get; private set; } = [];

    public static IReadOnlyList<MonsterCatalog.Variety> WildMonsters { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> VividMonsters { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> PrimalMonsters { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> NeutralMonsters { get; private set; } = [];
    public static MonsterCatalog.Variety? BlackMorrigan { get; private set; }
    public static IReadOnlyList<MonsterCatalog.Variety> SaplingBosses { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> ClearingMinibosses { get; private set; } = [];

    public static IReadOnlyList<ItemCatalog.BaseType> OmenTypes { get; private set; } = [];

    /// <summary>Uniques exclusive to Wildwood-native monsters in PoE 3.25–3.29.</summary>
    public static readonly string[] NativeUniqueNames =
    [
        "The Trickster's Smile",
        "The Flawed Refuge",
        "Nametaker",
    ];

    static readonly string[] WildMonsterIds =
    [
        "Metadata/Monsters/LeagueAzmeri/CrazedCannibalPicts/PictFemaleBow",
        "Metadata/Monsters/LeagueAzmeri/CrazedCannibalPicts/PictFemaleDaggerDagger",
        "Metadata/Monsters/LeagueAzmeri/CrazedCannibalPicts/PictFemaleStaff__",
        "Metadata/Monsters/LeagueAzmeri/CrazedCannibalPicts/PictMaleAxe_",
        "Metadata/Monsters/LeagueAzmeri/CrazedCannibalPicts/PictBigMale",
        "Metadata/Monsters/LeagueAzmeri/PitifulFabrication01",
        "Metadata/Monsters/LeagueAzmeri/PitifulFabrication02",
        "Metadata/Monsters/LeagueAzmeri/PitifulFabrication03",
    ];

    static readonly string[] VividMonsterIds =
    [
        "Metadata/Monsters/LeagueAzmeri/FallenGods/FallenStag",
        "Metadata/Monsters/LeagueAzmeri/FallenGods/FallenHooks__",
        "Metadata/Monsters/LeagueAzmeri/FallenGods/FallenSplit",
        "Metadata/Monsters/LeagueAzmeri/TwigMonster",
        "Metadata/Monsters/LeagueAzmeri/TendrilSentinel_",
        "Metadata/Monsters/LeagueAzmeri/RootedMonsters/RootedGuy04",
        "Metadata/Monsters/LeagueAzmeri/FungusZombie",
    ];

    static readonly string[] PrimalMonsterIds =
    [
        "Metadata/Monsters/LeagueAzmeri/Gruthkul/GruthkulDropBear",
        "Metadata/Monsters/LeagueAzmeri/Gruthkul/GruthkulHulk",
        "Metadata/Monsters/LeagueAzmeri/Gruthkul/GruthkulMonkey",
        "Metadata/Monsters/LeagueAzmeri/Gruthkul/GruthkulRootSpider",
        "Metadata/Monsters/LeagueAzmeri/CaveDweller",
        "Metadata/Monsters/LeagueAzmeri/PrimordialMonster3",
    ];

    static readonly string[] NeutralMonsterIds =
    [
        "Metadata/Monsters/LeagueAzmeri/Werewolves/Werewolf",
        "Metadata/Monsters/LeagueAzmeri/Werewolves/Wolf",
        "Metadata/Monsters/LeagueAzmeri/Spiders/MeleeSpider",
        "Metadata/Monsters/LeagueAzmeri/Spiders/BlackStrider_",
        "Metadata/Monsters/LeagueAzmeri/PlagueSwarm",
    ];

    static readonly string[] SaplingBossIds =
    [
        "Metadata/Monsters/LeagueAzmeri/IcedSaplingFiendBoss",
        "Metadata/Monsters/LeagueAzmeri/IcedSaplingTricksterBoss",
        "Metadata/Monsters/LeagueAzmeri/IcedSaplingHunterBoss",
    ];

    static readonly string[] MinibossIds =
    [
        "Metadata/Monsters/LeagueAzmeri/BansheeRemake/Screecher",
        "Metadata/Monsters/LeagueAzmeri/BeehiveBehemoth",
        "Metadata/Monsters/LeagueAzmeri/CarnivorousPlantEater",
    ];

    static readonly (string Template, string? HardmodeTemplate, string AltarType)[] ProcessionTemplates =
    [
        ("AzmeriAltarBat", null, "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarBat"),
        ("AzmeriAltarBear", "AzmeriAltarBearHardMode", "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarBear"),
        ("AzmeriAltarCat", null, "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarCat"),
        ("AzmeriAltarCrow", null, "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarCrow"),
        ("AzmeriAltarDeer", "AzmeriAltarDeerHardMode", "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarDeer"),
        ("AzmeriAltarLemur", "AzmeriAltarLemurHardMode", "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarLemur"),
        ("AzmeriAltarRabbit", null, "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarRabbit"),
        ("AzmeriAltarRaccoon", "AzmeriAltarRaccoonHardMode", "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarRaccoon"),
        ("AzmeriAltarRat", null, "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarRat"),
        ("AzmeriAltarToad", null, "Metadata/MiscellaneousObjects/Azmeri/SacrificeAltarObjects/AzmeriSacrificeAltarToad"),
    ];

    static readonly string[] EffigyTemplateIds =
    [
        "AzmeriEffigyBuffExperience",
        "AzmeriEffigyBuffMagicFind",
        "AzmeriEffigyBuffGodMode",
    ];

    static Dictionary<ushort, string> AreaIdByHash = [];

    public static string? AreaId(ushort hash) => AreaIdByHash.GetValueOrDefault(hash);

    public static void LoadGameData()
    {
        // Plugin & ruleset ids
        PluginId = ClientTables.TableOrEmpty("TerrainPlugins")
            .Where(r => r.TextOrNull("Id") == AzmeriGeneration.PluginId)
            .Select(r => (ushort?)(r.IntOrNull("__col1") ?? AzmeriGeneration.PluginCode))
            .FirstOrDefault() ?? AzmeriGeneration.PluginCode;

        RulesetRow = ClientTables.TableOrEmpty("Rulesets")
            .Where(r => r.TextOrNull("Id") == "AzmeriRules")
            .Select(r => (byte?)r.Index)
            .FirstOrDefault() ?? AzmeriRuleset.RulesetRow;

        LeagueRow = ClientTables.TableOrEmpty("CoreLeagues")
            .Where(r => r.TextOrNull("Id") == "Azmeri")
            .Select(r => r.Index)
            .DefaultIfEmpty(-1)
            .First();

        var areas = new Dictionary<ushort, string>();
        WildwoodAreaHash = 0;
        WildwoodWorldAreaRow = -1;
        foreach (var row in ClientTables.TableOrEmpty("WorldAreas"))
        {
            string? id = row.TextOrNull("Id");
            int? h = row.IntOrNull("HASH16");
            if (!string.IsNullOrEmpty(id) && h is >= 0 and <= ushort.MaxValue)
            {
                areas[(ushort)h] = id;
                if (id == AzmeriGeneration.AreaId)
                {
                    WildwoodAreaHash = (ushort)h;
                    WildwoodWorldAreaRow = row.Index;
                }
            }
        }
        AreaIdByHash = areas;

        // AzmeriFeatureRooms
        var allRooms = new List<FeatureRoom>();
        var coreRooms = new List<FeatureRoom>();
        var byRow = new Dictionary<byte, FeatureRoom>();
        var byPath = new Dictionary<string, FeatureRoom>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("AzmeriFeatureRooms"))
        {
            if (row.Index is < 0 or > byte.MaxValue) continue;
            string arm = row.TextOrNull("__col2") ?? "";
            if (string.IsNullOrWhiteSpace(arm)) continue;
            int color = row.IntOrNull("__col0") ?? 0;
            string extra = row.TextOrNull("__col3") ?? "";
            bool isNpc = (row.IntOrNull("__col5") ?? 0) != 0;
            bool isBoss = row.Index is 20 or 21 || arm.Contains("clearing_boss_", StringComparison.OrdinalIgnoreCase)
                || arm.Contains("clearing_finalboss_", StringComparison.OrdinalIgnoreCase);
            var fr = new FeatureRoom((byte)row.Index, color, arm, extra, isNpc, isBoss);
            allRooms.Add(fr);
            byRow[fr.Row] = fr;
            byPath[fr.ArmPath] = fr;
            if (!isNpc && !isBoss) coreRooms.Add(fr);
        }
        AllFeatureRooms = allRooms;
        CoreFeatureRooms = coreRooms;
        FeatureRoomByRow = byRow;
        FeatureRoomByPath = byPath;

        // BuffDefinitions & BuffTemplates
        var buffDefs = ClientTables.TableOrEmpty("BuffDefinitions").ToDictionary(r => r.Index);
        var templatesById = new Dictionary<string, ClientRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("BuffTemplates"))
            if (row.TextOrNull("Id") is { Length: > 0 } tid) templatesById[tid] = row;

        if (buffDefs.Values.FirstOrDefault(r => r.TextOrNull("Id") == "azmeri_darkness_debuff") is { } darkDef)
        {
            DarknessDebuffRow = (ushort)darkDef.Index;
            DarknessDebuffVisual = (ushort)(darkDef.IntOrNull("BuffVisualsKey") ?? 2080);
        }

        EffigyBuffs = [.. EffigyTemplateIds
            .Select(id => LoadBuffSpec(id, null, null, templatesById, buffDefs))
            .OfType<BuffSpec>()];

        ProcessionBuffs = [.. ProcessionTemplates
            .Select(t => LoadBuffSpec(t.Template, t.HardmodeTemplate, t.AltarType, templatesById, buffDefs))
            .OfType<BuffSpec>()];

        // Native Wildwood monsters
        WildMonsters = ResolveMonsters(WildMonsterIds);
        VividMonsters = ResolveMonsters(VividMonsterIds);
        PrimalMonsters = ResolveMonsters(PrimalMonsterIds);
        NeutralMonsters = ResolveMonsters(NeutralMonsterIds);
        BlackMorrigan = Monsters.Find("Metadata/Monsters/LeagueAzmeri/GullGoliath_") is { Supported: true } morrigan ? morrigan : null;
        SaplingBosses = ResolveMonsters(SaplingBossIds);
        ClearingMinibosses = ResolveMonsters(MinibossIds);

        // Omen items for Omen Cairns
        OmenTypes = [.. Items.All.Where(t => t.Supported
            && t.Id.StartsWith("Metadata/Items/Currency/AncestralOmen", StringComparison.OrdinalIgnoreCase)
            && !ItemDrops.IsRetired(t.Id))];
    }

    static List<MonsterCatalog.Variety> ResolveMonsters(string[] ids)
    {
        if (Monsters is null) return [];
        var list = new List<MonsterCatalog.Variety>(ids.Length);
        foreach (string id in ids)
            if (Monsters.Find(id) is { Supported: true } v) list.Add(v);
        return list;
    }

    static BuffSpec? LoadBuffSpec(
        string templateId,
        string? hardmodeTemplateId,
        string? altarType,
        Dictionary<string, ClientRow> templatesById,
        Dictionary<int, ClientRow> buffDefs)
    {
        if (!templatesById.TryGetValue(templateId, out var tpl)) return null;
        if (tpl.IntOrNull("BuffDefinitionsKey") is not int defRow || !buffDefs.TryGetValue(defRow, out var def)) return null;
        ushort visual = (ushort)(tpl.IntOrNull("BuffVisualsKey") ?? def.IntOrNull("BuffVisualsKey") ?? 0);
        string name = def.TextOrNull("Name") ?? templateId;
        var normalStats = ReadTemplateStats(tpl, def);
        var hmStats = hardmodeTemplateId is not null && templatesById.TryGetValue(hardmodeTemplateId, out var hmTpl)
            ? ReadTemplateStats(hmTpl, def)
            : normalStats;
        return new BuffSpec(templateId, (ushort)defRow, visual, name, normalStats, hmStats, altarType);
    }

    static List<(uint StatKey, int Value)> ReadTemplateStats(ClientRow template, ClientRow def)
    {
        var statRows = def.Ints("StatsKeys");
        var values = template.Ints("Buff_StatValues");
        var result = new List<(uint, int)>(Math.Min(statRows.Length, values.Length));
        for (int i = 0; i < statRows.Length && i < values.Length; i++)
        {
            if (statRows[i] >= 0 && values[i] != 0)
                result.Add(((uint)(statRows[i] + 1), values[i]));
        }
        return result;
    }

    /// <summary>Returns the themed native Wildwood monster pool for a dust color (0 neutral, 1 Wild, 2 Vivid, 3 Primal).</summary>
    public static IReadOnlyList<MonsterCatalog.Variety> PoolForColor(int dustColor) => dustColor switch
    {
        1 when WildMonsters.Count > 0 => WildMonsters,
        2 when VividMonsters.Count > 0 => VividMonsters,
        3 when PrimalMonsters.Count > 0 => PrimalMonsters,
        _ when NeutralMonsters.Count > 0 => NeutralMonsters,
        _ => WildMonsters.Count > 0 ? WildMonsters : VividMonsters.Count > 0 ? VividMonsters : PrimalMonsters,
    };

    /// <summary>True when a monster variety is native to the Viridian Wildwood (eligible for Wildwood-exclusive uniques).</summary>
    public static bool IsWildwoodMonster(string varietyId) =>
        varietyId.StartsWith("Metadata/Monsters/LeagueAzmeri/", StringComparison.OrdinalIgnoreCase);
}
