using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>Socket colours as the Sockets component stores them (u8 per socket, bits 1..7).</summary>
public enum SocketColour : byte { Red = 1, Green = 2, Blue = 3, White = 4, Abyss = 5, Delve = 6 }

/// <summary>A socket of an item, with the gem in it (if any).</summary>
public sealed record ItemSocket(SocketColour Colour, Item? Gem = null);

/// <summary>An item's rarity: bits 0-2 of the ObjectMagicProperties flags (0x142208700 → +0x7c).</summary>
public enum ItemRarity : byte { Normal = 0, Magic = 1, Rare = 2, Unique = 3 }

/// <summary>
/// The mod lists of ObjectMagicProperties (0x142208700), by the flag bit that announces each one. Every list is u8 count +
/// entries; <see cref="Explicit"/> is only read for identified items. The other lists are read whether identified or not.
/// Seen in the tooltip (2026-10-20): implicit under the item's properties, enchant above the implicits, explicit below,
/// scourge as orange lines among the explicits (Hellscape), hidden not shown at all.
/// </summary>
public enum ModSection : byte { Implicit = 4, Explicit = 5, Enchant = 6, Scourge = 10, Hidden = 11 }

/// <summary>An item's influences, the Base component's u8 +0xc6: one bit per InfluenceTags/InfluenceExalts Influence row, in
/// that order (the conqueror names follow InfluenceExalts). The client refuses crafting on it (0x141d5b530 tests it for
/// zero) and draws it (0x1415726d0 reads each bit). Agents/docs/protocol/13-items.md §2.</summary>
[Flags]
public enum ItemInfluence : byte
{
    None = 0, Shaper = 1 << 0, Elder = 1 << 1, Crusader = 1 << 2, Redeemer = 1 << 3, Hunter = 1 << 4, Warlord = 1 << 5,
}

/// <summary>A mod on an item: a Mods.dat row by its HASH16 and one value per stat of that row (StatsKey1..8 in order,
/// as many as the row has). The client counts the row's stats itself, so the count must match.</summary>
public sealed record ItemMod(ModSection Section, ushort Hash, IReadOnlyList<int> Values)
{
    public IReadOnlyList<int> Values { get; init => field = Owned.List(value); } = Owned.List(Values);
}

/// <summary>
/// Optional per-item wire extension for the <c>Mods</c> component (<c>0x1421e6050</c>): flag-only bits plus raw bytes
/// written at the component's extension slots (flag bit 6 before <c>RelicStyle</c>, and flag bit 7 between
/// <c>MagicProperties</c> and <c>MemoryStrands</c>). Core masks out its own flag bits and derives bits 6 and 7 strictly
/// from whether their byte arrays are non-empty, preventing wire stream desyncs.
/// </summary>
public readonly record struct ItemModsWireExtension(
    ushort ExtraFlags = 0,
    byte[]? BeforeRelic = null,
    byte[]? AfterMagicProperties = null);

/// <summary>
/// An item as the client deserializes it (Agents/docs/protocol/05-inventories-and-ui.md §6). The type is a BaseItemTypes
/// row: <see cref="TypeHash"/> is its HASH32 (MurmurHash2 of the Id, <see cref="InstanceEntities.ObjectTypeHash"/>),
/// which the client looks up in Metadata/ItemTypeRegister; <see cref="Components"/> are the type's components from its
/// .it chain (`scripts/re/ot_components.py --items`), in order. Each one reads its own data (vtable slot 5, +0x28).
/// </summary>
public sealed record Item(uint TypeHash, IReadOnlyList<string> Components, ushort VisualIdentity)
{
    // Items stay in the servers' memory for as long as they run: their lists are the record's own (Owned).
    public IReadOnlyList<string> Components { get; init => field = Owned.List(value); } = Owned.List(Components);
    public byte ItemLevel { get; init; } = 1;
    public byte Quality { get; init; }
    /// <summary>The Mods reader's trailing bytes (+0x2db, +0x2dc), independent of combat modifiers.</summary>
    public byte MemoryStrands { get; init; }
    public byte Intangibility { get; init; }
    public byte? RelicStyle { get; init; }

    /// <summary>The AlternateQualityTypes row, for catalysts or map chisels. Null uses ordinary quality;
    /// an alternate type carries its amount in ObjectMagicProperties, not the ordinary Quality component.</summary>
    public byte? AlternateQualityType { get; init; }

    public const byte MaximumDefenceBaseRoll = 31;
    public const byte SpecialDefenceBaseRoll = 32;
    byte defenceBaseRoll;

    /// <summary>The Armour component's shared base-defence roll: 0..31 interpolates each defence's native range.
    /// Wire value 32 preserves the client's special minimum-base flag; it is not the maximum roll.</summary>
    public byte DefenceBaseRoll
    {
        get => defenceBaseRoll;
        init => defenceBaseRoll = value <= SpecialDefenceBaseRoll ? value
            : throw new ArgumentOutOfRangeException(nameof(DefenceBaseRoll), value, "Defence base roll must be 0..32.");
    }
    public int Charges { get; init; }
    /// <summary>Tincture component (+0x20): 1 while active in the flask belt, 0 otherwise. Live session state only;
    /// stored and saved tinctures are always inactive.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TinctureActive { get; init; }
    public ushort StackSize { get; init; } = 1;
    public ushort? ScryingAreaHash { get; init; }
    public IReadOnlyList<ItemSocket> Sockets { get; init => field = Owned.List(value); } = [];

    /// <summary>Complete native skin-transfer donor, retained independently of the target mods and sockets.</summary>
    public Item? SkinTransferSource { get; init; }

    /// <summary>Transformed component's original item; null when an imported snapshot omits it.</summary>
    public Item? OriginalItem { get; init; }

    /// <summary>The Imprint component's ClientStrings row + 1 (+0x5c), which a HiddenItem's tooltip shows ("A random
    /// Scarab"); 0 for none. Only for offer placeholders, never saved.</summary>
    public ushort ImprintText { get; init; }

    /// <summary>The CapturedMonster component of an Imprinted Bestiary Orb (reader 0x142506ca0): u16 MonsterVarieties HASH16
    /// (little-endian), the itemised beast's variety. Kept in <see cref="ContentData"/> under <see cref="CapturedMonsterKey"/>
    /// (decimal), which the saves keep.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ushort CapturedVariety => ContentData?.GetValueOrDefault(CapturedMonsterKey) is { } text && ushort.TryParse(text, out ushort v) ? v : (ushort)0;

    /// <summary>The <see cref="ContentData"/> key of <see cref="CapturedVariety"/>.</summary>
    public const string CapturedMonsterKey = "CapturedMonster";

    /// <summary>Link groups: the number of sockets in each, in socket order (null: every socket alone).</summary>
    public IReadOnlyList<byte>? Links { get; init => field = Owned.List(value); }
    public int GemExperience { get; init; }

    /// <summary>A gem's variant: its index in the SkillGems row's GemVariants (0 the normal gem, then the transfigured,
    /// Trarthan or Vaal ones; SkillGem component +0x3c).</summary>
    public int GemVariant { get; init; }

    /// <summary>SkillGem component +0x10: bit 2 (0x04) is the client's "level locked" (right-click on the gem; its level-up
    /// check 0x142479880 returns false then). Payload derives bit 5 from GemVariant, as the native copy does.</summary>
    public byte GemFlags { get; init; }

    /// <summary>The server's persistent skill bar identity for a gem the player explicitly bound.</summary>
    public Guid? SkillBarGemId { get; init; }

    public ItemRarity Rarity { get; init; }

    /// <summary>Unidentified items carry no <see cref="ModSection.Explicit"/> list (the client does not read it).</summary>
    public bool Identified { get; init; } = true;

    /// <summary>Corrupted (Vaal Orb): the Base component's u8 +0xc7 bit 0, which the client checks for corrupted-only
    /// and corrupted-refused crafting ("input_is_corrupted", 0x141d6c4f4).</summary>
    public bool Corrupted { get; init; }

    /// <summary>Fracturing Orb: the first this many explicit mods are fractured (kept by every other currency). Sent as
    /// the magic properties' u8 +0x7a, right after their flags; the client shows those mods fractured.</summary>
    public byte FracturedCount { get; init; }

    /// <summary>Mirrored (a Mirror of Kalandra copy): no currency changes it and it cannot be mirrored again. Sent as the
    /// Mods component's flag bit 1 (+0x2df, a plain bool: the client refuses crafting on it, 0x141d6c62b).</summary>
    public bool Mirrored { get; init; }

    /// <summary>The Mods component's flag bit 3 (+0x2e1, "disable_mirrored_visuals"): a mirrored item drawn with its normal
    /// art. The client flips the icon only for mirrored and not this (0x141572510). Reflecting Mist's kept half has it
    /// (retail capture: kept half 0x000a, cursor copy 0x0002). Kept in <see cref="ContentData"/> under
    /// <see cref="MirroredVisualsDisabledKey"/>, which the saves keep.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MirroredVisualsDisabled => ContentData?.ContainsKey(MirroredVisualsDisabledKey) == true;

    /// <summary>The <see cref="ContentData"/> key of <see cref="MirroredVisualsDisabled"/>.</summary>
    public const string MirroredVisualsDisabledKey = "MirroredVisualsDisabled";

    /// <summary>Influences, the Base component's u8 +0xc6. Their mods are ordinary affixes, which these open by tag.</summary>
    public ItemInfluence Influences { get; init; }

    /// <summary>Split: the Mods component's flag bit 2 (+0x2e0, "split" in its debug dump 0x1421e7b00).</summary>
    public bool Split { get; init; }

    /// <summary>Synthesised: the Mods component's flag bit 5 (+0x2e5, "synthetic" in its debug dump 0x1421e7b00).</summary>
    public bool Synthesised { get; init; }

    /// <summary>Mods flag bit 9 (0x0200, <c>0x1421e614e</c> → <c>Mods + 0x2e6</c>): Foulborn / mutated item (shows the
    /// Breach/Foulborn icon, prefixes unique names with "Foulborn {0}", and enforces Foulborn currency rules).</summary>
    public bool Foulborn { get; init; }

    /// <summary>Mods flag bit 10: a vestigial item, which the client excludes from currency modification.</summary>
    public bool Vestigial { get; init; }

    /// <summary>The BrequelFruit component (Component 170, reader <c>0x141ebaec0</c>): 4-byte <c>u32 LE</c>
    /// <c>fleshgraftLevel</c> stored at <c>+0x18</c> (default 1), driving Wombgift Hiveblood cost via
    /// <c>BrequelItemResourceValues</c>.</summary>
    public uint? BrequelFruitLevel { get; init; }
    public HeistBlueprintState? HeistBlueprint { get; init; }

    /// <summary>The DeepwaterChart component (slot 5 0x1424bbe90): u8 +0x30 the Area Level its tooltip shows, u8 +0x31
    /// the rotation, u8 a DeepwaterRooms row (+0x20). The client crashes drawing a chart whose row is out of range (0xff), so null
    /// writes 00 00 00 (row 0).</summary>
    public ChartData? Chart { get; init; }

    /// <summary>The RitualEncounter component (157, Blood-filled Vessel; write 0x1425121e0 → 0x14250eab0, read 0x142512230 → 0x14250ebc0):
    /// u8 monster count, u32 LE monster level, count × (u16 LE MonsterVarieties HASH16, u16 LE count), u16 LE WorldAreas HASH16.</summary>
    public RitualEncounterData? RitualEncounter { get; init; }
    public IncursionTempleData? IncursionTemple { get; init; }
    public UltimatumTrialData? UltimatumTrial { get; init; }
    public ExpeditionSagaData? ExpeditionSaga { get; init; }

    /// <summary>MercenaryContract component 173 (Mercenary Warrant rematch blueprint, 0x1424ac0f0): serialized directly
    /// on the item wire payload and persisted independently of <see cref="Note"/>.</summary>
    public MercenaryContractData? MercenaryContract { get; init; }

    /// <summary>Item header flag bit 0 (0x0001, reader 0x1421f2d00 → item +0x28): marks an item as locked in its inventory
    /// (e.g. offered in a vendor/player trade or shown in the other side's trade grid) so it stays visible and dimmed
    /// without being moved or spent.</summary>
    public const ushort TradeLockedHeaderFlag = 0x0001;

