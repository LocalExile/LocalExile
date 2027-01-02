using System.Buffers.Binary;
using System.Security.Cryptography;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The instance (game server) connection, Agents/docs/re/010. Same framing as login (u16 BE id, fields, no length prefix) and
/// the same field encodings (<see cref="LoginWriter"/> / <see cref="LoginReader"/>). The client opens it after login
/// 0x14 and sends two plaintext messages (0x14214ee50): 0x0F ticket and 0x0E hello. The server answers 0x11 in
/// plaintext. From the byte after it, both directions are Salsa20 keyed by the 64 bytes from 0x14 (client case 1 of
/// dispatcher 0x142150ae0 → 0x140e022d0(key, isClient=1), the same construction as login).
/// </summary>
public static class InstanceProtocol
{
    public const ushort TicketId = 0x0f, HelloId = 0x0e, StartEncryptionId = 0x11, AreaInstanceId = 0x1d, EnterAreaId = 0x21,
        PreloadObjectTypeId = 0x23;

    /// <summary>S→C 0x0023 (6 bytes, dispatcher case 0xc at 0x142151535): preloads a static object type by MurmurHash2
    /// hash (<see cref="InstanceEntities.ObjectTypeHash"/>) via <c>GameObjectTypeRegister::Preload</c> (<c>0x141674420</c>)
    /// before spawning new non-monster entities mid-instance.</summary>
    public static byte[] PreloadObjectType(uint objectTypeHash) =>
        new LoginWriter().U16(PreloadObjectTypeId).U32(objectTypeHash).ToArray();

    /// <summary>Length of the client's plaintext opening: 0x0F (2 + 4) followed by 0x0E (2 + 12 + 4 + 4 + 1 + 1).</summary>
    public const int OpeningLength = 30;

    /// <summary>S→C 0x11 (no fields, class 0x1431768d8): switches both directions to Salsa20.</summary>
    public static byte[] StartEncryption() => new LoginWriter().U16(StartEncryptionId).ToArray();

    public const ushort AddRulesetId = 0x1f;

    /// <summary>S→C 0x1f: u8 Rulesets row, u32 (big-endian, unused by the factories). Unless the instance already holds a
    /// ruleset of that row, the client builds it from its factory table and adds it to the instance's ruleset list
    /// (instance dispatcher 0x142150ae0 case 8, slot 8 0x1415a6800); client code finds a ruleset there by its row.</summary>
    public static byte[] AddRuleset(byte row, uint value = 0) => new LoginWriter().U16(AddRulesetId).U8(row).U32(value).ToArray();

    /// <summary>0x1d's extra data (<see cref="AreaInstance.TerrainData"/>) holding only terrain plugin states: flag bytes
    /// 0x00, 0x01 (second byte bit 0), u8 count, then per plugin its TerrainPlugins <c>__col1</c> id (u16), the state's
    /// length (u16) and the state, little-endian (<c>0x141ecdad0</c> → world +0x70). At generation start the client
    /// creates each listed plugin with its state, then the area's own plugin with an empty one unless listed
    /// (<c>0x141eca930</c>).</summary>
    public static byte[] TerrainPluginStates(IReadOnlyList<(ushort Plugin, byte[] State)> states)
    {
        if (states.Count is 0 or > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(states));
        var bytes = new List<byte> { 0x00, 0x01, (byte)states.Count };
        foreach (var (plugin, state) in states)
        {
            if (state.Length > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(states));
            bytes.AddRange([(byte)plugin, (byte)(plugin >> 8), (byte)state.Length, (byte)(state.Length >> 8)]);
            bytes.AddRange(state);
        }
        return [.. bytes];
    }

    /// <summary>
    /// S→C 0x21 (class 0x1435e65c8, write 0x1421a9710; dispatcher case 10): enter the area. Two stash tab lists
    /// (<see cref="InstanceStash.WriteTabs"/>: the personal stash → instance +0xc498, the trade tabs → +0xc4c8), vec16 of
    /// (u32, u32), wstr, 24 flag bits, u8 +0x7e (world frame length in ms, passed to <c>0x141648b50</c> → world +0x11c),
    /// u8 bits (+0x7b/+0x7c/+0x7d), the rest empty or zero. Its handler (0x14215d6d0) needs the local player entity
    /// (0x22 + 0x2bb) to exist already.
    /// </summary>
    /// <remarks>Flag bit 0 (+0x78) is the active weapon set: set = the second (Weapon2 / Offhand2). The handler copies it
    /// to the session's +0xcd31 (the dispatcher's r13 is the session + 8, so its "[r13+0xcd29]"), as S→C 0xde does.
    /// Flag bit 2 is "this is my own hideout" (→ session +0xcd36); without it the Decorations panel never leaves
    /// "Loading…" (03-area-and-world.md §5).</remarks>
    /// <summary>Default 3.29/3.30 EnterArea flags0 hideout permission bits: allow friends/guild/party (bits 3..5) and
    /// default permission mode 0 (bit 6, instead of falling through to mode 3).</summary>
    public const byte EnterAreaDefaultHideoutPermissions = 0x78;

    /// <summary>Default 3.29/3.30 EnterArea trailing 3-bit <c>CosmeticDisplayFlags</c> byte
    /// (<c>+0x7b/+0x7c/+0x7d</c> → <c>session +0xd5f8..+0xd5fa</c>, matching <c>0x01f3</c>).</summary>
    public const byte EnterAreaDefaultTailBits = 0x03;

    public static byte[] EnterArea(IReadOnlyList<InstanceStash.Tab>? stash = null, bool secondWeaponSet = false,
        byte frameMs = 0, IReadOnlyList<InstanceStash.Tab>? tradeStash = null, bool ownHideout = false,
        uint lockerAffinities = 0) =>
        EnterArea(stash, secondWeaponSet, frameMs, tradeStash, ownHideout, lockerAffinities, hideoutPermissions: 0);

    public static byte[] EnterArea(IReadOnlyList<InstanceStash.Tab>? stash, bool secondWeaponSet,
        byte frameMs, IReadOnlyList<InstanceStash.Tab>? tradeStash, bool ownHideout,
        uint lockerAffinities, byte hideoutPermissions, bool hideoutEditable = false,
        bool paused = false, bool hasOpenPortals = false, byte tailBits = 0)
    {
        var w = new LoginWriter().U16(EnterAreaId);
        InstanceStash.WriteTabs(w, stash ?? []);
        InstanceStash.WriteTabs(w, tradeStash ?? []);
        // Bits 3..5 -> session +0xcd37..+0xcd39 (hideout visit permissions); bit 6 -> session +0xcd30 mode 0.
        byte flags0 = (byte)((secondWeaponSet ? 0x01 : 0) | (ownHideout ? 0x04 : 0) | (hideoutPermissions & 0xf8));
        // 3.29.3c/d EnterArea (0x142150ae0 case 10):
        // bit 9 -> session +0xcd3a (own hideout decorations ready);
        // bits 10..11 -> world->vt[+0x1d8](bit10, bit11) (pause state, only set when actually paused);
        // bits 12..14, 16, 19, 21..22 -> 7 league locker affinities (Heist, Expedition, Sentinel, Relic, Necropolis, Wombgift, Chart);
        // bit 18 -> session +0xe170 (hideout has open map portals).
        byte flags1 = (byte)(
            (hideoutEditable ? 0x02 : 0)
            | (paused ? 0x0c : 0)
            | ((lockerAffinities & (1u << InstanceStash.HeistLockerAffinity)) != 0 ? 0x10 : 0)
            | ((lockerAffinities & (1u << InstanceStash.ExpeditionLockerAffinity)) != 0 ? 0x20 : 0)
            | ((lockerAffinities & (1u << InstanceStash.SentinelLockerAffinity)) != 0 ? 0x40 : 0));
        byte flags2 = (byte)(
            ((lockerAffinities & (1u << InstanceStash.RelicLockerAffinity)) != 0 ? 0x01 : 0)
            | (hasOpenPortals ? 0x04 : 0)
            | ((lockerAffinities & (1u << InstanceStash.NecropolisLockerAffinity)) != 0 ? 0x08 : 0)
            | ((lockerAffinities & (1u << InstanceStash.BrequelLockerAffinity)) != 0 ? 0x20 : 0)
            | ((lockerAffinities & (1u << InstanceStash.DeepwaterLockerAffinity)) != 0 ? 0x40 : 0));
        return w.U16(0).WStr("").Bytes([flags0, flags1, flags2]).U8(frameMs).U8((byte)(tailBits & 0x07)).ToArray();
    }

    /// <summary>C→S 0xdd (3 bytes, built by 0x14216faa0): swap the weapon set. u8: the set wanted (1 the second, 0 the
    /// first; the client sends "current set is the first"). It then waits (session +0xcfa4 = 1) for S→C 0xde.</summary>
    public const ushort SwapWeaponsId = 0xdd;

    /// <summary>C→S 0x193 (6 bytes, class 0x1431767e8, writer 0x140911210, sender 0x14011ecb0): retarget an active
    /// held/channelled action onto a target object (u32 BE target object id). Sent in both lockstep and predictive modes.</summary>
    public const ushort RetargetActionId = 0x0193;
    public const int RetargetActionLength = 6;

    public static uint ReadRetargetAction(ReadOnlySpan<byte> m) =>
        BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    /// <summary>C→S 0x197 (10 bytes, live 2026-10-23 while Cyclone was held) and C→S 0x198 (the same 10 bytes, class and
    /// handler, which a channelled spell that stands still — Winter Orb — sends instead, live 2026-11-09): a channelled
    /// skill goes on, u32 BE x, u32 BE y (grid cells) of the point it is aimed at now (the cursor, not the player). C→S
    /// 0x199 (2 bytes): the channel ends (the button let go). Read from captures.</summary>
    public const ushort ChannelUpdateId = 0x197, ChannelUpdateAltId = 0x198, ChannelEndId = 0x199;

    /// <summary>The channel update in either form the client sends it.</summary>
    public static bool IsChannelUpdate(ushort id) => id is ChannelUpdateId or ChannelUpdateAltId;

