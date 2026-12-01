

/// <summary>A hit's conditional luck and unarmed melee multiplier. Native 0x1427ec030 adds ordinary,
/// low-life and Focus rolls plus Sharp and Brittle, then clamps the signed total to [-1, 1].
/// Its low-life input is virtual_on_low_life; it has no attack or melee gate, so spell critical rolls qualify.</summary>
public static class CriticalStrikePolicy
{
    public const uint UnarmedMeleeMultiplierStat = Stat.UnarmedMeleeAttackCriticalStrikeMultiplierPlus;

    public static bool OnLowLife(uint currentLife, uint maximumLife, int thresholdOverride = 0,
        int thresholdPercent = 0, bool countsAsLowLife = false) =>
        LowLife.Is(currentLife, maximumLife, LowLife.Threshold(thresholdOverride, thresholdPercent), countsAsLowLife);

    public static int ExtraRolls(long ordinary, long lowLife, bool onLowLife, long focus = 0,
        bool focused = false, bool sharpAndBrittle = false, bool extremeLuck = false)
    {
        int rolls = (int)Math.Clamp(
            ordinary + (onLowLife ? lowLife : 0L) + (focused ? focus : 0L) + (sharpAndBrittle ? 1L : 0L), -1, 1);
        return extremeLuck ? rolls * 2 : rolls;
    }

    /// <summary>Retain the existing normal critical draw (chance &gt; 0, Next(10000)); a lucky/unlucky policy adds
    /// one draw after that original draw (two with Azadi Crest's extreme luck). This local ordering preserves the
    /// zero-extra-roll path, and is not a claim about the official server's RNG sequence.</summary>
    public static bool Roll(int chancePerMyriad, Random random, int extraRolls)
    {
        if (chancePerMyriad <= 0) return false;
        bool result = random.Next(10_000) < chancePerMyriad;
        if (extraRolls == 0) return result;
        int draws = Math.Abs(extraRolls);
        for (int i = 0; i < draws; i++)
        {
            bool next = random.Next(10_000) < chancePerMyriad;
            result = extraRolls > 0 ? result || next : result && next;
        }
        return result;
    }

    /// <summary>Expected damage per attempted hit before target mitigation. Attack accuracy weights both landing
    /// and independent critical confirmation; luck applies only to the critical roll. Spells supply 100% hit chance.
    /// The caller supplies zero critical chance when critical strikes are prohibited.</summary>
    public static double DamageFactor(int chancePerMyriad, int multiplier, int extraRolls = 0, int hitChance = 100)
    {
        double chance = LuckyChance(chancePerMyriad, extraRolls);
        double landed = Math.Clamp(hitChance, 0, 100) / 100.0;
        chance *= landed;
        return landed * (1 - chance + chance * Math.Max(0, multiplier) / 100.0);
    }

    /// <summary>The Offence panel's "Effective Chance for Critical Strike" (permyriad): the chance after the luck
    /// policy (one extra roll, best or worst of two) and, for spells whose critical strikes bifurcate (the Assassin's
    /// <c>spell_critical_strikes_bifurcate</c>), after the second independent roll: 1 − (1 − c)². Path of Building's
    /// CalcOffence (16de4b82, BifurcateCrit) uses the same composition.</summary>
    public static int EffectiveChance(int chancePerMyriad, int extraRolls = 0, bool bifurcate = false)
    {
        double chance = LuckyChance(chancePerMyriad, extraRolls);
        if (bifurcate) chance = 1 - (1 - chance) * (1 - chance);
        return (int)Math.Round(chance * 10_000);
    }

    /// <summary>The chance for a bifurcating spell hit to be "twice critical": both independent rolls succeed, c² of the
    /// chance after luck; 0 without bifurcation.</summary>
    public static int DoubleCriticalChance(int chancePerMyriad, int extraRolls = 0, bool bifurcate = false)
    {
        if (!bifurcate) return 0;
        double chance = LuckyChance(chancePerMyriad, extraRolls);
        return (int)Math.Round(chance * chance * 10_000);
    }

    static double LuckyChance(int chancePerMyriad, int extraRolls)
    {
        double chance = Math.Clamp(chancePerMyriad, 0, 10_000) / 10_000.0;
        if (extraRolls > 0) chance = 1 - Math.Pow(1 - chance, 1 + extraRolls);
        else if (extraRolls < 0) chance = Math.Pow(chance, 1 - extraRolls);
        return chance;
    }

    public static int Multiplier(int ordinaryMultiplier, long rawUnarmedMeleeBonus, bool emptyActiveMainHand,
        bool meleeAttack, bool spell = false) => emptyActiveMainHand && meleeAttack && !spell
            ? (int)Math.Clamp((long)ordinaryMultiplier + rawUnarmedMeleeBonus, int.MinValue, int.MaxValue)
            : ordinaryMultiplier;
}
