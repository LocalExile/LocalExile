
using GameServer.Core.World;

/// <summary>A hit's conditional luck and unarmed melee multiplier. Native 0x1427ec030 adds ordinary,
/// low-life and Focus rolls plus Sharp and Brittle, then resolves their combined sign.
/// Its low-life input is virtual_on_low_life; it has no attack or melee gate, so spell critical rolls qualify.</summary>
public static class CriticalStrikePolicy
{
    public const uint UnarmedMeleeMultiplierStat = Stat.UnarmedMeleeAttackCriticalStrikeMultiplierPlus;

    public static bool OnLowLife(uint currentLife, uint maximumLife, int thresholdOverride = 0,
        int thresholdPercent = 0, bool countsAsLowLife = false) =>
        LowLife.Is(currentLife, maximumLife, LowLife.Threshold(thresholdOverride, thresholdPercent), countsAsLowLife);

    public static int ExtraRolls(long ordinary, long lowLife, bool onLowLife, long focus = 0,
        bool focused = false, bool sharpAndBrittle = false, bool extreme = false) =>
        RandomRolls.LuckRolls(Math.Sign(ordinary + (onLowLife ? lowLife : 0L) + (focused ? focus : 0L)
            + (sharpAndBrittle ? 1L : 0L)), extreme);

    /// <summary>All rolls occur even if the first already decides the result.</summary>
    public static bool Roll(int chancePerMyriad, Random random, int extraRolls) =>
        chancePerMyriad > 0 && RandomRolls.ChanceRoll(random, 10_000, extraRolls) < chancePerMyriad;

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
    /// policy (best or worst of two or three) and, for spells whose critical strikes bifurcate (the Assassin's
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

    static double LuckyChance(int chancePerMyriad, int extraRolls) =>
        RandomRolls.EffectiveChance(Math.Clamp(chancePerMyriad, 0, 10_000) / 10_000.0, extraRolls);

    public static int Multiplier(int ordinaryMultiplier, long rawUnarmedMeleeBonus, bool emptyActiveMainHand,
        bool meleeAttack, bool spell = false) => emptyActiveMainHand && meleeAttack && !spell
            ? (int)Math.Clamp((long)ordinaryMultiplier + rawUnarmedMeleeBonus, int.MinValue, int.MaxValue)
            : ordinaryMultiplier;
}
