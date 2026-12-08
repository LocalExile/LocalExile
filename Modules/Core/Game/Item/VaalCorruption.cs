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
    /// <summary>What a corruption returns when it destroys its target: the use removes the item (Items.CommitDestroy).</summary>
    public static readonly Item Destroyed = new(0, [], 0);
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
        if (item.Mirrored || item.Vestigial || catalog.ByHash(item.TypeHash) is not { Supported: true } type)
            return null;
        if (item.Corrupted)
            return CanRecorrupt(catalog, item) ? CorruptGlimpse(catalog, rolls, uniques, type, uniqueWeight, item, random) : null;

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

        if (type.Class is "Jewel" or "AbyssJewel")
            return type.CanBeCorrupted ? CorruptJewel(rolls, uniques, uniqueWeight, type, item, random) : null;

        if ((type.CanBeMirrored || type.Class == "FishingRod") && type.CanBeCorrupted)
            return CorruptEquipment(catalog, rolls, uniques, type, item, random);

        return null;
    }

    const string GlimpseModifier = "CorruptUntilFiveImplicits";
    const string GlimpseImplicitPrefix = "UniqueSpecialCorruption";
    // Native special rows, with the published pool weights. Legacy increased item quantity is not available.
    static readonly (string Id, int Weight)[] GlimpseImplicits =
    [
        ("AreaOfEffect_", 1000), ("SkillEffectDuration", 1000), ("SocketedGemsManaMultiplier_", 1000),
        ("CooldownRecoverySpeed__", 500), ("AdditionalProjectile", 200), ("AuraEffect", 1000),
        ("CurseEffect___", 1000), ("SocketedGemLevel", 500), ("AllMinCharges", 500),
        ("NearbyEnemiesBlinded", 500), ("NearbyEnemiesMalediction", 200), ("NearbyEnemiesCrushed", 500),
    ];

    public static bool CanRecorrupt(ItemCatalog catalog, Item item) =>
        item is { Corrupted: true, Identified: true, Rarity: ItemRarity.Unique, Mirrored: false, Vestigial: false }
        && catalog.ByHash(item.TypeHash) is { Supported: true, Class: "Helmet" }
        && HasGlimpseModifier(catalog, item);

    static bool HasGlimpseModifier(ItemCatalog catalog, Item item)
        => catalog.Mods.ById(GlimpseModifier) is { } permission
            && item.Mods.Any(mod => mod.Section is ModSection.Explicit or ModSection.Implicit && mod.Hash == permission.Hash);

    static Item CorruptGlimpse(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques,
        ItemCatalog.BaseType type, Func<string, double>? uniqueWeight, Item item, Random random)
    {
        var mods = item.Mods.ToList();
        ushort permission = catalog.Mods.ById(GlimpseModifier)!.Hash;
        int[] implicitSlots = Enumerable.Range(0, mods.Count)
            .Where(i => mods[i].Section == ModSection.Implicit && mods[i].Hash != permission).ToArray();
        bool Special(ItemMod mod) => mod.Section == ModSection.Implicit
            && catalog.Mods.ByHash(mod.Hash)?.Id.StartsWith(GlimpseImplicitPrefix, StringComparison.Ordinal) == true;
        switch (random.Next(4))
        {
            case 0:
                int replace = implicitSlots.Length == 0 ? -1 : implicitSlots[random.Next(implicitSlots.Length)];
                var choices = GlimpseImplicits.Select(entry => (Mod: catalog.Mods.ById(GlimpseImplicitPrefix + entry.Id), entry.Weight))
                    .Where(entry => entry.Mod is { } row && !implicitSlots.Any(i => i != replace && mods[i].Hash == row.Hash))
                    .ToArray();
                if (choices.Length == 0) return item;
                int pick = random.Next(choices.Sum(entry => entry.Weight));
                foreach (var (row, weight) in choices)
                {
                    if (pick >= weight) { pick -= weight; continue; }
                    var rolled = row!.Roll(ModSection.Implicit, random);
                    if (replace >= 0) mods[replace] = rolled;
                    else mods.Insert(mods.FindLastIndex(mod => mod.Section == ModSection.Enchant) + 1, rolled);
                    return item with { Mods = mods };
                }
                return item;

            case 1:
                int[] explicitSlots = Enumerable.Range(0, mods.Count)
                    .Where(i => mods[i].Section == ModSection.Explicit || mods[i].Hash == permission).ToArray();
                if (explicitSlots.Length == 0) return item;
                mods.RemoveAt(explicitSlots[random.Next(explicitSlots.Length)]);
                return item with { Mods = mods };

            case 2:
                // Keep the item's actual sockets where the new helmet permits them. A fixed layout that
                // cannot hold the current socketed gems must not be selected.
                var helmets = uniques.All.Where(def => def.Name != "Glimpse of Chaos" && !def.EncounterOnly
                        && !def.Mirrored && !def.Corrupted
                        && catalog.Find(def.BaseTypeId) is { Supported: true, Class: "Helmet" } other
                        && other.DropLevel <= item.ItemLevel)
                    .Select(def => (Definition: def, Weight: uniqueWeight?.Invoke(def.Name) ?? 1))
                    .Where(entry => entry.Weight > 0).ToList();
                while (helmets.Count > 0)
                {
                    double weight = random.NextDouble() * helmets.Sum(entry => entry.Weight);
                    int at = 0;
                    while (at < helmets.Count - 1 && weight >= helmets[at].Weight)
                        weight -= helmets[at++].Weight;
                    var definition = helmets[at].Definition;
                    helmets.RemoveAt(at);
                    if (uniques.Create(definition, random) is not { } next
                        || catalog.ByHash(next.TypeHash) is not { } nextType) continue;
                    var local = ItemModStats.Local(next, catalog.Mods);
                    bool fixedSockets = nextType.HasOneSocket
                        || local.GetValueOrDefault(Stat.LocalHasXSockets) != 0
                        || local.GetValueOrDefault(Stat.LocalHasXAbyssSockets) != 0;
                    bool keepSockets = !fixedSockets && item.Sockets.Count <= CurrencyEffects.SocketCapacity(next, nextType);
                    if (!keepSockets && item.Sockets.Any(socket => socket.Gem is not null)) continue;
                    var implicits = mods.Where(Special).ToArray();
                    return next with
                    {
                        Corrupted = true, ItemLevel = item.ItemLevel, Quality = item.Quality,
                        Sockets = keepSockets ? item.Sockets : next.Sockets,
                        Links = keepSockets ? item.Links : next.Links,
                        Mods = implicits.Length == 0 ? next.Mods
                            : [.. next.Mods.Where(mod => mod.Section == ModSection.Enchant), .. implicits,
                                .. next.Mods.Where(mod => mod.Section is not (ModSection.Implicit or ModSection.Enchant))],
                    };
                }
                return item;

            default:
                ItemInfluence[] influences = [ItemInfluence.Shaper, ItemInfluence.Elder, ItemInfluence.Crusader,
                    ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord];
                int first = random.Next(influences.Length);
                int second = (first + 1 + random.Next(influences.Length - 1)) % influences.Length;
                var influence = influences[first] | (random.Next(2) == 0 ? ItemInfluence.None : influences[second]);
                var rare = BrickEquipmentToRare(catalog, rolls, type, item with
                {
                    ItemLevel = 100, Influences = influence,
                    Mods = mods.Where(mod => mod.Section == ModSection.Enchant || Special(mod)).ToArray(),
                }, random);
                return rare.Rarity == ItemRarity.Rare ? rare with { Influences = ItemInfluence.None } : item;
        }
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

    /// <summary>The Djinn-Touched Vaal Orb (poewiki, 3.29 behaviour; its Twice Corrupted state is 3.30's): a unique
    /// weapon, armour, jewellery, quiver or jewel, corrupted or not, is corrupted with one outcome (weights above): no
    /// change; one random empty socket to a random non-white colour; a corrupted implicit, up to two implicits and two
    /// corrupted ones (an item with two has one replaced at random; one with only its base's implicit may keep it); or
    /// bricked into a rare of the base with six affixes, rerolled sockets and links, the unique's art, its implicits (two
    /// at most) and a corrupted one when it had none. Null when refused.</summary>
    public static Item? DjinnCorrupt(ItemCatalog catalog, ItemRolls rolls, Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Unique || item.Mirrored || item.Vestigial || !item.Identified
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
        // The brick: the unique's hidden mods go, its art stays; its implicits but two at most. A rare is no Foulborn unique.
        var implicits = item.Mods.Where(m => m.Section == ModSection.Implicit).Take(2).ToList();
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
        int? replace = implicits.Count >= 2 ? implicits[random.Next(implicits.Count)]
            : implicits.Count == 1 && !corruptedOnly && !keepBase ? implicits[0] : null;
        var staying = implicits.Where(i => i != replace).Select(i => catalog.Mods.ByHash(item.Mods[i].Hash)).OfType<ModCatalog.Mod>().ToList();
        int? domain = type.Class switch { "AbyssJewel" => AbyssJewelDomain, "Jewel" => JewelDomain, _ => null };
        var pool = rolls.CorruptedImplicitPool(type, item.ItemLevel, domain)
            .Where(p => !staying.Any(m => m.Hash == p.Mod.Hash || m.Families.Intersect(p.Mod.Families).Any())).ToList();
        if (pool.Count == 0) return item with { Corrupted = true };
        long pick = random.NextInt64(pool.Sum(p => (long)p.Weight));
        var chosen = pool[^1].Mod;
        foreach (var (candidate, weight) in pool)
        {
            if (pick < weight) { chosen = candidate; break; }
            pick -= weight;
        }
        var mods = item.Mods.ToList();
        var rolled = chosen.Roll(ModSection.Implicit, random);
        if (replace is int at)
        {
            mods[at] = rolled;
            // Two implicits at most ("Items Corrupted this way can have up to 2 Implicit Modifiers"): more go at random.
            var others = implicits.Where(i => i != at).ToList();
            var dropped = new HashSet<int>();
            while (others.Count > 1)
            {
                int gone = random.Next(others.Count);
                dropped.Add(others[gone]);
                others.RemoveAt(gone);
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
        if (item.Corrupted || item.Mirrored || item.Vestigial || !item.Identified || item.Sockets.Any(s => s.Gem is not null)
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
    // corrupted_add_modifier with 2); a jewel's from its own corrupted domain.
    static Item TwoCorruptedImplicits(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        int? domain = type.Class switch { "AbyssJewel" => AbyssJewelDomain, "Jewel" => JewelDomain, _ => null };
        var pool = rolls.CorruptedImplicitPool(type, item.ItemLevel, domain).ToList();
        var chosen = new List<ItemMod>();
        while (chosen.Count < 2 && pool.Count > 0)
        {
            long pick = random.NextInt64(pool.Sum(p => (long)p.Weight));
            var mod = pool[^1].Mod;
            foreach (var (candidate, weight) in pool)
            {
                if (pick < weight) { mod = candidate; break; }
                pick -= weight;
            }
            chosen.Add(mod.Roll(ModSection.Implicit, random));
            pool.RemoveAll(p => p.Mod.Hash == mod.Hash || p.Mod.Families.Intersect(mod.Families).Any());
        }
        if (chosen.Count == 0) return item with { Corrupted = true };
        var implicits = Enumerable.Range(0, item.Mods.Count).Where(i => item.Mods[i].Section == ModSection.Implicit).ToList();
        if (implicits.Count > chosen.Count)
        {
            // More implicits than come (synthesised, Eldritch): as many random ones are replaced in place
            // (Craft of Exile's disableImplicits(2)), as the Vaal Orb replaces one.
            var mods = item.Mods.ToList();
            foreach (var mod in chosen)
            {
                int at = random.Next(implicits.Count);
                mods[implicits[at]] = mod;
                implicits.RemoveAt(at);
            }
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
        var baseItem = PrepareForRareBrick(type, item);
        if (type.Cluster is { } cluster && !baseItem.Mods.Any(m => m.Section == ModSection.Enchant))
            baseItem = baseItem with { Mods = [.. cluster.Roll(random), .. baseItem.Mods] };
        if (baseItem.Influences == ItemInfluence.None && baseItem.FracturedCount == 0 && !rolls.HasEldritchImplicit(baseItem))
        {
            var open = Influences.Where(i => rolls.TagsWith(type, i).Count > type.Tags.Count).ToArray();
            if (open.Length > 0) baseItem = baseItem with { Influences = open[random.Next(open.Length)] };
        }
        if (rolls.Pool(type, baseItem).Count == 0) return item with { Corrupted = true };
        var rare = rolls.Roll(baseItem, ItemRarity.Rare, random, respectMetamods: true);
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

    static Item CorruptEquipmentImplicit(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        if (rolls.RollCorruptedImplicit(type, item.ItemLevel, random) is not { } chosen)
            return item with { Corrupted = true };
        if (rolls.HasEldritchImplicit(item) || item.Mods.Count(m => m.Section == ModSection.Implicit) > 1)
        {
            // Retail: an item with several implicits (Eldritch, synthesised, Gilded Fossil) has one random implicit
            // replaced (poewiki "Corrupted").
            var implicitIndices = new List<int>();
            for (int i = 0; i < item.Mods.Count; i++)
                if (item.Mods[i].Section == ModSection.Implicit)
                    implicitIndices.Add(i);

            var mods = item.Mods.ToList();
            if (implicitIndices.Count > 0)
                mods[implicitIndices[random.Next(implicitIndices.Count)]] = chosen;
            else
                mods.Insert(0, chosen);
            return WithoutLostImplicitSockets(catalog, type, item with { Mods = mods, Corrupted = true });
        }
        return WithoutLostImplicitSockets(catalog, type, ReplaceImplicits(item, chosen) with { Corrupted = true });
    }

    // Replacing a socket-granting base implicit (Stygian Vise / Unset Ring) removes empty implicit sockets.
    static Item WithoutLostImplicitSockets(ItemCatalog catalog, ItemCatalog.BaseType type, Item replaced)
    {
        if (replaced.Sockets.Count > 0 && !replaced.Sockets.Any(s => s.Gem is not null)
            && (type.Id == AbyssJewels.StygianVise || type.HasOneSocket))
        {
            var local = ItemModStats.Local(replaced, catalog.Mods);
            if (!local.ContainsKey(Stat.LocalHasXAbyssSockets) && !local.ContainsKey(Stat.LocalHasXSockets))
                replaced = replaced with { Sockets = [], Links = null };
        }
        return replaced;
    }

    static Item BrickEquipmentToRare(ItemCatalog catalog, ItemRolls rolls, ItemCatalog.BaseType type, Item item, Random random)
    {
        var baseItem = PrepareForRareBrick(type, item);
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

        return RerollSockets(catalog, type, bricked, random, maxLinkChance: true) with { Corrupted = true, Identified = true };
    }

    // A rare outcome's sockets and links, when nothing is socketed (never delete player gems): a base of two or more
    // sockets gets them rolled again as a drop's (the Vaal Orb's brick with a 1 in 36 chance of all sockets linked, when
    // asked), the others keep only the sockets their remaining mods grant (a bricked Darkness Enthroned, Tombfist or
    // Stygian Vise loses its unique's abyssal sockets).
    static Item RerollSockets(ItemCatalog catalog, ItemCatalog.BaseType type, Item bricked, Random random, bool maxLinkChance)
    {
        if (!bricked.Sockets.Any(s => s.Gem is not null))
        {
            int capacity = CurrencyEffects.SocketCapacity(bricked, type);
            if (capacity >= 2 && !type.HasOneSocket && type.Id != AbyssJewels.StygianVise)
            {
                int maxSockets = Math.Min(CurrencyEffects.MaximumSockets(bricked, type), SocketLayout.MaximumSockets);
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
            }
            else
            {
                // Reconcile single-socket, Stygian Vise, or socketless bases from surviving local mods so bricking
                // uniques with extra/abyssal/custom sockets (e.g. Darkness Enthroned, Voidfletcher, Uul-Netol's Vow)
                // strips sockets whose granting unique mods were removed.
                var local = ItemModStats.Local(bricked, catalog.Mods);
                if (type.Id == AbyssJewels.StygianVise)
                {
                    bricked = AbyssJewels.StygianSockets(bricked, local);
                }
                else
                {
                    int abyssSockets = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, SocketLayout.MaximumSockets);
                    int fixedSockets = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXSockets), 0, SocketLayout.MaximumSockets);
                    if (abyssSockets > 0)
                        bricked = AbyssJewels.EquipmentSockets(bricked, type, catalog, local, random);
                    else if (fixedSockets > 0 && type.Components.Contains("Sockets"))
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
                    var baseItem = PrepareForRareBrick(type, item);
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
                return ReplaceImplicits(item, chosen) with { Corrupted = true };
            }

            case 2:
            {
                var baseItem = PrepareForRareBrick(type, item);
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
            if (!def.Corrupted || def.Mirrored || def.EncounterOnly
                || !def.BaseTypeId.Equals(baseTypeId, StringComparison.OrdinalIgnoreCase))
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

    // A unique bricked into a rare loses its hidden mods and its Foulborn mark (a rare is no Foulborn unique: the client
    // would still draw the Foulborn icon from the mods flag), as an Ancient Orb's reforge drops it.
    static Item PrepareForRareBrick(ItemCatalog.BaseType type, Item item)
    {
        var mods = item.Rarity == ItemRarity.Unique
            ? item.Mods.Where(m => m.Section != ModSection.Hidden).ToArray()
            : item.Mods;
        return item with
        {
            VisualIdentity = type.VisualIdentity,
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
        if (item.Corrupted || item.Mirrored || item.Vestigial || catalog.ByHash(item.TypeHash) is not { Supported: true } type
            || type.Unmodifiable || !type.CanBeCorrupted || !type.CanBeMirrored || type.Class is "Jewel" or "AbyssJewel"
            || item.Components.Contains("SkillGem") || item.Components.Contains("Flask") || !item.Components.Contains("Mods"))
            return null;
        var result = CorruptEquipmentImplicit(catalog, rolls, type, item, random);
        var taken = result.Mods.Where(m => m.Section == ModSection.Implicit).ToList();
        if (taken.Count == 0) return null;
        var families = taken.SelectMany(m => catalog.Mods.ByHash(m.Hash)?.Families ?? []).ToHashSet();
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (rolls.RollCorruptedImplicit(type, item.ItemLevel, random) is not { } second
                || taken.Any(m => m.Hash == second.Hash)
                || (catalog.Mods.ByHash(second.Hash)?.Families ?? []).Any(families.Contains)) continue;
            var mods = result.Mods.ToList();
            mods.Insert(mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1, second);
            return result with { Mods = mods };
        }
        return result;
    }

    static Item ReplaceImplicits(Item item, ItemMod implicitMod)
    {
        var kept = item.Mods.Where(m => m.Section != ModSection.Implicit).ToList();
        int insertAt = kept.FindLastIndex(m => m.Section == ModSection.Enchant) + 1;
        kept.Insert(insertAt, implicitMod);
        return item with { Mods = kept };
    }

}
