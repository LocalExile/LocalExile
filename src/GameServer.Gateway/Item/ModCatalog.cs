using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>Dense intern table mapping tag strings to compact <c>ushort</c> IDs for fast bitset weight matching and
/// tag-signature caching.</summary>
internal static class ModTagRegistry
{
    static readonly ConcurrentDictionary<string, ushort> Ids = new(StringComparer.Ordinal);
    static int _nextId;

    public static ushort Id(string tag)
    {
        if (Ids.TryGetValue(tag, out ushort existing)) return existing;
        return Ids.GetOrAdd(tag, static _ =>
        {
            int next = Interlocked.Increment(ref _nextId) - 1;
            if ((uint)next >= ushort.MaxValue)
                throw new InvalidOperationException("Exceeded maximum unique mod tag count.");
            return (ushort)next;
        });
    }

    public static ModTagBits Build(IReadOnlySet<string> tags)
    {
        if (tags.Count == 0) return ModTagBits.Empty;
        Span<ushort> ids = tags.Count <= 64 ? stackalloc ushort[tags.Count] : new ushort[tags.Count];
        int count = 0;
        ushort max = 0;
        foreach (string tag in tags)
        {
            ushort id = Id(tag);
            ids[count++] = id;
            if (id > max) max = id;
        }
        return ModTagBits.FromIds(ids[..count], max);
    }

    public static ModTagBits BuildWith(in ModTagBits baseBits, IReadOnlyCollection<string>? extra)
    {
        if (extra is null || extra.Count == 0) return baseBits;
        Span<ushort> ids = extra.Count <= 32 ? stackalloc ushort[extra.Count] : new ushort[extra.Count];
        int count = 0;
        ushort max = 0;
        foreach (string tag in extra)
        {
            ushort id = Id(tag);
            ids[count++] = id;
            if (id > max) max = id;
        }
        return baseBits.WithIds(ids[..count], max);
    }
}

