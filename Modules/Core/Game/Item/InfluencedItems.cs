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
        if (target.Vestigial || target.Rarity != ItemRarity.Rare || target.Influences != ItemInfluence.None || target.Synthesised
            || target.FracturedCount > 0 || rolls.HasEldritchImplicit(target)
            || target.Components.Contains("Flask") || !rolls.Modifiable(target)
            || catalog.ByHash(target.TypeHash) is not { } type
            || InfluenceTag(rolls, type, influence) is not { } tag) return null;
        var influenced = target with { Influences = influence };
        return rolls.AddAffixSpawnedBy(influenced, rolls.RareMaxAffixes(influenced), random, tag);
    }

    /// <summary>Awakener's Orb (BaseItemTypes 3919, CurrencyItems 1157, Action <c>transfer_item_influence</c>, the only
    /// CurrencyUseType 4; C→S 0x73).</summary>
    public const string AwakenersOrb = "Metadata/Items/AtlasExiles/ApplyInfluence";

    /// <summary>An Awakener's Orb: <paramref name="donor"/> is destroyed and <paramref name="target"/> comes back rare with
    /// both influences, one influenced modifier of each (values rolled again) and new modifiers for the rest, as Craft of
    /// Exile's <c>awaken</c> handler does (re/awakener-coe.md): the pair is drawn evenly among the donor's and the
    /// target's influenced modifiers that share no family; the item's 4-6 affixes are then filled from its pool with both
    /// influences open. Each item is magic or rare, modifiable, not synthesised or fractured, with no Eldritch implicit and
    /// exactly one influence, a different one each; both are of the same item class (a One Hand Sword and a Thrusting One
    /// Hand Sword go together). Implicits, enchantments, quality, sockets and links stay. Null with
    /// <paramref name="refusal"/> when refused (nothing is spent).</summary>
    public static Item? Awaken(ItemCatalog catalog, ItemRolls rolls, Item donor, Item target, Random random, out string refusal)
    {
        if (catalog.ByHash(donor.TypeHash) is not { } donorType || catalog.ByHash(target.TypeHash) is not { } targetType)
        {
            refusal = "unknown base";
            return null;
        }
        refusal = Unawakenable(rolls, donor) is { } donorWhy ? $"the donor {donorWhy}"
            : Unawakenable(rolls, target) is { } targetWhy ? $"the target {targetWhy}"
            : donor.Influences == target.Influences ? "both have the same influence"
            : donorType.Class != targetType.Class && !(SwordClasses.Contains(donorType.Class) && SwordClasses.Contains(targetType.Class))
                ? $"item classes differ ({donorType.Class}, {targetType.Class})" : "";
        if (refusal.Length > 0) return null;
        var fromDonor = InfluencedMods(catalog, rolls, donorType, donor);
        var fromTarget = InfluencedMods(catalog, rolls, targetType, target);
        var pairs = (from d in fromDonor from t in fromTarget
                     where d.Hash != t.Hash && !d.Families.Intersect(t.Families).Any() select (d, t)).ToList();
        if (pairs.Count == 0)
        {
            refusal = fromDonor.Count == 0 ? "the donor has no influenced modifier"
                : fromTarget.Count == 0 ? "the target has no influenced modifier" : "no two influenced modifiers go together";
            return null;
        }
        var (kept, own) = pairs[random.Next(pairs.Count)];
        var awakened = target with
        {
            Influences = donor.Influences | target.Influences, Rarity = ItemRarity.Rare, Identified = true,
            // Prefixes first, as ItemRolls orders them.
            Mods = [.. target.Mods.Where(m => m.Section != ModSection.Explicit),
                .. new[] { kept, own }.OrderBy(m => m.GenerationType).Select(m => m.Roll(ModSection.Explicit, random))],
        };
        // Both the two-item preview and commit come here. Only the random filler affixes use the tier rating.
        return MemoryStrands.Craft(target, "transfer_item_influence", random, () =>
        {
            var max = rolls.RareMaxAffixes(awakened);
            for (int n = 2, count = rolls.RareAffixCount(awakened, random);
                 n < count && rolls.AddAffix(awakened, max, random, respectMetamods: false) is { } added; n++) awakened = added;
            return awakened with { NameWords = rolls.RareName(targetType, random) };
        });
    }

    static readonly string[] SwordClasses = ["One Hand Sword", "Thrusting One Hand Sword"];

    static string? Unawakenable(ItemRolls rolls, Item item) =>
        item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) ? "is not magic or rare"
        : !item.Identified ? "is unidentified"
        : !rolls.Modifiable(item) ? "is corrupted, mirrored or unmodifiable"
        : item.Synthesised ? "is synthesised"
        : item.FracturedCount > 0 ? "is fractured"
        : rolls.HasEldritchImplicit(item) ? "has an Eldritch implicit"
        : !Influences.Contains(item.Influences) ? "does not have exactly one influence" : null;

    /// <summary>The item's explicit modifiers of its influence: those its influence's item tag spawns.</summary>
    static List<ModCatalog.Mod> InfluencedMods(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item) =>
        InfluenceTag(rolls, type, item.Influences) is not { } tag ? []
            : [.. item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => catalog.Mods.ByHash(m.Hash))
                .OfType<ModCatalog.Mod>().Where(m => m.SpawnWeights.Any(w => w.Tag == tag && w.Weight > 0))];

    /// <summary>A dropped magic or rare influenced item gets at least one affix of each of its influences: when it has
    /// none, one is added, or, on a full item, a random unfractured explicit whose place an affix of the influence can
    /// take (a prefix when its pool at this level has only prefixes) is replaced by one. The item stays as it is when its
    /// level is below that influence's pool.</summary>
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
            // In random order, the first explicit whose removal leaves room for one: a random one of those that can.
            foreach (int index in replaceable.OrderBy(_ => random.Next()).ToList())
            {
                var mods = item.Mods.ToList();
                mods.RemoveAt(index);
                if (rolls.AddAffixSpawnedBy(item with { Mods = mods }, max, random, tag) is not { } replaced) continue;
                item = replaced;
                break;
            }
        }
        return item;
    }
}
