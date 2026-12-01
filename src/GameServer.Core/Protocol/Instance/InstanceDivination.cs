using System.Buffers.Binary;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>The native NPC divination window.</summary>
public static class InstanceDivination
{
    public const byte InventoryRow = 27, Ui = 0x0c;
    public const ushort TurnInId = 0x19a;
    public const int TurnInLength = 2;
    public const ushort MoveId = 0xea;
    public const int MoveLength = 8;
    public sealed record Move(uint ItemId, bool Expanded, bool IntoWindow);
    public static Move ReadMove(ReadOnlySpan<byte> message) =>
        new(BinaryPrimitives.ReadUInt32BigEndian(message[2..]), message[6] != 0, message[7] != 0);

    public const ushort TurnInEffectId = 0x015c;

    public static byte[] Open(uint visual = 0) => InstanceWaypoints.OpenUi(Ui, visual);

    /// <summary>S→C 0x015c (instance group, vtable 0x1431767c8, read 0x140911270, handler 0x142156b54 → 0x140bb2f90):
    /// triggers the divination card turn-in UI reveal/animation for <paramref name="cardBaseItemTypeHash"/> (<c>BaseItemTypes.HASH32</c>).</summary>
    public static byte[] TurnInEffect(uint cardBaseItemTypeHash) =>
        new LoginWriter().U16(TurnInEffectId).U32(cardBaseItemTypeHash).ToArray();
}
