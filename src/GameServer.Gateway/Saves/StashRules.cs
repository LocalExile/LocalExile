using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// What each stash tab type holds (Agents/docs/protocol/18-stash.md §7). An item's affinities (StashTabAffinityId rows)
/// come from StashTabAffinityByBaseItemType, StashtabAffinityByItemClassCategory and the special tabs' layouts; each
/// affinity lists the StashType rows that may hold it (StashTabAffinities). Normal, premium and quad tabs hold anything.
/// The currency, essence, fragment, delve and blight tabs give each item type one slot (their *StashTabLayout
/// FirstSlotIndex, plus Subtab for fragments): the client shows each slot at its inventory cell, and an item dropped anywhere on the tab goes into its own
/// slot. Currency slots use CurrencyItems.CurrencyTab_StackSize; other slotted tabs default to <see cref="SlotStack"/>.
/// </summary>
public sealed class StashRules
{
    public UniqueStashLayout Uniques { get; private set; } = new();
    public const byte Trade = 2, Currency = 3, Unique = 4, Map = 5, Divination = 6, Essence = 8, Fragment = 9, Folder = 16, Delve = 12, Blight = 13,
        Ultimatum = 14, Delirium = 15, Flask = 17, Gem = 18, Breach = 22;

    public static bool PreloadsForPrices(byte? tabType, IEnumerable<InventoryItem> inside, ItemCatalog catalog) =>
        tabType is byte type && (type == Currency || IsGrid(type))
        && inside.Any(i => catalog.ByHash(i.Item.TypeHash)?.Class == "StackableCurrency");

    /// <summary>Fallback limit for slotted tabs without an item-specific currency-tab limit.</summary>
    public const ushort SlotStack = 5000;

    // Affinity rows (StashTabAffinityId).
    const int CurrencyItems = 3, Maps = 5, DivinationCards = 6, Essences = 8, Fragments = 9, DelveItems = 12, BlightItems = 13,
        UltimatumItems = 14, DeliriumItems = 15;

    readonly Dictionary<uint, HashSet<int>> _affinities = [];        // item type HASH32 → affinities
    readonly HashSet<uint> _questItems = [];                         // quest items that may never enter any stash tab
    readonly Dictionary<int, HashSet<byte>> _heldBy = [];             // affinity → StashType rows
    readonly Dictionary<byte, Dictionary<uint, int>> _slots = [];     // StashType row → item type → slot
    readonly Dictionary<uint, ushort> _currencyTabStack = [];  // CurrencyItems.CurrencyTab_StackSize; else SlotStack
    readonly Dictionary<byte, HashSet<int>> _anySlots = [];          // StashType row → slots that take any item
    readonly Dictionary<byte, HashSet<int>> _inputSlots = [];        // StashType row → crafting inputs: the tab's items, where dropped
    readonly Dictionary<byte, HashSet<int>> _mapSlots = [];          // StashType row → slots that take maps, where dropped
    readonly Dictionary<byte, (uint ItemType, int StartX, int Width, int Height)> _trialAreas = []; // StashType row → multi-cell trial region
    readonly Dictionary<uint, int> _mapTiers = [];                   // map item HASH32 → MapKeys.MapTier (1..16)
    readonly List<uint> _mapBases = [];                              // the map tab's bases: MapKeys rows + the four special maps
    readonly List<uint> _legendaryMaps = [];                         // MapStashUniqueMapInfo HASH16: the legendary maps' pages
    readonly Dictionary<ushort, (int Group, int Id)> _guardianMods = [];   // Mods HASH16 → map tab group and guardian id
    readonly HashSet<ushort> _blightedMapMods = [];                  // Mods HASH16 of InfectedMap and UberInfectedMap
    readonly HashSet<ushort> _deliriousMapMods = [];                 // Mods HASH16 of AfflictionMapDeliriumStacks
    readonly Dictionary<byte, List<(HashSet<uint> Types, int StartX, int Y, int Width)>> _typeAreas = []; // StashType row → runs of cells for a few item types
    readonly Dictionary<byte, int> _corruptInput = [];               // StashType row → CraftingInputCorrupt slot
    readonly Dictionary<uint, int> _oilUse = [];                     // oil HASH32 → BlightCraftingItems.UseType

