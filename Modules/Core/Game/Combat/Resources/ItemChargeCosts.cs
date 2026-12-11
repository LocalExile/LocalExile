public static class ItemChargeCosts
{
    public const uint ManaEfficiencyPerEndurance = Stat.BaseManaCostEfficiencyPlusPctPerEnduranceCharge;
    public const uint ManaEfficiency = Stat.BaseManaCostEfficiencyPlusPct;

    static readonly string[] EfficiencyInputs = ["per_charge", "count"];

    public static IEnumerable<(uint Stat, int Value)> Expand(Func<uint, int> get,
        Func<ChargeType, int> held, Func<ChargeType, bool> converted)
    {
        int count = converted(ChargeType.Endurance) ? 0 : Math.Max(0, held(ChargeType.Endurance));
        int perCharge = get(ManaEfficiencyPerEndurance);
        int amount = ActorScale.Saturate((long)perCharge * count);
        if (Quantities.HasOverrides)
            amount = (int)Math.Clamp(Quantities.Of("item_charge_mana_efficiency", amount, EfficiencyInputs, [perCharge, count]), int.MinValue, int.MaxValue);
        if (amount != 0) yield return (ManaEfficiency, amount);
    }
}
