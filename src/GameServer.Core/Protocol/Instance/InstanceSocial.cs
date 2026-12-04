using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Player-to-player requests: trade, party and friends (captured live 2026-10-28 with two clients in one town).
/// </summary>
public static class InstanceSocial
{
    public const ushort TradeRequestId = 0xba, TradeRequestAcceptId = 0xb0, PartyInviteId = 0x93, FriendAddId = 0x80;
    public const int TradeRequestLength = 6, TradeRequestAcceptLength = 6;

    /// <summary>C→S 0x98 (writer 0x141f9baf0, sender 0x14216f9e0): create or rename a public party (empty description
    /// makes the party private). Wire: wstr description, u8 flag.</summary>
    public const ushort PublicPartyId = 0x98;
    public static (string Description, byte Flag) ReadPublicParty(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return (r.WStr(), r.U8());
    }

    /// <summary>C→S 0xca (writer 0x141f98140, sender 0x14216d6f0): set the account's social status message shown in
    /// S→C 0xa7's second wstr. Wire: wstr status.</summary>
    public const ushort SocialStatusId = 0xca;
    public static string ReadSocialStatus(ReadOnlySpan<byte> m) => new LoginReader(m[2..]).WStr();

    /// <summary>C→S 0x155 (writer 0x141f98140, sender 0x140ab9e50): challenge a player to a duel. Wire: wstr name.</summary>
    public const ushort DuelChallengeId = 0x155;
    public static string ReadDuelChallenge(ReadOnlySpan<byte> m) => new LoginReader(m[2..]).WStr();

    /// <summary>C→S 0x156 (3 bytes, writer 0x140e27920, senders 0x140b10ed0 / 0x140b10f40): accept (1) or decline (0) a duel challenge.</summary>
    public const ushort DuelResponseId = 0x156;
    public const int DuelResponseLength = 3;
    public static bool ReadDuelResponse(ReadOnlySpan<byte> m) => m[2] != 0;

    /// <summary>C→S 0xac (3 bytes, writer 0x140e27920, senders 0x140a6da30 / 0x140a6fa30): refresh the public party noticeboard.
    /// Wire: u8 filter/act byte (+0xcf20).</summary>
    public const ushort PublicPartiesRefreshId = 0xac;
    public const int PublicPartiesRefreshLength = 3;
    public static byte ReadPublicPartiesRefresh(ReadOnlySpan<byte> m) => m[2];

    /// <summary>C→S 0xa2 (6 bytes, writer 0x140911210, senders 0x140a6d910 / 0x140a6d9d0): inspect a public party on the
    /// noticeboard (u32 BE partyId; 0 collapses/unsubscribes).</summary>
    public const ushort PublicPartyInspectId = 0xa2;
    public const int PublicPartyInspectLength = 6;
    public static uint ReadPublicPartyInspect(ReadOnlySpan<byte> m) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    /// <summary>S→C 0xad (vtable 0x1435e6ca8, write 0x1421ab590 → 0x1421c0bf0, read 0x1421ab5e0 → 0x1421c0e10, dispatcher
    /// case 0x2d at 0x142154f52): public party noticeboard listing. Wire: u16 BE count, then per entry: u32 BE partyId
    /// (+0x20), wstr description (+0x00), u8 memberCount (+0x26), u8 minLevel (+0x27), u8 maxLevel (+0x28),
    /// u8 flagsA (+0x24, default 1: the party's allocation mode, shown in the noticeboard tooltip), u8 flagsB (+0x25).</summary>
    public const ushort PublicPartiesId = 0xad;

    public sealed record PublicPartyEntry(uint PartyId, string Description, byte MemberCount, byte MinLevel,
        byte MaxLevel, byte FlagsA = 1, byte FlagsB = 0);

    public static byte[] PublicParties(IReadOnlyList<PublicPartyEntry> entries)
    {
        if (entries.Count > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(entries), entries.Count, "0x00ad counts public parties in u16");
        var w = new LoginWriter().U16(PublicPartiesId).U16((ushort)entries.Count);
        foreach (var e in entries)
            w.U32(e.PartyId).WStr(e.Description).U8(e.MemberCount).U8(e.MinLevel).U8(e.MaxLevel).U8(e.FlagsA).U8(e.FlagsB);
        return w.ToArray();
    }

