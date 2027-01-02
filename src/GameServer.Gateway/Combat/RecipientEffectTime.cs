/// <summary>Recipient elapsed time. Resource rates, periodic triggers, projectile flight and cooldowns are separate.</summary>
public static class RecipientEffectTime
{
    static readonly string[] s_recipientEffectTimeRateInputs = ["total_pct"];
    static readonly string[] s_recipientRetimedDeadlineInputs = ["deadline", "now", "previous_rate", "rate"];

    public static double Rate(int category, Func<uint, int> get, bool temporalChains = false) =>
        Rate(category, get, temporalChains, additionalPercent: 0);

    internal static double Rate(int category, Func<uint, int> get, bool temporalChains, int additionalPercent)
    {
        long value = (long)get(Stat.BuffTimePassedPlusPct) + additionalPercent;
        if (!temporalChains) value += get(Stat.BuffTimePassedPlusPctOtherThanTemporalChains);
        if (category is 1 or 7 or 13 or 16) value += get(Stat.BuffTimePassedPlusPctOnlyBuffCategory);
        if (category is 2 or 5 or 11 or 14) value += get(Stat.DebuffTimePassedPlusPct);
        double code = Math.Max(.25, 1 + value / 100d);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("recipient_effect_time_rate", code, s_recipientEffectTimeRateInputs, [value]);
    }
    // Settle at the OLD slope first; an expired effect cannot be resurrected by a slower new slope.
    public static double RetimedDeadline(double deadline, double now, double previousRate, double rate)
    {
        double code = deadline <= now ? deadline : now + (deadline - now) * previousRate / Math.Max(.25, rate);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("recipient_retimed_deadline", code, s_recipientRetimedDeadlineInputs, [deadline, now, previousRate, rate]);
    }
}

// A delayed kill can spread a debuff after it was refreshed, replaced or retimed.
// Keep each deadline with the clock that produced it, including after natural expiry.
internal readonly record struct EffectDeadline(double Until, double Rate)
{
    List<(double ChangedAt, double Until, double Rate)>? Prior { get; init; }

    public EffectDeadline Change(double start, double now, double until, double rate)
    {
        if (Until == until && Rate == rate) return this;
        if (now <= start) return new(until, rate);
        var prior = Prior ?? [];
        int stale = 0;
        while (stale < prior.Count && prior[stale].ChangedAt <= now - 10) stale++;
        if (stale > 0) prior.RemoveRange(0, stale);
        if (prior.Count == 0 || prior[^1].ChangedAt < now) prior.Add((now, Until, Rate));
        return new(until, rate) { Prior = prior };
    }

    public (double Until, double Rate) At(double sample)
    {
        if (Prior is not null)
            foreach (var previous in Prior)
                if (sample < previous.ChangedAt) return (previous.Until, previous.Rate);
        return (Until, Rate);
    }

    public double Remaining(double at, double sample)
    {
        var (until, rate) = At(sample);
        return Math.Max(0, until - at) * rate;
    }
}
