using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Storage;

namespace GameServer.Modules.Blight;

/// <summary>
/// Blight oil anoint crafting (<c>BlightCraftingRecipes</c>, <c>BlightCraftingResults</c>, <c>BlightCraftingItems</c>,
/// <c>BlightCraftingUniques</c>, <c>BlightCraftingTypes</c>) for both Sister Cassia's <c>BlightCraftingWindow</c>
/// (S→C 0x7b kind 0x28, C→S 0x00f4 quick-move, C→S 0x026b with target 0) and the Blight stash tab (C→S 0x026b with
/// the tab's inventory id), plus Oil Extractor (<c>CurrencyExtractOil</c>, C→S 0x0071).
/// </summary>
public static class BlightAnointing
{
    public const string WindowOwner = "blight-anoint";

    /// <summary><c>Inventories.dat</c> rows for Cassia's anoint window: 36 = 4×1 oil inputs, 37 = 2×4 target item.</summary>
    public const byte InputRow = 36, ItemRow = 37;

    public const int TypeAmuletOrUnique = 0, TypeRing = 1, TypeInfectedMap = 2;
    public const string OilExtractorId = "Metadata/Items/Currency/CurrencyExtractOil";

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
    static int _uniqueOrAmuletType = TypeAmuletOrUnique, _ringType = TypeRing, _infectedMapType = TypeInfectedMap;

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

        int uniqueOrAmulet = TypeAmuletOrUnique, ring = TypeRing, infectedMap = TypeInfectedMap;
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

    /// <summary>Whether <paramref name="target"/> is eligible for Blight anointing (identified Amulet, Ring,
    /// Blighted/Blight-ravaged Map, Blight unique, or <c>local_can_be_anointed</c> item).</summary>
    public static bool CanAnointTarget(Item target, ItemCatalog items)
    {
        if (!target.Identified || items.ByHash(target.TypeHash) is not { } baseType) return false;
        return IsUniqueOrAmulet(target, baseType, items.Mods)
            || baseType.Class == "Ring"
            || (CurrencyEffects.IsMap(target, baseType) && BlightedMapCap(target) > 0);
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
        else if (CurrencyEffects.IsMap(target, baseType) && (mapCap = BlightedMapCap(target)) > 0)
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
            if (target.Corrupted)
            {
                error = "This item cannot be anointed.";
                return false;
            }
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
            if (!ItemModStats.AllowsModificationWhileCorrupted(target, items.Mods) && taintedCount != 1)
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
            return ClearForesight(TryCraftMap(target, normalOilRows, mapCap, items.Mods, rng, out crafted, out error), ref crafted);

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

        return ClearForesight(typeRow == _uniqueOrAmuletType
            ? TryApplyPassiveEnchant(target, recipe, items.Mods, rng, out crafted, out error)
            : TryApplyModEnchant(target, recipe, items.Mods, rng, out crafted, out error), ref crafted);
    }

    /// <summary>An anoint is a modification: a successful one removes Hinekora's Lock foresight.</summary>
    static bool ClearForesight(bool ok, ref Item? crafted)
    {
        if (ok && crafted is not null) crafted = ItemRolls.ClearForesee(crafted);
        return ok;
    }

    /// <summary>Talisman amulet bases cannot be anointed (client <c>BlightCraftingUIInfo</c>).</summary>
    internal static bool IsTalismanBase(ItemCatalog.BaseType baseType) =>
        baseType.Class == "Amulet" && baseType.Id.StartsWith("Metadata/Items/Amulets/Talismans/", StringComparison.Ordinal);

    internal static bool IsUniqueOrAmulet(Item item, ItemCatalog.BaseType baseType, ModCatalog mods)
    {
        if (baseType.Class == "Amulet") return !IsTalismanBase(baseType);
        if (item.Rarity == ItemRarity.Unique)
        {
            if (item.NameWords.Any(_blightUniqueWords.Contains)) return true;
            if (item.CustomName is { Length: > 0 } name && _blightUniqueNames.Contains(name)) return true;
        }
        return ItemAnoints.HasCanBeAnointed(item, mods);
    }

