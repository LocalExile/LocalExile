using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// A box's rarity and its explicit mods. The mods are the Mods rows of the chest domain (Domain 4) that are prefixes or
/// suffixes (GenerationType 1, 2), rolled as items roll theirs: by spawn weight against the Chests row's tags and
/// "default" (the first listed tag the box has decides), at most the area level, one mod per family, within the Rarity
/// table's counts (magic 1–2 mods, at most 1 prefix and 1 suffix; rare 4–6, at most 3 and 3, while the pool lasts).
/// <c>map_strongbox_mod_effect_+%</c> scales the rolled values of the mods' ranged stats.
/// </summary>
public static class StrongboxMods
{
    /// <summary>A box's base chances to be rare, else magic, in percent. No client table gives a chest's rarity odds
    /// (Strongboxes, Chests, Rarity and ChestEffects have none): these are the mix of the closed boxes in the official
    /// recordings, 11 normal, 9 magic and 9 rare of 29 (the one unique box is rolled apart, <see cref="MapStrongboxes.UniqueChance"/>).
    /// A small sample, so the odds are rounded to the whole numbers it supports. Constants rather than settings: no other
    /// module exposes its drop odds as a setting.</summary>
    public const int RareChance = 31, MagicChance = 31;

    /// <summary>The chest domain (Mods.Domain).</summary>
    public const int ChestDomain = 4;

    /// <summary>Normal 0, magic 1 or rare 2: the base chances with <c>map_strongboxes_chance_to_be_rare_+%</c>, raised to
    /// <c>map_strongboxes_minimum_rarity</c> (1 magic, 2 rare; 3 unique is taken as rare, as no unique box is made) and to
    /// rare by <c>map_strongboxes_at_least_rare</c>.</summary>
    public static void LoadGameData()
    {
        Counts = LoadCounts();
    }

    public static byte RollRarity(MapMods mods, Random rng)
    {
        Func<uint, int> stat = mods.Get;
        double rare = RareChance * Math.Max(0, 100 + stat(global::Stat.MapStrongboxesChanceToBeRarePlusPct)) / 100.0;
        double roll = rng.NextDouble() * 100;
        int rarity = roll < rare ? 2 : roll < rare + MagicChance ? 1 : 0;
        int minimum = Math.Clamp(stat(global::Stat.MapStrongboxesMinimumRarity), 0, 2);
        if (stat(global::Stat.MapStrongboxesAtLeastRare) != 0) minimum = 2;
        return (byte)Math.Max(rarity, minimum);
    }

    static Dictionary<int, (int Min, int Max, int Prefixes, int Suffixes)> Counts = new();
    static Dictionary<int, (int Min, int Max, int Prefixes, int Suffixes)> LoadCounts()
    {
        var counts = new Dictionary<int, (int, int, int, int)>();
        foreach (var r in ClientTables.TableOrEmpty("Rarity"))
            counts[r.Index] = (r.IntOrNull("MinMods") ?? 0, r.IntOrNull("MaxMods") ?? 0, r.IntOrNull("MaxPrefix") ?? 0, r.IntOrNull("MaxSuffix") ?? 0);
        return counts;
    }

    /// <summary>The explicit mods of a box of this rarity, at this area level, scaled by the mod effect.</summary>
    public static List<ItemMod> Roll(ModCatalog catalog, StrongboxCatalog.Definition box, byte rarity, int level, MapMods stat, Random rng)
    {
        if (rarity == 0 || !box.Rollable || !Counts.TryGetValue(rarity, out var limits) || limits.Max <= 0) return [];
        return WithAfarud(catalog, Add(catalog, box, [], rarity, rng.Next(Math.Max(1, limits.Min), limits.Max + 1), level, stat, rng),
            rarity, stat);
    }

    const string AfarudMod = "ChestSummonFaridun";

