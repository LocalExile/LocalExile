using System.Collections.Immutable;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;


/// <summary>
/// Every microtransaction in the game, owned by every account: one 0x1f4 record per <c>MtxTypes</c> row the client can
/// resolve, which the client's Microtransactions panel (N) and the store's ALREADY OWNED marks read
/// (23-microtransactions.md). A record's <c>MtxTypeHash</c> is the row's HASH32 and its <c>Id</c> the row index + 1,
/// unique per record as the client's model needs. The panel looks each hash up in <c>MTXTypeGameSpecific.dat</c>
/// (0x1408e1550 → 0x142228b00), and a hash that is not there leaves a null the row build faults on (live 2026-10-23:
/// all 8411 MtxTypes rows crashed the client; 690 of them have no MtxTypeGameSpecific row), so only rows with one are
/// sent. Names stay empty: the client names a record from its catalogue.
/// Game data, loaded when the catalog is made; without the client tables the list is empty.
/// </summary>
public sealed class MtxCatalog
{
    sealed record RegisteredOverlay(long Id, string Owner, InstanceMicrotransactions.Record Record);
    sealed record Snapshot(IReadOnlyList<InstanceMicrotransactions.Record> Owned,
        Dictionary<uint, InstanceMicrotransactions.Record> ById,
        Dictionary<uint, InstanceMicrotransactions.Record> ByHash,
        long OverlayRevision);

    sealed class OverlayUndo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }

    static ImmutableArray<RegisteredOverlay> _sharedOverlays = [];
    static long _sharedNextId;
    static long _sharedRevision;

    /// <summary>Advances whenever runtime <see cref="MtxCatalog"/> overlays change.</summary>
    public static long OverlayRevision => Volatile.Read(ref _sharedRevision);

    /// <summary>Registers a runtime cosmetic record preserved across catalog reloads and automatically removed when
    /// disposed or when <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable RegisterOverlay(string owner, InstanceMicrotransactions.Record record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentOutOfRangeException.ThrowIfZero(record.MtxTypeHash);
        ArgumentOutOfRangeException.ThrowIfZero(record.Id);
        long id = Interlocked.Increment(ref _sharedNextId);
        ImmutableInterlocked.Update(ref _sharedOverlays, list => list.Add(new(id, owner, record)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new OverlayUndo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }

    private readonly List<InstanceMicrotransactions.Record> _stockOwned;
    private readonly Dictionary<uint, InstanceMicrotransactions.Record> _stockById;
    private readonly Dictionary<uint, InstanceMicrotransactions.Record> _stockByHash;
    private readonly Lock _snapshotLock = new();
    private Snapshot _snapshot;

    public MtxCatalog()
    {
        _stockOwned = Load();
        _stockById = _stockOwned.ToDictionary(r => r.Id);
        _stockByHash = new Dictionary<uint, InstanceMicrotransactions.Record>(_stockOwned.Count);
        foreach (var r in _stockOwned) _stockByHash.TryAdd(r.MtxTypeHash, r);
        _snapshot = new(_stockOwned, _stockById, _stockByHash, -1);
    }

    Snapshot CurrentSnapshot()
    {
        long revision = Volatile.Read(ref _sharedRevision);
        var current = Volatile.Read(ref _snapshot);
        if (current.OverlayRevision == revision) return current;
        lock (_snapshotLock)
        {
            revision = Volatile.Read(ref _sharedRevision);
            if (_snapshot.OverlayRevision == revision) return _snapshot;
            var overlays = _sharedOverlays;
            Snapshot rebuilt;
            if (overlays.IsEmpty)
            {
                rebuilt = new(_stockOwned, _stockById, _stockByHash, revision);
            }
            else
            {
                var owned = new List<InstanceMicrotransactions.Record>(_stockOwned);
                var byId = new Dictionary<uint, InstanceMicrotransactions.Record>(_stockById);
                var byHash = new Dictionary<uint, InstanceMicrotransactions.Record>(_stockByHash);
                foreach (var entry in overlays)
                {
                    var r = entry.Record;
                    if (byId.TryGetValue(r.Id, out var prevById) && prevById.MtxTypeHash != r.MtxTypeHash)
                        byHash.Remove(prevById.MtxTypeHash);
                    if (byHash.TryGetValue(r.MtxTypeHash, out var prevByHash) && prevByHash.Id != r.Id)
                        byId.Remove(prevByHash.Id);
                    int replaceAt = owned.FindIndex(x => x.Id == r.Id || x.MtxTypeHash == r.MtxTypeHash);
                    if (replaceAt >= 0) owned[replaceAt] = r;
                    else owned.Add(r);
                    owned.RemoveAll(x => !ReferenceEquals(x, r) && (x.Id == r.Id || x.MtxTypeHash == r.MtxTypeHash));
                    byId[r.Id] = r;
                    byHash[r.MtxTypeHash] = r;
                }
                rebuilt = new(owned, byId, byHash, revision);
            }
            Volatile.Write(ref _snapshot, rebuilt);
            return rebuilt;
        }
    }

    public IReadOnlyList<InstanceMicrotransactions.Record> Owned => CurrentSnapshot().Owned;

    /// <summary>The owned record with this id (what 0x1f9 picks), or null.</summary>
    public InstanceMicrotransactions.Record? Find(uint id) =>
        CurrentSnapshot().ById.GetValueOrDefault(id);

    /// <summary>The owned record of a MtxTypes HASH32, or null.</summary>
    public InstanceMicrotransactions.Record? ByHash(uint hash) => CurrentSnapshot().ByHash.GetValueOrDefault(hash);

    /// <summary>The owned record a saved pick names: by its hash, or for a pick a 3.29.3b build saved (no hash) by its
    /// record moved to the 3.29.3c MtxTypes rows (<see cref="CosmeticMigration"/>). Null when it no longer exists.</summary>
    public InstanceMicrotransactions.Record? Resolve(CharacterSaves.SavedCosmetic saved) =>
        saved.Hash is uint hash ? ByHash(hash)
        : CosmeticMigration.Record3293c(saved.Record) is uint record ? Find(record) : null;

    /// <summary>
    /// The worn table 0x1f3 carries for <paramref name="worn"/> (MicrotransactionSlot Id → saved pick): a pick whose
    /// record no longer exists (another game version's data) is left out, so the client never gets a hash it cannot
    /// resolve.
    /// </summary>
    /// The Portal slot's choice of random effects (record 0, option 1 or 2) is an entry with no cosmetic and its option.
    public List<InstanceMicrotransactions.Equipped> Equipped(IReadOnlyDictionary<byte, CharacterSaves.SavedCosmetic> worn) =>
        [.. worn.Where(w => w.Key < InstanceMicrotransactions.SlotCount)
            .Select(w => (w.Key, w.Value, Record: Resolve(w.Value)))
            .Where(w => w.Record is not null || (w.Key == InstanceMicrotransactions.PortalSlot && w.Value is { Record: 0, Option: 1 or 2 }))
            .OrderBy(w => w.Key)
            .Select(w => w.Record is null ? new InstanceMicrotransactions.Equipped(w.Key, 0, 0, 0, w.Value.Option)
                : new InstanceMicrotransactions.Equipped(w.Key, w.Record.Id, w.Record.MtxTypeHash, w.Record.Qword, w.Value.Option))];

    static List<InstanceMicrotransactions.Record> Load()
    {
        var resolvableList = Hashes("MtxTypeGameSpecific");
        var types = Hashes("MtxTypes");
        if (resolvableList is null || types is null) return [];
        var resolvable = new HashSet<uint>(resolvableList.Count);
        for (int i = 0; i < resolvableList.Count; i++)
            if (resolvableList[i] is uint rh) resolvable.Add(rh);
        var list = new List<InstanceMicrotransactions.Record>(types.Count);
        for (int row = 0; row < types.Count; row++)
            if (types[row] is uint h && resolvable.Contains(h))
                list.Add(new InstanceMicrotransactions.Record(h, (uint)row + 1));
        return list;
    }

    /// <summary>Each row's HASH32 in table order (null for a row without one), or null without the table.</summary>
    public static List<uint?>? Hashes(string table) =>
        ClientTables.TableOrNull(table) is { } rows ? [.. rows.Select(r => r.LongOrNull("HASH32") is long h ? (uint)h : (uint?)null)] : null;
}