    /// <summary>Whether a map carries the Blighted (InfectedMap) or Blight-ravaged (UberInfectedMap) modifier: the
    /// blight tab's map cells take only these (retail refuses an ordinary map there, 2026-11-24).</summary>
    public bool IsBlightedMap(Item item) => item.Mods.Any(m => _blightedMapMods.Contains(m.Hash));

    /// <summary>Whether a map carries Delirium Orb layers (the AfflictionMapDeliriumStacks enchantment, which Delirium Orbs
    /// and the Delirium drops add): the delirium tab's map cells take only these.</summary>
    public bool IsDeliriousMap(Item item) => item.Mods.Any(m => _deliriousMapMods.Contains(m.Hash));

    /// <summary>Whether a tab type's map cells (<see cref="IsMapSlot"/>) take this map: the blight tab's a Blighted or
    /// Blight-ravaged map, the delirium tab's (DeliriumStashTabLayout DeliriousMapsSlots) a delirious map.</summary>
    public bool MapRowTakes(byte tabType, Item item) => MapTier(item.TypeHash) is not null
        && (tabType == Delirium ? IsDeliriousMap(item) : IsBlightedMap(item));

    /// <summary>What a tab type's map cells take, for a refusal.</summary>
    public static string MapRowItems(byte tabType) =>
        tabType == Delirium ? "maps with Delirium Orbs applied" : "Blighted and Blight-ravaged maps";

    /// <summary>The input cells an oil goes to on Ctrl + click while the anoint cell holds an item, in order: a plain oil
    /// (UseType 0) the CraftingInputs slots, a Tainted Oil (1) the CraftingInputCorrupt slot; none for anything else.</summary>
    public IReadOnlyList<int> AnointInputs(byte tabType, uint itemType)
    {
        if (!_oilUse.TryGetValue(itemType, out int use) || !_inputSlots.TryGetValue(tabType, out var inputs)) return [];
        int corrupt = _corruptInput.TryGetValue(tabType, out int c) ? c : -1;
        return use switch
        {
            0 => [.. inputs.Where(s => s != corrupt).Order()],
            1 or 2 when corrupt >= 0 => [corrupt],
            _ => [],
        };
    }

    /// <summary>The map tab group and guardian of an item from its map modifiers, or (0, 0) when it carries none:
    /// `MapConquerorContainsBossN` (map_contains_citadel 1..4) for a conqueror, `MapElderContainsBossN`
    /// (map_elder_boss_variation 1..4) for an elder guardian (#382).</summary>
    public (int Group, int Id) GuardianOf(Item item)
    {
        foreach (var mod in item.Mods)
            if (_guardianMods.TryGetValue(mod.Hash, out var guardian) && guardian.Group > 0) return guardian;
        return (0, 0);
    }

    /// <summary>The modifier hash of a guardian's identity, for tests and tools; 0 when there is none.</summary>
    public ushort GuardianModHash(int group, int id) =>
        _guardianMods.FirstOrDefault(kv => kv.Value == (group, id)) is { Key: not 0 } hit ? hit.Key : (ushort)0;

    /// <summary>The tier of a map item (MapKeys), or null when the type is not a map. The map tab's pages are one per
    /// map base (#477).</summary>
    public int? MapTier(uint hash) => _mapTiers.TryGetValue(hash, out int tier) ? tier : null;

    /// <summary>The base types the map tab gives pages to, in tier order: the MapKeys rows and the four special maps. The
    /// client's expected page keys are per base type, not per tier number (#477).</summary>
    public IReadOnlyList<uint> MapBases => _mapBases;

