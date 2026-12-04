/// <summary>ReminderTextBlind: 20% less Accuracy/Evasion for four seconds; strongest active effect wins.</summary>
public sealed class TimedBlind
{
    readonly List<(double Until, int Less)> effects = [];
    public ushort Buff;
    public (int Less, double Until) Sent, SentOwn;
    static readonly string[] BlindLessInputs = ["effect_percent"], BlindApplyInputs = ["rating", "less"];
    static int _formulaVersion = -1;
    static Formula? _lessFormula, _applyFormula;

    static void RefreshFormulas()
    {
        int version = Quantities.Version;
        if (version == _formulaVersion) return;
        _lessFormula = Quantities.For("blind_less_pct", BlindLessInputs);
        _applyFormula = Quantities.For("blind_applied_rating", BlindApplyInputs);
        _formulaVersion = version;
    }

    public static int LessPercent(int effectPercent)
    {
        RefreshFormulas();
        int code = (int)Math.Clamp(20L * Math.Max(0L, 100L + effectPercent) / 100, 0, 100);
        return _lessFormula is { } f ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [effectPercent]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue) : code;
    }

    public bool Inflict(double now, double seconds, int effectPercent, bool immune)
    {
        if (immune || seconds <= 0) return false;
        int less = LessPercent(effectPercent);
        if (less == 0) return false;
        effects.Add((now + Math.Min(seconds, 86400), less));
        return true;
    }
    /// <summary>When the first effect ends; null without one.</summary>
    public double? NextEnd => effects.Count == 0 ? null : effects.Min(e => e.Until);
    public (int Less, double Until) Read(double now, bool immune = false)
    {
        effects.RemoveAll(e => immune || e.Until <= now);
        int less = effects.Select(e => e.Less).DefaultIfEmpty().Max();
        return (less, effects.Where(e => e.Less == less).Select(e => e.Until).DefaultIfEmpty().Max());
    }
    public int Apply(int rating, double now, bool immune = false) => Apply(rating, Read(now, immune).Less);
    public static int Apply(int rating, int less)
    {
        RefreshFormulas();
        int code = (int)((long)Math.Max(0, rating) * (100 - less) / 100);
        return _applyFormula is { } f && less <= 100
            ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [rating, less]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue)
            : code;
    }
    public void Clear() => effects.Clear();
    public (double Seconds, int Less)[] Capture(double now)
    { Read(now); return effects.Select(e => (e.Until - now, e.Less)).ToArray(); }
    public (double Seconds, int Less)[] Carry(double now)
    { var result = Capture(now); Clear(); return result; }
    public void Restore((double Seconds, int Less)[] values, double now)
    { Clear(); effects.AddRange(values.Where(v => v.Seconds > 0).Select(v => (now + v.Seconds, v.Less))); }
}
