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