/// <summary>
/// What a worn cosmetic does in the world, beyond the client's own worn table (which already draws cursors, portals
/// and flask skins). <c>ItemisedVisualEffect</c> has one row per cosmetic (<c>Mtx</c>: its MtxTypeGameSpecific row):
/// <c>VisualIdentity</c> is a skin, attachment or character effect the model draws, <c>VisualEffect</c> a weapon
/// effect, and <c>Stats</c> with the values in <c>__col7</c> the stats it gives the character (footprints:
/// footstep_effect_variation, apparitions: imp_variation, …). <c>MicrotransactionSlot.__col7</c> is the model slot a
/// Cosmetics tab slot dresses: the Inventories component's slot numbers (Weapon1 0 … Amulet1 11) and the slots only
/// cosmetics use (armour attachment 3, character effect 12, footprints 13, helmet attachments 14 and 15, hip 16);
/// 17 is none.
/// Game data, loaded when the catalog is made; without the client tables nothing applies.
/// </summary>
public sealed class CosmeticEffects
{
    sealed record RegisteredOverlay(long Id, string Owner, uint MtxTypeHash, Effect Effect);
    sealed record Snapshot(Dictionary<uint, Effect> Effects,
        Dictionary<(int GemRow, int SlotType), List<SkillRestriction>> ExplicitSkills,
        long OverlayRevision);

