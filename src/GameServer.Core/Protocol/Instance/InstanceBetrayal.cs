using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>Betrayal (Immortal Syndicate) native messages. The module supplies the board and state;
/// this class frames the fixed 3.29 layouts.</summary>
public static class InstanceBetrayal
{
    public const ushort BoardId = 0x024a, ResearchEvidenceHpId = 0x024d, StateListId = 0x024e,
        State250Id = 0x0250, State251Id = 0x0251, AvailabilityId = 0x0252;

    public const int BoardLength = 0xbb;

    /// <summary>S→C 0x024a (class 0x1435e7700, read 0x1421baf10, write 0x1421baec0; 189 bytes):
    /// the fixed 187-byte Investigation block after the opcode.</summary>
    public static byte[] Board(ReadOnlySpan<byte> data)
    {
        if (data.Length != BoardLength) throw new ArgumentException($"board must be {BoardLength} bytes", nameof(data));
        return new LoginWriter().U16(BoardId).Bytes(data).ToArray();
    }

    /// <summary>S→C 0x024d (class 0x1435e79e0, read 0x1421bb690, write 0x1421bb510; 5 + 4n bytes):
    /// Research evidence live HP fractions: u8 done (0 = active, 1 = finished), u16 BE count,
    /// then count big-endian IEEE-754 f32 values in [0, 1].</summary>
    public static byte[] ResearchEvidenceHp(bool done, IReadOnlyList<float> fractions)
    {
        ArgumentNullException.ThrowIfNull(fractions);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fractions.Count, ushort.MaxValue);
        var w = new LoginWriter().U16(ResearchEvidenceHpId).U8(done ? (byte)1 : (byte)0).U16((ushort)fractions.Count);
        for (int i = 0; i < fractions.Count; i++) w.U32(BitConverter.SingleToUInt32Bits(fractions[i]));
        return w.ToArray();
    }

    /// <summary>S→C 0x024e (class 0x1435e71e0, read 0x1421bb3c0, write 0x1421bb250; 10 + 4n bytes):
    /// Research evidence HUD (0x14038f8b0 / 0x140390540): u32 BE required survivor count (+0xd818), u32 BE count,
    /// then count raw little-endian u32 icon indices (0..5 into LabEvidence1..6). Empty values clear the slots.</summary>
    public static byte[] StateList(uint primary, IReadOnlyList<uint> values)
    {
        var w = new LoginWriter().U16(StateListId).U32(primary).U32((uint)values.Count);
        foreach (uint value in values) w.RawU32(value);
        return w.ToArray();
    }

    /// <summary>S→C 0x0250 (class 0x1435e6608, read 0x1421bb7f0; 6 bytes): Transportation caravan progress float
    /// (IEEE-754 bits as u32 BE into instance +0x3170; 0..1 displays bar, -1 shows failure banner, &gt;1 hides).</summary>
    public static byte[] State250(uint value) => new LoginWriter().U16(State250Id).U32(value).ToArray();

    /// <summary>S→C 0x0251 (class 0x1435e6608, read 0x1421bb7f0; 6 bytes): Transportation caravan speed float
    /// (IEEE-754 bits as u32 BE into instance +0x31f0).</summary>
    public static byte[] State251(uint value) => new LoginWriter().U16(State251Id).U32(value).ToArray();

    /// <summary>S→C 0x0252 (class 0x1435e6ce8, read 0x1421bb9a0, write 0x1421bb8e0; 22 bytes):
    /// five raw little-endian u32 results: row 0 sentinel then the four BetrayalJobs divisions.</summary>
    public static byte[] Availability(IReadOnlyList<uint> results)
    {
        if (results.Count != 5) throw new ArgumentException("availability needs five u32 results", nameof(results));
        var w = new LoginWriter().U16(AvailabilityId);
        foreach (uint result in results) w.RawU32(result);
        return w.ToArray();
    }
}
