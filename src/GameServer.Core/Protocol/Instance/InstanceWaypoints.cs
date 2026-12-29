using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Waypoints (Agents/docs/protocol/16-waypoints.md): the character's unlocked waypoints (S→C 0x4c), the World panel opened
/// for travel (S→C 0x7b kind 0) and the travel request from it (C→S 0x4d).
/// </summary>
public static class InstanceWaypoints
{
    public const ushort WaypointsId = 0x4c, OpenUiId = 0x7b, TravelId = 0x4d, VisitHideoutId = 0x17a, VisitMenagerieId = 0x17b, VisitDelveHubId = 0x17d, VisitSanctumId = 0x17e, VisitKingsmarchId = 0x181, VisitChayulaHubId = 0x182, VisitDeepwaterHubId = 0x183, VisitHeistHubId = 0x184, VisitGuildHideoutId = 0x185;

    /// <summary>C→S 0x185: the World panel's Guild Hideout pin (SpecialMapPins GuildHideout), 7 bytes.</summary>
    public const int VisitGuildHideoutLength = 7;

    /// <summary>C→S 0x17d: the World panel's Mine Encampment pin (SpecialMapPins DelveHub), 6 bytes: u32 BE the waypoint
    /// object the panel was opened from (live 2026-10-30: <c>017D 00002F00</c>).</summary>
    public const int VisitDelveHubLength = 6;

    /// <summary>C→S 0x17e: the World panel's Forbidden Sanctum pin (SpecialMapPins SanctumHub), 7 bytes: u32 BE the waypoint
    /// object, u8 (live 2026-10-30: <c>017E 00002F00 00</c>).</summary>
    public const int VisitSanctumLength = 7;

    /// <summary>C→S 0x181: the World panel's Kingsmarch pin, 7 bytes as 0x17e (live 2026-10-30: <c>0181 00002F00 00</c>).
    /// The pins' messages follow their SpecialMapPins order without the Labyrinth and Synthesis: 0x17a Hideout … 0x17d
    /// Mine Encampment, 0x17e Sanctum, 0x181 Kingsmarch.</summary>
    public const int VisitKingsmarchLength = 7;

    /// <summary>C→S 0x184: the World panel's Rogue Harbour pin (SpecialMapPins HeistHub), 6 bytes: u32 BE the waypoint
    /// object (live 2026-10-30: <c>0184 00002F00</c>).</summary>
    public const int VisitHeistHubLength = 6;

    /// <summary>C→S 0x182: the World panel's Monastery of the Keepers pin (SpecialMapPins BrequelHub), 7 bytes as 0x17e
    /// (live 2026-10-30: <c>0182 00002F00 00</c>).</summary>
    public const int VisitChayulaHubLength = 7;

    /// <summary>C→S 0x183: the World panel's Deepwater pin (SpecialMapPins DeepwaterHub, The Sovereign), 7 bytes: u32 BE the
    /// waypoint object (widget +0x524), u8 1 when Ctrl is held (sender 0x140aa3880). The pin is enabled only while the
    /// league category (0x1d +0x28) equals its <c>__col5</c>, 59.</summary>
    public const int VisitDeepwaterHubLength = 7;

    /// <summary>
    /// C→S 0x17a / 0x17b (class 0x1435ca280, writer 0x141fa1fb0): the World panel's Hideout / Menagerie pin, opened from
    /// a waypoint. Compact wide string (<see cref="LoginWriter.WStr"/>, 0x140e0b250): the character whose hideout to go
    /// to (the player's own name for its own), u32 BE: the waypoint object the panel was opened from, u8 (0 seen).
    /// 21-hideouts.md §3.
    /// </summary>
    public sealed record VisitHideout(string Character, uint Waypoint, byte Flag);

    /// <summary>The length of a 0x17a/0x17b at the start of <paramref name="data"/>, or null until complete (or invalid).</summary>
    public static int? VisitHideoutLength(ReadOnlySpan<byte> data) =>
        MeasureVisitHideoutLength(data, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasureVisitHideoutLength(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 2) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(data[2..], out int nameLength);
        if (status != WireMeasure.Ok) return status;
        int total = 2 + nameLength + 5;
        if (data.Length < total) return WireMeasure.Incomplete;
        length = total;
        return WireMeasure.Ok;
    }

