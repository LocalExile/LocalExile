using GameServer.Core.Protocol.Instance;

/// <summary>
/// Orb of Chance (<c>Metadata/Items/Currency/CurrencyUpgradeRandomly</c>) upgrade pipeline with chance-to-Unique
/// support on top of the documented Magic/Rare rule (<c>Agents/docs/re/chance-coe.md</c> and
/// <see cref="ItemRolls.Chance"/>).
/// <para>
/// Maintains a cached, zero-per-roll-allocation lookup of chanceable <see cref="UniqueCatalog.Definition"/> candidates
/// per <c>BaseItemTypes.Id</c>, excluding boss/encounter-only, corrupted-only, mirrored, Replica, Foulborn, uncreatable
/// and zero-weight uniques. When a base has no chanceable uniques, falls straight through to
/// <see cref="ItemRolls.Chance"/> with zero wasted work.
/// </para>
/// </summary>
public static class OrbOfChanceUnique
{
    /// <summary>
    /// Estimated base probability of rolling a Unique on a capped base (<c>TotalWeight &gt;= PoolWeightCap</c>) in PoE 3.29
    /// (~0.4%, 1 in 250). Live rolls read <see cref="ActiveBaseUniqueChance"/> from
    /// <c>system_settings.chance_orb_base_unique_chance_pct</c>.
    /// Bases whose chanceable uniques sum to less than <c>PoolWeightCap</c> (~0.406, just under one T5's 0.42 weight)
    /// scale proportionally by <c>TotalWeight / PoolWeightCap</c> as in the gold gambling model.
    /// </summary>
    [Obsolete("Use ActiveBaseUniqueChance for the configured probability.")]
    public const double BaseUniqueChance = 0.004;

    /// <summary>Live base probability of rolling a Unique on a capped base from <c>system_settings</c>.</summary>
    public static double ActiveBaseUniqueChance =>
        SystemSettings.Default.ChanceOrbBaseUniqueChancePct / 100.0;

    /// <summary>One chanceable unique definition and its active drop weight.</summary>
    public readonly record struct ChanceableCandidate(UniqueCatalog.Definition Definition, double Weight);

    /// <summary>Immutable per-base candidate table for zero-allocation Orb of Chance rolls.</summary>
    public sealed class BaseUniquePool
    {
        public BaseUniquePool(ChanceableCandidate[] candidates, double totalWeight)
            : this(candidates, totalWeight, ItemDrops.DefaultUniquePoolWeightCap) { }

        public BaseUniquePool(ChanceableCandidate[] candidates, double totalWeight, double poolWeightCap)
        {
            Candidates = candidates;
            TotalWeight = totalWeight;
            PoolWeightCap = double.IsFinite(poolWeightCap) && poolWeightCap > 0
                ? poolWeightCap
                : ItemDrops.DefaultUniquePoolWeightCap;
        }

        public ChanceableCandidate[] Candidates { get; }
        public double TotalWeight { get; }
        public double PoolWeightCap { get; }

        /// <summary>Effective probability that an Orb of Chance on this base upgrades to a Unique.</summary>
        public double EffectiveUniqueChance =>
            Candidates.Length == 0 || TotalWeight <= 0
                ? 0.0
                : Math.Clamp(ActiveBaseUniqueChance * Math.Min(1.0, TotalWeight / PoolWeightCap), 0.0, 1.0);
    }

    sealed record CacheSnapshot(
        ItemCatalog Catalog,
        UniqueCatalog Uniques,
        long ItemRevision,
        long UniqueRevision,
        long DropRevision,
        Dictionary<string, BaseUniquePool> ByBase);

    sealed class CacheSlot
    {
        public CacheSnapshot? Snapshot;
    }

    static readonly RuleTable<ItemDrops, CacheSlot> Cache = new();

