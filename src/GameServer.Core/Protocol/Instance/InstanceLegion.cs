using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>Legion's native messages. The module supplies the encounter state; this class frames it.</summary>
public static class InstanceLegion
{
    public const ushort BreakoutPropagationId = 0x0262;
    public const byte AlertGaugeKind = 6;

    /// <summary>
    /// S→C 0x0262 (world group, class 0x1435e8578, read 0x141fe70a0, write 0x141fe7060; 16 bytes):
    /// object header (victim, order key, checkpoint), then u32 BE source actor. The 3.29 reader is
    /// 0x141f988f0 (the world header) followed by one u32 BE (+0x20); 0x142150ae0 case 0xd2 routes it to the
    /// Life "changed by" listeners. Legion frozen breakouts pair it with the flag-1 0x0261 credit.
    /// </summary>
    public static byte[] BreakoutPropagation(uint victimId, uint killerId, uint orderKey, ushort checkpoint) =>
        new LoginWriter().U16(BreakoutPropagationId).U32(victimId).U32(orderKey).U16(checkpoint)
            .U32(killerId).ToArray();

    /// <summary>S→C 0x0164 kind 6 (0x142150ae0 case 0x6b writes instance +0xd7d4):
    /// the Timeless Conflict alert gauge as a big-endian float bit pattern in [0, 1].</summary>
    public static byte[] AlertGauge(float ratio)
    {
        float clamped = float.IsFinite(ratio) ? Math.Clamp(ratio, 0f, 1f) : 0f;
        return InstanceHeist.HudGauge(BitConverter.SingleToUInt32Bits(clamped), AlertGaugeKind);
    }
}