    /// <summary>The legendary maps the map tab gives a page each, keyed by MapStashUniqueMapInfo.HASH16 (#477).</summary>
    public IReadOnlyList<uint> LegendaryMaps => _legendaryMaps;

    /// <summary>
    /// Whether cell (x, y) of a tab type is a slot that takes any item: the currency tab's crafting slot
    /// (CurrencyStashTabLayout row CraftingSlot, slot 28, the big cell in the middle; the client drops onto it as (28, 0),
    /// live 2026-10-23). An item there keeps its own stack size.
    /// </summary>
    public bool TakesAnything(byte tabType, int x, int y) => y == 0 && _anySlots.TryGetValue(tabType, out var s) && s.Contains(x);

    /// <summary>The crafting/any-item slot indices of a special tab type in ascending slot order
    /// (Currency/Essence <c>CraftingSlot</c>, Blight <c>CraftingItem</c>, Delve/Ultimatum <c>GenericSlot*</c>).</summary>
    public IReadOnlyList<int> AnySlots(byte tabType) => _anySlots.TryGetValue(tabType, out var s) ? [.. s.Order()] : [];

    /// <summary>Whether cell (x, y) is a crafting input (BlightStashTabLayout CraftingInputs1–3 and CraftingInputCorrupt,
    /// the oils beside the anoint cell): an item the tab holds, where dropped, at its own stack size; never a Ctrl + click
    /// target.</summary>
    public bool IsInputSlot(byte tabType, int x, int y) => y == 0 && _inputSlots.TryGetValue(tabType, out var s) && s.Contains(x);

    /// <summary>Whether cell (x, y) is one of the blight or delirium tab's map cells (BlightStashTabLayout BlightedMapSlots,
    /// DeliriumStashTabLayout DeliriousMapsSlots: Width 60 cells from its FirstSlotIndex): a map, where dropped.</summary>
    public bool IsMapSlot(byte tabType, int x, int y) => y == 0 && _mapSlots.TryGetValue(tabType, out var s) && s.Contains(x);

    /// <summary>Whether cell (x, y) is inside a multi-cell trial grid (MetamorphosisStashTabLayout ItemisedTrial, 12 × 5
    /// cells from FirstSlotIndex 9).</summary>
    public bool IsTrialSlot(byte tabType, int x, int y) =>
        _trialAreas.TryGetValue(tabType, out var a) && x >= a.StartX && x < a.StartX + a.Width && y >= 0 && y < a.Height;

    /// <summary>Whether <paramref name="itemType"/> belongs in this tab type's multi-cell trial grid.</summary>
    public bool TakesInTrialSlot(byte tabType, uint itemType) =>
        _trialAreas.TryGetValue(tabType, out var a) && a.ItemType == itemType;

    /// <summary>The cells of a tab type's trial grid in row-major order.</summary>
    public IEnumerable<(byte X, byte Y)> TrialCells(byte tabType)
    {
        if (!_trialAreas.TryGetValue(tabType, out var a)) yield break;
        for (int y = 0; y < a.Height; y++)
            for (int x = a.StartX; x < a.StartX + a.Width; x++)
                yield return ((byte)x, (byte)y);
    }

    /// <summary>The item types a cell of a run of cells takes (FragmentStashTabLayout PrimordialBosses: the Eldritch page's
    /// 72 cells from slot 510, cells (0..71, 2), for the four Polaric, Incandescent, Writhing and Screaming Invitations),
    /// or null when (x, y) is in none.</summary>
    public IReadOnlySet<uint>? AreaTypes(byte tabType, int x, int y) =>
        _typeAreas.TryGetValue(tabType, out var areas)
            ? areas.FirstOrDefault(a => y == a.Y && x >= a.StartX && x < a.StartX + a.Width).Types : null;

