/// <summary>The mastery effects that count allocated masteries (PassiveSkillMasteryEffects Attributes3-5 and Life1):
/// "+5 to Strength per Allocated Mastery Passive Skill" and "10% more Maximum Life if you have at least 6 Life
/// Masteries allocated". Every allocated mastery node has its effect chosen, so allocated mastery nodes are counted;
/// a runegrafted one too, since the Runegraft replaces the node's effect, not the allocated mastery.</summary>
public static class MasteryCounts
{
    const int LifeMasteriesNeeded = 6;

    static readonly (uint PerMastery, uint Attribute)[] PerMasteryAttributes =
    [
        (Stat.AdditionalStrengthPerAllocatedMastery, Stat.AdditionalStrength),
        (Stat.AdditionalDexterityPerAllocatedMastery, Stat.AdditionalDexterity),
        (Stat.AdditionalIntelligencePerAllocatedMastery, Stat.AdditionalIntelligence),
    ];

    static readonly (uint PerDifferentMastery, uint Target)[] PerDifferentMasteryStats =
    [
        (Stat.RecoverPctLifeOnKillPerDifferentMastery, Stat.RecoverPctMaximumLifeOnKill),
        (Stat.RecoverPctManaOnKillPerDifferentMastery, Stat.RecoverPctMaximumManaOnKill),
        (Stat.RecoverPctEsOnKillPerDifferentMastery, Stat.RecoverEnergyShieldPctOnKill),
        (Stat.EnergyShieldRechargeRatePlusPctPerDifferentMastery, Stat.EnergyShieldRechargeRatePlusPct),
    ];

    /// <summary>Adds the per-mastery attributes and per-different-mastery bonuses to the passive sum, publishes
    /// <see cref="Stat.NumberOfDifferentMasteries"/> / <see cref="Stat.NumberOfMasteriesAllocated"/> when active,
    /// and drops the Life Mastery's more Life while fewer than six Life masteries are allocated. Returns the
    /// attributes added, for the wide attribute view.</summary>
    public static List<(uint Attribute, long Value)> Apply(Dictionary<uint, int> passives, IEnumerable<ushort> nodes,
        PassiveTree tree, bool deferRecharge = false)
    {
        var added = new List<(uint, long)>();
        bool lifeMore = passives.ContainsKey(Stat.LifeMasteryCountMaximumLifePlusPctFinal);
        bool tricksterMore = passives.GetValueOrDefault(Stat.TricksterDamagePlusPctFinalPerDifferentMastery) != 0;
        bool hasPerDifferent = tricksterMore
            || PerDifferentMasteryStats.Any(rule => passives.GetValueOrDefault(rule.PerDifferentMastery) != 0);
        bool hasPerAllocated = PerMasteryAttributes.Any(rule => passives.GetValueOrDefault(rule.PerMastery) != 0);
        if (!lifeMore && !hasPerAllocated && !hasPerDifferent) return added;
        var masteries = nodes.Where(n => tree.Find(n) is { IsMastery: true }).ToArray();
        if (masteries.Length > 0)
            passives[Stat.NumberOfMasteriesAllocated] = masteries.Length;
        foreach (var (perMastery, attribute) in PerMasteryAttributes)
            if (passives.GetValueOrDefault(perMastery) is int value and not 0)
            {
                long total = (long)value * masteries.Length;
                passives[attribute] = ActorScale.Saturate(passives.GetValueOrDefault(attribute) + total);
                added.Add((attribute, total));
            }
        if (hasPerDifferent)
        {
            int distinctMasteries = masteries.Select(n => tree.Find(n)!.MasteryGroup).Distinct().Count();
            if (distinctMasteries > 0)
            {
                passives[Stat.NumberOfDifferentMasteries] = distinctMasteries;
                foreach (var (perDifferent, target) in PerDifferentMasteryStats)
                    if ((!deferRecharge || target != Stat.EnergyShieldRechargeRatePlusPct)
                        && passives.GetValueOrDefault(perDifferent) is int value and not 0)
                    {
                        long total = (long)value * distinctMasteries;
                        passives[target] = ActorScale.Saturate(passives.GetValueOrDefault(target) + total);
                    }
            }
        }
        // A Life mastery is one whose group offers this effect.
        if (lifeMore && masteries.Count(n => tree.EffectsFor(n)
                .Any(e => e.Stats.Any(s => s.Key == Stat.LifeMasteryCountMaximumLifePlusPctFinal))) < LifeMasteriesNeeded)
            passives.Remove(Stat.LifeMasteryCountMaximumLifePlusPctFinal);
        return added;
    }

    internal static void ApplyRecharge(Dictionary<uint, int> passives, IEnumerable<ushort> nodes, PassiveTree tree)
    {
        int rate = passives.GetValueOrDefault(Stat.EnergyShieldRechargeRatePlusPctPerDifferentMastery);
        if (rate == 0) return;
        int distinct = passives.GetValueOrDefault(Stat.NumberOfDifferentMasteries);
        if (distinct == 0)
            distinct = nodes.Select(tree.Find).Where(node => node is { IsMastery: true })
                .Select(node => node!.MasteryGroup).Distinct().Count();
        if (distinct == 0) return;
        passives[Stat.NumberOfDifferentMasteries] = distinct;
        passives[Stat.EnergyShieldRechargeRatePlusPct] = ActorScale.Saturate(
            passives.GetValueOrDefault(Stat.EnergyShieldRechargeRatePlusPct) + (long)rate * distinct);
    }
}
