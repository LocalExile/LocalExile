using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// A character's items, by Inventories.dat row (the Gateway registers inventory id = row + 1 for every row, 05 §2). Kept
/// in memory per character name and saved after every change (<see cref="CharacterSaves"/>, data/saves/), so they follow
/// the player through area changes and Gateway restarts.
/// </summary>
public sealed partial class PlayerInventories
{
    public const byte MainInventory = 0, BodyArmour = 1, Weapon1 = 2, Offhand1 = 3, Helmet = 4, Amulet = 5,
        Ring1 = 6, Ring2 = 7, Gloves = 8, Boots = 9, Belt = 10, Flask = 11, MapDevice = 13, Weapon2 = 14,
        Offhand2 = 15, CraftingBench = 16, PassiveJewels = 23, AnimatedGuardianEquipment = 24, AtlasUpgrades = 39, HarvestCrafting = 43,
        HeistNpcEquipmentFirst = 45, HeistNpcEquipmentCount = 9,
        ExpandedInventory = 84, MavenInvitations = 86, KalguurDisenchanting = 87, KalguurMapping = 88,
        RecombinatorInput = 92, RecombinatorOutput = 93, MemoryLineMaps = 94, BrequelStorage = 101,
        Mercenary1 = 95, Mercenary2 = 96, Mercenary3 = 97,
        Ring3 = 102, MercenaryTemporary = 107, AbyssExchangeInput = 110, AbyssExchangeOutput = 111, DeepwaterCollection = 114,
        Cursor = InstanceInventories.CursorRow;

    // Extend PassiveJewels1 only when Atlas jewel slots are loaded (matches the paired overlay width of 64).
    public static InstanceInventories.Slot SlotFor(byte row)
    {
        var slot = InstanceInventories.PlayerDefaults[row];
        if (row != PassiveJewels || Program.Passives?.AtlasJewelSlots is not { Count: > 0 }) return slot;
        int needed = Math.Max(64, Program.Passives.MaxAtlasJewelSlot + 1);
        if (needed > byte.MaxValue)
            throw new InvalidOperationException($"PassiveJewels1 width {needed} exceeds protocol byte maximum ({byte.MaxValue}).");
        return slot with { Width = (byte)Math.Max((int)slot.Width, needed) };
    }

    /// <summary>One equipment slot inside a 17×4 mercenary inventory (<c>MercenaryInventories.dat</c>, always <c>Y = 0</c>).</summary>
    public readonly record struct MercenarySlotSpec(byte EquipmentRow, byte CellX, byte Width, byte Height);

    /// <summary>All 10 mercenary equipment slots from <c>MercenaryInventories.dat</c> (total width 17, max height 4).</summary>
    public static readonly MercenarySlotSpec[] MercenarySlots =
    [
        new(BodyArmour, 0, 2, 3),
        new(Weapon1, 2, 2, 4),
        new(Offhand1, 4, 2, 4),
        new(Helmet, 6, 2, 2),
        new(Amulet, 8, 1, 1),
        new(Ring1, 9, 1, 1),
        new(Ring2, 10, 1, 1),
        new(Gloves, 11, 2, 2),
        new(Boots, 13, 2, 2),
        new(Belt, 15, 2, 1),
    ];

    public static bool IsMercenaryRow(byte row) => row is Mercenary1 or Mercenary2 or Mercenary3 or MercenaryTemporary;
    public static bool IsPermanentMercenaryRow(byte row) => row is Mercenary1 or Mercenary2 or Mercenary3;

    public static byte? MercenaryRowForKey(byte key) => key switch
    {
        0 => Mercenary1,
        1 => Mercenary2,
        2 => Mercenary3,
        3 => MercenaryTemporary,
        _ => null,
    };

    public static byte? MercenaryKeyForRow(byte row) => row switch
    {
        Mercenary1 => 0,
        Mercenary2 => 1,
        Mercenary3 => 2,
        MercenaryTemporary => 3,
        _ => null,
    };

    /// <summary>Resolves C→S 0x010c <c>Target</c> (roster key 0..3 when moving into mercenary, or <c>Inventories._row</c>
    /// 95/96/97/107 when moving out) to a roster key 0..3.</summary>
    public static byte? MercenaryKeyForTarget(byte target) => target switch
    {
        <= 3 => target,
        Mercenary1 => 0,
        Mercenary2 => 1,
        Mercenary3 => 2,
        MercenaryTemporary => 3,
        _ => null,
    };

    public static byte? MercenaryRowForTarget(byte target) =>
        MercenaryKeyForTarget(target) is byte key ? MercenaryRowForKey(key) : null;

    public static MercenarySlotSpec? MercenarySlotAtX(int x)
    {
        foreach (var spec in MercenarySlots)
            if (x >= spec.CellX && x < spec.CellX + spec.Width) return spec;
        return null;
    }

    public static MercenarySlotSpec? MercenarySlotForEquipmentRow(byte equipmentRow)
    {
        foreach (var spec in MercenarySlots)
            if (spec.EquipmentRow == equipmentRow) return spec;
        return null;
    }

    private static readonly ConcurrentDictionary<string, PlayerInventories> ByCharacter = new(StringComparer.OrdinalIgnoreCase);

    // Persistent gem edits replace immutable records without replacing the physical socketed gem.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, object> GemIdentities = new();
    public static object GemIdentity(Item gem) => GemIdentities.GetValue(gem, _ => new());
    public static Item PreserveGemIdentity(Item before, Item after)
    {
        if (!ReferenceEquals(before, after)) GemIdentities.AddOrUpdate(after, GemIdentity(before));
        return after;
    }

    private readonly Dictionary<byte, List<InventoryItem>> _items = [];
    private readonly Dictionary<byte, uint> _revisions = [];
    private uint _nextItemId = 1;
    private readonly Lock _lock = new();
    private readonly GemSourceLifetimes.SourceStore _gemSourceLifetimes = new();
    private string? _owner;   // the character whose save this is; null while the start kit is being built
    private Guid? _characterId;  // immutable account_characters.id this cached inventory belongs to
    private ModCatalog? _mods;  // to save mods by their Mods.dat Id
    private Item? _startWeapon;
    CharacterSaves.OpeningTutorial? newTutorial;
    private bool _stale;  // dropped after a failed save: the database has the items as they are
    private bool _unsaved;  // ChangeUnsaved changed something the database doesn't have yet
    private bool _unsavedContent;  // ... and it was more than flask charges or within-level gem experience
    // Items offered to an NPC while the sell window is open (id → its cell in the offer). As in 3.29 an offered item stays
    // in its inventory cell, a greyed imprint that keeps its size and collision, until the sale ends: nothing can take its
    // cell, so a cancel always puts every item back where it was. In memory only: a sale that ends any other way (a
    // disconnect, a crash) is a cancel, and the save already has every item in its place.
    private readonly Dictionary<uint, (byte X, byte Y)> _offered = [];
    private (byte Row, byte X, byte Y)? _heldFrom;  // where the held item was picked up from (PickUp)

    /// <summary>The class's start weapon while it waits on the ground for the character (as on the real game's Twilight
    /// Strand: the Gateway puts it near the spawn of each instance the character enters outside towns); null once picked
    /// up. New characters receive it on the ground; existing saved equipment is preserved.</summary>
    public Item? StartWeapon
    {
        get { lock (_lock) return _startWeapon; }
    }

    /// <summary>Makes <paramref name="weapon"/> the start weapon waiting on the ground, and saves it.</summary>
    public void SetStartWeapon(Item weapon)
    {
        lock (_lock)
        {
            _startWeapon = weapon;
            Interlocked.Increment(ref _mutations);
        }
        Persist();
    }

    /// <summary>The start weapon was picked up: true the first time. It leaves the save with the pickup's own change (the
    /// <see cref="Put"/> that follows), so a crash never keeps it both waiting and in an inventory.</summary>
    public bool ClaimStartWeapon()
    {
        lock (_lock)
        {
            if (_startWeapon is null) return false;
            _startWeapon = null;
            Interlocked.Increment(ref _mutations);
            return true;
        }
    }

