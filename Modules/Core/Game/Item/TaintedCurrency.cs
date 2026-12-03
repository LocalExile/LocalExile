using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Tainted currencies that change what an item is (13-items.md "Tainted currency"), used only on a corrupted item:
/// <para><b>Tainted Mythic Orb</b> (<c>upgrade_to_unique_hellscape</c>, "Unpredictably either upgrades a corrupted item to
/// unique rarity or destroys it"): a corrupted non-unique equipment item (not a map, vestigial or synthesised) whose base
/// has a drop-anywhere unique. Half the uses destroy it; otherwise a unique of the base is drawn by weight, where the
/// weights are padded to a total of at least 2000 with destruction (poewiki's community model from 3.22: tier weights
/// T0 3.75 … T5 2000; our unique weights scaled so a common unique weighs 2000). The unique keeps the item's level,
/// quality, sockets and links (then its own fixed socket rules, such as Tabula Rasa's or abyssal sockets) and stays
/// corrupted. Refused when the unique cannot be made on this base or its fixed sockets would drop a socketed gem. The
/// base's uniques are not limited by the item's level: their drop levels are not in our data.</para>
/// <para><b>Tainted Divine Teardrop</b> (<c>upgrade_mod_tier_hellscape</c>, "Unpredictably raises or lowers the tier of
/// each modifier on a corrupted rare item"): every explicit mod that is not crafted or fractured independently goes one
/// tier up, one down or stays (a third each: the odds are not published), within the tiers the base rolls at its level;
/// metamods are ignored. A tier is a mod of the same ModType and kind (prefix or suffix), ordered by level.</para>
/// </summary>
public static class TaintedCurrency
{
    public const string MythicOrb = "Metadata/Items/Currency/CurrencyHellscapeUpgradeToUnique";
    public const string DivineTeardrop = "Metadata/Items/Currency/CurrencyHellscapeUpgradeModTier";

    /// <summary>The result that tells the currency use to destroy its target.</summary>
    public static readonly Item Destroyed = new(0, [], 0);

    // poewiki: the weight a common (tier 5) unique draws with, and the least total the draw is padded to.
    const double CommonUniqueWeight = 2000;
    const int CraftedDomain = 9;

    /// <summary>A Tainted Mythic Orb on <paramref name="item"/>: the unique it becomes, <see cref="Destroyed"/>, or null when
    /// it is refused (nothing is spent).</summary>
    public static Item? Mythic(ItemCatalog catalog, UniqueCatalog uniques, Func<string, double> uniqueWeight, Item item, Random random)
    {
        if (!item.Corrupted || item.Mirrored || item.Vestigial || item.Synthesised || item.Rarity == ItemRarity.Unique
            || catalog.ByHash(item.TypeHash) is not { } type || CurrencyEffects.IsMap(item, type)
            || !ItemDrops.EquipmentClasses.Contains(type.Class)) return null;
        var pool = new List<(UniqueCatalog.Definition Definition, double Weight)>();
        foreach (var definition in uniques.All)
        {
            if (definition.EncounterOnly || definition.Corrupted || definition.Name.StartsWith("Replica ", StringComparison.Ordinal)
                || catalog.Find(definition.BaseTypeId) is not { } baseType || baseType.Hash != item.TypeHash
                || uniqueWeight(definition.Name) is not (> 0 and var weight)) continue;
            pool.Add((definition, weight * CommonUniqueWeight));
        }
        if (pool.Count == 0) return null;
        if (random.Next(2) == 0) return Destroyed;
        double pick = random.NextDouble() * Math.Max(pool.Sum(p => p.Weight), CommonUniqueWeight);
        foreach (var (definition, weight) in pool)
        {
            if (pick < weight)
            {
                // A unique our data cannot make on this base refuses the use: a data gap never destroys the item.
                if (uniques.Create(definition, random) is not { } created || created.TypeHash != item.TypeHash) return null;
                var unique = UniqueCatalog.WithUniqueSockets(created with
                {
                    ItemLevel = item.ItemLevel, Quality = item.Quality, Sockets = item.Sockets, Links = item.Links,
                    Identified = item.Identified, Corrupted = true, SkinTransferSource = item.SkinTransferSource,
                }, type, catalog, random, fixedOnly: true);
                int gems = item.Sockets.Count(s => s.Gem is not null);
                return unique.Sockets.Count(s => s.Gem is not null) < gems ? null : unique;
            }
            pick -= weight;
        }
        return Destroyed;
    }

    /// <summary>A Tainted Divine Teardrop on <paramref name="item"/>; null when it is refused (nothing is spent).</summary>
    public static Item? Teardrop(ItemCatalog catalog, ItemRolls rolls, Item item, Random random)
    {
        if (!item.Corrupted || item.Mirrored || item.Rarity != ItemRarity.Rare || catalog.ByHash(item.TypeHash) is not { } type)
            return null;
        var pool = rolls.Pool(type, item);
        var fractured = item.FracturedIndexes();
        var mods = item.Mods.ToList();
        bool eligible = false;
        for (int i = 0; i < mods.Count; i++)
        {
            if (mods[i].Section != ModSection.Explicit || fractured.Contains(i)
                || catalog.Mods.ByHash(mods[i].Hash) is not { } mod || mod.Domain == CraftedDomain) continue;
            eligible = true;
            string group = TierGroup(mod);
            var tiers = pool.Select(p => p.Mod).Append(mod)
                .Where(m => m.GenerationType == mod.GenerationType && TierGroup(m) == group)
                .DistinctBy(m => m.Row).OrderBy(m => m.Level).ThenBy(m => m.Row).ToList();
            int next = Math.Clamp(tiers.FindIndex(m => m.Row == mod.Row) + random.Next(3) - 1, 0, tiers.Count - 1);
            if (tiers[next].Row != mod.Row) mods[i] = tiers[next].Roll(ModSection.Explicit, random);
        }
        return eligible ? item with { Mods = mods } : null;
    }

    // The mods that are tiers of one another: one ModType, or the same families when a row has none.
    static string TierGroup(ModCatalog.Mod mod) => mod.ModType.Length > 0 ? mod.ModType : string.Join(',', mod.Families);
}
