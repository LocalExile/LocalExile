using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Storage;

namespace GameServer.Modules.Blight;

/// <summary>
/// Blight oil anoint crafting (<c>BlightCraftingRecipes</c>, <c>BlightCraftingResults</c>, <c>BlightCraftingItems</c>,
/// <c>BlightCraftingUniques</c>, <c>BlightCraftingTypes</c>) for both Sister Cassia's <c>BlightCraftingWindow</c>
/// (S→C 0x7b kind 0x28, C→S 0x00f4 quick-move, C→S 0x026b with target 0) and the Blight stash tab (C→S 0x026b with
/// the tab's inventory id).
/// </summary>
public static class BlightAnointing
{
    public const string WindowOwner = "blight-anoint";

    /// <summary><c>Inventories.dat</c> rows for Cassia's anoint window: 36 = 4×1 oil inputs, 37 = 2×4 target item.</summary>
    public const byte InputRow = 36, ItemRow = 37;

    /// <summary><c>BlightStashTabLayout</c> slots for the Blight stash tab's anointing area.</summary>
    const int StashTargetSlot = 13, StashCorruptSlot = 78;
    static readonly int[] StashNormalSlots = [15, 16, 17];
    static readonly int[] StashAllInputSlots = [15, 16, 17, 78];

    public readonly record struct OilInfo(int Row, uint TypeHash, int Tier, int UseType, string NameShort);
    public readonly record struct RecipeResult(int RecipeRow, int? ModRow, ushort? PassiveGraphId);

    static Dictionary<uint, OilInfo> _oilsByHash = [];
    static HashSet<uint> _blightUniqueWords = [];
    static HashSet<string> _blightUniqueNames = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<(int TypeRow, string OilKey), RecipeResult> _recipes = [];
    static Dictionary<ushort, int> _blightedMapCaps = [];
    static HashSet<ushort> _mapAnointModHashes = [];
    static int _uniqueOrAmuletType = 0, _ringType = 1, _infectedMapType = 2;

    /// <summary>Loads all Blight crafting tables once at module startup (zero lazy hot-path loading).</summary>
    public static void LoadData()
    {
        var baseHashes = new Dictionary<int, uint>();
        foreach (var r in ClientTables.TableOrEmpty("BaseItemTypes"))
            baseHashes[r.Index] = r.UInt("HASH32");

        var oils = new Dictionary<uint, OilInfo>();
        foreach (var r in ClientTables.TableOrEmpty("BlightCraftingItems"))
        {
            int baseRow = r.Int("Oil");
            if (!baseHashes.TryGetValue(baseRow, out uint hash) || hash == 0) continue;
            oils[hash] = new(r.Index, hash, r.Int("Tier"), r.Int("UseType"), r.Text("NameShort") ?? "");
        }
        _oilsByHash = oils;

        var wordByRow = new Dictionary<int, (uint Hash, string Text)>();
        foreach (var r in ClientTables.TableOrEmpty("Words"))
            wordByRow[r.Index] = (r.UInt("HASH32"), r.Text("Text") ?? "");

        var uniqueWords = new HashSet<uint>();
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ClientTables.TableOrEmpty("BlightCraftingUniques"))
        {
            if (!wordByRow.TryGetValue(r.Int("WordsKey"), out var word)) continue;
            if (word.Hash != 0) uniqueWords.Add(word.Hash);
            if (word.Text.Length > 0) uniqueNames.Add(word.Text);
        }
        _blightUniqueWords = uniqueWords;
        _blightUniqueNames = uniqueNames;

        int uniqueOrAmulet = 0, ring = 1, infectedMap = 2;
        foreach (var r in ClientTables.TableOrEmpty("BlightCraftingTypes"))
        {
            switch (r.Text("Id"))
            {
                case "UniqueOrAmulet": uniqueOrAmulet = r.Index; break;
                case "Ring": ring = r.Index; break;
                case "InfectedMap": infectedMap = r.Index; break;
            }
        }
        _uniqueOrAmuletType = uniqueOrAmulet;
        _ringType = ring;
        _infectedMapType = infectedMap;

