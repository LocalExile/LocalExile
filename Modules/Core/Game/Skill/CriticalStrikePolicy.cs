

/// <summary>A hit's conditional luck and unarmed melee multiplier. Native 0x1427ec030 adds ordinary,
/// low-life and Focus rolls plus Sharp and Brittle, then clamps the signed total to [-1, 1].
/// Its low-life input is virtual_on_low_life; it has no attack or melee gate, so spell critical rolls qualify.</summary>
public static class CriticalStrikePolicy
{
    static readonly string[] ExtraRollsInputs = ["ordinary", "low_life", "on_low_life", "focus", "focused", "sharp_brittle"],
        DamageFactorInputs = ["chance_permyriad", "multiplier", "extra_rolls", "hit_chance"],
        ChanceBifurcateInputs = ["chance_permyriad", "extra_rolls", "bifurcate"],
        MultiplierInputs = ["ordinary", "bonus", "unarmed_melee"];

    public const uint UnarmedMeleeMultiplierStat = Stat.UnarmedMeleeAttackCriticalStrikeMultiplierPlus;

    public static bool OnLowLife(uint currentLife, uint maximumLife, int thresholdOverride = 0,
        int thresholdPercent = 0, bool countsAsLowLife = false) =>
        LowLife.Is(currentLife, maximumLife, LowLife.Threshold(thresholdOverride, thresholdPercent), countsAsLowLife);

