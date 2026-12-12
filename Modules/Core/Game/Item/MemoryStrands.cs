using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Equipment currency rules shared by ordinary crafting, Awakener's Orb and their Lock previews.</summary>
public static class MemoryStrands
{
    public const string OrbOfUnravelling = "Metadata/Items/Currency/CurrencyRemoveZanaInfluence";

    /// <summary>Rate random affixes during this roll only. A refused craft spends nothing.</summary>
    public static Item? Craft(Item target, string? action, Random random, Func<Item?> craft)
    {
        if (target.MemoryStrands == 0 || !SpendsMemoryStrands(action)) return craft();
        var result = ItemRolls.WithAffixFilter(pool => RateTiers(pool, target.MemoryStrands), craft);
        return result is null ? null : result with { MemoryStrands = SpendMemoryStrands(target, action!, random) };
    }

    /// <summary>A crafting bench recipe on <paramref name="target"/>. Only the three CraftingBenchOptions rerolls spend
    /// strands (poewiki Memory strand, 3.29: "the following crafting options do remove 0-50 memory strands, similar to
    /// Orb of Chance or Chaos Orb"); the other bench crafts add fixed mods and spend none. ESTIMATED: they also roll at the
    /// item's modifier tier rating, and spend as the currency the wiki names: Reroll the Rarity (CraftingBenchCustomAction
    /// 7) as Orb of Chance's transmute_to_random, the modifier rerolls (8 and 9) as Chaos Orb's reroll.</summary>
    public static BenchCrafting.Result? Bench(BenchCrafting bench, int row, Item target, Random random,
        Func<Item, Random, Item?>? chanceUnique = null)
    {
        string? action = target.MemoryStrands == 0 ? null : bench.Find(row)?.Action switch
        {
            7 => "transmute_to_random",
            8 or 9 => "reroll",
            _ => null,
        };
        if (!SpendsMemoryStrands(action)) return bench.Apply(row, target, random, chanceUnique);
        var result = ItemRolls.WithAffixFilter(pool => RateTiers(pool, target.MemoryStrands), () => bench.Apply(row, target, random, chanceUnique));
        return result is null ? null
            : result with { Item = result.Item with { MemoryStrands = SpendMemoryStrands(target, action!, random) } };
    }

    /// <summary>ZanaInfluenceCostPerCurrency: the Memory Strand cost of each CurrencyItems action that adds random
    /// explicit mods, and whether it scales with the mods already on the item (its unnamed BOOLEAN, set on every
    /// add-a-mod-to-a-rare action).</summary>
    static readonly Dictionary<string, (int Cost, bool PerMod)> Costs = LoadStrandCosts();

    static Dictionary<string, (int Cost, bool PerMod)> LoadStrandCosts()
    {
        var costs = new Dictionary<string, (int, bool)>(StringComparer.Ordinal);
        if (ClientTables.TableOrNull("ZanaInfluenceCostPerCurrency") is not { } table) return costs;
        foreach (var row in table)
            if (row.Text("Action") is { Length: > 0 } action)
                costs[action] = (row.Int("Cost"), row.Has("__col2") && !row.IsNull("__col2") && row.Long("__col2") != 0);
        return costs;
    }

    /// <summary>Whether a currency with this CurrencyItems action spends Memory Strands.</summary>
    public static bool SpendsMemoryStrands(string? action) => action is not null && Costs.ContainsKey(action);

    /// <summary>The item's Memory Strands after a craft by <paramref name="action"/> (<see cref="SpendsMemoryStrands"/>)
    /// added random explicit mods to <paramref name="before"/>: 0 to <see cref="MaxSpend"/> are consumed.
    /// ESTIMATED: a uniform draw.</summary>
    public static byte SpendMemoryStrands(Item before, string action, Random random)
    {
        var (cost, perMod) = Costs[action];
        int max = MaxSpend(cost, perMod, before.Mods.Count(m => m.Section == ModSection.Explicit));
        return (byte)Math.Max(0, before.MemoryStrands - random.Next(max + 1));
    }

    /// <summary>Maximum strands spent by the actions that scale with the item's explicit mods, by Cost, indexed by
    /// explicit mods before the craft: the Cost 8 Exalted Orbs (plain, Eldritch, influenced, Tainted) and Foulborn
    /// Exalted (Cost 14). Measured on 3.29 by /u/Macookta (poewiki Memory strand): Exalted 16, 22, 26, 32, 34 for 1-5
    /// mods and 38 for 6 (Tainted only), Foulborn 62 for 5. ESTIMATED (no measurement): 14 and 24 for 0 mods,
    /// Foulborn 40 for 2.</summary>
    static readonly Dictionary<int, int?[]> KnownMaxima = new()
    {
        [8] = [14, 16, 22, 26, 32, 34, 38],
        [14] = [24, null, 40, null, null, 62],
    };

