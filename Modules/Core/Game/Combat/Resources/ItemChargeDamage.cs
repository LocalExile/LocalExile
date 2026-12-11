public static class ItemChargeDamage
{
    public const uint TakenPerFrenzy = Stat.DamageTakenPlusPctPerFrenzyCharge;
    public const uint AttackElementalPerPower = Stat.ElementalDamageWithAttackSkillsPlusPctPerPowerCharge;

    static readonly string[] BonusInputs = ["per_charge", "count"];

    public static IEnumerable<(uint Stat, int Value)> Expand(Func<uint, int> get,
        Func<ChargeType, int> held, Func<ChargeType, bool> converted)
    {
        int Count(ChargeType type) => converted(type) ? 0 : Math.Max(0, held(type));
        int perFrenzy = get(TakenPerFrenzy), frenzy = Count(ChargeType.Frenzy);
        int taken = ActorScale.Saturate((long)perFrenzy * frenzy);
        if (Quantities.HasOverrides)
            taken = (int)Math.Clamp(Quantities.Of("item_charge_damage_bonus", taken, BonusInputs, [perFrenzy, frenzy]), int.MinValue, int.MaxValue);
        if (taken != 0) yield return (Stat.BaseDamageTakenPlusPct, taken);
        int perPower = get(AttackElementalPerPower), power = Count(ChargeType.Power);
        int elemental = ActorScale.Saturate((long)perPower * power);
        if (Quantities.HasOverrides)
            elemental = (int)Math.Clamp(Quantities.Of("item_charge_damage_bonus", elemental, BonusInputs, [perPower, power]), int.MinValue, int.MaxValue);
        if (elemental != 0) yield return (Stat.ElementalDamageWithAttackSkillsPlusPct, elemental);
    }
}
