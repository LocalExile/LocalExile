using System.Buffers.Binary;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The owned-microtransaction list the client's store and cosmetics panel are fed from
/// (Agents/docs/protocol/23-microtransactions.md). S→C 0x1f3 is the full list: the client appends every record to its
/// model (<c>hub+0xd600</c>), fires the panel's add/update events and builds the rows itself.
/// </summary>
public static class InstanceMicrotransactions
{
    public const ushort PurchasedId = 0x1f3;
    public const ushort AddedId = 0x1f4;
    public const ushort TargetSnapshotId = 0x006a;
    public const ushort TargetWornSlotUpdateId = 0x006b;
    public const ushort TargetExtraSlotUpdateId = 0x006c;
    public const ushort TargetExtraSlotRemoveId = 0x006d;
    public const ushort TargetDisplayFlagsId = 0x006e;
    public const ushort TargetWeaponClassesId = 0x006f;
    public const ushort WornSlotUpdateId = 0x01ff;
    public const ushort SkillSlotUpdateId = 0x0200;
    public const ushort SkillSlotRemoveId = 0x0201;
    public const ushort ExtraSlotUpdateId = 0x0202;
    public const ushort ExtraSlotRemoveId = 0x0203;
    /// <summary>S→C 0x0204 (reader <c>0x1421b1f10</c>, dispatcher case <c>0x9b</c> at <c>0x1421587be</c>):
    /// incremental MTX record upsert (<c>u8 isStore</c>, <c>u8 isGuild</c>, record, <c>u8 justReceived</c>).</summary>
    public const ushort RecordUpsertId = 0x0204;
    /// <summary>S→C 0x0205 (reader <c>0x1421b2130</c>, dispatcher case <c>0x9c</c> at <c>0x14215889c</c>):
    /// incremental MTX record remove (<c>u8 isStore</c>, <c>u8 isGuild</c>, <c>u32 BE recordId</c>).</summary>
    public const ushort RecordRemoveId = 0x0205;
    public const ushort ReclaimQueryResultId = 0x020c;
    public const ushort RecordStatUpdateId = 0x0210;
    public const ushort RecordStatResetId = 0x0211;

    /// <summary>S→C 0x7b kind 0x47: opens CosmeticsEquipScreen bound to a non-zero cosmetic target (hideout Armour Mannequin).</summary>
    public const byte CosmeticsEquipScreenUi = 0x47;

    /// <summary>
    /// One owned microtransaction, in wire order. <paramref name="MtxTypeHash"/> lands at +0x04 and is the key the
    /// panel's row build resolves in the UI context's catalogue (<c>0x142228b00</c>, a <c>MtxTypes</c> HASH32): a value
    /// that is not in it leaves a null and the row layout faults (live 2026-10-22). <paramref name="Id"/> is the
    /// record's own id at +0x00, the key the model upserts and removes by, so it has to be unique per record.
    /// <paramref name="Qword"/> lands at +0x10 (carried into the row's display item) and
    /// <paramref name="Flags8"/>/<paramref name="Flags9"/> at +0x08/+0x09 (unknown).
    /// </summary>
    public sealed record Record(uint MtxTypeHash, uint Id, string Name = "", string Description = "",
        ulong Qword = 0, byte Flags8 = 0, byte Flags9 = 0)
    {
        /// <summary>The record's tracked-statistic slots (<c>StatisticTrackingMicrotransactionsStatistics.__col1</c>
        /// order): up to 20 little-endian u32 counter values carried in the optional +0x120 record block (variant 1).
        /// A non-null list makes the block present even when every value is zero.</summary>
        public IReadOnlyList<uint>? TrackerStats { get; init; }
    }

    /// <summary>Bit 0 of <see cref="Record.Flags8"/>: the cosmetic record is currently equipped / in use (retail 3.30
    /// capture: S→C 0x0204 toggles <c>Flags8</c> between 1 and 0 on equip/unequip).</summary>
    public const byte RecordFlagInUse = 1;

    /// <summary>The flags byte of a message: bit 0 → +0x70, bit 1 → +0x71, bit 2 → +0x72. A fresh object has 1.</summary>
    public const byte DefaultFlags = 1;

    /// <summary>
    /// One worn cosmetic: the <c>MicrotransactionSlot</c> Id it fills (1–49; 20 = Portal) and the owned record in it.
    /// The client keeps a 50-entry table at session +0xd118, 24 bytes per slot: <paramref name="Id"/> (+0x00, the
    /// record's id), <paramref name="MtxTypeHash"/> (+0x04, the <c>MTXTypeGameSpecific</c> HASH32 its visuals resolve,
    /// 0x140ce16b0 and 0x141575ac0), <paramref name="Qword"/> (+0x08) and <paramref name="Option"/> (+0x10, the last
    /// byte of the 0x1f9 that picked it).
    /// </summary>
    public sealed record Equipped(byte Slot, uint Id, uint MtxTypeHash, ulong Qword = 0, byte Option = 0);

    /// <summary>Slots the client's table holds (dispatcher case 0x92 skips a key from 50 up).</summary>
    public const int SlotCount = 50;

