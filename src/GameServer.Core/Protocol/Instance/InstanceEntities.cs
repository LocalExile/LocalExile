using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Entity messages on the instance connection (Agents/docs/re/010, "Entering the area"). Message fields are big-endian like
/// every other message. The component blob inside 0x2bb is read with plain memcpy (0x140e27590 and friends), so its
/// multi-byte fields are <b>little-endian</b>.
/// </summary>
public static class InstanceEntities
{
    public const ushort LocalPlayerId = 0x22, CreateObjectId = 0x2bb, AddInventoryId = 0xc0, PassiveSlotsId = 0x3d;

    /// <summary>
    /// The u32 an object type is known by: MurmurHash2 (seed 0) over the metadata path with each UTF-16 unit narrowed to
    /// a byte (0x14247b370 → 0x140df6e10). The client's Game::GameObjectTypeRegister is built from its own dat tables
    /// (0x141ec8170; Characters.dat rows among them), so nothing has to be registered over the network.
    /// </summary>
    public static uint ObjectTypeHash(string path)
    {
        Span<byte> b = path.Length <= 256 ? stackalloc byte[path.Length] : new byte[path.Length];
        for (int i = 0; i < path.Length; i++) b[i] = (byte)path[i];
        return Murmur2(b);
    }

    /// <summary>MurmurHash2 (32-bit, seed 0) over bytes (0x140df6e10).</summary>
    public static uint Murmur2(ReadOnlySpan<byte> b)
    {
        const uint m = 0x5bd1e995;
        uint h = (uint)b.Length;
        int p = 0;
        for (; b.Length - p >= 4; p += 4)
        {
            uint k = BinaryPrimitives.ReadUInt32LittleEndian(b[p..]) * m;
            k ^= k >> 24;
            h = h * m ^ k * m;
        }
        switch (b.Length - p)
        {
            case 3: h ^= (uint)b[p + 2] << 16; goto case 2;
            case 2: h ^= (uint)b[p + 1] << 8; goto case 1;
            case 1: h = (h ^ b[p]) * m; break;
        }
        h = (h ^ h >> 13) * m;
        return h ^ h >> 15;
    }

    /// <summary>Bit 0 of 0x33/0x3d flags: character has an unused one-off free full passive tree reset (0x14215404c / 0x142154374).</summary>
    public const byte PassiveFreeResetFlag = 0x01;

    /// <summary>
    /// S→C 0x3d (dispatcher case 0x11, class 0x1435e6708, write 0x1421a54b0): the three **Atlas** passive tree presets.
    /// u16 +0x28, u16 +0x2a, flags (bit0 +0x2c free reset, bit1 +0x2d = no list, bits 2/3/4 → create or update preset 0/1/2 via
    /// 0x14215c540), then unless bit1 a vec16 of raw (little-endian) u16 node ids. Each flagged preset gets the list and
    /// the two u16 (0x141ef3040): +0x28 → +0x468, +0x2a → +0x46c, its points (0x141ef3860: "atlas passive skills
    /// allocated but only allowed"). The presets at instance+0xc2f8 (active index +0xc2f0) are read when the area UI is
    /// built (0x14078a490), so all three are created, empty.
    /// </summary>
    public static byte[] PassiveSlots(ushort u28 = 0, ushort u2a = 0, byte presetMask = 0x1c,
        IReadOnlyList<ushort>? nodes = null)
    {
        var w = new LoginWriter().U16(PassiveSlotsId).U16(u28).U16(u2a).U8(presetMask).U16((ushort)(nodes?.Count ?? 0));
        foreach (ushort node in nodes ?? []) w.U8((byte)node).U8((byte)(node >> 8));   // raw little-endian u16
        return w.ToArray();
    }

    /// <summary>S→C 0x3c (vtable 0x1435e72b0, write 0x1421a52c0, read 0x1421a53e0; dispatcher case 0x10):
    /// the three Atlas passive tree preset names as narrow UTF-8 strings (u16 BE byte length + bytes, converted to UTF-16 at 0x1421542ec).</summary>
    public const ushort AtlasTreeNamesId = 0x3c, AtlasTreeRenameId = 0x2a7;

    public static byte[] AtlasTreeNames(string name0, string name1, string name2) =>
        new LoginWriter().U16(AtlasTreeNamesId).Str(name0).Str(name1).Str(name2).ToArray();

    /// <summary>C→S 0x2a7 (2 + u8 + WStr, writer 0x141fa5e60): rename one Atlas passive tree preset (0..2).</summary>
    public static int? AtlasTreeRenameLength(ReadOnlySpan<byte> m) =>
        m.Length >= 3 && LoginReader.TryMeasureWStr(m[3..], out int textLength) == WireMeasure.Ok ? 3 + textLength : null;

    /// <summary>C→S 0x2a7 (2 + u8 + WStr, writer 0x141fa5e60): rename one Atlas passive tree preset (0..2).</summary>
    public static (byte Preset, string Name) ReadAtlasTreeRename(ReadOnlySpan<byte> m)
    {
        if (m.Length < 3 || LoginReader.TryMeasureWStr(m[3..], out _) != WireMeasure.Ok)
            return (byte.MaxValue, "");
        var r = new LoginReader(m[3..]);
        return (m[2], r.WStr());
    }

    /// <summary>C→S 0x129 (2 bytes, AtlasWindow::Show 0x1407b2ea0) and S→C 0x91 (read 0x1421a77b0, dispatcher case 0x23):
    /// CompactUInt count followed by count × (WStr, 8 raw bytes). Empty list is [0x00, 0x91, 0x00].</summary>
    public const ushort AtlasWindowRequestId = 0x129, AtlasWindowReplyId = 0x91;

    public static byte[] AtlasWindowReply() => [0x00, 0x91, 0x00];

    /// <summary>One map-device tracker row: a name and four little-endian u16 counters (the four ledger columns in
    /// order; old kill-rarity devices sum Normal/Magic/Rare/Unique kills, newer leaderboard devices map the same four
    /// columns to their <c>LeaderboardMapDeviceLabel</c> rows).</summary>
    public sealed record MapDeviceStatEntry(string Name, ushort Normal, ushort Magic, ushort Rare, ushort Unique);

    /// <summary>S→C 0x91 with map-device tracker rows: CompactUInt count, then each (WStr, 4 raw little-endian u16).
    /// An empty list is <see cref="AtlasWindowReply"/>.</summary>
    public static byte[] MapDeviceStatsReply(IReadOnlyList<MapDeviceStatEntry> entries)
    {
        var w = new LoginWriter().U16(AtlasWindowReplyId);
        InstanceProtocol.CompactUInt(w, (uint)entries.Count);
        foreach (var e in entries)
        {
            w.WStr(e.Name ?? "");
            w.RawU32(e.Normal | ((uint)e.Magic << 16));
            w.RawU32(e.Rare | ((uint)e.Unique << 16));
        }
        return w.ToArray();
    }

    /// <summary>
    /// C→S 0x3e (7 bytes): the Atlas tree's allocate click. u8 preset index (0..2), u32 BE PassiveSkillGraphId. The
    /// client's active preset is at Atlas tree +0xc2f0 (sender 0x1403cc9a0).
    /// </summary>
    public static (byte Preset, uint Node) ReadAtlasAllocate(ReadOnlySpan<byte> m) =>
        (m[2], (uint)(m[3] << 24 | m[4] << 16 | m[5] << 8 | m[6]));

    public const ushort AtlasAllocateId = 0x03e, AtlasRefundId = 0x03f;
    public const int AtlasAllocateLength = 7, AtlasRefundLength = 8;

    /// <summary>C→S 0x3f (8 bytes): refund one Atlas node. u8 preset, u32 BE node, u8 gold flag (1 when gold-respec mode).</summary>
    public static (byte Preset, uint Node, byte Flag) ReadAtlasRefund(ReadOnlySpan<byte> m) =>
        (m[2], (uint)(m[3] << 24 | m[4] << 16 | m[5] << 8 | m[6]), m[7]);

    /// <summary>C→S 0x2a8 (3 bytes): an Atlas tree tab picked; u8 the tab's AtlasTrees row, the preset to make active.
    /// C→S 0x40 (Refund All for gold) and 0x41 (one-off free Reset All) carry u8 the active preset, analogues of 0x37 and 0x38.</summary>
    public const ushort AtlasTreeTabId = 0x2a8, AtlasRefundAllId = 0x40, AtlasTreeWidgetId = 0x41, AtlasResetAllId = AtlasTreeWidgetId;
    public const int AtlasTreeTabLength = 3;

    public const ushort AddBuffId = 0x1c1, RemoveBuffId = 0x1c2;

    /// <summary>
    /// S→C 0x1c1 (world group, class 0x1435e84f8, read 0x141fe6090; world handler case 0x1c1 → the object's Buffs
    /// component, 0x141e14d80): object header, u16 buff instance (+0x20, what 0x1c2 removes), u16 BuffDefinitions row,
    /// u32 +0x64 (the source object), u16 +0x60 (the source skill; a flask buff's flask-bar cell), u8 flags (bit0 u8 u32
    /// u8 u16, bit1 +0x68: an f32 duration in seconds, default +infinity, so <paramref name="u68"/> takes its bits, bit2
    /// u16 stacks +0x70 (default 1), bit3 u16 ActionTypes HASH16 +0x74 then u16 skill id +0x72 (the active icon),
    /// bit4 u16 BuffVisuals override (default the row's), bit5 u8 +0x80
    /// (default 2), bit6 → +0x81, bit7 f32 +0x6c (default 1.0)), then a u16 +0x82 when the row's bool at +0xff
    /// (<c>__col44</c>) is set (<paramref name="u82"/>: the caller must give it exactly for those rows), one u32
    /// per GrantedStats value when its IsRecovery (+0x7c) is set (<paramref name="values"/>: the caller must give exactly
    /// that many, or the client misreads the message), and a u32-counted list of u32 (<paramref name="list"/>, buff +0x80: a
    /// RecordSkillUseLocations buff's first entry and the <c>frost_fury_stage</c> buff's entries 1 and 2 (the client's
    /// Winter Orb channelling art), and MirageArcherVisualBuff's element 0 / MirageArcherDisplayBuff's elements 0..2,
    /// which those behaviours read unchecked: give at least the entries the row's behaviour
    /// reads, since an empty list leaves the vector null). The buff's visual (BuffVisuals)
    /// plays while it lasts. u68 is the raw IEEE-754 f32 duration in seconds (not integer milliseconds);
    /// f6c is the countdown rate (default 1.0). A duration is drawn as a countdown clock under the icon (below the
    /// count on a row that shows one), running from the instance's creation: re-sending the same instance id keeps it,
    /// a new instance restarts it.
    /// </summary>
    public static byte[] AddBuff(uint objectId, ushort buffInstance, ushort buffRow, uint sourceId = 0, ushort sourceSkill = 0,
        IReadOnlyList<uint>? values = null, uint? u68 = null, float? f6c = null, ushort? visual = null,
        (ushort Id, ushort Action)? activeSkill = null, bool auraSource = false, byte? displayState = null, ushort? stacks = null,
        ushort? u82 = null, IReadOnlyList<uint>? list = null) =>
        AddBuff(objectId, buffInstance, buffRow, sourceId, sourceSkill, values, u68, f6c, visual, activeSkill, auraSource,
            displayState, stacks, u82, list, replace: false);

    public static byte[] AddBuff(uint objectId, ushort buffInstance, ushort buffRow, uint sourceId, ushort sourceSkill,
        IReadOnlyList<uint>? values, uint? u68, float? f6c, ushort? visual,
        (ushort Id, ushort Action)? activeSkill, bool auraSource, byte? displayState, ushort? stacks,
        ushort? u82, IReadOnlyList<uint>? list, bool replace, byte auraRadius = 1, uint auraFilter = 0,
        byte auraExtra8 = 0, ushort auraExtra16 = 0)
    {
        // Flags bit6 (no field, → +0x81, reader 0x141fe6090): the add replaces the buff instance already there in place,
        // without a 0x1c2 first (68 980 of retail's 0x1c1 in the 3.30 capture). Bit0's fields (+0x76 u8, +0x7c u32,
        // +0x77 u8, +0x78 u16): retail sends the aura's radius in cells (65..84) and its target filter mask.
        if (auraSource && auraRadius == 0) throw new ArgumentOutOfRangeException(nameof(auraRadius), "0 turns the aura source off");
        // flags bit1: u32 +0x68; bit7: f32 +0x6c (read right after bit1's field); bit4: u16 BE a BuffVisuals row in place
        // of the BuffDefinitions row's (+0x38; read after bits 2 and 3, a row past the table keeps none): a skill
        // effect's art (BuffVisualsArtVariations).
        // Bit3 associates a skill buff with the skill-bar icon: ActionTypes HASH16 first, then the server skill id.
        // SourceSkill alone identifies the caster's source and does not enable AuraFrame/AuraCircle.
        byte flags = (byte)((u68 is null ? 0 : 0x02) | (f6c is null ? 0 : 0x80) | (visual is null ? 0 : 0x10)
            | (activeSkill is null ? 0 : 0x08) | (auraSource ? 0x01 : 0) | (displayState is null ? 0 : 0x20) | (stacks is null ? 0 : 0x04)
            | (replace ? 0x40 : 0));
        var w = new LoginWriter().U16(AddBuffId).U32(objectId).U32(0).U16(0).U16(buffInstance).U16(buffRow).U32(sourceId).U16(sourceSkill).U8(flags);
        // Nonzero +0x76 becomes Buff +0x30: Render selects EPKFiles2 (m_AuraEffectPack), rather than
        // EPKFiles1 (m_EffectPack). All four bit0 fields must precede the remaining optional fields.
        // The supported player auras use EPKs, not a radius-scaled MiscAnimated3 ring.
        if (auraSource) w.U8(auraRadius).U32(auraFilter).U8(auraExtra8).U16(auraExtra16);
        if (u68 is { } a) w.U32(a);
        if (f6c is { } f) w.U32(BitConverter.SingleToUInt32Bits(f));
        if (stacks is { } n) w.U16(n);   // bit2: the stacks (charges) count, after bit7's field and before bit3's
        if (activeSkill is { } skill) w.U16(skill.Action).U16(skill.Id);
        if (visual is { } v) w.U16(v);
        if (displayState is { } state) w.U8(state);
        if (u82 is { } row) w.U16(row);
        if (values is not null)
            for (int i = 0; i < values.Count; i++) w.U32(values[i]);
        w.U32((uint)(list?.Count ?? 0));
        if (list is not null)
            for (int i = 0; i < list.Count; i++) w.U32(list[i]);
        return w.ToArray();
    }

    /// <summary>
    /// One buff of a create's Buffs component (reader 0x141e14b30: u16 count, then per buff u16 instance, u8 display state
    /// (0x1c1's bit5 field, default 2), then the record 0x141e0a210, every field present): u16 BuffDefinitions row, u16
    /// BuffVisuals row (past the table: none), u32 duration (+inf: no countdown), f32 countdown rate, u16 stacks, u32
    /// source, u16 source skill, u16 ActionTypes HASH16 then u16 active skill id (0x1c1's bit3 order: the first lands on
    /// +0x46, which 0x141e0a880 fills from 0x1c1's +0x74), u32 aura filter, u8 aura radius (0: not an aura
    /// source), a u16 when the row's +0xff bool is set, one u32 per GrantedStats on IsRecovery rows, u32 count + list.
    /// <para>A buff whose client class hooks the entity's activation (MavenBossStasisVisual, factory 0x1415d2e00, queues
    /// its look on entity+0x1c8, run once by 0x141ec76b0) shows only when it is in the create: a 0x1c1 after it is too late.</para>
    /// </summary>
    public static void CreateBuff(BlobWriter w, ushort instance, byte displayState, ushort row, ushort visual, uint duration,
        float rate, ushort stacks, uint source, ushort sourceSkill, (ushort Id, ushort Action)? activeSkill, uint auraFilter,
        byte auraRadius, ushort? u82, IReadOnlyList<uint>? values, IReadOnlyList<uint>? list)
    {
        w.U16(instance).U8(displayState).U16(row).U16(visual).U32(duration).F32(rate).U16(stacks).U32(source).U16(sourceSkill)
            .U16(activeSkill?.Action ?? 0).U16(activeSkill?.Id ?? 0).U32(auraFilter).U8(auraRadius);
        if (u82 is { } extra) w.U16(extra);
        if (values is not null)
            for (int i = 0; i < values.Count; i++) w.U32(values[i]);
        w.U32((uint)(list?.Count ?? 0));
        if (list is not null)
            for (int i = 0; i < list.Count; i++) w.U32(list[i]);
    }

    /// <summary>S→C 0x1c2 (class 0x1435e8418, read 0x141fe65f0): object header, u16 buff instance: the buff ends.</summary>
    public static byte[] RemoveBuff(uint objectId, ushort buffInstance) =>
        new LoginWriter().U16(RemoveBuffId).U32(objectId).U32(0).U16(0).U16(buffInstance).ToArray();

    /// <summary>C→S 0x4b (6 bytes, 3.29.3c class 0x1431767e8, write 0x140911210, UI right-click handler 0x1402718c0 → 0x140284470):
    /// the player right-clicked a removable buff icon (BuffDefinitions.Removable == 1). u32 BE buff instance id (zero-extended
    /// from the u16 buff instance sent by S→C 0x1c1 and removed by S→C 0x1c2).</summary>
    public const ushort CancelBuffId = 0x4b;
    public const int CancelBuffLength = 6;

    public static uint ReadCancelBuff(ReadOnlySpan<byte> m) => BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    public const ushort CharacterPassivesId = 0x33, AllocatePassiveId = 0x34, MasteryEffectId = 0x35, PanelToggleId = 0x123;
    public const int MasteryEffectLength = 6;

    /// <summary>
    /// C→S 0x34 (7 bytes, live 2026-10-18): the Passive Skill Tree asks for a node. u16 high node bits, u16 the node's
    /// PassiveSkillGraphId (big-endian: 0xdfb0 = 57264 Spell Damage and Mana, next to the Witch's start), u8 expansion flag.
    /// The client waits for the tree back (S→C 0x33); without it the node is not allocated. C→S 0x123 (u8 1 / 0) is sent
    /// when the panel opens and closes.
    /// </summary>
    public static (ushort U2, ushort Node, byte U6) ReadAllocatePassive(ReadOnlySpan<byte> m) =>
        ((ushort)(m[2] << 8 | m[3]), (ushort)(m[4] << 8 | m[5]), m[6]);

    /// <summary>
    /// C→S 0x35 (6 bytes): selecting a mastery effect. u16 node (big-endian, PassiveSkillGraphId), u16 effect
    /// (big-endian, PassiveSkillMasteryEffects.dat HASH16). Captured: 003598091194 = Block Mastery 38921, effect 4500
    /// (+1% spell block per 5% attack block).
    /// </summary>
    public static (ushort Node, ushort Effect) ReadMasteryEffect(ReadOnlySpan<byte> m) =>
        ((ushort)(m[2] << 8 | m[3]), (ushort)(m[4] << 8 | m[5]));

    public const ushort RefundPassiveId = 0x36, RefundAllPassivesId = 0x37, ResetAllPassivesId = 0x38;
    public const int RefundPassiveLength = 8;

    /// <summary>
    /// C→S 0x36 (8 bytes, class 0x1435ca028, write 0x141f993f0, built in 0x1403cc9a0 next to 0x34): refund one node.
    /// u32 the node (big-endian; PassiveSkillGraphId, or a cluster jewel's expansion id), u8 1 for an expansion node,
    /// u8 1 when the tree was opened as a gold respec (Bestel's Respecialisation: tree state +0x17b8 == 2), 0 when it
    /// uses refund points. "Apply refunds" sends one per picked node: captured 003600001FC70001 and 003600002B780001
    /// (8135, 11128). C→S 0x37 (id only, sent from 0x140a11cdb / 0x1409db727) is "Refund All".
    /// </summary>
    public static (uint Node, bool Expansion, bool Gold) ReadRefundPassive(ReadOnlySpan<byte> m) =>
        ((uint)(m[2] << 24 | m[3] << 16 | m[4] << 8 | m[5]), m[6] != 0, m[7] != 0);

    // The signature compiled mods call, from before grantedNodes.
    public static byte[] CharacterPassives(byte level, byte classByte, IReadOnlyList<ushort>? nodes, ushort questPoints,
        ushort refundPoints, ushort ascendancyPoints, IReadOnlyDictionary<ushort, ushort>? masteryEffects,
        IReadOnlyList<ushort>? clusterNodes, IReadOnlyDictionary<ushort, ushort>? tattoos, byte descendancy, bool freeReset) =>
        CharacterPassives(level, classByte, nodes, questPoints, refundPoints, ascendancyPoints, masteryEffects, clusterNodes,
            tattoos, descendancy, freeReset, null);

    /// <summary>
    /// S→C 0x33 (dispatcher case 0xf, class 0x1435e7940, read 0x1421a4d60): the character's passive skill tree, at
    /// instance+0xc2d8 (handler 0x141ef8f70). u16 +0x88 → tree +0x270 (probably refund points), u16 +0x8a → +0x274
    /// (extra_skill_points: quests), u16 +0x8c → +0x27c (ascendancy points), u8 +0x90 → +0x26c the **level** (the client's
    /// points_from_level = (level − 1) × points per level, 0x141efa6c0), u8 +0x8f → +0x268 the class byte (Characters.dat
    /// IntegerId plus ClassNo packed by CharacterClassByte: the tree's start), u8 +0x8e → +0x269, u8 flags (bit0 +0x91, bit1 +0x92 = no
    /// lists), then unless bit1: vec16 u16 allocated nodes (PassiveSkills.dat PassiveSkillGraphId, raw little-endian),
    /// vec16 u16 nodes drawn allocated without a path (a Forbidden Flame/Flesh pair's notable: live 2026-12-05, 922 there
    /// drew Divine Guidance allocated in the Hierophant tree, absent it drew it unallocated; the unspent points stayed),
    /// vec16 u16, vec16 u32 mastery effects (node | effect &lt;&lt; 16), vec16 u32. The client drops nodes not
    /// connected to its class's start and refuses more nodes than its points allow. A mastery effect is the
    /// PassiveSkillMasteryEffects.dat HASH16 (the value in the client's passive tree data), not the data-table row.
    /// The node lists are sent sorted by node: the handler diffs them against its own sorted list (+0x180, set difference
    /// 0x141f1aea0), and an unsorted list makes kept nodes look newly allocated. Each "allocated" node fires the tree's
    /// allocation event (0x141efd280), which takes Bestel's Respecialisation screen back to the normal tree (0x1409dea10
    /// → 0x1409df890 with 0; traced live 2026-10-19 after Apply refunds).
    /// </summary>
    public static byte[] CharacterPassives(byte level, byte classByte, IReadOnlyList<ushort>? nodes = null, ushort questPoints = 0,
        ushort refundPoints = 0, ushort ascendancyPoints = 0, IReadOnlyDictionary<ushort, ushort>? masteryEffects = null,
        IReadOnlyList<ushort>? clusterNodes = null, IReadOnlyDictionary<ushort, ushort>? tattoos = null, byte descendancy = 0,
        bool freeReset = false, IReadOnlyList<ushort>? grantedNodes = null)
    {
        var w = new LoginWriter().U16(CharacterPassivesId).U16(refundPoints).U16(questPoints).U16(ascendancyPoints)
            .U8(level).U8(classByte).U8(descendancy).U8((byte)(freeReset ? PassiveFreeResetFlag : 0)).U16(checked((ushort)(nodes?.Count ?? 0)));
        foreach (ushort n in (nodes ?? []).Order()) w.U8((byte)n).U8((byte)(n >> 8));
        // The second list: nodes drawn allocated without a path; the cluster jewel nodes of the expansion cells (the
        // client's own small ids, not PassiveSkillGraphIds) go in the third, which is where the client looks for them.
        var granted = (grantedNodes ?? []).Order().ToList();
        w.U16(checked((ushort)granted.Count));
        foreach (ushort n in granted) w.U8((byte)n).U8((byte)(n >> 8));
        var cluster = (clusterNodes ?? []).Order().ToList();
        w.U16(checked((ushort)cluster.Count));
        foreach (ushort n in cluster) w.U8((byte)n).U8((byte)(n >> 8));
        var effects = masteryEffects is null ? [] : masteryEffects
            .Where(kv => nodes?.Contains(kv.Key) == true).OrderBy(kv => kv.Key).ToList();
        w.U16(checked((ushort)effects.Count));
        foreach (var (node, effect) in effects) w.RawU32(node | ((uint)effect << 16));
        // The fifth list is the applied tattoos: node | PassiveSkillOverrides.HASH16 << 16. The client stores it at
        // tree +0x1f8 and looks the override up in PassiveSkillOverrides.dat for the replacement passive's name,
        // icon and stats.
        var applied = (tattoos ?? new Dictionary<ushort, ushort>()).OrderBy(kv => kv.Key).ToList();
        w.U16(checked((ushort)applied.Count));
        foreach (var (node, row) in applied) w.RawU32(node | ((uint)row << 16));
        return w.ToArray();
    }