    /// <summary><c>map_strongboxes_contain_x_faridun_packs</c> (3.30's Mirage sets 1): a magic or rare box also shows the
    /// prefix ChestSummonFaridun, "Guarded by 2 packs of Afarud Monsters" (its own fixed values; poewiki, Mirage), which
    /// no box rolls (its weight is 0). OUR choice, as no source says how it crafts: it takes no prefix slot, currency
    /// keeps it while the box is magic or rare (an Orb of Annulment takes another mod). Every box of the area gets the
    /// packs, a normal one too (<see cref="AfarudPackCount"/>).</summary>
    public static List<ItemMod> WithAfarud(ModCatalog catalog, List<ItemMod> mods, byte rarity, MapMods stat)
    {
        if (rarity is not (1 or 2) || stat.Get(global::Stat.MapStrongboxesContainXFaridunPacks) <= 0
            || catalog.ById(AfarudMod) is not { } mod || mods.Any(m => m.Hash == mod.Hash)) return mods;
        mods.Insert(0, new ItemMod(ModSection.Explicit, mod.Hash, [.. mod.Stats.Select(s => s.Min)]));
        return mods;
    }

    public static bool IsAfarud(ModCatalog catalog, ItemMod mod) => catalog.ById(AfarudMod) is { } afarud && mod.Hash == afarud.Hash;

    /// <summary>The Afarud packs guarding a box in an area with <c>map_strongboxes_contain_x_faridun_packs</c>: the
    /// prefix's display_number_of_faridun_packs_to_summon (2); none without the stat.</summary>
    public static int AfarudPackCount(ModCatalog catalog, MapMods stat) =>
        stat.Get(global::Stat.MapStrongboxesContainXFaridunPacks) > 0 && catalog.ById(AfarudMod) is { } mod
            ? mod.Stats.FirstOrDefault(s => s.Id == global::Stat.DisplayNumberOfFaridunPacksToSummon)?.Min ?? 0
            : 0;

