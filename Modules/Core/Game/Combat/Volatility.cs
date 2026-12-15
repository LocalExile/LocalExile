using GameServer.Core.World;

/// <summary>
/// Volatility Support: "Supported Skills have (69)% less Minimum Attack Damage and (58)% more Maximum Attack Damage"
/// (minimum_attack_damage_+%_final_from_volatility_support and maximum_attack_damage_+%_final_from_volatility_support).
/// Applied to the attack's damage range before the hit rolls, so the panel and the hit use the same range.
/// </summary>
public static class Volatility
{
    static readonly string[] MinInputs = ["minimum_pct"],
        MaxInputs = ["maximum_pct"];

    public static DamagePacket Apply(DamagePacket hit, Func<uint, int> get)
    {
        int minimum = get(Stat.MinimumAttackDamagePlusPctFinalFromVolatilitySupport);
        int maximum = get(Stat.MaximumAttackDamagePlusPctFinalFromVolatilitySupport);
        if (minimum == 0 && maximum == 0) return hit;
        double low = Math.Max(0, 1 + minimum / 100.0), high = Math.Max(0, 1 + maximum / 100.0);
        if (Quantities.HasOverrides)
        {
            low = Quantities.OfDouble("volatility_min_factor", low, MinInputs, [minimum]);
            high = Quantities.OfDouble("volatility_max_factor", high, MaxInputs, [maximum]);
        }
        return hit.Select((type, range) =>
        {
            double min = Math.Max(0, range.Min * low), max = Math.Max(0, range.Max * high);
            return new DamageRange(Math.Min(min, max), Math.Max(min, max));
        });
    }
}