    /// <summary>The cells of the run of cells that takes <paramref name="itemType"/>, in order; empty when none does.</summary>
    public IReadOnlyList<(byte X, byte Y)> AreaCells(byte tabType, uint itemType) =>
        _typeAreas.TryGetValue(tabType, out var areas) && areas.FirstOrDefault(a => a.Types.Contains(itemType)) is { Types: not null } a
            ? [.. Enumerable.Range(a.StartX, a.Width).Select(x => ((byte)x, (byte)a.Y))] : [];

    readonly Dictionary<byte, List<int>> _overflowSlots = [];   // StashType row → spare slots, in screen order
    // Slotted tabs whose visible slots can also hold a supported item that has no drawn slot of its own. The
    // divination tab supplies these so cards whose layout row is hidden remain visible in the tab.
    readonly Dictionary<byte, List<int>> _sharedVisibleSlots = [];

    /// <summary>
    /// The spare slots of a tab type, left to right and top to bottom on screen: the currency tab's 14 cells under the
    /// crafting slot (CurrencyStashTabLayout rows Generic1–Generic14, slots 30–34 and 40–48). They take any item the tab
    /// holds; Ctrl + click puts there what its own slot has no room for.
    /// </summary>
    public IReadOnlyList<int> OverflowSlots(byte tabType) => _overflowSlots.TryGetValue(tabType, out var s) ? s : [];

    /// <summary>Slots available to <see cref="AccountStash.AddStacked"/> when an item belongs in this tab but lacks a
    /// dedicated slot: its <see cref="OverflowSlots"/> (Currency/Essence/Delirium) or Ultimatum's GenericSlot.</summary>
    public IReadOnlyList<int> OverflowFallbackSlots(byte tabType) =>
        _sharedVisibleSlots.TryGetValue(tabType, out var shared) && shared.Count > 0 ? shared
        : _overflowSlots.TryGetValue(tabType, out var s) && s.Count > 0 ? s
        : tabType == Ultimatum && _anySlots.TryGetValue(tabType, out var any) ? [.. any.Order()] : [];

    public bool IsOverflowSlot(byte tabType, int x, int y) => y == 0 && _overflowSlots.TryGetValue(tabType, out var s) && s.Contains(x);

    /// <summary>False without the tables: then every tab holds anything (there is nothing to check against).</summary>
    public bool Loaded { get; private set; }

    /// <summary>Normal, premium, trade, quad (and PC-bang premium) tabs: a grid that holds any item.</summary>
    public static bool IsGrid(byte tabType) => tabType is 0 or 1 or 2 or 7 or 10;

    /// <summary>
    /// Tab types whose page the client lays out its own way, which the Gateway doesn't know yet: items saved there are
    /// not shown, so these tabs take nothing. The map tab: the 3.29 client lists maps by tier, not at grid cells (two Beach
    /// Maps at (0, 0) and (0, 1) were saved but not shown, live 2026-10-20). Unique parents hold no direct items:
    /// AccountStash routes them to hidden category inventories using UniqueStashLayout. BreachStashTabLayout has 0 rows
    /// in 3.29.3c (legacy splinters/breachstones removed; BreachStashTabSubStashGroup defines 4 Wombgift sub-stashes
    /// 0x01/0x11/0x21/0x31, while Wombgift storage uses BrequelStorage1 row 101).
    /// </summary>
    public static bool NotShown(byte tabType) => tabType is Map or Unique or Breach;

    /// <summary>Whether this item type is a quest item (QuestItem class or Quest component) that cannot be stashed.</summary>
    public bool IsQuestItem(uint itemType) => _questItems.Contains(itemType);

    static readonly int[] NoAffinities = [];

    /// <summary>The <c>StashTabAffinityId</c> rows that apply to <paramref name="itemType"/>, or empty when none.</summary>
    public IReadOnlyCollection<int> AffinitiesOf(uint itemType) =>
        _affinities.TryGetValue(itemType, out var affinities) ? affinities : NoAffinities;