    public static (int X, int Y) ReadChannelUpdate(ReadOnlySpan<byte> m) =>
        ((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]), (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[6..]));

    /// <summary>S→C 0xde (3 bytes, class 0x14346cd80, dispatcher case 0x42 at 0x1421554b5): the weapon set. u8 flags: bit 0
    /// the active set (→ session +0xcd31; a change tells the listeners at +0x72f8), bit 1 keeps the client waiting
    /// (session +0xcfa4 = 2), else the wait ends (0). Verified with a live trace, 2026-10-22.</summary>
    public const ushort WeaponSetId = 0xde;

    public static byte[] WeaponSet(bool second) => new LoginWriter().U16(WeaponSetId).U8((byte)(second ? 1 : 0)).ToArray();

    public const ushort TickId = 0x1b, PongId = 0x1c, AreaGeneratedId = 0x7d;

    /// <summary>C→S 0x7d (10 bytes, class 0x1435ca2c0, sent by tick 0x14214f1d0 when generation finishes): u32 BE
    /// tile hash (<c>0x142054070</c>) and u32 BE doodad hash (<c>0x142048e20</c>) from world <c>+0x114</c>. Live
    /// capture (1_1_town seed 1): <c>007D 43E6886D 8EA8DD43</c> (TileHash 1139181677, DoodadHash 2393431363).</summary>
    public static (uint TileHash, uint DoodadHash) ReadAreaGenerated(ReadOnlySpan<byte> m) =>
        (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), BinaryPrimitives.ReadUInt32BigEndian(m[6..]));

    /// <summary>
    /// S→C 0x1c (class 0x1435e77a0, read 0x141fa7150; dispatcher case 5 → 0x14215c280): acknowledges the client's 0x1b
    /// ticks. Fields: u16 server delay (ms, subtracted from the measured round trip), u16 index into the client's queue
    /// of send times (+0xc458; entries up to and including it are dropped), u32 (fed bit by bit into the stream's side
    /// channel at +0xd0; 0 for us). The client's "network: N ms" is now − oldest unacknowledged send, so without 0x1c it
    /// grows forever. One 0x1c with index 0 per received 0x1b keeps the queue empty.
    /// </summary>
    public static byte[] Pong(ushort serverDelayMs = 0, ushort ackIndex = 0, uint sideChannel = 0)
    {
        var buf = new byte[10];
        WritePong(buf, serverDelayMs, ackIndex, sideChannel);
        return buf;
    }

    public static void WritePong(Span<byte> destination, ushort serverDelayMs = 0, ushort ackIndex = 0,
        uint sideChannel = 0)
    {
        if (destination.Length < 10)
            throw new ArgumentException("Destination must be at least 10 bytes.", nameof(destination));
        BinaryPrimitives.WriteUInt16BigEndian(destination, PongId);
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], serverDelayMs);
        BinaryPrimitives.WriteUInt16BigEndian(destination[4..], ackIndex);
        BinaryPrimitives.WriteUInt32BigEndian(destination[6..], sideChannel);
    }

    /// <summary>Encrypted C→S messages whose length is known: 0x1b tick (u8 counter, 4 bytes; 7 in all, sent every
    /// 100–500 ms in state 3 by 0x14214f1d0) and 0x7d area generated (two u32 hashes; 10 in all).</summary>
    public const ushort UseSkillAtLocationId = 0x25, ActionStartedId = 0x1ab;

    /// <summary>The fixed length of a C→S message (<see cref="ClientPackets"/>), null for one read from the message or not listed.</summary>
    public static int? KnownClientLength(ushort id) => ClientPackets.Find(id)?.FixedLength;

    /// <summary>
    /// C→S 0x190 (12 bytes): use an instant skill at a ground point, without an action sequence.
    /// 0x140123640 selects target mode 4; vtable 0x1435cb150's writer 0x141f98850 writes id, x, y and skill
    /// in network byte order. Frostblink Q captured 0190 0000011A 000000DC 0103.
    /// </summary>
    public const ushort UseInstantSkillAtLocationId = 0x190;

    public static (uint X, uint Y, ushort SkillId) ReadUseInstantSkillAtLocation(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return (r.U32(), r.U32(), r.U16());
    }

    /// <summary>
    /// C→S 0x191 (8 bytes, live 2026-10-21): u32 target object id (the player's own for a self-cast), u16 skill id.
    /// An instant skill (Haste, Purity of Elements, Righteous Fire) has no action sequence.
    /// Sender 0x140123640 uses target modes 5/6; captured Haste: 0191 00001000 0105.
    /// </summary>
    public const ushort UseInstantSkillId = 0x191;

    public static (uint TargetId, ushort SkillId) ReadUseInstantSkill(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return (r.U32(), r.U16());
    }

    public const ushort LockstepMoveStartId = 0x018e, LockstepMoveUpdateId = 0x0192, LockstepMoveStopId = 0x0195;

    /// <summary>C→S 0x018f (11 bytes, writer 0x141f98da0: u32 object, u16 skill, u16 flags, u8): lockstep's use of a skill on
    /// an object, instead of 0x24. C→S 0x0196 (u16 skill): release that skill.</summary>
    public const ushort LockstepUseOnObjectId = 0x018f, LockstepSkillStopId = 0x0196;

    /// <summary>C→S 0x018f. u8 0 on a free player, 3 for a request made during a swing, which GGG serves when the swing
    /// ends. Flags: 0x0400 on a new press, 0x0001 attack in place (07 §6, "Action flags"), 0x0008 the client's
    /// auto_equip option.</summary>
    public static (uint ObjectId, ushort SkillId, ushort Flags, byte Extra) ReadLockstepUseOnObject(byte[] b) =>
        (BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(2)), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(6)),
         BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(8)), b[10]);

    /// <summary>S→C 0x194 (id only, instance group, handled on arrival): tells the client to go AFK. It answers at once with
    /// C→S 0x16 <see cref="InstanceItems.AfkCommand"/> and the text "This player is AFK." and changes nothing else until a
    /// server replies to that, so it is a round trip the server can start.</summary>
    public static byte[] AfkRequest() => [0x01, 0x94];

    /// <summary>C→S 0x0196: the skill released.</summary>
    public static ushort ReadLockstepSkillStop(byte[] b) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(2));

    /// <summary>S→C 0x1ae: the channelled action of this sequence is over (object header, u16 sequence, u8 1).</summary>
    public static byte[] ChannelFinished(uint objectId, ushort sequence) =>
        new LoginWriter().U16(0x1ae).U32(objectId).U32(0).U16(0).U16(sequence).U8(1).ToArray();

    /// <summary>
    /// What the client sends to move instead of 0x25 when it runs in lockstep (Options → Network Mode; "auto" chose it
    /// on localhost, live 2026-10-18): 0x018e (15 bytes: i32, i32 offsets from the player, u16 skill id 0x2909 Move, u16
    /// flags 0x0400 / 0x0402, u8), then 0x0192 (10 bytes: two i32) and 0x0195 (id only). Lengths from 26 captures of each,
    /// every one alone in its chunk; the layout is inferred, not read from the client's serializers. The Gateway serves
    /// them whenever the client sends them: the client alone picks its Network Mode.
    /// </summary>
    public static bool IsLockstepMovement(ushort id) => id is LockstepMoveStartId or LockstepMoveUpdateId or LockstepMoveStopId;

    /// <summary>Anything only a client in lockstep sends for its actions.</summary>
    public static bool IsLockstepRequest(ushort id) => IsLockstepMovement(id) || id is LockstepUseOnObjectId or LockstepSkillStopId;

    /// <summary>
    /// C→S 0x018e (lockstep; sender 0x1421660b0 when the network mode +0x984 is 2): use a skill at a location, the target
    /// given relative to the player's cell (i32 dx, i32 dy), then u16 skill id, u16 action flags, u8. 0x0192 (sender
    /// 0x1421664c0) carries a new (dx, dy) while the button is held; 0x0195 (0x142166660) is the release.
    /// </summary>
    public static (int Dx, int Dy, ushort SkillId, ushort Flags, byte Extra) ReadLockstepMoveStart(byte[] b) =>
        (BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(2)), BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(6)),
         BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(10)), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(12)), b[14]);

    public const ushort FrameEndId = 0x02b7, FrameLengthId = 0x02b8;

    /// <summary>S→C 0x02b7 (world group, id only): the end of a server frame. In lockstep (network mode 2) the world's
    /// message intake 0x14218dc20 then queues one frame of the current length (world +0x11c) behind the messages received
    /// so far; the world runs its messages and steps its objects one queued frame at a time (0x14218a2a0 → 0x14218a650).
    /// Ignored in predictive mode.</summary>
    public static byte[] FrameEnd() => [FrameEndId >> 8, FrameEndId & 0xff];

    /// <summary>S→C 0x02b8 (world group): u8, the length in ms of the server frames that follow (0x141648b50 stores it
    /// at world +0x11c).</summary>
    public static byte[] FrameLength(byte ms) => [FrameLengthId >> 8, FrameLengthId & 0xff, ms];

    /// <summary>C→S 0x0192 (lockstep): the held skill's new target relative to the player's cell (i32 dx, i32 dy).</summary>
    public static (int Dx, int Dy) ReadLockstepMoveUpdate(byte[] b) =>
        (BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(2)), BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(6)));

    public const ushort SkillBarId = 0x53, SkillBarSlots = 13;

    /// <summary>
    /// S→C 0x53 (instance group, class 0x1435e73a0, read 0x1421a5f70, dispatcher case 0x13): the skill bar, being tested.
    /// 26 raw bytes = 13 × u16 skill ids by slot (+0x10, copied with memcpy, so little-endian like the blobs), then two
    /// raw (little-endian) u16 slot bitmasks: +0x2a, "Always Attack Without Moving" (bit = slot, C→S 0x4f), and +0x2c
    /// (C→S 0x52). Case 0x13 copies them to instance +0xcfd0 / +0xcfd2 after the rebuild, so a bar sent with 0 clears
    /// both options. The skill bar's rebuild 0x140ae1d00 (bar vtable +0x390, subscribed to instance
    /// +0xaf78) takes exactly such an array: each id is looked up in the ActiveSkillManager (+0x158, by +0x40) and put in
    /// its slot (vtable +0x398), an unknown id clears the slot (+0x3a0). Slot 2 is the right mouse button (C→S 0x4e).
    /// </summary>
    public static byte[] SkillBar(IReadOnlyList<ushort> skillIds, ushort attackInPlaceSlots = 0, ushort slotMask52 = 0)
    {
        var w = new LoginWriter().U16(SkillBarId);
        for (int i = 0; i < SkillBarSlots; i++)
        {
            ushort id = i < skillIds.Count ? skillIds[i] : (ushort)0;
            w.U8((byte)id).U8((byte)(id >> 8));
        }
        return w.U8((byte)attackInPlaceSlots).U8((byte)(attackInPlaceSlots >> 8)).U8((byte)slotMask52).U8((byte)(slotMask52 >> 8)).ToArray();
    }

    public const ushort AttackInPlaceId = 0x4f, SlotMask52Id = 0x52;

    /// <summary>
    /// C→S 0x4f and 0x52 (4 bytes, class 0x1435ca380, writer 0x141f99a50): u8 slot, u8 on. 0x4f is a slot's "Always
    /// Attack Without Moving" (sender 0x140aecf00; the client sets bit slot of instance +0xcfd0 itself, live 2026-11-02
    /// 004F0301). 0x52 sets bit slot of +0xcfd2 (0x14216c100; binding a skill, 0x140adf180, clears it), meaning unknown.
    /// </summary>
    public static (byte Slot, bool On) ReadSlotOption(ReadOnlySpan<byte> m) => (m[2], m[3] != 0);

    public const ushort BindSkillId = 0x4e;

    /// <summary>
    /// C→S 0x4e (5 bytes): the player put a skill on the skill bar. u8 slot (2 = right mouse button, live 2026-10-18),
    /// u16 skill id (the granted skill's +0x40; 0x0103 = Fireball). How the server gives the bar back on login is not known yet.
    /// </summary>
    public static (byte Slot, ushort SkillId) ReadBindSkill(ReadOnlySpan<byte> m) =>
        (m[2], System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(m[3..]));

    /// <summary>
    /// C→S 0x25 (class 0x1435ca5f0, sender 0x14216ccb0): use a skill at a ground location, e.g. Move on a left click.
    /// u32 x, u32 y (target grid cell, action +0x130/+0x134), u16 skill id (the granted skill's +0x40; Move = 0x2909 for
    /// the Witch), u16 action +0x11a (sent only when >= 0), u16 action +0x122. The client does not move until the server
    /// echoes the action (0x1ab).
    /// </summary>
    public sealed record UseSkillAtLocation(int X, int Y, ushort SkillId, ushort Slot, ushort Flags);

    public static UseSkillAtLocation ReadUseSkillAtLocation(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new((int)r.U32(), (int)r.U32(), r.U16(), r.U16(), r.U16());
    }

    /// <summary>S→C 0x1ac (read 0x141f988f0): the world object header only. The historical name is not a generic
    /// stop command: Actor 0x14219aa10 decrements its pending-action counter, then in Predictive releases an eligible
    /// server-created action (including its walk-up/swing gate). It does not stop the local player's predicted
    /// nonnegative-sequence action; Lockstep skips the Predictive release branch. See protocol/07 §5.</summary>
    public static byte[] ActionEnded(uint objectId) => ActionEnded(objectId, 0, 0);

    /// <summary><see cref="ActionEnded(uint)"/> with the header's ordering fields (<see cref="WorldOrderKey"/>).</summary>
    public static byte[] ActionEnded(uint objectId, uint orderKey, ushort checkpoint) =>
        new LoginWriter().U16(0x1ac).U32(objectId).U32(orderKey).U16(checkpoint).ToArray();

    /// <summary>
    /// S→C 0x1ab (world group, class 0x1435ccc18, read 0x141fe4290; Actor handler 0x14219aa10): an object starts an
    /// action. Object header (u16 id, u32 object id, u32 +0x14, u16 +0x18), u16 flags (+0x38 → action +0x122; bit 0x80 adds
    /// a u32 target object id), compact ints: the actor's position when the action starts (+0x2c/+0x30 → action +0x158)
    /// and the target (+0x24/+0x28 → action +0x130, where the client's own 0x25 keeps its target), u16 skill id (+0x34),
    /// u16 sequence (+0x36 → action +0x11a). For a predicted local actor (sequence ≥ 0) the handler only compares the
    /// position pair with where the client thinks the actor is and teleports it there when they are 92+ grid cells apart
    /// (live 2026-10-16: sending the target in that pair teleported the player on long clicks, onto unwalkable cells).
    /// Otherwise it looks the skill up in the actor's granted skills and starts the action (0x141ef0050 → 0x141e937b0).
    /// </summary>
    public static byte[] ActionStarted(uint objectId, int posX, int posY, int targetX, int targetY, ushort skillId, ushort sequence, ushort flags,
        uint? targetObjectId = null, ushort header = 0) =>
        ActionStarted(objectId, posX, posY, targetX, targetY, skillId, sequence, flags, targetObjectId, header, orderKey: 0);

    public static byte[] ActionStarted(uint objectId, int posX, int posY, int targetX, int targetY, ushort skillId, ushort sequence, ushort flags,
        uint? targetObjectId, ushort header, uint orderKey)
    {
        // Flags bit 0x80: a u32 target object id follows the flags (an action aimed at an object, like C→S 0x24).
        var w = new LoginWriter().U16(ActionStartedId).U32(objectId).U32(orderKey).U16(header)
            .U16((ushort)(targetObjectId is null ? flags & 0xff7f : flags | 0x80));
        if (targetObjectId is { } t) w.U32(t);
        CompactInt(w, posX); CompactInt(w, posY); CompactInt(w, targetX); CompactInt(w, targetY);
        return w.U16(skillId).U16(sequence).ToArray();
    }

    /// <summary>
    /// A server-driven action that starts now: 0x1ab, then 0x1ac in the same tick, as GGG sends them. A server-created
    /// action that paths waits at its target for that 0x1ac (0x141e9afc0, Actor flag 0x10); one still walking swings when
    /// it gets there.
    /// </summary>
    public static byte[] ActionStartedNow(uint objectId, int posX, int posY, int targetX, int targetY, ushort skillId, ushort sequence,
        ushort flags, uint targetObjectId) =>
        [.. ActionStarted(objectId, posX, posY, targetX, targetY, skillId, sequence, flags, targetObjectId), .. ActionEnded(objectId)];

    public static byte[] ActionStartedNow(uint objectId, int posX, int posY, int targetX, int targetY, ushort skillId, ushort sequence,
        ushort flags, uint? targetObjectId = null) =>
        [.. ActionStarted(objectId, posX, posY, targetX, targetY, skillId, sequence, flags, targetObjectId), .. ActionEnded(objectId)];

    public const ushort ActionTargetId = 0x1ad;

    /// <summary>
    /// S→C 0x1ad (class 0x1435ccca8, read 0x141fe4640; Actor handler 0x14219aa10): a new target for the action in
    /// progress. Object header, u16 action sequence (+0x20; must match the action's +0x11a), i32 x, i32 y (+0x24),
    /// big-endian. The Actor passes the cell to the action (vtable +0x110), which walks there instead: the held-mouse
    /// update of a lockstep walk (the answer to C→S 0x0192). Ignored for a predicted local action.
    /// </summary>
    public static byte[] ActionTarget(uint objectId, ushort sequence, int x, int y) =>
        new LoginWriter().U16(ActionTargetId).U32(objectId).U32(0).U16(0).U16(sequence).U32((uint)x).U32((uint)y).ToArray();

    public const ushort ActionHitId = 0x1af;

    /// <summary>S→C 0x1af flag bits (+0x36) seen on retail hits (3.30 capture, 2026-12-10). Only
    /// <see cref="ActionHitStun"/> adds a field: reader <c>0x1419c2100</c> reads the u16 stun duration (+0x34, ms)
    /// when bit 10 is set and the kind has bit 1, and for no other flag. <see cref="ActionHitBlocked"/> drives the
    /// block reaction (<c>0x141e9ced0</c>), <see cref="ActionHitStun"/> the directional TakeHit (<c>0x141e9cda0</c>),
    /// <see cref="ActionHitKillingBlow"/> the kill audio, <see cref="ActionHitSecondary"/> a reflected or Impale hit.</summary>
    public const ushort ActionHitBlocked = 0x0040, ActionHitStun = 0x0400, ActionHitSecondary = 0x1000,
        ActionHitKillingBlow = 0x8000;

    /// <summary>
    /// S→C 0x1af "action hit" (class 0x1435e8558, read 0x141fe43c0 → 0x1419c2100; Actor handler 0x14219aa10 → 0x141e977f0):
    /// the hit result of an action. The object header names the attacker; then u16 action sequence (+0x40, must match the
    /// action's +0x11a), u8 (+0x43), u8 skill index (+0x42, 0 = the actor's current action), u32 target object id (+0x44),
    /// u16 flags (+0x36), u8 kind bits (bit 0: the message belongs to an action, bit 1: the hit data follows, bits 2/3: a
    /// further u16 each), then u8 (+0x39) and u8 hit angle (+0x3a: 0..255 = a full turn). The handler looks the action up,
    /// picks the damage stat container (or the one the action's sequence names) and calls the attacker Actor's
    /// ProcessDamagePackageInternal (vtable +0x230, 0x141e97e20): the client applies the hit locally, which is what plays
    /// the blood particles and the weapon impact sound ("bonk") on the target. Server life (0x1b1) stays authoritative.
    /// <paramref name="orderKey"/> and <paramref name="checkpoint"/> are the header's ordering fields: where in a
    /// lockstep client's frame the message is applied (0 = at the frame's start).
    /// The key reader <c>0x1419627f0</c> takes u16 sequence (+0x40), u8 (+0x43), u8 (+0x42), u32 target (+0x44):
    /// <paramref name="actionByte"/> is the first byte, which retail Cyclone counts up per channelled tick (1, 2, 3, …)
    /// with <paramref name="skillIndex"/> 0. <paramref name="u34"/> is the stun duration in ms, on the wire only with
    /// <see cref="ActionHitStun"/> (retail: 741 ms on a stunning Cyclone hit).
    /// </summary>
    public static byte[] ActionHit(uint objectId, ushort sequence, uint targetObjectId, byte actionByte = 0,
        byte skillIndex = 0, ushort flags = 0, byte kind = 0x03, byte code = 0, byte angle = 0, ushort u34 = 0,
        ushort u3c = 0, ushort u3e = 0, uint orderKey = 0, ushort checkpoint = 0)
    {
        int length = 23;
        if ((kind & 0x02) != 0)
        {
            if ((flags & 0x400) != 0) length += 2;
            length += 2;
            if ((kind & 0x04) != 0) length += 2;
            if ((kind & 0x08) != 0) length += 2;
        }
        var bytes = new byte[length];
        int at = 0;
        U16(ActionHitId); U32(objectId); U32(orderKey); U16(checkpoint);
        U16(sequence); U8(actionByte); U8(skillIndex); U32(targetObjectId); U16(flags); U8(kind);
        if ((kind & 0x02) != 0)
        {
            if ((flags & 0x400) != 0) U16(u34);
            U8(code); U8(angle);
            if ((kind & 0x04) != 0) U16(u3c);
            if ((kind & 0x08) != 0) U16(u3e);
        }
        return bytes;

        void U8(byte value) => bytes[at++] = value;
        void U16(ushort value) { bytes[at++] = (byte)(value >> 8); bytes[at++] = (byte)value; }
        void U32(uint value) { U16((ushort)(value >> 16)); U16((ushort)value); }
    }

    public const ushort FreezeActionsId = 0x00bb, ActionLockoutId = 0x00bc, PlaySoundEffectId = 0x01c9;

    /// <summary>
    /// S→C 0x00bb <c>FreezeActions</c> (class <c>0x1435e6868</c>, reader <c>0x1421a9480</c>, dispatcher case 0x31
    /// <c>0x142153e58..0x142153f1e</c>): 1-byte bitfield (bit 0 = frozen → world +0x110, bit 1 = notify).
    /// </summary>
    public static byte[] FreezeActions(bool frozen, bool notify = false) =>
        new LoginWriter().U16(FreezeActionsId).U8((byte)((frozen ? 1 : 0) | (notify ? 2 : 0))).ToArray();

    /// <summary>
    /// S→C 0x00bc <c>ActionLockout</c> (class <c>0x1435e7380</c>, reader <c>0x1421a95d0</c>, dispatcher case 0x32
    /// <c>0x142153f23..0x142153f7f</c>): u8 active; when non-zero, followed by u8 lockout duration in seconds.
    /// </summary>
    public static byte[] ActionLockout(bool active, byte durationSeconds = 0)
    {
        var w = new LoginWriter().U16(ActionLockoutId).U8(active ? (byte)1 : (byte)0);
        if (active) w.U8(durationSeconds);
        return w.ToArray();
    }

    /// <summary>
    /// S→C 0x01c9 <c>PlaySoundEffect</c> (class <c>0x1435e6788</c>, reader <c>0x1421afa00</c>, dispatcher case 0x82
    /// <c>0x142152628..0x1421527e6</c>): u32 BE entityId (0 for 2D / non-positional), u16 BE SoundEffects row,
    /// u16 BE param (10 bytes total).
    /// </summary>
    public static byte[] PlaySoundEffect(uint entityId, ushort soundEffectRow, ushort param = 0) =>
        new LoginWriter().U16(PlaySoundEffectId).U32(entityId).U16(soundEffectRow).U16(param).ToArray();

    public const ushort ActionResultFlagId = 0x1b0, ActionUpdateId = 0x2c8;

    /// <summary>
    /// S→C 0x2c8 <c>InstanceClientActionUpdate</c> (world group, class <c>0x1435ccb78</c>, reader <c>0x141fe54d0</c>,
    /// Actor dispatch <c>0x14219be04</c>): 10-byte world header, u16 BE <paramref name="actionTypeHash"/> (+0x38 →
    /// action +0x118 <c>ActionTypes.HASH16</c>), u16 BE <paramref name="skillId"/> (+0x3a → skill +0x40), u16 BE
    /// <paramref name="actionSequence"/> (+0x3c → action +0x11a), u8 <paramref name="detachId"/> (+0x3e → action
    /// +0x11c), then blob16 class-specific little-endian payload passed to the action's virtual slot +0x300 reader.
    /// </summary>
    public static byte[] ActionUpdate(uint entityId, ushort actionTypeHash, ushort skillId, ushort actionSequence,
        byte[] data, byte detachId = 0, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(ActionUpdateId).U32(entityId).U32(orderKey).U16(checkpoint)
            .U16(actionTypeHash).U16(skillId).U16(actionSequence).U8(detachId).Blob(data).ToArray();

    /// <summary>
    /// S→C 0x1b0 (world group, reader 0x141fe4440, writer 0x141fe43f0; Actor handler 0x14219bc1a → 0x141e974d0):
    /// resolves a queued <see cref="ActionHit"/> package matching the 8-byte key (sequence, actionByte, skillIndex,
    /// targetObjectId) and, when <paramref name="flag"/> is true, runs ProcessDamagePackageInternal (0x141e97e20).
    /// </summary>
    public static byte[] ActionResultFlag(uint objectId, ushort sequence, uint targetObjectId, bool flag,
        byte actionByte = 0, byte skillIndex = 0, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(ActionResultFlagId).U32(objectId).U32(orderKey).U16(checkpoint)
            .U16(sequence).U8(actionByte).U8(skillIndex).U32(targetObjectId).U8(flag ? (byte)1 : (byte)0).ToArray();

    public const ushort InstantActionId = 0x1ce, AnimationEventActionId = 0x1cf, DetachedActionUpdateId = 0x1d0;

    /// <summary>S→C 0x1d0 (0x141fe50c0). Actor case 10 can clone a missing detached action and calls
    /// slot +0x2a0. The existing-action update (0x2c8) calls +0x300 and takes a different class payload.</summary>
    public static byte[] DetachedActionUpdate(uint objectId, ushort actionTypeHash, ushort skillId, ushort sequence,
        byte detachId, ReadOnlySpan<byte> payload, uint orderKey = 0, ushort checkpoint = 0)
    {
        if (payload.Length > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(payload));
        return new LoginWriter().U16(DetachedActionUpdateId).U32(objectId).U32(orderKey).U16(checkpoint)
            .U16(actionTypeHash).U16(skillId).U16(sequence).U8(detachId).U16((ushort)payload.Length).Bytes(payload).ToArray();
    }

    /// <summary>The optional 0x10 body read by 0x1419e7ee0. Field names identify mask bits, not inferred
    /// game semantics. A present zero (including a zero-length array) differs from an absent field.</summary>
    public readonly record struct ActionOptions(bool Bit01 = false, bool Bit02 = false, uint? Field04 = null,
        uint? Field08 = null, uint? Field10 = null, uint? Field20 = null, uint? Field40 = null,
        ReadOnlyMemory<uint>? Entries = null)
    {
        internal void Write(LoginWriter w)
        {
            w.U8((byte)((Bit01 ? 1 : 0) | (Bit02 ? 2 : 0) | (Field04.HasValue ? 4 : 0) | (Field08.HasValue ? 8 : 0)
                | (Field10.HasValue ? 16 : 0) | (Field20.HasValue ? 32 : 0) | (Field40.HasValue ? 64 : 0)
                | (Entries.HasValue ? 128 : 0)));
            if (Field04 is uint a) w.U32(a);
            if (Field08 is uint b) w.U32(b);
            if (Field10 is uint c) w.U32(c);
            if (Field20 is uint d) w.U32(d);
            if (Field40 is uint e) w.U32(e);
            if (Entries is { } entries)
            {
                CompactUInt(w, (uint)entries.Length);
                foreach (uint entry in entries.Span) w.RawU32(entry);
            }
        }
    }

    /// <summary>Clip index, event time in seconds, event key and rig-local point (0x141fe4d50, 0x141db6f00).</summary>
    public readonly record struct ActionAnimationEvent(uint Clip, float Seconds, ushort Key, float X, float Y, float Z);

    /// <summary>
    /// S→C 0x1ce (class 0x1435ccd40, read 0x141fe4970; Actor handler 0x14219aa10 → 0x14219c1f0): an instant or triggered
    /// action from the server, the answer to C→S 0x191. Object header, u16 skill id (+0x20), u16 action sequence (+0x22 →
    /// action +0x11a; 0xffff = none), u16 flags (+0x38 → action +0x122; 0x20 adds a u32 target object id +0x24, 0x2000 two
    /// compact ints +0x30/+0x34, 0x10 a further struct; a negative low byte makes it a triggered action), then the target
    /// position as compact ints (+0x28/+0x2c), big-endian. The client creates the skill's action, runs it without
    /// animation and consumes a use of the skill: that starts its cooldown on the skill bar (live 2026-10-21).
    /// </summary>
    public static byte[] InstantAction(uint objectId, ushort skillId, int targetX, int targetY, uint? targetObjectId = null,
        ushort sequence = 0xffff, ushort flags = 0, bool triggered = false) =>
        InstantAction(objectId, skillId, targetX, targetY, origin: null, targetObjectId, sequence, flags, triggered);

    /// <summary>
    /// Overload of <see cref="InstantAction(uint, ushort, int, int, uint?, ushort, ushort, bool)"/> that also encodes an
    /// explicit custom origin (<c>flags |= 0x2000</c>, two compact ints read at <c>0x141fe4a2e..0x141fe4a48</c> before
    /// <c>targetX/targetY</c>), used by S3 triggered combo children whose clip event carries a local 3D offset.
    /// </summary>
    public static byte[] InstantAction(uint objectId, ushort skillId, int targetX, int targetY, (int X, int Y)? origin,
        uint? targetObjectId = null, ushort sequence = 0xffff, ushort flags = 0, bool triggered = false) =>
        WriteTriggeredAction(objectId, skillId, targetX, targetY, origin, targetObjectId, sequence, flags, triggered,
            null, null, 0, 0);

    public static byte[] InstantAction(uint objectId, ushort skillId, int targetX, int targetY, ActionOptions options,
        (int X, int Y)? origin = null, uint? targetObjectId = null, ushort sequence = 0xffff, ushort flags = 0,
        bool triggered = false, uint orderKey = 0, ushort checkpoint = 0) =>
        WriteTriggeredAction(objectId, skillId, targetX, targetY, origin, targetObjectId, sequence, flags, triggered,
            options, null, orderKey, checkpoint);

    public static byte[] AnimationEventAction(uint objectId, ushort skillId, int targetX, int targetY,
        ActionAnimationEvent animation, (int X, int Y)? origin = null, uint? targetObjectId = null,
        ushort sequence = 0xffff, ushort flags = 0, bool triggered = true, ActionOptions? options = null,
        uint orderKey = 0, ushort checkpoint = 0) =>
        WriteTriggeredAction(objectId, skillId, targetX, targetY, origin, targetObjectId, sequence, flags, triggered,
            options, animation, orderKey, checkpoint);

    static byte[] WriteTriggeredAction(uint objectId, ushort skillId, int targetX, int targetY, (int X, int Y)? origin,
        uint? targetObjectId, ushort sequence, ushort flags, bool triggered, ActionOptions? options,
        ActionAnimationEvent? animation, uint orderKey, ushort checkpoint)
    {
        if ((flags & 0x10) != 0 && options is null || (flags & 0x20) != 0 && targetObjectId is null
            || (flags & 0x2000) != 0 && origin is null)
            throw new ArgumentException("Action flags require the corresponding fields.", nameof(flags));
        ushort wireFlags = (ushort)(flags | (triggered ? 0x80 : 0) | (options is null ? 0 : 0x10)
            | (targetObjectId is null ? 0 : 0x20) | (origin is null ? 0 : 0x2000));
        var w = new LoginWriter().U16(animation is null ? InstantActionId : AnimationEventActionId)
            .U32(objectId).U32(orderKey).U16(checkpoint).U16(skillId).U16(sequence).U16(wireFlags);
        if (targetObjectId is { } t) w.U32(t);
        if (animation is { } ev)
        {
            if (ev.Clip == uint.MaxValue || ev.Seconds < 0 || !float.IsFinite(ev.Seconds)
                || !float.IsFinite(ev.X) || !float.IsFinite(ev.Y) || !float.IsFinite(ev.Z))
                throw new ArgumentOutOfRangeException(nameof(animation));
            w.U32(ev.Clip).U32(BitConverter.SingleToUInt32Bits(ev.Seconds)).U16(ev.Key)
                .U32(BitConverter.SingleToUInt32Bits(ev.X)).U32(BitConverter.SingleToUInt32Bits(ev.Y))
                .U32(BitConverter.SingleToUInt32Bits(ev.Z));
        }
        if (origin is { } o) { CompactInt(w, o.X); CompactInt(w, o.Y); }
        options?.Write(w);
        CompactInt(w, targetX); CompactInt(w, targetY);
        return w.ToArray();
    }

    public const ushort LifeUpdateId = 0x1b1;

    /// <summary>S→C 0x1b1 <c>u2c</c> death kind: 0 plays the ordinary death animation (Animation row 6), while 1, 3 and 4
    /// select <c>DeathFromDegen</c> (Animation row 0x77, <c>0x141e9c200</c>).</summary>
    public const byte DeathKindNormal = 0, DeathKindDegen = 1;

    /// <summary>S→C 0x1b1 <c>u2c</c> change reasons as retail sends them (3.30 capture, 2026-12-10). The pool store
    /// <c>0x141e70550</c> calls the pool's OnDamageTaken (the hit flash, the energy shield recharge delay) whenever the
    /// value drops and <c>(u2c &amp; 0xfd) == 0</c>, so only a hit may send <see cref="LifeReasonHit"/>: a cost, a degen
    /// or a clamp sent with 0 restarts the recharge delay. <see cref="LifeReasonDegen"/> is also
    /// <see cref="DeathKindDegen"/>.</summary>
    public const byte LifeReasonHit = 0, LifeReasonDegen = 1, LifeReasonCost = 6, LifeReasonCull = 12, LifeReasonClamp = 14;

    /// <summary>S→C 0x1b1 <c>u2a</c> (pool +0x14): the reserved part of the pool in basis points (0..10000), as retail
    /// sends it; 0 when <paramref name="max"/> is 0.</summary>
    public static ushort ReservedBasisPoints(uint reserved, uint max) =>
        max == 0 ? (ushort)0 : (ushort)Math.Min(10000UL, (ulong)reserved * 10000UL / max);

    /// <summary>
    /// S→C 0x1b1 (world group, class 0x1435e8258, read 0x141fe6fb0; world handler 0x14218ddf0 → the object's Life
    /// component): object header, u32 current (+0x20), u32 reserved (+0x24), u8 pool (+0x28: 0 life, 1 mana, 2 energy
    /// shield), u16 (+0x2a → pool +0x14, reserved basis points: <see cref="ReservedBasisPoints"/>), u8 (+0x2c change
    /// reason, <see cref="LifeReasonHit"/>…; on a death the death kind: <see cref="DeathKindNormal"/> or
    /// <see cref="DeathKindDegen"/>), all big-endian. 0x141e70550 stores the values in the pool. For the life pool the
    /// handler also calls the Life component's death slot (vtable +0xe8, with the +0x2c byte) when life drops from ≥ 1 to
    /// &lt; 1, and its revive slot (+0x100) on the way back.
    /// </summary>
    public static byte[] LifeUpdate(uint objectId, uint current, uint reserved = 0, byte pool = 0, ushort u2a = 0, byte u2c = 0,
        uint orderKey = 0, ushort checkpoint = 0)
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, LifeUpdateId);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2), objectId);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), orderKey);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), checkpoint);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), current);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), reserved);
        bytes[20] = pool;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(21), u2a);
        bytes[23] = u2c;
        return bytes;
    }

    public const ushort AnimationUpdateId = 0x1b2;

    public const ushort ChestUpdateId = 0x1bd;
    public const int ChestUpdateLength = 19;

    /// <summary>
    /// S→C 0x1bd (world group, read <c>0x141fe66d0</c>, write <c>0x141fe6630</c>, dispatched by <c>0x14218ddf0</c> case 7
    /// onto <c>ClientChest</c>): object header (12 B), u8 <paramref name="opened"/> (<c>Chest+0x168</c>), u8
    /// <paramref name="locked"/> (<c>Chest+0x169</c>), u8 <paramref name="stage"/> (<c>Chest+0x16d</c>), BE u32
    /// <paramref name="openerId"/> (19 B total). Updates the chest in place without entity removal/recreation:
    /// transitioning <c>opened</c> 0→1 invokes <c>ClientChest::OnOpen</c> (<c>0x1415d75e0</c> → <c>0x141e17620</c>), which
    /// plays the directional open clip from frame 0, clears the closed glow, plays <c>ChestEffects</c> <c>*_Open_AOFile</c>,
    /// and hides nameplate/minimap icon; changing <c>locked</c> invokes vtable +0xf0 (<c>0x1415d8710</c> → <c>0x1415d8720</c>,
    /// playing a strongbox's trap warning sound while keeping the lid closed and blocking currency/nameplate).
    /// </summary>
    public static byte[] ChestUpdate(uint objectId, bool opened, bool locked = false, byte stage = 0, uint openerId = 0) =>
        new LoginWriter().U16(ChestUpdateId).U32(objectId).U32(0).U16(0)
            .U8(opened ? (byte)1 : (byte)0).U8(locked ? (byte)1 : (byte)0).U8(stage).U32(openerId).ToArray();

    public const ushort ActorAnimationId = 0x1d1;

    /// <summary>S→C 0x1d1: object header, BE float duration, Animation.dat row (not a rig clip index), bool.
    /// Actor handler 0x14219b333 calls 0x141e9c700, which cancels predictive actions, selects the current stance's
    /// animation and blocks action starts until recovery ends. Row 5 is TakeHit. The optional bool enables the
    /// client's avoid-interruption check; the server normally decides eligibility itself.</summary>
    public static byte[] ActorAnimation(uint objectId, float seconds, byte animationType, bool checkInterruption = false) =>
        new LoginWriter().U16(ActorAnimationId).U32(objectId).U32(0).U16(0)
            .U32(BitConverter.SingleToUInt32Bits(seconds)).U8(animationType).U8(checkInterruption ? (byte)1 : (byte)0).ToArray();

    /// <summary>
    /// S→C 0x1b2 "InstanceClientAnimationUpdate" (world group, read <c>0x141fe58a0</c>; the handler maps it and
    /// 0x26f/0x270/0x271 to the Animated component's <c>0x141e5d440</c>): object header (12 B), u8 kind, then per
    /// kind — 0/1: u32 animation index (+0x24) and u32 float bits (+0x28) (21 B total); 2: u32 float bits (+0x2c)
    /// (17 B total); 3: u32 float bits (+0x28) (17 B total); ≥4 throws "Bad packet: InstanceClientAnimationUpdate".
    /// Kind 0 calls <c>0x141dbdbc0</c> ("play animation"), which bails when the index is past the actor's animation
    /// count, so a wrong index is ignored rather than fatal (live 2026-10-25).
    /// </summary>
    public static int AnimationUpdateLength(byte kind) => kind <= 1 ? 21 : kind <= 3 ? 17 : -1;

    public static byte[] AnimationUpdate(uint objectId, byte kind, uint index = 0, float speed = 1f)
    {
        if (kind > 3) throw new ArgumentOutOfRangeException(nameof(kind), kind, "S→C 0x1b2 AnimationUpdate only accepts kinds 0..3");
        var w = new LoginWriter().U16(AnimationUpdateId).U32(objectId).U32(0).U16(0).U8(kind);
        if (kind <= 1) w.U32(index).U32(BitConverter.SingleToUInt32Bits(speed));
        else w.U32(BitConverter.SingleToUInt32Bits(speed));
        return w.ToArray();
    }

    public const ushort ActionDataId = 0x2c8;

    /// <summary>
    /// S→C 0x2c8 (world group, read <c>0x141fe54d0</c>; the Actor handler <c>0x14219aa10</c>): data for an action an object
    /// runs, handed to the action class's vtable slot 96 (+0x300). Object header (12 B), then big-endian u16 action type
    /// (ActionTypes HASH16, action +0x118), u16 skill id (the skill's +0x40), u16 sequence (+0x11a), u8 sub-id (+0x11c),
    /// u16 length and the payload as is (its meaning is the class's). The client looks for the action among the actor's
    /// current one, then its detached ones; all four keys must match.
    /// </summary>
    public static byte[] ActionData(uint objectId, ushort actionType, ushort skillId, ushort sequence, byte subId, ReadOnlySpan<byte> payload) =>
        new LoginWriter().U16(ActionDataId).U32(objectId).U32(0).U16(0)
            .U16(actionType).U16(skillId).U16(sequence).U8(subId).U16(checked((ushort)payload.Length)).Bytes(payload).ToArray();

    /// <summary>The fixed-height marker of 0x1b7 and 0x1ba that means none: the object follows the terrain.</summary>
    public const uint FollowTerrain = 0x7fffffff;

    public const ushort MonstersRemainingId = 0x1a0;

    /// <summary>Payload byte the client renders as "More than 50 monsters remain" (ClientStrings 0x1ab8); higher counts
    /// clamp to this sentinel in retail (51, not 0xff).</summary>
    public const int MonstersRemainingMoreThan50 = 51;

    /// <summary>
    /// S→C 0x1a0 (instance group, class 0x14346cd80, read 0x140e27980, dispatcher case 0x7e at 0x14215718b): the map
    /// overlay's "X monsters remain" line. One payload byte, <c>byte [msg+0x10]</c>, which the handler copies to
    /// <c>instance+0xd7cd</c> (the dispatcher's <c>r13</c> is the instance + 8: <c>mov byte ptr [r13+0xd7c5]</c>, then
    /// notifies the observers that invalidate the overlay). That byte is the only input of the line and 0x1a0 its only
    /// writer in the client: the instance constructor (0x14214b4a0, at 0x14214e686) starts the word at
    /// <c>instance+0xd7cc</c> at 0xff00, so with nobody sending this the count always read 255, and the text builder
    /// (0x1406b24e0, called by the overlay builder 0x1406b25f0 at 0x1406b279b) picks ClientStrings 0x1ab6
    /// "1 monster remains" for 1, 0x1ab7 "{0} monsters remain" for 0..50 and 0x1ab8 "More than 50 monsters remain" for
    /// 51..255. Nothing on the client counts monsters, so the count only changes when a server sends this again.
    /// Live 2026-11-14 with <c>/raw</c> (an area entered, so the instance exists): <c>01a0 05</c> → "5 monsters remain",
    /// <c>01a0 01</c> → "1 monster remains", <c>01a0 00</c> → "0 monsters remain", <c>01a0 33</c> → "More than 50
    /// monsters remain" (51..255 all read so; 0xff is not special-cased). <paramref name="remaining"/> is clamped to the
    /// byte: 51..255 render alike and a bigger area must be sent as 255, not wrapped.
    /// </summary>
    public static byte[] MonstersRemaining(int remaining) =>
        new LoginWriter().U16(MonstersRemainingId).U8((byte)Math.Min(Math.Max(remaining, 0), byte.MaxValue)).ToArray();

    public const ushort SetStanceId = 0x1b5, TeleportId = 0x1b7, MoveToId = 0x1ba, StopMovementId = 0x1bb, EnterWakeZoneId = 0x1a9, LeaveWakeZoneId = 0x1aa;

    /// <summary>S→C 0x1b5 (world group, class 0x1435e84d8, read 0x141fe44d0 → Actor 0x14219aa10 case 6 →
    /// <c>0x141e9d3f0</c>; 13 bytes): switches an actor's <c>.act</c> stance index in place without recreating the
    /// object. Retail: 810 in the 3.30 capture (opcode 0x01c2, e.g. <c>01c2 000001ef 000001ef a001 01</c>).</summary>
    public static byte[] SetStance(uint objectId, byte stance, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(SetStanceId).U32(objectId).U32(orderKey).U16(checkpoint).U8(stance).ToArray();

    /// <summary>S→C 0x1bb (world group, class 0x1435e8218, read 0x141fe6e00 → Positioned 0x141e38590; 13 bytes):
    /// immediately halts a moving object's interpolated velocity and clears its move target. Retail: 22 in the 3.30
    /// capture (opcode 0x01c8, e.g. <c>01c8 00002506 00002506 2000 01</c> on Delve actors).</summary>
    public static byte[] StopMovement(uint objectId, bool stop = true, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(StopMovementId).U32(objectId).U32(orderKey).U16(checkpoint)
            .U8(stop ? (byte)1 : (byte)0).ToArray();

    /// <summary>
    /// S→C 0x1a9 (world group, class 0x1435e8238, header only): the object entered the wake zone. The world handler sets
    /// object +0x8d |= 2 and calls 0x141ec7350 ("ObjectInWakeZone"), which adds it to the set of objects that update and
    /// animate. Without it an object exists (position, components, camera follow, teleports work) but is never drawn and
    /// its actions and movement never advance. 0x1aa is the reverse.
    /// </summary>
    public static byte[] EnterWakeZone(uint objectId) => EnterWakeZone(objectId, 0, 0);

    /// <summary>Terrain-following wake with the causal owner's order key: retail carries the waking player's object id
    /// as the order key (checkpoint 0 unless a nonzero one is passed).</summary>
    public static byte[] EnterWakeZone(uint objectId, uint orderKey, ushort checkpoint = 0) =>
        new LoginWriter().U16(EnterWakeZoneId).U32(objectId).U32(orderKey).U16(checkpoint).ToArray();

    public static byte[] LeaveWakeZone(uint objectId) => LeaveWakeZone(objectId, 0, 0);

    /// <summary>S→C 0x1aa with the header's ordering fields. Retail sends every 0x1aa at the frame's end
    /// (<see cref="WorldOrderEnd"/>, checkpoint 0): 3.30 capture, all of them.</summary>
    public static byte[] LeaveWakeZone(uint objectId, uint orderKey, ushort checkpoint) =>
        new LoginWriter().U16(LeaveWakeZoneId).U32(objectId).U32(orderKey).U16(checkpoint).ToArray();

    /// <summary>The header order key that applies a world message after everything else in the lockstep frame (retail
    /// 0x1aa, 0x2bd and 0x1b1 regen ticks).</summary>
    public const uint WorldOrderEnd = uint.MaxValue;

    /// <summary>The order key and checkpoint retail puts on an object's own mid-frame world messages: the object id
    /// as the order key (the 3.30 capture's 0x261, 0x1a8, 0x1b5, 0x1bb and 0x2b2 all carry it).</summary>
    public static uint WorldOrderKey(uint objectId) => objectId;

    public const ushort RemoveObjectId = 0x2bd;

    /// <summary>S→C 0x2bd (world group, header only, read 0x141f988f0): remove an object (the world handler's "remove
    /// object" case, Agents/docs/protocol/07 §4).</summary>
    public static byte[] RemoveObject(uint objectId) => RemoveObject(objectId, 0, 0);

    public static byte[] RemoveObject(uint objectId, uint orderKey, ushort checkpoint) =>
        new LoginWriter().U16(RemoveObjectId).U32(objectId).U32(orderKey).U16(checkpoint).ToArray();

    public const ushort DestroyObjectId = 0x1a8;

    /// <summary>S→C 0x1a8 (world group, class 0x1435e8238, header only, read 0x141f988f0; 12 bytes): destroy an object
    /// in the world mid-frame. Unlike 0x2bd, which drops a sleeping object quietly, the object runs its OnDestroy while
    /// awake (the end effects of a ServerEffect, a broken object's debris) and skips the leave-wake list (world
    /// +0xa48). Retail pairs it with a 0x2bd at <see cref="WorldOrderEnd"/> (11 461 in the 3.30 capture, order key =
    /// the object id, checkpoint 0x2000; 0xfffffffe for a few world-owned objects).</summary>
    public static byte[] DestroyObject(uint objectId, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(DestroyObjectId).U32(objectId).U32(orderKey).U16(checkpoint).ToArray();

    public const ushort ClientLoadedAckId = 0x1f0, ClientLoadedId = 0x1ef;

    /// <summary>S→C 0x1f0 (world group, class 0x1435e8238, header only; 12 bytes): the answer to C→S 0x1ef (id only),
    /// which the client sends once the area is loaded. The handler sets the session's +0x1b2 = 1. Retail answers each
    /// with the local player's id and a zero order key and checkpoint (28 of 28 entries).</summary>
    public static byte[] ClientLoadedAck(uint playerId) =>
        new LoginWriter().U16(ClientLoadedAckId).U32(playerId).U32(0).U16(0).ToArray();

    public const ushort ActorOnKillId = 0x261;

    /// <summary>S→C 0x261 (world group, class 0x1435e8518, read 0x141fe56c0 → Actor 0x141e9c0f0; 21 bytes): the actor in
    /// the header receives credit. The body carries u32 victim (+0x24), u32 actual killer (+0x20), u8 flag
    /// (+0x28). A proxy can kill on behalf of its owner. Finisher records reuse the entire credited header.</summary>
    public static byte[] ActorOnKill(uint creditedObjectId, uint victimId, uint killerId, bool flag = false,
        uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(ActorOnKillId).U32(creditedObjectId).U32(orderKey).U16(checkpoint)
            .U32(victimId).U32(killerId).U8(flag ? (byte)1 : (byte)0).ToArray();

    public const ushort MicrotransactionOnKillEffectId = 0x230;

    /// <summary>S→C 0x230 (world group, class 0x1435e81d8, read 0x1421cc8e0 → handler 0x1415e18c0; 20 bytes):
    /// plays a worn cosmetic finisher (<c>Data/MicrotransactionOnKillEffects.dat</c> row looked up by
    /// <paramref name="effectHash32"/>) on the dead monster <paramref name="victimId"/>, including delayed/instant
    /// <c>ObjectEffect1</c>/<c>ObjectEffect2</c>, <c>OnKillBeam</c>, <c>EffectPack</c>s and corpse scripts. Retail: 36 in
    /// the 3.30 capture (opcode 0x023d), e.g. <c>023d 00000573 00000573 9004 18813233 00000396</c>.</summary>
    public static byte[] MicrotransactionOnKillEffect(uint killerObjectId, uint effectHash32, uint victimId,
        uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(MicrotransactionOnKillEffectId).U32(killerObjectId).U32(orderKey).U16(checkpoint)
            .U32(effectHash32).U32(victimId).ToArray();

    /// <summary>
    /// S→C 0x1ba (world group, class 0x1435e85f8, read 0x141fe7810; Positioned handler 0x141e33fd0): move an object to a
    /// grid cell. Object header, i32 x, i32 y, u32 height marker (+0x28: 0x7fffffff = follow the terrain;
    /// otherwise signed i32 marker = -world z / 7.8125). The native endpoint is z = -marker * 7.8125, so positive
    /// markers are above sea level and negative ones below. This is the Positioned blob's i32, not the opposite-sign
    /// ProjectileObject.Height API argument. The float is duration
    /// (+0x2c, seconds: the handler passes distance / duration as the speed to 0x141e37460; Positioned +0x23c = that
    /// speed, +0x240 = the time per cell step = duration / the path's longest axis in cells. Live 2026-10-18: sending
    /// 95.7 meant "~1 s per cell" and the fireball crawled), u8 (+0x30). 0x1b7 (teleport) is the same header, x, y, u32
    /// +0x28 (→ +0x290), u32 +0x2c (→ +0x2b4).
    /// </summary>
    public static byte[] MoveTo(uint objectId, int x, int y, float speed, uint u28 = 0, byte u30 = 0) =>
        new LoginWriter().U16(MoveToId).U32(objectId).U32(0).U16(0)
            .U32((uint)x).U32((uint)y).U32(u28).U32(BitConverter.SingleToUInt32Bits(speed)).U8(u30).ToArray();

    /// <summary>S→C 0x1b9: Positioned orientation in radians, then the orientation-lock flag.
    /// Writer 0x141fe5b90; Positioned 0x141e33fd0 calls SetOrientation (0x141e35920).</summary>
    public static byte[] Orientation(uint objectId, float radians, bool locked = false) =>
        new LoginWriter().U16(0x1b9).U32(objectId).U32(0).U16(0)
            .U32(BitConverter.SingleToUInt32Bits(radians)).U8(locked ? (byte)1 : (byte)0).ToArray();

    public const ushort SetTeamId = 0x1be;

    /// <summary>S→C 0x1be (Positioned, read 0x141fe65f0): object header, u16 team (0 = player, 1 = hostile).</summary>
    public static byte[] SetTeam(uint objectId, ushort team) =>
        new LoginWriter().U16(SetTeamId).U32(objectId).U32(0).U16(0).U16(team).ToArray();

    public const ushort DeathScreenId = 0x55, ResurrectId = 0x54;

    // Mods compiled against 0.6.0-beta bind to this one-argument signature.
    public static byte[] DeathScreen(byte flags) => DeathScreen(flags, 0);

    /// <summary>
    /// S→C 0x55 (instance group, class 0x1435e68a8, read 0x1421a6190, dispatcher case 0x14 → listeners at +0xf78): the
    /// death screen. u8 flags: bit0, bit1 = hide, bit2, bit3, bit4; unless hidden: u32 BE (+0x18), a u8 when that u32 is
    /// non-zero, u16 BE. The HUD (0x140d5adf0 → HUD slot +0x4d0 = 0x140d838f0 → panel 0x140290db0(bit0, bit2, bit3))
    /// shows the "death_screen" panel (title ClientStrings "You have died!"). Its left button: "Exit" with bit0 (hardcore:
    /// it sends C→S 0x153, exit to character selection), "Resurrect in Town" with bit3, else "Resurrect" (shown when no
    /// flag is set); its right button "Resurrect at Checkpoint" with bit2 (without bit0); a third "Spectate" (PvP).
    /// Live 2026-10-17: 0x04 showed only "Resurrect at Checkpoint".
    /// </summary>
    public static byte[] DeathScreen(byte flags, ushort deaths)
    {
        var w = new LoginWriter().U16(DeathScreenId).U8(flags);
        if ((flags & 2) == 0) w.U32(0).U16(deaths);
        return w.ToArray();
    }

    public const ushort GameMessageId = 0x18;

    /// <summary>Highest 1-based <c>BackendErrors.dat</c> id carried unshifted in S→C 0x18 (reader <c>0x1421a3b07</c>:
    /// values &lt;= 0x2d2 select <c>BackendErrors</c>, values &gt; 0x2d2 subtract 0x2d3 for <c>ClientStrings2</c>,
    /// and bit 15 (<c>0x8000</c>) selects <c>ClientStrings</c> by 1-based id, i.e. 0-based row + 1: live 2026-12-10,
    /// 0x8000 | 8009 showed row 8008 "Foulborn {0}" and 0x8000 | 2911 showed row 2910 KitavaWeaken1).</summary>
    public const ushort BackendErrorMaxId = 0x02d2;

    /// <summary>Text table selected by the encoded id word in S→C 0x18 (<c>0x1421a3ab0</c>).</summary>
    public enum GameMessageSource : byte { BackendError = 0, ClientString = 1, ClientString2 = 2 }

    /// <summary>Common 1-based <c>BackendErrors.dat</c> ids used with <see cref="GameMessage"/>.</summary>
    public static class BackendErrorId
    {
        public const ushort NotEnoughRoomForItem = 95;
        public const ushort EnteredArea = 138;
        public const ushort FailedToApplyCurrency = 150;
        public const ushort MonsterRemaining1 = 172;
        public const ushort MonstersRemainingN = 173;
        public const ushort MonstersRemainingMoreThan50 = 174;
        public const ushort PlayerSlain = 198;
        public const ushort ReceivedRespecPoint1 = 216;
        public const ushort ReceivedRespecPointN = 217;
        public const ushort ReceivedPassivePoint1 = 218;
        public const ushort ReceivedPassivePointN = 219;
        public const ushort TradeAccepted = 224;
        public const ushort TradeCancelled = 225;
        public const ushort FullAtlasPassiveSkillRefund = 236;
        public const ushort CantChangeToHideoutFromHere = 333;
        public const ushort IncursionRecipeUnlockRejected = 488;
        public const ushort ReceivedAtlasRespecPoint1 = 549;
        public const ushort ReceivedAtlasRespecPointN = 550;
        public const ushort ReceivedAtlasPassivePoint1 = 551;
        public const ushort ReceivedAtlasPassivePointN = 552;
        public const ushort LootAllocationOptionDisabledInHardMode = 590;
    }

    /// <summary>
    /// S→C 0x18 (read <c>0x1421a3ab0</c> -> <c>0x1429a60d0</c>, write <c>0x1421a3980</c> ->
    /// <c>0x1429a5f50</c>, dispatcher case 3): localized system/error chat message by text table id.
    /// Wire: <c>u16 BE encodedId</c>, <c>u16 BE npcRow</c> (<c>0xffff</c> = none), <c>u16 LE flags</c> (raw),
    /// <c>u32 BE holdTimeMs</c>, <c>u32 LE chatColour</c> (raw <c>ChatColours.dat</c> row), <c>u8 numArgCount</c>,
    /// <c>u8 strArgCount</c>, <c>numArgCount × (u8 slot, CompactInt value)</c>, <c>strArgCount × WStr</c>.
    /// <paramref name="flags"/> defaults to <see cref="DirectedMessageFlags"/>: the retail 3.30 capture (2026-12-10) sets
    /// 0x0002 on every message addressed to the receiving player (EnteredArea, FailedToApplyCurrency, TradeAccepted,
    /// ChestLocked, ClientStrings notices) and leaves it 0 only on the PlayerSlain announcement (<see cref="DeathMessage"/>).
    /// Numeric argument slots seen there: 7 = <c>WorldAreas</c> row, 9 = item error (<c>ClientStrings</c> row + 1).
    /// </summary>
    /// <param name="id">Per <paramref name="source"/>: a 1-based <c>BackendErrors</c> id, a 1-based <c>ClientStrings</c>
    /// id (0-based row + 1, see <see cref="BackendErrorMaxId"/>), or the <c>ClientStrings2</c> id sent shifted by 0x2d3.</param>
    public static byte[] GameMessage(
        GameMessageSource source,
        ushort id,
        ushort npcRow = 0xffff,
        ushort flags = DirectedMessageFlags,
        uint holdTimeMs = 0,
        uint chatColour = 0,
        IReadOnlyList<(byte Slot, int Value)>? numericArgs = null,
        IReadOnlyList<string>? stringArgs = null)
    {
        ushort encodedId = source switch
        {
            GameMessageSource.ClientString => (ushort)(0x8000 | (id & 0x7fff)),
            GameMessageSource.ClientString2 => checked((ushort)(BackendErrorMaxId + 1 + id)),
            _ => id,
        };
        int numCount = Math.Min(numericArgs?.Count ?? 0, byte.MaxValue);
        int strCount = Math.Min(stringArgs?.Count ?? 0, byte.MaxValue);
        var w = new LoginWriter()
            .U16(GameMessageId)
            .U16(encodedId)
            .U16(npcRow)
            .U8((byte)flags).U8((byte)(flags >> 8))
            .U32(holdTimeMs)
            .RawU32(chatColour)
            .U8((byte)numCount)
            .U8((byte)strCount);
        for (int i = 0; i < numCount; i++)
        {
            var (slot, value) = numericArgs![i];
            w.U8(slot);
            CompactInt(w, value);
        }
        for (int i = 0; i < strCount; i++) w.WStr(stringArgs![i]);
        return w.ToArray();
    }

    /// <summary>S→C 0x18 <c>flags</c> retail sets on a message addressed to the receiving player.</summary>
    public const ushort DirectedMessageFlags = 0x0002;

    /// <summary>S→C 0x18 numeric argument slot carrying a <c>WorldAreas</c> row (EnteredArea).</summary>
    public const byte MessageSlotWorldArea = 7;

    /// <summary>S→C 0x18 numeric argument slot carrying an item error (<c>ClientStrings</c> row + 1, FailedToApplyCurrency).</summary>
    public const byte MessageSlotItemError = 9;

    /// <summary>
    /// S→C 0x18 death announcement (<see cref="BackendErrorId.PlayerSlain"/> = 198, <c>"{0} has been slain."</c>).
    /// Measured on official 3.29.3 captures; flags 0 (retail 3.30 capture: <c>0018 00c6 ffff 0000 ...</c>).
    /// </summary>
    public static byte[] DeathMessage(string characterName) =>
        GameMessage(GameMessageSource.BackendError, BackendErrorId.PlayerSlain, flags: 0, stringArgs: [characterName]);

    /// <summary>
    /// S→C 0x18 BackendErrors EnteredArea (1-based 138, <c>"You have entered {0}."</c>) with the area's <c>WorldAreas</c>
    /// row in slot 7. Retail sends it once per instance connection (3.30 capture: 28/28, e.g. <c>0018 008a ffff 0200
    /// 00000000 00000000 01 00 07 80a7</c> for <c>2_11_endgame_town</c> row 167).
    /// </summary>
    public static byte[] EnteredAreaMessage(int worldAreaRow) =>
        GameMessage(GameMessageSource.BackendError, BackendErrorId.EnteredArea,
            numericArgs: [(MessageSlotWorldArea, worldAreaRow)]);

    /// <summary>
    /// S→C 0x18 BackendErrors FailedToApplyCurrency (1-based 150, <c>"Failed to apply item: {0}"</c>) with the item error
    /// (<c>ClientStrings</c> row + 1) in slot 9. Retail sends it right before the refusing S→C 0x263 carrying the same
    /// error (3.30 capture: <c>0018 0096 ffff 0200 00000000 00000000 01 00 09 84bd</c>, then 0x263 result <c>0x04bd</c>).
    /// </summary>
    public static byte[] FailedToApplyCurrencyMessage(ushort itemError) =>
        GameMessage(GameMessageSource.BackendError, BackendErrorId.FailedToApplyCurrency,
            numericArgs: [(MessageSlotItemError, itemError)]);

    public const ushort AwardDisplayId = 0x01d5, CraftAwardId = 0x01d6, ClientStringNoticeId = 0x02cc;

    /// <summary>0-based <c>AwardDisplay.dat</c> rows for <see cref="AwardDisplay"/> (S→C 0x01d5).
    /// Prefer resolving dynamically by <c>Id</c> via <c>HideoutUnlockCatalog</c> so callers stay resilient to table row shifts.</summary>
    public static class AwardDisplayRow
    {
        public const byte LegionMapDeviceAward = 0;
        public const byte AtlasMissionKirac = 1;
        public const byte FavouredMapSlotUnlocked = 6;
        public const byte HarvestCraftingBenchUnlocked = 7;
        public const byte HeistStashUnlocked = 9;
        public const byte AtlasPassiveAllocationSetUnlock1 = 37;
        public const byte AtlasPassiveAllocationSetUnlock2 = 38;
        public const byte SixthMapDeviceSlotUnlocked = 40;
    }

    /// <summary>S→C 0x01d5 (3 bytes, read 0x140e27980, dispatcher case 0x86 at 0x142157206):
    /// displays an <c>AwardDisplay.dat</c> toast (0-based <paramref name="awardRow"/>).</summary>
    public static byte[] AwardDisplay(byte awardRow) => [0x01, 0xd5, awardRow];

    /// <summary>S→C 0x01d6 (6 bytes, read 0x140911270, dispatcher case 0x87 at 0x142157278):
    /// displays a Craft Received toast resolving <c>Mods.HASH32</c> (<paramref name="modHash32"/>) via
    /// <c>CraftingBenchOptions.Name</c> with <c>AwardDisplay</c> row 12 (<c>AtlasMissionGeneric</c>).</summary>
    public static byte[] CraftAward(uint modHash32) => new LoginWriter().U16(CraftAwardId).U32(modHash32).ToArray();

    /// <summary>S→C 0x02cc (4 bytes, write 0x1421b74f0 / read 0x1421b7550, dispatcher case 0xea):
    /// displays a <c>ClientStrings</c> notice (<c>u16 LE clientStringId</c>, raw unswapped).</summary>
    public static byte[] ClientStringNotice(ushort clientStringId) =>
        [0x02, 0xcc, (byte)clientStringId, (byte)(clientStringId >> 8)];

    public const ushort AliveStateId = 0x1f1;

    /// <summary>
    /// S→C 0x1f1 (world group): object header, u8, u8; the second u8 is 1 when the object is dead and 0 when it
    /// lives. The official death sends it with the dead flag set, the checkpoint resurrect with it clear.
    /// </summary>
    public static byte[] AliveState(uint objectId, uint chain, bool dead) =>
        new LoginWriter().U16(AliveStateId).U32(objectId).U32(chain).U16(0).U8(1).U8((byte)(dead ? 1 : 0)).ToArray();

    /// <summary>C→S 0x153 (id only): Esc → "Exit to Character Selection" (0x140cf1a20) and the hardcore death screen's
    /// Exit (0x140291180); the client skips it while its instance connection is already down (state +0xc3a0 = 1). The
    /// server answers with S→C 0x26 (code 0x2d2, empty message) and closes the instance connection while keeping the
    /// login connection open. Disconnected in game (instance at app+0x348), the client's frame update 0x140d551f0 empties
    /// the state stack and pushes the login state (id 7, 0x140d0c8f0) without deleting the login object; that state's
    /// enter (0x140d0d1c0) sees the login connection still logged in (login+0xde8 = 3) and pushes character select
    /// (id 9, 0x140d12170), which asks for the list again with login 0x18.</summary>
    public const ushort ExitToCharacterSelectId = 0x153;
    /// <summary>WorldAreas row 1 (CharacterSelect, "Character Select"): sent via S→C 0x02b4 before clean disconnect
    /// on C→S 0x0153 so the client displays "Entering Character Select" and replies with C→S 0x02cd.</summary>
    public const ushort CharacterSelectAreaHash = 0x4884;

    /// <summary>C→S 0x020a (3 bytes, vtable 0x14346cd00, writer 0x140e27920): a tutorial step or Help Panel article
    /// completed or dismissed; payload byte is the Tutorial.dat row index (0..18 tutorials, 17 = AllTutorials,
    /// 23..76 Help Panel articles, 77 = HidePopups).</summary>
    public const ushort TutorialCompleteId = 0x020a;
    public const int TutorialCompleteLength = 3;
    public const byte TutorialSkipAll = 0x11;
    public static byte ReadTutorialComplete(ReadOnlySpan<byte> m) => m[2];

    /// <summary>C→S 0x1a (u16 id, u8 reason = 0; 3 bytes): Esc → "Exit to Log In Screen" (0x142168fe0(instance, 0)) and
    /// "Exit Path of Exile" (0x140cf1ab0), sent right after C→S 0x2cd before the client shuts down the instance socket.
    /// The server tells Auth to close the account's login connection so the login state lands on the log in screen
    /// instead of pushing character selection.</summary>
    public const ushort ExitToLoginId = 0x1a;

    /// <summary>S→C 0x26 (u16 code, wstr message; handler 0x1421505f0): clean instance disconnect. Code 0x2d2 with an
    /// empty message is handled specially by 0x140d52ce0 to produce an empty reason string (no "Abnormal disconnect" log
    /// or popup). Any non-0x0f code (such as <see cref="DisconnectErrorCode"/>, 1-based <c>BackendErrors</c> row 12
    /// <c>Disconnected</c> = <c>0x0d</c>) paired with a non-empty message renders that message directly on the client's
    /// disconnect banner even before S→C 0x1d.</summary>
    public const ushort DisconnectId = 0x26;
    public const ushort DisconnectErrorCode = 0x0d;
    public const ushort DisconnectCleanCode = 0x2d2;

    public static byte[] Disconnect(ushort code = DisconnectCleanCode, string message = "") =>
        new LoginWriter().U16(DisconnectId).U16(code).WStr(message).ToArray();

    /// <summary>C→S 0x54 (class 0x1435ca9d8, write 0x141f99ba0), sent by the death screen's buttons (0x140291180):
    /// u8 flags, bit0 set by the "Resurrect in Town" button, clear for the checkpoint one.</summary>
    public static bool ReadResurrectInTown(ReadOnlySpan<byte> m) => (m[2] & 1) != 0;

    /// <summary>Relocate and stop a glide. Unlike MoveTo, height is Positioned's signed fixed-height marker and
    /// worldZ is its float z, copied directly by the client. Marker 0x7fffffff (<see cref="FollowTerrain"/>, the default)
    /// selects terrain and ignores worldZ; any other marker pins the object at that world z. The default was once 0,
    /// which pinned every teleported player at z = 0: under the ground wherever the ground is raised (/tp, arena gates,
    /// Resurrect at Checkpoint).</summary>
    public const ushort FadeMoveId = 0xcb;

    /// <summary>S→C 0xcb (class 0x1435e7860, dispatcher case 0x3d, read 0x1421ab370; no object header): u32 object id,
    /// i32 x, i32 y, f32 seconds, f32 rotation (facing angle in radians → +0x18; retail 3.30 capture sends e.g. pi),
    /// f32 f1 (+0x28), f32 f2 (+0x2c) (all big-endian), u8 flags (bit0 fade, bit1 altClear, bit2 → trailing
    /// u8 clearStyle). The case calls the world's slot +0x350 (0x141659e10), which hands the object, the seconds,
    /// the cell, and the facing rotation to 0x14218ba10 and, when the object is the local player and bit0 is set,
    /// darkens the screen over 0.8 × seconds (0x1410c3720). On expiry (0x141659f70), clearStyle 1 clears over 2.0 s,
    /// 2 over 3.0 s, bit1 clears over 1.5 s after 2.0 − 0.2 × seconds, else default 0.8 × seconds.</summary>
    public static byte[] FadeMove(uint objectId, int x, int y, float seconds, bool fade = true, bool altClear = false, byte? clearStyle = null) =>
        FadeMove(objectId, x, y, seconds, rotation: 0f, fade, altClear, clearStyle);

    /// <summary>Overload specifying facing <paramref name="rotation"/> in radians (+0x18).</summary>
    public static byte[] FadeMove(uint objectId, int x, int y, float seconds, float rotation, bool fade = true, bool altClear = false, byte? clearStyle = null)
    {
        byte flags = (byte)((fade ? 0x01 : 0) | (altClear ? 0x02 : 0) | (clearStyle.HasValue ? 0x04 : 0));
        var w = new LoginWriter().U16(FadeMoveId).U32(objectId).U32((uint)x).U32((uint)y)
            .U32(BitConverter.SingleToUInt32Bits(seconds))
            .U32(BitConverter.SingleToUInt32Bits(rotation))
            .U32(0).U32(0).U8(flags);
        if (clearStyle is byte style) w.U8(style);
        return w.ToArray();
    }

    public const ushort AnimatedSwapRowId = 0x026f, AnimatedSwapPathId = 0x0270, AnimatedSpeedId = 0x0271;

    /// <summary>S→C 0x026f (world group, vtable 0x1435e83c8, read 0x141fe5a20, Animated::HandleMessage 0x141e5d687):
    /// swaps an Animated entity's model/rig at runtime to a 0-based <c>MiscAnimated.dat</c> row without recreating the entity.</summary>
    public static byte[] AnimatedSwapRow(uint objectId, uint miscAnimatedRow) =>
        new LoginWriter().U16(AnimatedSwapRowId).U32(objectId).U32(0).U16(0).U32(miscAnimatedRow).ToArray();

    /// <summary>S→C 0x0270 (world group, vtable 0x1435e8328, read 0x141fe5b60, Animated::HandleMessage 0x141e5d4b7):
    /// swaps an Animated entity's <c>.ao</c> path at runtime without recreating the entity.</summary>
    public static byte[] AnimatedSwapPath(uint objectId, string aoPath) =>
        new LoginWriter().U16(AnimatedSwapPathId).U32(objectId).U32(0).U16(0).WStr(aoPath).ToArray();

    /// <summary>S→C 0x0271 (world group, vtable 0x1435e8348, read 0x141fe5bf0, Animated::HandleMessage 0x141e5d492):
    /// adjusts an Animated entity's playback speed/blend scale (<c>slot = false</c> writes +0x250, <c>true</c> writes +0x254).</summary>
    public static byte[] AnimatedSpeed(uint objectId, float speed, bool slot = false) =>
        new LoginWriter().U16(AnimatedSpeedId).U32(objectId).U32(0).U16(0)
            .U32(BitConverter.SingleToUInt32Bits(speed)).U8((byte)(slot ? 1 : 0)).ToArray();

    public const ushort CompletionNotificationId = 0x02d8;

    /// <summary>S→C 0x02d8 (instance group, vtable 0x1435e6cd0, read 0x1421b9d40, handler 0x142154709 → 0x1402ab2c0):
    /// displays a <c>CompletionNotification.dat</c> HUD banner/toast (0-based row, 0xFFFF = none) with optional int/string format args.</summary>
    public static byte[] CompletionNotification(ushort rowIndex, IReadOnlyList<(byte Tag, int Value)>? intParams = null,
        IReadOnlyList<string>? strParams = null)
    {
        int ints = Math.Min(intParams?.Count ?? 0, byte.MaxValue);
        int strs = Math.Min(strParams?.Count ?? 0, byte.MaxValue);
        var w = new LoginWriter().U16(CompletionNotificationId).U16(rowIndex).U8((byte)ints).U8((byte)strs);
        for (int i = 0; i < ints; i++)
        {
            var (tag, val) = intParams![i];
            w.U8(tag);
            CompactInt(w, val);
        }
        for (int i = 0; i < strs; i++) w.WStr(strParams![i]);
        return w.ToArray();
    }

    public const ushort AreaStatsId = 0x019d, AreaStatUpdateId = 0x019e, AreaSecondaryStatUpdateId = 0x019f, MapOverlayNoticeId = 0x015b;

    /// <summary>S→C 0x019d (instance group, vtable 0x1435e71d0, read 0x1421af700, handler 0x142157066): replaces primary (+0x120)
    /// and secondary (+0x140) dynamic area stats and refreshes the Map Overlay mod list.</summary>
    public static byte[] AreaStats(IReadOnlyList<(uint StatId, int Value)> primary, IReadOnlyList<(uint StatId, int Value)>? secondary = null)
    {
        var w = new LoginWriter().U16(AreaStatsId);
        CompactUInt(w, (uint)primary.Count);
        foreach (var (id, val) in primary) { CompactUInt(w, id); CompactInt(w, val); }
        int secCount = secondary?.Count ?? 0;
        CompactUInt(w, (uint)secCount);
        if (secondary is not null)
            foreach (var (id, val) in secondary) { CompactUInt(w, id); CompactInt(w, val); }
        return w.ToArray();
    }

    /// <summary>S→C 0x019e (instance group, vtable 0x1435e64f8, read 0x1421af830, handler 0x142157110): updates one primary
    /// area stat (u16 BE statId, i32 BE value) and refreshes the Map Overlay.</summary>
    public static byte[] AreaStatUpdate(ushort statId, int value) =>
        new LoginWriter().U16(AreaStatUpdateId).U16(statId).U32((uint)value).ToArray();

    /// <summary>S→C 0x019f (instance group, vtable 0x1435e64f8, read 0x1421af830, handler 0x14215715b): updates one secondary
    /// area stat (u16 BE statId, i32 BE value) and refreshes the Map Overlay.</summary>
    public static byte[] AreaSecondaryStatUpdate(ushort statId, int value) =>
        new LoginWriter().U16(AreaSecondaryStatUpdateId).U16(statId).U32((uint)value).ToArray();

    /// <summary>S→C 0x015b (instance group, vtable 0x14346cd00, read 0x140e27980, handler 0x142156b2c → 0x1406b2400):
    /// formats ClientStrings row 181 with a u8 counter on the Map Overlay.</summary>
    public static byte[] MapOverlayNotice(byte value) => [0x01, 0x5b, value];

    /// <summary>The f32 the client keeps in Positioned +0x2b4 when no custom z is set (<c>FUN_14015a9a0</c> returns
    /// <c>[0x1436af618]</c> = 0x7f7fffff). <c>0x141e38780</c> compares +0x2b4 against it to tell a custom z override,
    /// and <c>0x141e37740</c> resets +0x2b4 to it when the object returns to the terrain. Retail sends it in every
    /// terrain-following 0x1b7 (70 760 of 70 760 in the 3.30 capture); a 0.0 there reads as an override to z = 0.</summary>
    public const float FollowTerrainZ = float.MaxValue;

    // The signature compiled mods bind to; the overload below adds the header's ordering fields.
    public static byte[] Teleport(uint objectId, int x, int y, uint height, float worldZ) =>
        Teleport(objectId, x, y, height, worldZ, 0, 0);

    /// <summary>S→C 0x1b7: header, i32 x, i32 y, u32 height marker (+0x290), f32 world z (+0x2b4).
    /// Terrain-following production callers should pass <see cref="FollowTerrainZ"/> (<c>0x7f7fffff</c>); default stays
    /// <c>0</c> only so existing Core unit tests remain untouched.</summary>
    public static byte[] Teleport(uint objectId, int x, int y, uint height = FollowTerrain, float worldZ = 0,
        uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(TeleportId).U32(objectId).U32(orderKey).U16(checkpoint).U32((uint)x).U32((uint)y)
            .U32(height).U32(BitConverter.SingleToUInt32Bits(worldZ)).ToArray();

    /// <summary>S→C 0x128 (class 0x1435e7680, read 0x1421ace20): where objects are, in grid cells: compact count, then
    /// u32 object, u32 x, u32 y. The client (case 0x50 of 0x142150ae0, not in lockstep) puts the player on the first record
    /// when it is 20 or more cells from it, and then puts every listed object on its record; otherwise only the objects
    /// 20 or more cells from theirs. It logs "Resyncing id" for each. The first record must be the player.</summary>
    public const ushort ResyncId = 0x128;
    public static byte[] Resync(IReadOnlyCollection<(uint Id, int X, int Y)> objects)
    {
        var w = new LoginWriter().U16(ResyncId);
        CompactInt(w, objects.Count);
        foreach (var (id, x, y) in objects) w.U32(id).U32((uint)x).U32((uint)y);
        return w.ToArray();
    }

    /// <summary>S→C 0x2b2 (Positioned): object header, u8, u8; two zeros stop the object blocking paths. GGG sends it about
    /// 165 ms after a monster's life reaches 0, with the object id repeated in the header's order key.</summary>
    public static byte[] StopBlocking(uint objectId) =>
        SetBlocking(objectId, false, orderKey: objectId, checkpoint: 0x7000);

    public const ushort SetBlockingId = 0x2b2;

    /// <summary>S→C 0x2b2 (Positioned; 14 bytes): object header, u8 blocking, u8 second flag. Retail sends (0, 0) when a
    /// monster dies (6 879 in the 3.30 capture) and (1, 0) when an emerging monster becomes solid (687).</summary>
    public static byte[] SetBlocking(uint objectId, bool blocking, bool flag2 = false, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(SetBlockingId).U32(objectId).U32(orderKey).U16(checkpoint)
            .U8(blocking ? (byte)1 : (byte)0).U8(flag2 ? (byte)1 : (byte)0).ToArray();

    /// <summary>The network's signed compact int (writer 0x141faa680, reader 0x141faa790): 1 byte for -0x40..0x3f, then
    /// 2/3/4 bytes with prefixes 0x80/0xc0/0xe0 (6/5/4 value bits in the first byte), else 0xf0 + 4 bytes, big-endian.</summary>
    public static void CompactInt(LoginWriter w, int v)
    {
        uint u = (uint)v;
        if (v >= -0x40 && v < 0x40) { w.U8((byte)(u & 0x7f)); return; }
        if (v >= -0x2000 && v < 0x2000) { w.U8((byte)(((u >> 8) & 0x3f) | 0x80)).U8((byte)u); return; }
        if (v >= -0x100000 && v < 0x100000) { w.U8((byte)(((u >> 16) & 0x1f) | 0xc0)).U8((byte)(u >> 8)).U8((byte)u); return; }
        if (v >= -0x4000000 && v < 0x4000000) { w.U8((byte)(((u >> 24) & 0x0f) | 0xe0)).U8((byte)(u >> 16)).U8((byte)(u >> 8)).U8((byte)u); return; }
        w.U8(0xf0).U32(u);
    }

    /// <summary>Unsigned compact int (client reader 0x14089dc40, in-memory 0x141e655b0): &lt; 0x80 one byte; 0x80 + 14 bits;
    /// 0xc0 + 21 bits; 0xe0 + 28 bits; else 0xf0 + u32 big-endian.</summary>
    public static void CompactUInt(LoginWriter w, uint v)
    {
        if (v < 0x80) { w.U8((byte)v); return; }
        if (v < 0x4000) { w.U8((byte)(0x80 | v >> 8)).U8((byte)v); return; }
        if (v < 0x200000) { w.U8((byte)(0xc0 | v >> 16)).U8((byte)(v >> 8)).U8((byte)v); return; }
        if (v < 0x10000000) { w.U8((byte)(0xe0 | v >> 24)).U8((byte)(v >> 16)).U8((byte)(v >> 8)).U8((byte)v); return; }
        w.U8(0xf0).U32(v);
    }

    /// <summary>
    /// Splits decrypted C→S bytes into the messages <see cref="ClientPackets"/> and <see cref="TryClientMessageLength"/> frame (fixed or variable length).
    /// Stops at the first unknown id or malformed variable-length field (there is no length prefix, so the rest cannot be framed)
    /// and returns it as <paramref name="unknown"/>; a known message cut off at the end is returned as <paramref name="partial"/>
    /// to prepend to the next chunk. Never throws on malformed wire fields.
    /// </summary>
    public static List<(ushort Id, byte[] Bytes)> SplitClientMessages(ReadOnlySpan<byte> data, out byte[] partial, out byte[] unknown)
    {
        var result = new List<(ushort, byte[])>();
        partial = []; unknown = [];
        int pos = 0;
        while (pos < data.Length)
        {
            if (data.Length - pos < 2) { partial = data[pos..].ToArray(); break; }
            ushort id = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            var status = TryClientMessageLength(id, data[pos..], out int len);
            if (status == WireMeasure.Invalid) { unknown = data[pos..].ToArray(); break; }
            if (status == WireMeasure.Incomplete || data.Length - pos < len) { partial = data[pos..].ToArray(); break; }
            result.Add((id, data.Slice(pos, len).ToArray()));
            pos += len;
        }
        return result;
    }

    /// <summary>Custom mod message envelope (non-retail extension): u16 BE 0xF7E0, u32 BE payload length
    /// (≤ <see cref="ModEnvelopeMaxPayload"/>), followed by <c>payloadLen</c> bytes. Framed cleanly so subsequent
    /// retail messages in the same TCP read continue decoding and split envelopes reassemble across reads.</summary>
    public const ushort ModEnvelopeId = 0xF7E0;

    /// <summary>Maximum payload length accepted in a <see cref="ModEnvelopeId"/> frame (64 KiB).</summary>
    public const int ModEnvelopeMaxPayload = 64 * 1024;

    /// <summary>Upper bound on unframed trailing bytes retained across TCP reads per connection.</summary>
    public const int MaxClientCarryBytes = ModEnvelopeMaxPayload + 64;

    static WireMeasure TryClientMessageLength(ushort id, ReadOnlySpan<byte> data, out int length)
    {
        switch (id)
        {
            case InstanceDelve.RouteId: return FromNullableLength(InstanceDelve.RouteLength(data), out length);
            case InstanceChat.ChatId: return InstanceChat.MeasureLength(data, out length);
            case InstanceItems.CommandId: return InstanceItems.MeasureCommandLength(data, out length);
            case InstanceNpcs.BuyId: return FromNullableLength(InstanceNpcs.BuyLength(data), out length);
            case InstanceNpcs.CtrlBuyId: return FromNullableLength(InstanceNpcs.CtrlBuyLength(data), out length);
            case InstanceStash.ReorderTabsId: return FromNullableLength(InstanceStash.ReorderTabsLength(data), out length);
            case InstanceStash.RenameTabId: return InstanceStash.MeasureRenameTabLength(data, out length);
            case InstanceItems.SetItemNoteId: return InstanceItems.MeasureSetItemNoteLength(data, out length);
            case InstanceItems.ListWithPriceId: return InstanceItems.MeasureListWithPriceLength(data, out length);
            case InstanceStash.MoveToAffinityTabId: return FromNullableLength(InstanceStash.MoveToAffinityTabLength(data), out length);
            case InstanceStash.SetAffinitiesId: return FromNullableLength(InstanceStash.SetAffinitiesLength(data), out length);
            case InstanceWaypoints.VisitHideoutId or InstanceWaypoints.VisitMenagerieId:
                return InstanceWaypoints.MeasureVisitHideoutLength(data, out length);
            case InstanceSocial.FriendAddId: return InstanceSocial.MeasureFriendAddLength(data, out length);
            // 2 + WStr (writer 0x141f98140).
            case InstanceSocial.PartyInviteId or InstanceSocial.PartyKickId or InstanceSocial.PartyTravelId
                or InstanceSocial.PartyPromoteId or InstanceSocial.SocialStatusId
                or InstanceGuilds.CreateId or InstanceGuilds.InviteId or InstanceGuilds.RemoveMemberId
                or InstanceGuilds.SetStatusId or InstanceGuilds.RenameId or InstanceGuilds.SetTagId
                or InstanceSocial.DuelChallengeId:
                return MeasureWStrMessage(data, prefixBytes: 2, suffixBytes: 0, out length);
            // 2 + WStr + u8 (writer 0x141f9baf0).
            case InstanceSocial.PublicPartyId or InstanceGuilds.SetMemberRankId or InstanceSocial.HideoutInviteId:
                return MeasureWStrMessage(data, prefixBytes: 2, suffixBytes: 1, out length);
            // 2 + u8 + WStr (Atlas tree rename, writer 0x141fa5e60).
            case InstanceEntities.AtlasTreeRenameId:
                return MeasureWStrMessage(data, prefixBytes: 3, suffixBytes: 0, out length);
            // 2 + WStr + WStr (writer 0x141f9b950; 0x0280 sent on area entry by 0x140d59480).
            case 0x0081 or 0x0280:
                return MeasureTwoWStrMessage(data, suffixBytes: 0, out length);
            // 2 + WStr + WStr + u32 + u8 (shop buy, writer 0x141fa1160).
            case InstanceShop.BuyId:
                return MeasureTwoWStrMessage(data, suffixBytes: 5, out length);
            // u16 id + 4 narrow UTF-8 strings (each u16 BE len + bytes; shop delivery quote/order, writer 0x141fa1600).
            case InstanceShop.ShippingQuoteRequestId or InstanceShop.PlaceOrderId:
                return MeasureFourNarrowStrMessage(data, out length);
            // u16 id, u8 flags, optional u32 when bit 0 is clear (writer 0x141fa1b30, main frame loop 0x140d551f0).
            case 0x0158:
                return Measure0158(data, out length);
            // u16 id, u16 BE len, len bytes (0x02cd writer 0x141fa6480; 0x02fc writer 0x141fa62c0).
            case InstanceTransfer.LeaveAreaAckId or 0x02fc:
                return MeasureBlob16(data, out length);
            // u16 id, u16 BE len1, len1 bytes, u16 BE len2, len2 bytes (writer 0x141fa4140).
            case 0x0281:
                return MeasureTwoBlob16(data, out length);
            // u16 id, u32 BE, u16 BE n, n * u32 BE (salvage box open, writer 0x141fa3bf0 → 0x141faa4a0).
            case InstanceShop.OpenSalvageBoxId:
                return MeasureSalvageBox(data, out length);
            // u16 id, u8 count, count * u16 (writer 0x141fa6890 → 0x141fab0b0, a vector of u16 whose byte length it
            // writes whole; it throws instead of sending when the count does not fit in one byte).
            case 0x021f:
                return Measure021f(data, out length);
            // u16 id, u32, u16, then a u16 BE length + bytes (writer 0x141fa8cb0 → 0x141faaf20).
            case 0x02c4:
                return MeasureBlob16(data, out length, lengthAt: 8);
            // u16 id, 32 raw bytes, u8, u8, then two compact wstr (writer 0x141fa0c50).
            case 0x0121:
                return MeasureWStrList(data, prefixBytes: 36, count: 2, suffixBytes: 0, out length);
            // u16 id, then three compact wstr (writer 0x141fa1410).
            case 0x012f:
                return MeasureWStrList(data, prefixBytes: 2, count: 3, suffixBytes: 0, out length);
            // u16 id, u32, u32, u32, then a compact wstr with a u8 element count (writer 0x141fa2ea0 → 0x141fac5f0).
            case 0x0208:
                return Measure0208(data, out length);
            // u16 id, u8 count, count * u8 (Heist sign contract, writer 0x141fa3d30 → 0x141fab790).
            case 0x0279:
                return MeasureU8ListMessage(data, prefixBytes: 2, out length);
            // u16 id, u8 wing, u8 count, count * u8 (Heist blueprint crew, writer 0x141fa3fc0 → 0x141fab790).
            case 0x027f:
                return MeasureU8ListMessage(data, prefixBytes: 3, out length);
            // u16 id, u8, u8 n1, n1 bytes, u8 n2, n2 bytes, u8, u8 (recombine, writer 0x141fa49e0).
            case 0x028f:
                return MeasureRecombine(data, out length);
            // u16 id, u32 BE netId, u8 count, count * (u8 + u32 BE + u32 BE) (Necropolis Lantern enter, writer 0x141fa5c10).
            case 0x02a5:
                return MeasureNecropolisLantern(data, out length);
            // u16 id, u8 ruleset, CompactUInt(len), len bytes (ruleset message, writer 0x141fa7c10 / reader 0x141fa7ca0).
            case InstanceRulesets.ActionId:
                return InstanceRulesets.MeasureActionLength(data, out length);
            // u16 id, u16 hideoutHash, u16 musicHash, u8 environment, u16 count, count * 11B (writer 0x141fa3630 → 0x141fab3f0).
            case InstanceHideoutEditing.LayoutId:
                return InstanceHideoutEditing.MeasureLayoutLength(data, out length);
            // Custom mod envelope (non-retail): u16 BE 0xF7E0, u32 BE payloadLen (<= ModEnvelopeMaxPayload), payload bytes.
            case ModEnvelopeId:
                return MeasureModEnvelope(data, out length);
            // The Trade Market panel's requests: u16 id, u8, u32 BE request number (writer 0x14085f290), then
            // 0x01e2 CompactUInt(len), len bytes (0x14085f360); 0x01e4 CompactUInt(len), len bytes, u16 BE len, len bytes
            // (0x1408c0f40); 0x01e6 u16 BE len, len bytes (0x1408c1070); 0x01e8 / 0x01ea u16 BE len, len bytes, u8 (0x1408c1230).
            case 0x01e2 or 0x01e4 or 0x01e6 or 0x01e8 or 0x01ea:
                return MeasureTradeMarket(id, data, out length);
            default:
                if (KnownClientLength(id) is int fixedLen) { length = fixedLen; return WireMeasure.Ok; }
                length = 0;
                return WireMeasure.Invalid;
        }
    }

    /// <summary>Largest CompactUInt part of a Trade Market request (0x01e2 / 0x01e4) that is framed; a larger one is
    /// malformed. The search carries an LZ4-packed search JSON of a few hundred bytes.</summary>
    const uint TradeMarketMaxPayload = 0x200000;

    /// <summary>Measures a C→S Trade Market request (0x01e2, 0x01e4, 0x01e6, 0x01e8, 0x01ea): the 7-byte header, then the
    /// parts the request's writer adds (see <see cref="TryClientMessageLength"/>).</summary>
    static WireMeasure MeasureTradeMarket(ushort id, ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        int pos = 7;
        if (data.Length < pos) return WireMeasure.Incomplete;
        if (id is 0x01e2 or 0x01e4)
        {
            if (data.Length < pos + 1) return WireMeasure.Incomplete;
            int lengthBytes = CompactUIntLength(data[pos]);
            if (data.Length < pos + lengthBytes) return WireMeasure.Incomplete;
            uint n = ReadCompactUInt(data[pos..]);
            if (n > TradeMarketMaxPayload) return WireMeasure.Invalid;
            pos += lengthBytes + (int)n;
        }
        if (id != 0x01e2)
        {
            if (data.Length < pos + 2) return WireMeasure.Incomplete;
            pos += 2 + BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            if (id is 0x01e8 or 0x01ea) pos += 1;
        }
        if (data.Length < pos) return WireMeasure.Incomplete;
        length = pos;
        return WireMeasure.Ok;
    }

    static int CompactUIntLength(byte first) => first < 0x80 ? 1 : first < 0xc0 ? 2 : first < 0xe0 ? 3 : first < 0xf0 ? 4 : 5;

    static uint ReadCompactUInt(ReadOnlySpan<byte> b) => CompactUIntLength(b[0]) switch
    {
        1 => b[0],
        2 => (uint)((b[0] & 0x3f) << 8 | b[1]),
        3 => (uint)((b[0] & 0x1f) << 16 | b[1] << 8 | b[2]),
        4 => (uint)((b[0] & 0x0f) << 24 | b[1] << 16 | b[2] << 8 | b[3]),
        _ => (uint)(b[1] << 24 | b[2] << 16 | b[3] << 8 | b[4]),
    };

    static WireMeasure FromNullableLength(int? len, out int length)
    {
        if (len is int v) { length = v; return WireMeasure.Ok; }
        length = 0;
        return WireMeasure.Incomplete;
    }

    static WireMeasure MeasureWStrMessage(ReadOnlySpan<byte> data, int prefixBytes, int suffixBytes, out int length)
    {
        length = 0;
        if (data.Length < prefixBytes) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(data[prefixBytes..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        int total = prefixBytes + textLength + suffixBytes;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureTwoWStrMessage(ReadOnlySpan<byte> data, int suffixBytes, out int length) =>
        MeasureWStrList(data, prefixBytes: 2, count: 2, suffixBytes, out length);

    /// <summary>Measures <paramref name="count"/> compact wide strings (client writer 0x140e0b250) that follow
    /// <paramref name="prefixBytes"/> bytes, then <paramref name="suffixBytes"/> more.</summary>
    static WireMeasure MeasureWStrList(ReadOnlySpan<byte> data, int prefixBytes, int count, int suffixBytes, out int length)
    {
        length = 0;
        if (data.Length < prefixBytes) return WireMeasure.Incomplete;
        int pos = prefixBytes;
        for (int i = 0; i < count; i++)
        {
            var status = LoginReader.TryMeasureWStr(data[pos..], out int textLength);
            if (status != WireMeasure.Ok) return status;
            pos += textLength;
        }
        int total = pos + suffixBytes;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    /// <summary>Measures C→S 0x021f: u16 id, u8 count, then the vector's <c>count * 2</c> bytes.</summary>
    static WireMeasure Measure021f(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 3) return WireMeasure.Incomplete;
        int total = 3 + data[2] * 2;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    /// <summary>Measures C→S 0x0208: 14 fixed bytes, then a compact wide string whose element count is one byte.</summary>
    static WireMeasure Measure0208(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 14) return WireMeasure.Incomplete;
        var status = MeasureWStr8(data[14..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        length = 14 + textLength;
        return WireMeasure.Ok;
    }

    /// <summary>Measures a compact wide string with a one-byte element count (client writer 0x141fac5f0, the u8 sibling
    /// of 0x140e0b250): the count, then per element one byte (tag &lt; 0x80), three bytes (0x80 + UTF-16 unit LE) or five
    /// bytes (0xC0 + code point u32 LE). A surrogate pair is one element and one 0xC0 code point, and a lone surrogate is
    /// 0x80 + 0xFFFD, so 0xC0 never carries a BMP or surrogate code point.</summary>
    static WireMeasure MeasureWStr8(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 1) return WireMeasure.Incomplete;
        int count = data[0];
        int pos = 1;
        for (int i = 0; i < count; i++)
        {
            if (pos >= data.Length) return WireMeasure.Incomplete;
            byte tag = data[pos++];
            if (tag < 0x80) continue;
            if (tag == 0x80)
            {
                if (data.Length - pos < 2) return WireMeasure.Incomplete;
                ushort unit = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos, 2));
                if (unit is >= 0xD800 and < 0xE000) return WireMeasure.Invalid;
                pos += 2;
            }
            else if (tag == 0xC0)
            {
                if (data.Length - pos < 4) return WireMeasure.Incomplete;
                uint cp = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
                if (cp < 0x10000 || cp > 0x10FFFF) return WireMeasure.Invalid;
                pos += 4;
            }
            else return WireMeasure.Invalid;
        }
        length = pos;
        return WireMeasure.Ok;
    }

    static WireMeasure Measure0158(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 3) return WireMeasure.Incomplete;
        int total = (data[2] & 1) != 0 ? 3 : 7;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureBlob16(ReadOnlySpan<byte> data, out int length, int lengthAt = 2)
    {
        length = 0;
        if (data.Length < lengthAt + 2) return WireMeasure.Incomplete;
        int total = lengthAt + 2 + BinaryPrimitives.ReadUInt16BigEndian(data[lengthAt..]);
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureTwoBlob16(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 4) return WireMeasure.Incomplete;
        int secondAt = 4 + BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if (data.Length - secondAt < 2) return WireMeasure.Incomplete;
        int total = secondAt + 2 + BinaryPrimitives.ReadUInt16BigEndian(data[secondAt..]);
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureSalvageBox(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 8) return WireMeasure.Incomplete;
        int total = 8 + BinaryPrimitives.ReadUInt16BigEndian(data[6..]) * 4;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureRecombine(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 4) return WireMeasure.Incomplete;
        int n2At = 4 + data[3];
        if (n2At >= data.Length) return WireMeasure.Incomplete;
        int total = n2At + 1 + data[n2At] + 2;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureFourNarrowStrMessage(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        int pos = 2;
        for (int i = 0; i < 4; i++)
        {
            if (data.Length - pos < 2) return WireMeasure.Incomplete;
            int strLen = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            pos += 2 + strLen;
            if (pos > data.Length) return WireMeasure.Incomplete;
        }
        length = pos;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureU8ListMessage(ReadOnlySpan<byte> data, int prefixBytes, out int length)
    {
        length = 0;
        if (data.Length <= prefixBytes) return WireMeasure.Incomplete;
        int total = prefixBytes + 1 + data[prefixBytes];
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureNecropolisLantern(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 7) return WireMeasure.Incomplete;
        int total = 7 + data[6] * 9;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    static WireMeasure MeasureModEnvelope(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 6) return WireMeasure.Incomplete;
        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(data[2..]);
        if (payloadLen > ModEnvelopeMaxPayload) return WireMeasure.Invalid;
        int total = 6 + (int)payloadLen;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    /// <summary>First 8 bytes of the 16-byte SipHash-2-4 key for C→S 0x0E (<c>0x142fc9c38</c> in 3.29.3c, loaded by
    /// <c>0x14214ee50</c> and concatenated with login 0x14 / instance 0x27 <c>Data8</c>).</summary>
    public static ReadOnlySpan<byte> OpeningDigestKeyPrefix => [0x8d, 0x75, 0x09, 0xa3, 0xfe, 0xa5, 0x17, 0x81];

    /// <summary>Computes the 12-byte C→S 0x0E <see cref="InstanceOpening.Digest"/>: 8-byte little-endian SipHash-2-4
    /// over <paramref name="unixTime"/> (LE) with key <see cref="OpeningDigestKeyPrefix"/> ‖ <paramref name="data8"/>,
    /// followed by <paramref name="unixTime"/> in big-endian (<c>0x14214ee50</c> / <c>0x141f97550</c>).</summary>
    public static byte[] ComputeOpeningDigest(ReadOnlySpan<byte> data8, uint unixTime)
    {
        if (data8.Length != 8) throw new ArgumentException("Opening Data8 must be 8 bytes.", nameof(data8));
        Span<byte> key = stackalloc byte[16];
        OpeningDigestKeyPrefix.CopyTo(key);
        data8.CopyTo(key[8..]);
        Span<byte> timeLe = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(timeLe, unixTime);
        var digest = new byte[12];
        SipHash24.ComputeBytes(key, timeLe, digest);
        BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(8, 4), unixTime);
        return digest;
    }

    /// <summary>Verifies a client's C→S 0x0E <see cref="InstanceOpening.Digest"/> against <paramref name="data8"/> in
    /// constant time. When <paramref name="nowUnixSeconds"/> is given, also checks that the embedded 32-bit Unix
    /// timestamp is within <paramref name="maxSkewSeconds"/> (handling uint32 wrap safely).</summary>
    public static bool VerifyOpeningDigest(InstanceOpening opening, ReadOnlySpan<byte> data8, long? nowUnixSeconds = null,
        long maxSkewSeconds = 300)
    {
        if (opening is null || opening.Digest.Length != 12 || data8.Length != 8) return false;
        uint clientTime = BinaryPrimitives.ReadUInt32BigEndian(opening.Digest.AsSpan(8, 4));
        Span<byte> key = stackalloc byte[16];
        OpeningDigestKeyPrefix.CopyTo(key);
        data8.CopyTo(key[8..]);
        Span<byte> timeLe = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(timeLe, clientTime);
        Span<byte> expected = stackalloc byte[8];
        SipHash24.ComputeBytes(key, timeLe, expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, opening.Digest.AsSpan(0, 8))) return false;
        if (nowUnixSeconds is long now)
        {
            if (maxSkewSeconds < 0) return false;
            long diff = unchecked((int)(clientTime - (uint)now));
            if (Math.Abs(diff) > maxSkewSeconds) return false;
        }
        return true;
    }

    /// <summary>Parses the client's plaintext opening, or null if fewer than <see cref="OpeningLength"/> bytes arrived.</summary>
    public static InstanceOpening? TryReadOpening(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < OpeningLength) return null;
        var r = new LoginReader(buf);
        if (r.U16() != TicketId) throw new InvalidDataException("instance connection must start with 0x000F");
        uint ticket = r.U32();
        if (r.U16() != HelloId) throw new InvalidDataException("expected 0x000E after 0x000F");
        return new InstanceOpening(ticket, r.Fixed(12), r.U32(), r.U32(), r.U8(), r.U8());
    }
}

/// <summary>
/// S→C 0x1d (class 0x1435e4c20, write 0x142147f10; dispatcher case 6): the instance's area. The client logs
/// "Client-Safe Instance ID = {InstanceId}" and "Generating level {Level} area "{id}" with seed {Seed}", then queues area
/// generation. AreaHash is WorldAreas.HASH16 (unknown: "Instance sent world area that does not exist"). Level 0 means
/// the area's own level. LeagueStats enables flag 0x21.6 and the first compact pair list (+0x100), copied to world
/// stats at +0x120 by 0x142189aa0. ReturnAreaHash enables flag 0x21.3 (+0x08) and writes u16 BE WorldAreas.HASH16
/// immediately after B28 (AreaState +0xc0 via 0x142149620). GuildHideout sets flag 0x22.7 (bit 15, 0x80; no extra wire
/// bytes, AreaState +0xda via 0x142149670): the hideout is the guild's (0x1421719c0). There the Decorations panel and the
/// editor read the guild's owned list (0x1f4 flags 3, session +0xd630; 0x1408dc0c0, 0x140204fc6) instead of the
/// account's (flags 1, +0xd618), so a personal hideout leaves it clear; 0x21's own-hideout bit marks that one.
/// HardMode sets flag 0x22.6 (bit 14, 0x40; no extra wire bytes): the handler (0x142151044) stores it at world +0xd7
/// (0x142149600), the client's Ruthless switch: the level generator's league rolls read the WorldAreaLeagueChances
/// HardMode row, the party panel shows PartyQuantityBonusPerAdditionalPlayerHardMode, NPCs use their ShopRuthless set.
/// Defaults follow the constructor (0x1421a42b0).
/// B28 is the league category (world +0xd0, <see cref="GameServer.Core.World.LeagueCategory"/>), 60 for none.
/// </summary>
public sealed record AreaInstance(uint InstanceId, ushort AreaHash, uint Seed, byte Level, string Text = "",
    byte B1e = 3, byte B20 = 0, byte B1f = 2, byte B24 = 0x23, byte B1d = 0, byte B28 = 0x3c,
    IReadOnlyDictionary<uint, int>? LeagueStats = null, byte[]? TerrainData = null,
    IReadOnlyList<byte>? AchievementSets = null, bool GuildHideout = false, ushort? ReturnAreaHash = null,
    IReadOnlyDictionary<uint, int>? DisplayStats = null, IReadOnlyList<byte>? Rulesets = null,
    IReadOnlyList<byte>? PreloadGroups = null, bool HardMode = false)
{
    /// <summary>Static object type hashes (<c>+0x68</c> v1) preloaded via <c>GameObjectTypeRegister::Preload</c>.</summary>
    public IReadOnlyList<uint>? PreloadObjectTypes { get; init; }
    /// <summary><c>Mods.HASH16</c> entries (<c>+0xe0</c> v4) preloaded through <c>ArchnemesisMods.dat</c>.</summary>
    public IReadOnlyList<ushort>? PreloadMods { get; init; }
    /// <summary>Active area environment overrides (<c>+0xc8</c> optc8) preserved across re-entry and party join.</summary>
    public IReadOnlyList<(ushort Row, byte Slot, float Seconds)>? EnvironmentOverrides { get; init; }
    /// <summary>Positional stat lists at +0x138 (0x142148840). Empty records retain their index.</summary>
    public IReadOnlyList<IReadOnlyDictionary<uint, int>>? GroupedStats { get; init; }
    /// <summary>B20 of a hideout that is not the player's own. The dispatcher (case 6, 0x1421510e4) copies B20 to session
    /// +0xcf38; the HUD (0x140dba5d0) shows "Leave Hideout" (ClientStrings2 HUDLeaveUnownedHideoutButtonLabel,
    /// return_from_unowned_hideout_button) when the area is a hideout (WorldAreas +0x14e) and that byte is 11. Its click
    /// (0x140deb730) sends chat command 45, /hideout.</summary>
    public const byte UnownedHideoutKind = 11;

    public byte[] Encode()
    {
        bool hasStats = LeagueStats is { Count: > 0 } || DisplayStats is { Count: > 0 } || GroupedStats is { Count: > 0 };
        bool hasReturnArea = ReturnAreaHash is > 0;
        bool hasRulesets = Rulesets is { Count: > 0 };
        bool hasEnvs = EnvironmentOverrides is { Count: > 0 };
        var writer = new LoginWriter()
            .U16(InstanceProtocol.AreaInstanceId).U32(InstanceId).U16(AreaHash).WStr(Text).U32(Seed)
            .U8(B1e).U8(B20).U8(B1f).U8(B24)
            .Bytes([
                (byte)((hasStats ? 0x40 : 0) | (hasReturnArea ? 0x08 : 0)),
                (byte)((hasRulesets ? 1 : 0) | (hasEnvs ? 2 : 0) | (TerrainData is null ? 0 : 4) | (HardMode ? 0x40 : 0) | (GuildHideout ? 0x80 : 0)),
                0,
            ])
            .U8(Level).U8(B1d).U8(B28);
        if (hasReturnArea) writer.U16(ReturnAreaHash!.Value);
        // +0x68 (v1): vec16<u32 BE> static object type hashes passed to GameObjectTypeRegister::Preload (0x1416547b0).
        if (PreloadObjectTypes is { Count: > ushort.MaxValue }) throw new ArgumentOutOfRangeException(nameof(PreloadObjectTypes));
        writer.U16((ushort)(PreloadObjectTypes?.Count ?? 0));
        foreach (uint hash in PreloadObjectTypes ?? []) writer.U32(hash);
        if (PreloadGroups is { Count: > ushort.MaxValue }) throw new ArgumentOutOfRangeException(nameof(PreloadGroups));
        writer.U16((ushort)(PreloadGroups?.Count ?? 0));
        foreach (byte row in PreloadGroups ?? [])
        {
            if (row == byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(PreloadGroups));
            writer.U8((byte)(row + 1));
        }
        // +0x50 becomes instance +0xc418. The shared achievements/league-upgrades TabControl
        // stays hidden when this list is empty, even when the Delve child tab exists.
        if (AchievementSets is { Count: > byte.MaxValue }) throw new ArgumentOutOfRangeException(nameof(AchievementSets));
        writer.U8((byte)(AchievementSets?.Count ?? 0));
        foreach (byte set in AchievementSets ?? []) writer.U8(set);
        // +0xe0 (v4): vec16<u16 BE> Mods.HASH16 values looked up in ArchnemesisMods.dat during area load (0x1416547b0).
        if (PreloadMods is { Count: > ushort.MaxValue }) throw new ArgumentOutOfRangeException(nameof(PreloadMods));
        writer.U16((ushort)(PreloadMods?.Count ?? 0));
        foreach (ushort modHash in PreloadMods ?? []) writer.U16(modHash);
        if (hasRulesets)
        {
            if (Rulesets!.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(Rulesets));
            writer.U8((byte)Rulesets.Count);
            foreach (byte row in Rulesets) writer.U8(row);
        }
        if (hasEnvs)
        {
            if (EnvironmentOverrides!.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(EnvironmentOverrides));
            writer.U8((byte)EnvironmentOverrides.Count);
            Span<byte> secs = stackalloc byte[4];
            foreach (var (row, slot, seconds) in EnvironmentOverrides)
            {
                BinaryPrimitives.WriteSingleBigEndian(secs, seconds);
                writer.U16(row).U8(slot).Bytes(secs);
            }
        }
        if (hasStats)
        {
            void WriteStats(IReadOnlyDictionary<uint, int>? stats)
            {
                InstanceProtocol.CompactUInt(writer, (uint)(stats?.Count ?? 0));
                if (stats is null) return;
                foreach (var (key, value) in stats.OrderBy(p => p.Key))
                {
                    InstanceProtocol.CompactUInt(writer, key);
                    InstanceProtocol.CompactInt(writer, value);
                }
            }
            WriteStats(LeagueStats);
            WriteStats(DisplayStats);
            if (GroupedStats is { Count: > byte.MaxValue }) throw new ArgumentOutOfRangeException(nameof(GroupedStats));
            writer.U8((byte)(GroupedStats?.Count ?? 0));
            foreach (var group in GroupedStats ?? []) WriteStats(group);
        }
        if (TerrainData is { } terrain)
        {
            if (terrain.Length > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(TerrainData));
            writer.U16((ushort)terrain.Length).Bytes(terrain);
        }
        return writer.ToArray();
    }
}

/// <summary>
/// C→S 0x0F + 0x0E (<c>0x14214ee50</c>, writer <c>0x141f97550</c>). Ticket is login 0x14's u32 at +0x38. Digest is
/// 12 bytes: 8-byte little-endian SipHash-2-4 (<c>0x141fe7d90</c>) over the low 32 bits of <c>_time64(NULL)</c> (LE)
/// keyed by the 8-byte constant at <c>0x142fc9c38</c> (3.29.3c, <see cref="InstanceProtocol.OpeningDigestKeyPrefix"/>)
/// concatenated with 0x14/0x27 <c>Data8</c>, followed by that 32-bit Unix timestamp in big-endian. Address is 0x14's
/// u32 at +0x34. U32_128 is always 0, Realm is 0x40 (international) and Flag is global 0x1445998ce.
/// </summary>
public sealed record InstanceOpening(uint Ticket, byte[] Digest, uint Address, uint U32_128, byte Realm, byte Flag);

/// <summary>
/// The 64-byte instance key from a ticket. Login and instance servers run as separate processes, so instead of passing
/// keys between them both derive key = HMAC-SHA512(secret, ticket BE) from a shared secret.
/// </summary>
public sealed class InstanceKeyring(byte[] secret)
{
    public static InstanceKeyring Random() => new(RandomNumberGenerator.GetBytes(64));

    /// <summary>Loads the secret from <paramref name="path"/>, creating it on first use.</summary>
    public static InstanceKeyring LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            try
            {
                using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                f.Write(RandomNumberGenerator.GetBytes(64));
            }
            catch (IOException) when (File.Exists(path)) { } // the other server created it first
        }
        return new(File.ReadAllBytes(path));
    }

    public uint NewTicket() => (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);

    public byte[] Key(uint ticket)
    {
        Span<byte> t = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(t, ticket);
        return HMACSHA512.HashData(secret, t);
    }

    /// <summary>Derives the 8-byte ticket-bound <c>Data8</c> nonce sent in login S→C 0x14 and instance S→C 0x27,
    /// distinct from <see cref="Key"/> via the <c>"D8"</c> domain separator (<c>[ticket BE, 0x44, 0x38]</c>).</summary>
    public byte[] Data8(uint ticket)
    {
        Span<byte> input = stackalloc byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(input, ticket);
        input[4] = 0x44;
        input[5] = 0x38;
        Span<byte> mac = stackalloc byte[64];
        HMACSHA512.HashData(secret, input, mac);
        return mac[..8].ToArray();
    }

    /// <summary>The server's Salsa20 pair for a ticket (mirror of the client's isClient=1 setup).</summary>
    public ConnectionCiphers Ciphers(uint ticket) => new(Key(ticket), isClient: false);
}