    sealed class OverlayUndo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }

    static ImmutableArray<RegisteredOverlay> _sharedOverlays = [];
    static long _sharedNextId;
    static long _sharedRevision;

    /// <summary>Advances whenever runtime <see cref="CosmeticEffects"/> overlays change.</summary>
    public static long OverlayRevision => Volatile.Read(ref _sharedRevision);

    /// <summary>Registers a runtime <see cref="Effect"/> overlay for a cosmetic <c>MtxTypeGameSpecific</c>
    /// <c>HASH32</c>, preserved across reloads and automatically removed when disposed or when
    /// <paramref name="owner"/> unloads via <see cref="GameEventOwners"/>.</summary>
    public static IDisposable RegisterOverlay(string owner, uint mtxTypeHash, Effect effect)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentOutOfRangeException.ThrowIfZero(mtxTypeHash);
        ArgumentNullException.ThrowIfNull(effect);
        long id = Interlocked.Increment(ref _sharedNextId);
        ImmutableInterlocked.Update(ref _sharedOverlays, list => list.Add(new(id, owner, mtxTypeHash, effect)));
        Interlocked.Increment(ref _sharedRevision);
        return GameEventOwners.Own(owner, new OverlayUndo(() =>
        {
            if (ImmutableInterlocked.Update(ref _sharedOverlays, list => list.RemoveAll(e => e.Id == id)))
                Interlocked.Increment(ref _sharedRevision);
        }));
    }
    /// <summary>One cosmetic's effect: ItemVisualIdentity / ItemVisualEffect HASH16s (0 for none), its stats (Stats
    /// row + 1, value) and, for a pet, its <c>Pet.dat</c> row + 1 (0 otherwise).</summary>
    public sealed record Effect(ushort Visual, ushort WeaponEffect, IReadOnlyList<(uint Stat, int Value)> Stats, int Pet = 0)
    {
        public SkillRestriction? Skill { get; init; }
        /// <summary>The pet's object type (its Pet.dat Id, e.g. Metadata/Pet/Kiwi/Basic), the object the server spawns.</summary>
        public string? PetType { get; init; }

        /// <summary>The pet type's deserialized components and StateMachine defaults (object-types.json), for its blob.</summary>
        public IReadOnlyList<string>? PetComponents { get; init; }
        public StateMachineData? PetStates { get; init; }

        /// <summary>The ItemClasses rows of the items this cosmetic dresses (a quiver skin: Quiver; a "Bow and Quiver"
        /// skin: both), empty for any. A skin or weapon effect is drawn only on an item of one of them.</summary>
        public IReadOnlyList<int> ItemClasses { get; init; } = [];

        /// <summary>Whether the cosmetic dresses an item of this ItemClasses row.</summary>
        public bool Fits(int classRow) => ItemClasses.Count == 0 || ItemClasses.Contains(classRow);

        /// <summary>A portrait's variation (MicrotransactionCharacterPortraitVariations <c>__col1</c>), 0 otherwise: the
        /// Player component's u16 at +0x1aa and the character list's U46.</summary>
        public ushort Portrait { get; init; }

        /// <summary>A portrait frame's variation (MicrotransactionSocialFrameVariations <c>Index</c>), 0 otherwise: the
        /// client draws <c>Art/2DArt/UIImages/Common/MTX/SupporterIconFrame{Frame}</c> around the portrait.</summary>
        public ushort Frame { get; init; }

        /// <summary>Maximum tier count from <c>TieredMicrotransactions.TierCount</c> (0 for non-tiered cosmetics).</summary>
        public byte TierCount { get; init; }

        /// <summary>The stat that carries the picked tier (Stats row + 1, 0 for none): <c>TieredMicrotransactions</c>
        /// <c>__col11</c> where <c>__col10</c> is 1. Only the Currency Orb Charge Effect has one,
        /// <c>mtx_currency_charges_active_tier</c>; its tiers are the <c>TieredMicrotransactionsVisuals</c> rows, so its
        /// <see cref="TierCount"/> is 0.</summary>
        public uint ActiveTierStat { get; init; }

        readonly (uint Stat, int Value)[][] _statsByTier = [];

        /// <summary>The stats a tier gives (<c>TieredMicrotransactions</c> <c>__col6</c> Stats, <c>__col7</c> values,
        /// <c>__col8</c> the tier from which each applies): the Night Lotus Helmet's
        /// <c>mtx_night_lotus_armour_set_life_visuals</c> at tier 4, which the client's HudVisualsFromStat turns into
        /// the vines on the life globe and flasks; an Elemancer weapon's variation 1 to 4 at tiers 1 to 4.</summary>
        public IReadOnlyList<(uint Stat, int Value, byte Tier)> TierStats
        {
            get;
            init
            {
                field = value;
                _statsByTier = PrecomputeTierStats(value);
            }
        } = [];

        /// <summary>The non-zero stats of <see cref="TierStats"/> at this tier: per stat, the value of the highest
        /// entry whose tier is reached (precomputed once on load for zero-allocation O(1) lookup).</summary>
        public IReadOnlyList<(uint Stat, int Value)> StatsAtTier(byte tier) =>
            _statsByTier.Length == 0 || tier == 0 ? [] : _statsByTier[Math.Min(tier, _statsByTier.Length - 1)];

        static (uint Stat, int Value)[][] PrecomputeTierStats(IReadOnlyList<(uint Stat, int Value, byte Tier)> tierStats)
        {
            if (tierStats.Count == 0) return [];
            int maxTier = 0;
            for (int i = 0; i < tierStats.Count; i++)
                if (tierStats[i].Tier > maxTier) maxTier = tierStats[i].Tier;
            if (maxTier == 0) return [];
            var byTier = new (uint Stat, int Value)[maxTier + 1][];
            byTier[0] = [];
            for (int t = 1; t <= maxTier; t++)
            {
                var best = new Dictionary<uint, (byte Tier, int Value)>();
                for (int i = 0; i < tierStats.Count; i++)
                {
                    var (stat, value, entryTier) = tierStats[i];
                    if (entryTier == 0 || entryTier > t) continue;
                    if (!best.TryGetValue(stat, out var existing) || entryTier >= existing.Tier)
                        best[stat] = (entryTier, value);
                }
                List<(uint Stat, int Value)>? nonZero = null;
                foreach (var (stat, (_, value)) in best)
                    if (value != 0) (nonZero ??= []).Add((stat, value));
                byTier[t] = nonZero is null ? [] : [.. nonZero];
            }
            return byTier;
        }

        /// <summary>Resolves the 1-based tier byte written into <see cref="VisibleItem"/> (0 for non-tiered cosmetics
        /// with no explicit tier option).</summary>
        public byte ResolveTier(byte option) =>
            TierCount > 0 ? (byte)Math.Clamp(option == 0 ? 1 : option, 1, TierCount) : option;

        /// <summary>What the cosmetic plays where a monster it killed lies (rare/unique finishers or tier-gated corpse
        /// effects), or null.</summary>
        public IReadOnlyList<OnKill>? Finishers { get; init; }

        // Retain the singular getter and init accessor for mods built against the original API.
        public OnKill? Finisher
        {
            get => Finishers?.FirstOrDefault();
            init => Finishers = value is null ? null : [value];
        }
    }

    /// <summary>A cosmetic's on-kill effect (<c>ItemisedVisualEffect.OnKillEffect</c> → <c>MicrotransactionOnKillEffects</c>):
    /// its <c>HASH32</c> sent via <c>S→C 0x0230</c> (<see cref="InstanceProtocol.MicrotransactionOnKillEffect"/>), the
    /// rarities its <c>KillCondition</c> fires on (<c>MicrotransactionOnKillConditions.Rarity</c>) with the chance for
    /// each (<c>__col6</c>, by the rarity's place in the list; empty: always), and the stat the wearer must have
    /// (<c>Stat</c> row + 1, 0 for none: a tier-gated one such as the Night Lotus Gloves' petal blood).</summary>
    public sealed record OnKill(IReadOnlyList<MonsterRarity> Rarities, IReadOnlyList<int> Chances, uint Stat, IReadOnlyList<string> Arts)
    {
        public uint Hash32 { get; init; }

        /// <summary>When the finisher is done with the corpse and it goes (seconds after the kill), 0 when the effect
        /// leaves it lying: see <see cref="CorpseSecondsOf"/>.</summary>
        public double CorpseSeconds { get; init; }

        /// <summary>Whether a kill of this rarity plays it; <paramref name="roll"/> is 0 to 99.</summary>
        public bool Fires(MonsterRarity rarity, int roll)
        {
            int at = -1;
            for (int i = 0; i < Rarities.Count; i++) if (Rarities[i] == rarity) { at = i; break; }
            if (at < 0) return false;
            int chance = Chances.Count == 0 ? 100 : Chances[Math.Min(at, Chances.Count - 1)];
            return roll < chance;
        }
    }

    public sealed record SkillRestriction(int SlotType, IReadOnlyList<int> Gems, IReadOnlyList<int> Classes);

    // The same eligibility fields the client checks in 0x1424b2cb0. In particular a record from a stale picker
    // must not attach A's art to B merely because it is an owned record.
    public bool FitsSkill(uint hash, ItemCatalog.BaseType gem, byte slotType) =>
        Of(hash)?.Skill is { } skill && skill.SlotType == slotType && FitsGem(skill, gem);

    internal static IReadOnlyList<int> SkillSlotTypes(ItemCatalog.GemType? gem) =>
        gem is { MtxSlotTypes.Count: > 0 } ? gem.MtxSlotTypes : [0];

    // Recheck the saved slot against the current catalog without deleting a temporarily invalid pick.
    internal Effect? SavedSkill(uint hash, ItemCatalog.BaseType gem, ItemCatalog.GemType? current, string key) =>
        Of(hash) is { Skill: { } skill } effect && skill.SlotType is >= 0 and <= byte.MaxValue
        && SkillSlotTypes(current).Contains(skill.SlotType)
        && key == CharacterSaves.SkillCosmeticKey(gem.Hash, (byte)skill.SlotType) && FitsGem(skill, gem) ? effect : null;

    static bool FitsGem(SkillRestriction skill, ItemCatalog.BaseType gem) =>
        (skill.Gems.Count == 0 || skill.Gems.Contains(gem.Row))
        && (skill.Classes.Count == 0 || skill.Classes.Contains(gem.ClassRow));

    /// <summary>A Cosmetics tab slot: its name and the model slot it dresses (null: none).</summary>
    public sealed record Slot(string Name, byte? ModelSlot)
    {
        /// <summary>Weapon effects go in the second reference of the weapon's entry, everything else in the first.</summary>
        public bool IsWeaponEffect => Name is "Weapon Effect" or "Weapon Added Effect";
    }

    /// <summary>Model slots no item fills: they only ever show a cosmetic, and are sent empty when none is worn.</summary>
    public static readonly byte[] CosmeticOnlySlots = [3, 12, 13, 14, 15, 16];

    readonly (Dictionary<uint, Effect> Effects, Dictionary<byte, Slot> Slots) _data;
    readonly Dictionary<(int GemRow, int SlotType), List<SkillRestriction>> _baseExplicitSkills;
    readonly Lock _snapshotLock = new();
    Snapshot _snapshot;

    public CosmeticEffects(string folder = "data")
    {
        _data = Load(folder);
        _baseExplicitSkills = IndexExplicitSkills(_data.Effects);
        _snapshot = new(_data.Effects, _baseExplicitSkills, -1);
    }

    static Dictionary<(int GemRow, int SlotType),
        List<SkillRestriction>> IndexExplicitSkills(Dictionary<uint, Effect> effects)
    {
        var index = new Dictionary<(int, int), List<SkillRestriction>>();
        foreach (var effect in effects.Values)
        {
            if (effect.Skill is not { Gems.Count: > 0 } skill) continue;
            foreach (int gemRow in skill.Gems)
            {
                var key = (gemRow, skill.SlotType);
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(skill);
            }
        }
        return index;
    }

    Snapshot CurrentSnapshot()
    {
        long revision = Volatile.Read(ref _sharedRevision);
        var current = Volatile.Read(ref _snapshot);
        if (current.OverlayRevision == revision) return current;
        lock (_snapshotLock)
        {
            revision = Volatile.Read(ref _sharedRevision);
            if (_snapshot.OverlayRevision == revision) return _snapshot;
            var overlays = _sharedOverlays;
            Dictionary<uint, Effect> effects;
            Dictionary<(int GemRow, int SlotType), List<SkillRestriction>> explicitSkills;
            if (overlays.IsEmpty)
            {
                effects = _data.Effects;
                explicitSkills = _baseExplicitSkills;
            }
            else
            {
                effects = new Dictionary<uint, Effect>(_data.Effects);
                foreach (var entry in overlays)
                    effects[entry.MtxTypeHash] = entry.Effect;
                explicitSkills = IndexExplicitSkills(effects);
            }
            var rebuilt = new Snapshot(effects, explicitSkills, revision);
            Volatile.Write(ref _snapshot, rebuilt);
            return rebuilt;
        }
    }

    /// <summary>The effect of the cosmetic with this MtxTypeGameSpecific HASH32, or null.</summary>
    public Effect? Of(uint hash) => CurrentSnapshot().Effects.GetValueOrDefault(hash);

    internal bool HasExplicitSkillEffect(ItemCatalog.BaseType gem, int slotType)
    {
        if (!CurrentSnapshot().ExplicitSkills.TryGetValue((gem.Row, slotType), out var restrictions)) return false;
        foreach (var skill in restrictions)
            if (skill.Classes.Count == 0 || skill.Classes.Contains(gem.ClassRow))
                return true;
        return false;
    }

    /// <summary>The Cosmetics tab slot with this MicrotransactionSlot Id, or null.</summary>
    public Slot? SlotOf(byte id) => _data.Slots.GetValueOrDefault(id);

    /// <summary>The past leagues' challenge counts, each at the highest <c>TieredMicrotransactions</c> threshold that
    /// names it: the Cosmetics tab greys out a tier whose threshold the player's stat (<c>__col2</c>, a
    /// <c>…_league_challenges_completed</c> count, or its <c>virtual_effective_</c> form with the base count in
    /// <c>__col4</c>; both are sent, as the client computes no networked player stat) has not reached. Those leagues' challenges cannot be completed here, so their tiers
    /// (Night Lotus, Chaosborn, Beastmaster, Victorious, Iridescent, Mischievous Hawker) would stay locked forever.</summary>
    public static IReadOnlyList<(uint Stat, int Value)> PastLeagueChallengeStats() => _pastLeagueChallenges ??= LoadPastLeagueChallenges();

    static IReadOnlyList<(uint Stat, int Value)>? _pastLeagueChallenges;

    static IReadOnlyList<(uint Stat, int Value)> LoadPastLeagueChallenges()
    {
        var stats = Rows("Stats");
        var counts = new Dictionary<uint, int>();
        foreach (var row in Rows("TieredMicrotransactions"))
        {
            if (Int(row, "__col2") is not int gate || gate < 0 || gate >= stats.Count
                || stats[gate].TextOrNull("Id")?.EndsWith("_league_challenges_completed", StringComparison.Ordinal) != true) continue;
            int top = row.Ints("TierThresholds").DefaultIfEmpty(0).Max();
            // The gate and, for a virtual_effective_ gate, its base: the client derives no networked player stat.
            foreach (int stat in Int(row, "__col4") is int base_ && base_ >= 0 ? [gate, base_] : (int[])[gate])
                counts[(uint)stat + 1] = Math.Max(counts.GetValueOrDefault((uint)stat + 1), top);
        }
        return [.. counts.Where(c => c.Value > 0).OrderBy(c => c.Key).Select(c => (c.Key, c.Value))];
    }

    // MtxTypes 4079. Tier order differs from the currency bit order (e.g. Alteration is tier 3, bit 55).
    static readonly Lazy<Dictionary<string, (int Tier, int Bit)>> CurrencyOrbs = new(() =>
        Rows("TieredMicrotransactionsVisuals")
            .Where(r => Int(r, "MTX") == 4079 && Int(r, "__col4") is >= 0 and < 72
                && Int(r, "Tier") is > 0 and <= byte.MaxValue && r.TextOrNull("Description") is { Length: > 0 })
            .ToDictionary(r => r.Text("Description")!, r => (r.Int("Tier"), r.Int("__col4")), StringComparer.Ordinal));

    public static int? CurrencyUseBit(string currencyName) =>
        CurrencyOrbs.Value.TryGetValue(currencyName, out var orb) ? orb.Bit : null;

    internal static bool CurrencyTierUnlocked(byte tier, ReadOnlySpan<byte> bits)
    {
        if (tier <= 1) return true;
        foreach (var orb in CurrencyOrbs.Value.Values)
            if (orb.Tier == tier) return (bits[orb.Bit >> 3] & (1 << (orb.Bit & 7))) != 0;
        return false;
    }

    static (Dictionary<uint, Effect>, Dictionary<byte, Slot>) Load(string folder)
    {
        var effects = new Dictionary<uint, Effect>();
        var slots = new Dictionary<byte, Slot>();
        var gameSpecific = MtxCatalog.Hashes("MtxTypeGameSpecific");
        var identities = Hash16s("ItemVisualIdentity");
        var weaponEffects = Hash16s("ItemVisualEffect");
        if (gameSpecific is null || identities is null || weaponEffects is null) return (effects, slots);
        var skillEffects = Rows("MtxTypeGameSpecific")
            .Where(r => r.Ints("__col4").Contains(27)).Select(r => r.UInt("HASH32")).ToHashSet();
        var onKills = new OnKillReader();

        foreach (var row in Rows("ItemisedVisualEffect"))
        {
            if (Int(row, "Mtx") is not int mtx || mtx < 0 || mtx >= gameSpecific.Count || gameSpecific[mtx] is not uint hash) continue;
            ushort visual = Int(row, "VisualIdentity") is int vi && vi >= 0 && vi < identities.Count ? identities[vi] : (ushort)0;
            ushort effect = Int(row, "VisualEffect") is int ve && ve >= 0 && ve < weaponEffects.Count ? weaponEffects[ve] : (ushort)0;
            var stats = new List<(uint, int)>();
            foreach (var (stat, v) in SkillCatalog.ReadSkillArtLinks(row, "Stats").Zip(SkillCatalog.ReadCosmeticValues(row))) stats.Add(((uint)stat + 1, v));
            if (SkillCatalog.ReadCosmeticClasses(row) is not { } classes) continue;
            effects.TryAdd(hash, new Effect(visual, effect, stats)
            {
                ItemClasses = classes,
                Finishers = row.Has("OnKillEffect") ? onKills.ReadAll(row.Ints("OnKillEffect")) : null,
                Skill = skillEffects.Contains(hash) && row.Ints("__col8").Contains(27)
                    && Int(row, "EffectSlotType") is int slotType
                    && SkillCatalog.ReadSkillGemRestriction(row) is { } gems
                    ? new(slotType, gems, classes) : null,
            });
        }
        // Pets have no ItemisedVisualEffect row; each Pet row names its MtxTypeGameSpecific row. The server spawns the
        // pet object (PetObject); the player's pet_slot1 / pet_slot2 stat (a Pet.dat row + 1) is what the client's
        // talking-pet audio reads (0x1401096e0 → 0x14010f890).
        var petTypes = PetTypes();
        int petRow = 0;
        foreach (var row in Rows("Pet"))
        {
            petRow++;
            if (Int(row, "MtxTypeGameSpecificKey") is int mtx && mtx >= 0 && mtx < gameSpecific.Count && gameSpecific[mtx] is uint hash)
            {
                string? type = row.TextOrNull("Id");
                var (components, states) = type is not null && petTypes.TryGetValue(type, out var t) ? t : (null, null);
                effects[hash] = (effects.GetValueOrDefault(hash) ?? new Effect(0, 0, [])) with
                {
                    Pet = petRow, PetType = type, PetComponents = components, PetStates = states,
                };
            }
        }
        foreach (var row in Rows("MicrotransactionCharacterPortraitVariations"))
            if (Int(row, "MtxTypeGameSpecific") is int mtx && mtx >= 0 && mtx < gameSpecific.Count && gameSpecific[mtx] is uint hash
                && Int(row, "__col1") is int variation and > 0 and <= ushort.MaxValue)
                effects[hash] = (effects.GetValueOrDefault(hash) ?? new Effect(0, 0, [])) with { Portrait = (ushort)variation };
        foreach (var row in Rows("MicrotransactionSocialFrameVariations"))
            if (Int(row, "MtxTypeGameSpecific") is int mtx && mtx >= 0 && mtx < gameSpecific.Count && gameSpecific[mtx] is uint hash
                && Int(row, "Index") is int frame and > 0 and <= ushort.MaxValue)
                effects[hash] = (effects.GetValueOrDefault(hash) ?? new Effect(0, 0, [])) with { Frame = (ushort)frame };
        foreach (var row in Rows("TieredMicrotransactions"))
            if (Int(row, "MTX") is int mtx && mtx >= 0 && mtx < gameSpecific.Count && gameSpecific[mtx] is uint hash
                && Int(row, "TierCount") is int count and > 0 and <= byte.MaxValue)
            {
                var tierStats = row.Ints("__col6").Zip(row.Ints("__col7"), row.Ints("__col8"))
                    .Where(s => s.Third is > 0 and <= byte.MaxValue)
                    .Select(s => ((uint)s.First + 1, s.Second, (byte)s.Third)).ToArray();
                var current = effects.GetValueOrDefault(hash) ?? new Effect(0, 0, []);
                // Tier-gated stats (e.g. Night Lotus Gloves' mtx_petal_blood_type, present in both
                // ItemisedVisualEffect.Stats and TieredMicrotransactions) come solely from TierStats so they neither
                // leak at lower tiers nor double-count once the tier is reached.
                IReadOnlyList<(uint Stat, int Value)> baseStats = current.Stats;
                if (tierStats.Length > 0 && current.Stats.Count > 0)
                {
                    HashSet<uint> tiered = [.. tierStats.Select(s => s.Item1)];
                    if (current.Stats.Any(s => tiered.Contains(s.Stat)))
                        baseStats = [.. current.Stats.Where(s => !tiered.Contains(s.Stat))];
                }
                effects[hash] = current with { Stats = baseStats, TierCount = (byte)count, TierStats = tierStats };
            }
        foreach (var row in Rows("TieredMicrotransactions"))
            if (Int(row, "MTX") is int mtx && mtx >= 0 && mtx < gameSpecific.Count && gameSpecific[mtx] is uint hash
                && Int(row, "__col10") == 1 && Int(row, "__col11") is int activeStat and >= 0)
                effects[hash] = (effects.GetValueOrDefault(hash) ?? new Effect(0, 0, [])) with { ActiveTierStat = (uint)activeStat + 1 };
        foreach (var row in Rows("MicrotransactionSlot"))
            if (Int(row, "Id") is int id and > 0 and < InstanceMicrotransactions.SlotCount)
                slots[(byte)id] = new Slot(row.TextOrNull("Name") ?? "",
                    Int(row, "__col7") is int model and >= 0 and < 17 ? (byte)model : null);
        return (effects, slots);
    }

    /// <summary>How long a finisher's corpse lies when its effect names no time of its own.</summary>
    public const double DefaultCorpseSeconds = 2.5;

    /// <summary>When a finisher is done with the corpse. A corpse script that drags, chomps or burns the body down
    /// (<c>Delay( t, { AddEffectPack( "….epk", d ); } )</c>) ends it at t + d (d 1.5 s when unnamed); a corpse sink
    /// variation (<c>CorpseSinkVariations.__col6</c>, ms) at its own time; any other after
    /// <see cref="DefaultCorpseSeconds"/>. The official client plays those packs on the corpse itself; this server
    /// fades the body when they would have finished.</summary>
    public static double CorpseSecondsOf(ClientRow objectEffect, IReadOnlyList<ClientRow> sinks, IReadOnlyList<ClientRow>? packs = null) =>
        Math.Max(ScriptOrSinkSeconds(objectEffect, sinks), PackEventSeconds(objectEffect, packs));

    // An effect pack's own timeline: the client files hold no .epk, but a pack's sounds sit beside it in
    // <pack>_audio.ao (Abyssal Soulshatter's finisher.epk → finisher_audio.ao, whose Explosion is at 3.08 s). The corpse
    // stays until its last event plus a pack's usual 1.5 s, so the body the pack is drawn on is still there for it.
    static double PackEventSeconds(ClientRow objectEffect, IReadOnlyList<ClientRow>? packs)
    {
        if (packs is null || !File.Exists(GameServer.Data.Ggpk.GamePack.DefaultFile)) return 0;
        double best = 0;
        foreach (int p in objectEffect.Ints("EffectPack"))
        {
            if (p < 0 || p >= packs.Count || packs[p].TextOrNull("EPKFile") is not { } epk
                || !epk.EndsWith(".epk", StringComparison.OrdinalIgnoreCase)) continue;
            string audio = (epk[..^4] + "_audio.ao").ToLowerInvariant();
            byte[]? bytes;
            try { bytes = GameServer.Data.Ggpk.GamePack.Default.TryRead(audio); }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException) { continue; }
            if (bytes is null) continue;
            string text = bytes is [0xff, 0xfe, ..] ? System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2)
                : System.Text.Encoding.UTF8.GetString(bytes);
            foreach (System.Text.RegularExpressions.Match t in System.Text.RegularExpressions.Regex.Matches(text, "\"time\"\\s*:\\s*([0-9.]+)"))
                if (double.TryParse(t.Groups[1].Value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double at) && at > 0)
                    best = Math.Max(best, at + 1.5);
        }
        return best;
    }

    static double ScriptOrSinkSeconds(ClientRow objectEffect, IReadOnlyList<ClientRow> sinks)
    {
        string script = (objectEffect.TextOrNull("Script1") ?? "") + "\n" + (objectEffect.TextOrNull("Script2") ?? "");
        double best = 0;
        foreach (System.Text.RegularExpressions.Match delay in System.Text.RegularExpressions.Regex.Matches(script,
            @"Delay\(\s*([0-9.]+)\s*,\s*\{\s*(?:this\.)?AddEffectPack\(\s*""[^""]*""\s*(?:,\s*([0-9.]+))?"))
        {
            double at = double.Parse(delay.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double pack = delay.Groups[2].Success
                ? double.Parse(delay.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 1.5;
            best = Math.Max(best, at + pack);
        }
        if (best > 0) return best;
        if (Int(objectEffect, "CorpseSinkVariation") is int sink && sink >= 0 && sink < sinks.Count
            && Int(sinks[sink], "__col6") is int ms and > 0) return ms / 1000.0;
        return DefaultCorpseSeconds;
    }

    /// <summary>Reads <see cref="OnKill"/> rows, caching the lookups they share.</summary>
    sealed class OnKillReader
    {
        readonly IReadOnlyList<ClientRow> _effects = Rows("MicrotransactionOnKillEffects"), _conditions = Rows("MicrotransactionOnKillConditions"),
            _objectEffects = Rows("MicrotransactionObjectEffects"), _animated = Rows("MiscAnimated"), _objects = Rows("MiscObjects"),
            _sinks = Rows("CorpseSinkVariations"), _packs = Rows("MiscEffectPacks");
        Dictionary<string, string>? _typeArt;
        readonly Dictionary<int, OnKill?> _read = [];

        public IReadOnlyList<OnKill>? ReadAll(int[] rows)
        {
            if (rows.Length == 0) return null;
            List<OnKill>? list = null;
            foreach (int r in rows)
                if (Read(r) is { } ok) (list ??= []).Add(ok);
            return list;
        }

        public OnKill? Read(int row)
        {
            if (_read.TryGetValue(row, out var known)) return known;
            // A row this cannot read costs only its finisher, never the rest of the cosmetics.
            try { return _read[row] = Build(row); }
            catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException or KeyNotFoundException)
            {
                Console.WriteLine($"[gateway] cosmetic on-kill effect row {row} not read: {e.Message}");
                return _read[row] = null;
            }
        }

        OnKill? Build(int row)
        {
            if (row < 0 || row >= _effects.Count) return null;
            var effect = _effects[row];
            uint hash32 = effect.UInt("HASH32");
            if (hash32 == 0) return null;
            // Only the conditions this reads in full: a rarity list and a chance per rarity (__col6). A condition that
            // also asks for a curse on the monster (Stats) or has an unread number in __col4 (1 elsewhere; the
            // Sandwraith Mastodon's 40) is left out.
            if (Int(effect, "KillCondition") is not int c || c < 0 || c >= _conditions.Count) return null;
            var condition = _conditions[c];
            if (condition.Ints("Stats").Length > 0 || Int(condition, "__col4") is not 1) return null;
            var rarities = condition.Ints("Rarity").Where(r => r is >= 0 and <= 3).Select(r => (MonsterRarity)r).ToList();
            if (rarities.Count == 0) return null;
            var arts = new List<string>();
            double corpseSeconds = 0;
            if (Int(effect, "ObjectEffect2") is int o && o >= 0 && o < _objectEffects.Count)
            {
                corpseSeconds = CorpseSecondsOf(_objectEffects[o], _sinks, _packs);
                foreach (int a in _objectEffects[o].Ints("MiscAnimated"))
                    if (a >= 0 && a < _animated.Count && _animated[a].TextOrNull("AOFile") is { Length: > 0 } ao) arts.Add(ao);
                foreach (int m in _objectEffects[o].Ints("MiscObject"))
                    if (m >= 0 && m < _objects.Count && _objects[m].TextOrNull("EffectVirtualPath") is { Length: > 0 } type
                        && TypeArt().GetValueOrDefault(type) is { } ao) arts.Add(ao);
            }
            uint stat = Int(effect, "Stat") is int s and >= 0 ? (uint)s + 1 : 0;
            return new OnKill(rarities, condition.Ints("__col6"), stat, arts) { Hash32 = hash32, CorpseSeconds = corpseSeconds };
        }

        Dictionary<string, string> TypeArt() => _typeArt ??= ObjectTypes.All()
            .Where(t => t.Row.TextOrNull("animated_object") is { Length: > 0 })
            .GroupBy(t => t.Type, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Row.Text("animated_object")!, StringComparer.Ordinal);
    }

    /// <summary>The Metadata/Pet/ types' deserialized components and StateMachine defaults, as MonsterCatalog reads them.</summary>
    static Dictionary<string, (IReadOnlyList<string>?, StateMachineData?)> PetTypes()
    {
        var types = new Dictionary<string, (IReadOnlyList<string>?, StateMachineData?)>();
        var sharedStates = ObjectTypes.SharedStates();
        foreach (var (type, t) in ObjectTypes.All())
            if (type.StartsWith("Metadata/Pet/", StringComparison.Ordinal))
                types[type] = (ObjectTypes.Components(t), ObjectTypes.StateMachine(t, sharedStates));
        return types;
    }

    static int? Int(ClientRow row, string name) => row.LongOrNull(name) is long v and >= int.MinValue and <= int.MaxValue ? (int)v : null;

    static List<ushort>? Hash16s(string table) => ClientTables.TableOrNull(table) is { } rows
        ? [.. rows.Select(r => Int(r, "HASH16") is int h ? (ushort)h : (ushort)0)]
        : null;

    static IReadOnlyList<ClientRow> Rows(string table) => ClientTables.TableOrNull(table) ?? (IReadOnlyList<ClientRow>)[];
}