    /// <summary>
    /// Applies an Orb of Chance to <paramref name="item"/> using <paramref name="random"/> (deterministic under
    /// Hinekora's Lock foresight). Returns <c>null</c> when the target is refused before spending the orb.
    /// </summary>
    public static Item? Apply(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques,
        ItemDrops drops, Item item, Random random)
    {
        if (!TryAdmit(catalog, rolls, item, out var type))
            return null;

        if (TryRollUnique(catalog, uniques, drops, type, item, random, guaranteed: false) is { } uniqueItem)
            return uniqueItem;

        return rolls.Chance(item, random);
    }

    /// <summary>
    /// Attempts to upgrade <paramref name="item"/> into a chanceable Unique of its base type, shared by
    /// <see cref="Apply"/>, Crafting Bench <c>Action 7</c> ("Reroll the Rarity of a non-Unique item"), and Ritual's
    /// Omen of Fortune (<paramref name="guaranteed"/> = <c>true</c>). Returns <c>null</c> when the target is
    /// ineligible (Synthesised, Fractured, Unique, or no chanceable pool) or when the probability roll does not hit.
    /// </summary>
    public static Item? TryRollUnique(ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops,
        Item item, Random random, bool guaranteed = false)
    {
        if (item.Rarity == ItemRarity.Unique
            || catalog.ByHash(item.TypeHash) is not { Supported: true, Unmodifiable: false } type
            || !type.Components.Contains("Mods")
            || type.Components.Contains("Flask")
            || type.Components.Contains("Tincture"))
            return null;

        return TryRollUnique(catalog, uniques, drops, type, item, random, guaranteed);
    }

    static Item? TryRollUnique(ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops,
        ItemCatalog.BaseType type, Item item, Random random, bool guaranteed)
    {
        // Synthesised and Fractured bases cannot chance into Uniques in PoE 3.29.
        if (item.Synthesised || item.FracturedCount > 0 || ItemRolls.HasRunesmithingEnchant(item, catalog))
            return null;

        if (CandidatesFor(catalog, uniques, drops, type.Id) is not { Candidates.Length: > 0, TotalWeight: > 0 } pool)
            return null;

        if (!guaranteed)
        {
            double uniqueChance = pool.EffectiveUniqueChance;
            if (uniqueChance <= 0 || random.NextDouble() >= uniqueChance)
                return null;
        }

        var chosen = PickCandidate(pool, random);
        return TryBuildChancedUnique(catalog, uniques, type, item, chosen.Definition, random);
    }

    /// <summary>
    /// Returns the cached chanceable unique pool for <paramref name="baseTypeId"/>, or <c>null</c> when the base has
    /// no chanceable uniques. Zero allocations on cache hit.
    /// </summary>
    public static BaseUniquePool? CandidatesFor(ItemCatalog catalog, UniqueCatalog uniques,
        ItemDrops drops, string baseTypeId)
    {
        if (string.IsNullOrEmpty(baseTypeId))
            return null;
        return GetCache(catalog, uniques, drops).ByBase.TryGetValue(baseTypeId, out var pool) ? pool : null;
    }

    /// <summary>
    /// Determines whether <paramref name="definition"/> is eligible to be created by an Orb of Chance.
    /// Excludes encounter/boss/vendor/quest-only, corrupted-only, mirrored, Replica, Foulborn, Timeless,
    /// unsupported/unmodifiable, uncreatable (no client word/art identity), and zero-weight uniques.
    /// </summary>
    public static bool IsChanceable(UniqueCatalog.Definition definition, ItemCatalog catalog,
        UniqueCatalog uniques, Func<string, double> uniqueWeight, out double weight)
    {
        weight = 0;
        if (definition.EncounterOnly
            || definition.Corrupted
            || definition.RollCorruptedImplicit
            || definition.Mirrored)
            return false;

        if (string.IsNullOrWhiteSpace(definition.Name) || string.IsNullOrWhiteSpace(definition.BaseTypeId))
            return false;

        if (definition.Name.StartsWith("Replica ", StringComparison.OrdinalIgnoreCase)
            || definition.Name.StartsWith("Foulborn ", StringComparison.OrdinalIgnoreCase))
            return false;

        if (definition.BaseTypeId.Equals(TimelessJewelCatalog.BaseId, StringComparison.OrdinalIgnoreCase))
            return false;

        if (catalog.Find(definition.BaseTypeId) is not { Supported: true, Unmodifiable: false } baseType
            || !baseType.Components.Contains("Mods")
            || baseType.Components.Contains("Flask")
            || baseType.Components.Contains("Tincture")
            || baseType.Class == "MapKey")
            return false;

        if (uniques.NameWord(definition) is null)
            return false;

        double w = uniqueWeight(definition.Name);
        if (!double.IsFinite(w) || w <= 0)
            return false;

        weight = w;
        return true;
    }

