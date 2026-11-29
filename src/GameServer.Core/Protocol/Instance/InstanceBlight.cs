using System.Buffers.Binary;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Blight wire messages: fast-forward (C→S 0x0264), tower construction during a pump defence (C→S 0x0265, S→C 0x026a),
/// and oil anointing at Sister Cassia's <c>BlightCraftingWindow</c> (S→C 0x7b kind 0x28, C→S 0x00f4 quick-move,
/// C→S 0x026b anoint craft) or the Blight stash tab (C→S 0x026b with the tab's inventory id).
/// </summary>
public static class InstanceBlight
{
    public const ushort FastForwardId = 0x264, TowerBuildId = 0x265, ResourceId = 0x26a;

    /// <summary>S→C 0x7b OpenUi kind for Cassia's <c>BlightCraftingWindow</c> (3.29.3c screen table <c>0x142fcd610</c>).</summary>
    public const byte CraftingWindowUi = 0x28;

    /// <summary>C→S 0x026b (6 bytes, writer 0x140911210, senders 0x1403b2580/0x1403b4150 and 0x140b3b910/0x140b24090):
    /// anoint the target item using the placed oils. Payload is a single u32 BE target inventory id: 0 for Cassia's
    /// <c>BlightCraftingWindow</c> (rows 36/37), or the Blight stash tab's inventory id (<c>0x800 + tab</c>).</summary>
    public const ushort AnointId = 0x026b;
    public const int AnointLength = 6;

    /// <summary>C→S 0x00f4 (9 bytes, writer 0x141f9fa30, sender 0x14216ea60, caller 0x14030fe2b): Ctrl + click between
    /// main/expanded inventory and Cassia's <c>BlightCraftingInput</c> (row 36) / <c>BlightCraftingItem</c> (row 37).
    /// u32 BE item id (+2), u8 fromExpanded (+6), u8 intoWindow (+7), u8 isItemSlot (+8).</summary>
    public const ushort AnointMoveId = 0x00f4;
    public const int AnointMoveLength = 9;

    public readonly record struct AnointMove(uint ItemId, bool FromExpanded, bool IntoWindow, bool IsItemSlot);

    /// <summary>Fixed lengths of C→S 0x264 and C→S 0x265.</summary>
    public const int FastForwardLength = 2, TowerBuildLength = 10;

    /// <summary>C→S 0x265, 10 bytes: the opcode, a u32 target object (a foundation, or the tower to upgrade) and a u32
    /// BlightTowers row, both big-endian. The row is one of the target's NextUpgradeOptions.</summary>
    public static (uint Target, uint Tower) ReadTowerBuild(ReadOnlySpan<byte> m) => m.Length < TowerBuildLength
        ? throw new ArgumentException($"C→S 0x265 is {TowerBuildLength} bytes, not {m.Length}", nameof(m))
        : (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), BinaryPrimitives.ReadUInt32BigEndian(m[6..]));

    /// <summary>Reads C→S 0x026b's target inventory id (0 = Cassia window, otherwise Blight stash tab inventory id).</summary>
    public static uint ReadAnoint(ReadOnlySpan<byte> m) => m.Length < AnointLength
        ? throw new ArgumentException($"C→S 0x026b is {AnointLength} bytes, not {m.Length}", nameof(m))
        : BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    /// <summary>Reads C→S 0x00f4's Ctrl + click quick-move for Cassia's anoint window.</summary>
    public static AnointMove ReadAnointMove(ReadOnlySpan<byte> m) => m.Length < AnointMoveLength
        ? throw new ArgumentException($"C→S 0x00f4 is {AnointMoveLength} bytes, not {m.Length}", nameof(m))
        : new(BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6] != 0, m[7] != 0, m[8] != 0);

    /// <summary>S→C 0x26a: the resource the client shows and the tower panel spends, as a big-endian u32.</summary>
    public static byte[] Resource(uint total) => new LoginWriter().U16(ResourceId).U32(total).ToArray();
}
