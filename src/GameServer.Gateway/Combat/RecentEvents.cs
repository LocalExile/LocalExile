using System.Collections.Immutable;
using System.Runtime.InteropServices;
/// <summary>
/// The events that happened to a character in the last four seconds, for the "recently" stats (issue #504). PoE's
/// "recently" is a fixed four-second window, the same one <see cref="RecentEnemyHits"/> already uses for the hits
/// taken: a stat whose id says <c>if you have crit recently</c> holds while the last such event is inside it.
/// <para>
/// Owned by one area connection. Frame work and stat queries can overlap. The keys are <see cref="StatConditions"/>'s
/// (<c>hit_enemy</c>, <c>killed_enemy</c>, …), so the stat layer can ask for exactly the ones it names.
/// </para>
/// </summary>
public sealed class RecentEvents
{
    /// <summary>The window every "recently" stat uses, in seconds.</summary>
    public const double WindowSeconds = RecentEnemyHits.RecentlySeconds;
    public const double EightSecondWindow = 8;

    // Longer or shorter windows requested by fx_modifiers or mods ("in the past 10 seconds"), registered per base event key.
    readonly record struct ExtraWindow(string DerivedKey, double Seconds);
    static readonly object ExtraGate = new();
    static readonly Dictionary<string, List<ExtraWindow>> _directWindows = new(StringComparer.Ordinal);
    static Dictionary<string, ExtraWindow[]> _tableWindows = new(StringComparer.Ordinal);
    static IReadOnlyDictionary<string, ExtraWindow[]> _extraWindows =
        System.Collections.Frozen.FrozenDictionary<string, ExtraWindow[]>.Empty;

    static void ValidateWindow(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Recent-event window duration must be finite and positive.");
    }

    /// <summary>The key an event uses for a custom duration other than PoE's standard four seconds.</summary>
    public static string WithinKey(string key, double seconds)
    {
        ValidateWindow(seconds);
        return $"{key}_past_{seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}_seconds";
    }

    /// <summary>Registers an additional retention window on <paramref name="key"/> and returns its derived event key.</summary>
    public static string AlsoWithin(string key, double seconds)
    {
        ValidateWindow(seconds);
        string derived = WithinKey(key, seconds);
        lock (ExtraGate)
        {
            if (!_directWindows.TryGetValue(key, out var list))
                _directWindows[key] = list = [];
            if (!list.Any(w => w.DerivedKey == derived))
            {
                list.Add(new(derived, seconds));
                PublishExtraWindowsLocked();
            }
        }
        return derived;
    }

    internal static void ReplaceTableExtraWindows(IEnumerable<(string Key, double Seconds)> windows)
    {
        var map = new Dictionary<string, List<ExtraWindow>>(StringComparer.Ordinal);
        foreach (var (key, seconds) in windows)
        {
            ValidateWindow(seconds);
            string derived = WithinKey(key, seconds);
            if (!map.TryGetValue(key, out var list))
                map[key] = list = [];
            if (!list.Any(w => w.DerivedKey == derived))
                list.Add(new(derived, seconds));
        }
        var compiled = new Dictionary<string, ExtraWindow[]>(map.Count, StringComparer.Ordinal);
        foreach (var (k, list) in map)
            compiled[k] = [.. list];
        lock (ExtraGate)
        {
            _tableWindows = compiled;
            PublishExtraWindowsLocked();
        }
    }

    internal static void ClearExtraWindows()
    {
        lock (ExtraGate)
        {
            _directWindows.Clear();
            _tableWindows = new(StringComparer.Ordinal);
            Volatile.Write(ref _extraWindows, System.Collections.Frozen.FrozenDictionary<string, ExtraWindow[]>.Empty);
        }
    }

