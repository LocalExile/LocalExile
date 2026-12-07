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
    /// Base probability of rolling a Unique when the target base has full drop weight (<c>TotalWeight &gt;= 1.0</c>).
    /// Bases whose chanceable uniques sum to less than <c>1.0</c> scale proportionally by <c>TotalWeight</c>
    /// (matching <see cref="ItemDrops.PickUnique"/>), so T0-only bases stay appropriately rare while common bases
    /// succeed at roughly 1-2%.
    /// </summary>
    public const double BaseUniqueChance = 0.02;

    /// <summary>One chanceable unique definition and its active drop weight.</summary>
    public readonly record struct ChanceableCandidate(UniqueCatalog.Definition Definition, double Weight);

    /// <summary>Immutable per-base candidate table for zero-allocation Orb of Chance rolls.</summary>
    public sealed class BaseUniquePool(ChanceableCandidate[] candidates, double totalWeight)
    {
        public ChanceableCandidate[] Candidates { get; } = candidates;
        public double TotalWeight { get; } = totalWeight;

        /// <summary>Effective probability that an Orb of Chance on this base upgrades to a Unique.</summary>
        public double EffectiveUniqueChance =>
            Candidates.Length == 0 || TotalWeight <= 0
                ? 0.0
                : BaseUniqueChance * Math.Min(1.0, TotalWeight);
    }

    sealed record CacheSnapshot(
        ItemCatalog Catalog,
        UniqueCatalog Uniques,
        ItemDrops Drops,
        long ItemRevision,
        long UniqueRevision,
        long DropRevision,
        Dictionary<string, BaseUniquePool> ByBase);

    static readonly Lock CacheLock = new();
    static CacheSnapshot? _cache;

    /// <summary>
    /// Applies an Orb of Chance to <paramref name="item"/> using <paramref name="random"/> (deterministic under
    /// Hinekora's Lock foresight). Returns <c>null</c> when the target is refused before spending the orb.
    /// </summary>
    public static Item? Apply(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques,
        ItemDrops drops, Item item, Random random)
    {
        if (!TryAdmit(catalog, rolls, item, out var type))
            return null;

        var cache = GetCache(catalog, uniques, drops);
        if (cache.ByBase.TryGetValue(type.Id, out var pool)
            && pool.Candidates.Length > 0
            && pool.TotalWeight > 0)
        {
            double uniqueChance = pool.EffectiveUniqueChance;
            if (uniqueChance > 0 && random.NextDouble() < uniqueChance)
            {
                var chosen = PickCandidate(pool, random);
                if (TryBuildChancedUnique(catalog, uniques, type, item, chosen.Definition, random) is { } uniqueItem)
                    return uniqueItem;
            }
        }

        return rolls.Chance(item, random);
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
            || baseType.Components.Contains("Tincture"))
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
        Func<string, double> uniqueWeight)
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
                result[baseId] = new BaseUniquePool([.. list], total);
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
            || item.Corrupted
            || item.Mirrored
            || item.Vestigial
            || !item.Components.Contains("Mods")
            || item.Components.Contains("Flask")
            || item.Components.Contains("Tincture"))
            return false;

        if (catalog.ByHash(item.TypeHash) is not { Supported: true, Unmodifiable: false } found
            || !found.Components.Contains("Mods")
            || rolls.Pool(found, item).Count == 0)
            return false;

        type = found;
        return true;
    }

    static Item? TryBuildChancedUnique(ItemCatalog catalog, UniqueCatalog uniques,
        ItemCatalog.BaseType targetType, Item target, UniqueCatalog.Definition definition, Random random)
    {
        if (uniques.Create(definition with { ItemLevel = target.ItemLevel }, random) is not { } created)
            return null;

        if (created.TypeHash != target.TypeHash)
            return null;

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
            Synthesised = target.Synthesised,
            Identified = true,
        };

        // Enforce mandatory unique socket overrides (Tabula Rasa 6W6L, Kaom's Heart no-sockets, Abyssal/fixed sockets)
        // when no gems are socketed in the target; ordinary uniques keep the target's exact sockets and links.
        bool hasSocketedGem = false;
        for (int i = 0; i < target.Sockets.Count; i++)
        {
            if (target.Sockets[i].Gem is not null)
            {
                hasSocketedGem = true;
                break;
            }
        }

        if (!hasSocketedGem)
            chanced = UniqueCatalog.WithUniqueSockets(chanced, targetType, catalog, random, fixedOnly: true);

        return chanced;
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

    static CacheSnapshot GetCache(ItemCatalog catalog, UniqueCatalog uniques, ItemDrops drops)
    {
        long itemRev = catalog.Revision;
        long uniqueRev = uniques.Revision;
        long dropRev = drops.PoolRevision;
        var current = Volatile.Read(ref _cache);
        if (current is not null
            && ReferenceEquals(current.Catalog, catalog)
            && ReferenceEquals(current.Uniques, uniques)
            && ReferenceEquals(current.Drops, drops)
            && current.ItemRevision == itemRev
            && current.UniqueRevision == uniqueRev
            && current.DropRevision == dropRev)
            return current;

        lock (CacheLock)
        {
            itemRev = catalog.Revision;
            uniqueRev = uniques.Revision;
            dropRev = drops.PoolRevision;
            current = _cache;
            if (current is not null
                && ReferenceEquals(current.Catalog, catalog)
                && ReferenceEquals(current.Uniques, uniques)
                && ReferenceEquals(current.Drops, drops)
                && current.ItemRevision == itemRev
                && current.UniqueRevision == uniqueRev
                && current.DropRevision == dropRev)
                return current;

            var rebuilt = new CacheSnapshot(
                catalog, uniques, drops, itemRev, uniqueRev, dropRev,
                BuildLookup(catalog, uniques, drops.UniqueWeight));
            Volatile.Write(ref _cache, rebuilt);
            return rebuilt;
        }
    }
}