    /// <summary>S→C 0x157 (class 0x1435ca710, read 0x141f9bb70): duel challenge popup ("{name} challenges you to PvP").
    /// Wire: wstr challenger, u8 partyFlag.</summary>
    public const ushort DuelChallengeNotifyId = 0x157;
    public static byte[] DuelChallengeNotify(string challenger, byte party = 0) =>
        new LoginWriter().U16(DuelChallengeNotifyId).WStr(challenger).U8(party).ToArray();

    /// <summary>C→S 0x179 (writer 0x141f9baf0, sender 0x142171660): invite a player to visit your hideout. Wire: wstr
    /// target name, u8 flag.</summary>
    public const ushort HideoutInviteId = 0x179;
    public static (string Name, byte Flag) ReadHideoutInvite(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return (r.WStr(), r.U8());
    }

    /// <summary>C→S 0x95 (6 bytes): the party invite notification's Accept: u32 BE the party id from S→C 0xa9 (live
    /// 2026-10-29: 0x103, 0x104 for the invites sent).</summary>
    public const ushort PartyAcceptId = 0x95;
    public const int PartyAcceptLength = 6;
    public static uint ReadPartyAccept(ReadOnlySpan<byte> m) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    /// <summary>C→S 0x96 (6 bytes): "Leave Party": u32 BE the party id (live 2026-10-29: 0x101).</summary>
    public const ushort PartyLeaveId = 0x96;
    public const int PartyLeaveLength = 6;

    /// <summary>S→C 0xaa (class 0x1435c9f88, read 0x141fa2ae0; dispatcher case 0x2b, 0x142153495): u32 BE a party id,
    /// u8 a reason. For the client's current party (+0xc680) it resets the party (0x14215ddc0 with an empty one) and fires
    /// its event with the reason; another id is dropped from the known parties (+0xc668). (0xab, case 0x2c, only clears a
    /// pending invite, +0xc730.)</summary>
    public const ushort PartyRemoveId = 0xaa;
    public static byte[] PartyRemove(uint party, byte reason = 0) => new LoginWriter().U16(PartyRemoveId).U32(party).U8(reason).ToArray();

    /// <summary>C→S 0xba (6 bytes): "Trade" on another player: u32 BE that player's object id as the sender sees it.</summary>
    public static uint ReadTradeRequest(ReadOnlySpan<byte> m) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    /// <summary>C→S 0xb0 (6 bytes): the trade request notification's accept: u32 BE the requester's object id.</summary>
    public static uint ReadTradeRequestAccept(ReadOnlySpan<byte> m) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    /// <summary>C→S 0x93: "Invite to Party": wstr the character's name.</summary>
    public static string ReadPartyInvite(ReadOnlySpan<byte> m) => new LoginReader(m[2..]).WStr();

    /// <summary>C→S 0x92 "Travel": the button on a member's row of the party panel, with that member's character name in a
    /// wstr (the packet the party invite's reader reads; captured live 2026-11-14 with 3.29.3c: <c>0092000F</c> then the
    /// name). The client asks and the server moves the player.</summary>
    public const ushort PartyTravelId = 0x92;
    public static string ReadPartyTravel(ReadOnlySpan<byte> m) => new LoginReader(m[2..]).WStr();

    /// <summary>C→S 0x94: "Kick" on a party member, or "Cancel" on a pending invitation, from the Social party tab
    /// (sender 0x140a68080, functor 0x140a95010 / invoke 0x140a9cfa0; the HUD party menu 0x140ab8ed0). The wstr is the
    /// target's character name, the known-player entry's +0x40 that S→C 0xa7 writes at +0x70, not the account name.
    /// The client sends it on a status 1 member row while it leads the party, and on a status 0 row to cancel that
    /// invitation. 0x97 promotes a leader.</summary>
    public const ushort PartyKickId = 0x94;
    public static string ReadPartyKick(ReadOnlySpan<byte> m) => new LoginReader(m[2..]).WStr();

    /// <summary>C→S 0x97: make the named party member leader. Wire: wstr target character.</summary>
    public const ushort PartyPromoteId = 0x97;
    public static string ReadPartyPromote(ReadOnlySpan<byte> m) => new LoginReader(m[2..]).WStr();

