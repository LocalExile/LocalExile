using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// What each Blood Altar recipe makes (3.29 BestiaryRecipes: its category, description and notes), on the item in the altar's
/// BestiaryCrafting slot or from nothing. Every result is a list of items: the first stays in the altar, the others drop on the
/// ground beside it (<see cref="BestiaryAltar"/>); a portal recipe opens its Spirit Beast's area instead.
/// Pure: nothing here is spent or sent, so a refusal changes nothing.
/// </summary>
public static class BestiaryOutcomes
{
    /// <summary>The altar's item after the craft (<see cref="Kept"/> null when the craft consumed it), the new items in
    /// order (the first goes into an empty altar), the area of a portal to open, or a refusal for the player.</summary>
    public sealed record Result(Item? Kept, IReadOnlyList<Item> Made, string? PortalArea = null, string? Refusal = null)
    {
        public bool WrongBaseType { get; init; }
        public static Result Refused(string why) => new(null, [], Refusal: why);
        public static Result Refused(string why, bool wrongBaseType) =>
            new(null, [], Refusal: why) { WrongBaseType = wrongBaseType };
    }

    /// <summary>The player's data set and the craft's roll.</summary>
    public sealed record Context(ItemCatalog Catalog, ItemRolls Rolls, UniqueCatalog Uniques, ItemDrops Drops, Random Random,
        int ItemLevel, bool HardMode);

    const int Prefix = 1, Suffix = 2;

    /// <summary>The categories that make something without touching the altar's item, which stays where it is.</summary>
    static readonly HashSet<string> Creations = ["CreateCurrency", "CreateUnique", "CreateRare", "CreateItem", "CreateTalisman", "OpenPortal"];

    public static Result Craft(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        var result = Resolve(recipe, slot, ctx);
        if (result.Refusal is not null) return result;
        if (Creations.Contains(recipe.Category)) return result with { Kept = slot };
        // Any item-modifying Blood Altar craft clears Hinekora's Lock (ApplyLock sets it; CreateImprint only stamps the imprint id).
        if (result.Kept is not null && !ReferenceEquals(result.Kept, slot) && recipe.Category is not ("ApplyLock" or "CreateImprint"))
            result = result with { Kept = ItemRolls.ClearForesee(result.Kept) };
        return result;
    }

    static Result Resolve(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        try
        {
            return recipe.Category switch
            {
                "CreateCurrency" => Currency(recipe, ctx),
                "CreateUnique" => Unique(recipe, ctx),
                "CreateRare" => Rare(recipe, ctx),
                "CreateItem" => CreateItem(recipe, ctx),
                "CreateImprint" => Imprint(recipe, slot, ctx),
                "CorruptMap" => CorruptMap(recipe, slot, ctx),
                "TransformItem" => Transform(recipe, slot, ctx),
                "ModifyMods" => ModifyMods(recipe, slot, ctx),
                "ConvertUnique" => ConvertUnique(slot, ctx),
                "AddModToLifeOrManaFlask" or "AddModToUtilityFlask" => FlaskMod(recipe, slot, ctx),
                "EnchantUtilityFlask" => FlaskEnchant(recipe, slot, ctx),
                "OpenPortal" => Portal(recipe),
                "CraftAspectSkill" => Aspect(recipe, slot, ctx),
                "CreateTalisman" => Talisman(recipe, ctx),
                "ApplyLock" => Lock(slot, ctx),
                "ModifySockets" => Sockets(recipe, slot, ctx),
                "SacrificeExceptionalGem" => SacrificeGem(slot, ctx),
                "FractureItemOneMod" => Fracture(slot, ctx, 1, 4),
                "FractureItemTwoMods" => Fracture(slot, ctx, 2, 6),
                _ => Result.Refused($"The Blood Altar cannot do \"{recipe.Text}\" yet."),
            };
        }
        catch (InvalidOperationException ex)
        {
            return Result.Refused($"The craft failed: {ex.Message}");
        }
    }

    // ---- shared helpers ----------------------------------------------------------------------------------------------

    static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

    static ItemCatalog.BaseType? Type(Context ctx, Item? item) => item is null ? null : ctx.Catalog.ByHash(item.TypeHash);

    static Result Made(params Item[] items) => new(null, items);

    static Item Stack(Context ctx, string id, int count)
    {
        var type = ctx.Catalog.ById(id) ?? throw new InvalidOperationException($"{id} is not in the game data");
        return ItemCatalog.Create(type) with { StackSize = (ushort)Math.Clamp(count, 1, Math.Max(1, (int)type.MaxStack)) };
    }

    static int Affixes(Context ctx, Item item, int generationType) =>
        item.Mods.Count(m => m.Section == ModSection.Explicit && ctx.Catalog.Mods.ByHash(m.Hash)?.GenerationType == generationType);

    static T Pick<T>(IReadOnlyList<(T Item, int Weight)> choices, Random rng)
    {
        long total = choices.Sum(c => (long)Math.Max(0, c.Weight));
        if (total <= 0) return choices[rng.Next(choices.Count)].Item;
        long pick = rng.NextInt64(total);
        foreach (var (item, weight) in choices)
            if ((pick -= Math.Max(0, weight)) < 0) return item;
        return choices[^1].Item;
    }

