namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The base magic properties both items (their Mods component) and monsters (their ObjectMagicProperties component)
/// carry, read by 0x142208700: u16 flags (bits 0-2 rarity, bit 3 identified, one bit per mod list, bit 7 a custom name,
/// bit 8 Words.dat name parts), u8 (+0x7a), then the lists in the reader's order: bit 4 (implicit), 6 (enchant),
/// 10 (scourge), 11 (hidden), and only when identified the name (bit 7: u32 length + UTF-16; else bit 8: u8 n × u32
/// Words.dat HASH32) and bit 5 (explicit). A list is u8 count + mods; a mod (0x142436e50) is its u16 Mods.dat HASH16
/// and a signed compact value per stat of the row (Agents/docs/protocol/13-items.md §2a).
/// </summary>
public static class MagicProperties
{
    public const ushort Identified = 0x08, CustomName = 0x80, NameWords = 0x100;

    static readonly ModSection[] Order = [ModSection.Implicit, ModSection.Enchant, ModSection.Scourge, ModSection.Hidden];

    /// <summary>Writes the base magic properties. Unidentified objects send no explicit list and no name;
    /// <paramref name="customName"/> wins over <paramref name="nameWords"/> (the reader takes bit 7 first).</summary>
    public static void Write(BlobWriter w, byte rarity, bool identified, IReadOnlyList<ItemMod> mods,
        IReadOnlyList<uint>? nameWords = null, string? customName = null, byte u7a = 0) =>
        Write(w, rarity, identified, mods, null, 0, nameWords, customName, u7a);

    public static void Write(BlobWriter w, byte rarity, bool identified, IReadOnlyList<ItemMod> mods,
        byte? alternateQualityType, byte alternateQuality,
        IReadOnlyList<uint>? nameWords = null, string? customName = null, byte u7a = 0)
    {
        bool custom = identified && customName is { Length: > 0 };
        bool words = identified && !custom && nameWords is { Count: > 0 };
        ushort flags = (ushort)(rarity & 7 | (identified ? Identified : 0) | (custom ? CustomName : 0) | (words ? NameWords : 0));
        if (alternateQualityType is not null) flags |= 0x200;

        int modCount = mods.Count;
        if (modCount == 0)
        {
            w.U16(flags).U8(u7a);
            if (alternateQualityType is byte q0) w.U8(q0).U8(alternateQuality);
            WriteName(w, custom, customName, words, nameWords);
            return;
        }

        // Slots 0..4 map to Implicit, Enchant, Scourge, Hidden, Explicit.
        Span<int> counts = stackalloc int[5];
        for (int i = 0; i < modCount; i++)
        {
            var section = mods[i].Section;
            if (!identified && section == ModSection.Explicit) continue;
            flags |= (ushort)(1 << (byte)section);
            int slot = section switch
            {
                ModSection.Implicit => 0,
                ModSection.Enchant => 1,
                ModSection.Scourge => 2,
                ModSection.Hidden => 3,
                ModSection.Explicit => 4,
                _ => -1,
            };
            if (slot >= 0) counts[slot]++;
        }

        w.U16(flags).U8(u7a);
        if (alternateQualityType is byte quality) w.U8(quality).U8(alternateQuality);
        for (int s = 0; s < Order.Length; s++)
            if (counts[s] > 0) WriteSection(w, mods, Order[s], counts[s]);
        // The name comes between the lists read for every object and the identified-only explicit list.
        WriteName(w, custom, customName, words, nameWords);
        if (counts[4] > 0) WriteSection(w, mods, ModSection.Explicit, counts[4]);
    }

    static void WriteName(BlobWriter w, bool custom, string? customName, bool words, IReadOnlyList<uint>? nameWords)
    {
        if (custom) w.WStr32(customName!);
        else if (words)
        {
            int n = Math.Min(nameWords!.Count, 255);
            w.U8((byte)n);
            for (int i = 0; i < n; i++) w.U32(nameWords[i]);
        }
    }

    static void WriteSection(BlobWriter w, IReadOnlyList<ItemMod> mods, ModSection section, int count)
    {
        int limit = Math.Min(count, 255);
        w.U8((byte)limit);
        int written = 0;
        for (int i = 0; i < mods.Count && written < limit; i++)
        {
            var m = mods[i];
            if (m.Section != section) continue;
            w.U16(m.Hash);
            var vals = m.Values;
            for (int j = 0; j < vals.Count; j++) w.CompactI(vals[j]);
            written++;
        }
    }
}
