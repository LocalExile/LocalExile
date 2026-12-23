using System.Collections;

public static partial class Game
{
    /// <summary>Direct player state a gem calculation reads outside the stat graph; only a gem that read one is recomputed
    /// when its value changes.</summary>
    internal enum SkillDynamicKey : byte
    {
        ChargeEndurance, ChargeFrenzy, ChargePower,
        BloodCharges,
        CrueltyPct,
        ShockForCost,
        UnreservedMana,
        ReservedMana,
        PlayerMana,
        UnreservedLife,
        EnergyShieldMaximum,
        RecentShatteredEnemy,
        RecentConsumedCorpse,
        RecentDetonatedMine,
        RecentTriggeredTrap,
        TotemShield,
        RecentChangedStance,
        RecentVaalUses,
        ElementalOverloadWindows,
        CombatRush,
        Bladestorm,
        InspirationCharges,
        ElusiveActive,
        NightbladeElusive,
        LivingSpectres,
        PaidChannel,
        RampageStacks,
        ActionFactor,
        PlayerBlind,
        Intensity,
        Momentum,
        BrandCount,
        BrandRecentCast,
        MadnessActive,
        BloodAndSand,
        StationaryWalk,
        Phasing,
        VaalMinionRoster,
        TotemLiving,
        CycloneStages,
        DoubleStrikeStages,
        NearbyEnemies,
        PetrifiedBlood,
        TraumaStacks,
        PlayerBurning,
        AuraSummary,
        LifetapActive,
        ArcaneSurge,
        FireDotInspiration,
        TotemShieldAndFire,
        Count
    }

    internal sealed class SkillDynamicSnapshot
    {
        public static readonly SkillDynamicSnapshot Empty = new(0, [], 0);
        public readonly ulong Mask;
        // Keys a single build read at different values from different gems: force those gems to recompute rather than
        // trusting one last-write-wins value.
        public readonly ulong Conflicts;
        readonly long[] values;

        SkillDynamicSnapshot(ulong mask, long[] values, ulong conflicts) { Mask = mask; this.values = values; Conflicts = conflicts & mask; }

        public ulong ChangedMask(Player player) => ChangedMask(player, ~0UL);

        public ulong ChangedMask(Player player, ulong keys)
        {
            ulong mask = Mask & keys, changed = Conflicts & keys;
            while (mask != 0)
            {
                int bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                if (values[bit] != SkillDynamic.Read(player, (SkillDynamicKey)bit)) changed |= 1UL << bit;
            }
            return changed;
        }

        public bool Matches(Player player) => ChangedMask(player) == 0;

        internal static SkillDynamicSnapshot FromDraft(ulong mask, long[]? draft, ulong conflicts = 0) =>
            mask == 0 ? Empty : new(mask, (long[])draft!.Clone(), conflicts);

        internal SkillDynamicSnapshot WithoutConflicts(ulong clear = ~0UL)
        {
            ulong remaining = Conflicts & ~clear & Mask;
            return remaining == Conflicts ? this : new(Mask, values, remaining);
        }

        internal static SkillDynamicSnapshot Merge(SkillDynamicSnapshot old, Player player, ulong newMask,
            ulong draftMask, long[]? draft, ulong conflicts = 0)
        {
            // A conflict retried on the next refresh is consumed: it is reported once, not every frame.
            conflicts &= newMask & ~old.Conflicts;
            if (newMask == 0 && old.Mask == 0) return old;
            if (newMask == old.Mask && conflicts == old.Conflicts)
            {
                bool same = true;
                ulong check = newMask;
                while (check != 0)
                {
                    int bit = System.Numerics.BitOperations.TrailingZeroCount(check);
                    check &= check - 1;
                    long value = (draftMask & (1UL << bit)) != 0 ? draft![bit] : old.values[bit];
                    if (old.values[bit] != value) { same = false; break; }
                }
                if (same) return old;
            }
            var values = new long[(int)SkillDynamicKey.Count];
            ulong scan = newMask;
            while (scan != 0)
            {
                int bit = System.Numerics.BitOperations.TrailingZeroCount(scan);
                scan &= scan - 1;
                values[bit] = (draftMask & (1UL << bit)) != 0 ? draft![bit]
                    : (old.Mask & (1UL << bit)) != 0 ? old.values[bit]
                    : SkillDynamic.Read(player, (SkillDynamicKey)bit);
            }
            return new(newMask, values, conflicts);
        }
    }

