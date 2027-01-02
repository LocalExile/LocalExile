using GameServer.Core.World;

/// <summary>
/// Timed ailments of kinds the rules define (a kind is a number the rules give it; the framework names none). Each
/// instance keeps its own magnitude and end; the strongest of a kind applies, whoever added it, and an instance that is
/// weaker and also ends sooner is dropped, as it can never be the strongest again. One store per monster (shared by
/// every connection in its instance) and one per player. Its own lock guards it; times are on its owner's pauseable
/// clock, and <see cref="SetExpiryRate"/> retimes them as the other ailments are.
/// </summary>
public sealed class RuleAilments
{
    public sealed record Instance(int Kind, double From, double Until, double Magnitude)
    {
        public bool AllowsExtraInstance { get; init; }
        public uint Source { get; init; }
    }

    // A held effect owned by an external source; extending it changes only Until, without allocating or firing Changed.
    sealed class Held(int kind, double from, double until, double magnitude, uint source)
    {
        public readonly int Kind = kind;
        public readonly double From = from;
        public double Until = until;
        public readonly double Magnitude = magnitude;
        public readonly uint Source = source;
    }

    readonly List<Instance> instances = [];
    Dictionary<(int Kind, uint Source), Held>? held;
    // What was last presented of each kind (Present): its strongest magnitude, truncated.
    readonly Dictionary<int, int> shown = [];
    double expiryRate = 1;
    // Active and held entries, published for Magnitude's and Idle's lock-free empty checks.
    int count;
    int shownCount;

    // Monster damage can settle after presentation or a replacement retired an instance.
    // Historical entries do not keep the store active or take part in retiming.
    internal bool TrackElapsed { get; init; }
    List<Instance>? elapsed;
    double lastEnd = double.NegativeInfinity;

    void Archive(Instance effect, double now)
    {
        double end = Math.Min(now, effect.Until);
        if (!TrackElapsed || !(effect.From < end) || end <= now - 10) return;
        elapsed ??= [];
        for (int i = elapsed.Count - 1; i >= 0; i--)
            if (elapsed[i].Until <= now - 10) elapsed.RemoveAt(i);
        elapsed.Add(end == effect.Until ? effect : effect with { Until = end });
        Volatile.Write(ref lastEnd, Math.Max(lastEnd, end));
    }

    void ArchiveHold(Held effect, double now)
    {
        if (TrackElapsed && double.IsFinite(now))
            Archive(new(effect.Kind, effect.From, effect.Until, effect.Magnitude) { Source = effect.Source }, now);
    }

    /// <summary>An ailment was added, updated, removed, or retimed (the presentation that shows it follows).</summary>
    public Action? Changed;

    public void CollectPeriods(double from, double until, List<(double From, double Until)> periods, Func<int, bool> include)
    {
        void Add(int kind, double start, double end, double magnitude)
        {
            if (include(kind) && magnitude > 0 && start < until && end > from) periods.Add((start, end));
        }
        lock (instances)
        {
            foreach (var e in instances) Add(e.Kind, e.From, e.Until, e.Magnitude);
            if (held is not null) foreach (var e in held.Values) Add(e.Kind, e.From, e.Until, e.Magnitude);
        }
    }

    /// <summary>The next start or end within the stored intervals, including effects held by an aura.</summary>
    public double NextChangeAt(double now, Func<int, bool> include)
    {
        if (Volatile.Read(ref count) == 0 && now >= Volatile.Read(ref lastEnd)) return double.PositiveInfinity;
        double next = double.PositiveInfinity;
        void Check(int kind, double from, double until)
        {
            if (!include(kind)) return;
            if (from > now) next = Math.Min(next, from);
            else if (until > now) next = Math.Min(next, until);
        }
        lock (instances)
        {
            foreach (var e in instances) Check(e.Kind, e.From, e.Until);
            if (now < lastEnd && elapsed is not null)
                foreach (var e in elapsed) Check(e.Kind, e.From, e.Until);
            if (held is not null) foreach (var e in held.Values) Check(e.Kind, e.From, e.Until);
        }
        return next;
    }

    /// <summary>Nothing runs and nothing is shown.</summary>
    public bool Idle => Volatile.Read(ref count) == 0 && Volatile.Read(ref shownCount) == 0;

    /// <summary>The strongest running magnitude of <paramref name="kind"/> at <paramref name="now"/> (0 without one, or
    /// without a time).</summary>
    public double Magnitude(int kind, double now)
    {
        // Read on every hit (resistances, critical chance); most stores are empty. A stale count only delays by one read.
        if (Volatile.Read(ref count) == 0 && now >= Volatile.Read(ref lastEnd)) return 0;
        lock (instances)
        {
            double strongest = 0, strongestExtra = 0, secondExtra = 0;
            foreach (var e in instances) Consider(e);
            if (now < lastEnd && elapsed is not null)
                foreach (var e in elapsed) Consider(e);

            void Consider(Instance e)
            {
                if (e.Kind != kind || !(e.From <= now && now < e.Until)) return;
                if (!e.AllowsExtraInstance) strongest = Math.Max(strongest, e.Magnitude);
                else if (e.Magnitude >= strongestExtra) (strongestExtra, secondExtra) = (e.Magnitude, strongestExtra);
                else secondExtra = Math.Max(secondExtra, e.Magnitude);
            }
            if (held is not null)
                foreach (var e in held.Values)
                    if (e.Kind == kind && e.From <= now && now < e.Until) strongest = Math.Max(strongest, e.Magnitude);
            return strongestExtra + Math.Max(strongest, secondExtra);
        }
    }