    static void PublishExtraWindowsLocked()
    {
        if (_directWindows.Count == 0 && _tableWindows.Count == 0)
        {
            Volatile.Write(ref _extraWindows, System.Collections.Frozen.FrozenDictionary<string, ExtraWindow[]>.Empty);
            return;
        }
        var merged = new Dictionary<string, List<ExtraWindow>>(StringComparer.Ordinal);
        foreach (var (key, list) in _directWindows)
            merged[key] = [.. list];
        foreach (var (key, arr) in _tableWindows)
        {
            if (!merged.TryGetValue(key, out var list))
                merged[key] = [.. arr];
            else
                foreach (var w in arr)
                    if (!list.Any(existing => existing.DerivedKey == w.DerivedKey))
                        list.Add(w);
        }
        var frozen = System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(
            merged.Select(kv => new KeyValuePair<string, ExtraWindow[]>(kv.Key, [.. kv.Value])),
            StringComparer.Ordinal);
        Volatile.Write(ref _extraWindows, frozen);
    }

    // Keep the event and its window together during each read and write. Notify stat consumers after releasing the gate.
    readonly Lock gate = new();
    readonly Dictionary<string, double> last = new(StringComparer.Ordinal);
    readonly Dictionary<string, double> windows = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<(double At, long Amount)>> amounts = new(StringComparer.Ordinal);
    Dictionary<string, List<(int Kind, double At, double Retention)>>? indexed;
    Queue<double>? attackCriticals;
    long historyRevision;
    public long HistoryRevision => Volatile.Read(ref historyRevision);
    void BumpHistoryLocked() => Volatile.Write(ref historyRevision, historyRevision + 1);

    // Direct reads belong to the synchronous calculation on this thread. A cached snapshot keeps its own
    // membership reads, including absent keys, so a cache hit can recover them without rerunning the calculation.
    [ThreadStatic] static ReadScope? reading;
    public sealed class Dependencies
    {
        internal readonly string[] Keys, Amounts;
        internal readonly ImmutableHashSet<string> Membership;
        public bool ReadsHistory { get; }
        public bool ReadsSkillCrit { get; }

        internal Dependencies(ReadScope scope, ImmutableHashSet<string> membership)
            : this([.. scope.Keys], [.. scope.AmountKeys], membership, scope.History, scope.SkillCrit) { }

        internal Dependencies(string[] keys, string[] amounts, ImmutableHashSet<string> membership, bool readsHistory,
            bool readsSkillCrit)
        {
            Keys = keys;
            Amounts = amounts;
            Membership = membership;
            ReadsHistory = readsHistory;
            ReadsSkillCrit = readsSkillCrit;
        }

        public bool ReadsWindow(string key) => Membership.Contains(key) || Array.IndexOf(Keys, key) >= 0;
        public bool ReadsAmount(string key) => Array.IndexOf(Amounts, key) >= 0;
        public ReadOnlySpan<string> AmountKeys => Amounts;
    }

    // Reuse the scratch sets on the frame thread. Notifications on other threads see only immutable results.
    public sealed class ReadScope(RecentEvents owner) : IDisposable
    {
        ReadScope? outer;
        bool mergeIntoOuter;
        internal readonly RecentEvents Owner = owner;
        internal readonly HashSet<string> Keys = new(StringComparer.Ordinal), AmountKeys = new(StringComparer.Ordinal);
        internal bool History, SkillCrit;
        Dependencies? last;

        public ReadScope Begin(bool mergeIntoOuter = false)
        {
            Keys.Clear();
            AmountKeys.Clear();
            History = SkillCrit = false;
            this.mergeIntoOuter = mergeIntoOuter;
            outer = reading;
            return reading = this;
        }

        static bool SameKeys(HashSet<string> current, string[] previous)
        {
            if (current.Count != previous.Length) return false;
            foreach (string key in previous)
                if (!current.Contains(key)) return false;
            return true;
        }

