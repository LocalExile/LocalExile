using System.Buffers.Binary;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The Menagerie's Blood Altar (<c>BestiaryAltar</c>, S→C 0x7b kind 0x17) and the captured-beast list behind it.
/// Read from 3.29.3c: the altar panel lives at UI +0x7f8 (opened by 0x140dd9140, listener of instance +0x2478); it shows
/// the BestiaryCrafting inventory (row 31) and the BestiaryRecipes rows, checks each recipe against the session's beast list
/// (+0xd708, 0xe0-byte entries: 0x141f807f0 / 0x141f80980 / 0x141f80be0) and sends <see cref="CraftId"/> with the selected
/// row. The beast list and the Bestiary progress bits arrive with <see cref="BeastsId"/> and <see cref="ProgressId"/>; the
/// panel ignores a recipe click until the list has arrived once (session +0xcd46).
/// </summary>
public static class InstanceBestiary
{
    /// <summary>S→C 0x7b kind of the Blood Altar (<c>BestiaryAltar</c> in the screen table at 0x142fd89f0). Its payload is
    /// not read (case 0x17 of 0x142169dd0 signals instance +0x2478 without arguments).</summary>
    public const byte AltarUi = 0x17;

    /// <summary>C→S 0x21d (4 bytes, class 0x1435ca200, writer 0x141f99160, sender 0x140b76230): the altar's craft button.
    /// u16 BE: the selected BestiaryRecipes row (the panel divides the row pointer's offset by the 0x66-byte row size).</summary>
    public const ushort CraftId = 0x21d;
    public const int CraftLength = 4;

    public static ushort ReadCraft(ReadOnlySpan<byte> message) => BinaryPrimitives.ReadUInt16BigEndian(message[2..]);

    /// <summary>C→S 0x21e (2 bytes, senders 0x1407f35b0, 0x140761440, 0x140b76c50): the Bestiary book or the altar asks for the
    /// beast list, once per session while it has not arrived (session +0xcd46 clear, +0xcd48 marks the request). No payload.</summary>
    public const ushort RequestBeastsId = 0x21e;
    public const int RequestBeastsLength = 2;

    /// <summary>C→S 0x222 (4 bytes, class 0x1435ca200, senders 0x140817600 with Ctrl held, 0x140817840 after the confirmation):
    /// the Bestiary book's Release Beast. u16 BE: the beast's id in the list.</summary>
    public const ushort ReleaseId = 0x222;

    /// <summary>C→S 0x221 (4 bytes, beside Release): [ESTIMATE] a Bestiary Orb used on a beast in the Bestiary, u16 BE the
    /// beast's id in the list, as Release.</summary>
    public const ushort ItemiseId = 0x221;
    public const int ReleaseLength = 4;

    public static ushort ReadRelease(ReadOnlySpan<byte> message) => BinaryPrimitives.ReadUInt16BigEndian(message[2..]);

    /// <summary>S→C 0x21b (dispatcher case 0xa2, read 0x1421ba0f0): the captured beasts. u16 BE count, then per beast a
    /// u8 length (at most 0xe0) and that many raw bytes of the beast's 0xe0-byte entry (the rest stays zero). An empty
    /// session list takes the whole list; a non-empty one appends it (with the "New Beast Captured" notification).</summary>
    public const ushort BeastsId = 0x21b;

    /// <summary>S→C 0x21c (dispatcher case 0xa3, read 0x1421bfb90): beasts leave the list. u16 BE count, then each beast's
    /// u16 id as stored (little-endian, the vector is copied raw).</summary>
    public const ushort RemoveBeastsId = 0x21c;

    /// <summary>S→C 0x220 (dispatcher case 0xa4, whose r13 is the session + 8): 112 raw bytes copied to session +0xd720
    /// (sets +0xcd47), the bit field itself: bit n is <c>byte[n &gt;&gt; 3] &amp; (1 &lt;&lt; (n &amp; 7))</c>. Bits 0..0x1ff
    /// are read per BestiaryCapturableMonsters row (0x142171fe0), bits 0x200 + row per BestiaryRecipes row (the altar,
    /// 0x140b783a3, for rows below 0x180: the last 48 bytes). The altar lists a recipe whose Achievements column is not
    /// empty only when its bit is set (button +0x338, 0x1408191c0); the others are always listed.</summary>
    public const ushort ProgressId = 0x220;
    public const int ProgressBytes = 112;
    const int ProgressBitsOffset = 0;
    public const int RecipeBitBase = 0x200;
    public const int MaxRecipeRows = 0x180;
    public const int MaxCapturableRows = 0x200;