    internal const long TokenSeed = 1469598103934665603L;
    internal static long TokenMix(long hash, long value)
    {
        unchecked
        {
            hash ^= value;
            hash *= 1099511628211L;
            hash ^= hash >> 32;
            return hash;
        }
    }

    /// <summary>Records a gem calculation's direct dynamic inputs into its tracking bitset and the build's value snapshot.
    /// The thread-static tracker is set only around one gem's synchronous calculation, so ordinary combat reads pay a
    /// single null check.</summary>
    internal static class SkillDynamic
    {
        [ThreadStatic] internal static SkillStatTracker? Tracker;
        [ThreadStatic] internal static SkillBuildScope? Scope;
        internal const ulong AllKeysMask = (1UL << (int)SkillDynamicKey.Count) - 1;
        // Only skip polling when the state owner signals changes. NearbyEnemies can change
        // while the player stands still, so check it for skills that read the threshold.
        internal const ulong ExpensiveKeysMask =
            (1UL << (int)SkillDynamicKey.ActionFactor)
            | (1UL << (int)SkillDynamicKey.AuraSummary) | (1UL << (int)SkillDynamicKey.LivingSpectres)
            | (1UL << (int)SkillDynamicKey.VaalMinionRoster) | (1UL << (int)SkillDynamicKey.TotemLiving);
        internal const ulong CheapPollMask = AllKeysMask & ~ExpensiveKeysMask;

        public static long Record(SkillDynamicKey key, long value)
        {
            if (Tracker is null) return value;
            Tracker.ReadDynamic((int)key);
            Scope?.RecordDynamic((int)key, value);
            return value;
        }

        /// <summary>The player's tracked dynamic inputs may have changed outside a build: invalidate cached skill uses
        /// until the next refresh validates them.</summary>
        public static void MarkChanged(Player player) => MarkChanged(player, AllKeysMask);
        public static void MarkChanged(Player player, SkillDynamicKey key) => MarkChanged(player, 1UL << (int)key);
        public static void MarkChanged(Player player, ulong keys)
        {
            Interlocked.Or(ref player.SkillDynamicChangedMask, keys);
            Interlocked.Increment(ref player.SkillDynamicRevision);
        }

        public static int RecordInt(SkillDynamicKey key, int value)
        {
            if (Tracker is not null) Record(key, value);
            return value;
        }

        public static bool RecordBool(SkillDynamicKey key, bool value)
        {
            if (Tracker is not null) Record(key, value ? 1 : 0);
            return value;
        }

        public static double RecordDouble(SkillDynamicKey key, double value)
        {
            if (Tracker is not null) Record(key, BitConverter.DoubleToInt64Bits(value));
            return value;
        }

