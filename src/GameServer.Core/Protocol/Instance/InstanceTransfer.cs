using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Changing area through an area transition, and the instance chooser (Agents/docs/protocol/09-area-change.md).
/// <para>Flow: C→S 0x24 (use skill on the area transition object) → S→C 0x2b4 (change area: the client displays the HUD
/// "Entering &lt;area&gt;" banner, stores any loading-screen override, and answers C→S 0x2cd, built by 0x14214efe0) →
/// server creates and pre-generates the destination instance while "Entering &lt;area&gt;" is shown → S→C 0x27 (the
/// destination instance's address, ticket and key, on the current instance connection: hides the banner, pushes the
/// loading screen and opens the new connection), or S→C 0x2b5 on refusal (hides the banner without connecting). In game
/// nothing listens to login 0x14 (the login connection's listener list at +0x298 is empty), so an area change cannot
/// come from Auth.
/// With Ctrl held the 0x24 flags carry 0x0004, and the server answers 0xae (instance list) instead, which opens the
/// client's InstanceChooserWindow (ShowForTransition(area, vector&lt;ClientInstanceListEntry&gt;, bool)).</para>
/// </summary>
public static class InstanceTransfer
{
    public const ushort UseSkillOnObjectId = 0x24, ChangeAreaId = 0x2b4, CancelChangeAreaId = 0x2b5,
        InstanceListId = 0xae, LeaveAreaAckId = 0x2cd, ConnectInstanceId = 0x27, ChooseInstanceId = 0xaf;

    /// <summary>0x27's transition type (+0x89) as official servers send it; the client plays <c>PortalEnter</c> for the two
    /// portals (0x140d57090).</summary>
    public const byte TransitionExit = 0, TransitionTownPortal = 1, TransitionWaypoint = 2, TransitionMapPortal = 5;

