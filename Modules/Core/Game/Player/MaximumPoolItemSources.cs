/// <summary>Item coefficients use completed full maximum pools, independently of spending and reservation.</summary>
public static class MaximumPoolItemSources
{
    public const uint SpellCriticalPerLife = Stat.SpellCriticalStrikeChancePlusPctPer100MaxLife;
    static readonly (uint Input, uint Output, bool LowestPool)[] Rules =
    [
        (Stat.SpellDamagePlusPctPer100MaxLife, Stat.SpellDamagePlusPct, false),
        (SpellCriticalPerLife, Stat.SpellCriticalStrikeChancePlusPct, false),
        (Stat.DamageOverTimePlusPctPer100MaxLife, Stat.DamageOverTimePlusPct, false),
        (Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikesPer100MaxPlayerLife,
            Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes, false),
        (Stat.MinimumAddedFireDamagePer100LowestOfMaxLifeMana, Stat.GlobalMinimumAddedFireDamage, true),
        (Stat.MaximumAddedFireDamagePer100LowestOfMaxLifeMana, Stat.GlobalMaximumAddedFireDamage, true),
    ];

    public static long Amount(int coefficient, uint maximum) => (long)coefficient * (maximum / 100);

    public static void Apply(StatMap sources, StatCatalog stats, uint maximumLife, uint maximumMana) =>
        Apply(sources, stats, maximumLife, maximumMana, 0);

    public static void Apply(StatMap sources, StatCatalog stats, uint maximumLife, uint maximumMana, uint maximumEnergyShield)
    {
        foreach (var (input, output, lowest) in Rules)
            if (input is var key && sources.GetValueOrDefault(key) is int coefficient and not 0
                && output is var target)
                sources[target] = ActorScale.Saturate((long)sources.GetValueOrDefault(target)
                    + Amount(coefficient, lowest ? Math.Min(maximumLife, maximumMana) : maximumLife));
        Per500(Stat.AttackDamagePlusPctPer500MaximumMana, Stat.AttackDamagePlusPct, maximumMana);
        Per500(Stat.SpellDamagePlusPctPer500MaximumMana, Stat.SpellDamagePlusPct, maximumMana);
        Per500(Stat.LifeRegenerationRatePerMinutePctPer500MaximumEnergyShield, Stat.LifeRegenerationRatePerMinutePct, maximumEnergyShield);
        // Flat regeneration thresholds are independent modifiers, each applied once.
        if (maximumEnergyShield >= 500)
        {
            long flat = sources.GetValueOrDefault(Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast500MaximumEnergyShield);
            if (maximumEnergyShield >= 1000)
                flat += sources.GetValueOrDefault(Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast1000MaximumEnergyShield);
            if (maximumEnergyShield >= 1500)
                flat += sources.GetValueOrDefault(Stat.LifeRegenerationPerMinuteIfYouHaveAtLeast1500MaximumEnergyShield);
            if (flat != 0)
                sources[Stat.BaseLifeRegenerationRatePerMinute] = ActorScale.Saturate(sources.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute) + flat);
        }

        void Per500(uint input, uint output, uint maximum)
        {
            if (sources.GetValueOrDefault(input) is int coefficient and not 0 && maximum >= 500)
                sources[output] = ActorScale.Saturate((long)sources.GetValueOrDefault(output) + (long)coefficient * (maximum / 500));
        }
    }
}