/// <summary>Compact immutable bitset of interned tag IDs with value equality so identical tag sets share cached
/// affix and rare-name tables across bases.</summary>
internal readonly struct ModTagBits : IEquatable<ModTagBits>
{
    public static readonly ModTagBits Empty = new([], 0);

    readonly ulong[] _words;
    readonly int _hash;

    ModTagBits(ulong[] words, int hash)
    {
        _words = words;
        _hash = hash;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(ushort id)
    {
        var words = _words;
        if (words is null) return false;
        int w = id >> 6;
        return (uint)w < (uint)words.Length && (words[w] & (1UL << (id & 63))) != 0;
    }

    public static ModTagBits FromIds(ReadOnlySpan<ushort> ids, ushort maxId)
    {
        if (ids.Length == 0) return Empty;
        var words = new ulong[(maxId >> 6) + 1];
        for (int i = 0; i < ids.Length; i++)
        {
            ushort id = ids[i];
            words[id >> 6] |= 1UL << (id & 63);
        }
        return FinalizeWords(words);
    }

    public ModTagBits WithIds(ReadOnlySpan<ushort> ids, ushort maxId)
    {
        if (ids.Length == 0) return this;
        var existing = _words ?? [];
        // Fast check: if all extra bits are already set, avoid allocating a new array.
        bool allPresent = true;
        for (int i = 0; i < ids.Length; i++)
        {
            if (!Contains(ids[i])) { allPresent = false; break; }
        }
        if (allPresent) return this;
        int len = Math.Max(existing.Length, (maxId >> 6) + 1);
        var words = new ulong[len];
        if (existing.Length > 0) Array.Copy(existing, words, existing.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            ushort id = ids[i];
            words[id >> 6] |= 1UL << (id & 63);
        }
        return FinalizeWords(words);
    }

    static ModTagBits FinalizeWords(ulong[] words)
    {
        int len = words.Length;
        while (len > 0 && words[len - 1] == 0) len--;
        if (len == 0) return Empty;
        if (len != words.Length) Array.Resize(ref words, len);
        var hc = new HashCode();
        for (int i = 0; i < words.Length; i++) hc.Add(words[i]);
        return new ModTagBits(words, hc.ToHashCode());
    }

    public bool Equals(ModTagBits other)
    {
        if (_hash != other._hash) return false;
        var a = _words;
        var b = other._words;
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return (a is null || a.Length == 0) && (b is null || b.Length == 0);
        return a.AsSpan().SequenceEqual(b);
    }

    public override bool Equals(object? obj) => obj is ModTagBits other && Equals(other);
    public override int GetHashCode() => _hash;
}

/// <summary>
/// Mods.dat (the Mods client table, read when the catalog is made): what the server needs to put mods on items
/// (Agents/docs/protocol/13-items.md §2a). The client identifies a mod by its HASH16 and counts its stats itself
/// (StatsKey1..8 up to the first empty one), so every <see cref="ItemMod"/> is built here with exactly that many values.
/// </summary>
public sealed class ModCatalog
{
    readonly string folder;
    readonly bool hardMode;
    readonly ModRangeProvider? ranges;
    readonly Lock _snapshotLock = new();

    public ModCatalog(string folder = "data", bool hardMode = false, ModRangeProvider? ranges = null)
    {
        this.folder = folder;
        this.hardMode = hardMode;
        this.ranges = ranges;
        Ranges = ranges ?? ModRangeProvider.Default;
        var (rows, byHash, byId) = Load(folder, hardMode, Ranges);
        var byRow = new Dictionary<int, Mod>(rows.Count);
        foreach (var m in rows) byRow[m.Row] = m;
        _stockSnapshot = new ModSnapshot(rows, byRow, byHash, byId, null, null, null, null, null, 0, 0);
        _snapshot = _stockSnapshot;
    }

    public ModRangeProvider Ranges { get; }

    internal static readonly IReadOnlySet<string> EmptyTags = new HashSet<string>(0);

    sealed record RegisteredOverlay(long Id, string Owner, Mod Mod);
    sealed class ModSnapshot(
        List<Mod>? rows,
        Dictionary<int, Mod> stockByRow,
        Dictionary<ushort, Mod> stockByHash,
        Dictionary<string, Mod> stockById,
        Dictionary<int, Mod?>? deltaByRow,
        Dictionary<ushort, Mod?>? deltaByHash,
        Dictionary<string, Mod?>? deltaById,
        HashSet<int>? removedRows,
        List<Mod>? stockRows,
        long localRevision,
        long sharedRevision)
    {
        List<Mod>? _all = rows;
        readonly Lock _allLock = new();

        public long LocalRevision { get; } = localRevision;
        public long SharedRevision { get; } = sharedRevision;
        public bool HasAny => Volatile.Read(ref _all) is { } all ? all.Count > 0 : (stockRows!.Count > 0 || (deltaByRow is { Count: > 0 }));

        public Mod? GetRow(int row)
        {
            if (deltaByRow is not null && deltaByRow.TryGetValue(row, out var ov)) return ov;
            return stockByRow.GetValueOrDefault(row);
        }

        public Mod? GetHash(ushort hash)
        {
            if (deltaByHash is not null && deltaByHash.TryGetValue(hash, out var ov)) return ov;
            return stockByHash.GetValueOrDefault(hash);
        }

        public Mod? GetId(string id)
        {
            if (deltaById is not null && deltaById.TryGetValue(id, out var ov)) return ov;
            return stockById.GetValueOrDefault(id);
        }

        public List<Mod> Rows => Volatile.Read(ref _all) ?? MaterializeRows();

        List<Mod> MaterializeRows()
        {
            lock (_allLock)
            {
                if (_all is { } existing) return existing;
                var src = stockRows!;
                var built = new List<Mod>(src.Count + (deltaByRow?.Count ?? 0));
                for (int i = 0; i < src.Count; i++)
                {
                    var m = src[i];
                    if (removedRows is not null && removedRows.Contains(m.Row)) continue;
                    if (deltaByRow is not null && deltaByRow.TryGetValue(m.Row, out var rep))
                    {
                        if (rep is not null) built.Add(rep);
                    }
                    else built.Add(m);
                }
                if (deltaByRow is not null)
                {
                    foreach (var (row, mod) in deltaByRow)
                        if (mod is not null && !stockByRow.ContainsKey(row))
                            built.Add(mod);
                }
                Volatile.Write(ref _all, built);
                return built;
            }
        }

        public ModSnapshot WithRevisions(long localRev, long sharedRev) =>
            new(_all, stockByRow, stockByHash, stockById, deltaByRow, deltaByHash, deltaById, removedRows, stockRows, localRev, sharedRev);

        public ModSnapshot WithDelta(
            Dictionary<int, Mod?> deltaRow,
            Dictionary<ushort, Mod?> deltaHash,
            Dictionary<string, Mod?> deltaId,
            HashSet<int>? removed,
            long localRev,
            long sharedRev) =>
            new(null, stockByRow, stockByHash, stockById, deltaRow, deltaHash, deltaId, removed, _all ?? stockRows, localRev, sharedRev);
    }

    static ImmutableArray<RegisteredOverlay> _sharedOverlays = [];
    static long _sharedNextId;
    static long _sharedRevision;

    ImmutableArray<RegisteredOverlay> _localOverlays = [];
    long _localNextId;
    long _localRevision;
    readonly ModSnapshot _stockSnapshot;
    ModSnapshot _snapshot;

    /// <summary>Advances whenever shared runtime mod overlays change.</summary>
    public static long OverlayRevision => Volatile.Read(ref _sharedRevision);

    /// <summary>Advances whenever this catalog's instance or shared runtime mod overlays change.</summary>
    public long Revision => Volatile.Read(ref _localRevision) + Volatile.Read(ref _sharedRevision);

    /// <summary>Registers a runtime mod overlay visible to every <see cref="ModCatalog"/> instance, owned by <paramref name="owner"/>
    /// and automatically removed when that owner unloads.</summary>
    public static IDisposable RegisterOverlay(string owner, Mod mod)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ValidateOverlay(mod);
        long id = Interlocked.Increment(ref _sharedNextId);
        ImmutableInterlocked.Update(ref _sharedOverlays, list => list.Add(new(id, owner, mod)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }

    /// <summary>Registers a runtime mod overlay on this <see cref="ModCatalog"/> instance, owned by <paramref name="owner"/>
    /// and automatically removed when that owner unloads.</summary>
    public IDisposable Register(string owner, Mod mod)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ValidateOverlay(mod);
        long id = Interlocked.Increment(ref _localNextId);
        ImmutableInterlocked.Update(ref _localOverlays, list => list.Add(new(id, owner, mod)));
        Interlocked.Increment(ref _localRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _localOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _localRevision);
        }));
    }

    static void ValidateOverlay(Mod mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        if (string.IsNullOrWhiteSpace(mod.Id))
            throw new ArgumentException("Mod.Id must be non-empty.", nameof(mod));
    }

    sealed class Undo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }

    /// <summary>A stat of a mod: its Stats.dat Id, the Stat{n}Min / Stat{n}Max roll range, and Stats.dat IsLocal (the
    /// stat changes the item it is on, not the character).</summary>
    public sealed record ModStat(uint Id, int Min, int Max, bool Local = false)
    {
        public bool Scalable { get; init; } = true;
        /// <summary>The stat's Stats.dat Id (for text and logs).</summary>
        public string Name => Program.Stats.Name(Id);
    }

    /// <summary>A Mods.dat row. GenerationType 1 prefix, 2 suffix, 3 unique / base implicit, 10 enchantment …;
    /// Domain 1 items.</summary>
    /// <summary>A Mods.dat row. Rolling (ItemRolls): SpawnWeights is the (Tags.dat Id, weight) list where the first tag the
    /// item has decides, GenerationWeights multiply that by weight / 100, Families exclude each other on one item.</summary>
    public sealed record Mod(int Row, string Id, ushort Hash, string Name, int Domain, int GenerationType, int Level,
        IReadOnlyList<ModStat> Stats)
    {
        public ModRangeProvider? Ranges { get; init; }
        public int MaxLevel { get; init; } = 100;
        public IReadOnlyList<int> Families { get; init; } = [];
        IReadOnlyList<(string Tag, int Weight)> _spawnWeights = [];
        IReadOnlyList<(string Tag, int Weight)> _generationWeights = [];
        IReadOnlySet<string> _addedTags = EmptyTags;
        (ushort TagId, int Weight)[] _compiledSpawnWeights = [];
        (ushort TagId, int Weight)[] _compiledGenerationWeights = [];
        ModTagBits _compiledAddedTags = ModTagBits.Empty;

        public IReadOnlyList<(string Tag, int Weight)> SpawnWeights
        {
            get => _spawnWeights;
            init { _spawnWeights = value; _compiledSpawnWeights = CompileWeights(value); }
        }
        public IReadOnlyList<(string Tag, int Weight)> GenerationWeights
        {
            get => _generationWeights;
            init { _generationWeights = value; _compiledGenerationWeights = CompileWeights(value); }
        }
        public bool EssenceOnly { get; init; }
        /// <summary>ModType.dat's Name for ModTypeKey: the Harvest conversion groups (ColdResistance, FireDamage …).</summary>
        public string ModType { get; init; } = "";
        public IReadOnlySet<string> Tags { get; init; } = EmptyTags;
        /// <summary>The tags this mod gives the item it is on (Mods.dat TagsKeys alone): MapZanaInfluenced gives a map
        /// uber_tier_map and zana_influenced_map, which open the tier-17 affix pool.</summary>
        public IReadOnlySet<string> AddedTags
        {
            get => _addedTags;
            init { _addedTags = value; _compiledAddedTags = value.Count == 0 ? ModTagBits.Empty : ModTagRegistry.Build(value); }
        }

        internal (ushort TagId, int Weight)[] CompiledSpawnWeights => _compiledSpawnWeights;
        internal (ushort TagId, int Weight)[] CompiledGenerationWeights => _compiledGenerationWeights;
        internal ModTagBits CompiledAddedTags => _compiledAddedTags;

        // Used exclusively by ModCatalog.Load before publishing a Mod row to reuse pre-indexed tagIds without re-hashing.
        internal void InitPrecomputed(
            IReadOnlyList<(string Tag, int Weight)> spawnWeights, (ushort TagId, int Weight)[] compiledSpawn,
            IReadOnlyList<(string Tag, int Weight)> genWeights, (ushort TagId, int Weight)[] compiledGen,
            IReadOnlySet<string> addedTags, ModTagBits compiledAdded)
        {
            _spawnWeights = spawnWeights;
            _compiledSpawnWeights = compiledSpawn;
            _generationWeights = genWeights;
            _compiledGenerationWeights = compiledGen;
            _addedTags = addedTags;
            _compiledAddedTags = compiledAdded;
        }

        static (ushort TagId, int Weight)[] CompileWeights(IReadOnlyList<(string Tag, int Weight)> source)
        {
            int count = source.Count;
            if (count == 0) return [];
            var result = new (ushort TagId, int Weight)[count];
            for (int i = 0; i < count; i++)
                result[i] = (ModTagRegistry.Id(source[i].Tag), source[i].Weight);
            return result;
        }
        public bool Unscalable { get; init; }
        /// <summary>What a mod does beyond its stats (monster mods: MonsterModCatalog): its BuffTemplates row (an aura or
        /// buff, BuffTemplate1), the monster it leaves on death (MonsterOnDeath) and its granted skills
        /// (GrantedEffectsPerLevelKeys).</summary>
        public int? BuffTemplate { get; init; }
        public string MonsterOnDeath { get; init; } = "";
        public int GrantedEffects { get; init; }
        public IReadOnlyList<int> GrantedEffectLevels { get; init; } = [];
        /// <summary>GrantedEffectsPerLevel overrides used by HardMode when this list is nonempty.</summary>
        public IReadOnlyList<int> RuthlessGrantedEffectLevels { get; init; } = [];

        /// <summary>The weight for an item with these tags: the first spawn tag it has, times the first generation tag
        /// it has / 100; 0 when no spawn tag matches.</summary>
        public int WeightFor(IReadOnlySet<string> tags)
        {
            int weight = 0;
            var sw = SpawnWeights;
            for (int i = 0; i < sw.Count; i++)
            {
                if (tags.Contains(sw[i].Tag)) { weight = sw[i].Weight; break; }
            }
            if (weight > 0)
            {
                var gw = GenerationWeights;
                for (int i = 0; i < gw.Count; i++)
                {
                    if (tags.Contains(gw[i].Tag)) { weight = weight * gw[i].Weight / 100; break; }
                }
            }
            return weight;
        }

        /// <summary>Fast bitset overload of <see cref="WeightFor(IReadOnlySet{string})"/> avoiding string hashing.</summary>
        internal int WeightFor(in ModTagBits tags)
        {
            int weight = 0;
            var sw = CompiledSpawnWeights;
            for (int i = 0; i < sw.Length; i++)
            {
                if (tags.Contains(sw[i].TagId)) { weight = sw[i].Weight; break; }
            }
            if (weight > 0)
            {
                var gw = CompiledGenerationWeights;
                for (int i = 0; i < gw.Length; i++)
                {
                    if (tags.Contains(gw[i].TagId)) { weight = weight * gw[i].Weight / 100; break; }
                }
            }
            return weight;
        }

        /// <summary>Recheck generation exclusions as affixes are chosen. The cached pool knows the base and
        /// theme, but not the tags added by retained or newly rolled explicits. Order matters: large and medium
        /// match before has_affliction_notable (0%), small matches after it.</summary>
        public bool CanGenerateWith(IReadOnlySet<string> baseTags, IReadOnlyList<Mod> affixes)
        {
            var gw = GenerationWeights;
            for (int i = 0; i < gw.Count; i++)
            {
                var (tag, weight) = gw[i];
                if (baseTags.Contains(tag)) return weight > 0;
                for (int j = 0; j < affixes.Count; j++)
                    if (affixes[j].AddedTags.Contains(tag)) return weight > 0;
            }
            return true;
        }

        internal bool CanGenerateWith(in ModTagBits baseTags, IReadOnlyList<Mod> affixes)
        {
            var gw = CompiledGenerationWeights;
            for (int i = 0; i < gw.Length; i++)
            {
                var (tagId, weight) = gw[i];
                if (baseTags.Contains(tagId)) return weight > 0;
                for (int j = 0; j < affixes.Count; j++)
                    if (affixes[j].AddedTags.Count > 0 && affixes[j].CompiledAddedTags.Contains(tagId))
                        return weight > 0;
            }
            return true;
        }

        /// <summary>The list a mod goes into when nothing else says so: prefixes and suffixes are explicit,
        /// enchantments enchants, everything else (base implicits, corruptions …) implicit.</summary>
        public ModSection DefaultSection => GenerationType switch { 1 or 2 => ModSection.Explicit, 10 or 19 or 21 or 22 => ModSection.Enchant, _ => ModSection.Implicit };

        /// <summary>The effective range of one stat: the database override when present, else the base Mods.dat range.</summary>
        public (int Min, int Max) RangeAt(int index) =>
            index >= 0 && index < Stats.Count
                ? Ranges?.Range(Id, index, Stats[index].Min, Stats[index].Max) ?? Normalise(Stats[index])
                : (0, 0);

        /// <summary>A range from world.db's mod_stat_overrides applies to this stat.</summary>
        public bool RangeOverridden(int index) => Ranges?.All.ContainsKey((Id, index)) == true;

        /// <summary>The effective maxima, in stat order (max-roll dev items and unique definitions use these).</summary>
        public IReadOnlyList<int> MaxValues() => [.. Stats.Select((_, i) => RangeAt(i).Max)];

        static (int Min, int Max) Normalise(ModStat stat) => (Math.Min(stat.Min, stat.Max), Math.Max(stat.Min, stat.Max));

        /// <summary>The mod with a value per stat rolled in its effective range, or in <paramref name="range"/> for a
        /// stat that gives one (a unique's own roll).</summary>
        public ItemMod Roll(ModSection section, Random random, Func<int, (int Min, int Max)?>? range = null)
        {
            var values = new int[Stats.Count];
            for (int i = 0; i < values.Length; i++)
            {
                var (min, max) = range?.Invoke(i) ?? RangeAt(i);
                values[i] = random.Next(Math.Min(min, max), Math.Max(min, max) + 1);
            }
            return new(section, Hash, values);
        }

        /// <summary>The mod with these values: missing ones are rolled, extra ones dropped (the client reads exactly one
        /// per stat).</summary>
        public ItemMod With(ModSection section, IReadOnlyList<int> values, Random random)
        {
            var rolled = Roll(section, random).Values;
            return new(section, Hash, [.. rolled.Select((v, i) => i < values.Count ? values[i] : v)]);
        }

        public bool Equals(Mod? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other is null) return false;
            return Row == other.Row
                && EqualityComparer<string>.Default.Equals(Id, other.Id)
                && Hash == other.Hash
                && EqualityComparer<string>.Default.Equals(Name, other.Name)
                && Domain == other.Domain
                && GenerationType == other.GenerationType
                && Level == other.Level
                && EqualityComparer<IReadOnlyList<ModStat>>.Default.Equals(Stats, other.Stats)
                && EqualityComparer<ModRangeProvider?>.Default.Equals(Ranges, other.Ranges)
                && MaxLevel == other.MaxLevel
                && EqualityComparer<IReadOnlyList<int>>.Default.Equals(Families, other.Families)
                && EqualityComparer<IReadOnlyList<(string Tag, int Weight)>>.Default.Equals(_spawnWeights, other._spawnWeights)
                && EqualityComparer<IReadOnlyList<(string Tag, int Weight)>>.Default.Equals(_generationWeights, other._generationWeights)
                && EssenceOnly == other.EssenceOnly
                && EqualityComparer<string>.Default.Equals(ModType, other.ModType)
                && EqualityComparer<IReadOnlySet<string>>.Default.Equals(Tags, other.Tags)
                && EqualityComparer<IReadOnlySet<string>>.Default.Equals(_addedTags, other._addedTags)
                && Unscalable == other.Unscalable
                && BuffTemplate == other.BuffTemplate
                && EqualityComparer<string>.Default.Equals(MonsterOnDeath, other.MonsterOnDeath)
                && GrantedEffects == other.GrantedEffects
                && EqualityComparer<IReadOnlyList<int>>.Default.Equals(GrantedEffectLevels, other.GrantedEffectLevels)
                && EqualityComparer<IReadOnlyList<int>>.Default.Equals(RuthlessGrantedEffectLevels, other.RuthlessGrantedEffectLevels);
        }

        public override int GetHashCode()
        {
            var h = new HashCode();
            h.Add(Row);
            h.Add(Id);
            h.Add(Hash);
            h.Add(Name);
            h.Add(Domain);
            h.Add(GenerationType);
            h.Add(Level);
            h.Add(Stats);
            h.Add(Ranges);
            h.Add(MaxLevel);
            h.Add(Families);
            h.Add(_spawnWeights);
            h.Add(_generationWeights);
            h.Add(EssenceOnly);
            h.Add(ModType);
            h.Add(Tags);
            h.Add(_addedTags);
            h.Add(Unscalable);
            h.Add(BuffTemplate);
            h.Add(MonsterOnDeath);
            h.Add(GrantedEffects);
            h.Add(GrantedEffectLevels);
            h.Add(RuthlessGrantedEffectLevels);
            return h.ToHashCode();
        }

        public override string ToString() => $"{Id} (row {Row})";
    }

    ModSnapshot CurrentSnapshot()
    {
        long localRev = Volatile.Read(ref _localRevision);
        long sharedRev = Volatile.Read(ref _sharedRevision);
        var current = Volatile.Read(ref _snapshot);
        if (current.LocalRevision == localRev && current.SharedRevision == sharedRev)
            return current;
        lock (_snapshotLock)
        {
            localRev = Volatile.Read(ref _localRevision);
            sharedRev = Volatile.Read(ref _sharedRevision);
            current = _snapshot;
            if (current.LocalRevision == localRev && current.SharedRevision == sharedRev)
                return current;
            var shared = _sharedOverlays;
            var local = _localOverlays;
            if (shared.IsEmpty && local.IsEmpty)
            {
                var stock = _stockSnapshot.WithRevisions(localRev, sharedRev);
                Volatile.Write(ref _snapshot, stock);
                return stock;
            }
            // Delta overlay snapshot: O(overlays) instead of cloning all 46.5K stock mods and dictionaries.
            int cap = shared.Length + local.Length;
            var deltaByRow = new Dictionary<int, Mod?>(cap * 2);
            var deltaByHash = new Dictionary<ushort, Mod?>(cap * 2);
            var deltaById = new Dictionary<string, Mod?>(cap * 2, StringComparer.OrdinalIgnoreCase);
            HashSet<int>? removedRows = null;
            int nextSyntheticRow = _stockSnapshot.Rows.Count;

            Mod? ResolveRow(int row) => deltaByRow.TryGetValue(row, out var m) ? m : _stockSnapshot.GetRow(row);
            Mod? ResolveHash(ushort hash) => deltaByHash.TryGetValue(hash, out var m) ? m : _stockSnapshot.GetHash(hash);
            Mod? ResolveId(string id) => deltaById.TryGetValue(id, out var m) ? m : _stockSnapshot.GetId(id);

            void Apply(ImmutableArray<RegisteredOverlay> overlays)
            {
                for (int i = 0; i < overlays.Length; i++)
                {
                    var raw = overlays[i].Mod;
                    int assignedRow = raw.Row;
                    if (assignedRow < 0)
                    {
                        if (ResolveId(raw.Id) is { } existing) assignedRow = existing.Row;
                        else
                        {
                            while (ResolveRow(nextSyntheticRow) is not null) nextSyntheticRow++;
                            assignedRow = nextSyntheticRow++;
                        }
                    }
                    var mod = raw with { Row = assignedRow, Ranges = raw.Ranges ?? Ranges };
                    if (ResolveRow(mod.Row) is { } replacedByRow)
                    {
                        if (ReferenceEquals(ResolveHash(replacedByRow.Hash), replacedByRow))
                            deltaByHash[replacedByRow.Hash] = null;
                        if (ReferenceEquals(ResolveId(replacedByRow.Id), replacedByRow))
                            deltaById[replacedByRow.Id] = null;
                    }
                    if (ResolveId(mod.Id) is { } replacedById && replacedById.Row != mod.Row)
                    {
                        if (ReferenceEquals(ResolveHash(replacedById.Hash), replacedById))
                            deltaByHash[replacedById.Hash] = null;
                        deltaByRow[replacedById.Row] = null;
                        (removedRows ??= []).Add(replacedById.Row);
                    }
                    removedRows?.Remove(mod.Row);
                    deltaByRow[mod.Row] = mod;
                    deltaByHash[mod.Hash] = mod;
                    deltaById[mod.Id] = mod;
                }
            }

            Apply(shared);
            Apply(local);
            var built = _stockSnapshot.WithDelta(deltaByRow, deltaByHash, deltaById, removedRows, localRev, sharedRev);
            Volatile.Write(ref _snapshot, built);
            return built;
        }
    }

    public bool Loaded => CurrentSnapshot().HasAny;

    public Mod? Row(int row) => CurrentSnapshot().GetRow(row);

    public Mod? ByHash(ushort hash) => CurrentSnapshot().GetHash(hash);

    public Mod? ById(string id) => CurrentSnapshot().GetId(id);

    public IReadOnlyList<Mod> All => CurrentSnapshot().Rows;

    /// <summary>A mod by row number, exact Id (any case), then the first Id that contains the text.</summary>
    public Mod? Find(string query)
    {
        if (int.TryParse(query, out int row)) return Row(row);
        var snap = CurrentSnapshot();
        return snap.GetId(query)
            ?? snap.Rows.FirstOrDefault(m => m.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"SpellDamageOnWeaponImplicitWand1 implicit: spell_damage_+% 10" for logs and /item_mods.</summary>
    public string Describe(ItemMod m) => ByHash(m.Hash) is { } mod
        ? $"{mod.Id} {m.Section.ToString().ToLowerInvariant()}: " + string.Join(", ", mod.Stats.Select((s, i) => $"{s.Id} {(i < m.Values.Count ? m.Values[i] : 0)}"))
        : $"0x{m.Hash:x4} {m.Section.ToString().ToLowerInvariant()}: {string.Join(", ", m.Values)}";

    private static (List<Mod>, Dictionary<ushort, Mod>, Dictionary<string, Mod>) Load(string folder, bool hardMode,
        ModRangeProvider ranges)
    {
        var rows = new List<Mod>();
        if (!ClientTables.Has("Mods") || !ClientTables.Has("Stats")) return (rows, [], []);
        List<(string Id, bool Local, bool Scalable)> stats;
        var s = ClientTables.Table("Stats");
        stats = [.. s.Select(r => (r.Text("Id") ?? "", r.Bool("IsLocal"), r.BoolOrNull("IsScalable") ?? true))];
        List<string> modTypes = [];
        if (ClientTables.Has("ModType"))
            modTypes = [.. ClientTables.Table("ModType").Select(r => r.Text("Name") ?? "")];
        List<string> tags = [];
        ushort[] tagIds = [];
        if (ClientTables.Has("Tags"))
        {
            var tagTable = ClientTables.Table("Tags");
            tags = new List<string>(tagTable.Count);
            tagIds = new ushort[tagTable.Count];
            for (int ti = 0; ti < tagTable.Count; ti++)
            {
                string tName = tagTable[ti].Text("Id") ?? "";
                tags.Add(tName);
                tagIds[ti] = ModTagRegistry.Id(tName);
            }
        }
        ((string, int)[] Strings, (ushort, int)[] Compiled) Weights(ClientRow r, string keys, string values)
        {
            var ks = r.Ints(keys);
            var vs = r.Ints(values);
            int n = Math.Min(ks.Length, vs.Length);
            if (n == 0) return ([], []);
            var str = new (string, int)[n];
            var cmp = new (ushort, int)[n];
            for (int wi = 0; wi < n; wi++)
            {
                int k = ks[wi];
                int v = vs[wi];
                if ((uint)k < (uint)tags.Count)
                {
                    str[wi] = (tags[k], v);
                    cmp[wi] = (tagIds[k], v);
                }
                else
                {
                    string fallback = $"#{k}";
                    str[wi] = (fallback, v);
                    cmp[wi] = (ModTagRegistry.Id(fallback), v);
                }
            }
            return (str, cmp);
        }
        var modsTable = ClientTables.Table("Mods");
        rows.Capacity = modsTable.Count;
        var addedIdScratch = new ushort[32];
        foreach (var r in modsTable)
        {
            bool alternate = hardMode && r.BoolOrNull("HasHardmodeStatValues") == true;
            string suffix = alternate ? "Hardmode" : "";
            // The client's stat iterator (0x1424371e0) stops at the first empty key, so the count does too.
            ModStat[] modStats;
            int statCount = 0;
            for (int i = 1; i <= 8; i++)
            {
                if (r.IntOrNull($"StatsKey{i}") is null) break;
                statCount++;
            }
            if (statCount == 0) modStats = [];
            else
            {
                modStats = new ModStat[statCount];
                for (int i = 1; i <= statCount; i++)
                {
                    int key = r.IntOrNull($"StatsKey{i}")!.Value;
                    var (_, local, scalable) = key >= 0 && key < stats.Count ? stats[key] : ("", false, true);
                    uint statId = key >= 0 && key < stats.Count ? (uint)key + 1 : Stat.Of($"#{key}");
                    // Explicit zero is meaningful (for example disabled boss rarity bonuses); it must not fall back.
                    modStats[i - 1] = new(statId, r.Int($"Stat{i}Min{suffix}"), r.Int($"Stat{i}Max{suffix}"), local)
                    { Scalable = scalable };
                }
            }
            string modId = r.Text("Id") ?? "";
            bool royale = modId.Contains("Royale", StringComparison.Ordinal);
            var (spawnWeights, compiledSpawn) = royale ? (Array.Empty<(string, int)>(), Array.Empty<(ushort, int)>())
                : Weights(r, "SpawnWeight_TagsKeys", "SpawnWeight_Values");
            var (genWeights, compiledGen) = Weights(r, "GenerationWeight_TagsKeys", "GenerationWeight_Values");

            var addedKeys = r.Ints("TagsKeys");
            var implicitKeys = r.Ints("ImplicitTagsKeys");
            IReadOnlySet<string> addedTagSet = EmptyTags;
            ModTagBits addedBits = ModTagBits.Empty;
            if (addedKeys.Length > 0)
            {
                if (addedKeys.Length > addedIdScratch.Length) addedIdScratch = new ushort[addedKeys.Length];
                HashSet<string>? addedSet = null;
                int idCount = 0;
                ushort maxId = 0;
                for (int k = 0; k < addedKeys.Length; k++)
                {
                    int idx = addedKeys[k];
                    if ((uint)idx >= (uint)tags.Count) continue;
                    (addedSet ??= new HashSet<string>(addedKeys.Length)).Add(tags[idx]);
                    ushort tid = tagIds[idx];
                    addedIdScratch[idCount++] = tid;
                    if (tid > maxId) maxId = tid;
                }
                if (addedSet is not null) addedTagSet = addedSet;
                if (idCount > 0) addedBits = ModTagBits.FromIds(addedIdScratch.AsSpan(0, idCount), maxId);
            }
            IReadOnlySet<string> allTagSet = addedTagSet;
            if (implicitKeys.Length > 0)
            {
                HashSet<string>? combined = null;
                for (int k = 0; k < implicitKeys.Length; k++)
                {
                    int idx = implicitKeys[k];
                    if ((uint)idx >= (uint)tags.Count) continue;
                    if (combined is null)
                    {
                        combined = addedTagSet.Count > 0 ? new HashSet<string>(addedTagSet) : new HashSet<string>(implicitKeys.Length);
                    }
                    combined.Add(tags[idx]);
                }
                if (combined is not null) allTagSet = combined;
            }
            var families = r.Ints("Families");
            var grantedLevels = r.Ints("GrantedEffectsPerLevelKeys");
            var ruthlessLevels = r.Ints("GrantedEffectRuthless");
            var mod = new Mod(rows.Count, modId, (ushort)r.Int("HASH16"),
                r.Text("Name") ?? "", r.Int("Domain"), r.Int("GenerationType"),
                r.Int("Level"), modStats)
            {
                Ranges = ranges,
                MaxLevel = r.IntOrNull("MaxLevel") is int max && max > 0 ? max : 100,
                Families = families.Length == 0 ? [] : families,
                // Royale (battle royale mode) rows never roll, like Royale base types (ItemCatalog). Four of them,
                // MovementVelocity2Royale and three speed suffixes, carry normal item spawn weights but have a lower
                // level and higher maximum rolls than the normal mods (up to 25% movement speed at level 5). They get
                // no spawn weights, so no rolling path picks them; an item that already has one still reads it by hash.
                EssenceOnly = r.Bool("IsEssenceOnlyModifier"),
                Unscalable = r.BoolOrNull("IsUnscalable") == true,
                ModType = r.IntOrNull("ModTypeKey") is int mt && mt >= 0 && mt < modTypes.Count ? modTypes[mt] : "",
                BuffTemplate = r.IntOrNull("BuffTemplate1"),
                MonsterOnDeath = r.TextOrNull("MonsterOnDeath") ?? "",
                GrantedEffects = grantedLevels.Length,
                GrantedEffectLevels = grantedLevels.Length == 0 ? [] : grantedLevels,
                RuthlessGrantedEffectLevels = ruthlessLevels.Length == 0 ? [] : ruthlessLevels,
                Tags = allTagSet,
            };
            mod.InitPrecomputed(spawnWeights, compiledSpawn, genWeights, compiledGen, addedTagSet, addedBits);
            rows.Add(mod);
        }
        var byHash = new Dictionary<ushort, Mod>(rows.Count);
        var byId = new Dictionary<string, Mod>(rows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var m in rows) { byHash.TryAdd(m.Hash, m); byId.TryAdd(m.Id, m); }
        return (rows, byHash, byId);
    }
}
