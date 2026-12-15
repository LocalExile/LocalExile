using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>Ultimatum's native messages. The module supplies the trial, choices and rewards; this class only frames them.</summary>
public static class InstanceUltimatum
{
    public const byte RulesetRow = 114;
    public const ushort WithdrawId = 0x16a, ChoiceId = 0x16b, ProgressId = 0x16d, EncounterId = 0x16e, ChoicesId = 0x16f;

    public readonly record struct Choice(byte Index, bool Confirmed);

    /// <summary>C→S 0x16b (0x1417609e0 / 0x141fa2cb0): an offered index byte, then a confirmation byte.</summary>
    public static bool TryReadChoice(ReadOnlySpan<byte> message, out Choice choice)
    {
        choice = default;
        if (message.Length != 4 || message[0] != 1 || message[1] != 0x6b || message[2] > 2 || message[3] > 1) return false;
        choice = new(message[2], message[3] != 0);
        return true;
    }

    /// <summary>C→S 0x16a (0x1406acc80): the native Take Rewards button, with no payload.</summary>
    public static bool IsWithdraw(ReadOnlySpan<byte> message) => message.Length == 2 && message[0] == 1 && message[1] == 0x6a;

    /// <summary>S→C 0x16d (0x141f98f90). The legacy Progress API takes two big-endian inventory IDs.
    /// The first is the next reward (0x140693cf0), the second the bank (0x140695140), both in manager 1.
    /// Use 0xffffffff for an absent inventory. The first ID enables selection at 0x1406a1e50.</summary>
    public static byte[] Progress(uint current, uint target) =>
        new LoginWriter().U16(ProgressId).U32(current).U32(target).ToArray();

    /// <summary>S→C 0x16e (0x140e27920): UltimatumEncounters row, not its HASH16.</summary>
    public static byte[] Encounter(byte row) => new LoginWriter().U16(EncounterId).U8(row).ToArray();

    /// <summary>S→C 0x16f (0x1421b5c70, reader 0x1421b5d90). The five bytes are player count,
    /// zero-based round, round limit, Trialmaster override (0x140694460) and selected index (255 for none).
    /// Historical parameter names are retained for named callers. The two modifier vectors have big-endian u16 counts and raw little-endian
    /// UltimatumModifiers row indices (0x1421bfb90), unlike ordinary network u16 vectors. The receiver's
    /// 0x14232db30 bounds-checks each index and multiplies it by the 0xee-byte row size; HASH16 is not a wire key here.</summary>
    public static byte[] Choices(uint stage, float remainingSeconds, byte round, byte firstFlag, byte secondFlag,
        bool stopTime, byte selectedIndex, IReadOnlyList<ushort> active, IReadOnlyList<ushort> offered)
    {
        var w = new LoginWriter().U16(ChoicesId).U32(stage).U32(BitConverter.SingleToUInt32Bits(remainingSeconds))
            .U8(round).U8(firstFlag).U8(secondFlag).U8(stopTime ? (byte)1 : (byte)0).U8(selectedIndex);
        WriteModifiers(w, active);
        WriteModifiers(w, offered);
        return w.ToArray();
    }

    static void WriteModifiers(LoginWriter writer, IReadOnlyList<ushort> values)
    {
        if (values.Count > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(values));
        writer.U16((ushort)values.Count);
        foreach (ushort value in values) writer.U8((byte)value).U8((byte)(value >> 8));
    }

    /// <summary>Ruleset 114 sub 0 (0x141760b30): separate little-endian item inventory ID (+0x174).
    /// Manager 1 resolves it at 0x141761151. The decision panel uses 0x16d.</summary>
    public static byte[] RewardInventory(uint inventory) =>
        InstanceRulesets.Data(RulesetRow, new BlobWriter().U8(0).U32(inventory).ToArray());

    /// <summary>Ruleset 114 sub 1: u32 LE count then pairs of u32 LE coordinates for the Conquer rune arrows.</summary>
    public static byte[] RuneArrows(IReadOnlyList<(uint X, uint Y)> cells)
    {
        var w = new BlobWriter().U8(1).U32((uint)cells.Count);
        foreach (var cell in cells) w.U32(cell.X).U32(cell.Y);
        return InstanceRulesets.Data(RulesetRow, w.ToArray());
    }

    /// <summary>Ruleset 114 sub 3 (0x141760b30:120-133): mode byte 3 then one signed byte stored at +0x1f4
    /// and dispatched to 0x1417658a0 when it changes. 3.29 retail sends only 0 at trial entry and end; do not
    /// guess a nonzero meaning.</summary>
    public static byte[] RuleMode3(sbyte value = 0) =>
        InstanceRulesets.Data(RulesetRow, new BlobWriter().U8(3).U8(unchecked((byte)value)).ToArray());

    /// <summary>S→C 0x170 (0x1421a6f10): u8 count and raw 8-byte records, u32 LE offer index, u8 confirmed,
    /// three padding bytes. 0x140697900 tallies selections and confirmations by index. The offer count itself
    /// represents withdrawal (0x1406acc80, 0x1417608b0).</summary>
    public static byte[] Votes(IReadOnlyList<(uint Index, byte Confirmed)> votes)
    {
        if (votes.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(votes));
        var w = new LoginWriter().U16(0x170).U8((byte)votes.Count);
        foreach (var vote in votes)
            w.Bytes(new BlobWriter().U32(vote.Index).U8(vote.Confirmed).U8(0).U8(0).U8(0).ToArray());
        return w.ToArray();
    }
}
