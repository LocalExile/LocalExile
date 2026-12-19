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
    Dictionary<string, List<(int Kind, double At)>>? indexed;
    Queue<double>? attackCriticals;

    public void RecordIndexed(string key, int kind, double now, double retention)
    {
        lock (gate)
        {
            var histories = indexed ??= new(StringComparer.Ordinal);
            if (!histories.TryGetValue(key, out var events)) histories[key] = events = [];
            int expired = 0;
            while (expired < events.Count && !Recent(events[expired].At, now, retention)) expired++;
            if (expired != 0) events.RemoveRange(0, expired);
            events.Add((kind, now));
        }
    }

    /// <summary>Count distinct kinds and total occurrences in the caller's windows, with the next relevant expiry.</summary>
    public (int Distinct, int Total, double? Expiry) CountIndexed(string key, double now,
        double distinctWindow, double totalWindow)
    {
        lock (gate)
        {
            if (indexed is null || !indexed.TryGetValue(key, out var events)) return default;
            int distinct = 0, total = 0;
            double expiry = double.PositiveInfinity;
            for (int index = events.Count - 1; index >= 0; index--)
            {
                var (kind, at) = events[index];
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

    static bool RecurredLater(List<(int Kind, double At)> events, int index, int kind, double now, double window)
    {
        for (int later = index + 1; later < events.Count; later++)
            if (events[later].Kind == kind && events[later].At <= now && Recent(events[later].At, now, window)) return true;
        return false;
    }

    [ThreadStatic] static HashSet<string>? _recordingEvents;
    [ThreadStatic] static HashSet<string>? _recordingAmounts;
    [ThreadStatic] static RecentEvents? _recordingTarget;

    public static (RecentEvents? PrevTarget, HashSet<string>? PrevEvents, HashSet<string>? PrevAmounts) BeginReadTracking(
        RecentEvents target, HashSet<string> events, HashSet<string> amounts)
    {
        var prev = (_recordingTarget, _recordingEvents, _recordingAmounts);
        _recordingTarget = target;
        _recordingEvents = events;
        _recordingAmounts = amounts;
        return prev;
    }

    public static void EndReadTracking((RecentEvents? PrevTarget, HashSet<string>? PrevEvents, HashSet<string>? PrevAmounts) prev) =>
        (_recordingTarget, _recordingEvents, _recordingAmounts) = prev;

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
        }
        if (changed) { Changed?.Invoke(); KeyChanged?.Invoke(key); }
        AmountChanged?.Invoke(key);
    }

    /// <summary>What happened changed: an event that had not happened recently did, or all were forgotten. (An event
    /// repeated within its window changes nothing a boolean condition reads until it ages out, which
    /// <see cref="NextExpiry"/> tells.)</summary>
    public Action? Changed;

    /// <summary>Key-specific change notification for consumers that track exactly which recent-event keys they read.
    /// A null key means all events were cleared.</summary>
    public Action<string?>? KeyChanged;

    /// <summary>A counted recent amount increased for the given key; consumers only dirty cached stats that actually
    /// read that key's count.</summary>
    public Action<string>? AmountChanged;

    public long Amount(string key, double now)
    {
        if (ReferenceEquals(_recordingTarget, this)) _recordingAmounts?.Add(key);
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
        }
        return expiry;
    }

    /// <summary>The next time any watched recent event or recent amount leaves its window.</summary>
    public double? NextExpiryFor(double now, Func<string, bool> eventFilter, Func<string, bool> amountFilter)
    {
        double? expiry = null;
        lock (gate)
        {
            foreach (var (key, at) in last)
            {
                if (!eventFilter(key)) continue;
                double window = Window(key);
                double candidate = at + window;
                if (Recent(at, now, window) && (expiry is null || candidate < expiry)) expiry = candidate;
            }
            foreach (var (key, entries) in amounts)
            {
                if (!amountFilter(key)) continue;
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    double candidate = entry.At + WindowSeconds;
                    if (Recent(entry.At, now, WindowSeconds) && (expiry is null || candidate < expiry)) expiry = candidate;
                }
            }
        }
        return expiry;
    }

    /// <summary>Records that the event happened now. Most recent events use PoE's four-second window; a data id that
    /// explicitly says eight seconds supplies that duration instead.</summary>
    public void Record(string key, double now, double? seconds = null)
    {
        bool changed;
        lock (gate) changed = RecordLocked(key, now, seconds);
        if (changed) { Changed?.Invoke(); KeyChanged?.Invoke(key); }
    }

    bool RecordLocked(string key, double now, double? seconds)
    {
        if (last.TryGetValue(key, out double prev) && prev == now)
        {
            if (seconds is null)
            {
                if (!windows.ContainsKey(key)) return false;
            }
            else if (seconds.Value > 0 && windows.TryGetValue(key, out double w) && w == seconds.Value)
                return false;
        }
        bool happened = HappenedLocked(key, now);
        last[key] = now;
        if (seconds is double duration && duration > 0) windows[key] = duration;
        else windows.Remove(key);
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
        bool hitChanged, critChanged, crit8Changed = false;
        string critKey = critical ? StatConditions.Crit : StatConditions.NonCrit;
        lock (gate)
        {
            hitChanged = RecordLocked(StatConditions.HitEnemy, now, null);
            critChanged = RecordLocked(critKey, now, null);
            if (critical)
            {
                crit8Changed = RecordLocked(StatConditions.Crit8Seconds, now, EightSecondWindow);
                if (attack)
                {
                    TrimAttackCriticals(now);
                    (attackCriticals ??= new()).Enqueue(now);
                }
            }
        }
        if (hitChanged || critChanged || crit8Changed)
        {
            Changed?.Invoke();
            if (KeyChanged is { } kc)
            {
                if (hitChanged) kc(StatConditions.HitEnemy);
                if (critChanged) kc(critKey);
                if (crit8Changed) kc(StatConditions.Crit8Seconds);
            }
        }
    }

    public void RecordCriticalOutcome(double now, bool critical) => RecordCriticalOutcome(now, critical, attack: false);

    public void RecordCriticalOutcome(double now, bool critical, bool attack)
    {
        bool critChanged, crit8Changed = false;
        string critKey = critical ? StatConditions.Crit : StatConditions.NonCrit;
        lock (gate)
        {
            critChanged = RecordLocked(critKey, now, null);
            if (critical)
            {
                crit8Changed = RecordLocked(StatConditions.Crit8Seconds, now, EightSecondWindow);
                if (attack)
                {
                    TrimAttackCriticals(now);
                    (attackCriticals ??= new()).Enqueue(now);
                }
            }
        }
        if (critChanged || crit8Changed)
        {
            Changed?.Invoke();
            if (KeyChanged is { } kc)
            {
                if (critChanged) kc(critKey);
                if (crit8Changed) kc(StatConditions.Crit8Seconds);
            }
        }
    }

    public int RecentAttackCriticals(double now)
    {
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

    public void RecordSkillCrit(string effect, double now, bool critical)
    {
        if (!critical || effect.Length == 0) return;
        lock (gate) skillCrit[effect] = now;
    }

    public bool SkillCritRecently(string effect, double now)
    {
        if (effect.Length == 0) return false;
        lock (gate) return skillCrit.TryGetValue(effect, out double at) && Recent(at, now, EightSecondWindow);
    }

    double Window(string key) => windows.GetValueOrDefault(key, WindowSeconds);
    // Checking both equivalent forms keeps exact deadlines stable whether the caller spelled them as at + window or
    // now - window, without a tolerance that would keep a just-expired count or cache input alive.
    static bool Recent(double at, double now, double window) => now < at + window && now - at < window;

    /// <summary>Whether the event happened within its window.</summary>
    public bool Happened(string key, double now)
    {
        if (ReferenceEquals(_recordingTarget, this)) _recordingEvents?.Add(key);
        lock (gate) return HappenedLocked(key, now);
    }

    bool HappenedLocked(string key, double now) => last.TryGetValue(key, out double at) && Recent(at, now, Window(key));

    public (double From, double Until)? LastWindow(string key)
    {
        if (ReferenceEquals(_recordingTarget, this)) _recordingEvents?.Add(key);
        lock (gate) return last.TryGetValue(key, out double at) ? (at, at + Window(key)) : null;
    }

    /// <summary>Single-lock snapshot of active events, next expiry, recent amounts, and the last totem-summon window
    /// for <c>EquipmentStatSources</c> / <c>ItemConditionFlags</c>.</summary>
    public readonly record struct ConditionCapture(
        IReadOnlySet<string> Active,
        double? NextExpiry,
        Dictionary<string, long> Amounts,
        (double From, double Until)? SummonedTotemWindow);

    static readonly IReadOnlySet<string> EmptyActive =
        System.Collections.Frozen.FrozenSet<string>.Empty;

    public ConditionCapture CaptureForConditions(double now)
    {
        HashSet<string>? set = null;
        double? expiry = null;
        Dictionary<string, long> totals;
        (double From, double Until)? totemWindow = null;
        lock (gate)
        {
            if (last.Count > 0)
            {
                foreach (var (key, at) in last)
                {
                    double window = Window(key);
                    if (Recent(at, now, window))
                    {
                        (set ??= new HashSet<string>(last.Count, StringComparer.Ordinal)).Add(key);
                        double candidate = at + window;
                        if (expiry is null || candidate < expiry) expiry = candidate;
                    }
                    if (key == StatConditions.SummonedTotem)
                        totemWindow = (at, at + window);
                }
            }
            totals = new Dictionary<string, long>(amounts.Count + 16, StringComparer.Ordinal);
            if (amounts.Count > 0)
            {
                foreach (var (key, entries) in amounts)
                {
                    entries.RemoveAll(e => !Recent(e.At, now, WindowSeconds));
                    long total = 0;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var (at, amount) = entries[i];
                        if (at <= now && Recent(at, now, WindowSeconds))
                        {
                            total = amount > long.MaxValue - total ? long.MaxValue : total + amount;
                            double candidate = at + WindowSeconds;
                            if (expiry is null || candidate < expiry) expiry = candidate;
                        }
                    }
                    totals[key] = total;
                }
            }
        }
        return new(set ?? EmptyActive, expiry, totals, totemWindow);
    }

    /// <summary>Zero-allocation check whether the currently active recent-event set equals <paramref name="expected"/>.</summary>
    public bool MatchesActiveSet(double now, IReadOnlySet<string> expected)
    {
        lock (gate)
        {
            int activeCount = 0;
            foreach (var (key, at) in last)
            {
                if (!Recent(at, now, Window(key))) continue;
                if (!expected.Contains(key)) return false;
                activeCount++;
            }
            return activeCount == expected.Count;
        }
    }

    /// <summary>Zero-allocation read of one recent-amount sum within the 4-second window.</summary>
    public long AmountFast(string key, double now)
    {
        lock (gate)
        {
            if (!amounts.TryGetValue(key, out var entries) || entries.Count == 0) return 0;
            long total = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                var (at, amount) = entries[i];
                if (at <= now && Recent(at, now, WindowSeconds))
                    total = amount > long.MaxValue - total ? long.MaxValue : total + amount;
            }
            return total;
        }
    }

    /// <summary>Every key that happened within the window, for a <c>StatConditions.Subject</c>. A key whose event never
    /// happened, or whose last one has aged out, is absent, which is what a "not X recently" stat reads as true.</summary>
    public IReadOnlySet<string> Snapshot(double now)
    {
        HashSet<string>? set = null;
        lock (gate)
        {
            foreach (var (key, at) in last)
                if (Recent(at, now, Window(key)))
                    (set ??= new HashSet<string>(last.Count, StringComparer.Ordinal)).Add(key);
        }
        return set ?? EmptyActive;
    }

    /// <summary>Removes the pending event and its window data when an admitted skill consumes it.</summary>
    public void Forget(string key)
    {
        bool removed;
        var extraMap = Volatile.Read(ref _extraWindows);
        ExtraWindow[]? extra = extraMap.Count > 0 && extraMap.TryGetValue(key, out var list) ? list : null;
        lock (gate)
        {
            removed = last.Remove(key);
            windows.Remove(key);
            amounts.Remove(key);
            if (extra is not null)
                foreach (var w in extra)
                {
                    removed |= last.Remove(w.DerivedKey);
                    windows.Remove(w.DerivedKey);
                    amounts.Remove(w.DerivedKey);
                }
        }
        if (removed) { Changed?.Invoke(); KeyChanged?.Invoke(key); }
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
        }
        Changed?.Invoke();
        KeyChanged?.Invoke(null);
    }
}
