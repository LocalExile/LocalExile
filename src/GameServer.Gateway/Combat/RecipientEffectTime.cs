/// <summary>Recipient elapsed time. Resource rates, periodic triggers, projectile flight and cooldowns are separate.</summary>
public static class RecipientEffectTime
{
    public static Func<long, double, double>? RateFormula;
    public static Func<double, double, double, double, double, double>? RetimedDeadlineFormula;

    public static double Rate(int category, Func<uint, int> get, bool temporalChains = false)
    {
        long value = get(Stat.BuffTimePassedPlusPct);
        if (!temporalChains) value += get(Stat.BuffTimePassedPlusPctOtherThanTemporalChains);
        if (category is 1 or 7 or 13 or 16) value += get(Stat.BuffTimePassedPlusPctOnlyBuffCategory);
        if (category is 2 or 5 or 11 or 14) value += get(Stat.DebuffTimePassedPlusPct);
        double code = Math.Max(.25, 1 + value / 100d);
        return RateFormula is { } f ? f(value, code) : code;
    }
    // Settle at the OLD slope first; an expired effect cannot be resurrected by a slower new slope.
    public static double RetimedDeadline(double deadline, double now, double previousRate, double rate)
    {
        double code = deadline <= now ? deadline : now + (deadline - now) * previousRate / Math.Max(.25, rate);
        return RetimedDeadlineFormula is { } f ? f(deadline, now, previousRate, rate, code) : code;
    }
}