    static bool IsTalisman(ItemCatalog.BaseType? type) => type?.Id.Contains("/Talismans/", StringComparison.Ordinal) == true;

    static bool IsMap(ItemCatalog.BaseType? type) =>
        type is not null && (type.Components.Contains("Map") || type.Components.Contains("MapKey"));

    static IEnumerable<ItemCatalog.BaseType> Bases(Context ctx, Func<ItemCatalog.BaseType, bool> keep) =>
        ctx.Catalog.All.Where(t => t.Supported && ItemDrops.Droppable(t) && t.DropLevel <= Math.Max(1, ctx.ItemLevel) && keep(t));

    static Item Rolled(Context ctx, ItemCatalog.BaseType type, ItemRarity rarity)
    {
        var item = ItemCatalog.Create(type, random: ctx.Random) with { ItemLevel = (byte)Math.Clamp(ctx.ItemLevel, 1, 100) };
        return rarity == ItemRarity.Normal ? item : ctx.Rolls.Roll(item, rarity, ctx.Random) with { Identified = true };
    }

    static Item WithSockets(Context ctx, Item item, ItemCatalog.BaseType type, int count, bool linked)
    {
        var requirements = ctx.Catalog.Requirements(type);
        var sockets = Enumerable.Range(0, count)
            .Select(_ => new ItemSocket(SocketColours.Roll(requirements, item.ItemLevel, item.Quality, ctx.Random))).ToList();
        return item with { Sockets = sockets, Links = linked ? [(byte)count] : [.. Enumerable.Repeat((byte)1, count)] };
    }

    // ---- creation ----------------------------------------------------------------------------------------------------

    static Result Currency(BestiaryRecipes.Recipe recipe, Context ctx)
    {
        string d = recipe.Description;
        if (Has(d, "Jeweller")) return Made(Stack(ctx, "Metadata/Items/Currency/CurrencyRerollSocketNumbers", 4));
        if (Has(d, "Fusing")) return Made(Stack(ctx, "Metadata/Items/Currency/CurrencyRerollSocketLinks", 1));
        if (Has(d, "Binding")) return Made(Stack(ctx, "Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSockets", 2));
        if (Has(d, "Unmaking")) return Made(Stack(ctx, "Metadata/Items/Currency/CurrencyAtlasPassiveRefund", 3));
        if (Has(d, "Random Currency"))
        {
            // One stack of ten of a currency the drop table could give at the beast's level.
            for (int tries = 0; tries < 20; tries++)
                if (ctx.Drops.CurrencyDrop(Math.Max(1, ctx.ItemLevel), ctx.Random) is { Type.Stackable: true } drop)
                    return Made(drop.Item with { StackSize = (ushort)Math.Min(10, (int)drop.Type.MaxStack) });
            return Made(Stack(ctx, "Metadata/Items/Currency/CurrencyRerollRare", 10));
        }
        return Result.Refused($"Unknown currency recipe \"{recipe.Text}\".");
    }

    /// <summary>The ItemClasses Ids a "Create a Unique" description names ("Claw or Dagger" …); null for any item.</summary>
    static Func<ItemCatalog.BaseType, bool>? UniqueClasses(string d)
    {
        if (d.Equals("Item", StringComparison.OrdinalIgnoreCase)) return null;
        if (Has(d, "Talisman")) return IsTalisman;
        if (Has(d, "Map")) return IsMap;
        var classes = new HashSet<string>(StringComparer.Ordinal);
        foreach (string part in d.Split(" or ", StringSplitOptions.TrimEntries))
            classes.UnionWith(part switch
            {
                "Ring" => ["Ring"],
                "Amulet" => ["Amulet"],
                "Belt" => ["Belt"],
                "Flask" => ["LifeFlask", "ManaFlask", "HybridFlask", "UtilityFlask", "UtilityFlaskCritical"],
                "Helmet" => ["Helmet"],
                "Body Armour" => ["Body Armour"],
                "Boots" => ["Boots"],
                "Gloves" => ["Gloves"],
                "Claw" => ["Claw"],
                "Dagger" => ["Dagger", "Rune Dagger"],
                "Mace" => ["One Hand Mace", "Two Hand Mace"],
                "Sceptre" => ["Sceptre"],
                "Shield" => ["Shield"],
                "Quiver" => ["Quiver"],
                "Sword" => ["One Hand Sword", "Thrusting One Hand Sword", "Two Hand Sword"],
                "Axe" => ["One Hand Axe", "Two Hand Axe"],
                "Staff" => ["Staff", "Warstaff"],
                "Bow" => ["Bow"],
                "Wand" => ["Wand"],
                _ => [],
            });
        return t => classes.Contains(t.Class) && !IsTalisman(t);
    }

    static Item? RandomUnique(Context ctx, Func<ItemCatalog.BaseType, bool>? keep, Func<UniqueCatalog.Definition, bool>? also = null)
    {
        var candidates = ctx.Uniques.All.Where(def =>
            ctx.Catalog.ById(def.BaseTypeId) is { Supported: true } type && (keep is null || keep(type)) && (also is null || also(def))
            && ctx.Drops.IsDropEligibleUnique(def, 100)).ToList();
        if (candidates.Count == 0) return null;
        var chosen = ctx.Drops.PickUnique(candidates, ctx.Random) ?? candidates[ctx.Random.Next(candidates.Count)];
        return ctx.Uniques.Create(chosen, ctx.Random) is { } item ? item with { Identified = true } : null;
    }

