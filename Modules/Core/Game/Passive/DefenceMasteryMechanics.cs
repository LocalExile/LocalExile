public static partial class Game
{
    static readonly string[] RangedArmourInputs = ["armour", "defend_pct"];

    /// <summary>Effective armour after applying <c>defend_with_%_armour_against_ranged_attacks</c>.</summary>
    public static int EffectiveArmourForIncomingHit(int armour, IReadOnlyDictionary<uint, int> stats, bool ranged)
    {
        if (armour <= 0 || !ranged) return armour;
        int pct = stats.GetValueOrDefault(Stat.DefendWithPctArmourAgainstRangedAttacks);
        if (pct <= 0) return armour;
        double effective = armour * (pct / 100.0);
        if (Quantities.HasOverrides)
            effective = Quantities.OfDouble("wave12_ranged_armour_effective", effective, RangedArmourInputs, [armour, pct]);
        return (int)Math.Clamp(Math.Round(effective), 0, int.MaxValue);
    }

    /// <summary>Returns false when a suppressed spell hit cannot inflict elemental ailments on the player.</summary>
    public static bool CanInflictAilmentFromSpellHit(bool suppressed, IReadOnlyDictionary<uint, int> stats) =>
        !(suppressed && stats.GetValueOrDefault(Stat.SuppressedSpellDamageCannotInflictElementalAilments) != 0);

    /// <summary>Applies Fire, Cold, and Lightning Exposure when suppressing an enemy spell hit.</summary>
    public static void OnSuppressedEnemySpellLocked(Player player, SpawnedMonster? attacker,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (attacker is null || !attacker.Hostile || attacker.Dead || attacker.Life == 0 || player.PlayerLife == 0) return;
        SuppressionExposure(attacker, stats, now, recordPlayerEvent: true);
    }

    static void SuppressionExposure(SpawnedMonster attacker, IReadOnlyDictionary<uint, int> stats,
        double now, bool recordPlayerEvent)
    {
        if (stats.GetValueOrDefault(Stat.InflictAllExposureOnEnemiesWhenSuppressingTheirSpell) == 0
            || stats.GetValueOrDefault(Stat.CannotInflictExposure) != 0) return;
        if (attacker.Effects[Stat.ImmuneToExposure] > 0) return;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            if (InflictedExposure(stats.GetValueOrDefault, ExposureTypes[i], DefaultExposure) is < 0 and var magnitude)
                Expose(attacker, i, magnitude, now, recordPlayerEvent: recordPlayerEvent);
        }
    }

    /// <summary>Whether the player is stun-immune via <see cref="Stat.OccultistImmuneToStunWhileHasEnergyShield"/>.</summary>
    public static bool HasOccultistEnergyShieldStunImmunity(IReadOnlyDictionary<uint, int> stats, bool hasCurrentEnergyShield) =>
        hasCurrentEnergyShield && stats.GetValueOrDefault(Stat.OccultistImmuneToStunWhileHasEnergyShield) != 0;
}