        public Dependencies? CaptureDirect(IReadOnlySet<string>? alreadyTracked = null)
        {
            var membership = alreadyTracked is EventSnapshot tracked && ReferenceEquals(tracked.Owner, Owner)
                ? Volatile.Read(ref tracked.Reads)
                : ImmutableHashSet<string>.Empty;
            int extraCount = 0;
            foreach (string key in Keys)
                if (!membership.Contains(key)) extraCount++;
            if (extraCount == 0 && AmountKeys.Count == 0 && !History && !SkillCrit) return null;
            string[] extraKeys = extraCount == 0 ? [] : new string[extraCount];
            if (extraCount > 0)
            {
                int i = 0;
                foreach (string key in Keys)
                    if (!membership.Contains(key)) extraKeys[i++] = key;
            }
            return new(extraKeys, [.. AmountKeys], ImmutableHashSet<string>.Empty, History, SkillCrit);
        }

        public Dependencies? IncludingSnapshot(IReadOnlySet<string>? snapshot)
        {
            if (snapshot is not EventSnapshot tracked || !ReferenceEquals(tracked.Owner, Owner)) return null;
            var membership = Volatile.Read(ref tracked.Reads);
            if (last is null || !ReferenceEquals(last.Membership, membership)
                || last.ReadsHistory != History || last.ReadsSkillCrit != SkillCrit
                || !SameKeys(Keys, last.Keys) || !SameKeys(AmountKeys, last.Amounts))
                last = new(this, membership);
            return last;
        }

        public void Dispose()
        {
            if (mergeIntoOuter && outer is { } parent && ReferenceEquals(parent.Owner, Owner))
            {
                foreach (string key in Keys) parent.Keys.Add(key);
                foreach (string key in AmountKeys) parent.AmountKeys.Add(key);
                if (History) parent.History = true;
                if (SkillCrit) parent.SkillCrit = true;
            }
            reading = outer;
            outer = null;
            mergeIntoOuter = false;
        }
    }

    ReadScope? Reader => reading is { } scope && ReferenceEquals(scope.Owner, this) ? scope : null;
    void Read(string key) => Reader?.Keys.Add(key);

    /// <summary>Records a window-membership dependency on <paramref name="key"/> in the active <see cref="ReadScope"/>
    /// without re-acquiring the event lock (used by cached stat-source fast paths).</summary>
    public void NoteWindowRead(string key) => Read(key);

    public void RecordDependencies(Dependencies? dependencies)
    {
        if (dependencies is null || Reader is not { } scope) return;
        foreach (string key in dependencies.Keys) scope.Keys.Add(key);
        foreach (string key in dependencies.Amounts) scope.AmountKeys.Add(key);
        if (dependencies.ReadsHistory) scope.History = true;
        if (dependencies.ReadsSkillCrit) scope.SkillCrit = true;
    }

    // Raw history (including enumeration or timestamps) can depend on any write.
    public Action? HistoryChanged;
    void ReadHistory() { if (Reader is { } scope) scope.History = true; }

    sealed class EventSnapshot(RecentEvents owner) : HashSet<string>(StringComparer.Ordinal), IReadOnlySet<string>
    {
        internal readonly RecentEvents Owner = owner;
        internal ImmutableHashSet<string> Reads = ImmutableHashSet<string>.Empty;
        bool IReadOnlySet<string>.Contains(string key)
        {
            Owner.Read(key);
            if (!Volatile.Read(ref Reads).Contains(key))
                ImmutableInterlocked.Update(ref Reads, static (reads, key) => reads.Add(key), key);
            return Contains(key);
        }
    }

    public void RecordIndexed(string key, int kind, double now, double retention)
    {
        lock (gate)
        {
            var histories = indexed ??= new(StringComparer.Ordinal);
            if (!histories.TryGetValue(key, out var events)) histories[key] = events = [];
            int expired = 0;
            while (expired < events.Count && !Recent(events[expired].At, now, retention)) expired++;
            if (expired != 0) events.RemoveRange(0, expired);
            events.Add((kind, now, retention));
            BumpHistoryLocked();
        }
        HistoryChanged?.Invoke();
    }

