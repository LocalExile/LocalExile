using GameServer.Core.World;

public static partial class Game
{
    public static class GolemPools
    {
        public readonly record struct Result(
            double RawBaseLife,
            double LifeIncreasedPercent,
            double LifeMore,
            double EnergyShieldIncreasedPercent,
            double DefencesIncreasedPercent,
            double EnergyShieldMore,
            double ConversionPercent,
            double MaximumEnergyShield,
            uint MaximumLife,
            bool Fatal,
            int ChaosResistance);

    public static Result Calculate(MonsterCatalog monsters, MonsterCatalog.Variety variety, byte level,
        GolemState.Golem golem, IReadOnlyDictionary<uint, int> player, MonsterModEffects effects)
    {
        int Own(uint name) => GolemStat(golem.Own, name);
        int Player(uint name) => GolemStat(player, name);

        // Pools use the summon snapshot, before any enemy debuffs or temporary exposure.
        int Resistance(DamageType type) => MonsterResistanceIsZero(effects, type) ? 0
            : ScaleMonsterResistance(effects, type, ActorScale.Saturate(
                (long)HitMitigation.Resistance(monsters, variety, level, type).Value + effects.Resistance(type)));
        int Maximum(DamageType type, uint typed) => (int)Math.Clamp(
            (long)effects.MaximumResistance(type) + effects[typed], 0L, DamageModel.MaxResistCap);

        var inherited = golem.InheritedMods.Effects;
        double rawBaseLife = (golem.BaseLifeOverride ?? monsters.BaseLife(variety, level) ?? 100)
            + effects[Stat.BaseMaximumLife]
            + (golem.Definition.Kind == "Zombie" ? Player(Stat.ZombieMaximumLifePlus) : 0);
        int familyLife = golem.Definition.IsGolem ? Player(Stat.GolemMaximumLifePlusPct) : golem.Definition.Kind switch
        {
            "Zombie" => ActorScale.Saturate((long)Player(Stat.BaseZombieMaximumLifePlusPct) + Player(Stat.ZombieMaximumLifePlusPct)),
            "Spectre" => Player(Stat.BaseSpectreMaximumLifePlusPct),
            "RagingSpirit" => Player(Stat.MinionRagingSpiritMaximumLifePlusPct),
            _ => 0,
        };
        int jointPools = effects[Stat.MaximumLifeManaAndEnergyShieldPlusPct];
        double lifeIncreased = (long)effects[Stat.MaximumLifePlusPct] + jointPools + familyLife;
        if (Player(Stat.MinionLifeIncreasedByOvercappedFireResistance) != 0)
        {
            int maximum = Maximum(DamageType.Fire, Stat.BaseMaximumFireDamageResistancePct);
            lifeIncreased += Math.Max(0L, (long)Resistance(DamageType.Fire) - maximum);
        }
        double lifeMore = Math.Max(0, 1 + Own(Stat.ActiveSkillMinionLifePlusPctFinal) / 100.0)
            * Math.Max(0, 1 + Own(Stat.SupportMinionMaximumLifePlusPctFinal) / 100.0)
            * Math.Max(0, 1 + Own(Stat.SupportMinionDamageMinionLifePlusPctFinal) / 100.0)
            * Math.Max(0, 1 + Player(Stat.NecromancerDefensiveNotableMinionMaximumLifePlusPctFinal) / 100.0)
            * (golem.Definition.IsGolem ? Math.Max(0, 1 + GolemTether(player, "life") / 100.0) : 1);
        if (golem.Definition.Kind is "Flame" or "Ice" or "Lightning"
            && Player(Stat.ElementalGolemsMaximumLifeIsDoubled) > 0)
            lifeMore *= 2;
        if (golem.Definition.Kind != "Reaper")
            lifeMore *= Math.Max(0, 1 + Player(Stat.ActiveSkillNonReaperMinionMaximumLifePlusPctFinal) / 100d);

        lifeMore *= Math.Max(0, 1 + inherited[Stat.MonsterLifePlusPctFinalFromRarity] / 100d)
            * Math.Max(0, 1 + inherited[MonsterModCatalog.RarityTableLifeStat] / 100d)
            * Math.Max(0, 1 + inherited[MonsterModCatalog.MapHiddenLifeStat] / 100d);

        int chaosResistance = DamageModel.Capped(Resistance(DamageType.Chaos),
            Maximum(DamageType.Chaos, Stat.BaseMaximumChaosDamageResistancePct));
        long conversionBasis = effects[Stat.MaximumLifePctToConvertToMaximumEnergyShield] + (long)effects[
            Stat.MaximumLifePctToConvertToMaximumEnergyShieldPer1PctChaosResistance]
            * Math.Max(0, chaosResistance);
        double conversion = Math.Clamp(conversionBasis, 0, 100);
        bool fatal = conversion >= 100;
        double lifeMultiplier = Math.Max(.01, 1 + lifeIncreased / 100);
        double remainingLife = rawBaseLife * lifeMultiplier * lifeMore * Math.Max(0, 1 - conversion / 100);
        uint maximumLife = fatal ? 0
            : (uint)Math.Clamp(Math.Floor(remainingLife), 1, int.MaxValue);

        double energyShieldIncreased = (long)effects[Stat.MaximumEnergyShieldPlusPct] + jointPools;
        if (effects[Stat.EnergyShieldIncreasedByChaosResistance] != 0 && effects[Stat.ZeroChaosResistance] == 0)
            energyShieldIncreased += chaosResistance;
        double defencesIncreased = (long)effects[Stat.GlobalDefencesPlusPct] + effects[Stat.CombinedGlobalDefencesPlusPct];
        double joint = Math.Max(0, 1 + ((double)lifeIncreased + energyShieldIncreased - jointPools + defencesIncreased) / 100);
        double energyShieldMore = Math.Max(0, 1 + Own(Stat.ActiveSkillMinionEnergyShieldPlusPctFinal) / 100.0)
            * Math.Max(0, 1 + effects[Stat.EnergyShieldPlusPctFinalForMinion] / 100.0);
        double gained = rawBaseLife * Math.Max(0, effects[Stat.MaximumLifePctToAddAsMaximumEnergyShield]
            + conversion) / 100d * joint * lifeMore * energyShieldMore;
        long shieldFromStrength = (long)(Math.Max(0, effects[Stat.Strength]) / 5) * effects[Stat.MaximumEnergyShieldPlusPer5Strength];
        double flat = (effects[Stat.BaseMaximumEnergyShield] + shieldFromStrength)
            * Math.Max(0, 1 + (energyShieldIncreased + defencesIncreased) / 100d)
            * energyShieldMore;
        bool noEnergyShield = effects[Stat.MinionsHaveNoArmourOrEnergyShield] != 0 || effects[Stat.NoEnergyShield] != 0
            || effects[Stat.YouHaveNoArmourOrEnergyShield] != 0 || effects[Stat.KeystoneMiracleOfThaumaturgy] != 0
            || effects[Stat.KeystoneVoranasAdaption] != 0;
        int shieldFromLife = effects[Stat.MaximumEnergyShieldIsXPctOfMaximumLife];
        double maximumEnergyShield = fatal || noEnergyShield ? 0
            : shieldFromLife > 0 ? Math.Min(int.MaxValue, (long)maximumLife * shieldFromLife / 100)
            : Math.Max(0, gained + flat);

        return new(rawBaseLife, lifeIncreased, lifeMore, energyShieldIncreased, defencesIncreased,
            energyShieldMore, conversion, maximumEnergyShield, maximumLife, fatal, chaosResistance);
    }
    }
}