    /// <summary>
    /// Builds a fresh base-to-candidates lookup for a given weight function. Used internally to populate the cached
    /// snapshot and exposed for deterministic unit tests with custom weights.
    /// </summary>
    public static Dictionary<string, BaseUniquePool> BuildLookup(ItemCatalog catalog, UniqueCatalog uniques,
        Func<string, double> uniqueWeight) =>
        BuildLookup(catalog, uniques, uniqueWeight, ItemDrops.DefaultUniquePoolWeightCap);

    public static Dictionary<string, BaseUniquePool> BuildLookup(ItemCatalog catalog, UniqueCatalog uniques,
        Func<string, double> uniqueWeight, double poolWeightCap)
    {
        var grouped = new Dictionary<string, List<ChanceableCandidate>>(StringComparer.OrdinalIgnoreCase);
        var all = uniques.All;
        for (int i = 0; i < all.Count; i++)
        {
            var definition = all[i];
            if (!IsChanceable(definition, catalog, uniques, uniqueWeight, out double weight))
                continue;

            // Multi-base variant uniques (e.g. Beacon of Madness across Two-Toned Boots bases): index each variant
            // under its own base so UniqueCatalog.Create never changes the chanced item's TypeHash.
            if (definition.Variants is { Length: > 0 } variants && HasAlternateVariantBase(variants))
            {
                for (int v = 0; v < variants.Length; v++)
                {
                    var variant = variants[v];
                    string variantBaseId = variant.BaseTypeId ?? definition.BaseTypeId;
                    if (catalog.Find(variantBaseId) is not { Supported: true, Unmodifiable: false } variantBase
                        || !variantBase.Components.Contains("Mods")
                        || variantBase.Components.Contains("Flask")
                        || variantBase.Components.Contains("Tincture"))
                        continue;

                    var pinned = definition with { BaseTypeId = variantBase.Id, CreationVariant = variant.Name };
                    AddCandidate(grouped, variantBase.Id, new ChanceableCandidate(pinned, weight));
                }
                continue;
            }

            if (catalog.Find(definition.BaseTypeId) is { } canonicalBase)
                AddCandidate(grouped, canonicalBase.Id, new ChanceableCandidate(definition, weight));
        }

        var result = new Dictionary<string, BaseUniquePool>(grouped.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (baseId, list) in grouped)
        {
            double total = 0;
            for (int i = 0; i < list.Count; i++)
                total += list[i].Weight;
            if (total > 0)
                result[baseId] = new BaseUniquePool([.. list], total, poolWeightCap);
        }
        return result;
    }

    /// <summary>Selects a candidate from <paramref name="pool"/> by weight with zero allocations.</summary>
    public static ChanceableCandidate PickCandidate(BaseUniquePool pool, Random random)
    {
        var candidates = pool.Candidates;
        if (candidates.Length == 1)
            return candidates[0];

        double pick = random.NextDouble() * pool.TotalWeight;
        for (int i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            if (pick < candidate.Weight)
                return candidate;
            pick -= candidate.Weight;
        }
        return candidates[^1];
    }

    static bool TryAdmit(ItemCatalog catalog, ItemRolls rolls, Item item, out ItemCatalog.BaseType type)
    {
        type = null!;
        if (item.Rarity != ItemRarity.Normal
            || ItemModStats.IsLockedByCorruption(item, catalog.Mods)
            || item.Mirrored
            || item.Vestigial
            || !item.Components.Contains("Mods")
            || item.Components.Contains("Flask")
            || item.Components.Contains("Tincture")
            || rolls.HasEldritchImplicit(item))
            return false;

        if (catalog.ByHash(item.TypeHash) is not { Supported: true, Unmodifiable: false } found
            || !found.Components.Contains("Mods")
            || rolls.Pool(found, item).Count == 0)
            return false;

        type = found;
        return true;
    }