    /// <summary>When the strongest active instance of <paramref name="kind"/> ends (<see cref="double.PositiveInfinity"/>
    /// while held indefinitely, <see cref="double.NegativeInfinity"/> when inactive).</summary>
    public double Until(int kind, double now)
    {
        if (Volatile.Read(ref count) == 0) return double.NegativeInfinity;
        lock (instances)
        {
            double bestMag = -1;
            double bestUntil = double.NegativeInfinity;
            void Consider(int entryKind, double from, double until, double magnitude)
            {
                if (entryKind != kind || !(from <= now && now < until)) return;
                int cmp = magnitude.CompareTo(bestMag);
                if (cmp > 0 || cmp == 0 && until > bestUntil)
                {
                    bestMag = magnitude;
                    bestUntil = until;
                }
            }
            foreach (var e in instances) Consider(e.Kind, e.From, e.Until, e.Magnitude);
            if (held is not null)
                foreach (var e in held.Values) Consider(e.Kind, e.From, e.Until, e.Magnitude);
            return bestUntil;
        }
    }

    /// <summary>The next active instance expiry for this kind, if one exists.</summary>
    public double? NextExpiry(int kind, double now)
    {
        if (Volatile.Read(ref count) == 0) return null;
        lock (instances)
        {
            double next = double.PositiveInfinity;
            foreach (var e in instances)
                if (e.Kind == kind && e.From <= now && e.Until > now) next = Math.Min(next, e.Until);
            if (held is not null)
                foreach (var e in held.Values)
                    if (e.Kind == kind && e.From <= now && e.Until > now) next = Math.Min(next, e.Until);
            return double.IsFinite(next) ? next : null;
        }
    }

    /// <summary>Adds an instance starting at <paramref name="now"/> that lasts <paramref name="seconds"/> (already
    /// through the rules' duration modifiers) at the current expiry rate. Returns it, or null when its magnitude or
    /// duration is not positive.</summary>
    public bool ActiveFrom(int kind, uint source, double now)
    {
        if (Volatile.Read(ref count) == 0 && now >= Volatile.Read(ref lastEnd)) return false;
        lock (instances)
        {
            foreach (var e in instances)
                if (e.Kind == kind && e.Source == source && e.From <= now && now < e.Until) return true;
            if (now < lastEnd && elapsed is not null)
                foreach (var e in elapsed)
                    if (e.Kind == kind && e.Source == source && e.From <= now && now < e.Until) return true;
            if (held is not null)
                foreach (var e in held.Values)
                    if (e.Kind == kind && e.Source == source && e.From <= now && now < e.Until) return true;
            return false;
        }
    }

    static readonly string[] DurationInputs = ["seconds", "rate"],
        RateInputs = ["rate"];

    public Instance? Add(int kind, double now, double seconds, double magnitude, bool allowsExtraInstance = false, uint source = 0)
    {
        if (!(magnitude > 0) || !(seconds > 0) || double.IsNaN(now)) return null;
        Instance added;
        lock (instances)
        {
            double duration = seconds / expiryRate;
            if (Quantities.HasOverrides)
                duration = Quantities.OfDouble("rule_ailment_duration", duration, DurationInputs, [seconds, expiryRate]);
            if (!(duration > 0)) return null;
            added = new Instance(kind, now, now + duration, magnitude) { AllowsExtraInstance = allowsExtraInstance, Source = source };
            instances.RemoveAll(e =>
            {
                if (e.Until > now && (e.AllowsExtraInstance || allowsExtraInstance || e.Kind != kind
                    || e.Source != source
                    || e.Magnitude > magnitude || e.Until > added.Until)) return false;
                Archive(e, now);
                return true;
            });
            instances.Add(added);
            count = instances.Count + (held?.Count ?? 0);
        }
        Changed?.Invoke();
        return added;
    }

    /// <summary>Holds an effect while an external source reaches the target, without changing timed applications.</summary>
    public void Hold(int kind, uint source, double now, double until, double magnitude) =>
        Hold(kind, source, now, until, magnitude, source);

    /// <summary>Use the object as the release key and its owner for credit.</summary>
    public void Hold(int kind, uint source, double now, double until, double magnitude, uint owner) =>
        Hold(kind, source, now, until, magnitude, owner, 0);

