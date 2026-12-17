using GameServer.Core;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

public static partial class BestiaryTables
{
    static readonly (uint Stat, string Family)[] Lures =
    [
        (Stat.MapAdditionalRedBeastFamilyWilds, "Mammals"),
        (Stat.MapAdditionalRedBeastFamilySands, "BirdsAndReptiles"),
        (Stat.MapAdditionalRedBeastFamilyCaverns, "InsectsAndArachnids"),
        (Stat.MapAdditionalRedBeastFamilyDeep, "SeaCreatures"),
    ];

    public sealed record CaptureDefinition(int Row, ushort Variety, int Group, string Family);
    static IReadOnlyDictionary<ushort, CaptureDefinition> captures = new Dictionary<ushort, CaptureDefinition>();
    static IReadOnlyDictionary<string, RedKind[]> lurePools = new Dictionary<string, RedKind[]>();
    public static RedKind? BlackMorrigan { get; private set; }
    public static CaptureDefinition? CaptureOf(ushort variety) => captures.GetValueOrDefault(variety);

    static IReadOnlyDictionary<string, int[]> familyMods = new Dictionary<string, int[]>();
    static IReadOnlyDictionary<int, int> groupSizes = new Dictionary<int, int>();
    public static IReadOnlyList<int> FamilyMods(string family) => familyMods.GetValueOrDefault(family) ?? [];

    static void LoadScarabData()
    {
        var families = ClientTables.TableOrEmpty("BestiaryFamilies");
        var tags = ClientTables.TableOrEmpty("Tags");
        var mods = ClientTables.TableOrEmpty("Mods").Where(m =>
            m.TextOrNull("Id")?.StartsWith("BestiaryMod", StringComparison.Ordinal) == true).ToArray();
        familyMods = families.Where(f => f.IntOrNull("TagsKey") is int t && t >= 0 && t < tags.Count)
            .ToDictionary(f => f.Text("Id") ?? "", f => mods.Where(m => m.Ints("SpawnWeight_TagsKeys").FirstOrDefault(-1) == f.Int("TagsKey")
                && m.Ints("SpawnWeight_Values").FirstOrDefault() > 0).Select(m => m.Index).ToArray());
        var groups = ClientTables.TableOrEmpty("BestiaryGroups");
        var found = new Dictionary<ushort, CaptureDefinition>();
        foreach (var row in ClientTables.TableOrEmpty("BestiaryCapturableMonsters"))
        {
            if (row.Bool("IsDisabled") || row.IntOrNull("MonsterVarietiesKey") is not int variety
                || variety < 0 || variety > ushort.MaxValue || row.IntOrNull("BestiaryGroupsKey") is not int group
                || group < 0 || group >= groups.Count) continue;
            int family = groups[group].IntOrNull("BestiaryFamiliesKey") ?? -1;
            if (family < 0 || family >= families.Count) continue;
            found.TryAdd((ushort)variety, new(row.Index, (ushort)variety, group, families[family].Text("Id") ?? ""));
        }
        captures = found;
        redPool = [.. redPool.Select(WithCapture)];
        groupSizes = redPool.Where(k => found.ContainsKey(k.Row)).GroupBy(k => found[k.Row].Group)
            .ToDictionary(g => g.Key, g => g.Count());
        lurePools = Lures.ToDictionary(l => l.Family, l => redPool.Where(k => k.Family == l.Family).ToArray());
        var special = ClientTables.TableOrEmpty("BestiaryEncounters").FirstOrDefault(r => r.TextOrNull("Id") == "AtlasMorriganBeast");
        BlackMorrigan = special.Table is not null && special.IntOrNull("MonsterVarietiesKey") is int key && key >= 0 && key < Monsters.All.Count
            && Monsters.All[key] is { Supported: true } varietyRow
            ? WithCapture(new(varietyRow.Id, (ushort)key, []) { Unique = true }) : null;

        RedKind WithCapture(RedKind kind) => found.TryGetValue(kind.Row, out var capture)
            ? kind with { Family = capture.Family, CapturableRow = capture.Row } : kind;
    }

    public static IReadOnlyList<RedKind> LurePool(string family) => lurePools.GetValueOrDefault(family) ?? [];

    public static bool ForcesEncounter(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.MapBestiaryLeague) > 0;

    public static Plan? PlanFor(string areaId, int level, Random random, IReadOnlyDictionary<uint, int> stats)
    {
        if (PlanForOrdinary(areaId, level, random, stats) is not { } ordinary) return null;
        var reds = ordinary.Reds.ToList();
        int extra = Math.Max(0, stats.GetValueOrDefault(Stat.MapAdditionalRedBeasts));
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.MapAdditionalRedBeastChancePct), 100, random))
            extra = (int)Math.Min(256, (long)extra + 1);
        Add(extra, redPool);
        foreach (var lure in Lures) Add(Math.Max(0, stats.GetValueOrDefault(lure.Stat)), LurePool(lure.Family));
        var yellow = ordinary.YellowPool.Count == 0 ? 0
            : Math.Clamp((long)ordinary.Yellow + stats.GetValueOrDefault(Stat.MapEinharMissionAdditionalYellows), 0, 256);
        int replace = stats.GetValueOrDefault(Stat.MapYellowBeastsReplacedByRedBeastsChancePct);
        if (replace > 0 && yellow > 0)
        {
            var eligible = redPool.Where(k => k.MinLevel <= level && !k.Unique).ToArray();
            for (long i = yellow; i > 0 && eligible.Length > 0 && reds.Count < 256; i--)
                if (RandomRolls.Chance(replace, 100, random))
                {
                    reds.Add(DrawRed(eligible, random, stats));
                    yellow--;
                }
        }
        int pairChance = stats.GetValueOrDefault(Stat.MapRedBeastsSpawnedInPairsChancePct);
        if (pairChance > 0)
        {
            int initialCount = reds.Count;
            for (int i = 0; i < initialCount && reds.Count < 256; i++)
                if (!reds[i].Unique && RandomRolls.Chance(pairChance, 100, random))
                    reds.Add(reds[i]);
        }
        if (stats.GetValueOrDefault(Stat.MapBestiaryAreaContainsBlackMorrigan) > 0 && BlackMorrigan is { } morrigan)
            reds.Add(morrigan);
        return ordinary with { Reds = reds, Yellow = (int)yellow };

        void Add(int count, IReadOnlyList<RedKind> pool)
        {
            if (count <= 0 || pool.Count == 0) return;
            if (level < MinHarvestLevel)
                pool = [.. pool.Where(k => !k.Harvest)];
            if (pool.Count == 0) return;
            // Bound invalid/custom area stats; all catalog scarab combinations are far below this placement budget.
            int bounded = Math.Min(count, Math.Max(0, 256 - reds.Count));
            if (bounded < count) Console.WriteLine($"[bestiary] additional red-beast placement budget exceeded: requested {count}, placed {bounded}");
            for (int i = 0; i < bounded; i++) reds.Add(DrawRed(pool, random, stats));
        }
    }

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening || LeagueRow < 0
            || LeagueChances.Current.ChanceOf(opening.Area.Id, LeagueRow, alternate: false).Chance <= 0
            || MissionFor(opening.Area.Level) is null
            || redPool.Count == 0) return;
        foreach (var lure in Lures)
            if (opening.Mods.Get(lure.Stat) > 0 && LurePool(lure.Family).Count == 0) return;
        if (opening.Mods.Get(Stat.MapBestiaryAreaContainsBlackMorrigan) > 0 && BlackMorrigan is null) return;
        request.HandledContent.Add("Bestiary");
    }
}
