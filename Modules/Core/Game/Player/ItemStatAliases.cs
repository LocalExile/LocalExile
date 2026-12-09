/// <summary>Item stats whose effect is other stats', under a second id.</summary>
public static class ItemStatAliases
{
    internal static readonly uint[] RingFinalStats =
        [Stat.LocalRingNovaSpellsAreaOfEffectPlusPctFinal, Stat.LocalRingImpaledDebuffDurationPlusPctFinal];
    /// <summary>"Left/Right ring slot: ..." stats: only a ring worn in that slot (Ring1 = left, Ring2 = right) applies
    /// them, as the stat their description names (stat_descriptions.txt, e.g. "Left ring slot: +{0} to maximum Energy
    /// Shield").</summary>
    internal static readonly (byte Row, uint Scoped, uint Output)[] RingSlotStats =
    [
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotSupportAnticipationRapidFireCount, Stat.SupportAnticipationRapidFireCount),
        // Cooldowns reads the scoped id itself.
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotShockwaveSupportAddedCooldownCount,
            Stat.LocalRightRingSlotShockwaveSupportAddedCooldownCount),
        // Shavronne's Revelation (and its mutated armour/evasion variants).
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotNoEnergyShieldRechargeOrRegeneration,
            Stat.NoEnergyShieldRechargeOrRegeneration),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotManaRegenerationRatePlusPct, Stat.ManaRegenerationRatePlusPct),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotManaRegenerationRatePerMinute, Stat.BaseManaRegenerationRatePerMinute),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotMaximumMana, Stat.BaseMaximumMana),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotEnergyShield, Stat.BaseMaximumEnergyShield),
        (PlayerInventories.Ring1, Stat.LocalLeftRingSlotEvasionRating, Stat.BaseEvasionRating),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotNoManaRegeneration, Stat.NoManaRegeneration),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotBaseEnergyShieldRegenerationRatePerMinutePct,
            Stat.BaseEnergyShieldRegenerationRatePerMinutePct),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotMaximumMana, Stat.BaseMaximumMana),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotEnergyShield, Stat.BaseMaximumEnergyShield),
        (PlayerInventories.Ring2, Stat.LocalRightRingSlotPhysicalDamageReductionRating, Stat.BasePhysicalDamageReductionRating),
    ];
    static readonly (uint Input, uint[] Outputs)[] Rules =
    [
        // "Adds # to # Cold Damage to Spells and Attacks": the attack and the spell added damage, not the global one,
        // which secondary damage, heralds and Madness explosions also read.
        (Stat.SpellAndAttackMinimumAddedColdDamage, [Stat.AttackMinimumAddedColdDamage, Stat.SpellMinimumAddedColdDamage]),
        (Stat.SpellAndAttackMaximumAddedColdDamage, [Stat.AttackMaximumAddedColdDamage, Stat.SpellMaximumAddedColdDamage]),
        (Stat.SpellAndAttackMinimumAddedFireDamage, [Stat.AttackMinimumAddedFireDamage, Stat.SpellMinimumAddedFireDamage]),
        (Stat.SpellAndAttackMaximumAddedFireDamage, [Stat.AttackMaximumAddedFireDamage, Stat.SpellMaximumAddedFireDamage]),
        (Stat.SpellAndAttackMinimumAddedLightningDamage,
            [Stat.AttackMinimumAddedLightningDamage, Stat.SpellMinimumAddedLightningDamage]),
        (Stat.SpellAndAttackMaximumAddedLightningDamage,
            [Stat.AttackMaximumAddedLightningDamage, Stat.SpellMaximumAddedLightningDamage]),
        (Stat.DamagePlusPctVsBlindedEnemies, [PlayerHitDamage.VsBlindedDamageStat]),
        (Stat.ImmuneToBurningShocksAndChilledGround,
            [Stat.UnaffectedByBurningGround, Stat.UnaffectedByChilledGround, Stat.UnaffectedByShockedGround]),
        // Venarius' Astrolabe: 6 unique non-amulet influences grant Elemental Conflux.
        (Stat.GainElementalConfluxIf6UniqueInfluenceAmoungEquippedNonAmuletItems,
            [Stat.VirtualHasElementalConflux, Stat.AllDamageCanChillIgniteShock,
                Stat.AllDamageCanChill, Stat.AllDamageCanIgnite, Stat.AllDamageCanShock]),
    ];

    static readonly (uint Input, uint Resource, uint Resistance)[] ResourceResistanceRules =
    [
        (Stat.MaximumLifePlusPctAndFireResistanceMinusPct, Stat.MaximumLifePlusPct, Stat.BaseFireDamageResistancePct),
        (Stat.MaximumManaPlusPctAndColdResistanceMinusPct, Stat.MaximumManaPlusPct, Stat.BaseColdDamageResistancePct),
        (Stat.MaximumEnergyShieldPlusPctAndLightningResistanceMinusPct, Stat.MaximumEnergyShieldPlusPct,
            Stat.BaseLightningDamageResistancePct),
    ];

    // Apply once to a fresh qualified source sum, before pools, skill snapshots and panels consume it.
    public static void Apply(Dictionary<uint, int> sources)
    {
        void Add(uint key, long amount) =>
            sources[key] = ActorScale.Saturate(sources.GetValueOrDefault(key) + amount);
        foreach (var (input, outputs) in Rules)
            if (sources.TryGetValue(input, out int value) && value != 0)
                foreach (uint output in outputs)
                    Add(output, value);
        foreach (var (input, resource, resistance) in ResourceResistanceRules)
            if (sources.TryGetValue(input, out int resourceValue) && resourceValue != 0)
            {
                Add(resource, resourceValue);
                Add(resistance, -(long)resourceValue);
            }
    }
}