    internal static Item? TryBuildChancedUnique(ItemCatalog catalog, UniqueCatalog uniques,
        ItemCatalog.BaseType targetType, Item target, UniqueCatalog.Definition definition, Random random)
    {
        if (uniques.Create(definition with { ItemLevel = target.ItemLevel }, random) is not { } created)
            return null;

        if (created.TypeHash != target.TypeHash)
            return null;

        bool keepTargetImplicits = definition.Implicits is null;
        var mergedMods = new List<ItemMod>(created.Mods.Count + target.Mods.Count);
        for (int i = 0; i < target.Mods.Count; i++)
        {
            var m = target.Mods[i];
            if (m.Section == ModSection.Enchant || (keepTargetImplicits && m.Section == ModSection.Implicit))
                mergedMods.Add(m);
        }
        for (int i = 0; i < created.Mods.Count; i++)
        {
            var m = created.Mods[i];
            if (m.Section == ModSection.Enchant || (keepTargetImplicits && m.Section == ModSection.Implicit))
                continue;
            mergedMods.Add(m);
        }

        var chanced = created with
        {
            ItemLevel = target.ItemLevel,
            Quality = target.Quality,
            AlternateQualityType = target.AlternateQualityType,
            DefenceBaseRoll = target.DefenceBaseRoll,
            Sockets = target.Sockets,
            Links = target.Links,
            Influences = target.Influences | created.Influences,
            SkinTransferSource = target.SkinTransferSource,
            MemoryStrands = target.MemoryStrands,
            Intangibility = target.Intangibility,
            Split = target.Split,
            Note = target.Note,
            ContentData = target.ContentData,
            Corrupted = target.Corrupted,
            Mods = mergedMods,
            Identified = true,
        };

        // Only invoke UniqueCatalog.WithUniqueSockets when the unique itself mandates fixed sockets (Tabula Rasa
        // 6W6L, Kaom's Heart/Roots/Grey Spire no-sockets, Wraithlord Abyssal, Malachai's Artifice/The Squire all-white,
        // Maloney's Mechanism / The Geomantic Gyre fixed socket count). Ordinary Unset Ring / Ornate Quiver uniques
        // whose base implicit grants local_has_X_sockets must keep their existing socket colour and gem untouched.
        if (!RequiresUniqueFixedSockets(chanced, targetType, definition, catalog))
            return chanced;

        bool hasSocketedGem = false;
        for (int i = 0; i < target.Sockets.Count; i++)
        {
            if (target.Sockets[i].Gem is not null)
            {
                hasSocketedGem = true;
                break;
            }
        }

        var withFixedSockets = UniqueCatalog.WithUniqueSockets(chanced, targetType, catalog, random, fixedOnly: true);
        if (!hasSocketedGem || ReferenceEquals(withFixedSockets, chanced))
            return withFixedSockets;

        bool noWhite = ItemModStats.Local(chanced, catalog.Mods).ContainsKey(Stat.LocalSocketsCannotBeWhite);
        var preserved = new ItemSocket[withFixedSockets.Sockets.Count];
        for (int i = 0; i < preserved.Length; i++)
            preserved[i] = withFixedSockets.Sockets[i];

        for (int i = 0; i < target.Sockets.Count; i++)
        {
            var gem = target.Sockets[i].Gem;
            if (gem is null)
                continue;
            if (i >= preserved.Length)
                return null;
            var nextColour = preserved[i].Colour;
            if (nextColour == SocketColour.Abyss)
                return null;
            if (nextColour == SocketColour.White)
            {
                preserved[i] = preserved[i] with { Gem = gem };
                continue;
            }
            var targetColour = target.Sockets[i].Colour;
            if (targetColour == SocketColour.Abyss || (noWhite && targetColour == SocketColour.White))
                return null;
            // Count-expanding/fixed-count uniques without a fixed colour constraint (e.g. Maloney's Mechanism,
            // The Geomantic Gyre) roll random colours; preserve the socketed slot's colour so the gem stays legal.
            preserved[i] = new ItemSocket(targetColour, gem);
        }

        return withFixedSockets with { Sockets = preserved };
    }