    /// <summary>Item header flag bit 6 (0x0040, reader 0x1421f2d00 → item +0x2c): marks a hired mercenary's rolled gear
    /// as locked in place ("This Mercenary item cannot be removed, only replaced." / 0x1edc, or 0x20cb in row 107).</summary>
    public const ushort MercenaryLockedHeaderFlag = 0x0040;

    /// <summary>Persisted lock for a hired mercenary's rolled gear: emits <see cref="MercenaryLockedHeaderFlag"/> on the
    /// wire and forbids removing, splitting, socketing or crafting the item (only in-place replacement is allowed).</summary>
    public bool MercenaryLocked { get; init; }

    /// <summary>The persistent stolen state (ClientStrings ItemPopupStolen, ItemErrorStolenFromHeist).
    /// Unlike a temporary header override, this travels with the item through saves, splits and stack upgrades.</summary>
    public bool Stolen => ContentData?.ContainsKey(StolenKey) == true;
    const string StolenKey = "Stolen";

    /// <summary>An optional claim that keeps a stolen item in its current slot until released.</summary>
    public string? Reservation => ContentData?.GetValueOrDefault(ReservationKey);
    const string ReservationKey = "ItemReservation";

    public Item WithStolen(bool value) => WithStolen(value, null);

    public Item WithStolen(bool value, string? reservation)
    {
        if (value == Stolen && (reservation is null || Reservation == reservation)) return this;
        var data = ContentData is null ? [] : new Dictionary<string, string>(ContentData, StringComparer.Ordinal);
        if (value)
        {
            data[StolenKey] = "1";
            if (reservation is not null) data[ReservationKey] = reservation;
        }
        else
        {
            data.Remove(StolenKey);
            data.Remove(ReservationKey);
        }
        return this with { ContentData = data.Count > 0 ? data : null, RequiredLevel = RequiredLevel };
    }

    /// <summary>The u16 after the type hash (reader 0x1421f2d00): bit 0 → item +0x28; bit 1 → +0x29, which keeps the item
    /// out of every inventory but InventoryIdKey 0 and 0x41 and is required for 0x41 (0x141d65f80); bit 2 → +0x2a, with
    /// bit 1 the tooltip's second marker icon (0x140c998a0); bit 3 → +0x2b, refused in every inventory; bit 4 the
    /// constructor argument; bits 5-8 → +0x2d, +0x2c, +0x2e, +0x2f. Bit 9 (a u64 follows) is never sent. Explicit overrides are transient.
    /// The persisted <see cref="Stolen"/> state supplies bit 1 again after a reload.</summary>
    public ushort HeaderFlags { get => (ushort)(field | (Stolen ? 2 : 0)); init; }

    /// <summary>Hinekora's Lock: the item is in the foreseeing state. Sent as the Mods component's flag bit 8
    /// (0x0100); the client reads it at item +0x2c0 and shows the purple glow and the Lock tooltip text.</summary>
    public bool Foreseeing { get; init; }

    /// <summary>The seed the preview and the committed result are both computed from. 0 when not foreseeing; kept in
    /// the save so the preview survives a reload and the committed result is identical to it.</summary>
    public uint ForeseeSeed { get; init; }