        var passiveGraphByRow = new Dictionary<int, ushort>();
        foreach (var r in ClientTables.TableOrEmpty("PassiveSkills"))
        {
            int g = r.Int("PassiveSkillGraphId");
            if (g is > 0 and <= ushort.MaxValue) passiveGraphByRow[r.Index] = (ushort)g;
        }

        var results = new Dictionary<int, (int? ModRow, ushort? PassiveGraphId)>();
        foreach (var r in ClientTables.TableOrEmpty("BlightCraftingResults"))
        {
            int? modRow = r.IntOrNull("Mod");
            ushort? graphId = r.IntOrNull("PassiveSkill") is int pRow && passiveGraphByRow.TryGetValue(pRow, out ushort g)
                ? g : null;
            results[r.Index] = (modRow, graphId);
        }

        var modHashByRow = new Dictionary<int, ushort>();
        var blightedCaps = new Dictionary<ushort, int>();
        foreach (var r in ClientTables.TableOrEmpty("Mods"))
        {
            ushort hash = (ushort)r.Int("HASH16");
            modHashByRow[r.Index] = hash;
            switch (r.Text("Id"))
            {
                case "InfectedMap": blightedCaps[hash] = 3; break;
                case "UberInfectedMap__": blightedCaps[hash] = 9; break;
            }
        }
        _blightedMapCaps = blightedCaps;