    public bool Holds(byte tabType, uint itemType) =>
        !_questItems.Contains(itemType) && !NotShown(tabType) && (IsGrid(tabType) || !Loaded
            || (_affinities.TryGetValue(itemType, out var a) && a.Any(x => _heldBy.TryGetValue(x, out var t) && t.Contains(tabType))));

    /// <summary>Whether the tab type gives each item type its own slot.</summary>
    public bool Slotted(byte tabType) => _slots.ContainsKey(tabType);

    /// <summary>The item types that have a slot of their own in a slotted tab type, with their slot (empty for other types).</summary>
    public IReadOnlyDictionary<uint, int> Slots(byte tabType) => _slots.TryGetValue(tabType, out var s) ? s : NoSlots;

    static readonly Dictionary<uint, int> NoSlots = [];

    /// <summary>The item type's slot in a slotted tab type, or null.</summary>
    public int? SlotOf(byte tabType, uint itemType) =>
        _slots.TryGetValue(tabType, out var s) && s.TryGetValue(itemType, out int slot) ? slot : null;

    /// <summary>How many of the item type one cell of the tab holds, or null for the item's own stack size.</summary>
    public ushort? MaxStack(byte tabType, uint itemType)
    {
        if (!Slotted(tabType)) return null;
        ushort limit = tabType is Currency or Ultimatum or Delirium && _currencyTabStack.TryGetValue(itemType, out var n) ? n : SlotStack;
        return GameEvents.StashStackLimit.Any ? GameEvents.WithStashStackLimit(tabType, itemType, limit) : limit;
    }

    public static StashRules Load(string folder, IReadOnlyList<ItemCatalog.BaseType> rows)
    {
        var rules = new StashRules { Uniques = UniqueStashLayout.Load(folder) };
        string[] needed = ["StashTabAffinities", "StashTabAffinityByBaseItemType", "StashtabAffinityByItemClassCategory", "ItemClasses",
            "CurrencyStashTabLayout", "EssenceStashTabLayout", "FragmentStashTabLayout", "DelveStashTabLayout", "BlightStashTabLayout",
            "DeliriumStashTabLayout", "MetamorphosisStashTabLayout", "DivinationCardStashTabLayout", "Mods"];
        foreach (var r in rows)
            if (r.Class == "QuestItem" || r.Components.Contains("Quest"))
                rules._questItems.Add(r.Hash);
        if (rows.Count == 0 || needed.Any(n => !ClientTables.Has(n))) return rules;
        var byId = rows.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First().Hash);
        uint? HashOfRow(int row) => row >= 0 && row < rows.Count ? rows[row].Hash : null;
        void Give(uint hash, int affinity) => (rules._affinities.TryGetValue(hash, out var s) ? s : rules._affinities[hash] = []).Add(affinity);

        if (ClientTables.Has("CurrencyItems"))
            foreach (var r in ClientTables.Table("CurrencyItems"))
                if (r.IntOrNull("BaseItemTypesKey") is int b && HashOfRow(b) is uint hash
                    && r.IntOrNull("CurrencyTab_StackSize") is int size && size is > 0 and <= ushort.MaxValue)
                    rules._currencyTabStack[hash] = (ushort)size;

        if (ClientTables.Has("MapKeys"))
        {
            foreach (var r in ClientTables.Table("MapKeys"))
                if (r.IntOrNull("BaseItemType") is int b && HashOfRow(b) is uint hash && r.IntOrNull("MapTier") is int tier)
                {
                    rules._mapTiers.TryAdd(hash, tier);
                    // A base the client gives the map tab pages to, in tier order (its page keys use its HASH32).
                    if (!rules._mapBases.Contains(hash)) rules._mapBases.Add(hash);
                }
            rules._mapBases.Sort((a, b) => rules._mapTiers[a].CompareTo(rules._mapTiers[b]));
        }