    /// <summary>The box's mods with up to <paramref name="more"/> more rolled onto them (within the rarity's prefix and
    /// suffix limits and the families the mods already take; fewer when the pool runs out), prefixes first.</summary>
    public static List<ItemMod> Add(ModCatalog catalog, StrongboxCatalog.Definition box, IReadOnlyList<ItemMod> mods, byte rarity, int more,
        int level, MapMods stat, Random rng)
    {
        var result = mods.ToList();
        if (!box.Rollable || !Counts.TryGetValue(rarity, out var limits)) return result;
        // The Afarud prefix (WithAfarud) takes no slot.
        int extra = mods.Count(m => IsAfarud(catalog, m));
        var have = mods.Where(m => !IsAfarud(catalog, m)).Select(m => catalog.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        var pool = catalog.All.Where(m => m.Domain == ChestDomain && m.GenerationType is 1 or 2 && !m.EssenceOnly
            && m.Level <= level && m.Stats.Count > 0 && m.WeightFor(box.Tags) > 0).ToList();
        int prefixes = have.Count(m => m.GenerationType == 1), suffixes = have.Count(m => m.GenerationType == 2);
        var families = have.SelectMany(m => m.Families).ToHashSet();
        int effect = stat.Get(global::Stat.MapStrongboxModEffectPlusPct);
        for (int added = 0; added < more && result.Count - extra < limits.Max; added++)
        {
            var open = pool.Where(m => !have.Contains(m) && !m.Families.Any(families.Contains)
                && (m.GenerationType == 1 ? prefixes < limits.Prefixes : suffixes < limits.Suffixes)).ToList();
            long total = open.Sum(m => (long)m.WeightFor(box.Tags));
            if (total <= 0) break;
            long pick = (long)(rng.NextDouble() * total);
            var mod = open.FirstOrDefault(m => (pick -= m.WeightFor(box.Tags)) < 0) ?? open[^1];
            have.Add(mod);
            families.UnionWith(mod.Families);
            if (mod.GenerationType == 1) prefixes++; else suffixes++;
            result.Add(Scaled(mod, mod.Roll(ModSection.Explicit, rng), effect));
        }
        // Prefixes first, as an item lists them.
        return [.. result.OrderBy(m => catalog.ByHash(m.Hash)?.GenerationType ?? 0)];
    }

    internal static IEnumerable<ItemMod> RollUnique(ModCatalog catalog, IReadOnlyList<int> rows, MapMods stats, Random rng) =>
        rows.Select(catalog.Row).OfType<ModCatalog.Mod>().Select(mod =>
            Scaled(mod, mod.Roll(ModSection.Explicit, rng), stats.Get(global::Stat.MapStrongboxModEffectPlusPct)));

    /// <summary><c>map_strongbox_mod_effect_+%</c> on a rolled mod: its ranged values scaled.</summary>
    static ItemMod Scaled(ModCatalog.Mod mod, ItemMod item, int effect) => effect == 0 ? item : item with
    {
        Values = [.. item.Values.Select((v, i) => i < mod.Stats.Count && mod.Stats[i].Scalable && mod.RangeAt(i) is var (min, max) && min != max
            ? (int)Math.Clamp((long)v * Math.Max(0, 100 + effect) / 100, int.MinValue, int.MaxValue) : v)],
    };

    /// <summary>The mods with their values rolled again (a Divine Orb), scaled by the mod effect.</summary>
    public static List<ItemMod> Reroll(ModCatalog catalog, IReadOnlyList<ItemMod> mods, MapMods stat, Random rng) =>
        [.. mods.Select(m => catalog.ByHash(m.Hash) is { } mod ? Scaled(mod, mod.Roll(ModSection.Explicit, rng), stat.Get(global::Stat.MapStrongboxModEffectPlusPct)) : m)];

    /// <summary>The rarity's most mods (the Rarity table's MaxMods), 0 for normal.</summary>
    public static int MaxMods(byte rarity) => Counts.TryGetValue(rarity, out var l) ? l.Max : 0;

    /// <summary>A box's own mods (its Chests implicits, then its rolled explicits), each with its values.</summary>
    public static IEnumerable<(ModCatalog.Mod Mod, IReadOnlyList<int> Values)> Lines(ModCatalog catalog, StrongboxCatalog.Definition box,
        IReadOnlyList<ItemMod> mods)
    {
        foreach (var m in box.Mods.Concat(mods))
            if (catalog.ByHash(m.Hash) is { } mod) yield return (mod, m.Values);
    }

    /// <summary>One stat of a mod line, 0 when the mod has none.</summary>
    public static int Value((ModCatalog.Mod Mod, IReadOnlyList<int> Values) line, string id)
    {
        if (Program.Stats.Key(id) is not uint key) return 0;
        for (int i = 0; i < line.Mod.Stats.Count && i < line.Values.Count; i++)
            if (line.Mod.Stats[i].Id == key) return line.Values[i];
        return 0;
    }

    /// <summary>A box's inherent bonus for its rarity: the client's hidden chest mods ChestMagic1/2, ChestRare1/2 and
    /// ChestUnique1/2 (<c>chest_hidden_item_quantity_+%</c> and <c>chest_hidden_item_rarity_+%</c>: 50, 100 and 150), which
    /// every non-normal box has whatever its other mods (poewiki, Strongbox: "Non-normal rarity strongboxes inherently have
    /// increased item quantity and item rarity bonuses based on the strongbox's rarity").</summary>
    public static int RarityStat(ModCatalog catalog, byte rarity, string id)
    {
        string? name = rarity switch { 1 => "ChestMagic", 2 => "ChestRare", 3 => "ChestUnique", _ => null };
        if (name is null || Program.Stats.Key(id) is not uint key) return 0;
        // By Id: each of the box's stat reads went through the whole Mods table (0.5 s for one Arcanist's box, 2026-12-05).
        int total = 0;
        foreach (string row in (ReadOnlySpan<string>)[name + "1", name + "2"])
            if (catalog.ById(row) is { } mod)
                for (int i = 0; i < mod.Stats.Count; i++)
                    if (mod.Stats[i].Id == key) total += mod.RangeAt(i).Min;
        return total;
    }

    /// <summary>The sum of a stat over a box's own mods, by stat id.</summary>
    public static int Stat(ModCatalog catalog, StrongboxCatalog.Definition box, IReadOnlyList<ItemMod> mods, string id) =>
        (int)Math.Clamp(Lines(catalog, box, mods).Sum(l => (long)Value(l, id)), int.MinValue, int.MaxValue);
}