    /// <summary>
    /// A skill slot of the Cosmetics tab (0x1f3's second list, message +0x40 → session +0xd5c8, 40 bytes each, kept
    /// sorted by <paramref name="Key"/>): the panel makes one slot per entry (0x140cde080 → 0x140ce17f0). Wire: raw u32
    /// key, then the target, a variant (0x1424b34d0):
    /// <list type="bullet">
    /// <item><c>tag = 1</c> (<see cref="SkillGemTarget"/>, 0x1424b4510): one socketed skill gem (u8
    /// <paramref name="Inventory"/> → +4, u8 <paramref name="Socket"/> → +8, u8 <paramref name="SlotType"/> → +9, u32 BE
    /// <paramref name="GemHash"/> → +0).</item>
    /// <item><c>tag = 2</c> (<see cref="PassiveJewelTarget"/>, 0x1424b45c0): one passive tree jewel socket (u32 BE
    /// <see cref="PassiveJewelSlot"/> → +0, u32 BE <paramref name="GemHash"/> jewel BaseItemTypes HASH32 → +4).</item>
    /// </list>
    /// Followed by u32 BE the worn record's id, u32 BE its MTXTypeGameSpecific hash (0 = none worn; the slot's art,
    /// 0x140cded10 → 0x140ce06e0) and a raw u64. The panel finds the gem item itself (0x141f93130): the player's
    /// inventory of Inventories.dat row <paramref name="Inventory"/>, the item there whose socket
    /// <paramref name="Socket"/> holds a gem of BaseItemTypes HASH32 <paramref name="GemHash"/>; that item gives
    /// the slot its name, and without it every effect is refused as "type mismatch" (0x1424f2440: 0xb27). An effect
    /// fits (0x1424b2cb0) when its ItemisedVisualEffect row's EffectSlotType is <paramref name="SlotType"/> (a
    /// MicrotransactionSkillGemEffectSlotTypes row, one of the gem's SkillGems MtxSlotTypes) and its BaseItemTypes and
    /// ItemClasses lists hold the gem's (or are empty).
    /// The key is an opaque identity returned by 0x1fa, not a byte-sized list index. The Gateway keeps it only for an
    /// unchanged target lifetime and never rebinds a retired key on that connection (issue #306).
    /// Saved effects remain keyed by gem type and effect slot type independently of this transient wire identity.
    /// </summary>
    public sealed record SkillSlot(uint Key, uint GemHash, byte Inventory, byte Socket, byte SlotType = 0, uint RecordId = 0, uint MtxTypeHash = 0)
    {
        /// <summary>Variant discriminator (<see cref="SkillGemTarget"/> = 1, <see cref="PassiveJewelTarget"/> = 2).</summary>
        public byte TargetTag { get; init; } = SkillGemTarget;

        /// <summary>Passive tree jewel slot index (cell X in <c>PassiveJewels</c> row 23) when
        /// <see cref="TargetTag"/> == <see cref="PassiveJewelTarget"/>.</summary>
        public uint PassiveJewelSlot { get; init; }

        /// <summary>Builds a <c>tag = 2</c> passive jewel skill slot (retail 3.30 capture: 31B S→C 0x0200).</summary>
        public static SkillSlot ForPassiveJewel(uint key, uint passiveJewelSlot, uint jewelHash, uint recordId = 0, uint mtxTypeHash = 0) =>
            new(key, jewelHash, 0, 0, 0, recordId, mtxTypeHash) { TargetTag = PassiveJewelTarget, PassiveJewelSlot = passiveJewelSlot };
    }

    /// <summary>An extra cosmetic slot (0x1f3's third list at +0x58, S→C 0x202/0x203, C→S 0x1fb/0x1fc/0x1fe):
    /// raw u32 LE <paramref name="Key"/> plus the worn entry fields (0x1424b2b90).</summary>
    public sealed record ExtraSlot(uint Key, uint Id, uint MtxTypeHash, ulong Qword = 0, byte Option = 0);

    /// <summary>
    /// S→C 0x1f3 (class 0x1435e72a0, read 0x1421b11a0, dispatcher case 0x92 at 0x142157842): records the client appends
    /// to its owned list, then the worn cosmetics. The handler first resets the whole 50-slot worn table, then fills a
    /// slot per <paramref name="equipped"/> entry (u8 slot, u32 BE id, u32 BE hash, raw u64, u8), so every 0x1f3 carries
    /// all of them: a slot left out is emptied. The skill slots (<see cref="SkillSlot"/>) and extra slots
    /// (<see cref="ExtraSlot"/>) follow, then the display flags byte (bit 0 default, bit 1 from 0x1f7, bit 2 from 0x1f8).
    /// </summary>
    public static byte[] Purchased(IReadOnlyList<Record> records, IReadOnlyList<Equipped>? equipped = null,
        IReadOnlyList<SkillSlot>? skills = null, IReadOnlyList<ExtraSlot>? extras = null, byte flags = DefaultFlags)
    {
        equipped ??= [];
        skills ??= [];
        extras ??= [];
        if (skills.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(skills), skills.Count, "0x1f3 counts skill slots in one byte");
        if (records.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(records), records.Count, "0x1f3 counts records in one byte");
        if (equipped.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(equipped), equipped.Count, "0x1f3 counts worn slots in one byte");
        if (extras.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(extras), extras.Count, "0x1f3 counts extra slots in one byte");
        var w = new LoginWriter().U16(PurchasedId).U8((byte)records.Count);
        foreach (var r in records) WriteRecord(w, r);
        w.U8((byte)equipped.Count);
        foreach (var e in equipped) WriteWornEntry(w.U8(e.Slot), e.Id, e.MtxTypeHash, e.Qword, e.Option);
        w.U8((byte)skills.Count);
        foreach (var s in skills.OrderBy(s => s.Key)) WriteSkillEntry(w, s);
        w.U8((byte)extras.Count);
        foreach (var x in extras.OrderBy(x => x.Key)) WriteWornEntry(w.RawU32(x.Key), x.Id, x.MtxTypeHash, x.Qword, x.Option);
        return w.U8(flags).ToArray();
    }

