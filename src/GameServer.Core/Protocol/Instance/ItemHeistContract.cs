namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The HeistContract item component (reader <c>0x1424ac770</c>, writer <c>0x1424ac540</c>): <c>u32 LE</c> seed (+0x18),
/// <c>u8</c> area level (+0x1c), <c>u8</c> HeistObjectives row (an out-of-range row reads as none), <c>u8</c> job
/// count, <c>u8</c> NPC count, then <c>jobCount × (u8 HeistJobs row, u8 level)</c> and <c>npcCount × u8</c> HeistNPCs
/// row. Saved in <see cref="Item.ContentData"/> under <see cref="Item.HeistContractContentKey"/> as these bytes in hex.
/// </summary>
public sealed record HeistContractState(uint Seed, byte AreaLevel, byte Objective, IReadOnlyList<HeistJob> Jobs, IReadOnlyList<byte> Npcs)
{
    public IReadOnlyList<HeistJob> Jobs { get; init => field = Owned.List(value); } = Owned.List(Jobs);
    public IReadOnlyList<byte> Npcs { get; init => field = Owned.List(value); } = Owned.List(Npcs);

    internal void Write(BlobWriter writer)
    {
        int jobs = Math.Min(Jobs.Count, byte.MaxValue), npcs = Math.Min(Npcs.Count, byte.MaxValue);
        writer.U32(Seed).U8(AreaLevel).U8(Objective).U8((byte)jobs).U8((byte)npcs);
        for (int i = 0; i < jobs; i++) writer.U8(Jobs[i].Row).U8(Jobs[i].Level);
        for (int i = 0; i < npcs; i++) writer.U8(Npcs[i]);
    }

    /// <summary>The component's bytes in hex, as <see cref="Item.ContentData"/> keeps them.</summary>
    public string ToHex()
    {
        var w = new BlobWriter();
        Write(w);
        return Convert.ToHexString(w.ToArray());
    }

    /// <summary>Reads saved bytes back; null when they are malformed.</summary>
    public static HeistContractState? FromHex(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0 || !hex.All(char.IsAsciiHexDigit)) return null;
        byte[] b = Convert.FromHexString(hex);
        if (b.Length < 8) return null;
        int jobs = b[6], npcs = b[7];
        if (b.Length != 8 + jobs * 2 + npcs) return null;
        return new(BitConverter.ToUInt32(b, 0), b[4], b[5],
            [.. Enumerable.Range(0, jobs).Select(i => new HeistJob(b[8 + i * 2], b[9 + i * 2]))],
            [.. b.AsSpan(8 + jobs * 2, npcs).ToArray()]);
    }
}