        // The map tab's other group 0 bases: the four special maps of MapStashSpecialSubStashGroup (a "Key" row each).
        if (ClientTables.Has("MapStashSpecialSubStashGroup"))
            foreach (var r in ClientTables.Table("MapStashSpecialSubStashGroup"))
                if (r.IntOrNull("BaseItemTypes") is int b && HashOfRow(b) is uint hash && !rules._mapBases.Contains(hash))
                    rules._mapBases.Add(hash);

        // A guardian map names its guardian in a modifier, not in its base type: MapConquerorContainsBossN (a conqueror,
        // group 2) and MapElderContainsBossN (an elder guardian, group 3), both numbered 1 to 4 (#382).
        foreach (var r in ClientTables.Table("Mods"))
        {
            if (r.TextOrNull("Id") is not string modId) continue;
            if ((modId == "InfectedMap" || modId.StartsWith("UberInfectedMap", StringComparison.Ordinal)) && r.IntOrNull("HASH16") is int blighted)
                rules._blightedMapMods.Add((ushort)blighted);
            if (modId == "AfflictionMapDeliriumStacks" && r.IntOrNull("HASH16") is int delirious)
                rules._deliriousMapMods.Add((ushort)delirious);
            int group = 0, digitIndex = 0;
            if (modId.StartsWith("MapConquerorContainsBoss", StringComparison.Ordinal))
            {
                group = 2;
                digitIndex = "MapConquerorContainsBoss".Length;
            }
            else if (modId.StartsWith("MapElderContainsBoss", StringComparison.Ordinal))
            {
                group = 3;
                digitIndex = "MapElderContainsBoss".Length;
            }
            if (group == 0 || modId.Length <= digitIndex) continue;
            int guardian = modId[digitIndex] - '0';
            if (guardian is < 1 or > 9 || guardian > AccountStash.SpecialGroups) continue;
            if (r.IntOrNull("HASH16") is int hash16)
                rules._guardianMods[(ushort)hash16] = (group, guardian);
        }

        // The legendary maps: one page each, keyed by MapStashUniqueMapInfo.HASH16. Rows for a drop-disabled unique, and
        // repeats of a unique already listed, are not among the keys the client expects (23 of the 33 rows).
        if (ClientTables.Has("MapStashUniqueMapInfo") && ClientTables.Has("UniqueMaps"))
        {
            var names = new List<string?>();
            var disabled = new HashSet<string?>();
            foreach (var r in ClientTables.Table("UniqueMaps"))
            {
                string? name = r.TextOrNull("Name");
                names.Add(name);
                if (r.BoolOrNull("IsDropDisabled") == true) disabled.Add(name);
            }
            var seen = new HashSet<string?>();
            foreach (var r in ClientTables.Table("MapStashUniqueMapInfo"))
            {
                int row = r.Int("UniqueMap");
                string? name = row >= 0 && row < names.Count ? names[row] : null;
                if (name is not null && disabled.Contains(name)) continue;
                if (!seen.Add(name)) continue;
                if (r.IntOrNull("HASH16") is int hash16 && hash16 > 0)
                    rules._legendaryMaps.Add((uint)hash16);
            }
        }

        foreach (var r in ClientTables.Table("StashTabAffinities"))
            rules._heldBy[r.Int("Id")] = [.. r.Ints("__col2").Select(t => (byte)t)];
        foreach (var r in ClientTables.Table("StashTabAffinityByBaseItemType"))
            if (HashOfRow(r.Int("BaseItemType")) is uint hash)
                foreach (int a in r.Ints("StashTabAffinityId")) Give(hash, a);

        // By the item's class category. Maps (category Map) are not in the table, only map keys: the map tab holds both.
        var byCategory = new Dictionary<int, int> { [25] = Maps };
        foreach (var r in ClientTables.Table("StashtabAffinityByItemClassCategory"))
            byCategory[r.Int("ItemClassCategory")] = r.Int("StashTabAffinityId");
        var categoryOfClass = new Dictionary<string, int>();
        foreach (var r in ClientTables.Table("ItemClasses"))
            if (r.IntOrNull("ItemClassCategory") is int c) categoryOfClass[r.Text("Id") ?? ""] = c;
        foreach (var t in rows)
            if (categoryOfClass.TryGetValue(t.Class, out int category) && byCategory.TryGetValue(category, out int affinity)) Give(t.Hash, affinity);