    public static int ExtraRolls(long ordinary, long lowLife, bool onLowLife, long focus = 0,
        bool focused = false, bool sharpAndBrittle = false)
    {
        int onLow = onLowLife ? 1 : 0, isFocused = focused ? 1 : 0, sharp = sharpAndBrittle ? 1 : 0;
        int code = (int)Math.Clamp(
            ordinary + (onLowLife ? lowLife : 0L) + (focused ? focus : 0L) + (sharpAndBrittle ? 1L : 0L), -1, 1);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("crit_extra_rolls_clamped", code, ExtraRollsInputs,
                [ordinary, lowLife, onLow, focus, isFocused, sharp]), -1, 1);
    }

    /// <summary>Retain the existing normal critical draw (chance &gt; 0, Next(10000)); a lucky/unlucky policy adds
    /// one draw after that original draw. This local ordering preserves the zero-extra-roll path, and is not a
    /// claim about the official server's RNG sequence. Both draws occur even when the first decides the result.</summary>
    public static bool Roll(int chancePerMyriad, Random random, int extraRolls)
    {
        if (chancePerMyriad <= 0) return false;
        bool first = random.Next(10_000) < chancePerMyriad;
        if (extraRolls == 0) return first;
        bool second = random.Next(10_000) < chancePerMyriad;
        return extraRolls > 0 ? first || second : first && second;
    }

    /// <summary>Expected damage per attempted hit before target mitigation. Attack accuracy weights both landing
    /// and independent critical confirmation; luck applies only to the critical roll. Spells supply 100% hit chance.
    /// The caller supplies zero critical chance when critical strikes are prohibited.</summary>
    public static double DamageFactor(int chancePerMyriad, int multiplier, int extraRolls = 0, int hitChance = 100)
        => DamageFactor(null, chancePerMyriad, multiplier, extraRolls, hitChance);

    internal static double DamageFactor(IReadOnlyDictionary<uint, int>? stats, int chancePerMyriad,
        int multiplier, int extraRolls, int hitChance = 100, bool bifurcate = false)
    {
        double normal = stats is null ? 1 : HitRollModifiers.StrikeDamageFactor(false, stats);
        double critical = stats is null ? 1 : HitRollModifiers.StrikeDamageFactor(true, stats);
        double landed = Math.Clamp(hitChance, 0, 100) / 100.0;
        double chance = LuckyChance(chancePerMyriad, extraRolls) * landed;
        double twice = bifurcate ? chance * chance : 0;
        if (bifurcate) chance = 1 - (1 - chance) * (1 - chance);
        double code = landed * ((1 - chance) * normal + critical *
            (chance * Math.Max(0, multiplier) + twice * Math.Max(0, multiplier - 100d)) / 100d);
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("crit_damage_factor", code, DamageFactorInputs, [chancePerMyriad, multiplier, extraRolls, hitChance]));
    }

    /// <summary>The Offence panel's "Effective Chance for Critical Strike" (permyriad): the chance after the luck
    /// policy (one extra roll, best or worst of two) and, for spells whose critical strikes bifurcate (the Assassin's
    /// <c>spell_critical_strikes_bifurcate</c>), after the second independent roll: 1 − (1 − c)². Path of Building's
    /// CalcOffence (16de4b82, BifurcateCrit) uses the same composition.</summary>
    public static int EffectiveChance(int chancePerMyriad, int extraRolls = 0, bool bifurcate = false)
    {
        double chance = LuckyChance(chancePerMyriad, extraRolls);
        if (bifurcate) chance = 1 - (1 - chance) * (1 - chance);
        int code = (int)Math.Round(chance * 10_000);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("crit_effective_chance", code, ChanceBifurcateInputs,
                [chancePerMyriad, extraRolls, bifurcate ? 1 : 0]), 0, 10_000);
    }

    /// <summary>The chance for a bifurcating spell hit to be "twice critical": both independent rolls succeed, c² of the
    /// chance after luck; 0 without bifurcation.</summary>
    public static int DoubleCriticalChance(int chancePerMyriad, int extraRolls = 0, bool bifurcate = false)
    {
        double chance = LuckyChance(chancePerMyriad, extraRolls);
        int code = !bifurcate ? 0 : (int)Math.Round(chance * chance * 10_000);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("crit_double_critical_chance", code, ChanceBifurcateInputs,
                [chancePerMyriad, extraRolls, bifurcate ? 1 : 0]), 0, 10_000);
    }

    internal static long FinalRepeatIncrease(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> own) =>
        (long)stats.GetValueOrDefault(Stat.SpellSkillsCriticalStrikeChancePlusPctOnFinalRepeat)
        + own.GetValueOrDefault(Stat.SpellSkillsCriticalStrikeChancePlusPctOnFinalRepeat);

    internal static int FinalRepeatMultiplier(int ordinary, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int> own)
    {
        long bonus = (long)stats.GetValueOrDefault(Stat.SpellSkillsCriticalStrikeMultiplierPlusOnFinalRepeat)
            + own.GetValueOrDefault(Stat.SpellSkillsCriticalStrikeMultiplierPlusOnFinalRepeat);
        return bonus == 0 ? ordinary : Game.CriticalHitMultiplier(ordinary + bonus, stats, own);
    }

    // Average the original cast and its repeats. A forced final repeat bypasses luck and the second roll.
    internal static (int Chance, int Effective, int Twice, double Factor) SpellPanel(IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int> own, int chance, int multiplier, int luck, bool bifurcate, int repeats,
        int? finalChance = null)
    {
        bool Has(uint key) => stats.GetValueOrDefault(key) != 0 || own.GetValueOrDefault(key) != 0;
        bool finalOnly = Has(Stat.SpellSkillsNeverCritExceptOnFinalRepeat);
        bool forced = repeats > 0 && Has(Stat.SpellSkillsAlwaysCritOnFinalRepeat)
            && !Game.CriticalProhibitedBy(stats, attack: false, own);
        int ordinary = finalOnly ? 0 : chance;
        int effective = EffectiveChance(ordinary, luck, bifurcate);
        int twice = DoubleCriticalChance(ordinary, luck, bifurcate);
        double factor = DamageFactor(stats, ordinary, multiplier, luck, bifurcate: bifurcate);
        if (repeats <= 0) return (ordinary, effective, twice, factor);
        int lastMultiplier = FinalRepeatMultiplier(multiplier, stats, own);
        int final = forced ? 10_000 : finalChance ?? chance;
        if (!forced && final == ordinary && lastMultiplier == multiplier) return (ordinary, effective, twice, factor);

        int Average(int initial, int last) => (int)Math.Round(((double)initial * repeats + last) / (repeats + 1d));
        double lastFactor = DamageFactor(stats, final, lastMultiplier, luck, bifurcate: !forced && bifurcate);
        return (Average(ordinary, final), Average(effective, EffectiveChance(final, luck, bifurcate)),
            Average(twice, forced ? 0 : DoubleCriticalChance(final, luck, bifurcate)),
            (factor * repeats + lastFactor) / (repeats + 1d));
    }

    static double LuckyChance(int chancePerMyriad, int extraRolls)
    {
        double chance = Math.Clamp(chancePerMyriad, 0, 10_000) / 10_000.0;
        if (extraRolls > 0) chance = 1 - (1 - chance) * (1 - chance);
        else if (extraRolls < 0) chance *= chance;
        return chance;
    }

    public static int Multiplier(int ordinaryMultiplier, long rawUnarmedMeleeBonus, bool emptyActiveMainHand,
        bool meleeAttack, bool spell = false)
    {
        bool unarmedMelee = emptyActiveMainHand && meleeAttack && !spell;
        int code = unarmedMelee
            ? (int)Math.Clamp((long)ordinaryMultiplier + rawUnarmedMeleeBonus, int.MinValue, int.MaxValue)
            : ordinaryMultiplier;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("crit_unarmed_multiplier", code, MultiplierInputs,
                [ordinaryMultiplier, rawUnarmedMeleeBonus, unarmedMelee ? 1 : 0]), int.MinValue, int.MaxValue);
    }
}
