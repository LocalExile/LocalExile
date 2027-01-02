using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>The client's Beyond factions (BeyondFactions), their Scourge/Hellscape monster packs and bosses,
/// portal object types, Hellscape life scaling, and Tainted currency drop pool.</summary>
public static class BeyondCatalog
{
    public const string MonsterPrefix = "Metadata/Monsters/LeagueHellscape/";
    public const string SmallPortalType = "Metadata/Monsters/BeyondDemons/BeyondPortal1";
    public const string PackPortalType = "Metadata/Monsters/BeyondDemons/BeyondPortal2";
    public const string BossPortalType = "Metadata/Monsters/BeyondDemons/BeyondPortal3";

    /// <summary>One BeyondFactions row: its boss variety, faction-weight stat, Demonic Power boss buff, and packs.</summary>
    public sealed record Faction(
        int Row,
        string Id,
        string BossVariety,
        int BossVarietyRow,
        uint ChanceStat,
        ushort BossBuffRow,
        IReadOnlyList<(uint Stat, int Value)> BossBuffStats,
        IReadOnlyList<PackCatalog.Pack> FodderPacks,
        IReadOnlyList<PackCatalog.Pack> ElitePacks);

    /// <summary>Resolved portal type metadata for BeyondPortal1..3.</summary>
    public sealed record PortalSpec(string Type, IReadOnlyList<string> Components, byte TransitionableIndex, StateMachineData? StateMachine);

    // Weighted 3.29 Beyond Tainted currency pool (gated by BaseItemTypes.DropLevel <= monster level).
    static readonly (string Id, int Weight)[] TaintedPool =
    [
        ("Metadata/Items/Currency/CurrencyHellscapeArmourQuality", 30),
        ("Metadata/Items/Currency/CurrencyHellscapeWeaponQuality", 30),
        ("Metadata/Items/Currency/CurrencyHellscapeRerollSocketColours", 25),
        ("Metadata/Items/Currency/CurrencyHellscapeRerollSocketNumbers", 20),
        ("Metadata/Items/Currency/CurrencyHellscapeRerollSocketLinks", 12),
        ("Metadata/Items/Currency/CurrencyHellscapeRerollRare", 10),
        ("Metadata/Items/Currency/CurrencyHellscapeAddModToRare", 5),
        ("Metadata/Items/Currency/CurrencyHellscapeUpgradeToUnique", 4),
        ("Metadata/Items/Currency/CurrencyHellscapeUpgradeModTier", 2),
    ];

    static IReadOnlyList<Faction> Data = [];
    static int[] LifeScaling = [];
    static Dictionary<string, PortalSpec> Portals = new(StringComparer.Ordinal);
    static Dictionary<int, Faction> ByRows = [];
    static Dictionary<string, Faction> ByBoss = new(StringComparer.Ordinal);
    static HashSet<int> BossRows = [];

    public static void LoadGameData()
    {
        var data = Load();
        Data = data;
        ByRows = data.ToDictionary(f => f.Row);
        ByBoss = data.ToDictionary(f => f.BossVariety, StringComparer.Ordinal);
        BossRows = [.. data.Select(f => f.BossVarietyRow)];
        LifeScaling = LoadLifeScaling();
        Portals = LoadPortals();
        PortalFinals.Clear();
    }

    public static IReadOnlyList<Faction> All => Data;

    public static Faction? ByRow(int row) => ByRows.GetValueOrDefault(row);
    public static Faction? ByBossVariety(string? varietyId) => varietyId is not null ? ByBoss.GetValueOrDefault(varietyId) : null;
    public static bool IsBoss(MonsterCatalog.Variety? variety) => variety is not null && BossRows.Contains(variety.Row);

    /// <summary>Fast prefix check: all Beyond/Hellscape demon varieties sit under <see cref="MonsterPrefix"/>.</summary>
    public static bool IsBeyondVariety(string? varietyId) =>
        varietyId is not null && varietyId.StartsWith(MonsterPrefix, StringComparison.Ordinal);

