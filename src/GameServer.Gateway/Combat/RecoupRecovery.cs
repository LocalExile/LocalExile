/// <summary>Recoup: each hit's share of the damage taken, recovered evenly over its own seconds after the hit. The
/// hits overlap, so every one keeps its own end and how far it has been paid.</summary>
public sealed class RecoupRecovery
{
    public static Func<double, double, double, double>? RatePerSecondFormula;
    public static Func<double, double, double, double, double, double>? SegmentGainFormula;

    public static double RatePerSecond(double amount, double seconds)
    {
        double code = amount / seconds;
        return RatePerSecondFormula is { } f ? f(amount, seconds, code) : code;
    }

    public static double ComputeSegmentGain(double now, double until, double paid, double rate)
    {
        double to = Math.Min(now, until);
        double code = to <= paid ? 0 : (to - paid) * rate;
        return SegmentGainFormula is { } f ? f(now, until, paid, rate, code) : code;
    }

    sealed class Hit(double start, double until, double rate)
    {
        public readonly double Start = start, Until = until, Rate = rate;
        public double Paid = start;
    }

    readonly List<Hit> hits = [];

    public void Add(double now, double amount, double seconds)
    {
        if (amount > 0 && seconds > 0) hits.Add(new(now, now + seconds, RatePerSecond(amount, seconds)));
    }

    /// <summary>What every running hit recovers up to <paramref name="now"/>; ended hits are dropped.</summary>
    public double Take(double now)
    {
        double total = 0;
        foreach (var hit in hits)
        {
            double to = Math.Min(now, hit.Until);
            if (to <= hit.Paid) continue;
            total += ComputeSegmentGain(now, hit.Until, hit.Paid, hit.Rate);
            hit.Paid = to;
        }
        hits.RemoveAll(h => h.Paid >= h.Until);
        return total;
    }

    public void Clear() => hits.Clear();
}
