using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// The Blood Altar's recipes (BestiaryRecipes, BestiaryRecipeComponent, BestiaryRecipeCategories) and which captured beasts a
/// recipe takes, matched as the 3.29.3c altar panel matches them so the server consumes the beasts the panel shows:
/// <list type="bullet">
/// <item>a component naming a capturable monster takes the first beast in the list of that monster (or of a variant whose
/// BestiaryCapturableMonstersKey names it) with at least its level and rarity (0x141f80980 → 0x141f803a0);</item>
/// <item>the recipe always takes four beasts: the named ones plus 4 − <c>__col9</c> more (BestiaryRecipes +0x4e, the count of
/// named components), first those matching the other components, then any beast that is not a red beast
/// (BestiaryCapturableMonsters <c>__col3</c>) and meets the first other component's rarity (0x141f80be0 → 0x141f80640).
/// The panel's choice among the fillers is not decoded: the lowest-level ones are taken [ESTIMATE].</item>
/// </list>
/// </summary>
public static class BestiaryRecipes
{
    /// <summary>One BestiaryRecipeComponent row; null columns ask nothing.</summary>
    public sealed record Component(int Row, string Id, int MinLevel, int? Family, int? Group, int? Mod, int? Capturable,
        int? Rarity, int? Genus)
    {
        public bool Named => Capturable is not null;
    }

    /// <summary>One BestiaryRecipes row: its category's Id, the client's game mode (1 the ordinary game, 2 Ruthless,
    /// 0 both), the named-component count (<c>__col9</c>) and the flask mod the flask recipes add.</summary>
    public sealed record Recipe(int Row, string Id, string Description, string Category, string CategoryText, int GameMode,
        int Named, IReadOnlyList<Component> Components, int? FlaskMod)
    {
        /// <summary>The panel's text for the recipe, as the client joins its category and description.</summary>
        public string Text => $"{CategoryText}: {Description}";

        public bool For(bool hardMode) => GameMode == 0 || GameMode == (hardMode ? 2 : 1);
    }

    /// <summary>The beasts every recipe takes (the panel's four slots).</summary>
    public const int BeastsPerRecipe = 4;

    sealed record Capturable(int Row, int Variety, int? Group, int? Genus, int? Parent, bool Red);

    static IReadOnlyList<Recipe> recipes = [];
    static Dictionary<int, Capturable> capturables = [];
    static Dictionary<int, int> familyOfGroup = [];
    static Dictionary<int, ushort> varietyHash = [];
    // BestiaryFamilies rows whose Id is "AnyCreature": the client's wildcard family (0x141f803a0 compares the Id).
    static HashSet<int> anyFamily = [];

    public static IReadOnlyList<Recipe> All => recipes;
    public static Recipe? Row(int row) => row >= 0 && row < recipes.Count && recipes[row].Row == row ? recipes[row]
        : recipes.FirstOrDefault(r => r.Row == row);

    /// <summary>A MonsterVarieties row's HASH16, the key the beast list sends; 0 when unknown.</summary>
    public static ushort VarietyHash(int varietyRow) => varietyHash.GetValueOrDefault(varietyRow);

    /// <summary>The BestiaryCapturableMonsters row's red-beast flag.</summary>
    public static bool IsRed(int capturableRow) => capturables.TryGetValue(capturableRow, out var c) && c.Red;

    /// <summary>Whether a recipe's species bit is unlocked: every component naming a BestiaryCapturableMonsters row
    /// must be in the captured species directly or through a child variant whose parent chain names that row.</summary>
    public static bool UnlockedBySpecies(Recipe recipe, IReadOnlyCollection<int> species)
    {
        bool Has(int wanted)
        {
            foreach (int row in species)
            {
                int current = row;
                for (int depth = 0; depth < 8; depth++)
                {
                    if (current == wanted) return true;
                    if (!capturables.TryGetValue(current, out var c) || c.Parent is not int parent || parent < 0) break;
                    current = parent;
                }
            }
            return false;
        }
        return recipe.Components.Where(c => c.Capturable is not null).All(c => Has(c.Capturable!.Value));
    }

