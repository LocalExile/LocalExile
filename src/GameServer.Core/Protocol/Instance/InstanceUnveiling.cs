using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Jun's Unveiling window (Inventories row 33, <c>BetrayalUnveiling</c>). Its panel (<c>0x140c1de40</c>) sends C→S
/// <c>0x0243</c> when Unveil is pressed and C→S <c>0x0245</c> (shared with the Divine Font, <see cref="InstanceLabyrinth.CraftApplyId"/>)
/// with the chosen option's index; S→C <c>0x0244</c> carries the options it shows.
/// </summary>
public static class InstanceUnveiling
{
    /// <summary>S→C 0x7b kind of the <c>UnveilingWindow</c> screen (the client's screen-name table at 0x142fd89f0, the entry
    /// at 0x142fd9278).</summary>
    public const byte WindowUi = 0x21;

    /// <summary>C→S 0x0243 (2 bytes, the id only): Unveil pressed with an item in the slot.</summary>
    public const ushort RequestId = 0x0243;

    /// <summary>C→S 0x0245 (3 bytes): the chosen option's index (<c>u8</c>, the panel's option <c>+0x350</c>).</summary>
    public const ushort ChooseId = InstanceLabyrinth.CraftApplyId;

    /// <summary>S→C 0x0244 (read 0x1421b4170, dispatcher case 0xb7 → instance <c>+0xd9a0</c>, then the panel): <c>u8 count</c>,
    /// per option <c>u16 BE Mods.HASH16</c> and one signed compact int per stat of that mod (the client counts the mod's
    /// stats, 0x142436bc0). An empty list clears the options.</summary>
    public const ushort OptionsId = 0x0244;

    public static byte[] Options(IReadOnlyList<ItemMod> options)
    {
        int count = Math.Min(options.Count, byte.MaxValue);
        var w = new LoginWriter().U16(OptionsId).U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            w.U16(options[i].Hash);
            foreach (int value in options[i].Values) InstanceProtocol.CompactInt(w, value);
        }
        return w.ToArray();
    }
}