    /// <summary>S→C 0x22 (u32, dispatcher case 0xb): the local player's entity id (world+0x980, setter 0x14218d910).</summary>
    public static byte[] SetLocalPlayer(uint entityId) => new LoginWriter().U16(LocalPlayerId).U32(entityId).ToArray();

    /// <summary>
    /// S→C 0x2bb (world group, class 0x1435e81f8, write 0x141fe6cf0): entity header (u32 id, u32, u16; 0x141f98850),
    /// u32 object type hash, blob16 component data. An object whose id equals the local player id becomes the player.
    /// </summary>
    public static byte[] CreateObject(uint entityId, uint objectType, byte[] blob, uint headerU32 = 0, ushort headerU16 = 0) =>
        new LoginWriter().U16(CreateObjectId).U32(entityId).U32(headerU32).U16(headerU16).U32(objectType).Blob(blob).ToArray();

    /// <summary>
    /// A 0x2bb and the 0x1a9 it needs: none when the blob's first byte has 0x02, which makes the create wake the object
    /// itself (0x141ec4a40 sets +0x8d |= 2, then the 0x2bb handler calls ObjectInWakeZone: 0x14218ddf0). A 0x1a9 to an
    /// awake object only logs a [CRIT] line (0x141ec7350). GGG sent none of its 4 726 0x1a9 to an awake object.
    /// </summary>
    public static byte[] CreateInWakeZone(uint entityId, uint objectType, byte[] blob, uint headerU32 = 0) =>
        (blob[0] & 0x02) != 0 ? CreateObject(entityId, objectType, blob, headerU32)
            : [.. CreateObject(entityId, objectType, blob, headerU32), .. InstanceProtocol.EnterWakeZone(entityId)];

    public const ushort MonsterTypesId = 0x20;

    /// <summary>
    /// S→C 0x20 (instance group, dispatcher case 9, class 0x1435e7200, read 0x1421ab8a0): monster types at a level.
    /// u16 count, u16 preload (+0x10, the first n new types are loaded at once), then count × raw u16 (little-endian)
    /// MonsterVarieties row and count × u8 level. Per pair the client registers "&lt;variety Id&gt;@&lt;level&gt;"
    /// (0x141ec8df0; level 0 registers the plain Id, 0x141ec9190). The Monster component takes its level from that
    /// suffix (1..100) and throws "Creating monster with no level" without one, so a monster's 0x2bb type is
    /// <see cref="MonsterObject.TypePath"/>.
    /// </summary>
    public static byte[] MonsterTypes(IReadOnlyList<(ushort Row, byte Level)> types, ushort preload = ushort.MaxValue)
    {
        var w = new LoginWriter().U16(MonsterTypesId).U16((ushort)types.Count).U16(Math.Min(preload, (ushort)types.Count));
        foreach (var (row, _) in types) w.U8((byte)row).U8((byte)(row >> 8));
        foreach (var (_, level) in types) w.U8(level);
        return w.ToArray();
    }

    public const ushort StatsUpdateId = 0x1b3;

    /// <summary>
    /// S→C 0x1b3 (world group, class 0x1435e83b8, read 0x141fe7b70): entity header, unsigned compact count, then per stat
    /// an unsigned compact key (Stats.dat row) and a signed compact value. The world handler (0x14218ddf0) sets each on the
    /// object's Stats component (0x1424d65c0).
    /// </summary>
    public const ushort ComponentUpdateId = 0x2bc, BaseDataUpdateId = 0x2c1;

    /// <summary>
    /// S→C 0x2bc (world group, read 0x141fe6dd0): world header, then blob16 = u8 component index (in the object's
    /// component order, 04 §3) + that component's vtable+0xa0 reader data (world handler 0x14218ddf0).
    /// </summary>
    public static byte[] ComponentUpdate(uint entityId, byte componentIndex, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return ComponentUpdate(entityId, componentIndex, data.AsSpan());
    }

