/// <summary>Recoup: each hit's share of the damage taken, recovered evenly over its own seconds after the hit. The
/// hits overlap, so every one keeps its own end and how far it has been paid.</summary>
public sealed class RecoupRecovery
{
    sealed class Hit(double start, double until, double rate)
    {
        public readonly double Start = start, Until = until, Rate = rate;
        public double Paid = start;
    }

    static readonly string[] RateInputs = ["amount", "seconds"];
    static readonly string[] SegmentInputs = ["now", "until", "paid", "rate"];

    readonly List<Hit> hits = [];

    public void Add(double now, double amount, double seconds)
    {
        if (amount <= 0 || seconds <= 0) return;
        double rate = amount / seconds;
        if (Quantities.HasOverrides) rate = Quantities.OfDouble("recoup_rate_per_second", rate, RateInputs, [amount, seconds]);
        hits.Add(new(now, now + seconds, rate));
    }

    /// <summary>What every running hit recovers up to <paramref name="now"/>; ended hits are dropped.</summary>
    public double Take(double now)
    {
        double total = 0;
        foreach (var hit in hits)
        {
            double to = Math.Min(now, hit.Until);
            if (!Quantities.HasOverrides)
            {
                if (to <= hit.Paid) continue;
                total += (to - hit.Paid) * hit.Rate;
                hit.Paid = to;
                continue;
            }
            double gain = to <= hit.Paid ? 0 : (to - hit.Paid) * hit.Rate;
            total += Quantities.OfDouble("recoup_segment_gain", gain, SegmentInputs, [now, hit.Until, hit.Paid, hit.Rate]);
            if (to > hit.Paid) hit.Paid = to;
        }
        hits.RemoveAll(h => h.Paid >= h.Until);
        return total;
    }

    public void Clear() => hits.Clear();
}