    public static VisitHideout ReadVisitHideout(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.WStr(), r.U32(), r.U8());
    }

    /// <summary>Bytes of the unlocked-waypoint bitset (152 bits; the client reads at most 150 waypoint areas).</summary>
    public const int BitsetLength = 19;

    /// <summary>S→C 0x7b kind that opens the World panel in waypoint mode (0x142169dd0 case 0: listeners at instance
    /// +0xff8 → 0x140dcae00 → 0x140aafe50 → each panel's 0x140aa2b10).</summary>
    public const byte WorldPanelUi = 0;

    /// <summary>S→C 0x7b kind 5: the older map device window (listeners at instance +0x1778 → HUD 0x140dcb230;
    /// mode 0xd). It has no Atlas node selection; kind 0x2b opens the hideout's Atlas map device instead.
    /// 21-hideouts.md §4.</summary>
    public const byte MapDeviceUi = 5;

    /// <summary>S→C 0x7b kind 7: the Labyrinth Divine Font (<c>LabyrinthCraftingWindow</c> in the screen table at
    /// 0x142fd89f0; instance +0x18f8, the u32s unused). S→C 0x0246 only fills its options (instance +0xd898) and
    /// does not open it.</summary>
    public const byte LabyrinthCraftingUi = 7;

    /// <summary>S→C 0x7b kind 0x1a: <c>IncursionCorruptionWindow</c>, the Corruption Altar (handler 0x140dd98d0, setter
    /// 0x1404e0f00 on the window at UI +0x840). The first u32 picks its text: 0 ClientStrings 3976 "Corrupts an item,
    /// modifying it unpredictably.", 1 row 3977 (the Temple's, which may destroy the item). The second is an inventory id:
    /// the window has no slot, only a button that shows while that inventory holds exactly one item and uses it as
    /// currency (C→S 0x71 from that inventory). The item must be there before the window opens.</summary>
    public const byte IncursionCorruptionUi = 0x1a;

    /// <summary>S→C 0x7b kind 0x2b: HideoutMapDeviceScreen, the Atlas map device with the four starting nodes
    /// (C→S 0x00e7 picks one). 21-hideouts.md §4.</summary>
    public const byte HideoutMapDeviceUi = 0x2b;

    /// <summary>S→C 0x7b kind 0x11: the Atlas **passive tree** screen (HUD +0x668, listener 0x140dcb810), not the map screen.</summary>
    public const byte AtlasUi = 0x11;

    /// <summary>S→C 0x7b kind 0x13: the Atlas screen (HUD +0x660, listener 0x140dcb750). Passing <c>a = 1</c> enables
    /// Atlas Scrying mode (<c>[atlas+0x3d8] = 1</c>) and stores <c>b</c> as the scrying source object id (<c>+0x3dc</c>).</summary>
    public const byte AtlasScryingUi = 0x13;

    /// <summary>S→C 0x7b kind 0x33: instance +0x22f8 → HUD virtual +0x8e0 (0x140dd8e80) → 0x140c3e780.
    /// The first u32 is the CraftingBenchTypes row (0: ordinary bench, 1: runesmithing), not an object id.</summary>
    public const byte CraftingBenchUi = 0x33;

    /// <summary>Harvest crafting: 0x7b kind 0x39 -> instance +0x4ef8 -> HUD virtual +0xcc0
    /// (PC 0x140dcc6d0, controller 0x140d8aec0). Recipes are populated from HarvestCraftOptions.dat.</summary>
    public const byte HorticraftingUi = 0x39;
    // 0x142169dd0 case 0x37 -> +0x5278 -> LAB_140dabf28 -> HUD +0xcf8 -> 0x140dcc9e0.
    public const byte HeistLockerUi = 0x37;
    /// <summary>S→C 0x7b kind 0x3b: <c>ExpeditionMapWindow</c> (Dannig's Expedition Logbook map, row 41 <c>ExpeditionMapMission</c>).</summary>
    public const byte ExpeditionMapUi = 0x3b;
    /// <summary>S→C 0x7b kind 0x3c: <c>ExpeditionStorageWindow</c> (Expedition Locker, row 69 <c>ExpeditionStorage1</c>).</summary>
    public const byte ExpeditionLockerUi = 0x3c;
    /// <summary>S→C 0x7b kind 0x40: <c>SentinelStorageUI</c> (Sentinel Locker, row 73 <c>SentinelStorage1</c>).</summary>
    public const byte SentinelLockerUi = 0x40;
    /// <summary>S→C 0x7b kind 0x46: <c>RelicStorage</c> (Sanctum Relic Locker, row 77 <c>RelicStorage1</c>).</summary>
    public const byte RelicLockerUi = 0x46;
    /// <summary>S→C 0x7b kind 0x51: <c>NecropolisStorage</c> (Necropolis Morgue/Locker, row 85 <c>NecropolisStorage1</c>).</summary>
    public const byte NecropolisLockerUi = 0x51;

    /// <summary>S→C 0x7b kind 9: the Trial Plaque window (AscendancyMapWindowTitle; built by 0x140b71170, the live HUD's
    /// +0x7e8 from 0x140dad910): instance +0x19f8 → 0x140dcb2d0 (registered by 0x140dba5d0). Its trial icons light from
    /// the trials' flags (0x140b71750 → 0x141f6fb00), not from the message. Kind 0x66 (HUD virtual +0x1028, the live
    /// HUD's +0xa30) is Mirage's Wishes window instead (live 2026-10-31).</summary>
    public const byte TrialPlaqueUi = 9;
    /// <summary>The Labyrinth map (LabyrinthMapWindow in the client's screen table at 0x142fd89f0). The first u32 is a
    /// LabyrinthSectionLayout row (0 none, 0x140bcea20 → window +0x358): the map (0x140bcde20) draws the connection between
    /// the current room and that row's room with ConnectionGreen when both are shown (0x1cb); a connection to a room not
    /// shown is ConnectionFaded.</summary>
    public const byte LabyrinthMapUi = 0x0f;
    /// <summary>The Labyrinth's choice of difficulty at the plaza (LabyrinthSelectWindow in the screen table).</summary>
    public const byte LabyrinthSelectUi = 0x10;

    /// <summary>C→S 0x212 (3 bytes, writer 0x140e27920, sent by 0x140bd3970): the Labyrinth the select window chose,
    /// u8 1 Normal … 4 Eternal (live 2026-11-03: Normal sent 1).</summary>
    public const ushort LabyrinthChosenId = 0x212, LabyrinthChosenLength = 3;

    /// <summary>The Ascendancy Chamber's font: kind 0x0a has no screen-table name; the client passes the player's class byte
    /// (+0x158) to its listeners (instance +0x1a78, <c>0x140dcb330</c>), which open the class selector
    /// (AscendancyClassSelectorWindow, <c>0x140b6da40</c>) for an unascended character or one whose tree (0x33) lists no
    /// main ascendancy node (descendancy nodes do not count), else the passive tree. The selector marks the current
    /// class and sends C→S 0x39 for a re-choice as for the first one.</summary>
    public const byte AscendancySelectUi = 0x0a;

    /// <summary>C→S 0x39 (3 bytes, writer 0x140e27920, sent by the selector's Ascend, <c>0x140b6f890</c>): u8 the chosen
    /// Ascendancy.dat row. 0x3a (<c>0x140b6fa70</c>) is the same for a Descendancy row.</summary>
    public const ushort AscendancyChosenId = 0x39, AscendancyChosenLength = 3;
    /// <summary>C→S 0x3a: the Descendancy selector's Accept (client writer <c>0x140b6fa70</c>), u8 the chosen
    /// <c>Descendancy.dat</c> row; 0 keeps none.</summary>
    public const ushort DescendancyChosenId = 0x3a, DescendancyChosenLength = 3;
    /// <summary>S→C 0x7b kind 0x4c: the Bloodline/Wildwood class selector (<c>DescendancyClassSelectorWindow</c>). Its
    /// first u32 is the 0-based <c>Descendancy.dat</c> row the client previews (0 = None); the handler
    /// <c>0x142169dd0</c> reads the row and notifies the listeners at instance +0x1af8. Accept sends 0x3a.</summary>
    public const byte DescendancySelectUi = 0x4c;

    /// <summary>S→C 0x7b kind 0x60: <c>MercenaryLoadout</c> (HUD <c>+0xa18</c>, handler <c>0x140ddda80</c> →
    /// <c>0x1405b0b20(objectId, key)</c>): <c>a = mercenaryEntityId</c>, <c>b = rosterKey (0..3)</c>.</summary>
    public const byte MercenaryLoadoutUi = 0x60;

    /// <summary>S→C 0x7b kind 0x61: <c>EncounterMercenaryLoadout</c> (HUD <c>+0xa10</c>, handler <c>0x140dddb20</c> →
    /// <c>0x1405acf80(objectId)</c>): <c>a = encounterMercenaryEntityId</c>. Requires rulesets <c>0xa1</c> and <c>0xa2</c>.</summary>
    public const byte EncounterMercenaryLoadoutUi = 0x61;

    /// <summary>S→C 0x7b kind 0x72: <c>DeepwaterActiveVoyageWindow</c> (<c>CurrentVoyage</c>, <c>0x14216b9a6</c> ->
    /// <c>instance+0x4678</c>). Ignores the four u32 arguments and requires ruleset 172 (<c>DeepwaterHubRules</c>).</summary>
    public const byte DeepwaterActiveVoyageUi = 0x72;

    /// <summary>
    /// S→C 0x4c (class 0x1435e76c0, read 0x1421a5dd0; dispatcher case 0x12): u32 BE (+0x10, passed with the bitset to the
    /// listeners at instance +0x73f0), then 19 raw bytes (+0x14) copied to instance +0xcf31: bit i = the i-th WorldAreas
    /// row with HasWaypoint whose column +0x1e4 is 1, 2, 5 or 11 (0x141fe37b0; <see cref="World.WorldAreaWaypoints"/>).
    /// The World panel lights the pins of these areas and lets the player travel to them. When the current area's bit
    /// turns on in a later 0x4c of the same connection, the client plays the waypoint's activation (0x14214b340 state 2).
    /// </summary>
    public static byte[] Waypoints(IEnumerable<int> unlockedBits, uint u10 = 0)
    {
        var bits = new byte[BitsetLength];
        foreach (int i in unlockedBits)
            if (i >= 0 && i < BitsetLength * 8) bits[i >> 3] |= (byte)(1 << (i & 7));
        return new LoginWriter().U16(WaypointsId).U32(u10).Fixed(bits, BitsetLength).ToArray();
    }

    /// <summary>
    /// S→C 0x7b (class 0x1435e71a0, read 0x1421a6dc0; dispatcher case 0x1c → 0x142169dd0): open a UI. u8 kind (0x00..0x72),
    /// then four u32 BE (+0x14, +0x18, +0x1c, +0x20) whose use depends on the kind. Kind 0 opens the World panel for
    /// waypoint travel; its listener ignores the u32s, which the Gateway fills with the waypoint object id.
    /// </summary>
    public static byte[] OpenUi(byte kind, uint a = 0, uint b = 0, uint c = 0, uint d = 0) =>
        new LoginWriter().U16(OpenUiId).U8(kind).U32(a).U32(b).U32(c).U32(d).ToArray();

    /// <summary>C→S 0x4d: a waypoint picked on the World panel. Ctrl asks for the instance chooser.</summary>
    public sealed record Travel(ushort AreaHash16, uint U32, bool Ctrl);

    /// <summary>
    /// C→S 0x4d (9 bytes; class 0x1435cb2f0, write 0x141f99750; sent by the panel's pin click 0x140aa6d60): u16 BE
    /// destination WorldAreas.HASH16 (the pin's row +0x2a), u32 BE (the panel's +0x524), u8 Ctrl held.
    /// </summary>
    public static Travel ReadTravel(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U16(), r.U32(), r.U8() != 0);
    }

    public const int TravelLength = 9;
}

