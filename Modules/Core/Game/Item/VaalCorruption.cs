using GameServer.Core.Protocol.Instance;

/// <summary>
/// Retail Path of Exile 3.29 Vaal Orb (<c>Metadata/Items/Currency/CurrencyCorrupt</c>) corruption rules, also the Vaal
/// Ruins Corruption Altar's Corrupt (<see cref="AltarCorrupt"/>, the same Action <c>corrupt_item</c> and description).
/// Lives in the Core Game module so policy stays out of the Gateway framework (<c>ItemRolls</c>). The Temple's double
/// corruption and the Djinn-Touched Vaal Orb are here too.
/// </summary>
public static class VaalCorruption
{
    /// <summary>The Corruption Altar's currency (BaseItemTypes 44, "Corrupt").</summary>
    public const string AltarCorrupt = "Metadata/Items/Currency/CurrencyIncursionCorrupt1";
    /// <summary>The Temple of Atzoatl's Altar of Corruption currency (BaseItemTypes 45, Action <c>incursion_corrupt</c>):
    /// a double corruption (<see cref="DoubleCorrupt"/>).</summary>
    public const string TempleCorrupt = "Metadata/Items/Currency/CurrencyIncursionCorrupt2";
    /// <summary>The Temple's gem corruption (BaseItemTypes 46, Action <c>incursion_corrupt_gem</c>; IncursionGemWindow, S→C
    /// 0x7b kind 0x1b): <see cref="TempleCorruptGem"/>.</summary>
    public const string TempleGemCorrupt = "Metadata/Items/Currency/CurrencyIncursionCorruptGem";
    /// <summary>The Djinn-Touched Vaal Orb (BaseItemTypes 5299, Action <c>special_corrupt_item</c>; Leo's research bench,
    /// introduced in 3.26): <see cref="DjinnCorrupt"/>.</summary>
    public const string DjinnOrb = "Metadata/Items/Currency/CurrencyMoreCorrupt";
    // [ESTIMATE] The Djinn-Touched Vaal Orb's weights of no change, a socket, an implicit and a brick: poewiki says only
    // that it has a "much lower" chance to brick than a Vaal Orb (whose four outcomes are equal), and no one published a
    // number.
    const int DjinnNoChangeWeight = 4, DjinnSocketWeight = 4, DjinnImplicitWeight = 4, DjinnBrickWeight = 1;
    // [ESTIMATE] In percent, how often its corrupted implicit added to an item that has only its base's implicit keeps it
    // (poewiki: "a chance to not replace the base type's regular implicit modifier", no number).
    const int DjinnKeepBaseImplicitPct = 50;
    /// <summary>The Volatile Vaal Orb (BaseItemTypes 4247, Action <c>reroll_mod_values_outside_ranges_hellscape</c>; a
    /// Sanctum reward since 3.29): <see cref="VolatileCorrupt"/>.</summary>
    public const string VolatileOrb = "Metadata/Items/Currency/CurrencyHellscapeModValues";
    // poewiki "Volatile Vaal Orb" (3.29): a 50% chance to destroy, otherwise every explicit is rerolled as a Divine Orb
    // would, then each mod gets its own multiplier of 0.78 to 1.22 in 0.01 steps, rounded to the nearest integer.
    // [ESTIMATE] Halves round away from zero (the wiki says only "nearest"); unique jewels and flasks are refused (the
    // description says "unique equipment" and no source names either).
    const int VolatileDestroyPct = 50, VolatileMinPct = 78, VolatileMaxPct = 122;
    /// <summary>What a corruption returns when it destroys its target: the use removes the item (Items.CommitDestroy).</summary>
    public static readonly Item Destroyed = new(0, [], 0);

    /// <summary>Whether the Volatile Vaal Orb accepts <paramref name="item"/>: a unique equipment item (or one that can
    /// be modified while corrupted, such as Hands of the High Templar), not mirrored, vestigial, unidentified, a gem,
    /// flask, tincture, map, jewel or an unmodifiable/uncorruptible base. Shared by the orb and the crafter catalog's
    /// "volatile" flag (registered as a GameEvents hook by the game module).</summary>
    internal static bool CanVolatileCorrupt(ItemCatalog catalog, Item item)
    {
        // A corrupted item that can be modified while corrupted (Hands of the High Templar, or a Vestigial item with
        // Can be modified while Corrupted) takes it, as it takes other currency (poewiki "Corrupted").
        if (item.Rarity != ItemRarity.Unique || ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored
            || !item.Identified
            || item.Components.Contains("SkillGem") || item.Components.Contains("Flask") || item.Components.Contains("Tincture")
            || !item.Components.Contains("Mods")
            || catalog.ByHash(item.TypeHash) is not { Supported: true } type || type.Unmodifiable || !type.CanBeCorrupted
            || CurrencyEffects.IsMap(item, type) || type.Class is "Jewel" or "AbyssJewel"
            || !(type.Class == "FishingRod" || type.CanBeMirrored)) return false;
        return true;
    }
    const string SacrificialGarb = "Metadata/Items/Armours/BodyArmours/BodyStrDexInt1";

    static readonly ItemInfluence[] Influences =
    [
        ItemInfluence.Shaper, ItemInfluence.Elder, ItemInfluence.Crusader,
        ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord,
    ];

    const string CrimsonJewel = "Metadata/Items/Jewels/JewelStr";
    const string ViridianJewel = "Metadata/Items/Jewels/JewelDex";
    const string CobaltJewel = "Metadata/Items/Jewels/JewelInt";
    const string MapKeyPrefix = "Metadata/Items/Maps/MapKeyTier";
    const string MapKeyVaalTemple = "Metadata/Items/Maps/MapKeyVaalTemple";
    const string MapWorldsPrefix = "Metadata/Items/Maps/MapWorlds";
    const string MapWorldsVaalTemple = "Metadata/Items/Maps/MapWorldsVaalTemple";

    internal static bool IsVaalTemple(string? id) => id is MapKeyVaalTemple or MapWorldsVaalTemple;

    const int JewelDomain = 10;
    const int AbyssJewelDomain = 13;
    const int MaximumCorruptedFlaskQuality = 40;

