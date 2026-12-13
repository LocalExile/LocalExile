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
        if (Quantities.HasOverrides)
        {
            int pct = stats.GetValueOrDefault(Stat.DefendWithPctArmourAgainstRangedAttacks);
            if (pct > 0)
                return ActorScale.Saturate((long)Math.Round(ComputeRangedArmourEffective(armour, pct)));
        }
        double factor = ArmourFactorForIncomingHit(stats, ranged: true);
        return factor == 1.0 ? armour : ActorScale.Saturate((long)Math.Round(armour * factor));
    }

    /// <summary>Returns false when a suppressed spell hit cannot inflict elemental ailments on the player.</summary>
    public static bool CanInflictAilmentFromSpellHit(bool suppressed, IReadOnlyDictionary<uint, int> stats) =>
        !(suppressed && stats.GetValueOrDefault(Stat.SuppressedSpellDamageCannotInflictElementalAilments) != 0);

    /// <summary>Applies Fire, Cold, and Lightning Exposure when suppressing an enemy spell hit.</summary>
    public static void OnSuppressedEnemySpellLocked(Player player, SpawnedMonster? attacker,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (attacker is null || !attacker.Hostile || attacker.Dead || attacker.Life == 0 || player.PlayerLife == 0) return;
        if (stats.GetValueOrDefault(Stat.InflictAllExposureOnEnemiesWhenSuppressingTheirSpell) == 0
            || stats.GetValueOrDefault(Stat.CannotInflictExposure) != 0) return;
        if (attacker.Effects[Stat.ImmuneToExposure] > 0) return;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            if (InflictedExposure(stats.GetValueOrDefault, ExposureTypes[i], DefaultExposure) is < 0 and var magnitude)
                Expose(attacker, i, magnitude, now);
        }
    }

    /// <summary>Whether the player is stun-immune via <see cref="Stat.OccultistImmuneToStunWhileHasEnergyShield"/>.</summary>
    public static bool HasOccultistEnergyShieldStunImmunity(IReadOnlyDictionary<uint, int> stats, bool hasCurrentEnergyShield) =>
        hasCurrentEnergyShield && stats.GetValueOrDefault(Stat.OccultistImmuneToStunWhileHasEnergyShield) != 0;
}