    static Result Unique(BestiaryRecipes.Recipe recipe, Context ctx) =>
        RandomUnique(ctx, UniqueClasses(recipe.Description)) is { } item ? Made(item)
            : Result.Refused($"No unique could be made for \"{recipe.Description}\".");

    static Result Rare(BestiaryRecipes.Recipe recipe, Context ctx)
    {
        // "Four-Linked Helmet": a rare helmet with four linked sockets.
        var classes = UniqueClasses(recipe.Description.Replace("Four-Linked ", "", StringComparison.OrdinalIgnoreCase));
        var bases = Bases(ctx, t => (classes?.Invoke(t) ?? ItemDrops.EquipmentClasses.Contains(t.Class)) && t.Components.Contains("Sockets")).ToList();
        if (bases.Count == 0) return Result.Refused($"No base for \"{recipe.Description}\".");
        var type = ItemDrops.PickLevelWeighted(bases, ctx.ItemLevel, ctx.Random);
        var item = Rolled(ctx, type, ItemRarity.Rare);
        return Made(Has(recipe.Description, "Four-Linked") ? WithSockets(ctx, item, type, 4, linked: true) : item);
    }

    static Result CreateItem(BestiaryRecipes.Recipe recipe, Context ctx)
    {
        string d = recipe.Description;
        if (Has(d, "Corrupted Gem"))
        {
            for (int tries = 0; tries < 30; tries++)
            {
                if (ctx.Drops.GemDrop(Math.Max(1, ctx.ItemLevel), ctx.Random) is not { } drop) continue;
                if (ctx.Catalog.Gem(drop.Type) is not { MaxLevel: > 0, IsVaalOrAwakened: false } gem || gem.IsExceptional) continue;
                return Made(Has(d, "Quality")
                    ? drop.Item with { Quality = 23, Corrupted = true, GemExperience = gem.ExperienceFor(1) }
                    : drop.Item with { GemExperience = -1, Corrupted = true });
            }
            return Result.Refused("No gem could be made.");
        }
        if (Has(d, "Six-socket"))
        {
            var bases = Bases(ctx, t => t.Components.Contains("Sockets") && (t.Class == "Body Armour"
                || t.Class is "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Staff" or "Warstaff" or "Bow")).ToList();
            if (bases.Count == 0) return Result.Refused("No six-socket base.");
            var type = ItemDrops.PickLevelWeighted(bases, ctx.ItemLevel, ctx.Random);
            var item = Rolled(ctx, type, ItemRarity.Rare) with { ItemLevel = (byte)Math.Max(50, ctx.ItemLevel) };
            return Made(WithSockets(ctx, item, type, 6, linked: true));
        }
        if (Has(d, "Guardian") || Has(d, "Conqueror"))
            return Made(MapKey(ctx, "Metadata/Items/Maps/MapKeyShaperGuardian"));
        if (Has(d, "Nightmare Map"))
            return Made(MapKey(ctx, "Metadata/Items/Maps/MapKeyNightmareBoss"));
        if (Has(d, "Synthesis Unique Map"))
        {
            // The Synthesis unique maps (Cortex, its Replica, the four Distant Memories): whichever the unique tables define,
            // encounter-only ones included (Replica Cortex is the only one they hold today).
            var names = BestiarySynthesisMaps.Names;
            var maps = names.Select(ctx.Uniques.Find).OfType<UniqueCatalog.Definition>().Where(def => names.Contains(def.Name)).ToList();
            return maps.Count > 0 && ctx.Uniques.Create(maps[ctx.Random.Next(maps.Count)], ctx.Random) is { } synthesised
                ? Made(synthesised with { Identified = true })
                : Result.Refused("No Synthesis unique map is in the game data.");
        }
        if (Has(d, "Scarab"))
        {
            // "A valuable Scarab": the best of a few rolls by drop weight rarity [ESTIMATE: the recipe's own table is
            // not in the client data].
            var drops = Enumerable.Range(0, 5).Select(_ => ctx.Drops.Scarab(ctx.Random, 83)).OfType<ItemDrops.Drop>().ToList();
            return drops.Count == 0 ? Result.Refused("No scarab could be made.")
                : Made(drops.OrderByDescending(x => x.Type.DropLevel).First().Item);
        }
        return Result.Refused($"Unknown item recipe \"{recipe.Text}\".");
    }

    static Item MapKey(Context ctx, string id)
    {
        var type = ctx.Catalog.ById(id) ?? throw new InvalidOperationException($"{id} is not in the game data");
        return ItemCatalog.Create(type, random: ctx.Random) with { ItemLevel = (byte)Math.Clamp(Math.Max(ctx.ItemLevel, 83), 1, 100) };
    }