        // The slotted tabs: each layout row's item type (its Id, a currency slot's StoredItem, a fragment slot's StoredItems rows) has that slot.
        void Layout(string table, byte tabType, int affinity)
        {
            var slots = rules._slots[tabType] = [];
            var spare = new List<(int Y, int X, int Slot)>();
            foreach (var r in ClientTables.Table(table))
            {
                int slot = r.Int("FirstSlotIndex");
                // Fragment slots address an inventory row as well as a column. Later pages reuse columns 0..254.
                if (tabType == Fragment) slot += (r.IntOrNull("Subtab") ?? 0) * AccountStash.Types[Fragment].Width;
                string id = r.Text("Id") ?? "";
                if (id is "CraftingSlot" or "CraftingItem" || (tabType is Delve or Ultimatum && id.StartsWith("GenericSlot", StringComparison.Ordinal)))
                {
                    (rules._anySlots.TryGetValue(tabType, out var any) ? any : rules._anySlots[tabType] = []).Add(slot);
                    continue;
                }
                if (id.StartsWith("CraftingInput", StringComparison.Ordinal))
                {
                    (rules._inputSlots.TryGetValue(tabType, out var inputs) ? inputs : rules._inputSlots[tabType] = []).Add(slot);
                    if (id == "CraftingInputCorrupt") rules._corruptInput[tabType] = slot;
                    continue;
                }
                if (id is "BlightedMapSlots" or "DeliriousMapsSlots")
                {
                    var maps = rules._mapSlots.TryGetValue(tabType, out var m) ? m : rules._mapSlots[tabType] = [];
                    for (int i = 0; i < (r.IntOrNull("Width") ?? 1); i++) maps.Add(slot + i);
                    continue;
                }
                int width = r.IntOrNull("Width") ?? 1, height = r.IntOrNull("Height") ?? 1;
                // A run of Width slots for a few item types, each where dropped (the fragment tab's Eldritch page).
                if (tabType == Fragment && width > 1 && height == 1 && r.Ints("StoredItems").Select(HashOfRow).OfType<uint>().ToHashSet() is { Count: > 0 } areaTypes)
                {
                    int perRow = AccountStash.Types[Fragment].Width;
                    (rules._typeAreas.TryGetValue(tabType, out var areas) ? areas : rules._typeAreas[tabType] = [])
                        .Add((areaTypes, slot % perRow, slot / perRow, Math.Min(width, perRow - slot % perRow)));
                    foreach (uint hash in areaTypes) Give(hash, affinity);
                    continue;
                }
                if (tabType == Ultimatum && (width > 1 || height > 1) && r.IntOrNull("StoredItem") is int regionRow && HashOfRow(regionRow) is uint regionItem)
                {
                    rules._trialAreas[tabType] = (regionItem, slot, width, height);
                    Give(regionItem, affinity);
                    continue;
                }
                if (id.StartsWith("Generic", StringComparison.Ordinal) && r.Has("XOffset") && r.Has("YOffset"))
                {
                    spare.Add((r.Int("YOffset"), r.Int("XOffset"), slot));
                    continue;
                }
                var types = new List<uint>();
                // Prefer StoredItem(s) over Id: CurrencyStashTabLayout (Eldritch Embers/Ichors), MetamorphosisStashTabLayout
                // (rows 0-4) and FragmentStashTabLayout (ScarabBeyond2 and 3, slots 238 and 239, crosswise) have mismatched
                // Id vs StoredItem(s), and StoredItem(s) names the item shown in that slot.
                foreach (int s in r.Ints("StoredItems")) if (HashOfRow(s) is uint h) types.Add(h);
                if (r.IntOrNull("StoredItem") is int one && HashOfRow(one) is uint item)
                    types.Add(item);
                else if (types.Count == 0 && byId.TryGetValue(r.Text("Id") ?? "", out uint own))
                    types.Add(own);
                foreach (uint hash in types)
                {
                    slots.TryAdd(hash, slot);
                    Give(hash, affinity);
                }
            }
            // Screen order: rows by YOffset (the two rows are 680 and 770, the cells of a row within a few pixels), then X.
            if (spare.Count > 0)
                rules._overflowSlots[tabType] = [.. spare.OrderBy(s => s.Y / 40).ThenBy(s => s.X).Select(s => s.Slot)];
        }
        Layout("CurrencyStashTabLayout", Currency, CurrencyItems);
        Layout("EssenceStashTabLayout", Essence, Essences);
        Layout("FragmentStashTabLayout", Fragment, Fragments);
        Layout("DelveStashTabLayout", Delve, DelveItems);
        Layout("BlightStashTabLayout", Blight, BlightItems);
        Layout("MetamorphosisStashTabLayout", Ultimatum, UltimatumItems);
        foreach (string extraCatalyst in (string[])["Metadata/Items/Currency/CurrencyJewelleryQualityPrefix", "Metadata/Items/Currency/CurrencyJewelleryQualitySuffix"])
            if (byId.TryGetValue(extraCatalyst, out uint catHash)) Give(catHash, UltimatumItems);
        Layout("DeliriumStashTabLayout", Delirium, DeliriumItems);
        // Divination cards: the table lists the cards in order, without slot numbers; a card's slot is its row.
        // Only rows the client actually draws are dedicated slots: a row with IsInGame or IsEnabled clear is a
        // hidden slot (Luck of the Vaal is row 154, IsInGame=0 in 3.29.3c). Those cards still belong in the tab:
        // they borrow the first free visible slot instead of being stored at an undrawn coordinate.
        var cards = rules._slots[Divination] = [];
        var drawnCards = new List<int>();
        foreach (var r in ClientTables.Table("DivinationCardStashTabLayout"))
            if (r.IntOrNull("StoredItem") is int c && HashOfRow(c) is uint card)
            {
                Give(card, DivinationCards);
                if (r.BoolOrNull("IsInGame") == true && r.BoolOrNull("IsEnabled") == true)
                {
                    cards.TryAdd(card, r.Index);
                    drawnCards.Add(r.Index);
                }
            }
        drawnCards.Sort();
        rules._sharedVisibleSlots[Divination] = drawnCards;