    static LoginWriter WriteWornEntry(LoginWriter w, uint id, uint mtxTypeHash, ulong qword, byte option) =>
        w.U32(id).U32(mtxTypeHash).RawU64(qword).U8(option);

    static LoginWriter WriteSkillEntry(LoginWriter w, SkillSlot s)
    {
        w.RawU32(s.Key).U8(s.TargetTag);
        if (s.TargetTag == PassiveJewelTarget)
            w.U32(s.PassiveJewelSlot).U32(s.GemHash);
        else
            w.U8(s.Inventory).U8(s.Socket).U8(s.SlotType).U32(s.GemHash);
        return w.U32(s.RecordId).U32(s.MtxTypeHash).RawU64(0);
    }

    /// <summary>S→C 0x1ff (vtable 0x1435e7480, write 0x1421b19c0, read 0x1421b1a30, case 0x96): incremental worn-slot update.</summary>
    public static byte[] WornSlotUpdate(Equipped entry) =>
        WriteWornEntry(new LoginWriter().U16(WornSlotUpdateId).U8(entry.Slot), entry.Id, entry.MtxTypeHash, entry.Qword, entry.Option).ToArray();

    /// <summary>S→C 0x200 (vtable 0x1435e6de0, write 0x1421b1b20, read 0x1421b1b90, case 0x97): incremental skill-slot upsert.</summary>
    public static byte[] SkillSlotUpdate(SkillSlot slot) =>
        WriteSkillEntry(new LoginWriter().U16(SkillSlotUpdateId), slot).ToArray();

    /// <summary>S→C 0x201 (vtable 0x1435cb210, write 0x141fa2bb0, read 0x141fa2c10, case 0x98): remove a skill slot by raw u32 LE key.</summary>
    public static byte[] SkillSlotRemove(uint key) =>
        new LoginWriter().U16(SkillSlotRemoveId).RawU32(key).ToArray();

    /// <summary>S→C 0x202 (vtable 0x1435e6c08, write 0x1421b1ca0, read 0x1421b1d10, case 0x99): incremental extra-slot upsert.</summary>
    public static byte[] ExtraSlotUpdate(ExtraSlot entry) =>
        WriteWornEntry(new LoginWriter().U16(ExtraSlotUpdateId).RawU32(entry.Key), entry.Id, entry.MtxTypeHash, entry.Qword, entry.Option).ToArray();

    /// <summary>S→C 0x203 (vtable 0x1435cb210, write 0x141fa2bb0, read 0x141fa2c10, case 0x9a): remove an extra slot by raw u32 LE key.</summary>
    public static byte[] ExtraSlotRemove(uint key) =>
        new LoginWriter().U16(ExtraSlotRemoveId).RawU32(key).ToArray();

    /// <summary>S→C 0x20c (vtable 0x1435e7a20, write 0x1421b21f0, read 0x1421b25e0, case 0x9d): empty in-use reclaim query response.</summary>
    public static byte[] ReclaimQueryEmpty() =>
        new LoginWriter().U16(ReclaimQueryResultId).U16(0).U16(0).U16(0).ToArray();

    /// <summary>S→C 0x210 (vtable 0x1435e6d08, write 0x1421b2940, read 0x1421b29c0, case 0x9e): update one record's stat counter value.</summary>
    public static byte[] RecordStatUpdate(uint mtxTypeHash, ulong value) =>
        new LoginWriter().U16(RecordStatUpdateId).U32(mtxTypeHash).RawU64(value).ToArray();

    /// <summary>S→C 0x211 (vtable 0x1431767e8, write 0x140911210, read 0x140911270, case 0x9f): clear one record's stat counter.</summary>
    public static byte[] RecordStatReset(uint mtxTypeHash) =>
        new LoginWriter().U16(RecordStatResetId).U32(mtxTypeHash).ToArray();

    /// <summary>S→C 0x006a (vtable 0x1435e73e0, write 0x1421a6430, read 0x1421a64f0, case 0x15): full cosmetic target
    /// (mannequin) snapshot synced into session +0xd678. Wire: u32 BE targetId, vec8 records, vec8 worn slots, vec8 extra
    /// slots, u8 display flags (bits 0..2).</summary>
    public static byte[] TargetSnapshot(uint targetId, IReadOnlyList<Record>? records = null,
        IReadOnlyList<Equipped>? equipped = null, IReadOnlyList<ExtraSlot>? extras = null, byte flags = DefaultFlags)
    {
        records ??= [];
        equipped ??= [];
        extras ??= [];
        if (records.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(records), records.Count, "0x006a counts records in one byte");
        if (equipped.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(equipped), equipped.Count, "0x006a counts worn slots in one byte");
        if (extras.Count > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(extras), extras.Count, "0x006a counts extra slots in one byte");
        var w = new LoginWriter().U16(TargetSnapshotId).U32(targetId).U8((byte)records.Count);
        foreach (var r in records) WriteRecord(w, r);
        w.U8((byte)equipped.Count);
        foreach (var e in equipped) WriteWornEntry(w.U8(e.Slot), e.Id, e.MtxTypeHash, e.Qword, e.Option);
        w.U8((byte)extras.Count);
        foreach (var x in extras.OrderBy(x => x.Key)) WriteWornEntry(w.RawU32(x.Key), x.Id, x.MtxTypeHash, x.Qword, x.Option);
        return w.U8(flags).ToArray();
    }