    public static byte[] ComponentUpdate(uint entityId, byte componentIndex, ReadOnlySpan<byte> data)
    {
        ushort blobLen = checked((ushort)(1 + data.Length));
        var buf = new byte[15 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), ComponentUpdateId);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(2, 4), entityId);
        // bytes 6..12 are u32(0) + u16(0), already zero-initialized
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(12, 2), blobLen);
        buf[14] = componentIndex;
        data.CopyTo(buf.AsSpan(15));
        return buf;
    }

    /// <summary>S→C 0x02bc MinimapIcon update (slot 20 0x141e75c60): flags 0x06 (has_hidden_override | is_hidden)
    /// hides the icon in place and prevents Minimap::OnEntityRemoved (0x142193210) from detaching and pinning sticky
    /// (<c>MinimapIcons.__col3 == 0</c>) icons when a 0x02bd removal follows.</summary>
    public static byte[] HideMinimapIcon(uint entityId, byte componentIndex) =>
        ComponentUpdate(entityId, componentIndex, [0x06]);

    /// <summary>S→C 0x02bc AreaTransition update (slot 20 0x141e60010): flags bit 0 + u8 disabled, applied by the
    /// component's SetEnabled (0x141e60280) as the create's flags bit 4 (+0xb5) is; see <see
    /// cref="AreaTransitionObject.Blob(ReadOnlySpan{byte}, bool, bool)"/>.</summary>
    public static byte[] AreaTransitionDisabled(uint entityId, byte componentIndex, bool disabled) =>
        ComponentUpdate(entityId, componentIndex, [0x01, disabled ? (byte)1 : (byte)0]);

    /// <summary>
    /// S→C 0x2c1 (world group, factory 0x1421cda1c, class 0x1435e81c8, read 0x141fe6dd0; world handler
    /// 0x14218f011 → 0x141dedf80): live base-data KV update. 10-byte object header (u32 entity id, u32 order key,
    /// u16 checkpoint) followed by blob16 of the entity base-data variables (<see cref="EntityVariable.EncodeBlob"/>).
    /// </summary>
    public static byte[] BaseDataUpdate(uint entityId, byte[] baseDataBlob, uint orderKey = 0, ushort checkpoint = 0) =>
        new LoginWriter().U16(BaseDataUpdateId).U32(entityId).U32(orderKey).U16(checkpoint).Blob(baseDataBlob).ToArray();

    public static byte[] BaseDataUpdate(uint entityId, IReadOnlyList<EntityVariable> variables, uint orderKey = 0, ushort checkpoint = 0) =>
        BaseDataUpdate(entityId, EntityVariable.EncodeBlob(variables), orderKey, checkpoint);

    public const ushort AddTaskId = 0x2c2, UpdateTaskId = 0x2c3, RemoveTaskId = 0x2c5;

    /// <summary>
    /// S→C 0x2c2 (world group, read 0x141fe6e90, world handler 0x14218ddf0): world header, u16 GameObjectTasks HASH16
    /// (big-endian here, unlike the creation blob's task list), blob16 the task's own data. Entity 0 adds a task to the
    /// world; an id the client has no factory for is fatal ("Unrecognised task serialised by server").
    /// </summary>
    public static byte[] AddTask(uint entityId, ushort task, byte[] data) =>
        AddTask(entityId, task, data, 0, 0);

    /// <summary>S→C 0x2c2 with explicit header ordering fields.</summary>
    public static byte[] AddTask(uint entityId, ushort task, byte[] data, uint orderKey, ushort checkpoint = 0) =>
        TaskMessage(AddTaskId, entityId, task, data, orderKey, checkpoint);

    /// <summary>S→C 0x2c3: the same layout as 0x2c2; replaces a running task's data (an unknown one logs "Client task not
    /// found for server task update").</summary>
    public static byte[] UpdateTask(uint entityId, ushort task, byte[] data) => TaskMessage(UpdateTaskId, entityId, task, data, 0, 0);

    /// <summary>S→C 0x2c5: world header and the u16 task id (the message holds nothing else; byte order as 0x2c2's, M).</summary>
    public static byte[] RemoveTask(uint entityId, ushort task) =>
        RemoveTask(entityId, task, 0, 0);

    /// <summary>S→C 0x2c5 with explicit header ordering fields.</summary>
    public static byte[] RemoveTask(uint entityId, ushort task, uint orderKey, ushort checkpoint = 0) =>
        new LoginWriter().U16(RemoveTaskId).U32(entityId).U32(orderKey).U16(checkpoint).U16(task).ToArray();

    static byte[] TaskMessage(ushort id, uint entityId, ushort task, byte[] data, uint orderKey, ushort checkpoint) =>
        new LoginWriter().U16(id).U32(entityId).U32(orderKey).U16(checkpoint).U16(task).Blob(data).ToArray();

    /// <summary>S→C 0x2bc to an object's StateMachine (reader 0x141e42a90): all its shared states and timers again
    /// (<see cref="StateMachineData.Write"/>); the client runs the events of every state whose value changed.</summary>
    public static byte[] StateMachineUpdate(uint entityId, byte componentIndex, StateMachineData states)
    {
        var w = new BlobWriter();
        states.Write(w);
        return ComponentUpdate(entityId, componentIndex, w.ToArray());
    }

    /// <summary>S→C 0x2bc to a HeistRewardDisplay component: its slot 20 reader 0x141eb4120 is also its creation reader
    /// (slot 17 0x1415daf60 jumps to it), so the update carries the creation layout (<see cref="RewardDisplayData.Write"/>).
    /// The client rebuilds the displayed item on <c>socket_displayItem</c> (+0xb0, 0x141625660) and, when openAttempts
    /// changes, adds the type's crack effect pack while 0 &lt; openAttempts &lt; required_open_attempts or removes it
    /// (+0xc0, 0x141625f60).</summary>
    public static byte[] RewardDisplayUpdate(uint entityId, byte componentIndex, RewardDisplayData display)
    {
        var w = new BlobWriter();
        display.Write(w);
        return ComponentUpdate(entityId, componentIndex, w.ToArray());
    }

    /// <summary>S→C 0x2bc to an Item Display Case's ItemDisplayCase component: its update reader is its creation reader,
    /// so the update carries the creation layout (<see cref="ItemDisplayCaseData.Write"/>), and the case shows the item.</summary>
    public static byte[] ItemDisplayCaseUpdate(uint entityId, byte componentIndex, ItemDisplayCaseData display)
    {
        var w = new BlobWriter();
        display.Write(w);
        return ComponentUpdate(entityId, componentIndex, w.ToArray());
    }

    /// <summary>S→C 0x2bc to a Pointer component: slot 17 (0x1415daf60) jumps to slot 20 (0x141e2fa00), so updates
    /// carry the creation layout (<see cref="PointerData.Write"/>).</summary>
    public static byte[] PointerUpdate(uint entityId, byte componentIndex, PointerData pointer)
    {
        var w = new BlobWriter();
        pointer.Write(w);
        return ComponentUpdate(entityId, componentIndex, w.ToArray());
    }

    public const ushort CallFunctionId = 0x285;

    /// <summary>The id of an .ot <c>Functions { name = {...} }</c> entry in S→C 0x285: FNV-1 (offset basis 0, prime
    /// 0x01000193, multiply then xor) over the ASCII name, folded to 16 bits as (h &gt;&gt; 16) ^ h (0x141e1cbc0).</summary>
    public static ushort FunctionHash(string name)
    {
        uint h = 0;
        foreach (char c in name) h = (h * 0x01000193) ^ (byte)c;
        return (ushort)((h >> 16) ^ h);
    }

    /// <summary>
    /// S→C 0x285 (world group, class 0x1435e8618, read 0x141fe69f0; world handler case 0x285 → the object's Functions
    /// component, 0x141e1cbc0): runs the named function of the object's .ot <c>client { Functions { … } }</c>, which is
    /// what a server script's <c>CallOnClient(name, …)</c> does. World header, u16 BE <see cref="FunctionHash"/>, u8 mask
    /// of the argument slots sent (bit i = <c>arg{i+1}</c>, at most 8), then per sent slot u8 value count and, when
    /// non-zero, u8 GEAL value type and the values (<see cref="FunctionArg"/>). An unknown hash or an object without
    /// Functions does nothing. Objects in a GameObject argument the client does not know are dropped from it.
    /// </summary>
    public static byte[] CallFunction(uint entityId, string function, params FunctionArg[] args)
    {
        if (args.Length > 8) throw new ArgumentException("at most 8 arguments (arg1..arg8)", nameof(args));
        var w = new LoginWriter().U16(CallFunctionId).U32(entityId).U32(0).U16(0).U16(FunctionHash(function));
        byte mask = 0;
        for (int i = 0; i < args.Length; i++) if (args[i].Count > 0) mask |= (byte)(1 << i);
        w.U8(mask);
        for (int i = 0; i < args.Length; i++)
            if (args[i].Count > 0) args[i].Write(w);
        return w.ToArray();
    }

    /// <summary>S→C 0x2bc to an object's Transitionable (reader 0x1421c8c80): u8 target state; the client steps toward
    /// it one state at a time and runs each step's on_transition events (12-quests.md §6).</summary>
    public static byte[] TransitionableUpdate(uint entityId, byte componentIndex, byte state) =>
        ComponentUpdate(entityId, componentIndex, [AreaTransitionObject.NormalizeTransitionState(state)]);

    /// <summary>S→C 0x2bc to a Shrine component (slot 20 reader <c>0x1415e49f0</c>): creation layout plus u32 LE taker
    /// object id. Claiming flips bit 7 (0 → 1) and plays Animated clip 0, ShrineSounds, and Shrines.Description.</summary>
    public static byte[] ShrineUpdate(uint entityId, byte shrineRow, uint takerObjectId, bool claimed = true,
        byte state = 0, byte componentIndex = ShrineObject.ShrineComponentIndex) =>
        ComponentUpdate(entityId, componentIndex, ShrineObject.UpdateBlob(shrineRow, takerObjectId, claimed, state));

    /// <summary>S→C 0x2bc to a GroundEffect component (slot 20 reader <c>0x141e1ea90</c> → <c>0x141e1ead0</c>):
    /// u8 state (+0x38) and f32 LE remaining seconds (+0x44); values &lt;= 0 trigger the component's EndEffect.</summary>
    public static byte[] GroundEffectUpdate(uint entityId, byte state, float remainingSeconds,
        byte componentIndex = GroundEffectObject.GroundEffectComponentIndex) =>
        ComponentUpdate(entityId, componentIndex, new BlobWriter().U8(state).F32(remainingSeconds).ToArray());

    /// <summary>S→C 0x2bc to a Beam component (slot 20 reader <c>0x1416710c0</c>, shared with slot 17 creation):
    /// updates the MiscBeams art row and/or start and end endpoints.</summary>
    public static byte[] BeamUpdate(uint entityId, BeamEffectObject beam,
        byte componentIndex = BeamEffectObject.BeamComponentIndex)
    {
        var w = new BlobWriter();
        beam.WriteBeamComponent(w);
        return ComponentUpdate(entityId, componentIndex, w.ToArray());
    }

    public const ushort SkillStatsUpdateId = 0x1b4;

    /// <summary>
    /// One skill's stats again (S→C 0x1b4, reader <c>0x141fe5330</c>, Actor case <c>0x14219adf2</c>, 11-skills.md §3.1):
    /// entity header, u16 skill id, u8 stat-set selector (0 = the skill's own stats, n = its additional stat set n − 1),
    /// unsigned compact count, then the same (compact key, compact value) pairs the skill record carries. Each pair goes
    /// through the raw stat setter, so the message can only set a value, never drop a key.
    /// </summary>
    public static byte[] SkillStatsUpdate(uint entityId, ushort skill, byte statSet,
        IReadOnlyList<(uint Stat, int Value)> stats)
    {
        var w = new LoginWriter().U16(SkillStatsUpdateId).U32(entityId).U32(0).U16(0).U16(skill).U8(statSet);
        InstanceProtocol.CompactUInt(w, (uint)stats.Count);
        foreach (var (stat, value) in stats)
        {
            InstanceProtocol.CompactUInt(w, stat);
            InstanceProtocol.CompactInt(w, value);
        }
        return w.ToArray();
    }

    public const ushort BlockageUpdateId = 0x1c6;

    /// <summary>
    /// S→C 0x1c6 (world group, read 0x141fe7cd0; world handler 0x14218ddf0): an object's TriggerableBlockage, which has no
    /// 0x2bc reader (slot 20 is <c>ret</c>). World header, u8 blocked; while blocked a u8 count and that many u8 sections.
    /// Unblocked runs the component's +0xb8 (a Trial of Ascendancy's door opening), blocked its +0xb0 with the sections.
    /// </summary>
    public static byte[] BlockageUpdate(uint entityId, bool blocked)
    {
        var w = new LoginWriter().U16(BlockageUpdateId).U32(entityId).U32(0).U16(0).U8((byte)(blocked ? 1 : 0));
        if (blocked) w.U8(0);   // no sections
        return w.ToArray();
    }

    /// <summary>
    /// S→C 0x2bc to an object's Animated component (reader <c>0x141e5b9e0</c>): flags bit0 + a u32-counted UTF-16 .ao path
    /// swaps its animated object, which then plays the new one's default animation (a projectile's impact: Fireball →
    /// Metadata/Effects/Spells/fireball/explode_new2.ao, "animate": the splode particles and the End sound).
    /// </summary>
    public static byte[] AnimatedModel(uint entityId, byte animatedIndex, string ao) =>
        ComponentUpdate(entityId, animatedIndex, new BlobWriter().U8(1).WStr32(ao).ToArray());

    public const ushort ActorFileId = 0x1b6;

    /// <summary>
    /// S→C 0x1b6 (class 0x1435e82b8, read 0x141fe4570; handled by the Actor, 0x14219aa10): object header, wstr, u8. The
    /// path is an .act file the Actor loads in place of its own animation set, and the u8 the stance it takes there
    /// (0 the base one); the live counterpart of the Actor's leading path in the object blob.
    /// </summary>
    public static byte[] ActorFile(uint entityId, string act, byte stance = 0) =>
        new LoginWriter().U16(ActorFileId).U32(entityId).U32(0).U16(0).WStr(act).U8(stance).ToArray();


    /// <summary>
    /// Changes the player's skills (0x2bc to the Actor, flags 0x20 → <c>0x14219f170</c>): u8 records, u8 ids, the skill
    /// records (as in the 0x40 list: added, or replacing the one with the same id), the u16 ids to remove
    /// (<c>0x14219eed0</c>: found by id in the skill manager, its remove handler runs), then u8-counted soul seeds
    /// (ActiveSkills row, capacity) and updates (row, current, new capacity). Empty lists preserve existing budgets.
    /// Unlike the 0x40 list it removes skills, and it tells the client's UI that the skills changed
    /// (<c>0x140b37970</c> before and after, when there is a record or an id): the character panel's skill list follows it.
    /// </summary>
    /// <summary>Conservative u16 Blob payload cap (LoginWriter.Blob throws OverflowException above 65,535 bytes).</summary>
    public const int MaxSkillBlobBytes = 56_000;

    public static byte[] PlayerSkillsChange(uint playerId, IReadOnlyList<GrantedSkill> skills, IReadOnlyList<ushort> removed,
        IReadOnlyList<VaalSoulSeed>? soulSeeds = null, IReadOnlyList<VaalSoulUpdate>? soulUpdates = null,
        bool canDetonateMines = false)
    {
        var w = BlobWriter.Rent();
        try
        {
            w.U8(canDetonateMines ? (byte)0xa0 : (byte)0x20).U8(0)
                .U8(checked((byte)skills.Count)).U8(checked((byte)removed.Count));
            for (int i = 0; i < skills.Count; i++) PlayerObject.WriteSkillRecord(w, skills[i]);
            for (int i = 0; i < removed.Count; i++) w.U16(removed[i]);
            WriteSoulChanges(w, soulSeeds, soulUpdates);
            return ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, w.WrittenSpan);
        }
        finally { BlobWriter.Return(w); }
    }

    static void WriteSoulChanges(BlobWriter w, IReadOnlyList<VaalSoulSeed>? soulSeeds,
        IReadOnlyList<VaalSoulUpdate>? soulUpdates)
    {
        w.U8(checked((byte)(soulSeeds?.Count ?? 0)));
        if (soulSeeds is not null)
        {
            for (int i = 0; i < soulSeeds.Count; i++)
            {
                var s = soulSeeds[i];
                w.U32(s.ActiveSkillsRow).U32(s.Capacity);
            }
        }
        w.U8(checked((byte)(soulUpdates?.Count ?? 0)));
        if (soulUpdates is not null)
        {
            for (int i = 0; i < soulUpdates.Count; i++)
            {
                var s = soulUpdates[i];
                w.U32(s.ActiveSkillsRow).U32(s.Current).U32(s.NewCapacity);
            }
        }
    }

    /// <summary>Encodes <see cref="PlayerSkillsChange"/> as one or more Actor 0x20 packets so each <see cref="ComponentUpdate"/>
    /// stays within the 65,535-byte wire u16 length limit even for characters with many socketed skills and stats.</summary>
    public static byte[][] PlayerSkillsChangeBatches(uint playerId, IReadOnlyList<GrantedSkill> skills, IReadOnlyList<ushort> removed,
        IReadOnlyList<VaalSoulSeed>? soulSeeds = null, IReadOnlyList<VaalSoulUpdate>? soulUpdates = null,
        bool canDetonateMines = false, int maxBlobBytes = MaxSkillBlobBytes)
    {
        byte flag0 = canDetonateMines ? (byte)0xa0 : (byte)0x20;
        // Single-pass fast path: encode once directly when counts fit in u8 and total blob fits in maxBlobBytes.
        if (skills.Count <= 255 && removed.Count <= 255)
        {
            var single = BlobWriter.Rent();
            try
            {
                single.U8(flag0).U8(0).U8((byte)skills.Count).U8((byte)removed.Count);
                for (int i = 0; i < skills.Count; i++) PlayerObject.WriteSkillRecord(single, skills[i]);
                for (int i = 0; i < removed.Count; i++) single.U16(removed[i]);
                WriteSoulChanges(single, soulSeeds, soulUpdates);
                if (1 + single.Length <= maxBlobBytes)
                    return [ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, single.WrittenSpan)];
            }
            finally { BlobWriter.Return(single); }
        }

        var skillBytes = new byte[skills.Count][];
        var probe = BlobWriter.Rent();
        try
        {
            for (int i = 0; i < skills.Count; i++)
            {
                probe.Clear();
                PlayerObject.WriteSkillRecord(probe, skills[i]);
                skillBytes[i] = probe.ToArray();
            }
        }
        finally { BlobWriter.Return(probe); }
        int soulsBytes = 1 + 8 * (soulSeeds?.Count ?? 0) + 1 + 12 * (soulUpdates?.Count ?? 0);
        int fullTailBytes = 2 * removed.Count + soulsBytes;

        var packets = new List<byte[]>();
        var w = BlobWriter.Rent();
        try
        {
            bool tailAttached = false;
            int start = 0;
            while (start < skills.Count)
            {
                int count = 0;
                int bodySkills = 0;
                while (start + count < skills.Count && count < 255)
                {
                    int nextLen = skillBytes[start + count].Length;
                    bool wouldEnd = start + count + 1 == skills.Count;
                    int needed = 1 + 4 + bodySkills + nextLen
                        + (wouldEnd && removed.Count <= 255 ? fullTailBytes : 2);
                    if (count > 0 && needed > maxBlobBytes) break;
                    bodySkills += nextLen;
                    count++;
                }
                bool lastSkills = start + count == skills.Count;
                bool attachTail = lastSkills && removed.Count <= 255
                    && 1 + 4 + bodySkills + fullTailBytes <= maxBlobBytes;
                w.Clear();
                w.U8(flag0).U8(0).U8((byte)count).U8(attachTail ? (byte)removed.Count : (byte)0);
                for (int i = 0; i < count; i++) w.Bytes(skillBytes[start + i]);
                if (attachTail)
                {
                    for (int i = 0; i < removed.Count; i++) w.U16(removed[i]);
                    WriteSoulChanges(w, soulSeeds, soulUpdates);
                    tailAttached = true;
                }
                else
                {
                    w.U8(0).U8(0);
                }
                packets.Add(ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, w.WrittenSpan));
                start += count;
            }
            if (!tailAttached)
            {
                bool soulsAttached = false;
                int maxRemovedPerBatch = Math.Max(1, Math.Min(255, (maxBlobBytes - 1 - 4 - 2) / 2));
                int remStart = 0;
                while (remStart < removed.Count)
                {
                    int remCount = Math.Min(maxRemovedPerBatch, removed.Count - remStart);
                    bool attachSouls = remStart + remCount == removed.Count
                        && 1 + 4 + 2 * remCount + soulsBytes <= maxBlobBytes;
                    w.Clear();
                    w.U8(flag0).U8(0).U8(0).U8((byte)remCount);
                    for (int i = 0; i < remCount; i++) w.U16(removed[remStart + i]);
                    if (attachSouls)
                    {
                        WriteSoulChanges(w, soulSeeds, soulUpdates);
                        soulsAttached = true;
                    }
                    else
                    {
                        w.U8(0).U8(0);
                    }
                    packets.Add(ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, w.WrittenSpan));
                    remStart += remCount;
                }
                if (!soulsAttached
                    && (packets.Count == 0 || soulSeeds is { Count: > 0 } || soulUpdates is { Count: > 0 }))
                {
                    w.Clear();
                    w.U8(flag0).U8(0).U8(0).U8(0);
                    WriteSoulChanges(w, soulSeeds, soulUpdates);
                    packets.Add(ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, w.WrittenSpan));
                }
            }
        }
        finally { BlobWriter.Return(w); }
        return [.. packets];
    }

    /// <summary>
    /// The action an actor runs now (0x2bc to the Actor, flag f0 0x04 → <c>0x142199c20</c>): the client builds it from the
    /// actor's skill and replaces its current action with it (<see cref="ActorAction"/>). The Actor's index is the type's.
    /// </summary>
    public static byte[] ActorCurrentAction(uint entityId, byte actorIndex, ActorAction action) =>
        ComponentUpdate(entityId, actorIndex, action.Write(new BlobWriter().U8(ActorAction.ActorFlag).U8(0)).ToArray());

    /// <summary>Actor 0x0100: incremental minion ownership (0x142199c20). Source zero removes an id;
    /// other entries append, so changing a source/type first requires a removal.</summary>
    public static byte[] PlayerMinionsChange(uint playerId, IReadOnlyList<MinionOwnershipChange> changes,
        bool canDetonateMines = false)
    {
        var w = BlobWriter.Rent();
        try
        {
            w.U16(canDetonateMines ? (ushort)0x180 : (ushort)0x100)
                .U16(checked((ushort)changes.Count));
            for (int i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                w.U32(change.Id).U16(change.Source).U16(change.Type);
            }
            return ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, w.WrittenSpan);
        }
        finally { BlobWriter.Return(w); }
    }

    /// <summary>Actor 0x40's cooldown trailer (0x14219e694..0x14219e948), without replacing any skill.
    /// Existing entries are replaced, not consumed/appended: remaining and total BASE seconds, recovery rate, flags.
    /// The first entry retains progress; later spent uses have a full base budget and recover in sequence.
    /// A zero remaining budget clears the entry vector. Native skill base duration and cooldown group stay intact.</summary>
    public static byte[] PlayerSingleUseCooldowns(uint playerId, IReadOnlyList<SingleUseCooldownUpdate> cooldowns,
        IReadOnlyList<VaalSoulBudget>? souls = null, bool canDetonateMines = false)
    {
        var w = BlobWriter.Rent();
        try
        {
            w.U8(canDetonateMines ? (byte)0xc0 : (byte)0x40).U8(0).U8(0);
            PlayerObject.WriteSoulBudgets(w, souls);
            w.U32((uint)cooldowns.Count);
            for (int j = 0; j < cooldowns.Count; j++)
            {
                var c = cooldowns[j];
                if (!float.IsFinite(c.RemainingBaseSeconds) || c.RemainingBaseSeconds < 0
                    || !float.IsFinite(c.TotalBaseSeconds) || c.TotalBaseSeconds <= 0
                    || !float.IsFinite(c.RecoveryRate) || c.RecoveryRate < 0)
                    throw new ArgumentOutOfRangeException(nameof(cooldowns));
                int count = c.RemainingBaseSeconds > 0 ? c.SpentUses : 0;
                if (count < 0 || count > 255 || c.RemainingBaseSeconds > 0 && count == 0)
                    throw new ArgumentOutOfRangeException(nameof(cooldowns));
                w.U16(c.SkillId).U32((uint)count);
                for (int i = 0; i < count; i++)
                    w.F32(i == 0 ? c.RemainingBaseSeconds : c.TotalBaseSeconds)
                        .F32(c.TotalBaseSeconds).F32(c.RecoveryRate).U32(0xffffffff);
            }
            return ComponentUpdate(playerId, PlayerObject.ActorComponentIndex, w.WrittenSpan);
        }
        finally { BlobWriter.Return(w); }
    }

    /// <summary>
    /// The player's experience (0x2bc to the Player component, reader <c>0x141e85520</c>): u16 flags, bit0 = u32 experience,
    /// which goes through the same setter as creation (<c>0x141e85da0</c>): the level is derived again from it and, when
    /// it changed, the component's level-change handler (vtable +0x108) runs and <c>InGameState::OnPlayerLevelUp</c>
    /// (<c>0x140d5b2f0</c>, vtable <c>0x1431f6458</c> +0x08) automatically plays matching <c>CharacterAudioEvents</c> rows
    /// (<c>LevelUp&lt;N&gt;</c>: 2, 3, 5, 10, 15, 20, 30, 50, 70, 90). The other flags stay off.
    /// </summary>
    public static byte[] PlayerExperienceUpdate(uint playerId, uint experience) =>
        ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, new BlobWriter().U16(1).U32(experience).ToArray());

    /// <summary>
    /// The player's quest flags (0x2bc to the Player component, reader <c>0x141e85520</c>): u16 flags, bit1 (0x02) = the whole
    /// quest-flag set again (<see cref="PlayerObject.WriteFlagSet"/>, QuestFlags.dat rows). The World panel shows an area's
    /// pin only when the area's access flags (WorldAreas +0x54) are all set (<c>0x14077ecf0</c>). Bit3 (0x08) would replace the
    /// second set (+0x1d0), bit9 (0x200) the 9 raw bytes (+0x1e8).
    /// <para>
    /// <b>Player voice lines (3.29.3c verified):</b> there is no dedicated S→C <c>CharacterAudioEvents</c> packet (S→C
    /// <c>0x1c7</c> is <c>NPCTextAudio</c>, S→C <c>0x1c8</c> is <c>NPCConversations</c>). Instead, updating quest flags
    /// notifies <c>CharacterAudioController</c> (<c>0x14010bd30</c>, vtable <c>0x143027020</c> +0x10), which diffs the
    /// bitset against the baseline snapshotted on player creation (<c>0x140108c80</c>), scans <c>Data/CharacterAudioEvents.dat</c>
    /// (<c>0x14012b660</c>, 0x52-byte rows), and plays the <b>first</b> row whose <c>Event</c> (<c>QuestFlags</c> row)
    /// transitioned 0 → 1 via <c>0x14010cad0</c> (using row +0x18 delay ms and +0x1c cooldown ms; skipped if
    /// <c>IsPVPOnlyCharacter</c> HASH32 <c>0x24270667</c> is set). Because <c>0x140108c80</c> snapshots the <c>0x2bb</c>
    /// creation flags, a new area's <c>StartQuestFlags</c> (<c>Visited-*</c>) must arrive in <c>0x2bc</c> after <c>0x2bb</c>
    /// for <c>Enter*</c> voice lines to play.
    /// </para>
    /// </summary>
    public static byte[] PlayerQuestFlagsUpdate(uint playerId, IEnumerable<int> questFlags)
    {
        var w = new BlobWriter().U16(2);
        PlayerObject.WriteFlagSet(w, questFlags);
        return ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, w.ToArray());
    }

    /// <summary>
    /// The player's two Hideouts.dat keys (0x2bc to the Player component, reader 0x141e85520): u16 flags, bit4 (0x10) =
    /// u16 + u16, looked up by HASH16 like the creation blob's, then the component's vtable +0x130 (hideout changed).
    /// </summary>
    public static byte[] PlayerHideoutsUpdate(uint playerId, ushort hideout, ushort hideout2) =>
        ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, new BlobWriter().U16(0x10).U16(hideout).U16(hideout2).ToArray());

    /// <summary>
    /// The player's Pantheon gods (0x2bc to the Player component, reader 0x141e85520): u16 flags, bit7 (0x80) = u8 → +0x1ae
    /// (major), u8 → +0x1ad (minor), each a PantheonPanelLayout row + 1 (0 = none), as C→S 0x1ee chooses them; then the
    /// component's vtable +0x138 (refresh). campaign/pantheon.md §5.
    /// </summary>
    public static byte[] PlayerPantheonUpdate(uint playerId, byte major, byte minor) =>
        ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, new BlobWriter().U16(0x80).U8(major).U8(minor).ToArray());

    /// <summary>The player's league quest flags (0x2bc to the Player component): u16 flags, bit3 (0x08) = the whole
    /// second flag set (+0x1d0) again, as <see cref="PlayerObject.WriteFlagSet"/>.</summary>
    public static byte[] PlayerLeagueQuestFlagsUpdate(uint playerId, IEnumerable<int> flags)
    {
        var w = new BlobWriter().U16(8);
        PlayerObject.WriteFlagSet(w, flags);
        return ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, w.ToArray());
    }

    /// <summary>
    /// The player's 9-byte hideout-unlock bitset (0x2bc to the Player component, reader 0x141e85520): u16 flags,
    /// bit9 (0x200) = 9 bytes → +0x1e8 (bits 0..65, shared by <c>HideoutNPCs.NPCMasterKey</c> and
    /// <c>FixedHideoutDoodadTypes.__col4</c>).
    /// </summary>
    public static byte[] PlayerHideoutUnlocksUpdate(uint playerId, ReadOnlySpan<byte> raw9)
    {
        var w = new BlobWriter().U16(0x200);
        WriteRaw9(w, raw9);
        return ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, w.ToArray());
    }

    /// <summary>
    /// Combined Player component progression update (0x2bc, reader 0x141e85520): sends any subset of
    /// quest flags (bit1 = 0x0002), league quest flags (bit3 = 0x0008), and 9-byte hideout-unlock bitset
    /// (bit9 = 0x0200) atomically in a single packet matching retail.
    /// </summary>
    public static byte[] PlayerProgressUpdate(uint playerId, IEnumerable<int>? questFlags = null,
        IEnumerable<int>? leagueQuestFlags = null, ReadOnlySpan<byte> hideoutUnlocks = default,
        bool includeHideoutUnlocks = false)
    {
        ushort mask = 0;
        if (questFlags is not null) mask |= 0x0002;
        if (leagueQuestFlags is not null) mask |= 0x0008;
        if (includeHideoutUnlocks) mask |= 0x0200;
        if (mask == 0) throw new ArgumentException("At least one progression field must be included.");
        var w = new BlobWriter().U16(mask);
        if (questFlags is not null) PlayerObject.WriteFlagSet(w, questFlags);
        if (leagueQuestFlags is not null) PlayerObject.WriteFlagSet(w, leagueQuestFlags);
        if (includeHideoutUnlocks) WriteRaw9(w, hideoutUnlocks);
        return ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, w.ToArray());
    }

    static void WriteRaw9(BlobWriter w, ReadOnlySpan<byte> raw9)
    {
        for (int i = 0; i < PlayerObject.HideoutUnlockByteLength; i++)
            w.U8(i < raw9.Length ? raw9[i] : (byte)0);
    }

    /// <summary>
    /// The player's portrait (0x2bc to the Player component, reader 0x141e85520): u16 flags, bit6 (0x40) = u16 → +0x1aa,
    /// the <c>MicrotransactionCharacterPortraitVariations</c> variation (its <c>__col1</c>; 0 = the class's own). The
    /// character panel and the other in-game portraits build their art from it (0x140820170 → 0x14242d610:
    /// Art/2DArt/UIImages/Common/PortraitVariations/…).
    /// </summary>
    public static byte[] PlayerPortraitUpdate(uint playerId, ushort portrait) =>
        ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex, new BlobWriter().U16(0x40).U16(portrait).ToArray());

    public const ushort GoldId = 0x2aa, WorldPopupIconId = 0x278, MiscObjectSpawnId = 0x01ca, EntityVariantDeltaId = 0x02d9;

    /// <summary>
    /// S→C 0x01ca <c>MiscObjectSpawn</c> (class <c>0x1435e65e8</c>, reader <c>0x1421afcc0</c>, dispatcher case 0x83
    /// <c>0x1421527eb..0x142152c30</c>): spawns a <c>MiscObjects</c> (flags bit 0 clear) or <c>MiscAnimated</c>
    /// (flags bit 0 set) visual by 0-based table row index (<c>FUN_1422549e0</c>). Bit 1 selects world cell coords
    /// (<c>i32 BE x, i32 BE y</c>) instead of an attached entity (<c>u32 BE entityId</c> when bit 3 is clear, plus
    /// optional <c>i16 BE offsetX, i16 BE offsetY</c> when bit 2 is set). Bit 5 adds <c>u32 BE delayMs</c>; bit 6 adds
    /// <c>f32 BE rotation</c>.
    /// </summary>
    public static byte[] MiscObjectSpawn(ushort tableHash16, bool miscAnimated = false, uint? entityId = null,
        (int X, int Y)? coords = null, (short X, short Y)? offset = null, uint? delayMs = null, float? rotation = null,
        byte extraFlags = 0)
    {
        byte flags = (byte)((extraFlags & 0x90) | (miscAnimated ? 0x01 : 0));
        if (coords is not null) flags |= 0x02;
        else
        {
            if (entityId is null) flags |= 0x08;
            if (offset is not null) flags |= 0x04;
        }
        if (delayMs is not null) flags |= 0x20;
        if (rotation is not null) flags |= 0x40;
        var w = new LoginWriter().U16(MiscObjectSpawnId).U8(flags).U16(tableHash16);
        if (coords is { } c) w.U32((uint)c.X).U32((uint)c.Y);
        else
        {
            if (entityId is { } id) w.U32(id);
            if (offset is { } o) w.U16((ushort)o.X).U16((ushort)o.Y);
        }
        if (delayMs is { } d) w.U32(d);
        if (rotation is { } r) w.U32(BitConverter.SingleToUInt32Bits(r));
        return w.ToArray();
    }

    /// <summary>
    /// S→C 0x02d9 <c>EntityVariantDelta</c> (class <c>0x1435e6928</c>, reader <c>0x1421b8d30</c>, writer
    /// <c>0x1421b8aa0</c>, variant dispatch table <c>0x1435e6c78</c>, dispatcher case 0xf0): u8 flag, CompactUInt
    /// count, then count entries of u32 BE entityId, u16 BE <c>(kind &amp; 0x7fff) | (hasVariant ? 0x8000 : 0)</c>,
    /// optional <c>i32 BE x, i32 BE y</c> when <c>(kind &amp; 0x7fff) != 0</c>, and optional tagged raw-LE variant
    /// (tag 0/2 = u16 LE, tag 1 = u32 LE).
    /// </summary>
    public static byte[] EntityVariantDelta(byte flag, IReadOnlyList<EntityVariantDeltaEntry> entries)
    {
        var w = new LoginWriter().U16(EntityVariantDeltaId).U8(flag);
        InstanceProtocol.CompactUInt(w, (uint)entries.Count);
        foreach (var entry in entries)
        {
            ushort kind = (ushort)(entry.Kind & 0x7fff);
            ushort raw = (ushort)(kind | (entry.Variant is not null ? 0x8000 : 0));
            w.U32(entry.EntityId).U16(raw);
            if (kind != 0)
            {
                var pos = entry.Position ?? default;
                w.U32((uint)pos.X).U32((uint)pos.Y);
            }
            if (entry.Variant is { } v)
            {
                w.U8(v.Tag);
                switch (v.Tag)
                {
                    case 0:
                    case 2:
                        w.U8((byte)v.Value).U8((byte)(v.Value >> 8));
                        break;
                    case 1:
                        w.RawU32(v.Value);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(entries), v.Tag, "S→C 0x02d9 variant tag must be 0, 1, or 2");
                }
            }
        }
        return w.ToArray();
    }

    /// <summary>S→C 0x2aa (class 0x1431767e8, read 0x140911270): u32 BE, the character's gold. The instance dispatcher (case
    /// 0xe2, 0x142154531) stores it at session +0xc40c (the inventory's and the gold respec's amount) and plays
    /// Gold_Spend.ogg when it drops.</summary>
    public static byte[] Gold(uint amount) => new LoginWriter().U16(GoldId).U32(amount).ToArray();

    /// <summary>
    /// S→C 0x278 (19 bytes, class 0x1435e6f80, read 0x1421b5640, dispatcher case 0xd0 at 0x14215a675 →
    /// InGameUI::vtable[+0xb00] 0x140d7a560): floating world/entity popup icon with signed amount.
    /// Layout: u16 BE id, i32 BE gridX, i32 BE gridY, u32 BE entityId (0 anchors to the world cell; non-zero follows
    /// that entity and merges mergeable popups within the row's merge window via 0x140cb2660), u8 1-based
    /// <c>WorldPopupIconTypes</c> row (0x140cb1478 decrements by 1; e.g. 4 = row 3 <c>GoldCoin</c>), i32 BE amount.
    /// </summary>
    public static byte[] WorldPopupIcon(int gridX, int gridY, uint entityId, byte iconType, int amount) =>
        new LoginWriter().U16(WorldPopupIconId).U32((uint)gridX).U32((uint)gridY).U32(entityId).U8(iconType).U32((uint)amount).ToArray();

    /// <summary>The player's Inventories component again (0x2bc): what its model wears after an equipment change.</summary>
    public static byte[] PlayerEquipmentUpdate(uint playerId, IReadOnlyList<VisibleItem> equipped)
    {
        var w = new BlobWriter();
        PlayerObject.WriteInventories(w, equipped);
        return ComponentUpdate(playerId, PlayerObject.InventoriesComponentIndex, w.ToArray());
    }

    /// <summary>A monster's Inventories component again (0x2bc), or null when it wears nothing. The client picks an
    /// actor's stance (its animation set, 0x141e9da30) when its equipment changes, never at its creation: a Rogue Exile
    /// with a bow, created wearing it, stood and attacked in the unarmed stance with the arrow showing in its hand.</summary>
    public static byte[]? MonsterEquipmentUpdate(uint id, MonsterObject monster)
    {
        int index = monster.Components.ToList().IndexOf("Inventories");
        if (index < 0 || monster.Equipped is not { Count: > 0 } equipped) return null;
        var w = new BlobWriter();
        PlayerObject.WriteInventories(w, equipped);
        return ComponentUpdate(id, (byte)index, w.ToArray());
    }

    public static byte[] StatsUpdate(uint entityId, IReadOnlyList<(uint Stat, int Value)> stats)
    {
        var w = new LoginWriter().U16(StatsUpdateId).U32(entityId).U32(0).U16(0);
        InstanceProtocol.CompactUInt(w, (uint)stats.Count);
        foreach (var (stat, value) in stats)
        {
            InstanceProtocol.CompactUInt(w, stat);
            InstanceProtocol.CompactInt(w, value);
        }
        return w.ToArray();
    }
}

public static partial class InstanceInventories
{
    /// <summary>0xc0 inventory flags (reader 0x1421fb650 → Inventory constructor 0x1421f45a0).</summary>
    public const byte FlagSingleItem = 0x01;
    public const byte FlagEquipment = 0x02;
    /// <summary>Account-scoped inventory (Inventories.dat column 6, stored at Inventory+0x14a).</summary>
    public const byte FlagAccount = 0x04;
    /// <summary>Followed immediately by a raw little-endian u64 sub-tab key (Inventory+0x158, e.g. Map/Unique sub-tabs).</summary>
    public const byte FlagSubTabKey = 0x08;
    /// <summary>Followed before item count by 4 × u32 BE blocked-cell rect (left, top, right, bottom → 0x1421f4930).</summary>
    public const byte FlagBlockedRect = 0x10;
    /// <summary>Non-writable / remove-only inventory (Inventory+0x160; matches 0xc2 notWritable).</summary>
    public const byte FlagNotWritable = 0x20;
    /// <summary>Excluded from client item scans (Inventory+0x161; matches 0xc2 skipScans, e.g. 0x61 inactive weapon swap).</summary>
    public const byte FlagSkipScans = 0x40;