        if (ClientTables.Has("BlightCraftingItems"))
            foreach (var r in ClientTables.Table("BlightCraftingItems"))
                if (r.IntOrNull("Oil") is int oil && HashOfRow(oil) is uint hash && r.IntOrNull("UseType") is int use)
                    rules._oilUse.TryAdd(hash, use);

        rules.Loaded = true;
        return rules;
    }

    /// <summary>Rules from given data (tests).</summary>
    public static StashRules For(Dictionary<uint, HashSet<int>> affinities, Dictionary<int, HashSet<byte>> heldBy,
        Dictionary<byte, Dictionary<uint, int>> slots, Dictionary<uint, ushort>? currencyTabStack = null,
        Dictionary<byte, HashSet<int>>? anySlots = null, Dictionary<byte, List<int>>? overflowSlots = null)
    {
        var rules = new StashRules { Loaded = true };
        foreach (var (k, v) in affinities) rules._affinities[k] = v;
        foreach (var (k, v) in heldBy) rules._heldBy[k] = v;
        foreach (var (k, v) in slots) rules._slots[k] = v;
        foreach (var (k, v) in currencyTabStack ?? []) rules._currencyTabStack[k] = v;
        foreach (var (k, v) in anySlots ?? []) rules._anySlots[k] = v;
        foreach (var (k, v) in overflowSlots ?? []) rules._overflowSlots[k] = v;
        return rules;
    }
}
