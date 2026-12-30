/// <summary>Resource routing after mitigation. Ward consumes the reduced hit before typed ES bypass.</summary>
public static class IncomingResourceDefences
{
    public const uint TakenStat = Stat.HarbingerChannelBuffDamageTakenPlusPctFinal;
    public const uint ConditionalTakenStat = Stat.DamageTakenPlusPctFinal;
    public const uint UnhingedSaneDamageFinal = Stat.PhysicalAndChaosDamageTakenPlusPctFinalWhileNotUnhinged;
    public const uint BypassStat = Stat.BaseNonChaosDamageBypassEnergyShieldPct;

    // The Eater of Worlds body-armour implicits: "1% less Damage Taken per X Strength / Dexterity / Intelligence".
    public const uint LessPerStrength = Stat.BodyArmourImplicitDamageTakenMinus1PctFinalPerXStrength;
    public const uint LessPerDexterity = Stat.BodyArmourImplicitDamageTakenMinus1PctFinalPerXDexterity;
    public const uint LessPerIntelligence = Stat.BodyArmourImplicitDamageTakenMinus1PctFinalPerXIntelligence;

    // Final more/less damage-taken stats modules handed over, in the order they were handed over.
    static volatile uint[] _finalTaken = [];
    static readonly object FinalTakenLock = new();
    static readonly FinalStatMultipliers HitMultipliers = new();
    static readonly FinalStatMultipliers OverTimeMultipliers = new();

    /// <summary>Registers a stat that applies a final multiplier to incoming hit damage only.</summary>
    public static IDisposable HandOverHitMoreStat(uint stat) => HitMultipliers.Register(stat);

    /// <summary>Registers a stat that applies a final multiplier to incoming damage over time only.</summary>
    public static IDisposable HandOverOverTimeMoreStat(uint stat) => OverTimeMultipliers.Register(stat);

    /// <summary>A hand-over for modules: each stat in <paramref name="stats"/> multiplies incoming hit and
    /// over-time damage by max(0, 1 + value / 100), a "more" or "less" damage-taken modifier. The framework names
    /// none; with none handed over, or none on the character, the factor is 1. Disposing the result (the module's
    /// lifetime) takes back the stats it added.</summary>
    public static IDisposable HandOverFinalTaken(IReadOnlyCollection<uint> stats)
    {
        uint[] added;
        lock (FinalTakenLock)
        {
            added = [.. stats.Distinct().Except(_finalTaken)];
            if (added.Length > 0) _finalTaken = [.. _finalTaken, .. added];
        }
        return new FinalTakenHandOver(added);
    }

