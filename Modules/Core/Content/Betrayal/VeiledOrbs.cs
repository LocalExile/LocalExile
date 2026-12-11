using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// The Veiled Chaos Orb (CurrencyItems action <c>reroll_rare_veiled</c>: "Reforges a rare item with new random modifiers
/// including a random Veiled modifier") and the Veiled Exalted Orb (<c>replace_rare_mod_veiled</c>: "Removes a random
/// modifier and adds a random Veiled modifier to a rare item"), offered through <see cref="GameEvents.ItemCurrencyEffect"/>
/// so they work only where Betrayal is loaded. Both take only rare items of a class with ItemClasses
/// <c>CanHaveVeiledMods</c>; the Exalted Orb also refuses an item that already has a veiled mod (ClientStrings
/// <c>ItemErrorHasVeiledMod</c>). A refusal returns null, which leaves the item and the stack as they were.
/// </summary>
static class VeiledOrbs
{
    const string ChaosAction = "reroll_rare_veiled", ExaltedAction = "replace_rare_mod_veiled";

    /// <summary>Mods.dat domain of the still-veiled affixes (VeiledPrefix, VeiledSuffix and the Syndicate members' ones).</summary>
    public const int VeiledDomain = 26;

    /// <summary>The effect for one of the two orbs, or null for any other currency.</summary>
    public static Func<Item, Random, Item?>? Effect(Player player, ItemCatalog.BaseType currency)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        return catalog.CurrencyAction(currency) switch
        {
            ChaosAction => (target, random) => Chaos(catalog, rolls, target, random),
            ExaltedAction => (target, random) => Exalted(catalog, rolls, target, random),
            _ => null,
        };
    }

    /// <summary>The item carries a still-veiled explicit affix.</summary>
    public static bool HasVeiledMod(ItemCatalog catalog, Item item) => item.Mods.Any(m => m.Section == ModSection.Explicit
        && catalog.Mods.ByHash(m.Hash) is { Domain: VeiledDomain });

    static ItemCatalog.BaseType? Eligible(ItemCatalog catalog, ItemRolls rolls, Item item) =>
        item.Rarity == ItemRarity.Rare && rolls.Modifiable(item)
            && catalog.ByHash(item.TypeHash) is { CanHaveVeiledMods: true } type ? type : null;

    /// <summary>A Chaos Orb reroll whose new affixes include the veiled one, on a side the protected affixes leave open.</summary>
    static Item? Chaos(ItemCatalog catalog, ItemRolls rolls, Item item, Random random)
    {
        if (Eligible(catalog, rolls, item) is not { } type || rolls.Pool(type, item).Count == 0) return null;
        var rules = new MetacraftRules(item, catalog.Mods);
        var kept = item.Mods.Where((m, i) => m.Section == ModSection.Explicit && rules.Protected(i))
            .Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        if (VeiledAffix(catalog, kept, rolls.RareMaxAffixes(item), random) is not { } veiled) return null;
        return rolls.Roll(item, ItemRarity.Rare, random, guaranteed: veiled, respectMetamods: true) with { Identified = true };
    }

    /// <summary>An Annulment's random removal, then the veiled affix on a side with room.</summary>
    static Item? Exalted(ItemCatalog catalog, ItemRolls rolls, Item item, Random random)
    {
        if (Eligible(catalog, rolls, item) is null || HasVeiledMod(catalog, item) || rolls.Annul(item, random) is not { } annulled)
            return null;
        var have = annulled.Mods.Where(m => m.Section == ModSection.Explicit)
            .Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        return VeiledAffix(catalog, have, rolls.RareMaxAffixes(annulled), random) is { } veiled
            ? rolls.AddExplicit(annulled, veiled, random) : null;
    }

    /// <summary>The Veiled prefix or suffix, chosen evenly among the sides below their cap whose family is not on the
    /// item yet.</summary>
    static ModCatalog.Mod? VeiledAffix(ItemCatalog catalog, IReadOnlyList<ModCatalog.Mod> have, (int Prefix, int Suffix) max,
        Random random)
    {
        var open = new[] { "VeiledPrefix", "VeiledSuffix" }.Select(catalog.Mods.ById).OfType<ModCatalog.Mod>()
            .Where(m => have.Count(h => h.GenerationType == m.GenerationType)
                    < (m.GenerationType == ItemRolls.Prefix ? max.Prefix : max.Suffix)
                && !have.Any(h => h.Families.Intersect(m.Families).Any())).ToArray();
        return open.Length == 0 ? null : open[random.Next(open.Length)];
    }
}
