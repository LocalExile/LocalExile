using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>Betrayal (Immortal Syndicate) native messages. The module supplies the board and state;
/// this class frames the fixed 3.29 layouts.</summary>
public static class InstanceBetrayal
{
    public const ushort BoardId = 0x024a, ActiveStateId = 0x024b, StateListId = 0x024e,
        State250Id = 0x0250, State251Id = 0x0251, AvailabilityId = 0x0252;

    public const int BoardLength = 0xbb, ActiveStateLength = 40;

    /// <summary>S→C 0x024a (class 0x1435e7700, read 0x1421baf10, write 0x1421baec0; 189 bytes):
    /// the fixed 187-byte Investigation block after the opcode.</summary>
    public static byte[] Board(ReadOnlySpan<byte> data)
    {
        if (data.Length != BoardLength) throw new ArgumentException($"board must be {BoardLength} bytes", nameof(data));
        return new LoginWriter().U16(BoardId).Bytes(data).ToArray();
    }

    /// <summary>S→C 0x024b (class 0x1435e6dc0, read 0x1421bad10, write 0x1421bac80; 42 bytes):
    /// five raw 8-byte records (40 bytes) in their wire byte order. Distinct from the 3.30 44-byte 0x001d
    /// terrain extension; 3.29 reads only these 40 bytes here.</summary>
    public static byte[] ActiveState(ReadOnlySpan<byte> state)
    {
        if (state.Length != ActiveStateLength)
            throw new ArgumentException($"active state must be {ActiveStateLength} bytes", nameof(state));
        return new LoginWriter().U16(ActiveStateId).Bytes(state).ToArray();
    }

    /// <summary>Five little-endian u64 records for <see cref="ActiveState(ReadOnlySpan{byte})"/>.</summary>
    public static byte[] ActiveState(ulong first, ulong second = 0, ulong third = 0, ulong fourth = 0, ulong fifth = 0) =>
        ActiveState(new LoginWriter().RawU64(first).RawU64(second).RawU64(third).RawU64(fourth).RawU64(fifth).ToArray());

    /// <summary>S→C 0x024e (class 0x1435e71e0, read 0x1421bb3c0, write 0x1421bb250; 10 + 4n bytes):
    /// u32 BE primary, u32 BE count, then count raw little-endian u32 values (the vector at +0x10 and
    /// the u32 at +0x28 in the writer).</summary>
    public static byte[] StateList(uint primary, IReadOnlyList<uint> values)
    {
        var w = new LoginWriter().U16(StateListId).U32(primary).U32((uint)values.Count);
        foreach (uint value in values) w.RawU32(value);
        return w.ToArray();
    }

    /// <summary>S→C 0x0250 (class 0x1435e6608, read 0x1421bb7f0; 6 bytes): one u32 BE into instance +0x3170.</summary>
    public static byte[] State250(uint value) => new LoginWriter().U16(State250Id).U32(value).ToArray();

    /// <summary>S→C 0x0251 (class 0x1435e6608, read 0x1421bb7f0; 6 bytes): one u32 BE into instance +0x31f0.</summary>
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
