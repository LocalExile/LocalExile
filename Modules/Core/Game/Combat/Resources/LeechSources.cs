using GameServer.Core.World;


/// <summary>Per-type leech coefficients from raw sources. Panel scopes overlap and are never inputs here.</summary>
public sealed record LeechSources(DamagePacket Life, DamagePacket Mana, DamagePacket EnergyShield)
{
    public bool Attack { get; init; }
    public bool Spell { get; init; }
    /// <summary>Hungry Abyss with 5 corrupted items: life leech uses the hit's Chaos damage component only.</summary>
    public bool LifeLeechUsesChaosDamage { get; init; }
    // Whether the hit is melee damage: Vaal Pact's "Life Leech from Melee Damage is Instant" reads it (a bow attack is
    // Attack but not Melee). Molten Strike's melee hit sets it; its projectiles and other ranged attacks do not.
    public bool Melee { get; init; }
    public bool WeaponLifeLeechInstant { get; init; }
    public bool WeaponManaLeechInstant { get; init; }
    public int InstantLeechPerEnemyPower { get; init; }
    public int ManaOnCursedSpellHit { get; init; }
    public int LifeOnLeechingHit { get; init; }
    public int LifeOnBlindedHit { get; init; }
    public int ChanceToGain200LifeOnAttackHit { get; init; }
    public int TotemLifeLeech { get; init; }
    public int ElementalLifeLeechVsAilments { get; init; }
    public int ShieldLeechOnFireHit { get; init; }
    public int LifeLeechVsBleeding { get; init; }
    public int LifeLeechOnAttackCritical { get; init; }
    public bool NoLifeLeechOnCritical { get; init; }
    public int LifeLeechOnCritical { get; init; }
    public int LifeAndManaLeechAfterKill { get; init; }
    public int LifeLeechVsShocked { get; init; }
    public int LifeLeechVsChilled { get; init; }
    public int LifeLeechVsTaunted { get; init; }
    public int LifeLeechVsFrozen { get; init; }
    public int ManaLeechVsFrozen { get; init; }
    public int EnergyShieldLeechVsFrozen { get; init; }
    public int LifeLeechVsMaimed { get; init; }
    public int LifeLeechVsCursed { get; init; }
    public int ManaLeechVsPoisoned { get; init; }
    public int EnergyShieldLeechFromSpellPerCurse { get; init; }
    public int LifeOnBleedingHit { get; init; }
    public int LifeOnIgnitedHit { get; init; }
    public int ManaOnTauntedHit { get; init; }
    public int LifeOnElementalAilmentHit { get; init; }
    public (int Life, int Mana) GainOnCursedAttackHit { get; init; }
    // Life, Mana and Energy Shield gained per enemy hit, instantly: "Gain X Life per Enemy Hit with Attacks" and a
    // weapon's local "Grants X Life per Enemy Hit". The aura-conditioned jewel stats apply to attacks and spells.
    public (int Life, int Mana, int EnergyShield) GainOnHit { get; init; }
    // "X% of Overkill Damage is Leeched as Life" (Slayer's Endless Hunger): the share of a killing hit's damage beyond
    // the target's remaining Life.
    public int OverkillLifePct { get; init; }

    /// <summary>No leech, gain on hit or on-hit condition can produce a recovery from this hit.</summary>
    public bool IsZero => Life.IsZero && Mana.IsZero && EnergyShield.IsZero
        && InstantLeechPerEnemyPower == 0 && ManaOnCursedSpellHit == 0 && LifeOnLeechingHit == 0 && LifeOnBlindedHit == 0
        && ChanceToGain200LifeOnAttackHit == 0 && TotemLifeLeech == 0 && ElementalLifeLeechVsAilments == 0 && ShieldLeechOnFireHit == 0
        && LifeLeechVsBleeding == 0 && LifeLeechOnAttackCritical == 0 && LifeLeechOnCritical == 0 && LifeAndManaLeechAfterKill == 0
        && LifeLeechVsShocked == 0 && LifeLeechVsChilled == 0 && LifeLeechVsTaunted == 0 && LifeLeechVsFrozen == 0
        && ManaLeechVsFrozen == 0 && EnergyShieldLeechVsFrozen == 0 && LifeLeechVsMaimed == 0 && LifeLeechVsCursed == 0
        && ManaLeechVsPoisoned == 0 && EnergyShieldLeechFromSpellPerCurse == 0 && LifeOnBleedingHit == 0 && LifeOnIgnitedHit == 0
        && ManaOnTauntedHit == 0 && LifeOnElementalAilmentHit == 0 && GainOnCursedAttackHit == default
        && GainOnHit == default && OverkillLifePct == 0
        // These flags only alter other leech sources; with all amounts zero they cannot recover anything.
        && !LifeLeechUsesChaosDamage && !WeaponLifeLeechInstant && !WeaponManaLeechInstant && !NoLifeLeechOnCritical;

