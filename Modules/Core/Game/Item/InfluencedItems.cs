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
}
