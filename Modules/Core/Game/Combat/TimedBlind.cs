/// <summary>ReminderTextBlind: 20% less Accuracy/Evasion for four seconds; strongest active effect wins.</summary>
public sealed class TimedBlind
{
    static readonly string[] BlindLessInputs = ["effect_percent"], BlindRatingInputs = ["rating", "less"];
    readonly List<(double Until, int Less)> effects = [];
    public ushort Buff;
    public (int Less, double Until) Sent, SentOwn;
    public bool Inflict(double now, double seconds, int effectPercent, bool immune)
    {
        if (immune || seconds <= 0) return false;
        int less = (int)Math.Clamp(20L * Math.Max(0L, 100L + effectPercent) / 100, 0, 100);
        if (Quantities.HasOverrides)
            less = (int)Math.Clamp(Quantities.Of("blind_less_pct", less, BlindLessInputs, [effectPercent]), 0, 100);
        if (less == 0) return false;
        effects.Add((now + Math.Min(seconds, 86400), less));
        return true;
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
        if (immune) { Clear(); return default; }
        (int Less, double Until) best = default;
        int kept = 0;
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Until <= now) continue;
            if (kept != i) effects[kept] = effect;
            kept++;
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
    public void Clear() => effects.Clear();
    public (double Seconds, int Less)[] Capture(double now)
    { Read(now); return effects.Select(e => (e.Until - now, e.Less)).ToArray(); }
    public (double Seconds, int Less)[] Carry(double now)
    { var result = Capture(now); Clear(); return result; }
    public void Restore((double Seconds, int Less)[] values, double now)
    { Clear(); effects.AddRange(values.Where(v => v.Seconds > 0).Select(v => (now + v.Seconds, v.Less))); }
}
