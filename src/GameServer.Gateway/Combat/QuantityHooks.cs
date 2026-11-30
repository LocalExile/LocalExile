using GameServer.Core.World;

/// <summary>
/// The damage model's formula hooks (DamageModel.*Formula), set while the game data holds a formula for the quantity
/// (fx_quantities "critical_strike_chance", "hit_chance", "armour_damage_reduction") and cleared when it holds none, so
/// a hit without a formula costs nothing more than before.
/// </summary>
public static class QuantityHooks
{
    static readonly string[] CriticalInputs = ["base", "increased"], HitInputs = ["evasion", "accuracy"], ArmourInputs = ["armour", "damage"];
    static int _installed;

    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        Quantities.Changed += Refresh;
        Refresh();
    }

    static int Whole(decimal value) => (int)Math.Clamp(decimal.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
    static int Whole(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    static void Refresh()
    {
        // Each hook keeps its compiled formula: a hit costs the formula alone, no lookup. The critical chance's code
        // works in decimals; the hit chance's and armour's in doubles, as their formulas then do.
        var critical = Quantities.For("critical_strike_chance", CriticalInputs);
        DamageModel.CriticalChanceFormula = critical is null ? null : (b, increased, code) => Whole(Quantities.Run(critical, code, [b, increased]));
        var hit = Quantities.For("hit_chance", HitInputs, inDoubles: true);
        DamageModel.HitChanceFormula = hit is null ? null : (evasion, accuracy, code) => Whole(Quantities.RunDouble(hit, code, [evasion, accuracy]));
        var armour = Quantities.For("armour_damage_reduction", ArmourInputs, inDoubles: true);
        DamageModel.ArmourReductionFormula = armour is null ? null : (rating, damage, code) => Whole(Quantities.RunDouble(armour, code, [rating, damage]));
    }
}