    /// <summary>C→S 0x80: wstr name, two independent bytes (0x141f9b7e0).
    /// First byte selects friends (0) or ignore (1); second is add (0), remove/decline (1), accept (2).
    /// Returned U16 packs the native low/high bytes: friend add 0, remove/decline 0x100, accept 0x200.</summary>
    public static (string Name, ushort U16) ReadFriendAdd(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        string name = r.WStr();
        byte operation = r.U8(), kind = r.U8();
        return (name, (ushort)(operation | kind << 8));
    }

    /// <summary>S→C 0xc9: account relation and note. Dispatcher 0x142154d2a: bit 0 accepted,
    /// bit 2 remove. The Friends panel (0x140a3c300) separates incoming invitations from accepted friends using bit 0;
    /// online character metadata comes from 0xa7, not 0xa3 (hideout invitation).</summary>
    public static byte[] FriendRelation(string account, bool accepted, bool remove = false) =>
        new LoginWriter().U16(0xc9).U8((byte)(remove ? 4 : accepted ? 1 : 0)).WStr(account).WStr("").ToArray();

    /// <summary>A known account without an active character: flags zero followed by its offline timestamp.</summary>
    public static byte[] OfflinePlayer(string account, string status = "") =>
        new LoginWriter().U16(KnownPlayerId).WStr(account).WStr(status).U8(0).RawU64(0).ToArray();

