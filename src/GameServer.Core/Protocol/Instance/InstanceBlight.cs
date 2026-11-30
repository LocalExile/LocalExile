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
        PumpDurabilityId = 0x266, EncounterStateId = 0x267, LaneUpdatesId = 0x268, HudSnapshotId = 0x269,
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

    /// <summary>Encounter HUD states for S→C 0x267 / 0x269 (0x1403b9936 / 0x1403ba240).</summary>
    public const byte StateIdle = 0, StateActive = 1, StateVictory = 2, StateDefeat = 3, StateEnded = 4;

    /// <summary>Lane icon states for S→C 0x268 / 0x269 (0x1403b6ea0 jump table 0x1403b734c):
    /// 0/1 = PortalInActive (or PortalBossInActive when IsBoss), 2 = PortalActive/PortalBossActive,
    /// 3 = ChestUnopened (displays BlightRewardTypes icon), 4 = ChestOpened, 5/6 = hidden.</summary>
    public const byte LanePortalInactive = 1, LanePortalActive = 2,
        LaneChestClosed = 3, LaneChestOpen = 4, LaneHidden = 5;

    /// <summary>Sentinel row for "none" in <see cref="BlightLaneHud.EncounterTypeRow"/> and <see cref="BlightLaneHud.RewardTypeRow"/>.</summary>
    public const byte NoRow = 0xff;

    /// <summary>One Blight lane HUD entry (10 bytes, reader 0x1421bbdb0): u32 BE laneId, u8 state, u8 portalCount,
    /// u8 isBoss, u8 bossActive, u8 BlightEncounterTypes row (0xff = none), u8 BlightRewardTypes row (0xff = none).</summary>
    public readonly record struct BlightLaneHud(uint LaneId, byte State, byte PortalCount, bool IsBoss, bool BossActive,
        byte EncounterTypeRow = NoRow, byte RewardTypeRow = NoRow)
    {
        internal void Write(LoginWriter w) => w
            .U32(LaneId).U8(State).U8(PortalCount)
            .U8((byte)(IsBoss ? 1 : 0)).U8((byte)(BossActive ? 1 : 0))
            .U8(EncounterTypeRow).U8(RewardTypeRow);
    }

    static void WriteLanes(LoginWriter w, IReadOnlyList<BlightLaneHud> lanes)
    {
        int count = Math.Min(lanes.Count, byte.MaxValue);
        w.U8((byte)count);
        for (int i = 0; i < count; i++) lanes[i].Write(w);
    }

    /// <summary>S→C 0x266 (reader 0x140e27980, handler 0x14215a2a1): updates current pump durability (u8).</summary>
    public static byte[] PumpDurability(byte hp) =>
        new LoginWriter().U16(PumpDurabilityId).U8(hp).ToArray();

    /// <summary>S→C 0x267 (reader 0x1421bbaf0, handler 0x14215a2c5): Blight encounter state (u8, 0..4).</summary>
    public static byte[] EncounterState(byte state) =>
        new LoginWriter().U16(EncounterStateId).U8(state).ToArray();

    /// <summary>S→C 0x268 (reader 0x1421bc0c0 → 0x1421bbdb0, handler 0x14215a2ea): upsert Blight lane entries (u8 count + 10-byte entries).</summary>
    public static byte[] LaneUpdates(IReadOnlyList<BlightLaneHud> lanes)
    {
        var w = new LoginWriter().U16(LaneUpdatesId);
        WriteLanes(w, lanes);
        return w.ToArray();
    }

    /// <summary>S→C 0x269 (reader 0x1421bc340, handler 0x14215a46f): full Blight HUD snapshot in exact client wire order:
    /// lanes (u8 count + 10-byte entries), u32 BE pumpHp, u32 BE pumpMaxHp, 4× i32 BE encounter grid bounds
    /// (minX, minY, maxX, maxY), u32 BE towerResources, u8 encounterState, f32 BE fastForwardTimerSec.</summary>
    public static byte[] HudSnapshot(IReadOnlyList<BlightLaneHud> lanes,
        uint pumpHp, uint pumpMaxHp, int minX, int minY, int maxX, int maxY,
        uint towerResources, byte state, float fastForwardTimerSec)
    {
        var w = new LoginWriter().U16(HudSnapshotId);
        WriteLanes(w, lanes);
        return w.U32(pumpHp).U32(pumpMaxHp)
            .U32((uint)minX).U32((uint)minY).U32((uint)maxX).U32((uint)maxY)
            .U32(towerResources).U8(state)
            .U32(BitConverter.SingleToUInt32Bits(fastForwardTimerSec)).ToArray();
    }
}