    /// <summary>One Inventories.dat row the player starts with: row index (the manager's type slot), the row's InventoryType
    /// enum (first u32) and its grid size.</summary>
    public readonly record struct Slot(byte Row, byte Kind, byte Width, byte Height)
    {
        /// <summary>Holds one item, drawn as a single box (equipment, the cursor): Inventories.dat column 3, sent as flag bit 0
        /// (+0x148). Without it an equipment slot is drawn as a grid of cells.</summary>
        public bool SingleItem => Array.IndexOf(SingleItemRows, Row) >= 0;

        /// <summary>The character's own fixed slots (equipment and the flask bar): Inventories.dat column 4, sent as flag
        /// bit 1 (+0x149). With it the client checks what goes in: the slot's item classes (a wand is red over the body
        /// armour slot) and the item's attribute requirements against the attributes the Player component caches
        /// (0x141e869c0; see Program.SendPlayer for why they must arrive as a stats update).</summary>
        public bool Equipment => Array.IndexOf(EquipmentRows, Row) >= 0;

        /// <summary>Account-scoped inventory: Inventories.dat column 6, sent as flag bit 2 (0x04, +0x14a).</summary>
        public bool Account => Array.IndexOf(AccountRows, Row) >= 0;

        public byte Flags => (byte)((SingleItem ? FlagSingleItem : 0) | (Equipment ? FlagEquipment : 0) | (Account ? FlagAccount : 0));
    }

    /// <summary>The Inventories.dat rows whose column 4 is set (3.29.3b).</summary>
    static readonly byte[] EquipmentRows = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 54, 78, 102];

    /// <summary>The Inventories.dat rows whose column 3 is set (3.29.3b).</summary>
    static readonly byte[] SingleItemRows =
        [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 15, 16, 17, 18, 19, 20, 21, 22, 27, 28, 31, 33, 35, 37, 41, 42, 43, 44, 54, 55,
         66, 67, 71, 74, 78, 81, 82, 93, 98, 100, 102, 103, 105, 109, 111];

    /// <summary>The Inventories.dat rows whose column 6 is set (3.29.3c/d): account-scoped inventories (flag 0x04).</summary>
    static readonly byte[] AccountRows =
        [39, 40, 45, 46, 47, 48, 49, 50, 51, 52, 53, 56, 58, 59, 60, 61, 62, 69, 73, 75, 77, 85, 86, 87, 88, 89, 90, 91,
         92, 93, 94, 95, 96, 97, 101, 104, 107, 108, 110, 111, 112, 115, 116];

    public const byte CursorRow = 12;

    /// <summary>Every Inventories.dat row of 3.29.3b (117, dumped from Data/Inventories.datc64): kind = the row's first
    /// u32, width = second u32, height = byte 10 after the Id. The client looks inventories up by row from many UI places
    /// (409 call sites of 0x141d65830 across ~50 rows), so an empty inventory is registered for every row.</summary>
    public static readonly Slot[] PlayerDefaults =
    [
        new(0, 0x00, 12, 5), new(1, 0x01, 2, 3), new(2, 0x02, 2, 4), new(3, 0x03, 2, 4), new(4, 0x04, 2, 2), new(5, 0x05, 1, 1),
        new(6, 0x06, 1, 1), new(7, 0x06, 1, 1), new(8, 0x07, 2, 2), new(9, 0x08, 2, 2), new(10, 0x09, 2, 1), new(11, 0x0a, 5, 2),
        new(12, 0x0b, 4, 4), new(13, 0x0c, 3, 2), new(14, 0x02, 2, 4), new(15, 0x03, 2, 4), new(16, 0x0f, 2, 4), new(17, 0x0f, 2, 4),
        new(18, 0x0f, 2, 4), new(19, 0x0f, 2, 4), new(20, 0x0f, 2, 4), new(21, 0x0f, 2, 4), new(22, 0x0f, 2, 4), new(23, 0x0d, 60, 1),
        new(24, 0x0e, 10, 4), new(25, 0x0c, 6, 1), new(26, 0x11, 1, 1), new(27, 0x0f, 4, 8), new(28, 0x0f, 2, 4), new(29, 0x0f, 5, 1),
        new(30, 0x10, 3, 1), new(31, 0x0f, 2, 4), new(32, 0x0f, 2, 5), new(33, 0x0f, 2, 4), new(34, 0x0f, 6, 4), new(35, 0x0f, 2, 4),
        new(36, 0x0f, 4, 1), new(37, 0x0f, 2, 4), new(38, 0x0f, 5, 1), new(39, 0x1c, 4, 1), new(40, 0x1c, 4, 1), new(41, 0x0f, 1, 1),
        new(42, 0x0f, 2, 4), new(43, 0x0f, 2, 4), new(44, 0x0f, 1, 1), new(45, 0x22, 7, 2), new(46, 0x22, 7, 2), new(47, 0x22, 7, 2),
        new(48, 0x22, 7, 2), new(49, 0x22, 7, 2), new(50, 0x22, 7, 2), new(51, 0x22, 7, 2), new(52, 0x22, 7, 2), new(53, 0x22, 7, 2),
        new(54, 0x23, 1, 1), new(55, 0x0f, 1, 1), new(56, 0x24, 107, 12), new(57, 0x25, 100, 4), new(58, 0x0c, 3, 2), new(59, 0x0c, 3, 2),
        new(60, 0x0c, 3, 2), new(61, 0x0c, 3, 2), new(62, 0x3d, 4, 5), new(63, 0x2a, 5, 5), new(64, 0x2b, 3, 1), new(65, 0x0c, 64, 5),
        new(66, 0x2c, 2, 4), new(67, 0x29, 1, 1), new(68, 0x29, 5, 5), new(69, 0x1d, 14, 9), new(70, 0x2d, 6, 5), new(71, 0x0f, 1, 1),
        new(72, 0x30, 6, 2), new(73, 0x31, 37, 10), new(74, 0x32, 1, 1), new(75, 0x0c, 5, 1), new(76, 0x34, 5, 4), new(77, 0x35, 12, 12),
        new(78, 0x36, 1, 2), new(79, 0x29, 2, 4), new(80, 0x29, 2, 4), new(81, 0x29, 1, 1), new(82, 0x37, 1, 1), new(83, 0x0f, 6, 4),
        new(84, 0x00, 4, 5), new(85, 0x38, 6, 5), new(86, 0x0c, 11, 1), new(87, 0x39, 12, 10), new(88, 0x3a, 12, 3), new(89, 0x3b, 6, 7),
        new(90, 0x3b, 6, 7), new(91, 0x3b, 6, 7), new(92, 0x0f, 8, 4), new(93, 0x0f, 4, 4), new(94, 0x0c, 3, 2), new(95, 0x3c, 17, 4),
        new(96, 0x3c, 17, 4), new(97, 0x3c, 17, 4), new(98, 0x11, 1, 2), new(99, 0x11, 1, 1), new(100, 0x11, 1, 2), new(101, 0x3f, 24, 12),
        new(102, 0x06, 1, 1), new(103, 0x0f, 1, 1), new(104, 0x0f, 120, 1), new(105, 0x0f, 2, 4), new(106, 0x0f, 8, 4), new(107, 0x3c, 17, 4),
        new(108, 0x0f, 10, 4), new(109, 0x0f, 1, 1), new(110, 0x0f, 4, 1), new(111, 0x0f, 1, 1), new(112, 0x44, 12, 79), new(113, 0x41, 12, 5),
        new(114, 0x45, 12, 40), new(115, 0x46, 3, 1), new(116, 0x46, 6, 1),
    ];

    /// <summary>
    /// S→C 0xc0 (dispatcher case 0x35, class 0x1431b4368, write 0x140b178b0): add an inventory. u8 manager
    /// (0x1421713e0: 0 = the player's, at instance+0xc890), u32 inventory id, inventory object (0x1421fb3d0 / reader
    /// 0x1421fb650: u8 kind +0x140, u8 Inventories.dat row +0x144, u8 width, u8 height, u8 flags, optional raw u64 LE
    /// subTabKey when bit 3 set, optional 4 × u32 BE blocked rect when bit 4 set, compact-int item count),
    /// u8 +0x28, u8 +0x29 (unused: no reader, GGG sends 0). Flags: bit 0 <see cref="FlagSingleItem"/>, bit 1
    /// <see cref="FlagEquipment"/>, bit 2 <see cref="FlagAccount"/>, bit 3 <see cref="FlagSubTabKey"/>, bit 4
    /// <see cref="FlagBlockedRect"/>, bit 5 <see cref="FlagNotWritable"/>, bit 6 <see cref="FlagSkipScans"/>.
    /// 0x141d65c80 files the id under its row; UI such as the flask bar looks it up by row (row 11).
    /// Each item (0x1421fc010): u32 id, u8 x, u8 y, the item (<see cref="Item.Wire"/>).
    /// </summary>
    public static byte[] AddInventory(uint inventoryId, Slot slot, byte manager = 0, IReadOnlyList<InventoryItem>? items = null,
        byte? flags = null) =>
        AddInventory(inventoryId, slot, manager, items, flags, subTabKey: null, blockedRect: null);

    /// <summary>Overload supporting <see cref="FlagSubTabKey"/> (raw u64 LE sub-tab key) and
    /// <see cref="FlagBlockedRect"/> (4 × u32 BE blocked-cell rect).</summary>
    public static byte[] AddInventory(uint inventoryId, Slot slot, byte manager, IReadOnlyList<InventoryItem>? items,
        byte? flags, ulong? subTabKey, (uint Left, uint Top, uint Right, uint Bottom)? blockedRect = null)
    {
        byte wireFlags = flags ?? slot.Flags;
        if (subTabKey.HasValue) wireFlags |= FlagSubTabKey; else wireFlags &= unchecked((byte)~FlagSubTabKey);
        if (blockedRect.HasValue) wireFlags |= FlagBlockedRect; else wireFlags &= unchecked((byte)~FlagBlockedRect);
        var w = new LoginWriter().U16(InstanceEntities.AddInventoryId).U8(manager).U32(inventoryId)
            .U8(slot.Kind).U8(slot.Row).U8(slot.Width).U8(slot.Height).U8(wireFlags);
        if (subTabKey is ulong key) w.RawU64(key);
        if (blockedRect is var (left, top, right, bottom)) w.U32(left).U32(top).U32(right).U32(bottom);
        InstanceProtocol.CompactUInt(w, (uint)(items?.Count ?? 0));
        foreach (var it in items ?? []) w.U32(it.Id).U8(it.X).U8(it.Y).Bytes(InstanceItems.InInventory(it.Item, inventoryId, manager).Wire());
        return w.U8(0).U8(0).ToArray();
    }

    /// <summary>S→C 0xc1 (dispatcher case 0x36, 0x141d65d90 → 0x141d65a40, class 0x1435cb2d0): remove an inventory the
    /// client has: u8 manager, u32 inventory id. Used to unload stash tabs the panel no longer shows.</summary>
    public static byte[] RemoveInventory(uint inventoryId, byte manager = 0) =>
        new LoginWriter().U16(RemoveInventoryId).U8(manager).U32(inventoryId).ToArray();

    public const ushort RemoveInventoryId = 0xc1, InventoryPermissionsId = 0xc2;

    /// <summary>
    /// S→C 0xc2 (class 0x1435e7560, read 0x1421aa500; dispatcher 0x142154016 → 0x141d65da0): marks an inventory
    /// non-writable (<c>+0x160</c>, remove-only) and/or excluded from item scans (<c>+0x161</c>). u8 manager,
    /// u32 BE inventory id, u8 notWritable, u8 skipScans (9 bytes total).
    /// </summary>
    public static byte[] InventoryPermissions(uint inventoryId, bool notWritable, bool skipScans = false, byte manager = 0) =>
        new LoginWriter().U16(InventoryPermissionsId).U8(manager).U32(inventoryId)
            .U8((byte)(notWritable ? 1 : 0)).U8((byte)(skipScans ? 1 : 0)).ToArray();
}

/// <summary>
/// An area transition (exit) object, `Metadata/MiscellaneousObjects/AreaTransition`: the clickable exit to another area,
/// with its minimap icon. AreaTransition.ot components: Positioned, BaseEvents (server only), Animated, AreaTransition,
/// Stats, ObjectMagicProperties, MinimapIcon, InteractionAction (+ client Render, Targetable).
/// <para>Component deserializers (vtable +0x88, found from the components' static initializers → pool → factory):
/// AreaTransition `0x141e5fdc0`: u8 flags (low nibble +0xb2 state, bit4 +0xb5, bit5 +0xb6, bit6 +0xb7, bit7 → extra record
/// `0x141e67390`), then the destination `0x141e66a30`, a std::variant read as u8 index + value (0 → u16, 1 → u32,
/// 2 → u16). Index 2 is a WorldAreas.HASH16 (`0x141e603b0` resolves it with `0x1422e02b0`, the 0x14/0x1d area lookup).
/// MinimapIcon slot 20 `0x141e75c60`: u8 flags (bit0 → u16 icon override, bit3 → variant). ObjectMagicProperties slot 20
/// `0x141e7e080`: u8 flags (bit1 → u16 key, bit2 → string …). InteractionAction `0x141e218a0`: u8 flags (bit2 → u8 [+ u16]).
/// Stats as the player's comp1 (`0x1421c98b0`).</para>
/// </summary>
public sealed record AreaTransitionObject(int GridX, int GridY, ushort DestinationHash16, string? Model = null, int Index = 0,
    float Rotation = 0, float? Height = null, string Type = AreaTransitionObject.MetadataPath)
{
    public const string MetadataPath = "Metadata/MiscellaneousObjects/AreaTransition";

    public bool Flipped { get; init; }
    public float Scale { get; init; } = 1;

    /// <summary>Set for a transition that leads within its own area (a map's boss arena gate): where it takes the player.
    /// Server side only; the blob names the area itself as the destination.</summary>
    public (int X, int Y)? TeleportTo { get; init; }
    /// <summary>The server-side N of the generated layout's teleportN exit.</summary>
    public int? TeleportNumber { get; init; }

    /// <summary>The tile object's own type when it was created as a plain AreaTransition (a quest exit such as
    /// Metadata/QuestObjects/Act4/AscentTransition, see AreaTransitionCatalog.Resolve): quest rules and NPC scripts name it.
    /// Server side only.</summary>
    public string? SourceType { get; init; }
    /// <summary>The module whose quest tables changed this exit of the shared layout, or null: an exit that stands only where
    /// those tables run (a quest-gated disabled entrance, a quest portal, an exit's version a quest swaps in), or with
    /// <see cref="QuestReplaced"/> one that stands only where they do not (the layout's own exit a quest replaced).
    /// Server side only.</summary>
    public string? QuestSource { get; init; }
    public bool QuestReplaced { get; init; }

    /// <summary>The N of the "entranceN" this exit was placed for: it leads to the area's N-th connection (a Labyrinth
    /// room's N-th neighbour in the day's layout). Server side only.</summary>
    public int? Entrance { get; init; }

    /// <summary>The layout disables this exit (its graph's "entranceNdisabled" / "teleportNdisabled") and it was created
    /// open for a script to gate (Izaro's arena's ways out until he falls). Server side only.</summary>
    public bool LayoutDisabled { get; init; }

    /// <summary>The ExtraTerrainFeatures row whose sub-area this gate links to its map (HarvestEncounter's Sacred Grove), or
    /// null. Server side only.</summary>
    public string? Feature { get; init; }

    /// <summary>Whether the exit stands in a town. Only then does the client read the compact int (<see cref="Index"/>)
    /// after the destination: 0x141e5fdc0 reads it when the state is 0 and the byte at +0x14 of the current area's
    /// WorldAreas row (entity +8 → world +0x78 → +0xb0) is set, which is IsTown; the server-side writer 0x141e5fcf0
    /// has the same condition. Elsewhere the byte was left over at the blob's end.</summary>
    public bool InTown { get; init; }

    /// <summary>The transition type, the low nibble of the component's flags (+0xb2; names in table 0x1435afbf0): 0
    /// Normal, 1 Teleport (a gate within the area), 2 SideArea, 3 SideAreaReturn, 4 LastTownReturn, 5 Labyrinth, 6
    /// Menagerie, 7 SynthesisVoid, 8 Respawn.</summary>
    public byte Kind { get; init; }

    /// <summary>A ClientStrings HASH32 to show as the label instead of the destination area's name (destination variant 1,
    /// resolved by 0x1424fe990): a gate's "teleportN-&lt;key&gt;", e.g. BrutusAreaName "The Warden's Quarters".</summary>
    public uint? Label { get; init; }

    /// <summary>For explicitly created exits whose object type ends in Transitionable. One-based (0 is invalid on the client).</summary>
    public byte? TransitionState { get; init; }

    /// <summary>Optional <c>MinimapIcons.dat</c> 1-based icon override (<c>MinimapIcon</c> flags bit 0 + u16 LE); 0 leaves the
    /// type's own icon.</summary>
    public ushort MinimapIcon { get; init; }

    /// <summary>InteractionAction component's byte: 0 closed / 1 open (0x141e218a0). Only written for types that carry the
    /// component.</summary>
    public byte InteractionState { get; init; }

    /// <summary>Object flags bit 0x02: wake the object on creation (0x00 closed / 0x02 open, FUN_141ec4a40.c:63).</summary>
    public bool Wake { get; init; }

    /// <summary>The exact wire component list for types whose order differs from <see cref="ComponentOrder"/> (a
    /// Transitionable tail, or MalachaiDeathPortal's order). Null keeps the standard order.</summary>
    public IReadOnlyList<string>? Components { get; init => field = value is null ? null : [.. value]; }

    /// <summary>Optional trailing StateMachine component (reader 0x141e42430; 00 00 for zero shared states and timers).</summary>
    public StateMachineData? StateMachine { get; init; }

    /// <summary>Components that read data, in the order the client deserializes them for this type (traced live
    /// 2026-10-16: Positioned, BaseEvents (no data), Animated, AreaTransition (live vtable 0x143479f98), Stats,
    /// ObjectMagicProperties, MinimapIcon, InteractionAction, then two components the loop does not reach).</summary>
    public static readonly string[] ComponentOrder =
        ["Positioned", "Animated", "AreaTransition", "Stats", "ObjectMagicProperties", "MinimapIcon", "InteractionAction"];

    /// <summary>Whether a type with these components (BaseEvents and ControlZone read nothing) can use this blob.
    /// The standard order is always accepted; <paramref name="allowTransitionable"/> accepts the same order followed by
    /// the trailing <c>Transitionable</c> of the quest transition subtypes (AscentTransition, MineEntranceTransition,
    /// RaptureTransition, CoreTransition, PortalDeviceTransition, SouthBeachTownEntrance, …). <paramref name="allowCustomOrder"/>
    /// additionally accepts a known component set in the client's own order (MalachaiDeathPortal:
    /// Positioned, InteractionAction, Animated, AreaTransition, Transitionable, MinimapIcon).</summary>
    static readonly string[] DeathPortalComponentOrder =
        ["Positioned", "InteractionAction", "Animated", "AreaTransition", "Transitionable", "MinimapIcon"];

    /// <summary>Transitionable states are one-based; the high bit is not a state (0x82 normalizes to 2, 0x80 to 1).</summary>
    public static byte NormalizeTransitionState(byte? state)
    {
        byte s = (byte)((state ?? 1) & 0x7f);
        return s == 0 ? (byte)1 : s;
    }

    public static bool CanSerialize(IEnumerable<string> components) => CanSerialize(components, false, false, true);

    public static bool CanSerialize(IEnumerable<string> components, bool allowTransitionable = false, bool allowCustomOrder = false) =>
        CanSerialize(components, allowTransitionable, allowCustomOrder, true);

    public static bool CanSerialize(IEnumerable<string> components, bool allowTransitionable, bool allowCustomOrder, bool haveStateMachine)
    {
        int n = 0;
        bool matchesOrder = true;
        bool matchesDeath = allowCustomOrder;
        string? extra = null;
        int orderLen = ComponentOrder.Length;
        int deathLen = DeathPortalComponentOrder.Length;
        foreach (string c in components)
        {
            if (c is "BaseEvents" or "ControlZone") continue;
            if (n < orderLen)
            {
                if (matchesOrder && !string.Equals(c, ComponentOrder[n], StringComparison.Ordinal)) matchesOrder = false;
            }
            else if (n == orderLen)
            {
                extra = c;
            }
            else
            {
                matchesOrder = false;
            }
            if (matchesDeath && (n >= deathLen || !string.Equals(c, DeathPortalComponentOrder[n], StringComparison.Ordinal)))
                matchesDeath = false;
            n++;
            if (!matchesOrder && !matchesDeath) return false;
        }
        if (matchesOrder)
        {
            if (n == orderLen) return true;
            if (n == orderLen + 1)
                return (haveStateMachine && extra == "StateMachine") || (allowTransitionable && extra == "Transitionable");
        }
        return matchesDeath && n == deathLen;
    }

    public byte[] Blob() => Blob(default);

    /// <summary>The serialized ObjectMagicProperties of this instance's transition, if present.</summary>
    public byte[] Blob(ReadOnlySpan<byte> magicProperties, bool allowCurrency = false) =>
        Blob(magicProperties, allowCurrency, false);

    /// <summary>The serialized ObjectMagicProperties of this instance's transition, if present. <paramref
    /// name="disabled"/> sets the AreaTransition flags' bit 4 (+0xb5): the client keeps the model but drops the label
    /// and the click (0x14166eaa0 turns the Targetable component off) and draws no map icon for it
    /// (0x142191200).</summary>
    public byte[] Blob(ReadOnlySpan<byte> magicProperties, bool allowCurrency, bool disabled)
    {
        var w = new BlobWriter();
        w.U8(Wake ? (byte)0x02 : (byte)0); // object flags (0x02 wakes on create)
        w.U8(0);            // base data entry count
        bool explicitComponents = Components is { Count: > 0 };
        if (explicitComponents && !CanSerialize(Components!, allowTransitionable: true, allowCustomOrder: true, haveStateMachine: StateMachine is not null))
            throw new ArgumentException($"unsupported area transition components: {string.Join(", ", Components!)}");
        IReadOnlyList<string> order = explicitComponents ? Components! : ComponentOrder;
        foreach (string c in order)
        {
            switch (c)
            {
                case "BaseEvents":
                case "ControlZone":
                    break;
                // the float after x, y is stored at +0x29c: the object's rotation (radians), which turns its model.
                // flags0 bit2: a fixed height, i32 +0x290 (−z / 7.8125, 0x7fffffff = none; world z points down) and the float
                // world z +0x2b4, used instead of the terrain height (0x141e38b40). Tile objects need it: their .tmd
                // record has its own z.
                case "Positioned":
                    w.Positioned(GridX, GridY, Rotation, scale: Scale,
                        fixedHeight: Height is float z ? BlobWriter.FixedHeight(z) : null,
                        flags0: Flipped ? (byte)0x01 : (byte)0);
                    break;
                // Animated (0x141e5afd0): bit0 + a u32-counted UTF-16 .ao path (anything else throws "Filename must
                // end with .ao"): the area transition's model, the white surface highlighted on hover. For a tile object it is the
                // client's virtual "<.tdt folder>/<.tmd record name>.ao" around the record's fixed mesh.
                case "Animated": if (Model is null) w.U8(0); else w.U8(1).WStr32(Model); break;
                // the type (0 normal, 1 teleport), the destination (variant 2 = HASH16, or variant 1 = a ClientStrings
                // HASH32 label), then for type 0 in a town (InTown) the compact int +0xa4, which nothing but the
                // component's debug dump reads (Agents/docs/protocol/08-area-transitions.md §2, §8).
                case "AreaTransition":
                    // 3.29.3d: bit 5 becomes +0xb6 (0x141e5fe23). The 0x74/0x79 cursor checks it at 0x14011c5a6.
                    w.U8((byte)((Kind & 0xf) | (disabled ? 0x10 : 0) | (allowCurrency ? 0x20 : 0)));
                    if (Label is uint label) w.U8(1).U32(label); else w.U8(2).U16(DestinationHash16);
                    if (InTown && Kind == 0) w.CompactI(Index);
                    break;
                case "Stats": w.U8(0).U32(0).U32(0).U8(0); break;
                // base magic properties first (0x142208700: u16 flags, rarity = low 3 bits; u8 +0x7a; sections behind
                // flag bits 0x10/0x40/0x200/0x400/0x800 and, with bit3, 0x80/0x100/0x20), then the component's u8 flags.
                case "ObjectMagicProperties":
                    if (magicProperties.IsEmpty) w.U16(0).U8(0).U8(0);
                    else w.Bytes(magicProperties);
                    break;
                case "MinimapIcon":
                    if (MinimapIcon > 0) w.U8(0x01).U16(MinimapIcon); else w.U8(0);
                    break;
                case "InteractionAction": w.U8((byte)(InteractionState & ~0x04)); break;
                case "StateMachine": StateMachine!.Write(w); break;
                case "Transitionable":
                    w.U8(NormalizeTransitionState(TransitionState));
                    break;
            }
        }
        // Implicit Transitionable/StateMachine tails belong strictly to legacy callers without an explicit component list.
        if (!explicitComponents)
        {
            if (TransitionState is byte state) w.U8(NormalizeTransitionState(state));
            StateMachine?.Write(w);
        }
        w.U8(0);            // tasks
        return w.ToArray();
    }
}

