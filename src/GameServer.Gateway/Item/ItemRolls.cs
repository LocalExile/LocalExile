using System.Collections.Immutable;
using System.Text.Json;
using GameServer.Modding;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// Magic and rare items (Agents/docs/protocol/13-items.md §2b). Affixes come from Mods.dat: the base's ModDomain,
/// GenerationType 1 (prefix) or 2 (suffix), Level at most the item level, not essence-only, a weight above 0 for the
/// item's tags (<see cref="ModCatalog.Mod.WeightFor"/>) and no family already on the item. Each affix is drawn by weight
/// from every mod still allowed, so prefixes and suffixes compete. Magic: 1-2 affixes, at most one of each. Rare: 4-6
/// by default (jewels 3-4), at most the configured prefix/suffix caps (three/three and two/two by default), and a name
/// from Words.dat word lists 1 (prefix) and 2 (suffix), drawn by the same tag weights.
/// </summary>
public sealed class ItemRolls
{
    readonly ItemCatalog catalog;
    readonly string folder;
    readonly SystemSettings? settings;

    public ItemRolls(ItemCatalog catalog, string folder = "data", SystemSettings? settings = null)
    {
        this.catalog = catalog;
        this.folder = folder;
        this.settings = settings;
        _settings = settings ?? SystemSettings.Default;
        _words = LoadWords(folder);
        _compiledRareWords = CompileRareWords(_words);
        _influenceTags = LoadInfluenceTags(folder);
        _influenceTagIds = CompileInfluenceTagIds(_influenceTags);
        _mirrorMapTypes = LoadMirrorMapTypes();
        _tables = BuildTables(catalog.Revision, catalog.Mods.Revision);
    }

    readonly SystemSettings _settings;
    readonly Lock _tablesLock = new();
    readonly record struct CompiledRareWord(uint Key, int List, (ushort TagId, int Weight)[] SpawnWeights);
    sealed record CachedRareNames(uint[] PrefixKeys, long[] PrefixCum, uint[] SuffixKeys, long[] SuffixCum);

    sealed class CompiledPool
    {
        public readonly (ModCatalog.Mod Mod, int Weight)[] Entries;
        public readonly long[] CumAll;
        public readonly long[] CumPrefix;
        public readonly long[] CumSuffix;
        public readonly Dictionary<int, int[]> FamilyMembers;
        public readonly Dictionary<ushort, int> IndexByHash;
        public readonly Dictionary<ushort, int[]>? CollidingHashes;
        public readonly bool HasGenerationWeights;

        public CompiledPool((ModCatalog.Mod Mod, int Weight)[] entries)
        {
            Entries = entries;
            int n = entries.Length;
            CumAll = new long[n];
            CumPrefix = new long[n];
            CumSuffix = new long[n];
            IndexByHash = new Dictionary<ushort, int>(n);
            Dictionary<ushort, List<int>>? collisions = null;
            var famLists = new Dictionary<int, List<int>>(n / 3 + 4);
            long sumAll = 0, sumPre = 0, sumSuf = 0;
            bool hasGen = false;
            for (int i = 0; i < n; i++)
            {
                var (mod, w) = entries[i];
                sumAll += w;
                if (mod.GenerationType == Prefix) sumPre += w;
                else if (mod.GenerationType == Suffix) sumSuf += w;
                CumAll[i] = sumAll;
                CumPrefix[i] = sumPre;
                CumSuffix[i] = sumSuf;
                if (!IndexByHash.TryAdd(mod.Hash, i))
                {
                    collisions ??= [];
                    if (!collisions.TryGetValue(mod.Hash, out var list))
                        collisions[mod.Hash] = list = [IndexByHash[mod.Hash]];
                    list.Add(i);
                }
                if (mod.GenerationWeights.Count > 0) hasGen = true;
                var fams = mod.Families;
                for (int f = 0; f < fams.Count; f++)
                {
                    int fid = fams[f];
                    if (!famLists.TryGetValue(fid, out var list)) famLists[fid] = list = new List<int>(6);
                    list.Add(i);
                }
            }
            if (collisions is not null)
            {
                CollidingHashes = new Dictionary<ushort, int[]>(collisions.Count);
                foreach (var (h, list) in collisions) CollidingHashes[h] = [.. list];
            }
            HasGenerationWeights = hasGen;
            FamilyMembers = new Dictionary<int, int[]>(famLists.Count);
            foreach (var (fid, list) in famLists) FamilyMembers[fid] = [.. list];
        }

        /// <summary>RNG-exact O(m log m + log N) weighted draw excluding <paramref name="usedHashes"/>,
        /// <paramref name="usedFamilies"/>, and any capped side, preserving the exact index order of <see cref="Entries"/>.</summary>
        public ModCatalog.Mod? DrawExact(bool allowPrefix, bool allowSuffix,
            HashSet<uint> usedHashes, HashSet<int> usedFamilies, Random rng)
        {
            int n = Entries.Length;
            if (n == 0 || (!allowPrefix && !allowSuffix)) return null;
            long[] cum = allowPrefix && allowSuffix ? CumAll : allowPrefix ? CumPrefix : CumSuffix;
            long baseTotal = cum[n - 1];
            if (baseTotal <= 0) return null;

            // Step 1 fast path: nothing excluded yet -> single binary search.
            if (usedHashes.Count == 0 && usedFamilies.Count == 0)
                return Entries[UpperBound(cum, 0, n - 1, rng.NextInt64(baseTotal))].Mod;

            // Gather excluded indices from the small set of used families + used hashes.
            int needed = 0;
            foreach (int fam in usedFamilies)
                if (FamilyMembers.TryGetValue(fam, out var members)) needed += members.Length;
            foreach (uint h in usedHashes)
            {
                ushort key = (ushort)h;
                if (CollidingHashes is not null && CollidingHashes.TryGetValue(key, out var allIdx)) needed += allIdx.Length;
                else if (IndexByHash.ContainsKey(key)) needed++;
            }
            if (needed == 0)
                return Entries[UpperBound(cum, 0, n - 1, rng.NextInt64(baseTotal))].Mod;

            Span<int> excluded = needed <= 256 ? stackalloc int[needed] : new int[needed];
            int exCount = 0;
            foreach (int fam in usedFamilies)
            {
                if (!FamilyMembers.TryGetValue(fam, out var members)) continue;
                for (int i = 0; i < members.Length; i++) excluded[exCount++] = members[i];
            }
            foreach (uint h in usedHashes)
            {
                ushort key = (ushort)h;
                if (CollidingHashes is not null && CollidingHashes.TryGetValue(key, out var allIdx))
                {
                    for (int i = 0; i < allIdx.Length; i++) excluded[exCount++] = allIdx[i];
                }
                else if (IndexByHash.TryGetValue(key, out int idx))
                {
                    excluded[exCount++] = idx;
                }
            }
            if (exCount == 0)
                return Entries[UpperBound(cum, 0, n - 1, rng.NextInt64(baseTotal))].Mod;

            var exSpan = excluded[..exCount];
            exSpan.Sort();
            // Deduplicate and keep only indices with positive active weight on the open side(s).
            int unique = 0;
            long exTotal = 0;
            int prev = -1;
            for (int i = 0; i < exSpan.Length; i++)
            {
                int idx = exSpan[i];
                if (idx == prev) continue;
                prev = idx;
                var entry = Entries[idx];
                bool active = entry.Mod.GenerationType == Prefix ? allowPrefix : allowSuffix;
                if (!active || entry.Weight <= 0) continue;
                exSpan[unique++] = idx;
                exTotal += entry.Weight;
            }
            long availTotal = baseTotal - exTotal;
            if (availTotal <= 0) return null;
            long pick = rng.NextInt64(availTotal);

            // Find the non-excluded gap [lo, hi] containing pick: avail(e_j) = cum[e_j] - sum_{t<=j} w(e_t).
            long exclBefore = 0;
            int lo = 0;
            int hi = n - 1;
            for (int j = 0; j < unique; j++)
            {
                int ej = exSpan[j];
                long w = Entries[ej].Weight;
                long availAtE = cum[ej] - (exclBefore + w);
                if (availAtE <= pick)
                {
                    exclBefore += w;
                    lo = ej + 1;
                }
                else
                {
                    hi = ej - 1;
                    break;
                }
            }
            return Entries[UpperBound(cum, lo, hi, pick + exclBefore)].Mod;
        }

        static int UpperBound(long[] cum, int lo, int hi, long target)
        {
            while (lo < hi)
            {
                int mid = (lo + hi) >>> 1;
                if (target < cum[mid]) hi = mid;
                else lo = mid + 1;
            }
            return lo;
        }
    }

    sealed record RollTables(
        long ItemRevision,
        long ModRevision,
        Dictionary<int, ModCatalog.Mod[]> AffixesByDomain,
        Dictionary<int, ModCatalog.Mod[]> CorruptedImplicitsByDomain,
        System.Collections.Concurrent.ConcurrentDictionary<int, ModTagBits> BaseTagBits,
        System.Collections.Concurrent.ConcurrentDictionary<(int Domain, int Level, ModTagBits Tags), CompiledPool> Pools,
        System.Collections.Concurrent.ConcurrentDictionary<(int Domain, int Level, ModTagBits Tags, string AtlasTag), CompiledPool> AtlasPools,
        System.Collections.Concurrent.ConcurrentDictionary<ModTagBits, CachedRareNames> RareNames);
    RollTables _tables;

