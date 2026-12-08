public static partial class Game
{
    static double ArmourFactorForIncomingHit(IReadOnlyDictionary<uint, int> stats, bool ranged)
    {
        if (!ranged) return 1.0;
        int pct = stats.GetValueOrDefault(Stat.DefendWithPctArmourAgainstRangedAttacks);
        return pct > 0 ? pct / 100.0 : 1.0;
    }

    /// <summary>Effective armour after applying <c>defend_with_%_armour_against_ranged_attacks</c>.</summary>
    public static int EffectiveArmourForIncomingHit(int armour, IReadOnlyDictionary<uint, int> stats, bool ranged)
    {
        if (armour <= 0 || !ranged) return armour;
        double factor = ArmourFactorForIncomingHit(stats, ranged: true);
        return factor == 1.0 ? armour : ActorScale.Saturate((long)Math.Round(armour * factor));
    }
}
