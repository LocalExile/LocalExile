/// <summary>
/// Minion stat-inheritance gaps not covered by <c>GolemModifiers</c>'s generic <c>minion_</c> prefix stripping
/// (blind immunity, tri-elemental ailment chance, golem scale, Spectre-scoped stats, ES chaos-bypass / ignore-res
/// flags) and skill-scoped Threshold Jewel stat projections. Zero per-frame allocations.
/// </summary>
public static class MinionAndThresholdMechanics
{
    static int SaturatingAdd(int a, int b) => (int)Math.Clamp((long)a + b, int.MinValue, int.MaxValue);

    static void AddInto(Func<uint, int> read, Action<uint, int> write, uint stat, int delta)
    {
        if (delta == 0) return;
        write(stat, SaturatingAdd(read(stat), delta));
    }

    static bool MatchesSkillFamily(string? effectId, string prefix)
    {
        if (string.IsNullOrEmpty(effectId)) return false;
        if (effectId.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        if (effectId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            int len = prefix.Length;
            if (effectId.Length > len && (effectId.AsSpan(len).StartsWith("Alt", StringComparison.OrdinalIgnoreCase)
                || effectId[len] == '_'))
                return true;
        }
        return effectId.StartsWith("Vaal", StringComparison.OrdinalIgnoreCase)
            && effectId.AsSpan(4).Equals(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Applies owner minion stats that <c>GolemModifiers</c>'s <c>minion_</c> strip does not project
    /// (<c>minions_cannot_be_blinded</c>, <c>minion_chance_to_freeze_shock_ignite_%</c>, <c>golem_scale_+%</c>,
    /// and <c>spectres_*</c>). Stats already projected by <c>GolemModifiers</c> (including <c>minion_has_unholy_might</c>
    /// and <c>minion_base_physical_damage_%_to_convert_to_*</c>) are intentionally omitted to avoid double-counting.
    /// </summary>
    public static void ApplyMinionExtraStatsInto(Func<uint, int> playerGet, string? minionKind, bool isGolem,
        Func<uint, int> readTarget, Action<uint, int> writeTarget)
    {
        if (playerGet(Stat.MinionsCannotBeBlinded) != 0)
            writeTarget(Stat.CannotBeBlinded, 1);
        if (playerGet(Stat.MinionChaosDamageDoesNotBypassEnergyShield) != 0)
            writeTarget(Stat.ChaosDamageDoesNotBypassEnergyShield, 1);
        if (playerGet(Stat.MinionHitsIgnoreEnemyElementalResistancesWhileHasEnergyShield) != 0)
            writeTarget(Stat.HitsIgnoreEnemyElementalResistancesWhileHasEnergyShield, 1);

        int triAilment = playerGet(Stat.MinionChanceToFreezeShockIgnitePct);
        if (triAilment != 0)
        {
            AddInto(readTarget, writeTarget, Stat.BaseChanceToFreezePct, triAilment);
            AddInto(readTarget, writeTarget, Stat.BaseChanceToShockPct, triAilment);
            AddInto(readTarget, writeTarget, Stat.BaseChanceToIgnitePct, triAilment);
        }

        if (isGolem)
            AddInto(readTarget, writeTarget, Stat.BaseActorScalePlusPct, playerGet(Stat.GolemScalePlusPct));

        if (string.Equals(minionKind, "Spectre", StringComparison.OrdinalIgnoreCase))
        {
            AddInto(readTarget, writeTarget, Stat.AdditionalBaseCriticalStrikeChance,
                playerGet(Stat.SpectresAdditionalBaseCriticalStrikeChance));
            AddInto(readTarget, writeTarget, Stat.AdditionalMaximumAllResistancesPct,
                playerGet(Stat.SpectresBaseMaximumAllResistancesPct));
            AddInto(readTarget, writeTarget, Stat.BaseSkillAreaOfEffectPlusPct,
                playerGet(Stat.SpectresBaseSkillAreaOfEffectPlusPct));
            AddInto(readTarget, writeTarget, Stat.NumberOfAdditionalProjectiles,
                playerGet(Stat.SpectresNumberOfAdditionalProjectiles));
        }
    }

    /// <summary>Whether chaos damage bypasses a minion's Energy Shield.</summary>
    public static bool MinionChaosDamageBypassesEnergyShield(Func<uint, int> playerGet, Func<uint, int> minionGet) =>
        playerGet(Stat.MinionChaosDamageDoesNotBypassEnergyShield) == 0
        && minionGet(Stat.ChaosDamageDoesNotBypassEnergyShield) == 0;

    /// <summary>Whether minion hits ignore enemy elemental resistances while the minion has Energy Shield.</summary>
    public static bool MinionHitsIgnoreEnemyElementalResistances(Func<uint, int> playerGet, int minionCurrentEnergyShield) =>
        minionCurrentEnergyShield > 0
        && playerGet(Stat.MinionHitsIgnoreEnemyElementalResistancesWhileHasEnergyShield) != 0;

    /// <summary>Projects unconsumed skill-scoped Threshold Jewel stats into matching active skills (base/Vaal/transfigured).</summary>
    public static void ApplyThresholdJewelSkillStatsInto(string? effectId, Func<uint, int> read, Action<uint, int> write)
    {
        if (string.IsNullOrEmpty(effectId)) return;

        if (MatchesSkillFamily(effectId, "Spark"))
        {
            AddInto(read, write, Stat.NumberOfAdditionalProjectiles, read(Stat.SparkNumberOfAdditionalProjectiles));
            return;
        }
        if (MatchesSkillFamily(effectId, "EtherealKnives"))
        {
            AddInto(read, write, Stat.NumberOfAdditionalProjectiles, read(Stat.EtherealKnivesNumberOfAdditionalProjectiles));
            return;
        }
        if (MatchesSkillFamily(effectId, "GlacialCascade"))
        {
            AddInto(read, write, Stat.PhysicalDamagePctToConvertToCold, read(Stat.GlacialCascadePhysicalDamagePctToConvertToCold));
            return;
        }
        if (MatchesSkillFamily(effectId, "GlacialHammer"))
        {
            AddInto(read, write, Stat.PhysicalDamagePctToConvertToCold, read(Stat.GlacialHammerPhysicalDamagePctToConvertToCold));
            return;
        }
        if (effectId.Contains("ZombieSlam", StringComparison.OrdinalIgnoreCase))
            AddInto(read, write, Stat.DamagePlusPct, read(Stat.ZombieSlamDamagePlusPct));
    }
}