    /// <summary>Count distinct kinds and total occurrences in the caller's windows, with the next relevant expiry.</summary>
    public (int Distinct, int Total, double? Expiry) CountIndexed(string key, double now,
        double distinctWindow, double totalWindow)
    {
        ReadHistory();
        lock (gate)
        {
            if (indexed is null || !indexed.TryGetValue(key, out var events)) return default;
            int distinct = 0, total = 0;
            double expiry = double.PositiveInfinity;
            for (int index = events.Count - 1; index >= 0; index--)
            {
                var (kind, at, _) = events[index];
                if (at > now) continue;
                if (totalWindow > 0 && Recent(at, now, totalWindow))
                {
                    total++;
                    expiry = Math.Min(expiry, at + totalWindow);
                }
                // The newest recent event of each kind counts once; the history is short, so a rescan costs no allocation.
                if (distinctWindow > 0 && Recent(at, now, distinctWindow) && !RecurredLater(events, index, kind, now, distinctWindow))
                {
                    distinct++;
                    expiry = Math.Min(expiry, at + distinctWindow);
                }
            }
            return (distinct, total, double.IsFinite(expiry) ? expiry : null);
        }
    }

    static bool RecurredLater(List<(int Kind, double At, double Retention)> events, int index, int kind, double now, double window)
    {
        for (int later = index + 1; later < events.Count; later++)
            if (events[later].Kind == kind && events[later].At <= now && Recent(events[later].At, now, window)) return true;
        return false;
    }

    // Amounts are recorded only at one authoritative commit per counted operation. Boolean observations may be
    // repeated by existing consumers without accidentally counting the same kill or payment twice.
    public void RecordAmount(string key, double now, long amount = 1)
    {
        if (amount <= 0) return;
        bool changed;
        lock (gate)
        {
            changed = RecordLocked(key, now, null);
            if (!amounts.TryGetValue(key, out var entries)) amounts[key] = entries = [];
            entries.RemoveAll(e => !Recent(e.At, now, WindowSeconds));
            entries.Add((now, amount));
            BumpHistoryLocked();
        }
        HistoryChanged?.Invoke();
        if (changed) NotifyWindowChanged(key);
        AmountChanged?.Invoke(key);
    }

    /// <summary>What happened changed: an event that had not happened recently did, or all were forgotten. (An event
    /// repeated within its window changes nothing a boolean condition reads until it ages out, which
    /// <see cref="NextExpiry"/> tells.)</summary>
    public Action? Changed;

    /// <summary>A boolean event or one of its derived windows changed. Null means all windows were cleared.</summary>
    public Action<string?>? WindowChanged;
    /// <summary>A new per-effect critical strike window opened.</summary>
    public Action? SkillCritChanged;

    void NotifyWindowChanged(string key)
    {
        if (WindowChanged is { } notify)
        {
            notify(key);
            if (Volatile.Read(ref _extraWindows).TryGetValue(key, out var extra))
                foreach (var window in extra) notify(window.DerivedKey);
        }
        Changed?.Invoke();
    }

    /// <summary>A counted recent amount changed for the given key; consumers only dirty cached stats that actually
    /// read that key's count.</summary>
    public Action<string>? AmountChanged;

    public long Amount(string key, double now)
    {
        Reader?.AmountKeys.Add(key);
        lock (gate) return amounts.TryGetValue(key, out var entries) ? SumAmount(entries, now) : 0;
    }

    public long AmountUntracked(string key, double now)
    {
        lock (gate) return amounts.TryGetValue(key, out var entries) ? SumAmount(entries, now) : 0;
    }

    static long SumAmount(List<(double At, long Amount)> entries, double now)
    {
        long total = 0;
        foreach (var (at, amount) in entries)
            if (at <= now && Recent(at, now, WindowSeconds))
                total = amount > long.MaxValue - total ? long.MaxValue : total + amount;
        return total;
    }

    public Dictionary<string, long> Amounts(double now)
    {
        ReadHistory();
        return AmountsUntracked(now);
    }

