using GameServer.Core.Protocol.Instance;

/// <summary>Legion crystals and Vagan's safehouse use the same fresh Enshrouded item.</summary>
public static class EnshroudedItems
{
    // Both sources must be able to produce a usable donor. A missing mapping must never consume a unique.
    public static IEnumerable<ModCatalog.Mod> Implicits(ItemCatalog catalog, string name)
    {
        if (!GameDataCatalog.VestigialMods.TryGetValue(UniqueCatalog.NameKey(name), out var ids)) yield break;
        foreach (string id in ids)
            if (id.StartsWith("Divergent", StringComparison.Ordinal)
                && catalog.Mods.ById(id) is { Domain: 1, GenerationType: 3 } mod)
                yield return mod;
    }

    public static Item Create(ItemCatalog.BaseType enshrouded, Item target, string name)
    {
        uint word = target.NameWords.Count > 0 ? target.NameWords[0] : 0;
        var data = new Dictionary<string, string>
        {
            [Item.CocoonedItemContentKey] = Convert.ToHexString(Component(word, target.VisualIdentity)),
            [OriginalKey] = name,
        };
        return ItemCatalog.Create(enshrouded) with
        {
            ItemLevel = target.ItemLevel, Identified = true, ContentData = data,
        };
    }

    /// <summary>Variants Tested needed per Variant Rarity. ESTIMATED: neither the client data nor the wiki gives it.</summary>
    public const uint VariantsNeeded = 100;
    public const string OriginalKey = "Legion.EnshroudedOriginal";

    /// <summary>The CocoonedItem component (13-items.md, the fields read off the tooltip): u8 +0x18 (not shown), u8 +0x19
    /// the Variant Rarity (of 3), u32 +0x1c the Variants Tested needed, u32 +0x20 the Variants Tested in hundredths, the
    /// original unique's Words HASH32, u32 +0x24 (not shown), its ItemVisualIdentity HASH16. A fresh item: nothing tested.</summary>
    public static byte[] Component(uint word, ushort visual)
    {
        var bytes = new byte[Item.CocoonedItemEmptySize];
        BitConverter.TryWriteBytes(bytes.AsSpan(2), VariantsNeeded);
        BitConverter.TryWriteBytes(bytes.AsSpan(10), word);
        BitConverter.TryWriteBytes(bytes.AsSpan(18), visual);
        return bytes;
    }
}