    // These stat IDs are shared by attacks, spells and secondary hits, including every corpse in an explosion chain.
    sealed class PoolStats(string pool)
    {
        public readonly uint Any = Stat.Of($"{pool}_leech_from_any_damage_permyriad");
        public readonly uint Elemental = Stat.Of($"base_{pool}_leech_from_elemental_damage_permyriad");
        public readonly uint[] Typed = [.. DamageTypes.ConversionOrder.Select(type =>
            Stat.Of($"base_{pool}_leech_from_{type.ToString().ToLowerInvariant()}_damage_permyriad"))];
    }
    static readonly string[] FracInputs = ["raw_per_hundred_thousand"],
        HitAmountInputs = ["total_weighted", "direct_damage", "taken_total"];

    static readonly PoolStats LifeStats = new("life"), ManaStats = new("mana"), ShieldStats = new("energy_shield");
    static readonly uint[] FractionalLife = [.. DamageTypes.ConversionOrder.Select(type =>
        Stat.Of($"horrible_ugly_life_leech_from_{type.ToString().ToLowerInvariant()}_damage_perhundredthousand"))];

    internal static DamagePacket Coefficients(string pool, Func<uint, int> get, bool? attack, Func<uint, int>? local)
    {
        var stats = pool switch { "life" => LifeStats, "mana" => ManaStats, "energy_shield" => ShieldStats,
            _ => throw new ArgumentOutOfRangeException(nameof(pool)) };
        int any = get(stats.Any), elemental = get(stats.Elemental);
        if (pool == "life" && get(Stat.LifeLeechFromAnyDamagePermyriadWithAtLeast5TotalPowerFrenzyEnduranceCharges) is int bonus and not 0
            && (long)get(Stat.CurrentPowerCharges) + get(Stat.CurrentFrenzyCharges) + get(Stat.CurrentEnduranceCharges) >= 5)
            any = ActorScale.Saturate((long)any + bonus);
        if (pool == "life" && get(Stat.LifeLeechUsesChaosDamage) != 0)
        {
            // Hungry Abyss ("Life Leech recovers based on your Chaos Damage instead"): every applicable life-leech
            // source keeps its delivery scope (Attack/Spell/Secondary) and sums once onto Chaos Damage instead of
            // multiplying general or elemental modifiers across damage types.
            double chaosCoefficient = (double)any + elemental;
            foreach (var type in DamageTypes.ConversionOrder)
            {
                chaosCoefficient += get(stats.Typed[(int)type]);
                int rawFrac = get(FractionalLife[(int)type]);
                double frac = rawFrac / 10.0;
                if (Quantities.HasOverrides)
                    frac = Quantities.OfDouble("leech_fractional_coefficient", frac, FracInputs, [rawFrac]);
                chaosCoefficient += frac;
            }
            if (get(Stat.LifeLeechFromFireDamageWhileIgnitedPermyriad) is > 0 and var ignited
                && get(Stat.IsIgnited) != 0) chaosCoefficient += ignited;
            if (attack == false) chaosCoefficient += get(Stat.Of($"base_{pool}_leech_from_spell_damage_permyriad"));
            if (attack == true)
                chaosCoefficient += get(Stat.Of($"base_{pool}_leech_from_attack_damage_permyriad"))
                    + (local?.Invoke(Stat.Of($"local_{pool}_leech_from_any_damage_permyriad")) ?? 0)
                    + get(Stat.Of($"{pool}_leech_from_physical_attack_damage_permyriad"))
                    + (local?.Invoke(Stat.Of($"local_{pool}_leech_from_physical_damage_permyriad")) ?? 0)
                    + get(Stat.LifeAndManaLeechFromPhysicalDamagePermyriad)
                    + (local?.Invoke(Stat.LocalLifeAndManaLeechFromPhysicalDamagePermyriad) ?? 0);
            return chaosCoefficient > 0
                ? DamagePacket.Of(DamageType.Chaos, chaosCoefficient, chaosCoefficient) : DamagePacket.Empty;
        }
        var result = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            double coefficient = (double)any + get(stats.Typed[(int)type]);
            if (DamageTypes.IsElemental(type)) coefficient += elemental;
            if (pool == "life")
            {
                if (type == DamageType.Fire && get(Stat.LifeLeechFromFireDamageWhileIgnitedPermyriad) is > 0 and var ignited
                    && get(Stat.IsIgnited) != 0) coefficient += ignited;
                int rawFrac = get(FractionalLife[(int)type]);
                double frac = rawFrac / 10.0;
                if (Quantities.HasOverrides)
                    frac = Quantities.OfDouble("leech_fractional_coefficient", frac, FracInputs, [rawFrac]);
                coefficient += frac;
            }
            if (attack == false) coefficient += get(Stat.Of($"base_{pool}_leech_from_spell_damage_permyriad"));
            if (attack == true)
            {
                coefficient += get(Stat.Of($"base_{pool}_leech_from_attack_damage_permyriad"))
                    + (local?.Invoke(Stat.Of($"local_{pool}_leech_from_any_damage_permyriad")) ?? 0);
                if (pool == "mana") coefficient += get(Stat.AttackSkillManaLeechFromAnyDamagePermyriad);
                if (type == DamageType.Physical)
                {
                    coefficient += get(Stat.Of($"{pool}_leech_from_physical_attack_damage_permyriad"))
                        + (local?.Invoke(Stat.Of($"local_{pool}_leech_from_physical_damage_permyriad")) ?? 0);
                    if (pool != "energy_shield") coefficient += get(Stat.LifeAndManaLeechFromPhysicalDamagePermyriad)
                        + (local?.Invoke(Stat.LocalLifeAndManaLeechFromPhysicalDamagePermyriad) ?? 0);
                }
            }
            if (coefficient > 0) result = result.Add(type, new(coefficient, coefficient));
        }
        return result;
    }

    public static LeechSources From(Func<uint, int> get, bool attack, Func<uint, int>? local = null, bool secondary = false)
    {
        // Secondary damage belongs to neither scope, even when the skill that delivered it is a spell.
        bool? damageScope = secondary ? null : attack;
        attack = damageScope == true;
        bool spell = damageScope == false;
        int Local(uint name) => local?.Invoke(name) ?? 0;
        long both = attack ? get(Stat.LifeAndManaGainPerHit) : 0;
        long lifeOnHit = attack ? both + get(Stat.BaseLifeGainPerTarget) + Local(Stat.LocalLifeGainPerTarget)
            + Local(Stat.LocalLifeAndManaGainPerTarget) : spell ? get(Stat.BaseLifeGainedOnSpellHit) : 0;
        long manaOnHit = attack ? both + get(Stat.ManaGainPerTarget) + Local(Stat.LocalManaGainPerTarget)
            + Local(Stat.LocalLifeAndManaGainPerTarget) : spell ? get(Stat.ManaGainedOnSpellHit) : 0;
        long shieldOnHit = attack ? get(Stat.EnergyShieldGainPerTarget) : spell ? get(Stat.EnergyShieldGainedOnSpellHit) : 0;
        var gain = (Positive(lifeOnHit + get(Stat.LifeGainPerTargetHitWhileAffectedByVitality)), Positive(manaOnHit),
            Positive(shieldOnHit + get(Stat.EnergyShieldGainPerTargetHitWhileAffectedByDiscipline)));
        return new(Coefficients("life", get, damageScope, local), Coefficients("mana", get, damageScope, local),
            Coefficients("energy_shield", get, damageScope, local))
        {
            Attack = attack, Spell = spell, GainOnHit = gain, OverkillLifePct = Math.Max(0, get(Stat.LifeLeechOnOverkillDamagePct)),
            LifeLeechUsesChaosDamage = get(Stat.LifeLeechUsesChaosDamage) != 0,
            WeaponLifeLeechInstant = attack && Local(Stat.LocalLifeLeechIsInstant) != 0,
            WeaponManaLeechInstant = attack && Local(Stat.LocalManaLeechIsInstant) != 0,
            InstantLeechPerEnemyPower = attack ? Local(Stat.HitsHaveLeechPctIsInstantPerMonsterPower) : 0,
            ChanceToGain200LifeOnAttackHit = attack ? get(Stat.ChanceToGain200LifeOnHitWithAttacksPct) : 0,
            ManaOnCursedSpellHit = spell ? Positive(get(Stat.ManaGainedOnSpellHitVsCursedEnemies)) : 0,
            LifeOnLeechingHit = attack ? Positive(Local(Stat.LocalLifeGainPerTargetWhileLeeching)) : 0,
            LifeOnBlindedHit = attack ? Math.Max(0, Local(Stat.LocalLifeGainPerTargetVsBlindedEnemies)) : 0,
            TotemLifeLeech = Positive(get(Stat.LifeLeechFromSkillsUsedByTotemsPermyriad)),
            ElementalLifeLeechVsAilments = Positive(get(Stat.LifeLeechPermyriadFromElementalDamageAgainstEnemiesWithElementalStatusAilments)),
            ShieldLeechOnFireHit = Positive(get(Stat.EnergyShieldLeechIfHitIsAtLeast25PctFireDamagePermyriad)),
            LifeLeechVsBleeding = attack ? Math.Max(0, get(Stat.LifeLeechFromAttackDamagePermyriadVsBleedingEnemies)) : 0,
            LifeLeechOnAttackCritical = attack ? Math.Max(0, get(Stat.AttackCriticalStrikeDamageLifeLeechPermyriad)) : 0,
            NoLifeLeechOnCritical = get(Stat.CannotLeechLifeFromCriticalStrikes) != 0
                || attack && Local(Stat.CannotLeechLifeFromCriticalStrikes) != 0,
            LifeLeechOnCritical = Math.Max(0, get(Stat.LifeLeechPermyriadOnCrit)),
            LifeAndManaLeechAfterKill = attack ? Math.Max(0, get(Stat.LifeAndManaLeechFromAttackDamagePermyriadIfKilledRecently)) : 0,
            LifeLeechVsShocked = Math.Max(0, get(Stat.BaseLifeLeechPermyriadVsShockedEnemies)),
            LifeLeechVsChilled = attack ? Math.Max(0, get(Stat.BaseLifeLeechFromAttackDamagePermyriadVsChilledEnemies)) : 0,
            LifeLeechVsTaunted = attack ? Math.Max(0, get(Stat.LifeLeechFromAttackDamagePermyriadVsTauntedEnemies)) : 0,
            LifeLeechVsFrozen = Math.Max(0, get(Stat.BaseLifeLeechPermyriadVsFrozenEnemies)),
            ManaLeechVsFrozen = Math.Max(0, get(Stat.ManaLeechPermyriadVsFrozenEnemies)),
            EnergyShieldLeechVsFrozen = Math.Max(0, get(Stat.EnergyShieldLeechPermyriadVsFrozenEnemies)),
            LifeLeechVsMaimed = attack ? Math.Max(0, get(Stat.LifeLeechFromAttackDamagePermyriadVsMaimedEnemies)) : 0,
            LifeLeechVsCursed = Math.Max(0, get(Stat.LifeLeechPermyriadVsCursedEnemies)),
            ManaLeechVsPoisoned = attack ? Math.Max(0, get(Stat.ManaLeechFromAttackDamagePermyriadVsPoisonedEnemies)) : 0,
            EnergyShieldLeechFromSpellPerCurse = spell ? Math.Max(0, get(Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy)) : 0,
            LifeOnBleedingHit = Math.Max(0, get(Stat.LifeGainedOnBleedingEnemyHit)),
            LifeOnIgnitedHit = attack ? Math.Max(0, get(Stat.LifeGainOnIgnitedEnemyHit)) : 0,
            ManaOnTauntedHit = Math.Max(0, get(Stat.ManaGainedOnHittingTauntedEnemy)),
            LifeOnElementalAilmentHit = attack ? Positive(get(Stat.LifeGainedOnHitPerEnemyStatusAilment))
                : spell ? Positive(get(Stat.LifeGainedOnSpellHitPerEnemyStatusAilment)) : 0,
            GainOnCursedAttackHit = attack ? (Positive(get(Stat.LifeGainedOnAttackHitVsCursedEnemies)),
                Positive(get(Stat.ManaGainedOnAttackHitVsCursedEnemies))) : default,
        };

        static int Positive(long amount) => (int)Math.Clamp(amount, 0, int.MaxValue);
    }

    // Player and totem hits read target conditions at contact, before those conditions expire.
    public (long Life, long Mana, long EnergyShield) TargetBonuses(SpawnedMonster target, double now)
    {
        long life = 0, mana = 0, shield = 0;
        if (LifeLeechVsTaunted > 0 && (target.TauntedUntil > now || target.DecoyTaunt is { } taunt && taunt.Until > now))
            life += LifeLeechVsTaunted;
        if ((LifeLeechVsFrozen > 0 || ManaLeechVsFrozen > 0 || EnergyShieldLeechVsFrozen > 0)
            && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0)
        {
            life += LifeLeechVsFrozen;
            mana += ManaLeechVsFrozen;
            shield += EnergyShieldLeechVsFrozen;
        }
        if (LifeLeechVsBleeding > 0 && target.Bleeds.IgnitedAt(now)) life += LifeLeechVsBleeding;
        if (LifeLeechVsShocked > 0 && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0)
            life += LifeLeechVsShocked;
        if (LifeLeechVsChilled > 0 && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
            life += LifeLeechVsChilled;
        if (LifeLeechVsMaimed > 0 && Game.EnemyMaimed(target, now)) life += LifeLeechVsMaimed;
        if (LifeLeechVsCursed > 0 && target.HasCurses && target.Curses.HasActive(now)) life += LifeLeechVsCursed;
        if (ManaLeechVsPoisoned > 0 && target.Poisons.Stacks(now) > 0) mana += ManaLeechVsPoisoned;
        if (Spell && EnergyShieldLeechFromSpellPerCurse > 0 && target.HasCurses)
            shield += (long)EnergyShieldLeechFromSpellPerCurse * TargetStateSnapshot.CountActiveCurses(target, now);
        return (life, mana, shield);
    }

    internal (double Life, double Mana, double EnergyShield) TargetAmounts(SpawnedMonster target, double now,
        DamagePacket taken, int damage, long extraLife, long extraMana, long extraShield)
    {
        if (ShieldLeechOnFireHit > 0 && taken[DamageType.Fire].Min * 4 >= taken.MinTotal)
            extraShield += ShieldLeechOnFireHit;
        int elemental = ElementalLifeLeechVsAilments > 0 && Game.HasElementalHitAilment(target, now)
            ? ElementalLifeLeechVsAilments : 0;
        return Amounts(taken, damage, extraLife, extraMana, extraShield, elemental);
    }

    // Preserve the existing whole direct-hit total while retaining its post-mitigation type proportions.
    // Impale reflection and damage over time never enter this method. Overkill is still damage dealt by the hit.
    public (double Life, double Mana, double EnergyShield) Amounts(DamagePacket taken, int directDamage) =>
        Amounts(taken, directDamage, 0, 0, 0);

    public (double Life, double Mana, double EnergyShield) Amounts(DamagePacket taken, int directDamage,
        long extraLife, long extraMana, long extraEnergyShield) =>
        Amounts(taken, directDamage, extraLife, extraMana, extraEnergyShield, 0);

    (double Life, double Mana, double EnergyShield) Amounts(DamagePacket taken, int directDamage,
        long extraLife, long extraMana, long extraEnergyShield, int elemental)
    {
        if (directDamage <= 0 || taken.MinTotal <= 0) return default;
        double takenTotal = taken.MinTotal;
        double scale = directDamage / takenTotal / 10_000;
        double Amount(DamagePacket coefficients, long extra, int extraElemental = 0, bool life = false)
        {
            double weightedSum = 0;
            if (life && LifeLeechUsesChaosDamage)
            {
                double chaos = taken[DamageType.Chaos].Min;
                if (chaos > 0) weightedSum = chaos * (coefficients[DamageType.Chaos].Min + extra + extraElemental);
            }
            else
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    double val = taken[type].Min;
                    if (val > 0) weightedSum += val * (coefficients[type].Min + extra + (extraElemental != 0 && DamageTypes.IsElemental(type) ? extraElemental : 0));
                }
            double code = weightedSum * scale;
            return !Quantities.HasOverrides ? code
                : Math.Max(0, Quantities.OfDouble("leech_hit_amount", code, HitAmountInputs, [weightedSum, directDamage, takenTotal]));
        }
        return (Amount(Life, extraLife, elemental, life: true), Amount(Mana, extraMana), Amount(EnergyShield, extraEnergyShield));
    }

    /// <summary>The Life leeched from the hit's overkill: what it deals beyond <paramref name="targetLife"/>.</summary>
    public double OverkillLife(int directDamage, uint targetLife) =>
        OverkillLifePct <= 0 ? 0 : Math.Max(0, (long)directDamage - targetLife) * OverkillLifePct / 100.0;
}