    static Result Talisman(BestiaryRecipes.Recipe recipe, Context ctx)
    {
        // "Rhoa Talisman" (Ruthless): the talisman base named after the recipe's beast, LegendaryBeastRhoa → TalismanRhoa.
        string? beast = recipe.Components.FirstOrDefault(c => c.Named)?.Id;
        if (beast is null || !beast.StartsWith("LegendaryBeast", StringComparison.Ordinal))
            return Result.Refused($"No talisman base for \"{recipe.Text}\".");
        var type = ctx.Catalog.ById("Metadata/Items/Amulets/Talismans/Talisman" + beast["LegendaryBeast".Length..]);
        return type is { Supported: true } ? Made(Rolled(ctx, type, ItemRarity.Rare))
            : Result.Refused($"No talisman base for \"{recipe.Text}\".");
    }

    static Result Portal(BestiaryRecipes.Recipe recipe)
    {
        string d = recipe.Description;
        string? area = Has(d, "Farrul") ? "BestiaryLeague_TigerBoss" : Has(d, "Saqawal") ? "BestiaryLeague_BirdBoss"
            : Has(d, "Fenumus") ? "BestiaryLeague_ScorpBoss" : Has(d, "Craiceann") ? "BestiaryLeague_CrabBoss" : null;
        return area is null ? Result.Refused($"Unknown portal \"{recipe.Text}\".") : new(null, [], area);
    }

    // ---- item in the altar -------------------------------------------------------------------------------------------

    const string NeedItem = "Place an item in the Blood Altar first.";

    static Result Imprint(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        bool talisman = Has(recipe.Description, "Talisman");
        var type = Type(ctx, slot);
        if (talisman ? slot.Rarity != ItemRarity.Rare || !IsTalisman(type) : slot.Rarity != ItemRarity.Magic)
            return Result.Refused(talisman ? "Imprints only a rare Talisman." : "Imprints only a magic item.", wrongBaseType: true);
        if (ItemModStats.IsLockedByCorruption(slot, ctx.Catalog.Mods) || slot.Mirrored || !slot.Identified)
            return Result.Refused("Cannot imprint a corrupted, mirrored, or unidentified item.");
        if (slot.FracturedCount > 0 || slot.Synthesised)
            return Result.Refused("Cannot imprint a fractured or synthesised item.");
        // Bind the Imprint to this specific item via ContentData["Bestiary/ImprintId"] so UseImprint cannot clone
        // influences or modifiers onto another item of the same base.
        string token = slot.ContentData?.GetValueOrDefault(BestiaryAltar.ImprintIdKey) is { Length: > 0 } existing
            ? existing : Guid.NewGuid().ToString("N");
        var keptData = slot.ContentData is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(slot.ContentData, StringComparer.Ordinal);
        keptData[BestiaryAltar.ImprintIdKey] = token;
        var kept = slot with { ContentData = keptData };
        // The Imprint component writes the item's OriginalItem, which the saves keep.
        var imprint = Stack(ctx, BestiaryAltar.ImprintType, 1) with
        {
            OriginalItem = ItemRolls.ClearForesee(kept),
            ContentData = new Dictionary<string, string>(StringComparer.Ordinal) { [BestiaryAltar.ImprintIdKey] = token },
        };
        return new(kept, [imprint]);
    }

    static Result CorruptMap(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        var type = Type(ctx, slot);
        if (!IsMap(type) || slot.Corrupted || slot.Mirrored || slot.Vestigial || !slot.Identified)
            return Result.Refused("Place an identified, uncorrupted, unmirrored map in the Blood Altar.", wrongBaseType: true);
        var pool = ctx.Rolls.CorruptedImplicitPool(type!, Math.Max(slot.ItemLevel, (byte)1));
        int count = Has(recipe.Description, "Twice") ? 2 : 1;
        var mods = slot.Mods.ToList();
        for (int i = 0; i < count && pool.Count > 0; i++)
        {
            var chosen = Pick(pool, ctx.Random);
            pool = [.. pool.Where(p => !p.Mod.Families.Intersect(chosen.Families).Any() && p.Mod.Row != chosen.Row)];
            mods.Insert(0, chosen.Roll(ModSection.Implicit, ctx.Random));
        }
        return new(slot with { Mods = mods, Corrupted = true }, []);
    }