    static bool RequiresUniqueFixedSockets(Item chanced, ItemCatalog.BaseType targetType,
        UniqueCatalog.Definition definition, ItemCatalog catalog)
    {
        if (chanced.Rarity == ItemRarity.Unique
            && targetType.Id == "Metadata/Items/Armours/BodyArmours/BodyInt1")
        {
            bool hasExplicit = false;
            for (int i = 0; i < chanced.Mods.Count; i++)
            {
                if (chanced.Mods[i].Section == ModSection.Explicit)
                {
                    hasExplicit = true;
                    break;
                }
            }
            if (!hasExplicit)
                return true;
        }

        bool uniqueOwnsImplicits = definition.Implicits is not null;
        for (int i = 0; i < chanced.Mods.Count; i++)
        {
            var mod = chanced.Mods[i];
            if (mod.Section is not (ModSection.Explicit or ModSection.Hidden)
                && !(uniqueOwnsImplicits && mod.Section == ModSection.Implicit))
                continue;
            if (catalog.Mods.ByHash(mod.Hash) is not { } row)
                continue;
            for (int s = 0; s < row.Stats.Count; s++)
            {
                if (row.Stats[s].Id is Stat.LocalHasNoSockets
                    or Stat.LocalHasXAbyssSockets
                    or Stat.LocalCannotHaveNonAbyssalSockets
                    or Stat.LocalSixLinkedRandomSockets
                    or Stat.LocalAllSocketsAreWhite
                    or Stat.LocalHasXSockets)
                    return true;
            }
        }

        return false;
    }

    static bool HasAlternateVariantBase(UniqueCatalog.Variant[] variants)
    {
        for (int i = 0; i < variants.Length; i++)
            if (!string.IsNullOrEmpty(variants[i].BaseTypeId))
                return true;
        return false;
    }

    static void AddCandidate(Dictionary<string, List<ChanceableCandidate>> grouped,
        string baseId, ChanceableCandidate candidate)
    {
        if (!grouped.TryGetValue(baseId, out var list))
            grouped[baseId] = list = [];
        list.Add(candidate);
    }

    // Build a cold or invalidated chance pool before the bench takes the global save lock.
    internal static void PreparePools(ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops) =>
        _ = GetCache(catalog, uniques, drops);

    static CacheSnapshot GetCache(ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops)
    {
        var slot = Cache.GetOrCreateValue(drops);
        long itemRev = catalog.Revision;
        long uniqueRev = uniques.Revision;
        long dropRev = drops.PoolRevision;
        var current = Volatile.Read(ref slot.Snapshot);
        if (current is not null
            && ReferenceEquals(current.Catalog, catalog)
            && ReferenceEquals(current.Uniques, uniques)
            && current.ItemRevision == itemRev
            && current.UniqueRevision == uniqueRev
            && current.DropRevision == dropRev)
            return current;

        lock (slot)
        {
            itemRev = catalog.Revision;
            uniqueRev = uniques.Revision;
            dropRev = drops.PoolRevision;
            current = slot.Snapshot;
            if (current is not null
                && ReferenceEquals(current.Catalog, catalog)
                && ReferenceEquals(current.Uniques, uniques)
                && current.ItemRevision == itemRev
                && current.UniqueRevision == uniqueRev
                && current.DropRevision == dropRev)
                return current;

            var rebuilt = new CacheSnapshot(
                catalog, uniques, itemRev, uniqueRev, dropRev,
                BuildLookup(catalog, uniques, drops.UniqueWeight, drops.EffectiveUniquePoolWeightCap()));
            Volatile.Write(ref slot.Snapshot, rebuilt);
            return rebuilt;
        }
    }
}
