using System.Buffers.Binary;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// An area's environment overrides: S→C 0xdf carries the list. The message is
/// <c>u16 id, u8 count, then per environment (u16 Environments row, u8 slot, f32 seconds)</c>; the
/// packet REPLACES the area's whole override list, so the empty list clears it. Multi-layer areas
/// can address non-zero slots (e.g. slot 1 in Breach/map layers, slot 6 in Eye of the Storm).
/// </summary>
public static class InstanceEnvironments
{
    public const ushort DataId = 0x00df;

    /// <summary>S→C 0xdf: the area's environment overrides, as (Environments row, seconds) pairs on slot 0.</summary>
    public static byte[] Data(params (ushort Row, double Seconds)[] envs)
    {
        if (envs.Length > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(envs));
        var w = new LoginWriter().U16(DataId).U8((byte)envs.Length);
        Span<byte> seconds = stackalloc byte[4];
        foreach (var (row, secs) in envs)
        {
            BinaryPrimitives.WriteSingleBigEndian(seconds, (float)secs);
            w.U16(row).U8(0).Bytes(seconds);
        }
        return w.ToArray();
    }

    /// <summary>S→C 0xdf: the area's environment overrides, as (Environments row, slot, seconds) triples.</summary>
    public static byte[] Data(IReadOnlyList<(ushort Row, byte Slot, double Seconds)> envs)
    {
        if (envs.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(envs));
        var w = new LoginWriter().U16(DataId).U8((byte)envs.Count);
        Span<byte> seconds = stackalloc byte[4];
        for (int i = 0; i < envs.Count; i++)
        {
            var (row, slot, secs) = envs[i];
            BinaryPrimitives.WriteSingleBigEndian(seconds, (float)secs);
            w.U16(row).U8(slot).Bytes(seconds);
        }
        return w.ToArray();
    }
}
