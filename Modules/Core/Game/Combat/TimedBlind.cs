/// <summary>ReminderTextBlind: 20% less Accuracy/Evasion for four seconds; strongest active effect wins.</summary>
public sealed class TimedBlind
{
    readonly List<(double From, double Until, int Less)> effects = [];
    readonly List<(double From, double Until, int Less)>? history;

    public TimedBlind() { }
    internal TimedBlind(bool keepHistory) => history = keepHistory ? [] : null;
    public ushort Buff;
    public (int Less, double Until) Sent, SentOwn;
    public bool Inflict(double now, double seconds, int effectPercent, bool immune)
    {
        if (immune || seconds <= 0) return false;
        int less = (int)Math.Clamp(20L * Math.Max(0L, 100L + effectPercent) / 100, 0, 100);
        if (less == 0) return false;
        effects.Add((now, now + Math.Min(seconds, 86400), less));
        return true;
    }
    /// <summary>When the first effect ends; null without one.</summary>
    public double? NextEnd => effects.Count == 0 ? null : effects.Min(e => e.Until);
    public (int Less, double Until) Read(double now, bool immune = false)
    {
        if (immune) { Clear(); return default; }
        if (history is not null) history.AddRange(effects.Where(e => e.Until <= now));
        effects.RemoveAll(e => e.Until <= now);
        var current = effects.Where(e => e.From <= now).ToArray();
        int less = current.Select(e => e.Less).DefaultIfEmpty().Max();
        return (less, current.Where(e => e.Less == less).Select(e => e.Until).DefaultIfEmpty().Max());
    }
    public int Apply(int rating, double now, bool immune = false) => Apply(rating, Read(now, immune).Less);
    public static int Apply(int rating, int less) => (int)((long)Math.Max(0, rating) * (100 - less) / 100);
    internal bool ActiveAt(double at) => effects.Any(e => e.From <= at && at < e.Until)
        || history?.Any(e => e.From <= at && at < e.Until) == true;
    internal IEnumerable<double> Boundaries(double from, double until)
    {
        foreach (var effect in history is null ? effects : effects.Concat(history))
        {
            if (from < effect.From && effect.From < until) yield return effect.From;
            if (from < effect.Until && effect.Until < until) yield return effect.Until;
        }
    }

    internal void ForgetHistory(double through) => history?.RemoveAll(e => e.Until <= through);
    public void Clear() { effects.Clear(); history?.Clear(); }
    public (double Seconds, int Less)[] Capture(double now)
    { Read(now); return effects.Where(e => e.From <= now).Select(e => (e.Until - now, e.Less)).ToArray(); }
    public (double Seconds, int Less)[] Carry(double now)
    { var result = Capture(now); Clear(); return result; }
    public void Restore((double Seconds, int Less)[] values, double now)
    { Clear(); effects.AddRange(values.Where(v => v.Seconds > 0).Select(v => (now, now + v.Seconds, v.Less))); }
}
