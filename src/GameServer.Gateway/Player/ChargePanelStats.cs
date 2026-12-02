/// <summary>
/// The Charges tab's three standard maximum rows (issue #75): Endurance, Frenzy and Power Charges. The client reads
/// <c>virtual_maximum_*_charges</c> and derives none of it itself (11-skills.md A4), so the server works the maximum out
/// from Metadata/Characters/Character.ot's base 3 plus unconditional maximum-charge bonuses from passives and items.
/// The per-type bonuses add to the base, as BASE mods in Path of Building's charge calculation do, and so does
/// <c>maximum_frenzy_power_endurance_charges</c> ("+1 to Maximum Endurance, Frenzy and Power Charges") to all three. Their Stats.dat
/// Semantics 2 means OVERRIDE_VALUE; it does not establish that addition rule. The combined power/endurance bonus adds
/// to both its rows; it is reachable through the ordinary Warstaff base implicit.
/// Conditional stats (while affected by ...) and the mechanics that replace the maximum with 0 are outside the standard
/// contribution. The three explicitly sourced special-charge maximum mirrors are a separate, later projection
/// (<see cref="MirroredMaximums"/>); the special counts come from the converted standard charges
/// (<see cref="Charges.ConversionFlag"/>, <see cref="ChargeEffects.Display"/>). The charges themselves (current counts,
/// gains, expiry, per-charge effects) are <see cref="Charges"/>, which takes its standard maxima from here. No Mods.dat
/// row uses the max_*_charges_override stats today; if supported later, those must replace the sum rather than add to it.
/// </summary>
public static class ChargePanelStats
{
    /// <summary>Metadata/Characters/Character.ot's <c>max_endurance_charges</c>, <c>max_frenzy_charges</c> and
    /// <c>max_power_charges</c>: every character starts with three of each.</summary>
    public const int BaseMaximumCharges = 3;

    /// <summary>Slayer's Masterful Form (Stats row 9891).</summary>
    public const uint EnduranceEqualsFrenzy = Stat.MaximumEnduranceChargesIsEqualToMaximumFrenzyCharges;

    /// <summary>The three panel rows, from the stats as the server holds them (<paramref name="get"/>: by Stats.dat Id,
    /// 0 when absent). Reductions that would take a maximum below zero show zero instead.</summary>
    public static List<(uint Stat, int Value)> Compute(Func<uint, int> get) => Compute(get, 0, 0, 0);

    public static Func<int, int, int, int, int, int>? StandardMaximumFormula;
    public static Func<bool, int, int, int>? MirroredMaximumFormula;

    public static int ComputeMaximum(int baseMod, int bonus, int shared, int allMod)
    {
        int code = (int)Math.Clamp((long)BaseMaximumCharges + baseMod + bonus + shared + allMod, 0, int.MaxValue);
        return StandardMaximumFormula is { } f ? f(baseMod, bonus, shared, allMod, code) : code;
    }

    public static int ComputeMirrored(bool flag, int standardMax)
    {
        int code = flag ? Math.Max(0, standardMax) : 0;
        return MirroredMaximumFormula is { } f ? f(flag, standardMax, code) : code;
    }

    /// <summary>Computes the panel rows with type-specific bonuses provided by the current rules.</summary>
    public static List<(uint Stat, int Value)> Compute(Func<uint, int> get, int enduranceBonus, int frenzyBonus, int powerBonus)
    {
        int powerAndEndurance = get(Stat.MaximumPowerAndEnduranceChargesPlus);
        int all = get(Stat.MaximumFrenzyPowerEnduranceCharges);
        int frenzy = ComputeMaximum(get(Stat.MaxFrenzyCharges), frenzyBonus, 0, all);
        return
        [
            // Masterful Form: the endurance maximum is the frenzy one instead of its own sum (client 0x142811290).
            (Stat.VirtualMaximumEnduranceCharges, get(EnduranceEqualsFrenzy) != 0 ? frenzy
                : ComputeMaximum(get(Stat.MaxEnduranceCharges), enduranceBonus, powerAndEndurance, all)),
            (Stat.VirtualMaximumFrenzyCharges, frenzy),
            (Stat.VirtualMaximumPowerCharges,
                ComputeMaximum(get(Stat.MaxPowerCharges), powerBonus, powerAndEndurance, all)),
        ];
    }

    /// <summary>Only the native maximum-equals flags, after the caller has completed the standard maxima and applied
    /// their explicit replacements. Pinned PoB CalcPerform mirrors Endurance/Frenzy/Power into Brutal/Affliction/
    /// Absorption respectively, or zero without the flag. Always emit zero to clear a removed source's native gates.
    /// No direct special maximum, minimum conversion, gain-instead flag or current charge state is inferred.</summary>
    public static List<(uint Stat, int Value)> MirroredMaximums(Func<uint, int> completed)
    {
        return
        [
            (Stat.VirtualMaximumBrutalCharges, Mirror(Stat.MaximumBrutalChargesIsEqualToMaximumEnduranceCharges, "endurance")),
            (Stat.VirtualMaximumAfflictionCharges, Mirror(Stat.MaximumAfflictionChargesIsEqualToMaximumFrenzyCharges, "frenzy")),
            (Stat.VirtualMaximumAbsorptionCharges, Mirror(Stat.MaximumAbsorptionChargesIsEqualToMaximumPowerCharges, "power")),
        ];
        int Mirror(uint flag, string standard) => ComputeMirrored(completed(flag) != 0, completed(Stat.Of($"virtual_maximum_{standard}_charges")));
    }
}