    static Result Transform(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        var type = Type(ctx, slot);
        string d = recipe.Description;
        if (Has(d, "Talisman Base"))
        {
            // Talisman1_* … Talisman4: another base of the same tier, keeping every modifier (the recipe's note).
            if (slot.Mirrored || slot.Vestigial || slot.Rarity == ItemRarity.Unique || !slot.Identified
                || !IsTalisman(type) || type!.Id[(type.Id.LastIndexOf('/') + 1)..] is not { } name
                || !name.StartsWith("Talisman", StringComparison.Ordinal) || name.Length < 9 || !char.IsDigit(name[8]))
                return Result.Refused("Place an identified, non-unique tiered Talisman in the Blood Altar.", wrongBaseType: true);
            string tier = "Talisman" + name[8];
            var others = ctx.Catalog.All.Where(t => t.Supported && t.Hash != type.Hash && IsTalisman(t)
                && t.Id[(t.Id.LastIndexOf('/') + 1)..].StartsWith(tier, StringComparison.Ordinal)).ToList();
            if (others.Count == 0) return Result.Refused("No other Talisman base of that tier.");
            var next = others[ctx.Random.Next(others.Count)];
            return new(slot with { TypeHash = next.Hash, Components = next.Components, VisualIdentity = next.VisualIdentity }, []);
        }
        if (Has(d, "Experience to an Exceptional"))
        {
            if (type is null || slot.Mirrored || slot.Vestigial || ctx.Catalog.Gem(type) is not { IsExceptional: true } gem)
                return Result.Refused("Place an unmirrored Exceptional Support Gem in the Blood Altar.", wrongBaseType: true);
            long cap = gem.Thresholds.Count > 0 ? gem.Thresholds[^1] : int.MaxValue;
            if (slot.GemExperience < 0 || slot.GemExperience >= cap)
                return Result.Refused("This gem is already at maximum experience.");
            long experience = Math.Min((long)slot.GemExperience + 500_000_000L, cap);
            return new(slot with { GemExperience = (int)Math.Min(experience, int.MaxValue) }, []);
        }
        if (Has(d, "Synthesis Implicit"))
        {
            if (slot.Rarity != ItemRarity.Unique || !slot.Synthesised || type is null
                || ItemModStats.IsLockedByCorruption(slot, ctx.Catalog.Mods) || slot.Mirrored || !slot.Identified)
                return Result.Refused("Place an identified, uncorrupted, unmirrored Synthesised unique item in the Blood Altar.", wrongBaseType: true);
            var tags = ctx.Rolls.TagsWith(type, slot.Influences);
            var pool = ctx.Catalog.Mods.All.Where(m => m.Id.StartsWith("SynthesisImplicit", StringComparison.Ordinal))
                .Select(m => (m, m.WeightFor(tags))).Where(p => p.Item2 > 0).ToList();
            if (pool.Count == 0)
                pool = [.. UniqueCatalog.SynthesisImplicitsFor(ctx.Catalog.Mods, type.Class, Math.Max(slot.ItemLevel, (byte)1))
                    .Select(m => (m, 1))];
            var implicits = slot.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Implicit).ToList();
            if (pool.Count == 0 || implicits.Count == 0) return Result.Refused("This item has no Synthesis implicit to reroll.");
            var (replaced, at) = implicits[ctx.Random.Next(implicits.Count)];
            var keptStats = new HashSet<uint>();
            foreach (var (other, idx) in implicits)
                if (idx != at && ctx.Catalog.Mods.ByHash(other.Hash) is { } otherMod)
                    foreach (var stat in otherMod.Stats)
                        keptStats.Add(stat.Id);
            if (keptStats.Count > 0)
            {
                var distinct = pool.Where(p => !p.m.Stats.Any(s => keptStats.Contains(s.Id))).ToList();
                if (distinct.Count > 0) pool = distinct;
            }
            if (pool.Count > 1)
            {
                var different = pool.Where(p => p.m.Hash != replaced.Hash).ToList();
                if (different.Count > 0) pool = different;
            }
            var mods = slot.Mods.ToList();
            mods[at] = Pick(pool, ctx.Random).Roll(ModSection.Implicit, ctx.Random);
            return new(slot with { Mods = mods }, []);
        }
        return Result.Refused($"Unknown transform \"{recipe.Text}\".");
    }

    static Result ModifyMods(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        var type = Type(ctx, slot);
        string d = recipe.Description;
        if (Has(d, "Watcher")) return RerollWatchersEye(slot, type, ctx);
        if (type is null || !ctx.Rolls.Modifiable(slot))
            return Result.Refused("This item cannot be modified.");
        if (!slot.Identified) return Result.Refused("Identify the item first.");
        if (Has(d, "Remove a Random"))
        {
            if (slot.Rarity != ItemRarity.Rare) return Result.Refused("Only works on rare items.", wrongBaseType: true);
            bool addSuffix = d.StartsWith("Add a Suffix", StringComparison.OrdinalIgnoreCase);
            int remove = addSuffix ? Prefix : Suffix;
            var metacraft = new MetacraftRules(slot, ctx.Catalog.Mods);
            var removable = slot.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !metacraft.Protected(p.i)
                && ctx.Catalog.Mods.ByHash(p.m.Hash)?.GenerationType == remove).ToList();
            if (removable.Count == 0) return Result.Refused($"The item has no {(addSuffix ? "prefix" : "suffix")} to remove.");
            var (_, index) = removable[ctx.Random.Next(removable.Count)];
            var stripped = slot with { Mods = [.. slot.Mods.Where((_, i) => i != index)] };
            var max = ctx.Rolls.RareMaxAffixes(stripped);
            var cap = addSuffix ? (Affixes(ctx, stripped, Prefix), max.Suffix) : (max.Prefix, Affixes(ctx, stripped, Suffix));
            return ctx.Rolls.AddAffix(stripped, cap, ctx.Random) is { } changed ? new(changed, [])
                : Result.Refused($"The item has no room for another {(addSuffix ? "suffix" : "prefix")}.");
        }
        if (Has(d, "Rare Map"))
        {
            if (!IsMap(type) || slot.Rarity != ItemRarity.Rare) return Result.Refused("Only works on rare maps.", wrongBaseType: true);
            return ctx.Rolls.AddAffix(slot, ctx.Rolls.RareMaxAffixes(slot), ctx.Random) is { } changed ? new(changed, [])
                : Result.Refused("The map has no room for another modifier.");
        }
        if (Influence(d) is { } influence)
        {
            // "Add a Mod to a Shaper Item" ...: a magic or rare item of that influence, given a modifier of that influence
            // only (a second influence's modifiers are not offered).
            if (!slot.Influences.HasFlag(influence)) return Result.Refused($"Place a {influence} item in the Blood Altar.", wrongBaseType: true);
            if (slot.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) return Result.Refused("Only works on magic or rare items.", wrongBaseType: true);
            var own = type.Tags;
            var with = ctx.Rolls.TagsWith(type, influence);
            var allowed = ctx.Rolls.AffixesToAdd(slot, slot.Rarity == ItemRarity.Magic ? (1, 1) : ctx.Rolls.RareMaxAffixes(slot))
                .Where(p => p.Mod.SpawnWeights.FirstOrDefault(w => with.Contains(w.Tag)) is { Tag: { } tag, Weight: > 0 } && !own.Contains(tag))
                .ToList();
            if (allowed.Count == 0) return Result.Refused($"The item has no room for a {influence} modifier.");
            var mod = Pick(allowed, ctx.Random);
            return new(slot with { Mods = [.. slot.Mods, mod.Roll(ModSection.Explicit, ctx.Random)] }, []);
        }
        if (Has(d, "Meta-modifier"))
        {
            // "Add a crafted Meta-modifier to a non-Unique Item": a normal item has no modifier slots to add it to.
            if (slot.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) return Result.Refused("Only works on magic or rare items.", wrongBaseType: true);
            var max = slot.Rarity == ItemRarity.Magic ? (Prefix: 1, Suffix: 1) : ctx.Rolls.RareMaxAffixes(slot);
            var choices = new[] { "StrMasterItemGenerationCannotChangePrefixes", "DexMasterItemGenerationCannotChangeSuffixes",
                    "IntMasterItemGenerationCannotRollAttackAffixes", "StrDexMasterItemGenerationCannotRollCasterAffixes",
                    "StrIntMasterItemGenerationCanHaveMultipleCraftedMods" }
                .Select(ctx.Catalog.Mods.ById).OfType<ModCatalog.Mod>()
                .Where(m => !slot.Mods.Any(x => x.Hash == m.Hash)
                    && Affixes(ctx, slot, m.GenerationType) < (m.GenerationType == Prefix ? max.Prefix : max.Suffix)).ToList();
            if (choices.Count == 0) return Result.Refused("The item has no room for a meta-modifier.");
            var meta = choices[ctx.Random.Next(choices.Count)];
            return new(slot with { Mods = [.. slot.Mods, meta.Roll(ModSection.Explicit, ctx.Random)] }, []);
        }
        return Result.Refused($"Unknown modifier recipe \"{recipe.Text}\".");
    }

    /// <summary>"Reroll a Watcher's Eye Modifier" (the note: "Cannot reroll Maximum Life, Mana or Energy Shield modifiers"):
    /// only a Watcher's Eye that can still be modified.</summary>
    static Result RerollWatchersEye(Item slot, ItemCatalog.BaseType? type, Context ctx)
    {
        if (ctx.Uniques.Find("Watcher's Eye") is not { } definition || type is null || type.Id != definition.BaseTypeId
            || slot.Rarity != ItemRarity.Unique || ctx.Uniques.NameWord(definition) is not uint word || !slot.NameWords.Contains(word))
            return Result.Refused("Place a Watcher's Eye in the Blood Altar.", wrongBaseType: true);
        if (ItemModStats.IsLockedByCorruption(slot, ctx.Catalog.Mods) || slot.Mirrored || !slot.Identified) return Result.Refused("This item cannot be modified.");
        if (ctx.Uniques.Create(definition, ctx.Random) is not { } fresh) return Result.Refused("No Watcher's Eye modifier could be rerolled.");
        // Keep the maximum Life / Mana / Energy Shield mods; swap one aura mod for one it lacks. Match the exact
        // fixed Mods rows: substring checks (e.g. MaximumEnergyShield) also caught Zealotry's ES-leech aura option.
        bool Fixed(ItemMod m) => ctx.Catalog.Mods.ByHash(m.Hash)?.Id is "IncreasedEnergyShieldPercentUnique__2_"
            or "MaximumLifeUnique__9" or "MaximumManaUnique__4";
        var rerollable = slot.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !Fixed(p.m)).ToList();
        var offered = fresh.Mods.Where(m => m.Section == ModSection.Explicit && !Fixed(m) && !slot.Mods.Any(x => x.Hash == m.Hash)).ToList();
        if (rerollable.Count == 0 || offered.Count == 0) return Result.Refused("No Watcher's Eye modifier could be rerolled.");
        var mods = slot.Mods.ToList();
        mods[rerollable[ctx.Random.Next(rerollable.Count)].i] = offered[ctx.Random.Next(offered.Count)];
        return new(slot with { Mods = mods }, []);
    }

    static ItemInfluence? Influence(string d) =>
        Has(d, "Shaper Item") ? ItemInfluence.Shaper : Has(d, "Elder Item") ? ItemInfluence.Elder
        : Has(d, "Crusader") ? ItemInfluence.Crusader : Has(d, "Redeemer") ? ItemInfluence.Redeemer
        : Has(d, "Hunter") ? ItemInfluence.Hunter : Has(d, "Warlord") ? ItemInfluence.Warlord : null;

    static Result ConvertUnique(Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        var type = Type(ctx, slot);
        if (slot.Rarity != ItemRarity.Unique || type is null || ItemModStats.IsLockedByCorruption(slot, ctx.Catalog.Mods) || slot.Mirrored || !slot.Identified)
            return Result.Refused("Place an identified, uncorrupted, unmirrored unique item in the Blood Altar.", wrongBaseType: true);
        if (slot.Sockets.Any(s => s.Gem is not null))
            return Result.Refused("Remove socketed gems before sacrificing this item.");
        var current = ctx.Uniques.All.FirstOrDefault(d => d.BaseTypeId == type.Id && ctx.Uniques.NameWord(d) is uint w && slot.NameWords.Contains(w));
        // Another unique of the same item class [ESTIMATE: the class rule], any unique when the class has no other.
        var converted = RandomUnique(ctx, t => t.Class == type.Class, d => d.Name != current?.Name) ?? RandomUnique(ctx, null, d => d.Name != current?.Name);
        return converted is null ? Result.Refused("No unique could be made.") : new(null, [converted]);
    }

    static Result FlaskMod(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        var type = Type(ctx, slot);
        bool utility = recipe.Category == "AddModToUtilityFlask";
        bool flask = type?.Class is { } c && (utility ? c is "UtilityFlask" or "UtilityFlaskCritical" : c is "LifeFlask" or "ManaFlask" or "HybridFlask");
        if (!flask || slot.Rarity == ItemRarity.Unique || !ctx.Rolls.Modifiable(slot))
            return Result.Refused(utility ? "Place a utility flask in the Blood Altar." : "Place a Life or Mana flask in the Blood Altar.", wrongBaseType: true);
        if (!slot.Identified) return Result.Refused("Identify the flask first.");
        if (Affixes(ctx, slot, Suffix) > 0) return Result.Refused("Requires Flask to have no existing Suffix.");
        if (recipe.FlaskMod is not int row || ctx.Catalog.Mods.Row(row) is not { } mod) return Result.Refused("The recipe's flask mod is not in the game data.");
        var magic = slot.Rarity == ItemRarity.Normal ? slot with { Rarity = ItemRarity.Magic } : slot;
        return new(magic with { Mods = [.. magic.Mods, mod.Roll(ModSection.Explicit, ctx.Random)], Identified = true }, []);
    }

    static Result FlaskEnchant(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        if (Type(ctx, slot)?.Class is not ("UtilityFlask" or "UtilityFlaskCritical")
            || ItemModStats.IsLockedByCorruption(slot, ctx.Catalog.Mods) || slot.Mirrored || !slot.Identified)
            return Result.Refused("Place an identified, uncorrupted, unmirrored utility flask in the Blood Altar.", wrongBaseType: true);
        // "Adds "Used when …"": the FlaskEnchantmentInjector* mods in client.db are Domain == 1, GenerationType == 22.
        int open = recipe.Description.IndexOf('"'), close = recipe.Description.LastIndexOf('"');
        if (open < 0 || close <= open) return Result.Refused($"Unknown enchantment \"{recipe.Text}\".");
        string wanted = recipe.Description[(open + 1)..close];
        var mod = ctx.Catalog.Mods.All.FirstOrDefault(m => m.Domain == 1 && m.GenerationType == 22
            && ctx.Catalog.Mods.Describe(m.Roll(ModSection.Enchant, ctx.Random)).Contains(wanted, StringComparison.OrdinalIgnoreCase));
        if (mod is null) return Result.Refused($"No flask enchantment reads \"{wanted}\".");
        return new(slot with { Mods = [.. slot.Mods.Where(m => m.Section != ModSection.Enchant), mod.Roll(ModSection.Enchant, ctx.Random)] }, []);
    }

    static Result Aspect(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        string d = recipe.Description;
        string beast = Has(d, "Cat") ? "Cat" : Has(d, "Avian") ? "Bird" : Has(d, "Spider") ? "Spider" : Has(d, "Crab") ? "Crab" : "";
        string id = $"Grants{beast}AspectCrafted" + (Has(d, "Level 30") ? "30" : "");
        if (beast.Length == 0 || ctx.Catalog.Mods.ById(id) is not { } mod) return Result.Refused($"Unknown aspect \"{recipe.Text}\".");
        if (slot.Rarity == ItemRarity.Unique || !ctx.Rolls.Modifiable(slot) || !ItemDrops.EquipmentClasses.Contains(Type(ctx, slot)?.Class ?? ""))
            return Result.Refused("Place a non-unique weapon, armour or jewellery item in the Blood Altar.", wrongBaseType: true);
        if (!slot.Identified) return Result.Refused("Identify the item first.");
        var aspects = slot.Mods.Where(m => ctx.Catalog.Mods.ByHash(m.Hash)?.Id.Contains("AspectCrafted", StringComparison.Ordinal) == true).ToList();
        var without = slot with { Mods = [.. slot.Mods.Except(aspects)] };
        var max = slot.Rarity == ItemRarity.Rare ? ctx.Rolls.RareMaxAffixes(slot).Suffix : slot.Rarity == ItemRarity.Magic ? 1 : 0;
        var target = slot.Rarity == ItemRarity.Normal ? without with { Rarity = ItemRarity.Magic } : without;
        if (Affixes(ctx, target, Suffix) >= Math.Max(max, 1)) return Result.Refused("The item has no room for another suffix.");
        return new(target with { Mods = [.. target.Mods, mod.Roll(ModSection.Explicit, ctx.Random)] }, []);
    }

    static Result Lock(Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        if (slot.Rarity != ItemRarity.Magic) return Result.Refused("Place a magic item in the Blood Altar.", wrongBaseType: true);
        return ctx.Rolls.ApplyLock(slot, ctx.Random) is { } locked ? new(locked, []) : Result.Refused("This item cannot be locked.");
    }

    static Result Sockets(BestiaryRecipes.Recipe recipe, Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        var type = Type(ctx, slot);
        if (type is null || ItemModStats.IsLockedByCorruption(slot, ctx.Catalog.Mods) || slot.Mirrored || slot.Sockets.Count == 0 || slot.Sockets.Any(s => s.Gem is not null))
            return Result.Refused("Place an uncorrupted, unmirrored socketed item with no gems in the Blood Altar.", wrongBaseType: true);
        if (Has(recipe.Description, "Links"))
        {
            if (slot.Sockets.Count < 2 || (slot.Links is [byte g] && g == slot.Sockets.Count))
                return Result.Refused("The item is already fully linked.");
            return new(slot with { Links = [(byte)slot.Sockets.Count] }, []);
        }
        int max = CurrencyEffects.MaximumSockets(slot, type);
        if (max <= slot.Sockets.Count) return Result.Refused("The item already has its maximum number of sockets.");
        var requirements = ctx.Catalog.Requirements(type);
        var sockets = slot.Sockets.Concat(Enumerable.Range(0, max - slot.Sockets.Count)
            .Select(_ => new ItemSocket(SocketColours.Roll(requirements, slot.ItemLevel, slot.Quality, ctx.Random)))).ToList();
        var links = (slot.Links ?? [.. Enumerable.Repeat((byte)1, slot.Sockets.Count)]).Concat(Enumerable.Repeat((byte)1, max - slot.Sockets.Count)).ToList();
        return new(slot with { Sockets = sockets, Links = links }, []);
    }

    static Result SacrificeGem(Item? slot, Context ctx)
    {
        if (slot is null) return Result.Refused(NeedItem);
        if (slot.Mirrored || slot.Vestigial || Type(ctx, slot) is not { } type || ctx.Catalog.Gem(type) is not { IsExceptional: true })
            return Result.Refused("Place an unmirrored Exceptional Support Gem in the Blood Altar.", wrongBaseType: true);
        // Three high-level, high-quality support gems that are not Exceptional (the recipe's note): level 20, 20% quality
        // [ESTIMATE: the exact level and quality are not in the client data].
        var made = new List<Item>();
        for (int tries = 0; made.Count < 3 && tries < 60; tries++)
        {
            if (ctx.Drops.GemDrop(100, ctx.Random, supportsOnly: true) is not { } drop) continue;
            if (ctx.Catalog.Gem(drop.Type) is not { IsSupport: true, IsExceptional: false, IsVaalOrAwakened: false, MaxLevel: > 0 } gem) continue;
            made.Add(drop.Item with { GemExperience = gem.ExperienceFor(Math.Min(20, gem.MaxLevel)), Quality = 20 });
        }
        return made.Count == 0 ? Result.Refused("No support gem could be made.") : new(null, made);
    }

    static Result Fracture(Item? slot, Context ctx, int count, int minimumMods)
    {
        if (slot is null) return Result.Refused(NeedItem);
        if (!IsTalisman(Type(ctx, slot)) || slot.Rarity != ItemRarity.Rare)
            return Result.Refused($"Place a rare Talisman with at least {minimumMods} modifiers in the Blood Altar.", wrongBaseType: true);
        if (slot.Influences != ItemInfluence.None || slot.FracturedCount > 0) return Result.Refused("Does not work on Influenced or Fractured items.");
        if (!ctx.Rolls.Modifiable(slot)) return Result.Refused("This item cannot be modified.");
        if (!slot.Identified) return Result.Refused("Identify the item first.");
        var explicits = slot.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit).ToList();
        if (explicits.Count < minimumMods) return Result.Refused($"The Talisman needs at least {minimumMods} modifiers.");
        var chosen = explicits.OrderBy(_ => ctx.Random.Next()).Take(count).Select(p => p.i).ToHashSet();
        var rest = slot.Mods.Where((_, i) => !chosen.Contains(i)).ToList();
        rest.InsertRange(rest.FindIndex(m => m.Section == ModSection.Explicit) is int at and >= 0 ? at : rest.Count,
            chosen.Order().Select(i => slot.Mods[i]));
        return new(slot with { Mods = rest, FracturedCount = (byte)count }, []);
    }
}
