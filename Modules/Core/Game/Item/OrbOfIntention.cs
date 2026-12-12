using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Orb of Intention (<c>Metadata/Items/Currency/CurrencyMoreZanaInfluencedItems</c>, CurrencyItems row 59, Action
/// <c>enchant_map_zana_influence_drops</c>): on a Memory Influenced Map (one with the <c>MapZanaInfluenced</c> implicit)
/// it adds the enchant <c>MapMoreZanaInfluenceFewerDropsEnchant</c> (20% less item quantity, found items with Memory
/// Strands have +12), or raises it by that much again, up to three orbs (the client text). The map's area stats read
/// it (MapRun), and the Atlas module's strand drops honour it. Refused before the orb is spent: other items, a fourth
/// orb (<c>ItemErrorTooManyZanaInfluenceEnchants</c>), corrupted and mirrored maps (the general currency rule; no
/// retail source says otherwise).
/// </summary>
public static class OrbOfIntention
{
    public const string MemoryInfluencedImplicit = "MapZanaInfluenced";
    public const string Enchant = "MapMoreZanaInfluenceFewerDropsEnchant";
    public const int MaxUses = 3;

    public enum Refusal { None, WrongBase, Corrupted, Mirrored, Maximum }

    /// <summary>Why the orb is refused on <paramref name="item"/>, or <see cref="Refusal.None"/>.</summary>
    public static Refusal Check(ItemCatalog catalog, Item item)
    {
        var mods = catalog.Mods;
        if (catalog.ByHash(item.TypeHash) is not { } type || !CurrencyEffects.IsMap(item, type)
            || mods.ById(MemoryInfluencedImplicit) is not { } influenced || item.Mods.All(m => m.Hash != influenced.Hash))
            return Refusal.WrongBase;
        if (item.Mirrored) return Refusal.Mirrored;
        if (item.Corrupted || ItemModStats.IsLockedByCorruption(item, mods)) return Refusal.Corrupted;
        return Uses(mods, item) >= MaxUses ? Refusal.Maximum : Refusal.None;
    }

    /// <summary>How many orbs the map has had: its enchant's strand value over one orb's.</summary>
    static int Uses(ModCatalog mods, Item item)
    {
        if (mods.ById(Enchant) is not { } enchant
            || item.Mods.FirstOrDefault(m => m.Hash == enchant.Hash) is not { Values: [_, int strands, ..] }) return 0;
        int perOrb = enchant.RangeAt(1).Max;
        return perOrb > 0 ? strands / perOrb : 0;
    }

    /// <summary>The map after one Orb of Intention, or null when it is refused and nothing is spent.</summary>
    public static Item? Apply(ItemCatalog catalog, Item item, Random random)
    {
        if (Check(catalog, item) != Refusal.None || catalog.Mods.ById(Enchant) is not { } enchant) return null;
        int uses = Uses(catalog.Mods, item) + 1;
        var one = enchant.Roll(ModSection.Enchant, random).Values;
        var mods = item.Mods.Where(m => m.Hash != enchant.Hash).ToList();
        mods.Add(new ItemMod(ModSection.Enchant, enchant.Hash, [.. one.Select(v => v * uses)]));
        return item with { Mods = mods };
    }
}