    static CompiledRareWord[] CompileRareWords(List<Word> words)
    {
        var list = new List<CompiledRareWord>();
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.List is not (1 or 2)) continue;
            var sw = new (ushort, int)[w.SpawnWeights.Count];
            for (int j = 0; j < sw.Length; j++)
                sw[j] = (ModTagRegistry.Id(w.SpawnWeights[j].Tag), w.SpawnWeights[j].Weight);
            list.Add(new(w.Key, w.List, sw));
        }
        return [.. list];
    }

    static Dictionary<(int Class, int Influence), ushort> CompileInfluenceTagIds(Dictionary<(int Class, int Influence), string> tags)
    {
        var map = new Dictionary<(int, int), ushort>(tags.Count);
        foreach (var (k, v) in tags) map[k] = ModTagRegistry.Id(v);
        return map;
    }

    RollTables CurrentTables()
    {
        long itemRev = catalog.Revision;
        long modRev = catalog.Mods.Revision;
        var current = Volatile.Read(ref _tables);
        if (current.ItemRevision == itemRev && current.ModRevision == modRev)
            return current;
        lock (_tablesLock)
        {
            itemRev = catalog.Revision;
            modRev = catalog.Mods.Revision;
            current = _tables;
            if (current.ItemRevision == itemRev && current.ModRevision == modRev)
                return current;
            var rebuilt = BuildTables(itemRev, modRev);
            Volatile.Write(ref _tables, rebuilt);
            return rebuilt;
        }
    }

    RollTables BuildTables(long itemRev, long modRev)
    {
        var allMods = catalog.Mods.All;
        var affixes = allMods
            .Where(m => m.GenerationType is Prefix or Suffix && !m.EssenceOnly)
            .GroupBy(m => m.Domain)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var corrupted = allMods
            .Where(m => m.GenerationType == CorruptedImplicit)
            .GroupBy(m => m.Domain)
            .ToDictionary(g => g.Key, g => g.ToArray());
        return new(itemRev, modRev, affixes, corrupted, new(), new(), new(), new());
    }

    public const int Prefix = 1, Suffix = 2;

    /// <summary>Mods.dat GenerationType for corrupted implicit modifiers.</summary>
    public const int CorruptedImplicit = 5;

    /// <summary>Mods.dat GenerationType for the two Eldritch influences: Searing Exarch and Eater of Worlds.</summary>
    public const int ExarchImplicit = 28, EaterImplicit = 29;

    /// <summary>A Words.dat row: the key the client looks it up by (HASH32), its text and spawn weights.</summary>
    public sealed record Word(uint Key, string Text, int List, IReadOnlyList<(string Tag, int Weight)> SpawnWeights);

    private readonly List<Word> _words;
    private readonly CompiledRareWord[] _compiledRareWords;

    /// <summary>Words.dat: rare name words (lists 1 and 2) and the other lists.</summary>
    public IReadOnlyList<Word> Words => _words;
    private readonly Dictionary<(int Class, int Influence), string> _influenceTags;
    private readonly Dictionary<(int Class, int Influence), ushort> _influenceTagIds;

    // Kept with its earlier signature for compiled mods.
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> CorruptedImplicitPool(
        ItemCatalog.BaseType type, int itemLevel, int? domainOverride = null) =>
        CorruptedImplicitPool(type, itemLevel, domainOverride, null);

    /// <summary>The GenerationType 5 (corrupted implicit) mods that can roll on <paramref name="type"/> at
    /// <paramref name="itemLevel"/>, filtered by domain, level bounds (<c>Level &lt;= itemLevel &lt;= MaxLevel</c>)
    /// and positive spawn weight for the base's tags.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> CorruptedImplicitPool(
        ItemCatalog.BaseType type, int itemLevel, int? domainOverride, Item? item)
    {
        int domain = domainOverride ?? type.ModDomain;
        if (!CurrentTables().CorruptedImplicitsByDomain.TryGetValue(domain, out var domainMods)) return [];
        // An item's non-explicit mods add item tags (as in ItemPool), e.g. an implicit that makes a map infected_map.
        IReadOnlySet<string> tags = type.Tags;
        if (item is not null)
        {
            HashSet<string>? merged = null;
            foreach (var mod in item.Mods)
                if (mod.Section != ModSection.Explicit && catalog.Mods.ByHash(mod.Hash) is { AddedTags.Count: > 0 } row)
                    (merged ??= new HashSet<string>(type.Tags)).UnionWith(row.AddedTags);
            if (merged is not null) tags = merged;
        }
        var result = new List<(ModCatalog.Mod, int)>();
        for (int i = 0; i < domainMods.Length; i++)
        {
            var m = domainMods[i];
            if (m.Level > itemLevel || itemLevel > m.MaxLevel) continue;
            int weight = m.WeightFor(tags);
            if (weight > 0) result.Add((m, weight));
        }
        return result;
    }

    // Kept with its earlier signature for compiled mods.
    public ItemMod? RollCorruptedImplicit(ItemCatalog.BaseType type, int itemLevel, Random random, int? domainOverride = null) =>
        RollCorruptedImplicit(type, itemLevel, random, domainOverride, null);

    public ItemMod? RollCorruptedImplicit(ItemCatalog.BaseType type, int itemLevel, Random random, int? domainOverride, Item? item)
    {
        var pool = CorruptedImplicitPool(type, itemLevel, domainOverride, item);
        if (pool.Count == 0) return null;
        long pick = random.NextInt64(pool.Sum(entry => (long)entry.Weight));
        foreach (var (mod, weight) in pool)
        {
            if (pick < weight) return mod.Roll(ModSection.Implicit, random);
            pick -= weight;
        }
        return null;
    }

    /// <summary>The affixes that can roll on this base at this item level. Influence mods are ordinary affixes behind a
    /// tag per item class (InfluenceTags.dat: boots_shaper, ring_eyrie …), so an influence opens them.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> Pool(ItemCatalog.BaseType t, int itemLevel,
        ItemInfluence influences = ItemInfluence.None) => Pool(t, itemLevel, influences, null);

    /// <summary>The same with a tag the item itself has beyond its base's: a cluster jewel's theme, behind which its
    /// notables are. Its own overload: mods built against the three-parameter one keep working.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> Pool(ItemCatalog.BaseType t, int itemLevel,
        ItemInfluence influences, string? tag) =>
        PoolWithTags(t, itemLevel, influences, tag is { Length: > 0 } ? [tag] : []);

    ModTagBits BaseTagBitsOf(RollTables tables, ItemCatalog.BaseType t) =>
        tables.BaseTagBits.GetOrAdd(t.Row, static (_, bt) => ModTagRegistry.Build(bt.Tags), t);

    ModTagBits TagBitsWith(RollTables tables, ItemCatalog.BaseType t, ItemInfluence influences, IReadOnlyCollection<string>? extra)
    {
        var bits = BaseTagBitsOf(tables, t);
        if (influences != ItemInfluence.None)
        {
            Span<ushort> infIds = stackalloc ushort[8];
            int count = 0;
            ushort max = 0;
            uint mask = (uint)influences;
            while (mask != 0)
            {
                int bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                if (_influenceTagIds.TryGetValue((t.ClassRow, bit), out ushort tid))
                {
                    infIds[count++] = tid;
                    if (tid > max) max = tid;
                }
            }
            if (count > 0) bits = bits.WithIds(infIds[..count], max);
        }
        if (extra is { Count: > 0 }) bits = ModTagRegistry.BuildWith(in bits, extra);
        return bits;
    }

    CompiledPool CompiledPoolWithTags(RollTables tables, ItemCatalog.BaseType t, int itemLevel,
        ItemInfluence influences, IReadOnlyCollection<string>? extra) =>
        CompiledPoolWithTags(tables, t, itemLevel, influences, extra, out _);

    CompiledPool CompiledPoolWithTags(RollTables tables, ItemCatalog.BaseType t, int itemLevel,
        ItemInfluence influences, IReadOnlyCollection<string>? extra, out ModTagBits tagBits)
    {
        tagBits = TagBitsWith(tables, t, influences, extra);
        return tables.Pools.GetOrAdd((t.ModDomain, itemLevel, tagBits), static (key, affixes) =>
        {
            if (!affixes.TryGetValue(key.Domain, out var domainMods)) return EmptyCompiledPool;
            var result = new List<(ModCatalog.Mod, int)>();
            var tb = key.Tags;
            for (int i = 0; i < domainMods.Length; i++)
            {
                var m = domainMods[i];
                if (m.Level > key.Level || key.Level > m.MaxLevel) continue;
                int weight = m.WeightFor(in tb);
                if (weight > 0) result.Add((m, weight));
            }
            return result.Count == 0 ? EmptyCompiledPool : new CompiledPool([.. result]);
        }, tables.AffixesByDomain);
    }

    static readonly CompiledPool EmptyCompiledPool = new([]);

    /// <summary>The pool with extra item tags; equal tag signatures share a cached compiled pool across bases.</summary>
    IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> PoolWithTags(ItemCatalog.BaseType t, int itemLevel,
        ItemInfluence influences, IReadOnlyCollection<string> extra) =>
        CompiledPoolWithTags(CurrentTables(), t, itemLevel, influences, extra).Entries;

    /// <summary>The affixes that can roll on this item.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> Pool(ItemCatalog.BaseType t, Item item) =>
        ItemCompiledPool(CurrentTables(), t, item, item.ItemLevel).Entries;

    /// <summary>The item's compiled pool at a mod level cap (a currency's maximum mod level).</summary>
    CompiledPool ItemCompiledPool(RollTables tables, ItemCatalog.BaseType t, Item item, int itemLevel,
        IReadOnlyCollection<string>? rolledTags = null) =>
        ItemCompiledPool(tables, t, item, itemLevel, rolledTags, out _);

    CompiledPool ItemCompiledPool(RollTables tables, ItemCatalog.BaseType t, Item item, int itemLevel,
        IReadOnlyCollection<string>? rolledTags, out bool hasExtraPoolTags)
    {
        List<string>? extra = null;
        ClusterJewels.Theme? clusterTheme = null;
        if (t.Cluster is not null || Program.GameLogicOrNull is not null)
        {
            clusterTheme = ClusterJewels.ThemeOf(t, item);
            var affixTag = clusterTheme?.Tag ?? Program.GameLogicOrNull?.ItemAffixTag(item, catalog.Mods);
            if (!string.IsNullOrEmpty(affixTag)) (extra ??= new List<string>(2)).Add(affixTag);
        }
        // An implicit's TagsKeys are item tags: the Originator's MapZanaInfluenced makes a map uber_tier_map.
        var mods = item.Mods;
        for (int i = 0; i < mods.Count; i++)
        {
            var mod = mods[i];
            if ((mod.Section != ModSection.Explicit || t.Cluster is not null && rolledTags is null)
                && catalog.Mods.ByHash(mod.Hash) is { AddedTags.Count: > 0 } row)
                (extra ??= new List<string>(row.AddedTags.Count)).AddRange(row.AddedTags);
        }
        if (rolledTags is { Count: > 0 }) (extra ??= new List<string>(rolledTags.Count)).AddRange(rolledTags);
        hasExtraPoolTags = item.Influences != ItemInfluence.None || extra is { Count: > 0 };
        var compiled = CompiledPoolWithTags(tables, t, itemLevel, item.Influences, extra, out var tagBits);
        if (clusterTheme is { IsAtlas: true })
        {
            // Atlas cluster jewels share BaseItemTypes with regular cluster jewels, so keep only mods that have a
            // positive spawn weight for the Atlas theme tag while preserving compiled weights (GenerationWeights,
            // influences, implicit AddedTags, and rolled tags).
            if (string.IsNullOrEmpty(clusterTheme.Tag)) return EmptyCompiledPool;
            return tables.AtlasPools.GetOrAdd((t.ModDomain, itemLevel, tagBits, clusterTheme.Tag),
                static (key, basePool) =>
                {
                    var atlasTag = new HashSet<string>([key.AtlasTag], StringComparer.Ordinal);
                    var entries = basePool.Entries;
                    var atlasPool = new List<(ModCatalog.Mod Mod, int Weight)>();
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var mod = entries[i].Mod;
                        if (mod.SpawnWeights.Any(sw => sw.Tag == key.AtlasTag && sw.Weight > 0)
                            && mod.WeightFor(atlasTag) > 0)
                            atlasPool.Add((mod, entries[i].Weight));
                    }
                    return atlasPool.Count == 0 ? EmptyCompiledPool : new CompiledPool([.. atlasPool]);
                }, compiled);
        }
        return compiled;
    }

    /// <summary>A base's spawn tags with those its influences open.</summary>
    public IReadOnlySet<string> TagsWith(ItemCatalog.BaseType t, ItemInfluence influences)
    {
        if (influences == ItemInfluence.None) return t.Tags;
        var tags = new HashSet<string>(t.Tags);
        foreach (var influence in Enum.GetValues<ItemInfluence>().Where(i => i != ItemInfluence.None && influences.HasFlag(i)))
            if (_influenceTags.TryGetValue((t.ClassRow, System.Numerics.BitOperations.TrailingZeroCount((int)influence)), out string? tag))
                tags.Add(tag);
        return tags;
    }

    /// <summary>Whether the item accepts affix changes (<see cref="TryModifiable"/>).</summary>
    public bool Modifiable(Item item) => TryModifiable(item, out _);

    /// <summary>A base the client marks Unmodifiable (BaseItemTypes.Unmodifiable: Valdo Maps, …): no currency changes it.</summary>
    bool Unmodifiable(Item item) => catalog.ByHash(item.TypeHash) is { Unmodifiable: true };

    /// <summary>The item and its base accept affix changes: the item is not corrupted or mirrored, has Mods, and its
    /// base is known, serializable, has Mods and is not unmodifiable.</summary>
    bool TryModifiable(Item item, out ItemCatalog.BaseType type)
    {
        type = null!;
        if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored || !item.Components.Contains("Mods") ||
            catalog.ByHash(item.TypeHash) is not { } found || !found.Supported || !found.Components.Contains("Mods") ||
            found.Unmodifiable) return false;
        type = found;
        return true;
    }

    /// <summary><see cref="TryModifiable"/> without the base's Unmodifiable flag, for a caller that has decided the
    /// flagged base takes this currency anyway.</summary>
    bool TryModifiableBase(Item item, out ItemCatalog.BaseType type)
    {
        type = null!;
        if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored || !item.Components.Contains("Mods") ||
            catalog.ByHash(item.TypeHash) is not { } found || !found.Supported || !found.Components.Contains("Mods")) return false;
        type = found;
        return true;
    }

    /// <summary>Hinekora's Lock: a modifiable item of any rarity (uniques included) that is not already foreseeing
    /// enters the state with a non-zero seed. The client's CurrencyItems text says "left click an item", with no
    /// rarity limit. Gem, corrupted, mirrored and unmodifiable items are refused (gems have no Mods component and the
    /// rest fail <see cref="TryModifiable"/>). The original is unchanged on refusal.</summary>
    public Item? ApplyLock(Item item, Random random)
    {
        if (item.Foreseeing || !TryModifiable(item, out _)) return null;
        uint seed = (uint)random.NextInt64(1, (long)uint.MaxValue + 1);
        return item with { Foreseeing = true, ForeseeSeed = seed };
    }

    /// <summary>Any successful modification clears the foreseeing state; a refused one keeps it.</summary>
    public static Item ClearForesee(Item item) =>
        item.Foreseeing || item.ForeseeSeed != 0 ? item with { Foreseeing = false, ForeseeSeed = 0 } : item;

    /// <summary>The RNG shared by the preview and the committed result: the item's seed mixed with the currency's
    /// type hash, so the same currency type always previews and commits the same result.</summary>
    public static Random ForeseeRandom(Item item, uint currencyTypeHash) =>
        new(unchecked((int)(item.ForeseeSeed ^ currencyTypeHash)));

    /// <summary>Transmutation's validated normal-to-magic upgrade. Refused targets return null before rolling or
    /// spending: no unknown/unmodifiable bases or empty ordinary affix pools. Ordinary magic counts stay 50/50.</summary>
    public Item? Transmute(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Normal || !TryModifiable(item, out var type) ||
            Pool(type, item).Count == 0) return null;
        return Roll(item, ItemRarity.Magic, random, respectMetamods: true) with { Identified = true };
    }

    /// <summary>Augmentation's validated one-affix addition to a magic item. Refused targets return null before
    /// rolling or spending: no unknown/unmodifiable bases, and no free weighted affix (a full item, or an open side
    /// with no eligible mods).</summary>
    public Item? Augment(Item item, Random random) =>
        item.Rarity == ItemRarity.Magic && TryModifiable(item, out _) ? AddAffix(item, 1, random) : null;

    /// <summary>Foulborn Orb of Augmentation (<c>mutated_add_mod_to_magic</c>): augments a magic item with a new random
    /// modifier with higher-level modifiers being more likely (weight × (1 + level / 20)).</summary>
    public Item? FoulbornAugment(Item item, Random random) =>
        item.Rarity == ItemRarity.Magic && TryModifiable(item, out _) ? AddAffixCore(item, (1, 1), random, respectMetamods: true, requiredTag: null, favorHigherTiers: true) : null;

    static bool IsMagicOnly(Item item) => item.Components.Contains("Flask") || item.Components.Contains("Tincture");

    /// <summary>Regal Orb's validated magic-to-rare upgrade: the magic affixes stay, one more comes from the rare
    /// pool (at most three of each side), and a rare name is drawn. Flasks and tinctures are magic-only and cannot become rare.</summary>
    public Item? Regal(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Magic || IsMagicOnly(item) || !TryModifiable(item, out var type))
            return null;
        return AddAffix(item, MaxAffixesPerSide(type, item), random) is not { } added ? null
            : added with { Rarity = ItemRarity.Rare, Identified = true, NameWords = RareName(type, random) };
    }

    /// <summary>Foulborn Regal Orb (<c>mutated_upgrade_magic_to_rare</c>): upgrades a magic item to rare while favoring
    /// higher-level modifiers (weight × (1 + level / 20)).</summary>
    public Item? FoulbornRegal(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Magic || IsMagicOnly(item) || !TryModifiable(item, out var type))
            return null;
        return AddAffixCore(item, MaxAffixesPerSide(type, item), random, respectMetamods: true, requiredTag: null, favorHigherTiers: true) is not { } added ? null
            : added with { Rarity = ItemRarity.Rare, Identified = true, NameWords = RareName(type, random) };
    }

    /// <summary>Alteration's validated magic reroll: 1-2 new affixes, at most one of each side, each drawn by weight.
    /// Refused targets return null before rolling or spending: no unknown/unmodifiable bases and no empty ordinary
    /// pool (which would otherwise leave a magic item with no affixes).</summary>
    public Item? Alter(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Magic || !TryModifiable(item, out var type) ||
            Pool(type, item).Count == 0) return null;
        return Roll(item, ItemRarity.Magic, random, respectMetamods: true) with { Identified = true };
    }

    /// <summary>Alchemy's validated normal-to-rare upgrade: 4-6 weighted affixes and a rare name. Flasks and tinctures
    /// are magic-only and cannot become rare.</summary>
    public Item? Alchemy(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Normal || IsMagicOnly(item) || !TryModifiable(item, out var type) ||
            Pool(type, item).Count == 0) return null;
        return Roll(item, ItemRarity.Rare, random) with { Identified = true };
    }

    /// <summary>Exalted Orb's validated rare addition: the affixes and name stay and one more weighted affix is
    /// added within the base's rare limits. Flasks and tinctures are magic-only and cannot be rare.</summary>
    public Item? Exalted(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Rare || IsMagicOnly(item) || !TryModifiable(item, out var type))
            return null;
        return AddAffix(item, MaxAffixesPerSide(type, item), random);
    }

    /// <summary>Foulborn Exalted Orb (<c>mutated_add_mod_to_rare</c>): augments a rare item with a new random modifier
    /// while favoring higher-level modifiers (weight × (1 + level / 20)).</summary>
    public Item? FoulbornExalted(Item item, Random random)
    {
        if (item.Rarity != ItemRarity.Rare || IsMagicOnly(item) || !TryModifiable(item, out var type))
            return null;
        return AddAffixCore(item, MaxAffixesPerSide(type, item), random, respectMetamods: true, requiredTag: null, favorHigherTiers: true);
    }

    // Kept with its earlier signature for compiled mods.
    public Item? Chaos(Item item, Random random) => Chaos(item, random, false);

    /// <summary>Chaos Orb's validated rare reroll: every unprotected explicit affix is replaced by 4-6 new weighted
    /// ones, a new rare name is drawn, and metamod-protected affixes stay. Flasks and tinctures are magic-only and cannot be
    /// rare.</summary>
    public Item? Chaos(Item item, Random random, bool ignoreUnmodifiable)
    {
        if (item.Rarity != ItemRarity.Rare || IsMagicOnly(item) ||
            !(ignoreUnmodifiable ? TryModifiableBase(item, out var type) : TryModifiable(item, out type)) ||
            Pool(type, item).Count == 0) return null;
        return Roll(item, ItemRarity.Rare, random, respectMetamods: true) with { Identified = true };
    }

    /// <summary>Eldritch Chaos Orb: as <see cref="Chaos(Item, Random)"/>, but only the explicits of one side
    /// (<see cref="Prefix"/> or <see cref="Suffix"/>) are replaced; the other side's mods stay.</summary>
    public Item? ChaosSide(Item item, Random random, int side)
    {
        if (item.Rarity != ItemRarity.Rare || IsMagicOnly(item) || !TryModifiable(item, out var type) ||
            Pool(type, item).Count == 0) return null;
        var result = RollCore(item, ItemRarity.Rare, random, null, null, null, true, null, null, m => m.GenerationType == side, side)!;
        // With every mod of the side fractured the reroll adds nothing: refuse so the orb is not spent on a rename.
        // Kept mods are the same instances, fresh rolls are new ones, so a reroll on the same tiers still counts.
        bool rolledNew = result.Mods.Any(m => m.Section == ModSection.Explicit && !item.Mods.Any(o => ReferenceEquals(o, m)));
        return rolledNew ? result with { Identified = true } : null;
    }

    /// <summary>Eldritch Exalted Orb: as <see cref="Exalted"/>, adding a mod of one side only; null when that side is full.</summary>
    public Item? ExaltedSide(Item item, Random random, int side)
    {
        if (item.Rarity != ItemRarity.Rare || IsMagicOnly(item) || !TryModifiable(item, out var type)) return null;
        var (prefix, suffix) = MaxAffixesPerSide(type, item);
        return AddAffix(item, side == Prefix ? (prefix, 0) : (0, suffix), random);
    }

    /// <summary>The side an Eldritch orb acts on: the Searing Exarch implicit of the higher tier makes prefixes dominant,
    /// the Eater of Worlds one suffixes. Null when the tiers are equal or the item has no Eldritch implicit.</summary>
    public int? EldritchDominantSide(Item item)
    {
        int exarch = EldritchImplicitOn(item, ExarchImplicit)?.Tier ?? 0, eater = EldritchImplicitOn(item, EaterImplicit)?.Tier ?? 0;
        return exarch == eater ? null : exarch > eater ? Prefix : Suffix;
    }

    /// <summary>A Tainted Chaos Orb's "removes all of its modifiers": every explicit but the fractured ones leaves a
    /// modifiable rare, which drops to the lowest rarity its fractured mods allow (none normal, at most one prefix and
    /// one suffix magic, else rare). Implicits and other lists stay.</summary>
    public Item? StripExplicits(Item item)
    {
        if (item.Rarity != ItemRarity.Rare || IsMagicOnly(item) || !TryModifiable(item, out _)) return null;
        var fractured = item.FracturedIndexes();
        var kept = item.Mods.Where((m, i) => m.Section != ModSection.Explicit || fractured.Contains(i)).ToArray();
        var sides = fractured.Select(i => catalog.Mods.ByHash(item.Mods[i].Hash)?.GenerationType).ToArray();
        var rarity = sides.Length == 0 ? ItemRarity.Normal
            : sides.Count(g => g == Prefix) <= 1 && sides.Count(g => g == Suffix) <= 1 ? ItemRarity.Magic : ItemRarity.Rare;
        return item with { Mods = kept, Rarity = rarity, NameWords = rarity == ItemRarity.Rare ? item.NameWords : [] };
    }

    /// <summary>The rare per-side limit from <c>system_settings</c>, adjusted by the item's own
    /// local_maximum_prefixes_allowed_+ / local_maximum_suffixes_allowed_+ (Simplex and Focused Amulets and the
    /// Simplex ring bases); jewel classes have their own, lower defaults. A side never goes below zero.</summary>
    (int Prefix, int Suffix) MaxAffixesPerSide(ItemCatalog.BaseType type, Item item)
    {
        var (prefix, suffix) = SmallAffixClass(type.Class)
            ? (_settings.RareJewelMaxPrefixes, _settings.RareJewelMaxSuffixes)
            : (_settings.RareMaxPrefixes, _settings.RareMaxSuffixes);
        if (item.Mods.Count == 0 && !GameEvents.ItemExtraMods.Any)
            return (Math.Max(0, prefix), Math.Max(0, suffix));
        var local = ItemModStats.LocalReadOnly(item, catalog.Mods);
        return (Math.Max(0, prefix + local.GetValueOrDefault(Stat.LocalMaximumPrefixesAllowedPlus)),
            Math.Max(0, suffix + local.GetValueOrDefault(Stat.LocalMaximumSuffixesAllowedPlus)));
    }

    /// <summary>The item classes with two affixes a side and three or four on a rare: jewels, and the classes a module
    /// gave the jewels' caps (<see cref="UseJewelAffixCaps"/>).</summary>
    static bool SmallAffixClass(string itemClass) => itemClass is "Jewel" or "AbyssJewel" || jewelCapClasses.Contains(itemClass);

    // Once per UseJewelAffixCaps: an owner's unload takes away only its own.
    static ImmutableList<string> jewelCapClasses = [];

    /// <summary>Gives an item class of a module's own the jewels' affix caps until the module unloads.</summary>
    public static IDisposable UseJewelAffixCaps(IModuleLifetime owner, string itemClass)
    {
        ImmutableInterlocked.Update(ref jewelCapClasses, list => list.Add(itemClass));
        return owner.Own(new Undo(() => ImmutableInterlocked.Update(ref jewelCapClasses, list => list.Remove(itemClass))));
    }

    sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>The rare per-side limit for this item, or three/three when its base is unknown.</summary>
    public (int Prefix, int Suffix) RareMaxAffixes(Item item) =>
        catalog.ByHash(item.TypeHash) is { } type ? MaxAffixesPerSide(type, item) : (3, 3);

    /// <summary>The number of rare affixes: the ordinary weighted 4-6 (jewels 3-4), extended by however far the
    /// configured caps exceed the class default (six ordinary, four jewel) and capped at the two caps' sum. With the
    /// defaults this is exactly the old 4-6 / 3-4 distribution.</summary>
    public static int RareAffixCount(int weighted, int maxPrefix, int maxSuffix, int defaultSum)
    {
        int cap = Math.Max(0, maxPrefix) + Math.Max(0, maxSuffix);
        int extra = Math.Max(0, maxPrefix + maxSuffix - defaultSum);
        return Math.Min(cap, weighted + extra);
    }

    /// <summary>A rare affix count for this item, drawn as a reroll draws it (<see cref="RareAffixCount(int, int, int, int)"/>);
    /// four when its base is unknown.</summary>
    public int RareAffixCount(Item item, Random rng) => catalog.ByHash(item.TypeHash) is { } type ? RarePlan(type, item, rng).Count : 4;

    (int Count, int MaxPrefix, int MaxSuffix) RarePlan(ItemCatalog.BaseType type, Item item, Random rng)
    {
        bool jewel = SmallAffixClass(type.Class);
        var (maxPrefix, maxSuffix) = MaxAffixesPerSide(type, item);
        if (type.Tags.Contains("map_force_6_mods"))
            return (maxPrefix + maxSuffix, maxPrefix, maxSuffix);
        int weighted = jewel ? (rng.Next(20) < 13 ? 3 : 4) : rng.Next(12) switch { < 8 => 4, < 11 => 5, _ => 6 };
        return (RareAffixCount(weighted, maxPrefix, maxSuffix, jewel ? 4 : 6), maxPrefix, maxSuffix);
    }

    /// <summary>The Eater of Worlds implicits an Eldritch Ichor of this tier can add.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> EldritchIchorPool(ItemCatalog.BaseType type, int tier) =>
        EldritchPool(type, EaterImplicit, tier);

    /// <summary>The Searing Exarch implicits an Eldritch Ember of this tier can add.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> EldritchEmberPool(ItemCatalog.BaseType type, int tier) =>
        EldritchPool(type, ExarchImplicit, tier);

    /// <summary>The tier's ordinary and Unique/Pinnacle Presence variants of one Eldritch influence that the base's
    /// tags allow.</summary>
    IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> EldritchPool(ItemCatalog.BaseType type, int influence, int tier)
    {
        if (tier is < 1 or > 4) return [];
        return [.. catalog.Mods.All
            .Where(m => m.GenerationType == influence && IsEldritchTier(m.Id, tier))
            .Select(m => (m, m.WeightFor(type.Tags))).Where(p => p.Item2 > 0)];
    }

    static bool IsEldritchTier(string id, int tier) =>
        id.EndsWith($"EldritchImplicit{tier}") || id.EndsWith($"UniquePresence{tier}") ||
        id.EndsWith($"PinnaclePresence{tier}");

    /// <summary>Eldritch Ichor: adds an Eater of Worlds implicit of the ichor's tier to eligible armour, replacing the
    /// other implicit modifiers except Searing Exarch ones.</summary>
    public Item? EldritchIchor(Item item, ItemCatalog.BaseType type, int tier, Random random) =>
        EldritchImplicit(item, type, tier, EaterImplicit, ExarchImplicit, random);

    /// <summary>Eldritch Ember: adds a Searing Exarch implicit of the ember's tier to eligible armour, replacing the
    /// other implicit modifiers except Eater of Worlds ones.</summary>
    public Item? EldritchEmber(Item item, ItemCatalog.BaseType type, int tier, Random random) =>
        EldritchImplicit(item, type, tier, ExarchImplicit, EaterImplicit, random);

    public static bool HasRunesmithingEnchant(Item item, ItemCatalog catalog) =>
        item.Mods.Any(m => m.Section == ModSection.Enchant
            && catalog.Mods.ByHash(m.Hash)?.Tags.Contains("village_runesmithing_enchant") == true);

    /// <summary>True when the item carries an Eater of Worlds or Searing Exarch implicit, i.e. an Eldritch Ichor or Ember
    /// was used on it. The Eldritch orbs themselves use <see cref="EldritchDominantSide"/>; this is for other callers.</summary>
    public bool HasEldritchImplicit(Item item) =>
        item.Mods.Any(m => m.Section == ModSection.Implicit && catalog.Mods.ByHash(m.Hash) is { } mod
            && mod.GenerationType is EaterImplicit or ExarchImplicit);

    /// <summary>The tier (1-6) of an Eldritch implicit mod, from its Mods.dat Id suffix (EldritchImplicit,
    /// UniquePresence or PinnaclePresence followed by the tier); null for any other mod.</summary>
    static int? EldritchTier(string id)
    {
        if (id.Length == 0 || id[^1] is < '1' or > '6') return null;
        string tier = id[^1..];
        return id.EndsWith("EldritchImplicit" + tier, StringComparison.Ordinal)
            || id.EndsWith("UniquePresence" + tier, StringComparison.Ordinal)
            || id.EndsWith("PinnaclePresence" + tier, StringComparison.Ordinal) ? id[^1] - '0' : null;
    }

    /// <summary>The index and tier of the item's Eldritch implicit of one influence, or null when it has none.</summary>
    (int Index, int Tier)? EldritchImplicitOn(Item item, int influence)
    {
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var mod = item.Mods[i];
            if (mod.Section == ModSection.Implicit && catalog.Mods.ByHash(mod.Hash) is { } found
                && found.GenerationType == influence && EldritchTier(found.Id) is int tier)
                return (i, tier);
        }
        return null;
    }

    /// <summary>Orb of Conflict (CurrencyItems row 1204, Action conflict_orb): a non-unique item carrying both a
    /// Searing Exarch and an Eater of Worlds implicit has one raised a tier and the other lowered a tier; a tier 1
    /// (Lesser) implicit lowered below 1 is removed. The table only says the chance of raising or lowering depends on
    /// the relative strength, so the direction follows the wiki: equal tiers 50/50, +11% per tier of difference for the
    /// lower implicit to rise. A tier at 6 cannot rise, so a 6/6 pair is refused. Corrupted and mirrored items
    /// are refused, and so is an item whose new tier has no Mods.dat row.</summary>
    public Item? Conflict(Item item, Random random)
    {
        if (item.Rarity == ItemRarity.Unique || ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored) return null;
        if (EldritchImplicitOn(item, EaterImplicit) is not (int eaterAt, int eaterTier) ||
            EldritchImplicitOn(item, ExarchImplicit) is not (int exarchAt, int exarchTier)) return null;
        bool eaterCanRise = eaterTier < 6;
        bool exarchCanRise = exarchTier < 6;
        if (!eaterCanRise && !exarchCanRise) return null;
        // Wiki: equal tiers 50/50, each tier of difference shifts about 11% toward raising the lower one (5 vs 3: the higher
        // one rises ~28%). Both rise only below tier 6, so the difference is at most 4 (94%); a 6 takes the forced branch.
        double raiseLower = 0.5 + 0.11 * Math.Abs(eaterTier - exarchTier);
        bool raiseEater = eaterCanRise && exarchCanRise
            ? eaterTier == exarchTier ? random.Next(2) == 0
                : (random.NextDouble() < raiseLower) == (eaterTier < exarchTier)
            : eaterCanRise;
        var eaterMod = catalog.Mods.ByHash(item.Mods[eaterAt].Hash)!;
        var exarchMod = catalog.Mods.ByHash(item.Mods[exarchAt].Hash)!;
        int newEaterTier = raiseEater ? eaterTier + 1 : eaterTier - 1;
        int newExarchTier = raiseEater ? exarchTier - 1 : exarchTier + 1;
        ModCatalog.Mod? newEater = newEaterTier > 0 ? catalog.Mods.ById(eaterMod.Id[..^1] + newEaterTier) : null;
        ModCatalog.Mod? newExarch = newExarchTier > 0 ? catalog.Mods.ById(exarchMod.Id[..^1] + newExarchTier) : null;
        if ((newEaterTier > 0 && newEater is null) || (newExarchTier > 0 && newExarch is null)) return null;
        var mods = item.Mods.ToList();
        if (newEater is not null) mods[eaterAt] = newEater.Roll(ModSection.Implicit, random);
        if (newExarch is not null) mods[exarchAt] = newExarch.Roll(ModSection.Implicit, random);
        if (newEaterTier == 0) mods.RemoveAt(eaterAt);
        else if (newExarchTier == 0) mods.RemoveAt(exarchAt);
        return item with { Mods = mods };
    }

    Item? EldritchImplicit(Item item, ItemCatalog.BaseType type, int tier, int influence, int keptInfluence, Random random)
    {
        // An item cannot carry both Eldritch implicits and an influence, and 3.29 refuses Vestigial items (0x141f8ea90 -> 0x11D1).
        if (tier is < 1 or > 4 || item.Vestigial || item.Rarity is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare) ||
            item.Influences != ItemInfluence.None ||
            type.Class is not ("Helmet" or "Body Armour" or "Gloves" or "Boots") ||
            !TryModifiable(item, out _)) return null;
        var pool = EldritchPool(type, influence, tier);
        if (pool.Count == 0) return null;
        var chosen = Pick(pool, random);
        var kept = item.Mods.Where(m => m.Section != ModSection.Implicit ||
            catalog.Mods.ByHash(m.Hash)?.GenerationType == keptInfluence).ToList();
        int at = kept.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
        kept.Insert(at, chosen.Roll(ModSection.Implicit, random));
        return item with { Mods = kept };
    }

    internal Item? EternalStruggleImplicits(Item item, ItemCatalog.BaseType type, bool eaterDominant, Random random)
    {
        var eater = EldritchIchorPool(type, eaterDominant ? random.Next(3, 5) : random.Next(1, 3));
        var exarch = EldritchEmberPool(type, eaterDominant ? random.Next(1, 3) : random.Next(3, 5));
        if (eater.Count == 0 || exarch.Count == 0) return null;
        return item with { Mods = [Pick(eater, random).Roll(ModSection.Implicit, random),
            Pick(exarch, random).Roll(ModSection.Implicit, random), .. item.Mods.Where(m => m.Section != ModSection.Implicit)] };
    }

    /// <summary>Orb of Chance, the magic/rare outcome (the unique one is the Game module's OrbOfChanceUnique): a
    /// modifiable normal non-magic-only item (weapon, armour, jewellery, jewel, map, etc. — excluding flasks and
    /// tinctures) becomes rare (30%, a local split: 4-6 affixes and a rare name) or magic with the ordinary magic limit
    /// (1-2 affixes, at most one of each side, as a Transmutation's). Refused targets return null before rolling or
    /// spending, including missing/empty pools.</summary>
    public Item? Chance(Item item, Random random)
    {
        if (item.Vestigial || item.Rarity != ItemRarity.Normal || item.Components.Contains("Tincture") || HasEldritchImplicit(item) ||
            !TryModifiable(item, out var type) || Pool(type, item).Count == 0) return null;
        if (item.Components.Contains("Flask")) return Roll(item, ItemRarity.Magic, random) with { Identified = true };
        return (random.Next(100) < 30 ? Roll(item, ItemRarity.Rare, random) : Roll(item, ItemRarity.Magic, random))
            with { Identified = true };
    }

    /// <summary>Fracturing Orb: an identified rare item with at least four explicit mods, not corrupted, mirrored,
    /// fractured, unmodifiable or of a class the game cannot fracture, has one random explicit mod fractured. It moves
    /// to the front of the explicits and from then on no currency removes or changes it. The orb does not respect
    /// metamods. Influenced items are refused (ItemErrorCannotFractureSpecialItems), as are synthesised items
    /// (ItemErrorCannotApplyToSyntheticItem, poewiki).</summary>
    public Item? Fracture(Item item, Random random)
    {
        if (item.Vestigial || !item.Identified || item.Rarity != ItemRarity.Rare || item.FracturedCount > 0
            || item.Influences != ItemInfluence.None || item.Synthesised
            || !TryModifiable(item, out var type) || !type.CanBeFractured) return null;
        return item.Mods.Count(m => m.Section == ModSection.Explicit) < 4 ? null : FractureRandomExplicit(item, random);
    }

    /// <summary>A drop that comes fractured (monster and area mods, content rewards): a magic or rare item of a class the
    /// game can fracture, with an explicit mod, not influenced, synthesised, corrupted, mirrored, vestigial, unmodifiable
    /// or already fractured, has one random explicit mod fractured, moved to the front as a Fracturing Orb's is (a dropped
    /// fractured item has one fractured mod, poewiki "Fractured item"); null when it cannot.</summary>
    public static Item? FractureDropped(Item item, ItemCatalog.BaseType type, Random random) =>
        item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) || item.FracturedCount > 0 || item.Influences != ItemInfluence.None
            || item.Synthesised || item.Corrupted || item.Mirrored || item.Vestigial || type.Unmodifiable || !type.CanBeFractured
            ? null : FractureRandomExplicit(item, random);

    // One random explicit mod fractured: it moves to the front of the explicits, where FracturedCount counts from.
    static Item? FractureRandomExplicit(Item item, Random random)
    {
        var explicits = item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit).ToList();
        if (explicits.Count == 0) return null;
        var (mod, index) = explicits[random.Next(explicits.Count)];
        var mods = item.Mods.Where((_, i) => i != index).ToList();
        mods.Insert(explicits[0].i, mod);
        return item with { Mods = mods, FracturedCount = 1 };
    }

    readonly HashSet<uint> _mirrorMapTypes;

    /// <summary>The map bases of tiers 1-16 (atlas or map device): the maps a Mirror of Kalandra copies.</summary>
    HashSet<uint> LoadMirrorMapTypes()
    {
            string mapFolder = folder;
        var atlas = new AtlasCatalog(catalog, mapFolder);
        var maps = MapDevice.Load(mapFolder, row => catalog.Row(row)?.Hash, catalog);
        return [.. catalog.All.Where(t => (atlas.TierOf(t.Hash) ?? maps.AreaOf(t.Hash)?.Tier) is >= 1 and <= 16)
            .Select(t => t.Hash)];
    }

    bool MirrorTarget(ItemCatalog.BaseType type)
    {
        if (type.CanBeMirrored || type.Class is "Jewel" or "AbyssJewel"
            || type.Components.Contains("Flask") || type.Components.Contains("ExpeditionSaga")) return true;
        if (!type.Components.Contains("Map") && !type.Components.Contains("MapKey")) return false;
        return _mirrorMapTypes.Contains(type.Hash);
    }

    /// <summary>Mirror of Kalandra: a mirrored copy of an identified non-unique equipment item, jewel (regular, abyss
    /// or cluster), flask, tier 1-16 map or Expedition Logbook. Corrupted items are refused unless a local modifier
    /// permits modification while corrupted (3.29 0x1421f3080). The copy keeps the item's properties and socket layout.
    /// Socketed items stay in the original.</summary>
    public Item? Mirror(Item item) =>
        item.Identified && item.SkinTransferSource is null && item.Rarity != ItemRarity.Unique
        && TryModifiable(item, out var type) && MirrorTarget(type)
            ? item with { Mirrored = true, Sockets = [.. item.Sockets.Select(socket => socket with { Gem = null })] }
            : null;

    /// <summary>Why Reflecting Mist (CurrencyItems Action reflect_jewelry) refuses the item, as the client's error code
    /// (ClientStrings row + 1), in the order of the client's validator (3.29.3d 0x141f8f850, then 0x141fcf210); null when it
    /// takes it: an identified, modifiable rare ring or amulet that is not veiled, corrupted (unless modifiable while
    /// corrupted), mirrored, synthesised or influenced, has no sockets (Unset Ring) and a base that can be mirrored.
    /// </summary>
    public ushort? ReflectRefusal(Item item)
    {
        if (item.Mods.Any(m => m.Section == ModSection.Explicit && catalog.Mods.ByHash(m.Hash) is { Domain: 26 })) return 0x1D76;
        if (catalog.ByHash(item.TypeHash) is not { } type || !item.Components.Contains("Mods") || type.Class is not ("Ring" or "Amulet"))
            return 0x04F2;
        if (!item.Identified) return 0x04BC;
        if (!type.Supported || type.Unmodifiable) return 0x1902;
        if (ItemModStats.IsLockedByCorruption(item, catalog.Mods)) return 0x04B4;
        if (item.Mirrored) return 0x04C8;
        if (item.Synthesised) return 0x132B;
        if (item.Influences != ItemInfluence.None) return 0x1320;
        if (item.Rarity != ItemRarity.Rare) return 0x04D4;
        if (item.Sockets.Count > 0 || item.Components.Contains("Sockets")) return 0x1975;
        return type.CanBeMirrored ? null : 0x04C9;
    }

    /// <summary>Whether Reflecting Mist can take an item of this base at all (what <see cref="ReflectRefusal"/>
    /// decides by the base): a modifiable ring or amulet that can be mirrored and has no sockets (the Unset Ring
    /// does). The crafter's catalogue says so for each base.</summary>
    public static bool CanReflect(ItemCatalog.BaseType type) =>
        type.Class is "Ring" or "Amulet" && type.Components.Contains("Mods") && !type.Components.Contains("Sockets")
        && type.Supported && !type.Unmodifiable && type.CanBeMirrored;

    /// <summary>The Mods.dat Id of a mod's "Inverted" row, what Reflecting Mist makes of it on the negative copy; null
    /// when it has none (its values are negated instead).</summary>
    public string? InvertedModId(string id) => InvertedOf(id)?.Id;

    // How often a reflection splits the scaled mods evenly between the copies, then one step less evenly, …: poewiki's
    // figures for six mods (3/3 ~92.5%, 4/2 ~4.5%, 5/1 ~2.5%, 6/0 <0.5%). shortcut: a player sample, not GGG's algorithm.
    static readonly int[] ReflectSplitWeights = [925, 45, 25, 5];

    /// <summary>Reflecting Mist (poewiki, 3.29.0): the item becomes two mirrored copies. One multiplier, 1.30-1.60 in 0.01
    /// steps, scales every explicit mod's scalable stats (floor of the value times it); each scaled mod is positive on one
    /// copy and negative on the other, a mod with a Mods.dat "Inverted" row (LifeRegeneration1 → LifeRegeneration1Inverted)
    /// turning into that row and any other one into negated values. Implicits, enchants, quality and mods without a
    /// scalable stat stay as they were on both; Hinekora's Lock's state is cleared on both. Call
    /// <see cref="ReflectRefusal"/> first.</summary>
    public (Item Kept, Item Copy) Reflect(Item item, Random random)
    {
        int percent = random.Next(130, 161);
        var scaled = ReflectScaled(item);
        int n = scaled.Count, total = 0;
        var weights = new int[n + 1];
        for (int k = 0; k <= n; k++)
        {
            int rank = (Math.Abs(2 * k - n) - n % 2) / 2;
            int pairs = n % 2 == 1 || rank > 0 ? 2 : 1;
            total += weights[k] = ReflectSplitWeights[Math.Min(rank, ReflectSplitWeights.Length - 1)] * 2 / pairs;
        }
        int pick = random.Next(total), positives = 0;
        while (pick >= weights[positives]) pick -= weights[positives++];
        var order = scaled.ToArray();
        random.Shuffle(order);
        var positive = order.Take(positives).ToHashSet();
        var negative = scaled.Where(i => !positive.Contains(i)).ToHashSet();
        return (ReflectHalf(item, percent, positive, keptHalf: true),
            ReflectHalf(item, percent, negative, keptHalf: false));
    }

    /// <summary>The indexes (in <see cref="Item.Mods"/>) of the explicit mods Reflecting Mist scales: those with a
    /// scalable stat among the values they hold.</summary>
    public IReadOnlyList<int> ReflectScaled(Item item)
    {
        var scaled = new List<int>();
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Explicit && catalog.Mods.ByHash(item.Mods[i].Hash) is { } mod
                && mod.Stats.Take(item.Mods[i].Values.Count).Any(s => s.Scalable))
                scaled.Add(i);
        return scaled;
    }

    /// <summary>One half of a reflection, whichever way it was chosen: the item mirrored, each scaled mod (see
    /// <see cref="ReflectScaled"/>) at <paramref name="percent"/> percent (the Mist's 130-160), positive when its index
    /// is in <paramref name="positive"/> and negative otherwise. A negative mod is its Mods.dat "Inverted" row where
    /// there is one (LifeRegeneration1 → LifeRegeneration1Inverted, same values), else its scalable values negated.
    /// The kept half (<paramref name="keptHalf"/>) carries disable_mirrored_visuals, so only the other one is drawn
    /// flipped (retail capture). Call <see cref="ReflectRefusal"/> first.</summary>
    public Item ReflectHalf(Item item, int percent, IReadOnlySet<int> positive, bool keptHalf)
    {
        var mods = item.Mods.ToArray();
        foreach (int i in ReflectScaled(item))
        {
            var mod = catalog.Mods.ByHash(item.Mods[i].Hash)!;
            var values = item.Mods[i].Values.Select((v, s) => s < mod.Stats.Count && mod.Stats[s].Scalable
                ? (int)Math.Clamp(Math.Sign(v) * (Math.Abs((long)v) * percent / 100), -int.MaxValue, int.MaxValue)
                : v).ToArray();
            var up = item.Mods[i] with { Values = values };
            if (positive.Contains(i)) { mods[i] = up; continue; }
            mods[i] = InvertedOf(mod.Id) is { } inverted
                ? up with
                {
                    Hash = inverted.Hash,
                    Values = values.Select((v, s) => s < mod.Stats.Count && mod.Stats[s].Scalable
                        && s < inverted.Stats.Count && inverted.Stats[s].Id == mod.Stats[s].Id
                        && inverted.Stats[s].Max < 0 ? -v : v).ToArray(),
                }
                : up with { Values = values.Select((v, s) => s < mod.Stats.Count && mod.Stats[s].Scalable ? -v : v).ToArray() };
        }
        var reflected = ClearForesee(item) with { Mirrored = true, Mods = mods };
        if (!keptHalf) return reflected;
        Dictionary<string, string> data = reflected.ContentData is null
            ? new(StringComparer.Ordinal)
            : new(reflected.ContentData, StringComparer.Ordinal);
        data[Item.MirroredVisualsDisabledKey] = "1";
        return reflected with { ContentData = data };
    }

    // A mod's "Inverted" row: its id without trailing underscores, then (one row,
    // JunMaster2LifeLeechFromAnyDamageAndVaalPactWhileFocused1 → ...WhileFocusedInverted) without its trailing digits.
    ModCatalog.Mod? InvertedOf(string id)
    {
        string bare = id.TrimEnd('_');
        return catalog.Mods.ById(bare + "Inverted") ?? catalog.Mods.ById(bare.TrimEnd("0123456789".ToCharArray()) + "Inverted");
    }

    /// <summary>Vaal Orb, the documented LocalExile rule: a weapon, armour piece or jewellery (ring, amulet, belt)
    /// that is modifiable, not unique and not corrupted/mirrored is always corrupted. A normal or magic item becomes
    /// rare with 4-6 affixes; a rare one replaces 1-5 affixes or rerolls all of them. One white socket is coloured.
    /// Maps and MapKeys are corrupted the same way (white/magic become rare; a rare map can gain extra affixes up to
    /// 4/4). Refused targets return null before rolling or spending, including missing/empty pools on equipment.</summary>
    public Item? Vaal(Item item, ItemCatalog.BaseType type, (int Str, int Dex, int Int) requirements, Random random)
    {
        if (CurrencyEffects.IsMap(item, type))
        {
            if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored) return null;
            Item map = item;
            if (TryModifiable(item, out _) && Pool(type, item).Count > 0)
            {
                if (item.Rarity != ItemRarity.Rare) map = Roll(item, ItemRarity.Rare, random);
                else
                {
                    int extra = random.Next(1, 3);
                    for (int n = 0; n < extra && AddAffix(map, (4, 4), random, respectMetamods: false) is { } added; n++)
                        map = added;
                }
            }
            return map with { Corrupted = true, Identified = true };
        }
        if (CurrencyEffects.IsExpeditionLogbook(item, type))
        {
            if (ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Mirrored || !item.Identified || !type.CanBeCorrupted || !TryModifiable(item, out _))
                return null;
            return CorruptExpeditionLogbook(type, item, random);
        }
        bool target = item.Components.Contains("Weapon") || item.Components.Contains("Armour") ||
            type.Class is "Ring" or "Amulet" or "Belt";
        if (!target || ItemModStats.IsLockedByCorruption(item, catalog.Mods) || item.Rarity == ItemRarity.Unique || !TryModifiable(item, out _) ||
            Pool(type, item).Count == 0) return null;
        int roll = random.Next(100);
        Item result = item.Rarity != ItemRarity.Rare || roll >= 90 ? Roll(item, ItemRarity.Rare, random)
            : ReplaceAffixes(item, roll switch { < 20 => 1, < 40 => 2, < 60 => 3, < 80 => 4, _ => 5 }, random);
        var sockets = result.Sockets.ToArray();
        var whites = Enumerable.Range(0, sockets.Length).Where(i => sockets[i].Colour == SocketColour.White).ToArray();
        if (whites.Length > 0)
        {
            int at = whites[random.Next(whites.Length)];
            sockets[at] = sockets[at] with { Colour = SocketColours.Colour(requirements, random) };
            result = result with { Sockets = sockets };
        }
        return result with { Corrupted = true, Identified = true };
    }

    /// <summary>The item with this rarity and freshly rolled affixes (its implicits and other lists kept, earlier
    /// explicits replaced); a rare item also gets a name. Types without a Mods component, or normal / unique
    /// rarity, only get the rarity. <paramref name="shape"/> overrides the affix count and the most of each kind.
    /// Fractured mods stay, first, and count towards the affixes.</summary>
    public Item Roll(Item item, ItemRarity rarity, Random rng, (int Count, int MaxEach)? shape = null,
        ModCatalog.Mod? guaranteed = null, int? maxModLevel = null, bool respectMetamods = false) =>
        RollCore(item, rarity, rng, shape, guaranteed, maxModLevel, respectMetamods, null, null)!;

    internal Item RollStrandedDrop(Item item, ItemRarity rarity, Random random) =>
        RollCore(item, rarity, random, null, null, null, false, null, null, memoryStrands: item.MemoryStrands)!;

    /// <summary>Memory Strands' modifier tier rating, 3.29 (poewiki Memory strand, measured by /u/Macookta): with
    /// s &gt; 0 strands each affix keeps only its top <c>floor(100 / (2.5s + 147.5) × (tiers − 1)) + 1</c> tiers of
    /// those its item level allows, and the dropped lower tiers leave the pool with their weight, so affixes with many
    /// low tiers get rarer. The pool unchanged without strands. Shared by crafting and stranded drops.</summary>
    public static List<(ModCatalog.Mod Mod, int Weight)> RateMemoryStrandTiers(
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool, int strands)
    {
        if (strands <= 0) return [.. pool];
        double share = 100.0 / (2.5 * strands + 147.5);
        var kept = new HashSet<ushort>();
        var families = pool.Select(p => p.Mod).DistinctBy(m => m.Hash)
            .GroupBy(m => (m.GenerationType, m.ModType, Families: string.Join(',', m.Families)));
        foreach (var family in families)
        {
            var levels = family.Select(m => m.Level).Distinct().OrderDescending().ToArray();
            int minimum = levels[(int)Math.Floor(share * (levels.Length - 1))];
            foreach (var mod in family)
                if (mod.Level >= minimum) kept.Add(mod.Hash);
        }
        return [.. pool.Where(p => kept.Contains(p.Mod.Hash))];
    }

    /// <summary>A Harvest reforge that must include one modifier with this Tags.dat tag (fire, life, attack �?�). Null when
    /// the base has no room for one at this item level.</summary>
    public Item? RollRequiredTag(Item item, ItemRarity rarity, Random rng, string tag) =>
        rarity == ItemRarity.Rare ? RollCore(item, rarity, rng, null, null, null, true, tag, null) : null;

    /// <summary>A Harvest "more/less likely to receive the same modifier types" reforge. <paramref name="percent"/> is the
    /// client parameter (900 = ten times the chance of a tag the item already has, -90 = a tenth); a local, documented
    /// weighting of the ordinary pool, not an official probability. Metamods apply, as for any Harvest reforge: a locked
    /// side stays and "Cannot Roll" filters the pool when its craft survives (poewiki Metamod).</summary>
    public Item? RollAffinity(Item item, ItemRarity rarity, Random rng, int percent) =>
        rarity == ItemRarity.Rare ? RollCore(item, rarity, rng, null, null, null, true, null, percent) : null;

    /// <summary>The same as <see cref="Roll(Item, ItemRarity, Random, ValueTuple{int, int}?, ModCatalog.Mod?, int?, bool)"/>,
    /// with only the affixes <paramref name="allow"/> admits (a narrower pool, such as the better tiers of each).</summary>
    public Item Roll(Item item, ItemRarity rarity, Random rng, Func<ModCatalog.Mod, bool> allow) =>
        RollCore(item, rarity, rng, null, null, null, false, null, null, allow)!;

    void ReadMetacraftFlags(IReadOnlyList<ItemMod> mods, out bool lockPrefixes, out bool lockSuffixes,
        out bool noAttack, out bool noCaster)
    {
        lockPrefixes = lockSuffixes = noAttack = noCaster = false;
        for (int i = 0; i < mods.Count; i++)
        {
            var m = mods[i];
            if (m.Section != ModSection.Explicit) continue;
            if (catalog.Mods.ByHash(m.Hash) is not { } row) continue;
            var stats = row.Stats;
            int n = Math.Min(stats.Count, m.Values.Count);
            for (int s = 0; s < n; s++)
            {
                if (m.Values[s] <= 0) continue;
                uint id = stats[s].Id;
                if (id == Stat.ItemGenerationCannotChangePrefixes) lockPrefixes = true;
                else if (id == Stat.ItemGenerationCannotChangeSuffixes) lockSuffixes = true;
                else if (id == Stat.ItemGenerationCannotRollAttackAffixes) noAttack = true;
                else if (id == Stat.ItemGenerationCannotRollCasterAffixes) noCaster = true;
            }
        }
    }

    Item? RollCore(Item item, ItemRarity rarity, Random rng, (int Count, int MaxEach)? shape,
        ModCatalog.Mod? guaranteed, int? maxModLevel, bool respectMetamods, string? requiredTag, int? affinityPercent,
        Func<ModCatalog.Mod, bool>? allow = null, int? onlySide = null, byte memoryStrands = 0)
    {
        var itemMods = item.Mods;
        bool hasExplicit = false;
        for (int i = 0; i < itemMods.Count; i++)
            if (itemMods[i].Section == ModSection.Explicit) { hasExplicit = true; break; }

        List<ItemMod> kept;
        bool origLockPrefixes = false, origLockSuffixes = false, origNoAttack = false, origNoCaster = false;
        if (!hasExplicit)
        {
            kept = itemMods.Count == 0 ? [] : [.. itemMods];
        }
        else
        {
            var fractured = item.FracturedCount > 0 ? item.FracturedIndexes() : null;
            if (respectMetamods || requiredTag is not null)
                ReadMetacraftFlags(itemMods, out origLockPrefixes, out origLockSuffixes, out origNoAttack, out origNoCaster);
            kept = new List<ItemMod>(itemMods.Count);
            for (int i = 0; i < itemMods.Count; i++)
            {
                var m = itemMods[i];
                if (m.Section != ModSection.Explicit || (fractured is not null && fractured.Contains(i)))
                {
                    kept.Add(m);
                    continue;
                }
                // onlySide (Eldritch Chaos): the explicits of the other side are not rerolled and stay. "Prefixes/Suffixes Cannot Be Changed" does not protect the rerolled side (poewiki.net, Metamod).
                if (onlySide is int keepSide)
                {
                    if (catalog.Mods.ByHash(m.Hash)?.GenerationType != keepSide) kept.Add(m);
                    continue;
                }
                if (respectMetamods && (origLockPrefixes || origLockSuffixes)
                    && catalog.Mods.ByHash(m.Hash) is { } km
                    && ((km.GenerationType == Prefix && origLockPrefixes) || (km.GenerationType == Suffix && origLockSuffixes)))
                    kept.Add(m);
            }
        }

        var result = item with { Rarity = rarity, Mods = kept, NameWords = [] };
        if (catalog.ByHash(item.TypeHash) is not { } t || !t.Components.Contains("Mods") || rarity is not (ItemRarity.Magic or ItemRarity.Rare))
            return result;
        // A Wildwood charm is magic with one modifier (Affliction): its three bases each open one attribute's charm mods.
        if (t.Class == "AnimalCharm")
        {
            rarity = ItemRarity.Magic;
            result = result with { Rarity = rarity };
        }
        // CoE beta rare counts: affixNumberGeneration[6] = [2/3, 1/4, 1/12] for 4, 5 or 6 affixes.
        // Jewel classes cap at 4 (2 per side), affixNumberGeneration[4] = [.65,.35] for 3 or 4 affixes.
        var (count, maxPrefix, maxSuffix) = shape is { } fixedShape
            ? (fixedShape.Count, fixedShape.MaxEach, fixedShape.MaxEach)
            : rarity == ItemRarity.Magic
                ? t.Class == "AnimalCharm" ? (1, 1, 1) : (rng.Next(1, 3), 1, 1)
                : RarePlan(t, item, rng);
        // The kept other side counts towards the total; a single-side reroll (Eldritch Chaos) draws 1-3 affixes for
        // that side independently of how many mods sit on the other side.
        if (onlySide is int side)
        {
            int sideCap = side == Prefix ? maxPrefix : maxSuffix;
            int keptExplicit = 0, keptOnSide = 0;
            for (int i = 0; i < kept.Count; i++)
            {
                if (kept[i].Section != ModSection.Explicit) continue;
                keptExplicit++;
                if (catalog.Mods.ByHash(kept[i].Hash)?.GenerationType == side) keptOnSide++;
            }
            int keptOther = keptExplicit - keptOnSide;
            int sideTarget = sideCap <= 1 ? sideCap : Math.Min(sideCap, rng.Next(12) switch { < 8 => 1, < 11 => 2, _ => 3 });
            count = keptOther + Math.Min(sideCap, Math.Max(sideTarget, keptOnSide + 1));
        }
        // A required-tag reforge must use the roll restrictions present before it removes the old explicits.
        bool genNoAttack = false, genNoCaster = false;
        if (requiredTag is not null)
        {
            genNoAttack = origNoAttack;
            genNoCaster = origNoCaster;
        }
        else if (respectMetamods && hasExplicit && kept.Count > 0)
        {
            ReadMetacraftFlags(kept, out _, out _, out genNoAttack, out genNoCaster);
        }
        bool hasGenFilter = genNoAttack || genNoCaster;
        bool GenAllows(ModCatalog.Mod mod) =>
            !(genNoAttack && mod.Tags.Contains("attack")) && !(genNoCaster && mod.Tags.Contains("caster"));

        var tables = CurrentTables();
        var baseTagBits = BaseTagBitsOf(tables, t);
        int effectiveLevel = Math.Min(item.ItemLevel, maxModLevel ?? item.ItemLevel);
        HashSet<string>? rolledTags = t.Cluster is null ? null : new(StringComparer.Ordinal);
        bool unfilteredFastPath = !hasGenFilter && allow is null && t_affixFilter is null && memoryStrands == 0 && affinityPercent is null;

        CompiledPool? compiledPool = null;
        bool hasExtraPoolTags = false;
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool;
        void LoadCurrentPool()
        {
            var cp = ItemCompiledPool(tables, t, item, effectiveLevel, rolledTags, out hasExtraPoolTags);
            if (unfilteredFastPath)
            {
                compiledPool = cp;
                pool = cp.Entries;
                return;
            }
            compiledPool = null;
            var src = cp.Entries;
            List<(ModCatalog.Mod Mod, int Weight)> current;
            if (!hasGenFilter && allow is null)
            {
                current = new List<(ModCatalog.Mod, int)>(src);
            }
            else
            {
                current = new List<(ModCatalog.Mod, int)>(src.Length);
                for (int i = 0; i < src.Length; i++)
                {
                    var entry = src[i];
                    if (hasGenFilter && !GenAllows(entry.Mod)) continue;
                    if (allow is not null && !allow(entry.Mod)) continue;
                    current.Add(entry);
                }
            }
            if (t_affixFilter is { } filter) current = filter(current).ToList();
            else if (memoryStrands > 0) current = RateMemoryStrandTiers(current, memoryStrands);
            pool = current;
        }

        var chosen = new List<ModCatalog.Mod>(count + 2);
        var usedHashes = new HashSet<uint>();
        var usedFamilies = new HashSet<int>();
        int prefixCount = 0, suffixCount = 0;
        bool anyChosenAddedTags = false;
        bool Track(ModCatalog.Mod mod)
        {
            chosen.Add(mod);
            usedHashes.Add(mod.Hash);
            if (mod.GenerationType == Prefix) prefixCount++;
            else if (mod.GenerationType == Suffix) suffixCount++;
            for (int f = 0; f < mod.Families.Count; f++) usedFamilies.Add(mod.Families[f]);
            if (mod.AddedTags.Count > 0) anyChosenAddedTags = true;
            if (rolledTags is null || mod.AddedTags.Count == 0) return false;
            int previousCount = rolledTags.Count;
            rolledTags.UnionWith(mod.AddedTags);
            return rolledTags.Count != previousCount;
        }
        for (int i = 0; i < kept.Count; i++)
            if (kept[i].Section == ModSection.Explicit && catalog.Mods.ByHash(kept[i].Hash) is { } km)
                Track(km);
        int keptCount = chosen.Count;
        if (guaranteed is not null && guaranteed.CanGenerateWith(in baseTagBits, chosen)) Track(guaranteed);
        LoadCurrentPool();

        bool Fits(ModCatalog.Mod mod)
        {
            if (mod.GenerationType == Prefix ? prefixCount >= maxPrefix : suffixCount >= maxSuffix) return false;
            if (usedHashes.Contains(mod.Hash)) return false;
            var fams = mod.Families;
            for (int f = 0; f < fams.Count; f++)
                if (usedFamilies.Contains(fams[f])) return false;
            return (!anyChosenAddedTags && !hasExtraPoolTags) || mod.CanGenerateWith(in baseTagBits, chosen);
        }
        if (requiredTag is not null)
        {
            long reqTotal = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                var p = pool[i];
                if (p.Weight > 0 && p.Mod.Tags.Contains(requiredTag) && Fits(p.Mod))
                    reqTotal += p.Weight;
            }
            if (reqTotal <= 0) return null;
            long pick = rng.NextInt64(reqTotal);
            ModCatalog.Mod? picked = null;
            for (int i = 0; i < pool.Count; i++)
            {
                var p = pool[i];
                if (p.Weight <= 0 || !p.Mod.Tags.Contains(requiredTag) || !Fits(p.Mod)) continue;
                picked = p.Mod;
                if (pick < p.Weight) break;
                pick -= p.Weight;
            }
            if (picked is null) return null;
            if (Track(picked)) LoadCurrentPool();
        }
        // The affinity recipes weight the rest of the pool by whether it shares a tag with the item's current affixes.
        HashSet<string>? affinityTags = null;
        if (affinityPercent is not null)
        {
            affinityTags = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < item.Mods.Count; i++)
                if (item.Mods[i].Section == ModSection.Explicit && catalog.Mods.ByHash(item.Mods[i].Hash) is { } am)
                    foreach (string tag in am.Tags) affinityTags.Add(tag);
            if (affinityTags.Count == 0) affinityTags = null;
        }
        while (chosen.Count < count)
        {
            ModCatalog.Mod? picked = null;
            if (compiledPool is not null && !((anyChosenAddedTags || hasExtraPoolTags) && compiledPool.HasGenerationWeights))
            {
                picked = compiledPool.DrawExact(prefixCount < maxPrefix, suffixCount < maxSuffix, usedHashes, usedFamilies, rng);
            }
            else
            {
                long total = 0;
                for (int i = 0; i < pool.Count; i++)
                {
                    var p = pool[i];
                    if (!Fits(p.Mod)) continue;
                    int w = affinityPercent is { } percent && affinityTags is not null && affinityTags.Overlaps(p.Mod.Tags)
                        ? Math.Max(1, p.Weight * (100 + percent) / 100)
                        : p.Weight;
                    if (w > 0) total += w;
                }
                if (total <= 0) break;
                long pick = rng.NextInt64(total);
                for (int i = 0; i < pool.Count; i++)
                {
                    var p = pool[i];
                    if (!Fits(p.Mod)) continue;
                    int w = affinityPercent is { } percent && affinityTags is not null && affinityTags.Overlaps(p.Mod.Tags)
                        ? Math.Max(1, p.Weight * (100 + percent) / 100)
                        : p.Weight;
                    if (w <= 0) continue;
                    picked = p.Mod;
                    if (pick < w) break;
                    pick -= w;
                }
            }
            if (picked is null) break;
            if (Track(picked)) LoadCurrentPool();
        }
        // Prefixes first, as the tooltip lists them (stable partition matching OrderBy(m => m.GenerationType)).
        int newCount = chosen.Count - keptCount;
        var mods = new List<ItemMod>(kept.Count + newCount);
        mods.AddRange(kept);
        if (guaranteed is null or { GenerationType: Prefix or Suffix })
        {
            for (int i = keptCount; i < chosen.Count; i++)
                if (chosen[i].GenerationType == Prefix) mods.Add(chosen[i].Roll(ModSection.Explicit, rng));
            for (int i = keptCount; i < chosen.Count; i++)
                if (chosen[i].GenerationType != Prefix) mods.Add(chosen[i].Roll(ModSection.Explicit, rng));
        }
        else
        {
            foreach (var mod in chosen.Skip(keptCount).OrderBy(m => m.GenerationType))
                mods.Add(mod.Roll(ModSection.Explicit, rng));
        }
        if (onlySide is not null)
        {
            // A side-only reroll mixes kept and new explicits: fractured first (FracturedCount counts the leading explicits),
            // then prefixes, then suffixes.
            var explicitMods = mods.Where(m => m.Section == ModSection.Explicit).ToList();
            int fracturedKept = Math.Min(item.FracturedCount, explicitMods.Count);
            mods = [.. mods.Where(m => m.Section != ModSection.Explicit), .. explicitMods.Take(fracturedKept),
                .. explicitMods.Skip(fracturedKept).OrderBy(m => catalog.Mods.ByHash(m.Hash)?.GenerationType ?? 0)];
        }
        return result with { Mods = mods, NameWords = rarity == ItemRarity.Rare ? RareName(t, rng) : [] };
    }

    /// <summary>Moves each eligible affix one tier within its family. A roll past an end keeps the affix.</summary>
    public Item? ChangeAffixTiers(Item item, ItemCatalog.BaseType type, Random rng)
    {
        if (item.Rarity != ItemRarity.Rare || !TryModifiable(item, out _)
            || !ItemDrops.EquipmentClasses.Contains(type.Class) && type.Class is not ("Jewel" or "AbyssJewel")
            || ClusterJewels.ThemeOf(type, item) is not null) return null;
        var available = Pool(type, item).Select(entry => entry.Mod).ToArray();
        var fractured = item.FracturedIndexes();
        var mods = item.Mods.ToArray();
        bool eligible = false;
        for (int i = 0; i < mods.Length; i++)
        {
            if (mods[i].Section != ModSection.Explicit || fractured.Contains(i)
                || catalog.Mods.ByHash(mods[i].Hash) is not { Families.Count: > 0 } current) continue;
            var family = available.Where(affix => affix.GenerationType == current.GenerationType && affix.ModType == current.ModType
                && affix.Families.SequenceEqual(current.Families)).OrderBy(affix => affix.Level).ThenBy(affix => affix.Row).ToArray();
            int at = Array.FindIndex(family, mod => mod.Hash == current.Hash);
            if (at < 0 || family.Length < 2) continue;
            eligible = true;
            int next = at + (rng.Next(2) == 0 ? -1 : 1);
            if ((uint)next < (uint)family.Length) mods[i] = family[next].Roll(ModSection.Explicit, rng);
        }
        return eligible ? item with { Mods = mods } : null;
    }

    /// <summary>Divine Orb: every explicit mod keeps its place and tier and rerolls only its values (a new tier would
    /// change the mod, and the client reorders the tooltip by mod). Null when the item has no explicit mods.</summary>
    public Item? Reforge(Item item, Random rng, UniqueCatalog.StatRoll? own = null)
    {
        if (Unmodifiable(item)) return null;
        var rules = new MetacraftRules(item, catalog.Mods);
        bool Mutable(int i) => item.Mods[i].Section == ModSection.Explicit && !rules.Protected(i) && catalog.Mods.ByHash(item.Mods[i].Hash) is not null;
        if (!Enumerable.Range(0, item.Mods.Count).Any(Mutable)) return null;
        return item with { Mods = [.. item.Mods.Select((m, i) => Mutable(i) ? Reroll(m, rng, own) : m)] };
    }

    ItemMod Reroll(ItemMod m, Random rng, UniqueCatalog.StatRoll? own)
    {
        var mod = catalog.Mods.ByHash(m.Hash)!;
        if (RerollTimeless(m, mod, rng) is { } timeless) return timeless;
        return own is null ? mod.Roll(m.Section, rng) : UniqueCatalog.RollOwn(mod, m.Section, rng, stat => own(mod, m.Section, stat));
    }

    static ItemMod? RerollTimeless(ItemMod m, ModCatalog.Mod mod, Random rng)
    {
        var entry = TimelessJewelCatalog.All.FirstOrDefault(e => e.ModId == mod.Id);
        if (entry is null || entry.Conquerors.Length == 0 || entry.MaxSeed < entry.MinSeed) return null;
        var values = new int[Math.Max(mod.Stats.Count, m.Values.Count)];
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            uint stat = mod.Stats[i].Id;
            if (stat == Stat.LocalUniqueJewelAlternateTreeVersion)
                values[i] = entry.TreeVersion;
            else if (stat == Stat.LocalUniqueJewelAlternateTreeSeed)
                values[i] = rng.Next(entry.MinSeed, entry.MaxSeed + 1);
            else if (stat == Stat.LocalUniqueJewelAlternateTreeKeystone)
                values[i] = entry.Conquerors[rng.Next(entry.Conquerors.Length)].Index;
            else if (stat == Stat.LocalJewelEffectBaseRadius)
                values[i] = i < m.Values.Count && m.Values[i] > 0 ? m.Values[i] : 1500;
            else if (stat == Stat.LocalIsAlternateTreeJewel)
                values[i] = 1;
            else if (i < m.Values.Count)
                values[i] = m.Values[i];
            else
                values[i] = mod.RangeAt(i).Min;
        }
        for (int i = mod.Stats.Count; i < m.Values.Count; i++)
            values[i] = m.Values[i];
        return m with { Values = values };
    }

    public Item? Scour(Item item)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) || Unmodifiable(item)) return null;
        var rules = new MetacraftRules(item, catalog.Mods);
        var kept = item.Mods.Where((m, i) => m.Section != ModSection.Explicit || rules.Protected(i)).ToArray();
        int count = kept.Count(m => m.Section == ModSection.Explicit);
        var rarity = count == 0 ? ItemRarity.Normal : count == 1 ? ItemRarity.Magic : ItemRarity.Rare;
        if (kept.Length == item.Mods.Count && rarity == item.Rarity) return null;
        return item with { Mods = kept, Rarity = rarity, Identified = true, NameWords = rarity == ItemRarity.Rare ? item.NameWords : [] };
    }

    /// <summary>Annulment's validated explicit-affix removal: one random unprotected explicit leaves a magic or rare
    /// item; rarity and name stay. Refused targets return null before removing or spending: non-magic/rare,
    /// corrupted/mirrored, unknown/unsupported/unmodifiable bases and items with no eligible explicit.</summary>
    public Item? Annul(Item item, Random rng) => Annul(item, rng, null);

    /// <summary>As <see cref="Annul(Item, Random)"/>, removing only a mod of <paramref name="side"/> when it is given.</summary>
    public Item? Annul(Item item, Random rng, int? side)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) || !TryModifiable(item, out _)) return null;
        var rules = new MetacraftRules(item, catalog.Mods);
        var candidates = Enumerable.Range(0, item.Mods.Count).Where(i => item.Mods[i].Section == ModSection.Explicit && !rules.Protected(i)
            && (side is null || catalog.Mods.ByHash(item.Mods[i].Hash)?.GenerationType == side)
            && (catalog.Mods.ByHash(item.Mods[i].Hash) is not { } mod || rules.Allows(mod))).ToArray();
        if (candidates.Length == 0) return null;
        int removed = candidates[rng.Next(candidates.Length)];
        return item with { Mods = [.. item.Mods.Where((_, i) => i != removed)] };
    }

    /// <summary>Corrupts an identified Expedition Logbook with 4 equal outcomes while preserving <c>ExpeditionSaga</c>
    /// areas and implicits: no change, unidentified (non-normal), 4-6 mod rare, or 8-mod (4P/4S) rare.</summary>
    public Item CorruptExpeditionLogbook(ItemCatalog.BaseType type, Item item, Random random) =>
        random.Next(4) switch
        {
            0 => item with { Corrupted = true },
            1 => item.Rarity == ItemRarity.Normal
                ? item with { Corrupted = true }
                : item with { Corrupted = true, Identified = false },
            2 => Pool(type, item).Count > 0
                ? Roll(item, ItemRarity.Rare, random, respectMetamods: false) with { Corrupted = true, Identified = true }
                : item with { Corrupted = true },
            _ => Pool(type, item).Count > 0
                ? Roll(item, ItemRarity.Rare, random, shape: (8, 4), respectMetamods: false) with { Corrupted = true, Identified = true }
                : item with { Corrupted = true },
        };

    /// <summary>Blessed Orb: every implicit mod keeps its place and tier and rerolls only its values within the tier, as
    /// <see cref="Reforge"/> does for explicits; explicit, enchant and other mods stay. Also rerolls the numeric values
    /// of per-area implicits on items carrying <see cref="Item.ExpeditionSaga"/>. Null when the item has no implicit
    /// mod (nothing is spent).</summary>
    public Item? Bless(Item item, Random rng, UniqueCatalog.StatRoll? own = null)
    {
        if (Unmodifiable(item)) return null;
        bool hasItemImplicits = item.Mods.Any(m => m.Section == ModSection.Implicit);
        bool hasSagaImplicits = item.ExpeditionSaga is { Areas.Count: > 0 } saga
            && saga.Areas.Any(a => a.Implicits.Any(m => catalog.Mods.ByHash(m.Hash) is not null));
        if (!hasItemImplicits && !hasSagaImplicits) return null;
        var result = item;
        if (hasItemImplicits)
            result = result with
            {
                Mods = [.. item.Mods.Select(m => m.Section == ModSection.Implicit && catalog.Mods.ByHash(m.Hash) is not null
                    ? Reroll(m, rng, own) : m)],
            };
        if (hasSagaImplicits)
        {
            var areas = new ExpeditionSagaArea[item.ExpeditionSaga!.Areas.Count];
            for (int i = 0; i < areas.Length; i++)
            {
                var area = item.ExpeditionSaga.Areas[i];
                if (area.Implicits.Count == 0)
                {
                    areas[i] = area;
                    continue;
                }
                var implicits = new ItemMod[area.Implicits.Count];
                for (int j = 0; j < implicits.Length; j++)
                {
                    var m = area.Implicits[j];
                    implicits[j] = catalog.Mods.ByHash(m.Hash) is not null ? Reroll(m, rng, own) : m;
                }
                areas[i] = area with { Implicits = implicits };
            }
            result = result with { ExpeditionSaga = item.ExpeditionSaga with { Areas = areas } };
        }
        return result;
    }

    /// <summary>One more explicit affix, drawn by weight from the base's pool at its item level: no family already on the
    /// item and at most <paramref name="maxEach"/> prefixes / suffixes. The old mods stay; null when nothing fits.</summary>
    public Item? AddAffix(Item item, int maxEach, Random rng, bool respectMetamods = true) =>
        AddAffix(item, (maxEach, maxEach), rng, respectMetamods);

    /// <summary>One more explicit affix with separate prefix and suffix caps; see <see cref="AddAffix(Item, int, Random, bool)"/>.</summary>
    public Item? AddAffix(Item item, (int Prefix, int Suffix) max, Random rng, bool respectMetamods = true) =>
        AddAffixCore(item, max, rng, respectMetamods, requiredTag: null);

    /// <summary>A Harvest augment's added modifier: one with this Tags.dat tag, as <see cref="AddAffix"/> otherwise.</summary>
    public Item? AddTaggedAffix(Item item, int maxEach, Random rng, string tag, bool respectMetamods = true) =>
        AddTaggedAffix(item, (maxEach, maxEach), rng, tag, respectMetamods);

    /// <summary>A tagged affix with separate prefix and suffix caps; see <see cref="AddAffix(Item, int, Random, bool)"/>.</summary>
    public Item? AddTaggedAffix(Item item, (int Prefix, int Suffix) max, Random rng, string tag, bool respectMetamods = true) =>
        AddAffixCore(item, max, rng, respectMetamods, tag);

    /// <summary>One more explicit affix among those whose spawn weights give <paramref name="spawnTag"/> a positive weight
    /// (an influence's item tag, for example), as <see cref="AddAffix(Item, (int Prefix, int Suffix), Random, bool)"/>
    /// otherwise; null when none fits.</summary>
    public Item? AddAffixSpawnedBy(Item item, (int Prefix, int Suffix) max, Random rng, string spawnTag,
        bool respectMetamods = true) =>
        AddAffixCore(item, max, rng, respectMetamods, requiredTag: null, spawnTag: spawnTag);

    /// <summary>Whether an explicit mod on the item can spawn with <paramref name="spawnTag"/> (a positive weight for it).</summary>
    public bool HasAffixSpawnedBy(Item item, string spawnTag) =>
        item.Mods.Any(m => m.Section == ModSection.Explicit && catalog.Mods.ByHash(m.Hash) is { } mod
            && mod.SpawnWeights.Any(w => w.Tag == spawnTag && w.Weight > 0));

    /// <summary>The affixes <see cref="AddAffix"/> may add: the base's pool at the item's level, without families
    /// already on the item, without a side that already has <paramref name="maxEach"/> of that kind, and filtered by
    /// the item's metamods and an optional Tags.dat tag.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> AffixesToAdd(Item item, int maxEach, bool respectMetamods = true,
        string? requiredTag = null) => AffixesToAdd(item, (maxEach, maxEach), respectMetamods, requiredTag);

    /// <summary>The affixes <see cref="AddAffix"/> may add with separate prefix and suffix caps.</summary>
    public IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> AffixesToAdd(Item item, (int Prefix, int Suffix) max,
        bool respectMetamods = true, string? requiredTag = null) =>
        AffixesToAdd(item, max, respectMetamods ? new MetacraftRules(item, catalog.Mods) : null, requiredTag);

    /// <summary>Harvest's Augment, "Add a new {Tag} modifier and remove another random modifier" (HarvestCraftOptions
    /// rows 62-71): first adds a mod with this <c>Tags.dat</c> tag within the limits of the item as it is, so a full
    /// item, or one whose open side admits no such mod, is refused; then removes one random other explicit mod that is
    /// not fractured or on a side Prefixes/Suffixes Cannot Be Changed locks, never the added one. Cannot Roll
    /// Attack/Caster Modifiers filters the addition and may itself be removed (poewiki Metamod: "respected when adding,
    /// ignored when removing"). Null, with nothing changed, when the item is not a modifiable magic or rare, no mod can
    /// be added, or no other mod can be removed.</summary>
    public Item? RemoveAndAddTaggedAffix(Item item, (int Prefix, int Suffix) max, Random rng, string tag)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) || !TryModifiable(item, out _)) return null;
        var rules = new MetacraftRules(item, catalog.Mods);
        var candidates = Enumerable.Range(0, item.Mods.Count)
            .Where(i => item.Mods[i].Section == ModSection.Explicit && !rules.Protected(i)).ToArray();
        if (candidates.Length == 0) return null;
        var allowed = AffixesToAdd(item, max, rules, tag);
        if (allowed.Count == 0) return null;
        var added = Pick(allowed, rng);
        // The removal only frees a slot and a family, so the added mod still fits what is left; placing it after the
        // removal keeps it on its side's tooltip order.
        int removed = candidates[rng.Next(candidates.Length)];
        return AddExplicit(item with { Mods = [.. item.Mods.Where((_, i) => i != removed)] }, added, rng);
    }

    /// <summary><see cref="AffixesToAdd(Item, (int Prefix, int Suffix), bool, string?)"/> filtered by
    /// <paramref name="rules"/> (none when null), which may be read from the item before a removal.</summary>
    IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> AffixesToAdd(Item item, (int Prefix, int Suffix) max,
        MetacraftRules? rules, string? requiredTag)
    {
        if (catalog.ByHash(item.TypeHash) is not { } t) return [];
        var have = item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        return [.. Pool(t, item).Where(p => (rules is null || rules.Allows(p.Mod)) &&
            have.Count(h => h.GenerationType == p.Mod.GenerationType) < (p.Mod.GenerationType == Prefix ? max.Prefix : max.Suffix) &&
            !have.Any(h => h.Families.Intersect(p.Mod.Families).Any()) && p.Mod.CanGenerateWith(t.Tags, have) &&
            (requiredTag is null || p.Mod.Tags.Contains(requiredTag)))];
    }

    public delegate IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> AffixFilter(
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool);

    [ThreadStatic] static AffixFilter? t_affixFilter;

    /// <summary>Filter random affixes for the duration of one synchronous roll, after eligibility checks.
    /// The filter must leave the shared pool intact. Nested calls restore the enclosing filter.</summary>
    public static T WithAffixFilter<T>(AffixFilter filter, Func<T> roll)
    {
        var outer = t_affixFilter;
        t_affixFilter = filter;
        try { return roll(); }
        finally { t_affixFilter = outer; }
    }

    /// <summary>The pool through the enclosing <see cref="WithAffixFilter"/> filter, for callers that pick from a pool
    /// themselves; unchanged outside one.</summary>
    public static IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> FilterAffixes(
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool) => t_affixFilter is { } filter ? filter(pool) : pool;

    /// <summary>The Foulborn orbs' "higher level modifiers being more likely" (their CurrencyItems text): each eligible
    /// affix weighs <c>weight × (1 + Mods.Level / 20)</c>, the rule Deepwater's vat used, so low tiers can still roll.</summary>
    static IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> FavorHigherTiers(IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool) =>
        [.. pool.Select(p => (p.Mod, Math.Max(1, p.Weight * (1 + p.Mod.Level / 20))))];

    Item? AddAffixCore(Item item, (int Prefix, int Suffix) max, Random rng, bool respectMetamods, string? requiredTag,
        bool favorHigherTiers = false, string? spawnTag = null, byte memoryStrands = 0)
    {
        var allowed = AffixesToAdd(item, max, respectMetamods, requiredTag);
        if (spawnTag is not null)
            allowed = [.. allowed.Where(p => p.Mod.SpawnWeights.Any(w => w.Tag == spawnTag && w.Weight > 0))];
        if (t_affixFilter is { } filter) allowed = filter(allowed);
        else if (memoryStrands > 0) allowed = RateMemoryStrandTiers(allowed, memoryStrands);
        if (allowed.Count == 0) return null;
        if (favorHigherTiers) allowed = FavorHigherTiers(allowed);
        return AddExplicit(item, Pick(allowed, rng), rng);
    }

    /// <summary>The item with <paramref name="added"/> rolled as one more explicit, in its place on the tooltip (prefixes
    /// before suffixes, never before the fractured mods). No cap or family check: the caller decides it fits.</summary>
    public Item AddExplicit(Item item, ModCatalog.Mod added, Random rng)
    {
        // Prefixes before suffixes, as Roll orders them.
        var mods = item.Mods.ToList();
        int at = added.GenerationType == Prefix
            ? mods.FindLastIndex(m => m.Section == ModSection.Explicit && catalog.Mods.ByHash(m.Hash)?.GenerationType == Prefix) + 1
            : mods.Count;
        if (at == 0) at = mods.FindIndex(m => m.Section == ModSection.Explicit) is int e and >= 0 ? e : mods.Count;
        // Never before the fractured mods, which stay the first explicits.
        if (item.FracturedIndexes() is { Count: > 0 } f) at = Math.Max(at, f.Max() + 1);
        mods.Insert(at, added.Roll(ModSection.Explicit, rng));
        return item with { Mods = mods };
    }

    /// <summary>Two Words.dat keys (prefix from list 1, suffix from list 2) for the base's tags; empty without Words.dat.</summary>
    public IReadOnlyList<uint> RareName(ItemCatalog.BaseType t, Random rng)
    {
        var tables = CurrentTables();
        var tagBits = BaseTagBitsOf(tables, t);
        var cached = tables.RareNames.GetOrAdd(tagBits, BuildRareNames);
        if (cached.PrefixKeys.Length == 0 || cached.SuffixKeys.Length == 0) return [];
        return [DrawCached(cached.PrefixKeys, cached.PrefixCum, rng), DrawCached(cached.SuffixKeys, cached.SuffixCum, rng)];
    }

    CachedRareNames BuildRareNames(ModTagBits tagBits)
    {
        var pKeys = new List<uint>();
        var pCum = new List<long>();
        var sKeys = new List<uint>();
        var sCum = new List<long>();
        long pSum = 0, sSum = 0;
        var words = _compiledRareWords;
        for (int i = 0; i < words.Length; i++)
        {
            var w = words[i];
            int weight = 0;
            var sw = w.SpawnWeights;
            for (int j = 0; j < sw.Length; j++)
            {
                if (tagBits.Contains(sw[j].TagId))
                {
                    weight = sw[j].Weight;
                    break;
                }
            }
            if (weight <= 0) continue;
            if (w.List == 1) { pSum += weight; pKeys.Add(w.Key); pCum.Add(pSum); }
            else { sSum += weight; sKeys.Add(w.Key); sCum.Add(sSum); }
        }
        return new([.. pKeys], [.. pCum], [.. sKeys], [.. sCum]);
    }

    static uint DrawCached(uint[] keys, long[] cum, Random rng)
    {
        long pick = rng.NextInt64(cum[^1]);
        int lo = 0, hi = cum.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (pick < cum[mid]) hi = mid;
            else lo = mid + 1;
        }
        return keys[lo];
    }

    /// <summary>Vaal Orb on a rare item: <paramref name="count"/> random explicit affixes leave and as many new ones come
    /// (<see cref="AddAffix"/>, at most the configured caps of each kind); the others stay.</summary>
    public Item ReplaceAffixes(Item item, int count, Random rng)
    {
        var fractured = item.FracturedIndexes();
        var explicits = item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !fractured.Contains(p.i)).Select(p => p.i)
            .OrderBy(_ => rng.Next()).Take(count).ToHashSet();
        var result = item with { Mods = [.. item.Mods.Where((_, i) => !explicits.Contains(i))] };
        var max = RareMaxAffixes(item);
        for (int n = 0; n < explicits.Count && AddAffix(result, max, rng, respectMetamods: false) is { } added; n++) result = added;
        return result;
    }

    /// <summary>A rare name for this item's base; empty when the base is unknown.</summary>
    public IReadOnlyList<uint> RareName(Item item, Random rng) => catalog.ByHash(item.TypeHash) is { } t ? RareName(t, rng) : [];

    /// <summary>"Dire Bane" from the keys (for logs and /item_mods).</summary>
    public string NameOf(IReadOnlyList<uint> keys) => string.Concat(keys.Select(k => _words.FirstOrDefault(w => w.Key == k)?.Text ?? $"[{k:x8}]"));

    static T Pick<T>(IReadOnlyList<(T Item, int Weight)> choices, Random rng)
    {
        long pick = rng.NextInt64(choices.Sum(c => (long)c.Weight));
        foreach (var (item, weight) in choices)
        {
            if (pick < weight) return item;
            pick -= weight;
        }
        return choices[^1].Item;
    }

    /// <summary>InfluenceTags.dat: the tag an influence (0 Shaper … 5 Warlord) gives an item class.</summary>
    static Dictionary<(int Class, int Influence), string> LoadInfluenceTags(string folder)
    {
        var result = new Dictionary<(int, int), string>();
        if (!ClientTables.Has("InfluenceTags") || !ClientTables.Has("Tags")) return result;
        var tags = ClientTables.Table("Tags");
        foreach (var r in ClientTables.Table("InfluenceTags"))
            result[(r.Int("ItemClass"), r.Int("Influence"))] =
                tags[r.Int("Tag")].Text("Id") ?? "";
        return result;
    }

    static List<Word> LoadWords(string folder)
    {
        if (!ClientTables.Has("Words") || !ClientTables.Has("Tags")) return [];
        List<string> tags;
        tags = [.. ClientTables.Table("Tags").Select(r => r.Text("Id") ?? "")];
        return [.. ClientTables.Table("Words").Select(r => new Word(r.UInt("HASH32"), r.Text("Text") ?? "",
            r.Int("Wordlist"),
            [.. r.Ints("SpawnWeight_Tags").Zip(r.Ints("SpawnWeight_Values"),
                (k, v) => (k < tags.Count ? tags[k] : "", v))]))];
    }
}