    /// <summary>S→C 0x006b (vtable 0x1435e74e0, write 0x1421a66a0, read 0x1421a6730, case 0x16): update one worn slot on a cosmetic target.</summary>
    public static byte[] TargetWornSlotUpdate(uint targetId, Equipped entry) =>
        WriteWornEntry(new LoginWriter().U16(TargetWornSlotUpdateId).U32(targetId).U8(entry.Slot),
            entry.Id, entry.MtxTypeHash, entry.Qword, entry.Option).ToArray();

    /// <summary>S→C 0x006c (vtable 0x1435e6808, write 0x1421a6850, read 0x1421a68e0, case 0x17): upsert one extra slot on a cosmetic target.</summary>
    public static byte[] TargetExtraSlotUpdate(uint targetId, ExtraSlot entry) =>
        WriteWornEntry(new LoginWriter().U16(TargetExtraSlotUpdateId).U32(targetId).RawU32(entry.Key),
            entry.Id, entry.MtxTypeHash, entry.Qword, entry.Option).ToArray();

    /// <summary>S→C 0x006d (vtable 0x1435cae30, write 0x141f9a710, read 0x141f9a790, case 0x18): remove one extra slot from a cosmetic target.</summary>
    public static byte[] TargetExtraSlotRemove(uint targetId, uint key) =>
        new LoginWriter().U16(TargetExtraSlotRemoveId).U32(targetId).RawU32(key).ToArray();

    /// <summary>S→C 0x006e (vtable 0x1435e69e8, write 0x1421a6a10, read 0x1421a6ab0, case 0x19): sync cosmetic target display flags (bits 0..2).</summary>
    public static byte[] TargetDisplayFlags(uint targetId, byte flags) =>
        new LoginWriter().U16(TargetDisplayFlagsId).U32(targetId).U8(flags).ToArray();

    /// <summary>S→C 0x006f (vtable 0x1435e70c0, write 0x1421a6bd0, read 0x1421a6c70, case 0x1a): sync cosmetic target Main/Offhand WeaponClass (u32 BE targetId, raw u32 LE main, raw u32 LE off).</summary>
    public static byte[] TargetWeaponClasses(uint targetId, uint mainWeaponClass, uint offWeaponClass) =>
        new LoginWriter().U16(TargetWeaponClassesId).U32(targetId).RawU32(mainWeaponClass).RawU32(offWeaponClass).ToArray();

    static void WriteRecord(LoginWriter w, Record r)
    {
        w.U8(r.Flags8)
            .U32(r.MtxTypeHash)
            .U32(r.Id)
            .RawU64(r.Qword)
            .WStr(r.Name)
            .WStr(r.Description)
            .U8(r.Flags9)
            .U8(0);  // no list at +0x58 (+0x118 = 0)
        if (r.TrackerStats is { Count: > 0 } stats)
        {
            // Optional +0x120 block: variant 1 is a 32-bit bitmask followed by (highest set bit + 1) raw LE u32
            // values; the client reads the mask and values with memcpy into the record's tracker state (0x141fae090).
            w.U8(1).U8(1);
            int count = Math.Min(stats.Count, 20);
            uint mask = 0;
            int highest = -1;
            for (int i = 0; i < count; i++)
                if (stats[i] != 0)
                {
                    mask |= 1u << i;
                    highest = i;
                }
            w.RawU32(mask);
            for (int i = 0; i <= highest; i++) w.RawU32(stats[i]);
        }
        else
        {
            w.U8(0); // no variant at +0x120 (+0x188 = 0)
        }
    }

    /// <summary>
    /// The 0x1f4 flags byte: which of the hub's three lists the message replaces. Dispatcher case 0x93
    /// (<c>0x14215836c</c>) tests bit 0 first, then bit 1, so one message fills one list, and each list has its own
    /// "loaded" flag the panels wait on (session offsets; the dispatcher's r13 is the session + 8):
    /// <see cref="Records"/> (0) → list +0xd600, loaded +0xcd3c: the Microtransactions panel's records;
    /// <see cref="StoreOwned"/> (1) → list +0xd618, loaded +0xcd40: the store's owned list, which is what puts
    /// <c>ALREADY OWNED</c> on a shop tile; <see cref="StoreSecond"/> (3) → list +0xd630, loaded +0xcd3e: the guild's
    /// list, which the client asks for only when the character is in a guild.
    /// </summary>
    public const byte Records = 0;
    public const byte StoreOwned = 1;
    public const byte StoreSecond = 3;

    /// <summary>
    /// C→S 0x1f2 (3 bytes, class vtable 0x1435caa38, write 0x141fa2740): the client asks for the lists it has not got
    /// yet, one bit each, and shows "Loading…" until the answer sets that list's loaded flag. The Microtransactions panel
    /// asks for <see cref="Lists.Records"/> when it opens (0x142173e20), the store for its owned lists (0x142173e80),
    /// the hideout picker for <see cref="Lists.Hideouts"/> (0x140bbaec0). A bit is asked once per session: the client
    /// sets its "requested" flag (+0xcd3d/+0xcd41/+0xcd45/+0xcd3f/+0xcd43) and never asks again.
    /// </summary>
    public const ushort RequestId = 0x1f2;
    public const int RequestLength = 3;