    /// <summary>As <see cref="Hold(int, uint, double, double, double, uint)"/>; when <paramref name="renewWithin"/> is
    /// positive, a still-running hold with more time left than that is left alone, so an aura renews only near its end.
    /// Extending an active hold of the same owner and magnitude updates it in place without firing Changed.</summary>
    public void Hold(int kind, uint source, double now, double until, double magnitude, uint owner, double renewWithin)
    {
        bool changed = false;
        lock (instances)
        {
            if (magnitude > 0 && now < until)
            {
                held ??= [];
                var key = (kind, source);
                if (held.TryGetValue(key, out var current) && current.Source == owner && current.Magnitude == magnitude
                    && current.From <= now && now < current.Until)
                {
                    if (until < current.Until)
                    {
                        current.Until = until;
                        changed = true;
                    }
                    else if (until > current.Until && (renewWithin <= 0 || current.Until <= now + renewWithin))
                        current.Until = until;
                }
                else
                {
                    if (current is not null) ArchiveHold(current, now);
                    held[key] = new Held(kind, now, until, magnitude, owner);
                    changed = true;
                }
            }
            else if (held is not null && held.Remove((kind, source), out var removed))
            {
                ArchiveHold(removed, now);
                changed = true;
            }
            count = instances.Count + (held?.Count ?? 0);
        }
        if (changed) Changed?.Invoke();
    }

    public void Release(int kind, uint source) => Release(kind, source, double.NaN);

    public void Release(int kind, uint source, double now)
    {
        bool changed;
        lock (instances)
        {
            changed = false;
            if (held is not null && held.Remove((kind, source), out var removed))
            {
                ArchiveHold(removed, now);
                changed = true;
            }
            count = instances.Count + (held?.Count ?? 0);
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>The owner's effects now expire at <paramref name="rate"/> (at least a quarter of the normal speed).</summary>
    public void SetExpiryRate(double now, double rate)
    {
        bool retimed;
        lock (instances)
        {
            double clamped = Math.Max(.25, rate);
            if (Quantities.HasOverrides)
                clamped = Math.Max(.25, Quantities.OfDouble("rule_ailment_expiry_rate", clamped, RateInputs, [rate]));
            retimed = clamped != expiryRate && instances.Count > 0;
            for (int i = 0; i < instances.Count; i++)
            {
                var e = instances[i];
                instances[i] = e with { Until = RecipientEffectTime.RetimedDeadline(e.Until, Math.Max(now, e.From), expiryRate, clamped) };
            }
            expiryRate = clamped;
        }
        if (retimed) Changed?.Invoke();
    }

    /// <summary>Removes every instance of one ailment kind. Presentation clears the old buff on its next pass.</summary>
    public void Remove(int kind)
    {
        bool removed;
        lock (instances)
        {
            removed = instances.RemoveAll(e => e.Kind == kind) > 0;
            if (held is not null)
                foreach (var (key, _) in held)
                    if (key.Kind == kind) removed |= held.Remove(key);
            count = instances.Count + (held?.Count ?? 0);
        }
        if (removed) Changed?.Invoke();
    }

    /// <summary>Ends every instance; the next <see cref="Present"/> reports the kinds that were shown as gone.</summary>
    public void Clear()
    {
        bool had;
        lock (instances)
        {
            had = instances.Count > 0 || held is { Count: > 0 };
            instances.Clear();
            elapsed?.Clear();
            lastEnd = double.NegativeInfinity;
            held?.Clear();
            count = 0;
        }
        if (had) Changed?.Invoke();
    }

    /// <summary>Removes active instances of the specified kind and leaves other kinds and future effects alone.</summary>
    public bool RemoveActive(int kind, double now)
    {
        int removed;
        lock (instances)
        {
            removed = instances.RemoveAll(e =>
            {
                if (e.Kind != kind || !(e.From <= now && now < e.Until)) return false;
                Archive(e, now);
                return true;
            });
            if (held is not null)
                foreach (var (key, e) in held)
                    if (key.Kind == kind && e.From <= now && now < e.Until && held.Remove(key))
                    {
                        ArchiveHold(e, now);
                        removed++;
                    }
            count = instances.Count + (held?.Count ?? 0);
        }
        if (removed > 0) Changed?.Invoke();
        return removed > 0;
    }

    /// <summary>The kinds whose strongest magnitude (truncated) at <paramref name="now"/> differs from what was last
    /// presented, with the old and new values (0: none), in kind order; expired instances are dropped.</summary>
    public List<(int Kind, int Was, int Now)> Present(double now)
    {
        lock (instances)
        {
            instances.RemoveAll(e =>
            {
                if (e.Until > now) return false;
                Archive(e, now);
                return true;
            });
            if (held is not null)
                foreach (var (key, value) in held)
                    if (value.Until <= now && held.Remove(key)) ArchiveHold(value, now);
            count = instances.Count + (held?.Count ?? 0);
            var changes = new List<(int, int, int)>();
            foreach (int kind in instances.Select(e => e.Kind).Concat(held?.Keys.Select(key => key.Kind) ?? []).Concat(shown.Keys).Distinct().Order().ToList())
            {
                int magnitude = (int)Magnitude(kind, now);
                int was = shown.GetValueOrDefault(kind);
                if (magnitude == was) continue;
                if (magnitude > 0) shown[kind] = magnitude;
                else shown.Remove(kind);
                changes.Add((kind, was, magnitude));
            }
            Volatile.Write(ref shownCount, shown.Count);
            return changes;
        }
    }
}
