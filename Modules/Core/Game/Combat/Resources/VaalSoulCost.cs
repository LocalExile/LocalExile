

/// <summary>The bounded inputs read by native 3.29.3c getter 0x141eeef80; no general cost/modifier engine.</summary>
public static class VaalSoulCost
{
    static readonly string[] RequiredInputs = ["no_souls", "base_cost", "mult_pct", "final_pct"],
        CapacityInputs = ["required", "stored_uses"];

    public const uint NonAuraMultiplier = Stat.VirtualNonAuraVaalSkillSoulRequirementMultipler;
    public const uint AuraMultiplier = Stat.VirtualAuraVaalSkillSoulRequirementMultipler;
    public const uint FinalPercent = Stat.UniqueRingSupportEffectVaalSkillSoulRequirementPlusPctFinal;
    public const uint NoSouls = Stat.VirtualVaalSkillRequireNoSoulsPerUse;
    public const uint Aura = Stat.SkillIsAuraSkill;
    public static readonly uint[] Inputs = [NonAuraMultiplier, AuraMultiplier, FinalPercent, NoSouls, Aura];

    public static int Required(int baseCost, Func<uint, int> get)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseCost);
        int noSouls = get(NoSouls);
        int multPct = get(get(Aura) != 0 ? AuraMultiplier : NonAuraMultiplier);
        int finalPct = get(FinalPercent);
        int code;
        if (noSouls != 0) code = 0;
        else
        {
            long t = baseCost + (long)baseCost * multPct / 100;
            // Truncate toward zero at EACH division. Widen the second product, then saturate to signed native range.
            // Out-of-range developer inputs deliberately do not emulate the client's signed 32-bit overflow.
            code = (int)Int128.Clamp(t + (Int128)t * finalPct / 100, 0, int.MaxValue);
        }
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("vaal_soul_cost_required", code, RequiredInputs, [noSouls, baseCost, multPct, finalPct]), 0, int.MaxValue);
    }

    // LocalExile policy, not a proved official capacity algorithm. Signed range also suits native UI consumers.
    public static uint Capacity(int required, int storedUses)
    {
        uint code = (uint)Math.Clamp((long)required * storedUses, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (uint)Math.Clamp(Quantities.Of("vaal_soul_capacity", code, CapacityInputs, [required, storedUses]), 0, int.MaxValue);
    }
}