        var recipes = new Dictionary<(int, string), RecipeResult>();
        var mapAnointHashes = new HashSet<ushort>();
        foreach (var r in ClientTables.TableOrEmpty("BlightCraftingRecipes"))
        {
            int typeRow = r.Int("BlightCraftingTypesKey");
            int resultRow = r.Int("BlightCraftingResultsKey");
            if (!results.TryGetValue(resultRow, out var res)) continue;
            int[] oilRows = r.Ints("BlightCraftingItemsKeys");
            Array.Sort(oilRows);
            string key = string.Join(',', oilRows);
            recipes[(typeRow, key)] = new(r.Index, res.ModRow, res.PassiveGraphId);
            if (typeRow == infectedMap && res.ModRow is int mRow && modHashByRow.TryGetValue(mRow, out ushort mHash))
                mapAnointHashes.Add(mHash);
        }
        _recipes = recipes;
        _mapAnointModHashes = mapAnointHashes;
    }

    /// <summary>Looks up a Blight oil by its <c>BaseItemTypes.HASH32</c>.</summary>
    public static bool TryGetOil(uint typeHash, out OilInfo oil) => _oilsByHash.TryGetValue(typeHash, out oil);

    /// <summary>Resolves the <see cref="RecipeResult"/> for a crafting type and unordered oil rows.</summary>
    public static bool TryFindRecipe(int typeRow, IReadOnlyList<int> oilRows, out RecipeResult result)
    {
        int[] sorted = [.. oilRows];
        Array.Sort(sorted);
        return _recipes.TryGetValue((typeRow, string.Join(',', sorted)), out result);
    }

    /// <summary>Pure Blight oil anoint crafting rule: validates target item eligibility, Corrupted/Mirrored special
    /// oil requirements, oil recipe matching, multi-enchant capacity (Cowl 2, Stranglegrasp 4) and Blighted/Blight-ravaged
    /// map limits (3/9 mods, max 3 per type). Returns the modified item on success without mutating inputs.</summary>
    public static bool TryCraft(Item target, IReadOnlyList<Item> inputOils, ItemCatalog items, Random rng,
        out Item? crafted, out string? error)
    {
        crafted = null;
        error = null;
        if (!target.Identified)
        {
            error = "Unidentified items cannot be anointed.";
            return false;
        }
        if (items.ByHash(target.TypeHash) is not { } baseType)
        {
            error = "This item cannot be anointed.";
            return false;
        }

        int typeRow;
        int mapCap = 0;
        if (IsUniqueOrAmulet(target, baseType, items.Mods))
            typeRow = _uniqueOrAmuletType;
        else if (baseType.Class == "Ring")
            typeRow = _ringType;
        else if (baseType.Class == "Map" && (mapCap = BlightedMapCap(target)) > 0)
            typeRow = _infectedMapType;
        else
        {
            error = "This item cannot be anointed.";
            return false;
        }

        var normalOilRows = new List<int>(inputOils.Count);
        int taintedCount = 0, reflectiveCount = 0;
        foreach (var oilItem in inputOils)
        {
            if (!_oilsByHash.TryGetValue(oilItem.TypeHash, out var oil))
            {
                error = "Invalid oil.";
                return false;
            }
            switch (oil.UseType)
            {
                case 0: normalOilRows.Add(oil.Row); break;
                case 1: taintedCount++; break;
                case 2: reflectiveCount++; break;
                default:
                    error = "Invalid oil.";
                    return false;
            }
        }

        // Retail Corrupted / Mirrored gating (ClientStrings BlightAnointError*):
        if (target.Mirrored)
        {
            if (reflectiveCount != 1 || taintedCount != 0)
            {
                error = "This Mirrored item requires a Reflective Oil to anoint.";
                return false;
            }
        }
        else if (target.Corrupted)
        {
            if (reflectiveCount > 0)
            {
                error = "Reflective Oil can only be used on a Mirrored item.";
                return false;
            }
            if (taintedCount != 1)
            {
                error = "This Corrupted item requires a Tainted Oil to anoint.";
                return false;
            }
        }
        else
        {
            if (taintedCount > 0)
            {
                error = "Tainted Oil can only be used on a Corrupted item.";
                return false;
            }
            if (reflectiveCount > 0)
            {
                error = "Reflective Oil can only be used on a Mirrored item.";
                return false;
            }
        }

        if (typeRow == _infectedMapType)
            return TryCraftMap(target, normalOilRows, mapCap, items.Mods, rng, out crafted, out error);

        int required = typeRow == _ringType ? 2 : 3;
        if (normalOilRows.Count < required)
        {
            error = "This item requires more oils to be anointed.";
            return false;
        }
        if (normalOilRows.Count > required)
        {
            error = "This item requires fewer oils to be anointed.";
            return false;
        }
        if (!TryFindRecipe(typeRow, normalOilRows, out var recipe))
        {
            error = "This combination of oils has no result.";
            return false;
        }

        return typeRow == _uniqueOrAmuletType
            ? TryApplyPassiveEnchant(target, recipe, items.Mods, rng, out crafted, out error)
            : TryApplyModEnchant(target, recipe, items.Mods, rng, out crafted, out error);
    }

    static bool IsUniqueOrAmulet(Item item, ItemCatalog.BaseType baseType, ModCatalog mods)
    {
        if (baseType.Class == "Amulet") return true;
        if (item.Rarity == ItemRarity.Unique)
        {
            if (item.NameWords.Any(_blightUniqueWords.Contains)) return true;
            if (item.CustomName is { Length: > 0 } name && _blightUniqueNames.Contains(name)) return true;
        }
        return ItemAnoints.HasCanBeAnointed(item, mods);
    }

    static int BlightedMapCap(Item item)
    {
        int cap = 0;
        foreach (var mod in item.Mods)
            if (_blightedMapCaps.TryGetValue(mod.Hash, out int c) && c > cap) cap = c;
        return cap;
    }

    static bool TryApplyPassiveEnchant(Item target, RecipeResult recipe, ModCatalog mods, Random rng,
        out Item? crafted, out string? error)
    {
        crafted = null;
        error = null;
        if (recipe.PassiveGraphId is not ushort graphId)
        {
            error = "This combination of oils has no result.";
            return false;
        }

        int maxAnoints = Math.Clamp(1 + ItemAnoints.AdditionalEnchantments(target, mods), 1, ItemAnoints.GrantedPassiveModIds.Length);
        var modList = new List<ItemMod>(target.Mods);

        if (maxAnoints == 1)
        {
            if (mods.ById(ItemAnoints.GrantedPassiveModIds[0]) is not { } grantedMod)
            {
                error = "Anoint modifier missing from game data.";
                return false;
            }
            modList.RemoveAll(m => m.Section == ModSection.Enchant);
            modList.Add(new ItemMod(ModSection.Enchant, grantedMod.Hash, [(int)graphId]));
            crafted = target with { Mods = modList };
            return true;
        }

        // Multi-anoint items (Cowl = 2, Stranglegrasp = 4): prevent duplicate notable on the same item; append into
        // an unused GrantedPassive{1..5} slot while below cap, or replace a random existing enchantment once full.
        if (ItemAnoints.Read(target, mods).Contains(graphId))
        {
            error = "This item already allocates that passive skill.";
            return false;
        }

        var enchantIndices = new List<int>();
        for (int i = 0; i < modList.Count; i++)
            if (modList[i].Section == ModSection.Enchant) enchantIndices.Add(i);

        int? replaceIndex = enchantIndices.Count >= maxAnoints
            ? enchantIndices[rng.Next(enchantIndices.Count)] : null;

        var usedHashes = new HashSet<ushort>();
        for (int i = 0; i < modList.Count; i++)
            if (i != replaceIndex) usedHashes.Add(modList[i].Hash);

        ModCatalog.Mod? slotMod = null;
        foreach (string modId in ItemAnoints.GrantedPassiveModIds)
        {
            if (mods.ById(modId) is { } candidate && !usedHashes.Contains(candidate.Hash))
            {
                slotMod = candidate;
                break;
            }
        }
        if (slotMod is null)
        {
            error = "No free enchantment slot available on this item.";
            return false;
        }

        var newMod = new ItemMod(ModSection.Enchant, slotMod.Hash, [(int)graphId]);
        if (replaceIndex is int idx) modList[idx] = newMod;
        else modList.Add(newMod);
        crafted = target with { Mods = modList };
        return true;
    }

    static bool TryApplyModEnchant(Item target, RecipeResult recipe, ModCatalog mods, Random rng,
        out Item? crafted, out string? error)
    {
        crafted = null;
        error = null;
        if (recipe.ModRow is not int modRow || mods.Row(modRow) is not { } mod)
        {
            error = "This combination of oils has no result.";
            return false;
        }

        int maxEnchants = Math.Clamp(1 + ItemAnoints.AdditionalEnchantments(target, mods), 1, 5);
        var modList = new List<ItemMod>(target.Mods);
        var rolled = mod.Roll(ModSection.Enchant, rng);

        if (maxEnchants == 1)
        {
            modList.RemoveAll(m => m.Section == ModSection.Enchant);
            modList.Add(rolled);
        }
        else
        {
            var enchantIndices = new List<int>();
            for (int i = 0; i < modList.Count; i++)
                if (modList[i].Section == ModSection.Enchant) enchantIndices.Add(i);
            if (enchantIndices.Count >= maxEnchants)
                modList[enchantIndices[rng.Next(enchantIndices.Count)]] = rolled;
            else
                modList.Add(rolled);
        }

        crafted = target with { Mods = modList };
        return true;
    }

    static bool TryCraftMap(Item target, List<int> normalOilRows, int mapCap, ModCatalog mods, Random rng,
        out Item? crafted, out string? error)
    {
        crafted = null;
        error = null;
        if (normalOilRows.Count == 0)
        {
            error = "This item requires more oils to be anointed.";
            return false;
        }
        if (normalOilRows.Count > 3)
        {
            error = "This item requires fewer oils to be anointed.";
            return false;
        }

        var toAdd = new List<ModCatalog.Mod>(normalOilRows.Count);
        foreach (int oilRow in normalOilRows)
        {
            if (!TryFindRecipe(_infectedMapType, [oilRow], out var recipe)
                || recipe.ModRow is not int modRow
                || mods.Row(modRow) is not { } mod)
            {
                error = "This combination of oils has no result.";
                return false;
            }
            toAdd.Add(mod);
        }

        int existingTotal = 0;
        var countsByHash = new Dictionary<ushort, int>();
        foreach (var mod in target.Mods)
        {
            if (mod.Section == ModSection.Enchant && _mapAnointModHashes.Contains(mod.Hash))
            {
                existingTotal++;
                countsByHash[mod.Hash] = countsByHash.GetValueOrDefault(mod.Hash) + 1;
            }
        }
        if (existingTotal + toAdd.Count > mapCap)
        {
            error = mapCap <= 3
                ? "A Blighted Map cannot have more than 3 Blight modifiers."
                : "A Blight-ravaged Map cannot have more than 9 Blight modifiers.";
            return false;
        }
        foreach (var mod in toAdd)
        {
            int next = countsByHash.GetValueOrDefault(mod.Hash) + 1;
            if (next > 3)
            {
                error = "A Blight-ravaged Map cannot have more than 3 of the same Blight modifier.";
                return false;
            }
            countsByHash[mod.Hash] = next;
        }

        var modList = new List<ItemMod>(target.Mods.Count + toAdd.Count);
        modList.AddRange(target.Mods);
        foreach (var mod in toAdd) modList.Add(mod.Roll(ModSection.Enchant, rng));
        crafted = target with { Mods = modList };
        return true;
    }

    /// <summary>Opens Cassia's <c>BlightCraftingWindow</c> (S→C 0x7b kind 0x28) when the player picks "Anoint Items".</summary>
    public static async Task<bool> OnNpcOption(NpcOption talk)
    {
        if (!talk.Script.Contains("BlightCraftingWindow", StringComparison.Ordinal)) return false;
        var world = WorldOf(talk.Player);
        await world.NpcClose("0x0084 close NPC dialogue for BlightCraftingWindow");
        await world.OpenWindow(WindowOwner, InstanceBlight.CraftingWindowUi, "0x007b open BlightCraftingWindow");
        return true;
    }

    static bool CanAnointInteract(Player player) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.Trade is null && player.Sale is null;

    /// <summary>Handles C→S 0x00f4: Ctrl + click between main/expanded inventory and Cassia's anoint window
    /// (<see cref="InputRow"/> row 36 and <see cref="ItemRow"/> row 37).</summary>
    public static async Task<bool> HandleQuickMove(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceBlight.AnointMoveLength) return false;
        if (WorldOf(player).OpenWindowOwner != WindowOwner) return false;
        if (!CanAnointInteract(player)) return true;
        var move = InstanceBlight.ReadAnointMove(bytes);
        var items = ItemsOf(player);

        if (move.IsItemSlot)
        {
            if (ItemMoves.MoveToSlot(items, ItemRow, move.ItemId, move.IntoWindow, ShapeOf) is { } moved)
            {
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
                    items.NextRevision(moved.From), [move.ItemId], []),
                    $"0x00f4 Blight item leaves row {moved.From}");
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
                    items.NextRevision(moved.To), [], [moved.Placed]),
                    $"0x00f4 Blight item into row {moved.To}");
            }
            return true;
        }

        if (move.IntoWindow)
        {
            var result = Saves.Atomically<(byte FromRow, uint RemovedId, InventoryItem? Left, InventoryItem Placed)?>(() =>
            {
                if (items.RowOf(move.ItemId) is not byte src
                    || src is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return null;
                if (items.Items(src).FirstOrDefault(i => i.Id == move.ItemId) is not { } oilItem) return null;
                if (!TryGetOil(oilItem.Item.TypeHash, out var oil)) return null;

                var existingInputs = items.Items(InputRow);
                byte? targetX = null;
                if (oil.UseType == 0)
                {
                    for (byte x = 0; x < 3; x++)
                        if (!existingInputs.Any(i => i.X == x && i.Y == 0)) { targetX = x; break; }
                }
                else if (oil.UseType is 1 or 2)
                {
                    if (!existingInputs.Any(i => i.X == 3 && i.Y == 0)) targetX = 3;
                }
                if (targetX is not byte cellX) return null;

                InventoryItem? left = null;
                if (oilItem.Item.StackSize > 1)
                {
                    left = items.Change(src, move.ItemId, it => it with { StackSize = (ushort)(it.StackSize - 1) });
                    if (left is null) return null;
                }
                else if (items.Remove(src, move.ItemId) is null) return null;

                var placed = items.Add(InputRow, cellX, 0, oilItem.Item with { StackSize = 1 });
                return ((byte FromRow, uint RemovedId, InventoryItem? Left, InventoryItem Placed)?)(src, move.ItemId, left, placed);
            });

            if (result is { } moved)
            {
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.FromRow),
                    items.NextRevision(moved.FromRow), [moved.RemovedId], moved.Left is { } l ? [l] : []),
                    $"0x00f4 Blight oil leaves row {moved.FromRow}");
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(InputRow),
                    items.NextRevision(InputRow), [], [moved.Placed]),
                    $"0x00f4 Blight oil into row {InputRow} cell ({moved.Placed.X}, 0)");
            }
            return true;
        }

        // Ctrl + click oil out of row 36 back into main inventory (stack onto existing stack first, else free cell).
        var takenOut = Saves.Atomically<(uint RemovedId, InventoryItem? Changed, InventoryItem? Added)?>(() =>
        {
            if (items.RowOf(move.ItemId) != InputRow
                || items.Items(InputRow).FirstOrDefault(i => i.Id == move.ItemId) is not { } oilItem
                || ShapeOf(oilItem.Item) is not { } shape) return null;
            ushort maxStack = Math.Max((ushort)1, shape.MaxStack);
            if (maxStack > 1)
            {
                var stack = items.Items(PlayerInventories.MainInventory).FirstOrDefault(i =>
                    items.RowOf(i.Id) == PlayerInventories.MainInventory && i.Item.TypeHash == oilItem.Item.TypeHash
                    && i.Item.StackSize + oilItem.Item.StackSize <= maxStack);
                if (stack is not null)
                {
                    var merged = items.Change(PlayerInventories.MainInventory, stack.Id,
                        it => it with { StackSize = (ushort)(it.StackSize + oilItem.Item.StackSize) });
                    if (merged is null) return null;
                    if (items.Remove(InputRow, move.ItemId) is null)
                        throw new InvalidOperationException($"Blight anoint quick-move refused to remove oil {move.ItemId}");
                    return ((uint RemovedId, InventoryItem? Changed, InventoryItem? Added)?)(move.ItemId, merged, null);
                }
            }
            if (items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf) is not var (fx, fy))
                return null;
            if (items.Remove(InputRow, move.ItemId) is not { } taken) return null;
            var added = items.Put(PlayerInventories.MainInventory, taken with { X = fx, Y = fy });
            return ((uint RemovedId, InventoryItem? Changed, InventoryItem? Added)?)(move.ItemId, null, added);
        });

        if (takenOut is { } outMove)
        {
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(InputRow),
                items.NextRevision(InputRow), [outMove.RemovedId], []),
                $"0x00f4 Blight oil leaves row {InputRow}");
            if (outMove.Changed is { } merged)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    items.NextRevision(PlayerInventories.MainInventory), [merged.Id], [merged]),
                    $"0x00f4 Blight oil stacked into main inventory");
            else if (outMove.Added is { } placed)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    items.NextRevision(PlayerInventories.MainInventory), [], [placed]),
                    $"0x00f4 Blight oil placed into main inventory");
        }
        return true;
    }

    /// <summary>Handles C→S 0x026b: execute Blight oil anoint crafting in Cassia's window (<c>target == 0</c>) or
    /// in a Blight stash tab (<c>target == stash.InventoryOf(tab)</c>).</summary>
    public static async Task<bool> HandleAnoint(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceBlight.AnointLength) return false;
        uint targetInvId = InstanceBlight.ReadAnoint(bytes);
        if (targetInvId == 0)
            await AnointInCassiaWindow(player);
        else
            await AnointInBlightStash(player, targetInvId);
        return true;
    }

    static async Task AnointInCassiaWindow(Player player)
    {
        if (WorldOf(player).OpenWindowOwner != WindowOwner || !CanAnointInteract(player)) return;
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var rng = AreaRng(player);
        string? refusal = null;

        var outcome = Saves.Atomically<(InventoryItem UpdatedTarget, List<uint> InputRemoved, List<InventoryItem> InputUpdated)?>(() =>
        {
            var targets = items.Items(ItemRow);
            if (targets.Count != 1) { refusal = "Place an item to anoint."; return null; }
            var targetSlot = targets[0];
            var oilSlots = items.Items(InputRow).OrderBy(i => i.X).ToList();
            if (!TryCraft(targetSlot.Item, [.. oilSlots.Select(o => o.Item)], catalog, rng, out var crafted, out refusal)
                || crafted is null)
                return null;

            var updatedTarget = items.Change(ItemRow, targetSlot.Id, _ => crafted);
            if (updatedTarget is null) return null;

            var removed = new List<uint>(oilSlots.Count);
            var updated = new List<InventoryItem>();
            foreach (var oil in oilSlots)
            {
                removed.Add(oil.Id);
                if (oil.Item.StackSize > 1)
                {
                    if (items.Change(InputRow, oil.Id, it => it with { StackSize = (ushort)(it.StackSize - 1) }) is { } left)
                        updated.Add(left);
                }
                else items.Remove(InputRow, oil.Id);
            }
            return ((InventoryItem UpdatedTarget, List<uint> InputRemoved, List<InventoryItem> InputUpdated)?)(updatedTarget, removed, updated);
        });

        if (outcome is not { } done)
        {
            if (refusal is { Length: > 0 })
                await Send(player, InstanceChat.ChatLine(refusal), $"0x026b Blight anoint refused: {refusal}");
            return;
        }

        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(ItemRow),
            items.NextRevision(ItemRow), [done.UpdatedTarget.Id], [done.UpdatedTarget]),
            $"0x026b Blight anoint updated item {done.UpdatedTarget.Id} in Cassia window");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(InputRow),
            items.NextRevision(InputRow), done.InputRemoved, done.InputUpdated),
            $"0x026b Blight anoint consumed {done.InputRemoved.Count} oil(s) in Cassia window");
    }

    static async Task AnointInBlightStash(Player player, uint targetInvId)
    {
        if (!CanAnointInteract(player)) return;
        var (stash, tab) = ResolveBlightTab(player, targetInvId);
        if (stash is null || tab < 0) return;

        var catalog = ItemsFor(player);
        var rng = AreaRng(player);
        string? refusal = null;

        var outcome = Saves.Atomically<(List<uint> Removed, List<InventoryItem> Added)?>(() =>
        {
            if (stash.TabType(tab) != StashRules.Blight) return null;
            var tabItems = stash.Inventory(tab).Items;
            var targetSlot = tabItems.FirstOrDefault(i => i.X == StashTargetSlot && i.Y == 0);
            if (targetSlot is null) { refusal = "Place an item to anoint."; return null; }

            var oilSlots = tabItems
                .Where(i => i.Y == 0 && Array.IndexOf(StashAllInputSlots, (int)i.X) >= 0)
                .OrderBy(i => i.X)
                .ToList();
            if (!TryCraft(targetSlot.Item, [.. oilSlots.Select(o => o.Item)], catalog, rng, out var crafted, out refusal)
                || crafted is null)
                return null;

            var updatedTarget = stash.Change(tab, targetSlot.Id, _ => crafted);
            if (updatedTarget is null) return null;

            var removed = new List<uint>(oilSlots.Count + 1) { updatedTarget.Id };
            var added = new List<InventoryItem>(oilSlots.Count + 1) { updatedTarget };
            foreach (var oil in oilSlots)
            {
                removed.Add(oil.Id);
                if (oil.Item.StackSize > 1)
                {
                    if (stash.Change(tab, oil.Id, it => it with { StackSize = (ushort)(it.StackSize - 1) }) is { } left)
                        added.Add(left);
                }
                else stash.Take(tab, oil.Id);
            }
            return ((List<uint> Removed, List<InventoryItem> Added)?)(removed, added);
        });

        if (outcome is not { } done)
        {
            if (refusal is { Length: > 0 })
                await Send(player, InstanceChat.ChatLine(refusal), $"0x026b Blight stash anoint refused: {refusal}");
            return;
        }

        await SendTabChange(player, stash, tab, done.Removed, done.Added,
            $"0x026b Blight stash tab {tab} anointed item and consumed oils");
    }

    static (AccountStash? Stash, int Tab) ResolveBlightTab(Player player, uint targetInvId)
    {
        if (player.StashOpen)
        {
            var personal = PersonalStashOf(player);
            for (int t = 0; t < personal.Count; t++)
                if (personal.InventoryOf(t) == targetInvId && personal.TabType(t) == StashRules.Blight)
                    return (personal, t);
        }
        if (player.GuildStashOpen && !player.Character.Ssf && GameEvents.CanManageGuildStash(player)
            && GuildStashOf(player) is { } guild)
            for (int t = 0; t < guild.Count; t++)
                if (guild.InventoryOf(t) == targetInvId && guild.TabType(t) == StashRules.Blight)
                    return (guild, t);
        return (null, -1);
    }
}