    public Dictionary<string, long> AmountsUntracked(double now)
    {
        var totals = new Dictionary<string, long>(StringComparer.Ordinal);
        lock (gate)
        {
            foreach (var (key, entries) in amounts)
            {
                entries.RemoveAll(e => !Recent(e.At, now, WindowSeconds));
                totals[key] = SumAmount(entries, now);
            }
        }
        return totals;
    }

    /// <summary>The next time any currently recent event leaves the window; callers use it to expire derived caches.</summary>
    public double? NextExpiry(double now)
    {
        ReadHistory();
        return NextExpiryUntracked(now);
    }

    public double? NextExpiryUntracked(double now)
    {
        double? expiry = null;
        lock (gate)
        {
            foreach (var (key, at) in last)
            {
                double window = Window(key);
                double candidate = at + window;
                if (Recent(at, now, window) && (expiry is null || candidate < expiry)) expiry = candidate;
            }
            foreach (var entries in amounts.Values)
            foreach (var entry in entries)
            {
                double candidate = entry.At + WindowSeconds;
                if (Recent(entry.At, now, WindowSeconds) && (expiry is null || candidate < expiry)) expiry = candidate;
            }
            foreach (double at in skillCrit.Values)
            {
                double candidate = at + EightSecondWindow;
                if (Recent(at, now, EightSecondWindow) && (expiry is null || candidate < expiry)) expiry = candidate;
            }
            if (indexed is not null)
                foreach (var events in indexed.Values)
                    foreach (var (_, at, retention) in events)
                    {
                        double candidate = at + retention;
                        if (Recent(at, now, retention) && (expiry is null || candidate < expiry)) expiry = candidate;
                    }
        }
        return expiry;
    }

    /// <summary>Records that the event happened now. Most recent events use PoE's four-second window; a data id that
    /// explicitly says eight seconds supplies that duration instead.</summary>
    public void Record(string key, double now, double? seconds = null)
    {
        bool changed;
        lock (gate)
        {
            if (seconds is null && windows.Count == 0 && Volatile.Read(ref _extraWindows).Count == 0)
            {
                ref double slot = ref CollectionsMarshal.GetValueRefOrAddDefault(last, key, out bool existed);
                changed = !(existed && Recent(slot, now, WindowSeconds));
                slot = now;
            }
            else changed = RecordLocked(key, now, seconds);
            BumpHistoryLocked();
        }
        HistoryChanged?.Invoke();
        if (changed) NotifyWindowChanged(key);
    }

    bool RecordLocked(string key, double now, double? seconds)
    {
        double window = windows.Count == 0 ? WindowSeconds : Window(key);
        ref double slot = ref CollectionsMarshal.GetValueRefOrAddDefault(last, key, out bool existed);
        bool happened = existed && Recent(slot, now, window);
        slot = now;
        if (seconds is double duration && duration > 0) windows[key] = duration;
        else if (windows.Count != 0) windows.Remove(key);
        var extraMap = Volatile.Read(ref _extraWindows);
        if (extraMap.Count > 0 && extraMap.TryGetValue(key, out var extra))
            foreach (var w in extra)
            {
                happened &= HappenedLocked(w.DerivedKey, now);
                last[w.DerivedKey] = now;
                windows[w.DerivedKey] = w.Seconds;
            }
        return !happened;
    }

    /// <summary>A successful player hit commits its direction and critical outcome. The eight-second key is separate
    /// from ordinary four-second crit so an explicit eight-second modifier changes neither every recent stat nor the
    /// ordinary window.</summary>
    public void RecordHit(double now, bool critical) => RecordHit(now, critical, attack: false);

    public void RecordHit(double now, bool critical, bool attack)
    {
        Record(StatConditions.HitEnemy, now);
        RecordCriticalOutcome(now, critical, attack);
    }

    public void RecordCriticalOutcome(double now, bool critical) => RecordCriticalOutcome(now, critical, attack: false);

