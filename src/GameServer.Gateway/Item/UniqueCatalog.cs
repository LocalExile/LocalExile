using System.Collections.Immutable;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// Unique items the server can create. The client data has a unique's name (<c>Words</c>) and artwork
/// (<c>ItemVisualIdentity</c>, linked through <c>UniqueStashLayout</c>), but no table that says which Mods rows belong to
/// it, so each definition below lists them from the game's data (poedb: Mageblood, 3.29). The base type's implicits are
/// rolled by <see cref="ItemCatalog.Create"/>; the unique's own mods are explicit and rolled once per item.
/// </summary>
public sealed partial class UniqueCatalog
{
    readonly ItemCatalog items;
    readonly string folder;
    readonly ItemRolls implicitRolls;
    readonly Lock _snapshotLock = new();

    sealed record RegisteredOverlay(long Id, string Owner, Definition Definition, double? DropWeight, double? RuthlessDropWeight);
    sealed record UniqueSnapshot(
        long DataRevision,
        long ItemRevision,
        long LocalRevision,
        long SharedRevision,
        IReadOnlyList<Definition> All,
        Dictionary<string, (double? Normal, double? Ruthless)> OverlayWeights,
        HashSet<string> OverlayNames,
        Dictionary<string, Definition[]> ByNameKey,
        Dictionary<(uint BaseHash, uint WordHash), Definition> ByBaseAndWord,
        Dictionary<uint, Definition[]> ByWordHash);

    sealed record StockNameIndex(long Revision, HashSet<string> Names);

    static readonly Lock _stockNameLock = new();
    static StockNameIndex? _stockNames;

    static ImmutableArray<RegisteredOverlay> _sharedOverlays = [];
    static long _sharedNextId;
    static long _sharedRevision;

    ImmutableArray<RegisteredOverlay> _localOverlays = [];
    long _localNextId;
    long _localRevision;
    UniqueSnapshot? _snapshot;

    public UniqueCatalog(ItemCatalog items, string folder = "data", ItemRolls? implicitRolls = null)
    {
        this.items = items;
        this.folder = folder;
        this.implicitRolls = implicitRolls ?? new ItemRolls(items, folder);
        (_names, _uniqueWords) = LoadNames(folder);
    }

    /// <summary>Advances whenever shared runtime unique overlays change.</summary>
    public static long OverlayRevision => Volatile.Read(ref _sharedRevision);

    /// <summary>Advances whenever <see cref="GameDataCatalog"/> reloads or runtime unique overlays change.</summary>
    public long Revision => GameDataCatalog.Revision + Volatile.Read(ref _localRevision) + Volatile.Read(ref _sharedRevision);