    /// <summary>What oils can give this item, for the item crafter's catalog: passives on an amulet or Blight unique, tower
    /// enchantments on a ring.</summary>
    public static IEnumerable<ItemEnchanting> Enchantings(ItemCatalog items, Item item)
    {
        if (items.ByHash(item.TypeHash) is not { Unmodifiable: false } type) yield break;
        var mods = items.Mods;
        int most = Math.Clamp(1 + ItemAnoints.AdditionalEnchantments(item, mods), 1, ItemAnoints.GrantedPassiveModIds.Length);
        if (IsUniqueOrAmulet(item, type, mods))
        {
            var oilNames = _oilsByHash.Values.ToDictionary(o => o.Row, o => o.NameShort);
            yield return new("Anointment (Oils)", [.. ItemAnoints.GrantedPassiveModIds.Select(mods.ById).OfType<ModCatalog.Mod>()], most,
                [.. _recipes.Where(r => r.Key.TypeRow == _uniqueOrAmuletType && r.Value.PassiveGraphId is not null)
                    .Select(r => (r.Value.PassiveGraphId!.Value,
                        (IReadOnlyList<string>)[.. r.Key.OilKey.Split(',').Select(o => oilNames.GetValueOrDefault(int.Parse(o), o))]))]);
        }
        else if (type.Class == "Ring")
            yield return new("Anointment (Oils)", [.. _recipes.Where(r => r.Key.TypeRow == _ringType && r.Value.ModRow is not null)
                .OrderBy(r => r.Value.RecipeRow).Select(r => mods.Row(r.Value.ModRow!.Value)).OfType<ModCatalog.Mod>()], most);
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
        if (ItemAnoints.Read(target, mods).Contains(graphId))
        {
            error = "This item already allocates that passive skill.";
            return false;
        }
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

        // Multi-anoint items (Cowl = 2, Stranglegrasp = 4): append into an unused GrantedPassive{1..5} slot while
        // below cap, or replace a random existing enchantment once full.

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

    /// <summary>
    /// Oil Extractor (<c>CurrencyExtractOil</c>, <c>Action = "extract_oil"</c>): inspects an anointed Amulet, Ring,
    /// or Blight Unique (corrupted items ARE allowed; mirrored items and maps are refused), and returns
    /// one random Oil used in its recipe. Caller destroys the item and consumes 1 Oil Extractor.
    /// </summary>
    public static bool TryExtractOil(Item target, ItemCatalog catalog, Random rng, out Item? extractedOil, out string reason)
    {
        extractedOil = null;
        reason = "";
        if (!target.Identified) { reason = "cannot extract oil from an unidentified item"; return false; }
        if (target.Mirrored) { reason = "cannot extract oil from a mirrored item"; return false; }
        if (target.SkinTransferSource is not null) { reason = "cannot extract oil from an item with a skin transfer applied"; return false; }
        if (target.Sockets.Any(s => s.Gem is not null)) { reason = "cannot extract oil from an item with socketed gems"; return false; }
        if (catalog.ByHash(target.TypeHash) is { } targetBt && CurrencyEffects.IsMap(target, targetBt))
        {
            reason = "cannot extract oil from a map";
            return false;
        }

        var recipeOils = ExtractOilRows(target, catalog);
        if (recipeOils.Count == 0)
        {
            reason = "target item has no Blight anointments";
            return false;
        }

        int pickedOilRow = recipeOils[rng.Next(recipeOils.Count)];
        var oil = BlightTables.Oils.FirstOrDefault(o => o.Row == pickedOilRow);
        if (oil is null || catalog.Find(oil.Id) is not { Supported: true } bt)
        {
            reason = "extracted oil base type not found";
            return false;
        }
        extractedOil = ItemCatalog.Create(bt) with { ItemLevel = Math.Max((byte)1, target.ItemLevel), StackSize = 1 };
        return true;
    }

    static List<int> ExtractOilRows(Item target, ItemCatalog catalog)
    {
        var recipeOils = new List<int>();
        foreach (ushort gid in ItemAnoints.Read(target, catalog.Mods))
        {
            var rec = BlightTables.Recipes.FirstOrDefault(r => r.CraftingType == _uniqueOrAmuletType && r.PassiveGraphId == gid);
            if (rec is not null) recipeOils.AddRange(rec.OilRows);
        }
        foreach (var mod in target.Mods)
        {
            if (mod.Section != ModSection.Enchant) continue;
            var rec = BlightTables.Recipes.FirstOrDefault(r => r.CraftingType == _ringType && r.ModHash == mod.Hash);
            if (rec is not null) recipeOils.AddRange(rec.OilRows);
        }
        return recipeOils;
    }

    /// <summary>Creates a randomly anointed Rare Ring or Amulet (for <c>map_blight_bosses_drop_X_anointed_items</c>).</summary>
    internal static Item? RollDoubleAnointedAmulet(Player player, int level, Random rng)
    {
        var catalog = ItemsFor(player);
        var bases = AnointedJewelleryBases(catalog, "Amulet", level);
        var passives = BlightTables.Recipes
            .Where(r => r.CraftingType == _uniqueOrAmuletType && r.PassiveGraphId != 0)
            .Select(r => r.PassiveGraphId).Distinct().ToArray();
        if (bases.Length == 0 || passives.Length < 2
            || catalog.Mods.ById(ItemAnoints.GrantedPassiveModIds[0]) is not { } firstSlot
            || catalog.Mods.ById(ItemAnoints.GrantedPassiveModIds[1]) is not { } secondSlot) return null;

        int first = rng.Next(passives.Length);
        int second = rng.Next(passives.Length - 1);
        if (second >= first) second++;
        var rare = RollsFor(player).Roll(ItemCatalog.Create(bases[rng.Next(bases.Length)])
            with { ItemLevel = (byte)Math.Clamp(level, 1, 100) }, ItemRarity.Rare, rng);
        return rare with { Mods = [.. rare.Mods,
            new(ModSection.Enchant, firstSlot.Hash, [(int)passives[first]]),
            new(ModSection.Enchant, secondSlot.Hash, [(int)passives[second]])] };
    }

    static ItemCatalog.BaseType[] AnointedJewelleryBases(ItemCatalog catalog, string itemClass, int level) =>
        catalog.All.Where(t => t.Supported && t.Class == itemClass && t.DropLevel <= level && ItemDrops.Droppable(t)).ToArray();

    public static Item? RollRandomAnointedJewellery(Player player, int level, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        bool amulet = rng.Next(100) < LootConstants.Get("blight.anoint.random_amulet_chance_pct", 50);
        var bases = AnointedJewelleryBases(catalog, amulet ? "Amulet" : "Ring", level);
        if (bases.Length == 0) return null;
        var baseItem = rolls.Roll(ItemCatalog.Create(bases[rng.Next(bases.Length)]) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) }, ItemRarity.Rare, rng);
        int typeRow = amulet ? _uniqueOrAmuletType : _ringType;
        var pool = BlightTables.Recipes.Where(r => r.CraftingType == typeRow
            && (amulet ? r.PassiveGraphId != 0 : r.ModHash != 0)).ToList();
        if (pool.Count == 0) return baseItem;
        var pick = pool[rng.Next(pool.Count)];
        var oilItems = new List<Item>(pick.OilRows.Length);
        foreach (int oilRow in pick.OilRows)
        {
            var oil = BlightTables.Oils.FirstOrDefault(o => o.Row == oilRow);
            if (oil is null || catalog.Find(oil.Id) is not { Supported: true } obt) return baseItem;
            oilItems.Add(ItemCatalog.Create(obt));
        }
        return TryCraft(baseItem, oilItems, catalog, rng, out var anointed, out _) && anointed is not null ? anointed : baseItem;
    }

    /// <summary>Opens Cassia's <c>BlightCraftingWindow</c> (S→C 0x7b kind 0x28) when the player picks "Anoint Items"
    /// and unlocks Blight Stash Tab anointing (<c>CassiaOnAnointingOils</c>).</summary>
    public static async Task<bool> OnNpcOption(NpcOption talk)
    {
        if (!talk.Script.Contains("BlightCraftingWindow", StringComparison.Ordinal)) return false;
        await BlightCassia.GrantFlags(talk.Player, [BlightTables.QuestFlagIds.AnointingUnlocked]);
        var world = WorldOf(talk.Player);
        await world.NpcClose("0x0084 close NPC dialogue for BlightCraftingWindow");
        await world.OpenWindow(WindowOwner, InstanceBlight.CraftingWindowUi, "0x007b open BlightCraftingWindow");
        return true;
    }

    /// <summary>GameEvents.InventoryPlacementRefusal: validates items placed into Cassia's BlightCraftingInput (36) &amp; BlightCraftingItem (37).</summary>
    public static string? ValidateCraftingPlacement(InventoryPlacement placement)
    {
        var catalog = ItemsFor(placement.Player);
        if (placement.Row == InputRow)
        {
            if (!TryGetOil(placement.Item.TypeHash, out _))
                return "Only Blight Oils can be placed in anoint input slots";
            return null;
        }
        if (placement.Row == ItemRow)
        {
            if (!CanAnointTarget(placement.Item, catalog))
                return "Only Amulets, Rings, Blighted Maps, or anointable Uniques can be placed in the anoint slot";
            return null;
        }
        return null;
    }

    static bool CanAnointInteract(Player player) =>
        !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.Trade is null && Volatile.Read(ref player.Sale) is null;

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
            var catalog = ItemsFor(player);
            ItemMoves.BenchMove? moved = move.IntoWindow
                ? Saves.Atomically<ItemMoves.BenchMove?>(() =>
                {
                    if (items.RowOf(move.ItemId) is not byte src
                        || src is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return null;
                    if (items.Items(src).FirstOrDefault(i => i.Id == move.ItemId) is not { } candidate
                        || ShapeOf(candidate.Item) is null
                        || !CanAnointTarget(candidate.Item, catalog)
                        || items.Items(ItemRow).Count > 0) return null;
                    if (items.Remove(src, move.ItemId) is not { } taken) return null;
                    return new(src, ItemRow, items.Put(ItemRow, taken with { X = 0, Y = 0 }));
                })
                : ItemMoves.MoveToSlot(items, ItemRow, move.ItemId, intoSlot: false, ShapeOf);
            if (moved is not null)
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
        var prefetchedOil = items.RowOf(move.ItemId) == InputRow
            ? items.Items(InputRow).FirstOrDefault(i => i.Id == move.ItemId) : null;
        if (prefetchedOil is null || ShapeOf(prefetchedOil.Item) is not { } prefetchedOilShape) return true;
        int prefetchedMaxStack = PlayerInventories.EffectiveMaxStack(prefetchedOil.Item, prefetchedOilShape);
        var takenOut = Saves.Atomically<(uint RemovedId, InventoryItem? Changed, InventoryItem? Added)?>(() =>
        {
            if (items.RowOf(move.ItemId) != InputRow
                || items.Items(InputRow).FirstOrDefault(i => i.Id == move.ItemId) is not { } oilItem
                || oilItem.Item.TypeHash != prefetchedOil.Item.TypeHash
                || oilItem.Item.Components.Contains("Stack") != prefetchedOil.Item.Components.Contains("Stack")
                || ShapeOf(oilItem.Item) is not { } shape) return null;
            int maxStack = prefetchedMaxStack;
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

    /// <summary>Executes an anoint in Sister Cassia's <c>BlightCraftingWindow</c> (rows 36 &amp; 37) atomically.</summary>
    public static async Task<bool> AnointInCassiaWindow(Player player)
    {
        if (WorldOf(player).OpenWindowOwner != WindowOwner || !CanAnointInteract(player)) return false;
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
                    var left = items.Change(InputRow, oil.Id, it => it with { StackSize = (ushort)(it.StackSize - 1) })
                        ?? throw new InvalidOperationException($"Blight anoint oil {oil.Id} disappeared from Cassia window");
                    updated.Add(left);
                }
                else if (items.Remove(InputRow, oil.Id) is null)
                    throw new InvalidOperationException($"Blight anoint oil {oil.Id} disappeared from Cassia window");
            }
            return ((InventoryItem UpdatedTarget, List<uint> InputRemoved, List<InventoryItem> InputUpdated)?)(updatedTarget, removed, updated);
        });

        if (outcome is not { } done)
        {
            if (refusal is { Length: > 0 })
                await Send(player, InstanceChat.ChatLine(refusal), $"0x026b Blight anoint refused: {refusal}");
            return false;
        }

        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(ItemRow),
            items.NextRevision(ItemRow), [done.UpdatedTarget.Id], [done.UpdatedTarget]),
            $"0x026b Blight anoint updated item {done.UpdatedTarget.Id} in Cassia window");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(InputRow),
            items.NextRevision(InputRow), done.InputRemoved, done.InputUpdated),
            $"0x026b Blight anoint consumed {done.InputRemoved.Count} oil(s) in Cassia window");
        await BlightCassia.GrantFlags(player, [BlightTables.QuestFlagIds.HaveOwnedOil, BlightTables.QuestFlagIds.AnointingUnlocked]);
        return true;
    }

    static async Task AnointInBlightStash(Player player, uint targetInvId)
    {
        if (!CanAnointInteract(player)) return;
        var (stash, tab) = ResolveBlightTab(player, targetInvId);
        if (stash is null || tab < 0 || stash.IsPublic(tab)) return;

        var catalog = ItemsFor(player);
        var rng = AreaRng(player);
        string? refusal = null;

        var outcome = Saves.Atomically<(List<uint> Removed, List<InventoryItem> Added)?>(() =>
        {
            if (stash.TabType(tab) != StashRules.Blight || stash.IsPublic(tab)) return null;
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
                    var left = stash.Change(tab, oil.Id, it => it with { StackSize = (ushort)(it.StackSize - 1) })
                        ?? throw new InvalidOperationException($"Blight anoint oil {oil.Id} disappeared from stash tab {tab}");
                    added.Add(left);
                }
                else if (stash.Take(tab, oil.Id) is null)
                    throw new InvalidOperationException($"Blight anoint oil {oil.Id} disappeared from stash tab {tab}");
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
        await BlightCassia.GrantFlags(player, [BlightTables.QuestFlagIds.HaveOwnedOil]);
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

    readonly record struct OilExtraction(ItemMoves.Spot UsedSpot, InventoryItem Used, ItemMoves.Spot TargetSpot, InventoryItem Target,
        InventoryItem? LeftExtractor, byte OilDestRow, List<uint> DestRemoved, List<InventoryItem> DestAdded, Item Extracted);

    /// <summary>GameEvents.Packet(0x0071): intercepts Oil Extractor (<c>Action == "extract_oil"</c>) before Items.cs so
    /// corrupted anointed items work cleanly while all other currencies pass through untouched.</summary>
    public static async Task<bool> HandleOilExtractorPacket(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceItems.UseItemOnLength) return false;
        var use = InstanceItems.ReadUseItemOn(bytes);
        var items = ItemsOf(player);
        var stash = StashOf(player);
        var (_, probeUsed) = Locate(items, stash, use.InventoryId, use.ItemId);
        if (probeUsed is null) return false;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(probeUsed.Item.TypeHash) is not { } probeType) return false;
        if (probeType.Id != OilExtractorId && catalog.CurrencyAction(probeType) != "extract_oil")
            return false;

        // From here on, this 0x0071 belongs exclusively to Oil Extractor.
        if (!CanAnointInteract(player) || player.TradeStashOpen) return true;
        var (_, probeTarget) = Locate(items, stash, use.TargetInventoryId, use.TargetId);
        if (probeTarget is null) return true;
        if (GameEvents.FirstCurrencyRefusal(player, probeTarget.Item, probeUsed.Item.TypeHash) is not null) return true;

        bool stashAllowed = StashItemsUsable(player);
        var rng = AreaRng(player);
        string? refusal = null;
        // Resolve stack limits for every oil the probed target can yield before entering the transaction; the extracted
        // type is rechecked against these inside.
        var candidateOilLimits = new Dictionary<uint, (int Limit, int FullLimit)>();
        foreach (int oilRow in ExtractOilRows(probeTarget.Item, catalog))
        {
            var candidate = BlightTables.Oils.FirstOrDefault(o => o.Row == oilRow);
            if (candidate is null || catalog.Find(candidate.Id) is not { Supported: true } candidateType) continue;
            var candidateItem = ItemCatalog.Create(candidateType);
            candidateOilLimits.TryAdd(candidateItem.TypeHash, PlayerInventories.ResolveStackLimits(candidateItem, ShapeOf));
        }

        // Re-locate, validate, consume extractor, destroy target, and place extracted oil in one atomic transaction.
        OilExtraction? Extract()
        {
            var (usedSpot, used) = Locate(items, stash, use.InventoryId, use.ItemId);
            var (targetSpot, target) = Locate(items, stash, use.TargetInventoryId, use.TargetId);
            if (used is null || target is null || usedSpot == targetSpot) return null;
            if (catalog.ByHash(used.Item.TypeHash) is not { } usedType
                || (usedType.Id != OilExtractorId && catalog.CurrencyAction(usedType) != "extract_oil")
                || used.Item.StackSize < 1)
                return null;
            if ((usedSpot.Tab is not null || targetSpot.Tab is not null) && !stashAllowed) return null;
            if (usedSpot.Tab is int uPub && stash.IsPublic(uPub)) return null;
            if (targetSpot.Tab is int tPub && stash.IsPublic(tPub)) return null;
            if (usedSpot.Tab is null && (items.IsOffered(used.Id) || Worn(usedSpot) || PlayerInventories.IsMercenaryRow(usedSpot.Row)
                || GameEvents.HoldsItems(player, usedSpot.Row))) return null;
            if (targetSpot.Tab is null && (items.IsOffered(target.Id) || Worn(targetSpot) || PlayerInventories.IsMercenaryRow(targetSpot.Row)
                || GameEvents.HoldsItems(player, targetSpot.Row))) return null;
            if (target.Item.MercenaryLocked) return null;
            if (GameEvents.FirstCurrencyRefusal(player, target.Item, used.Item.TypeHash) is not null) return null;
            if (!TryExtractOil(target.Item, catalog, rng, out var extracted, out string reason) || extracted is null)
            {
                refusal = reason;
                return null;
            }
            if (!candidateOilLimits.TryGetValue(extracted.TypeHash, out var extractedLimits))
            {
                refusal = "target item changed; try again";
                return null;
            }

            bool useCursor = items.Items(PlayerInventories.Cursor).Count == 0;
            if (!useCursor && !items.Fits(PlayerInventories.MainInventory, extracted, ShapeOf, extractedLimits))
            {
                refusal = "no inventory space for extracted oil";
                return null;
            }

            // Consume 1 Oil Extractor first; any missing/refused removal rolls back the transaction.
            InventoryItem? leftExtractor = null;
            if (usedSpot.Tab is int uTab)
            {
                if (used.Item.StackSize > 1)
                    leftExtractor = stash.Shrink(uTab, used.Id, 1)
                        ?? throw new InvalidOperationException($"Oil Extractor {used.Id} disappeared from stash tab {uTab}");
                else if (stash.Take(uTab, used.Id) is null)
                    throw new InvalidOperationException($"Oil Extractor {used.Id} disappeared from stash tab {uTab}");
            }
            else
            {
                if (used.Item.StackSize > 1)
                    leftExtractor = items.SetStackSize(usedSpot.Row, used.Id, used.Item.StackSize - 1)
                        ?? throw new InvalidOperationException($"Oil Extractor {used.Id} disappeared from row {usedSpot.Row}");
                else if (items.Remove(usedSpot.Row, used.Id) is null)
                    throw new InvalidOperationException($"Oil Extractor {used.Id} disappeared from row {usedSpot.Row}");
            }

            // Destroy target item; failure rolls back extractor consumption.
            if (targetSpot.Tab is int tTab)
            {
                if (stash.Take(tTab, target.Id) is null)
                    throw new InvalidOperationException($"Oil Extractor target {target.Id} disappeared from stash tab {tTab}");
            }
            else if (items.Remove(targetSpot.Row, target.Id) is null)
                throw new InvalidOperationException($"Oil Extractor target {target.Id} disappeared from row {targetSpot.Row}");

            // Place extracted Oil on empty cursor or into main inventory.
            var destRemoved = new List<uint>();
            var destAdded = new List<InventoryItem>();
            byte oilDestRow;
            if (useCursor)
            {
                oilDestRow = PlayerInventories.Cursor;
                destAdded.Add(items.Add(PlayerInventories.Cursor, 0, 0, extracted));
            }
            else
            {
                oilDestRow = PlayerInventories.MainInventory;
                var stacked = items.AddStacked(PlayerInventories.MainInventory, extracted, ShapeOf, extractedLimits);
                if (!stacked.Any || stacked.Left > 0)
                    throw new InvalidOperationException("No inventory space for extracted oil after validation");
                destRemoved.AddRange(stacked.RemovedIds);
                destAdded.AddRange(stacked.AddedItems);
            }
            return new(usedSpot, used, targetSpot, target, leftExtractor, oilDestRow, destRemoved, destAdded, extracted);
        }

        // HoldsItems can consult an NPC window for either row. Keep the session stable through commit.
        OilExtraction? outcome;
        lock (player.Npcs) outcome = Saves.Atomically(Extract);
        if (outcome is not { } done)
        {
            if (refusal is { Length: > 0 })
                Console.WriteLine($"[blight] {player.Connection.Remote} <= 0x0071 Oil Extractor on item {probeTarget.Id} refused: {refusal}");
            return true;
        }

        // Send 0x00bf updates for currency spot, destroyed target spot, and destination row.
        uint srcInvId = done.UsedSpot.Tab is int uTabId ? stash.InventoryOf(uTabId) : PlayerInventories.InventoryId(done.UsedSpot.Row);
        await Send(player, InstanceItems.ItemUsed(done.Used.Item.TypeHash, srcInvId, done.Used.Id), "0x0263 Oil Extractor used");
        if (done.UsedSpot.Tab is int ut)
            await SendTabChange(player, stash, ut, [done.Used.Id], done.LeftExtractor is { } le ? [le] : [], "0x00bf Oil Extractor used");
        else
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(done.UsedSpot.Row), items.NextRevision(done.UsedSpot.Row),
                [done.Used.Id], done.LeftExtractor is { } le ? [le] : []), "0x00bf Oil Extractor used");

        if (done.TargetSpot.Tab is int tt)
            await SendTabChange(player, stash, tt, [done.Target.Id], [], "0x00bf Oil Extractor destroyed target");
        else
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(done.TargetSpot.Row), items.NextRevision(done.TargetSpot.Row),
                [done.Target.Id], []), "0x00bf Oil Extractor destroyed target");

        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(done.OilDestRow), items.NextRevision(done.OilDestRow),
            done.DestRemoved, done.DestAdded), $"0x00bf Oil Extractor extracted {catalog.ByHash(done.Extracted.TypeHash)?.Name ?? "Oil"}");
        await BlightCassia.GrantFlags(player, [BlightTables.QuestFlagIds.HaveOwnedOil]);
        return true;
    }
}