    /// <summary>The 0x1f2 bits: which list each one asks for, and the message that answers it.</summary>
    [Flags]
    public enum Lists : byte
    {
        /// <summary>0x1f4 with <see cref="InstanceMicrotransactions.Records"/>.</summary>
        Records = 1,
        /// <summary>0x1f4 with <see cref="InstanceMicrotransactions.StoreOwned"/>.</summary>
        StoreOwned = 2,
        /// <summary>0x1f5 without the guild bit.</summary>
        Hideouts = 4,
        /// <summary>0x1f4 with <see cref="InstanceMicrotransactions.StoreSecond"/>.</summary>
        GuildStore = 8,
        /// <summary>0x1f5 with the guild bit.</summary>
        GuildHideouts = 0x10,
    }

    public static Lists ReadRequest(ReadOnlySpan<byte> m) => (Lists)(m[2] & 0x1f);

    /// <summary>
    /// S→C 0x1f5 (class 0x1435e7620, read 0x1421b1850, dispatcher case 0x94 at 0x142158576): the unlocked hideouts. u8
    /// flags (bit 0: the guild's list, +0xd648 and loaded flag +0xcd42, else the character's, +0xd660 and +0xcd44; bit 1
    /// is read but not modelled), a compact count, then one byte per hideout: a <c>Hideouts.dat</c> row index. It
    /// replaces the list and sets its loaded flag, which is what takes the hideout picker off "Loading…".
    /// </summary>
    public const ushort HideoutsId = 0x1f5;

    /// <summary>S→C 0x1f6: fixed 128-bit campaign hideout unlock mask, raw bytes (row 0 is byte 0 bit 0).
    /// The picker reads this separately from the purchased-hideout list. Sending even an empty mask initializes
    /// the session bitset before FUN_1421741b0 indexes it.</summary>
    public static byte[] HideoutUnlocks(IEnumerable<int> rows)
    {
        var bits = new byte[16];
        foreach (int row in rows)
        {
            if (row is < 0 or >= 128) throw new ArgumentOutOfRangeException(nameof(rows), row, "Hideout unlock mask has 128 bits");
            bits[row / 8] |= (byte)(1 << (row % 8));
        }
        return new LoginWriter().U16(0x1f6).Bytes(bits).ToArray();
    }

    public static byte[] Hideouts(IReadOnlyList<byte> rows, bool guild = false)
    {
        var w = new LoginWriter().U16(HideoutsId).U8(guild ? (byte)1 : (byte)0);
        InstanceProtocol.CompactUInt(w, (uint)rows.Count);
        foreach (byte row in rows) w.U8(row);
        return w.ToArray();
    }

    /// <summary>
    /// S→C 0x1f4 (class 0x1435e7460, read 0x1421b1570, dispatcher case 0x93): the record list again, but this one
    /// <b>replaces</b> the list <paramref name="flags"/> selects and then fires that list's event — for
    /// <see cref="Records"/> the panel's reset, which is what makes it rebuild its rows (live 2026-10-22 it is the
    /// message that takes the panel off its "Loading…" placeholder and shows the records as tiles); for
    /// <see cref="StoreOwned"/> the store's "the owned list changed" event, after which its open window marks the tiles
    /// (23-microtransactions.md §1). Its count is a <c>u32</c>.
    /// </summary>
    public static byte[] Added(IReadOnlyList<Record> records, byte flags = Records)
    {
        var w = new LoginWriter().U16(AddedId).U32((uint)records.Count);
        foreach (var r in records) WriteRecord(w, r);
        return w.U8(flags).ToArray();
    }

    /// <summary>Encodes S→C 0x0204: incremental MTX record upsert (used by local shop purchases and mystery/salvage box opens).</summary>
    public static byte[] RecordUpsert(Record record, bool isStore = false, bool isGuild = false, bool justReceived = true)
    {
        var w = new LoginWriter().U16(RecordUpsertId).U8((byte)(isStore ? 1 : 0)).U8((byte)(isGuild ? 1 : 0));
        WriteRecord(w, record);
        return w.U8((byte)(justReceived ? 1 : 0)).ToArray();
    }

    /// <summary>Encodes S→C 0x0205: incremental MTX record remove (consumed mystery/salvage box or salvaged records).</summary>
    public static byte[] RecordRemove(uint recordId, bool isStore = false, bool isGuild = false) =>
        new LoginWriter().U16(RecordRemoveId).U8((byte)(isStore ? 1 : 0)).U8((byte)(isGuild ? 1 : 0)).U32(recordId).ToArray();

    /// <summary>
    /// C→S 0x1f9 (class vtable 0x1435cb0c8, write 0x141fa28c0), the Cosmetics tab's pick: the slot flyout sends it when
    /// an entry is clicked (0x140cdce00) and with record 0 when a slot is emptied (0x140cdfb00). 8 bytes, no length
    /// prefix: the u16 id, u8 the <c>MicrotransactionSlot</c> Id (20 = "Portal"), u32 BE the picked record's
    /// <see cref="Record.Id"/> and a u8 option (0 in every pick seen). The client changes nothing itself: the slot is
    /// worn once a 0x1f3 says so. Live 2026-10-22, a click on Arctic Portal Effect: <c>01F9 14 0000000B 00</c>.
    /// Opening a slot's flyout sends nothing; it lists the records 0x1f4 gave.
    /// </summary>
    public const ushort SlotId = 0x1f9;
    public const int SlotLength = 8;

