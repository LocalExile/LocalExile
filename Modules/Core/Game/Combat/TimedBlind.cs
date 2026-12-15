/// <summary>ReminderTextBlind: 20% less Accuracy/Evasion for four seconds; strongest active effect wins.</summary>
public sealed class TimedBlind
{
    static readonly string[] BlindLessInputs = ["effect_percent"], BlindRatingInputs = ["rating", "less"];
    readonly List<(double From, double Until, int Less, bool Owned)> effects = [];
    readonly List<(double From, double Until, int Less)>? history;

    public TimedBlind() { }
    internal TimedBlind(bool keepHistory) => history = keepHistory ? [] : null;
    public ushort Buff;
    public (int Less, double Until) Sent, SentOwn;
    public bool Inflict(double now, double seconds, int effectPercent, bool immune) =>
        Inflict(now, seconds, effectPercent, immune, true);

    internal bool OwnedAt(double now)
    {
        foreach (var e in effects)
            if (e.Owned && e.From <= now && now < e.Until) return true;
        return false;
    }

    internal double? LatestOwnedEnd(double now)
    {
        double latest = double.NegativeInfinity;
        foreach (var e in effects)
            if (e.Owned && e.From <= now && now < e.Until && e.Until > latest) latest = e.Until;
        return double.IsFinite(latest) ? latest : null;
    }

    internal bool Inflict(double now, double seconds, int effectPercent, bool immune, bool owned)
    {
        if (immune || seconds <= 0) return false;
        int less = (int)Math.Clamp(20L * Math.Max(0L, 100L + effectPercent) / 100, 0, 100);
        if (Quantities.HasOverrides)
            less = (int)Math.Clamp(Quantities.Of("blind_less_pct", less, BlindLessInputs, [effectPercent]), 0, 100);
        if (less == 0) return false;
        effects.Add((now, now + Math.Min(seconds, 86400), less, owned));
        return true;
    }
    internal void Retime(double now, double oldRate, double rate)
    {
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            effect.Until = RecipientEffectTime.RetimedDeadline(effect.Until, now, oldRate, rate);
            effects[i] = effect;
        }
    }

    /// <summary>When the first effect ends; null without one.</summary>
    public double? NextEnd
    {
        get
        {
            if (effects.Count == 0) return null;
            double next = effects[0].Until;
            for (int i = 1; i < effects.Count; i++) next = Math.Min(next, effects[i].Until);
            return next;
        }
    }
    public (int Less, double Until) Read(double now, bool immune = false)
    {
        if (immune) { EndAt(now); return default; }
        (int Less, double Until) best = default;
        int kept = 0;
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Until <= now)
            {
                history?.Add((effect.From, effect.Until, effect.Less));
                continue;
            }
            if (kept != i) effects[kept] = effect;
            kept++;
            if (effect.From > now) continue;
            if (effect.Less > best.Less || effect.Less == best.Less && effect.Until > best.Until)
                best = (effect.Less, effect.Until);
        }
        if (kept != effects.Count) effects.RemoveRange(kept, effects.Count - kept);
        return best;
    }
    public int Apply(int rating, double now, bool immune = false) => Apply(rating, Read(now, immune).Less);
    public static int Apply(int rating, int less)
    {
        int code = (int)((long)Math.Max(0, rating) * (100 - less) / 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("blind_applied_rating", code, BlindRatingInputs, [rating, less]), 0, int.MaxValue);
    }
    Dictionary<object, double>? areas;

    internal void AreaChanged(object source, bool inside, double now)
    {
        if (inside) (areas ??= []).TryAdd(source, now);
        else if (areas is not null && areas.Remove(source, out double start) && now > start)
            history?.Add((start, now, 1));
    }

    internal bool AreaAt(double at)
    {
        if (areas is not null)
            foreach (double start in areas.Values)
                if (start <= at) return true;
        return false;
    }

    internal bool ActiveAt(double at)
    {
        if (AreaAt(at)) return true;
        foreach (var e in effects)
            if (e.From <= at && at < e.Until) return true;
        if (history is not null)
            foreach (var e in history)
                if (e.From <= at && at < e.Until) return true;
        return false;
    }

    internal IEnumerable<double> Boundaries(double from, double until)
    {
        if (areas is not null)
            foreach (double start in areas.Values)
                if (from < start && start < until) yield return start;
        foreach (var effect in effects.Select(e => (e.From, e.Until, e.Less)).Concat(history ?? []))
        {
            if (from < effect.From && effect.From < until) yield return effect.From;
            if (from < effect.Until && effect.Until < until) yield return effect.Until;
        }
    }

    internal void EndAt(double now)
    {
        if (history is not null)
            foreach (var effect in effects)
            {
                double until = Math.Min(effect.Until, now);
                if (effect.From < until) history.Add((effect.From, until, effect.Less));
            }
        effects.Clear();
    }

    internal void ForgetHistory(double through)
    {
        if (history is not { Count: > 0 }) return;
        int kept = 0;
        for (int i = 0; i < history.Count; i++)
            if (history[i].Until > through) history[kept++] = history[i];
        if (kept < history.Count) history.RemoveRange(kept, history.Count - kept);
    }
    public void Clear() { effects.Clear(); history?.Clear(); areas?.Clear(); }
    public (double Seconds, int Less)[] Capture(double now)
    { Read(now); return effects.Where(e => e.From <= now).Select(e => (e.Until - now, e.Less)).ToArray(); }
    public (double Seconds, int Less)[] Carry(double now)
    { var result = Capture(now); Clear(); return result; }
    public void Restore((double Seconds, int Less)[] values, double now)
    { Clear(); effects.AddRange(values.Where(v => v.Seconds > 0).Select(v => (now, now + v.Seconds, v.Less, true))); }
}