/// <summary>
/// A monster: a 0x2bb object whose type is a MonsterVarieties row. The client's object-type register files every
/// MonsterVarieties row (0x31a bytes) under its Id with the row's BaseMonsterTypeIndex (+0x48) as the .ot (an .ot file
/// under the Id itself wins: KitavaFinal is built from kitavafinal.ot, not its base Kitava1; Gateway MonsterCatalog), but a monster
/// also needs a level: the server registers "&lt;Id&gt;@&lt;level&gt;" with S→C 0x20 (<see cref="InstanceEntities.MonsterTypes"/>)
/// and the 0x2bb type is <c>ObjectTypeHash(TypePath(Id, level))</c>. The components come from the .ot chain
/// (`Metadata/Monsters/Monster`: Positioned, Stats, ObjectMagicProperties, BaseEvents, Pathfinding, Buffs, Life,
/// Animated, Inventories, Actor, Monster, then whatever the type adds).
/// <para>Every component that reads is one the player or the area transition already uses; Monster itself (vtable 0x1435b33d8),
/// BaseEvents and Pathfinding read nothing. Actor reads its two conditional bytes only when the current life (Life pool
/// +0x30, read just before) is below 1, so a living monster has the player's 17 bytes. Positioned's 8-byte prefix belongs
/// to types with a Sector component, which monsters lack.</para>
/// </summary>
public sealed record MonsterObject(int GridX, int GridY, uint Life, IReadOnlyList<string> Components, string? AnimatedObject = null,
    MonsterRarity Rarity = MonsterRarity.Normal, string? Name = null, StateMachineData? StateMachine = null, byte TransitionState = 1,
    ushort Team = 1, IReadOnlyList<GrantedSkill>? Skills = null, IReadOnlyList<(uint Key, int Value)>? Stats = null)
{
    // An instance keeps its monsters' records for the clients that come later: their lists are the record's own (Owned).
    public IReadOnlyList<string> Components { get; init => field = Owned.List(value); } = Owned.List(Components);
    public IReadOnlyList<GrantedSkill>? Skills { get; init => field = Owned.List(value); } = Owned.List(Skills);
    public IReadOnlyList<(uint Key, int Value)>? Stats { get; init => field = Owned.List(value); } = Owned.List(Stats);

    /// <summary>The type's .ot chain (object-types.json), for lineage-gated extras in <see cref="CanSerialize"/>:
    /// empty when the caller does not know it, in which case no lineage-gated extra is allowed.</summary>
    public IReadOnlyList<string> Chain { get; init; } = [];

    /// <summary>Resolved source flags; absent metadata conservatively writes zero.</summary>
    public MonsterLifeData? LifeData { get; init; }
    /// <summary>The Buffs component's bytes (count first, <see cref="InstanceEntities.CreateBuff"/>); null writes none.</summary>
    public byte[]? CreateBuffs { get; init; }
    /// <summary>The current Energy Shield wire snapshot; the authoritative owned-minion value remains its server double.</summary>
    public uint EnergyShield { get; init; }
    /// <summary>The monster's mana pool value written into the Life component (0 by default for existing Core tests;
    /// retail monsters carry non-zero mana).</summary>
    public uint Mana { get; init; }
    /// <summary>Trailing f32 at Stats +0x2c and byte at +0x30 (retail sends 3.0f and 1; defaults stay 0 for existing Core tests).</summary>
    public float StatsTrailingFloat { get; init; }
    public byte StatsTrailingFlag { get; init; }
    public IReadOnlyList<VisibleItem>? Equipped { get; init => field = Owned.List(value); }
    /// <summary>The blob's base data entries (key, kind byte, u32 value); none for an ordinary monster. A raised zombie's create
    /// carries <see cref="OwnerKey"/> (the player's object id), <see cref="SourceKey"/> and <see cref="SelfKey"/> (its own).</summary>
    public IReadOnlyList<(uint Key, byte Kind, uint Value)> BaseData { get; init => field = Owned.List(value); } = [];
    /// <summary>Typed script variables available during construction, following the entity references in BaseData.</summary>
    public IReadOnlyList<EntityVariable> Variables { get; init => field = Owned.List(value); } = [];
    /// <summary><see cref="SourceKey"/>: the object it came from (a raised zombie's corpse).</summary>
    public const uint OwnerKey = 0x9cfcf040, SelfKey = 0x3aac50b3, SourceKey = 0x79c80077;

    /// <summary>The blob's first byte. An official raised zombie carries 0x02 with its base data (the flag wakes it in its create); ordinary monsters 0.</summary>
    public byte ObjectFlags { get; init; }

    /// <summary>A monster with an NPC component can become a quest speaker after a scripted encounter.</summary>
    public bool HasDialogue { get; init; }
    /// <summary>The NPC component's second byte (+0x21): 0xff when no component must be alive, as on a boss that speaks; 1 on a
    /// mercenary that waits to be talked to.</summary>
    public byte NpcFlags { get; init; } = 0xff;
    /// <summary>InteractionAction's flags byte (0x141e218a0): 0 for an ordinary monster; 1 lets the client click it, as on a
    /// mercenary that waits for its duel. Bit 2 adds fields this blob does not write and is left out.</summary>
    public byte InteractionFlags { get; init; }
    /// <summary>The Mercenary component, which every Mercenaries variety reads: one u16, the HASH16 of the MercenaryBuilds row the
    /// client shows the mercenary as.</summary>
    public ushort MercenaryBuild { get; init; }
    /// <summary>Optional <c>MinimapIcons.dat</c> 1-based override (<c>MinimapIcon</c> flags bit 0 + u16 LE); 0 leaves the
    /// type's default icon unset.</summary>
    public ushort MinimapIcon { get; init; }
    /// <summary>Writes <c>MinimapIcon</c> flags <c>0x06</c> (override + hidden) at creation so the client shows no icon.</summary>
    public bool HideMinimapIcon { get; init; }
    /// <summary>The Actor's native stance byte, retained in an instance's creation snapshot.</summary>
    public byte ActorStance { get; init; }
    /// <summary>Clip index within <see cref="PlayerObject.DeadPoseAnimation"/> when created dead (<c>Life == 0</c>).</summary>
    public byte DeadPoseClip { get; init; }
    /// <summary>The Actor animation seed (0x142199562 -> +0x21c); varies unseeded clip selection across identical pack
    /// monsters (0x141e9f579). Defaults to 0 so unconfigured fixtures keep the legacy blob.</summary>
    public ushort AnimationSeed { get; init; }

    /// <summary>Facing in radians (Positioned +0x29c), native <c>Positioned</c> convention <c>atan2(dx, -dy)</c>
    /// (0 faces north/−Y, +π/2 faces east/+X); the create blobs of the Mystic Fetishes carry 5.236, 1.047 and 3.142.</summary>
    public float Rotation { get; init; }
    public float Scale { get; init; } = 1;
    /// <summary>Optional fixed-height pair (<see cref="BlobWriter.FixedHeight"/>) for airborne/elevated monsters;
    /// <c>null</c> follows terrain.</summary>
    public (int I, float F)? FixedHeight
    {
        get;
        init
        {
            if (value is { } h && (!float.IsFinite(h.F) || h.F is < MinWorldZ or > MaxWorldZ || BlobWriter.FixedHeight(h.F) != h))
                throw new ArgumentOutOfRangeException(nameof(FixedHeight));
            field = value;
        }
    }

    public const float MinWorldZ = -100_000f;
    public const float MaxWorldZ = 100_000f;

    /// <summary>Activate the model's TriggerableBlockage hull while the actor is alive.</summary>
    public bool TerrainBlocked { get; init; }

    /// <summary>The action the client creates the monster running (Actor f0 0x04, <see cref="ActorAction"/>), from its first
    /// frame; null: none. Kept on the instance's record, so a client that joins later is created with it too.</summary>
    public ActorAction? CurrentAction { get; init; }

    /// <summary>The object this monster rides on (0: none), at <see cref="Bone"/>: Animated bit 2, the native attachment
    /// record (0x141e5f300), as <see cref="EffectObject.Parent"/> writes it. The client carries it with the parent.</summary>
    public uint Parent { get; init; }

    /// <summary>The parent's bone it rides on.</summary>
    public string Bone { get; init; } = "<root>";

    /// <summary>The attachment kind (the transform mask, 04-player-entity.md §4.5): 4 drops the parent's turn. The client
    /// takes the attached object's facing from the bone alone (0x142909a50), never its own.</summary>
    public byte AttachKind { get; init; } = EffectObject.AttachWithoutRotation;

    /// <summary>The attachment's mask byte (as <see cref="EffectObject.AttachFlags"/>).</summary>
    public byte AttachFlags { get; init; }

    /// <summary>Whether the monster blocks walkers on the client (<c>Positioned.blocking</c> in its <c>.ot</c>).
    /// Non-blocking monsters such as Mirage Archer (<c>Mirage.ot</c>: <c>blocking = false</c>) clear the blocking byte
    /// and set <c>flags1 0x08</c> (skip walker collision) so they do not trap the player inside a blocking footprint
    /// where client A* favours 45-degree diagonals.</summary>
    public bool Blocking { get; init; } = true;

    /// <summary>Sets bit 15 (<c>0x8000</c>) of <c>Positioned</c>'s team <c>u16</c> (<c>+0x1e0</c>, "Is Minion" in
    /// <c>0x141e36650</c>): a same-team walker without the bit (the players, team 0) passes this body
    /// (<c>0x141e65ae0</c>); other teams' walkers and minions still collide with it.</summary>
    public bool IsMinion { get; init; }

    /// <summary>Deserialized components of `Metadata/Monsters/Monster` in read order (scripts/re/ot_components.py).</summary>
    public static readonly string[] BaseComponents =
        ["Positioned", "Stats", "ObjectMagicProperties", "BaseEvents", "Pathfinding", "Buffs", "Life", "Animated",
         "Inventories", "Actor", "Monster"];

    // Grandmaster.ot starts its own component list. It omits the zero-byte BaseEvents and ends in PlayerClass.
    static readonly string[] GrandmasterComponents =
        ["Positioned", "Stats", "ObjectMagicProperties", "Pathfinding", "Buffs", "Life", "Animated",
         "Inventories", "Actor", "Monster", "PlayerClass"];

    // Anomaly actors have an Actor and Life but no Monster variety or inventory component.
    public static IReadOnlyList<string> AnomalyComponents { get; } = Array.AsReadOnly(
        new[] { "Positioned", "Stats", "Buffs", "Life", "BaseEvents", "Animated", "Pathfinding", "StateMachine", "Actor" });

    // Stationary terrain can have life and buffs without an Actor or a monster variety.
    static readonly string[] StationaryLifeComponents = ["Positioned", "BaseEvents", "Animated", "StateMachine", "Stats", "Buffs", "Life"];

    /// <summary>Components a type may add after the base list that this blob can write. StateMachine (per-type state
    /// lists from the .ot) needs <see cref="StateMachineData"/>; DiesAfterTime's primary vtable 0x1435a7888 and Timer's
    /// only vtable 0x1435ab790 (Solaris and Lunaris, The Harbour Bridge) have a bare `ret` slot 17, so they read nothing;
    /// InteractionAction (Kraityn, Alira and Oak, Act 2's bandit lords) reads a u8 of flags (0x141e218a0), as on an NPC;
    /// Mercenary (the Mercenaries varieties) reads a u16, <see cref="MercenaryBuild"/>;
    /// TriggerableBlockage (Oshabi's Root Wall) is the one component registration whatever the object, read by
    /// 0x141e47880 as <see cref="QuestObject"/> writes it. BlightTower's only vtable (0x1435b5728) has a bare `ret` slot 17
    /// (Agents/docs/re/components.md), so it reads nothing. SectorEvents is not in this set: it reads nothing, but
    /// it is writable only for the Heist rogue-allies lineage (see <see cref="LineageExtras"/>).</summary>
    // LimitedLifespan (0x1435b2e28) also reads no bytes at creation.
    static readonly HashSet<string> Extras = ["Transitionable", "MinimapIcon", "Preload", "Functions", "PlayerClass", "StateMachine", "DiesAfterTime",
        "NPC", "InteractionAction", "Timer", "Mercenary", "TriggerableBlockage", "BlightTower", "LimitedLifespan"];

    /// <summary>Components that read nothing but are writable only for types whose .ot chain includes a base type a
    /// module registered (<see cref="AllowExtraFor"/>); the other types that carry the component stay uncreatable.
    /// A registration needs the same evidence as <see cref="Extras"/>: the component reads nothing.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> LineageExtras = new(StringComparer.Ordinal);

    /// <summary>Lets <paramref name="component"/>, a component the client's create reads nothing for, be written for the
    /// types whose .ot chain includes <paramref name="baseType"/>. Called by a module at data load.</summary>
    public static void AllowExtraFor(string component, string baseType) => LineageExtras[component] = baseType;

    static bool IsLineageExtra(string component, IReadOnlyList<string>? chain)
    {
        if (chain is null || !LineageExtras.TryGetValue(component, out string? lineage)) return false;
        for (int i = 0; i < chain.Count; i++)
            if (string.Equals(chain[i], lineage, StringComparison.Ordinal)) return true;
        return false;
    }

    static bool SequenceEquals(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < b.Count; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>The registered type path of a variety at a level (1..100), after S→C 0x20 has registered it:
    /// "&lt;variety Id&gt;@&lt;level&gt;" (0x141ec8df0; the Monster type parses the number after the last '@').</summary>
    public static string TypePath(string varietyId, byte level) => $"{varietyId}@{level}";

    /// <summary>Whether <see cref="Blob"/> can serialize a type with these deserialized components.</summary>
    /// StateMachine needs the type's shared states and timers (<see cref="StateMachineData"/>).
    /// <param name="chain">The type's .ot chain (object-types.json). A lineage-gated extra is allowed only when
    /// the chain includes its base type; null or empty allows none.</param>
    public static bool CanSerialize(IReadOnlyList<string> components, bool haveStateMachine = false, IReadOnlyList<string>? chain = null)
    {
        int count = components.Count;
        if (haveStateMachine && (SequenceEquals(components, AnomalyComponents) || SequenceEquals(components, StationaryLifeComponents)))
            return true;
        if (count == GrandmasterComponents.Length && components[^1] == "PlayerClass" && SequenceEquals(components, GrandmasterComponents))
            return true;
        if (count < BaseComponents.Length) return false;
        for (int i = 0; i < BaseComponents.Length; i++)
            if (!string.Equals(components[i], BaseComponents[i], StringComparison.Ordinal)) return false;
        for (int i = BaseComponents.Length; i < count; i++)
        {
            string c = components[i];
            if (c == "StateMachine" && !haveStateMachine) return false;
            if (!Extras.Contains(c) && c != "ControlZone" && !IsLineageExtra(c, chain)) return false;
        }
        return true;
    }

    /// <summary>Non-monster actors use the same component readers without a Monster variety registration.</summary>
    public static bool CanSerializeActor(IReadOnlyList<string> components, bool haveStateMachine)
    {
        int count = components.Count;
        if (count == 0 || components[0] != "Positioned") return false;
        bool hasActor = false, hasLife = false;
        for (int i = 0; i < count; i++)
        {
            string c = components[i];
            if (c == "Actor") hasActor = true;
            else if (c == "Life") hasLife = true;
            bool ok = c is "Positioned" or "Stats" or "BaseEvents" or "Pathfinding" or "Buffs" or "Life" or "Animated" or "Actor"
                or "InteractionAction" or "MinimapIcon" or "Transitionable"
                || (c == "StateMachine" && haveStateMachine);
            if (!ok) return false;
        }
        return hasActor && hasLife;
    }

    public byte[] Blob()
    {
        if (!CanSerialize(Components, StateMachine is not null, Chain) && !CanSerializeActor(Components, StateMachine is not null))
            throw new ArgumentException($"unsupported components: {string.Join(", ", Components)}");
        var w = new BlobWriter();
        w.U8(ObjectFlags);            // object flags
        if (BaseData.Count > byte.MaxValue - Variables.Count) throw new ArgumentException("too many script variables");
        w.U8((byte)(BaseData.Count + Variables.Count));
        // Each entry: its key (big-endian), a kind byte, count 1, value type 1 (a u32).
        foreach (var (key, kind, value) in BaseData)
            w.U8((byte)(key >> 24)).U8((byte)(key >> 16)).U8((byte)(key >> 8)).U8((byte)key).U8(kind).U8(1).U8(1).U32(value);
        if (Variables.Count != 0)
        {
            // Legacy keys above are already in wire order. EntityVariable writes its name hash little-endian.
            var keys = new HashSet<uint>();
            foreach (var entry in BaseData) keys.Add(BinaryPrimitives.ReverseEndianness(entry.Key));
            foreach (var variable in Variables)
            {
                if (!keys.Add(variable.Hash)) throw new ArgumentException("duplicate script variable");
                variable.Write(w);
            }
        }
        foreach (string c in Components)
        {
            switch (c)
            {
                // x, y, f32 rotation (+0x29c), u16 team (+0x1e0; low 15 bits = team, 0 = friendly / 1 = hostile;
                // bit 15 0x8000 = Is Minion so players pass through allied minions/totems while hostiles stay blocked);
                // blocking is the type's own unless overridden as non-blocking (flags1 0x0a).
                case "Positioned": w.Positioned(GridX, GridY, Rotation, (ushort)(Team | (IsMinion ? 0x8000 : 0)), scale: Scale,
                    fixedHeight: FixedHeight, blocking: Blocking ? null : false, blocksNoWalker: !Blocking); break;
                case "Stats": w.Stats(Stats).U32(0).F32(StatsTrailingFloat).U8(StatsTrailingFlag); break;
                // base magic properties (0x142208700, Instance.MagicProperties): u16 flags (bits 0-2 rarity → +0x7c,
                // 0 = normal; bit 3 identified → +0x78, which gates the name and the explicit list), u8 +0x7a, the mod
                // lists; then the own flags. Without bit 3 the client tags the monster "Unidentified". Bit 7 (0x80)
                // adds a custom name: u32 UTF-16 unit count + units (→ +0x18); bit 8 a rare name from Words.dat keys.
                case "ObjectMagicProperties":
                    MagicProperties.Write(w, (byte)Rarity, identified: true, Mods, NameWords, Name);
                    w.U8(0);
                    break;
                // The buffs it is made with (AreaBuffs.TakeForCreate), else none.
                case "Buffs": if (CreateBuffs is { } buffs) w.Bytes(buffs); else w.U16(0); break;
                // life, mana, energy shield pools (current, reserved, i16, u32, u32), then the flags byte.
                case "Life": Pool(w, Life); Pool(w, Mana); Pool(w, EnergyShield); w.U8(LifeData?.Flags ?? 0); break;
                case "Animated":
                    w.U8((byte)((AnimatedObject is null ? 0 : 1) | (Parent != 0 ? 4 : 0)));
                    if (AnimatedObject is not null) w.WStr32(AnimatedObject);
                    if (Parent != 0)
                        w.U32(Parent).F32(0).F32(0).U32((uint)Bone.Length).Bytes(System.Text.Encoding.ASCII.GetBytes(Bone))
                            .U8(AttachKind).U8(AttachFlags).F32(0).F32(0).F32(0);
                    break;
                case "Inventories": PlayerObject.WriteInventories(w, Equipped); break;
                // path, u16 animation seed (+0x21c), u8 stance (+0x21e); when Life <= 0, Actor reader 0x1421993f0 reads
                // two dead-pose bytes (Animation.dat row → +0x230, clip index → +0x234) before u32, u32 and slot 20.
                case "Actor":
                    w.WStr32("").U16(AnimationSeed).U8(ActorStance);
                    if (Life == 0) w.U8(PlayerObject.DeadPoseAnimation).U8(DeadPoseClip);
                    w.U32(0).U32(0);
                    // Slot 20's flags: 0x40 its skills (11-skills.md §3), read first; 0x04 the action it runs (read after).
                    w.U8((byte)((Skills is { Count: > 0 } ? 0x40 : 0) | (CurrentAction is null ? 0 : ActorAction.ActorFlag))).U8(0);
                    if (Skills is { Count: > 0 }) PlayerObject.WriteSkillList(w, Skills);
                    CurrentAction?.Write(w);
                    break;
                // 0x1421c8e20: u8 = state (low 7 bits, → +0x120) | bit 7 (+0x122, "transitioning"). States run 1..num_states
                // (.ot Transitionable num_states, default 2); num_states = fully transitioned (create_transitioned).
                // Emerge monsters are created in 1, buried (Gateway MonsterEmerge).
                // State 0 is invalid: the post-create slot 0x1421c9060 runs event [(state − 1) × 0x18] and crashed in the
                // event interpreter (0x141df0e19).
                case "Transitionable": w.U8(AreaTransitionObject.NormalizeTransitionState(TransitionState)); break;
                case "MinimapIcon":
                    if (HideMinimapIcon) w.U8(0x06);
                    else if (MinimapIcon > 0) w.U8(1).U16(MinimapIcon);
                    else w.U8(0);
                    break;      // slot 20 0x141e75c60: u8 flags (bit 0 -> u16 icon override, 0x06 -> hidden)
                // A boss that speaks (Fairgraves, Merveil, the Siren: their .ot chain reads NPC after Transitionable): the NPC
                // component's two bytes as NpcObject writes them, without dialogue (+0x20 0: no NPCTalk rows offered) and
                // no component that must be alive (+0x21 0xff), 17-npcs.md.
                case "NPC": w.U8(HasDialogue ? (byte)1 : (byte)0).U8(NpcFlags); break;
                // 0x141e218a0: u8 flags (bit 2 adds a u8 and a u16); 0, as NpcObject and AreaTransitionObject write it.
                case "InteractionAction": w.U8((byte)(InteractionFlags & ~0x04)); break;
                case "Mercenary": w.U16(MercenaryBuild); break;
                // Timer (0x1435ab790): slot 17 is `ret`, nothing to write.
                // 0x141e42430: u8 shared-state count, u8 shared-timer count (the client throws unless they match the
                // type); per define_shared_state a compact int value + u8 flags (0x02 keeps the sent value), per
                // define_shared_timer a u32 + u8. The .ot defaults are sent.
                case "StateMachine": StateMachine!.Write(w); break;
                // 0x141e47880: u8 blocked, then only while blocked a u8 count of sections.
                case "TriggerableBlockage":
                    if (TerrainBlocked && Life > 0) w.U8(1).U8(0);
                    else w.U8(0);
                    break;
                // ControlZone (slot 17 at 0x1400f1180: ret 0 in 3.29.3c) and BaseEvents, Pathfinding, Monster, Preload,
                // Functions, PlayerClass, DiesAfterTime, Timer, LimitedLifespan, BlightTower, SectorEvents: no data.
            }
        }
        w.U8(0);            // tasks
        return w.ToArray();
    }

    private static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);

    /// <summary>The monster's mods in ObjectMagicProperties' lists (Gateway MonsterModCatalog): the rarity's own mods
    /// and the rolled affixes, one value per stat of each Mods.dat row.</summary>
    public IReadOnlyList<ItemMod> Mods { get; init => field = Owned.List(value); } = [];

    /// <summary>A rare monster's name: Words.dat HASH32 keys (flags bit 8), prefix then suffix; a custom
    /// <see cref="Name"/> wins.</summary>
    public IReadOnlyList<uint> NameWords { get; init => field = Owned.List(value); } = [];
}