    /// <summary>One beast. Entry layout (altar 0x141f803a0 / 0x141f80640, book 0x140813d00, mods 0x1424ab520): u16 id +0x00 (the
    /// panels' selection key; 0xffff means none), three u32 Words keys +0x04..+0x0f (a rare beast's name, 0 for none), u16
    /// MonsterVarieties HASH16 +0x10, u8 level +0x12, u8 rarity +0x13 (0 normal … 3 unique), u8 mod-blob length +0x14 and the
    /// blob from +0x15: u8 count, then per mod u16 Mods HASH16, u8 value count and that many i16 values. An unknown mod
    /// hash is an error on the client ("Mod did not exist"), so only known mods may be sent.</summary>
    public readonly record struct Beast(ushort Id, ushort VarietyHash, byte Level, byte Rarity,
        IReadOnlyList<uint>? NameWords = null, IReadOnlyList<(ushort Hash, IReadOnlyList<int> Values)>? Mods = null);

    const int HeaderLength = 0x15, MaxEntry = 0xe0;

    static byte[] Entry(Beast b)
    {
        var blob = new List<byte> { 0 };
        int count = 0;
        foreach (var (hash, values) in b.Mods ?? [])
        {
            int size = 3 + 2 * Math.Min(values.Count, 255);
            if (count == 255 || HeaderLength + blob.Count + size > MaxEntry) break;
            blob.Add((byte)hash); blob.Add((byte)(hash >> 8)); blob.Add((byte)Math.Min(values.Count, 255));
            foreach (int v in values.Take(255))
            {
                short value = (short)Math.Clamp(v, short.MinValue, short.MaxValue);
                blob.Add((byte)value); blob.Add((byte)(value >> 8));
            }
            count++;
        }
        blob[0] = (byte)count;
        var entry = new byte[HeaderLength + (count == 0 ? 0 : blob.Count)];
        BinaryPrimitives.WriteUInt16LittleEndian(entry, b.Id);
        var words = b.NameWords ?? [];
        for (int i = 0; i < 3 && i < words.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4 + 4 * i), words[i]);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(0x10), b.VarietyHash);
        entry[0x12] = b.Level;
        entry[0x13] = b.Rarity;
        entry[0x14] = (byte)(count == 0 ? 0 : blob.Count);
        if (count > 0) blob.CopyTo(entry, HeaderLength);
        return entry;
    }

    public static byte[] Beasts(IReadOnlyList<Beast> beasts)
    {
        int count = Math.Min(beasts.Count, ushort.MaxValue);
        var entries = beasts.Take(count).Select(Entry).ToList();
        var message = new byte[4 + entries.Sum(e => 1 + e.Length)];
        BinaryPrimitives.WriteUInt16BigEndian(message, BeastsId);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)count);
        int at = 4;
        foreach (var entry in entries)
        {
            message[at++] = (byte)entry.Length;
            entry.CopyTo(message, at);
            at += entry.Length;
        }
        return message;
    }

    public static byte[] RemoveBeasts(IReadOnlyList<ushort> ids)
    {
        int count = Math.Min(ids.Count, ushort.MaxValue);
        var message = new byte[4 + count * 2];
        BinaryPrimitives.WriteUInt16BigEndian(message, RemoveBeastsId);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)count);
        for (int i = 0; i < count; i++) BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(4 + i * 2), ids[i]);
        return message;
    }

    /// <summary>The progress bits: the captured BestiaryCapturableMonsters rows and the unlocked BestiaryRecipes rows.</summary>
    public static byte[] Progress(IEnumerable<int> capturableRows, IEnumerable<int> recipeRows)
    {
        var message = new byte[2 + ProgressBytes];
        BinaryPrimitives.WriteUInt16BigEndian(message, ProgressId);
        const int bitsAt = 2 + ProgressBitsOffset;
        void Set(int bit)
        {
            if (bit >= 0 && bitsAt + (bit >> 3) < message.Length) message[bitsAt + (bit >> 3)] |= (byte)(1 << (bit & 7));
        }
        foreach (int row in capturableRows) if (row is >= 0 and < MaxCapturableRows) Set(row);
        foreach (int row in recipeRows) if (row is >= 0 and < MaxRecipeRows) Set(RecipeBitBase + row);
        return message;
    }
}
