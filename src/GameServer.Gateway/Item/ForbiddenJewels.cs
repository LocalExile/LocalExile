using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Forbidden Flame (<c>PuzzlePieceCleansingFireUnique__1</c>, <c>unique_jewel_grants_notable_hash_part_1</c>) and
/// Forbidden Flesh (<c>PuzzlePieceGreatTangleUnique__1</c>, <c>…_part_2</c>): the stat is the PassiveSkillGraphId of the
/// ascendancy notable the pair allocates ("Allocates {0} if you have the matching modifier on …", passive_hash), and the
/// client derives "Requires Class" from that notable. The Mods row's value (1) names no node, so a new jewel rolls one
/// (3.29): any eligible notable of the class's ascendancies, the Scion's from the Ascendant's ascendancy-named options.
/// Excludes Reliquarian, Luminary, alternate class starts, unused notables, Tawhoa,
/// Forest's Strength (removed in 3.25), and not the hidden notables only the Uber Exarch and Uber Eater drop
/// (AscendancySpecialEldritch*, Harness the Void).
/// </summary>
public static class ForbiddenJewels
{
    public const string Flame = "Forbidden Flame", Flesh = "Forbidden Flesh";

    /// <summary>The character classes by Characters.dat row (Ascendancy.Character), as the variants name them.</summary>
    static readonly string[] Classes = ["Marauder", "Witch", "Scion", "Ranger", "Duelist", "Shadow", "Templar"];

    static readonly HashSet<string> Excluded = new(StringComparer.Ordinal)
    {
        "AscendancyChieftan12",
    };