    /// <summary>Registers a runtime unique definition visible to every <see cref="UniqueCatalog"/> instance, preserved
    /// across <c>/reload</c> and automatically removed when <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable RegisterOverlay(string owner, Definition definition, double? dropWeight = null, double? ruthlessDropWeight = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        definition = ValidateOverlay(definition);
        long id = Interlocked.Increment(ref _sharedNextId);
        double? normalWeight = dropWeight ?? definition.DropWeight;
        double? hardWeight = ruthlessDropWeight ?? definition.RuthlessDropWeight ?? normalWeight;
        ImmutableInterlocked.Update(ref _sharedOverlays, list => list.Add(new(id, owner, definition, normalWeight, hardWeight)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }

    /// <summary>Registers a runtime unique definition on this <see cref="UniqueCatalog"/> instance, preserved across
    /// <c>/reload</c> and automatically removed when <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public IDisposable Register(string owner, Definition definition, double? dropWeight = null, double? ruthlessDropWeight = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        definition = ValidateOverlay(definition);
        long id = Interlocked.Increment(ref _localNextId);
        double? normalWeight = dropWeight ?? definition.DropWeight;
        double? hardWeight = ruthlessDropWeight ?? definition.RuthlessDropWeight ?? normalWeight;
        ImmutableInterlocked.Update(ref _localOverlays, list => list.Add(new(id, owner, definition, normalWeight, hardWeight)));
        Interlocked.Increment(ref _localRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _localOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _localRevision);
        }));
    }

    /// <summary>Checks a runtime definition and returns the copy to store: its mods and roll groups are snapshotted first, so
    /// the caller changing its arrays afterwards cannot bypass what was checked. An option's modifier may be registered after
    /// the unique, so only a weight of 0 or less (never drawn) takes an option out of a group's capacity.</summary>
    static Definition ValidateOverlay(Definition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.Name))
            throw new ArgumentException("Unique definition Name must be non-empty.", nameof(definition));
        if (string.IsNullOrWhiteSpace(definition.BaseTypeId))
            throw new ArgumentException("Unique definition BaseTypeId must be non-empty.", nameof(definition));
        ArgumentNullException.ThrowIfNull(definition.Mods);
        var groups = new RollGroup[definition.RollGroups?.Length ?? 0];
        for (int i = 0; i < groups.Length; i++)
        {
            var group = definition.RollGroups![i];
            if (group is null || group.Options is null)
                throw new ArgumentException("Unique definition RollGroups must not hold a null group or Options.", nameof(definition));
            if (group.Options.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Unique definition roll group Options must not hold a null or blank modifier id.", nameof(definition));
            groups[i] = group with { Options = [.. group.Options], Weights = group.Weights is null ? null : [.. group.Weights] };
        }
        definition = definition with { Mods = [.. definition.Mods], RollGroups = definition.RollGroups is null ? null : groups };
        bool repeats = definition.Name == "Precursor's Emblem";
        foreach (var group in groups)
        {
            if (!ValidCount(group.Count) || group.HighLevelCount is int more && !ValidCount(more))
                throw new ArgumentException($"Unique definition roll group counts must be 0 to {MaxRollCount}.", nameof(definition));
            if (group.HighLevel is < 1 or > 100)
                throw new ArgumentException("Unique definition roll group HighLevel must be an item level from 1 to 100.", nameof(definition));
            // A group draws without replacement (Precursor's Emblem's repeats), so it needs that many options to draw from:
            // the options that can be drawn (a weight above 0), at the most it draws at a reachable level.
            if (!repeats && ReachableMax(group) > Eligible(group))
                throw new ArgumentException("Unique definition roll group counts must not exceed its number of Options.", nameof(definition));
        }
        // One item draws from the groups of no variant and of its own variant: the total at every level stays bounded. The
        // total only changes at a group's HighLevel, so level 1 and each HighLevel are all there is to check.
        var shared = groups.Where(g => g.Variant is null).ToArray();
        var sharedLevels = Levels(shared);
        var sharedAt = sharedLevels.ToDictionary(level => level, level => DrawsAt(shared, level));
        long SharedAt(int level) => sharedAt[sharedLevels.Last(l => l <= level)];
        foreach (var variant in groups.Where(g => g.Variant is not null).GroupBy(g => g.Variant).Select(g => g.ToArray()).DefaultIfEmpty([]))
            foreach (int level in sharedLevels.Concat(Levels(variant)).Distinct())
                if (SharedAt(level) + DrawsAt(variant, level) > MaxRollCount)
                    throw new ArgumentException($"Unique definition roll groups must draw at most {MaxRollCount} rows in total.", nameof(definition));
        return definition;
    }

    /// <summary>The item levels at which these groups' total can change: 1 and each group's HighLevel, in order.</summary>
    static int[] Levels(IEnumerable<RollGroup> groups) => [.. groups.Select(g => g.HighLevel ?? 1).Append(1).Distinct().Order()];

    /// <summary>The most a group draws at a level an item can have (1 to 100): a rise at level 1 leaves its base count unreachable.</summary>
    static int ReachableMax(RollGroup group)
    {
        int high = group.HighLevelCount ?? group.Count;
        return group.HighLevel is int from ? (from <= 1 ? high : Math.Max(group.Count, high)) : group.Count;
    }

    static int Eligible(RollGroup group)
    {
        int eligible = 0;
        for (int i = 0; i < group.Options.Length; i++)
        {
            int weight = group.Weights is { } weights && i < weights.Length ? weights[i] : 1;
            if (weight > 0) eligible++;
        }
        return eligible;
    }

    /// <summary>The most random rows one roll group can draw, and one item in total: a custom definition above either
    /// is rejected at registration rather than summed.</summary>
    internal const int MaxRollCount = 1000;

    static bool ValidCount(int count) => count is >= 0 and <= MaxRollCount;

    /// <summary>The rows <paramref name="groups"/> draw at item level <paramref name="level"/>.</summary>
    static long DrawsAt(IEnumerable<RollGroup> groups, int level) =>
        groups.Sum(g => (long)(g.HighLevel is int from && level >= from ? g.HighLevelCount ?? g.Count : g.Count));

    sealed class Undo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }

    // Several native names use a typographic apostrophe while the definition export uses ASCII; one ends in a space
    // ("Demigod's Immortality ").
    public static string NameKey(string name) => name.Trim().Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u02bc', '\'') switch
    {
        "Maelstrom of Chaos" => "Maelström of Chaos",
        "Rigwald's Charge" => "Rigvald's Charge",
        "The Broken Elegy" => "Broken Elegy",
        "The Goddess Unleashed" => "The GoddessUnleashed",
        "Utula's Hunger" => "Kitava's Hunger",
        "Victario's Flight" => "Ondar's Flight",
        var key => key,
    };

    /// <summary>A unique's roll of one stat where it differs from the Mods.dat row: PoB can tie a line to another row with
    /// the same stats. <paramref name="Implicit"/> tells apart a mod in both of the unique's lists.</summary>
    public sealed record RollRange(string Mod, int Stat, int Min, int Max, bool Implicit = false);

    /// <summary>How a stat of a mod rolls on one unique, or null for the mod's own range.</summary>
    public delegate (int Min, int Max)? StatRoll(ModCatalog.Mod mod, ModSection section, int stat);

    /// <summary>One unique. <paramref name="Implicits"/> replaces the base type's own when the unique differs from it
    /// (null keeps the base's). The first <paramref name="Fractured"/> of <paramref name="Mods"/> are fractured.</summary>
    public sealed partial record Definition(string Name, string BaseTypeId, string[] Mods, byte ItemLevel = 86,
        bool Corrupted = false, string[]? Implicits = null, RollRange[]? Ranges = null, bool Mirrored = false,
        ItemInfluence Influences = ItemInfluence.None, byte Fractured = 0, bool EncounterOnly = false,
        RollGroup[]? RollGroups = null, int JewelLimit = 0)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string? CreationVariant { get; init; }
        public Variant[]? Variants { get; init; }
        /// <summary>New copies roll a legal corruption implicit at their own item level.</summary>
        public bool RollCorruptedImplicit { get; init; }
        /// <summary>Optional flavour text metadata for runtime overlay uniques.</summary>
        public string? FlavourText { get; init; }
        /// <summary>Optional custom wire name (<see cref="Item.CustomName"/>) applied when creating this unique.</summary>
        public string? CustomName { get; init; }
        /// <summary>Optional explicit <c>Words.HASH32</c> for runtime overlay uniques not present in stock <c>Words</c>.</summary>
        public uint? NameWordHash { get; init; }
        /// <summary>Optional explicit <c>ItemVisualIdentity.HASH16</c> for runtime overlay uniques.</summary>
        public ushort? VisualIdentityHash { get; init; }
        /// <summary>Optional drop weight metadata for Standard mode (used by <see cref="ItemDrops.UniqueWeight"/>).</summary>
        public double? DropWeight { get; init; }
        /// <summary>Optional drop weight metadata for HardMode (falls back to <see cref="DropWeight"/>).</summary>
        public double? RuthlessDropWeight { get; init; }
        /// <summary>Optional explicit minimum drop level floor for runtime overlay uniques.</summary>
        public int? MinDropLevel { get; init; }
    }

    public sealed record Variant(string Name, string? BaseTypeId, string[] Mods, int Weight = 0)
    {
        /// <summary>The variant's own art (an ItemVisualIdentity Id), or null for the unique's.</summary>
        public string? VisualIdentityId { get; init; }

        /// <summary>The variant's own influences, or null for the unique's.</summary>
        public ItemInfluence? Influences { get; init; }
    }

    static readonly Dictionary<string, string[]> HiddenMods = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Araku Tiki|Metadata/Items/Amulets/Amulet2"] = ["LevelRequirementOverrideUnique__1"],
        ["Blackheart|Metadata/Items/Rings/Ring1"] = ["LevelRequirementOverrideUnique__1"],
        ["Cragfall|Metadata/Items/Quivers/Quiver6"] = ["LevelRequirementOverrideUnique__4"],
        ["Craghead|Metadata/Items/Quivers/Quiver6"] = ["LevelRequirementOverrideUnique__4"],
        // 3.29.0: these three uniques have a hidden property forbidding white sockets (PoEDB version history).
        // Existing items keep their sockets; only newly generated ones are affected.
        ["Dialla's Malefaction|Metadata/Items/Armours/BodyArmours/BodyInt8"] = ["LocalNoWhiteSocketsUnique__1"],
        ["Skin of the Loyal|Metadata/Items/Armours/BodyArmours/BodyInt1"] = ["LocalNoWhiteSocketsUnique__1"],
        ["Skin of the Lords|Metadata/Items/Armours/BodyArmours/BodyInt1"] = ["LocalNoWhiteSocketsUnique__1"],
        ["Doedre's Damning|Metadata/Items/Rings/Ring3"] = ["LevelRequirementOverrideUnique__1"],
        ["Innsbury Edge|Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword13"] = ["DamnedWeaponEffectsUnique__1"],
        ["Kalandra's Touch|Metadata/Items/Rings/MirrorRing"] = ["LevelRequirementOverrideUnique__1"],
        ["Kaom's Sign|Metadata/Items/Rings/Ring2"] = ["LevelRequirementOverrideUnique__1"],
        ["Karui Ward|Metadata/Items/Amulets/Amulet4"] = ["LevelRequirementOverrideUnique__5"],
        ["Malachai's Artifice|Metadata/Items/Rings/Ring15"] = ["LevelRequirementOverrideUnique__5"],
        ["Perandus Signet|Metadata/Items/Rings/Ring3"] = ["LevelRequirementOverrideUnique__1"],
        ["Replica Doedre's Damning|Metadata/Items/Rings/Ring3"] = ["LevelRequirementOverrideUnique__1"],
        ["Replica Innsbury Edge|Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword13"] = ["DamnedWeaponEffectsUnique__1"],
        ["Replica Karui Ward|Metadata/Items/Amulets/Amulet4"] = ["LevelRequirementOverrideUnique__5"],
        ["Replica Malachai's Artifice|Metadata/Items/Rings/Ring15"] = ["LevelRequirementOverrideUnique__5"],
        ["Seven-League Step|Metadata/Items/Armours/Boots/BootsDex1"] = ["LevelRequirementOverrideUnique__1"],
        ["Sidhebreath|Metadata/Items/Amulets/Amulet1"] = ["LevelRequirementOverrideUnique__1"],
        ["Stone of Lazhwar|Metadata/Items/Amulets/Amulet5"] = ["LevelRequirementOverrideUnique__5"],
        ["Sudden Dawn|Metadata/Items/Armours/Helmets/HelmetInt7"] = ["LevelRequirementOverrideUnique__3"],
        ["Tabula Rasa|Metadata/Items/Armours/BodyArmours/BodyInt1"] = ["RemoveStatsFromTabulaRasa", "LevelRequirementOverrideUnique__1"],
        ["Tear of Purity|Metadata/Items/Amulets/Amulet5"] = ["LevelRequirementOverrideUnique__5"],
    };

    readonly Dictionary<string, UniqueName> _names;
    readonly Dictionary<string, uint> _uniqueWords;

    UniqueSnapshot CurrentSnapshot()
    {
        long dataRev = GameDataCatalog.Revision;
        long itemRev = items.Revision;
        long localRev = Volatile.Read(ref _localRevision);
        long sharedRev = Volatile.Read(ref _sharedRevision);
        var current = Volatile.Read(ref _snapshot);
        if (current is not null
            && current.DataRevision == dataRev
            && current.ItemRevision == itemRev
            && current.LocalRevision == localRev
            && current.SharedRevision == sharedRev)
            return current;
        lock (_snapshotLock)
        {
            dataRev = GameDataCatalog.Revision;
            itemRev = items.Revision;
            localRev = Volatile.Read(ref _localRevision);
            sharedRev = Volatile.Read(ref _sharedRevision);
            current = _snapshot;
            if (current is not null
                && current.DataRevision == dataRev
                && current.ItemRevision == itemRev
                && current.LocalRevision == localRev
                && current.SharedRevision == sharedRev)
                return current;

            var stock = GameDataCatalog.Uniques;
            var shared = _sharedOverlays;
            var local = _localOverlays;
            IReadOnlyList<Definition> allList;
            Dictionary<string, (double? Normal, double? Ruthless)> weights;
            HashSet<string> overlayNames;
            if (shared.IsEmpty && local.IsEmpty)
            {
                allList = stock;
                weights = new Dictionary<string, (double?, double?)>(StringComparer.OrdinalIgnoreCase);
                overlayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var merged = new List<Definition>(stock.Length + shared.Length + local.Length);
                merged.AddRange(stock);
                var indexByKey = new Dictionary<(string Name, string Base), int>(merged.Count);
                for (int i = 0; i < merged.Count; i++)
                    indexByKey[(NameKey(merged[i].Name).ToUpperInvariant(), merged[i].BaseTypeId.ToUpperInvariant())] = i;
                weights = new Dictionary<string, (double? Normal, double? Ruthless)>(StringComparer.OrdinalIgnoreCase);
                overlayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void Apply(ImmutableArray<RegisteredOverlay> entries)
                {
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var e = entries[i];
                        string nameKey = NameKey(e.Definition.Name);
                        overlayNames.Add(nameKey);
                        var key = (nameKey.ToUpperInvariant(), e.Definition.BaseTypeId.ToUpperInvariant());
                        if (indexByKey.TryGetValue(key, out int idx))
                            merged[idx] = e.Definition;
                        else
                        {
                            indexByKey[key] = merged.Count;
                            merged.Add(e.Definition);
                        }
                        if (e.DropWeight is not null || e.RuthlessDropWeight is not null)
                            weights[nameKey] = (e.DropWeight, e.RuthlessDropWeight);
                    }
                }

                Apply(shared);
                Apply(local);
                allList = merged;
            }

            var byNameLists = new Dictionary<string, List<Definition>>(allList.Count, StringComparer.OrdinalIgnoreCase);
            var byBaseAndWord = new Dictionary<(uint BaseHash, uint WordHash), Definition>(allList.Count);
            var byWordLists = new Dictionary<uint, List<Definition>>(allList.Count);
            for (int i = 0; i < allList.Count; i++)
            {
                var d = allList[i];
                string nk = NameKey(d.Name);
                if (!byNameLists.TryGetValue(nk, out var nList)) byNameLists[nk] = nList = new List<Definition>(1);
                nList.Add(d);

                if (items.Find(d.BaseTypeId) is { } baseType
                    && IdentityWithOverlays(d, baseType, overlayNames) is { } id)
                {
                    byBaseAndWord.TryAdd((baseType.Hash, id.Word), d);
                    if (!byWordLists.TryGetValue(id.Word, out var wList)) byWordLists[id.Word] = wList = new List<Definition>(1);
                    wList.Add(d);
                }
            }
            var byNameKey = new Dictionary<string, Definition[]>(byNameLists.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in byNameLists) byNameKey[k] = [.. v];
            var byWordHash = new Dictionary<uint, Definition[]>(byWordLists.Count);
            foreach (var (k, v) in byWordLists) byWordHash[k] = [.. v];

            var built = new UniqueSnapshot(dataRev, itemRev, localRev, sharedRev, allList, weights, overlayNames,
                byNameKey, byBaseAndWord, byWordHash);
            Volatile.Write(ref _snapshot, built);
            return built;
        }
    }

    UniqueName? IdentityWithOverlays(Definition definition, ItemCatalog.BaseType? baseType, HashSet<string> overlayNames)
    {
        bool overlay = overlayNames.Contains(NameKey(definition.Name))
            || definition.NameWordHash is not null
            || definition.VisualIdentityHash is not null
            || definition.CustomName is { Length: > 0 };

        string key = NameKey(definition.Name);
        if (!overlay && definition.VisualIdentityId is not { Length: > 0 })
            return _names.GetValueOrDefault(key);

        UniqueName? stock = _names.GetValueOrDefault(key);
        ushort? visual = definition.VisualIdentityHash is > 0 ? definition.VisualIdentityHash : null;
        if (visual is null && definition.VisualIdentityId is { Length: > 0 } visualId)
            visual = items.Visual(visualId) is > 0 and var v ? v : null;
        if (visual is null && stock is { VisualIdentity: > 0 })
            visual = stock.VisualIdentity;
        if (visual is null && overlay && (baseType ?? items.Find(definition.BaseTypeId)) is { VisualIdentity: > 0 } resolvedBase)
            visual = resolvedBase.VisualIdentity;
        if (visual is null or 0)
            return null;

        uint? word = definition.NameWordHash ?? stock?.Word;
        if (word is null && _uniqueWords.TryGetValue(key, out uint foundWord))
            word = foundWord;
        bool syntheticWord = false;
        if (word is null && overlay)
        {
            word = ItemCatalog.ComputeHash32(definition.Name);
            syntheticWord = true;
        }
        return word is null ? null : new(word.Value, visual.Value, syntheticWord);
    }

    public IReadOnlyList<Definition> All => CurrentSnapshot().All;

    /// <summary>The names a tool can pass to <see cref="Find"/> for this unique — its own name, each named variant of a
    /// unique with several bases, and each class/Uber variant of a Forbidden jewel — each resolved to the definition it
    /// creates: the definition itself for its own name, and it with the matching variant or Forbidden class/Uber variant
    /// selected.</summary>
    public IEnumerable<(string Name, Definition Definition)> Selectable(Definition definition)
    {
        yield return (definition.Name, definition);
        if (definition.Variants is { Length: > 0 } variants)
            foreach (var variant in variants)
                yield return ($"{definition.Name} ({variant.Name})", definition with { CreationVariant = variant.Name });
        if (ForbiddenJewels.Is(definition.Name))
            foreach (var variant in ForbiddenJewels.VariantNames())
                yield return ($"{definition.Name} ({variant})", definition with { CreationVariant = variant });
    }

    /// <summary>The drop weight registered on a runtime overlay unique, or null when none was specified.</summary>
    public double? OverlayWeight(string name, bool hardMode) =>
        CurrentSnapshot().OverlayWeights.TryGetValue(NameKey(name), out var weight)
            ? (hardMode ? weight.Ruthless ?? weight.Normal : weight.Normal)
            : null;

    internal bool HasStockDefinition(string name)
    {
        long rev = GameDataCatalog.Revision;
        var current = Volatile.Read(ref _stockNames);
        if (current is null || current.Revision != rev)
        {
            lock (_stockNameLock)
            {
                rev = GameDataCatalog.Revision;
                current = _stockNames;
                if (current is null || current.Revision != rev)
                {
                    var stock = GameDataCatalog.Uniques;
                    var set = new HashSet<string>(stock.Length, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < stock.Length; i++) set.Add(NameKey(stock[i].Name));
                    current = new StockNameIndex(rev, set);
                    Volatile.Write(ref _stockNames, current);
                }
            }
        }
        return current.Names.Contains(NameKey(name));
    }

    internal Definition? FindExactByNameKey(string nameKey) =>
        CurrentSnapshot().ByNameKey.TryGetValue(nameKey, out var defs) && defs.Length > 0 ? defs[0] : null;

    /// <summary>Creatable collection entries include the named-map catalogue as well as equipment and jewels.</summary>
    public IReadOnlyList<(string Name, Item? Item)> CollectionItems(Random random)
    {
        var result = All.Select(d => (d.Name, Item: Create(d, random))).ToList();
        var listed = All.Select(d => NameKey(d.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.AddRange(items.MapStock.Where(m => m.Item.Rarity == ItemRarity.Unique && !listed.Contains(NameKey(m.Name)))
            .Select(m => (m.Name, (Item?)m.Item)));
        return result;
    }

    /// <summary>The definition a name matches, or null: the exact name, then the name followed by a base type's name for
    /// a unique with several bases ("Grand Spectrum Cobalt Jewel"), then the first containing it.</summary>
    /// <summary>A legendary map (UniqueMaps) by name: the named-map catalogue builds it on 3.29's tier-1 map base. Null
    /// when no unique map has that name. Its visual identity keys its map tab page (#477).</summary>
    public Item? NamedMap(string name) => NamedMap(name, Random.Shared);

    /// <summary><see cref="NamedMap(string)"/> with its mods rolled by <paramref name="random"/>.</summary>
    public Item? NamedMap(string name, Random? random)
    {
        // The catalogue's unique map (world.db unique_items) carries its fixed explicit mods; the named-map stock is the
        // bare identity, for a map the catalogue does not list.
        string key = NameKey(name);
        if (CurrentSnapshot().ByNameKey.TryGetValue(key, out var defs))
        {
            for (int i = 0; i < defs.Length; i++)
            {
                var d = defs[i];
                if (d.BaseTypeId.StartsWith("Metadata/Items/Maps/", StringComparison.Ordinal)
                    && Create(d, random ?? Random.Shared) is { } created)
                    return created with { Identified = true };
            }
        }
        return items.MapStock.FirstOrDefault(e => e.Item.Rarity == ItemRarity.Unique
            && NameKey(e.Name).Equals(key, StringComparison.OrdinalIgnoreCase)) is { } entry ? entry.Item : null;
    }

    public Definition? Find(string name)
    {
        var snap = CurrentSnapshot();
        int variantStart = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (variantStart > 0 && name.EndsWith(')'))
        {
            string parent = NameKey(name[..variantStart]), wanted = name[(variantStart + 2)..^1];
            // The bases of one unique can have different variants (Grand Spectrum).
            if (snap.ByNameKey.TryGetValue(parent, out var named))
            {
                bool anyVariants = false;
                for (int i = 0; i < named.Length; i++)
                {
                    var definition = named[i];
                    if (definition.Variants is null) continue;
                    anyVariants = true;
                    for (int v = 0; v < definition.Variants.Length; v++)
                        if (definition.Variants[v].Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                            return definition with { CreationVariant = definition.Variants[v].Name };
                }
                if (anyVariants) return null;
                // "Forbidden Flame (Witch)" / "Forbidden Flame (Uber)" / "Forbidden Flame (Uber Shadow)": the class or
                // Uber Eldritch pool whose ascendancy notable the jewel rolls.
                if (ForbiddenJewels.Is(parent) && (ForbiddenJewels.IsClass(wanted) || ForbiddenJewels.IsUberVariant(wanted, out _)))
                {
                    for (int i = 0; i < named.Length; i++)
                        if (named[i].Name == parent) return named[i] with { CreationVariant = wanted };
                }
            }
        }
        if (snap.ByNameKey.TryGetValue(NameKey(name), out var exact) && exact.Length > 0) return exact[0];
        var all = snap.All;
        for (int i = 0; i < all.Count; i++)
        {
            var d = all[i];
            if (name.StartsWith(d.Name + " ", StringComparison.OrdinalIgnoreCase)
                && items.Find(d.BaseTypeId)?.Name.Equals(name[(d.Name.Length + 1)..], StringComparison.OrdinalIgnoreCase) == true)
                return d;
        }
        for (int i = 0; i < all.Count; i++)
            if (all[i].Name.Contains(name, StringComparison.OrdinalIgnoreCase)) return all[i];
        return null;
    }

    /// <summary><see cref="Find(string)"/> restricted to the definition whose base type Id or name is
    /// <paramref name="baseType"/>: variants and Forbidden class/Uber names resolve on that base. Null when the base is
    /// unknown, or the base name matches several base rows (pass the BaseItemTypes Id) or no definition of the name has it.</summary>
    public Definition? Find(string name, string baseType)
    {
        var wanted = BaseCandidates(baseType);
        if (wanted.Count == 0) return null;
        bool MatchesBase(Definition d, string? variantBase)
        {
            string target = variantBase ?? d.BaseTypeId;
            for (int i = 0; i < wanted.Count; i++)
                if (wanted[i].Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        var snap = CurrentSnapshot();
        int variantStart = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (variantStart > 0 && name.EndsWith(')'))
        {
            string parent = NameKey(name[..variantStart]), wantedVariant = name[(variantStart + 2)..^1];
            if (!snap.ByNameKey.TryGetValue(parent, out var named)) return null;
            Definition? found = null;
            for (int i = 0; i < named.Length; i++)
            {
                var definition = named[i];
                if (definition.Variants is { Length: > 0 } variants
                    && variants.FirstOrDefault(v => v.Name.Equals(wantedVariant, StringComparison.OrdinalIgnoreCase)) is { } selected
                    && MatchesBase(definition, selected.BaseTypeId))
                {
                    if (found is not null) return null;
                    found = definition with { CreationVariant = selected.Name };
                }
                // "Forbidden Flame (Witch)" / "Forbidden Flame (Uber)" / "Forbidden Flame (Uber Shadow)": the class or
                // Uber Eldritch pool whose ascendancy notable the jewel rolls.
                else if (ForbiddenJewels.Is(parent) && (ForbiddenJewels.IsClass(wantedVariant) || ForbiddenJewels.IsUberVariant(wantedVariant, out _))
                    && MatchesBase(definition, null))
                {
                    if (found is not null) return null;
                    found = definition with { CreationVariant = wantedVariant };
                }
            }
            return found;
        }
        if (snap.ByNameKey.TryGetValue(NameKey(name), out var exactDefs))
        {
            Definition? single = null;
            int count = 0;
            for (int i = 0; i < exactDefs.Length; i++)
                if (MatchesBase(exactDefs[i], null)) { single = exactDefs[i]; count++; }
            if (count > 0) return count == 1 ? single : null;
        }
        Definition? prefixed = null;
        int prefixedCount = 0;
        var all = snap.All;
        for (int i = 0; i < all.Count; i++)
        {
            var d = all[i];
            if (name.StartsWith(d.Name + " ", StringComparison.OrdinalIgnoreCase)
                && MatchesBase(d, null)
                && items.Find(d.BaseTypeId)?.Name.Equals(name[(d.Name.Length + 1)..], StringComparison.OrdinalIgnoreCase) == true)
            {
                prefixed = d;
                prefixedCount++;
            }
        }
        return prefixedCount == 1 ? prefixed : null;
    }

    IReadOnlyList<string> BaseCandidates(string query)
    {
        if ((items.ById(query) ?? (int.TryParse(query, out int row) ? items.Row(row) : null)) is { } exact)
            return [exact.Id];
        Func<ItemCatalog.BaseType, bool>[] matches =
        [
            t => t.Id.Equals(query, StringComparison.OrdinalIgnoreCase),
            t => t.Id.EndsWith("/" + query, StringComparison.OrdinalIgnoreCase),
            t => t.Name.Equals(query, StringComparison.OrdinalIgnoreCase),
            t => t.Name.EndsWith("(" + query + ")", StringComparison.OrdinalIgnoreCase),
            t => t.Id.Contains(query, StringComparison.OrdinalIgnoreCase),
        ];
        foreach (var match in matches)
        {
            var hits = items.All.Where(match).Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (hits.Length > 0) return hits;
        }
        return [];
    }

    /// <summary>The word-list word a unique's name resolves to, or null when the client data has no such name. The
    /// survivors pool uses it to skip a unique the character already wears without rolling a whole item.</summary>
    public uint? NameWord(Definition definition) =>
        Identity(definition)?.Word;

    /// <summary>The unique item for a name, or null when the name is not one or its base type is not writable. When
    /// an exact unique name has several catalogued bases (Combat Focus, Grand Spectrum, Precursor's Emblem and
    /// other multi-base uniques), a random one is chosen so callers by name reach the whole base pool.</summary>
    public Item? Create(string name, Random random)
    {
        if (Find(name) is not { } definition) return null;
        string key = NameKey(name);
        if (CurrentSnapshot().ByNameKey.TryGetValue(key, out var exact) && exact.Length > 1)
            definition = exact[random.Next(exact.Length)];
        return Create(definition, random);
    }

    /// <summary>The item of one definition, which tells apart the bases of a unique with several.</summary>
    public Item? Create(Definition definition, Random random) => Create(definition, random, 0);

    /// <summary>The item of one definition with an initial quality (rolled socket colours use it, as /item_give does).</summary>
    public Item? Create(Definition definition, Random random, byte quality)
    {
        definition = ResolveVariant(definition, random);
        // A quest contract base is complete once its fixed contract is written (the unique Heist contracts).
        if (items.Find(definition.BaseTypeId) is not { } type || !type.Supported && type.QuestContract is null) return null;
        if (Identity(definition, type) is not { } unique) return null;
        var item = ItemCatalog.CreateWithoutContract(type) with
        {
            ItemLevel = definition.ItemLevel, Quality = (byte)Math.Clamp((int)quality, 0, 100),
            Rarity = ItemRarity.Unique, Identified = true,
            Corrupted = definition.Corrupted, Mirrored = definition.Mirrored, Influences = definition.Influences,
            FracturedCount = definition.Fractured,
            NameWords = [unique.Word], VisualIdentity = unique.VisualIdentity,
            CustomName = !string.IsNullOrEmpty(definition.CustomName) ? definition.CustomName
                : unique.SyntheticWord ? definition.Name : null,
        };
        item = ItemCatalog.WithContract(item, type, random);
        if (definition.Name == "Impossible Escape")
        {
            if (ImpossibleEscapeCatalogue.All is not { Count: > 0 } keystones) return null;
            var mod = ImpossibleEscapeCatalogue.KeystoneMod(items, keystones[random.Next(keystones.Count)]);
            return mod is null ? null : item with { Mods = [mod] };
        }
        if (definition.BaseTypeId == TimelessJewelCatalog.BaseId)
        {
            var legion = TimelessJewelCatalog.All.FirstOrDefault(entry => entry.Name == definition.Name);
            if (legion is null || legion.Conquerors.Length == 0) return null;
            var conqueror = legion.Conquerors[random.Next(legion.Conquerors.Length)];
            var seeded = TimelessJewelCatalog.Create(items, legion.Name, conquerorIndex: conqueror.Index,
                folder: folder, random: random);
            return seeded is null ? null : item with { Mods = seeded.Mods };
        }
        var mods = item.Mods.ToList();
        // Unique cluster jewels supply their own theme and count. Fixed talisman base enchantments carry over.
        if (type.Cluster is not null || definition.RollGroups?.Any(group => group.Section == ModSection.Enchant) == true)
            mods.RemoveAll(m => m.Section == ModSection.Enchant);
        if (definition.Name.Equals("That Which Was Taken", StringComparison.Ordinal))
        {
            // Four random charm modifiers, ignoring attribute alignment (poewiki, "That Which Was Taken"). Charm mods
            // are Mods.dat Domain 35; one modifier per family, as on a charm. The item stays modifiable/divinable.
            var candidates = ThatWhichWasTakenPool(definition).ToList();
            var families = new HashSet<int>();
            for (int i = 0; i < 4 && candidates.Count > 0; i++)
            {
                int pick = random.Next(candidates.Count);
                var mod = candidates[pick];
                candidates.RemoveAt(pick);
                int family = mod.Families.Count > 0 ? mod.Families[0] : mod.Row;
                if (!families.Add(family)) { i--; continue; }
                if (Volatile.Read(ref _valueRollHook) is not null)
                    mods.Add(RollOwn(mod, ModSection.Explicit, random, null));
                else
                {
                    var values = mod.Stats.Select((_, stat) =>
                    {
                        var (min, max) = mod.RangeAt(stat);
                        return min == max ? min : random.Next(min, max + 1);
                    }).ToArray();
                    mods.Add(new ItemMod(ModSection.Explicit, mod.Hash, values));
                }
            }
            return item with { Mods = mods };
        }
        if (definition.Implicits is { } implicits)
        {
            mods.RemoveAll(m => m.Section == ModSection.Implicit);
            mods.AddRange(Rolled(definition, implicits, ModSection.Implicit, random));
        }
        if (definition.RollCorruptedImplicit)
        {
            if (implicitRolls.RollCorruptedImplicit(type, item.ItemLevel, random) is not { } corruption) return null;
            mods.RemoveAll(mod => mod.Section == ModSection.Implicit);
            mods.Add(corruption);
            item = item with { Corrupted = true };
        }
        string[] explicitMods = definition.Mods;
        mods.AddRange(Rolled(definition, explicitMods, ModSection.Explicit, random));
        if (HiddenMods.TryGetValue($"{NameKey(definition.Name)}|{definition.BaseTypeId}", out var hidden))
            mods.AddRange(Rolled(definition, hidden, ModSection.Hidden, random));
        if (!RollEncounterModifiers(definition, random, mods)) return null;
        if (ForbiddenJewels.Is(definition.Name)) ForbiddenJewels.Apply(mods, items.Mods, definition.CreationVariant, random);
        if (definition.Name is "Rational Doctrine" or "Nebulis")
        {
            var pool = SynthesisImplicitsFor(items.Mods, type.Class, definition.ItemLevel).ToList();
            mods.RemoveAll(m => m.Section == ModSection.Implicit);
            for (int i = 0; i < 3; i++)
            {
                if (pool.Count == 0) return null;
                var chosen = pool[random.Next(pool.Count)];
                mods.Add(RollOwn(chosen, ModSection.Implicit, random, null));
                pool.RemoveAll(m => m.Stats.Any(s => chosen.Stats.Any(value => value.Id == s.Id)));
            }
            item = item with { Synthesised = true };
        }
        // A radius jewel's tree circle and Radius line are client-drawn from local_jewel_effect_base_radius, which some
        // conversion jewels (The Perandus Pact, The Red/Blue/Green Nightmare) omit from their
        // unique_item_mods rows. Gate on an active conversion effect and an exact fixed mod range so retired threshold
        // jewels receive no spurious circle and Divine Orbs cannot drift the radius.
        if (type.Class == "Jewel")
        {
            var candidate = item with { Mods = mods };
            if (RadiusJewelCatalogue.EntryOf(candidate, items.Mods) is { Radius: > 0 } radiusEntry
                && items.Mods.ById("JewelEffectBaseRadiusUnique__1") is { Stats.Count: > 0 } radiusRow
                && mods.All(m => items.Mods.ByHash(m.Hash)?.Stats.Any(stat =>
                    stat.Id is Stat.LocalJewelEffectBaseRadius or Stat.LocalJewelVariableRingRadiusValue) != true)
                && radiusRow.Stats.ToList().FindIndex(stat => stat.Id == Stat.LocalJewelEffectBaseRadius) is int radiusAt and >= 0
                && radiusRow.Stats[radiusAt].Min == radiusEntry.Radius
                && radiusRow.Stats[radiusAt].Max == radiusEntry.Radius
                && RadiusJewelCatalogue.ReadConversion(candidate, items.Mods) is not null)
            {
                var rolled = radiusRow.Roll(ModSection.Explicit, random);
                var values = rolled.Values.ToArray();
                if (radiusAt < values.Length) values[radiusAt] = radiusEntry.Radius;
                mods.Add(rolled with { Values = values });
            }
        }
        item = item with { Mods = mods };
        return WithUniqueSockets(item, type, items, random);
    }

    /// <summary>Applies the selected named variant of a unique with several bases: an explicit
    /// <see cref="Definition.CreationVariant"/> when present, otherwise a weighted random pick when <paramref name="random"/>
    /// is given. The returned definition carries the chosen variant, so creating it again rolls no second time.</summary>
    public Definition ResolveVariant(Definition definition, Random? random = null) => ResolveVariantCore(definition, random);

    static Definition ResolveVariantCore(Definition definition, Random? random)
    {
        if (definition.Variants is not { Length: > 0 } variants) return definition;
        Variant? selected;
        if (definition.CreationVariant is { } wanted)
            selected = variants.FirstOrDefault(v => v.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        else if (random is not null)
        {
            int total = variants.Sum(v => Math.Max(0, v.Weight));
            int roll = total > 0 ? random.Next(total) : -1;
            selected = total > 0 ? variants.First(v => (roll -= Math.Max(0, v.Weight)) < 0)
                : variants.FirstOrDefault(v => v.BaseTypeId == definition.BaseTypeId) ?? variants[0];
        }
        else return definition;
        if (selected is null) throw new InvalidOperationException("Unknown unique item variant");
        var variantMods = variants.SelectMany(v => v.Mods).ToHashSet(StringComparer.Ordinal);
        return definition with
        {
            CreationVariant = selected.Name,
            BaseTypeId = selected.BaseTypeId ?? definition.BaseTypeId,
            VisualIdentityId = selected.VisualIdentityId ?? definition.VisualIdentityId,
            Influences = selected.Influences ?? definition.Influences,
            Mods = [.. definition.Mods.Where(id => !variantMods.Contains(id)), .. selected.Mods],
            RollGroups = definition.RollGroups?.Where(g => g.Variant is null || g.Variant == selected.Name).ToArray(),
        };
    }

    public static Item WithUniqueSockets(Item item, ItemCatalog.BaseType type, ItemCatalog items, Random random,
        bool fixedOnly = false, bool naturalDropSockets = false)
    {
        if (item.Rarity == ItemRarity.Unique && type.Id == "Metadata/Items/Armours/BodyArmours/BodyInt1"
            && !item.Mods.Any(m => m.Section == ModSection.Explicit))
            return item with
            {
                Sockets = Enumerable.Range(0, 6).Select(_ => new ItemSocket(SocketColour.White)).ToArray(),
                Links = [6],
            };
        // The seed omits layout metadata, so the layout comes from the modifiers the client itself reads.
        var local = ItemModStats.Local(item, items.Mods);
        bool noWhite = local.ContainsKey(Stat.LocalSocketsCannotBeWhite);
        bool abyss = local.Keys.Any(id => id is Stat.LocalHasXAbyssSockets or Stat.LocalCannotHaveNonAbyssalSockets);
        if (local.ContainsKey(Stat.LocalHasNoSockets)) return item with { Sockets = [], Links = null };
        if (type.Id == AbyssJewels.StygianVise) return AbyssJewels.StygianSockets(item, local);
        if (local.GetValueOrDefault(Stat.LocalHasXAbyssSockets) > 0)
            return AbyssJewels.EquipmentSockets(item, type, items, local, random);
        if (!abyss && local.ContainsKey(Stat.LocalSixLinkedRandomSockets))
        {
            int count = Math.Min(6, CurrencyEffects.SocketCapacity(item, type));
            if (count == 0) return item;
            var requirements = items.Requirements(type);
            return item with
            {
                Sockets = [.. Enumerable.Range(0, count).Select(_ =>
                    new ItemSocket(SocketColours.Roll(requirements, item.ItemLevel, item.Quality, random, noWhite: noWhite)))],
                Links = [(byte)count],
            };
        }
        // "Has X Sockets" rows add up: Voidfletcher's implicit gives one and its own mod two more (3.29, three sockets).
        // The same row can be both the base's implicit and one of the unique's mods; count each row once.
        int FixedSockets(ItemMod mod)
        {
            if (items.Mods.ByHash(mod.Hash) is not { } row) return 0;
            int total = 0;
            for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                if (row.Stats[s].Id == Stat.LocalHasXSockets) total += mod.Values[s];
            return total;
        }
        int fixedSockets = item.Mods.GroupBy(mod => mod.Hash).Sum(group => FixedSockets(group.First()));
        bool allWhite = local.ContainsKey(Stat.LocalAllSocketsAreWhite);
        if (!abyss && fixedSockets > 0 && type.Components.Contains("Sockets"))
        {
            // A fixed count overrides the class cap (rings and quivers are not in the socket settings but can carry
            // sockets); 6 is the client's own maximum. Link groups use the same approximation as Jeweller's Orb: the
            // exact unique link distribution is not known.
            int count = Math.Clamp(fixedSockets, 0, SocketLayout.MaximumSockets);
            var requirements = items.Requirements(type);
            var fixedList = new List<ItemSocket>(count);
            for (int i = 0; i < count; i++)
                fixedList.Add(new(allWhite ? SocketColour.White
                    : SocketColours.Roll(requirements, item.ItemLevel, item.Quality, random, noWhite: noWhite)));
            var fixedLinks = count > 0 ? ItemCatalog.RollSocketLinks(count, random) : null;
            return item with { Sockets = fixedList, Links = fixedLinks };
        }
        if (local.Keys.Any(id => id is Stat.LocalHasXSockets or Stat.LocalAllSocketsAreWhite
            or Stat.LocalHasXAbyssSockets or Stat.LocalCannotHaveNonAbyssalSockets)) return item;
        if (fixedOnly) return item;
        if (naturalDropSockets)
        {
            var (natSockets, natLinks) = items.DropSockets(type, item.ItemLevel, random, item.Quality, noWhite);
            return item with { Sockets = natSockets, Links = natLinks };
        }
        var (sockets, links) = items.DefaultSockets(type, item.ItemLevel, item.Quality, random, noWhite);
        return item with { Sockets = sockets, Links = links };
    }

    IEnumerable<ItemMod> Rolled(Definition definition, string[] ids, ModSection section, Random random)
    {
        foreach (string id in ids)
            if (items.Mods.ById(id) is { } mod)
                yield return RollOwn(mod, section, random, stat => RollOf(definition, mod, section, stat));
    }

    static Func<ModCatalog.Mod, ModSection, int, (int Min, int Max), Random, int>? _valueRollHook;

    /// <summary>For mods: picks the value of one stat of a unique item's mod in its range instead of the even roll, when
    /// a unique is made and when currency rerolls a unique's values (Divine Orb, Blessed Orb). Receives the mod, its
    /// section, the stat's index, the range (Min at most Max) and the random; the result is kept within the range. A
    /// stat with a single value is not asked. Null: the game's own roll.</summary>
    public static Func<ModCatalog.Mod, ModSection, int, (int Min, int Max), Random, int>? ValueRollHook
    {
        get => Volatile.Read(ref _valueRollHook);
        set => Volatile.Write(ref _valueRollHook, value);
    }

    /// <summary>A unique's mod with its values rolled in <paramref name="range"/> (the unique's own, else the mod's),
    /// through <see cref="ValueRollHook"/> when a mod set one; <paramref name="values"/> keeps given values for the
    /// first stats, as <see cref="ModCatalog.Mod.With"/> does.</summary>
    internal static ItemMod RollOwn(ModCatalog.Mod mod, ModSection section, IReadOnlyList<int>? values, Random random,
        Func<int, (int Min, int Max)?>? range)
    {
        var rolled = RollOwn(mod, section, random, range);
        return values is null or [] ? rolled
            : rolled with { Values = [.. rolled.Values.Select((value, index) => index < values.Count ? values[index] : value)] };
    }

    /// <summary>A unique's mod with its values rolled in <paramref name="range"/> (the unique's own, else the mod's),
    /// through <see cref="ValueRollHook"/> when a mod set one.</summary>
    internal static ItemMod RollOwn(ModCatalog.Mod mod, ModSection section, Random random, Func<int, (int Min, int Max)?>? range)
    {
        if (Volatile.Read(ref _valueRollHook) is not { } hook) return mod.Roll(section, random, range);
        var values = new int[mod.Stats.Count];
        for (int i = 0; i < values.Length; i++)
        {
            var (a, b) = range?.Invoke(i) ?? mod.RangeAt(i);
            int min = Math.Min(a, b), max = Math.Max(a, b);
            if (min == max)
            {
                values[i] = min;
                continue;
            }
            try { values[i] = Math.Clamp(hook(mod, section, i, (min, max), random), min, max); }
            catch (Exception ex)
            {
                Console.WriteLine($"[events] UniqueCatalog.ValueRollHook failed for {mod.Id}[{i}]: {ex.Message}");
                values[i] = random.Next(min, max + 1);
            }
        }
        return new(section, mod.Hash, values);
    }

    /// <summary>The definition's roll of one stat, or an overlay's of a Foulborn modifier
    /// (<see cref="MutatedUniqueCatalog.RegisterOverlay"/>). A range for the mod in world.db's mod_stat_overrides comes first.</summary>
    internal static (int Min, int Max)? RollOf(Definition definition, ModCatalog.Mod mod, ModSection section, int stat) =>
        !mod.RangeOverridden(stat) && definition.Ranges?.FirstOrDefault(range => range.Mod == mod.Id && range.Stat == stat
            && range.Implicit == (section == ModSection.Implicit)) is { } own ? (own.Min, own.Max)
        : section == ModSection.Explicit && !definition.Mods.Contains(mod.Id) ? MutatedUniqueCatalog.RangeFor(definition.Name, mod, stat) : null;

    /// <summary>The mod list a unique puts <paramref name="mod"/> in when a spec omits its section: its roll group's
    /// list, explicit, implicit or hidden as the definition uses it, otherwise the mod's own default.</summary>
    internal static ModSection DefaultSectionOf(Definition definition, ModCatalog.Mod mod)
    {
        definition = ResolveVariantCore(definition, null);
        if (definition.RollGroups?.FirstOrDefault(g => g.Options.Contains(mod.Id)) is { } group) return group.Section;
        if (definition.Mods.Contains(mod.Id)) return ModSection.Explicit;
        if (definition.Implicits?.Contains(mod.Id) == true) return ModSection.Implicit;
        if (HiddenMods.TryGetValue($"{NameKey(definition.Name)}|{definition.BaseTypeId}", out var hidden)
            && hidden.Contains(mod.Id, StringComparer.Ordinal)) return ModSection.Hidden;
        return mod.DefaultSection;
    }

    /// <summary>The name of the unique an item is (a unique map on any tier key too); null for any other item.</summary>
    public string? NameOf(Item item) => DefinitionOf(item)?.Name;

    /// <summary>The rolls of the unique an item is, for currency that rerolls its values; null for any other item.</summary>
    public StatRoll? RollsOf(Item item) =>
        DefinitionOf(item) is { } definition ? (mod, section, stat) => RollOf(definition, mod, section, stat) : null;

    /// <summary>Uniques whose definition moved to another base type, with the base their saved items still have. The client
    /// ships the old bases too, so saved items keep them and are resolved to the moved definition here.</summary>
    static readonly Dictionary<string, string> LegacyBaseIds = new(StringComparer.Ordinal)
    {
        ["Eyes of the Greatwolf"] = "Metadata/Items/Amulets/Talismans/Talisman4",
        ["Drillneck"] = "Metadata/Items/Quivers/Quiver12",
    };

    bool IsLegacyBase(Definition definition, uint itemType) =>
        LegacyBaseIds.TryGetValue(definition.Name, out var id) && items.ByHash(itemType)?.Id == id;

    /// <summary>The definition a unique item was made from (its base type and name word), or null.</summary>
    public Definition? DefinitionOf(Item item)
    {
        if (item.Rarity != ItemRarity.Unique || item.NameWords.Count == 0) return null;
        var snap = CurrentSnapshot();
        var words = item.NameWords;
        for (int i = 0; i < words.Count; i++)
            if (snap.ByBaseAndWord.TryGetValue((item.TypeHash, words[i]), out var direct))
                return direct;
        // Fallback for unique maps (catalogued on tier-1 key, dropped on any MapKey tier) and uniques on a legacy base.
        for (int i = 0; i < words.Count; i++)
        {
            if (!snap.ByWordHash.TryGetValue(words[i], out var defs)) continue;
            for (int j = 0; j < defs.Length; j++)
            {
                var d = defs[j];
                if (items.Find(d.BaseTypeId) is { } baseType
                    && (baseType.Hash == item.TypeHash || SameMapKeyClass(baseType, item.TypeHash)
                        || IsLegacyBase(d, item.TypeHash)))
                    return d;
            }
        }
        return null;
    }

    // A unique map is catalogued on the tier-1 key but drops on the key of any tier.
    bool SameMapKeyClass(ItemCatalog.BaseType catalogued, uint itemType) =>
        catalogued.Class == "MapKey" && items.ByHash(itemType) is { Class: "MapKey" };

    /// <summary>The Ancient Orb counts an item below this level as this level (poewiki Ancient Orb, "Item level
    /// mechanics").</summary>
    public const int AncientOrbMinimumItemLevel = 40;

    /// <summary>Ancient Orb ("Reforges a unique equipment as another of the same item class"): another unique of the
    /// class, by <paramref name="weight"/> (ItemDrops.UniqueWeight: a Mageblood stays rare), keeping the item's level
    /// and identified state. Sockets, links and the defence roll are rolled as on a drop of that level, and quality
    /// goes to 0 (poewiki: "Quality, sockets and links, and defense percentile are randomized"; a player's retail
    /// report: quality 0, new sockets can come linked). Corrupted and mirrored items, unique jewels (poewiki: not since
    /// 3.20) and, as our own rule so no gem is lost, items with a socketed gem are refused; corrupted and Replica
    /// uniques are not results. A unique is a result only when its drop
    /// level is at most the item's level, counted as at least <see cref="AncientOrbMinimumItemLevel"/> (poewiki: an
    /// item level 2 tower shield rolls Lycosidae, Trolltimber Spire and Titucius' Span). A Foulborn unique reforges
    /// too, into an ordinary (non-Foulborn) unique (poewiki "Foulborn unique item"), and a vestigial one into a regular
    /// unique without the vestigial flag (poewiki Ancient Orb).</summary>
    public Item? Reforge(Item item, Func<string, double> weight, Random random)
    {
        if (item.Rarity != ItemRarity.Unique || item.Corrupted || item.Mirrored
            || item.Sockets.Any(s => s.Gem is not null) || items.ByHash(item.TypeHash) is not { } current
            || !ItemDrops.EquipmentClasses.Contains(current.Class) || current.Class is "Jewel" or "AbyssJewel")
            return null;
        var candidates = new List<(Definition Definition, double Weight)>();
        var dropLevels = DropDataProvider.Default.Current.UniqueDropLevelsOrEmpty;
        int ilvl = Math.Max((int)item.ItemLevel, AncientOrbMinimumItemLevel);
        foreach (var definition in All)
        {
            if (definition.EncounterOnly || definition.Corrupted || definition.Name.StartsWith("Replica ", StringComparison.Ordinal)
                || weight(definition.Name) is not (> 0 and var chance) || items.Find(definition.BaseTypeId) is not { Supported: true } type
                || type.Class != current.Class || type.Width != current.Width || type.Height != current.Height
                || Identity(definition, type) is not { } name || item.NameWords.Contains(name.Word)) continue;
            // Retail Ancient Orb enforces unique drop-level requirements against the item's item level.
            int minLevel = Math.Max(type.DropLevel, definition.MinDropLevel ?? 0);
            if (dropLevels.TryGetValue(definition.Name, out var dlRow)) minLevel = Math.Max(minLevel, dlRow.MinDropLevel);
            if (minLevel > ilvl) continue;
            candidates.Add((definition, chance));
        }
        if (candidates.Count == 0) return null;
        double pick = random.NextDouble() * candidates.Sum(c => c.Weight);
        var chosen = candidates[^1].Definition;
        foreach (var (definition, chance) in candidates)
        {
            if (pick < chance) { chosen = definition; break; }
            pick -= chance;
        }
        if (Create(chosen with { ItemLevel = item.ItemLevel }, random) is not { } created
            || items.ByHash(created.TypeHash) is not { } createdType) return null;
        return UniqueCatalog.WithUniqueSockets(created, createdType, items, random, naturalDropSockets: true) with
        {
            ItemLevel = item.ItemLevel, Quality = 0, Identified = item.Identified,
            SkinTransferSource = item.SkinTransferSource, Foulborn = false,
        };
    }

    sealed record UniqueName(uint Word, ushort VisualIdentity, bool SyntheticWord = false);

    static (Dictionary<string, UniqueName> Names, Dictionary<string, uint> Words) LoadNames(string folder)
    {
        var result = new Dictionary<string, UniqueName>(StringComparer.OrdinalIgnoreCase);
        var uniqueWords = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (!ClientTables.Has("Words") || !ClientTables.Has("UniqueStashLayout") || !ClientTables.Has("ItemVisualIdentity"))
            return (result, uniqueWords);
        var words = ClientTables.Table("Words");
        var layout = ClientTables.Table("UniqueStashLayout");
        var visuals = ClientTables.Table("ItemVisualIdentity");
        // Unique names are wordlist 6 (rare names use 1 and 2); a layout row links the word to the unique artwork.
        // Keep every wordlist row, not only the definitions known at startup: a definition added to the database later
        // can then resolve its existing client word and art without a code change.
        var byWord = new Dictionary<int, string>();
        for (int i = 0; i < words.Count; i++)
            if (words[i].Int("Wordlist") == 6
                && words[i].Text("Text") is { Length: > 0 } text)
            {
                byWord[i] = text;
                uniqueWords.TryAdd(NameKey(text), words[i].UInt("HASH32"));
            }
        // Explicit art identities can also use a renamed unique's current display word.
        // Index these last so no Text2 alias can displace an original Text identity.
        foreach (int row in byWord.Keys)
            if (words[row].Text("Text2") is { Length: > 0 } alias)
                uniqueWords.TryAdd(NameKey(alias), words[row].UInt("HASH32"));
        foreach (var r in layout)
        {
            int wordsKey = r.Int("WordsKey"), visualKey = r.Int("ItemVisualIdentityKey");
            if (!byWord.TryGetValue(wordsKey, out string? name) || visualKey < 0
                || visualKey >= visuals.Count) continue;
            name = NameKey(name);
            // A unique can have a second row with its alternate art (Headhunter2.dds); the ordinary art is the item's.
            if (r.BoolOrNull("IsAlternateArt") == true && result.ContainsKey(name)) continue;
            result[name] = new(words[wordsKey].UInt("HASH32"),
                (ushort)visuals[visualKey].Int("HASH16"));
        }
        return (result, uniqueWords);
    }
}
