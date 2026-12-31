using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// Item types: BaseItemTypes rows from the extracted tables (Id, Name, HASH32, size, visual identity → ItemVisualIdentity
/// HASH16), each type's components from data/item-types.json (`python -I scripts/re/ot_components.py --items --json
/// data/item-types.json`), flask charges from ComponentCharges and stack sizes from CurrencyItems. All game data: it stays in data/ and is read when the catalog is made.
/// </summary>
public sealed class ItemCatalog
{
    /// <summary>Optional auxiliary metadata registered alongside a runtime <see cref="BaseType"/> overlay.</summary>
    public sealed record BaseTypeOverlayOptions(
        string? VisualIdentityId = null,
        string? CurrencyAction = null,
        (int Str, int Dex, int Int)? Requirements = null,
        BaseDefences? Defences = null,
        int? WeaponCritical = null,
        int? ShieldBlock = null,
        GemType? Gem = null,
        Flasks.Flask? Flask = null,
        UtilityFlasks.Utility? UtilityFlask = null,
        Tinctures.Definition? Tincture = null,
        bool IsNativeTincture = false,
        uint? NameWordHash = null);

    sealed record RegisteredBaseOverlay(long Id, string Owner, BaseType BaseType, BaseTypeOverlayOptions? Options);
    sealed record RegisteredVisualOverlay(long Id, string Owner, string VisualId, ushort Hash);
    sealed record RegisteredWordOverlay(long Id, string Owner, uint WordHash);

    sealed record CatalogSnapshot(
        List<BaseType> Rows,
        Dictionary<int, BaseType> ByRow,
        Dictionary<uint, BaseType> ByHash,
        Dictionary<string, BaseType> ById,
        IReadOnlyList<BaseType> QuestTypes,
        Dictionary<string, ushort> VisualsById,
        HashSet<ushort> VisualHashes,
        HashSet<uint> Words,
        Dictionary<int, string> CurrencyActions,
        Dictionary<int, GemType> Gems,
        Dictionary<string, (int Str, int Dex, int Int)> Requirements,
        Dictionary<int, BaseDefences> Defences,
        Dictionary<int, int> WeaponCrits,
        Dictionary<int, int> ShieldBlocks,
        Dictionary<int, Flasks.Flask> Flasks,
        Dictionary<int, UtilityFlasks.Utility> UtilityFlasks,
        Dictionary<int, Tinctures.Definition> Tinctures,
        HashSet<int> NativeTinctureRows,
        Dictionary<string, BaseType> ByShortId,
        Dictionary<string, BaseType> ByName,
        Dictionary<string, BaseType> ByParenAlias,
        long LocalRevision,
        long SharedRevision);

    static ImmutableArray<RegisteredBaseOverlay> _sharedBaseOverlays = [];
    static ImmutableArray<RegisteredVisualOverlay> _sharedVisualOverlays = [];
    static ImmutableArray<RegisteredWordOverlay> _sharedWordOverlays = [];
    static long _sharedNextId;
    static long _sharedRevision;

    ImmutableArray<RegisteredBaseOverlay> _localBaseOverlays = [];
    ImmutableArray<RegisteredVisualOverlay> _localVisualOverlays = [];
    ImmutableArray<RegisteredWordOverlay> _localWordOverlays = [];
    long _localNextId;
    long _localRevision;
    readonly Lock _snapshotLock = new();
    readonly CatalogSnapshot _stockSnapshot;
    CatalogSnapshot _snapshot;

    /// <summary>Advances whenever shared runtime <see cref="ItemCatalog"/> overlays change.</summary>
    public static long OverlayRevision => Volatile.Read(ref _sharedRevision);

    /// <summary>Advances whenever this catalog's instance, shared runtime overlays, or <see cref="Mods"/> overlays change.</summary>
    public long Revision => Volatile.Read(ref _localRevision) + Volatile.Read(ref _sharedRevision) + Mods.Revision;

    /// <summary>Computes the 32-bit MurmurHash2 (seed 0, UTF-8) used for <c>BaseItemTypes.HASH32</c> and <c>Words.HASH32</c>.</summary>
    public static uint ComputeHash32(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return InstanceEntities.Murmur2(Encoding.UTF8.GetBytes(id));
    }

