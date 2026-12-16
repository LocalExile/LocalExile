/// <summary>
/// The game's Low Life boundary: 50% of maximum Life or less by default (the 3.29.3b
/// <c>ReminderTextLowLife</c> text), replaced by a positive <c>low_life_threshold_%_override</c>, then by
/// <c>low_life_threshold_%</c>. The critical policy and Petrified Blood share this rule.
/// </summary>
public static class LowLife
{
    public const int DefaultThresholdPct = 50;

    static readonly string[] ThresholdInputs = ["override_pct", "threshold_pct"];

    public static int Threshold(int thresholdOverride = 0, int thresholdPercent = 0)
    {
        int code = Math.Clamp(thresholdOverride > 0 ? thresholdOverride
            : thresholdPercent > 0 ? thresholdPercent : DefaultThresholdPct, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("low_life_threshold_pct", code, ThresholdInputs, [thresholdOverride, thresholdPercent]), 0, 100);
    }

    public static bool Is(uint currentLife, uint maximumLife, int thresholdPct, bool countsAsLowLife = false)
    {
        if (currentLife == 0 || maximumLife == 0) return false;
        if (countsAsLowLife) return true;
        return (long)currentLife * 100 <= (long)maximumLife * Math.Clamp(thresholdPct, 0, 100);
    }
}

public static class FullLife
{
    public static bool Is(uint life, uint maximum, Func<uint, int> get)
    {
        // The Life Mastery's "You count as on Full Life while at 90% of maximum Life or above".
        int threshold = get(Stat.FullLifeThresholdPctOverride) is int value and > 0 and < 100 ? value : 100;
        return life > 0 && maximum > 0 && ((long)life * 100 >= (long)maximum * threshold
            || get(Stat.YouCountAsFullLifeWhileAffectedByVulnerability) != 0
                && (get(Stat.CursedByVulnerability) != 0 || get(Stat.YouAreCursedWithVulnerability) != 0));
    }
}