/// <summary>
/// A cosmetic pet (`Metadata/Pet/…`, a <c>Pet.dat</c> row's Id): the .ot chain <c>Metadata/Pet/Pet</c> deserializes
/// Positioned, Stats, Pathfinding, Buffs, Life, Animated, Actor, PetAi (object-types.json). Written as a monster's, with
/// the player's team, no data for Pathfinding, the type's own animated object, and PetAi (slot 20 0x141e83b00): u32 the
/// owner's object id (→ +0x44), which the client resolves to the entity the pet follows (0x141e836a0). About one pet type
/// in seven adds components after PetAi: StateMachine (its .ot shared states and timers, <see cref="StateMachineData"/>;
/// left out, the client read past the blob: "Buffer underflow", live 2026-10-23 with TencentGirl03), Functions and
/// BaseEvents (no data). Types with anything else are not written (<see cref="CanSerialize"/>).
/// </summary>
public sealed record PetObject(int GridX, int GridY, uint Owner, IReadOnlyList<string>? Components = null, StateMachineData? StateMachine = null)
{
    public IReadOnlyList<string>? Components { get; init => field = Owned.List(value); } = Owned.List(Components);
    public static readonly string[] BaseComponents = ["Positioned", "Stats", "Pathfinding", "Buffs", "Life", "Animated", "Actor", "PetAi"];
    /// <summary>Facing in radians (a hideout pet's saved rotation).</summary>
    public float Rotation { get; init; }

    static readonly HashSet<string> Extras = ["StateMachine", "Functions", "BaseEvents"];

    /// <summary>Whether <see cref="Blob"/> can write a pet type with these deserialized components (null: the base list).</summary>
    public static bool CanSerialize(IReadOnlyList<string>? components, bool haveStateMachine)
    {
        if (components is null) return true;
        if (components.Count < BaseComponents.Length) return false;
        for (int i = 0; i < BaseComponents.Length; i++)
            if (!string.Equals(components[i], BaseComponents[i], StringComparison.Ordinal)) return false;
        for (int i = BaseComponents.Length; i < components.Count; i++)
        {
            string c = components[i];
            if (!Extras.Contains(c) || (c == "StateMachine" && !haveStateMachine)) return false;
        }
        return true;
    }

    public byte[] Blob()
    {
        if (!CanSerialize(Components, StateMachine is not null)) throw new ArgumentException($"unsupported pet components: {string.Join(", ", Components!)}");
        var w = new BlobWriter();
        w.U8(0).U8(0);                                                        // object flags, base data entries
        // Positioned: team 0 (the player's), and flags1 0x08 with 1 (→ +0x1e6 bit 0x40), which the client's object
        // collision test (0x141e65ae0) skips: walkers, the player's own included, pass through the pet.
        w.Positioned(GridX, GridY, Rotation, blocksNoWalker: true);
        w.Stats([]).U32(0).U32(0).U8(0);                                      // Stats
        w.U16(0);                                                             // Buffs
        Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);                          // Life: alive
        w.U8(0);                                                              // Animated: the type's own
        w.WStr32("").U16(0).U8(0).U32(0).U32(0).U8(0).U8(0);                  // Actor: no skills
        w.U32(Owner);                                                         // PetAi
        foreach (string c in (Components ?? BaseComponents).Skip(BaseComponents.Length))
            if (c == "StateMachine") StateMachine!.Write(w);                  // Functions, BaseEvents: no data
        w.U8(0);                                                              // tasks
        return w.ToArray();
    }

    private static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);
}

/// <summary>
/// A skill's projectile (a Projectiles.dat type, e.g. `Metadata/Projectiles/BurningArrow`): the object the live server
/// creates for a shot. Frida 2026-10-25 on a real Burning Arrow (player object dump of the client's CreateObject): the
/// object has three components ? Positioned, Animated, BaseEvents ? and its whole blob is 28 bytes:
/// <code>
/// 02 00                     object flags 0x02, base data 0
/// &lt;i32 x&gt;&lt;i32 y&gt;&lt;f32 rotation&gt;&lt;u16 0&gt;   Positioned
/// 04 00                     f0 0x04: a fixed height follows; f1 0: no direction floats, no extra visibility bytes
/// &lt;i32 -z/7.8125&gt;&lt;f32 z&gt;
/// 40                        Animated: the projectile's own art (Projectiles.dat AOFiles), flags 0x40
/// 00                        tasks
/// </code>
/// Both height fields are the same world z in two forms: the f32 is z itself and the i32 is -z / 7.8125. World z
/// points <b>down</b>, and z is an absolute world coordinate (the live arrow's i32 -5 / f32 +39.0625 was z = +39.0625;
/// its player stood at z = +78.125, so the arrow was 5 steps above the feet). On raised ground z is negative: the
/// hideout's player at z = -78.37 gets the torso at z = -117.1875, i.e. i32 +15 / f32 -117.1875.
/// Height takes z / 7.8125; the 0x1ba endpoint instead takes the encoded i32 marker (+15 in that example),
/// and the native move negates it to recover world z. 0x1b7 copies the encoded marker and float pair directly.
/// <see cref="AnimatedComponentIndex"/> is the index the impact's animation update (0x2bc) must use.
/// </summary>
public sealed record ProjectileObject(string TypePath, int GridX, int GridY, float Rotation = 0, ushort Team = 0,
    int? Height = null)
{
    public string? AnimatedObject { get; init; }
    public StateMachineData? StateMachine { get; init; }
    /// <summary>Whether StateMachine precedes Animated in the type's read order (DeceleratingProjectilesKitavaStationary,
    /// KalguurArcherStickyBomb, PetRockRock): the StateMachine bytes are written before the Animated byte, not after it.</summary>
    public bool StateMachineBeforeAnimated { get; init; }
    /// <summary>Whether the type reads an Animated component (StormflayLightningSlash does not):
    /// false writes no Animated byte.</summary>
    public bool HasAnimated { get; init; } = true;
    /// <summary>The Transitionable state to write (the type's row's own create state, see LoadProjectileTransitionables),
    /// or null when the type does not read Transitionable (or its row says not to serialise it): no byte then.</summary>
    public byte? Transitionable { get; init; }
    /// <summary>Whether Transitionable follows StateMachine in the type's read order: true only for the types that
    /// read StateMachine before Transitionable (Metadata/Projectiles/SynthesisGuardianProjectile1Object and its 2
    /// and 3; every other Transitionable type reads it before StateMachine, or reads no StateMachine).</summary>
    public bool TransitionableAfterStateMachine { get; init; }
    /// <summary>Animated in the object's component order (Positioned, Animated, BaseEvents).</summary>
    public const byte AnimatedComponentIndex = 1;

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0x02).U8(0);                                          // object flags 0x02, base data 0 (the live projectile's)
        // Positioned: x, y, rotation, team, f0 0x04 (a fixed height follows), f1 0 (no extra visibility bytes) - exactly
        // the live server's 28-byte projectile (Frida 2026-10-25). The two visibility bytes and f1 0x02 were wrong and
        // made the arrow invisible (it never drew because the blob was 30 bytes and the components no longer lined up).
        w.I32(GridX).I32(GridY).F32(Rotation).U16(Team).U8((byte)(Height is null ? 0 : 0x04)).U8(0);
        if (Height is int h) w.I32(-h).F32(h * 7.8125f);           // h = z / 7.8125 (z points down): i32 -h, f32 z
        if (StateMachineBeforeAnimated) StateMachine?.Write(w);     // StateMachine before Animated, in the type's read order.
        if (HasAnimated)
        {
            if (AnimatedObject is null) w.U8(0x40);                // Animated: Projectiles.dat AOFiles
            else w.U8(1).WStr32(AnimatedObject);                    // Explicit art, the same Animated reader as effects.
        }
        // Transitionable (the monster writer's one-u8 body): in the type's own read order, which puts it
        // after StateMachine for SynthesisGuardianProjectile1Object{,2,3} and before it (or with no
        // StateMachine at all) for every other Transitionable type.
        if (Transitionable is byte transitionable && !TransitionableAfterStateMachine) w.U8((byte)(transitionable & 0x7f));
        if (!StateMachineBeforeAnimated) StateMachine?.Write(w);    // Derived projectile types may append this component.
        if (Transitionable is byte after && TransitionableAfterStateMachine) w.U8((byte)(after & 0x7f));
        w.U8(0);                                                   // tasks
        return w.ToArray();
    }
}

/// <summary>
/// A visual effect as its own object: <c>Metadata/Effects/PermanentServerEffect</c> (Positioned, BaseEvents, Animated;
/// Render is client-only) with the given animated object, which plays its default animation where the object stands
/// until it is removed (0x2bd). The client's effect script (0x14208e210) makes the same objects for MiscAnimated rows,
/// e.g. RighteousFireRing = Metadata/Effects/Spells/ri_fire/rifire.ao.
/// </summary>
public sealed record EffectObject(int GridX, int GridY, string AnimatedObject)
{
    public const string TypePath = "Metadata/Effects/PermanentServerEffect";
    /// <summary>World facing for effects whose mesh contains an oriented area or beam, in the native <c>Positioned</c>
    /// convention <c>atan2(dx, -dy)</c> (0 faces north/−Y, +π/2 faces east/+X).</summary>
    public float Rotation { get; init; }
    const string RootBone = "<root>";
    // The attachment's kind byte written after the bone (the native AttachedAnimatedObject reader 0x141e5f300).
    // The official Arrow Nova arrow sends 0 here and 3 for the mask byte, which keeps the bone's rotation.
    public const byte AttachWithoutRotation = 4;

    /// <summary>Positioned flags0 0x80 (→ +0x1e6 bit 2): the object keeps its rotation while it glides (0x1ba); without it
    /// a glide turns it to face the move (live 2026-10-21, Righteous Fire's ring). The only flags0 bits taken here are
    /// those that read no further data (0x01, 0x80); 0x20 comes with <see cref="Scale"/>.</summary>
    public const byte FixedRotation = 0x80;

    public byte Flags0 { get; init; }

    /// <summary>The art's size; 1 sends none. Positioned flags0 0x20 reads f32 +0x2b0, +0x2a8, +0x2ac: +0x2b0 is the
    /// uniform scale (× the object type's own; "Scale" in the component's info dump 0x141e36650) and +0x2a8 / +0x2ac
    /// stretch x and y on top of it (the local-to-world transform 0x141e394f0 multiplies x by +0x2a8 × +0x2b0), so the
    /// scale goes in the first and the stretches stay 1: all three at s drew the ring at s² (live 2026-10-23).
    /// Righteous Fire's ring is scaled to the skill's radius.</summary>
    public float Scale { get; init; } = 1;

    /// <summary>The object this effect rides on (0: none): Animated bit 2, the native attachment record (0x141e5f300), to
    /// the parent's "&lt;root&gt;" bone. The client carries it along with the parent's own predicted position, so no packet
    /// moves it, and it does not turn with the parent.</summary>
    public uint Parent { get; init; }

    /// <summary>The parent's bone the effect rides on; the native attachment record. Defaults to the root.</summary>
    public string Bone { get; init; } = "<root>";

    /// <summary>The byte after the bone in the native attachment record (param_6 of 0x141e5e990). The Arrow Nova
    /// arrow sends 0; the effect writer's older attachments use <see cref="AttachWithoutRotation"/>.</summary>
    public byte AttachKind { get; init; } = AttachWithoutRotation;

    /// <summary>The attachment mask byte (0x141e5e990 sets bits 0, 1, 2 and 7 of +0x220 from it). The Arrow Nova
    /// arrow sends 3, keeping the bone's rotation so the arrow follows aux_projectile_attach.</summary>
    public byte AttachFlags { get; init; }

    /// <summary>Additional Animated flags: bit0 (.ao path) is always set, bit2 (0x04) is set whenever
    /// <see cref="Parent"/> is non-zero, and bit3 (0x08) writes the native default animation (the rain rig uses 0x09).</summary>
    public byte AnimatedFlags { get; init; }

    /// <summary>Positioned flags0 0x04's two fields: the native skill/action animation row and its time value
    /// (the rain rig's player-side effect sends 22 and -172.0).</summary>
    public uint AnimationWord { get; init; }
    public float AnimationValue { get; init; }

    /// <summary>Animated bit3's first word: the animation the client starts (0 is the .ao's default). The official
    /// Arrow Nova rain rig sends 6 at the caster and 0 at the target, which is what makes the player-side rig play
    /// the up-cast instead of the landing.</summary>
    public uint AnimationId { get; init; }

    /// <summary>Object flags 0x02: the create wakes the object itself (CreateInWakeZone), so no 0x1a9 follows it.</summary>
    public bool Awake { get; init; }

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(Awake ? (byte)0x02 : (byte)0).U8(0);                   // object flags, base data entry count
        // Positioned: on the terrain; flags0 0x04's pair carries the native animation fields.
        w.Positioned(GridX, GridY, Rotation, scale: Scale, flags0: (byte)(Flags0 & 0x81),
            fixedHeight: (Flags0 & 4) != 0 ? ((int)AnimationWord, AnimationValue) : null);
        // Animated (0x141e5afd0) reads bit0 (.ao path), then bit2 (0x04 bone attachment), then bit3 (0x08 animation id/0/speed).
        byte animatedFlags = (byte)((AnimatedFlags & ~0x04) | 0x01 | (Parent != 0 ? 0x04 : 0));
        w.U8(animatedFlags).WStr32(AnimatedObject);
        if (Parent != 0)
            w.U32(Parent).F32(0).F32(0).U32((uint)Bone.Length).Bytes(System.Text.Encoding.ASCII.GetBytes(Bone))
                .U8(AttachKind).U8(AttachFlags).F32(0).F32(0).F32(0);
        // Bit 3 makes the client read the animation's id, a second word and its speed after the path (the official
        // rain rig's 12 bytes: id, 0, 1.0); without them the read runs past the blob and crashes the client.
        if ((animatedFlags & 8) != 0) w.U32(AnimationId).U32(0).F32(1);
        w.U8(0);                                                    // tasks
        return w.ToArray();
    }
}

/// <summary>
/// The burst a frozen monster leaves when it shatters: <c>Metadata/Effects/Spells/shatter/{ShatterSmall,Shatter,ShatterLarge,
/// ShatterEpic}</c> (Positioned, Animated with the type's own art, Transitionable). As the official server sends it
/// (captures 2026-12-09, 5468 shatters): base data <see cref="MonsterObject.SourceKey"/> = the shattered monster, Positioned
/// flags0 0x02, the small, large and epic ones also 0x20 with 1, s, s (s = 0.6, 1.4, 1.8), Animated 0, Transitionable 0x82.
/// </summary>
public sealed record ShatterObject(uint Source, int GridX, int GridY, float Rotation, int Size)
{
    /// <summary>The type for a MonsterVarieties shatter size (1 small … 4 epic); anything else the plain one.</summary>
    public string TypePath => "Metadata/Effects/Spells/shatter/" + Size switch
    {
        1 => "ShatterSmall", 3 => "ShatterLarge", 4 => "ShatterEpic", _ => "Shatter",
    };

    public byte[] Blob()
    {
        float stretch = Size switch { 1 => 0.6f, 3 => 1.4f, 4 => 1.8f, _ => 1 };
        var w = new BlobWriter();
        uint key = MonsterObject.SourceKey;
        w.U8(0x02).U8(1).U8((byte)(key >> 24)).U8((byte)(key >> 16)).U8((byte)(key >> 8)).U8((byte)key).U8(0).U8(1).U8(1).U32(Source);
        w.I32(GridX).I32(GridY).F32(Rotation).U16(0).U8((byte)(stretch == 1 ? 0x02 : 0x22)).U8(0);
        if (stretch != 1) w.F32(1).F32(stretch).F32(stretch);
        w.U8(0).U8(0x82).U8(0);                                     // Animated (type's art), Transitionable, tasks
        return w.ToArray();
    }
}

/// <summary>
/// A ground effect a server object makes (a skill's burning, caustic or desecrated ground):
/// <c>Metadata/Effects/Spells/ground_effects/VisibleServerGroundEffect</c> (Positioned, BaseEvents, GroundEffect, Buffs,
/// Animated; its .ot names GroundEffect object_type "Server"). The GroundEffect component (read 0x141e1eb60, written by
/// the client's own 0x141e1e9e0) is a GroundEffects row (u16; 0xdb-byte rows), a state byte (+0x38) and the seconds it
/// has left as an f32 (+0x44: infinity, the component's default 0x7f800000, for none; at zero it plays its row's
/// EndEffect and goes). BaseEvents reads nothing, Buffs a u16 count. The art is the row's AOFile on Animated, at the
/// ground's size through Positioned's scale (as <see cref="EffectObject.Scale"/>).
/// </summary>
public sealed record GroundEffectObject(int GridX, int GridY, ushort GroundEffectRow, string AnimatedObject, float Seconds)
{
    public const string TypePath = "Metadata/Effects/Spells/ground_effects/VisibleServerGroundEffect";
    /// <summary>GroundEffect in <c>VisibleServerGroundEffect</c>'s component order (Positioned, BaseEvents, GroundEffect, Buffs, Animated).</summary>
    public const byte GroundEffectComponentIndex = 2;

    /// <summary>The art's uniform scale (Positioned flags0 0x20); 1 sends none.</summary>
    public float Scale { get; init; } = 1;

    /// <summary>The side that made it (Positioned team: 0 the player's, 1 the monsters').</summary>
    public ushort Team { get; init; }

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                              // object flags, base data entry count
        w.Positioned(GridX, GridY, 0, Team, scale: Scale);          // Positioned (BaseEvents reads nothing)
        w.U16(GroundEffectRow).U8(0).F32(Seconds);                  // GroundEffect: row, state, seconds left
        w.U16(0);                                                   // Buffs
        w.U8(1).WStr32(AnimatedObject);                             // Animated: the row's art
        w.U8(0);                                                    // tasks
        return w.ToArray();
    }
}

/// <summary>
/// A soul line: <c>Metadata/Effects/ServerBeamEffect</c>, as the official server's Soul Eater sends it (captured from
/// 3.29.3c). The Beam component (0x1416710c0) reads the MiscBeams row + 1, a 16-bit flag word and a third flag byte,
/// then the endpoints. The official packet: row 0 (SoulEaterBeam) + 1, flags 0x0C97, start world x/y, start object id,
/// 0, end world x/y, end object id, 0. The client follows the two objects; the positions are their snapshot.
/// World coordinates are grid cells times ten. Flag A6 (0x40) puts a name in place of the u32 after the start object
/// (u32 byte length, then the bytes): the start object's bone the line leaves from (3.29.3c: 0x1416710c0 → 0x140e276c0; Izaro's
/// gargoyles' <c>Jnt_jaw</c>). Without it the start stays where it was made; the end, given as here, follows its object.
/// </summary>
public sealed record BeamEffectObject(int StartGridX, int StartGridY, uint StartObject, float EndWorldX, float EndWorldY,
    uint EndObject, ushort BeamRow = 0, string? StartBone = null)
{
    /// <summary>Optional trailing Transitionable component for beam subtypes; the base effect has none.</summary>
    public byte? TransitionState { get; init; }
    public const string TypePath = "Metadata/Effects/ServerBeamEffect";
    /// <summary>Beam in <c>ServerBeamEffect</c>'s component order (Positioned, BaseEvents, Animated, LimitedLifespan, Beam).</summary>
    public const byte BeamComponentIndex = 4;
    /// <summary>Positioned x/y are cells; the Beam's endpoints are world units (ten per cell).</summary>
    public const float WorldPerCell = 10;

    /// <summary>Writes the Beam component body (0x1416710c0, used for both 0x2bb creation and 0x2bc updates).</summary>
    internal void WriteBeamComponent(BlobWriter w)
    {
        // Beam, exactly as the official server's (3.29.3c capture): row + 1, flags A0|A1|A2|A4|A7|B2|B3, then each end's
        // world position and object id (the client follows the objects; the positions are their snapshot).
        w.U16((ushort)(BeamRow + 1)).U8((byte)(StartBone is null ? 0x97 : 0xD7)).U8(0x0C).U8(0x00)
            .F32(StartGridX * WorldPerCell).F32(StartGridY * WorldPerCell).U32(StartObject);
        if (StartBone is null) w.U32(0);
        else
        {
            byte[] bone = System.Text.Encoding.ASCII.GetBytes(StartBone);
            w.U32((uint)bone.Length).Bytes(bone);
        }
        w.F32(EndWorldX).F32(EndWorldY).U32(EndObject).U32(0);
    }

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                                  // object flags, base data entries
        // Positioned: the corpse's cell, no rotation, team 0, no extra flags or visibility bytes (19 bytes before Beam).
        w.I32(StartGridX).I32(StartGridY).F32(0).U16(0).U8(0).U8(0);
        w.U8(0);                                                        // Animated: the Beam row's art
        WriteBeamComponent(w);
        if (TransitionState is byte state) w.U8(AreaTransitionObject.NormalizeTransitionState(state));
        w.U8(0);                                                        // tasks
        return w.ToArray();
    }
}

