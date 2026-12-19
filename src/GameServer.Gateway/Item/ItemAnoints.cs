using GameServer.Core.Protocol.Instance;

/// <summary>
/// Pure data extraction of Blight anoint passive-hash stats (<c>mod_granted_passive_hash</c>..<c>5</c>) and
/// enchantment-capacity metadata (<c>local_item_can_have_x_additional_enchantments</c>, <c>local_can_be_anointed</c>)
/// from items. No game rules: allocation, deduplication, tattoo reflection and oil crafting live in the Core modules.
/// </summary>
public static class ItemAnoints
{
    /// <summary>The five <c>Mods.dat</c> Ids for anointed passives (<c>ModFamily</c> 3626, <c>GrantedPassive</c>).</summary>
    public static readonly string[] GrantedPassiveModIds =
    [
        "GrantedPassive",
        "GrantedPassive2",
        "GrantedPassive3",
        "GrantedPassive4",
        "GrantedPassive5",
    ];

    /// <summary>Whether <paramref name="statId"/> carries an anointed passive's <c>PassiveSkillGraphId</c>.</summary>
    public static bool IsGrantedPassiveStat(uint statId) => statId is
        Stat.ModGrantedPassiveHash or
        Stat.ModGrantedPassiveHash2 or
        Stat.ModGrantedPassiveHash3 or
        Stat.ModGrantedPassiveHash4 or
        Stat.ModGrantedPassiveHash5;

    /// <summary>Normalises a stored <c>passive_hash</c> value to an unsigned <c>PassiveSkillGraphId</c> (1..65535),
    /// accepting both unsigned values and signed 16-bit negative exports (<c>-28849 == 36687</c>).</summary>
    public static ushort? NormalizePassiveHash(int value)
    {
        int hash = value is >= short.MinValue and < 0 ? unchecked((ushort)value) : value;
        return hash is > 0 and <= ushort.MaxValue ? (ushort)hash : null;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, CachedAnoint> ReadCache = new();
    sealed class CachedAnoint(ModCatalog mods, IReadOnlyList<ushort> passives)
    {
        public readonly ModCatalog Mods = mods;
        public readonly IReadOnlyList<ushort> Passives = passives;
    }

    /// <summary>Every valid <c>PassiveSkillGraphId</c> carried by <paramref name="item"/>'s
    /// <c>mod_granted_passive_hash*</c> modifiers, in mod order. Enchantment mods are always readable; non-enchantment
    /// mods require the item to be identified.</summary>
    public static IReadOnlyList<ushort> Read(Item item, ModCatalog mods)
    {
        if (item.Mods.Count == 0) return [];
        if (ReadCache.TryGetValue(item, out var cached) && ReferenceEquals(cached.Mods, mods))
            return cached.Passives;
        List<ushort>? found = null;
        foreach (var itemMod in item.Mods)
        {
            if (itemMod.Section != ModSection.Enchant && !item.Identified) continue;
            if (mods.ByHash(itemMod.Hash) is not { } mod) continue;
            for (int i = 0; i < mod.Stats.Count && i < itemMod.Values.Count; i++)
            {
                if (!IsGrantedPassiveStat(mod.Stats[i].Id)) continue;
                if (NormalizePassiveHash(itemMod.Values[i]) is ushort graphId)
                    (found ??= []).Add(graphId);
            }
        }
        IReadOnlyList<ushort> result = found ?? (IReadOnlyList<ushort>)[];
        ReadCache.AddOrUpdate(item, new CachedAnoint(mods, result));
        return result;
    }

    /// <summary>The sum of <c>local_item_can_have_x_additional_enchantments</c> on <paramref name="item"/> (e.g. 1 on
    /// Cowl of the Thermophile/Cryophile/Ceraunophile, 3 on Stranglegrasp).</summary>
    public static int AdditionalEnchantments(Item item, ModCatalog mods)
    {
        int total = 0;
        foreach (var itemMod in item.Mods)
        {
            if (itemMod.Section == ModSection.Explicit && !item.Identified) continue;
            if (mods.ByHash(itemMod.Hash) is not { } mod) continue;
            for (int i = 0; i < mod.Stats.Count && i < itemMod.Values.Count; i++)
                if (mod.Stats[i].Id == Stat.LocalItemCanHaveXAdditionalEnchantments)
                    total += itemMod.Values[i];
        }
        return total;
    }

    /// <summary>Whether <paramref name="item"/> carries <c>local_can_be_anointed</c> (e.g. <c>BeltEnchantImplicit</c>).</summary>
    public static bool HasCanBeAnointed(Item item, ModCatalog mods)
    {
        foreach (var itemMod in item.Mods)
        {
            if (itemMod.Section == ModSection.Explicit && !item.Identified) continue;
            if (mods.ByHash(itemMod.Hash) is not { } mod) continue;
            for (int i = 0; i < mod.Stats.Count && i < itemMod.Values.Count; i++)
                if (mod.Stats[i].Id == Stat.LocalCanBeAnointed && itemMod.Values[i] != 0)
                    return true;
        }
        return false;
    }
}