    sealed class FinalTakenHandOver(uint[] stats) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0 || stats.Length == 0) return;
            lock (FinalTakenLock)
                _finalTaken = [.. _finalTaken.Except(stats)];
        }
    }

    /// <summary>The final "less Damage Taken" share from the attribute implicits: each stat's attribute total divided by
    /// its X, added together and capped at 100%. The attribute totals include the item's own attributes.</summary>
    public static int LessTakenPct(CharacterStats.Pools pools, Func<uint, int> get) =>
        AttributeLessTakenPct(pools.Strength, pools.Dexterity, pools.Intelligence,
            get(LessPerStrength), get(LessPerDexterity), get(LessPerIntelligence));

    public static int AttributeLessTakenPct(int strength, int dexterity, int intelligence,
        int perStrength, int perDexterity, int perIntelligence) =>
        Per(strength, perStrength) + Per(dexterity, perDexterity) + Per(intelligence, perIntelligence);

    static readonly string[] PerAttrInputs = ["attribute", "per"];
    static readonly string[] FinalTakenBaseInputs = ["taken_pct", "conditional_pct", "less_pct"];
    static readonly string[] EsBypassInputs = ["damage", "bypass_pct"];
    static readonly string[] DotEarnedInputs = ["damage", "total_inc", "reduction_pct", "over_time_factor", "final_taken_pct", "carry"];
    static readonly string[] DotBypassCarryInputs = ["carry", "damage", "bypass_pct"];
    static readonly string[] DefenceEsMaxInputs = ["ordinary", "life", "mana", "increased", "life_pct", "mana_pct"];

    static int Per(int attribute, int per)
    {
        int code = per > 0 ? Math.Clamp(attribute / per, 0, 100) : 0;
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("incoming_attribute_less_taken_pct", code, PerAttrInputs, [attribute, per]), 0, 100);
    }

    /// <summary>The combined final damage-taken multiplier from <see cref="TakenStat"/>,
    /// <see cref="ConditionalTakenStat"/>, attribute implicits (<see cref="LessTakenPct"/>) and any handed-over
    /// final taken stats (<see cref="HandOverFinalTaken"/>).</summary>
    public static double FinalTakenFactor(CharacterStats.Pools pools, Func<uint, int> get) =>
        FinalTakenFactor(get, LessTakenPct(pools, get));

    /// <inheritdoc cref="FinalTakenFactor(CharacterStats.Pools, Func{uint, int})"/>
    public static double FinalTakenFactor(Func<uint, int> get, int lessPct = 0)
    {
        int takenPct = get(TakenStat), conditionalPct = get(ConditionalTakenStat);
        double factor = Math.Max(0, 1 + takenPct / 100.0)
            * Math.Max(0, 1 + conditionalPct / 100.0)
            * Math.Max(0, 1 - Math.Clamp(lessPct, 0, 100) / 100.0);
        if (Quantities.HasOverrides)
            factor = Quantities.OfDouble("incoming_final_taken_base_factor", factor, FinalTakenBaseInputs, [takenPct, conditionalPct, lessPct]);
        uint[] extra = _finalTaken;
        for (int i = 0; i < extra.Length; i++)
        {
            int pct = get(extra[i]);
            if (pct != 0) factor *= Math.Max(0, 1 + pct / 100.0);
        }
        return factor;
    }

    public static int Taken(int damage, Func<uint, int> get, int lessPct = 0)
    {
        decimal value = Math.Max(0, damage)
            * Math.Max(0m, 1 + get(TakenStat) / 100m)
            * Math.Max(0m, 1 + get(ConditionalTakenStat) / 100m)
            * (1 - Math.Clamp(lessPct, 0, 100) / 100m);
        uint[] extra = _finalTaken;
        for (int i = 0; i < extra.Length; i++)
        {
            int pct = get(extra[i]);
            if (pct != 0) value *= Math.Max(0m, 1 + pct / 100m);
        }
        double hitMore = HitMultipliers.Factor(get);
        if (hitMore != 1) value *= (decimal)hitMore;
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    public static int Damage(EnergyShield shield, int damage, int bypassPercent, double now)
    {
        int bypass = (int)(Math.Max(0L, damage) * Math.Clamp(bypassPercent, 0, 100) / 100);
        if (Quantities.HasOverrides)
            bypass = (int)Math.Clamp(Quantities.Of("es_bypass_damage_share", bypass, EsBypassInputs, [damage, bypassPercent]), 0, Math.Max(0, damage));
        return bypass + shield.Damage(Math.Max(0, damage) - bypass, false, now);
    }

    public static double FinalOverTimeTakenFactor(CharacterStats.Pools pools, Func<uint, int> get) =>
        FinalOverTimeTakenFactor(get, LessTakenPct(pools, get));

    static double FinalOverTimeTakenFactor(Func<uint, int> get, int lessPct) =>
        FinalTakenFactor(get, lessPct) * OverTimeMultipliers.Factor(get);

    public static int ChaosOverTimeIncreasedPct(Func<uint, int> get, bool inCausticCloud) =>
        (int)Math.Clamp((long)get(Stat.ChaosDamageTakenPlusPct) + ChaosOverTimeSpecificPct(get, inCausticCloud),
            int.MinValue, int.MaxValue);

    public static int ChaosOverTimeSpecificPct(Func<uint, int> get, bool inCausticCloud) =>
        (int)Math.Clamp((long)get(Stat.ChaosDamageTakenOverTimePlusPct)
            + (inCausticCloud ? get(Stat.ChaosDamageTakenOverTimePlusPctWhileInCausticCloud) : 0), int.MinValue, int.MaxValue);

    public static int IncreasedWhileLeeching(Func<uint, int> get) =>
        get(Stat.IsLeeching) != 0 ? get(Stat.DamageTakenPlusPctWhileLeeching) : 0;

    public static int TakenOverTime(double damage, Func<uint, int> get, ref double carry, int lessPct = 0,
        int typedIncreasedPct = 0, int reductionPct = 0, int finalTakenPct = 0) =>
        TakenOverTime(damage, get, ref carry, lessPct, false, typedIncreasedPct, reductionPct, finalTakenPct);

    internal static int TakenOverTime(double damage, Func<uint, int> get, ref double carry, int lessPct,
        bool increasedApplied, int typedIncreasedPct, int reductionPct = 0, int finalTakenPct = 0)
    {
        long totalInc = increasedApplied ? 0 : (long)get(Stat.BaseDamageTakenPlusPct) + get(Stat.DegenEffectPlusPct) + typedIncreasedPct + IncreasedWhileLeeching(get);
        double overTimeFactor = FinalOverTimeTakenFactor(get, lessPct);
        double earned = Math.Max(0, damage)
            * Math.Max(0, 1 + totalInc / 100.0)
            * Math.Max(0, 1 - Math.Clamp(reductionPct, 0, 100) / 100.0)
            * overTimeFactor
            * Math.Max(0, 1 + finalTakenPct / 100.0) + carry;
        if (Quantities.HasOverrides)
            earned = Math.Max(0, Quantities.OfDouble("incoming_dot_earned_damage", earned, DotEarnedInputs, [damage, totalInc, reductionPct, overTimeFactor, finalTakenPct, carry]));
        int whole = (int)Math.Clamp(Math.Floor(earned + 1e-9), 0, int.MaxValue);
        carry = Math.Max(0, earned - whole);
        return whole;
    }

    public static int DamageOverTime(EnergyShield shield, int damage, int bypassPercent, double now,
        ref double carry)
    {
        int clampedDamage = Math.Max(0, damage);
        double nextCarry = carry + clampedDamage * Math.Clamp(bypassPercent, 0, 100) / 100.0;
        if (Quantities.HasOverrides)
            nextCarry = Math.Max(0, Quantities.OfDouble("incoming_dot_es_bypass_carry", nextCarry, DotBypassCarryInputs, [carry, damage, bypassPercent]));
        carry = nextCarry;
        int bypass = (int)Math.Clamp(Math.Floor(carry + 1e-9), 0, clampedDamage);
        carry = Math.Max(0, carry - bypass);
        return bypass + shield.Damage(clampedDamage - bypass, false, now);
    }

    public static uint Maximum(uint ordinary, uint life, uint mana, int increased, int lifePercent, int manaPercent)
    {
        decimal extra = ((decimal)life * lifePercent + (decimal)mana * manaPercent) / 100;
        uint code = (uint)Math.Clamp(ordinary + decimal.Truncate(extra * Math.Max(0m, 100m + increased) / 100),
            0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (uint)Math.Clamp(Quantities.Of("incoming_defence_es_maximum", code, DefenceEsMaxInputs, [ordinary, life, mana, increased, lifePercent, manaPercent]), 0, int.MaxValue);
    }

    // Native 3.29.3c maximum ES (FUN_142531880): gain-as-extra terms scale from base Life/Mana with additive
    // (source + ES) increased% and each source's more multiplier, avoiding double-dipping scaled pools.
    public static uint MaximumFromBases(uint ordinary, decimal baseLife, long baseMana,
        int lifeIncreased, int manaIncreased, int energyShieldIncreased,
        decimal lifeMoreFactor, decimal manaMoreFactor,
        int lifePercent, int manaPercent,
        bool lifeIsOne = false, bool lifeAlreadyConverted = false,
        int energyShieldMorePct = 0, int mapHiddenLifeAndEsMorePct = 0)
    {
        decimal esMore = Math.Max(0m, (100m + energyShieldMorePct) / 100m);
        decimal mapHiddenMore = Math.Max(0m, (100m + mapHiddenLifeAndEsMorePct) / 100m);
        decimal manaExtra = manaPercent <= 0 || baseMana <= 0 ? 0m
            : (decimal)baseMana * manaPercent / 100m
                * Math.Max(0m, 100m + manaIncreased + energyShieldIncreased) / 100m
                * Math.Max(0m, manaMoreFactor) * esMore * mapHiddenMore;
        decimal lifeExtra = lifePercent <= 0 ? 0m
            : lifeIsOne ? (lifeAlreadyConverted ? 0m : 1m)
            : Math.Max(0m, baseLife) * lifePercent / 100m
                * Math.Max(0m, 100m + lifeIncreased + energyShieldIncreased) / 100m
                * Math.Max(0m, lifeMoreFactor) * esMore;
        decimal total = ordinary + Math.Round(manaExtra + lifeExtra, MidpointRounding.AwayFromZero);
        return (uint)Math.Clamp(total, 0m, int.MaxValue);
    }
}