    /// <summary>Registers a runtime <see cref="BaseType"/> overlay visible to every <see cref="ItemCatalog"/> instance
    /// until the handle is disposed or <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable RegisterOverlay(string owner, BaseType baseType, BaseTypeOverlayOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ValidateOverlay(baseType);
        long id = Interlocked.Increment(ref _sharedNextId);
        ImmutableInterlocked.Update(ref _sharedBaseOverlays, list => list.Add(new(id, owner, baseType, options)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedBaseOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }

    /// <summary>Registers a runtime <see cref="BaseType"/> overlay on this <see cref="ItemCatalog"/> instance until
    /// disposed or <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public IDisposable Register(string owner, BaseType baseType, BaseTypeOverlayOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ValidateOverlay(baseType);
        long id = Interlocked.Increment(ref _localNextId);
        ImmutableInterlocked.Update(ref _localBaseOverlays, list => list.Add(new(id, owner, baseType, options)));
        Interlocked.Increment(ref _localRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _localBaseOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _localRevision);
        }));
    }

    /// <summary>Registers a runtime <c>ItemVisualIdentity</c> mapping across all <see cref="ItemCatalog"/> instances.</summary>
    public static IDisposable RegisterVisualOverlay(string owner, string id, ushort hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        long regId = Interlocked.Increment(ref _sharedNextId);
        ImmutableInterlocked.Update(ref _sharedVisualOverlays, list => list.Add(new(regId, owner, id, hash)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedVisualOverlays, list => list.RemoveAll(e => e.Id == regId)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }

    /// <summary>Registers a runtime <c>ItemVisualIdentity</c> mapping on this <see cref="ItemCatalog"/> instance.</summary>
    public IDisposable RegisterVisual(string owner, string id, ushort hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        long regId = Interlocked.Increment(ref _localNextId);
        ImmutableInterlocked.Update(ref _localVisualOverlays, list => list.Add(new(regId, owner, id, hash)));
        Interlocked.Increment(ref _localRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _localVisualOverlays, list => list.RemoveAll(e => e.Id == regId)))
                Interlocked.Increment(ref _localRevision);
        }));
    }

    /// <summary>Registers a runtime <c>Words.HASH32</c> across all <see cref="ItemCatalog"/> instances.</summary>
    public static IDisposable RegisterWordOverlay(string owner, uint wordHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        long regId = Interlocked.Increment(ref _sharedNextId);
        ImmutableInterlocked.Update(ref _sharedWordOverlays, list => list.Add(new(regId, owner, wordHash)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedWordOverlays, list => list.RemoveAll(e => e.Id == regId)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }

    /// <summary>Registers a runtime <c>Words.HASH32</c> on this <see cref="ItemCatalog"/> instance.</summary>
    public IDisposable RegisterWord(string owner, uint wordHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        long regId = Interlocked.Increment(ref _localNextId);
        ImmutableInterlocked.Update(ref _localWordOverlays, list => list.Add(new(regId, owner, wordHash)));
        Interlocked.Increment(ref _localRevision);
        return GameEventOwners.Own(owner, new Undo(() =>
        {
            if (ImmutableInterlocked.Update(ref _localWordOverlays, list => list.RemoveAll(e => e.Id == regId)))
                Interlocked.Increment(ref _localRevision);
        }));
    }

    static void ValidateOverlay(BaseType baseType)
    {
        ArgumentNullException.ThrowIfNull(baseType);
        if (string.IsNullOrWhiteSpace(baseType.Id))
            throw new ArgumentException("BaseType.Id must be non-empty.", nameof(baseType));
    }

    sealed class Undo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }

    /// <summary>What the stash tabs hold (<see cref="StashRules"/>), read when the catalog is made; tests set their own.</summary>
    public StashRules Stash
    {
        get => _stash;
        set => _stash = value;
    }

    private StashRules _stash;

    /// <summary>Nothing left to build: the constructor reads the stash rules, gems, flasks, tinctures, criticals and requirements.
    /// Kept for the game module's startup warm-up.</summary>
    public void Warm() { }
    private readonly string _folder;
    readonly Lazy<ItemRolls> _recoveryRolls;
    internal ItemRolls RecoveryRolls => _recoveryRolls.Value;
    private readonly HashSet<int> _activeGemEffects;

    public ItemCatalog(string folder, bool hardMode = false, LimitSettings? limits = null)
    {
        _folder = folder;
        _recoveryRolls = new(() => new ItemRolls(this, _folder));
        Limits = limits ?? LimitSettings.Default;
        Mods = new ModCatalog(folder, hardMode);
        _rows = Load(folder, Mods);
        var questTypes = _rows.Rows.Where(t => t.Quest is not null).ToList();
        var byRow = new Dictionary<int, BaseType>(_rows.Rows.Count);
        foreach (var t in _rows.Rows) byRow[t.Row] = t;
        var byHash = _rows.Rows.GroupBy(t => t.Hash).ToDictionary(g => g.Key, g => g.First());
        var byId = _rows.Rows.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(t => t.Supported) ?? g.First(), StringComparer.OrdinalIgnoreCase);
        var gems = LoadGems(folder, hardMode);
        _activeGemEffects = LoadActiveGemEffects(folder);
        var requirements = LoadRequirements(folder);
        var shieldBlocks = LoadShieldBlocks(folder);
        var weaponCrits = LoadWeaponCrits(folder);
        var defences = LoadDefences(folder);
        var flasks = LoadFlasks(folder, _rows.Rows, hardMode);
        var utilityFlasks = UtilityFlasks.Load(folder, _rows.Rows, hardMode);
        _suffixBuffRows = UtilityFlasks.SuffixBuffRows();
        _tinctures = Tinctures.Load(folder, _rows.Rows);
        _onslaught = utilityFlasks.Values.Select(u => u.Extra).FirstOrDefault(x => x is not null);
        var visualsById = LoadVisualsById(folder);
        var visualHashes = visualsById.Values.Where(h => h != 0).ToHashSet();
        var words = LoadWords(folder);
        _currencyUses = LoadCurrencyUses(folder);
        var nativeTinctureRows = new HashSet<int>(_tinctures.NativeRows);
        var (byShortId, byName, byParenAlias) = BuildFindIndexes(_rows.Rows, nativeTinctureRows);
        _stockSnapshot = new CatalogSnapshot(
            _rows.Rows,
            byRow,
            byHash,
            byId,
            questTypes,
            visualsById,
            visualHashes,
            words,
            _currencyUses.Actions,
            gems,
            requirements,
            defences,
            weaponCrits,
            shieldBlocks,
            flasks,
            utilityFlasks,
            new Dictionary<int, Tinctures.Definition>(_tinctures.ByRow),
            nativeTinctureRows,
            byShortId,
            byName,
            byParenAlias,
            0,
            0);
        _snapshot = _stockSnapshot;
        _stash = StashRules.Load(folder, _rows.Rows);
        MapStock = NessaMapStock.Build(this);
    }

    CatalogSnapshot CurrentSnapshot()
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

            var sharedBases = _sharedBaseOverlays;
            var localBases = _localBaseOverlays;
            var sharedVisuals = _sharedVisualOverlays;
            var localVisuals = _localVisualOverlays;
            var sharedWords = _sharedWordOverlays;
            var localWords = _localWordOverlays;
            if (sharedBases.IsEmpty && localBases.IsEmpty
                && sharedVisuals.IsEmpty && localVisuals.IsEmpty
                && sharedWords.IsEmpty && localWords.IsEmpty)
            {
                var stock = _stockSnapshot with { LocalRevision = localRev, SharedRevision = sharedRev };
                Volatile.Write(ref _snapshot, stock);
                return stock;
            }

            var rows = new List<BaseType>(_stockSnapshot.Rows.Count + sharedBases.Length + localBases.Length);
            rows.AddRange(_stockSnapshot.Rows);
            var byRow = new Dictionary<int, BaseType>(_stockSnapshot.ByRow);
            var byHash = new Dictionary<uint, BaseType>(_stockSnapshot.ByHash);
            var byId = new Dictionary<string, BaseType>(_stockSnapshot.ById, StringComparer.OrdinalIgnoreCase);
            var questTypes = new List<BaseType>(_stockSnapshot.QuestTypes);
            var visualsById = new Dictionary<string, ushort>(_stockSnapshot.VisualsById, StringComparer.Ordinal);
            var visualHashes = new HashSet<ushort>(_stockSnapshot.VisualHashes);
            var words = new HashSet<uint>(_stockSnapshot.Words);
            var currencyActions = new Dictionary<int, string>(_stockSnapshot.CurrencyActions);
            var gems = new Dictionary<int, GemType>(_stockSnapshot.Gems);
            var requirements = new Dictionary<string, (int Str, int Dex, int Int)>(_stockSnapshot.Requirements);
            var defences = new Dictionary<int, BaseDefences>(_stockSnapshot.Defences);
            var weaponCrits = new Dictionary<int, int>(_stockSnapshot.WeaponCrits);
            var shieldBlocks = new Dictionary<int, int>(_stockSnapshot.ShieldBlocks);
            var flasks = new Dictionary<int, Flasks.Flask>(_stockSnapshot.Flasks);
            var utilityFlasks = new Dictionary<int, UtilityFlasks.Utility>(_stockSnapshot.UtilityFlasks);
            var tinctures = new Dictionary<int, Tinctures.Definition>(_stockSnapshot.Tinctures);
            var nativeTinctures = new HashSet<int>(_stockSnapshot.NativeTinctureRows);

            var rowPos = new Dictionary<int, int>(rows.Count);
            for (int i = 0; i < rows.Count; i++) rowPos[rows[i].Row] = i;
            int nextSyntheticRow = _stockSnapshot.Rows.Count;

            void ApplyVisuals(ImmutableArray<RegisteredVisualOverlay> entries)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    visualsById[e.VisualId] = e.Hash;
                    if (e.Hash != 0) visualHashes.Add(e.Hash);
                }
            }

            void ApplyWords(ImmutableArray<RegisteredWordOverlay> entries)
            {
                for (int i = 0; i < entries.Length; i++)
                    words.Add(entries[i].WordHash);
            }

            void ApplyBases(ImmutableArray<RegisteredBaseOverlay> entries)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var (raw, opts) = (entries[i].BaseType, entries[i].Options);
                    int assignedRow = raw.Row;
                    if (assignedRow < 0)
                    {
                        if (byId.TryGetValue(raw.Id, out var existing)) assignedRow = existing.Row;
                        else
                        {
                            while (byRow.ContainsKey(nextSyntheticRow)) nextSyntheticRow++;
                            assignedRow = nextSyntheticRow++;
                        }
                    }
                    uint hash = raw.Hash != 0 ? raw.Hash : ComputeHash32(raw.Id);
                    var type = raw with { Row = assignedRow, Hash = hash };

                    if (byRow.TryGetValue(type.Row, out var replacedRow))
                    {
                        if (byHash.TryGetValue(replacedRow.Hash, out var curHash) && ReferenceEquals(curHash, replacedRow))
                            byHash.Remove(replacedRow.Hash);
                        if (byId.TryGetValue(replacedRow.Id, out var curId) && ReferenceEquals(curId, replacedRow))
                            byId.Remove(replacedRow.Id);
                    }
                    if (byId.TryGetValue(type.Id, out var replacedId) && replacedId.Row != type.Row)
                    {
                        if (byHash.TryGetValue(replacedId.Hash, out var curHash) && ReferenceEquals(curHash, replacedId))
                            byHash.Remove(replacedId.Hash);
                        byRow.Remove(replacedId.Row);
                        questTypes.RemoveAll(q => q.Row == replacedId.Row);
                        if (rowPos.Remove(replacedId.Row, out int oldPos))
                        {
                            int lastIdx = rows.Count - 1;
                            if (oldPos < lastIdx)
                            {
                                var moved = rows[lastIdx];
                                rows[oldPos] = moved;
                                rowPos[moved.Row] = oldPos;
                            }
                            rows.RemoveAt(lastIdx);
                        }
                    }

                    if (rowPos.TryGetValue(type.Row, out int pos))
                        rows[pos] = type;
                    else
                    {
                        rowPos[type.Row] = rows.Count;
                        rows.Add(type);
                    }

                    byRow[type.Row] = type;
                    byHash[type.Hash] = type;
                    byId[type.Id] = type;
                    questTypes.RemoveAll(q => q.Row == type.Row);
                    if (type.Quest is not null)
                        questTypes.Add(type);
                    if (type.VisualIdentity != 0)
                        visualHashes.Add(type.VisualIdentity);

                    if (opts is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(opts.VisualIdentityId) && type.VisualIdentity != 0)
                            visualsById[opts.VisualIdentityId] = type.VisualIdentity;
                        if (!string.IsNullOrWhiteSpace(opts.CurrencyAction))
                            currencyActions[type.Row] = opts.CurrencyAction;
                        if (opts.Requirements is { } req)
                            requirements[type.Id] = req;
                        if (opts.Defences is { } def)
                            defences[type.Row] = def;
                        if (opts.WeaponCritical is int crit)
                            weaponCrits[type.Row] = crit;
                        if (opts.ShieldBlock is int block)
                            shieldBlocks[type.Row] = block;
                        if (opts.Gem is { } gem)
                            gems[type.Row] = gem with { Row = type.Row };
                        if (opts.Flask is { } flask)
                            flasks[type.Row] = flask;
                        if (opts.UtilityFlask is { } utilFlask)
                            utilityFlasks[type.Row] = utilFlask;
                        if (opts.Tincture is { } tinc)
                            tinctures[type.Row] = tinc;
                        if (opts.IsNativeTincture)
                            nativeTinctures.Add(type.Row);
                        if (opts.NameWordHash is uint wordHash)
                            words.Add(wordHash);
                    }
                }
            }

            ApplyVisuals(sharedVisuals);
            ApplyVisuals(localVisuals);
            ApplyWords(sharedWords);
            ApplyWords(localWords);
            ApplyBases(sharedBases);
            ApplyBases(localBases);

            var (byShortId, byName, byParenAlias) = BuildFindIndexes(rows, nativeTinctures);
            var built = new CatalogSnapshot(
                rows, byRow, byHash, byId, questTypes, visualsById, visualHashes, words,
                currencyActions, gems, requirements, defences, weaponCrits, shieldBlocks,
                flasks, utilityFlasks, tinctures, nativeTinctures, byShortId, byName, byParenAlias, localRev, sharedRev);
            Volatile.Write(ref _snapshot, built);
            return built;
        }
    }

    /// <summary>The map catalogue Nessa's development shop sells and the named maps (<see cref="NessaMapStock"/>).</summary>
    public IReadOnlyList<NessaMapStock.Entry> MapStock { get; }

    /// <summary>An ItemVisualIdentity row's HASH16 by its Id (DefaultArrow, DefaultQuiver …): the hashes the client
    /// looks an art up by. Null when the table is missing or has no such row.</summary>
    public ushort? Visual(string id) => CurrentSnapshot().VisualsById.TryGetValue(id, out ushort hash) && hash != 0 ? hash : null;

    /// <summary>Whether a HASH16 is an ItemVisualIdentity row: the client stops at an item with any other.</summary>
    public bool IsVisual(ushort hash) => hash != 0 && CurrentSnapshot().VisualHashes.Contains(hash);

    /// <summary>Whether a HASH32 is a Words row, what an item's name is made of.</summary>
    public bool IsWord(uint hash) => CurrentSnapshot().Words.Contains(hash);

    /// <summary>Whether a byte is an AlternateQualityTypes row.</summary>
    public bool IsAlternateQuality(byte row) => row < _currencyUses.QualityRows;

    static HashSet<uint> LoadWords(string folder)
    {
        if (!ClientTables.Has("Words")) return [];
        var doc = ClientTables.Table("Words");
        return [.. doc.Select(r => r.UInt("HASH32"))];
    }

    static Dictionary<string, ushort> LoadVisualsById(string folder)
    {
        var map = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (!ClientTables.Has("ItemVisualIdentity")) return map;
        var doc = ClientTables.Table("ItemVisualIdentity");
        foreach (var r in doc)
            if (r.Text("Id") is { Length: > 0 } id
                && r.IntOrNull("HASH16") is int h)
                map.TryAdd(id, (ushort)h);
        return map;
    }

    public sealed record BaseType(int Row, string Id, string Name, uint Hash, byte Width, byte Height, ushort VisualIdentity,
        IReadOnlyList<string> Components, int MaxCharges, string Class = "", byte Stance = 0xff, int DropLevel = 0, ushort MaxStack = 1,
        int FullStackRow = -1, IReadOnlyList<ModCatalog.Mod>? Implicits = null)
    {
        public IReadOnlyList<ModCatalog.Mod> TalismanEnchants { get; init; } = [];

        // Fixed one-socket base implicits also occur on amulets, belts and quivers.
        public bool HasOneSocket { get; } = Implicits?.Any(mod => mod.Stats.Any(stat =>
            stat.Id == Stat.LocalHasXSockets && stat.Min == 1 && stat.Max == 1)) == true;
        /// <summary>Tags.dat Ids for mod spawn weights: the .it chain's Base tags (item-types.json) and the row's TagsKeys.</summary>
        public IReadOnlySet<string> Tags { get; init; } = new HashSet<string>();
        /// <summary>BaseItemTypes SizeOnGround (1 to 3): the size of the item's object on the ground, which the client's
        /// walk to it takes as the target's size (a Scroll of Wisdom 1, a Rustic Sash 2, a Plate Vest 3).</summary>
        public byte GroundSize { get; init; } = 1;

        /// <summary>A quest item's Quest component (its .it, item-types.json "quest"), or null for other items.</summary>
        public QuestItemFlags? Quest { get; init; }

        /// <summary>BaseItemTypes ModDomain: the Mods.dat Domain its affixes come from (1 items, 2 flasks, …).</summary>
        public int ModDomain { get; init; } = 1;

        /// <summary>What makes this base a cluster jewel (its size, passive counts, enchantments and themes), or null.</summary>
        public ClusterJewels.Base? Cluster { get; init; }

        /// <summary>BaseItemTypes IgnoreQuantBonus: items whose drop rate is unaffected by item quantity bonuses
        /// (Cartographer's Chisel, Orb of Horizons, Atlas Idols).</summary>
        public bool IgnoreQuantBonus { get; init; }

        /// <summary>Its ItemClasses row (-1 unknown): the worn item's weapon type the client checks skills against is this
        /// row + 1 (11-skills.md "Weapon restrictions").</summary>
        public int ClassRow { get; init; } = -1;

        /// <summary>BaseItemTypes or ItemClasses forbids modification of this base.</summary>
        public bool Unmodifiable { get; init; }

        /// <summary>ItemClasses CanBeFractured: true for equipment, flasks, jewels, maps, contracts and logbooks;
        /// false for currency, gems, fragments, tinctures and relics. The Fracturing Orb's class check.</summary>
        public bool CanBeFractured { get; init; }

        /// <summary>ItemClasses CanHaveVeiledMods: weapons, armour, jewellery, quivers and shields; not jewels, flasks or
        /// maps. The Veiled Chaos and Exalted Orbs' class check.</summary>
        public bool CanHaveVeiledMods { get; init; }

        /// <summary>ItemClasses <c>__col21</c> (unnamed in the dat schema): true for the equipment classes (weapons,
        /// armour, jewellery and quivers) and false for flasks, jewels, maps and currency. The Mirror of Kalandra's
        /// non-unique equipment check; the wiki's equipment definition is the same set.</summary>
        public bool CanBeMirrored { get; init; }

        /// <summary>ItemClasses CanBeCorrupted: MapKey, jewels, some misc map items; old area-named maps are false, so
        /// Vaal also admits anything with a Map or MapKey component.</summary>
        public bool CanBeCorrupted { get; init; }

        /// <summary>Referenced by DelveCraftingModifiers with a display name: socketable in Delve resonators.</summary>
        public bool IsFossil { get; init; }

        /// <summary>A rogue's quest contract base's fixed contract (see <see cref="QuestContracts"/>), or null.</summary>
        public QuestContractData? QuestContract { get; init; }

        /// <summary>A regular contract base's HeistAreas row (the area whose Contract_BaseItemTypesKey it is), or null.</summary>
        public int? ContractArea { get; init; }

        /// <summary>BaseItemTypes.FragmentBaseItemTypesKey: the modern stackable Fragment Stash base row replacing a
        /// legacy unstackable fragment base, or null.</summary>
        public int? FragmentBaseItemTypesRow { get; init; }

        /// <remarks>A Transformed type (the Energy Blade swords) is not: it is only an item with its original item, which
        /// EnergyBlade.cs builds itself; standing alone (/item, a drop) the client derefs the missing original at
        /// 0x1401297ca when the inventory opens (0x1424ac220 → 0x1421f2980 → items_entity_get_object_type).</remarks>
        /// A Heist contract is writable when <see cref="Create"/> can give it its contract (a quest or regular contract base).
        public bool Supported => Components.Count > 0 && !Components.Contains("Transformed")
            && (Item.CanSerialize(Components) || (QuestContract is not null || ContractArea is not null) && Item.CanSerializeContract(Components));
        /// <summary>Several of the type share one cell (a Stack component and a CurrencyItems StackSize above 1).</summary>
        public bool Stackable => MaxStack > 1;
        /// <summary>A full stack becomes one of this BaseItemTypes row (CurrencyItems FullStack_BaseItemTypesKey: 5 Scroll
        /// Fragments → a Scroll of Wisdom, 20 shards → their orb), or -1.</summary>
        public bool BecomesWhenFull => FullStackRow >= 0;
        public override string ToString() => $"{Name} ({Id}, row {Row})";
    }

    private readonly (List<BaseType> Rows, string? Error) _rows;

    /// <summary>Mods.dat, for the implicits of new items and the mods of saved ones.</summary>
    public ModCatalog Mods { get; }

    /// <summary>Effective server-side item limits (the database override, else the catalogue default).</summary>
    public LimitSettings Limits { get; }

    public string? Error => _rows.Error;

    /// <summary>The type of an item (its BaseItemTypes HASH32).</summary>
    public BaseType? ByHash(uint hash) => CurrentSnapshot().ByHash.GetValueOrDefault(hash);

    /// <summary>The type of an item by exact <c>BaseItemTypes</c> Id (case-insensitive).</summary>
    public BaseType? ById(string id) => CurrentSnapshot().ById.GetValueOrDefault(id);

    public ItemCatalog() : this("data") { }

    readonly (Dictionary<int, string> Actions, Dictionary<int, byte> QualityByItem, int QualityRows, byte[] CatalystTypes) _currencyUses;

    /// <summary>CurrencyItems.Action for this base, or null when the row is not a currency / has no action. New chisels
    /// and Vaal variants are picked up from the table instead of an Id list.</summary>
    public string? CurrencyAction(BaseType t) =>
        CurrentSnapshot().CurrencyActions.TryGetValue(t.Row, out string? action) && action.Length > 0 ? action : null;

    /// <summary>AlternateQualityTypes row whose Item column is this currency (Cartographer / Maven map chisels and jewellery catalysts).</summary>
    public byte? AlternateQualityOf(BaseType currency) =>
        _currencyUses.QualityByItem.TryGetValue(currency.Row, out byte row) ? row : null;

    /// <summary>AlternateQualityTypes rows for jewellery catalysts (every row with a ModEffectStat: Turbulent..Unstable, Sinistral, Dextral).</summary>
    public IReadOnlyList<byte> JewelleryCatalystTypes => _currencyUses.CatalystTypes;

    static (Dictionary<int, string> Actions, Dictionary<int, byte> QualityByItem, int QualityRows, byte[] CatalystTypes) LoadCurrencyUses(string folder)
    {
        var actions = new Dictionary<int, string>();
        if (ClientTables.Has("CurrencyItems"))
        {
            var doc = ClientTables.Table("CurrencyItems");
            foreach (var r in doc)
                if (r.IntOrNull("BaseItemTypesKey") is int b
                    && r.TextOrNull("Action") is { Length: > 0 } action)
                    actions.TryAdd(b, action);
        }
        var quality = new Dictionary<int, byte>();
        var catalysts = new List<byte>();
        int rows = 0;
        if (ClientTables.Has("AlternateQualityTypes"))
        {
            var doc = ClientTables.Table("AlternateQualityTypes");
            byte row = 0;
            foreach (var r in doc)
            {
                if (r.IntOrNull("Item") is int item)
                    quality.TryAdd(item, row);
                if (r.IntOrNull("ModEffectStat") is not null)
                    catalysts.Add(row);
                row++;
                rows++;
            }
        }
        return (actions, quality, rows, [.. catalysts]);
    }

    public BaseType? Row(int row) => CurrentSnapshot().ByRow.GetValueOrDefault(row);

    /// <summary>A BaseItemTypes row by number, or by Id: exact, then the last path segment, then the display name, then
    /// an exact trailing parenthetical display alias, then any part of the Id.
    /// Several matches: the first one the serializer supports.</summary>
    /// <summary>Every BaseItemTypes row (the launcher's suggestions).</summary>
    public IReadOnlyList<BaseType> All => CurrentSnapshot().Rows;

    /// <summary>The names <see cref="FindGem"/> takes: every creatable variant of every gem.</summary>
    public IEnumerable<string> GemNames() =>
        All.Select(Gem).OfType<GemType>().SelectMany(g => g.Variants.Where(v => v.Creatable).Select(v => v.Name)).Distinct();

    static int FindPriority(BaseType t, HashSet<int> nativeTinctures) =>
        t.Supported ? (t.Class != "Tincture" || nativeTinctures.Contains(t.Row) ? 2 : 1) : 0;

    static (Dictionary<string, BaseType> ByShortId, Dictionary<string, BaseType> ByName, Dictionary<string, BaseType> ByParenAlias)
        BuildFindIndexes(List<BaseType> rows, HashSet<int> nativeTinctures)
    {
        var byShortId = new Dictionary<string, BaseType>(rows.Count, StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, BaseType>(rows.Count, StringComparer.OrdinalIgnoreCase);
        var byParenAlias = new Dictionary<string, BaseType>(StringComparer.OrdinalIgnoreCase);

        static void PutBest(Dictionary<string, BaseType> map, string key, BaseType candidate, int candidatePriority, HashSet<int> nativeTinctures)
        {
            if (key.Length == 0) return;
            if (!map.TryGetValue(key, out var existing) || candidatePriority > FindPriority(existing, nativeTinctures))
                map[key] = candidate;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            var t = rows[i];
            int priority = FindPriority(t, nativeTinctures);
            int slash = t.Id.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < t.Id.Length)
                PutBest(byShortId, t.Id[(slash + 1)..], t, priority, nativeTinctures);
            if (t.Name.Length > 0)
            {
                PutBest(byName, t.Name, t, priority, nativeTinctures);
                if (t.Name[^1] == ')')
                {
                    for (int open = t.Name.IndexOf('('); open >= 0 && open < t.Name.Length - 1; open = t.Name.IndexOf('(', open + 1))
                        PutBest(byParenAlias, t.Name[(open + 1)..^1], t, priority, nativeTinctures);
                }
            }
        }
        return (byShortId, byName, byParenAlias);
    }

    static BaseType? PickBestMatch(List<BaseType> rows, HashSet<int> nativeTinctures, Func<BaseType, bool> match)
    {
        BaseType? best = null;
        int bestPriority = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var t = rows[i];
            if (!match(t)) continue;
            int p = FindPriority(t, nativeTinctures);
            if (p > bestPriority)
            {
                best = t;
                bestPriority = p;
                if (p == 2) break;
            }
        }
        return best;
    }

    public BaseType? Find(string query)
    {
        var snap = CurrentSnapshot();
        var rows = snap.Rows;
        if (query.Length == 0)
        {
            var emptyHit = snap.ById.GetValueOrDefault("")
                ?? PickBestMatch(rows, snap.NativeTinctureRows, static t => t.Id.EndsWith('/'))
                ?? PickBestMatch(rows, snap.NativeTinctureRows, static t => t.Name.Length == 0)
                ?? PickBestMatch(rows, snap.NativeTinctureRows, static t => t.Name.EndsWith("()", StringComparison.Ordinal))
                ?? PickBestMatch(rows, snap.NativeTinctureRows, static _ => true);
            return emptyHit is not null ? EmptyResonatorType(emptyHit) : null;
        }
        if (int.TryParse(query, out int row)) return snap.ByRow.GetValueOrDefault(row) is { } numbered ? EmptyResonatorType(numbered) : null;
        if (snap.ById.TryGetValue(query, out var byId)) return EmptyResonatorType(byId);
        if (!query.Contains('/'))
        {
            if (snap.ByShortId.TryGetValue(query, out var shortHit)) return EmptyResonatorType(shortHit);
        }
        else
        {
            string suffix = "/" + query;
            BaseType? best = null;
            int bestPriority = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                var t = rows[i];
                if (!t.Id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                int p = FindPriority(t, snap.NativeTinctureRows);
                if (p > bestPriority)
                {
                    best = t;
                    bestPriority = p;
                    if (p == 2) break;
                }
            }
            if (best is not null) return EmptyResonatorType(best);
        }
        if (snap.ByName.TryGetValue(query, out var nameHit)) return EmptyResonatorType(nameHit);
        if (snap.ByParenAlias.TryGetValue(query, out var aliasHit)) return EmptyResonatorType(aliasHit);

        BaseType? fallback = null;
        int fallbackPriority = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var t = rows[i];
            if (!t.Id.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            int p = FindPriority(t, snap.NativeTinctureRows);
            if (p > fallbackPriority)
            {
                fallback = t;
                fallbackPriority = p;
                if (p == 2) break;
            }
        }
        return fallback is not null ? EmptyResonatorType(fallback) : null;
    }

    // Empty legacy resonators have no Stack component. Filled ones retain their original type.
    public BaseType EmptyResonatorType(BaseType type)
    {
        if (ResonatorSockets(type) <= 0 || type.Components.Contains("Stack")) return type;
        string stackableId = type.Id.Replace("/DelveSocketable", "/DelveStackableSocketable");
        return CurrentSnapshot().ById.TryGetValue(stackableId, out var stackable) && stackable.Id == stackableId ? stackable : type;
    }

    /// <summary>The ordinary base an orphan Transformed type (an Energy Blade saved without its original item) loads as:
    /// the lowest-level droppable base of its item class that fits in its cells, or null when the type isn't Transformed
    /// or there is none. The client crashes on a Transformed item without an original, so it can't be kept as is.</summary>
    public BaseType? TransformedStandIn(BaseType type) =>
        !type.Components.Contains("Transformed") ? null
            : CurrentSnapshot().Rows.Where(t => ItemDrops.Droppable(t) && t.Class == type.Class && t.Width <= type.Width && t.Height <= type.Height)
                .OrderBy(t => t.DropLevel).ThenBy(t => t.Row).FirstOrDefault();

    /// <summary>Modern stackable Fragment Stash base type for legacy unstackable fragments (<c>FragmentBaseItemTypesKey</c>)
    /// that do not themselves occupy a Fragment Stash slot.</summary>
    public BaseType? NormalizedFragment(BaseType type)
    {
        if (type.FragmentBaseItemTypesRow is not int row || Row(row) is not { Supported: true } modern) return null;
        var fragmentSlots = Stash.Slots(StashRules.Fragment);
        return !fragmentSlots.ContainsKey(type.Hash) && fragmentSlots.ContainsKey(modern.Hash) ? modern : null;
    }

    public static int ResonatorSockets(BaseType type) =>
        type.Id.StartsWith("Metadata/Items/Delve/Delve", StringComparison.Ordinal)
        && type.Id.Contains("SocketableCurrency", StringComparison.Ordinal)
        && type.Id[^1] is >= '1' and <= '4' ? type.Id[^1] - '0' : 0;

    public static IReadOnlyList<ItemSocket> ResonatorSocketList(BaseType type) =>
        Enumerable.Range(0, ResonatorSockets(type)).Select(_ => new ItemSocket(SocketColour.Delve)).ToArray();

    /// <summary>A gem's variant (SkillGems GemVariants → GemEffects; the SkillGem component's u32 +0x3c is its index): its
    /// name, the GrantedEffects rows it grants (a Vaal gem's Vaal skill, then its base skill; -1 for none), and whether
    /// it may be created.</summary>
    public sealed record GemVariant(int Index, string Name, int Effect, int Effect2, bool Creatable)
    {
        /// <summary>The Mods row named by GemEffects.Consumed_ModsKey, if the variant can become an item modifier.</summary>
        public int? ConsumedModRow { get; init; }

        public bool IsTrarthan => Name.EndsWith(" of Trarthus", StringComparison.Ordinal);
    }

    /// <summary>A gem type (a SkillGems row): its variants (the first is the normal gem) and its experience thresholds,
    /// ItemExperiencePerLevel's Experience for levels 1, 2, … of its experience type; the last level is the cap.</summary>
    public sealed record GemType(int Row, bool IsSupport, IReadOnlyList<GemVariant> Variants, IReadOnlyList<int> Thresholds)
    {
        /// <summary>SkillGems GemColour: 1 red (strength), 2 green (dexterity), 3 blue (intelligence), 4 white.</summary>
        public int Colour { get; init; }

        /// <summary>A Vaal gem's own row (IsVaalVariant), or an Awakened or exceptional upgrade (RegularVariant set, with
        /// an experience type other than an ordinary GemProgressionN).</summary>
        public bool IsVaalOrAwakened { get; init; }

        /// <summary>Whether the SkillGems row represents a Vaal gem.</summary>
        public bool IsVaal { get; init; }
        /// <summary>The base item row SkillGems links to for its Vaal version, if it has one.</summary>
        public int? VaalBaseRow { get; init; }

        /// <summary>An Awakened row (its SkillGems RegularVariant names the ordinary gem it upgrades); its name starts
        /// with "Awakened ". 3.29 keeps the rows but disables the ordinary awakened supports for normal play.</summary>
        public bool IsAwakened { get; init; }

        /// <summary>Carries the GemTags "exceptional" tag: the Greater supports, the Pacts and Awakened
        /// Empower/Enhance/Enlighten.</summary>
        public bool IsExceptional { get; init; }

        /// <summary>SkillGems MtxSlotTypes: the MicrotransactionSkillGemEffectSlotTypes rows its Cosmetics tab skill slots
        /// take (0 the skill's effect, 1 a totem skin).</summary>
        public IReadOnlyList<int> MtxSlotTypes { get; init; } = [];

        /// <summary>SkillGems StrengthRequirementPercent: the strength share of the gem's attribute requirement
        /// (SkillCatalog.GemAttributeRequirement), 0 for a pure dexterity or intelligence gem.</summary>
        public int StrengthPercent { get; init; }

        /// <summary>SkillGems DexterityRequirementPercent (<see cref="StrengthPercent"/>).</summary>
        public int DexterityPercent { get; init; }

        /// <summary>SkillGems IntelligenceRequirementPercent (<see cref="StrengthPercent"/>).</summary>
        public int IntelligencePercent { get; init; }

        public int MaxLevel => Thresholds.Count;

        /// <summary>The level as the client derives it (0x1424763d0): the levels whose threshold the experience reaches, up
        /// to the cap. Experience -1 is the cap + 1 (0x1424755d0; a guess: the corrupted gems over their cap).</summary>
        public int Level(int experience) => experience == -1 ? MaxLevel + 1 : Thresholds.Count(t => t <= experience);

        /// <summary>The experience a gem of this level starts with (the level clamped to 1 … the cap).</summary>
        public int ExperienceFor(int level) => Thresholds.Count == 0 ? 0 : Thresholds[Math.Clamp(level, 1, MaxLevel) - 1];

        /// <summary>The variant the client uses: an index outside the list is the normal gem (0x142476520 resets it).</summary>
        public GemVariant Variant(int index) => index > 0 && index < Variants.Count ? Variants[index] : Variants[0];
    }

    /// <summary>The quest items: every type with a Quest component (QuestItems, Agents/docs/protocol/12-quests.md §5).</summary>
    public IReadOnlyList<BaseType> QuestItemTypes => CurrentSnapshot().QuestTypes;

    /// <summary>The gems a shop sells of one colour, active or support: creatable, writable, dropping (DropLevel above 0),
    /// not Vaal or awakened, one per name, by drop level then name.</summary>
    public IReadOnlyList<BaseType> ShopGems(int colour, bool support) =>
        [.. CurrentSnapshot().Rows.Where(t => t.Supported && t.DropLevel > 0 && !t.Name.Contains("Playtest") && !t.Id.Contains("Royale")
                && !IsLegacyGemTwin(t.Id)
                && Gem(t) is { } g && g.Colour == colour && g.IsSupport == support && !g.IsVaalOrAwakened && g.Variants is [{ Creatable: true }, ..])
            .DistinctBy(t => t.Name).OrderBy(t => t.DropLevel).ThenBy(t => t.Name)];

    /// <summary>Same-name legacy gem rows: they differ in progression/pricing and are absent from the official vendor capture,
    /// so a list of gems by name keeps the other row.</summary>
    public static bool IsLegacyGemTwin(string id) => id is "Metadata/Items/Gems/SkillGemNewPhaseRun"
        or "Metadata/Items/Gems/SkillGemNewArcticArmour" or "Metadata/Items/Gems/SkillGemConvocation";

    /// <summary>The local full gem shop: every writable, creatable variant, including transfigured and Vaal gems.
    /// Keep the catalog's creatability checks: placeholder and unsupported awakened rows are not safe to create.
    /// <paramref name="ordinaryOnly"/> leaves the Awakened and Exceptional tabs' gems out of the colour tabs.</summary>
    public IReadOnlyList<(BaseType Type, GemVariant Variant)> FullShopGems(int colour, bool support, bool ordinaryOnly = false) =>
        [.. CurrentSnapshot().Rows.Where(t => t.Supported && t.DropLevel > 0 && !t.Name.Contains("Playtest")
                && Gem(t) is { } g && g.Colour == colour && g.IsSupport == support
                && (!ordinaryOnly || !g.IsAwakened && !g.IsExceptional))
            .SelectMany(t => Gem(t)!.Variants.Where(v => v.Creatable).Select(v => (Type: t, Variant: v)))
            .OrderBy(x => x.Type.DropLevel).ThenBy(x => x.Variant.Name)];

    /// <summary>The Awakened tab: every writable Awakened gem. Its rows are creatable only for the exceptional
    /// supports in ordinary play, but the local development shop restores the whole 3.29 table.</summary>
    public IReadOnlyList<(BaseType Type, GemVariant Variant)> AwakenedShopGems() =>
        [.. CurrentSnapshot().Rows.Where(t => t.Supported && t.DropLevel > 0 && !t.Name.Contains("Playtest")
                && Gem(t) is { IsAwakened: true })
            .SelectMany(t => Gem(t)!.Variants.Where(v => v.Effect >= 0).Select(v => (Type: t, Variant: v)))
            .OrderBy(x => x.Type.DropLevel).ThenBy(x => x.Variant.Name)];

    /// <summary>The Exceptional tab: the exceptional gems that are not Awakened (the Greater supports and Pacts).</summary>
    public IReadOnlyList<(BaseType Type, GemVariant Variant)> ExceptionalShopGems() =>
        [.. CurrentSnapshot().Rows.Where(t => t.Supported && t.DropLevel > 0 && !t.Name.Contains("Playtest")
                && Gem(t) is { IsExceptional: true, IsAwakened: false })
            .SelectMany(t => Gem(t)!.Variants.Where(v => v.Effect >= 0).Select(v => (Type: t, Variant: v)))
            .OrderBy(x => x.Type.DropLevel).ThenBy(x => x.Variant.Name)];

    /// <summary>A base type's gem (its SkillGems row), or null for items that are not gems.</summary>
    public GemType? Gem(BaseType t) => CurrentSnapshot().Gems.GetValueOrDefault(t.Row);

    /// <summary>The GrantedEffects rows a gem item grants as skills: its variant's effect and, for a Vaal gem, the base
    /// skill. Only active effects enter the Actor: a support can grant an active companion, but its support effect
    /// crashes the Actor skill reader at 0x141eee1ba.</summary>
    public IEnumerable<int> GemEffects(Item gem)
    {
        if (ByHash(gem.TypeHash) is not { } t || Gem(t) is not { } g || g.Variants.Count == 0) yield break;
        var v = g.Variant(gem.GemVariant);
        if (_activeGemEffects.Contains(v.Effect)) yield return v.Effect;
        if (_activeGemEffects.Contains(v.Effect2)) yield return v.Effect2;
    }

    // Hybrid gems such as Automation carry an active effect and a support effect.
    // The Actor skill constructor dereferences ActiveSkill (+0x63) even for a secondary effect.
    static HashSet<int> LoadActiveGemEffects(string folder)
    {
        if (!ClientTables.Has("GrantedEffects")) return [];
        var doc = ClientTables.Table("GrantedEffects");
        return doc.Select((row, i) => (Row: row, Index: i))
            .Where(r => !r.Row.Bool("IsSupport") && !r.Row.IsNull("ActiveSkill"))
            .Select(r => r.Index).ToHashSet();
    }

    /// <summary>A gem item's level from its experience (<see cref="GemType.Level"/>), 1 for an unknown gem type.</summary>
    public int GemLevel(Item gem) => ByHash(gem.TypeHash) is { } t && Gem(t) is { } g ? g.Level(gem.GemExperience) : 1;

    /// <summary>A gem item's name: its variant's ("Ice Nova of Frostbolts"), else the type's.</summary>
    public string GemName(Item gem) => ByHash(gem.TypeHash) is not { } t ? "?"
        : Gem(t) is { Variants.Count: > 0 } g ? g.Variant(gem.GemVariant).Name : t.Name;

    /// <summary>A creatable gem by name, its type's or a variant's ("Ice Nova of Frostbolts", "Vaal Ice Nova of
    /// Frostbolts"), case-insensitive: an exact name first, then the first that contains it.</summary>
    public (BaseType Type, GemVariant Variant)? FindGem(string name)
    {
        var snap = CurrentSnapshot();
        var all = snap.Rows.Select(t => (Type: t, Gem: snap.Gems.GetValueOrDefault(t.Row))).Where(x => x.Gem is not null)
            .SelectMany(x => x.Gem!.Variants.Where(v => v.Creatable).Select(v => (x.Type, Variant: v))).ToList();
        foreach (var match in (Func<string, bool>[])[n => n.Equals(name, StringComparison.OrdinalIgnoreCase),
            n => n.Contains(name, StringComparison.OrdinalIgnoreCase)])
            foreach (var hit in all)
                if (match(hit.Variant.Name)) return hit;
        return null;
    }

    /// <summary>The shield's base block percentage from ShieldTypes.dat (0 for non-shields).</summary>
    public int ShieldBlock(BaseType t) => CurrentSnapshot().ShieldBlocks.GetValueOrDefault(t.Row);

    private static Dictionary<int, int> LoadShieldBlocks(string folder)
    {
        var result = new Dictionary<int, int>();
        if (!ClientTables.Has("ShieldTypes")) return result;
        var d = ClientTables.Table("ShieldTypes");
        foreach (var r in d)
            if (r.IntOrNull("BaseItemTypesKey") is int b &&
                r.IntOrNull("Block") is int block)
                result.TryAdd(b, block);
        return result;
    }

    /// <summary>A base's defence range from ArmourTypes.dat (the values the client interpolates with the item's base
    /// percentile). Body armour, helmets, gloves, boots and shields have them; most other bases are zero.</summary>
    public readonly record struct BaseDefences(int ArmourMin, int ArmourMax, int EvasionMin, int EvasionMax,
        int EnergyShieldMin = 0, int EnergyShieldMax = 0, bool HasAdditionalVariableRange = false,
        int WardMin = 0, int WardMax = 0)
    {
        /// <summary>Sacred Orb eligibility includes Ward and the native table's fifth, currently unnamed range.
        /// Ward has its own pool calculation; the unnamed range only affects reroll eligibility.</summary>
        public bool HasVariableRange => ArmourMin != ArmourMax || EvasionMin != EvasionMax
            || EnergyShieldMin != EnergyShieldMax || WardMin != WardMax || HasAdditionalVariableRange;

        /// <summary>Native 3.29.3c base getters (0x1424b6360/910/990): one shared roll over 31,
        /// rounded halfway up before local modifiers. Wire 32 is the special minimum-base state.</summary>
        public (int Armour, int Evasion, int EnergyShield) AtRoll(byte roll)
        {
            if (roll > Item.SpecialDefenceBaseRoll)
                throw new ArgumentOutOfRangeException(nameof(roll), roll, "Defence base roll must be 0..32.");
            int effective = roll == Item.SpecialDefenceBaseRoll ? 0 : roll;
            // Native table bounds are nonnegative integers; +15 implements nearest rounding over odd denominator 31.
            int At(int minimum, int maximum) => (int)(minimum + (((long)maximum - minimum) * effective + 15) / 31);
            return (At(ArmourMin, ArmourMax), At(EvasionMin, EvasionMax), At(EnergyShieldMin, EnergyShieldMax));
        }
    }

    /// <summary>The base defence range of an item type, or null when it has no armour row.</summary>
    public BaseDefences? Defences(BaseType t) => CurrentSnapshot().Defences.TryGetValue(t.Row, out var d) ? d : null;

    private static Dictionary<int, BaseDefences> LoadDefences(string folder)
    {
        var result = new Dictionary<int, BaseDefences>();
        if (!ClientTables.Has("ArmourTypes")) return result;
        var d = ClientTables.Table("ArmourTypes");
        foreach (var r in d)
        {
            if (r.IntOrNull("BaseItemTypesKey") is not int key) continue;
            bool Variable(string min, string max) => r.Has(min) && r.Has(max) && r.Int(min) != r.Int(max);
            result[(int)Math.Max(0, key)] = new BaseDefences(
                r.Int("ArmourMin"), r.Int("ArmourMax"),
                r.Int("EvasionMin"), r.Int("EvasionMax"),
                r.Has("EnergyShieldMin") ? r.Int("EnergyShieldMin") : 0,
                r.Has("EnergyShieldMax") ? r.Int("EnergyShieldMax") : 0,
                Variable("WardMin", "WardMax") || Variable("__col10", "__col11"),
                r.Has("WardMin") ? r.Int("WardMin") : 0,
                r.Has("WardMax") ? r.Int("WardMax") : 0);
        }
        return result;
    }

    /// <summary>The weapon's base critical strike chance (permyriad: 500 = 5%) from WeaponTypes.dat.</summary>
    public int WeaponCritical(BaseType t) => CurrentSnapshot().WeaponCrits.GetValueOrDefault(t.Row);

    private static Dictionary<int, int> LoadWeaponCrits(string folder)
    {
        var result = new Dictionary<int, int>();
        if (!ClientTables.Has("WeaponTypes")) return result;
        var d = ClientTables.Table("WeaponTypes");
        foreach (var r in d)
            if (r.IntOrNull("BaseItemTypesKey") is int b &&
                r.IntOrNull("Critical") is int crit)
                result.TryAdd(b, crit);
        return result;
    }

    /// <summary>A life or mana flask's use (Flasks.dat and ComponentCharges), or null for other types, utility flasks
    /// included.</summary>
    public Flasks.Flask? FlaskOf(BaseType t) => CurrentSnapshot().Flasks.GetValueOrDefault(t.Row);

    /// <summary>A utility flask's use (<see cref="UtilityFlasks"/>), or null for other types.</summary>
    public UtilityFlasks.Utility? UtilityFlaskOf(BaseType t) => CurrentSnapshot().UtilityFlasks.GetValueOrDefault(t.Row);

    /// <summary>The BuffDefinitions row of each "during effect" suffix buff (<see cref="UtilityFlasks.SuffixBuffRows"/>),
    /// by the character stat it grants: the flask_bonus_* rows, read from the tables once at load.</summary>
    public IReadOnlyDictionary<uint, ushort> SuffixBuffRows => _suffixBuffRows;

    private readonly Dictionary<uint, ushort> _suffixBuffRows;

    private readonly Tinctures.Catalog _tinctures;

    /// <summary>A tincture's native timing and buff definition (<see cref="Tinctures"/>), or null for other types.</summary>
    public Tinctures.Definition? TinctureOf(BaseType t) => CurrentSnapshot().Tinctures.GetValueOrDefault(t.Row);

    /// <summary>True for the native 3.25+ tincture bases in Tinctures.dat (excluding legacy 3.23 empty-implicit rows).</summary>
    public bool IsNativeTincture(BaseType t) => CurrentSnapshot().NativeTinctureRows.Contains(t.Row);

    /// <summary>Shared tincture BuffDefinitions rows (Mana Burn, Weeping Wounds, parent and unique tincture buffs).</summary>
    public Tinctures.BuffRows TinctureBuffs => _tinctures.Buffs;

    private readonly UtilityFlasks.ExtraBuff? _onslaught;

    /// <summary>The Onslaught buff with the player's values, as the Silver Flask grants it (the only flask extra buff);
    /// null without the tables.</summary>
    public UtilityFlasks.ExtraBuff? Onslaught => _onslaught;

    /// <summary>Any flask's charges (life, mana or utility, usable or not), for refills; null for other types.</summary>
    public Flasks.Flask? FlaskChargesOf(BaseType t) => FlaskOf(t) ?? UtilityFlaskOf(t)?.Charges;

    private static Dictionary<int, Flasks.Flask> LoadFlasks(string folder, IReadOnlyList<BaseType> rows, bool hardMode)
    {
        var result = new Dictionary<int, Flasks.Flask>();
        if (!ClientTables.Has("Flasks") || !ClientTables.Has("ComponentCharges")) return result;
        var perUse = new Dictionary<string, (int Max, int PerCharge)>();
        var c = ClientTables.Table("ComponentCharges");
        foreach (var r in c)
            perUse.TryAdd(r.Text("BaseItemTypesKey") ?? "", (r.Int("MaxCharges"), r.Int("PerCharge")));
        var f = ClientTables.Table("Flasks");
        foreach (var r in f)
            if (r.IntOrNull("BaseItemTypesKey") is int b && b < rows.Count &&
                perUse.TryGetValue(rows[b].Id, out var use) &&
                (r.Int("LifePerUse"), r.Int("ManaPerUse")) is var (life, mana) && life + mana > 0)
                // RecoveryTime is in tenths of a second (Small Life Flask: 30, 3 s).
                result.TryAdd(b, new(life, mana,
                    r.Int(hardMode && !r.IsNull("RecoveryTime2") ? "RecoveryTime2" : "RecoveryTime") / 10.0,
                    use.PerCharge, use.Max));
        return result;
    }

    // Not creatable: the "[DNT]" placeholder variants, the "[UNUSED] …", "[DNT] …" and "WIP …" gem rows, the awakened
    // supports other than Empower, Enhance and Enlighten (disabled since 3.28; theirs is GemProgressionExceptionalPlus),
    // and a Vaal variant whose base skill is only a placeholder's. A Vaal variant is named "Vaal " + its base variant.
    private static Dictionary<int, GemType> LoadGems(string folder, bool hardMode)
    {
        var result = new Dictionary<int, GemType>();
        string[] needed = ["SkillGems", "GemEffects", "BaseItemTypes", "ItemExperiencePerLevel", "ItemExperienceTypes"];
        if (needed.Any(n => !ClientTables.Has(n))) return result;
        var g = ClientTables.Table("SkillGems");
        var e = ClientTables.Table("GemEffects");
        var b = ClientTables.Table("BaseItemTypes");
        var x = ClientTables.Table("ItemExperiencePerLevel");
        var xt = ClientTables.Table("ItemExperienceTypes");
        // Optional: GemTags' row index for "exceptional" (the Greater supports, Pacts and Awakened exceptional supports).
        bool hasGemTags = ClientTables.Has("GemTags");
        var exceptionalTags = new HashSet<int>();
        if (hasGemTags)
        {
            var tags = ClientTables.Table("GemTags");
            int tagRow = 0;
            foreach (var tag in tags)
            {
                if (tag.TextOrNull("Id") == "exceptional") exceptionalTags.Add(tagRow);
                tagRow++;
            }
        }
        static int Row(ClientRow r, string name) => r.IntOrNull(name) ?? -1;
        // Null or absent means no alternate; row zero remains a real effect, and must not be treated as missing.
        int Effect(ClientRow r, string name) => hardMode && Row(r, name + "Hardmode") is int alternate and >= 0
            ? alternate : Row(r, name);
        var thresholds = x.GroupBy(r => Row(r, "ItemExperienceType")).ToDictionary(t => t.Key,
            t => (IReadOnlyList<int>)[.. t.OrderBy(r => Row(r, "ItemCurrentLevel")).Select(r => Row(r, "Experience"))]);
        var effects = e;
        string Name(int row) => effects[row].Text("Name") ?? "";
        static IEnumerable<(int Row, int Index)> Variants(ClientRow r) => r.Ints("GemVariants").Select((v, i) => (v, i));
        // A regular skill's GrantedEffects row → its variant's name, for the Vaal variants that grant it as their base.
        var regular = new Dictionary<int, string>();
        var rows = new List<(int BaseRow, ClientRow Row, string BaseName)>();
        foreach (var r in g)
        {
            int baseRow = Row(r, "BaseItemTypesKey");
            if (baseRow < 0) continue;
            string baseName = b[baseRow].Text("Name") ?? "";
            rows.Add((baseRow, r, baseName));
            if (r.Bool("IsVaalVariant") || baseName.StartsWith('[')) continue;
            foreach (var (v, i) in Variants(r))
                if (Effect(effects[v], "GrantedEffect") is int ge and >= 0 && !Name(v).StartsWith("[DNT]"))
                    regular.TryAdd(ge, i == 0 ? baseName : Name(v));
        }
        foreach (var (baseRow, r, baseName) in rows)
        {
            bool vaal = r.Bool("IsVaalVariant");
            int expType = Row(r, "ItemExperienceType");
            // RegularVariant links an upgrade to the gem it upgrades; its experience type tells which kind it is:
            // GemProgressionN an ordinary gem, GemProgressionExceptional[Plus] an exceptional support, and
            // GemProgressionPlusN an ordinary Awakened support, which 3.29 disables for normal play (not created).
            string expId = expType >= 0 && expType < xt.Count ? xt[expType].Text("Id") ?? "" : "";
            bool upgrade = Row(r, "RegularVariant") >= 0;
            bool ordinaryUpgrade = upgrade && expId.Length > "GemProgression".Length
                && expId.StartsWith("GemProgression", StringComparison.Ordinal) && char.IsAsciiDigit(expId["GemProgression".Length]);
            bool awakened = upgrade && expId.StartsWith("GemProgressionPlus", StringComparison.Ordinal);
            bool rowCreatable = !baseName.StartsWith('[') && !baseName.StartsWith("WIP") && !awakened;
            bool exceptional = false;
            var variants = new List<GemVariant>();
            foreach (var (v, i) in Variants(r))
            {
                int effect = Effect(effects[v], "GrantedEffect"), effect2 = Effect(effects[v], "GrantedEffect2");
                string name = i == 0 ? baseName : Name(v);
                bool creatable = rowCreatable && !name.StartsWith("[DNT]");
                if (vaal && effect2 >= 0)
                {
                    creatable &= regular.TryGetValue(effect2, out var baseSkill);
                    if (i > 0 && baseSkill is not null) name = "Vaal " + baseSkill;
                }
                exceptional |= hasGemTags && effects[v].Ints("GemTags").Any(exceptionalTags.Contains);
                variants.Add(new GemVariant(i, name, effect, effect2, creatable)
                {
                    ConsumedModRow = effects[v].IntOrNull("Consumed_ModsKey"),
                });
            }
            bool exceptionalFallback = expId is "GemProgressionExceptional" or "GemProgressionExceptionalPlus";
            result.TryAdd(baseRow, new GemType(baseRow, r.Bool("IsSupport"), variants,
                thresholds.GetValueOrDefault(expType) ?? [])
            {
                Colour = Row(r, "GemColour"), IsVaal = vaal, IsVaalOrAwakened = vaal || (upgrade && !ordinaryUpgrade),
                VaalBaseRow = r.IntOrNull("VaalVariant_BaseItemTypesKey"),
                IsAwakened = baseName.StartsWith("Awakened ", StringComparison.Ordinal),
                IsExceptional = exceptionalTags.Count > 0 ? exceptional : exceptionalFallback,
                MtxSlotTypes = [.. r.Ints("MtxSlotTypes")],
                StrengthPercent = Row(r, "StrengthRequirementPercent"), DexterityPercent = Row(r, "DexterityRequirementPercent"),
                IntelligencePercent = Row(r, "IntelligenceRequirementPercent"),
            });
        }
        return result;
    }

    /// <summary>Two linked sockets for a type with a Sockets component: 3.29 white by default, each with the item-level
    /// chance to roll a colour proportional to its attribute requirements (ComponentAttributeRequirements:
    /// strength red, dexterity green, intelligence blue; SocketColours); no sockets for other types.
    /// <paramref name="noWhite"/> is the hidden 3.29 property that forbids white sockets.</summary>
    public (IReadOnlyList<ItemSocket> Sockets, IReadOnlyList<byte>? Links) DefaultSockets(
        BaseType t, int itemLevel = 1, int quality = 0, Random? random = null, bool noWhite = false)
    {
        if (!t.Components.Contains("Sockets")) return ([], null);
        if (ResonatorSockets(t) > 0) return (ResonatorSocketList(t), null);
        if (t.Id == AbyssJewels.StygianVise) return ([new(SocketColour.Abyss)], null);
        // 3.29: sockets are white by default; each has a chance to roll its attribute colour that rises with item level
        // (SocketColours). Both sockets of a new item still start linked.
        var requirements = Requirements(t);
        random ??= Random.Shared;
        if (t.HasOneSocket) return ([new(SocketColours.Roll(requirements, itemLevel, quality, random, noWhite: noWhite))], [1]);
        return ([new(SocketColours.Roll(requirements, itemLevel, quality, random, noWhite: noWhite)),
                 new(SocketColours.Roll(requirements, itemLevel, quality, random, noWhite: noWhite))], [2]);
    }

    // Relative weights for natural equipment drops. The class and item level bound the roll.
    static readonly (int Level, int Weight, int FourSocketWeight)[] DropSocketCounts =
        [(1, 50, 100), (1, 120, 90), (2, 100, 80), (25, 30, 30), (35, 5, 0), (50, 1, 0)];

    // Retail-shaped maximum link group weights across 1..6 sockets (at drop_socket_link_scale = 1.0):
    // 2S: ~47% 2L; 3S: ~21% 3L; 4S: ~8.2% 4L; 5S: ~0.81% 5L; 6S: ~0.09% 6L.
    static readonly double[] LinkGroupWeights = [0, 38.0, 34.0, 19.0, 8.1, 0.81, 0.09];

    // Precomputed link partitions indexed by [socketCount][maxLinkGroup] -> array of layouts (each layout sums to socketCount).
    static readonly byte[][][][] LinkPartitions = BuildLinkPartitions();

    static byte[][][][] BuildLinkPartitions()
    {
        var table = new byte[SocketLayout.MaximumSockets + 1][][][];
        for (int count = 1; count <= SocketLayout.MaximumSockets; count++)
        {
            var byMax = new List<byte[]>[count + 1];
            for (int m = 1; m <= count; m++) byMax[m] = [];
            int masks = 1 << (count - 1);
            for (int mask = 0; mask < masks; mask++)
            {
                var groups = new List<byte>(count) { 1 };
                for (int edge = 0; edge < count - 1; edge++)
                    if ((mask & (1 << edge)) != 0) groups[^1]++;
                    else groups.Add(1);
                byte maxGroup = 1;
                foreach (byte g in groups) if (g > maxGroup) maxGroup = g;
                byMax[maxGroup].Add(groups.ToArray());
            }
            table[count] = new byte[count + 1][][];
            for (int m = 1; m <= count; m++) table[count][m] = byMax[m].ToArray();
        }
        return table;
    }

    /// <summary>Roll retail-shaped link groups for <paramref name="socketCount"/> sockets, scaled smoothly by
    /// <c>drop_socket_link_scale</c> (1.0 = retail parity; 0 = unlinked; &gt;1 = more linked).</summary>
    public static IReadOnlyList<byte> RollSocketLinks(int socketCount, Random random, double? linkScale = null)
    {
        if (socketCount <= 0) return [];
        if (socketCount == 1) return [1];
        int capped = Math.Min(socketCount, SocketLayout.MaximumSockets);
        double scale = linkScale is double s && double.IsFinite(s)
            ? Math.Max(0, s)
            : SystemSettings.Default.DropSocketLinkScale;
        double total = 0;
        Span<double> weights = stackalloc double[capped + 1];
        for (int m = 1; m <= capped; m++)
        {
            double w = m == 1 ? LinkGroupWeights[1]
                : LinkGroupWeights[m] * Math.Min(1e9, Math.Pow(scale, m - 1));
            weights[m] = w;
            total += w;
        }
        int chosenMax = 1;
        if (total > 0)
        {
            double roll = random.NextDouble() * total;
            for (int m = 1; m <= capped; m++)
            {
                roll -= weights[m];
                if (roll < 0) { chosenMax = m; break; }
                chosenMax = m;
            }
        }
        var layouts = LinkPartitions[capped][chosenMax];
        return layouts[random.Next(layouts.Length)];
    }

    public (IReadOnlyList<ItemSocket> Sockets, IReadOnlyList<byte>? Links) DropSockets(BaseType type, int level, Random random) =>
        DropSockets(type, level, random, quality: 0, noWhite: false);

    public (IReadOnlyList<ItemSocket> Sockets, IReadOnlyList<byte>? Links) DropSockets(BaseType type, int level, Random random,
        byte quality, bool noWhite) =>
        DropSockets(type, level, random, quality, noWhite, ignoreLevelSocketLimit: false);

    public (IReadOnlyList<ItemSocket> Sockets, IReadOnlyList<byte>? Links) DropSockets(BaseType type, int level, Random random,
        byte quality, bool noWhite, bool ignoreLevelSocketLimit)
    {
        if (!type.Components.Contains("Sockets") || ResonatorSockets(type) > 0 || type.Id == AbyssJewels.StygianVise || type.HasOneSocket)
            return DefaultSockets(type, level, quality, random, noWhite);
        int capacity = Math.Min(SystemSettings.Default.SocketMax(type.Class), DropSocketCounts.Length);
        int total = 0, maximum = 0;
        while (maximum < capacity && (ignoreLevelSocketLimit || DropSocketCounts[maximum].Level <= level))
        {
            var entry = DropSocketCounts[maximum++];
            total += capacity == 4 ? entry.FourSocketWeight : entry.Weight;
        }
        if (total == 0) return ([], null);
        int roll = random.Next(total), count = 0;
        do
        {
            var entry = DropSocketCounts[count++];
            roll -= capacity == 4 ? entry.FourSocketWeight : entry.Weight;
        } while (roll >= 0);
        var sockets = new List<ItemSocket>(count);
        var requirements = Requirements(type);
        for (int i = 0; i < count; i++)
            sockets.Add(new(SocketColours.Roll(requirements, level, quality, random, noWhite: noWhite)));
        return (sockets, RollSocketLinks(count, random));
    }

    /// <summary>The base's attribute requirements (ComponentAttributeRequirements), zero when it has none.</summary>
    public (int Str, int Dex, int Int) Requirements(BaseType t) => CurrentSnapshot().Requirements.GetValueOrDefault(t.Id);

    private static Dictionary<string, (int, int, int)> LoadRequirements(string folder)
    {
        var result = new Dictionary<string, (int, int, int)>();
        if (!ClientTables.Has("ComponentAttributeRequirements")) return result;
        var d = ClientTables.Table("ComponentAttributeRequirements");
        foreach (var r in d)
            result[r.Text("BaseItemTypesKey") ?? ""] =
                (r.Int("ReqStr"), r.Int("ReqDex"), r.Int("ReqInt"));
        return result;
    }

    static Func<Random, int>? _defenceRollHook;

    /// <summary>For mods: a new base defence roll, 0 to <see cref="Item.MaximumDefenceBaseRoll"/> (where in the base's
    /// armour, evasion and energy shield ranges the item is), instead of the even roll: for every new armour item and a
    /// Sacred Orb's reroll. The result is kept within 0..31. Null: the game's own roll.</summary>
    public static Func<Random, int>? DefenceRollHook
    {
        get => Volatile.Read(ref _defenceRollHook);
        set => Volatile.Write(ref _defenceRollHook, value);
    }

    /// <summary>A new base defence roll, through <see cref="DefenceRollHook"/> when a mod set one.</summary>
    public static byte RollDefence(Random random)
    {
        if (Volatile.Read(ref _defenceRollHook) is { } hook)
        {
            try { return (byte)Math.Clamp(hook(random), 0, Item.MaximumDefenceBaseRoll); }
            catch (Exception ex) { Console.WriteLine($"[events] ItemCatalog.DefenceRollHook failed: {ex.Message}"); }
        }
        return (byte)random.Next(Item.MaximumDefenceBaseRoll + 1);
    }

    /// <summary>A new item: item level 1, normal, flasks full, implicits and an ordinary armour base roll. A cluster jewel
    /// gets the enchantments it is nothing without: a theme, a passive count and its jewel sockets (ClusterJewels).
    /// An explicit defence roll is used by save restoration and deterministic fixtures, without drawing a new roll.</summary>
    public static Item Create(BaseType t, IReadOnlyList<ItemSocket>? sockets = null, IReadOnlyList<byte>? links = null,
        Random? random = null, byte? defenceBaseRoll = null)
    {
        random ??= Random.Shared;
        var item = WithContract(CreateWithoutContract(t, sockets, links, random, defenceBaseRoll), t, random);
        // A Heist Blueprint with no wings crashes the client ("Heist: No wings"), so every new one gets its module's roll.
        return t.Components.Contains("HeistBlueprint") ? GameEvents.CompleteNewItem(t, item, random) : item;
    }

    /// <summary><see cref="Create"/> without a contract base's HeistContract data or a blueprint's wings, drawing no roll
    /// for them: for a caller that writes its own contract or blueprint (or adds it later with <see cref="WithContract"/>, once the item level is set).</summary>
    public static Item CreateWithoutContract(BaseType t, IReadOnlyList<ItemSocket>? sockets = null, IReadOnlyList<byte>? links = null,
        Random? random = null, byte? defenceBaseRoll = null)
    {
        random ??= Random.Shared;
        return new(t.Hash, t.Components, t.VisualIdentity)
        {
            DefenceBaseRoll = defenceBaseRoll ?? (t.Components.Contains("Armour") ? RollDefence(random) : (byte)0),
            Charges = t.MaxCharges,
            Sockets = ResonatorSockets(t) > 0 ? ResonatorSocketList(t)
                : sockets ?? (t.Id == AbyssJewels.StygianVise ? [new(SocketColour.Abyss)] : t.HasOneSocket ? [new(SocketColour.White)] : []),
            Links = ResonatorSockets(t) > 0 ? null : links ?? (t.HasOneSocket && sockets is null ? [(byte)1] : null),
            BrequelFruitLevel = t.Components.Contains("BrequelFruit") ? 1u : null,
            Mods = t.Components.Contains("Mods")
                ? [.. t.Cluster?.Roll(random) ?? [], .. (t.Implicits ?? []).Select(m => m.Roll(ModSection.Implicit, random)),
                    .. t.TalismanEnchants.Select(m => m.Roll(ModSection.Enchant, random))] : [],
        };
    }

    /// <summary>The item with its contract base's HeistContract data (Item.Payload refuses a contract without it, as a
    /// cluster jewel is nothing without its enchantments): a quest base gets its fixed contract, a regular base what
    /// GameEvents.NewItemContent rolls. Any other base comes back unchanged.</summary>
    public static Item WithContract(Item item, BaseType t, Random random)
    {
        if (t.QuestContract is not null) return WithQuestContract(t, item, random);
        if (t.ContractArea is null || GameEvents.ContentOfNewItem(t, random) is not { } content) return item;
        var data = new Dictionary<string, string>(item.ContentData ?? new Dictionary<string, string>());
        foreach (var (key, value) in content) data[key] = value;
        return item with { ContentData = data };
    }

    /// <summary>A quest contract's fixed HeistContract data: its HeistContracts AreaLevel (0: the item level), and its
    /// HeistQuestContracts row's target (HeistObjectives row), job (HeistJobs row) at JobLevel, and crew (HeistNPCs rows).</summary>
    public sealed record QuestContractData(byte AreaLevel, byte Objective, byte Job, byte JobLevel, IReadOnlyList<byte> Crew);

    /// <summary>QuestContractData by BaseItemTypes row, for each HeistContracts row a HeistQuestContracts row names (the
    /// rogues' repeatable quest contracts, which the six unique contracts use: Vengeful Contract is "Defeat the Vox
    /// Twins", Lockpicking 5, crew Kurai).</summary>
    static Dictionary<int, QuestContractData> QuestContracts()
    {
        var result = new Dictionary<int, QuestContractData>();
        var contracts = ClientTables.TableOrEmpty("HeistContracts");
        foreach (var q in ClientTables.TableOrEmpty("HeistQuestContracts"))
            if (q.IntOrNull("HeistContractsKey") is int c && c >= 0 && c < contracts.Count
                && contracts[c].IntOrNull("BaseItemTypesKey") is int baseRow
                && q.IntOrNull("HeistObjectivesKey") is int o and >= 0 and <= byte.MaxValue
                && q.IntOrNull("HeistJobsKey") is int j and >= 0 and <= byte.MaxValue)
                result.TryAdd(baseRow, new((byte)Math.Clamp(contracts[c].Int("AreaLevel"), 0, 255), (byte)o, (byte)j,
                    (byte)Math.Clamp(q.Int("JobLevel"), 1, 255), [.. q.Ints("HeistNPCsKey").Where(n => n is >= 0 and <= byte.MaxValue).Select(n => (byte)n)]));
        return result;
    }

    /// <summary>The item with its base's fixed quest contract in <see cref="Item.HeistContractContentKey"/> (a fresh
    /// seed; an AreaLevel of 0 takes the item level), or the item unchanged for any other base.</summary>
    public static Item WithQuestContract(BaseType t, Item item, Random random)
    {
        if (t.QuestContract is not { } q) return item;
        var w = new BlobWriter().U32((uint)random.NextInt64(1, 1L << 32))
            .U8(q.AreaLevel > 0 ? q.AreaLevel : (byte)Math.Clamp(Math.Max(item.ItemLevel, t.DropLevel), 1, 83)).U8(q.Objective).U8(1).U8((byte)q.Crew.Count)
            .U8(q.Job).U8(q.JobLevel);
        foreach (byte member in q.Crew) w.U8(member);
        var data = new Dictionary<string, string>(item.ContentData ?? new Dictionary<string, string>())
            { [Item.HeistContractContentKey] = Convert.ToHexString(w.ToArray()) };
        return item with { ContentData = data };
    }

    private static (List<BaseType>, string?) Load(string folder, ModCatalog mods)
    {
        if (!ClientTables.Has("BaseItemTypes") || !ClientTables.Has("ItemVisualIdentity")) return ([], $"the BaseItemTypes or ItemVisualIdentity client table is missing from {ClientTables.DefaultPath}");
        var components = new Dictionary<string, IReadOnlyList<string>>();
        var itemTags = new Dictionary<string, IReadOnlyList<string>>();
        var questFlags = new Dictionary<string, QuestItemFlags>();
        // client.db's item_types (data/item-types.json from scripts/re/ot_components.py --items).
        if (ClientTables.TableOrNull("item_types") is not { } itemTypes) return ([], "the item_types table is missing from client.db");
        foreach (var t in itemTypes)
        {
            string type = t.Text("type")!;
            components[type] = [.. t.Texts("components").Take(t.Int("read"))];
            if (!t.IsNull("tags")) itemTags[type] = t.Texts("tags");
            // The Quest component's flags (quest_*: a type without Quest has none).
            string? Flag(string name) => t.Has("quest_" + name) && t.TextOrNull("quest_" + name) is { Length: > 0 } f ? f : null;
            string? extra2 = Flag("extra_flag2");
            if (Flag("grant_flag") is not null || Flag("extra_flag") is not null || extra2 is not null || Flag("remove_flag") is not null || Flag("use_flag") is not null)
                questFlags[type] = new(Flag("grant_flag"), Flag("extra_flag"), Flag("remove_flag"), Flag("use_flag"), extra2);
        }
        List<ushort> visualHashes;
        var itemVisualIdentityTable = ClientTables.Table("ItemVisualIdentity");
        visualHashes = [.. itemVisualIdentityTable.Select(r => (ushort)r.Int("HASH16"))];
        var charges = new Dictionary<string, int>();
        if (ClientTables.Has("ComponentCharges"))
        {
            var componentChargesTable = ClientTables.Table("ComponentCharges");
            foreach (var r in componentChargesTable)
                charges[r.Text("BaseItemTypesKey") ?? ""] = r.Int("MaxCharges");
        }
        // CurrencyItems StackSize by BaseItemTypes row (Orb of Transmutation 40, Scroll of Wisdom 40, Portal Scroll 40 …);
        // only types with a Stack component stack.
        var stackSizes = new Dictionary<int, ushort>();
        var fullStacks = new Dictionary<int, int>();
        if (ClientTables.Has("CurrencyItems"))
        {
            var currencyItemsTable = ClientTables.Table("CurrencyItems");
            foreach (var r in currencyItemsTable)
                if (r.IntOrNull("BaseItemTypesKey") is int b && r.Int("StackSize") is > 1 and var size)
                {
                    stackSizes.TryAdd(b, (ushort)Math.Min(size, ushort.MaxValue));
                    if (r.IntOrNull("FullStack_BaseItemTypesKey") is int full) fullStacks.TryAdd(b, full);
                }
        }
        var classes = new List<string>();
        var stances = new List<byte>();
        var unmodifiableClasses = new List<bool>();
        var fracturableClasses = new List<bool>();
        var veilableClasses = new List<bool>();
        var mirrorableClasses = new List<bool>();
        var corruptibleClasses = new List<bool>();
        if (ClientTables.Has("ItemClasses"))
        {
            var itemClassesTable = ClientTables.Table("ItemClasses");
            classes = [.. itemClassesTable.Select(r => r.Text("Id") ?? "")];
            stances = [.. itemClassesTable.Select(r => r.IntOrNull("ItemStance") is int s ? (byte)s : (byte)0xff)];
            unmodifiableClasses = [.. itemClassesTable.Select(r =>
                r.BoolOrNull("Unmodifiable") == true)];
            fracturableClasses = [.. itemClassesTable.Select(r =>
                r.BoolOrNull("CanBeFractured") == true)];
            veilableClasses = [.. itemClassesTable.Select(r =>
                r.BoolOrNull("CanHaveVeiledMods") == true)];
            // __col21 is unnamed in the dat schema. Its true set is exactly the equipment classes (weapons, armour,
            // jewellery, quivers); flasks, jewels, maps and currency are false, which is the Mirror's "non-unique
            // equipment" rule from the wiki.
            mirrorableClasses = [.. itemClassesTable.Select(r =>
                r.BoolOrNull("__col21") == true)];
            corruptibleClasses = [.. itemClassesTable.Select(r =>
                r.BoolOrNull("CanBeCorrupted") == true)];
        }
        List<string> tagIds = [];
        if (ClientTables.Has("Tags"))
        {
            var tagsTable = ClientTables.Table("Tags");
            tagIds = [.. tagsTable.Select(r => r.Text("Id") ?? "")];
        }
        var fossilRows = new HashSet<int>();
        if (ClientTables.Has("DelveCraftingModifiers"))
            foreach (var r in ClientTables.Table("DelveCraftingModifiers"))
                if (r.IntOrNull("BaseItemTypesKey") is int b) fossilRows.Add(b);
        // QuestItems.dat (rows 0..52): Act 11 beacons/invitations/pinnacle keys/Atlas skill books and league quest items.
        // Skip Deepwater items here because DeepwaterProgression owns their custom inventories (rows 115/116).
        var questItemsByBaseRow = new Dictionary<int, (string? Grant, int? LeagueFlag, string? Script, int? DescriptionRow)>();
        if (ClientTables.Has("QuestItems") && ClientTables.Has("QuestFlags"))
        {
            var flagIds = ClientTables.Table("QuestFlags").Select(f => f.Text("Id") ?? "").ToList();
            foreach (var qr in ClientTables.Table("QuestItems"))
            {
                if (qr.IntOrNull("Item") is not int itemRow || itemRow < 0) continue;
                int flagRow = qr.IntOrNull("TriggeredQuestFlag") ?? -1;
                string? grant = flagRow >= 0 && flagRow < flagIds.Count && flagIds[flagRow] is { Length: > 0 } f && f != "NEVER_SET" ? f : null;
                int rawLeague = qr.IntOrNull("__col3") ?? -1;
                int? leagueFlag = rawLeague is > 0 and < 0x777 ? rawLeague : null;
                string? script = qr.TextOrNull("Script") is { Length: > 0 } sc ? sc : null;
                int? descRow = qr.IntOrNull("Description") is int dr and >= 0 ? dr : null;
                questItemsByBaseRow.TryAdd(itemRow, (grant, leagueFlag, script, descRow));
            }
        }
        var rows = new List<BaseType>();
        var clusters = ClusterJewels.Load(mods);
        var questContracts = QuestContracts();
        // HeistAreas.Contract_BaseItemTypesKey: the regular contract base each Heist area's contracts use
        var contractAreas = ClientTables.TableOrEmpty("HeistAreas").Where(a => a.IntOrNull("Contract_BaseItemTypesKey") is not null)
            .GroupBy(a => a.Int("Contract_BaseItemTypesKey")).ToDictionary(g => g.Key, g => g.First().Index);
        var baseItemTypesTable = ClientTables.Table("BaseItemTypes");
        // item_types is generated from stock object templates. A cloned or newly-appended base inherits its source's
        // (or InheritsFrom sibling's) wire components, tags, and quest flags so wire serialization matches the client.
        if (MergedContentSnapshot.Current?.Map.Tables.GetValueOrDefault("BaseItemTypes") is { } bases)
        {
            Dictionary<string, string>? sampleByInherits = null;
            foreach (var entry in bases.Entries.Values)
            {
                if (baseItemTypesTable.Row(entry.RowIndex) is not { } row || row.Text("Id") is not { Length: > 0 } target) continue;
                if (components.ContainsKey(target)) continue;
                string? source = entry.StockId;
                if (source is null || !components.ContainsKey(source))
                {
                    string? inherits = row.TextOrNull("InheritsFrom");
                    if (!string.IsNullOrEmpty(inherits))
                    {
                        if (components.ContainsKey(inherits)) source = inherits;
                        else
                        {
                            sampleByInherits ??= BuildSampleByInherits(baseItemTypesTable, components);
                            sampleByInherits.TryGetValue(inherits, out source);
                        }
                    }
                }
                if (source is not null && components.TryGetValue(source, out var inherited))
                {
                    components.TryAdd(target, inherited);
                    if (itemTags.TryGetValue(source, out var tags)) itemTags.TryAdd(target, tags);
                    if (questFlags.TryGetValue(source, out var flags)) questFlags.TryAdd(target, flags);
                }
            }
        }
        static Dictionary<string, string> BuildSampleByInherits(ClientTable table, Dictionary<string, IReadOnlyList<string>> known)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in table)
                if (r.Text("Id") is { Length: > 0 } id && known.ContainsKey(id)
                    && r.TextOrNull("InheritsFrom") is { Length: > 0 } inh)
                    map.TryAdd(inh, id);
            return map;
        }
        {
            foreach (var r in baseItemTypesTable)
            {
                string id = r.Text("Id") ?? "";
                string name = r.Text("Name") ?? "";
                var itemComponents = components.GetValueOrDefault(id) ?? [];
                int visual = r.Int("ItemVisualIdentity");
                var quest = questFlags.GetValueOrDefault(id);
                if (questItemsByBaseRow.TryGetValue(rows.Count, out var qi))
                {
                    // Client 0x1424fbd20 overrides BaseItemTypes.InheritsFrom to AbstractUsableQuestItem for every
                    // QuestItems.dat row with a non-empty Script (9 AtlasSkillBook* + Sentinel/Controller), adding
                    // Usable and Stack (u16 stack count on the wire; omitting Stack causes Buffer Underflow).
                    if (qi.Script is not null && (!itemComponents.Contains("Usable") || !itemComponents.Contains("Stack")))
                    {
                        var merged = new List<string>(itemComponents);
                        if (!merged.Contains("Usable")) merged.Add("Usable");
                        if (!merged.Contains("Stack")) merged.Add("Stack");
                        itemComponents = merged;
                    }
                    if (!id.Contains("/Deepwater/", StringComparison.OrdinalIgnoreCase)
                        && (qi.Grant is not null || qi.LeagueFlag is not null || qi.Script is not null))
                    {
                        quest = quest is null
                            ? new QuestItemFlags(qi.Grant, null, null, null, null, qi.LeagueFlag, qi.Script, qi.DescriptionRow)
                            : quest with
                            {
                                Grant = quest.Grant ?? qi.Grant,
                                LeagueFlag = quest.LeagueFlag ?? qi.LeagueFlag,
                                Script = quest.Script ?? qi.Script,
                                DescriptionRow = quest.DescriptionRow ?? qi.DescriptionRow,
                            };
                    }
                }
                rows.Add(new BaseType(rows.Count, id, name, r.UInt("HASH32"),
                    (byte)r.Int("Width"), (byte)r.Int("Height"),
                    visual >= 0 && visual < visualHashes.Count ? visualHashes[visual] : (ushort)0,
                    itemComponents, charges.GetValueOrDefault(id),
                    r.IntOrNull("ItemClassesKey") is int c && c < classes.Count ? classes[c] : "",
                    // the row's own ItemStance, else its class's (ItemStances: Wand = 2)
                    r.IntOrNull("ItemStance") is int st ? (byte)st
                        : r.IntOrNull("ItemClassesKey") is int c2 && c2 < stances.Count ? stances[c2] : (byte)0xff,
                    r.Int("DropLevel"),
                    itemComponents.Contains("Stack") ? stackSizes.GetValueOrDefault(rows.Count, (ushort)1) : (ushort)1,
                    fullStacks.GetValueOrDefault(rows.Count, -1),
                    // Implicit_ModsKeys: Mods.dat rows every item of the type has (Driftwood Wand: 8-12% increased Spell Damage)
                    [.. r.Ints("Implicit_ModsKeys").Select(mods.Row).OfType<ModCatalog.Mod>()])
                {
                    Tags = new HashSet<string>([.. itemTags.GetValueOrDefault(id) ?? [],
                        .. r.Ints("TagsKeys").Where(k => k < tagIds.Count).Select(k => tagIds[k])]),
                    ModDomain = r.Int("ModDomain"),
                    Cluster = clusters.GetValueOrDefault(rows.Count),
                    QuestContract = questContracts.GetValueOrDefault(rows.Count),
                    ContractArea = contractAreas.TryGetValue(rows.Count, out int contractArea) ? contractArea : null,
                    TalismanEnchants = r.Has("TalismanEnchants")
                        ? [.. r.Ints("TalismanEnchants").Select(mods.Row).OfType<ModCatalog.Mod>()] : [],
                    GroundSize = r.IntOrNull("SizeOnGround") is int ground ? (byte)ground : (byte)1,
                    Quest = quest,
                    IgnoreQuantBonus = r.BoolOrNull("IgnoreQuantBonus") == true,
                    ClassRow = r.IntOrNull("ItemClassesKey") is int cr ? cr : -1,
                    Unmodifiable = r.BoolOrNull("Unmodifiable") == true ||
                        r.IntOrNull("ItemClassesKey") is int uc &&
                        uc >= 0 && uc < unmodifiableClasses.Count && unmodifiableClasses[uc],
                    CanBeFractured = r.IntOrNull("ItemClassesKey") is int fc &&
                        fc >= 0 && fc < fracturableClasses.Count && fracturableClasses[fc],
                    CanHaveVeiledMods = r.IntOrNull("ItemClassesKey") is int vc &&
                        vc >= 0 && vc < veilableClasses.Count && veilableClasses[vc],
                    CanBeMirrored = r.IntOrNull("ItemClassesKey") is int mc &&
                        mc >= 0 && mc < mirrorableClasses.Count && mirrorableClasses[mc],
                    CanBeCorrupted = r.IntOrNull("ItemClassesKey") is int cc &&
                        cc >= 0 && cc < corruptibleClasses.Count && corruptibleClasses[cc],
                    IsFossil = name.Length > 0 && fossilRows.Contains(rows.Count),
                    FragmentBaseItemTypesRow = r.IntOrNull("FragmentBaseItemTypesKey"),
                });
            }
        }
        return (rows, null);
    }
}

/// <summary>A quest item's Quest component (its .it file or QuestItems.dat; Agents/docs/protocol/12-quests.md §5):
/// <see cref="Grant"/> is held while the item is carried, <see cref="Extra"/> and <see cref="Extra2"/> are set when it is
/// first picked up, <see cref="Remove"/> (or <see cref="LeagueFlag"/> for QuestItems.dat rows) takes the item away once set
/// (and stops it dropping again), <see cref="Use"/> is set by using it (the quest books, whose static rewards
/// QuestStaticRewards keys by that flag), and <see cref="Script"/>/<see cref="DescriptionRow"/> carry QuestItems.dat metadata.</summary>
public sealed record QuestItemFlags(string? Grant, string? Extra, string? Remove, string? Use, string? Extra2 = null,
    int? LeagueFlag = null, string? Script = null, int? DescriptionRow = null);