        internal static long Read(Player player, SkillDynamicKey key) => key switch
        {
            SkillDynamicKey.ChargeEndurance => ChargeSnapshotValue(player, ChargeType.Endurance),
            SkillDynamicKey.ChargeFrenzy => ChargeSnapshotValue(player, ChargeType.Frenzy),
            SkillDynamicKey.ChargePower => ChargeSnapshotValue(player, ChargeType.Power),
            SkillDynamicKey.BloodCharges => player.BloodCharges,
            SkillDynamicKey.CrueltyPct => CrueltyActivePct(player, 0),
            SkillDynamicKey.ShockForCost => ShockedForSkillCost(player) ? 1 : 0,
            SkillDynamicKey.UnreservedMana => UnreservedMana(player),
            SkillDynamicKey.ReservedMana => ReservedMana(player),
            SkillDynamicKey.PlayerMana => player.PlayerMana,
            SkillDynamicKey.UnreservedLife => LifeReservationFor(player, player.Auras.Values).Unreserved,
            SkillDynamicKey.EnergyShieldMaximum => player.EnergyShield.Maximum,
            SkillDynamicKey.RecentShatteredEnemy => player.RecentEvents.Happened(StatConditions.ShatteredEnemy, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.RecentConsumedCorpse => player.RecentEvents.Happened(StatConditions.ConsumedCorpse, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.RecentDetonatedMine => player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.RecentTriggeredTrap => player.RecentEvents.Happened(TriggeredTrapEvent, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.TotemShield => PreviewTotemDefences(player, AreaTime(player)).MaxEnergyShield,
            SkillDynamicKey.TotemShieldAndFire => TotemPreviewKey(PreviewTotemDefences(player, AreaTime(player))),
            SkillDynamicKey.RecentChangedStance => player.RecentEvents.Happened(StatConditions.ChangedStance, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.RecentVaalUses => RecentVaalUseCount(player),
            SkillDynamicKey.ElementalOverloadWindows => player.RecentEvents.ActiveSkillCritFingerprint(AreaTime(player)),
            SkillDynamicKey.CombatRush => CombatRushToken(player, AreaTime(player)),
            SkillDynamicKey.Bladestorm => BladestormToken(player),
            SkillDynamicKey.InspirationCharges => player.SupportGems.InspirationCharges,
            SkillDynamicKey.LifetapActive => Lifetap.ActiveAt(player, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.ArcaneSurge => ArcaneSurgeActive(player, AreaTime(player)) ? 1 : 0,
            SkillDynamicKey.FireDotInspiration => ActiveInspirationCharges(player, AreaTime(player)),
            SkillDynamicKey.ElusiveActive => ElusiveFactor(player) > 0 ? 1 : 0,
            SkillDynamicKey.NightbladeElusive => NightbladeElusiveMultiplier(player),
            SkillDynamicKey.LivingSpectres => LivingSummons(player, "Spectre", AreaTime(player)),
            SkillDynamicKey.PaidChannel => PaidChannelBucket(player),
            SkillDynamicKey.RampageStacks => player.Rampage.Current.Stacks,
            SkillDynamicKey.ActionFactor => BitConverter.DoubleToInt64Bits(PlayerActionFactor(player)),
            SkillDynamicKey.PlayerBlind => PlayerBlindDynamicValue(player) ? 1 : 0,
            SkillDynamicKey.Intensity => IntensityDynamicToken(player, AreaTime(player)),
            SkillDynamicKey.Momentum => MomentumDynamicToken(player, AreaTime(player)),
            SkillDynamicKey.BrandCount => BrandStates.TryGetValue(player, out var brand) ? brand.TotalBrands : 0,
            SkillDynamicKey.BrandRecentCast => BrandStates.TryGetValue(player, out var castBrand)
                && AreaTime(player) - castBrand.LastBrandCastAt <= 4.0 ? 1 : 0,
            SkillDynamicKey.MadnessActive => MadnessActiveLocked(player) ? 1 : 0,
            SkillDynamicKey.BloodAndSand => BloodAndSandToken(player),
            SkillDynamicKey.StationaryWalk => StationaryWalkToken(player),
            SkillDynamicKey.Phasing => player.IsPhasing ? 1 : 0,
            SkillDynamicKey.VaalMinionRoster => VaalMinionRosterToken(player),
            SkillDynamicKey.TotemLiving => TotemLivingToken(player, AreaTime(player)),
            SkillDynamicKey.CycloneStages => CycloneStagesToken(player),
            SkillDynamicKey.DoubleStrikeStages => DoubleStrikeStagesToken(player, AreaTime(player)),
            SkillDynamicKey.NearbyEnemies => HasAtLeastNearbyHostileEnemies(player, 5, Slayer.NearbyRadius) ? 1 : 0,
            SkillDynamicKey.PetrifiedBlood => PetrifiedBloodDynamicToken(player),
            SkillDynamicKey.TraumaStacks => CurrentTraumaCount(player, ProjectileWorldTime(player)),
            SkillDynamicKey.PlayerBurning => PlayerBurningAt(player, ProjectileWorldTime(player)) ? 1 : 0,
            SkillDynamicKey.AuraSummary => AuraSummaryToken(player),
            _ => 0,
        };
    }

    /// <summary>The player stat ids one granted skill's work read; a change to any other id leaves its local work untouched.</summary>
    internal sealed class SkillStatTracker
    {
        // Stat keys are dense row ids (Stats.dat + 1): a bitset is smaller and faster than a HashSet for the ~200-700
        // reads a skill makes.
        const int Words = 366;
        ulong[]? reads;
        HashSet<uint>? high;
        ulong dynamicMask;
        public bool ReadsAll;

        public void Read(uint key)
        {
            if (ReadsAll) return;
            int word = (int)(key >> 6);
            if (word < Words)
                (reads ??= new ulong[Words])[word] |= 1UL << (int)(key & 63);
            else
                (high ??= []).Add(key);
        }

        public void ReadAll() => ReadsAll = true;
        public void ReadDynamic(int key) => dynamicMask |= 1UL << key;
        public ulong DynamicMask => dynamicMask;
        public bool AffectedDynamic(ulong changed) => (dynamicMask & changed) != 0;

        public bool Affected(HashSet<uint> changed)
        {
            if (ReadsAll) return true;
            var bits = reads;
            var extra = high;
            if (bits is null && extra is null) return false;
            foreach (uint key in changed)
            {
                int word = (int)(key >> 6);
                if (bits is not null && word < Words && (bits[word] & (1UL << (int)(key & 63))) != 0) return true;
                if (extra is not null && extra.Contains(key)) return true;
            }
            return false;
        }
    }

    /// <summary>A read-only player stat map whose reads are recorded for one skill's dependency set.</summary>
    internal sealed class TrackedStatMap : IReadOnlyDictionary<uint, int>
    {
        readonly IReadOnlyDictionary<uint, int> stats;
        readonly Dictionary<uint, int>? map;
        readonly SkillStatTracker tracker;
        public TrackedStatMap(IReadOnlyDictionary<uint, int> stats, SkillStatTracker tracker)
        {
            this.stats = stats;
            this.tracker = tracker;
            map = stats as Dictionary<uint, int>;
        }
        public IReadOnlyDictionary<uint, int> Inner => stats;
        public SkillStatMap Overlay() => new(stats, tracker);
        public int this[uint key] { get { tracker.Read(key); return map is not null ? map[key] : stats[key]; } }
        public bool TryGetValue(uint key, out int value)
        {
            tracker.Read(key);
            return map is not null ? map.TryGetValue(key, out value) : stats.TryGetValue(key, out value);
        }
        public bool ContainsKey(uint key)
        {
            tracker.Read(key);
            return map is not null ? map.ContainsKey(key) : stats.ContainsKey(key);
        }
        public IEnumerable<uint> Keys { get { tracker.ReadAll(); return stats.Keys; } }
        public IEnumerable<int> Values { get { tracker.ReadAll(); return stats.Values; } }
        public int Count { get { tracker.ReadAll(); return stats.Count; } }
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() { tracker.ReadAll(); return stats.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Shared immutable player final-stat snapshot referenced by all unaffected skills on a tick.</summary>
    internal sealed class SkillBaseStats(Dictionary<uint, int> map, (uint Key, int Value)[] pairs,
        Dictionary<uint, int>? prevMap, uint[]? changedKeys)
    {
        public readonly Dictionary<uint, int> Map = map;
        public readonly (uint Key, int Value)[] Pairs = pairs;
        public readonly Dictionary<uint, int>? PrevMap = prevMap;
        public readonly uint[]? ChangedKeys = changedKeys;
    }

    /// <summary>A gem skill's local overrides and removals over the shared player base stats.</summary>
    internal sealed class SkillStatOverlay(Dictionary<uint, int> written, (uint Key, int Value)[] writtenOrder,
        HashSet<uint>? removed)
    {
        public readonly Dictionary<uint, int> Written = written;
        public readonly (uint Key, int Value)[] WrittenOrder = writtenOrder;
        public readonly HashSet<uint>? Removed = removed;

        public bool ContainsLocal(uint key) => Written.ContainsKey(key) || (Removed is not null && Removed.Contains(key));
    }

    /// <summary>Zero-clone view of one skill's wire stat list: shared player base + per-skill overlay, preserving
    /// exact insertion/wire order while allowing O(changed) 0x1b4 diffs without cloning 350-element arrays.</summary>
    internal sealed class OverlaySkillStats(SkillBaseStats baseStats, SkillStatOverlay overlay)
        : IReadOnlyList<(uint Key, int Value)>
    {
        public readonly SkillBaseStats Base = baseStats;
        public readonly SkillStatOverlay Overlay = overlay;
        int _count = -1;
        (uint Key, int Value)[]? _materialized;

        public bool TryGetEffective(uint key, out int value)
        {
            if (Overlay.Written.TryGetValue(key, out value)) return true;
            if (Overlay.Removed is not null && Overlay.Removed.Contains(key)) { value = 0; return false; }
            return Base.Map.TryGetValue(key, out value);
        }

        public int Count
        {
            get
            {
                int c = _count;
                if (c >= 0) return c;
                int extra = 0, removedBase = 0;
                var map = Base.Map;
                var order = Overlay.WrittenOrder;
                for (int i = 0; i < order.Length; i++)
                    if (!map.ContainsKey(order[i].Key)) extra++;
                if (Overlay.Removed is { Count: > 0 } rem)
                    foreach (uint key in rem)
                        if (map.ContainsKey(key)) removedBase++;
                return _count = Base.Pairs.Length - removedBase + extra;
            }
        }

        (uint Key, int Value)[] Materialize()
        {
            var pairs = new (uint Key, int Value)[Count];
            int i = 0;
            var basePairs = Base.Pairs;
            var written = Overlay.Written;
            var rem = Overlay.Removed;
            for (int j = 0; j < basePairs.Length; j++)
            {
                var p = basePairs[j];
                if (rem is not null && rem.Contains(p.Key)) continue;
                pairs[i++] = (p.Key, written.TryGetValue(p.Key, out int own) ? own : p.Value);
            }
            var order = Overlay.WrittenOrder;
            var map = Base.Map;
            for (int j = 0; j < order.Length; j++)
            {
                var p = order[j];
                if (!map.ContainsKey(p.Key)) pairs[i++] = p;
            }
            return pairs;
        }

        (uint Key, int Value)[] GetOrMaterialize()
        {
            if (Volatile.Read(ref _materialized) is { } cached) return cached;
            var arr = Materialize();
            Volatile.Write(ref _materialized, arr);
            return arr;
        }

        public (uint Key, int Value) this[int index] => GetOrMaterialize()[index];

        public IEnumerator<(uint Key, int Value)> GetEnumerator()
        {
            if (Volatile.Read(ref _materialized) is { } arr)
            {
                for (int i = 0; i < arr.Length; i++) yield return arr[i];
                yield break;
            }
            var basePairs = Base.Pairs;
            var written = Overlay.Written;
            var rem = Overlay.Removed;
            for (int j = 0; j < basePairs.Length; j++)
            {
                var p = basePairs[j];
                if (rem is not null && rem.Contains(p.Key)) continue;
                yield return (p.Key, written.TryGetValue(p.Key, out int own) ? own : p.Value);
            }
            var order = Overlay.WrittenOrder;
            var map = Base.Map;
            for (int j = 0; j < order.Length; j++)
            {
                var p = order[j];
                if (!map.ContainsKey(p.Key)) yield return p;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A stat write or removal in the order a skill's calculation applied it.</summary>
    internal readonly record struct SkillStatOp(uint Key, int Value, bool Remove);

    /// <summary>
    /// A skill's stats as its own writes over the player's final stats, without copying the player's dictionary. Reads of
    /// a key the skill has not written are recorded as dependencies of the skill; writes and removals are kept in order so
    /// the final ordered list can be produced directly (or replayed when a key was removed and written again).
    /// </summary>
    internal sealed class SkillStatMap : IReadOnlyDictionary<uint, int>
    {
        readonly IReadOnlyDictionary<uint, int> player;
        readonly Dictionary<uint, int>? baseMap;
        readonly SkillStatTracker? tracker;
        readonly Dictionary<uint, int> written = new(128);
        readonly HashSet<uint> removed = [];
        readonly List<SkillStatOp> log = new(128);
        bool reAdded;

        public SkillStatMap(IReadOnlyDictionary<uint, int> player, SkillStatTracker? tracker = null)
        {
            var source = player is TrackedStatMap tracked ? tracked.Inner : player;
            this.player = source;
            baseMap = source as Dictionary<uint, int>;
            this.tracker = tracker;
        }

        public SkillStatOp[] Log => [.. log];
        public HashSet<uint> LocalKeys
        {
            get
            {
                var keys = new HashSet<uint>(written.Keys);
                keys.UnionWith(removed);
                return keys;
            }
        }

        public void Set(uint key, int value)
        {
            if (removed.Count > 0 && removed.Remove(key)) reAdded = true;
            written[key] = value;
            log.Add(new(key, value, false));
        }

        bool TryRead(uint key, out int value)
        {
            if (written.TryGetValue(key, out value)) return true;
            if (removed.Count > 0 && removed.Contains(key)) { value = 0; return false; }
            tracker?.Read(key);
            return baseMap is not null ? baseMap.TryGetValue(key, out value) : player.TryGetValue(key, out value);
        }

        public int this[uint key]
        {
            get => TryRead(key, out int value) ? value : throw new KeyNotFoundException();
            set => Set(key, value);
        }

        public int GetValueOrDefault(uint key) => TryRead(key, out int value) ? value : 0;
        public int GetValueOrDefault(uint key, int defaultValue) => TryRead(key, out int value) ? value : defaultValue;
        public bool TryGetValue(uint key, out int value) => TryRead(key, out value);
        public bool ContainsKey(uint key) => TryRead(key, out _);

        public bool Remove(uint key)
        {
            if (!TryRead(key, out _)) { log.Add(new(key, 0, true)); return false; }
            written.Remove(key);
            removed.Add(key);
            log.Add(new(key, 0, true));
            return true;
        }

        public IEnumerable<uint> Keys { get { tracker?.ReadAll(); return PairsUntracked().Select(p => p.Key); } }
        public IEnumerable<int> Values { get { tracker?.ReadAll(); return PairsUntracked().Select(p => p.Value); } }
        public int Count { get { tracker?.ReadAll(); return PairsUntracked().Length; } }
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator()
        {
            tracker?.ReadAll();
            return PairsUntracked().Select(p => new KeyValuePair<uint, int>(p.Key, p.Value)).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // The skill's final ordered (key, value) list, without recording reads: the record carries every player stat.
        public (uint Key, int Value)[] PairsUntracked() => !reAdded
            ? FastPairs()
            : Replay(player, Log);

        /// <summary>Returns an overlay-backed stat list sharing <paramref name="baseStats"/> whenever no key was
        /// removed-and-readded (99.9% of skills), avoiding copying the ~350 player base stats per skill.</summary>
        public IReadOnlyList<(uint Key, int Value)> StatsListUntracked(SkillBaseStats? baseStats, out SkillStatOverlay? overlay)
        {
            if (reAdded || baseStats is null)
            {
                overlay = null;
                return PairsUntracked();
            }
            var order = new (uint Key, int Value)[written.Count];
            int i = 0;
            foreach (var (key, value) in written) order[i++] = (key, value);
            overlay = new SkillStatOverlay(written, order, removed.Count == 0 ? null : removed);
            return new OverlaySkillStats(baseStats, overlay);
        }

        public Dictionary<uint, int> ToDictionaryUntracked()
        {
            if (reAdded) return ReplayDict(player, Log);
            var values = new Dictionary<uint, int>(player.Count + written.Count);
            foreach (var (key, value) in player)
            {
                if (removed.Count > 0 && removed.Contains(key)) continue;
                values[key] = written.TryGetValue(key, out int own) ? own : value;
            }
            foreach (var (key, value) in written)
                if (!player.ContainsKey(key)) values[key] = value;
            return values;
        }

        (uint Key, int Value)[] FastPairs()
        {
            int extra = 0, removedBase = 0;
            foreach (var (key, _) in written)
                if (!player.ContainsKey(key)) extra++;
            if (removed.Count > 0)
                foreach (uint key in removed)
                    if (player.ContainsKey(key)) removedBase++;
            int count = player.Count - removedBase + extra;
            var pairs = new (uint Key, int Value)[count];
            int i = 0;
            foreach (var (key, value) in player)
            {
                if (removed.Count > 0 && removed.Contains(key)) continue;
                pairs[i++] = (key, written.TryGetValue(key, out int own) ? own : value);
            }
            foreach (var (key, value) in written)
                if (!player.ContainsKey(key)) pairs[i++] = (key, value);
            return pairs;
        }

        static Dictionary<uint, int> ReplayDict(IReadOnlyDictionary<uint, int> player, SkillStatOp[] log)
        {
            var values = new Dictionary<uint, int>(player.Count);
            foreach (var (key, value) in player) values[key] = value;
            foreach (var op in log)
                if (op.Remove) values.Remove(op.Key);
                else values[op.Key] = op.Value;
            return values;
        }

        // Rebuild the ordered (key, value) list from another player snapshot with this skill's cached writes.
        public static (uint Key, int Value)[] Replay(IReadOnlyDictionary<uint, int> player, SkillStatOp[] log)
        {
            var values = ReplayDict(player, log);
            var pairs = new (uint Key, int Value)[values.Count];
            int i = 0;
            foreach (var (key, value) in values) pairs[i++] = (key, value);
            return pairs;
        }
    }
}
