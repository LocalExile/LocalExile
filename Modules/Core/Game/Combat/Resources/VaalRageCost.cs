/// <summary>3.29.3c's self-used Vaal attack cost conversion. Native 0x1428af220 adds raw soul cost after the
/// ordinary base Rage cost, then applies generic/Rage increases, the final cost modifier and efficiency.
/// The converted portion therefore receives neither support cost multipliers nor soul-cost reductions.
/// 0x1428c9f40 derives no-souls eligibility from the same Vaal, attack, self and conversion flags.</summary>
public static class VaalRageCost
{
    public readonly record struct Modifiers(int GenericIncreasedPercent = 0, int RageIncreasedPercent = 0,
        int FinalCostPercent = 0, int GenericEfficiencyPercent = 0, int RageEfficiencyPercent = 0,
        bool NoCost = false);

    static readonly string[] SoulsInputs = ["raw_souls", "replaces"],
        CostInputs = ["base_cost", "raw_souls", "replaces", "inc_pct", "final_pct", "eff_pct"];

    public static bool ReplacesSouls(bool conversion, bool vaal, bool attack, bool selfUsed) =>
        conversion && vaal && attack && selfUsed;

    public static int SoulsRequired(int rawSouls, bool conversion, bool vaal, bool attack, bool selfUsed)
    {
        bool replaces = ReplacesSouls(conversion, vaal, attack, selfUsed);
        int code = replaces ? 0 : Math.Max(0, rawSouls);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("vaal_rage_souls_required", code, SoulsInputs, [rawSouls, replaces ? 1 : 0]), 0, int.MaxValue);
    }

    public static int Calculate(int totalBaseRageCost, int rawSouls, bool conversion, bool vaal, bool attack,
        bool selfUsed, Modifiers modifiers = default)
    {
        if (modifiers.NoCost) return 0;
        bool replaces = ReplacesSouls(conversion, vaal, attack, selfUsed);
        decimal value = totalBaseRageCost;
        if (replaces) value += rawSouls;
        long incPct = (long)modifiers.GenericIncreasedPercent + modifiers.RageIncreasedPercent;
        long effPct = (long)modifiers.GenericEfficiencyPercent + modifiers.RageEfficiencyPercent;
        value += decimal.Truncate(value * incPct / 100m);
        value += decimal.Truncate(value * modifiers.FinalCostPercent / 100m);
        decimal denominator = 100m + effPct;
        int code = denominator <= 0
            ? (value == 0 ? 0 : int.MaxValue)
            : (int)Math.Clamp(decimal.Round(value * 100 / denominator, 0, MidpointRounding.AwayFromZero), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("vaal_rage_cost_total", code, CostInputs,
                [totalBaseRageCost, rawSouls, replaces ? 1 : 0, incPct, modifiers.FinalCostPercent, effPct]), 0, int.MaxValue);
    }
}
