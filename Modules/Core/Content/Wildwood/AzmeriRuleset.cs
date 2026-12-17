using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Wildwood;

/// <summary>
/// Wire framing for <c>Rulesets.dat</c> row 145 (<c>0x91</c>, <c>AzmeriRules</c>):
/// <c>S→C 0x02c9</c> modes 0–9, <c>S→C 0x001e</c> <c>azmeri_register_big_threat</c>,
/// and <c>C→S 0x02ca</c> dust converter submissions.
/// </summary>
public static class AzmeriRuleset
{
    public const byte RulesetRow = 0x91;
    public const string BigThreatEvent = "azmeri_register_big_threat";

    // AzmeriWoodsDustType.dat row order (S→C 0x02c9 modes 2 & 6 and C→S 0x02ca).
    // Note: MapWisps.Kinds uses [0=Vivid/Warden, 1=Wild/Voodoo, 2=Primal/Primalist].
    public const int DustWild = 0;   // Voodoo (purple)
    public const int DustVivid = 1;  // Warden (yellow)
    public const int DustPrimal = 2; // Primalist (blue)
    public const int DustTypeCount = 3;

    public readonly record struct LightBurst(
        float Elapsed,
        float Duration,
        int X,
        int Y,
        int Radius,
        bool HasSecond = false,
        int X2 = 0,
        int Y2 = 0,
        int Radius2 = 0);

    /// <summary>Converts Wildwood wire order <c>[Wild, Vivid, Primal]</c> into <see cref="MapWisps.Kinds"/> order
    /// <c>[Vivid, Wild, Primal]</c>.</summary>
    public static int[] ToMapWispsOrder(int wild, int vivid, int primal) => [vivid, wild, primal];

    /// <summary>Mode 0: full darkness/fuel/feature-room snapshot sent when entering or rejoining the Wildwood.</summary>
    public static byte[] Snapshot(
        int trackerX,
        int trackerY,
        uint remainingFuel,
        uint maxFuel,
        ReadOnlySpan<bool> revealedFeatureRooms,
        IReadOnlyList<LightBurst> bursts,
        ReadOnlySpan<byte> darknessGrid,
        byte rulesetRow = RulesetRow)
    {
        var w = new BlobWriter()
            .U8(0)
            .I32(trackerX)
            .I32(trackerY)
            .U32(remainingFuel)
            .U32(maxFuel);

        int bitsetBytes = (revealedFeatureRooms.Length + 7) >> 3;
        for (int b = 0; b < bitsetBytes; b++)
        {
            byte mask = 0;
            int baseIdx = b * 8;
            for (int bit = 0; bit < 8 && baseIdx + bit < revealedFeatureRooms.Length; bit++)
                if (revealedFeatureRooms[baseIdx + bit]) mask |= (byte)(1 << bit);
            w.U8(mask);
        }

        int burstCount = Math.Min(bursts.Count, byte.MaxValue);
        w.U8((byte)burstCount);
        for (int i = 0; i < burstCount; i++)
        {
            var burst = bursts[i];
            w.F32(burst.Elapsed)
             .F32(burst.Duration)
             .I32(burst.X)
             .I32(burst.Y)
             .I32(burst.Radius)
             .U8(burst.HasSecond ? (byte)1 : (byte)0);
            if (burst.HasSecond)
                w.I32(burst.X2).I32(burst.Y2).I32(burst.Radius2);
        }

        byte[] compressed = darknessGrid.IsEmpty ? [] : InstanceShop.CompressLz4RawBlock(darknessGrid);
        if (compressed.Length > ushort.MaxValue)
            throw new InvalidOperationException($"Azmeri darkness snapshot exceeds u16 wire cap ({compressed.Length} bytes).");

        w.U16((ushort)compressed.Length);
        if (compressed.Length > 0) w.Bytes(compressed);
        return InstanceRulesets.Data(rulesetRow, w.ToArray());
    }

    /// <summary>Mode 1: updates Sacred Wisp remaining and maximum fuel (refuel glow plays when remaining increases).</summary>
    public static byte[] Fuel(uint remainingFuel, uint maxFuel, byte rulesetRow = RulesetRow) =>
        InstanceRulesets.Data(rulesetRow, new BlobWriter().U8(1).U32(remainingFuel).U32(maxFuel).ToArray());

    /// <summary>Mode 2: updates the player's collected wisp wallet <c>(Wild, Vivid, Primal)</c> and plays orb pickups.</summary>
    public static byte[] WispWallet(ushort wild, ushort vivid, ushort primal, byte rulesetRow = RulesetRow) =>
        InstanceRulesets.Data(rulesetRow, new BlobWriter().U8(2).U16(wild).U16(vivid).U16(primal).ToArray());

    /// <summary>Mode 3: sets the entity ID tracked by the client's per-frame darkness burn (player or Guiding Light).</summary>
    public static byte[] LightTracker(uint entityId, byte rulesetRow = RulesetRow) =>
        InstanceRulesets.Data(rulesetRow, new BlobWriter().U8(3).U32(entityId).ToArray());

    /// <summary>Mode 5: spawns an expanding light burst (used by <c>AzmeriLightBomb</c> and clearing reveals).</summary>
    public static byte[] AddLightBurst(int x, int y, int radius, float duration, byte rulesetRow = RulesetRow) =>
        InstanceRulesets.Data(rulesetRow, new BlobWriter().U8(5).I32(x).I32(y).I32(radius).F32(duration).ToArray());

    /// <summary>Mode 6: triggers the exit wisp dispersal swirl VFX at the Twisted Burrow.</summary>
    public static byte[] DisperseWisps(int x, int y, ushort wild, ushort vivid, ushort primal, byte rulesetRow = RulesetRow) =>
        InstanceRulesets.Data(rulesetRow, new BlobWriter().U8(6).I32(x).I32(y).U16(wild).U16(vivid).U16(primal).ToArray());

    /// <summary>Modes 7, 8, and 9: toggles client darkness presentation flags.</summary>
    public static byte[] DarknessFlag(byte mode, byte rulesetRow = RulesetRow)
    {
        if (mode is < 7 or > 9) throw new ArgumentOutOfRangeException(nameof(mode));
        return InstanceRulesets.Data(rulesetRow, [mode]);
    }

    /// <summary>Registers a notable Wildwood threat entity with the client ruleset via <c>S→C 0x001e</c>.</summary>
    public static byte[] RegisterBigThreat(uint entityId) => InstanceRulesets.Event(BigThreatEvent, entityId);

    /// <summary>Decodes <c>C→S 0x02ca</c> for <c>AzmeriRules</c>: sub-id 0 converts wisps at an <c>AzmeriDustConverter</c>.</summary>
    public static bool TryReadConvertDust(ReadOnlySpan<byte> payload, out uint converterEntityId, out byte targetDustType)
    {
        converterEntityId = 0;
        targetDustType = 0;
        if (payload.Length != 6 || payload[0] != 0) return false;
        converterEntityId = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..5]);
        targetDustType = payload[5];
        return converterEntityId != 0 && targetDustType < DustTypeCount;
    }
}
