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
    public const ushort FastForwardId = 0x264, TowerBuildId = 0x265,
        HudVisibleId = 0x266, EncounterStateId = 0x267, LaneUpdateId = 0x268, HudSnapshotId = 0x269,
        ResourceId = 0x26a;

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

    /// <summary>Encounter HUD states for S→C 0x267 / 0x269 (0x1403b6ea0 / 0x1403b7520).</summary>
    public const uint StateIdle = 0, StateActive = 1, StateVictory = 2, StateDefeat = 3, StateEnded = 4;

    /// <summary>Lane icon states for S→C 0x268 / 0x269 (0x1403b6ea0..0x1403b7348).</summary>
    public const byte LanePortalBossActive = 0, LanePortalActive = 1, LanePortalInactive = 2,
        LanePortalBossInactive = 3, LaneChestOpen = 4, LaneChestClosed = 5, LaneHidden = 6;

    /// <summary>One Blight lane HUD entry (11 bytes, reader 0x1421bbdb0): u32 BE laneId, u8 state, u8 portalCount,
    /// u8 isBoss, u16 BE BlightEncounterTypes row, u16 BE BlightRewardTypes row.</summary>
    public readonly record struct BlightLaneHud(uint LaneId, byte State, byte PortalCount, bool IsBoss,
        ushort EncounterTypeRow, ushort RewardTypeRow)
    {
        internal void Write(LoginWriter w) => w
            .U32(LaneId).U8(State).U8(PortalCount).U8((byte)(IsBoss ? 1 : 0))
            .U16(EncounterTypeRow).U16(RewardTypeRow);
    }

    /// <summary>S→C 0x266 (reader 0x140e27980, dispatch 0xc7): show or hide the Blight HUD.</summary>
    public static byte[] HudVisible(bool visible) =>
        new LoginWriter().U16(HudVisibleId).U8((byte)(visible ? 1 : 0)).ToArray();

    /// <summary>S→C 0x267 (reader 0x1421bbaf0, dispatch 0xc8): Blight encounter state (0..4).</summary>
    public static byte[] EncounterState(uint state) =>
        new LoginWriter().U16(EncounterStateId).U32(state).ToArray();

    /// <summary>S→C 0x268 (reader 0x1421bc0c0 → 0x1421bbdb0, dispatch 0xc9): upsert one Blight lane entry.</summary>
    public static byte[] LaneUpdate(BlightLaneHud lane)
    {
        var w = new LoginWriter().U16(LaneUpdateId);
        lane.Write(w);
        return w.ToArray();
    }

    /// <summary>S→C 0x269 (reader 0x1421bc340, dispatch 0xca): full Blight HUD snapshot (visibility, encounter state,
    /// lanes, pump HP/MaxHP, fast-forward countdown seconds, encounter bounding box, and tower resources).</summary>
    public static byte[] HudSnapshot(bool visible, uint state, IReadOnlyList<BlightLaneHud> lanes,
        uint pumpHp, uint pumpMaxHp, float fastForwardTimerSec,
        int minX, int minY, int maxX, int maxY, uint towerResources)
    {
        var w = new LoginWriter().U16(HudSnapshotId).U8((byte)(visible ? 1 : 0)).U32(state)
            .U8((byte)Math.Min(lanes.Count, byte.MaxValue));
        for (int i = 0; i < lanes.Count && i < byte.MaxValue; i++) lanes[i].Write(w);
        return w.U32(pumpHp).U32(pumpMaxHp)
            .U32(BitConverter.SingleToUInt32Bits(fastForwardTimerSec))
            .U32((uint)minX).U32((uint)minY).U32((uint)maxX).U32((uint)maxY)
            .U32(towerResources).ToArray();
    }
}