/// <summary>
/// The Crux of Nothingness's central shrine (<c>Metadata/Monsters/LeagueAzmeri/VoodooKingBoss/RitualPillar2</c>):
/// Positioned, BaseEvents, Animated, StateMachine, Stats, the type's read order (Positioned first, then the .ot's
/// sections). The arena's <c>HugeRitualShrine01_01.ao</c> is explicit art because the type itself names no model.
/// <c>active_pillars</c> 0 plays <c>idle_inactive</c>; 1, 2 and 3 play <c>idle_active_01</c>, <c>_02</c> and <c>_03</c>
/// (quarter, half and full).
/// </summary>
public sealed record RitualPillarObject(int GridX, int GridY, float Rotation, string Model, StateMachineData States)
{
    public static readonly string[] Components = ["Positioned", "BaseEvents", "Animated", "StateMachine", "Stats"];

    /// <summary>StateMachine in the component order above; 0x2bc updates use this index.</summary>
    public const byte StateMachineComponentIndex = 3;

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                                              // object flags, base data entry count
        w.Positioned(GridX, GridY, Rotation);                                       // Positioned
        w.U8(1).WStr32(Model);                                                      // Animated: explicit art
        States.Write(w);                                                            // StateMachine: active_pillars
        w.Stats([]).U32(0).U32(0).U8(0);                                            // Stats: the .ot's own stat defaults
        w.U8(0);                                                                    // tasks
        return w.ToArray();
    }
}

/// <summary>
/// A room's blocking object: <c>Metadata/Terrain/Act1/Area1/Objects/Tutorial_Blocker_*</c> (The Twilight Strand's force
/// walls), components Positioned, BaseEvents, Animated, TriggerableBlockage, Transitionable (12-quests.md §6).
/// TriggerableBlockage (0x141e47880): u8 blocked, then only while blocked a u8 count and that many u8 (none here); the
/// client blocks the cells of the model's own footprint where the object stands (0x141d8ad70), so the room's scale
/// matters: Positioned flags0 0x20's uniform scale (the room gives the Strand's wall 2.7; the x / y stretches stay 1, see
/// <see cref="EffectObject.Scale"/>: 2.7 in all three drew it 7.3 times as wide). TriggerableBlockage
/// has no update reader: the wall goes with the object (0x2bd).
/// </summary>
public sealed record BlockerObject(int GridX, int GridY, float Rotation, float Scale = 1)
{
    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                                              // object flags, base data entry count
        w.Positioned(GridX, GridY, Rotation, scale: Scale);                         // Positioned: the room's scale
        w.U8(0);                                                                    // Animated: the type's own
        w.U8(1).U8(0);                                                              // TriggerableBlockage: blocked
        w.U8(1);                                                                    // Transitionable: state 1
        w.U8(0);                                                                    // tasks
        return w.ToArray();
    }
}

/// <summary>A type's networked StateMachine data: the define_shared_state defaults in order and the number of
/// define_shared_timer entries (scripts/re/ot_components.py "shared_states" / "shared_timers").</summary>
public sealed record StateMachineData(IReadOnlyList<int> SharedStates, int SharedTimers, IReadOnlyList<string>? Names = null)
{
    public IReadOnlyList<int> SharedStates { get; init => field = Owned.List(value); } = Owned.List(SharedStates);
    public IReadOnlyList<string>? Names { get; init => field = Owned.List(value); } = Owned.List(Names);
    /// <summary>States the server set (<see cref="Set"/>): sent with flags 0x02, which makes the client keep the sent
    /// value (the update reader 0x141e42a90 takes the type's default for a flag-0 state the client controls).</summary>
    public IReadOnlySet<int> Overridden { get; init; } = new HashSet<int>();

    /// <summary>The state's index by name, or −1.</summary>
    public int IndexOf(string name)
    {
        if (Names is null) return -1;
        for (int i = 0; i < Names.Count; i++)
            if (Names[i] == name) return i;
        return -1;
    }

    /// <summary>Gets the current value of a named shared state, or false if the name is unknown.</summary>
    public bool TryGet(string name, out int value)
    {
        int i = IndexOf(name);
        if ((uint)i >= (uint)SharedStates.Count) { value = 0; return false; }
        value = SharedStates[i];
        return true;
    }

    /// <summary>A copy with this state set; unknown names change nothing.</summary>
    public StateMachineData Set(string name, int value)
    {
        int i = IndexOf(name);
        if (i < 0) return this;
        var states = SharedStates.ToArray();
        states[i] = value;
        return this with { SharedStates = states, Overridden = new HashSet<int>(Overridden) { i } };
    }

    /// <summary>The define_shared_timer names in order (ObjectTypes "shared_timers"), or null when unknown.</summary>
    public IReadOnlyList<string>? TimerNames { get; init => field = Owned.List(value); }
    /// <summary>The shared timers' values by index (<see cref="SetTimer(string, float, bool)"/>); null or a missing
    /// entry writes an idle timer (f32 0, not paused), the bytes the server always sent before.</summary>
    public IReadOnlyList<StateTimer>? Timers { get; init => field = Owned.List(value); }

    /// <summary>The shared timer's index by name, or −1.</summary>
    public int IndexOfTimer(string name)
    {
        if (TimerNames is null) return -1;
        for (int i = 0; i < TimerNames.Count && i < SharedTimers; i++)
            if (TimerNames[i] == name) return i;
        return -1;
    }

    /// <summary>A copy with this shared timer running: the client counts <paramref name="seconds"/> down each frame
    /// (StateMachine tick 0x141e416c0) and runs the type's <c>on_timer_&lt;name&gt;</c> itself when it reaches 0, as if
    /// its own script had called <c>StartStateTimer(name, seconds)</c>. 0 stops the timer; <paramref name="paused"/>
    /// holds it. Unknown names change nothing.</summary>
    public StateMachineData SetTimer(string name, float seconds, bool paused = false) =>
        SetTimer(IndexOfTimer(name), seconds, paused);

    /// <summary><see cref="SetTimer(string, float, bool)"/> by timer index (define_shared_timer order).</summary>
    public StateMachineData SetTimer(int index, float seconds, bool paused = false)
    {
        if ((uint)index >= (uint)SharedTimers) return this;
        var timers = new StateTimer[SharedTimers];
        for (int i = 0; i < timers.Length && Timers is not null && i < Timers.Count; i++) timers[i] = Timers[i];
        timers[index] = new StateTimer(seconds, paused);
        return this with { Timers = timers };
    }

    /// <summary>A copy whose shared timers are all written idle again (the default bytes).</summary>
    public StateMachineData ClearTimers() => Timers is null ? this : this with { Timers = null };

    /// <summary>The component's data, the same in the creation blob and in an update (0x2bc, reader 0x141e42a90):
    /// u8 state count, u8 timer count, per state a compact int value (big-endian groups as the blob reader 0x141e4c7e0
    /// reads them, InstanceProtocol.CompactInt) + u8 flags, per timer f32 LE remaining seconds + u8 paused
    /// (<see cref="StateTimer"/>). A changed value runs the type's on_state_&lt;name&gt;_&lt;value&gt; events. An update
    /// overwrites every shared timer, so it stops one the client's own script started unless <see cref="Timers"/>
    /// carries it again.</summary>
    public void Write(BlobWriter w)
    {
        w.U8((byte)SharedStates.Count).U8((byte)SharedTimers);
        for (int i = 0; i < SharedStates.Count; i++)
        {
            w.CompactI(SharedStates[i]);
            w.U8((byte)(Overridden.Contains(i) ? 0x02 : 0));
        }
        for (int i = 0; i < SharedTimers; i++)
        {
            var timer = Timers is not null && i < Timers.Count ? Timers[i] : default;
            // A non-positive or NaN time is an idle timer: write +0 so the bytes stay the old u32 0.
            w.F32(timer.Seconds > 0 ? timer.Seconds : 0f).U8((byte)(timer.Paused ? 1 : 0));
        }
    }
}

/// <summary>One shared StateMachine timer on the wire (readers 0x141e42430 / 0x141e42a90 → component +0x178, 8 bytes per
/// timer): f32 LE seconds left (0 = not running) and u8 paused (non-zero: the tick 0x141e416c0 skips it).</summary>
public readonly record struct StateTimer(float Seconds, bool Paused = false);

/// <summary>One argument of S→C 0x285 (<see cref="InstanceEntities.CallFunction"/>): a list of values of one GEAL value
/// type (variant names table 0x1445c5110, set up by 0x140064be0), read by 0x141fe69f0: GameObject (1) as u32 BE object ids,
/// Location (7) as i32 BE x, y (reader 0x141fe8a70), Integer (8) as i32 BE (0x141fe8b70), Float (9) as f32 bits BE
/// (0x141fe8c50), Bool (10) as u8 (0x141fe8d30). Strings (11) use another encoding and are not offered.</summary>
public readonly struct FunctionArg
{
    readonly byte _type;
    readonly uint[] _values;

    FunctionArg(byte type, uint[] values)
    {
        if (values.Length > byte.MaxValue) throw new ArgumentException("at most 255 values per argument", nameof(values));
        (_type, _values) = (type, values);
    }

    /// <summary>The number of values (0 leaves the argument out).</summary>
    public int Count => _values is null ? 0 : _type == 7 ? _values.Length / 2 : _values.Length;

    public static FunctionArg Objects(params uint[] objectIds) => new(1, [.. objectIds]);
    public static FunctionArg Location(int x, int y) => new(7, [(uint)x, (uint)y]);
    public static FunctionArg Integer(params int[] values) => new(8, [.. values.Select(v => (uint)v)]);
    public static FunctionArg Float(params float[] values) => new(9, [.. values.Select(BitConverter.SingleToUInt32Bits)]);
    public static FunctionArg Bool(params bool[] values) => new(10, [.. values.Select(v => v ? 1u : 0u)]);

    internal void Write(LoginWriter w)
    {
        w.U8((byte)Count).U8(_type);
        if (_type == 10) foreach (uint v in _values) w.U8((byte)v);
        else foreach (uint v in _values) w.U32(v);
    }
}

/// <summary>A skill the server grants an Actor (ActiveSkillManager, Actor +0x598): Id is the instance's u16 (+0x40),
/// which the client uses in its skill messages; the action id (+0x42) comes from the data (GEPL row → GrantedEffect →
/// ActiveSkill → ActionTypes HASH16). Rows are GrantedEffectsPerLevel and GrantedEffectStatSetsPerLevel indices.
/// CooldownMs is the skill's cooldown, which the client takes from the record, not from the data.</summary>
public sealed record GrantedSupport(uint EffectsPerLevelRow, uint StatSetsPerLevelRow, uint Source = 0)
{
    public IReadOnlyList<uint> ExtraStatSets { get; init => field = Owned.List(value); } = [];
}

public sealed record GrantedSkill(ushort Id, uint EffectsPerLevelRow, uint StatSetsPerLevelRow,
    IReadOnlyList<(uint Key, int Value)>? Stats = null, uint CooldownMs = 0)
{
    public IReadOnlyList<(uint Key, int Value)>? Stats { get; init => field = Owned.List(value); } = Owned.List(Stats);
    public (uint Object, ushort Skill)? Parent { get; init; }
    /// <summary>The record's u8 → skill +0xcc: the charge the client lets the skill spend while it cools down
    /// (GrantedEffectsPerLevel CooldownBypassType: 1 Endurance, 2 Frenzy, 3 Power; 0x141ea4290, 0x141ea4560). At 0
    /// the client never used Flicker Strike during its cooldown, whatever the Frenzy Charges (live 2026-11-09).</summary>
    public byte CooldownBypassType { get; init; }
    /// <summary>Skill-record bit1 (0x02): retain native GEPL Vaal soul inputs, regardless of current cost or balance.</summary>
    public bool VaalResourcesEnabled { get; init; }
    /// <summary>Native support references (GEPL row and source metadata), read by 0x14219d650.</summary>
    public IReadOnlyList<GrantedSupport> Supports { get; init => field = Owned.List(value); } = [];
    /// <summary>The effect's additional stat sets (GrantedEffects StatSet2, e.g. Volcanic Fissure's), in order: each one's
    /// GrantedEffectStatSetsPerLevel row and stats. The record must carry one of each per set, or the client misreads it
    /// (and crashed, live 2026-10-23).</summary>
    public IReadOnlyList<(uint Row, IReadOnlyList<(uint Key, int Value)> Stats)> ExtraStatSets { get; init => field = Owned.Lists(value); } = [];
}

/// <summary>One native Actor ownership update; Source zero removes the object.</summary>
public readonly record struct MinionOwnershipChange(uint Id, ushort Source, ushort Type);

/// <summary>One ordinary stored-use budget; the native duration is base time, not wall time.</summary>
public readonly record struct SingleUseCooldownUpdate(ushort SkillId, float RemainingBaseSeconds,
    float TotalBaseSeconds, float RecoveryRate, int SpentUses = 1);

/// <summary>3-arm tagged variant payload inside S→C 0x02d9 (<c>0x1421b8d30</c>, table <c>0x1435e6c78</c>):
/// tags 0 and 2 carry raw little-endian u16 values; tag 1 carries a raw little-endian u32 value.</summary>
public readonly record struct EntityVariantValue(byte Tag, uint Value)
{
    public static EntityVariantValue Tag0(ushort value) => new(0, value);
    public static EntityVariantValue Tag1(uint value) => new(1, value);
    public static EntityVariantValue Tag2(ushort value) => new(2, value);
}

/// <summary>One entry of S→C 0x02d9 (<see cref="InstanceEntities.EntityVariantDelta"/>).</summary>
public readonly record struct EntityVariantDeltaEntry(uint EntityId, ushort Kind,
    (int X, int Y)? Position = null, EntityVariantValue? Variant = null);

/// <summary>ObjectMagicProperties rarity (flags bits 0-2 → +0x7c).</summary>
public enum MonsterRarity : byte { Normal = 0, Magic = 1, Rare = 2, Unique = 3 }

/// <summary>Little-endian writer for 0x2bb component blobs.</summary>
public sealed class BlobWriter
{
    [ThreadStatic] private static BlobWriter? _scratch;
    private const int MaxRetainedCapacity = 65536;
    private readonly List<byte> _b;

    public BlobWriter() => _b = [];
    private BlobWriter(int initialCapacity) => _b = new List<byte>(initialCapacity);

    internal static BlobWriter Rent()
    {
        var w = _scratch;
        if (w is not null)
        {
            _scratch = null;
            w._b.Clear();
            return w;
        }
        return new BlobWriter(4096);
    }

    internal static void Return(BlobWriter w)
    {
        w._b.Clear();
        if (w._b.Capacity <= MaxRetainedCapacity && _scratch is null)
            _scratch = w;
    }

    public int Length => _b.Count;
    internal ReadOnlySpan<byte> WrittenSpan => CollectionsMarshal.AsSpan(_b);
    internal void Clear() => _b.Clear();
    internal void SetByte(int index, byte value) => _b[index] = value;
    internal void Truncate(int length) => _b.RemoveRange(length, _b.Count - length);
    public byte[] ToArray() => [.. _b];
    /// <summary>
    /// The Positioned component (reader 0x141e323f0), written in the reader's order: x, y, rotation, u16 team (+0x1e0), u8
    /// flags0, u8 flags1, then flags0 0x20's uniform scale and x / y stretch, flags0 0x04's i32 and f32, flags1 0x02's
    /// pair, flags1 0x08's u8.
    /// <para>Blocking is the object type's own unless <paramref name="blocking"/> overrides it. The client's Positioned
    /// constructor (0x141e31ca0) copies the type's <c>blocking</c> (.ot Positioned, type +0x16; unset is false, the type
    /// constructor 0x141e281d0) into +0x1e5 bit 0x08 and clears +0x1e7. flags1 0x02's pair then sets +0x1e7 bit 0 and,
    /// in its second byte, that blocking bit. So the pair is written only to override.</para>
    /// <para><paramref name="dynamic"/>: flags1 0x20, +0x1e7 bit 1 (no static position: the walk grid gets the
    /// object's Hull only while its TriggerableBlockage is blocked). <paramref name="blocksNoWalker"/>: flags1 0x08 with 1,
    /// +0x1e6 bit 0x40 (the body test 0x141e65ae0 skips the object). <paramref name="flags0"/>: flags0's other bits (0x01,
    /// 0x80); 0x04 and 0x20 follow <paramref name="fixedHeight"/> and <paramref name="scale"/>.</para>
    /// </summary>
    public BlobWriter Positioned(int x, int y, float rotation = 0, ushort team = 0, float scale = 1, (int I, float F)? fixedHeight = null,
        bool? blocking = null, bool dynamic = false, bool blocksNoWalker = false, byte flags0 = 0)
    {
        bool scaled = scale != 1;
        byte f0 = (byte)((flags0 & ~0x24) | (scaled ? 0x20 : 0) | (fixedHeight is null ? 0 : 0x04));
        byte f1 = (byte)((blocking is null ? 0 : 0x02) | (blocksNoWalker ? 0x08 : 0) | (dynamic ? 0x20 : 0));
        I32(x).I32(y).F32(rotation).U16(team).U8(f0).U8(f1);
        if (scaled) F32(scale).F32(1).F32(1);
        if (fixedHeight is { } h) I32(h.I).F32(h.F);
        if (blocking is bool b) U8(0).U8((byte)(b ? 1 : 0));
        if (blocksNoWalker) U8(1);
        return this;
    }

    /// <summary>Positioned flags0 0x04's pair for a fixed height <paramref name="z"/> (world z, down): whole steps of
    /// -z / 7.8125 and the z itself, as a tile record's height (<see cref="Positioned"/>).</summary>
    public static (int I, float F) FixedHeight(float z) => ((int)MathF.Round(-z / 7.8125f), z);

    public BlobWriter U8(byte v) { _b.Add(v); return this; }
    public BlobWriter U16(ushort v) { _b.Add((byte)v); _b.Add((byte)(v >> 8)); return this; }
    public BlobWriter U32(uint v)
    {
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(CollectionsMarshal.AsSpan(_b).Slice(start, 4), v);
        return this;
    }
    public BlobWriter I32(int v) => U32((uint)v);
    public BlobWriter F32(float v) => U32(BitConverter.SingleToUInt32Bits(v));
    public BlobWriter Zeros(int n)
    {
        if (n <= 0) return this;
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + n);
        CollectionsMarshal.AsSpan(_b).Slice(start, n).Clear();
        return this;
    }
    public BlobWriter Bytes(ReadOnlySpan<byte> v)
    {
        if (v.IsEmpty) return this;
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + v.Length);
        v.CopyTo(CollectionsMarshal.AsSpan(_b).Slice(start, v.Length));
        return this;
    }
    /// <summary>u32 UTF-16 unit count, then the units (0x140e27600).</summary>
    public BlobWriter WStr32(string s)
    {
        U32((uint)s.Length);
        if (s.Length == 0) return this;
        int byteCount = checked(s.Length * 2);
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, checked(start + byteCount));
        Encoding.Unicode.GetBytes(s.AsSpan(), CollectionsMarshal.AsSpan(_b).Slice(start, byteCount));
        return this;
    }
    /// <summary>Unsigned compact int (stat keys and counts, 0x141e655b0), matching <see cref="InstanceProtocol.CompactUInt"/>.</summary>
    public BlobWriter CompactU(uint v)
    {
        if (v < 0x80) { _b.Add((byte)v); return this; }
        if (v < 0x4000) { _b.Add((byte)(0x80 | (v >> 8))); _b.Add((byte)v); return this; }
        if (v < 0x200000) { _b.Add((byte)(0xc0 | (v >> 16))); _b.Add((byte)(v >> 8)); _b.Add((byte)v); return this; }
        if (v < 0x10000000) { _b.Add((byte)(0xe0 | (v >> 24))); _b.Add((byte)(v >> 16)); _b.Add((byte)(v >> 8)); _b.Add((byte)v); return this; }
        _b.Add(0xf0); _b.Add((byte)(v >> 24)); _b.Add((byte)(v >> 16)); _b.Add((byte)(v >> 8)); _b.Add((byte)v);
        return this;
    }
    /// <summary>Signed compact int (stat values, 0x141e4c7e0), matching <see cref="InstanceProtocol.CompactInt"/>.</summary>
    public BlobWriter CompactI(int v)
    {
        uint u = (uint)v;
        if (v >= -0x40 && v < 0x40) { _b.Add((byte)(u & 0x7f)); return this; }
        if (v >= -0x2000 && v < 0x2000) { _b.Add((byte)(((u >> 8) & 0x3f) | 0x80)); _b.Add((byte)u); return this; }
        if (v >= -0x100000 && v < 0x100000) { _b.Add((byte)(((u >> 16) & 0x1f) | 0xc0)); _b.Add((byte)(u >> 8)); _b.Add((byte)u); return this; }
        if (v >= -0x4000000 && v < 0x4000000) { _b.Add((byte)(((u >> 24) & 0x0f) | 0xe0)); _b.Add((byte)(u >> 16)); _b.Add((byte)(u >> 8)); _b.Add((byte)u); return this; }
        _b.Add(0xf0); _b.Add((byte)(u >> 24)); _b.Add((byte)(u >> 16)); _b.Add((byte)(u >> 8)); _b.Add((byte)u);
        return this;
    }
    /// <summary>Compact count, then (compact key, compact value) pairs: a stats list (0x1424d65c0 per pair).</summary>
    public BlobWriter Stats(IReadOnlyList<(uint Key, int Value)>? stats)
    {
        int count = stats?.Count ?? 0;
        CompactU((uint)count);
        for (int i = 0; i < count; i++)
        {
            var (k, v) = stats![i];
            CompactU(k).CompactI(v);
        }
        return this;
    }
}

