using System.Buffers.Binary;

namespace GameServer.Core.Protocol.Instance;

/// <summary>The Horticrafting Station's craft request (C→S 0x274): the HarvestCraftOptions HASH16 of the selected row.</summary>
public static class InstanceHarvest
{
    // The recipe row's HASH16, e.g. ReforgeFire 0xa3e5; captured live on 2026-10-27.
    public const ushort CraftId = 0x274;
    public const int CraftLength = 4;

    public static ushort ReadCraft(ReadOnlySpan<byte> message) => BinaryPrimitives.ReadUInt16BigEndian(message[2..]);

    /// <summary>C→S 0xf8 (8 bytes, writer 0x141f993f0, sender 0x14216eb70): Ctrl + click an item between main/expanded
    /// inventory and HarvestCraftingItem (row 43) while the Horticrafting Station is open.
    /// u32 BE item id (+2), u8 fromExpanded (+6), u8 intoStation (+7).</summary>
    public const ushort QuickMoveItemId = 0xf8;
    public const int QuickMoveItemLength = 8;

    public static InstanceItems.LeagueWindowMove ReadQuickMoveItem(ReadOnlySpan<byte> m) =>
        new(BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6] != 0, m[7] != 0);

    /// <summary>C→S 0xf9 (10 bytes, writer 0x141fa0040, sender 0x140312da0): Ctrl + click an item into or out of
    /// HarvestCraftingItem (row 43) while the Horticrafting Station is open (from inventory or stash tab).
    /// u32 BE item id (+2), u8 flags (+6), u16 BE stash tab (+7), u8 intoStation (+9).</summary>
    public const ushort MoveItemId = 0xf9;
    public const int MoveItemLength = 10;

    public readonly record struct MoveItem(uint ItemId, byte Flags, ushort Tab, bool IntoStation);

    public static MoveItem ReadMoveItem(ReadOnlySpan<byte> m) =>
        new(BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6], BinaryPrimitives.ReadUInt16BigEndian(m[7..]), m[9] != 0);

    /// <summary>C→S 0x275 (6 bytes, class 0x1431767e8 / writer 0x140911210 / sender 0x140c8c070): clicking the
    /// Harvest crop label's button sends the crop Irrigator's object id (u32 BE).</summary>
    public const ushort ActivateCropId = 0x275;
    public const int ActivateCropLength = 6;

    public static uint ReadActivateCrop(ReadOnlySpan<byte> m) => BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    // S→C 0x276 (dispatcher case 0xce, writer 0x1421b4a50, reader 0x1421b4acc): u16 message id then one u32 BE whose
    // low 16 bits (AX, stored at +10) the Harvest panel reads. 0 clears the pending craft state cleanly; a nonzero value
    // is a 1-based BackendErrors.dat id that shows an error banner instead. The panel never receives an item id here.
    public const ushort CraftResultId = 0x276;
    public const int CraftResultLength = 6;
    public static byte[] CraftResult(ushort itemId = 0) =>
        [CraftResultId >> 8, CraftResultId & 0xff, 0, 0, (byte)(itemId >> 8), (byte)itemId];

    /// <summary><c>Rulesets.dat</c> row 105 (<c>HarvestRules</c>): toggles idle plot Harvest buttons on the client
    /// via S→C <c>0x02c9</c>. Snapshot mode <c>0</c> is 3 bytes; incremental mode <c>1</c> is the exact 7 bytes
    /// required by client <c>0x14168e017</c>.</summary>
    public const byte HarvestRulesetRow = 105;

    public static byte[] HarvestRulesSnapshot(bool inProgress, byte rulesetRow = HarvestRulesetRow) =>
        InstanceRulesets.Data(rulesetRow, [0, (byte)(inProgress ? 1 : 0), 0]);

    public static byte[] HarvestRulesUpdate(bool inProgress, byte rulesetRow = HarvestRulesetRow) =>
        InstanceRulesets.Data(rulesetRow, [1, (byte)(inProgress ? 1 : 0), 0, 0, 0, 0, 0]);
}