    /// <summary>The <c>MicrotransactionSlot</c> row of the portal effect slot (Id 20, ShopTag 85, Name "Portal").</summary>
    public const byte PortalSlot = 20;

    /// <summary>Parses an 0x1f9: the slot, the picked record's id (0: empty the slot) and the option byte.</summary>
    public static (byte Slot, uint RecordId, byte Option) ReadSlot(ReadOnlySpan<byte> m)
    {
        if (m.Length < SlotLength) throw new InvalidDataException($"0x1f9 is {m.Length} bytes, not {SlotLength}");
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(m);
        if (id != SlotId) throw new InvalidDataException($"not an 0x1f9: {m[0]:x2}{m[1]:x2}");
        return (m[2], BinaryPrimitives.ReadUInt32BigEndian(m[3..]), m[7]);
    }

    /// <summary>
    /// C→S 0x1fa, the Cosmetics tab's pick in a skill slot (<see cref="SkillSlot"/>): 10 bytes, no length prefix: the u16
    /// id, the slot's raw u32 <see cref="SkillSlot.Key"/> as 0x1f3 sent it and u32 BE the picked record's
    /// <see cref="Record.Id"/> (0: empty the slot). Like 0x1f9 it changes nothing on the client until a 0x1f3 says so.
    /// Live 2026-10-23, picks in the slot keyed 51: <c>01FA 33000000 00000172</c>, and <c>01FA 33000000 00000000</c> to
    /// empty it. Unknown to the Gateway before, the read loop stopped at it and the pick was lost.
    /// </summary>
    public const ushort SkillPickId = 0x1fa;
    public const int SkillPickLength = 10;

    /// <summary>Parses an 0x1fa: the skill slot's key and the picked record's id (0: empty the slot).</summary>
    public static (uint Key, uint RecordId) ReadSkillPick(ReadOnlySpan<byte> m)
    {
        if (m.Length < SkillPickLength) throw new InvalidDataException($"0x1fa is {m.Length} bytes, not {SkillPickLength}");
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(m);
        if (id != SkillPickId) throw new InvalidDataException($"not an 0x1fa: {m[0]:x2}{m[1]:x2}");
        return (BinaryPrimitives.ReadUInt32LittleEndian(m[2..]), BinaryPrimitives.ReadUInt32BigEndian(m[6..]));
    }

    /// <summary>C→S 0x1f7 / 0x1f8 (3 bytes, write 0x140e27920, senders 0x140ce04f0 / 0x140ce0580): cosmetic display flag toggles.</summary>
    public const ushort DisplayFlag1Id = 0x1f7, DisplayFlag2Id = 0x1f8;
    public const int DisplayFlagLength = 3;

    public static bool ReadDisplayFlag(ReadOnlySpan<byte> m)
    {
        if (m.Length < DisplayFlagLength) throw new InvalidDataException($"0x1f7/0x1f8 is {m.Length} bytes, not {DisplayFlagLength}");
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(m);
        if (id != DisplayFlag1Id && id != DisplayFlag2Id) throw new InvalidDataException($"not a 0x1f7/0x1f8: {m[0]:x2}{m[1]:x2}");
        return m[2] != 0;
    }

    /// <summary>C→S 0x1fb (7 bytes, write 0x141f96e50, sender 0x140cdf650): equip an extra cosmetic slot (u32 BE record id, u8 option).</summary>
    public const ushort ExtraEquipId = 0x1fb;
    public const int ExtraEquipLength = 7;