/// <summary>
/// A skill's art variations: <c>skill_art_variation</c>, which a worn skill effect sets (its ItemisedVisualEffect
/// stats; SkillArtVariations' Variants names them), picks the MiscAnimated object (MiscAnimatedArtVariations) and the
/// BuffVisuals row (BuffVisualsArtVariations) the skill shows in place of its default, by the variation tables' Id and
/// Variant (Righteous Fire: <c>righteous_fire_ring</c>, <c>righteous_fire_buff_visual</c>, <c>righteous_fire_aura_visual</c>),
/// and the projectile (ProjectilesArtVariations: Fireball's <c>fireball</c> → Metadata/Projectiles/StygianFireball …).
/// </summary>
public sealed class SkillArt
{
    readonly (Dictionary<(string, int), string> Animated, Dictionary<(string, int), ushort> BuffVisuals,
        Dictionary<(string, int), string> Projectiles, Dictionary<(string, int), string> MonsterVarieties) _data;
    readonly Dictionary<(string, int), int[]> _animatedRows = [];

    readonly Dictionary<string, int> _radii = Radii();
    readonly Dictionary<(string, int), string> _projectileSwaps = new();
    readonly Dictionary<string, int> _miscRows = Rows("MiscAnimated")
        .Select(row => (Id: row.TextOrNull("Id"), Row: row.Index))
        .Where(r => r.Id is { Length: > 0 }).GroupBy(r => r.Id!).ToDictionary(g => g.Key, g => g.First().Row);