    /// <summary>The indexes in <see cref="Mods"/> of the fractured explicit mods.</summary>
    public IReadOnlySet<int> FracturedIndexes() => Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit)
        .Take(FracturedCount).Select(p => p.i).ToHashSet();

    /// <summary>Implicit, explicit and other mods, written into the Mods component per <see cref="ModSection"/>.</summary>
    public IReadOnlyList<ItemMod> Mods { get; init => field = Owned.List(value); } = [];

    /// <summary>A rare item's name: Words.dat keys (ObjectMagicProperties bit 8), prefix then suffix; only sent for
    /// identified items.</summary>
    public IReadOnlyList<uint> NameWords { get; init => field = Owned.List(value); } = [];

    /// <summary>A custom display name for an identified item (ObjectMagicProperties bit 7 = 0x80, WStr32); takes
    /// precedence over <see cref="NameWords"/> when non-null.</summary>
    public string? CustomName { get; init; }

    /// <summary>Server-side data a module or mod keeps with this item: what an item needs to remember beyond its mods,
    /// keyed by the owner. Saved with the item. Only the component-specific writers below send their own stored bytes.</summary>
    public IReadOnlyDictionary<string, string>? ContentData { get; init => field = Owned.StringMap(value); }

    /// <summary>The MapKey component's optional fields (<see cref="MapKeyData"/>); null for a plain map key.</summary>
    public MapKeyData? MapKey { get; init; }

    /// <summary>Unsigned contract, component 153 (writer 0x1424ac540, reader 0x1424ac770). The module saves
    /// the seed, area level, objective, job and crew counts, job pairs and crew rows as one hex blob.</summary>
    public const string HeistContractContentKey = "HeistContract";

    /// <summary>HeistObjective (writer 0x1424f06a0, reader 0x1424f0710). Hex-encoded u8 +0x18 and
    /// little-endian i16 +0x1c in ContentData. The constructor 0x1424f0620 clears both fields.</summary>
    public const string HeistObjectiveContentKey = "HeistObjective";

    /// <summary><see cref="ContentData"/> key holding the SanctumKey component's bytes (hex), as the module that owns the
    /// item wrote them; absent: an empty component.</summary>
    public const string SanctumKeyContentKey = "SanctumKey";

    /// <summary>The SanctumKey component (165, the "Sanctum … Research" items: reader slot 5 0x1423f9840, writer
    /// 0x1423f9730): u8 +0x2e, u8 +0x2d, u32 +0x1c, +0x20, +0x24, +0x18, 17 bytes +0x50, then u8 n and n u8 rows
    /// (0x1424dc030). The bytes come from <see cref="ContentData"/>[<see cref="SanctumKeyContentKey"/>].</summary>
    public const int SanctumKeyEmptySize = 36;

    /// <summary><see cref="ContentData"/> key holding the CocoonedItem component's bytes (hex), as the module that made the
    /// Enshrouded item wrote them; absent: <see cref="CocoonedItemEmptySize"/> zero bytes.</summary>
    public const string CocoonedItemContentKey = "CocoonedItem";

    /// <summary>The CocoonedItem component (174, Enshrouded items; read 0x1424c9ce0, write 0x1424c9bd0): u8 +0x18, u8 +0x19,
    /// u32 +0x1c, u32 +0x20, u32 the original unique's Words HASH32, u32 +0x24, u16 its ItemVisualIdentity HASH16.</summary>
    public const int CocoonedItemEmptySize = 20;

    /// <summary><see cref="ContentData"/> key holding the SentinelDrone component's byte (hex), as the module or mod that
    /// owns the Sentinel item wrote it; absent: 0.</summary>
    public const string SentinelDroneContentKey = "SentinelDrone";

    /// <summary>The SentinelDrone component (163, Sentinel items; vtable 0x143645350, read slot 5 0x1424ae640, write slot 4
    /// 0x1424ae600): one u8, kept at +0x20, the charges spent (13-items.md).</summary>
    public const int SentinelDroneEmptySize = 1;

    /// <summary><see cref="ContentData"/> key holding the NecropolisCorpse component's raw 4-byte wire payload (hex),
    /// used when structured <c>necropolis.*</c> keys are absent; absent or malformed: zero variety/mod with
    /// <see cref="ItemLevel"/>.</summary>
    public const string NecropolisCorpseContentKey = "NecropolisCorpse";

    /// <summary>The NecropolisCorpse component (168, Filled Coffin; write 0x1424fec70, read 0x1424fed20 → 0x1424d8770):
    /// 4-byte little-endian payload (u16 MonsterVarieties HASH16, u8 corpse level, u8 NecropolisCraftingMods.__col1).</summary>
    public const int NecropolisCorpseSize = 4;

    /// <summary><see cref="ContentData"/> key holding the corpse's <c>MonsterVarieties.HASH16</c> (decimal).</summary>
    public const string NecropolisMonsterVarietyHash16Key = "necropolis.monster_variety_hash16";

    /// <summary><see cref="ContentData"/> key holding the corpse level (decimal byte; falls back to <see cref="ItemLevel"/>).</summary>
    public const string NecropolisCorpseLevelKey = "necropolis.corpse_level";

    /// <summary><see cref="ContentData"/> key holding <c>NecropolisCraftingMods.__col1</c> (decimal byte).</summary>
    public const string NecropolisCraftingModKey = "necropolis.crafting_mod_key";

    /// <summary>Legacy <see cref="ContentData"/> key holding the <c>NecropolisCraftingMods</c> row index (decimal),
    /// mapped to <c>__col1</c> when <see cref="NecropolisCraftingModKey"/> is absent or malformed.</summary>
    public const string NecropolisCraftingModRowKey = "necropolis.crafting_mod_row";

    /// <summary>A vendor price: (item type hash, amount) entries, Base flag bit 7 (17-npcs.md §5). Empty for items not
    /// in a shop.</summary>
    public IReadOnlyList<(uint TypeHash, uint Amount)> Price { get; init => field = Owned.List(value); } = [];

    /// <summary>Send an explicit zero-length price on a shop display copy. Without bit 7 the client
    /// derives a price from item level and rarity (0x1421ef8f0). An empty override means free.</summary>
    public bool ExplicitEmptyPrice { get; init; }

    /// <summary>Item price note (Base flag bit 4 = 0x10, WStr32 at Base+0x60 via 0x1421ed864; C→S 0x1a1).</summary>
    public string? Note { get; init; }

    /// <summary>The four item types whose data ends with an extra u16 (0x1421f2800; the writer sends 1).</summary>
    static readonly uint[] TrailingU16 = [0x192c7aab, 0x365f206a, 0x503da850, 0x9aff2df6];

    /// <summary>Components whose slot 5 reads nothing (their vtables' slot 5 is the bare `ret` 0x1400f1180).</summary>
    public static readonly HashSet<string> NoData = ["LocalStats", "AttributeRequirements", "Weapon", "Usable", "Flask", "Quest", "Shield", "RenderItem", "HeistEquipment"];

    /// <summary>Components <see cref="Payload"/> can write.</summary>
    public static readonly HashSet<string> Supported = [.. NoData, "Base", "Mods", "Armour", "Quality", "Sockets", "Charges", "Tincture", "Stack", "SkillGem", "StoredExperience", "Map", "MapKey", "Transformed", "Imprint", "CapturedMonster", "HeistObjective", "HeistBlueprint", "DeepwaterChart", "ScryingOrb", "RitualEncounter", "IncursionTemple", "UltimatumTrial", "ExpeditionSaga", "MercenaryContract", "BrequelFruit", "SanctumKey", "CocoonedItem", SentinelDroneContentKey, NecropolisCorpseContentKey];

    /// <summary>The character level the item requires, sent in the Mods component (+0x2bc). The client keeps the byte
    /// it receives (it only recomputes it, 0x1421e6d40, when an item's mods change on its side) and shows it in the
    /// tooltip and checks it before equipping, so the server must send it. The Gateway sets this from the type and the
    /// mods; without it 0 is sent. <see cref="RequiredLevel"/> overrides it for one item.</summary>
    public static Func<Item, int>? LevelRequirementOf { get; set; }

    /// <summary>Optional <c>Mods</c>-component wire extension for an item (flag-only bits, pre-relic bit-6 bytes, and
    /// post-<c>MagicProperties</c> bit-7 bytes). Wired by the Gateway to <c>GameEvents.ItemModsWire</c>.</summary>
    public static Func<Item, ItemModsWireExtension>? ModsWireOf { get; set; }

    /// <summary>Optional extra mods appended when serializing <see cref="MagicProperties"/> (without mutating
    /// <see cref="Mods"/> or persisting derived mods). Wired by the Gateway to <c>GameEvents.ItemExtraMods</c>.</summary>
    public static Func<Item, IReadOnlyList<ItemMod>?>? ExtraModsOf { get; set; }

    /// <summary>This item's recorded level requirement, instead of <see cref="LevelRequirementOf"/>.
    /// Modifier, socket or content-data replacement invalidates the recorded value so subsequent crafting recalculates it.</summary>
    int? requiredLevel;
    IReadOnlyList<ItemMod>? requiredLevelMods;
    IReadOnlyList<ItemSocket>? requiredLevelSockets;
    IReadOnlyDictionary<string, string>? requiredLevelContentData;
    public int? RequiredLevel
    {
        get => ReferenceEquals(Mods, requiredLevelMods) && ReferenceEquals(Sockets, requiredLevelSockets)
            && ReferenceEquals(ContentData, requiredLevelContentData) ? requiredLevel : null;
        init { requiredLevel = value; requiredLevelMods = Mods; requiredLevelSockets = Sockets; requiredLevelContentData = ContentData; }
    }

    /// <summary>Explicit <c>FlavourText.dat</c> HASH16 (Base component flag bit 1, <c>0x0002</c>, reader 0x1421ed330);
    /// 0 resolves automatically from <see cref="FlavourTextHashOf"/> or <c>ItemVisualIdentity</c> → <c>FlavourText</c>
    /// for identified Unique items.</summary>
    public ushort FlavourTextHash { get; init; }

    /// <summary>Optional resolver for <c>Base</c> component <c>FlavourText.dat</c> HASH16 when
    /// <see cref="FlavourTextHash"/> is 0.</summary>
    public static Func<Item, ushort>? FlavourTextHashOf { get; set; }

    /// <summary>SkillGem <c>+0x40</c> (<c>IndexableSupportGems.Index</c>, 0 = none; reader 0x1424755d0 / 0x142476520
    /// sets <c>GemFlags</c> bit 4 <c>0x10</c> when non-zero, e.g. Imbued gems).</summary>
    public ushort SupportGemIndex { get; init; }

    // Legacy Maps with no intrinsic tier need the creation tier on the wire. Without it the
    // client looks up tier 0 in MapTiers and displays monster level 1 (3.29.3d 0x1423fa520).
    static readonly ConditionalWeakTable<object, Dictionary<uint, byte>> LegacyMapTiers = new();

    static Dictionary<uint, byte> LoadLegacyMapTiers(object _)
    {
        var result = new Dictionary<uint, byte>();
        var maps = ClientTables.TableOrEmpty("Maps");
        var bases = ClientTables.TableOrEmpty("BaseItemTypes");
        foreach (var row in ClientTables.TableOrEmpty("MapCreationInformation"))
            if (row.IntOrNull("MapsKey") is int index && maps.Row(index) is { } map && map.IntOrNull("Tier") == 0
                && map.IntOrNull("BaseItemTypesKey") is int item && bases.Row(item)?.UIntOrNull("HASH32") is uint hash
                && row.IntOrNull("Tier") is int tier && tier is > 0 and <= byte.MaxValue)
                result.TryAdd(hash, (byte)tier);
        return result;
    }

    sealed record UniqueFlavourCache(object TableKey, Dictionary<ushort, ushort> Map);
    static volatile UniqueFlavourCache? _uniqueFlavourByVisual;

    static ushort LookupUniqueFlavourTextHash(ushort visualIdentity)
    {
        if (visualIdentity == 0) return 0;
        object tableKey = ClientTables.CacheKey;
        var cached = _uniqueFlavourByVisual;
        if (cached is null || !Equals(cached.TableKey, tableKey))
        {
            var visuals = ClientTables.TableOrNull("ItemVisualIdentity");
            var flavours = ClientTables.TableOrNull("FlavourText");
            if (visuals is null || flavours is null) return 0;
            var byId = new Dictionary<string, ushort>(StringComparer.Ordinal);
            foreach (var r in flavours)
            {
                if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
                ushort hash = (ushort)r.Long("__col1");
                if (hash == 0) continue;
                byId.TryAdd(id, hash);
                string trimmed = id.TrimEnd('_');
                if (trimmed.Length != id.Length) byId.TryAdd(trimmed, hash);
            }
            var built = new Dictionary<ushort, ushort>();
            foreach (var r in visuals)
            {
                if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
                ushort vHash = (ushort)r.Long("HASH16");
                if (vHash == 0) continue;
                if (byId.TryGetValue(id, out ushort fHash) || byId.TryGetValue(id.TrimEnd('_'), out fHash))
                    built.TryAdd(vHash, fHash);
            }
            cached = new UniqueFlavourCache(tableKey, built);
            if (Equals(ClientTables.CacheKey, tableKey)) _uniqueFlavourByVisual = cached;
        }
        return cached.Map.GetValueOrDefault(visualIdentity);
    }

    // A bare contract has no safe default objective or job. Keep it out of generic base-type rolls.
    public static bool CanSerialize(IEnumerable<string> components)
    {
        if (components is IReadOnlyList<string> list)
        {
            for (int i = 0; i < list.Count; i++)
                if (!Supported.Contains(list[i])) return false;
            return true;
        }
        foreach (string c in components)
            if (!Supported.Contains(c)) return false;
        return true;
    }

    /// <summary>Whether supplying the contract component would complete this base.</summary>
    public static bool CanSerializeContract(IReadOnlyList<string> components)
    {
        bool hasContract = false;
        for (int i = 0; i < components.Count; i++)
        {
            string c = components[i];
            if (c == "HeistContract") hasContract = true;
            else if (!Supported.Contains(c)) return false;
        }
        return hasContract;
    }

    /// <summary>A validated copy of the HeistContract component, including its job and crew rows.</summary>
    public byte[]? ContractBytes()
    {
        const int header = 8, maxBytes = header + 2 * byte.MaxValue + byte.MaxValue;
        if (ContentData?.GetValueOrDefault(HeistContractContentKey) is not { } hex
            || hex.Length < 2 * (header + 2) || hex.Length > 2 * maxBytes
            || (hex.Length & 1) != 0 || !hex.All(char.IsAsciiHexDigit)) return null;
        byte[] bytes = Convert.FromHexString(hex);
        int jobs = bytes[6], crew = bytes[7];
        if (jobs == 0 || bytes.Length != header + 2 * jobs + crew || bytes[4] == 0
            || bytes[5] >= ClientTables.TableOrEmpty("HeistObjectives").Count) return null;
        int jobRows = ClientTables.TableOrEmpty("HeistJobs").Count;
        for (int i = 0; i < jobs; i++)
            if (bytes[header + 2 * i] >= jobRows || bytes[header + 2 * i + 1] == 0) return null;
        if (crew > 0)
        {
            int rogues = ClientTables.TableOrEmpty("HeistNPCs").Count;
            for (int i = 0; i < crew; i++)
                if (bytes[header + 2 * jobs + i] >= rogues) return null;
        }
        return bytes;
    }

    /// <summary>
    /// The item data the reader 0x1421f2d00 takes (all little-endian: it reads with memcpy): u32 type hash, u16 flags
    /// (<see cref="HeaderFlags"/>), then each component's
    /// data in the type's order, then a u16 for four types.
    /// </summary>
    public byte[] Payload()
    {
        if (!CanSerialize(Components) && !CanSerializeContract(Components))
            throw new ArgumentException($"unsupported item components: {string.Join(", ", Components.Where(c => !Supported.Contains(c)))}");
        ushort headerFlags = (ushort)((HeaderFlags | (MercenaryLocked ? MercenaryLockedHeaderFlag : 0)) & 0x01ff);
        var w = new BlobWriter().U32(TypeHash).U16(headerFlags);
        foreach (string c in Components)
        {
            switch (c)
            {
                // 0x1421ed330: u16 ItemVisualIdentity HASH16 (null → "Attempt to set visual identity to NULL"), u8 +0xc0,
                // u8 +0xc7 flags, u16 flags (low: bit0 → u8 +0xc5, bit1 flavour text u16, bit2 wide string, bit3 u32,
                // bit4 wide string, bit5 u8 n × (u32, i32), bit6 nested item, bit7 u8 n × (u32 item type, compact);
                // high: bits 0-2 → +0xc4, bit4 → 2 × u32), u8 +0xc6 the influences.
                // Bit 7 (a vendor price): u8 n, then n × (u32 item type hash, compact uint amount; 0x141fabcc0 looks the type
                // up, 0x141e655b0 reads the amount); stored in the Base's +0xb8 item list.
                case "Base":
                    ushort flavourHash = FlavourTextHash != 0 ? FlavourTextHash
                        : FlavourTextHashOf is { } resolveFlavour ? resolveFlavour(this)
                        : Rarity == ItemRarity.Unique && Identified ? LookupUniqueFlavourTextHash(VisualIdentity)
                        : (ushort)0;
                    bool sendPrice = Price.Count > 0 || ExplicitEmptyPrice;
                    w.U16(VisualIdentity).U8(0).U8((byte)(Corrupted ? 1 : 0))
                        .U16((ushort)((sendPrice ? 0x80 : 0) | (SkinTransferSource is not null ? 0x40 : 0)
                            | (Note is { Length: > 0 } ? 0x10 : 0) | (flavourHash != 0 ? 0x02 : 0))).U8((byte)Influences);
                    if (flavourHash != 0) w.U16(flavourHash);
                    if (Note is { Length: > 0 } note) w.WStr32(note);
                    if (SkinTransferSource is { } skin)
                    {
                        if (skin.SkinTransferSource is not null) throw new InvalidDataException("Nested skin transfers are not supported");
                        w.Bytes(skin.Payload());
                    }
                    if (sendPrice)
                    {
                        w.U8((byte)Price.Count);
                        foreach (var (type, amount) in Price)
                            w.U32(type).CompactU(amount);
                    }
                    break;
                // Armour 0x1424b6a90 reads u8 (0..0x20); it is stored in +0x28 (0x1424b6760 clamps to 0x1f,
                // 0x20 sets +0x2a and uses minimum bases instead of a percentile).
                case "Armour":
                    w.U8(DefenceBaseRoll);
                    break;
                // 0x1421e6050: u8 +0x2b8 (item level), u8 +0x2bc (level requirement, kept as sent), u16 flags (bit 1
                // duplicated, the mirrored state; bit 2 split; bit 3 disable_mirrored_visuals; bit 4 relic → a u8 after the
                // incubator; bit 5 synthetic; bit 6 incubator; bit 7 a 0x1c8 record; bit 10 vestigial), the base magic
                // properties 0x142208700 (MagicProperties), u8, u8.
                case "Mods":
                {
                    const ushort coreAndSlotFlags = 0x0002 | 0x0004 | 0x0008 | 0x0010 | 0x0020 | 0x0040 | 0x0080 | 0x0100 | 0x0200 | 0x0400;
                    ItemModsWireExtension ext = ModsWireOf is { } modsWire ? modsWire(this) : default;
                    byte[]? beforeRelic = ext.BeforeRelic is { Length: > 0 } br ? br : null;
                    byte[]? afterMagic = ext.AfterMagicProperties is { Length: > 0 } am ? am : null;
                    ushort flags = (ushort)((Mirrored ? 0x2 : 0) | (Split ? 0x4 : 0) | (MirroredVisualsDisabled ? 0x8 : 0)
                        | (Synthesised ? 0x20 : 0)
                        | (Foreseeing ? 0x100 : 0) | (Foulborn ? 0x200 : 0) | (RelicStyle is not null ? 0x10 : 0)
                        | (Vestigial ? 0x400 : 0) | (beforeRelic is not null ? 0x40 : 0) | (afterMagic is not null ? 0x80 : 0)
                        | (ext.ExtraFlags & ~coreAndSlotFlags));
                    w.U8(ItemLevel).U8((byte)Math.Clamp(RequiredLevel ?? LevelRequirementOf?.Invoke(this) ?? 0, 0, 255)).U16(flags);
                    if (beforeRelic is not null) w.Bytes(beforeRelic);
                    if (RelicStyle is byte relic) w.U8(relic);
                    MagicProperties(w);
                    if (afterMagic is not null) w.Bytes(afterMagic);
                    w.U8(MemoryStrands).U8(Intangibility);
                    break;
                }
                case "Quality": w.U8(AlternateQualityType is null ? Quality : (byte)0); break; // 0x1424b5720
                // Imprint (0x1424aefb0): u8 flags (bit 1: a compact ClientStrings row + 1 the tooltip shows,
                // 0x1424af0b0; bit 0: an imprinted item payload follows).
                case "Imprint":
                    w.U8((byte)((OriginalItem is null ? 0 : 1) | (ImprintText != 0 ? 2 : 0)));
                    if (ImprintText != 0) w.CompactU(ImprintText);
                    if (OriginalItem is { } imprinted) w.Bytes(imprinted.Payload());
                    break;
                // The transformed original uses an unframed ordinary item payload.
                case "Transformed":
                    if (OriginalItem is { } original) w.Bytes(original.Payload());
                    else w.U32(0);
                    break;
                case "CapturedMonster": w.U16(CapturedVariety); break;
                case "Charges": w.CompactI(Charges); break;           // 0x1424a3f80: signed compact (0x141e4c7e0)
                // Tincture slot 5 (0x1424a38f0) consumes one boolean at +0x20 (1 active in belt, 0 inactive/stored).
                case "Tincture": w.U8((byte)(TinctureActive ? 1 : 0)); break;
                case "ScryingOrb": w.U16(ScryingAreaHash ?? 0); break; // WorldAreas HASH16, 0x14250a320
                case "Stack": w.U16(StackSize); break;                // 0x1423fb5f0
                // 0x1423fa9d0 (write 0x1423fa920): tier override enabled (+0x19), tier (+0x18),
                // optional HASH32 present (+0x20). With no override 0x1423fa030 reads Maps.Tier.
                case "Map":
                    byte tier = LegacyMapTiers.GetValue(ClientTables.CacheKey, LoadLegacyMapTiers).GetValueOrDefault(TypeHash);
                    w.U8((byte)(tier == 0 ? 0 : 1)).U8(tier).U8(0);
                    break;
                // MapKey 0x1424b5290 reads a flag byte, then optional u32/u16/u8. The generic map base already names its
                // tier; 0 sends no overrides.
                case "MapKey":
                    var key = MapKey;
                    w.U8((byte)((key?.RewardWord is null ? 0 : 1) | (key?.Area is null ? 0 : 2) | (key?.Extra is null ? 0 : 4)));
                    if (key?.RewardWord is uint word) w.U32(word);
                    if (key?.Area is ushort keyArea) w.U16(keyArea);
                    if (key?.Extra is byte extra) w.U8(extra);
                    break;
                case "HeistContract":
                    w.Bytes(ContractBytes() ?? throw new ArgumentException("Missing or invalid HeistContract data"));
                    break;
                case "HeistObjective":
                    if (ContentData?.GetValueOrDefault(HeistObjectiveContentKey) is { Length: 6 } objective
                        && objective.All(char.IsAsciiHexDigit))
                        w.Bytes(Convert.FromHexString(objective));
                    else
                        w.U8(0).U16(0);
                    break;
                case "HeistBlueprint":
                    (HeistBlueprint ?? new HeistBlueprintState(0, 1, 1, false, [])).Write(w);
                    break;
                case "DeepwaterChart":
                    var chart = Chart ?? new ChartData(0, 0, 0);
                    w.U8(chart.AreaLevel).U8(chart.Rotation).U8(chart.Room);
                    break;
                case "RitualEncounter":
                    var ritual = RitualEncounter;
                    int ritualCount = Math.Min(ritual?.Monsters.Count ?? 0, byte.MaxValue);
                    w.U8((byte)ritualCount).U32((uint)Math.Max(0, ritual?.MonsterLevel ?? 0));
                    for (int ri = 0; ri < ritualCount; ri++)
                        w.U16(ritual!.Monsters[ri].VarietyHash).U16(ritual.Monsters[ri].Count);
                    w.U16(ritual?.AreaHash ?? 0);
                    break;
                case "IncursionTemple":
                    (IncursionTemple ?? new IncursionTempleData(0, [], 0)).Write(w);
                    break;
                case "UltimatumTrial":
                    (UltimatumTrial ?? throw new InvalidDataException("An Inscribed Ultimatum needs native trial data")).Write(w);
                    break;
                case "ExpeditionSaga":
                    (ExpeditionSaga ?? new ExpeditionSagaData(0, [])).Write(w);
                    break;
                case "MercenaryContract":
                    (MercenaryContract ?? new MercenaryContractData(new(0, 0, 0, 0, 0, []))).Write(w);
                    break;
                // BrequelFruit (Component 170, reader 0x141ebaec0 / writer 0x141ebae80): u32 LE fleshgraftLevel (+0x18, default 1).
                case "BrequelFruit":
                    w.U32(Math.Max(1u, BrequelFruitLevel ?? 1u));
                    break;
                case "SanctumKey":
                    // Saved data: a malformed value is written as an empty key rather than failing the whole inventory.
                    if (ContentData?.GetValueOrDefault(SanctumKeyContentKey) is { Length: > 0 } sanctumHex
                        && sanctumHex.Length % 2 == 0 && sanctumHex.All(char.IsAsciiHexDigit))
                        w.Bytes(Convert.FromHexString(sanctumHex));
                    else
                        w.Bytes(new byte[SanctumKeyEmptySize]);
                    break;
                case "CocoonedItem":
                    // Saved data, as for SanctumKey: a malformed value is written as an empty component.
                    if (ContentData?.GetValueOrDefault(CocoonedItemContentKey) is { Length: CocoonedItemEmptySize * 2 } cocoonHex
                        && cocoonHex.All(char.IsAsciiHexDigit))
                        w.Bytes(Convert.FromHexString(cocoonHex));
                    else
                        w.Bytes(new byte[CocoonedItemEmptySize]);
                    break;
                case SentinelDroneContentKey:
                    // Saved data, as for SanctumKey: a malformed value is written as an empty component.
                    if (ContentData?.GetValueOrDefault(SentinelDroneContentKey) is { Length: SentinelDroneEmptySize * 2 } droneHex
                        && droneHex.All(char.IsAsciiHexDigit))
                        w.Bytes(Convert.FromHexString(droneHex));
                    else
                        w.Bytes(new byte[SentinelDroneEmptySize]);
                    break;
                case NecropolisCorpseContentKey:
                    WriteNecropolisCorpse(w);
                    break;
                // 0x1424755d0: i32 experience (-1: one level over the cap), u32 +0x3c the variant (the copy 0x142476520
                // checks it against the GemVariants count and sets +0x10 bit 5 when it is not 0), u8 +0x10, u16 +0x40 an
                // IndexableSupportGems index (0: none; 0x142476520 sets +0x10 bit 4 when non-zero).
                // The network reader copies the flags byte verbatim; unlike the native copy it does not derive
                // bit 5 (or bit 4) from the variant/support index. Normalize them here for both standalone and nested gems.
                case "SkillGem": w.I32(GemExperience).U32((uint)GemVariant)
                    .U8((byte)((GemFlags & ~0x30) | (GemVariant > 0 ? 0x20 : 0) | (SupportGemIndex > 0 ? 0x10 : 0)))
                    .U16(SupportGemIndex); break;
                // StoredExperience slot 5 (0x141ebaec0; write slot 4 0x141ebae80): one u32 at +0x18 (Facetor's Lens,
                // Magmatic Ore). Shares GemExperience so it persists in the existing gem_experience column without
                // conflicting with SkillGem (no base type carries both components).
                case "StoredExperience": w.U32((uint)Math.Max(0, GemExperience)); break;
                // 0x1421e9790: u8 = bit0/bit1 (special, nothing more) | socket count << 2 | link group count << 5; per socket
                // u8 colour << 1 | has gem, then the gem (item data without the length prefix); then a u8 per link group
                // (assumed: the group's socket count).
                case "Sockets":
                    int n = Math.Min(Sockets.Count, 6);
                    var links = Links ?? [.. Enumerable.Repeat((byte)1, n)];
                    w.U8((byte)(n << 2 | Math.Min(links.Count, 7) << 5));
                    foreach (var s in Sockets.Take(n))
                    {
                        w.U8((byte)((byte)s.Colour << 1 | (s.Gem is null ? 0 : 1)));
                        if (s.Gem is not null) w.Bytes(s.Gem.Payload());
                    }
                    foreach (byte g in links.Take(7)) w.U8(g);
                    break;
            }
        }
        if (Array.IndexOf(TrailingU16, TypeHash) >= 0) w.U16(1);
        return w.ToArray();
    }

    void WriteNecropolisCorpse(BlobWriter w)
    {
        bool hasStructured = ContentData is { } cd && (cd.ContainsKey(NecropolisMonsterVarietyHash16Key)
            || cd.ContainsKey(NecropolisCorpseLevelKey) || cd.ContainsKey(NecropolisCraftingModKey)
            || cd.ContainsKey(NecropolisCraftingModRowKey));
        if (!hasStructured && ContentData?.GetValueOrDefault(NecropolisCorpseContentKey) is { Length: NecropolisCorpseSize * 2 } corpseHex
            && corpseHex.All(char.IsAsciiHexDigit))
        {
            w.Bytes(Convert.FromHexString(corpseHex));
            return;
        }

        ushort varietyHash = ContentData?.GetValueOrDefault(NecropolisMonsterVarietyHash16Key) is { } vhText
            && ushort.TryParse(vhText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort vh)
            ? vh : (ushort)0;
        byte corpseLevel = ContentData?.GetValueOrDefault(NecropolisCorpseLevelKey) is { } lvlText
            && byte.TryParse(lvlText, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte lvl)
            ? lvl : ItemLevel;
        byte modKey = 0;
        if (ContentData?.GetValueOrDefault(NecropolisCraftingModKey) is { } mkText
            && byte.TryParse(mkText, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte mk))
            modKey = mk;
        else if (ContentData?.GetValueOrDefault(NecropolisCraftingModRowKey) is { } mrText
            && int.TryParse(mrText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int row)
            && ClientTables.TableOrNull("NecropolisCraftingMods")?.Row(row)?.LongOrNull("__col1") is long key
            && key is >= 0 and <= byte.MaxValue)
            modKey = (byte)key;
        w.U16(varietyHash).U8(corpseLevel).U8(modKey);
    }

    /// <summary>
    /// ObjectMagicProperties as 0x142208700 reads it: u16 flags (bits 0-2 rarity, bit 3 identified, bit 9 an
    /// AlternateQualityTypes row u8 + u8, bit 7 a custom name / bit 8 Words.dat name parts, one bit per mod list), u8
    /// (+0x7a), then the lists in the reader's order: bit 4, 6, 10, 11 and, for identified items only, the name and
    /// bit 5. A mod (0x142436e50): u16 Mods.dat HASH16 (unknown → "Deserialised a mod that we don't recognise"), then a
    /// signed compact (0x141e4c7e0) per stat of the row.
    /// </summary>
    void MagicProperties(BlobWriter w)
    {
        IReadOnlyList<ItemMod> mods = Mods;
        if (ExtraModsOf?.Invoke(this) is { Count: > 0 } extra)
            mods = mods.Count == 0 ? extra : [.. mods, .. extra];
        global::GameServer.Core.Protocol.Instance.MagicProperties.Write(w, (byte)Rarity, Identified, mods, nameWords: NameWords, customName: CustomName, u7a: FracturedCount,
            alternateQualityType: AlternateQualityType, alternateQuality: Quality);
    }

    /// <summary>The item as inventories and other messages carry it (0x1421f2b40 / 0x1421f2c30): u16 big-endian length,
    /// then <see cref="Payload"/>.</summary>
    public byte[] Wire() => new LoginWriter().Blob(Payload()).ToArray();
}

