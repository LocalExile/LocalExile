using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Orb of Dominance (<c>Metadata/Items/Currency/CurrencyUpgradeInfluenceMod</c>, CurrencyItems row 1161, Action
/// <c>upgrade_influence_mod</c>): on a magic or rare Body Armour, Boots, Gloves or Helmet with at least two influenced
/// explicit mods, one of them leaves and another is upgraded. Both are picked uniformly from the eligible mods (poewiki:
/// "randomly", the influence type does not matter; craftofexile's uniform picks), and item level is not checked.
/// The upgrade is the client's own <c>InfluenceModUpgrades</c> table: <c>InfluenceMod</c> → <c>UpgradedMod</c>, the next
/// tier, or the Elevated mod for a top tier (<c>HighestTier</c> 1). An Elevated mod maps to itself, so it rerolls its
/// values. The current Elevated rows that are only upgrade targets (the curse's <c>…MavenV2___</c>,
/// <c>MaximumFireResistanceInfluenceMavenNew</c>, …) reroll too. The table names the exact row, so a family whose
/// Elevated row was renamed or replaced still upgrades correctly: <c>AdditionalCurseOnEnemiesInfluence1</c> becomes
/// 25851, not the obsolete 25850, and <c>RegenerateLifeOver1SecondInfluence1</c> becomes <c>RegenerateLifeOverMaven</c>.
/// Not eligible: fractured mods, the side a "cannot change prefixes/suffixes" craft locks (<see cref="MetacraftRules"/>),
/// and legacy tiers, which have no positive spawn weight. Refused before the orb is spent: other classes and rarities,
/// corrupted, mirrored and unmodifiable items, and fewer than two eligible mods.
/// </summary>
public static class OrbOfDominance
{
    sealed record Upgrades(IReadOnlyDictionary<int, int> Next, IReadOnlySet<int> Elevated);

    static Upgrades? table;

    // InfluenceModUpgrades rows (Mods.dat row keys), read once from the client tables.
    static Upgrades Table()
    {
        if (table is { } loaded) return loaded;
        var next = new Dictionary<int, int>();
        var elevated = new HashSet<int>();
        foreach (var r in ClientTables.TableOrEmpty("InfluenceModUpgrades"))
        {
            if (r.IntOrNull("InfluenceMod") is not int from || r.IntOrNull("UpgradedMod") is not int to) continue;
            next[from] = to;
            if (r.Bool("HighestTier")) elevated.Add(to);
        }
        return table = new(next, elevated);
    }

    /// <summary>The row an upgrade of <paramref name="mod"/> rolls, or null when the mod is not an influenced one.</summary>
    static ModCatalog.Mod? Upgrade(ModCatalog mods, ModCatalog.Mod mod)
    {
        var upgrades = Table();
        if (upgrades.Next.TryGetValue(mod.Row, out int row)) return mods.Row(row);
        return upgrades.Elevated.Contains(mod.Row) ? mod : null;
    }

    static bool Eligible(ModCatalog mods, ModCatalog.Mod mod) =>
        Upgrade(mods, mod) is not null
        && (Table().Elevated.Contains(mod.Row) || mod.SpawnWeights.Any(w => w.Weight > 0));

    /// <summary>The item after one Orb of Dominance, or null when it is refused and nothing is spent.</summary>
    public static Item? Apply(ItemCatalog catalog, Item item, Random random)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)
            || ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored || item.Vestigial
            || !item.Components.Contains("Mods")) return null;
        if (catalog.ByHash(item.TypeHash) is not { Supported: true, Unmodifiable: false } type || !type.Components.Contains("Mods")
            || type.Class is not ("Helmet" or "Body Armour" or "Gloves" or "Boots")) return null;
        var mods = catalog.Mods;
        var rules = new MetacraftRules(item, mods);
        var eligible = new List<int>();
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Explicit && !rules.Protected(i)
                && mods.ByHash(item.Mods[i].Hash) is { } mod && Eligible(mods, mod))
                eligible.Add(i);
        if (eligible.Count < 2) return null;
        int removed = eligible[random.Next(eligible.Count)];
        eligible.Remove(removed);
        int upgraded = eligible[random.Next(eligible.Count)];
        if (Upgrade(mods, mods.ByHash(item.Mods[upgraded].Hash)!) is not { } next) return null;
        var result = item.Mods.ToList();
        result[upgraded] = next.Roll(ModSection.Explicit, random);
        result.RemoveAt(removed);
        return item with { Mods = result };
    }
}