/// <summary>
/// The smallest component blob for a player object (`Metadata/Characters/{class}`), every optional part off. Components
/// are serialized in the created object's component order, which was traced live with Frida (2026-10-16): 12 components,
/// of which these read data, in this order: Positioned, comp1 (vtable 0x1435e7f88, 0x1421c98b0, stats-like), comp3
/// (0x1435a7a20, 0x141e14b30, u16-counted entries), Life, Animated, Player (0x143470e78), Inventories, comp9 (0x14347a818,
/// 0x1421993f0). Pathfinding and 0x1435aa590 read nothing. Comps 10/11 (0x1434730b8, 0x143476978) are still unverified.
/// </summary>
public sealed record PlayerObject(string Name, byte ClassIndex, int GridX, int GridY,
    uint Life, uint Mana, uint EnergyShield = 0, uint Experience = 0, string? AnimatedObject = null,
    IReadOnlyList<GrantedSkill>? Skills = null, IReadOnlyList<(uint Key, int Value)>? Stats = null,
    IReadOnlyList<VisibleItem>? Equipped = null, IReadOnlyCollection<int>? QuestFlags = null,
    uint ManaReserved = 0, uint LifeReserved = 0, ushort Hideout = 0, ushort Hideout2 = 0,
    IReadOnlyCollection<int>? LeagueQuestFlags = null,
    ushort Portrait = 0, IReadOnlyList<VaalSoulBudget>? Souls = null, ushort PortraitFrame = 0)
{
    // The positional reserved fields are flat points. The client adds ceil(max * bp / 10000).
    public ushort LifeReservedBp { get; init; }
    public ushort ManaReservedBp { get; init; }

    // The connection keeps its player's record: its lists are the record's own (Owned).
    public IReadOnlyList<GrantedSkill>? Skills { get; init => field = Owned.List(value); } = Owned.List(Skills);
    public IReadOnlyList<(uint Key, int Value)>? Stats { get; init => field = Owned.List(value); } = Owned.List(Stats);
    public IReadOnlyList<VisibleItem>? Equipped { get; init => field = Owned.List(value); } = Owned.List(Equipped);
    public IReadOnlyCollection<int>? QuestFlags { get; init => field = Owned.Collection(value); } = Owned.Collection(QuestFlags);
    public IReadOnlyCollection<int>? LeagueQuestFlags { get; init => field = Owned.Collection(value); } = Owned.Collection(LeagueQuestFlags);
    public IReadOnlyList<VaalSoulBudget>? Souls { get; init => field = Owned.List(value); } = Owned.List(Souls);

    /// <summary>The blob's first byte (0x141ec4a40: bit 1 = 0x02 wakes the object on creation). Retail sets 0x02 on every
    /// player create; default stays 0 so existing Core unit tests keep their exact byte assertions.</summary>
    public byte ObjectFlags { get; init; }
    /// <summary>Life component flags byte (0x141e72810). Retail sends 1 on player creates; default stays 0 for existing Core tests.</summary>
    public byte LifeFlags { get; init; }
    /// <summary>Trailing f32 at Stats +0x2c and byte at +0x30 (retail sends 3.0f and 1; defaults stay 0 for existing Core tests).</summary>
    public float StatsTrailingFloat { get; init; }
    public byte StatsTrailingFlag { get; init; }

    /// <summary>Start in the client's washed-up beach state, which handles lying down and getting up on input.</summary>
    public bool WashedUp { get; init; }
    public float Rotation { get; init; }
    // All seven 3.29.3b character .act files put WashedUp at stance index 68 (0 is the base stance).
    public const byte WashedUpStance = 68;
    /// <summary>Animation.dat row 6 (<c>Death</c>): written after stance in Actor creation (0x1421993f0) when Life == 0.</summary>
    public const byte DeadPoseAnimation = 6;
    /// <summary>Clip index within <see cref="DeadPoseAnimation"/> when created dead (<c>Life == 0</c>).</summary>
    public byte DeadPoseClip { get; init; }
    /// <summary>The Player component's index in the player object's component order (04 §3).</summary>
    public const byte PlayerComponentIndex = 6;
    /// <summary>The Animated component's index in the same order.</summary>
    public const byte AnimatedIndex = 5;

    /// <summary>The Actor's leading path (0x1421993f0): an .act file that replaces the type's own animation set, which a
    /// replacement <see cref="AnimatedObject"/> of another rig needs (a morph: 23-microtransactions.md §3). Null or
    /// empty keeps the class's.</summary>
    public string? ActorFile { get; init; }

    /// <summary>The Pantheon gods (Player +0x1ae major, +0x1ad minor): PantheonPanelLayout row + 1, 0 = none.</summary>
    public byte PantheonMajor { get; init; }
    public byte PantheonMinor { get; init; }

    /// <summary>The Descendancy.dat row the client's tree panel draws as the second ascendancy layer (Player +0x1b0):
    /// Affliction's Wildwood specialisations and the 3.29 Bloodline classes, 0 = none.</summary>
    public byte Descendancy { get; init; }

    /// <summary>Byte length of the Player component's hideout-unlock bitset (+0x1e8, 66 bits used: 0..65).</summary>
    public const int HideoutUnlockByteLength = 9;

    /// <summary>Highest bit index stored in the Player component's hideout-unlock bitset (+0x1e8; 66 is the always-unlocked sentinel).</summary>
    public const int MaxHideoutUnlockBit = 65;

    /// <summary>The 9-byte hideout-unlock bitset written at Player +0x1e8 (shared by <c>HideoutNPCs.NPCMasterKey</c>
    /// and <c>FixedHideoutDoodadTypes.__col4</c>). Null writes 9 zero bytes (preserving default byte assertions).</summary>
    public IReadOnlyCollection<int>? HideoutUnlockBits { get; init; }

    /// <summary>Packs 0-based hideout-unlock bit indices (0..65) into the 9-byte Player +0x1e8 wire buffer.</summary>
    public static byte[] PackHideoutUnlockBits(IEnumerable<int>? bits)
    {
        var buf = new byte[HideoutUnlockByteLength];
        if (bits is null) return buf;
        foreach (int bit in bits)
            if ((uint)bit <= MaxHideoutUnlockBit)
                buf[bit >> 3] |= (byte)(1 << (bit & 7));
        return buf;
    }

    /// <summary>The player's item-allocation key (Player +0x188): a WorldItem whose owner u32 equals it is allocated to
    /// this player, and the ground label (0x140c998a0) colours others' allocated items while their timer runs. 0 = none.</summary>
    public uint AllocationKey { get; init; }

    /// <summary>The Inventories component's index in the player object's component order (04 §3).</summary>
    public const byte InventoriesComponentIndex = 8;

    /// <summary>Inventories (0x141e22490): u8 n × (u8 slot, visible item 0x1424fb090), then u8 m × u16 (skill ids the
    /// client re-binds). The same bytes update it later (0x2bc, slot 17 forwards to slot 20).</summary>
    internal static void WriteInventories(BlobWriter w, IReadOnlyList<VisibleItem>? equipped)
    {
        w.U8((byte)(equipped?.Count ?? 0));
        foreach (var e in equipped ?? []) e.Write(w);
        w.U8(0);
    }

    /// <summary>
    /// A set of flags as the Player component keeps its quest flags (+0x1b8; reader 0x141e89be0, test 0x14012ae40): u16
    /// count, then per block of 64 flags in ascending order u8 block (flag &gt;&gt; 6) and u64 LE bits (bit flag &amp; 63).
    /// Quest flags are QuestFlags.dat rows. Flags above 16383 do not fit and are skipped.
    /// </summary>
    public static void WriteFlagSet(BlobWriter w, IEnumerable<int>? flags)
    {
        var blocks = new SortedDictionary<int, ulong>();
        foreach (int f in flags ?? [])
            if (f >= 0 && f < 256 * 64) blocks[f >> 6] = blocks.GetValueOrDefault(f >> 6) | 1UL << (f & 63);
        w.U16((ushort)blocks.Count);
        foreach (var (block, bits) in blocks) w.U8((byte)block).U32((uint)bits).U32((uint)(bits >> 32));
    }

    void WriteHeader(BlobWriter w)
    {
        w.U8(ObjectFlags);  // object flags (0x141ec4a40: bit0 → +0x8c|0x80, bit1 → +0x8d|2)
        w.U8(0);            // base data entry count (0x141dedf80)
        // Positioned (BlobWriter.Positioned): the type's +0x21 prefix (Sector) is off; blocking is the character type's
        // own (true for every class's .ot).
        w.Positioned(GridX, GridY, Rotation);
        // comp1 = Stats (0x1421c98b0): compact-int count of (compact-int key, value) pairs, then u32 +0x28, f32 +0x2c, u8
        // +0x30. Keys are the client's stat ids (Stats.dat row + 1).
        w.Stats(Stats).U32(0).F32(StatsTrailingFloat).U8(StatsTrailingFlag);
        // comp3 = Buffs (0x141e14b30): u16 entry count (active buffs are published via AreaBuffs so instance ids stay owned).
        w.U16(0);
        // Life (0x141e72890): life, mana and energy shield pools (0x141e72410), then a flags byte (0x141e72810).
        Pool(w, Life, LifeReserved, LifeReservedBp);
        Pool(w, Mana, ManaReserved, ManaReservedBp);
        Pool(w, EnergyShield);
        w.U8(LifeFlags);
        // Animated (0x141e5afd0): flags. Bit0 + !bit1: u32 char count + UTF-16LE animated-object path; the client loads it
        // when it differs from the current one or none is set (+0x260 null), creating the 0x308-byte AO instance.
        if (AnimatedObject is null) w.U8(0);
        else w.U8(1).WStr32(AnimatedObject);
        // Player (0x141e84300).
        w.WStr32(Name)
         .U8(ClassIndex)     // Characters.dat row; bit5 and bits6-7 are the ascendancy (0x14215d6d0)
         .U32(Experience)    // 0x141e85da0 → +0x18c; the level is derived from it (+0x1ac)
         .U32(AllocationKey) // +0x188: the item-allocation key (WorldItem owner)
         .U16(PortraitFrame) // +0x1a8: the portrait frame (MicrotransactionSocialFrameVariations Index, 0 = the default)
         .U16(Portrait)      // +0x1aa: the portrait variation (MicrotransactionCharacterPortraitVariations __col1, 0 = the class's)
         ;
        WriteFlagSet(w, QuestFlags);   // the quest flags (+0x1b8, 0x141e89be0)
        // The league quest flags (+0x1d0, same layout; WorldAreas __col60 values − 1): bit = id − 1 of the client's built-in
        // name table (0x142fcb390), e.g. UnlockedMapDevice 350 → bit 349, which the map device's Targetable requires (21-hideouts.md §1).
        WriteFlagSet(w, LeagueQuestFlags);
        if (HideoutUnlockBits is { Count: > 0 } unlockBits)
            foreach (byte b in PackHideoutUnlockBits(unlockBits)) w.U8(b);
        else
            w.Zeros(HideoutUnlockByteLength); // raw +0x1e8
        w
         .U16(Hideout).U16(Hideout2)   // Hideouts.dat keys (HASH16; 0 finds no row): the character's hideout (21-hideouts.md §1)
         .U8((byte)(WashedUp ? 1 : 0)) // +0x1b1 (non-zero → "WashedUp" state)
         .U8(PantheonMajor)  // +0x1ae: the major Pantheon god, PantheonPanelLayout row + 1 (0 = none; campaign/pantheon.md §5)
         .U8(PantheonMinor)  // +0x1ad: the minor god, the same way
         .U8(Descendancy)    // +0x1b0: the Descendancy.dat row (the Bloodline/Wildwood second ascendancy layer, 0 = none)
         .U8(0)              // +0x1af
         .U8(0)              // +0x238
         .U32(0)             // u32 count + u32 list (vtable +0x158)
         .U8(0);             // microtransaction counters (0x141e89d10)
        WriteInventories(w, Equipped);   // Inventories (0x141e22490): what the model wears
        // comp9 = Actor (0x1421993f0): u32-counted UTF-16 string, u16 +0x21c, u8 stance; when Life <= 0 (0x1421995dc),
        // two dead-pose bytes follow (Animation.dat row → +0x230, clip index → +0x234); then u32 +0x26c, u32 +0x274
        // and its vtable+0xa0 reader 0x142199c20 (two flag bytes: f0 0x40 = the skill list 0x14219e480).
        // Player's WashedUp flag selects that stance, but Actor is read afterwards and replaces it with this byte.
        w.WStr32(ActorFile ?? "").U16(0).U8(WashedUp ? WashedUpStance : (byte)0);
        if (Life == 0) w.U8(DeadPoseAnimation).U8(DeadPoseClip);
        w.U32(0).U32(0);
    }

    public byte[] Blob()
    {
        var w = new BlobWriter();
        WriteHeader(w);
        if (Skills is { Count: > 0 } || Souls is { Count: > 0 })
        {
            w.U8(0x40).U8(0);
            WriteSkillList(w, Skills ?? [], Souls);
        }
        else w.U8(0).U8(0);
        w.U8(0);            // tasks (0x141ee6950)
        return w.ToArray();
    }

    /// <summary>Splits <see cref="Skills"/> when the full <see cref="Blob"/> exceeds <paramref name="maxBlobBytes"/>
    /// or the u8 skill-count limit (255) so <c>0x02bb CreateObject</c> stays valid; overflow skills follow via <c>0x02bc</c>.</summary>
    public (PlayerObject Fitted, IReadOnlyList<GrantedSkill> OverflowSkills) FitSkillList(
        int maxBlobBytes = InstanceEntities.MaxSkillBlobBytes) => FitSkillList(out _, maxBlobBytes);

    /// <summary>Single-pass <see cref="FitSkillList(int)"/> that also returns the encoded <c>Fitted</c> blob so callers
    /// do not serialize the <see cref="PlayerObject"/> twice.</summary>
    public (PlayerObject Fitted, IReadOnlyList<GrantedSkill> OverflowSkills) FitSkillList(
        out byte[] fittedBlob, int maxBlobBytes = InstanceEntities.MaxSkillBlobBytes)
    {
        if (Skills is not { Count: > 0 })
        {
            fittedBlob = Blob();
            return (this, []);
        }
        var w = new BlobWriter();
        WriteHeader(w);
        w.U8(0x40).U8(0);
        int countOffset = w.Length;
        w.U8(0);
        int suffixBytes = 1 + 12 * (Souls?.Count ?? 0) + 4 + 1;
        int fittedCount = 0;
        for (int i = 0; i < Skills.Count && fittedCount < 255; i++)
        {
            int beforeSkill = w.Length;
            WriteSkillRecord(w, Skills[i]);
            if (fittedCount > 0 && w.Length + suffixBytes > maxBlobBytes)
            {
                w.Truncate(beforeSkill);
                break;
            }
            fittedCount++;
        }
        w.SetByte(countOffset, (byte)fittedCount);
        WriteSoulBudgets(w, Souls);
        w.U32(0);
        w.U8(0);            // tasks (0x141ee6950)
        fittedBlob = w.ToArray();
        if (fittedCount == Skills.Count)
            return (this, []);
        return (this with { Skills = [.. Skills.Take(fittedCount)] }, [.. Skills.Skip(fittedCount)]);
    }

    /// <summary>Actor slot 20, f0 0x40 (0x14219e480): u8 n × skill (0x14219d650), u8 m × (u32 row, u32, u32), u32 k ×
    /// (u16 skill id, u32 c × 4 u32). Each skill: u16 id (+0x40), the GrantedEffectsPerLevel reference (0x1424a7890:
    /// u8 → +0x10, u32 GEPL row, then a GrantedEffectStatSetsPerLevel reference 0x1424a7460: u8 a [u8 if a], u32 GESSPL
    /// row; then one more stat-set reference per entry of the effect's additional stat sets, GrantedSkill.ExtraStatSets), u8
    /// flags (bit0 → u32 parent object id + u16, bit1 retains Vaal soul inputs), u8 support count ×
    /// (GEPL and stat-set references, u32), u32, u32, u32, u8, then the
    /// skill's stats (compact count × compact key, compact value) and one such stat list per additional stat set.</summary>
    /// <summary>The Actor's index in the player object's component order (04 §3).</summary>
    public const byte ActorComponentIndex = 9;

    internal static void WriteSkillList(BlobWriter w, IReadOnlyList<GrantedSkill> skills,
        IReadOnlyList<VaalSoulBudget>? souls = null)
    {
        w.U8(checked((byte)skills.Count));
        foreach (var s in skills) WriteSkillRecord(w, s);
        WriteSoulBudgets(w, souls);
        w.U32(0);
    }

    internal static void WriteSoulBudgets(BlobWriter w, IReadOnlyList<VaalSoulBudget>? souls)
    {
        w.U8(checked((byte)(souls?.Count ?? 0)));
        foreach (var s in souls ?? []) w.U32(s.ActiveSkillsRow).U32(s.Capacity).U32(s.Current);
    }

    /// <summary>One skill record (<c>0x14219d650</c>), as the 0x40 list and the 0x20 update carry it.</summary>
    internal static void WriteSkillRecord(BlobWriter w, GrantedSkill s)
    {
        w.U16(s.Id)
         .U8(0).U32(s.EffectsPerLevelRow)      // GEPL reference
         .U8(0).U32(s.StatSetsPerLevelRow);    // its stat set
        foreach (var (row, _) in s.ExtraStatSets) w.U8(0).U32(row);   // one more stat-set reference per additional set
        // 0x14219df60: without bit1 a raw Vaal stored-use count makes the constructor zero its soul inputs.
        w.U8((byte)((s.VaalResourcesEnabled ? 2 : 0) | (s.Parent is not null ? 1 : 0)));
        if (s.Parent is { } parent) w.U32(parent.Object).U16(parent.Skill);
        w.U8(checked((byte)s.Supports.Count));
        foreach (var support in s.Supports)
        {
            w.U8(0).U32(support.EffectsPerLevelRow).U8(0).U32(support.StatSetsPerLevelRow);
            foreach (uint row in support.ExtraStatSets) w.U8(0).U32(row);
            w.U32(support.Source);
        }
        w
         // → skill +0xc0, +0xc4, +0xc8, +0xcc (0x141eedc30). +0xc8 is the cooldown in ms: with it and the stat
         // virtual_total_cooldown_count the client keeps the skill's cooldown and shows it on the skill bar
         // (0x141ef0f00 creates the cooldown record only when it is not 0; live 2026-10-21).
         .U32(0).U32(0).U32(s.CooldownMs).U8(s.CooldownBypassType)
         .Stats(s.Stats);                      // the skill's own stats
        foreach (var (_, stats) in s.ExtraStatSets) w.Stats(stats);   // and one stat list per additional set
    }

    /// <summary>One Life pool (0x141e72410): u32 +0x30 current, u32 +0x10 reserved (flat), i16 +0x14 reserved share in
    /// 1/100 % (reserved = flat + ceil(max × it / 10000), 0x1401f2340), u32 +0x28, f32 +0x40 recharge delay: seconds
    /// left before the pool recharges (the tick counts it down and starts the recharge at 0, 0x141e718c0). The maximum is not in the blob:
    /// the client computes it from stats (Witch level 1: life 50, mana 40). Live 2026-10-16: sending 50 in both u32 showed
    /// "Life 50/50 Reserved 50" and "Mana 50/40 Reserved 40", i.e. +0x30 is current and +0x10 a reserve clamped to the
    /// maximum.</summary>
    private static void Pool(BlobWriter w, uint current, uint reserved = 0, ushort reservedPermyriad = 0,
        float rechargeDelay = 0) =>
        w.U32(current).U32(reserved).U16(reservedPermyriad).U32(0).F32(rechargeDelay);
}

/// <summary>
/// An Eldritch Altar world object (<c>Metadata/MiscellaneousObjects/PrimordialBosses/TangleAltar</c> or
/// <c>CleansingFireAltar</c>, extending <c>InfluenceAltar.ot</c>). Components in wire order (<c>read = 5</c>):
/// <c>Positioned</c> (0), <c>BaseEvents</c> (1, server-only), <c>Animated</c> (2), <c>StateMachine</c> (3, shared states
/// <c>activated</c> and <c>doodads</c>), <c>MinimapIcon</c> (4).
/// <para>
/// Altar choices are carried in the entity's <c>BaseData</c> map (<c>0x141dedf80</c> / <c>0x141dfe5a0</c> dispatch
/// table[8] = <c>0x141e00330</c>, read by <c>BaseData_GetInt32Array @ 0x1402bd900</c> from <c>AltarUI @ 0x140c78140</c>):
/// each present entry uses <c>elemType = 8</c> (<c>i32 LE[]</c>) where <c>values[0] = Mods.HASH32</c> and
/// <c>values[1..]</c> are the rolled stat values in the mod's non-null stat order.
/// </para>
/// </summary>
public sealed record PrimordialAltarObject(
    int GridX,
    int GridY,
    IReadOnlyList<PrimordialAltarObject.BaseDataEntry> Entries,
    bool Activated = false,
    bool Doodads = true,
    float Rotation = 0,
    bool Awake = true)
{
    public const string TanglePath = "Metadata/MiscellaneousObjects/PrimordialBosses/TangleAltar";
    public const string CleansingFirePath = "Metadata/MiscellaneousObjects/PrimordialBosses/CleansingFireAltar";

    /// <summary>Wire <c>BaseData</c> element type for <c>int32[]</c> (<c>0x141e00330</c> → <c>0x1402bd900</c>).</summary>
    public const byte Int32ArrayElemType = 8;

    /// <summary>Component index of <c>StateMachine</c> in <c>InfluenceAltar.ot</c>: Positioned(0), BaseEvents(1), Animated(2), StateMachine(3), MinimapIcon(4).</summary>
    public const byte StateMachineIndex = 3;

    // Exact 12 BaseData u32 LE key hashes verified in AltarUI (0x140c78322..0x140c786f7).
    public const uint Choice1DownsidePrimary = 0x25627829;
    public const uint Choice1DownsideExtra1 = 0x6fbf2afe;
    public const uint Choice1DownsideExtra2 = 0xe4ec0e1d;
    public const uint Choice1UpsidePrimary = 0xbdc9f3e4;
    public const uint Choice1UpsideExtra1 = 0x1b640097;
    public const uint Choice1UpsideExtra2 = 0xaa52cada;

    public const uint Choice2DownsidePrimary = 0xf02a2d1a;
    public const uint Choice2DownsideExtra1 = 0x9ff9f010;
    public const uint Choice2DownsideExtra2 = 0x4f299c61;
    public const uint Choice2UpsidePrimary = 0x0a00dad4;
    public const uint Choice2UpsideExtra1 = 0x8d2f66e3;
    public const uint Choice2UpsideExtra2 = 0x0bf38232;

    /// <summary>The Memory Altar has its own UI (<c>0x140c9c500</c>), which reads only these two keys: one modifier for
    /// each half.</summary>
    public const uint MemoryAltarChoice1 = 0xa65b6ae2;
    public const uint MemoryAltarChoice2 = 0xde45464e;

    public readonly record struct BaseDataEntry(uint KeyHash, uint ModHash32, IReadOnlyList<int> StatValues);

    public static byte[] ActivatedUpdate(uint entityId, bool doodads = true) =>
        InstanceEntities.StateMachineUpdate(entityId, StateMachineIndex, new StateMachineData([1, doodads ? 1 : 0], 0));

    public byte[] Blob()
    {
        var entries = Entries.Where(e => e.ModHash32 != 0).ToList();
        if (entries.Count > byte.MaxValue) throw new ArgumentException("Too many BaseData entries.", nameof(Entries));
        var w = new BlobWriter();
        w.U8(Awake ? (byte)2 : (byte)0);
        w.U8((byte)entries.Count);
        foreach (var entry in entries)
        {
            int valueCount = 1 + entry.StatValues.Count;
            if (valueCount > byte.MaxValue) throw new ArgumentException("Too many stat values for BaseData entry.");
            w.U32(entry.KeyHash).U8(0).U8((byte)valueCount).U8(Int32ArrayElemType);
            w.I32(unchecked((int)entry.ModHash32));
            for (int i = 0; i < entry.StatValues.Count; i++)
                w.I32(entry.StatValues[i]);
        }
        w.Positioned(GridX, GridY, Rotation);                                       // 0: Positioned
        // 1: BaseEvents is server_only = true (no wire bytes)
        w.U8(0);                                                                    // 2: Animated (type's .ao)
        new StateMachineData([Activated ? 1 : 0, Doodads ? 1 : 0], 0).Write(w);    // 3: StateMachine (activated, doodads)
        w.U8((byte)(Activated ? 0x06 : 0x00));                                      // 4: MinimapIcon
        w.U8(0);                                                                    // tasks
        return w.ToArray();
    }
}