/// <summary>A monster variety captured inside a Blood-filled Vessel (RitualEncounter component 157).</summary>
public sealed record RitualEncounterMonster(ushort VarietyHash, ushort Count)
{
    public byte? SavedRarity { get; init; }
}

/// <summary>The RitualEncounter item component (157, Blood-filled Vessel): captured monster level, source area HASH16,
/// and monster variety counts.</summary>
public sealed record RitualEncounterData(int MonsterLevel, ushort AreaHash, IReadOnlyList<RitualEncounterMonster> Monsters)
{
    public IReadOnlyList<RitualEncounterMonster> Monsters { get; init => field = Owned.List(value); } = Owned.List(Monsters);
}

/// <summary>
/// An equipped item as the player's model shows it (Inventories component entry, 0x141e22490 → 0x1424fb090). u8 slot
/// (Inventories.dat column 7: Weapon1 0, Offhand1 1, BodyArmour1 2, Helm1 4, Gloves1 5, Boots1 6, Ring1 8, Ring2 9,
/// Belt1 10, Amulet1 11), then the record: u8 the item's type (0 = empty, nothing else; else its ItemClasses row + 1:
/// the client's weapon type for skill weapon restrictions, 0x1424fb090 → entry +8, read by 0x141e22970), two (u16 ItemVisualIdentity HASH16, u32
/// TieredMicrotransactions key, u8) references (0x1424fab70, 0x1424fae00), u8 ItemStances row (0x1424fb6c0; Wand = 2),
/// u16 ItemVisualIdentity HASH16 (0x1424fb2e0), u8 (+0x1e).
/// </summary>
public sealed record VisibleItem(byte Slot, ushort VisualIdentity, byte Stance = 0xff, byte Type = 1)
{
    /// <summary>
    /// A worn skin (the first reference, 0x1424fab70 → entry +0x18): the cosmetic's ItemVisualIdentity HASH16, its
    /// MTXTypeGameSpecific HASH32, and its 1-based TieredMicrotransactions tier (+0x38; 0 for non-tiered cosmetics).
    /// 0 visual shows the item's own art.
    /// </summary>
    public ushort SkinVisual { get; init; }
    public uint SkinHash { get; init; }
    public byte SkinTier { get; init; }