    public void RecordCriticalOutcome(double now, bool critical, bool attack)
    {
        Record(critical ? StatConditions.Crit : StatConditions.NonCrit, now);
        if (!critical) return;
        Record(StatConditions.Crit8Seconds, now, EightSecondWindow);
        if (attack)
        {
            lock (gate)
            {
                TrimAttackCriticals(now);
                (attackCriticals ??= new()).Enqueue(now);
                BumpHistoryLocked();
            }
            HistoryChanged?.Invoke();
        }
    }

    public int RecentAttackCriticals(double now)
    {
        ReadHistory();
        lock (gate)
        {
            TrimAttackCriticals(now);
            return attackCriticals?.Count ?? 0;
        }
    }

    void TrimAttackCriticals(double now)
    {
        while (attackCriticals is not null && attackCriticals.TryPeek(out double at) && !Recent(at, now, WindowSeconds))
            attackCriticals.Dequeue();
    }

    // Elemental Overload's window is per skill (poewiki /wiki/Elemental_Overload): the skill that dealt the critical
    // strike, and all its uses including proxies, gain the bonus for eight seconds. Keyed by the skill's effect id, so a
    // totem's or a trap's critical strike opens the window for the player's skill of the same effect. Minions never call
    // this. The activating critical strike does not benefit: its damage is built before the crit is recorded here.
    readonly Dictionary<string, double> skillCrit = new(StringComparer.Ordinal);
    int skillCritVersion;
    long skillCritFingerprint;
    int skillCritFingerprintVersion;
    double skillCritFingerprintValidUntil = double.NegativeInfinity;

    public void RecordSkillCrit(string effect, double now, bool critical)
    {
        if (!critical || effect.Length == 0) return;
        bool opened;
        lock (gate)
        {
            opened = !(skillCrit.TryGetValue(effect, out double at) && Recent(at, now, EightSecondWindow));
            skillCrit[effect] = now;
            if (opened) skillCritVersion++;
            BumpHistoryLocked();
        }
        HistoryChanged?.Invoke();
        // Opening a new eight-second window changes what the derived caches read; refreshing an open window only
        // extends its expiry, which NextExpiry/NextSkillCritExpiry covers.
        if (opened)
        {
            SkillCritChanged?.Invoke();
            Changed?.Invoke();
        }
    }

    public bool SkillCritRecently(string effect, double now)
    {
        if (Reader is { } scope) scope.SkillCrit = true;
        if (effect.Length == 0) return false;
        lock (gate) return skillCrit.TryGetValue(effect, out double at) && Recent(at, now, EightSecondWindow);
    }

    /// <summary>When the earliest open Elemental Overload window ends, for expiry scheduling.</summary>
    public double? NextSkillCritExpiry(double now)
    {
        ReadHistory();
        lock (gate)
        {
            double? expiry = null;
            foreach (double at in skillCrit.Values)
            {
                double candidate = at + EightSecondWindow;
                if (Recent(at, now, EightSecondWindow) && (expiry is null || candidate < expiry)) expiry = candidate;
            }
            return expiry;
        }
    }

    /// <summary>A fingerprint of the effects whose Elemental Overload window is open at <paramref name="now"/>: a
    /// change of the open window set (not a mere refresh of the same window) changes it, for skill-record caches.</summary>
    public long ActiveSkillCritFingerprint(double now)
    {
        if (Reader is { } scope) scope.SkillCrit = true;
        lock (gate)
        {
            if (skillCritVersion == skillCritFingerprintVersion && now < skillCritFingerprintValidUntil)
                return skillCritFingerprint;
            long hash = 0;
            double validUntil = double.PositiveInfinity;
            foreach (var (effect, at) in skillCrit)
                if (Recent(at, now, EightSecondWindow))
                {
                    hash ^= (long)(StringComparer.Ordinal.GetHashCode(effect) & 0xffffffffL) << 1 | 1L;
                    double ends = at + EightSecondWindow;
                    if (ends < validUntil) validUntil = ends;
                }
            skillCritFingerprint = hash;
            skillCritFingerprintVersion = skillCritVersion;
            skillCritFingerprintValidUntil = validUntil;
            return hash;
        }
    }

