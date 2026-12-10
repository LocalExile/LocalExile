/// <summary>
/// Self-poison coefficients read from the same live poison count as the incoming ailment owner.
/// These are final-stat expansions, not independent state.
/// </summary>
public static class IncomingAilmentEffects
{
    public sealed record Rule(uint Stat, uint Target, int? Cap = null);

    public static readonly IReadOnlyList<Rule> PerPoison =
    [
        new(Stat.ChaosDamageResistancePctPerPoisonStack, Stat.BaseChaosDamageResistancePct),
        new(Stat.DamagePlusPctPerPoisonUpTo75Pct, Stat.DamagePlusPct, 75),
        new(Stat.MovementSpeedPlusPctPerPoisonUpTo50Pct, Stat.BaseMovementVelocityPlusPct, 50),
        new(Stat.EnergyShieldRegenerationRatePerMinutePerPoisonStack,
            Stat.BaseEnergyShieldRegenerationRatePerMinute),
    ];

    static readonly HashSet<uint> Expanded = [.. PerPoison.Select(r => r.Stat)];

    public static bool Expands(uint stat) => Expanded.Contains(stat);

    static readonly string[] s_incomingPoisonPerStackBonusInputs = ["per_stack", "stacks", "cap"];

    public static Dictionary<uint, int> Expand(Func<uint, int> get, int stacks)
    {
        var added = new Dictionary<uint, int>();
        if (stacks <= 0) return added;
        bool hasOverrides = Quantities.HasOverrides;
        foreach (var rule in PerPoison)
        {
            int perStack = get(rule.Stat);
            long value = (long)perStack * stacks;
            if (rule.Cap is int cap) value = Math.Min(value, cap);
            if (hasOverrides)
                value = (long)Math.Clamp(Quantities.OfDouble("incoming_poison_per_stack_bonus", value, s_incomingPoisonPerStackBonusInputs,
                    [perStack, stacks, rule.Cap ?? 0]), int.MinValue, int.MaxValue);
            if (value != 0)
                added[rule.Target] = (int)Math.Clamp(added.GetValueOrDefault(rule.Target) + value,
                    int.MinValue, int.MaxValue);
        }
        return added;
    }
}