/// <summary>
/// A waypoint, <c>Metadata/MiscellaneousObjects/Waypoint</c>: Positioned (object_size 6, not blocking), BaseEvents (server
/// only), Animated, HideoutDoodad, MinimapIcon (icon 9), InteractionAction (action "waypoint"), StateMachine (shared state
/// "active"), client Render + Targetable. Like an area transition it is a tile object: the area's .tmd record gives its
/// place, rotation, height and virtual .ao (08-area-transitions.md §5, §7).
/// <para>HideoutDoodad (slot 22 0x141e1fbb0, reached through slot 17 0x1415dbbd0) reads u32 + u8 + u8 only when the
/// object's data has +0x14e set: not in a town, but in a hideout it does (Buffer Underflow live 2026-10-20 without it).
/// The u32 is the doodad's MtxTypeGameSpecific HASH32, the first u8 its variation, the second a flag (0)
/// (<see cref="HideoutDoodad"/>, 21-hideouts.md §2). StateMachine as for
/// monsters: u8 1 shared state, u8 0 timers, compact int "active" + u8 flags. The client plays the waypoint's look
/// from S→C 0x4c, not from "active" (its client handler plays the "inert" animation).</para>
/// </summary>
public sealed record WaypointObject(int GridX, int GridY, string? Model = null, float Rotation = 0, float? Height = null, int Active = 0,
    HideoutDoodad? Hideout = null)
{
    public const string MetadataPath = "Metadata/MiscellaneousObjects/Waypoint";

    /// <summary>The object type created: <see cref="MetadataPath"/> or a type that extends it with the same components (the
    /// Rogue Harbour's Gondolier, <c>Heist/Hub/Objects/DogTraderHub</c>); a property so the constructor published mods
    /// call stays.</summary>
    public string Type { get; init; } = MetadataPath;
    /// <summary>Whether Positioned flags0 bit 0 (0x01) is set, mirroring the waypoint (3.29 FUN_141e323f0: +0x1e5 bit
    /// 4).</summary>
    public bool Mirrored { get; init; }

    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);                                                              // object flags, base data entry count
        // Positioned as an area transition's: x, y, rotation, u16, flags0 (0x04: fixed height, 0x01: mirrored), flags1.
        w.I32(GridX).I32(GridY).F32(Rotation).U16(0)
            .U8((byte)((Height is null ? 0 : 0x04) | (Mirrored ? 0x01 : 0))).U8(0);
        if (Height is float z) w.I32((int)MathF.Round(-z / 7.8125f)).F32(z);
        if (Model is null) w.U8(0); else w.U8(1).WStr32(Model);                    // Animated
        Hideout?.Write(w);                                                          // HideoutDoodad, in a hideout only
        w.U8(0);                                                                    // MinimapIcon flags
        w.U8(0);                                                                    // InteractionAction flags
        w.U8(1).U8(0);                                                              // StateMachine: 1 shared state, 0 timers
        w.CompactI(Active).U8(0);                                                   // "active", flags
        w.U8(0);                                                                    // tasks
        return w.ToArray();
    }
}

/// <summary>
/// A hideout doodad's HideoutDoodad component data (reader 0x141e1fbb0), sent for objects in a hideout: u32 the doodad's
/// MtxTypeGameSpecific HASH32 (its HideoutDoodads row), u8 variation (index into Variation_AOFiles), u8
/// <c>applyModel</c>
/// on S→C 0x02bc updates (<c>1</c> reloads the .ao model in-place in <c>FUN_141e1fbb0</c>, <c>0</c> skips model load on
/// update; ignored on create).
/// </summary>
public sealed record HideoutDoodad(uint Hash, byte Variation, byte Flag = 0)
{
    public void Write(BlobWriter w) => w.U32(Hash).U8(Variation).U8(Flag);
}