    /// <summary>Writes the character's save (every inventory, with item ids and cells, and the start weapon), in a
    /// transaction of its own or the one it runs in (<see cref="Saves"/>).</summary>
    long _changes;
    long _mutations;
    (byte Row, InventoryItem Item)[]? _equipmentSnapshot;
    long _equipmentSnapshotMutation = -1;
    IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)>? _socketedGemPlaces;
    long _socketedGemPlacesMutation = -1;

    /// <summary>How many times the items' content changed: a reader that saw the count sees whether they changed. A charge
    /// count changed by <see cref="ChangeUnsaved"/> is not counted, not even when <see cref="SaveUnsaved()"/> writes it:
    /// charges are read live, never from an answer kept for this count. Its other changes count when they are saved.</summary>
    public long Changes => Interlocked.Read(ref _changes);

    /// <summary>Monotonic count of all inventory mutations (saved and unsaved).</summary>
    public long Mutations => Interlocked.Read(ref _mutations);

    // One immutable host per equipment slot. Track exact replacements, including a same-type gem swap or
    // an item removed and put back before the output queue drains. A backpack save cannot invalidate gem XP.
    readonly InventoryItem?[] _gemHosts = new InventoryItem?[GemExperienceRows.Length];
    long _gemLayout;

    void RefreshGemHosts(bool changed = false)
    {
        lock (_lock)
        {
            for (int i = 0; i < GemExperienceRows.Length; i++)
            {
                _items.TryGetValue(GemExperienceRows[i], out var items);
                var host = items is { Count: > 0 } ? items[0] : null;
                // Fall back conservatively if a mod allows multiple items in an equipment slot.
                if (items is { Count: > 1 } || !ReferenceEquals(host, _gemHosts[i])) changed = true;
                _gemHosts[i] = host;
            }
            if (changed) GemContentChanged();
        }
    }

    /// <summary>Counts every change that can change which gems the client's S→C 0x00c3 lands on (an equipment change, a gem
    /// level-up, an unsaved change in a <see cref="GemExperienceRows"/> row) and every full resend of gem rows
    /// (<see cref="GemRowsResent"/>), but not a kill's gem experience. A 0x00c3 queued while it is unchanged reaches the
    /// gems that earned it.</summary>
    public long GemLayout => Interlocked.Read(ref _gemLayout);

    /// <summary>The client was sent its gem rows in full: a 0x00c3 queued before would count their experience twice.</summary>
    public void GemRowsResent() => Interlocked.Increment(ref _gemLayout);

    /// <summary>Equipment and socket contents used by combat. A full resend of within-level XP only affects delivery.</summary>
    public long GemContent => Interlocked.Read(ref _gemContent);
    long _gemContent;

    void GemContentChanged()
    {
        Interlocked.Increment(ref _gemContent);
        Interlocked.Increment(ref _gemLayout);
    }

    void Persist(bool saveWeaponSet = false, bool contentChanged = true)
    {
        if (contentChanged)
            lock (_lock)
            {
                _unsavedContent = false;   // counted here
                Interlocked.Increment(ref _changes);
            }
        RefreshGemHosts(saveWeaponSet);
        if (_owner is not { } owner) return;
        Saves.Atomically(() =>
        {
            if (_stale) throw new InvalidOperationException($"items of {owner}: changed on a copy dropped after a failed save");
            // A failed save leaves this copy ahead of the database: drop it, the next use loads the items as saved.
            Saves.Db.OnRollback(() =>
            {
                _stale = true;
                _gemSourceLifetimes.RetireOwner();
                ByCharacter.TryRemove(new KeyValuePair<string, PlayerInventories>(owner, this));
            });
            // Copied under the items' lock, inside the transaction: an older copy never lands after a newer one. The rest
            // of the save (skill bar, experience, passives) stays as it is.
            Dictionary<byte, List<CharacterSaves.SavedPlacement>> saved;
            CharacterSaves.SavedItem? weapon;
            byte weaponSet;
            lock (_lock)
            {
                // This copy also has a content change that landed after the count above (or after SaveUnsaved looked):
                // count it too, or a reader keeps an answer from before it.
                if (_unsavedContent) Interlocked.Increment(ref _changes);
                _unsaved = _unsavedContent = false;   // this copy has it (a rollback drops the whole object)
                saved = _items.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key,
                    kv => kv.Value.Select(i => new CharacterSaves.SavedPlacement(i.Id, i.X, i.Y, CharacterSaves.ToSaved(i.Item, _mods))).ToList());
                weapon = _startWeapon is null ? null : CharacterSaves.ToSaved(_startWeapon, _mods);
                weaponSet = WeaponSet;
            }
            CharacterSaves.SetInventories(owner, saved, weapon);
            if (saveWeaponSet)
                CharacterSaves.ChangeModuleData(owner, WeaponSetSaveKey, _ => weaponSet == 1 ? "1" : "0");
        });
    }

    public static uint InventoryId(byte row) => (uint)row + 1;
    public static byte? Row(uint inventoryId) => inventoryId >= 1 && inventoryId <= InstanceInventories.PlayerDefaults.Length ? (byte)(inventoryId - 1) : null;

    public IReadOnlyList<InventoryItem> Items(byte row)
    {
        lock (_lock) return _items.TryGetValue(row, out var l) ? [.. l] : [];
    }

    public bool AnyOwnedItem(Func<Item, bool> match)
    {
        lock (_lock) return _items.Values.Any(row => row.Any(item => match(item.Item)));
    }

    public InventoryItem Add(byte row, byte x, byte y, Item item)
    {
        InventoryItem placed;
        lock (_lock)
        {
            if (row == Cursor) _heldFrom = null;
            placed = new InventoryItem(_nextItemId++, x, y, item);
            (_items.TryGetValue(row, out var l) ? l : _items[row] = []).Add(placed);
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return placed;
    }

    /// <summary>Puts an item (keeping its id) at a cell.</summary>
    public InventoryItem Put(byte row, InventoryItem item)
    {
        lock (_lock)
        {
            if (row == Cursor) _heldFrom = null;
            (_items.TryGetValue(row, out var l) ? l : _items[row] = []).Add(item);
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return item;
    }

    /// <summary>Sets or clears an item's price note (e.g. C→S 0x1a1 with Flag=1 pricing a held cursor item before
    /// placement into an async-trade tab). Returns the updated item or null if not found.</summary>
    public InventoryItem? SetItemNote(byte row, uint itemId, string? note)
    {
        string? normalized = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalized is { Length: > 250 }) normalized = normalized[..250];
        InventoryItem updated;
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;
            if (!_items.TryGetValue(row, out var list)) return null;
            int at = list.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            updated = list[at] = list[at] with { Item = list[at].Item with { Note = normalized } };
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return updated;
    }

    /// <summary>What an item needs for placement: its grid size, ItemClasses Id, the catalogue stack size (1: no stack),
    /// what a full stack becomes (null: it stays; 5 Scroll Fragments → a Scroll of Wisdom) and whether it is a Delve Fossil.
    /// <see cref="MaxStack"/> is the catalogue value; <see cref="EffectiveMaxStack"/> applies the mod hook where it is a
    /// per-cell limit (player inventory and normal stash tabs).</summary>
    public readonly record struct Shape(byte Width, byte Height, string Class, ushort MaxStack = 1, Func<Item>? FullStack = null,
        bool IsFossil = false)
    {
        public bool UsesBothHands { get; init; }
        public bool RequiresCorruptedGems { get; init; }
    }

    /// <summary>How many of <paramref name="item"/> one cell of the player inventory or a normal stash tab holds: the
    /// catalogue stack (<see cref="Shape.MaxStack"/>), with <see cref="GameEvents.ItemStackLimit"/> applied for item types
    /// that have a Stack component. Non-stackable types (even if a subscriber wants them stackable), socketed items and
    /// full-stack conversion thresholds keep catalogue values; a full-stack type cannot exceed its conversion size.</summary>
    public static int EffectiveMaxStack(Item item, Shape shape)
    {
        int catalogue = Math.Max((int)shape.MaxStack, 1);
        if (catalogue <= 1 || HasSocketedGem(item) || !item.Components.Contains("Stack")) return catalogue;
        if (!GameEvents.ItemStackLimit.Any) return catalogue;
        int limit = Math.Max((int)(ushort)GameEvents.WithItemStackLimit(item.TypeHash, (ushort)catalogue), 1);
        return shape.FullStack is not null ? Math.Min(limit, catalogue) : limit;
    }

    /// <summary>A stack that reached its catalogue max becomes its full-stack item (one of it, same id and cell).</summary>
    public static InventoryItem Completed(InventoryItem it, Shape shape) =>
        shape.FullStack is { } full && shape.MaxStack > 1 && it.Item.StackSize >= shape.MaxStack ? it with { Item = Combine(it.Item, full) } : it;

    // A completed stack inherits the pieces' mark. Treat their mark alone as stackable data
    // so a new drop can grow another stolen stack but cannot contaminate an ordinary one.
    // Keep every non-Dredge bit (such as TradeLockedHeaderFlag) and carry the Dredge pair only when both bits were set.
    static Item Combine(Item pieces, Func<Item> full) =>
        full().WithStolen(pieces.Stolen) with
        {
            HeaderFlags = (ushort)((pieces.HeaderFlags & ~6) | ((pieces.HeaderFlags & 6) == 6 ? 6 : 0))
        };

    static bool Stackable(Item item) => item.MercenaryContract is null && !HasSocketedGem(item)
        && (item.ContentData is not { Count: > 0 } data || data.Count == 1 && item.Stolen);

    /// <summary>Whether two items satisfy the server's canonical stack-merge rules (matching type hash, stackable
    /// persistent metadata, matching stolen mark, no socketed gems or mercenary contracts, and compatible notes).</summary>
    public static bool CanStackTogether(Item target, Item incoming) =>
        target.TypeHash == incoming.TypeHash
        && Stackable(target)
        && Stackable(incoming)
        && target.Stolen == incoming.Stolen
        && target.HeaderFlags == incoming.HeaderFlags
        && CanMergeNotes(target.Note, incoming.Note);

    /// <summary>Preserves an existing note when merging an unmarked stack with a noted one.</summary>
    public static string? CombineStackNotes(string? targetNote, string? incomingNote) =>
        MergeNotes(targetNote, incomingNote);

    /// <summary>The held item went to <see cref="Row"/> as <see cref="Placed"/>; <see cref="Displaced"/> (the one it was
    /// dropped on) is now held, unless it was locked mercenary gear replaced in-place, in which case it is discarded and
    /// its id is recorded in <see cref="DestroyedId"/>. <see cref="Merged"/>: the held stack went onto a stack of its type
    /// instead, which is <see cref="Placed"/> now (same id, larger); <see cref="Rest"/> is what is still held (same id as
    /// <see cref="Held"/>), or null. <see cref="FromRow"/> is the inventory row the held item came from, if picked up from one.</summary>
    public sealed record Placement(byte Row, InventoryItem Placed, InventoryItem Held, InventoryItem? Displaced,
        bool Merged = false, InventoryItem? Rest = null, byte? FromRow = null, uint? DestroyedId = null);

    /// <summary>
    /// Puts the item held on the cursor into inventory <paramref name="row"/> at (x, y). Equipment and other single-item
    /// inventories take it at (0, 0) when its class fits (<see cref="Accepts"/>); grids need it inside the grid. When exactly
    /// one item is in the way it is swapped onto the cursor, unless it is a stack of the held stack's type with room: then
    /// the held stack fills it and the rest stays held. Two or more refuse the move. Returns null with the reason.
    /// </summary>
    /// <remarks>With <paramref name="one"/> (Shift + click, 0x2a's first flag) only one of a held stack goes: into an
    /// empty cell as a new item, or onto a stack of its type with room; the rest stays held.</remarks>
    public Placement? Place(byte row, int x, int y, Func<Item, Shape?> shapeOf, out string why, bool one = false,
        bool expandedAllowed = false, Player? player = null)
    {
        var (heldType, heldLimit) = ResolveCursorStackLimit(shapeOf);
        var result = PlaceCore(row, x, y, shapeOf, out why, one, expandedAllowed, player: player, heldType: heldType, heldLimit: heldLimit);
        if (result is not null) Persist();
        return result;
    }

    // Vendor and quest-reward preflight uses the same placement checks without putting an unpaid item on the cursor.
    public Placement? PreviewPurchase(byte row, int x, int y, Item item, Func<Item, Shape?> shapeOf,
        bool expandedAllowed = false, bool allowDisplace = true) =>
        PreviewPurchase(row, x, y, item, shapeOf, ResolveStackLimits(item, shapeOf), expandedAllowed, allowDisplace);

    /// <summary>As <see cref="PreviewPurchase(byte, int, int, Item, Func{Item, Shape?}, bool, bool)"/> with stack limits
    /// resolved before any transaction or container lock.</summary>
    public Placement? PreviewPurchase(byte row, int x, int y, Item item, Func<Item, Shape?> shapeOf,
        (int Limit, int FullLimit) limits, bool expandedAllowed = false, bool allowDisplace = true) =>
        PlaceCore(row, x, y, shapeOf, out _, expandedAllowed: expandedAllowed, incoming: new InventoryItem(0, 0, 0, item),
            preview: true, allowDisplace: allowDisplace, heldType: item.TypeHash, heldLimit: limits.Limit);

    /// <summary>Places a newly acquired item (quest reward or vendor purchase) directly at (<paramref name="x"/>, <paramref name="y"/>)
    /// in <paramref name="row"/> using the same placement, stack-merge and single-item swap rules as <see cref="Place"/>.</summary>
    public Placement? PlaceIncoming(byte row, int x, int y, Item item, Func<Item, Shape?> shapeOf, out string why,
        bool expandedAllowed = false, bool allowDisplace = true) =>
        PlaceIncoming(row, x, y, item, shapeOf, out why, ResolveStackLimits(item, shapeOf), expandedAllowed, allowDisplace);

    /// <summary>As <see cref="PlaceIncoming(byte, int, int, Item, Func{Item, Shape?}, out string, bool, bool)"/> with stack
    /// limits resolved before any transaction or container lock.</summary>
    public Placement? PlaceIncoming(byte row, int x, int y, Item item, Func<Item, Shape?> shapeOf, out string why,
        (int Limit, int FullLimit) limits, bool expandedAllowed = false, bool allowDisplace = true)
    {
        var result = PlaceCore(row, x, y, shapeOf, out why, expandedAllowed: expandedAllowed,
            incoming: new InventoryItem(0, 0, 0, item), allowDisplace: allowDisplace, heldType: item.TypeHash, heldLimit: limits.Limit);
        if (result is not null) Persist();
        return result;
    }

    // Stack-limit subscribers can read another store: resolve them before taking an inventory lock.
    (uint Type, int Limit) ResolveCursorStackLimit(Func<Item, Shape?> shapeOf)
    {
        Item? held;
        lock (_lock) held = _items.TryGetValue(Cursor, out var cursor) && cursor.Count > 0 ? cursor[0].Item : null;
        return held is null ? (0, 0) : ResolveItemStackLimit(held, shapeOf);
    }

    static (uint Type, int Limit) ResolveItemStackLimit(Item item, Func<Item, Shape?> shapeOf)
    {
        return shapeOf(item) is { } shape ? (item.TypeHash, EffectiveMaxStack(item, shape)) : (item.TypeHash, 0);
    }

    /// <summary>The single item that placing the held item at (<paramref name="x"/>, <paramref name="y"/>) in
    /// <paramref name="row"/> would swap out onto the cursor, or null when nothing (or more than one item) is in the way,
    /// or when the move would merge into a stack or split one off.</summary>
    public InventoryItem? DisplacedByPlace(byte row, int x, int y, Func<Item, Shape?> shapeOf, bool one = false)
    {
        var (heldType, heldLimit) = ResolveCursorStackLimit(shapeOf);
        lock (_lock) return DisplacedByPlaceCore(row, x, y, shapeOf, one, heldType, heldLimit);
    }

    /// <summary>The single item that clicking the held item onto <paramref name="itemId"/> in <paramref name="row"/>
    /// would swap out onto the cursor, or null when it would not swap a single item.</summary>
    public InventoryItem? DisplacedByMerge(byte row, uint itemId, Func<Item, Shape?> shapeOf, bool one = false)
    {
        var (heldType, heldLimit) = ResolveCursorStackLimit(shapeOf);
        lock (_lock)
            return ItemsIn(row).FirstOrDefault(i => i.Id == itemId) is { } target
                ? DisplacedByPlaceCore(row, target.X, target.Y, shapeOf, one, heldType, heldLimit) : null;
    }

    InventoryItem? DisplacedByPlaceCore(byte row, int x, int y, Func<Item, Shape?> shapeOf, bool one, uint heldType, int heldLimit)
    {
        // PlaceCore's own checks, changing nothing: what it would swap out, before its stack rules.
        if (PlaceCore(row, x, y, shapeOf, out _, expandedAllowed: true, preview: true, heldType: heldType, heldLimit: heldLimit)
            is not { Displaced: { } under, Held: var held }) return null;
        if (one && held.Item.StackSize > 1) return null;
        int limit = held.Item.TypeHash == heldType && heldLimit > 0
            ? Math.Clamp(heldLimit, 1, ushort.MaxValue)
            : Math.Max((int)(shapeOf(held.Item)?.MaxStack ?? 1), 1);
        return under.Item.TypeHash == held.Item.TypeHash && under.Item.Stolen == held.Item.Stolen
            && limit > 1
            && Stackable(held.Item) && Stackable(under.Item)
            && under.Item.StackSize < limit
            && CanMergeStacks(under.Item, held.Item) ? null : under;
    }

    Placement? PlaceCore(byte row, int x, int y, Func<Item, Shape?> shapeOf, out string why, bool one = false, bool expandedAllowed = false,
        InventoryItem? incoming = null, bool preview = false, bool allowDisplace = true, Player? player = null,
        uint heldType = 0, int heldLimit = 0)
    {
        if (row == AnimatedGuardianEquipment) { why = "Animated Guardian equipment is read-only"; return null; }
        if (!preview && player is not null && GameEvents.InventoryRefusal.Any)
        {
            Item? candidate = incoming?.Item;
            if (candidate is null)
                lock (_lock) candidate = ItemsIn(Cursor).FirstOrDefault()?.Item;
            if (candidate is not null)
                foreach (var (owner, run) in GameEvents.InventoryRefusal.Subscribers(player))
                {
                    string? refused = null;
                    GameEventOwners.Guard(owner, nameof(GameEvents.InventoryRefusal), () => refused = run(player, row, candidate));
                    if (refused is not null) { why = refused; return null; }
                }
        }
        lock (_lock)
        {
            why = "";
            if (row == ExpandedInventory && !expandedAllowed)
            { why = "extra backpack is disabled; existing items can still be removed"; return null; }
            if (row == Cursor || row >= InstanceInventories.PlayerDefaults.Length) { why = "not an inventory to place into"; return null; }
            var cursor = ItemsIn(Cursor);
            if (incoming is null && cursor.Count == 0) { why = "nothing held"; return null; }
            if (incoming is not null && cursor.Count != 0) { why = "something held"; return null; }
            var held = incoming ?? cursor[0];
            if (shapeOf(held.Item) is not { } shape) { why = "unknown item type"; return null; }
            // The limit was resolved before the lock; a changed held item falls back to its catalogue size.
            int mergeLimit = held.Item.TypeHash == heldType && heldLimit > 0
                ? Math.Clamp(heldLimit, 1, ushort.MaxValue)
                : Math.Max((int)shape.MaxStack, 1);
            var slot = SlotFor(row);
            List<InventoryItem> inTheWay;
            // A one-handed weapon put into an off hand while that side's main hand is empty goes to the main hand.
            if ((row == 3 || row == 15) && OneHand.Contains(shape.Class) && (!_items.TryGetValue((byte)(row - 1), out var main) || main.Count == 0))
                row = (byte)(row - 1);
            if (slot.SingleItem)
            {
                slot = InstanceInventories.PlayerDefaults[row];
                if (!Accepts(row, shape.Class, player)) { why = $"{shape.Class} does not go in row {row}"; return null; }
                if (HandConflict(row, shape, shapeOf, player) is { } conflict) { why = conflict; return null; }
                (x, y) = (0, 0);
                inTheWay = [.. ItemsIn(row)];
            }
            else if (IsMercenaryRow(row))
            {
                if (row == MercenaryTemporary) { why = "temporary mercenary gear is locked"; return null; }
                if (MercenarySlotAtX(x) is not { } spec || y < 0 || y >= spec.Height) { why = "invalid mercenary slot"; return null; }
                if (!Accepts(spec.EquipmentRow, shape.Class, null, mercenary: true)) { why = $"{shape.Class} does not go in mercenary slot {spec.EquipmentRow}"; return null; }
                if (shape.Width > spec.Width || shape.Height > spec.Height) { why = "item does not fit in mercenary slot"; return null; }
                if (MercenaryHandConflict(row, spec.EquipmentRow, shape, shapeOf) is { } conflict) { why = conflict; return null; }
                (x, y) = (spec.CellX, 0);
                inTheWay = [.. ItemsIn(row).Where(i => i.X >= spec.CellX && i.X < spec.CellX + spec.Width)];
            }
            else
            {
                if (x < 0 || y < 0 || x + shape.Width > slot.Width || y + shape.Height > slot.Height) { why = "outside the grid"; return null; }
                if (row == Flask && !Accepts(row, shape.Class)) { why = $"{shape.Class} does not go in the flask slots"; return null; }
                if (row == MapDevice && !global::MapDevice.AcceptsItem(held.Item.TypeHash, shape.Class, player)) { why = $"{shape.Class} does not go in the map device"; return null; }
                if (row == MapDevice && !global::MapDevice.AcceptsAt(held.Item.TypeHash, shape.Class, x, y, player)) { why = "a scarab does not go in the map device's top slot"; return null; }
                if (row == MavenInvitations && !AcceptsItem(row, held.Item.TypeHash, shape.Class)) { why = "only Maven invitations go in the Maven invitation slots"; return null; }
                if (row == MemoryLineMaps && !AcceptsItem(row, held.Item.TypeHash, shape.Class)) { why = $"{shape.Class} does not go in the memory line map device"; return null; }
                inTheWay = [.. ItemsIn(row).Where(i => shapeOf(i.Item) is { } s && i.X < x + shape.Width && x < i.X + s.Width && i.Y < y + shape.Height && y < i.Y + s.Height)];
            }
            if (inTheWay.Count > 1) { why = $"{inTheWay.Count} items in the way"; return null; }
            if (inTheWay.Any(i => i.Item.Reservation is not null)) { why = "item is reserved"; return null; }
            if (inTheWay.Any(i => _offered.ContainsKey(i.Id))) { why = "an item offered for sale is in the way"; return null; }
            bool canMerge = inTheWay is [var mergeTarget] && mergeTarget.Item.TypeHash == held.Item.TypeHash
                && mergeTarget.Item.Stolen == held.Item.Stolen
                && Stackable(held.Item) && Stackable(mergeTarget.Item)
                && mergeLimit > 1 && mergeTarget.Item.StackSize < mergeLimit
                && CanMergeStacks(mergeTarget.Item, held.Item);
            if (!allowDisplace && inTheWay.Count > 0 && !canMerge) { why = "cell is occupied"; return null; }
            if (inTheWay is [var lockedTarget] && lockedTarget.Item.MercenaryLocked && !IsPermanentMercenaryRow(row))
            { why = "locked mercenary gear cannot be removed"; return null; }
            byte? fromRow = incoming is null ? _heldFrom?.Row : null;
            if (preview) return new(row, held with { X = (byte)x, Y = (byte)y }, held, inTheWay.FirstOrDefault(), FromRow: fromRow);
            var items = ItemsIn(row);
            int amount = one ? 1 : held.Item.StackSize;
            if (canMerge && inTheWay is [var under])
            {
                int moved = Math.Min(amount, mergeLimit - under.Item.StackSize);
                var filled = Completed(under with
                {
                    Item = under.Item with
                    {
                        StackSize = (ushort)(under.Item.StackSize + moved),
                        Note = MergeNotes(under.Item.Note, held.Item.Note),
                    },
                }, shape);
                items[items.IndexOf(under)] = filled;
                InventoryItem? rest = null;
                if (moved < held.Item.StackSize)
                {
                    if (incoming is null) cursor[0] = rest = held with { Item = held.Item with { StackSize = (ushort)(held.Item.StackSize - moved) } };
                    else { rest = new InventoryItem(_nextItemId++, 0, 0, held.Item with { StackSize = (ushort)(held.Item.StackSize - moved) }); cursor.Add(rest); _heldFrom = null; }
                }
                else
                {
                    if (incoming is null) cursor.RemoveAt(0);
                    _heldFrom = null;
                }
                Interlocked.Increment(ref _mutations);
                return new(row, filled, held, null, Merged: true, rest, fromRow);
            }
            if (amount < held.Item.StackSize)
            {
                // One of the stack into an empty cell, as a new item.
                if (inTheWay.Count > 0) { why = "only one of the stack, and something is in the way"; return null; }
                var single = new InventoryItem(_nextItemId++, (byte)x, (byte)y, held.Item with { StackSize = (ushort)amount });
                items.Add(single);
                var left = cursor[0] = held with { Item = held.Item with { StackSize = (ushort)(held.Item.StackSize - amount) } };
                Interlocked.Increment(ref _mutations);
                return new(row, single, held, null, Rest: left, FromRow: fromRow);
            }
            if (incoming is null) cursor.RemoveAt(0);
            InventoryItem? displaced = null;
            uint? destroyedId = null;
            if (inTheWay.Count == 1)
            {
                items.Remove(inTheWay[0]);
                if (inTheWay[0].Item.MercenaryLocked)
                {
                    // Replacing a permanent mercenary's locked rolled gear consumes/discards the locked item in-place.
                    destroyedId = inTheWay[0].Id;
                    _heldFrom = null;
                }
                else
                {
                    displaced = inTheWay[0] with { X = 0, Y = 0 };
                    cursor.Add(displaced);
                    _heldFrom = (row, inTheWay[0].X, inTheWay[0].Y);
                }
            }
            else _heldFrom = null;
            var placedItem = IsPermanentMercenaryRow(row) && held.Item.MercenaryLocked ? held.Item with { MercenaryLocked = false } : held.Item;
            var placed = incoming is null ? held with { X = (byte)x, Y = (byte)y, Item = placedItem } : new InventoryItem(_nextItemId++, (byte)x, (byte)y, placedItem);
            items.Add(placed);
            Interlocked.Increment(ref _mutations);
            return new(row, placed, held, displaced, FromRow: fromRow, DestroyedId: destroyedId);
        }
    }

    /// <summary>
    /// The held item clicked on item <paramref name="itemId"/> in <paramref name="row"/> (C→S 0x4a): <see cref="Place"/> on
    /// that item's cell. A stack of the same type with room takes what fits (with <paramref name="one"/>, one) and the
    /// rest stays held; anything else is swapped (refused with <paramref name="one"/>). Null with the reason; nothing changes.
    /// </summary>
    public Placement? MergeOnto(byte row, uint itemId, Func<Item, Shape?> shapeOf, out string why, bool one = false,
        bool expandedAllowed = false, Player? player = null)
    {
        var (heldType, heldLimit) = ResolveCursorStackLimit(shapeOf);
        Placement? result;
        lock (_lock)
        {
            why = "";
            if (!_items.TryGetValue(Cursor, out var cursor) || cursor.Count == 0) { why = "nothing held"; return null; }
            var held = cursor[0];
            if (ItemsIn(row).FirstOrDefault(i => i.Id == itemId) is not { } target) { why = "no such item"; return null; }
            result = PlaceCore(row, target.X, target.Y, shapeOf, out why, one && held.Item.StackSize > 1, expandedAllowed, player: player,
                heldType: heldType, heldLimit: heldLimit);
        }
        if (result is not null) Persist();
        return result;
    }

    /// <summary>After the main hand (Weapon1 / Weapon2) was emptied: a one-handed weapon in that side's off hand moves to
    /// the main hand. Returns it (same id, now in the main hand), or null.</summary>
    public InventoryItem? PromoteOffhand(byte mainRow, Func<Item, Shape?> shapeOf)
    {
        var result = PromoteOffhandCore(mainRow, shapeOf);
        if (result is not null) Persist();
        return result;
    }

    InventoryItem? PromoteOffhandCore(byte mainRow, Func<Item, Shape?> shapeOf)
    {
        lock (_lock)
        {
            if (mainRow is not (2 or 14) || ItemsIn(mainRow).Count > 0) return null;
            var off = ItemsIn((byte)(mainRow + 1));
            if (off.Count == 0 || _offered.ContainsKey(off[0].Id)
                || shapeOf(off[0].Item) is not { } s || !OneHand.Contains(s.Class)) return null;
            var moved = off[0] with { X = 0, Y = 0 };
            off.RemoveAt(0);
            ItemsIn(mainRow).Add(moved);
            Interlocked.Increment(ref _mutations);
            return moved;
        }
    }

    /// <summary>The row an item is in (not the cursor), or null; null for an item offered for sale too, which nothing may
    /// move or use until the sale ends.</summary>
    public byte? RowOf(uint itemId)
    {
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;
            foreach (var (row, items) in _items)
                if (row != Cursor && items.Any(i => i.Id == itemId)) return row;
        }
        return null;
    }

    List<InventoryItem> ItemsIn(byte row) => _items.TryGetValue(row, out var l) ? l : _items[row] = [];

    /// <summary>
    /// Puts the held gem into socket <paramref name="socket"/> of item <paramref name="itemId"/> in <paramref name="row"/>.
    /// A gem already in the socket goes to the cursor. Returns the item as it is now and the gem now held (or null), or
    /// null with the reason.
    /// </summary>
    public (InventoryItem Item, InventoryItem HeldBefore, InventoryItem? HeldNow)? Socket(byte row, uint itemId, int socket,
        Func<Item, Shape?> shapeOf, Func<uint> newId, out string why) =>
        Socket(row, itemId, socket, shapeOf, newId, out why, null);

    public (InventoryItem Item, InventoryItem HeldBefore, InventoryItem? HeldNow)? Socket(byte row, uint itemId, int socket,
        Func<Item, Shape?> shapeOf, Func<uint> newId, out string why, Func<Item, Item, int, Item?>? transform)
    {
        var result = SocketCore(row, itemId, socket, shapeOf, newId, out why, transform: transform);
        if (result is not null) Persist();
        return result;
    }

    /// <summary>Checks whether <paramref name="incoming"/> can be socketed directly into <paramref name="itemId"/>'s
    /// <paramref name="socket"/> without mutating state (for <c>C→S 0x0089</c> buy/reward direct socketing).</summary>
    public (InventoryItem Item, InventoryItem? Displaced)? PreviewSocketItem(byte row, uint itemId, int socket, Item incoming,
        Func<Item, Shape?> shapeOf, out string why) =>
        SocketCore(row, itemId, socket, shapeOf, () => 0, out why, incoming, preview: true) is { } r ? (r.Item, r.HeldNow) : null;

    /// <summary>Sockets a newly acquired item (quest reward or vendor gem) directly into <paramref name="itemId"/>'s
    /// <paramref name="socket"/>; any gem already in that socket moves onto the empty cursor.</summary>
    public (InventoryItem Item, InventoryItem? Displaced)? SocketItem(byte row, uint itemId, int socket, Item incoming,
        Func<Item, Shape?> shapeOf, Func<uint> newId, out string why)
    {
        var result = SocketCore(row, itemId, socket, shapeOf, newId, out why, incoming);
        if (result is not null) Persist();
        return result is { } r ? (r.Item, r.HeldNow) : null;
    }

    /// <summary>
    /// <see cref="Socket"/> for an item kept outside the character (in a stash tab): <paramref name="host"/> is that
    /// item and <paramref name="store"/> saves its changed copy before the cursor changes (throw to refuse). Run it in
    /// <c>Saves.Atomically</c> with the store's own save. <paramref name="store"/> is invoked outside <c>_lock</c>.
    /// </summary>
    public (InventoryItem Item, InventoryItem HeldBefore, InventoryItem? HeldNow)? SocketInto(InventoryItem host, int socket,
        Func<Item, Shape?> shapeOf, Func<uint> newId, Action<InventoryItem> store, out string why) =>
        SocketInto(host, socket, shapeOf, newId, store, out why, null);

    public (InventoryItem Item, InventoryItem HeldBefore, InventoryItem? HeldNow)? SocketInto(InventoryItem host, int socket,
        Func<Item, Shape?> shapeOf, Func<uint> newId, Action<InventoryItem> store, out string why,
        Func<Item, Item, int, Item?>? transform)
    {
        InventoryItem held, changed;
        Item? old;
        bool splitStack;
        lock (_lock)
        {
            if (!PrepareSocketLocked(host, socket, shapeOf, null, out held, out old, out changed, out splitStack, out why))
                return null;
        }
        if (transform?.Invoke(host.Item, held.Item, socket) is { } transformed)
            changed = host with { Item = transformed };
        store(changed);
        uint? displacedId = !splitStack && old is not null ? newId() : null;
        (InventoryItem, InventoryItem, InventoryItem?)? result;
        lock (_lock)
        {
            var cursor = ItemsIn(Cursor);
            if (cursor.Count != 1 || cursor[0].Id != held.Id || !ReferenceEquals(cursor[0].Item, held.Item))
            {
                why = "cursor changed";
                return null;
            }
            var now = CommitSocketCursorLocked(cursor, held, old, splitStack, incoming: null, displacedId);
            Interlocked.Increment(ref _mutations);
            result = (changed, held, now);
        }
        Persist();
        return result;
    }

    (InventoryItem Item, InventoryItem HeldBefore, InventoryItem? HeldNow)? SocketCore(byte row, uint itemId, int socket,
        Func<Item, Shape?> shapeOf, Func<uint> newId, out string why, Item? incoming = null, bool preview = false,
        Func<Item, Item, int, Item?>? transform = null)
    {
        lock (_lock)
        {
            why = "";
            if (row == MercenaryTemporary) { why = "temporary mercenary gear is locked"; return null; }
            var items = ItemsIn(row);
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) { why = "no such item"; return null; }
            if (_offered.ContainsKey(itemId)) { why = "offered for sale"; return null; }
            var host = items[at];
            if (!PrepareSocketLocked(host, socket, shapeOf, incoming, out var held, out var old, out var changed, out bool splitStack, out why))
                return null;
            if (preview) return (host, held, old is null ? null : new InventoryItem(0, 0, 0, old));
            if (transform?.Invoke(host.Item, held.Item, socket) is { } transformed)
                changed = host with { Item = transformed };
            uint? displacedId = !splitStack && old is not null ? newId() : null;
            items[at] = changed;
            _gemSourceLifetimes.RetireSocket(changed.Id, socket);
            var now = CommitSocketCursorLocked(ItemsIn(Cursor), held, old, splitStack, incoming, displacedId);
            Interlocked.Increment(ref _mutations);
            return (changed, held, now);
        }
    }

    bool PrepareSocketLocked(InventoryItem item, int socket, Func<Item, Shape?> shapeOf, Item? incoming,
        out InventoryItem held, out Item? old, out InventoryItem changed, out bool splitStack, out string why)
    {
        why = "";
        held = default!;
        old = null;
        changed = default!;
        splitStack = false;
        var cursor = ItemsIn(Cursor);
        if (incoming is null && cursor.Count == 0) { why = "nothing held"; return false; }
        if (incoming is not null && cursor.Count != 0) { why = "something is held"; return false; }
        held = incoming is null ? cursor[0] : new InventoryItem(0, 0, 0, incoming);
        var heldShape = shapeOf(held.Item);
        var heldClass = heldShape?.Class;
        if (held.Item.Stolen || item.Item.Stolen) { why = "contraband cannot be modified"; return false; }
        if (item.Item.MercenaryLocked) { why = "locked mercenary gear cannot be modified"; return false; }
        if (socket < 0 || socket >= item.Item.Sockets.Count) { why = "no such socket"; return false; }
        var sockets = item.Item.Sockets.ToList();
        var colour = sockets[socket].Colour;
        if (colour == SocketColour.Abyss)
        {
            if (heldClass != "AbyssJewel") { why = "an Abyss socket requires an Abyss jewel"; return false; }
        }
        else if (colour == SocketColour.Delve)
        {
            if (heldShape?.IsFossil != true) { why = "a Delve socket requires a Fossil"; return false; }
            if (item.Item.StackSize > 1) { why = "split the resonator stack before socketing a Fossil"; return false; }
            if (sockets.All(s => s.Gem is not null)) { why = "a filled Resonator cannot be changed"; return false; }
            for (int i = 0; i < sockets.Count; i++)
                if (i != socket && sockets[i].Gem?.TypeHash == held.Item.TypeHash)
                { why = "cannot socket identical Fossils into the same Resonator"; return false; }
            if (held.Item.StackSize > 1 && sockets[socket].Gem is not null)
            { why = "cannot swap a stack of Fossils into an occupied socket"; return false; }
        }
        else if (heldClass is not ("Active Skill Gem" or "Support Skill Gem"))
        {
            why = "the held item is not a gem";
            return false;
        }
        if ((heldClass is "Active Skill Gem" or "Support Skill Gem") && !held.Item.Corrupted
            && shapeOf(item.Item)?.RequiresCorruptedGems == true)
        {
            why = "this item can only socket corrupted gems";
            return false;
        }
        // ClientStrings SocketErrorAlreadyContainsGemWithBuiltInSupport: one gem with an imbued support per item. Swapping
        // the gem in that very socket is allowed.
        if (held.Item.SupportGemIndex > 0)
            for (int i = 0; i < sockets.Count; i++)
                if (i != socket && sockets[i].Gem is { SupportGemIndex: > 0 })
                {
                    why = "only a single Skill Gem with an Imbued Support effect can be socketed into an item at one time";
                    return false;
                }
        old = sockets[socket].Gem;
        splitStack = incoming is null && colour == SocketColour.Delve && held.Item.StackSize > 1;
        sockets[socket] = sockets[socket] with { Gem = splitStack ? held.Item with { StackSize = 1 } : held.Item };
        changed = item with { Item = item.Item with { Sockets = sockets } };
        return true;
    }

    InventoryItem? CommitSocketCursorLocked(List<InventoryItem> cursor, InventoryItem held, Item? old, bool splitStack,
        Item? incoming, uint? displacedId)
    {
        if (splitStack)
        {
            var remaining = held with { Item = held.Item with { StackSize = (ushort)(held.Item.StackSize - 1) } };
            cursor[0] = remaining;
            return remaining;
        }
        if (incoming is null) cursor.RemoveAt(0);
        _heldFrom = null;
        var now = old is null ? null : new InventoryItem(displacedId!.Value, 0, 0, old);
        if (now is not null) cursor.Add(now);
        return now;
    }

    /// <summary>Takes the gem out of socket <paramref name="socket"/> onto the (empty) cursor. Returns the item as it is
    /// now and the gem held, or null with the reason.</summary>
    public (InventoryItem Item, InventoryItem Held)? Unsocket(byte row, uint itemId, int socket, Func<uint> newId, out string why)
    {
        var result = UnsocketCore(row, itemId, socket, newId, out why);
        if (result is not null) Persist();
        return result;
    }

    /// <summary><see cref="Unsocket"/> for an item kept outside the character (in a stash tab), as
    /// <see cref="SocketInto"/>. <paramref name="store"/> is invoked outside <c>_lock</c>.</summary>
    public (InventoryItem Item, InventoryItem Held)? UnsocketFrom(InventoryItem host, int socket, Func<uint> newId,
        Action<InventoryItem> store, out string why)
    {
        Item gem;
        InventoryItem changed;
        lock (_lock)
        {
            if (!PrepareUnsocketLocked(host, socket, out gem, out changed, out why))
                return null;
        }
        store(changed);
        uint heldId = newId();
        (InventoryItem, InventoryItem) result;
        lock (_lock)
        {
            var cursor = ItemsIn(Cursor);
            if (cursor.Count > 0)
            {
                why = "cursor changed";
                return null;
            }
            _heldFrom = null;
            var held = new InventoryItem(heldId, 0, 0, gem);
            cursor.Add(held);
            Interlocked.Increment(ref _mutations);
            result = (changed, held);
        }
        Persist();
        return result;
    }

    (InventoryItem Item, InventoryItem Held)? UnsocketCore(byte row, uint itemId, int socket, Func<uint> newId, out string why)
    {
        lock (_lock)
        {
            why = "";
            if (row == MercenaryTemporary) { why = "temporary mercenary gear is locked"; return null; }
            var items = ItemsIn(row);
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) { why = "no such item"; return null; }
            if (_offered.ContainsKey(itemId)) { why = "offered for sale"; return null; }
            if (!PrepareUnsocketLocked(items[at], socket, out var gem, out var changed, out why))
                return null;
            uint heldId = newId();
            items[at] = changed;
            _gemSourceLifetimes.RetireSocket(changed.Id, socket);
            _heldFrom = null;
            var held = new InventoryItem(heldId, 0, 0, gem);
            ItemsIn(Cursor).Add(held);
            Interlocked.Increment(ref _mutations);
            return (changed, held);
        }
    }

    bool PrepareUnsocketLocked(InventoryItem item, int socket, out Item gem, out InventoryItem changed, out string why)
    {
        why = "";
        gem = default!;
        changed = default!;
        if (ItemsIn(Cursor).Count > 0) { why = "something is held"; return false; }
        if (item.Item.MercenaryLocked) { why = "locked mercenary gear cannot be modified"; return false; }
        if (item.Item.Stolen) { why = "contraband cannot be modified"; return false; }
        if (socket < 0 || socket >= item.Item.Sockets.Count || item.Item.Sockets[socket].Gem is not { } found)
        { why = "no gem in that socket"; return false; }
        gem = found;
        var sockets = item.Item.Sockets.ToList();
        if (sockets[socket].Colour == SocketColour.Delve && sockets.All(s => s.Gem is not null)) { why = "a filled Resonator cannot be changed"; return false; }
        sockets[socket] = sockets[socket] with { Gem = null };
        changed = item with { Item = item.Item with { Sockets = sockets } };
        return true;
    }

    /// <summary>The gems socketed in the items of <see cref="SocketedGemRows"/>, in row and socket order.</summary>
    public IReadOnlyList<Item> SocketedGems() => [.. SocketedGemsByItem().Select(g => g.Gem)];

    /// <summary><see cref="SocketedGems"/> with the id of the item each gem is in.</summary>
    public IReadOnlyList<(uint ItemId, Item Gem)> SocketedGemsByItem() => [.. SocketedGemPlaces().Select(g => (g.ItemId, g.Gem))];

    // Immutable item records from ONE inventory read, including attribute gear and all active socket hosts.
    public IReadOnlyList<(byte Row, InventoryItem Item)> EquipmentSnapshot()
    {
        // Asked for many times in one stat-sources lookup: cache the immutable array while no inventory mutation occurs.
        lock (_lock)
        {
            long version = Interlocked.Read(ref _mutations);
            if (_equipmentSnapshot is not null && _equipmentSnapshotMutation == version) return _equipmentSnapshot;
            int count = 0;
            foreach (byte row in ItemModStats.EquipmentRows)
                if (_items.TryGetValue(row, out var items)) count += items.Count;
            // A change in another row (flask charges, the backpack) keeps the array: readers remember their answers by it.
            // Compared in place, so such a change allocates nothing.
            if (_equipmentSnapshot is { } known && known.Length == count && SameEquipmentLocked(known))
            {
                _equipmentSnapshotMutation = version;
                return known;
            }
            var snapshot = new (byte Row, InventoryItem Item)[count];
            int at = 0;
            foreach (byte row in ItemModStats.EquipmentRows)
                if (_items.TryGetValue(row, out var items))
                    foreach (var item in items) snapshot[at++] = (row, item);
            _equipmentSnapshot = snapshot;
            _equipmentSnapshotMutation = version;
            return snapshot;
        }
    }

    bool SameEquipmentLocked((byte Row, InventoryItem Item)[] known)
    {
        int at = 0;
        foreach (byte row in ItemModStats.EquipmentRows)
            if (_items.TryGetValue(row, out var items))
                foreach (var item in items)
                {
                    if (known[at].Row != row || !ReferenceEquals(known[at].Item, item)) return false;
                    at++;
                }
        return true;
    }

    /// <summary>The rows a skill-bar bind finds its gem's host in: the equipment rows (which are the skill sources) and
    /// the second weapon set, where a weapon swap moves the gems of the set that is no longer in the hands (a bind for a
    /// gem of the other set must still find its host and keep the binding, which travels with the gem).</summary>
    static readonly byte[] SkillBarHostRows = [.. ItemModStats.EquipmentRows, Weapon2, Offhand2];

    /// <summary>Persists an id for the same physical gem selected by the bind request.</summary>
    public Guid? EnsureSkillBarGemId(uint hostId, int socket, Item selected)
    {
        Guid id;
        lock (_lock)
        {
            var hostRow = SkillBarHostRows.FirstOrDefault(row =>
                _items.TryGetValue(row, out var list) && list.Any(item => item.Id == hostId));
            if (hostRow == MainInventory) return null;
            var items = _items[hostRow];
            int index = items.FindIndex(item => item.Id == hostId);
            var host = items[index];
            if (socket < 0 || socket >= host.Item.Sockets.Count || host.Item.Sockets[socket].Gem is not { } gem
                || !ReferenceEquals(GemIdentity(selected), GemIdentity(gem))) return null;
            if (gem.SkillBarGemId is Guid saved) return saved;
            id = Guid.NewGuid();
            var sockets = host.Item.Sockets.ToArray();
            sockets[socket] = sockets[socket] with { Gem = PreserveGemIdentity(gem, gem with { SkillBarGemId = id }) };
            items[index] = host with { Item = host.Item with { Sockets = sockets } };
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return id;
    }

    public Item? SocketHost(uint id)
    {
        lock (_lock) return _items.Values.SelectMany(v => v).FirstOrDefault(i => i.Id == id)?.Item;
    }

    /// <summary><see cref="SocketedGems"/> with the row and id of the item each gem is in and its socket.</summary>
    public IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> SocketedGemPlaces()
    {
        lock (_lock)
        {
            long version = Interlocked.Read(ref _mutations);
            if (_socketedGemPlaces is not null && _socketedGemPlacesMutation == version) return _socketedGemPlaces;
            int count = 0;
            foreach (byte row in SocketedGemRows)
                if (_items.TryGetValue(row, out var list))
                    foreach (var entry in list)
                        foreach (var s in entry.Item.Sockets)
                            if (s.Colour is not (SocketColour.Abyss or SocketColour.Delve) && s.Gem is not null)
                                count++;
            if (count == 0)
            {
                _socketedGemPlaces = ReadOnlyCollection<(byte Row, uint ItemId, int Socket, Item Gem)>.Empty;
                _socketedGemPlacesMutation = version;
                return _socketedGemPlaces;
            }
            var result = new (byte Row, uint ItemId, int Socket, Item Gem)[count];
            int at = 0;
            foreach (byte row in SocketedGemRows)
                if (_items.TryGetValue(row, out var list))
                    foreach (var entry in list)
                    {
                        var sockets = entry.Item.Sockets;
                        for (int socket = 0; socket < sockets.Count; socket++)
                        {
                            var s = sockets[socket];
                            if (s.Colour is not (SocketColour.Abyss or SocketColour.Delve) && s.Gem is not null)
                                result[at++] = (row, entry.Id, socket, s.Gem);
                        }
                    }
            var snapshot = Array.AsReadOnly(result);
            _socketedGemPlaces = snapshot;
            _socketedGemPlacesMutation = version;
            return snapshot;
        }
    }

    /// <summary>Whether any gem socketed in <see cref="GemExperienceRows"/> matches <paramref name="predicate"/>, without allocating.</summary>
    public bool AnySocketedGem(Func<uint, Item, bool> predicate) =>
        AnySocketedGem(predicate, static (match, id, _, socket) => match(id, socket.Gem!));

    /// <summary>Checks each socket with the owning item during the same inventory read.</summary>
    public bool AnySocketedGem(Func<uint, Item, ItemSocket, bool> predicate) =>
        AnySocketedGem(predicate, static (match, id, item, socket) => match(id, item, socket));

    bool AnySocketedGem<T>(T predicate, Func<T, uint, Item, ItemSocket, bool> matches)
    {
        lock (_lock)
            foreach (var row in GemExperienceRows)
            {
                if (!_items.TryGetValue(row, out var items)) continue;
                for (int at = 0; at < items.Count; at++)
                {
                    if (items[at].Item.Sockets is not { Count: > 0 } held) continue;
                    for (int socket = 0; socket < held.Count; socket++)
                        if (held[socket] is { Colour: not SocketColour.Abyss, Gem: not null } entry
                            && matches(predicate, items[at].Id, items[at].Item, entry))
                            return true;
                }
            }
        return false;
    }

    /// <summary>
    /// Changes the gems socketed in the <see cref="GemExperienceRows"/> items in one step (a gem moved meanwhile is never
    /// changed with another's values), without saving it now (like <see cref="ChangeUnsaved"/>). <paramref name="change"/>
    /// gets the item's id and the gem and returns the changed gem, or null to keep it. Returns each changed item once, as
    /// it is now, with its row and each changed gem before and after.
    /// </summary>
    public IReadOnlyList<(byte Row, InventoryItem Item, IReadOnlyList<(Item Before, Item After)> Gems)> ChangeSocketedGems(
        Func<uint, Item, Item?> change) =>
        ChangeSocketedGems((id, _, socket) => change(id, socket.Gem!));

    /// <summary>Updates socketed gems using the owning item and original socket under the inventory lock.</summary>
    public IReadOnlyList<(byte Row, InventoryItem Item, IReadOnlyList<(Item Before, Item After)> Gems)> ChangeSocketedGems(
        Func<uint, Item, ItemSocket, Item?> change) => ChangeSocketedGems(change, null);

    /// <summary>Allows a gem change to update its host atomically. The returned gem pairs describe each change before
    /// the host is finalized, even if finalizing removes a gem.</summary>
    public IReadOnlyList<(byte Row, InventoryItem Item, IReadOnlyList<(Item Before, Item After)> Gems)> ChangeSocketedGems(
        Func<uint, Item, ItemSocket, Item?> change, Func<Item, Item, Item>? finishHost) =>
        ChangeGems(change, finishHost, null);

    /// <summary>Only a gain across a level threshold changes the gem layout.</summary>
    public IReadOnlyList<(byte Row, InventoryItem Item, IReadOnlyList<(Item Before, Item After)> Gems)> ChangeGemExperience(
        ItemCatalog catalog, Func<uint, Item, ItemSocket, int?> experience) =>
        ChangeGems((id, host, socket) => experience(id, host, socket) is int xp
            ? socket.Gem! with { GemExperience = xp } : null, null, catalog);

    IReadOnlyList<(byte Row, InventoryItem Item, IReadOnlyList<(Item Before, Item After)> Gems)> ChangeGems(
        Func<uint, Item, ItemSocket, Item?> change, Func<Item, Item, Item>? finishHost, ItemCatalog? experienceCatalog)
    {
        var changed = new List<(byte, InventoryItem, IReadOnlyList<(Item, Item)>)>();
        lock (_lock)
            for (int slot = 0; slot < GemExperienceRows.Length; slot++)
            {
                byte row = GemExperienceRows[slot];
                if (!_items.TryGetValue(row, out var items)) continue;
                for (int at = 0; at < items.Count; at++)
                {
                    var original = items[at];
                    var host = original.Item;
                    if (host.Sockets is not { Count: > 0 } held) continue;
                    var sockets = held.ToArray();
                    var gems = new List<(Item, Item)>();
                    bool layoutChanged = experienceCatalog is null;
                    for (int socket = 0; socket < sockets.Length; socket++)
                        if (sockets[socket] is { Colour: not (SocketColour.Abyss or SocketColour.Delve), Gem: { } gem } entry
                            && change(original.Id, original.Item, entry) is { } after)
                        {
                            if (experienceCatalog is not null && experienceCatalog.GemLevel(gem) != experienceCatalog.GemLevel(after))
                                layoutChanged = true;
                            after = PreserveGemIdentity(gem, after);
                            gems.Add((gem, after));
                            sockets[socket] = entry with { Gem = after };
                        }
                    if (gems.Count == 0) continue;
                    var updated = host with { Sockets = sockets };
                    if (finishHost is not null) updated = finishHost(host, updated);
                    if (layoutChanged) GemContentChanged();
                    _unsaved = true;
                    if (layoutChanged) _unsavedContent = true;
                    Interlocked.Increment(ref _mutations);
                    items[at] = original with { Item = updated };
                    // Plain gains replace the host record without changing any socket. Advance the
                    // snapshot only if it still describes this host, never masking a pending gear edit.
                    if (at == 0 && ReferenceEquals(_gemHosts[slot], original)) _gemHosts[slot] = items[at];
                    changed.Add((row, items[at], gems));
                }
            }
        return changed;
    }

    static readonly string[] OneHand = ["Claw", "Dagger", "Wand", "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace", "Sceptre", "Rune Dagger"];
    static readonly string[] TwoHand = ["Bow", "Staff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Warstaff", "FishingRod"];

    /// <summary>Whether an item class goes into an equipment row (Inventories.dat rows 1-11, 14, 15, 102) or the map device's
    /// slots (row 13: maps, fragments, MiscMapItems and vault keys). Other single-item
    /// rows (crafting benches …) take anything.</summary>
    public static bool Accepts(byte row, string itemClass) => Accepts(row, itemClass, null);

    public static bool IsTwoHandedClass(string? itemClass) => itemClass is not null && TwoHand.Contains(itemClass);

    static bool Accepts(byte row, string itemClass, Player? player, bool mercenary = false) => row switch
    {
        1 => itemClass == "Body Armour",
        2 or 14 => OneHand.Contains(itemClass) || TwoHand.Contains(itemClass),
        3 or 15 => OneHand.Contains(itemClass) || itemClass is "Shield" or "Quiver"
            || (!mercenary && IsTwoHandedClass(itemClass) && GameEvents.ResolveEquipmentHandRules(player).TwoHandedInOffHand),
        4 => itemClass == "Helmet",
        5 => itemClass == "Amulet",
        6 or 7 or 102 => itemClass == "Ring",
        8 => itemClass == "Gloves",
        9 => itemClass == "Boots",
        10 => itemClass == "Belt",
        MapDevice => global::MapDevice.AcceptsClass(itemClass),
        MavenInvitations => itemClass is global::MapDevice.MiscClass or "QuestItem",
        MemoryLineMaps => global::MapDevice.AcceptsMemoryLineClass(itemClass),
        Flask => itemClass is "LifeFlask" or "ManaFlask" or "HybridFlask" or "UtilityFlask" or "UtilityFlaskCritical" or "Tincture",
        AnimatedGuardianEquipment => false,
        _ => true,
    };

    /// <summary>Item-specific placement check for grid receptacles that restrict beyond ItemClass (Map1, MavenInvitations, MemoryLineMaps).</summary>
    public static bool AcceptsItem(byte row, uint typeHash, string itemClass, Player? player = null) => row switch
    {
        MapDevice => global::MapDevice.AcceptsItem(typeHash, itemClass, player),
        MavenInvitations => global::MapDevice.IsMavenInvitation(typeHash),
        MemoryLineMaps => global::MapDevice.AcceptsMemoryLineClass(itemClass),
        _ => Accepts(row, itemClass, player),
    };

    /// <summary>
    /// Why an item of this class can't go into a hand row next to what the other hand of the same weapon set holds, or
    /// null: a bow goes with an empty off hand or a quiver, another two-handed weapon only with an empty off hand; a quiver
    /// goes with an empty main hand or a bow, never with a one-handed weapon; a shield or a one-handed weapon in the off hand
    /// not with a two-handed weapon (a bow included); a wand only dual-wields with another wand, not a melee weapon. Call
    /// under the lock.
    /// </summary>
    string? HandConflict(byte row, Shape shape, Func<Item, Shape?> shapeOf, Player? player = null)
    {
        if (row is not (Weapon1 or Offhand1 or Weapon2 or Offhand2) || GameEvents.ResolveEquipmentHandRules(player).IgnoreHandConflict) return null;
        bool main = row is Weapon1 or Weapon2;
        byte other = main ? (byte)(row + 1) : (byte)(row - 1);
        var otherShape = _items.TryGetValue(other, out var l) && l.Count > 0 ? shapeOf(l[0].Item) : null;
        string itemClass = shape.Class;
        string? otherClass = otherShape?.Class;
        if (shape.UsesBothHands)
            return main && otherClass is null ? null : "this weapon uses both hand slots";
        if (!main && otherShape?.UsesBothHands == true) return "the main hand weapon uses both hand slots";
        if (main)
        {
            if (itemClass == "Bow") return otherClass is null or "Quiver" ? null : "a bow goes only with an empty off hand or a quiver";
            if (TwoHand.Contains(itemClass)) return otherClass is null ? null : "a two-handed weapon needs an empty off hand";
            if (otherClass == "Quiver") return "a quiver goes only with a bow (or an empty main hand)";
            if (otherClass is not null && OneHand.Contains(otherClass) && (itemClass == "Wand") != (otherClass == "Wand"))
                return "a wand cannot be dual-wielded with a melee weapon";
            return null;
        }
        if (itemClass == "Quiver") return otherClass is null or "Bow" ? null : "a quiver goes only with a bow or an empty main hand";
        if (otherClass is not null && TwoHand.Contains(otherClass)) return $"the main hand holds a two-handed weapon ({otherClass})";
        if (otherClass is not null && OneHand.Contains(itemClass) && OneHand.Contains(otherClass) && (itemClass == "Wand") != (otherClass == "Wand"))
            return "a wand cannot be dual-wielded with a melee weapon";
        return null;
    }

    string? MercenaryHandConflict(byte row, byte equipmentRow, Shape shape, Func<Item, Shape?> shapeOf)
    {
        if (equipmentRow is not (Weapon1 or Offhand1)) return null;
        bool main = equipmentRow == Weapon1;
        var otherSpec = MercenarySlotForEquipmentRow(main ? Offhand1 : Weapon1)!.Value;
        var otherShape = _items.TryGetValue(row, out var list)
            && list.FirstOrDefault(i => i.X >= otherSpec.CellX && i.X < otherSpec.CellX + otherSpec.Width) is { } other
            ? shapeOf(other.Item) : null;
        string itemClass = shape.Class;
        string? otherClass = otherShape?.Class;
        if (shape.UsesBothHands)
            return main && otherClass is null ? null : "this weapon uses both hand slots";
        if (!main && otherShape?.UsesBothHands == true) return "the main hand weapon uses both hand slots";
        if (main)
        {
            if (itemClass == "Bow") return otherClass is null or "Quiver" ? null : "a bow goes only with an empty off hand or a quiver";
            if (TwoHand.Contains(itemClass)) return otherClass is null ? null : "a two-handed weapon needs an empty off hand";
            if (otherClass == "Quiver") return "a quiver goes only with a bow (or an empty main hand)";
            if (otherClass is not null && OneHand.Contains(otherClass) && (itemClass == "Wand") != (otherClass == "Wand"))
                return "a wand cannot be dual-wielded with a melee weapon";
            return null;
        }
        if (itemClass == "Quiver") return otherClass is null or "Bow" ? null : "a quiver goes only with a bow or an empty main hand";
        if (otherClass is not null && TwoHand.Contains(otherClass)) return $"the main hand holds a two-handed weapon ({otherClass})";
        if (otherClass is not null && OneHand.Contains(itemClass) && OneHand.Contains(otherClass) && (itemClass == "Wand") != (otherClass == "Wand"))
            return "a wand cannot be dual-wielded with a melee weapon";
        return null;
    }

    /// <summary>Exchange unchanged single-cell inputs for one item at the first input's cell in a single save.</summary>
    public InventoryItem? CombineCells(byte row, InventoryItem[] inputs, Item result, Func<Item, Shape?> shapeOf) =>
        CombineCells(row, inputs, result, shapeOf, allowMultiCellInputs: false);

    /// <summary>The result occupies one cell at the first input’s origin, even for larger inputs.</summary>
    public InventoryItem? CombineCells(byte row, InventoryItem[] inputs, Item result, Func<Item, Shape?> shapeOf,
        bool allowMultiCellInputs)
    {
        if (!CanCombineCells(inputs, result, shapeOf, allowMultiCellInputs)) return null;
        InventoryItem? added;
        lock (_lock)
        {
            if (row is not (MainInventory or ExpandedInventory) || !_items.TryGetValue(row, out var items)
                || inputs.Any(i => _offered.ContainsKey(i.Id))) return null;
            added = CombineCells(items, inputs, result, ref _nextItemId);
            if (added is not null) Interlocked.Increment(ref _mutations);
        }
        if (added is not null) Persist();
        return added;
    }

    // Resolve shapes outside the container lock. Items are immutable and their references are rechecked inside.
    internal static bool CanCombineCells(InventoryItem[] inputs, Item result, Func<Item, Shape?> shapeOf,
        bool allowMultiCellInputs) =>
        inputs.Length >= 2 && inputs.DistinctBy(i => i.Id).Count() == inputs.Length
        && inputs.DistinctBy(i => (i.X, i.Y)).Count() == inputs.Length
        && result.StackSize == 1 && shapeOf(result) is { Width: 1, Height: 1 }
        && inputs.All(i => i.Item is { StackSize: 1, MercenaryLocked: false, Stolen: false, Reservation: null,
                SkinTransferSource: null, OriginalItem: null, MercenaryContract: null }
            && !HasSocketedGem(i.Item) && shapeOf(i.Item) is { Width: > 0, Height: > 0 } size
            && (allowMultiCellInputs || size is { Width: 1, Height: 1 }));

    internal static InventoryItem? CombineCells(List<InventoryItem> items, InventoryItem[] inputs, Item result, ref uint nextId)
    {
        foreach (var input in inputs)
            if (!items.Any(i => ReferenceEquals(i, input))) return null;

        var added = new InventoryItem(nextId++, inputs[0].X, inputs[0].Y, result);
        foreach (var input in inputs) items.Remove(input);
        items.Add(added);
        return added;
    }

    /// <summary>Removes every item from <paramref name="row"/> in one save, returning the removed item ids.</summary>
    public IReadOnlyList<uint> ClearRow(byte row)
    {
        uint[] removed;
        lock (_lock)
        {
            if (!_items.TryGetValue(row, out var list) || list.Count == 0
                || list.Any(i => _offered.ContainsKey(i.Id))) return [];
            removed = [.. list.Select(i => i.Id)];
            list.Clear();
            if (row == Cursor) _heldFrom = null;
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return removed;
    }

    /// <summary>Replaces every item in <paramref name="row"/> with fresh item ids in one save, returning the removed ids
    /// and the newly placed items.</summary>
    public (IReadOnlyList<uint> RemovedIds, IReadOnlyList<InventoryItem> Added) ReplaceRow(byte row,
        IEnumerable<(byte X, byte Y, Item Item)> items)
    {
        var replacement = items is IReadOnlyList<(byte X, byte Y, Item Item)> list0 ? list0 : [.. items];
        uint[] removed;
        List<InventoryItem> added = new(replacement.Count);
        lock (_lock)
        {
            var list = ItemsIn(row);
            if (list.Any(i => _offered.ContainsKey(i.Id))) return ([], []);
            removed = [.. list.Select(i => i.Id)];
            list.Clear();
            for (int i = 0; i < replacement.Count; i++)
            {
                var (x, y, item) = replacement[i];
                var placed = new InventoryItem(_nextItemId++, x, y, item);
                list.Add(placed);
                added.Add(placed);
            }
            if (row == Cursor) _heldFrom = null;
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return (removed, added);
    }

    /// <summary>Atomically quick-moves an item from the player's main/expanded bag into a permanent mercenary row,
    /// swapping any single unlocked occupying item back into the bag if it fits, or discarding a locked rolled item in-place.</summary>
    public (byte FromRow, InventoryItem Placed, InventoryItem? SwappedOut, byte SwappedToRow, uint? DestroyedId)? QuickMoveToMercenary(
        byte targetRow, uint itemId, bool fromExpanded, bool expandedAllowed, Func<Item, Shape?> shapeOf,
        Func<byte, Item, bool>? canEquip = null)
    {
        (byte, InventoryItem, InventoryItem?, byte, uint?)? result;
        lock (_lock)
        {
            if (!IsPermanentMercenaryRow(targetRow) || _offered.ContainsKey(itemId)) return null;
            byte preferred = fromExpanded ? ExpandedInventory : MainInventory;
            byte alternate = fromExpanded ? MainInventory : ExpandedInventory;
            byte from;
            InventoryItem item;
            if (ItemsIn(preferred).FirstOrDefault(i => i.Id == itemId) is { } inPreferred) { from = preferred; item = inPreferred; }
            else if (ItemsIn(alternate).FirstOrDefault(i => i.Id == itemId) is { } inAlternate) { from = alternate; item = inAlternate; }
            else return null;
            if (item.Item.Stolen || shapeOf(item.Item) is not { } shape) return null;
            var targetList = ItemsIn(targetRow);
            MercenarySlotSpec? chosen = null;
            bool chosenEmpty = false;
            foreach (var spec in MercenarySlots)
            {
                if (!Accepts(spec.EquipmentRow, shape.Class, null, mercenary: true)) continue;
                if (shape.Width > spec.Width || shape.Height > spec.Height) continue;
                if (MercenaryHandConflict(targetRow, spec.EquipmentRow, shape, shapeOf) is not null) continue;
                if (canEquip is not null && !canEquip(spec.EquipmentRow, item.Item)) continue;
                bool empty = !targetList.Any(i => i.X >= spec.CellX && i.X < spec.CellX + spec.Width);
                if (empty) { chosen = spec; chosenEmpty = true; break; }
                chosen ??= spec;
            }
            if (chosen is not { } slot) return null;
            var fromList = ItemsIn(from);
            var placedItem = item.Item.MercenaryLocked ? item.Item with { MercenaryLocked = false } : item.Item;
            if (chosenEmpty)
            {
                fromList.Remove(item);
                var placed = item with { X = slot.CellX, Y = 0, Item = placedItem };
                targetList.Add(placed);
                result = (from, placed, null, 0, null);
            }
            else
            {
                var occupants = targetList.Where(i => i.X >= slot.CellX && i.X < slot.CellX + slot.Width).ToList();
                if (occupants.Count != 1) return null;
                var existing = occupants[0];
                if (_offered.ContainsKey(existing.Id)) return null;
                if (existing.Item.MercenaryLocked)
                {
                    // Replacing locked rolled gear consumes/discards the locked item instead of returning it to the bag.
                    fromList.Remove(item);
                    targetList.Remove(existing);
                    var placed = item with { X = slot.CellX, Y = 0, Item = placedItem };
                    targetList.Add(placed);
                    result = (from, placed, null, 0, existing.Id);
                }
                else
                {
                    if (shapeOf(existing.Item) is not { } existingShape) return null;
                    byte[] candidateBags = from == MainInventory
                        ? (expandedAllowed ? [MainInventory, ExpandedInventory] : [MainInventory])
                        : (expandedAllowed ? [ExpandedInventory, MainInventory] : [MainInventory]);
                    byte destBag = 0;
                    (byte X, byte Y)? destCell = null;
                    foreach (byte bag in candidateBags)
                    {
                        var probe = bag == from ? fromList.Where(i => i.Id != item.Id).ToList() : ItemsIn(bag);
                        if (bag == from)
                        {
                            var bagSlot = InstanceInventories.PlayerDefaults[bag];
                            if (item.X + existingShape.Width <= bagSlot.Width && item.Y + existingShape.Height <= bagSlot.Height
                                && !probe.Any(i => shapeOf(i.Item) is { } s && i.X < item.X + existingShape.Width && item.X < i.X + s.Width
                                    && i.Y < item.Y + existingShape.Height && item.Y < i.Y + s.Height))
                            {
                                destBag = bag;
                                destCell = (item.X, item.Y);
                                break;
                            }
                        }
                        if (FreeCellIn(bag, probe, existingShape.Width, existingShape.Height, shapeOf) is { } free)
                        {
                            destBag = bag;
                            destCell = free;
                            break;
                        }
                    }
                    if (destCell is not { } at) return null;
                    fromList.Remove(item);
                    targetList.Remove(existing);
                    var placed = item with { X = slot.CellX, Y = 0, Item = placedItem };
                    var swapped = existing with { X = at.X, Y = at.Y };
                    targetList.Add(placed);
                    ItemsIn(destBag).Add(swapped);
                    result = (from, placed, swapped, destBag, null);
                }
            }
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return result;
    }

    /// <summary>Atomically quick-moves an unlocked item out of a permanent mercenary row into the player's main (or expanded) bag.</summary>
    public (byte ToRow, InventoryItem Placed)? QuickMoveFromMercenary(byte sourceRow, uint itemId, bool expandedAllowed,
        Func<Item, Shape?> shapeOf)
    {
        (byte, InventoryItem)? result;
        lock (_lock)
        {
            if (!IsPermanentMercenaryRow(sourceRow) || _offered.ContainsKey(itemId)) return null;
            var sourceList = ItemsIn(sourceRow);
            if (sourceList.FirstOrDefault(i => i.Id == itemId) is not { } item || item.Item.MercenaryLocked
                || shapeOf(item.Item) is not { } shape) return null;
            byte destBag = MainInventory;
            var cell = FreeCellCore(MainInventory, shape.Width, shape.Height, shapeOf);
            if (cell is null && expandedAllowed)
            {
                destBag = ExpandedInventory;
                cell = FreeCellCore(ExpandedInventory, shape.Width, shape.Height, shapeOf);
            }
            if (cell is not { } at) return null;
            sourceList.Remove(item);
            var placed = item with { X = at.X, Y = at.Y };
            ItemsIn(destBag).Add(placed);
            Interlocked.Increment(ref _mutations);
            result = (destBag, placed);
        }
        Persist();
        return result;
    }

    /// <summary>
    /// Finds the first empty compatible slot among <paramref name="candidateRows"/> for an item of <paramref name="shape"/>:
    /// a single-item row must be empty, accept its class (<see cref="Accepts"/>) and have no <see cref="HandConflict"/>; a
    /// grid row (such as <see cref="Flask"/>) must accept its class and have a free cell (<see cref="FreeCell"/>). Returns
    /// null when no candidate row can take it without displacing anything.
    /// </summary>
    public (byte Row, (byte X, byte Y) Cell)? FindEmptySlot(IEnumerable<byte> candidateRows, Shape shape, Func<Item, Shape?> shapeOf)
    {
        lock (_lock)
        {
            foreach (byte row in candidateRows)
            {
                if (row == Cursor || row >= InstanceInventories.PlayerDefaults.Length) continue;
                if (!Accepts(row, shape.Class)) continue;
                if (InstanceInventories.PlayerDefaults[row].SingleItem)
                {
                    if (ItemsIn(row).Count != 0) continue;
                    if (HandConflict(row, shape, shapeOf) is not null) continue;
                    return (row, (0, 0));
                }
                if (FreeCellCore(row, shape.Width, shape.Height, shapeOf) is { } cell)
                    return (row, cell);
            }
            return null;
        }
    }

    static readonly byte[] AutoEquipRows = [BodyArmour, Weapon1, Offhand1, Helmet, 5, 6, 7, Gloves, 9, 10];

    /// <summary>First empty compatible active equipment or flask slot for an identified picked-up item, or null.</summary>
    public (byte Row, byte X, byte Y)? FindAutoEquipSlot(Item item, Func<Item, Shape?> shapeOf)
    {
        if (!item.Identified || shapeOf(item) is not { } shape) return null;
        lock (_lock)
        {
            foreach (byte row in AutoEquipRows)
                if (Accepts(row, shape.Class) && ItemsIn(row).Count == 0 && HandConflict(row, shape, shapeOf) is null)
                    return (row, 0, 0);
            if (Accepts(Flask, shape.Class) && FreeCell(Flask, shape.Width, shape.Height, shapeOf) is { } flaskCell)
                return (Flask, flaskCell.X, flaskCell.Y);
        }
        return null;
    }

    /// <summary>Inventories.dat column 7 by row: the slot the player's model shows an equipped item in (17 = none).</summary>
    static readonly Dictionary<byte, byte> VisibleSlots = new()
    {
        [1] = 2, [2] = 0, [3] = 1, [4] = 4, [5] = 11, [6] = 8, [7] = 9, [8] = 5, [9] = 6, [10] = 10,
    };

    /// <summary>The rows whose socketed gems are the character's socketed gems: the visible equipment rows and the third
    /// ring slot (row 102, Ring3), which <see cref="ItemModStats.EquipmentRows"/> counts as equipment (its gems are skill
    /// sources) although the model does not show the ring.</summary>
    static readonly byte[] SocketedGemRows = [.. VisibleSlots.Keys.Append(Ring3).Order()];

    /// <summary>The rows whose socketed gems gain experience: <see cref="SocketedGemRows"/> and the second weapon set.</summary>
    static readonly byte[] GemExperienceRows = [.. SocketedGemRows, Weapon2, Offhand2];

    public static bool ShowsOnModel(byte row) => VisibleSlots.ContainsKey(row);

    /// <summary>What the player's model wears: every visible equipment slot (Weapon1, Offhand1, armour …), with its item
    /// or empty, so an unequipped item disappears from the model.</summary>
    public IReadOnlyList<VisibleItem> Equipped(Func<Item, VisibleItem?> look)
    {
        lock (_lock)
            return [.. VisibleSlots.OrderBy(e => e.Value).Select(e =>
                _items.TryGetValue(e.Key, out var l) && l.Count > 0 && look(l[0].Item) is { } v
                    ? v with { Slot = e.Value, SkinVisual = l[0].Item.SkinTransferSource is { } source
                        && look(source) is { } donor ? donor.VisualIdentity : v.SkinVisual }
                    : VisibleItem.Empty(e.Value))];
    }

    /// <summary>Which weapon set is in the hands: 0 the first, 1 the second (the 0x21 / 0xde flag the panel's I / II tab
    /// shows). Saved with the inventory rows (C→S 0xdd, 13-items.md "Weapon swap").</summary>
    public byte WeaponSet { get; private set; }
    const string WeaponSetSaveKey = "inventory.weaponSet";

    public bool HasOfferedWeapon()
    {
        lock (_lock)
            return _offered.Count != 0 && (Reserved(Weapon1) || Reserved(Offhand1) || Reserved(Weapon2) || Reserved(Offhand2));

        bool Reserved(byte row) => _items.TryGetValue(row, out var list) && list.Any(i => _offered.ContainsKey(i.Id));
    }

    /// <summary>The weapon swap: the hands' rows (Weapon1, Offhand1) and the other set's (Weapon2, Offhand2, rows 14, 15)
    /// trade their items, keeping ids and cells, as the client shows the active set in the hands' rows. Saved.</summary>
    public void SwapWeaponSets() => SwapWeaponSetsCore(null);
    public void SwapWeaponSets(byte desiredSet)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(desiredSet, (byte)1);
        SwapWeaponSetsCore(desiredSet);
    }

    void SwapWeaponSetsCore(byte? requestedSet)
    {
        void Swap()
        {
            lock (_lock)
            {
                byte desiredSet = requestedSet ?? (byte)(WeaponSet ^ 1);
                if (desiredSet == WeaponSet || HasOfferedWeapon()) return;
                foreach (var (hand, other) in new[] { (Weapon1, Weapon2), (Offhand1, Offhand2) })
                {
                    var inHand = _items.TryGetValue(hand, out var a) ? a : [];
                    var away = _items.TryGetValue(other, out var b) ? b : [];
                    _items[hand] = away;
                    _items[other] = inHand;
                }
                WeaponSet = desiredSet;
                // Count the mutation before releasing _lock so no snapshot taken in between is cached under the old
                // version (otherwise it would serve the other weapon set's items until the next mutation).
                Interlocked.Increment(ref _mutations);
            }
            Persist(saveWeaponSet: true);
        }
        if (_owner is null) Swap();
        else Saves.Atomically(Swap);
    }

    /// <summary>A free cell for an item of this size in a grid inventory, row by row; null when it is full.</summary>
    public (byte X, byte Y)? FreeCell(byte row, byte width, byte height, Func<Item, Shape?> shapeOf)
    {
        lock (_lock) return FreeCellCore(row, width, height, shapeOf);
    }

    (byte X, byte Y)? FreeCellCore(byte row, byte width, byte height, Func<Item, Shape?> shapeOf) =>
        FreeCellIn(row, _items.TryGetValue(row, out var l) ? l : [], width, height, shapeOf);

    static (byte X, byte Y)? FreeCellIn(byte row, List<InventoryItem> items, byte width, byte height, Func<Item, Shape?> shapeOf)
    {
        var slot = SlotFor(row);
        for (int x = 0; x + width <= slot.Width; x++)
            for (int y = 0; y + height <= slot.Height; y++)
                if (!items.Any(i => shapeOf(i.Item) is { } s && i.X < x + width && x < i.X + s.Width && i.Y < y + height && y < i.Y + s.Height))
                    return ((byte)x, (byte)y);
        return null;
    }

    /// <summary>
    /// Splits <paramref name="amount"/> off the stack <paramref name="itemId"/> in <paramref name="row"/> onto the empty
    /// cursor, as a new item, in one save. Returns the stack as it is now (same id) and the held part, or null with the
    /// reason (something held, no such stack, an amount of 0 or the whole stack).
    /// </summary>
    public (InventoryItem Stack, InventoryItem Held)? Split(byte row, uint itemId, int amount, out string why)
    {
        var result = SplitCore(row, itemId, amount, out why);
        if (result is not null) Persist();
        return result;
    }

    /// <summary>The item <paramref name="itemId"/> in <paramref name="row"/> when a split of <paramref name="amount"/>
    /// asks for all of it (positive amount at least its stack size on a stackable item), otherwise null.</summary>
    public InventoryItem? WholeStack(byte row, uint itemId, int amount) =>
        amount > 0 && Items(row).FirstOrDefault(i => i.Id == itemId) is { } stack
        && stack.Item.Components.Contains("Stack") && amount >= stack.Item.StackSize ? stack : null;

    (InventoryItem Stack, InventoryItem Held)? SplitCore(byte row, uint itemId, int amount, out string why)
    {
        lock (_lock)
        {
            why = "";
            if (row == Cursor) { why = "the cursor"; return null; }
            if (row == MercenaryTemporary) { why = "temporary mercenary gear is locked"; return null; }
            var cursor = ItemsIn(Cursor);
            if (cursor.Count > 0) { why = "something is held"; return null; }
            var items = ItemsIn(row);
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) { why = "no such item"; return null; }
            if (_offered.ContainsKey(itemId)) { why = "offered for sale"; return null; }
            var stack = items[at];
            if (stack.Item.Reservation is not null) { why = "item is reserved"; return null; }
            if (stack.Item.MercenaryLocked) { why = "locked mercenary gear cannot be split"; return null; }
            if (amount < 1 || amount >= stack.Item.StackSize) { why = $"cannot split {amount} off a stack of {stack.Item.StackSize}"; return null; }
            items[at] = stack with { Item = stack.Item with { StackSize = (ushort)(stack.Item.StackSize - amount) } };
            _heldFrom = (row, stack.X, stack.Y);
            var held = new InventoryItem(_nextItemId++, 0, 0, stack.Item with { StackSize = (ushort)amount });
            cursor.Add(held);
            Interlocked.Increment(ref _mutations);
            return (items[at], held);
        }
    }

    /// <summary>Replaces an item with a changed copy (same id and cell) in one save; null when it is not there.</summary>
    public InventoryItem? Change(byte row, uint itemId, Func<Item, Item> change)
    {
        var result = ChangeUnsaved(row, itemId, change);
        if (result is not null) Persist();
        return result;
    }

    /// <summary><see cref="Change(byte, uint, Func{Item, Item})"/>; when <paramref name="freshId"/> is true the changed
    /// item gets a fresh item id in the same cell, so a client that waits for a new id there sees the change.</summary>
    public InventoryItem? Change(byte row, uint itemId, Func<Item, Item> change, bool freshId)
    {
        if (!freshId) return Change(row, itemId, change);
        InventoryItem result;
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;
            var items = ItemsIn(row);
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            var updated = change(items[at].Item);
            result = items[at] = items[at] with { Id = _nextItemId++, Item = updated };
            Interlocked.Increment(ref _mutations);
            if (GemExperienceRows.Contains(row)) GemContentChanged();
        }
        Persist();
        return result;
    }

    /// <summary>
    /// <see cref="Change"/> without saving it now: for flask charges, gained by the hundred per second and spent several
    /// times a second, and the Legion crystal's charge. It is saved with the next save of these inventories, or by
    /// <see cref="SaveUnsaved()"/> at the next save checkpoint (<c>Program.SaveCheckpointInterval</c>); a session flush
    /// alone does not save it. Never for an item's existence or place; a caller that changes more than a charge (an
    /// enchantment that decays with use) calls <see cref="SaveUnsaved()"/> right after. A change that returns the same
    /// item (a refused spend) changes nothing.
    /// </summary>
    public InventoryItem? ChangeUnsaved(byte row, uint itemId, Func<Item, Item> change)
    {
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;
            var items = ItemsIn(row);
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            var before = items[at].Item;
            var after = change(before);
            if (ReferenceEquals(after, before)) return items[at];
            _unsaved = true;
            Interlocked.Increment(ref _mutations);
            if (GemExperienceRows.Contains(row)) GemContentChanged();
            if ((after with { Charges = before.Charges }) != before) _unsavedContent = true;
            return items[at] = items[at] with { Item = after };
        }
    }

    /// <summary>Saves what <see cref="ChangeUnsaved"/> changed, if anything.</summary>
    public void SaveUnsaved()
    {
        bool unsaved, content;
        lock (_lock) (unsaved, content) = (_unsaved, _unsavedContent);
        if (unsaved && !_stale) Persist(contentChanged: content);
    }

    /// <summary>Saves every loaded character's unsaved changes (the Gateway's timer, its shutdown). One that can't be
    /// saved doesn't stop the others.</summary>
    public static void SaveAllUnsaved()
    {
        foreach (var (character, items) in ByCharacter)
            try { items.SaveUnsaved(); }
            catch (Exception e) when (e is IOException or InvalidOperationException) { Console.WriteLine($"[saves] items of {character} not saved yet: {e.Message}"); }
    }

    /// <summary>Identifies every unidentified item with mods in a row (an NPC's Identify Items) in one save. Returns them
    /// as they are now (same ids and cells).</summary>
    public IReadOnlyList<InventoryItem> IdentifyAll(byte row)
    {
        var identified = new List<InventoryItem>();
        lock (_lock)
        {
            var items = ItemsIn(row);
            for (int i = 0; i < items.Count; i++)
                if (!items[i].Item.Identified && !items[i].Item.Stolen && !_offered.ContainsKey(items[i].Id) && items[i].Item.Components.Contains("Mods"))
                    identified.Add(items[i] = items[i] with { Item = items[i].Item with { Identified = true } });
            if (identified.Count > 0) Interlocked.Increment(ref _mutations);
        }
        if (identified.Count > 0) Persist();
        return identified;
    }

    /// <summary>Sets the size of a stack (same id), or removes it at 0, in one save. Returns it as it is now (null when
    /// removed or not there).</summary>
    public InventoryItem? SetStackSize(byte row, uint itemId, int size)
    {
        InventoryItem? result = null;
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;
            var items = ItemsIn(row);
            int at = items.FindIndex(i => i.Id == itemId);
            if (at < 0 || items[at].Item.Reservation is not null) return null;
            if (size <= 0) items.RemoveAt(at);
            else result = items[at] = items[at] with { Item = items[at].Item with { StackSize = (ushort)size } };
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return result;
    }

    /// <summary>What <see cref="AddStacked"/> did: stacks that grew (same ids), new items, and how many did not fit.
    /// <see cref="Gone"/>: stacks that filled up and went onto a stack of their full-stack item (5 Scroll Fragments onto
    /// the Scroll of Wisdom stack), so they are no longer there.</summary>
    public sealed record Stacking(IReadOnlyList<InventoryItem> Changed, IReadOnlyList<InventoryItem> Added, int Left)
    {
        public IReadOnlyList<uint> Gone { get; init; } = [];
        /// <summary>For the inventory's 0xbf: the gone stacks are removed, the grown ones removed and added again, the
        /// new items added.</summary>
        public IReadOnlyList<uint> RemovedIds => [.. Gone, .. Changed.Select(c => c.Id)];
        public IReadOnlyList<InventoryItem> AddedItems => [.. Changed, .. Added];
        public bool Any => Changed.Count + Added.Count + Gone.Count > 0;
    }

    /// <summary>
    /// Puts <paramref name="item"/> (a stack of <see cref="Item.StackSize"/>) into the grid <paramref name="row"/>: first
    /// onto the stacks of its type that have room (fullest first), then as new stacks of at most its max size in free
    /// cells, in one save. What does not fit is <see cref="Stacking.Left"/>.
    /// </summary>
    // Resolve stack-limit subscribers before taking the container lock: a subscriber may read another store.
    // FullLimit 0 is the unmodded fast path: FoldFull resolves the catalogue limit only when a full stack completes.
    public static (int Limit, int FullLimit) ResolveStackLimits(Item item, Func<Item, Shape?> shapeOf)
    {
        var shape = shapeOf(item) ?? new Shape(1, 1, "");
        int limit = EffectiveMaxStack(item, shape);
        int fullLimit = 0;
        if (GameEvents.ItemStackLimit.Any && shape.FullStack is { } make)
        {
            var full = make();
            if (shapeOf(full) is { } fullShape) fullLimit = EffectiveMaxStack(full, fullShape);
        }
        return (limit, fullLimit);
    }

    public Stacking AddStacked(byte row, Item item, Func<Item, Shape?> shapeOf) =>
        AddStacked(row, item, shapeOf, ResolveStackLimits(item, shapeOf));

    /// <summary>As <see cref="AddStacked(byte, Item, Func{Item, Shape?})"/> with stack limits already resolved before
    /// the lock (so a re-entrant call cannot resolve a different limit).</summary>
    public Stacking AddStacked(byte row, Item item, Func<Item, Shape?> shapeOf, (int Limit, int FullLimit) limits)
    {
        Stacking result;
        lock (_lock)
        {
            result = StackInto(row, ItemsIn(row), item, shapeOf, limits.Limit, limits.FullLimit, ref _nextItemId);
            if (result.Any) Interlocked.Increment(ref _mutations);
        }
        if (result.Any) Persist();
        return result;
    }

    /// <summary>Whether all of <paramref name="item"/> would fit into <paramref name="row"/> (<see cref="AddStacked"/>),
    /// changing nothing.</summary>
    public bool Fits(byte row, Item item, Func<Item, Shape?> shapeOf) => Fits(row, item, shapeOf, ResolveStackLimits(item, shapeOf));

    /// <summary>As <see cref="Fits(byte, Item, Func{Item, Shape?})"/> with stack limits already resolved outside locks.</summary>
    public bool Fits(byte row, Item item, Func<Item, Shape?> shapeOf, (int Limit, int FullLimit) limits)
    {
        lock (_lock)
        {
            uint id = _nextItemId;
            return StackInto(row, [.. ItemsIn(row)], item, shapeOf, limits.Limit, limits.FullLimit, ref id).Left == 0;
        }
    }

    /// <summary>Stacks across the requested grids before using their empty cells. A preview changes nothing.</summary>
    public IReadOnlyDictionary<byte, Stacking> StackAcross(IReadOnlyList<byte> rows, Item item,
        Func<Item, Shape?> shapeOf, bool preview = false) => StackAcross(rows, item, shapeOf, ResolveStackLimits(item, shapeOf), preview);

    /// <summary>As <see cref="StackAcross"/> with stack limits already resolved outside locks.</summary>
    public IReadOnlyDictionary<byte, Stacking> StackAcross(IReadOnlyList<byte> rows, Item item,
        Func<Item, Shape?> shapeOf, (int Limit, int FullLimit) limits, bool preview = false)
    {
        Dictionary<byte, Stacking> result;
        lock (_lock)
        {
            var grids = rows.Distinct().ToDictionary(row => row, row => ItemsIn(row).ToList());
            var before = grids.ToDictionary(p => p.Key, p => p.Value.ToDictionary(i => i.Id));
            uint next = _nextItemId;
            int left = item.StackSize;
            foreach (bool stacksOnly in new[] { true, false })
                foreach (var (row, grid) in grids)
                {
                    if (left == 0) break;
                    left = StackInto(row, grid, item with { StackSize = (ushort)left }, shapeOf, limits.Limit, limits.FullLimit,
                        ref next, stacksOnly).Left;
                }
            result = grids.ToDictionary(p => p.Key, p => new Stacking(
                p.Value.Where(i => before[p.Key].TryGetValue(i.Id, out var old) && old != i).ToArray(),
                p.Value.Where(i => !before[p.Key].ContainsKey(i.Id)).ToArray(), left)
            {
                Gone = [.. before[p.Key].Keys.Except(p.Value.Select(i => i.Id))],
            });
            if (!preview)
            {
                foreach (var (row, grid) in grids) _items[row] = grid;
                _nextItemId = next;
                if (result.Values.Any(s => s.Any)) Interlocked.Increment(ref _mutations);
            }
        }
        if (!preview && result.Values.Any(s => s.Any)) Persist();
        return result;
    }

    /// <summary>Whether an item currently holds any socketed gem, jewel, or Delve fossil (making it unstackable).</summary>
    internal static bool HasSocketedGem(Item item) => item.Sockets.Any(s => s.Gem is not null);

    static bool CanMergeStacks(Item target, Item incoming) =>
        target.HeaderFlags == incoming.HeaderFlags && CanMergeNotes(target.Note, incoming.Note);

    /// <summary>Whether two stacks' notes are compatible for merging: either side may be unmarked, or both carry the same note.</summary>
    internal static bool CanMergeNotes(string? targetNote, string? incomingNote) =>
        string.IsNullOrEmpty(targetNote) || string.IsNullOrEmpty(incomingNote)
        || string.Equals(targetNote, incomingNote, StringComparison.Ordinal);

    /// <summary>Preserves an existing note when merging an unmarked stack with a noted one.</summary>
    internal static string? MergeNotes(string? targetNote, string? incomingNote) =>
        !string.IsNullOrEmpty(targetNote) ? targetNote
        : !string.IsNullOrEmpty(incomingNote) ? incomingNote
        : null;

    Stacking StackInto(byte row, List<InventoryItem> items, Item item, Func<Item, Shape?> shapeOf, int limit, int fullLimit,
        ref uint nextId, bool stacksOnly = false)
    {
        if (row == AnimatedGuardianEquipment) return new([], [], item.StackSize);
        var shape = shapeOf(item) ?? new(1, 1, "");
        int convertAt = Math.Max((int)shape.MaxStack, 1);
        int max = HasSocketedGem(item) ? 1 : Math.Clamp(limit > 0 ? limit : convertAt, 1, ushort.MaxValue), left = item.StackSize;
        var changed = new List<InventoryItem>();
        var added = new List<InventoryItem>();
        var gone = new List<uint>();
        if (max > 1 && Stackable(item))
            foreach (var s in items.Where(i => !_offered.ContainsKey(i.Id) && i.Item.TypeHash == item.TypeHash && Stackable(i.Item)
                         && i.Item.Stolen == item.Stolen && i.Item.StackSize < max && CanMergeStacks(i.Item, item))
                         .OrderBy(i => string.Equals(i.Item.Note, item.Note, StringComparison.Ordinal) ? 0 : 1)
                         .ThenByDescending(i => i.Item.StackSize).ToList())
            {
                if (left == 0) break;
                int take = Math.Min(left, max - s.Item.StackSize);
                left -= take;
                var grown = s with
                {
                    Item = s.Item with
                    {
                        StackSize = (ushort)(s.Item.StackSize + take),
                        Note = MergeNotes(s.Item.Note, item.Note),
                    },
                };
                int at = items.IndexOf(s);
                // Full-stack conversion stays at the catalogue threshold; a lowered per-cell limit stops below it.
                if (grown.Item.StackSize == convertAt && shape.FullStack is { } complete)
                {
                    var full = Combine(item, complete);
                    if (FoldFull(items, full, fullLimit, shapeOf, changed, added))
                    {
                        items.RemoveAt(at);
                        gone.Add(s.Id);
                        continue;
                    }
                    grown = grown with { Item = full };
                }
                items[at] = grown;
                changed.Add(grown);
            }
        while (left > 0)
        {
            int take = Math.Min(left, max);
            // A whole group can go directly onto an existing stack even in a full grid, including during
            // StackAcross's first pass. Only allocate a cell and an id for an item that needs its own slot.
            var full = convertAt > 1 && take == convertAt && shape.FullStack is { } make ? Combine(item, make) : null;
            if (full is null || !FoldFull(items, full, fullLimit, shapeOf, changed, added))
            {
                if (stacksOnly || FreeCellIn(row, items, shape.Width, shape.Height, shapeOf) is not { } cell) break;
                var placed = new InventoryItem(nextId++, cell.X, cell.Y, full ?? item with { StackSize = (ushort)take });
                items.Add(placed);
                added.Add(placed);
            }
            left -= take;
        }
        return new(changed, added, left) { Gone = gone };
    }

    /// <summary>A stack that fills up while items go in (<see cref="StackInto"/>) becomes one of its full-stack item
    /// (<see cref="Completed"/>), and that one goes onto a stack of its type with room when there is one (fullest first):
    /// 5 Scroll Fragments onto the Scroll of Wisdom stack, 20 Alteration Shards onto the Orb of Alteration stack. True when
    /// it did (the filled stack is then gone: the caller drops it); the grown stack is recorded in
    /// <paramref name="changed"/>, or updated in <paramref name="added"/> when it is new this time.</summary>
    bool FoldFull(List<InventoryItem> items, Item full, int fullMax, Func<Item, Shape?> shapeOf,
        List<InventoryItem> changed, List<InventoryItem> added)
    {
        if (fullMax <= 0) fullMax = shapeOf(full)?.MaxStack ?? 1;
        fullMax = Math.Clamp(fullMax, 1, ushort.MaxValue);
        if (fullMax <= 1) return false;
        var onto = items.Where(i => !_offered.ContainsKey(i.Id) && i.Item.TypeHash == full.TypeHash && i.Item.StackSize < fullMax
                && i.Item.Stolen == full.Stolen
                && Stackable(i.Item)
                && string.IsNullOrEmpty(i.Item.Note))
            .OrderByDescending(i => i.Item.StackSize).FirstOrDefault();
        if (onto is null) return false;
        var grown = onto with { Item = onto.Item with { StackSize = (ushort)(onto.Item.StackSize + 1) } };
        items[items.IndexOf(onto)] = grown;
        if (added.FindIndex(i => i.Id == grown.Id) is var a and >= 0) added[a] = grown;
        else if (changed.FindIndex(i => i.Id == grown.Id) is var c and >= 0) changed[c] = grown;
        else changed.Add(grown);
        return true;
    }

    /// <summary>A fresh id for an item that enters the inventories (picked up from the ground, out of a socket).</summary>
    public uint NewItemId()
    {
        lock (_lock) return _nextItemId++;
    }

    /// <summary>
    /// Picks an item up from inventory <paramref name="row"/> onto the empty cursor, keeping its id, in one step and one
    /// save, so a crash at any moment leaves the item in exactly one place. Null (nothing changes) when the cursor
    /// already holds something or the item is not in that row.
    /// </summary>
    public InventoryItem? PickUp(byte row, uint itemId)
    {
        var result = PickUpCore(row, itemId);
        if (result is not null) Persist();
        return result;
    }

    InventoryItem? PickUpCore(byte row, uint itemId)
    {
        lock (_lock)
        {
            if (row == Cursor || row == MercenaryTemporary || ItemsIn(Cursor).Count > 0) return null;
            if (_items.TryGetValue(row, out var list) && list.FirstOrDefault(i => i.Id == itemId) is { Item.MercenaryLocked: true }) return null;
            if (RemoveCore(row, itemId) is not { } it) return null;
            _heldFrom = (row, it.X, it.Y);   // where the held item goes back to as a sale imprint (Offer)
            var held = it with { X = 0, Y = 0 };
            ItemsIn(Cursor).Add(held);
            return held;
        }
    }

    /// <summary>Moves an unchanged item into an empty cell of a single-cell input inventory in one save.</summary>
    public InventoryItem? MoveToEmptyInput(byte sourceRow, InventoryItem item, byte inputRow, byte x)
    {
        InventoryItem moved;
        lock (_lock)
        {
            var input = ItemsIn(inputRow);
            if (item.Item.Stolen || input.Any(i => i.X == x) || !ItemsIn(sourceRow).Contains(item)
                || RemoveCore(sourceRow, item.Id) is null) return null;
            moved = item with { X = x, Y = 0 };
            input.Add(moved);
        }
        Persist();
        return moved;
    }

    /// <summary>Consumes two unchanged inputs and optionally puts their result in an empty output row, in one save.</summary>
    public bool TryExchangePair(byte inputRow, InventoryItem first, InventoryItem second, byte outputRow, Item? result,
        out InventoryItem? placed) => TryExchangeSet(inputRow, [first, second], outputRow, result, out placed);

    /// <summary>Consumes unchanged inputs and optionally places their result in an empty output row, in one save.</summary>
    public bool TryExchangeSet(byte inputRow, IReadOnlyList<InventoryItem> expected, byte outputRow, Item? result,
        out InventoryItem? placed)
    {
        placed = null;
        lock (_lock)
        {
            var inputs = ItemsIn(inputRow);
            var outputs = ItemsIn(outputRow);
            if (expected.Count == 0 || expected.Select(i => i.Id).Distinct().Count() != expected.Count || outputs.Count != 0
                || expected.Any(item => item.Item.Stolen || _offered.ContainsKey(item.Id) || !inputs.Contains(item))) return false;
            foreach (var item in expected) inputs.Remove(item);
            if (result is not null)
            {
                placed = new InventoryItem(_nextItemId++, 0, 0, result);
                outputs.Add(placed);
            }
            if (inputRow == Cursor || outputRow == Cursor) _heldFrom = null;
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return true;
    }

    /// <summary>Takes an item out of an inventory; null when it is not there.</summary>
    public InventoryItem? Remove(byte row, uint itemId)
    {
        var result = RemoveCore(row, itemId);
        if (result is not null) Persist();
        return result;
    }

    /// <summary>Takes an item out of an inventory only when the live item still matches <paramref name="match"/>;
    /// null without mutating otherwise.</summary>
    public InventoryItem? RemoveMatching(byte row, uint itemId, Func<InventoryItem, bool> match)
    {
        InventoryItem candidate;
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;
            if (!_items.TryGetValue(row, out var list)) return null;
            int at = list.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            candidate = list[at];
            if (candidate.Item.Reservation is not null) return null;
        }
        if (!match(candidate)) return null;
        InventoryItem? result;
        lock (_lock)
        {
            // The public predicate may re-enter this inventory and move/remove other (or this) items. Re-find by
            // identity and revalidate the exact item, location and reservation before mutating.
            if (_offered.ContainsKey(itemId)) return null;
            if (!_items.TryGetValue(row, out var list)) return null;
            int at = list.FindIndex(i => i.Id == itemId);
            if (at < 0) return null;
            var current = list[at];
            if (!Equals(current, candidate) || current.Item.Reservation is not null) return null;
            list.RemoveAt(at);
            if (row == Cursor) _heldFrom = null;
            Interlocked.Increment(ref _mutations);
            result = current;
        }
        Persist();
        return result;
    }

    /// <summary>As Remove for each id, with one inventory save. Returns only items actually taken.</summary>
    public IReadOnlyList<(byte Row, InventoryItem Item)> RemoveMany(ReadOnlySpan<(byte Row, uint Id)> ids) =>
        RemoveMany(ids, includeReserved: false);

    public IReadOnlyList<(byte Row, InventoryItem Item)> RemoveMany(ReadOnlySpan<(byte Row, uint Id)> ids, bool includeReserved)
    {
        List<(byte, InventoryItem)> taken = [];
        lock (_lock)
            foreach (var (row, id) in ids)
                if (RemoveCore(row, id, includeReserved) is { } it) taken.Add((row, it));
        if (taken.Count > 0) Persist();
        return taken;
    }

    InventoryItem? RemoveCore(byte row, uint itemId, bool includeReserved = false)
    {
        lock (_lock)
        {
            if (_offered.ContainsKey(itemId)) return null;   // stays where it is until the sale ends (Sell, TakeBack)
            if (!_items.TryGetValue(row, out var l) || l.FindIndex(i => i.Id == itemId) is var at && at < 0) return null;
            var it = l[at];
            if (!includeReserved && it.Item.Reservation is not null) return null;
            l.RemoveAt(at);
            if (row == Cursor) _heldFrom = null;
            Interlocked.Increment(ref _mutations);
            return it;
        }
    }

    /// <summary>What <see cref="ConsumeOne"/> did: the stack left in place (same id unless <c>freshId</c> was requested),
    /// or null when the last one was taken.</summary>
    public sealed record Consumption(InventoryItem? Left, bool Removed);

    /// <summary>Takes one item from the stack with this id (an Orb of Regret's use), in one save.</summary>
    public Consumption? ConsumeOne(byte row, uint itemId) => ConsumeOne(row, itemId, freshId: false);

    /// <summary>Takes one item from the stack with this id, in one save. When <paramref name="freshId"/> is true and
    /// a stack remains, it is assigned a fresh item id (as retail PoE emits for continuously usable stacks so the
    /// client's <c>AutoRepeatApplyHandler</c> sees a new item id and continues firing while held).</summary>
    public Consumption? ConsumeOne(byte row, uint itemId, bool freshId)
    {
        Consumption result;
        lock (_lock)
        {
            var list = ItemsIn(row);
            int at = list.FindIndex(i => i.Id == itemId);
            if (at < 0 || _offered.ContainsKey(itemId)) return null;
            var it = list[at];
            if (it.Item.Stolen) return null;
            if (it.Item.StackSize > 1)
            {
                uint nextId = freshId ? _nextItemId++ : it.Id;
                var left = it with { Id = nextId, Item = it.Item with { StackSize = (ushort)(it.Item.StackSize - 1) } };
                list[at] = left;
                result = new(left, false);
            }
            else
            {
                list.RemoveAt(at);
                result = new(null, true);
            }
            Interlocked.Increment(ref _mutations);
        }
        Persist();
        return result;
    }

    /// <summary>Consumes the specified stacks together. If any has moved or is unavailable, leaves all unchanged.</summary>
    public IReadOnlyList<(byte Row, uint Id, InventoryItem? Left)>? ConsumeOneEach(
        IReadOnlyList<(byte Row, uint Id, uint TypeHash)> sources)
    {
        var results = new List<(byte Row, uint Id, InventoryItem? Left)>(sources.Count);
        lock (_lock)
        {
            if (sources.Select(source => source.Id).Distinct().Count() != sources.Count) return null;
            foreach (var (row, id, hash) in sources)
            {
                if (_offered.ContainsKey(id)
                    || ItemsIn(row).FirstOrDefault(i => i.Id == id && !i.Item.Stolen && i.Item.TypeHash == hash && i.Item.StackSize > 0) is not { } item)
                    return null;
                InventoryItem? left = item.Item.StackSize > 1
                    ? item with { Item = item.Item with { StackSize = (ushort)(item.Item.StackSize - 1) } }
                    : null;
                results.Add((row, id, left));
            }
            foreach (var (row, id, left) in results)
            {
                var items = ItemsIn(row);
                int i = items.FindIndex(item => item.Id == id);
                if (left is null) items.RemoveAt(i);
                else items[i] = left;
            }
            if (results.Count > 0) Interlocked.Increment(ref _mutations);
        }
        Persist();
        return results;
    }

    /// <summary>What <see cref="Pay"/> changed in the row: emptied stacks (ids), and stacks left smaller (same ids).</summary>
    public sealed record Payment(IReadOnlyList<uint> Removed, IReadOnlyList<InventoryItem> Changed);

    /// <summary>How many of an item type are available to spend (excluding stolen items and sale offers).</summary>
    public int Count(byte row, uint typeHash)
    {
        lock (_lock) return ItemsIn(row).Where(i => i.Item.TypeHash == typeHash && !i.Item.Stolen && !_offered.ContainsKey(i.Id)).Sum(i => (int)i.Item.StackSize);
    }

    /// <summary>
    /// Takes <paramref name="amount"/> of the item type <paramref name="typeHash"/> from the stacks in <paramref name="row"/>
    /// (smallest stacks first), in one step and one save. Null (nothing changes) when the row holds fewer.
    /// </summary>
    public Payment? Pay(byte row, uint typeHash, int amount)
    {
        Payment payment;
        lock (_lock)
        {
            var stacks = ItemsIn(row).Where(i => i.Item.TypeHash == typeHash && !i.Item.Stolen && !_offered.ContainsKey(i.Id)).OrderBy(i => i.Item.StackSize).ToList();
            if (stacks.Sum(i => (int)i.Item.StackSize) < amount) return null;
            var removed = new List<uint>();
            var changed = new List<InventoryItem>();
            var list = ItemsIn(row);
            foreach (var s in stacks)
            {
                if (amount <= 0) break;
                int take = Math.Min(amount, s.Item.StackSize);
                amount -= take;
                int at = list.FindIndex(i => i.Id == s.Id);
                if (take == s.Item.StackSize) { list.RemoveAt(at); removed.Add(s.Id); }
                else { list[at] = s with { Item = s.Item with { StackSize = (ushort)(s.Item.StackSize - take) } }; changed.Add(list[at]); }
            }
            if (removed.Count > 0 || changed.Count > 0) Interlocked.Increment(ref _mutations);
            payment = new(removed, changed);
        }
        Persist();
        return payment;
    }

    /// <summary>The next revision number of an inventory's contents (sent with each S→C 0xbf).</summary>
    public uint NextRevision(byte row)
    {
        uint revision;
        lock (_lock)
        {
            revision = _revisions[row] = _revisions.GetValueOrDefault(row) + 1;
            // A full equipment update can already include a queued gain even if the item never moved.
            if (GemExperienceRows.Contains(row)) GemRowsResent();
        }
        Changed?.Invoke();
        return revision;
    }

    /// <summary>An inventory's contents changed (a new revision was taken for the client).</summary>
    public Action? Changed;

    private static readonly ConcurrentDictionary<string, int> ClassRows = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Guid> CharacterIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The character's class (Characters.dat row) and immutable id, set when it connects before its items are
    /// first used. Cached per-name state belonging to a deleted or renamed character of the same name (missing save or a
    /// different <paramref name="characterId"/>) is dropped so a rename/delete+reuse never serves another character's items.</summary>
    public static void SetClass(string character, int characterRow, Guid? characterId = null)
    {
        ClassRows[character] = characterRow;
        bool identityChanged = false;
        if (characterId is Guid id)
        {
            if (CharacterIds.TryGetValue(character, out var previousId) && previousId != id)
                identityChanged = true;
            if (ByCharacter.TryGetValue(character, out var existing) && existing._characterId is Guid ownerId && ownerId != id)
                identityChanged = true;
            CharacterIds[character] = id;
        }
        if (!identityChanged && CharacterSaves.Load(character) is not null) return;
        CharacterSaves.ForgetExperience(character);   // a deleted or renamed character's, if any
        CharacterEquipmentState.Replaced(character);
        if (ByCharacter.TryRemove(character, out var gone))
        {
            gone._stale = true;
            gone._gemSourceLifetimes.RetireOwner();
            Console.WriteLine($"[gateway] {character}: {(identityChanged ? "character identity changed" : "no save any more (deleted?)")}, items reloaded");
        }
    }

    /// <summary>Forgets the character's loaded items: the next use loads them from the database (tests: a restart).</summary>
    public static void Forget(string character)
    {
        if (ByCharacter.TryRemove(character, out var old)) old._gemSourceLifetimes.RetireOwner();
    }

    // A confirmed build replacement retires old references, including the periodic unsaved-items writer.
    public static void Invalidate(string character)
    {
        if (ByCharacter.TryRemove(character, out var old))
        {
            old._stale = true;
            old._gemSourceLifetimes.RetireOwner();
        }
    }

    /// <summary>The physical shared marker for a source in this loaded inventory, or null after this owner was retired.
    /// Taking the inventory lock makes capture linearizable with the accepted socket writes below.</summary>
    public GemSourceLifetimes.SourceMarker? CaptureGemSourceLifetime(GemSkillIds.Gem key)
    {
        lock (_lock) return _gemSourceLifetimes.Capture(key);
    }

    /// <summary>The loaded inventory currently registered for a character, without constructing or loading another one.</summary>
    public static PlayerInventories? Current(string character) =>
        ByCharacter.TryGetValue(character, out var inventory) ? inventory : null;

    /// <summary>Claims the current saved activation of one source. Takes only the neutral store lock.</summary>
    public bool ClaimGemActivation(string saveNamespace, ushort skill,
        GemSourceLifetimes.SourceMarker marker, Guid owner) =>
        _gemSourceLifetimes.ClaimActivation(saveNamespace, skill, marker, owner);

    /// <summary>Looks up one source's activation writer using only the neutral store lock.</summary>
    public GemSourceLifetimes.SourceStore.ActivationOwner? GemActivationWriter(
        string saveNamespace, ushort skill) =>
        _gemSourceLifetimes.ActivationWriter(saveNamespace, skill);

    /// <summary>The character's loaded or saved items without creating a start kit when no save exists.
    /// When loading offline, only <see cref="PassiveJewels"/> is required so unrelated unknown saved items do not throw.</summary>
    public static PlayerInventories? TryFor(string character, ItemCatalog catalog)
    {
        if (string.IsNullOrEmpty(character)) return null;
        if (ByCharacter.TryGetValue(character, out var loaded)) return loaded;
        // Intentionally uncached offline: online characters hit ByCharacter in O(1), and stateless reads avoid stale-cache bugs.
        if (FromSave(character, catalog, onlyRow: PassiveJewels) is not { } saved) return null;
        // Leave _owner null on a partial load so Persist() cannot overwrite the full save with only PassiveJewels.
        saved._characterId = CharacterIds.TryGetValue(character, out var cid) ? cid : null;
        saved._mods = catalog.Mods;
        return saved;
    }

    /// <summary>The character's items: as saved, or the class's start kit (saved at once) when it has no save. A saved item
    /// the game data doesn't know stops the load (<see cref="UnknownSavedItemException"/>) and the save stays as it is.</summary>
    // The lookup of a loaded character allocates nothing: the creating lambda captures its arguments, so it lives in its own
    // method and is reached only when the character is not loaded yet.
    public static PlayerInventories For(string character, ItemCatalog catalog, string folder = "data") =>
        ByCharacter.TryGetValue(character, out var loaded) ? loaded : Load(character, catalog, folder);

    static PlayerInventories Load(string character, ItemCatalog catalog, string folder) =>
        ByCharacter.GetOrAdd(character, name =>
        {
            var saved = FromSave(name, catalog);
            var inv = saved ?? StartKit(catalog, folder, ClassRows.GetValueOrDefault(name, 1));
            inv._owner = name;
            inv._characterId = CharacterIds.TryGetValue(name, out var cid) ? cid : null;
            inv._mods = catalog.Mods;
            if (saved is null) Saves.Atomically(() =>
            {
                inv.Persist();
                if (inv.newTutorial is { } tutorial) CharacterSaves.SetTutorial(name, tutorial);
            });
            return inv;
        });

    /// <summary>The character's saved items (ids and cells kept), or null without a save.</summary>
    static PlayerInventories? FromSave(string character, ItemCatalog catalog, byte? onlyRow = null)
    {
        if (CharacterSaves.Load(character) is not { } save) return null;
        var inv = new PlayerInventories { WeaponSet = save.ModuleData?.GetValueOrDefault(WeaponSetSaveKey) == "1" ? (byte)1 : (byte)0 };
        foreach (var (row, items) in save.Inventories)
        {
            if (onlyRow is byte target && row != target) continue;
            foreach (var p in items)
            {
                inv.ItemsIn(row).Add(new InventoryItem(p.Id, p.X, p.Y, CharacterSaves.FromSaved(p.Item, catalog)));
                // Stash ids (AccountStash.FirstItemId up) are the account's; the character's own stay below them.
                if (p.Id < AccountStash.FirstItemId) inv._nextItemId = Math.Max(inv._nextItemId, p.Id + 1);
            }
        }
        inv.RefreshGemHosts();
        if (onlyRow is null && save.StartWeapon is { } weapon) inv._startWeapon = CharacterSaves.FromSaved(weapon, catalog);
        return inv;
    }

    /// <summary>The items offered for sale, each at its cell in the offer window (its inventory cell keeps its imprint).</summary>
    public IReadOnlyList<InventoryItem> Offered()
    {
        lock (_lock)
            return [.. _items.Values.SelectMany(l => l).Where(i => _offered.ContainsKey(i.Id))
                .Select(i => i with { X = _offered[i.Id].X, Y = _offered[i.Id].Y })];
    }

    /// <summary>Whether <paramref name="itemId"/> is currently locked in an open vendor sale or player trade offer.</summary>
    public bool IsOffered(uint itemId)
    {
        lock (_lock) return _offered.ContainsKey(itemId);
    }

    /// <summary>
    /// Offers an item for sale at (x, y) of the offer window. An item in an inventory stays in its cell, as the greyed
    /// imprint; the held item goes back to the main inventory cell it was picked up from (or the first free one) and waits
    /// there the same way. Returns the row and the item where it waits, or null (nothing changes): it is not there, it is
    /// offered already, the offer cells are unavailable, or there is no room for the held item.
    /// </summary>
    public (byte Row, InventoryItem Item)? Offer(byte row, uint itemId, byte x, byte y, Func<Item, Shape?> shapeOf)
    {
        (byte, InventoryItem) result;
        bool moved = false;
        lock (_lock)
        {
            if (IsMercenaryRow(row) || _offered.ContainsKey(itemId) || ItemsIn(row).FirstOrDefault(i => i.Id == itemId) is not { } it
                || it.Item.Stolen || it.Item.MercenaryLocked || it.Item.SkinTransferSource is not null || it.Item.Sockets.Any(s => s.Gem is not null)) return null;
            // Both vendor sales and player trades use this grid. Check the actual offer coordinates before
            // moving a held item back to its waiting cell, even for a client-selected placement.
            var grid = NpcShops.Offer;
            if (_offered.Count >= grid.Width * grid.Height || shapeOf(it.Item) is not { Width: > 0, Height: > 0 } shape
                || x + shape.Width > grid.Width || y + shape.Height > grid.Height) return null;
            if (_offered.Count > 0)
                foreach (var items in _items.Values)
                    foreach (var other in items)
                    {
                        if (!_offered.TryGetValue(other.Id, out var at)) continue;
                        if (shapeOf(other.Item) is not { Width: > 0, Height: > 0 } occupied
                            || at.X < x + shape.Width && x < at.X + occupied.Width
                            && at.Y < y + shape.Height && y < at.Y + occupied.Height) return null;
                    }
            if (row == Cursor)
            {
                var main = ItemsIn(MainInventory);
                bool FreeAt(byte cx, byte cy) => cx + shape.Width <= InstanceInventories.PlayerDefaults[MainInventory].Width
                    && cy + shape.Height <= InstanceInventories.PlayerDefaults[MainInventory].Height
                    && !main.Any(i => shapeOf(i.Item) is { } s && i.X < cx + shape.Width && cx < i.X + s.Width && i.Y < cy + shape.Height && cy < i.Y + s.Height);
                (byte X, byte Y)? cell = _heldFrom is (MainInventory, var hx, var hy) && FreeAt(hx, hy) ? (hx, hy)
                    : FreeCellIn(MainInventory, main, shape.Width, shape.Height, shapeOf);
                if (cell is not { } at) return null;
                ItemsIn(Cursor).Remove(it);
                _heldFrom = null;
                it = it with { X = at.X, Y = at.Y };
                main.Add(it);
                (row, moved) = (MainInventory, true);
                Interlocked.Increment(ref _mutations);
            }
            _offered[itemId] = (x, y);
            result = (row, it);
        }
        if (moved) Persist();
        return result;
    }

    /// <summary>The items offered for sale where they wait in the inventories (their rows and cells).</summary>
    public IReadOnlyList<(byte Row, InventoryItem Item)> OfferedInPlace()
    {
        lock (_lock) return [.. _items.SelectMany(kv => kv.Value.Where(i => _offered.ContainsKey(i.Id)).Select(i => (kv.Key, i)))];
    }

    /// <summary>An offered item taken back out of the offer: it is in its cell again. Returns its row and the item, or
    /// null when it is not offered.</summary>
    public (byte Row, InventoryItem Item)? TakeBack(uint itemId)
    {
        lock (_lock)
        {
            if (!_offered.Remove(itemId)) return null;
            foreach (var (row, items) in _items)
                if (items.FirstOrDefault(i => i.Id == itemId) is { } it) return (row, it);
            return null;
        }
    }

    /// <summary>The sale cancelled (or ended any other way): every offered item is in its cell again. Returns them with
    /// their rows; nothing to save, the save has them there.</summary>
    public IReadOnlyList<(byte Row, InventoryItem Item)> CancelOffers()
    {
        lock (_lock)
        {
            var back = _items.SelectMany(kv => kv.Value.Where(i => _offered.ContainsKey(i.Id)).Select(i => (kv.Key, i))).ToList();
            _offered.Clear();
            return back;
        }
    }

    /// <summary>
    /// The sale accepted: every offered item is gone and <paramref name="reward"/> (one stack of it) goes into the main
    /// inventory, in one save. Null (nothing changes) when the reward doesn't all fit: the sale stays open.
    /// </summary>
    public Stacking? Sell(Item reward, Func<Item, Shape?> shapeOf) => Sell([reward], shapeOf);

    /// <summary>Stage the entire multi-item reward before consuming any offered item; persist once.</summary>
    public Stacking? Sell(IReadOnlyList<Item> rewards, Func<Item, Shape?> shapeOf)
    {
        var limits = GameEvents.ItemStackLimit.Any
            ? rewards.Select(reward => ResolveStackLimits(reward, shapeOf)).ToArray()
            : null;
        Stacking result;
        lock (_lock)
        {
            if (_offered.Count == 0) return null;
            uint probe = _nextItemId;
            var before = ItemsIn(MainInventory).Where(i => !_offered.ContainsKey(i.Id)).ToList();
            var after = before.ToList();
            for (int i = 0; i < rewards.Count; i++)
            {
                var reward = rewards[i];
                var (limit, fullLimit) = limits is null ? (0, 0) : limits[i];
                if (reward.StackSize > 0 && StackInto(MainInventory, after, reward, shapeOf, limit, fullLimit,
                        ref probe).Left > 0) return null;
            }
            foreach (var items in _items.Values) items.RemoveAll(i => _offered.ContainsKey(i.Id));
            _offered.Clear();
            _items[MainInventory] = after;
            _nextItemId = probe;
            Interlocked.Increment(ref _mutations);
            var old = before.ToDictionary(i => i.Id);
            result = new([.. after.Where(i => old.TryGetValue(i.Id, out var previous) && previous != i)],
                [.. after.Where(i => !old.ContainsKey(i.Id))], 0)
            {
                Gone = [.. old.Keys.Except(after.Select(i => i.Id))],
            };
        }
        Persist();
        return result;
    }

    /// <summary>Whether <paramref name="received"/> fits the main inventory once every offered item is gone (a player
    /// trade checks both sides before either changes). Nothing changes.</summary>
    public bool CanExchange(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf) =>
        CanExchange(received, shapeOf, GameEvents.ItemStackLimit.Any
            ? received.Select(item => ResolveStackLimits(item, shapeOf)).ToArray()
            : null);

    /// <summary>As <see cref="CanExchange(IReadOnlyList{Item}, Func{Item, Shape?})"/> with per-item stack limits
    /// already resolved outside locks.</summary>
    public bool CanExchange(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf, (int Limit, int FullLimit)[]? limits)
    {
        lock (_lock)
        {
            uint probe = _nextItemId;
            var after = ItemsIn(MainInventory).Where(i => !_offered.ContainsKey(i.Id)).ToList();
            for (int i = 0; i < received.Count; i++)
            {
                var item = received[i];
                var (limit, fullLimit) = limits is null ? (0, 0) : limits[i];
                if (item.StackSize > 0 && StackInto(MainInventory, after, item, shapeOf, limit, fullLimit,
                        ref probe).Left > 0) return false;
            }
            return true;
        }
    }

    /// <summary>A player trade completed: every offered item is gone and <paramref name="received"/> goes into the main
    /// inventory, in one save. Unlike <see cref="Sell(IReadOnlyList{Item}, Func{Item, Shape?})"/> either side may be
    /// empty. Null (nothing changes) when the received items do not fit.</summary>
    public Stacking? Exchange(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf) =>
        Receive(received, shapeOf, trade: true);

    /// <summary>As <see cref="Exchange(IReadOnlyList{Item}, Func{Item, Shape?})"/> with per-item stack limits already
    /// resolved outside locks.</summary>
    public Stacking? Exchange(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf,
        (int Limit, int FullLimit)[]? limits) =>
        Receive(received, shapeOf, trade: true, limits);

    /// <summary>Stack the entire batch in the main inventory, or change nothing. Offered items stay reserved.</summary>
    public Stacking? TryReceive(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf) =>
        Receive(received, shapeOf, trade: false);

    /// <summary>As <see cref="TryReceive(IReadOnlyList{Item}, Func{Item, Shape?})"/> with per-item stack limits already
    /// resolved outside locks.</summary>
    public Stacking? TryReceive(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf, (int Limit, int FullLimit)[] limits) =>
        Receive(received, shapeOf, trade: false, limits);

    Stacking? Receive(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf, bool trade) =>
        Receive(received, shapeOf, trade, GameEvents.ItemStackLimit.Any
            ? received.Select(item => ResolveStackLimits(item, shapeOf)).ToArray()
            : null);

    Stacking? Receive(IReadOnlyList<Item> received, Func<Item, Shape?> shapeOf, bool trade, (int Limit, int FullLimit)[]? limits)
    {
        Stacking result;
        lock (_lock)
        {
            uint probe = _nextItemId;
            var before = ItemsIn(MainInventory).Where(i => !trade || !_offered.ContainsKey(i.Id)).ToList();
            var after = before.ToList();
            for (int i = 0; i < received.Count; i++)
            {
                var item = received[i];
                var (limit, fullLimit) = limits is null ? (0, 0) : limits[i];
                if (item.StackSize > 0 && StackInto(MainInventory, after, item, shapeOf, limit, fullLimit,
                        ref probe).Left > 0) return null;
            }
            if (trade)
            {
                foreach (var items in _items.Values) items.RemoveAll(i => _offered.ContainsKey(i.Id));
                _offered.Clear();
            }
            _items[MainInventory] = after;
            _nextItemId = probe;
            Interlocked.Increment(ref _mutations);
            var old = before.ToDictionary(i => i.Id);
            result = new([.. after.Where(i => old.TryGetValue(i.Id, out var previous) && previous != i)],
                [.. after.Where(i => !old.ContainsKey(i.Id))], 0)
            {
                Gone = [.. old.Keys.Except(after.Select(i => i.Id))],
            };
        }
        Persist();
        return result;
    }

    /// <summary>
    /// The class's opening kit from Characters.dat: its start weapon waits on the Strand's ground, while the
    /// skill and support gems are saved as pending tutorial rewards (the biting zombie and large chest).
    /// Two Small Life Flasks (keys 1/2), one Small Mana Flask (key 5) and a stack of three Scrolls of Wisdom are
    /// available immediately.
    /// Existing saves are loaded unchanged. Game_START_ITEMS=0 starts empty.
    /// </summary>
    static PlayerInventories StartKit(ItemCatalog catalog, string folder, int characterRow = 1)
    {
        var inv = new PlayerInventories();
        if (Environment.GetEnvironmentVariable("Game_START_ITEMS") == "0") return inv;
        if (catalog.Error is not null || !ClientTables.Has("Characters") || !ClientTables.Has("SkillGems"))
        {
            // The empty kit is saved like any other, so this character stays empty: say why.
            Console.WriteLine($"[gateway] start kit is empty: {catalog.Error ?? $"no Characters or SkillGems client table in {ClientTables.DefaultPath}"}");
            return inv;
        }
        var c = ClientTables.Table("Characters");
        var g = ClientTables.Table("SkillGems");
        var row = c[characterRow];
        void Put(byte inventory, byte x, byte y, ItemCatalog.BaseType? t)
        {
            if (t is { Supported: true }) inv.Add(inventory, x, y, ItemCatalog.Create(t));
        }
        ItemCatalog.BaseType? Gem(string column) =>
            row.IntOrNull(column) is int k && g.Row(k)?.IntOrNull("BaseItemTypesKey") is int item
                ? catalog.Row(item) : null;
        // The start weapon with two linked white sockets (3.29: gems fit any colour), empty, for its gems.
        if (row.Ints("StartWeapons") is [var w, ..] && catalog.Row(w) is { Supported: true } weapon)
        {
            var item = ItemCatalog.Create(weapon, [new(SocketColour.White), new(SocketColour.White)], [2]);
            // Pending until the character picks it up from the beach.
            inv._startWeapon = item;
        }
        if (Gem("StartSkillGem") is { Supported: true } skill && Gem("StartSupportGem") is { Supported: true } support)
            inv.newTutorial = new(CharacterSaves.ToSaved(ItemCatalog.Create(skill)), CharacterSaves.ToSaved(ItemCatalog.Create(support)), Id: Guid.NewGuid().ToString("N"));
        // Keys 1 and 2: life; key 5: mana, as players set the bar up.
        Put(Flask, 0, 0, catalog.Find("Metadata/Items/Flasks/FlaskLife1"));
        Put(Flask, 1, 0, catalog.Find("Metadata/Items/Flasks/FlaskLife1"));
        Put(Flask, 4, 0, catalog.Find("Metadata/Items/Flasks/FlaskMana1"));
        // Three Scrolls of Wisdom, one stack in the main inventory's first cell, to identify the first drops.
        if (catalog.Find("Metadata/Items/Currency/CurrencyIdentification") is { Supported: true } wisdom)
            inv.Add(MainInventory, 0, 0, ItemCatalog.Create(wisdom) with { StackSize = 3 });
        return inv;
    }
}