    public SkillArt()
    {
        _data = Load(_animatedRows);
        var families = _data.Projectiles.ToLookup(pair => pair.Key.Item1);
        foreach (var ((id, variant), projectile) in _data.Projectiles)
        {
            if (variant != 0) continue;
            foreach (var ((_, alternative), swapped) in families[id])
                if (alternative != 0) _projectileSwaps.TryAdd((projectile, alternative), swapped);
        }
    }

    /// <summary>The MiscAnimated row of this Id, or null: what an Animated component sends in place of an .ao path.</summary>
    public int? MiscAnimatedRow(string id) => _miscRows.TryGetValue(id, out int row) ? row : null;

    /// <summary>
    /// The radius an area art is drawn at, at scale 1, in world units: MiscAnimated <c>__col4</c> of the rows drawing
    /// that .ao (RighteousFireRing 400, RighteousFireRingWhite 200, the league avatars' blue ring 380, the Vaal rings
    /// 500; 0 for art that is not scaled to an area), or null. It matches the meshes: rifire.sm's BoundingBox is
    /// ±463 with its flames at 380, rifire_white.sm's half that.
    /// </summary>
    public int? ArtRadius(string ao) => _radii.TryGetValue(ao, out int r) ? r : null;

    static Dictionary<string, int> Radii()
    {
        var radii = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows("MiscAnimated"))
            if (Int(row, "__col4") is int r and > 0 && row.Text("AOFile") is { Length: > 0 } ao)
                radii[ao] = Math.Max(r, radii.GetValueOrDefault(ao));
        return radii;
    }

    /// <summary>The .ao this MiscAnimatedArtVariations Id draws for the variation, or null when it has no row (the
    /// variation draws nothing there, e.g. Righteous Fire's NoRing).</summary>
    public string? Animated(string id, int variation) => _data.Animated.GetValueOrDefault((id, variation));

    // Keep the referenced row indices. Different rows can share an AOFile, and some variants
    // have several matching visuals and sounds in the same order.
    internal int[] AnimatedRows(string id, int variation) =>
        _animatedRows.GetValueOrDefault((id, variation)) ?? [];

    /// <summary>The BuffVisuals row this BuffVisualsArtVariations Id shows for the variation, or null for the buff's own.</summary>
    public ushort? BuffVisual(string id, int variation) =>
        _data.BuffVisuals.TryGetValue((id, variation), out ushort row) ? row : null;

    /// <summary>Whether a BuffVisuals row has art for a buff sent as an aura source (EPKFiles2): some variations have
    /// only the plain buff's (EPKFiles1, such as sirius_shock), or name NoEffect.epk, which draws nothing (Starforge's
    /// and Voidforge's shock).</summary>
    public bool HasAuraArt(ushort buffVisual) => !_withoutAuraArt.Contains(buffVisual);

    readonly HashSet<ushort> _withoutAuraArt = [.. Rows("BuffVisuals")
        .Where(row => row.Index <= ushort.MaxValue && (row.Texts("EPKFiles2") is not { } art
            || art.All(epk => epk.EndsWith("/NoEffect.epk", StringComparison.OrdinalIgnoreCase)))).Select(row => (ushort)row.Index)];

    /// <summary>The projectile object a variation flies in place of <paramref name="projectile"/> (a Projectiles.dat Id):
    /// the ProjectilesArtVariations Id whose variant 0 is that projectile, at the variation; the projectile itself when
    /// the variation has no row there.</summary>
    public string Projectile(string projectile, int variation) =>
        _projectileSwaps.GetValueOrDefault((projectile, variation), projectile);

    internal string? BowBarrageProjectile(int variation) =>
        _data.Projectiles.GetValueOrDefault(("barrage_bow", variation));

    /// <summary>The .ao a variation draws in place of <paramref name="ao"/>, an art's default (variant 0) .ao, e.g.
    /// Fireball's explosion (<c>fireball_standard</c>); the default itself when the variation has no row there.</summary>
    public string AnimatedInPlaceOf(string ao, int variation)
    {
        if (variation == 0) return ao;
        var all = _data.Animated;
        foreach (var ((id, v), a) in all)
            if (v == 0 && string.Equals(a, ao, StringComparison.OrdinalIgnoreCase) && all.TryGetValue((id, variation), out var swapped)) return swapped;
        return ao;
    }

    /// <summary>The MonsterVarieties Id a variation uses (e.g. flame_golem, agony_crawler, purity_champion), or null when none.</summary>
    public string? MonsterVariety(string id, int variation) => _data.MonsterVarieties.GetValueOrDefault((id, variation));

    readonly Dictionary<(string, int), string> _objectModels = ObjectModels();

    /// <summary>The .ao of the object this MiscObjectsArtVariations Id places for the variation (Toxic Rain's
    /// <c>toxic_rain_spore</c>: the pod, a lotus, a sphere …): its MiscObjects type's model, or null.</summary>
    public string? ObjectModel(string id, int variation) => _objectModels.GetValueOrDefault((id, variation));

    static Dictionary<(string, int), string> ObjectModels()
    {
        var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows("object_types"))
            if (row.TextOrNull("type") is { } type && row.TextOrNull("animated_object") is { Length: > 0 } ao) models[type] = ao;
        var objects = Rows("MiscObjects");
        var result = new Dictionary<(string, int), string>();
        foreach (var row in Rows("MiscObjectsArtVariations"))
            if (Int(row, "__col3") is int v && row.Ints("MiscObject") is [int o, ..] && o >= 0 && o < objects.Count
                && objects[o].TextOrNull("EffectVirtualPath") is { } path && models.TryGetValue(path, out var model))
                result.TryAdd((row.Text("Id") ?? "", v), model);
        return result;
    }

    static (Dictionary<(string, int), string>, Dictionary<(string, int), ushort>, Dictionary<(string, int), string>, Dictionary<(string, int), string>) Load(
        Dictionary<(string, int), int[]> animatedRows)
    {
        var animated = new Dictionary<(string, int), string>();
        var buffs = new Dictionary<(string, int), ushort>();
        var projectiles = new Dictionary<(string, int), string>();
        var monsterVarieties = new Dictionary<(string, int), string>();
        var projectileRows = Rows("Projectiles");
        foreach (var row in Rows("ProjectilesArtVariations"))
        {
            string? id = row.Text("Id");
            if (string.IsNullOrWhiteSpace(id) || row.LongOrNull("Variant") is not (>= int.MinValue and <= int.MaxValue and var v))
                continue;
            foreach (int pr in SkillCatalog.ReadSkillArtLinks(row, "Projectiles"))
                if (pr < projectileRows.Count && projectileRows[pr].Text("Id") is { } pid && !string.IsNullOrWhiteSpace(pid))
                {
                    projectiles.TryAdd((id, (int)v), pid);
                    break;
                }
        }
        var misc = Rows("MiscAnimated");
        foreach (var row in Rows("MiscAnimatedArtVariations"))
        {
            if (row.LongOrNull("Variant") is not (>= int.MinValue and <= int.MaxValue and var v)
                || row.Text("Id") is not string id || string.IsNullOrWhiteSpace(id)) continue;
            int[] links = SkillCatalog.ReadSkillArtLinks(row, "Animation");
            foreach (int m in links)
                if (m < misc.Count && misc[m].Text("AOFile") is { } ao && !string.IsNullOrWhiteSpace(ao))
                {
                    // Bladefall of Trarthus pairs these rows by position, so keep them only when every link resolves.
                    if (animated.TryAdd((id, (int)v), ao) && links.All(i => i < misc.Count))
                        animatedRows.Add((id, (int)v), links);
                    break;
                }
        }
        foreach (var row in Rows("BuffVisualsArtVariations"))
            if (Int(row, "__col2") is int v && row.Ints("BuffVisual") is [int b, ..])
                buffs.TryAdd((row.Text("Buff") ?? "", v), checked((ushort)b));
        var varietyRows = Rows("MonsterVarieties");
        foreach (var row in Rows("MonsterVarietiesArtVariations"))
            if (Int(row, "__col1") is int v && row.Ints("MonsterVarietiesKeys") is [int mv, ..] && mv >= 0 && mv < varietyRows.Count
                && varietyRows[mv].Text("Id") is { Length: > 0 } mvid)
                monsterVarieties.TryAdd((row.Text("Id") ?? "", v), mvid);
        return (animated, buffs, projectiles, monsterVarieties);
    }

    static int? Int(ClientRow row, string name) => row.LongOrNull(name) is long v and >= int.MinValue and <= int.MaxValue ? (int)v : null;

    static IReadOnlyList<ClientRow> Rows(string table) => ClientTables.TableOrNull(table) ?? (IReadOnlyList<ClientRow>)[];
}