    /// <summary>The length of a C→S 0x2cd at the start of <paramref name="data"/> (writer 0x141fa6480): u16 id, u16 BE byte
    /// count, then that many bytes (u16 6 and 0x360 bytes: 870 in all). Null until its header has arrived.</summary>
    public static int? LeaveAreaAckLength(ReadOnlySpan<byte> data) =>
        data.Length < 4 ? null : 4 + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data[2..]);

    /// <summary>C→S 0xaf (3 bytes): the instance chooser's pick, u8 row of the last 0xae list, or <see cref="NewInstanceRow"/>
    /// for the "New" row (captured live 2026-10-16: 00AFFF on New with an empty list).</summary>
    public const byte NewInstanceRow = 0xff;

    /// <summary>0x24 flag bit set when Ctrl is held (seen as 0x040c vs 0x0408 on area transition clicks).</summary>
    public const ushort CtrlFlag = 0x0004;

    /// <summary>0x24 flag bit set while the inventory panel is open (0x040a vs 0x0408 on ground item clicks, live
    /// 2026-10-18): the picked-up item goes to the cursor instead of the inventory.</summary>
    public const ushort InventoryOpenFlag = 0x0002;

    /// <summary>0x24 / 0x018f flag bit set when the client's <c>auto_equip</c> UI option is enabled (3.29.3c,
    /// <c>0x14011f2ae</c> via <c>0x1419138c0</c>): a picked-up ground item equips into a compatible empty slot when the
    /// character meets its requirements.</summary>
    public const ushort AutoEquipFlag = 0x0008;

    /// <summary>0x24 flag bit set when Alt is held and the target has an NPC component (the client's 0x1401285b0, which
    /// also sets 0x0400: GetKeyState(VK_MENU) after the lookup of "NPC" among the target's components). With
    /// <see cref="CtrlFlag"/> it chooses an NPC's shortcut (17-npcs.md §3).</summary>
    public const ushort AltFlag = 0x0200;

    /// <summary>0x24 / 0x018f flag bit set only on the initial fresh press (3.29.3c <c>0x1401285b0</c>), cleared on
    /// held-button repeat ticks.</summary>
    public const ushort InitialPressFlag = 0x0400;

    /// <summary>
    /// C→S 0x24 (12 bytes, 0x25's sibling aimed at an object): u32 target object id, u16 skill id (0x0266 = interact,
    /// seen on area transitions), u16 sequence, u16 flags (0x0408; | 0x0004 with Ctrl; | 0x0200 with Alt on an NPC).
    /// </summary>
    public sealed record UseSkillOnObject(uint TargetId, ushort SkillId, ushort Sequence, ushort Flags)
    {
        public bool Ctrl => (Flags & CtrlFlag) != 0;
        public bool Alt => (Flags & AltFlag) != 0;
        public bool AutoEquip => (Flags & AutoEquipFlag) != 0;
        public bool InitialPress => (Flags & InitialPressFlag) != 0;

        /// <summary>The use's start (0x1ab) has already gone to the client: a lockstep client's frame pass sends it before
        /// the handler runs, so the handler sends none of its own. A second start put the client back to its from cell
        /// and had it path again (live 2026-11-03: two cells and a frame lost on every pickup).</summary>
        public bool Started { get; init; }
    }

    public static UseSkillOnObject ReadUseSkillOnObject(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U16(), r.U16(), r.U16());
    }

    /// <summary>
    /// S→C 0x2b4 (class 0x1435ca918, write 0x141f99270; dispatcher case 0xe8): u16 destination WorldAreas.HASH16, u16
    /// LoadingScreenOverrides row (1-based, 0 = the area's default). The handler notifies the listeners at +0x6d70
    /// (0x140d5acb0 → InGameUI +0x570 0x140dc70b0, which shows ClientStrings 695 "Entering {0}" and records the override
    /// on LoadingState +0x88a without pushing the loading screen yet) and calls 0x14214efe0, which sends C→S 0x2cd once
    /// (+0xcd4a) and flushes. An unknown hash is fatal ("Instance sent change area notification that does not exist").
    /// </summary>
    public static byte[] ChangeArea(ushort destinationHash16, ushort loadingScreen = 0) =>
        new LoginWriter().U16(ChangeAreaId).U16(destinationHash16).U16(loadingScreen).ToArray();

    /// <summary>
    /// S→C 0x2b5 (empty message 0x1431768d8; dispatcher case 0xe9 → +0x6df0 → 0x140d60720 → InGameUI +0x578 0x140dc73a0):
    /// hides the HUD "Entering &lt;area&gt;" banner shown by 0x2b4 when a transfer is refused or cancelled. Does not
    /// reset the one-shot 0x2cd flag (+0xcd4a).
    /// </summary>
    public static byte[] CancelChangeArea() => new LoginWriter().U16(CancelChangeAreaId).ToArray();

    /// <summary>
    /// S→C 0x27 (class vtable 0x1435e7180, write 0x1421a4760, read 0x1421a4900; dispatcher case 0xe): connect to another
    /// instance. Fields in wire order: str host (+0x10), u16 port (+0x86), u32 IPv4 (+0x30), u32 (+0x34, unused: never
    /// passed on, GGG sends 0), u16 area HASH16 (+0x84), u32 ticket (+0x38), u8 (+0x88, unused the same way), u8 transition type (+0x89),
    /// 64-byte instance key (+0x3c), 8-byte Data8 (+0x7c: key bytes 8..15 of the C→S 0x0E SipHash digest). The handler
    /// builds the same instance-details object as login 0x14 (0x142179ff0: host, port, ip, ticket,
    /// area, key, data8, u8 +0x89) and hands it to the game state's listener at instance+0xa00, which calls
    /// 0x140d57090 ("Got Instance Details from login server") and opens the new instance connection.
    /// <paramref name="transitionType"/> (+0x89, details +0x84) is how the player leaves: the listener plays the
    /// <c>PortalEnter</c> sound for 1 and 5 (0x140d57090). Official servers send 0 through an exit, 1 a town portal,
    /// 2 a waypoint and 5 a map-device portal.
    /// </summary>
    public static byte[] ConnectInstance(string host, ushort port, uint ticket, ushort areaHash16, byte[] key64, byte[]? data8 = null,
        byte transitionType = 0)
    {
        uint ip = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(System.Net.IPAddress.Parse(host).GetAddressBytes());
        return new LoginWriter().U16(ConnectInstanceId).Str(host).U16(port).U32(ip).U32(0).U16(areaHash16).U32(ticket)
            .U8(0).U8(transitionType).Fixed(key64, 64).Fixed(data8 ?? new byte[8], 8).ToArray();
    }

    /// <summary>One row of the instance chooser (ClientInstanceListEntry, 0x28 bytes in the client). Live 2026-10-16: the
    /// u64 shows as "Created" (unix seconds, local time) and the u32 as "Time Left" (seconds); an empty name list shows
    /// "None". The client answers with the row index (0xaf), so no instance id is sent.</summary>
    public sealed record InstanceListEntry(ulong CreatedUnix, uint SecondsLeft, byte U8, IReadOnlyList<string> Players);

    /// <summary>
    /// S→C 0xae (class 0x1435e7900, write 0x1421a8c70; dispatcher case 0x2e → listeners +0x6cf0): u16 area HASH16, u8
    /// (+0x14), u8 n entries; each: raw u64 (+0x00, created, unix seconds), u32 BE (+0x08, seconds left), u8 (+0x0c),
    /// u8 m + m × wstr (+0x10, player names).
    /// </summary>
    public static byte[] InstanceList(ushort areaHash16, IReadOnlyList<InstanceListEntry> entries, byte u14 = 0)
    {
        var w = new LoginWriter().U16(InstanceListId).U16(areaHash16).U8(u14).U8(checked((byte)entries.Count));
        foreach (var e in entries)
        {
            w.RawU64(e.CreatedUnix).U32(e.SecondsLeft).U8(e.U8).U8(checked((byte)e.Players.Count));
            foreach (var p in e.Players) w.WStr(p);
        }
        return w.ToArray();
    }
}