    /// <summary>A worn effect (the second reference, 0x1424fae00 → entry +0x40): an ItemVisualEffect HASH16 (weapon
    /// effects), its MTXTypeGameSpecific HASH32, and its 1-based tier (+0x60); 0 for none.</summary>
    public ushort EffectVisual { get; init; }
    public uint EffectHash { get; init; }
    public byte EffectTier { get; init; }

    /// <summary>An empty slot (tag 0): what clears an unequipped item from the model. A slot left out of the list keeps
    /// whatever the model showed before.</summary>
    public static VisibleItem Empty(byte slot) => new(slot, 0);

    public void Write(BlobWriter w)
    {
        if (VisualIdentity == 0) { w.U8(Slot).U8(0); return; }
        w.U8(Slot).U8(Type)
            .U16(SkinVisual != 0 ? SkinVisual : VisualIdentity).U32(SkinHash).U8(SkinTier)
            .U16(EffectVisual).U32(EffectHash).U8(EffectTier)
            .U8(Stance).U16(VisualIdentity).U8(0);
    }
}

/// <summary>
/// An item lying on the ground, `Metadata/MiscellaneousObjects/WorldItem`: Positioned, BaseEvents (no data), Animated,
/// WorldItem, InteractionAction (+ client Render, Targetable). WorldItem (0x141ea7950): u32 a (non-zero → one more u32),
/// u8 (+0x50), u32 ItemVisualIdentity HASH16 override (0 = the item's own), then the item data without its length
/// prefix (0x1421f2d00). The component then calls its vtable +0xb0 with the item, the u8 and both u32.
/// </summary>
public sealed record WorldItemObject(int GridX, int GridY, Item Item)
{
    Item contents = Item;
    public Item Item { get => System.Threading.Volatile.Read(ref contents); init => contents = value; }
    readonly object preparationGate = new();
    bool prepared;

    public bool Equals(WorldItemObject? other) => ReferenceEquals(this, other)
        || other is not null && GridX == other.GridX && GridY == other.GridY && Item == other.Item && PlayerDropped == other.PlayerDropped;
    public override int GetHashCode() => HashCode.Combine(GridX, GridY, Item, PlayerDropped);

    /// <summary>Finalizes a newly generated drop before it is published; recovery and stack remainders keep it.</summary>
    public void Prepare(Func<Item, Item> transform)
    {
        lock (preparationGate)
        {
            if (prepared) return;
            System.Threading.Volatile.Write(ref contents, transform(contents));
            prepared = true;
        }
    }

    public const string MetadataPath = "Metadata/MiscellaneousObjects/WorldItem";

    /// <summary>The player placed this item on the ground, rather than a monster or script drop.</summary>
    public bool PlayerDropped { get; init; }

    /// <summary>Whether the WorldItem creation blob marks the object awake (<c>blob[0] |= 0x02</c>). Leave <c>false</c>
    /// when the caller also emits S→C <c>0x01a9</c> (<c>EnterWakeZone</c>) to avoid client double-wake errors.</summary>
    public bool Awake { get; init; }

    /// <summary>InteractionAction component byte (retail sends 1 on live ground items; 0 for bare <see cref="Blob()"/>).</summary>
    public byte InteractionAction { get; init; }

    public byte[] Blob() => Blob(justDropped: false, tasks: null, owner: 0, remainingMs: 0, awake: Awake, interactionAction: InteractionAction);

    /// <summary>
    /// Serializes the WorldItem creation blob for a live ground drop (preserving <see cref="Awake"/> so callers that emit
    /// S→C <c>0x01a9</c> do not double-wake, and writing <see cref="InteractionAction"/> when set, else <c>1</c>).
    /// Optional zero-payload <paramref name="tasks"/> (each a <c>GameObjectTasks</c> HASH16, little-endian; inline reader
    /// <c>0x141ee6950</c>) are attached to the object so a later S→C <c>0x2c3</c> <see cref="InstanceEntities.UpdateTask"/>
    /// can trigger them (e.g. <c>AutoPickupWorldItem</c>, <c>0x9c67</c>).
    /// </summary>
    public byte[] Blob(bool justDropped, IReadOnlyList<ushort>? tasks = null, uint owner = 0, uint remainingMs = 0) =>
        Blob(justDropped, tasks, owner, remainingMs, awake: Awake, interactionAction: InteractionAction != 0 ? InteractionAction : (byte)1);

    /// <summary>Overload with explicit <paramref name="awake"/> and <paramref name="interactionAction"/> bytes.</summary>
    public byte[] Blob(bool justDropped, IReadOnlyList<ushort>? tasks, uint owner, uint remainingMs, bool awake, byte interactionAction)
    {
        var w = new BlobWriter();
        w.U8(awake ? (byte)0x02 : (byte)0).U8(0);        // object flags (bit 1 = awake), base data entry count
        w.I32(GridX).I32(GridY).F32(0).U16(0).U8(0).U8(0); // Positioned
        w.U8(0);                                         // Animated: none
        w.U32(owner);                                    // WorldItem: the allocation owner (Player.Id; 0 = free for all)
        if (owner != 0) w.U32(remainingMs & 0x7fffffff); // ... then the milliseconds left
        w.U8(justDropped ? (byte)1 : (byte)0).U32(0).Bytes(Item.Payload());
        w.U8(interactionAction);                         // InteractionAction
        w.U8(checked((byte)(tasks?.Count ?? 0)));        // tasks (0x141ee6950): u8 count, then u16 LE hash16 per task
        if (tasks is not null)
            foreach (ushort task in tasks) w.U16(task);
        return w.ToArray();
    }
}

/// <summary>An item at a grid cell of an inventory. <see cref="Id"/> identifies it within the inventory (the client keeps
/// a map by id and drops duplicates).</summary>
public sealed record InventoryItem(uint Id, byte X, byte Y, Item Item);

public static class InstanceItems
{
    public const ushort InventoryChangeId = 0xbf, GemExperienceId = 0xc3, PickUpItemId = 0x28, DropItemId = 0x29, PlaceItemId = 0x2a, InventoryRequestId = 0x2d,
        ItemActionId = 0x4a, SplitStackId = 0x7c, CommandId = 0x16, SocketGemId = 0x30, UnsocketGemId = 0x2f,
        LevelUpGemId = 0x31, LevelUpAllGemsId = 0x32, LockGemId = 0xd7, InventoryFullId = 0x117;

    /// <summary>S→C 0x00c3 (class 0x1431767e8, read 0x140911270; dispatcher 0x142154507 → 0x14217a930):
    /// grants every eligible gem socketed in equipped items (both weapon sets) its incremental XP share without
    /// resending full item blobs. u16 BE 0x00c3, u32 BE experience (6 bytes total).</summary>
    public static byte[] GemExperience(uint experience) =>
        new LoginWriter().U16(GemExperienceId).U32(experience).ToArray();

    /// <summary>S→C 0x0117 (2 bytes, id only; dispatcher case 0x44 at 0x142155509 → subscriber 0x140d60680):
    /// plays the local character's <c>InvFull</c> audio event (<c>CharacterAudioEvents</c> row 247).</summary>
    public static byte[] InventoryFull() => new LoginWriter().U16(InventoryFullId).ToArray();

    /// <summary>C→S 0x010e, 0x010f, 0x0111, 0x0112, 0x0115: Ctrl + click on an item with a league window open (one class, writer
    /// 0x141f993f0; 0x0112 sender 0x14216f0d0 from 0x14030e970, sent only while UI slot +0x8a0 is true). 0x010e is
    /// Inventories row 0x67's window, 0x010f row 0x69's, 0x0111 row 0x70's, 0x0112 row 0x71's, 0x0115 rows 0x73/0x74's.
    /// 8 bytes: u16 id, u32 BE item id, u8 flag A (for 0x010e/0x010f/0x0111/0x0112: clicked grid is row 0x54
    /// ExpandedMainInventory1; for 0x0115: clicked grid is row 0 MainInventory), u8 flag B (for 0x010e/0x010f/0x0111/0x0112:
    /// 1 into the window's inventory, 0 out of it; for 0x0115: 1 from row 0 or row 0x73, 0 from row 0x74).
    /// C→S 0x0113 (sender 0x14216f120, 6 bytes): u16 id, u32 BE item id, taken out of row 0x72's window. A sibling 0x0110
    /// (row 0x6c) has an extra argument of unknown length and is not framed.</summary>
    public const ushort MissionSlotMoveId = 0x010e, CraftingSlotMoveId = 0x010f,
        LockerMoveId = 0x0111, ExtractionMoveId = 0x0112, CollectionTakeId = 0x0113, SocketStorageMoveId = 0x0115;
    /// <summary>Ctrl + click quick-move opcodes (8-byte <see cref="LeagueWindowMove"/>) for Expedition Map (row 41),
    /// Expedition Locker (row 69), Sentinel Locker (row 73), Necropolis Locker (row 85), and Kingsmarch Disenchanting
    /// (row 87, live 2026-12-04).</summary>
    public const ushort ExpeditionMapMoveId = 0x00ff, ExpeditionLockerMoveId = 0x0100,
        SentinelLockerMoveId = 0x0105, NecropolisLockerMoveId = 0x0108, KalguurDisenchantingMoveId = 0x0109;
    /// <summary>C→S Expedition protocol opcodes (3.29.3c/d binary-verified):
    /// <c>0x00d9</c> (3 bytes) activate Logbook area in Dannig's Map UI,
    /// <c>0x00da</c> (3 bytes) Rog crafting deal decision,
    /// <c>0x0171</c> (2 bytes) Expedition vendor stock refresh/reroll,
    /// <c>0x0177</c> (11 bytes) Tujen haggle offer.</summary>
    public const ushort ExpeditionLogbookActivateId = InstanceExpedition.ActivateLogbookId,
        ExpeditionRogDealId = InstanceExpedition.RogDealDecisionId,
        ExpeditionVendorRefreshId = InstanceExpedition.VendorRefreshId,
        ExpeditionVendorRerollId = ExpeditionVendorRefreshId,
        ExpeditionHaggleId = InstanceExpedition.HaggleOfferId;
    public const int LeagueWindowMoveLength = 8, CollectionTakeLength = 6;

    public readonly record struct LeagueWindowMove(uint ItemId, bool FromExpanded, bool Into);