    /// <summary>The most strands one craft can spend: 2 × Cost for actions that do not scale (measured: Chaos 0-50,
    /// essences 0-80), <see cref="KnownMaxima"/> for those that do. EXTRAPOLATED where neither has a value (Foulborn
    /// Exalted at 1, 3, 4 and 6+ mods, more than 6 mods): 2 × Cost × √mods.</summary>
    static int MaxSpend(int cost, bool perMod, int explicits)
    {
        if (!perMod) return 2 * cost;
        if (KnownMaxima.TryGetValue(cost, out var known) && explicits < known.Length && known[explicits] is { } max)
            return max;
        return (int)(2 * cost * Math.Sqrt(Math.Max(1, explicits)));
    }

    /// <summary>Memory Strands' modifier tier rating, 3.29 (poewiki Memory strand, measured by /u/Macookta): with
    /// s &gt; 0 strands each affix keeps only its top <c>floor(100 / (2.5s + 147.5) × (tiers − 1)) + 1</c> tiers of
    /// those its item level allows, and the dropped lower tiers leave the pool with their weight, so affixes with many
    /// low tiers get rarer. The pool unchanged without strands.</summary>
    static List<(ModCatalog.Mod Mod, int Weight)> RateTiers(IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool, int strands)
    {
        double share = 100.0 / (2.5 * strands + 147.5);
        var kept = new HashSet<ushort>();
        var families = pool.Select(p => p.Mod).DistinctBy(m => m.Hash)
            .GroupBy(m => (m.GenerationType, m.ModType, Families: string.Join(',', m.Families)));
        foreach (var family in families)
        {
            var levels = family.Select(m => m.Level).Distinct().OrderDescending().ToArray();
            int minimum = levels[(int)Math.Floor(share * (levels.Length - 1))];
            foreach (var mod in family)
                if (mod.Level >= minimum) kept.Add(mod.Hash);
        }
        return [.. pool.Where(p => kept.Contains(p.Mod.Hash))];
    }

    /// <summary>Orb of Unravelling: consumes all of the item's Memory Strands to try to upgrade each explicit mod.
    /// ESTIMATED, the community model of 3.29 (unravel.port8080.sh; exact at 100%, within about 6 points of the one
    /// measured sample): with s strands a mod upgrades with chance min(1, s × weight of its family's higher tiers / (2 ×
    /// weight of its side's pool)), to a higher tier drawn by its own weight plus every better tier's, so mostly by one.
    /// Fractured mods and mods outside the item's pool (crafted, essence-only) stay, influence mods never become
    /// Elevated ones, and Prefixes/Suffixes Cannot Be Changed does not protect (poewiki Orb of Unravelling). Null when
    /// the item has no strands, is unidentified or is not modifiable.</summary>
    public static Item? Unravel(ItemCatalog catalog, ItemRolls rolls, Item item, Random rng)
    {
        int strands = item.MemoryStrands;
        if (strands == 0 || !item.Identified || !rolls.Modifiable(item)
            || catalog.ByHash(item.TypeHash) is not { } type) return null;
        var pool = rolls.Pool(type, item);
        var weights = new Dictionary<ushort, int>(pool.Count);
        long prefixWeight = 0, suffixWeight = 0;
        foreach (var (mod, weight) in pool)
        {
            weights.TryAdd(mod.Hash, weight);
            if (mod.GenerationType == ItemRolls.Prefix) prefixWeight += weight;
            else if (mod.GenerationType == ItemRolls.Suffix) suffixWeight += weight;
        }
        var fractured = item.FracturedIndexes();
        var mods = item.Mods.ToArray();
        for (int i = 0; i < mods.Length; i++)
        {
            if (mods[i].Section != ModSection.Explicit || fractured.Contains(i)
                || catalog.Mods.ByHash(mods[i].Hash) is not { } current || !weights.ContainsKey(current.Hash)) continue;
            // Equal-level variants are alternatives, never upgrades (MaximumZombiesUber1 and MaximumSkeletonsUber1).
            var higher = pool.Select(p => p.Mod).Where(m => m.Level > current.Level
                && m.GenerationType == current.GenerationType && m.ModType == current.ModType
                && m.Families.SequenceEqual(current.Families)).OrderBy(m => m.Level).ToArray();
            if (higher.Length == 0) continue;
            long higherWeight = higher.Sum(m => (long)weights[m.Hash]);
            long sideWeight = current.GenerationType == ItemRolls.Prefix ? prefixWeight : suffixWeight;
            if (rng.NextDouble() >= Math.Min(1, strands * (double)higherWeight / (2.0 * sideWeight))) continue;
            // Tier j weighs its own weight plus every better tier's.
            var draw = new long[higher.Length];
            long better = 0;
            for (int j = higher.Length - 1; j >= 0; j--) draw[j] = better += weights[higher[j].Hash];
            long pick = rng.NextInt64(draw.Sum());
            int to = 0;
            while (pick >= draw[to]) pick -= draw[to++];
            mods[i] = higher[to].Roll(ModSection.Explicit, rng);
        }
        return item with { Mods = mods, MemoryStrands = 0 };
    }
}