    static IReadOnlyDictionary<string, IReadOnlyList<int>> byClass = new Dictionary<string, IReadOnlyList<int>>();
    static IReadOnlyDictionary<string, IReadOnlyList<int>> uberByClass = new Dictionary<string, IReadOnlyList<int>>();
    static IReadOnlyDictionary<int, int> classRowOf = new Dictionary<int, int>();
    static IReadOnlyDictionary<int, string> nameOf = new Dictionary<int, string>();

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens): each class's
    /// eligible notables and each notable's class.</summary>
    public static void LoadGameData()
    {
        var (normal, uber, names) = Load();
        classRowOf = normal.Concat(uber)
            .SelectMany(p => p.Value.Select(g => (Graph: g, Row: Array.FindIndex(Classes,
                c => c.Equals(p.Key, StringComparison.OrdinalIgnoreCase)))))
            .GroupBy(x => x.Graph).ToDictionary(g => g.Key, g => g.First().Row);
        byClass = normal;
        uberByClass = uber;
        nameOf = names;
    }

    public static bool Is(string uniqueName) => uniqueName is Flame or Flesh;

    public static bool IsClass(string name) => Classes.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The selectable name variants of a Forbidden jewel: each class, the Uber pool and Uber per class.</summary>
    public static IReadOnlyList<string> VariantNames() =>
        [.. Classes, "Uber", .. Classes.Select(c => "Uber " + c)];

    public static bool IsUberVariant(string name, out string? className)
    {
        className = null;
        if (name.Equals("Uber", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("Uber ", StringComparison.OrdinalIgnoreCase))
        {
            string candidate = name["Uber ".Length..].Trim();
            if (IsClass(candidate))
            {
                className = candidate;
                return true;
            }
        }
        return false;
    }

    static (IReadOnlyDictionary<string, IReadOnlyList<int>> Normal, IReadOnlyDictionary<string, IReadOnlyList<int>> Uber,
        IReadOnlyDictionary<int, string> Names) Load()
    {
        var classOf = new Dictionary<int, string>();
        var names = new Dictionary<int, string>();
        foreach (var row in ClientTables.TableOrEmpty("Ascendancy"))
            if (row.Text("Id") is { } id && id is not ("Reliquarian" or "Luminary")
                && row.IntOrNull("Character") is int character && character >= 0 && character < Classes.Length)
                classOf[row.Index] = Classes[character];
        var activeGraph0 = new HashSet<int>();
        if (PassiveGraphs.Available)
            foreach (var row in PassiveGraphs.Nodes(AscendancyCatalog.NormalGraph))
                if (row.IntOrNull("id") is int nodeId)
                    activeGraph0.Add(nodeId);
        var normal = Classes.ToDictionary(c => c, _ => new List<int>(), StringComparer.OrdinalIgnoreCase);
        var uber = Classes.ToDictionary(c => c, _ => new List<int>(), StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("PassiveSkills"))
        {
            if (row.IntOrNull("AscendancyKey") is not int ascendancy || !classOf.TryGetValue(ascendancy, out var cls)) continue;
            string id = row.Text("Id") ?? "", name = row.Text("Name") ?? "";
            if (row.Bool("IsAscendancyStartingNode") || Excluded.Contains(id) || name.Length == 0 || name.StartsWith('[')
                || id.StartsWith("AscendancyCustom", StringComparison.Ordinal)
                || row.Ints("Stats").Contains((int)Stat.DisplayCanTakeCharacterStartPoint - 1)) continue;
            if (row.IntOrNull("PassiveSkillGraphId") is not (int graph and > 0)) continue;
            names.TryAdd(graph, name);
            bool inActiveTree = activeGraph0.Count == 0 || activeGraph0.Contains(graph);
            bool isUber = id == "AscendancyTrickster14"
                || (id.StartsWith("AscendancySpecialEldritch", StringComparison.Ordinal) && !inActiveTree);
            if (isUber)
            {
                uber[cls].Add(graph);
                continue;
            }
            if (!inActiveTree) continue;
            bool pick = cls == "Scion"
                ? row.Bool("IsMultipleChoiceOption") || row.Bool("IsNotable") && !row.Bool("IsMultipleChoice")
                : row.Bool("IsNotable") && !row.Bool("IsMultipleChoice");
            if (pick) normal[cls].Add(graph);
        }
        return (
            normal.ToDictionary(p => p.Key, p => (IReadOnlyList<int>)p.Value, StringComparer.OrdinalIgnoreCase),
            uber.ToDictionary(p => p.Key, p => (IReadOnlyList<int>)p.Value, StringComparer.OrdinalIgnoreCase),
            names);
    }

    static string[] ClassesFor(IReadOnlyDictionary<string, IReadOnlyList<int>> notables, string? className) =>
        className is not null && notables.ContainsKey(className) ? [className]
            : notables.Where(p => p.Value.Count > 0).Select(p => p.Key).ToArray();

    static int? RollFrom(IReadOnlyDictionary<string, IReadOnlyList<int>> notables, string? className, Random random)
    {
        var classes = ClassesFor(notables, className);
        if (classes.Length == 0) return null;
        var pool = notables[classes[random.Next(classes.Length)]];
        return pool.Count == 0 ? null : pool[random.Next(pool.Count)];
    }

    /// <summary>Every notable the jewel for <paramref name="variant"/> (a class, "Uber", "Uber" and a class, or null for
    /// any class) can roll, with the notable's name and relative draw weight. A class-specific jewel weights every
    /// notable equally; without a class each class has equal total weight (class picked uniformly, then a notable in
    /// it uniformly), so an option's weight is 1/classSize summed over classes that hold its graph.</summary>
    public static IReadOnlyList<(int Graph, string Name, double Weight)> RollOptions(string? variant)
    {
        bool uber = false;
        string? className = null;
        if (variant is not null) uber = IsUberVariant(variant, out className);
        var notables = uber ? uberByClass : byClass;
        var classes = ClassesFor(notables, uber ? className : variant).Where(cls => notables[cls].Count > 0).ToArray();
        var result = new List<(int Graph, string Name, double Weight)>();
        var indexOf = new Dictionary<int, int>();
        var weights = new List<double>();
        foreach (string cls in classes)
        {
            int count = notables[cls].Count;
            var seen = new HashSet<int>();
            foreach (int graph in notables[cls])
            {
                if (!seen.Add(graph)) continue;
                double weight = classes.Length <= 1 ? 1.0 : 1.0 / count;
                if (!indexOf.TryGetValue(graph, out int at))
                {
                    indexOf[graph] = result.Count;
                    result.Add((graph, nameOf.GetValueOrDefault(graph, graph.ToString()), 0));
                    weights.Add(0);
                    at = weights.Count - 1;
                }
                weights[at] += weight;
            }
        }
        for (int i = 0; i < result.Count; i++)
            result[i] = result[i] with { Weight = weights[i] };
        return result;
    }

    /// <summary>A notable for a new jewel: of <paramref name="className"/> when given, else of a random class (each
    /// class equally likely, then each of its notables).</summary>
    public static int? Roll(string? className, Random random) => RollFrom(byClass, className, random);

    /// <summary>An Uber Eldritch notable for a new jewel (Drop from Uber Eater of Worlds / Uber Searing Exarch):
    /// of <paramref name="className"/> when given, else of a random class that has Uber notables.</summary>
    public static int? RollUber(string? className, Random random) => RollFrom(uberByClass, className, random);

    /// <summary>The Characters.dat row of the class whose ascendancy holds <paramref name="graph"/>; null for a node no
    /// Forbidden jewel can grant.</summary>
    public static int? ClassRowOf(int graph) => classRowOf.TryGetValue(graph, out int row) ? row : null;

    /// <summary>A socketed jewel's half of the pair: Flame (part 1) or Flesh (part 2) and the notable's graph id, or
    /// null when the item carries neither stat (or only the Mods row's unrolled placeholder).</summary>
    public static (bool Flame, int Graph)? Read(Item item, ModCatalog catalog)
    {
        if (!item.Identified) return null;
        foreach (var mod in item.Mods)
            if (catalog.ByHash(mod.Hash) is { Stats.Count: > 0 } row && mod.Values.Count > 0 && mod.Values[0] > 1)
            {
                if (row.Stats[0].Id == Stat.UniqueJewelGrantsNotableHashPart1) return (true, mod.Values[0]);
                if (row.Stats[0].Id == Stat.UniqueJewelGrantsNotableHashPart2) return (false, mod.Values[0]);
            }
        return null;
    }

    /// <summary>The notable a character's socketed Forbidden pair allocates: a Flame and a Flesh with the same notable,
    /// of the character's class (<paramref name="classRow"/>, Characters.dat), not already allocated. Null otherwise.</summary>
    public static ushort? Granted(IEnumerable<Item> socketed, ModCatalog catalog, int classRow, IReadOnlySet<ushort> allocated)
    {
        var halves = socketed.Select(i => Read(i, catalog)).OfType<(bool Flame, int Graph)>().ToList();
        foreach (var flame in halves.Where(h => h.Flame))
            if (halves.Any(h => !h.Flame && h.Graph == flame.Graph) && flame.Graph is > 0 and <= ushort.MaxValue
                && ClassRowOf(flame.Graph) == classRow && !allocated.Contains((ushort)flame.Graph))
                return (ushort)flame.Graph;
        return null;
    }

    /// <summary>The jewel's mods with its notable rolled in place of the Mods row's placeholder.</summary>
    public static void Apply(List<ItemMod> mods, ModCatalog catalog, string? className, Random random)
    {
        for (int i = 0; i < mods.Count; i++)
        {
            if (catalog.ByHash(mods[i].Hash) is not { } mod || mod.Stats.Count == 0
                || mod.Stats[0].Id is not (Stat.UniqueJewelGrantsNotableHashPart1 or Stat.UniqueJewelGrantsNotableHashPart2)) continue;
            int? rolled = className is not null && IsUberVariant(className, out var uberClass)
                ? RollUber(uberClass, random)
                : Roll(className, random);
            if (rolled is int graph)
                mods[i] = mods[i] with { Values = [graph, .. mods[i].Values.Skip(1)] };
        }
    }
}