    // Unique jewels that carry Corrupted=true in UniqueCatalog but cannot be created by a Vaal Orb: boss/Simulacrum/recipe
    // jewels, and the always-corrupted 2.0.0 jewels that 3.20.0 left out of the corruption pool ("Drop disabled" since;
    // poewiki "List of drop-disabled items", checked against poedb's corrupted jewels per base).
    static readonly HashSet<string> ExcludedCorruptedUniqueJewels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Forbidden Flame",
        "Forbidden Flesh",
        "Split Personality",
        "The Adorned",
        "Ancient Waystones", "Blood Sacrifice", "Combustibles",
        "Brittle Barrier", "Corrupted Energy", "Mutated Growth", "Vaal Sentencing",
        "Hungry Abyss", "Sacrificial Harvest", "Weight of Sin",
    };

    // Unique jewels that are encounter_only (out of the global drop pool) but still corruption outcomes: the
    // 3.20.0 corrupt-only list kept by the audit (local DB uses "Divide and Conquer" for Seething Fury).
    static readonly HashSet<string> CorruptedOutcomeEncounterOnlyJewels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Atziri's Reign", "Brute Force Solution", "Careful Planning", "Chill of Corruption",
        "Divide and Conquer", "Efficient Training", "Energised Armour", "Energy From Within",
        "Fertile Mind", "Fevered Mind", "Fluid Motion", "Fortress Covenant", "Fragility",
        "Healthy Mind", "Hidden Potential", "Inertia", "Pacifism", "Powerlessness",
        "Quickening Covenant", "Rain of Splinters", "Self-Flagellation", "The Golden Rule", "To Dust",
    };

    // Uniques a Vaal Orb can turn into another unique (poedb Vaal Orb, maxroll corruption guide). The chance is not
    // published: our rule makes it a fifth outcome as likely as the other four (poewiki's own "equal weighting" example).
    static readonly Dictionary<string, string> UniqueTransforms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tear of Purity"] = "Blood of Corruption",
        ["Voll's Vision"] = "Malachai's Vision",
    };

    // Kept with its earlier signature for compiled mods.
    public static Item? Apply(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques,
        MapDevice? maps, Func<string, double>? uniqueWeight, Item item, Random random) =>
        Apply(catalog, rolls, uniques, maps, uniqueWeight, item, random, false);

    /// <summary>
    /// Applies a Vaal Orb to <paramref name="item"/> using <paramref name="random"/> (deterministic under Hinekora's Lock
    /// foresight). Returns <c>null</c> when the target is refused before spending the orb. <paramref name="ignoreUnmodifiable"/>
    /// lets a caller that has decided a flagged base takes the orb anyway skip the base's Unmodifiable refusal.
    /// </summary>
    public static Item? Apply(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques,
        MapDevice? maps, Func<string, double>? uniqueWeight, Item item, Random random, bool ignoreUnmodifiable)
    {
        if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored) return null;
        if (catalog.ByHash(item.TypeHash) is not { Supported: true } type) return null;

        if (item.Components.Contains("SkillGem"))
            return CorruptGem(catalog, type, item, random);

        // Non-gem targets require Mods, modifiable base, and must be identified (retail refuses unidentified targets).
        if (!item.Components.Contains("Mods") || !type.Components.Contains("Mods") || type.Unmodifiable && !ignoreUnmodifiable || !item.Identified)
            return null;

        if (item.Components.Contains("Tincture") || type.Class == "Tincture")
            return null;

        if (item.Components.Contains("Flask"))
            return type.CanBeCorrupted ? CorruptFlask(item, random) : null;

        if (CurrencyEffects.IsMap(item, type))
            return CorruptMap(catalog, rolls, maps, type, item, random);

        if (CurrencyEffects.IsExpeditionLogbook(item, type))
            return type.CanBeCorrupted ? rolls.CorruptExpeditionLogbook(type, item, random) : null;

        if (type.Class is "Jewel" or "AbyssJewel")
            return type.CanBeCorrupted ? CorruptJewel(rolls, uniques, uniqueWeight, type, item, random) : null;

        if ((type.CanBeMirrored || type.Class == "FishingRod") && type.CanBeCorrupted)
            return CorruptEquipment(catalog, rolls, uniques, type, item, random);

        return null;
    }

    // Gems: 4 equal outcomes — no change, level +/-1 (above cap is experience -1), quality +/-(1..10) clamped 0..23,
    // or Vaal variant conversion preserving transfigured skill, level, quality and flags.
    static Item? CorruptGem(ItemCatalog catalog, ItemCatalog.BaseType type, Item item, Random random)
    {
        if (catalog.Gem(type) is not { MaxLevel: > 0, Variants.Count: > 0 }) return null;
        return GemOutcome(catalog, type, item, random.Next(4), random);
    }

    // One gem corruption outcome on the gem (corrupted): 1 level +/-1 (above the gem's cap is experience -1), 2 quality
    // +/-(1..10) clamped 0..23, 3 the Vaal variant keeping the transfigured skill, level, quality and flags; else no change.
    static Item GemOutcome(ItemCatalog catalog, ItemCatalog.BaseType type, Item item, int outcome, Random random)
    {
        var corrupted = item with { Corrupted = true };
        if (catalog.Gem(type) is not { MaxLevel: > 0, Variants.Count: > 0 } gem) return corrupted;
        int level = gem.Level(item.GemExperience);
        switch (outcome)
        {
            case 1:
                int next = Math.Max(1, level + (random.Next(2) == 0 ? -1 : 1));
                return next == level ? corrupted
                    : corrupted with { GemExperience = next > gem.MaxLevel ? -1 : gem.ExperienceFor(next) };
            case 2:
                int quality = random.Next(1, 11) * (random.Next(2) == 0 ? -1 : 1);
                return corrupted with { Quality = (byte)Math.Clamp(item.Quality + quality, 0, 23) };
            case 3:
                if (gem.VaalBaseRow is int row && catalog.Row(row) is { Supported: true } vaalType
                    && catalog.Gem(vaalType) is { MaxLevel: > 0 } vaalGem
                    && vaalGem.Variants.FirstOrDefault(v => v.Creatable && v.Effect2 == gem.Variant(item.GemVariant).Effect) is { } variant)
                {
                    return corrupted with
                    {
                        TypeHash = vaalType.Hash,
                        Components = vaalType.Components,
                        VisualIdentity = vaalType.VisualIdentity,
                        GemVariant = variant.Index,
                        GemExperience = vaalGem.Level(item.GemExperience) == level ? item.GemExperience
                            : vaalGem.ExperienceFor(level),
                    };
                }
                break;
        }
        return corrupted;
    }

    /// <summary>The Temple's gem corruption (Lapidary Lens): an uncorrupted skill or support gem (the client's 0x141f8b290)
    /// gets two different outcomes of the Vaal Orb's four (no change, level, quality, Vaal gem), the first of four, the
    /// second of the three left, the Vaal gem last; one level step at most, and the gem is never destroyed. Null when
    /// refused.</summary>
    public static Item? TempleCorruptGem(ItemCatalog catalog, Item item, Random random)
    {
        if (item.Corrupted || item.Mirrored || !item.Components.Contains("SkillGem")
            || catalog.ByHash(item.TypeHash) is not { Supported: true } type
            || catalog.Gem(type) is not { MaxLevel: > 0, Variants.Count: > 0 }) return null;
        List<int> outcomes = [0, 1, 2, 3];
        int first = outcomes[random.Next(4)];
        outcomes.Remove(first);
        int second = outcomes[random.Next(3)];
        var result = item;
        foreach (int outcome in new[] { first, second }.Order())
            result = GemOutcome(catalog, catalog.ByHash(result.TypeHash) ?? type, result, outcome, random);
        return result with { Corrupted = true };
    }

    /// <summary>The Volatile Vaal Orb (poewiki, 3.29): an uncorrupted unique weapon, armour, jewellery or quiver is
    /// destroyed (<see cref="Destroyed"/>) half the time; otherwise it is corrupted, its explicit mods' values rerolled as a
    /// Divine Orb rerolls them (the unique's own ranges), and each explicit mod then multiplied by one random 0.78-1.22 for
    /// all its scalable stats (Stats.IsScalable, not Mods.IsUnscalable), rounded to the nearest integer. An item without
    /// such a mod is still taken (3.29). Null when refused: not unique, corrupted (unless it can be modified while
    /// corrupted), mirrored, unidentified, an unmodifiable
    /// or uncorruptible base, or no equipment (flasks, jewels, gems, maps).</summary>
    public static Item? VolatileCorrupt(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog.StatRoll? uniqueRolls, Item item, Random random)
    {
        if (!CanVolatileCorrupt(catalog, item)) return null;
        if (random.Next(100) < VolatileDestroyPct) return Destroyed;
        var rerolled = rolls.Reforge(item, random, uniqueRolls) ?? item;
        var mods = rerolled.Mods.ToArray();
        for (int i = 0; i < mods.Length; i++)
        {
            if (mods[i].Section != ModSection.Explicit || catalog.Mods.ByHash(mods[i].Hash) is not { } row) continue;
            int percent = random.Next(VolatileMinPct, VolatileMaxPct + 1);
            if (row.Unscalable) continue;
            var values = mods[i].Values.ToArray();
            for (int s = 0; s < values.Length && s < row.Stats.Count; s++)
                if (row.Stats[s].Scalable)
                    // Clamped: 3.28.0 fixed values that overflowed (Burden of Shadows).
                    values[s] = (int)Math.Clamp(Math.Round((decimal)values[s] * percent / 100, MidpointRounding.AwayFromZero),
                        int.MinValue, int.MaxValue);
            mods[i] = mods[i] with { Values = values };
        }
        return rerolled with { Mods = mods, Corrupted = true };
    }

    /// <summary>The Djinn-Touched Vaal Orb (poewiki, 3.29 behaviour; its Twice Corrupted state is 3.30's): a unique
    /// weapon, armour, jewellery, quiver or jewel, corrupted or not, is corrupted with one outcome (weights above): no
    /// change; one random empty socket to a random non-white colour; a corrupted implicit, up to two implicits and two
    /// corrupted ones (an item with two has one replaced at random; one with only its base's implicit may keep it); or
    /// bricked into a rare of the base with six affixes, rerolled sockets and links, the unique's art, its implicits (two
    /// at most) and a corrupted one when it had none. Null when refused.</summary>
    public static Item? DjinnCorrupt(ItemCatalog catalog, ItemRolls rolls, Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Unique || item.Mirrored || !item.Identified
            || item.Components.Contains("SkillGem") || item.Components.Contains("Flask") || item.Components.Contains("Tincture")
            || !item.Components.Contains("Mods")
            || catalog.ByHash(item.TypeHash) is not { Supported: true } type || !type.CanBeCorrupted || CurrencyEffects.IsMap(item, type)
            || !(type.Class is "Jewel" or "AbyssJewel" or "FishingRod" || type.CanBeMirrored)) return null;
        int roll = random.Next(DjinnNoChangeWeight + DjinnSocketWeight + DjinnImplicitWeight + DjinnBrickWeight);
        if ((roll -= DjinnNoChangeWeight) < 0) return item with { Corrupted = true };
        if ((roll -= DjinnSocketWeight) < 0)
        {
            // A socket holding a gem keeps its colour, as every Vaal socket outcome leaves socketed gems where they are.
            var colourable = Enumerable.Range(0, item.Sockets.Count)
                .Where(i => item.Sockets[i].Colour != SocketColour.Abyss && item.Sockets[i].Gem is null).ToList();
            if (colourable.Count == 0) return item with { Corrupted = true };
            var sockets = item.Sockets.ToArray();
            int at = colourable[random.Next(colourable.Count)];
            sockets[at] = sockets[at] with { Colour = SocketColours.Colour(catalog.Requirements(type), random) };
            return item with { Sockets = sockets, Corrupted = true };
        }
        if ((roll -= DjinnImplicitWeight) < 0) return DjinnImplicit(catalog, rolls, type, item, random, keepBase: random.Next(100) < DjinnKeepBaseImplicitPct);
        // The brick: the unique's hidden mods go, its art stays; its implicits but two at most (keeping {vestigial} first).
        // A rare is no Foulborn unique.
        var allImplicits = item.Mods.Where(m => m.Section == ModSection.Implicit).ToList();
        var implicits = allImplicits.OrderByDescending(m => ItemModStats.IsVestigialImplicit(catalog.Mods.ByHash(m.Hash)))
            .Take(2).ToList();
        var baseItem = item with
        {
            Mods = [.. implicits, .. item.Mods.Where(m => m.Section is not (ModSection.Implicit or ModSection.Hidden))],
            Foulborn = false,
        };
        if (type.Cluster is { } cluster && !baseItem.Mods.Any(m => m.Section == ModSection.Enchant))
            baseItem = baseItem with { Mods = [.. cluster.Roll(random), .. baseItem.Mods] };
        if (rolls.Pool(type, baseItem).Count == 0) return item with { Corrupted = true };
        // Six affixes on equipment: the class's rare caps filled, as the Vaal Orb's brick fills them (four on a jewel).
        var bricked = rolls.Roll(baseItem, ItemRarity.Rare, random, respectMetamods: true) with { Identified = true };
        var max = rolls.RareMaxAffixes(bricked);
        while (bricked.Mods.Count(m => m.Section == ModSection.Explicit) < max.Prefix + max.Suffix
            && rolls.AddAffix(bricked, max, random, respectMetamods: true) is { } added)
            bricked = added;
        if (!bricked.Mods.Any(m => m.Section == ModSection.Implicit && catalog.Mods.ByHash(m.Hash)?.GenerationType == 5))
            bricked = DjinnImplicit(catalog, rolls, type, bricked, random, keepBase: true);
        return RerollSockets(catalog, type, bricked, random, maxLinkChance: true) with { Corrupted = true, Identified = true };
    }

    // A Djinn-Touched corrupted implicit, of a family the kept implicits do not have: added when the item has none, or one
    // corrupted, or only its base's and keepBase; else in place of one of its implicits (its base's, or one of two at
    // random).
    static Item DjinnImplicit(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random, bool keepBase)
    {
        var implicits = Enumerable.Range(0, item.Mods.Count).Where(i => item.Mods[i].Section == ModSection.Implicit).ToList();
        bool corruptedOnly = implicits.Count == 1 && catalog.Mods.ByHash(item.Mods[implicits[0]].Hash)?.GenerationType == 5;
        int? replace = implicits.Count >= 2 ? PickReplaceableImplicit(catalog.Mods, item.Mods, implicits, random)
            : implicits.Count == 1 && !corruptedOnly && !keepBase ? implicits[0] : null;
        var staying = implicits.Where(i => i != replace).Select(i => catalog.Mods.ByHash(item.Mods[i].Hash)).OfType<ModCatalog.Mod>().ToList();
        int? domain = type.Class switch { "AbyssJewel" => AbyssJewelDomain, "Jewel" => JewelDomain, _ => null };
        if (RollDistinctCorruptedImplicit(rolls, type, item, domain, staying, random) is not { } rolled)
            return item with { Corrupted = true };
        var mods = item.Mods.ToList();
        if (replace is int at)
        {
            mods[at] = rolled;
            // Two implicits at most ("Items Corrupted this way can have up to 2 Implicit Modifiers"): more go at random,
            // preferring non-vestigial implicits so {vestigial} implicits stay protected.
            var others = implicits.Where(i => i != at).ToList();
            var dropped = new HashSet<int>();
            while (others.Count > 1)
            {
                int goneIdx = PickReplaceableImplicit(catalog.Mods, item.Mods, others, random);
                dropped.Add(goneIdx);
                others.Remove(goneIdx);
            }
            mods = [.. mods.Where((_, i) => !dropped.Contains(i))];
        }
        else mods.Insert(implicits.Count > 0 ? implicits[^1] + 1 : mods.FindLastIndex(m => m.Section == ModSection.Enchant) + 1, rolled);
        return WithoutLostImplicitSockets(catalog, type, item with { Mods = mods, Corrupted = true });
    }

    /// <summary>A double corruption (the Temple's Altar of Corruption; Craft of Exile's <c>locus</c>): an uncorrupted,
    /// identified weapon, armour, jewellery, quiver or jewel with nothing socketed (the client's 0x141f8b020 refuses the
    /// rest: equipped, gems and usable items, unidentified, mirrored, gems in its sockets) gets one of four equal
    /// outcomes, corrupted: two corrupted implicits instead of its implicits (a normal Sacrificial Garb becomes
    /// Shadowstitch instead), every white socket coloured, a rare of the base with new mods and an influence when it had
    /// none (not fractured, no Eldritch implicit, a class with influence), or <see cref="Destroyed"/>. Null when refused.</summary>
    public static Item? DoubleCorrupt(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques, Item item, Random random)
    {
        if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored || !item.Identified || item.Sockets.Any(s => s.Gem is not null)
            || item.Components.Contains("SkillGem") || item.Components.Contains("Flask") || item.Components.Contains("Tincture")
            || !item.Components.Contains("Mods")
            || catalog.ByHash(item.TypeHash) is not { Supported: true } type || !type.Components.Contains("Mods")
            || type.Unmodifiable || !type.CanBeCorrupted || CurrencyEffects.IsMap(item, type)
            || !(type.Class is "Jewel" or "AbyssJewel" or "FishingRod" || type.CanBeMirrored)) return null;
        switch (random.Next(4))
        {
            case 0:
                if (item.Rarity == ItemRarity.Normal && type.Id == SacrificialGarb && uniques.Create("Shadowstitch", random) is { } garb)
                    return garb with
                    {
                        ItemLevel = item.ItemLevel, Quality = item.Quality, Sockets = item.Sockets, Links = item.Links,
                        Corrupted = true, Identified = true, SkinTransferSource = item.SkinTransferSource,
                    };
                return TwoCorruptedImplicits(catalog, rolls, type, item, random);
            case 1:
                var requirements = catalog.Requirements(type);
                return item with
                {
                    Sockets = [.. item.Sockets.Select(s => s.Colour == SocketColour.White
                        ? s with { Colour = SocketColours.Colour(requirements, random) } : s)],
                    Corrupted = true,
                };
            case 2:
                return InfluencedRare(catalog, rolls, type, item, random);
            default:
                return Destroyed;
        }
    }

    // Two corrupted implicits of different families in place of the item's implicits (Craft of Exile's
    // corrupted_add_modifier with 2); a jewel's from its own corrupted domain. Items with LocalItemImplicitModifierLimit
    // (Hands of the High Templar) append up to the limit before replacing, and {vestigial} implicits are protected from
    // random replacement when more implicits than incoming remain.
    public static Item TwoCorruptedImplicits(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        int? domain = type.Class switch { "AbyssJewel" => AbyssJewelDomain, "Jewel" => JewelDomain, _ => null };
        int limit = ItemModStats.ImplicitModifierLimit(item, catalog.Mods);
        if (limit > 1)
        {
            var (afterFirst, firstIndex) = CorruptEquipmentImplicitCore(catalog, rolls, type, item with { Corrupted = true },
                random, domain, excludeReplaceIndex: null);
            var (afterSecond, _) = CorruptEquipmentImplicitCore(catalog, rolls, type, afterFirst,
                random, domain, excludeReplaceIndex: firstIndex);
            return afterSecond;
        }
        var implicits = Enumerable.Range(0, item.Mods.Count).Where(i => item.Mods[i].Section == ModSection.Implicit).ToList();
        var replaced = new List<int>();
        if (implicits.Count > 2)
        {
            var remaining = new List<int>(implicits);
            for (int n = 0; n < 2 && remaining.Count > 0; n++)
            {
                int pick = PickReplaceableImplicit(catalog.Mods, item.Mods, remaining, random);
                replaced.Add(pick);
                remaining.Remove(pick);
            }
        }
        var staying = implicits.Count > 2
            ? implicits.Where(i => !replaced.Contains(i)).Select(i => catalog.Mods.ByHash(item.Mods[i].Hash)).OfType<ModCatalog.Mod>().ToList()
            : [];
        var chosen = new List<ItemMod>();
        while (chosen.Count < 2)
        {
            if (RollDistinctCorruptedImplicit(rolls, type, item, domain, staying, random) is not { } rolled) break;
            chosen.Add(rolled);
            if (catalog.Mods.ByHash(rolled.Hash) is { } rolledMod) staying.Add(rolledMod);
        }
        if (chosen.Count == 0) return item with { Corrupted = true };
        if (implicits.Count > chosen.Count)
        {
            // More implicits than come (synthesised, Eldritch, multi-implicit vestigial): as many random non-vestigial
            // ones as possible are replaced in place, as the Vaal Orb replaces one.
            var mods = item.Mods.ToList();
            for (int i = 0; i < chosen.Count && i < replaced.Count; i++)
                mods[replaced[i]] = chosen[i];
            return WithoutLostImplicitSockets(catalog, type, item with { Mods = mods, Corrupted = true });
        }
        var kept = item.Mods.Where(m => m.Section != ModSection.Implicit).ToList();
        kept.InsertRange(kept.FindLastIndex(m => m.Section == ModSection.Enchant) + 1, chosen);
        return WithoutLostImplicitSockets(catalog, type, item with { Mods = kept, Corrupted = true });
    }

    // A rare of the base with new mods (a Chaos Orb's reroll, Craft of Exile's corrupted_reroll_to_rare), with a random
    // influence first when the item has none, is not fractured and has no Eldritch implicit, and its class has influence
    // (Craft of Exile draws all six; GGG's 2018 announcement, before the conquerors, said Elder or Shaper), and "random
    // socket numbers, colours … and links" (the same announcement). A unique cluster jewel gets its base's enchants back.
    static Item InfluencedRare(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        int limitBefore = ItemModStats.ImplicitModifierLimit(item, catalog.Mods);
        var baseItem = PrepareForRareBrick(item);
        if (type.Cluster is { } cluster && !baseItem.Mods.Any(m => m.Section == ModSection.Enchant))
            baseItem = baseItem with { Mods = [.. cluster.Roll(random), .. baseItem.Mods] };
        if (baseItem.Influences == ItemInfluence.None && baseItem.FracturedCount == 0 && !rolls.HasEldritchImplicit(baseItem))
        {
            var open = Influences.Where(i => rolls.TagsWith(type, i).Count > type.Tags.Count).ToArray();
            if (open.Length > 0) baseItem = baseItem with { Influences = open[random.Next(open.Length)] };
        }
        if (rolls.Pool(type, baseItem).Count == 0) return item with { Corrupted = true };
        var rare = rolls.Roll(baseItem, ItemRarity.Rare, random, respectMetamods: true);
        rare = TrimExcessImplicitsAfterBrick(catalog, rare, limitBefore, random);
        return RerollSockets(catalog, type, rare, random, maxLinkChance: false) with { Identified = true, Corrupted = true };
    }

    // Flasks (3.24+): corrupts the flask and shifts quality by -10% to +10% (clamped 0..40%, so 20% can reach 30%).
    static Item CorruptFlask(Item item, Random random)
    {
        if (!item.Components.Contains("Quality")) return item with { Corrupted = true };
        int delta = random.Next(-10, 11);
        return item with
        {
            Corrupted = true,
            Quality = (byte)Math.Clamp(item.Quality + delta, 0, MaximumCorruptedFlaskQuality),
        };
    }

    // Equipment (Weapons, Armour, Shields, Quivers, Rings, Amulets, Belts, Fishing Rods — Normal/Magic/Rare/Unique):
    // 4 equal outcomes:
    //   0: no change
    //   1: 3.29 socket colour corruption (turn one random white socket non-white; fizzles to no-change when none)
    //   2: GenerationType=5 corrupted implicit (replaces one random implicit when the item has several, else its implicit)
    //   3: brick to 6-affix corrupted rare (preserving fractured mods, metamod-locked affixes, enchantments, quality,
    //      memory strands and the base defence roll, restoring base art & stripping unique hidden mods, and rerolling
    //      sockets/links with 1/36 max-socket full-link chance when no gems are socketed)
    //   4: (Tear of Purity, Voll's Vision only) transform into its corrupted counterpart unique (UniqueTransforms)
    static Item CorruptEquipment(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques, ItemCatalog.BaseType type,
        Item item, Random random)
    {
        string? transform = item.Rarity == ItemRarity.Unique && uniques.DefinitionOf(item) is { } definition
            && UniqueTransforms.TryGetValue(definition.Name, out var target) ? target : null;
        switch (random.Next(transform is null ? 4 : 5))
        {
            case 0:
                return item with { Corrupted = true };

            case 1:
                return CorruptEquipmentSocketColour(catalog, type, item, random);

            case 2:
                return CorruptEquipmentImplicit(catalog, rolls, type, item, random);

            case 3:
                return BrickEquipmentToRare(catalog, rolls, type, item, random);

            default:
                return TransformUnique(uniques, item, transform!, random);
        }
    }

    // The counterpart unique, corrupted, at the item's level and quality; on the same base it keeps its sockets, links
    // and socketed gems.
    static Item TransformUnique(UniqueCatalog uniques, Item item, string target, Random random)
    {
        if (uniques.Create(target, random) is not { } created) return item with { Corrupted = true };
        created = created with
        {
            ItemLevel = item.ItemLevel, Quality = item.Quality, Corrupted = true, Identified = true,
            SkinTransferSource = item.SkinTransferSource,
        };
        return created.TypeHash == item.TypeHash ? created with { Sockets = item.Sockets, Links = item.Links } : created;
    }

    static Item CorruptEquipmentSocketColour(ItemCatalog catalog, ItemCatalog.BaseType type, Item item, Random random)
    {
        var whites = new List<int>();
        for (int i = 0; i < item.Sockets.Count; i++)
            if (item.Sockets[i].Colour == SocketColour.White)
                whites.Add(i);

        if (whites.Count == 0) return item with { Corrupted = true };

        var sockets = item.Sockets.ToArray();
        int at = whites[random.Next(whites.Count)];
        sockets[at] = sockets[at] with { Colour = SocketColours.Colour(catalog.Requirements(type), random) };
        return item with { Sockets = sockets, Corrupted = true };
    }

    internal static Item CorruptEquipmentImplicit(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random,
        int? domainOverride = null) =>
        CorruptEquipmentImplicitCore(catalog, rolls, type, item, random, domainOverride, excludeReplaceIndex: null).Item;

    static (Item Item, int? ModifiedIndex) CorruptEquipmentImplicitCore(ItemCatalog catalog, ItemRolls rolls,
        ItemCatalog.BaseType type, Item item, Random random, int? domainOverride, int? excludeReplaceIndex)
    {
        var implicitIndices = new List<int>();
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Implicit)
                implicitIndices.Add(i);

        int limit = ItemModStats.ImplicitModifierLimit(item, catalog.Mods);
        bool append = limit > 1 && implicitIndices.Count < limit;
        bool replaceOne = !append && (rolls.HasEldritchImplicit(item) || implicitIndices.Count > 1);
        int? replacedIndex = null;
        if (replaceOne && implicitIndices.Count > 0)
        {
            var eligible = excludeReplaceIndex is int skip && implicitIndices.Count > 1
                ? implicitIndices.Where(i => i != skip).ToList()
                : implicitIndices;
            replacedIndex = PickReplaceableImplicit(catalog.Mods, item.Mods, eligible, random);
        }

        var staying = new List<ModCatalog.Mod>();
        if (append || replaceOne)
            foreach (int i in implicitIndices)
                if (i != replacedIndex && catalog.Mods.ByHash(item.Mods[i].Hash) is { } existing)
                    staying.Add(existing);

        if (RollDistinctCorruptedImplicit(rolls, type, item, domainOverride, staying, random) is not { } chosen)
            return (item with { Corrupted = true }, null);

        if (append)
        {
            var mods = item.Mods.ToList();
            int insertAt = implicitIndices.Count > 0
                ? implicitIndices[^1] + 1
                : mods.FindLastIndex(m => m.Section == ModSection.Enchant) + 1;
            mods.Insert(insertAt, chosen);
            return (WithoutLostImplicitSockets(catalog, type, item with { Mods = mods, Corrupted = true }), insertAt);
        }
        if (replaceOne)
        {
            // Retail: an item with several implicits (Eldritch, synthesised, Gilded Fossil, multi-implicit vestigial)
            // has one random implicit replaced while protecting {vestigial} implicits whenever another exists.
            var mods = item.Mods.ToList();
            if (replacedIndex is int at)
            {
                mods[at] = chosen;
                return (WithoutLostImplicitSockets(catalog, type, item with { Mods = mods, Corrupted = true }), at);
            }
            mods.Insert(0, chosen);
            return (WithoutLostImplicitSockets(catalog, type, item with { Mods = mods, Corrupted = true }), 0);
        }
        var replaced = ReplaceImplicits(item, chosen) with { Corrupted = true };
        int replacedAt = replaced.Mods.ToList().FindIndex(m => m.Section == ModSection.Implicit);
        return (WithoutLostImplicitSockets(catalog, type, replaced), replacedAt >= 0 ? replacedAt : null);
    }

    static int PickReplaceableImplicit(ModCatalog mods, IReadOnlyList<ItemMod> itemMods, List<int> indices, Random random)
    {
        var nonVestigial = indices.Where(i => !ItemModStats.IsVestigialImplicit(mods.ByHash(itemMods[i].Hash))).ToList();
        var pool = nonVestigial.Count > 0 ? nonVestigial : indices;
        return pool[random.Next(pool.Count)];
    }

    static ItemMod? RollDistinctCorruptedImplicit(ItemRolls rolls, ItemCatalog.BaseType type, Item item, int? domain,
        IReadOnlyList<ModCatalog.Mod> staying, Random random)
    {
        var pool = rolls.CorruptedImplicitPool(type, item.ItemLevel, domain, item);
        if (staying.Count > 0)
            pool = [.. pool.Where(p => !staying.Any(m => m.Hash == p.Mod.Hash || m.Families.Intersect(p.Mod.Families).Any()))];
        if (pool.Count == 0) return null;
        long pick = random.NextInt64(pool.Sum(p => (long)p.Weight));
        foreach (var (candidate, weight) in pool)
        {
            if (pick < weight) return candidate.Roll(ModSection.Implicit, random);
            pick -= weight;
        }
        return pool[^1].Mod.Roll(ModSection.Implicit, random);
    }

    // Hands of the High Templar loses CorruptUntilFiveImplicits when bricked into a Rare item and keeps only one of
    // its implicits (poewiki); a Vestigial item retaining {vestigial} Can be modified while Corrupted keeps all of them.
    static Item TrimExcessImplicitsAfterBrick(ItemCatalog catalog, Item bricked, int limitBefore, Random random)
    {
        if (limitBefore <= 1 || ItemModStats.ImplicitModifierLimit(bricked, catalog.Mods) > 1
            || ItemModStats.AllowsModificationWhileCorrupted(bricked, catalog.Mods))
            return bricked;
        var implicits = Enumerable.Range(0, bricked.Mods.Count)
            .Where(i => bricked.Mods[i].Section == ModSection.Implicit).ToList();
        if (implicits.Count <= 1) return bricked;
        var vestigial = implicits.Where(i => ItemModStats.IsVestigialImplicit(catalog.Mods.ByHash(bricked.Mods[i].Hash))).ToList();
        int keep = vestigial.Count > 0 ? vestigial[random.Next(vestigial.Count)] : implicits[random.Next(implicits.Count)];
        return bricked with { Mods = [.. bricked.Mods.Where((m, i) => m.Section != ModSection.Implicit || i == keep)] };
    }

    // Replacing a socket-granting implicit (Stygian Vise, Unset Ring, or a Vestigial Abyss socket donor) removes
    // empty implicit sockets whose granting stat is gone.
    static Item WithoutLostImplicitSockets(ItemCatalog catalog, ItemCatalog.BaseType type, Item replaced)
    {
        if (replaced.Sockets.Count == 0 || replaced.Sockets.Any(s => s.Gem is not null))
            return replaced;
        var local = ItemModStats.Local(replaced, catalog.Mods);
        if (type.Id == AbyssJewels.StygianVise || type.HasOneSocket)
        {
            if (!local.ContainsKey(Stat.LocalHasXAbyssSockets) && !local.ContainsKey(Stat.LocalHasXSockets))
                return replaced with { Sockets = [], Links = null };
            return replaced;
        }
        int abyssBefore = replaced.Sockets.Count(s => s.Colour == SocketColour.Abyss);
        if (abyssBefore == 0) return replaced;
        int wantedAbyss = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, SocketLayout.MaximumSockets);
        if (wantedAbyss >= abyssBefore) return replaced;
        var ordinary = replaced.Sockets.Where(s => s.Colour != SocketColour.Abyss).ToList();
        var sockets = new List<ItemSocket>(ordinary.Count + wantedAbyss);
        sockets.AddRange(ordinary);
        for (int i = 0; i < wantedAbyss; i++) sockets.Add(new(SocketColour.Abyss));
        if (sockets.Count == 0) return replaced with { Sockets = [], Links = null };
        IReadOnlyList<byte>? links = null;
        if (replaced.Links is { Count: > 0 } existingLinks)
        {
            var keptLinks = new List<byte>();
            int cursor = 0;
            foreach (byte size in existingLinks)
            {
                int end = Math.Min(cursor + size, replaced.Sockets.Count);
                int nonAbyss = 0;
                for (int i = cursor; i < end; i++)
                    if (replaced.Sockets[i].Colour != SocketColour.Abyss) nonAbyss++;
                cursor = end;
                if (nonAbyss > 0) keptLinks.Add((byte)nonAbyss);
            }
            for (int i = 0; i < wantedAbyss; i++) keptLinks.Add(1);
            links = keptLinks;
        }
        return replaced with { Sockets = sockets, Links = links };
    }

    static Item BrickEquipmentToRare(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        int limitBefore = ItemModStats.ImplicitModifierLimit(item, catalog.Mods);
        var baseItem = PrepareForRareBrick(item);
        if (rolls.Pool(type, baseItem).Count == 0) return item with { Corrupted = true };

        // The rare outcome respects metamods: "Prefixes/Suffixes Cannot Be Changed" keep their side (poewiki "Vaal Orb";
        // Craft of Exile's corrupted_reroll_to_rare is a Chaos Orb, which keeps them).
        var bricked = rolls.Roll(baseItem, ItemRarity.Rare, random, respectMetamods: true);
        var max = rolls.RareMaxAffixes(bricked);
        int targetAffixes = max.Prefix + max.Suffix;
        while (bricked.Mods.Count(m => m.Section == ModSection.Explicit) < targetAffixes
            && rolls.AddAffix(bricked, max, random, respectMetamods: true) is { } added)
        {
            bricked = added;
        }
        bricked = TrimExcessImplicitsAfterBrick(catalog, bricked, limitBefore, random);

        return RerollSockets(catalog, type, bricked, random, maxLinkChance: true) with { Corrupted = true, Identified = true };
    }

    // A kept Heist socket enchant shapes the rerolled sockets like the socket currencies: -3 maximum sockets caps
    // the count, "no red/green/blue sockets" recolours that colour, and "All Sockets Linked" joins them all.
    static Item EnchantedSockets(ItemCatalog catalog, ItemCatalog.BaseType type, Item item, int maxSockets, Random random)
    {
        var mods = catalog.Mods;
        var requirements = catalog.Requirements(type);
        int abyssCount = item.Sockets.Count(s => s.Colour == SocketColour.Abyss);
        ItemSocket[] sockets;
        int ordinaryCount;
        if (abyssCount > 0)
        {
            int cap = Math.Max(abyssCount, Math.Max(1, maxSockets));
            var ordinary = item.Sockets.Where(s => s.Colour != SocketColour.Abyss)
                .Take(Math.Max(0, cap - abyssCount)).ToArray();
            ordinaryCount = ordinary.Length;
            sockets = new ItemSocket[ordinaryCount + abyssCount];
            ordinary.CopyTo(sockets, 0);
            int idx = ordinaryCount;
            foreach (var socket in item.Sockets)
                if (socket.Colour == SocketColour.Abyss) sockets[idx++] = socket;
        }
        else
        {
            sockets = item.Sockets.Take(Math.Max(1, maxSockets)).ToArray();
            ordinaryCount = sockets.Length;
        }
        for (int i = 0; i < ordinaryCount; i++)
            if (CurrencyEffects.ColourBanned(item, mods, sockets[i].Colour))
                sockets[i] = sockets[i] with { Colour = CurrencyEffects.AllowedColour(item, mods, requirements, random) };
        IReadOnlyList<byte>? links = item.Links;
        if (ItemModStats.LocalValue(item, mods, Stat.LocalAllSocketsLinked) != 0)
        {
            if (abyssCount > 0)
            {
                var groups = new List<byte>(1 + abyssCount);
                if (ordinaryCount > 0) groups.Add((byte)ordinaryCount);
                for (int i = 0; i < abyssCount; i++) groups.Add(1);
                links = groups;
            }
            else
                links = [(byte)sockets.Length];
        }
        else if (sockets.Length < item.Sockets.Count && item.Links is not null)
        {
            var groups = new List<byte>();
            int left = ordinaryCount;
            foreach (byte size in item.Links)
            {
                if (left <= 0) break;
                groups.Add((byte)Math.Min(size, left));
                left -= size;
            }
            for (int i = 0; i < abyssCount; i++) groups.Add(1);
            links = groups;
        }
        return item with { Sockets = sockets, Links = links };
    }

    // A rare outcome's sockets and links, when nothing is socketed (never delete player gems): a base of two or more
    // sockets gets them rolled again as a drop's (the Vaal Orb's brick with a 1 in 36 chance of all sockets linked, when
    // asked) while reserving surviving Abyssal socket modifiers (e.g. Vestigial donors) as unlinked slots; single-socket
    // and special bases rebuild from their remaining local mods.
    static Item RerollSockets(ItemCatalog catalog, ItemCatalog.BaseType type, Item bricked, Random random, bool maxLinkChance)
    {
        if (!bricked.Sockets.Any(s => s.Gem is not null))
        {
            var local = ItemModStats.Local(bricked, catalog.Mods);
            int abyssSockets = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, SocketLayout.MaximumSockets);
            int capacity = CurrencyEffects.SocketCapacity(bricked, type);
            if (type.Id == AbyssJewels.StygianVise)
            {
                bricked = AbyssJewels.StygianSockets(bricked, local);
            }
            else if (capacity >= 2 && !type.HasOneSocket)
            {
                int maxSockets = Math.Min(CurrencyEffects.MaximumSockets(bricked, type), SocketLayout.MaximumSockets);
                int eyes = Math.Min(abyssSockets, capacity);
                if (eyes > 0)
                {
                    int totalCap = Math.Max(eyes, maxSockets);
                    int ordinaryCount;
                    bool allOrdinaryLinked = false;
                    IReadOnlyList<ItemSocket>? dropped = null;
                    if (local.ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets))
                    {
                        ordinaryCount = 0;
                    }
                    else if (maxLinkChance && totalCap >= 2 && random.Next(36) == 0)
                    {
                        ordinaryCount = Math.Max(0, totalCap - eyes);
                        allOrdinaryLinked = true;
                    }
                    else
                    {
                        (dropped, _) = catalog.DropSockets(type, bricked.ItemLevel, random);
                        int total = Math.Clamp(dropped.Count, eyes, totalCap);
                        ordinaryCount = total - eyes;
                    }
                    var sockets = new ItemSocket[ordinaryCount + eyes];
                    if (dropped is not null)
                    {
                        for (int i = 0; i < ordinaryCount; i++) sockets[i] = dropped[i];
                    }
                    else if (ordinaryCount > 0)
                    {
                        var requirements = catalog.Requirements(type);
                        for (int i = 0; i < ordinaryCount; i++)
                            sockets[i] = new(SocketColours.Roll(requirements, bricked.ItemLevel, bricked.Quality, random));
                    }
                    for (int i = 0; i < eyes; i++) sockets[ordinaryCount + i] = new(SocketColour.Abyss);
                    var links = new List<byte>(ordinaryCount + eyes);
                    if (ordinaryCount > 0)
                    {
                        if (allOrdinaryLinked) links.Add((byte)ordinaryCount);
                        else links.AddRange(ItemCatalog.RollSocketLinks(ordinaryCount, random));
                    }
                    for (int i = 0; i < eyes; i++) links.Add(1);
                    bricked = bricked with { Sockets = sockets, Links = links };
                    bricked = EnchantedSockets(catalog, type, bricked, totalCap, random);
                }
                else
                {
                    if (maxLinkChance && maxSockets >= 2 && random.Next(36) == 0)
                    {
                        var requirements = catalog.Requirements(type);
                        var sockets = new ItemSocket[maxSockets];
                        for (int i = 0; i < maxSockets; i++)
                            sockets[i] = new(SocketColours.Roll(requirements, bricked.ItemLevel, bricked.Quality, random));
                        bricked = bricked with { Sockets = sockets, Links = [(byte)maxSockets] };
                    }
                    else
                    {
                        var (sockets, links) = catalog.DropSockets(type, bricked.ItemLevel, random);
                        bricked = bricked with { Sockets = sockets, Links = links };
                    }
                    bricked = EnchantedSockets(catalog, type, bricked, maxSockets, random);
                }
            }
            else if (abyssSockets > 0 && type.Components.Contains("Sockets"))
            {
                bricked = AbyssJewels.EquipmentSockets(bricked, type, catalog, local, random);
            }
            else
            {
                // Reconcile single-socket or socketless bases from surviving local mods so bricking uniques with
                // extra/custom sockets (e.g. Darkness Enthroned, Voidfletcher, Uul-Netol's Vow) strips sockets whose
                // granting unique mods were removed.
                int fixedSockets = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXSockets), 0, SocketLayout.MaximumSockets);
                if (fixedSockets > 0 && type.Components.Contains("Sockets"))
                {
                    var requirements = catalog.Requirements(type);
                    var fixedList = new ItemSocket[fixedSockets];
                    for (int i = 0; i < fixedSockets; i++)
                        fixedList[i] = new(SocketColours.Roll(requirements, bricked.ItemLevel, bricked.Quality, random));
                    bricked = bricked with { Sockets = fixedList, Links = ItemCatalog.RollSocketLinks(fixedSockets, random) };
                }
                else
                    bricked = bricked with { Sockets = [], Links = null };
            }
        }
        return bricked;
    }

    // Maps & MapKeys (Normal/Magic/Rare/Unique):
    // Non-unique 4 equal outcomes:
    //   0: no change
    //   1: add a map corruption implicit after the existing implicits (poewiki, 3.29)
    //   2: 8-mod corrupted rare (4 prefixes + 4 suffixes)
    //   3: reroll rare (4-6 affixes); T1-15: 50% chance of +1 tier, T16: ~2.25% chance of a Vaal Temple Map
    // Unique maps:
    //   0/3: no change, 1: unidentified (keeping unique mods), 2: brick to 4-6 mod rare of the same base.
    static Item CorruptMap(ItemCatalog catalog, ItemRolls rolls, MapDevice? maps, ItemCatalog.BaseType type, Item item, Random random)
    {
        if (item.Rarity == ItemRarity.Unique)
        {
            switch (random.Next(4))
            {
                case 1:
                    return item with { Corrupted = true, Identified = false };
                case 2:
                {
                    var baseItem = PrepareForRareBrick(item);
                    if (rolls.Pool(type, baseItem).Count == 0) return item with { Corrupted = true };
                    return rolls.Roll(baseItem, ItemRarity.Rare, random, respectMetamods: false) with
                    {
                        Corrupted = true,
                        Identified = true,
                    };
                }
                default:
                    return item with { Corrupted = true };
            }
        }

        switch (random.Next(4))
        {
            case 0:
                return item with { Corrupted = true };

            case 1:
            {
                if (rolls.RollCorruptedImplicit(type, item.ItemLevel, random, null, item) is not { } corruption)
                    return item with { Corrupted = true };
                var mods = item.Mods.ToList();
                int at = mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
                mods.Insert(at, corruption);
                return item with { Mods = mods, Corrupted = true };
            }

            case 2:
            {
                if (rolls.Pool(type, item).Count == 0) return item with { Corrupted = true };
                return rolls.Roll(item, ItemRarity.Rare, random, shape: (8, 4), respectMetamods: false) with
                {
                    Corrupted = true,
                    Identified = true,
                };
            }

            default:
                return CorruptMapRerollAndUpgradeTier(catalog, rolls, maps, type, item, random);
        }
    }

    static Item CorruptMapRerollAndUpgradeTier(ItemCatalog catalog, ItemRolls rolls, MapDevice? maps,
        ItemCatalog.BaseType type, Item item, Random random)
    {
        var nextType = MapTierUpgradeApplies(maps, type, random) ? UpgradeMapTierBase(catalog, maps, type, random) : null;
        var effectiveType = nextType ?? type;
        var target = item;
        if (nextType is not null && nextType.Hash != type.Hash)
        {
            target = target with
            {
                TypeHash = nextType.Hash,
                Components = nextType.Components,
                VisualIdentity = nextType.VisualIdentity,
            };
            if (nextType.Implicits is { Count: > 0 } nextImplicits)
            {
                var nonImplicits = target.Mods.Where(m => m.Section != ModSection.Implicit).ToList();
                var rolledImplicits = nextImplicits.Select(m => m.Roll(ModSection.Implicit, random));
                target = target with { Mods = [.. rolledImplicits, .. nonImplicits] };
            }
        }

        if (rolls.Pool(effectiveType, target).Count == 0)
            return target with { Corrupted = true, Identified = true };

        return rolls.Roll(target, ItemRarity.Rare, random, respectMetamods: false) with
        {
            Corrupted = true,
            Identified = true,
        };
    }

    // poewiki Vaal Orb (3.29): tier 1-15 maps gain a tier 50% of the time; a tier 16 map becomes a Vaal Temple Map
    // with a low chance. The wiki gives "2% to 2.5%"; 2.25% is our estimate.
    const double MapTierUpgradeChance = 0.5, VaalTempleChance = 0.0225;

    static bool MapTierUpgradeApplies(MapDevice? maps, ItemCatalog.BaseType type, Random random)
    {
        int? tier = maps?.Atlas?.TierOf(type.Hash) ?? maps?.AreaOf(type.Hash)?.Tier;
        return random.NextDouble() < (tier == 16 ? VaalTempleChance : MapTierUpgradeChance);
    }

    static ItemCatalog.BaseType? UpgradeMapTierBase(ItemCatalog catalog, MapDevice? maps, ItemCatalog.BaseType type, Random random)
    {
        var atlas = maps?.Atlas;
        if (atlas?.TierOf(type.Hash) is int keyTier)
        {
            if (atlas.IsSpecialKey(type.Hash)) return null;
            if (keyTier is >= 1 and <= 15)
            {
                if (catalog.Find($"{MapKeyPrefix}{keyTier + 1}") is { Supported: true } nextKey) return nextKey;
                if (atlas.KeyOfTier(keyTier + 1) is uint nextHash && catalog.ByHash(nextHash) is { Supported: true } byHash)
                    return byHash;
                return null;
            }
            if (keyTier == 16)
                return catalog.Find(MapKeyVaalTemple) is { Supported: true } vaalTemple ? vaalTemple : null;
            return null;
        }

        if (maps?.AreaOf(type.Hash) is { } area && type.Id.StartsWith(MapWorldsPrefix, StringComparison.Ordinal))
        {
            if (area.Tier is >= 1 and <= 15)
            {
                int nextTier = area.Tier + 1;
                var candidates = catalog.All.Where(b => b.Supported
                    && b.Id.StartsWith(MapWorldsPrefix, StringComparison.Ordinal)
                    && maps.AreaOf(b.Hash)?.Tier == nextTier).ToList();
                if (candidates.Count > 0) return candidates[random.Next(candidates.Count)];
                return catalog.Find($"{MapKeyPrefix}{nextTier}") is { Supported: true } fallbackKey ? fallbackKey : null;
            }
            if (area.Tier == 16 && !type.Id.Equals(MapWorldsVaalTemple, StringComparison.OrdinalIgnoreCase))
                return catalog.Find(MapWorldsVaalTemple) is { Supported: true } legacyTemple ? legacyTemple : null;
        }

        return null;
    }

    // Jewels (Standard Crimson/Viridian/Cobalt, Abyss, Cluster, Prismatic, Timeless, Unique):
    // 4 equal outcomes:
    //   0: no change
    //   1: GenerationType=5 corrupted implicit (Domain 10 for Jewel incl. Cluster, Domain 13 for AbyssJewel; preserves Cluster enchants)
    //   2: brick to corrupted rare (3-4 affixes, preserves fractured mods & Cluster enchants)
    //   3: transform to a corruption-exclusive unique jewel matching base (Crimson/Viridian/Cobalt only; Abyss/Cluster/etc. -> no change)
    static Item CorruptJewel(ItemRolls rolls, UniqueCatalog uniques, Func<string, double>? uniqueWeight,
        ItemCatalog.BaseType type, Item item, Random random)
    {
        switch (random.Next(4))
        {
            case 0:
                return item with { Corrupted = true };

            case 1:
            {
                int domain = type.Class == "AbyssJewel" ? AbyssJewelDomain : JewelDomain;
                if (rolls.RollCorruptedImplicit(type, item.ItemLevel, random, domain) is not { } chosen)
                    return item with { Corrupted = true };
                return ReplaceCorruptedImplicit(item, chosen, random) with { Corrupted = true };
            }

            case 2:
            {
                var baseItem = PrepareForRareBrick(item);
                // Bricking a unique Cluster Jewel (e.g. Voices) back to rare needs base Cluster passive/theme enchants.
                if (type.Cluster is { } cluster && !baseItem.Mods.Any(m => m.Section == ModSection.Enchant))
                    baseItem = baseItem with { Mods = [.. cluster.Roll(random), .. baseItem.Mods] };
                if (rolls.Pool(type, baseItem).Count == 0) return item with { Corrupted = true };
                return rolls.Roll(baseItem, ItemRarity.Rare, random, respectMetamods: true) with
                {
                    Corrupted = true,
                    Identified = true,
                };
            }

            default:
                return TransformToCorruptedUniqueJewel(uniques, uniqueWeight, type, item, random);
        }
    }

    internal static IReadOnlyList<UniqueCatalog.Definition> CorruptedUniqueJewelPool(UniqueCatalog uniques, string baseTypeId)
    {
        if (baseTypeId is not (CrimsonJewel or ViridianJewel or CobaltJewel))
            return [];

        var result = new List<UniqueCatalog.Definition>();
        foreach (var def in uniques.All)
        {
            if (!def.Corrupted || def.Mirrored
                || !def.BaseTypeId.Equals(baseTypeId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (def.EncounterOnly && !CorruptedOutcomeEncounterOnlyJewels.Contains(def.Name))
                continue;
            if (def.Name.StartsWith("Replica ", StringComparison.Ordinal) || ExcludedCorruptedUniqueJewels.Contains(def.Name))
                continue;
            result.Add(def);
        }
        return result;
    }

    static Item TransformToCorruptedUniqueJewel(UniqueCatalog uniques, Func<string, double>? uniqueWeight,
        ItemCatalog.BaseType type, Item item, Random random)
    {
        var eligible = CorruptedUniqueJewelPool(uniques, type.Id);
        if (eligible.Count == 0) return item with { Corrupted = true };

        var candidates = new List<(UniqueCatalog.Definition Definition, double Weight)>(eligible.Count);
        foreach (var def in eligible)
        {
            double w = uniqueWeight?.Invoke(def.Name) ?? 1.0;
            candidates.Add((def, w > 0 ? w : 1.0));
        }

        double pick = random.NextDouble() * candidates.Sum(c => c.Weight);
        var chosen = candidates[^1].Definition;
        foreach (var (def, weight) in candidates)
        {
            if (pick < weight) { chosen = def; break; }
            pick -= weight;
        }

        return uniques.Create(chosen, random) is { } created
            ? created with { ItemLevel = item.ItemLevel, Corrupted = true, Identified = true }
            : item with { Corrupted = true };
    }

    // A unique bricked into a rare keeps the unique's art (retail: a bricked unique still looks like the unique, as the
    // Djinn-Touched brick above) but loses its hidden mods and its Foulborn mark (a rare is no Foulborn unique: the
    // client would still draw the Foulborn icon from the mods flag), as an Ancient Orb's reforge drops it.
    static Item PrepareForRareBrick(Item item)
    {
        var mods = item.Rarity == ItemRarity.Unique
            ? item.Mods.Where(m => m.Section != ModSection.Hidden).ToArray()
            : item.Mods;
        return item with
        {
            Mods = mods,
            Foulborn = false,
        };
    }

    /// <summary>A twice corrupted unique (an Atlas Anomaly's gift): two corruption implicit outcomes, never the brick to a
    /// rare. The first is the Vaal Orb's own implicit outcome (<see cref="CorruptEquipmentImplicit"/>, with its Eldritch and
    /// special-socket handling); the second adds another corruption implicit of a different mod family. ESTIMATED: no source
    /// gives the double-corruption rules, and the repo had no helper. Null for what a Vaal Orb refuses (corrupted, mirrored,
    /// vestigial or unmodifiable items) and for what is not corruptible equipment. Jewels (ItemClasses CanBeDoubleCorrupted)
    /// are left out as local policy: their implicits come from another mod domain.</summary>
    public static Item? CorruptTwice(ItemCatalog catalog, ItemRolls rolls, Item item, Random random)
    {
        if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored || catalog.ByHash(item.TypeHash) is not { Supported: true } type
            || type.Unmodifiable || !type.CanBeCorrupted || !type.CanBeMirrored || type.Class is "Jewel" or "AbyssJewel"
            || item.Components.Contains("SkillGem") || item.Components.Contains("Flask") || !item.Components.Contains("Mods"))
            return null;
        var (result, firstIndex) = CorruptEquipmentImplicitCore(catalog, rolls, type, item, random, domainOverride: null, excludeReplaceIndex: null);
        var taken = result.Mods.Where(m => m.Section == ModSection.Implicit).ToList();
        if (taken.Count == 0) return null;
        int limit = ItemModStats.ImplicitModifierLimit(result, catalog.Mods);
        if (limit > 1 || (ItemModStats.AllowsModificationWhileCorrupted(result, catalog.Mods) && taken.Count >= 5))
            return CorruptEquipmentImplicitCore(catalog, rolls, type, result, random, domainOverride: null, excludeReplaceIndex: firstIndex).Item;
        var staying = taken.Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        if (RollDistinctCorruptedImplicit(rolls, type, result, null, staying, random) is not { } second)
            return result;
        var mods = result.Mods.ToList();
        mods.Insert(mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1, second);
        return result with { Mods = mods };
    }

    static Item ReplaceImplicits(Item item, ItemMod implicitMod)
    {
        var kept = item.Mods.Where(m => m.Section != ModSection.Implicit).ToList();
        int insertAt = kept.FindLastIndex(m => m.Section == ModSection.Enchant) + 1;
        kept.Insert(insertAt, implicitMod);
        return item with { Mods = kept };
    }

    // As on equipment, an item with several implicits (a corrupted jewel's corrupted implicits, a synthesised
    // implicit, Gilded Fossil) has one random existing implicit replaced instead of all of them.
    static Item ReplaceCorruptedImplicit(Item item, ItemMod implicitMod, Random random)
    {
        var indices = new List<int>();
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Implicit) indices.Add(i);
        if (indices.Count <= 1) return ReplaceImplicits(item, implicitMod);
        var mods = item.Mods.ToList();
        mods[indices[random.Next(indices.Count)]] = implicitMod;
        return item with { Mods = mods };
    }

}