    /// <summary>The BeyondFactions row (0 Demon, 1 Flesh, 2 Pale) of a Hellscape variety id, or -1.</summary>
    public static int FactionOfVariety(string? varietyId)
    {
        if (!IsBeyondVariety(varietyId)) return -1;
        if (varietyId!.Contains("/DemonFaction/", StringComparison.Ordinal)) return 0;
        if (varietyId.Contains("/FleshFaction/", StringComparison.Ordinal)) return 1;
        if (varietyId.Contains("/PaleFaction/", StringComparison.Ordinal)) return 2;
        return -1;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, int?> PortalFinals = new();

    /// <summary>A variety's own <c>monster_beyond_portal_chance_+%_final</c> (BreachReducedBeyondPortalChance -66 on Legion
    /// and Harvest monsters, ExpeditionReducedBeyondPortalChance -35), or null when its <c>monster_no_beyond_portal</c>
    /// (CannotSpawnBeyondPortals: Delve, Expedition, Ultimatum …) stops it opening portals at all.</summary>
    public static int? PortalChanceFinal(MonsterCatalog.Variety? variety) => variety is null ? 0
        : PortalFinals.GetOrAdd(variety.Row, _ =>
        {
            int final = 0;
            foreach (int row in variety.SpeciesModsOrEmpty)
                foreach (var stat in Program.Items.Mods.Row(row)?.Stats ?? [])
                    if (stat.Id == Stat.MonsterNoBeyondPortal && stat.Min > 0) return null;
                    else if (stat.Id == Stat.MonsterBeyondPortalChancePlusPctFinal) final += stat.Min;
            return final;
        });

    /// <summary>Portal object specification (components, Transitionable index, StateMachine) from client.db.</summary>
    public static PortalSpec? Portal(string type) => Portals.GetValueOrDefault(type);

    /// <summary>Picks one faction weighted by <c>max(0, 100 + stat(ChanceStat))</c> (uniform fallback if all zero).</summary>
    public static Faction? PickFaction(Func<uint, int> stat, Random random)
    {
        if (All.Count == 0) return null;
        var weights = new int[All.Count];
        int total = 0;
        for (int i = 0; i < All.Count; i++)
        {
            uint key = All[i].ChanceStat;
            weights[i] = Math.Max(0, 100 + (key == 0 ? 0 : stat(key)));
            total += weights[i];
        }
        if (total <= 0) return All[random.Next(All.Count)];
        int roll = random.Next(total);
        for (int i = 0; i < All.Count; i++)
            if ((roll -= weights[i]) < 0) return All[i];
        return All[^1];
    }

    /// <summary>Picks one weighted Tainted currency item eligible for <paramref name="level"/>.
    /// <paramref name="allowVolatileVaalOrb"/> admits the Volatile Vaal Orb only for Beyond bosses
    /// spawned in a Mirage.</summary>
    public static string? PickTainted(ItemCatalog items, int level, Random random) =>
        PickTainted(items, level, random, allowVolatileVaalOrb: false);

    public static string? PickTainted(ItemCatalog items, int level, Random random, bool allowVolatileVaalOrb)
    {
        // Fallback weight matches the world.db beyond_tainted_currency row's 25/525.5 share
        // relative to this compiled pool's 138 total weight.
        const int volatileWeight = 7;
        bool volatileEligible = allowVolatileVaalOrb
            && items.Find(VaalCorruption.VolatileOrb) is { Supported: true } volatileOrb
            && volatileOrb.DropLevel <= level;
        int total = volatileEligible ? volatileWeight : 0;
        for (int i = 0; i < TaintedPool.Length; i++)
            if (items.Find(TaintedPool[i].Id) is { Supported: true } t && t.DropLevel <= level)
                total += TaintedPool[i].Weight;
        if (total <= 0) return null;
        int roll = random.Next(total);
        if (volatileEligible)
        {
            if (roll < volatileWeight) return VaalCorruption.VolatileOrb;
            roll -= volatileWeight;
        }
        for (int i = 0; i < TaintedPool.Length; i++)
            if (items.Find(TaintedPool[i].Id) is { Supported: true } t && t.DropLevel <= level
                && (roll -= TaintedPool[i].Weight) < 0)
                return TaintedPool[i].Id;
        return null;
    }

    /// <summary>HellscapeLifeScalingPerLevel (AdditionalLifeScaling index 7, set by HellscapeMonsterBase.ot):
    /// +50% at level 1, +318% at 68, +378% at 83, +382% at 84+.</summary>
    public static int LifePct(int level)
    {
        var table = LifeScaling;
        return table.Length == 0 ? 0 : table[Math.Clamp(level, 1, table.Length) - 1];
    }

    /// <summary>Mandatory StateMachine overrides for LeagueHellscape monsters: <c>spawned = 1</c> prevents
    /// HellscapeMonsterBase.ot's client-side <c>SetRenderHeightOffset(-400/-300/-200)</c> from burying them underground;
    /// <c>souler_coasters = 0</c> clears Beidat's intro effect attachment.</summary>
    public static StateMachineData? StartStates(MonsterCatalog.Variety variety)
    {
        if (!IsBeyondVariety(variety.Id) || variety.StateMachine is not { } sm) return null;
        sm = sm.Set("spawned", 1);
        if (variety.Id.EndsWith("/HellscapePaleBoss", StringComparison.Ordinal))
            sm = sm.Set("souler_coasters", 0);
        return sm;
    }

    static IReadOnlyList<Faction> Load()
    {
        if (!ClientTables.Has("BeyondFactions")) return [];
        var buffTemplates = ClientTables.Has("BuffTemplates") ? ClientTables.Table("BuffTemplates") : null;
        var buffDefs = ClientTables.Has("BuffDefinitions") ? ClientTables.Table("BuffDefinitions") : null;
        var result = new List<Faction>();
        foreach (var row in ClientTables.Table("BeyondFactions"))
        {
            string id = row.Text("Id") ?? "";
            int bossRow = row.Int("Boss");
            if (Game.Monsters.Find(bossRow.ToString()) is not { Supported: true } boss) continue;
            uint chanceStat = row.IntOrNull("FactionChanceStat") is int statRow && statRow >= 0
                ? (uint)statRow + 1 : 0u;
            ushort buffRow = 0;
            var buffStats = new List<(uint Stat, int Value)>();
            if (buffTemplates is not null && buffDefs is not null
                && row.IntOrNull("BuffTemplate") is int templateRow && templateRow >= 0 && templateRow < buffTemplates.Count)
            {
                var tmpl = buffTemplates[templateRow];
                if (tmpl.IntOrNull("BuffDefinitionsKey") is int defRow && defRow >= 0 && defRow < buffDefs.Count)
                {
                    buffRow = (ushort)defRow;
                    var statKeys = buffDefs[defRow].Ints("StatsKeys");
                    var statVals = tmpl.Ints("Buff_StatValues");
                    for (int i = 0; i < statKeys.Length && i < statVals.Length; i++)
                    {
                        if (statKeys[i] >= 0) buffStats.Add(((uint)statKeys[i] + 1, statVals[i]));
                    }
                }
            }
            string slug = id.ToLowerInvariant();
            var fodder = new List<PackCatalog.Pack>();
            for (int i = 1; i <= 3; i++)
                if (Game.Packs.Find($"hellscape-{slug}-fodder{i}") is { } p && PackSupported(p)) fodder.Add(p);
            var elite = new List<PackCatalog.Pack>();
            for (int i = 1; i <= 2; i++)
                if (Game.Packs.Find($"hellscape-{slug}-elite{i}") is { } p && PackSupported(p)) elite.Add(p);
            result.Add(new(row.Index, id, boss.Id, boss.Row, chanceStat, buffRow, buffStats, fodder, elite));
        }
        return result;
    }

    static bool PackSupported(PackCatalog.Pack pack) =>
        pack.Entries.Any(e => Game.Monsters.Find(e.Variety.ToString()) is { Supported: true });

    static int[] LoadLifeScaling()
    {
        if (!ClientTables.Has("HellscapeLifeScalingPerLevel")) return [];
        var rows = ClientTables.Table("HellscapeLifeScalingPerLevel")
            .Select(r => (Level: r.Int("Level"), Life: r.Int("MoreLife")))
            .Where(r => r.Level >= 1).OrderBy(r => r.Level).ToArray();
        if (rows.Length == 0) return [];
        var table = new int[rows[^1].Level];
        foreach (var (level, life) in rows) table[level - 1] = life;
        return table;
    }

    static Dictionary<string, PortalSpec> LoadPortals()
    {
        var specs = new Dictionary<string, PortalSpec>(StringComparer.Ordinal);
        var shared = ObjectTypes.SharedStates();
        string[] paths = [SmallPortalType, PackPortalType, BossPortalType];
        var wanted = new HashSet<string>(paths, StringComparer.Ordinal);
        foreach (var (type, row) in ObjectTypes.All())
        {
            if (!wanted.Contains(type)) continue;
            var components = ObjectTypes.Components(row);
            var sm = components.Contains("StateMachine") ? ObjectTypes.StateMachine(row, shared) : null;
            int idx = QuestObject.TransitionableIndex(components);
            if (idx >= 0 && QuestObject.CanSerialize(components, sm is not null))
                specs[type] = new(type, components, (byte)idx, sm);
        }
        return specs;
    }
}