    public static (uint RecordId, byte Option) ReadExtraEquip(ReadOnlySpan<byte> m)
    {
        if (m.Length < ExtraEquipLength || BinaryPrimitives.ReadUInt16BigEndian(m) != ExtraEquipId)
            throw new InvalidDataException("invalid 0x1fb extra equip packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6]);
    }

    /// <summary>C→S 0x1fc (6 bytes, write 0x141fa2bb0, sender 0x140cdfbe0): unequip an extra cosmetic slot (raw u32 LE key).</summary>
    public const ushort ExtraUnequipId = 0x1fc;
    public const int ExtraUnequipLength = 6;

    public static uint ReadExtraUnequip(ReadOnlySpan<byte> m)
    {
        if (m.Length < ExtraUnequipLength || BinaryPrimitives.ReadUInt16BigEndian(m) != ExtraUnequipId)
            throw new InvalidDataException("invalid 0x1fc extra unequip packet");
        return BinaryPrimitives.ReadUInt32LittleEndian(m[2..]);
    }

    /// <summary>C→S 0x1fd (4 bytes, write 0x141fa2cb0, sender 0x140cdfe00): set a worn cosmetic slot's visual tier (u8 slot, u8 tier).</summary>
    public const ushort SlotTierId = 0x1fd;
    public const int SlotTierLength = 4;

    public static (byte Slot, byte Tier) ReadSlotTier(ReadOnlySpan<byte> m)
    {
        if (m.Length < SlotTierLength || BinaryPrimitives.ReadUInt16BigEndian(m) != SlotTierId)
            throw new InvalidDataException("invalid 0x1fd slot tier packet");
        return (m[2], m[3]);
    }

    /// <summary>C→S 0x1fe (7 bytes, write 0x141fa2de0, sender 0x140cdfe60): set an extra cosmetic slot's visual tier (raw u32 LE key, u8 tier).</summary>
    public const ushort ExtraTierId = 0x1fe;
    public const int ExtraTierLength = 7;

    public static (uint Key, byte Tier) ReadExtraTier(ReadOnlySpan<byte> m)
    {
        if (m.Length < ExtraTierLength || BinaryPrimitives.ReadUInt16BigEndian(m) != ExtraTierId)
            throw new InvalidDataException("invalid 0x1fe extra tier packet");
        return (BinaryPrimitives.ReadUInt32LittleEndian(m[2..]), m[6]);
    }

    /// <summary>C→S 0x20b (6 bytes, write 0x140911210, sender 0x140c11790): query where an owned MTX record is in use.</summary>
    public const ushort ReclaimQueryId = 0x20b;
    public const int ReclaimQueryLength = 6;

    /// <summary>C→S 0x20d (7 bytes, write 0x141fa3350, senders 0x14091cff0/0x14091ce70/0x140933ce0): reset tracker statistics
    /// for one owned MTX record for a <c>StatisticTrackingMicrotransactionCounterType</c> row (0 = Global, 1 = CurrentLeagueCategoryOnly, 0xff = All).</summary>
    public const ushort ResetTrackerStatsId = 0x20d;
    public const int ResetTrackerStatsLength = 7;

    public static (uint RecordId, byte CounterTypeRow) ReadResetTrackerStats(ReadOnlySpan<byte> m)
    {
        if (m.Length < ResetTrackerStatsLength || BinaryPrimitives.ReadUInt16BigEndian(m) != ResetTrackerStatsId)
            throw new InvalidDataException("invalid 0x020d reset tracker stats packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6]);
    }

    /// <summary>C→S 0x20e (2 bytes, sender 0x140933e00) and C→S 0x20f (6 bytes, sender 0x140933d70): global / per-record MTX stat counter reset.</summary>
    public const ushort ResetAllStatsId = 0x20e, ResetRecordStatsId = 0x20f;
    public const int ResetAllStatsLength = 2, ResetRecordStatsLength = 6;

    public static uint ReadRecordIdU32(ReadOnlySpan<byte> m, ushort expectedId)
    {
        if (m.Length < 6 || BinaryPrimitives.ReadUInt16BigEndian(m) != expectedId)
            throw new InvalidDataException($"invalid 0x{expectedId:x4} packet");
        return BinaryPrimitives.ReadUInt32BigEndian(m[2..]);
    }

    /// <summary>C→S 0x005f (12 bytes, write 0x141f9a550, senders 0x140cdbc40/0x140cdc5f0): equip or clear a mannequin worn slot.</summary>
    public const ushort TargetSlotId = 0x005f;
    public const int TargetSlotLength = 12;

    public static (uint TargetId, byte Slot, uint RecordId, byte Option) ReadTargetSlot(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetSlotLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetSlotId)
            throw new InvalidDataException("invalid 0x005f target slot packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6], BinaryPrimitives.ReadUInt32BigEndian(m[7..]), m[11]);
    }

    /// <summary>C→S 0x0060 (11 bytes, write 0x141f99d70, sender 0x140cdc580): equip an extra cosmetic slot on a mannequin.</summary>
    public const ushort TargetExtraEquipId = 0x0060;
    public const int TargetExtraEquipLength = 11;

    public static (uint TargetId, uint RecordId, byte Option) ReadTargetExtraEquip(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetExtraEquipLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetExtraEquipId)
            throw new InvalidDataException("invalid 0x0060 target extra equip packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), BinaryPrimitives.ReadUInt32BigEndian(m[6..]), m[10]);
    }

    /// <summary>C→S 0x0061 (10 bytes, write 0x141f9a710, sender 0x140cdc670): remove an extra cosmetic slot on a mannequin.</summary>
    public const ushort TargetExtraUnequipId = 0x0061;
    public const int TargetExtraUnequipLength = 10;

    public static (uint TargetId, uint Key) ReadTargetExtraUnequip(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetExtraUnequipLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetExtraUnequipId)
            throw new InvalidDataException("invalid 0x0061 target extra unequip packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), BinaryPrimitives.ReadUInt32LittleEndian(m[6..]));
    }

    /// <summary>C→S 0x0062 (8 bytes, write 0x141f993f0, sender 0x140cdbcc0): set a mannequin worn slot's visual tier.</summary>
    public const ushort TargetSlotTierId = 0x0062;
    public const int TargetSlotTierLength = 8;

    public static (uint TargetId, byte Slot, byte Tier) ReadTargetSlotTier(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetSlotTierLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetSlotTierId)
            throw new InvalidDataException("invalid 0x0062 target slot tier packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6], m[7]);
    }

    /// <summary>C→S 0x0063 (11 bytes, write 0x141f9a960, sender 0x140cdbd30): set a mannequin extra slot's visual tier.</summary>
    public const ushort TargetExtraTierId = 0x0063;
    public const int TargetExtraTierLength = 11;

    public static (uint TargetId, uint Key, byte Tier) ReadTargetExtraTier(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetExtraTierLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetExtraTierId)
            throw new InvalidDataException("invalid 0x0063 target extra tier packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), BinaryPrimitives.ReadUInt32LittleEndian(m[6..]), m[10]);
    }

    /// <summary>C→S 0x0064 (11 bytes, write 0x141f9a960, sender 0x140cdc950): set mannequin main (hand=0) or offhand (hand=1) WeaponClass.</summary>
    public const ushort TargetWeaponClassId = 0x0064;
    public const int TargetWeaponClassLength = 11;

    public static (uint TargetId, uint WeaponClass, byte Hand) ReadTargetWeaponClass(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetWeaponClassLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetWeaponClassId)
            throw new InvalidDataException("invalid 0x0064 target weapon class packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), BinaryPrimitives.ReadUInt32LittleEndian(m[6..]), m[10]);
    }

    /// <summary>C→S 0x0065 (7 bytes, write 0x141f96e50, sender 0x140cdc430): toggle a mannequin cosmetic display flag.</summary>
    public const ushort TargetDisplayFlagId = 0x0065;
    public const int TargetDisplayFlagLength = 7;

    public static (uint TargetId, bool Flag) ReadTargetDisplayFlag(ReadOnlySpan<byte> m)
    {
        if (m.Length < TargetDisplayFlagLength || BinaryPrimitives.ReadUInt16BigEndian(m) != TargetDisplayFlagId)
            throw new InvalidDataException("invalid 0x0065 target display flag packet");
        return (BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6] != 0);
    }

    /// <summary>C→S 0x0066 (6 bytes, write 0x140911210, sender 0x140cdc8e0): swap mannequin cosmetics with the character.</summary>
    public const ushort TargetSwapId = 0x0066;
    public const int TargetSwapLength = 6;

    public static uint ReadTargetSwap(ReadOnlySpan<byte> m) => ReadRecordIdU32(m, TargetSwapId);

    /// <summary>The skill slots' target variant indices (0x1424b34d0's table 0x1436456c0: 0 empty, 1 a skill gem
    /// 0x1424b4510, 2 a passive jewel socket 0x1424b45c0).</summary>
    public const byte SkillGemTarget = 1, PassiveJewelTarget = 2;

    /// <summary>An 0x1f3 as read back: the records, the worn slots, the skill slots, the extra slots and the flags byte.</summary>
    public sealed record PurchasedList(IReadOnlyList<Record> Records, IReadOnlyList<Equipped> Equipped,
        IReadOnlyList<SkillSlot> Skills, byte Flags, IReadOnlyList<ExtraSlot>? Extras = null);

    /// <summary>
    /// Parses an 0x1f3 (with its u16 id) the way the client's reader does.
    /// </summary>
    public static PurchasedList ReadPurchased(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m);
        if (r.U16() != PurchasedId) throw new InvalidDataException($"not an 0x1f3: {m[0]:x2}{m[1]:x2}");
        int count = r.U8();
        var records = new List<Record>(count);
        for (int i = 0; i < count; i++)
        {
            byte flags8 = r.U8();
            uint typeHash = r.U32();
            uint id = r.U32();
            ulong qword = r.RawU64();
            string name = r.WStr();
            string description = r.WStr();
            byte flags9 = r.U8();
            if (r.U8() != 0) throw new InvalidDataException($"record {i} carries a variation list; 23-microtransactions.md §1");
            uint[]? trackerStats = null;
            if (r.U8() != 0)
            {
                byte tag = r.U8();
                if (tag != 1) throw new InvalidDataException($"record {i} carries an unsupported +0x120 variant {tag}");
                uint mask = r.RawU32();
                int highest = -1;
                for (int bit = 31; bit >= 0; bit--)
                    if ((mask & (1u << bit)) != 0) { highest = bit; break; }
                if (highest >= 20) throw new InvalidDataException($"record {i} tracker stats have {highest + 1} slots, at most 20 are supported");
                trackerStats = new uint[20];
                for (int slot = 0; slot <= highest; slot++) trackerStats[slot] = r.RawU32();
            }
            if (r.Short) break;
            records.Add(new Record(typeHash, id, name, description, qword, flags8, flags9) { TrackerStats = trackerStats });
        }
        int worn = r.U8();
        var equipped = new List<Equipped>(worn);
        for (int i = 0; i < worn && !r.Short; i++)
            equipped.Add(new Equipped(r.U8(), r.U32(), r.U32(), r.RawU64(), r.U8()));
        int skillCount = r.U8();
        var skills = new List<SkillSlot>(skillCount);
        for (int i = 0; i < skillCount && !r.Short; i++)
        {
            uint key = r.RawU32();
            byte tag = r.U8();
            if (tag == PassiveJewelTarget)
            {
                uint jewelSlot = r.U32(), jewelHash = r.U32();
                skills.Add(SkillSlot.ForPassiveJewel(key, jewelSlot, jewelHash, r.U32(), r.U32()));
            }
            else if (tag == SkillGemTarget)
            {
                byte inventory = r.U8(), socket = r.U8(), slotType = r.U8();
                skills.Add(new SkillSlot(key, r.U32(), inventory, socket, slotType, r.U32(), r.U32()));
            }
            else throw new InvalidDataException($"skill slot {i}: unsupported target tag {tag}");
            r.RawU64();
        }
        int extraCount = r.U8();
        var extras = new List<ExtraSlot>(extraCount);
        for (int i = 0; i < extraCount && !r.Short; i++)
            extras.Add(new ExtraSlot(r.RawU32(), r.U32(), r.U32(), r.RawU64(), r.U8()));
        byte flags = r.U8();
        if (r.Short) throw new InvalidDataException("0x1f3 is incomplete");
        return new PurchasedList(records, equipped, skills, flags, extras);
    }
}
