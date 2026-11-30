using GameServer.Core.World;

/// <summary>
/// The damage model's formula hooks (DamageModel.*Formula), set while the game data holds a formula for the quantity
/// (fx_quantities "critical_strike_chance", "hit_chance", "armour_damage_reduction", "effective_resistance",
/// "suppressed_damage", "critical_damage") and cleared when it holds none, so
/// a hit without a formula costs nothing more than before.
/// </summary>
public static class QuantityHooks
{
    static readonly string[] CriticalInputs = ["base", "increased"], HitInputs = ["evasion", "accuracy"], ArmourInputs = ["armour", "damage"],
        ResistanceInputs = ["resistance", "maximum"], SuppressInputs = ["damage", "effect"], CriticalDamageInputs = ["damage", "multiplier"];
    static int _installed;

    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        Quantities.Changed += Refresh;
        Refresh();
    }

    static int Whole(decimal value) => (int)Math.Clamp(decimal.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
    static int Whole(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    static readonly string[] NoInputs = [];
    static double Constant(string id, double code) =>
        Quantities.For(id, NoInputs, inDoubles: true) is { } formula ? Quantities.RunDouble(formula, code, []) : code;

    static void Refresh()
    {
        // Each hook keeps its compiled formula: a hit costs the formula alone, no lookup. The critical chance's code
        // works in decimals; the hit chance's and armour's in doubles, as their formulas then do.
        // The ailments' base durations and damage shares: numbers with no inputs.
        Ailments.IgniteDurationSeconds = Constant("ignite_duration_seconds", 4);
        Ailments.BleedDurationSeconds = Constant("bleed_duration_seconds", 5);
        Ailments.PoisonDurationSeconds = Constant("poison_duration_seconds", 2);
        Ailments.IgniteShare = Constant("ignite_damage_per_second_%", 90) / 100;
        Ailments.BleedShare = Constant("bleed_damage_per_second_%", 70) / 100;
        Ailments.PoisonShare = Constant("poison_damage_per_second_%", 30) / 100;
        var critical = Quantities.For("critical_strike_chance", CriticalInputs);
        DamageModel.CriticalChanceFormula = critical is null ? null : (b, increased, code) => Whole(Quantities.Run(critical, code, [b, increased]));
        var hit = Quantities.For("hit_chance", HitInputs, inDoubles: true);
        DamageModel.HitChanceFormula = hit is null ? null : (evasion, accuracy, code) => Whole(Quantities.RunDouble(hit, code, [evasion, accuracy]));
        var armour = Quantities.For("armour_damage_reduction", ArmourInputs, inDoubles: true);
        DamageModel.ArmourReductionFormula = armour is null ? null : (rating, damage, code) => Whole(Quantities.RunDouble(armour, code, [rating, damage]));
        var resistance = Quantities.For("effective_resistance", ResistanceInputs, inDoubles: true);
        DamageModel.CappedResistanceFormula = resistance is null ? null : (value, maximum, code) => Whole(Quantities.RunDouble(resistance, code, [value, maximum]));
        var suppress = Quantities.For("suppressed_damage", SuppressInputs, inDoubles: true);
        DamageModel.SuppressFormula = suppress is null ? null : (damage, effect, code) => Whole(Quantities.RunDouble(suppress, code, [damage, effect]));
        var critical_damage = Quantities.For("critical_damage", CriticalDamageInputs, inDoubles: true);
        DamageModel.CriticalDamageFormula = critical_damage is null ? null : (damage, multiplier, code) => Whole(Quantities.RunDouble(critical_damage, code, [damage, multiplier]));
    }
}