    /// <summary>Bytes of a 0x93 at the start of <paramref name="m"/>, or null if it is not complete yet (or invalid).</summary>
    public static int? PartyInviteLength(ReadOnlySpan<byte> m) =>
        MeasurePartyInviteLength(m, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasurePartyInviteLength(ReadOnlySpan<byte> m, out int length)
    {
        length = 0;
        if (m.Length < 2) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(m[2..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        length = 2 + textLength;
        return WireMeasure.Ok;
    }

    /// <summary>Bytes of a <c>u16 id + wstr + u8</c> social message (0x98 public party, 0x179 hideout invite) at the start
    /// of <paramref name="m"/>, or null if it is not complete yet (or invalid).</summary>
    public static int? WStrU8Length(ReadOnlySpan<byte> m) =>
        MeasureWStrU8Length(m, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasureWStrU8Length(ReadOnlySpan<byte> m, out int length)
    {
        length = 0;
        if (m.Length < 2) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(m[2..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        int total = 2 + textLength + 1;
        if (m.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    /// <summary>Bytes of a 0x80 at the start of <paramref name="m"/>, or null if it is not complete yet (or invalid).</summary>
    public static int? FriendAddLength(ReadOnlySpan<byte> m) =>
        MeasureFriendAddLength(m, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasureFriendAddLength(ReadOnlySpan<byte> m, out int length)
    {
        length = 0;
        if (m.Length < 2) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(m[2..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        int total = 2 + textLength + 2;
        if (m.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    /// <summary>0xb8 flags bit 1 with bit 0 clear: a player's trade request. The in-game UI (0x140dca680) looks the wstr
    /// name up among the players it knows (instance +0xc748, 0x14216d4f0) and shows "{name} sent you a trade request"
    /// (ClientStrings 0x441, 0x140afc570). Bit 0 alone shows the requester "Waiting for player to accept trade
    /// request..." (ClientStrings 0x2bd) for the u32 other party; both bits open the trade window.</summary>
    public const byte TradeRequestFlag = 0x02;

    public const ushort KnownPlayerId = 0xa7, ForgetPlayerId = 0xa8, PartyInfoId = 0xa9;

    /// <summary>S→C 0x231 (class 0x1435ca0c8, read 0x141f9d510): u16 monster life percent, u8 players in the area, u8
    /// player scaling. The session handler (0x142159988) sets them at +0xd110 (players), +0xd10c (life) and +0xd108
    /// (scaling) and fires the event the party panel's bonus icons listen to (0x14023d460 → 0x14023d610 → 0x14023bbc0: the
    /// loot icon with 2 players or more, the monster life icon above 100). Being checked live (2026-11-04).</summary>
    public const ushort PartyModifiersId = 0x231;
    public static byte[] PartyModifiers(ushort monsterLife, byte players, byte scaling) =>
        new LoginWriter().U16(PartyModifiersId).U16(monsterLife).U8(players).U8(scaling).ToArray();

    /// <summary>C→S 0x99 (4 bytes, class 0x1435cac90, write 0x141f9bc30): u8 <c>(leader ? 0x80 : 0) | allocation mode</c>
    /// (0 free for all, 1 short, 2 permanent), u8 level scaling (0 enabled, 1 disabled). Bit 7 set: the sender leads its party
    /// and changes it now; clear: only the sender's preference for a party it will lead. Sent on entering the game and whenever
    /// the "default loot allocation" or "party level scaling" option changes.</summary>
    public const ushort PartyOptionsId = 0x99;
    public const int PartyOptionsLength = 4;
    public static (bool Leader, byte Mode, byte Scaling) ReadPartyOptions(ReadOnlySpan<byte> m) => ((m[2] & 0x80) != 0, (byte)(m[2] & 0x7f), m[3]);

    /// <summary>S→C 0xa9 (class 0x1435e7740, write 0x1421a7f90, read 0x1421a8220; dispatcher case 0x2a): u32 +0x68, wstr
    /// +0x28, wstr +0x48, u32 +0x68 again, u8 +0x6e, u8 +0x6c (the party's item allocation mode), u8 +0x6d (its level scaling: 0 enabled, 1 disabled), u8 +0x6f, u8 member count, then per member a
    /// wstr name (an account name: looked up in the known players, 0xa7) and a u8 status. +0x68 is the party id; +0x6e the
    /// receiving player's own index in the list (0xff none); the second wstr the leader's account name.</summary>
    public static byte[] PartyInfo(uint u68, string s28, string s48, byte b6e, byte b6c, byte b6d, byte b6f,
        IReadOnlyList<(string Name, byte Status)> members)
    {
        var w = new LoginWriter().U16(PartyInfoId).U32(u68).WStr(s28).WStr(s48).U32(u68).U8(b6e).U8(b6c).U8(b6d).U8(b6f)
            .U8((byte)members.Count);
        foreach (var (name, status) in members) w.WStr(name).U8(status);
        return w.ToArray();
    }

    /// <summary>
    /// S→C 0xa7 (class 0x1435e6cc8, 0xd0 bytes, write 0x1421a7b10 → 0x141f95e70; dispatcher case 0x28): adds or updates a
    /// player in the client's known-player table (instance +0xc738, an FNV-hashed map keyed by the first wstr, inserted
    /// by 0x14217a4d0 → 0x14217f2b0). The table is what the trade request (0xb8 flag 2, 0x14216d4f0 by character name)
    /// and the party list (0xa9) look players up in; without an entry the request is dropped silently (live 2026-10-28).
    /// Wire: wstr account (key, entry +0x30), wstr (+0x50), u8 flags (bit 0: u16 pair +0xaa/+0xae follows, bit 1: u16
    /// pair +0xb0/+0xb2 follows, bit 2 +0xba: character data, bits 3..6 +0xbb/+0xbc/+0xbd/+0xbe); with bit 2: wstr character
    /// (+0x70), u8 (+0xb9), u8 (+0xb8, the packed class), u16 BE (+0xa8, the area's WorldAreas HASH16: the party panel's row
    /// resolves it (0x140207a95 reads +0xa8, 0x140208210 looks the area up) for the member's area name, so a level shows
    /// "Travelling..."), u16 BE (+0xac), wstr (+0x90),
    /// u8 (+0xb4), then the pairs; without bit 2 a u64 (+0xa0). Read back by 0x141f96140. The bit 1 pair is the portrait
    /// frame (+0xb0) and the portrait (+0xb2), which the party portraits (0x14020b5a0) and social rows (0x140af7970) draw;
    /// the client's own writer leaves the pair out when both are 0.
    /// </summary>
    public static byte[] KnownPlayer(string account, string character, ushort area, byte packedClass = 0, ushort frame = 0, ushort portrait = 0, string status = "", byte level = 0)
    {
        bool look = frame != 0 || portrait != 0;
        var w = new LoginWriter().U16(KnownPlayerId).WStr(account).WStr(status).U8((byte)(look ? 0x06 : 0x04))
            .WStr(character).U8(level).U8(packedClass).U16(area).U16(0).WStr("").U8(0);
        if (look) w.U16(frame).U16(portrait);
        return w.ToArray();
    }
}