    double Window(string key) => windows.Count == 0 ? WindowSeconds : windows.GetValueOrDefault(key, WindowSeconds);
    // Checking both equivalent forms keeps exact deadlines stable whether the caller spelled them as at + window or
    // now - window, without a tolerance that would keep a just-expired count or cache input alive.
    static bool Recent(double at, double now, double window) => now < at + window && now - at < window;

    /// <summary>Whether the event happened within its window.</summary>
    public bool Happened(string key, double now)
    {
        Read(key);
        lock (gate) return HappenedLocked(key, now);
    }

    public bool HappenedUntracked(string key, double now)
    {
        lock (gate) return HappenedLocked(key, now);
    }

    /// <summary>Checks whether the currently active recent events equal <paramref name="expected"/> without allocating
    /// a snapshot set or recording membership reads on <paramref name="expected"/>.</summary>
    public bool MatchesSnapshot(IReadOnlySet<string> expected, double now)
    {
        var raw = expected as EventSnapshot;
        int active = 0;
        lock (gate)
        {
            foreach (var (key, at) in last)
            {
                if (!Recent(at, now, Window(key))) continue;
                bool present = raw is not null ? ((HashSet<string>)raw).Contains(key) : expected.Contains(key);
                if (!present) return false;
                active++;
            }
        }
        return active == expected.Count;
    }

    bool HappenedLocked(string key, double now) =>
        last.TryGetValue(key, out double at)
        && Recent(at, now, windows.Count == 0 ? WindowSeconds : windows.GetValueOrDefault(key, WindowSeconds));

    public (double From, double Until)? LastWindow(string key)
    {
        Read(key);
        ReadHistory();
        lock (gate) return last.TryGetValue(key, out double at) ? (at, at + Window(key)) : null;
    }

    /// <summary>Every key that happened within the window, for a <c>StatConditions.Subject</c>. A key whose event never
    /// happened, or whose last one has aged out, is absent, which is what a "not X recently" stat reads as true.</summary>
    public IReadOnlySet<string> Snapshot(double now)
    {
        ReadHistory();
        return SnapshotUntracked(now);
    }

    public IReadOnlySet<string> SnapshotUntracked(double now)
    {
        var set = new EventSnapshot(this);
        lock (gate)
        {
            foreach (var (key, at) in last)
                if (Recent(at, now, Window(key))) set.Add(key);
        }
        return set;
    }

    /// <summary>Removes the pending event and its window data when an admitted skill consumes it.</summary>
    public void Forget(string key)
    {
        bool removed, removedAmount;
        var extraMap = Volatile.Read(ref _extraWindows);
        ExtraWindow[]? extra = extraMap.Count > 0 && extraMap.TryGetValue(key, out var list) ? list : null;
        lock (gate)
        {
            removed = last.Remove(key);
            windows.Remove(key);
            removedAmount = amounts.Remove(key);
            if (extra is not null)
                foreach (var w in extra)
                {
                    removed |= last.Remove(w.DerivedKey);
                    windows.Remove(w.DerivedKey);
                    amounts.Remove(w.DerivedKey);
                }
            if (removed || removedAmount) BumpHistoryLocked();
        }
        if (removed || removedAmount) HistoryChanged?.Invoke();
        if (removed) NotifyWindowChanged(key);
        if (removedAmount) AmountChanged?.Invoke(key);
    }

    /// <summary>Forgets every event (a new area, a death, a login).</summary>
    public void Clear()
    {
        lock (gate)
        {
            last.Clear();
            windows.Clear();
            amounts.Clear();
            attackCriticals?.Clear();
            indexed?.Clear();
            BumpHistoryLocked();
        }
        WindowChanged?.Invoke(null);
        Changed?.Invoke();
    }
}