    public static void LoadGameData()
    {
        varietyHash = [];
        foreach (var r in ClientTables.TableOrEmpty("MonsterVarieties"))
            if (r.IntOrNull("HASH16") is int h and > 0 and <= ushort.MaxValue) varietyHash[r.Index] = (ushort)h;
        anyFamily = [.. ClientTables.TableOrEmpty("BestiaryFamilies").Where(r => r.TextOrNull("Id") == "AnyCreature").Select(r => r.Index)];
        familyOfGroup = [];
        foreach (var r in ClientTables.TableOrEmpty("BestiaryGroups"))
            if (r.IntOrNull("BestiaryFamiliesKey") is int f) familyOfGroup[r.Index] = f;
        var genusGroup = new Dictionary<int, int>();
        foreach (var r in ClientTables.TableOrEmpty("BestiaryGenus"))
            if (r.IntOrNull("BestiaryGroupsKey") is int g) genusGroup[r.Index] = g;
        capturables = [];
        foreach (var r in ClientTables.TableOrEmpty("BestiaryCapturableMonsters"))
        {
            int? genus = r.IntOrNull("BestiaryGenusKey");
            int? group = r.IntOrNull("BestiaryGroupsKey") ?? (genus is int gn && genusGroup.TryGetValue(gn, out int gg) ? gg : null);
            capturables[r.Index] = new(r.Index, r.IntOrNull("MonsterVarietiesKey") ?? -1, group, genus,
                r.IntOrNull("BestiaryCapturableMonstersKey"), (r.IntOrNull("__col3") ?? 0) != 0);
        }
        var components = ClientTables.TableOrEmpty("BestiaryRecipeComponent").ToDictionary(r => r.Index, r => new Component(r.Index,
            r.TextOrNull("Id") ?? "", r.IntOrNull("MinLevel") ?? 0, r.IntOrNull("BestiaryFamiliesKey"), r.IntOrNull("BestiaryGroupsKey"),
            r.IntOrNull("ModsKey"), r.IntOrNull("BestiaryCapturableMonstersKey"), r.IntOrNull("BeastRarity"), r.IntOrNull("BestiaryGenusKey")));
        var categories = ClientTables.TableOrEmpty("BestiaryRecipeCategories").ToDictionary(r => r.Index,
            r => (Id: r.TextOrNull("Id") ?? "", Text: r.TextOrNull("Text") ?? ""));
        recipes = [.. ClientTables.TableOrEmpty("BestiaryRecipes").Select(r =>
        {
            var category = r.IntOrNull("Category") is int c && categories.TryGetValue(c, out var cat) ? cat : ("", "");
            return new Recipe(r.Index, r.TextOrNull("Id") ?? "", r.TextOrNull("Description") ?? "", category.Item1, category.Item2,
                r.IntOrNull("GameMode") ?? 1, r.IntOrNull("__col9") ?? 0,
                [.. r.Ints("BestiaryRecipeComponentKeys").Where(components.ContainsKey).Select(k => components[k])],
                r.IntOrNull("FlaskMod"));
        })];
        Console.WriteLine($"[bestiary] Blood Altar: {recipes.Count} recipes, {components.Count} components, {capturables.Count} capturable monsters");
    }

    /// <summary>Whether a beast meets a component's level, rarity, capturable, group, family and genus (mods are not kept
    /// against components: no 3.29 recipe component names one, and a component that does is never met).</summary>
    static bool Meets(Component c, BestiaryCaptures.Beast beast)
    {
        if (c.MinLevel > 0 && beast.Level < c.MinLevel) return false;
        // Rarity rows 0 Normal … 3 Unique: a beast of at least that rarity (the panel compares the row's enum − 1).
        if (c.Rarity is int rarity && (int)beast.Rarity < rarity) return false;
        if (c.Mod is not null) return false;
        capturables.TryGetValue(beast.CapturableRow, out var cap);
        if (c.Capturable is int wanted)
            return beast.CapturableRow == wanted || cap?.Parent == wanted;
        if (cap?.Red == true) return false;
        if (c.Genus is int genus && cap?.Genus != genus) return false;
        if (c.Group is int group && cap?.Group != group) return false;
        if (c.Family is int family && !anyFamily.Contains(family) && (cap?.Group is not int g || familyOfGroup.GetValueOrDefault(g, -1) != family)) return false;
        return true;
    }

    /// <summary>The four beasts the recipe takes from <paramref name="beasts"/> (list order), the first being the one whose
    /// level sets the result's item level (the panel's top-left slot); null when the list cannot fill it. When
    /// <paramref name="preferredWireIds"/> is provided (from C→S 0x021f manual Blood Altar slot overrides), matching beasts
    /// from that list are consumed ahead of automatic picks.</summary>
    public static IReadOnlyList<BestiaryCaptures.Beast>? Pick(Recipe recipe, IReadOnlyList<BestiaryCaptures.Beast> beasts) =>
        Pick(recipe, beasts, null);

