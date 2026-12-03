using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Influence on items (13-items.md §2f).
/// <para>The influenced Exalted Orbs (CurrencyItems Action <c>add_influence_mod_to_rare</c>: Shaper's 55, Elder's 56,
/// Crusader's 1153, Redeemer's 1154, Hunter's 1155, Warlord's 1156; client text "left click a high-level rare item
/// with no influence") add their influence and one modifier of that influence to a rare item. The target has no
/// influence at all (the same influence is refused too), is not synthesised or fractured, has no Eldritch implicit
/// and has a free affix slot. The modifier is drawn by weight from the base's mods whose spawn weights name the
/// influence's item tag (<c>InfluenceTags</c>), at the item's level and within its metamods, so an item below the
/// influence pool's lowest level is refused ("high-level"; poewiki: the minimum item level for an influenced modifier).
/// Craft of Exile's <c>conqueror</c> handler does the same: add the influence, then an Exalted Orb restricted to it.</para>
/// <para>A newly dropped influenced item has at least one influenced affix (poewiki "Influenced item"); later
/// modification does not keep that guarantee, so it is applied only where a drop is rolled.</para>
/// </summary>
public static class InfluencedItems
{
    /// <summary>The influenced Exalted Orbs by BaseItemTypes Id.</summary>
    public static readonly IReadOnlyDictionary<string, ItemInfluence> ExaltedOrbs = new Dictionary<string, ItemInfluence>(StringComparer.Ordinal)
    {
        ["Metadata/Items/AtlasExiles/AddModToRareCrusader"] = ItemInfluence.Crusader,
        ["Metadata/Items/AtlasExiles/AddModToRareRedeemer"] = ItemInfluence.Redeemer,
        ["Metadata/Items/AtlasExiles/AddModToRareHunter"] = ItemInfluence.Hunter,
        ["Metadata/Items/AtlasExiles/AddModToRareWarlord"] = ItemInfluence.Warlord,
        ["Metadata/Items/Currency/CurrencyAddModToRareShaper"] = ItemInfluence.Shaper,
        ["Metadata/Items/Currency/CurrencyAddModToRareElder"] = ItemInfluence.Elder,
    };

    static readonly ItemInfluence[] Influences =
    [
        ItemInfluence.Shaper, ItemInfluence.Elder, ItemInfluence.Crusader,
        ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord,
    ];

    /// <summary>The item tag one influence opens on a base (<c>InfluenceTags</c>), or null when the class has none.</summary>
    static string? InfluenceTag(ItemRolls rolls, ItemCatalog.BaseType type, ItemInfluence influence) =>
        rolls.TagsWith(type, influence).FirstOrDefault(t => !type.Tags.Contains(t));

    /// <summary>An influenced Exalted Orb on <paramref name="target"/>; null when it is refused (nothing is spent).</summary>
    public static Item? Exalt(ItemCatalog catalog, ItemRolls rolls, Item target, ItemInfluence influence, Random random)
    {
        if (target.Rarity != ItemRarity.Rare || target.Influences != ItemInfluence.None || target.Synthesised
            || target.FracturedCount > 0 || rolls.HasEldritchImplicit(target)
            || target.Components.Contains("Flask") || !rolls.Modifiable(target)
            || catalog.ByHash(target.TypeHash) is not { } type
            || InfluenceTag(rolls, type, influence) is not { } tag) return null;
        var influenced = target with { Influences = influence };
        return rolls.AddAffixSpawnedBy(influenced, rolls.RareMaxAffixes(influenced), random, tag);
    }

    /// <summary>A dropped magic or rare influenced item gets at least one affix of each of its influences: when it has
    /// none, one is added, or, on a full item, a random unfractured explicit is replaced by one. The item stays as it is
    /// when its level is below that influence's pool.</summary>
    public static Item WithInfluencedAffix(ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        if (item.Influences == ItemInfluence.None || item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) return item;
        (int, int) max = item.Rarity == ItemRarity.Rare ? rolls.RareMaxAffixes(item) : (1, 1);
        foreach (var influence in Influences)
        {
            if (!item.Influences.HasFlag(influence)
                || InfluenceTag(rolls, type, influence) is not { } tag || rolls.HasAffixSpawnedBy(item, tag)) continue;
            if (rolls.AddAffixSpawnedBy(item, max, random, tag) is { } added) { item = added; continue; }
            // A full item swaps a random unfractured explicit that is not another of its influences' affixes.
            var others = Influences.Where(i => i != influence && item.Influences.HasFlag(i))
                .Select(i => InfluenceTag(rolls, type, i)).OfType<string>().ToArray();
            var fractured = item.FracturedIndexes();
            var replaceable = item.Mods.Select((m, i) => (m, i))
                .Where(p => p.m.Section == ModSection.Explicit && !fractured.Contains(p.i)
                    && !others.Any(o => rolls.HasAffixSpawnedBy(item with { Mods = [p.m] }, o)))
                .Select(p => p.i).ToList();
            if (replaceable.Count == 0) continue;
            var mods = item.Mods.ToList();
            mods.RemoveAt(replaceable[random.Next(replaceable.Count)]);
            if (rolls.AddAffixSpawnedBy(item with { Mods = mods }, max, random, tag) is { } replaced) item = replaced;
        }
        return item;
    }
}