    public static LeagueWindowMove ReadLeagueWindowMove(byte[] m) =>
        new(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(2)), m[6] != 0, m[7] != 0);

    /// <summary>
    /// C→S 0x010a (9 bytes, live 2026-12-04): Ctrl + click quick-move into or out of the Kingsmarch map devices (row 88, one
    /// grid row per device). A <see cref="LeagueWindowMove"/> plus u8 device: the open device's index for a move into it.
    /// </summary>
    public const ushort KalguurMappingMoveId = 0x010a;
    public const int KalguurMappingMoveLength = 9;
    public readonly record struct KalguurMappingMove(uint ItemId, bool FromExpanded, bool Into, byte Device);

    public static KalguurMappingMove ReadKalguurMappingMove(byte[] m) =>
        new(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(2)), m[6] != 0, m[7] != 0, m[8]);

    public static uint ReadCollectionTake(byte[] m) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(2));

    /// <summary>
    /// C→S 0x31 (14 bytes, live 2026-10-23): the level-up arrow on a socketed gem with experience one below its next
    /// level's threshold (the client's "+", 19-gems.md §4). u32 inventory id, u32 item id, u32 socket index.
    /// </summary>
    public static SocketGem ReadLevelUpGem(ReadOnlySpan<byte> m) => ReadSocketGem(m);

    /// <summary>
    /// C→S 0x32 (2 bytes, id only, captured 2026-11-09): the gem level-up panel's "Click to level up ALL" button. It names
    /// no gem: the server levels every socketed gem that is ready, with the same rules as the individual "+" (0x31).
    /// </summary>
    public const int LevelUpAllGemsLength = 2;

    /// <summary>
    /// C→S 0xd7 (15 bytes, live 2026-10-23): the gem's level lock toggled by a right-click. u32 inventory id, u32 item
    /// id, u32 socket index, u8 locked (1 lock, 0 unlock; SkillGem +0x10 bit 2).
    /// </summary>
    public sealed record LockGem(uint InventoryId, uint ItemId, uint Socket, bool Locked);

    public const int LockGemLength = 15;

    public static LockGem ReadLockGem(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U8() != 0);
    }

    /// <summary>
    /// C→S 0x2f (17 bytes): take the gem out of a socket onto the cursor (a click on a socketed gem with nothing held).
    /// u32 inventory id, u32 item id, u32 socket index, then three bytes (u8 0 in every capture, two that vary).
    /// </summary>
    public static SocketGem ReadUnsocketGem(ReadOnlySpan<byte> m) => ReadSocketGem(m);

    /// <summary>
    /// C→S 0x30 (class 0x1435cb270, write 0x141f96f40; 16 bytes): put the held gem into a socket. u32 inventory id, u32
    /// item id, u32 socket index, u8 +0x1c, u8 +0x1d (both vary between clicks; unused here).
    /// </summary>
    public sealed record SocketGem(uint InventoryId, uint ItemId, uint Socket);

    public static SocketGem ReadSocketGem(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32());
    }

    /// <summary>Commands.dat row 1 (<c>ShowTimePlayed</c>, "/played") + 1.</summary>
    public const byte PlayedCommand = 2;

    /// <summary>Commands.dat row 2 (<c>ShowCharacterAge</c>, "/age") + 1.</summary>
    public const byte AgeCommand = 3;

    /// <summary>Commands.dat row 3 (<c>ShowMonstersRemaining</c>, "/remaining") + 1.</summary>
    public const byte RemainingCommand = 4;

    /// <summary>Commands.dat row 4 (<c>ShowDeaths</c>, "/deaths") + 1.</summary>
    public const byte DeathsCommand = 5;

    /// <summary>Commands.dat row 6 (<c>ShowLadder</c>, "/ladder") + 1.</summary>
    public const byte LadderCommand = 7;

    /// <summary>Commands.dat row 8 (DestroyCursorItem, "/destroy") + 1: what the Keep / Destroy popup's Destroy sends.</summary>
    public const byte DestroyCursorItemCommand = 9;

    /// <summary>Commands.dat row 9 (<c>Whois</c>, "/whois") + 1.</summary>
    public const byte WhoisCommand = 10;

    /// <summary>Commands.dat row 11 (<c>ShowCursorItemLevel</c>, "/itemlevel") + 1.</summary>
    public const byte ItemLevelCommand = 12;

    /// <summary>Commands.dat row 13 (<c>ReportBug</c>, "/bug") + 1.</summary>
    public const byte BugCommand = 14;

    /// <summary>Commands.dat row 34 (<c>AutoReply</c>, "/autoreply") + 1.</summary>
    public const byte AutoReplyCommand = 35;

    /// <summary>Commands.dat row 44 (WarpToHideout, "/hideout") + 1: the chat command that goes to the hideout.</summary>
    public const byte WarpToHideoutCommand = 45;

    /// <summary>Commands.dat row 45 (WarpToGuildHideout, "/guild") + 1.</summary>
    public const byte WarpToGuildHideoutCommand = 46;

    /// <summary>Commands.dat row 47 (WarpToMenagerie, "/menagerie") + 1.</summary>
    public const byte WarpToMenagerieCommand = 48;

    /// <summary>Commands.dat row 48 (WarpToDelveMineHub, "/delve") + 1.</summary>
    public const byte WarpToDelveHubCommand = 49;

    /// <summary>Commands.dat row 49 (SaveHideout, "/save_hideout") + 1: exports/saves the current hideout layout.</summary>
    public const byte SaveHideoutCommand = 50;

    /// <summary>Commands.dat row 52 (<c>ForceResyncPlayer</c>, "/oosme") + 1.</summary>
    public const byte ForceResyncPlayerCommand = 53;

    /// <summary>Commands.dat row 55 (<c>ShowKills</c>, "/kills") + 1.</summary>
    public const byte KillsCommand = 56;

    /// <summary>Commands.dat row 60 (WarpToSanctumEntrance, "/sanctum") + 1.</summary>
    public const byte WarpToSanctumCommand = 61;

    /// <summary>Commands.dat row 65 (WarpToKingsmarch, "/kingsmarch") + 1.</summary>
    public const byte WarpToKingsmarchCommand = 66;

    /// <summary>Commands.dat row 67 (WarpToHeistHub, "/heist") + 1.</summary>
    public const byte WarpToHeistHubCommand = 68;

    /// <summary>Commands.dat row 68 (WarpToBrequelHub, "/monastery") + 1.</summary>
    public const byte WarpToBrequelHubCommand = 69;

    /// <summary>Commands.dat row 70 (WarpToDeepwaterHub, "/boat") + 1: the chat command that goes to The Sovereign.</summary>
    public const byte WarpToDeepwaterHubCommand = 71;

    /// <summary>Commands.dat row 35 <c>SetAFK</c> + 1.</summary>
    public const byte AfkCommand = 36;

    /// <summary>Commands.dat row 36 (<c>DoNotDisturb1</c>, "/dnd") + 1.</summary>
    public const byte DndCommand = 37;

    /// <summary>Commands.dat row 37 (<c>DoNotDisturb2</c>, "/donotdisturb") + 1.</summary>
    public const byte DoNotDisturbCommand = 38;

    /// <summary>Commands row 7 "ForceResync" (the client's <c>oos</c>): sent by the network update 0x14214f1d0 when more than
    /// three of the player's commenced actions (Actor +0x22c, 0x141e9b500) have had no 0x1ac, one forgiven every 5 s.</summary>
    public const byte ForceResyncCommand = 8;

    /// <summary>
    /// C→S 0x16 (class 0x1435ca938, write 0x141f97d70, sender 0x142162d20): a chat command from Commands.dat with
    /// SendsGenericCommandPacket. u8 command (row + 1), then the argument as a compact wide string (0x140e0b250,
    /// <see cref="LoginWriter.WStr"/>: u16 code points, each 1, 3 or 5 bytes; at most 300 characters, 1000 for command
    /// 0x39). Read as u16 bytes + UTF-8, a non-ASCII argument (the Russian client's AFK answer "…отошёл.") left its tail
    /// as a message of its own every two seconds (live 2026-11-04). The Keep / Destroy popup for an item dropped in town sends
    /// <see cref="DestroyCursorItemCommand"/> with no argument.
    /// </summary>
    public sealed record Command(byte Id, string Argument);

    public static Command ReadCommand(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        byte id = r.U8();
        return new(id, r.WStr());
    }

    /// <summary>The length of a 0x16 at the start of <paramref name="data"/>, or null until its header has arrived (or if invalid).</summary>
    public static int? CommandLength(ReadOnlySpan<byte> data) =>
        MeasureCommandLength(data, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasureCommandLength(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        if (data.Length < 3) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(data[3..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        length = 3 + textLength;
        return WireMeasure.Ok;
    }

    // C→S 0x29 (class 0x1431768d8, id only, sender 0x140117ee0): drop the held item into the world. Outside town the
    // client sends it at once; in town (and for quest items) it shows the Keep / Destroy popup instead and sends nothing
    // unless Destroy is chosen (0x16, DestroyCursorItemCommand).

    /// <summary>
    /// C→S 0x29d CurrencyApplicationForesightRequest (class 0x1435caf18, writer 0x141fa52d0, sender 0x142173fa0; 20 bytes):
    /// u16 id, u16 BE key, u32 BE currency inventory, u32 BE currency item id, u32 BE target inventory, u32 BE target item id.
    /// Answered with S→C 0x2a0 using the same key.
    /// </summary>
    public const ushort CurrencyApplicationForesightRequestId = 0x29d;
    public const int CurrencyApplicationForesightRequestLength = 20;

    public sealed record CurrencyApplicationForesightRequest(ushort Key, uint CurrencyInventory, uint CurrencyId,
        uint TargetInventory, uint TargetId);

    public static CurrencyApplicationForesightRequest ReadCurrencyApplicationForesightRequest(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U16(), r.U32(), r.U32(), r.U32(), r.U32());
    }

    /// <summary>
    /// C→S 0x29e DualCurrencyApplicationForesightRequest (writer 0x141fa5510, caller 0x1402d0514;
    /// 28 bytes): u16 id, u16 BE key, u32 BE currency inventory, u32 BE currency item id, u32 BE first target inventory,
    /// u32 BE first target item id, u32 BE second target inventory, u32 BE second target item id. Answered with S→C 0x2a0.
    /// </summary>
    public const ushort DualCurrencyApplicationForesightRequestId = 0x29e;
    public const int DualCurrencyApplicationForesightRequestLength = 28;

    public sealed record DualCurrencyApplicationForesightRequest(ushort Key, uint CurrencyInventory, uint CurrencyId,
        uint FirstTargetInventory, uint FirstTargetId, uint SecondTargetInventory, uint SecondTargetId);

    public static DualCurrencyApplicationForesightRequest ReadDualCurrencyApplicationForesightRequest(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U16(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32());
    }

    /// <summary>
    /// C→S 0x29f CurrencyTypeApplicationForesightRequest (writer 0x141fa57e0, caller 0x1402d0599;
    /// 25 bytes): Shift-repeat Hinekora's Lock preview naming the currency by <c>BaseItemTypes.HASH32</c>: u16 id,
    /// u16 BE key, u32 BE currency type hash, u32 BE currency inventory, u16 BE tab index, u16 BE sub index,
    /// u32 BE target inventory, u32 BE target item id, u8 flags. Answered with S→C 0x2a0.
    /// </summary>
    public const ushort CurrencyTypeApplicationForesightRequestId = 0x29f;
    public const int CurrencyTypeApplicationForesightRequestLength = 25;

    public sealed record CurrencyTypeApplicationForesightRequest(ushort Key, uint CurrencyTypeHash, uint CurrencyInventory,
        ushort TabIndex, ushort SubIndex, uint TargetInventory, uint TargetId, byte Flags);

    public static CurrencyTypeApplicationForesightRequest ReadCurrencyTypeApplicationForesightRequest(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U16(), r.U32(), r.U32(), r.U16(), r.U16(), r.U32(), r.U32(), r.U8());
    }

    public const ushort CurrencyApplicationForesightResultId = 0x2a0;

    /// <summary>The 0x2a0 result code that plays the client's Hinekora fail animation (0 shows the preview).</summary>
    public const ushort CurrencyApplicationForesightFailure = 0x04FA;

    /// <summary>The client's item error for a currency used on a worn item: ClientStrings row 1207
    /// <c>ItemErrorItemEquipped</c> + 1 ("Item is currently equipped."), returned by the validators 0x141f86f70 and
    /// 0x141f89920 (mov eax,0x4b8 at 0x141f89a29).</summary>
    public const ushort ItemErrorItemEquipped = 0x04B8;

    /// <summary>The client's item errors for an unusable item (e.g. Mageblood-blocked utility flask), a corrupted target,
    /// or a mirrored target, by the same rule (ClientStrings row + 1): row 1202 <c>ItemErrorItemUnusable</c>, row 1203
    /// <c>ItemErrorTargetCorrupted</c> ("Target is corrupted."), and row 1223 <c>ItemErrorItemMirrored</c> ("Item is mirrored.").</summary>
    public const ushort ItemErrorItemUnusable = 0x04B3, ItemErrorTargetCorrupted = 0x04B4, ItemErrorItemMirrored = 0x04C8;

    /// <summary>
    /// S→C 0x2a0 CurrencyApplicationForesightResult (dispatcher case 223, handler 0x14215ae11, reader 0x141fa8680):
    /// u16 id, u16 BE keyA (the C→S 0x29d request key), u16 raw status (0: preview, non-zero: failure; the client's
    /// own fail path uses <see cref="CurrencyApplicationForesightFailure"/>), u64 raw count, then count × item
    /// (u16 BE length + <see cref="Item.Payload"/>). The handler builds {keyA, status, vector&lt;Item&gt;} and dispatches
    /// it to the instance-client event bus at +0x48f0, where the open item popup shows the preview.
    /// </summary>
    public static byte[] CurrencyApplicationForesightResult(ushort keyA, ushort status, IReadOnlyList<Item> items)
    {
        var w = new LoginWriter().U16(CurrencyApplicationForesightResultId).U16(keyA)
            .Bytes([(byte)status, (byte)(status >> 8)]).RawU64((ulong)items.Count);
        foreach (var item in items) w.Bytes(item.Wire());
        return w.ToArray();
    }

    /// <summary>
    /// S→C 0xbf (dispatcher case 0x34, class 0x1435e6c28, write 0x1421aa160 → 0x14250e550; handler 0x141d65be0 →
    /// 0x1421fbaf0): change one inventory. u8 manager, u32 inventory id, u32 revision (→ inventory +0x1e8), u32 removed
    /// count (0xffffffff = remove every item) + that many u32 item ids, u32 added count + (u32 id, u8 x, u8 y, item), u8
    /// flag (1: 4 × u32 BE blocked-cell rect left/top/right/bottom → 0x1421f4930, matching 0xc0 flag bit 4, e.g.
    /// (2, 1, 3, 2) locking the 6th Map Device slot). An unknown inventory id is fatal ("Got an inventory set change
    /// for an inventory that isn't in the set").
    /// </summary>
    public static byte[] InventoryChange(uint inventoryId, uint revision, IReadOnlyList<uint> removed, IReadOnlyList<InventoryItem> added, byte manager = 0) =>
        InventoryChange(inventoryId, revision, removed, added, manager, blockedRect: null);

    /// <summary>Overload supporting the optional 4 × u32 BE blocked-cell rectangle (trailing flag 1).</summary>
    public static byte[] InventoryChange(uint inventoryId, uint revision, IReadOnlyList<uint> removed, IReadOnlyList<InventoryItem> added,
        byte manager, (uint Left, uint Top, uint Right, uint Bottom)? blockedRect)
    {
        var w = new LoginWriter().U16(InventoryChangeId).U8(manager).U32(inventoryId).U32(revision).U32((uint)removed.Count);
        foreach (uint id in removed) w.U32(id);
        w.U32((uint)added.Count);
        foreach (var it in added) w.U32(it.Id).U8(it.X).U8(it.Y).Bytes(InInventory(it.Item, inventoryId, manager).Wire());
        if (blockedRect is var (left, top, right, bottom))
            w.U8(1).U32(left).U32(top).U32(right).U32(bottom);
        else
            w.U8(0);
        return w.ToArray();
    }

    /// <summary>The player's flask bar (Inventories.dat row 11, inventory id row + 1, manager 0).</summary>
    public const uint FlaskBarInventoryId = 12;

    /// <summary>An item as an inventory shows it. A flask holds charges only on the flask bar: anywhere else (bag, stash,
    /// cursor, vendor) it goes out with none, so the client draws its empty art and the tooltip says "Currently has 0
    /// Charges", as the game does. The server keeps its charges; the flask bar gets them (or none, in a hostile area:
    /// FlaskCharges.WhenEquipped) when the flask is put there.</summary>
    public static Item InInventory(Item item, uint inventoryId, byte manager) =>
        item.Charges != 0 && (manager != 0 || inventoryId != FlaskBarInventoryId) && item.Components.Contains("Flask")
            ? item with { Charges = 0 } : item;

    /// <summary>
    /// C→S 0x28 (class 0x1435ca008, write 0x141fa7730; 13 bytes): a click on an item in an inventory, which picks it up to
    /// the cursor. u32 inventory id with HNC side-channel bits in bits 21-29 (the reader 0x141fa78d0 masks with
    /// 0xc01fffff), u32 item id, u8, u8, u8 (+0x18..+0x1a; the first was 3 in every capture).
    /// </summary>
    public sealed record PickUpItem(uint InventoryId, uint ItemId, byte A, byte B, byte C);

    public static PickUpItem ReadPickUpItem(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32() & 0xc01fffff, r.U32(), r.U8(), r.U8(), r.U8());
    }

    /// <summary>
    /// C→S 0x2a (class 0x1435ca128, write 0x141f967a0, sender 0x142165d70; 18 bytes): put the item held on the cursor
    /// into an inventory. u32 inventory id, u32 x, u32 y (the target cell; 0, 0 for equipment), u8 +0x1d (1 with Shift:
    /// one of a held stack, the sender's param 7), u8 +0x1c (3 in every capture), u8 +0x1e, u8 +0x1f. The client sends it for any click while it holds an item, including on an
    /// occupied cell (a swap).
    /// </summary>
    public sealed record PlaceItem(uint InventoryId, uint X, uint Y, byte A, byte B, byte C, byte D);

    public static PlaceItem ReadPlaceItem(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U8(), r.U8(), r.U8(), r.U8());
    }

    public const int InventoryRequestLength = 8;

    /// <summary>C→S 0x2d (8 bytes, class 0x1435cacf0, write 0x141f96c30, senders 0x142165e90 / 0x142165ee0):
    /// controller quick-move between player inventory and Heist NPC equipment (kind 0x22, rows 45..53).
    /// u8 slot (0..8), u32 BE item id, u8 outOfTarget (0 = into target, 1 = out of target; opposite polarity to 0x00fd).</summary>
    public readonly record struct InventoryRequest(byte Slot, uint ItemId, bool OutOfTarget)
    {
        public bool IntoTarget => !OutOfTarget;
    }

    public static InventoryRequest ReadInventoryRequest(ReadOnlySpan<byte> m) =>
        new(m[2], System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[3..]), m[7] != 0);

    /// <summary>C→S 0xfd (9 bytes, writer 0x141fa0230, sender 0x14216ecb0): keyboard/mouse Ctrl + click quick-move
    /// between player inventory (main or expanded) and Heist NPC equipment (kind 0x22, rows 45..53).
    /// u32 BE item id (+2), u8 fromExpanded (+6), u8 slot (0..8, +7), u8 intoTarget (+8: 1 = into target, 0 = out).</summary>
    public const ushort InventoryQuickMoveId = 0xfd;
    public const int InventoryQuickMoveLength = 9;

    public readonly record struct InventoryQuickMove(uint ItemId, bool FromExpanded, byte Slot, bool IntoTarget);

    public static InventoryQuickMove ReadInventoryQuickMove(ReadOnlySpan<byte> m) =>
        new(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6] != 0, m[7], m[8] != 0);

    /// <summary>C→S 0x010c (9 bytes BE, caller 0x1403107d0, builder 0x14216eed0, writer 0x141f9fa30, reader 0x141fa05c0):
    /// Ctrl + click quick-move between player carried inventory (main or expanded) and a mercenary equipment inventory
    /// (rows 95..97, 107). Layout: u32 BE itemId (+2), u8 fromExpanded (+6), u8 toMercenary (+7: 1 = into mercenary,
    /// 0 = out to player), u8 target (+8: roster key 0..3 when toMercenary == 1, or Inventories._row 95/96/97/107 when
    /// toMercenary == 0; note opposite offset order of +7/+8 vs C→S 0x00fd).</summary>
    public const ushort MercenaryQuickMoveId = 0x010c;
    public const int MercenaryQuickMoveLength = 9;

    public readonly record struct MercenaryQuickMove(uint ItemId, bool FromExpanded, bool ToMercenary, byte Target);

    public static MercenaryQuickMove ReadMercenaryQuickMove(ReadOnlySpan<byte> m) =>
        new(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]), m[6] != 0, m[7] != 0, m[8]);

    public const ushort UseItemClickId = 0x57, FlaskChargesId = 0x00c6, ItemUseResultId = 0x0174;
    public const int UseItemClickLength = 11;

    /// <summary>
    /// S→C 0x00c6 <c>FlaskCharges</c> (class <c>0x1435ca2c0</c>, reader <c>0x141f99010</c>, dispatcher case 0x3a
    /// <c>0x142154656..0x1421546e1</c>): incremental flask charge update on the flask bar (row 0x0b) without resending
    /// the full item blob via 0x00bf. Layout: u16 BE id, u32 BE itemId, u32 BE charges (10 bytes total).
    /// </summary>
    public static byte[] FlaskCharges(uint itemId, uint charges) =>
        new LoginWriter().U16(FlaskChargesId).U32(itemId).U32(charges).ToArray();

    /// <summary>
    /// S→C 0x0174 <c>ItemUseResult</c> (class <c>0x1435cae90</c>, reader <c>0x141f99e10</c>, dispatcher case 0x71
    /// <c>0x1421550c5..0x1421550e5</c>): companion reply to C→S 0x0057 (<see cref="UseItemClickId"/>).
    /// Layout: u16 BE id, u32 BE inventoryId, u32 BE itemId, u8 result (11 bytes total).
    /// </summary>
    public static byte[] ItemUseResult(uint inventoryId, uint itemId, byte result = 1) =>
        new LoginWriter().U16(ItemUseResultId).U32(inventoryId).U32(itemId).U8(result).ToArray();

    /// <summary>
    /// C→S 0x57 (11 bytes, live 2026-11-22): right-clicking a self-usable stacked item such as Stacked Deck
    /// (<c>0057 00000807 40000061 00</c> from stash, <c>0057 00000001 40000061 00</c> from inventory):
    /// u32 inventory id, u32 item id, u8 flag (0 plain right-click, 1 Ctrl + right-click, 2 Shift + right-click).
    /// </summary>
    public static UseItemRequest ReadUseItemClick(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32()) { Flag = m.Length > 10 ? m[10] : (byte)0 };
    }

    public const ushort UseItemId = 0x58;
    public const int UseItemLength = 10;

    /// <summary>
    /// C→S 0x58 (class 0x1435ca2c0, write 0x141f98f90; 10 bytes): use an item that needs no target, such as an Orb of
    /// Regret. u32 inventory id, u32 item id, both big-endian. The client sends it again while a usable item is held.
    /// </summary>
    public sealed record UseItemRequest(uint InventoryId, uint ItemId)
    {
        /// <summary>C→S 0x57 modifier flag (0 plain right-click, 1 Ctrl + right-click, 2 Shift + right-click). An init
        /// property so the 2-arg constructor and Deconstruct mods compiled against stay binary-compatible.</summary>
        public byte Flag { get; init; }
    }

    public static UseItemRequest ReadUseItem(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32());
    }

    public const ushort UseFlaskId = 0x70;
    public const int UseFlaskLength = 6;

    /// <summary>
    /// C→S 0x70 (6 bytes, live 2026-10-20): a flask key was pressed. u32 big-endian, the flask slot (0 for key 1, 1 for
    /// key 2, …: the x cell in the flask bar, Inventories row 11). Inferred from presses of the start kit's two flasks, not
    /// read from the client's serializer. The client changes nothing itself: the server spends the charges and recovers.
    /// </summary>
    public static uint ReadUseFlask(ReadOnlySpan<byte> m) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m[2..]);

    public const ushort ItemUsedId = 0x0263, CurrencyUseEffectId = 0x0225;

    /// <summary>
    /// S→C 0x263: item-use result (vtable 0x1435e7830, reader 0x1421b4840, handler 0x14215a26b → 0x140dda620 &amp; 0x14027b040).
    /// Wire: u32 type HASH32, inventory id, item id, wstr soundEffectId, u32 result.
    /// With <paramref name="result"/> == 0 and empty <paramref name="soundEffectId"/>, the client plays the base item's
    /// <c>BaseItemTypes.SoundEffect</c> (or tattoo/runegraft sound when the passive tree is open); a non-empty
    /// <paramref name="soundEffectId"/> plays that <c>SoundEffects.dat</c> key directly. With <paramref name="result"/> != 0,
    /// 0x4e2 refuses a full recovery flask silently, any other non-zero on a flask plays <c>UseFlaskEmpty</c>, and any
    /// non-zero on a non-flask plays <c>GenericFail.ogg</c> and shows the floating error message.
    /// </summary>
    public static byte[] ItemUsed(uint typeHash, uint inventoryId, uint itemId, ushort result = 0, string soundEffectId = "")
    {
        var w = new LoginWriter().U16(ItemUsedId).U32(typeHash).U32(inventoryId).U32(itemId);
        if (string.IsNullOrEmpty(soundEffectId)) w.U16(0); else w.WStr(soundEffectId);
        return w.U32(result).ToArray();
    }

    /// <summary>
    /// S→C 0x0225: <c>CurrencyUseEffect</c> (vtable 0x1435e6f10, reader 0x1421b3100, handler 0x1421591b6 → 0x1402df2d0).
    /// 34 bytes: u32 BE rectLeft, rectTop, rectRight, rectBottom, currencyTypeHash, targetInventoryId, 0, 0.
    /// Plays the matching <c>Data/CurrencyUseEffects.dat</c> sound and <c>.bk2</c> overlay over the target item's grid rect.
    /// </summary>
    public static byte[] CurrencyUseEffect(uint rectLeft, uint rectTop, uint rectRight, uint rectBottom,
        uint currencyTypeHash, uint targetInventoryId) =>
        new LoginWriter().U16(CurrencyUseEffectId)
            .U32(rectLeft).U32(rectTop).U32(rectRight).U32(rectBottom)
            .U32(currencyTypeHash).U32(targetInventoryId).U32(0).U32(0).ToArray();

    public const ushort UseItemTypeOnId = 0x72;
    public const int UseItemTypeOnLength = 23;

    /// <summary>
    /// C→S 0x72 (23 bytes, live 2026-10-21): a currency used by type rather than item id: Shift repeats the picked-up
    /// stack (the client keeps it on the cursor while the inventory has more), and Alt-click swaps the held currency
    /// for its alternative (e.g. Orb of Alchemy on a rare item becomes Orb of Scouring) with an unset source cell
    /// (0xffff, 0xffff). It names the currency by its BaseItemTypes HASH32: u32 type, then u32 inventory id and u32
    /// item id of the target, all big-endian; then u8 0, u32 BE source inventory and u16 BE cell x, y
    /// of the stack the client picked up (3.30 capture: 39/39 uses joined to S→C 0x263 by type, inventory and item).
    /// Fusing capture: 00 00000001 0006 0000; Chromatic: 00 00000001 0007 0002; Alteration (live 2026-12-11):
    /// 00 00000001 0009 0002.
    /// </summary>
    public sealed record UseItemTypeOn(uint TypeHash, uint TargetInventoryId, uint TargetId)
    {
        /// <summary>C→S 0x72 trailing source-stack inventory id (0 when unspecified, e.g. an older packet). The init
        /// properties keep the 3-arg constructor and Deconstruct binary-compatible with compiled mods.</summary>
        public uint SourceInventoryId { get; init; }
        public ushort SourceCellX { get; init; }
        public ushort SourceCellY { get; init; }

        /// <summary>Record equality stays on the original three request fields; the source cell is optional wire
        /// metadata, so comparisons against 3-field requests (including already compiled mods) keep their meaning.</summary>
        public bool Equals(UseItemTypeOn? other) =>
            other is not null && TypeHash == other.TypeHash && TargetInventoryId == other.TargetInventoryId
            && TargetId == other.TargetId;

        public override int GetHashCode() => HashCode.Combine(TypeHash, TargetInventoryId, TargetId);
    }

    public static UseItemTypeOn ReadUseItemTypeOn(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        uint typeHash = r.U32(), targetInventoryId = r.U32(), targetId = r.U32();
        r.U8();
        return new(typeHash, targetInventoryId, targetId)
        {
            SourceInventoryId = r.U32(),
            SourceCellX = r.U16(),
            SourceCellY = r.U16(),
        };
    }

    public const ushort UseItemOnId = 0x71;
    public const int UseItemOnLength = 18;

    /// <summary>
    /// C→S 0x71 (18 bytes, live 2026-10-20): use an item on another one, e.g. right-click a Scroll of Wisdom, then click
    /// an unidentified item. u32 inventory id and u32 item id of the used item, then of the target, all big-endian.
    /// </summary>
    public sealed record UseItemOn(uint InventoryId, uint ItemId, uint TargetInventoryId, uint TargetId);

    public static UseItemOn ReadUseItemOn(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U32());
    }

    public const ushort UseItemOnTwoId = 0x73;
    public const int UseItemOnTwoLength = 26;

    /// <summary>
    /// C→S 0x73 (26 bytes, live 2026-12-05): use an item on two others, sent once, after the third click: an Awakener's
    /// Orb (CurrencyUseType 4) right-clicked, then the item to take the influence from, then the one to apply it to; the
    /// first two clicks send nothing. u32 inventory id and u32 item id of the used item, of the first item clicked, then
    /// of the second, all big-endian.
    /// </summary>
    public sealed record UseItemOnTwo(uint InventoryId, uint ItemId, uint FirstInventoryId, uint FirstId,
        uint SecondInventoryId, uint SecondId);

    public static UseItemOnTwo ReadUseItemOnTwo(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U32(), r.U32(), r.U32());
    }

    public const ushort UseItemOnObjectId = 0x74;
    public const int UseItemOnObjectLength = 14;

    /// <summary>
    /// C→S 0x74 (14 bytes; writer 0x141f9ad60, live 2026-11-17): an item used on a world object, e.g. right-click a currency
    /// item, then click a strongbox: <c>0074 00000001 0000000E 04000000</c>, u32 inventory id and u32 item id of the used
    /// item, then u32 the object's id, all big-endian.
    /// </summary>
    public sealed record UseItemOnObject(uint InventoryId, uint ItemId, uint TargetObjectId);

    public static UseItemOnObject ReadUseItemOnObject(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32());
    }

    public const ushort UseItemTypeOnPassiveId = 0x78;
    public const int UseItemTypeOnPassiveLength = 17;

    /// <summary>
    /// C→S 0x78 (17 bytes, writer 0x141f9b0b0, senders 0x1409c9040 / 0x142168f60): Shift-click / repeat use of a
    /// passive-tree currency (Tattoo or Orb of Scouring) named by type rather than item id.
    /// u32 BE BaseItemTypes HASH32 (+2), u32 (+6), u16 (+10), u16 (+12), u8 flags (+14), u16 BE PassiveSkillGraphId (+15).
    /// </summary>
    public sealed record UseItemTypeOnPassive(uint TypeHash, byte Flags, ushort Node);

    public static UseItemTypeOnPassive ReadUseItemTypeOnPassive(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        uint typeHash = r.U32();
        r.U32(); r.U16(); r.U16();
        return new(typeHash, r.U8(), r.U16());
    }

    public const ushort UseItemTypeOnObjectId = 0x79;
    public const int UseItemTypeOnObjectLength = 18;

    /// <summary>
    /// C→S 0x79 (18 bytes, writer 0x141f9b330, sender 0x14011cd4e): Shift-click / repeat use of currency on a world
    /// object (strongbox, essence monolith) named by BaseItemTypes HASH32.
    /// u32 BE BaseItemTypes HASH32 (+2), u32 BE target object id (+6), u32 (+10), u16 (+14), u16 (+16).
    /// </summary>
    public sealed record UseItemTypeOnObject(uint TypeHash, uint TargetObjectId);

    public static UseItemTypeOnObject ReadUseItemTypeOnObject(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32());
    }

    public const ushort UseItemOnPassiveId = 0x77;
    public const int UseItemOnPassiveLength = 12;

    /// <summary>
    /// C→S 0x77 (12 bytes, live 2026-10-29): a tattoo used on a passive. Captured after right-clicking
    /// Tattoo of the Ngamahu Firewalker and clicking an allocated small Strength node:
    /// <c>0077 00000001 0000049C 5335</c> — u32 inventory id, u32 item id, u16 PassiveSkillGraphId, all big-endian.
    /// </summary>
    public sealed record UseItemOnPassive(uint InventoryId, uint ItemId, ushort Node);

    public static UseItemOnPassive ReadUseItemOnPassive(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U16());
    }

    public const int ItemActionLength = 14;

    /// <summary>
    /// C→S 0x4a (class 0x1435ca0e8, write 0x141fa7300, sender 0x142165f30; 14 bytes): a click with the held item on an
    /// item (live 2026-10-19: a held Scroll Fragment clicked on another one sends this, not 0x2a). u32 inventory id with
    /// HNC side-channel bits from bit 20 (mask 0xc00fffff), u32 the clicked item's id, u8 flags (bits 0-2: sender params 6
    /// and 7 shifted left once, bit 2 = Shift held; HNC bits 3-7), u8 (3 unless the caller passes its own), u16 (two bytes, low first; differs
    /// on every click, unknown).
    /// </summary>
    public sealed record ItemAction(uint InventoryId, uint ItemId, byte Flags, byte B, ushort Extra);

    public static ItemAction ReadItemAction(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        uint inventory = r.U32() & 0xc00fffff, item = r.U32();
        byte flags = (byte)(r.U8() & 0x07), b = r.U8(), lo = r.U8(), hi = r.U8();
        return new(inventory, item, flags, b, (ushort)(lo | hi << 8));
    }

    public const int SplitStackLength = 17;

    /// <summary>
    /// C→S 0x7c (class 0x1435ca810, write 0x141f97160, sender 0x14216bff0; 17 bytes): Shift + click on a stack, then the
    /// split window's amount. u32 inventory id, u32 item id, u32 amount, u8 (3 unless the caller passes its own), u16 (two
    /// bytes, low first; differs every time, unknown). No side-channel bits.
    /// </summary>
    public sealed record SplitStack(uint InventoryId, uint ItemId, uint Amount, byte B);

    public static SplitStack ReadSplitStack(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        return new(r.U32(), r.U32(), r.U32(), r.U8());
    }

    /// <summary>C→S 0x1a1 (variable length, writer 0x141fa2270, senders 0x14021de00 / 0x1402fbbf0 / 0x140b10ca0):
    /// set or clear an item's price note. u32 BE inventory id, u32 BE (item id | (flag &lt;&lt; 31)), WStr note.</summary>
    public const ushort SetItemNoteId = 0x1a1;

    public sealed record SetItemNote(uint InventoryId, uint ItemId, bool Flag, string Note);

    public static int? SetItemNoteLength(ReadOnlySpan<byte> m) =>
        MeasureSetItemNoteLength(m, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasureSetItemNoteLength(ReadOnlySpan<byte> m, out int length)
    {
        length = 0;
        if (m.Length < 10) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(m[10..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        length = 10 + textLength;
        return WireMeasure.Ok;
    }

    public static SetItemNote ReadSetItemNote(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        uint inventory = r.U32();
        uint rawItem = r.U32();
        return new(inventory, rawItem & 0x7fffffff, (rawItem & 0x80000000) != 0, r.WStr());
    }

    /// <summary>C→S 0x1a2 (variable length, writer 0x141fa2510, sender 0x140b05b50): Ctrl + click of an inventory item while
    /// the Merchant window is open, after the client asked for its price. u8 (1: the item is in the expanded inventory,
    /// type 0x54), u32 BE item id, WStr note (as in 0x1a1), u32 BE inventory id of the merchant tab, u8 + u8 token (low
    /// byte first, as in 0xe0). Live 2026-11-26: <c>01A2 00 4000000D 000D "~b/o 1 divine" 00000A00 90 86</c>.</summary>
    public const ushort ListWithPriceId = 0x1a2;

    public sealed record ListWithPrice(bool Expanded, uint ItemId, string Note, uint InventoryId, byte TokenLo, byte TokenHi);

    public static int? ListWithPriceLength(ReadOnlySpan<byte> m) =>
        MeasureListWithPriceLength(m, out int length) == WireMeasure.Ok ? length : null;

    internal static WireMeasure MeasureListWithPriceLength(ReadOnlySpan<byte> m, out int length)
    {
        length = 0;
        if (m.Length < 7) return WireMeasure.Incomplete;
        var status = LoginReader.TryMeasureWStr(m[7..], out int textLength);
        if (status != WireMeasure.Ok) return status;
        if (m.Length < 7 + textLength + 6) return WireMeasure.Incomplete;
        length = 7 + textLength + 6;
        return WireMeasure.Ok;
    }

    public static ListWithPrice ReadListWithPrice(ReadOnlySpan<byte> m)
    {
        var r = new LoginReader(m[2..]);
        bool expanded = r.U8() != 0;
        uint item = r.U32();
        string note = r.WStr();
        return new(expanded, item, note, r.U32(), r.U8(), r.U8());
    }
}

/// <summary>The DeepwaterChart component's three bytes: the Area Level (+0x30), the rotation (+0x31) and the DeepwaterRooms
/// row. Rotation: quarter turns applied to the room's connection mask as the DeepwaterPlugin cell orientation
/// (0x141fbeda0); not copied by the client's component copy.</summary>
public readonly record struct ChartData(byte AreaLevel, byte Rotation, byte Room);

/// <summary>The MapKey component's optional fields (reader 0x1424b5290, a flag byte then each present field): bit 0 a
/// <c>Words</c> HASH32 (+0x30: the unique a Valdo Map rewards, "Reward: Foil {0}"), bit 1 a <c>WorldAreas</c> HASH16
/// (+0x20: the layout the map names, "Burial Chambers Map"), bit 2 a u8 (+0x40, meaning unknown). Null sends none.</summary>
public sealed record MapKeyData(uint? RewardWord = null, ushort? Area = null, byte? Extra = null);