    public static IReadOnlyList<BestiaryCaptures.Beast>? Pick(Recipe recipe, IReadOnlyList<BestiaryCaptures.Beast> beasts,
        IReadOnlyList<ushort>? preferredWireIds)
    {
        var preferred = new List<BestiaryCaptures.Beast>();
        if (preferredWireIds is { Count: > 0 })
        {
            var seenWire = new HashSet<ushort>();
            foreach (ushort wireId in preferredWireIds)
            {
                if (!seenWire.Add(wireId)) continue;
                var match = beasts.FirstOrDefault(b => BestiaryCaptures.WireId(b.Id) == wireId);
                if (match is not null) preferred.Add(match);
            }
        }
        var used = new HashSet<ulong>();
        var picked = new List<BestiaryCaptures.Beast>();
        int? namedGenus = null;
        foreach (var c in recipe.Components.Where(c => c.Named))
        {
            var beast = preferred.FirstOrDefault(b => !used.Contains(b.Id) && Meets(c, b))
                ?? beasts.FirstOrDefault(b => !used.Contains(b.Id) && Meets(c, b));
            if (beast is null) return null;
            used.Add(beast.Id);
            picked.Add(beast);
            if (namedGenus is null && capturables.TryGetValue(beast.CapturableRow, out var namedCap))
                namedGenus = namedCap.Genus;
        }
        var others = recipe.Components.Where(c => !c.Named).ToList();
        foreach (var c in others)
        {
            if (picked.Count >= BeastsPerRecipe) break;
            var beast = preferred.FirstOrDefault(b => !used.Contains(b.Id) && Meets(c, b))
                ?? beasts.Where(b => !used.Contains(b.Id) && Meets(c, b)).OrderBy(b => b.Level).FirstOrDefault();
            if (beast is null) return null;
            used.Add(beast.Id);
            picked.Add(beast);
        }
        int fillerRarity = others.FirstOrDefault()?.Rarity ?? 0;
        // Explicit manual overrides (C→S 0x021f) honor player-picked red or yellow rare beasts; only auto-fill protects red beasts.
        foreach (var beast in preferred.Where(b => !used.Contains(b.Id) && (int)b.Rarity >= fillerRarity))
        {
            if (picked.Count >= BeastsPerRecipe) break;
            used.Add(beast.Id);
            picked.Add(beast);
        }
        // 3.29 filler score (FUN_141f80be0.c:486,498): listIndex + (sameGenusAsNamed ? 1000 : 0) + level * 5.
        // Only a Component.Named pick supplies the named genus; recipes without Named components get no bonus.
        foreach (var (beast, listIndex) in beasts.Select((b, i) => (b, i))
            .Where(p => !used.Contains(p.b.Id) && !IsRed(p.b.CapturableRow) && (int)p.b.Rarity >= fillerRarity)
            .OrderBy(p =>
            {
                bool sameGenus = namedGenus is int g && capturables.TryGetValue(p.b.CapturableRow, out var cap) && cap.Genus == g;
                return p.i + (sameGenus ? 1000 : 0) + p.b.Level * 5;
            }))
        {
            if (picked.Count >= BeastsPerRecipe) break;
            used.Add(beast.Id);
            picked.Add(beast);
        }
        return picked.Count >= BeastsPerRecipe ? picked : null;
    }

    /// <summary>What the recipe still lacks, for the player: the named beasts not in the list, or the filler count.</summary>
    public static string Missing(Recipe recipe, IReadOnlyList<BestiaryCaptures.Beast> beasts)
    {
        var used = new HashSet<ulong>();
        var lacking = new List<string>();
        foreach (var c in recipe.Components.Where(c => c.Named))
        {
            if (beasts.FirstOrDefault(b => !used.Contains(b.Id) && Meets(c, b)) is { } beast) used.Add(beast.Id);
            else lacking.Add(NameOf(c));
        }
        if (lacking.Count > 0) return $"Missing beast{(lacking.Count == 1 ? "" : "s")}: {string.Join(", ", lacking)}.";
        return $"This recipe takes {BeastsPerRecipe} beasts: you need more captured beasts.";
    }

    static string NameOf(Component c) =>
        c.Capturable is int row && capturables.TryGetValue(row, out var cap) && Monsters.Find(cap.Variety.ToString()) is { } v
            ? v.Name : c.Id;
}
