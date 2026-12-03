using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Tainted currencies that change what an item is (13-items.md "Tainted currency"), used only on a corrupted item:
/// <para><b>Tainted Mythic Orb</b> (<c>upgrade_to_unique_hellscape</c>, "Unpredictably either upgrades a corrupted item to
/// unique rarity or destroys it"): a corrupted non-unique equipment item (not a map, vestigial or synthesised) whose base
/// has a drop-anywhere unique. Half the uses destroy it; otherwise a unique of the base is drawn by weight, where the
/// weights are padded to a total of at least 2000 with destruction (poewiki's community model from 3.22: tier weights
/// T0 3.75 … T5 2000; our unique weights scaled so a common unique weighs 2000). The unique keeps the item's level,
/// quality, sockets and links and stays corrupted. The base's uniques are not limited by the item's level: their drop
/// levels are not in our data.</para>
/// </summary>
public static class TaintedCurrency
{
    public const string MythicOrb = "Metadata/Items/Currency/CurrencyHellscapeUpgradeToUnique";

    /// <summary>The result that tells the currency use to destroy its target.</summary>
    public static readonly Item Destroyed = new(0, [], 0);

    // poewiki: the weight a common (tier 5) unique draws with, and the least total the draw is padded to.
    const double CommonUniqueWeight = 2000;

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
                return uniques.Create(definition, random) is { } created
                    ? created with
                    {
                        ItemLevel = item.ItemLevel, Quality = item.Quality, Sockets = item.Sockets, Links = item.Links,
                        Identified = item.Identified, Corrupted = true,
                    }
                    : Destroyed;
            pick -= weight;
        }
        return Destroyed;
    }
}
