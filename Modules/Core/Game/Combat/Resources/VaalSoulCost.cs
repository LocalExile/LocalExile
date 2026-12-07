

/// <summary>The bounded inputs read by native 3.29.3c getter 0x141eeef80; no general cost/modifier engine.</summary>
public static class VaalSoulCost
{
    public const uint NonAuraMultiplier = Stat.VirtualNonAuraVaalSkillSoulRequirementMultipler;
    public const uint AuraMultiplier = Stat.VirtualAuraVaalSkillSoulRequirementMultipler;
    public const uint FinalPercent = Stat.UniqueRingSupportEffectVaalSkillSoulRequirementPlusPctFinal;
    public const uint NoSouls = Stat.VirtualVaalSkillRequireNoSoulsPerUse;
    public const uint Aura = Stat.SkillIsAuraSkill;
    public const uint ShepherdOfSouls = Stat.KeystoneShepherdOfSouls;
    public const uint VirtualShepherdOfSouls = Stat.VirtualKeystoneShepherdOfSouls;
    public static readonly uint[] Inputs = [NonAuraMultiplier, AuraMultiplier, FinalPercent, NoSouls, Aura, ShepherdOfSouls, VirtualShepherdOfSouls];

    static readonly string[] RequiredInputs = ["base_cost", "mult_pct", "final_pct", "no_souls", "shepherd"],
        CapacityInputs = ["required", "stored_uses"];
    static (int Version, Formula? Required, Formula? Capacity) _formulas = (-1, null, null);

    static (int Version, Formula? Required, Formula? Capacity) Formulas()
    {
        var cached = _formulas;
        int version = Quantities.Version;
        if (cached.Version == version) return cached;
        cached = (version,
            Quantities.For("vaal_soul_cost_required", RequiredInputs),
            Quantities.For("vaal_soul_capacity", CapacityInputs));
        _formulas = cached;
        return cached;
    }

    public static int Required(int baseCost, Func<uint, int> get)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseCost);
        bool noSouls = get(NoSouls) != 0;
        int multPct = get(get(Aura) != 0 ? AuraMultiplier : NonAuraMultiplier);
        int finalPct = get(FinalPercent);
        bool shepherd = get(ShepherdOfSouls) != 0 || get(VirtualShepherdOfSouls) != 0;
        return ComputeRequired(baseCost, multPct, finalPct, noSouls, shepherd);
    }

    public static int ComputeRequired(int baseCost, int multPct, int finalPct, bool noSouls, bool shepherd)
    {
        int code;
        if (noSouls) code = 0;
        else
        {
            long t = baseCost + (long)baseCost * multPct / 100;
            Int128 scaled = t + (Int128)t * finalPct / 100;
            if (shepherd) scaled = scaled * 20 / 100;
            code = (int)Int128.Clamp(scaled, 0, int.MaxValue);
        }
        return Formulas().Required is { } f
            ? (int)Math.Clamp(Quantities.Run(f, code, [baseCost, multPct, finalPct, noSouls ? 1 : 0, shepherd ? 1 : 0]), 0, int.MaxValue)
            : code;
    }

    // LocalExile policy, not a proved official capacity algorithm. Signed range also suits native UI consumers.
    public static uint Capacity(int required, int storedUses)
    {
        uint code = (uint)Math.Clamp((long)required * storedUses, 0, int.MaxValue);
        return Formulas().Capacity is { } f
            ? (uint)Math.Clamp(Quantities.Run(f, code, [required, storedUses]), 0, int.MaxValue)
            : code;
    }
}
