using GameServer.Core.World;
using DamageType = GameServer.Core.World.DamageType;

/// <summary>
/// Reads the damage-conversion and gain-as-extra stats the client already has. The stat names follow Stats.dat:
/// <c>physical_damage_%_to_convert_to_fire</c>, <c>base_physical_damage_%_to_convert_to_cold</c>,
/// <c>attack_physical_damage_%_to_add_as_lightning</c>, and so on. Skill, base and global conversion stack; the
/// resulting percentages are normalised by <see cref="DamageConversion"/>.
/// </summary>
public static class DamageStats
{
    public const uint SpellDamageIncreasesApplyToAttacks150 = ArcaneMight.Fixed150;

    // Rules grant a shared marker so ordinary hits skip the per-destination lookups.
    public static readonly uint HasFinalConversion = Stat.Of("server_has_final_conversion");
    public static readonly uint ConvertAllElementalToFire = Stat.Of("server_convert_all_elemental_to_fire");
    public static readonly uint ConvertAllElementalToCold = Stat.Of("server_convert_all_elemental_to_cold");
    public static readonly uint ConvertAllElementalToLightning = Stat.Of("server_convert_all_elemental_to_lightning");
    public static readonly uint ConvertAllElementalToPhysical = Stat.Of("server_convert_all_elemental_to_physical");
    public static readonly uint ConvertAllPhysicalToCold = Stat.Of("server_convert_all_physical_to_cold");
    public static readonly uint ConvertAllPhysicalToLightning = Stat.Of("server_convert_all_physical_to_lightning");
    public static readonly uint ConvertAllPhysicalToChaos = Stat.Of("server_convert_all_physical_to_chaos");
    public static readonly uint ConvertAllChaosToFire = Stat.Of("server_convert_all_chaos_to_fire");
    public static readonly uint ConvertAllChaosToCold = Stat.Of("server_convert_all_chaos_to_cold");
    public static readonly uint ConvertAllChaosToLightning = Stat.Of("server_convert_all_chaos_to_lightning");
    public static readonly uint ConvertAllElementalToChaos = Stat.Of("server_convert_all_elemental_to_chaos");
    public static readonly uint ConvertAllChaosToPhysical = Stat.Of("server_convert_all_chaos_to_physical");

    static readonly string[] EleMoreInputs = ["percent"];
    static readonly string[] EssenceLowLifeInputs = ["bonus_pct", "on_low_life"];
    static readonly string[] HeraldHiveInputs = ["per_herald", "active_heralds"];
    static readonly string[] QuillRainInputs = ["more_pct"];
    static readonly string[] EssenceDotInputs = ["dot_more", "ele_more_factor", "low_life_factor"];
    static readonly string[] RangeScaledInputs = ["value", "increased"];
    static readonly string[] StrengthBonusInputs = ["strength", "disabled"];
    static readonly string[] PoolAddedInputs = ["pool_max", "percent"];
    static readonly string[] LifeFireInputs = ["max_life", "percent"];
    static readonly string[] WardChaosInputs = ["ward", "percent"];

    public static double ElementalMore(int percent)
    {
        double code = Math.Max(0, 1 + percent / 100d);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("elemental_more_factor", code, EleMoreInputs, [percent]);
    }

    public static double EssenceLowLifeMore(Func<uint, int> get)
    {
        int bonus = get(Stat.EssenceHysteriaBootsDamagePlusPctFinalWhileOnLowLife), lowLife = get(Stat.OnLowLife);
        double code = bonus != 0 && lowLife != 0 ? Math.Max(0, 1 + bonus / 100d) : 1;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("essence_low_life_more", code, EssenceLowLifeInputs, [bonus, lowLife]);
    }

    public static double HeraldOfTheHiveMore(Func<uint, int> get)
    {
        int perHerald = get(Stat.DamagePlusPctFinalPerHeraldSkillAffectingYou), active = get(Stat.NumberOfActiveHeralds);
        double code = perHerald != 0 ? Math.Max(0, 1 + perHerald * (double)active / 100) : 1;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("herald_of_the_hive_more_factor", code, HeraldHiveInputs, [perHerald, active]);
    }

    public static double WeaponTreeDamageMore(Func<uint, int> get) =>
        Math.Max(0, 1 + get(Stat.WeaponTreeDamagePlusPctFinalInMainHand) / 100d)
        * Math.Max(0, 1 + get(Stat.WeaponTreeDamagePlusPctFinalInOffHand) / 100d);

    public static double QuillRainMore(Func<uint, int> get)
    {
        int morePct = get(Stat.UniqueQuillRainDamagePlusPctFinal);
        double code = morePct != 0 ? Math.Max(0, 1 + morePct / 100d) : 1;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("quill_rain_damage_more", code, QuillRainInputs, [morePct]);
    }

    public static readonly uint ReflectedChillDamageEffect = Stat.Of("virtual_reflected_chill_damage_effect");

    public static double ReflectedChillDamageFactor(Func<uint, int> get) =>
        Math.Max(0, 1 - get(ReflectedChillDamageEffect) / 200d);

    public static double SkillDotMore(DamageType type, Func<uint, int> get) =>
        SkillDotMore(type, get, spell: false, includeCharges: true);

    public static double SkillDotMore(DamageType type, Func<uint, int> get, bool spell, bool includeCharges) =>
        EssenceSkillDotMore(type, get) * HeraldOfTheHiveMore(get) * QuillRainMore(get) * ReflectedChillDamageFactor(get) * WeaponTreeDamageMore(get)
        * Math.Max(0, 1 + get(Stat.TricksterDamagePlusPctFinalPerDifferentMastery) * (double)get(Stat.NumberOfDifferentMasteries) / 100)
        * (type == DamageType.Chaos && get(Stat.OccultistChaosDamagePlusPctFinal) is int occultistChaos and not 0 ? Math.Max(0d, 1 + occultistChaos / 100d) : 1d)
        * (get(Stat.HierophantPassiveDamagePlusPctFinalPerTotem) is int perTotem and not 0 ? Math.Max(0d, 1 + perTotem * (double)get(Stat.NumberOfActiveTotems) / 100d) : 1d)
        * (get(Stat.BerserkerDamagePlusPctFinal) is int berserkerMore and not 0 ? Math.Max(0d, 1 + berserkerMore / 100d) : 1d)
        * (includeCharges ? ChargeEffects.DamageMore(get, spell: spell) : 1d)
        * (get(Stat.DeliriumAuraDamageOverTimePlusPctFinal) is int deliriumDot and not 0 ? Math.Max(0d, 1 + deliriumDot / 100d) : 1d)
        * (get(Stat.TricksterDamageOverTimePlusPctFinal) is int tricksterDot and not 0 ? Math.Max(0d, 1 + tricksterDot / 100d) : 1d)
        * (get(Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap) is int equipmentDot and not 0 ? Math.Max(0d, 1 + equipmentDot / 100d) : 1d);
    public static double EssenceSkillDotMore(DamageType type, Func<uint, int> get)
    {
        int dotMore = get(Stat.EssenceSupportDamageOverTimePlusPctFinal);
        double eleMore = (DamageTypes.HistoryOf(type) & DamageTypeHistory.Elemental) != 0
            ? ElementalMore(get(Stat.EssenceSupportElementalDamagePlusPctFinal)) : 1;
        double lowLife = EssenceLowLifeMore(get);
        double code = Math.Max(0, 1 + dotMore / 100d) * eleMore * lowLife;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("essence_dot_more", code, EssenceDotInputs, [dotMore, eleMore, lowLife]);
    }

    /// <summary>Additive global increased damage, including weapon-slot global damage (<c>on_weapon_global_damage_+%</c>)
    /// and triggered-skill damage (<c>triggered_skill_damage_+%</c>).</summary>
    public static double GlobalDamageIncrease(Func<uint, int> get) =>
        (double)get(Stat.DamagePlusPct) + get(Stat.OnWeaponGlobalDamagePlusPct)
        + (get(Stat.SkillIsTriggered) != 0 || get(Stat.CastSpellWhileLinkedSkillChannelling) != 0
            ? get(Stat.TriggeredSkillDamagePlusPct) : 0);

    /// <summary>Additive increased spell damage, including Iron Will's Strength bonus when active.</summary>
    public static double SpellIncrease(Func<uint, int> get) =>
        (double)get(Stat.SpellDamagePlusPct) + (get(Stat.StrongCasting) != 0 ? StrengthDamageBonus(get) : 0);

    // Arcane Might: transfer increased/reduced spell damage into the attack's increased bucket at the strongest grant's
    // ratio (ArcaneMight: the flag, the 150% keystone, the actor/skill ratios, the wand-only and retaliation-only ones),
    // retaining half-percent values; spell-only more multipliers and speed never enter this contribution.
    public static double SpellAttackIncrease(Func<uint, int> get, bool wieldingWand = false, bool retaliation = false) =>
        ArcaneMight.Increase(get, wieldingWand, retaliation);

    public static double SpellAttackIncrease(Func<uint, int> get, bool wieldingWand, bool retaliation, bool includeIronWill) =>
        ArcaneMight.Increase(get, wieldingWand, retaliation, includeIronWill);

    public static double SpellAttackIncrease(IReadOnlyDictionary<uint, int>? stats, bool wieldingWand = false,
        bool retaliation = false) => ArcaneMight.Increase(stats, wieldingWand, retaliation);

    /// <summary>Strength's attack-damage contribution from Iron Grip and/or Iron Will (via Arcane Might),
    /// subtracting the inherent Strength already included in melee physical portions.</summary>
    public static double AttackStrengthBonus(Func<uint, int> get, bool melee, bool projectile, bool physicalHistory,
        bool wieldingWand = false, bool retaliation = false)
    {
        double strength = StrengthDamageBonus(get);
        if (strength == 0) return 0;
        double ironWill = get(Stat.StrongCasting) != 0
            ? strength * (ArcaneMight.RatioPercent(get, wieldingWand, retaliation) / 100.0) : 0;
        if (melee && physicalHistory) return Math.Max(0, ironWill - strength);
        double ironGrip = !melee && projectile && physicalHistory && get(Stat.KeystoneStrongBowman) != 0
            ? strength : 0;
        return Math.Max(ironWill, ironGrip);
    }

    public static DamageRange IncreaseAttackRange(DamageRange range, double increased)
    {
        // Multiply before dividing: 200 * 101.5 / 100 is exactly 203, whereas 200 * 1.015 can fall below it
        // and the panel's final floor would disagree with the hit roll. Non-integral damage stays fractional.
        double percent = Math.Max(0, 100.0 + increased);
        double min = range.Min * percent / 100.0, max = range.Max * percent / 100.0;
        if (Quantities.HasOverrides)
        {
            min = Quantities.OfDouble("attack_range_scaled_value", min, RangeScaledInputs, [range.Min, increased]);
            max = Quantities.OfDouble("attack_range_scaled_value", max, RangeScaledInputs, [range.Max, increased]);
        }
        return new(min, max);
    }

    static readonly uint[] TypeDamageIncreaseStats =
    [
        Stat.PhysicalDamagePlusPct, Stat.LightningDamagePlusPct, Stat.ColdDamagePlusPct, Stat.FireDamagePlusPct, Stat.ChaosDamagePlusPct,
    ];
    static readonly (uint Min, uint Max)[] GlobalAddedStats =
    [
        (Stat.Of("global_minimum_added_physical_damage"), Stat.Of("global_maximum_added_physical_damage")),
        (Stat.Of("global_minimum_added_lightning_damage"), Stat.Of("global_maximum_added_lightning_damage")),
        (Stat.Of("global_minimum_added_cold_damage"), Stat.Of("global_maximum_added_cold_damage")),
        (Stat.Of("global_minimum_added_fire_damage"), Stat.Of("global_maximum_added_fire_damage")),
        (Stat.Of("global_minimum_added_chaos_damage"), Stat.Of("global_maximum_added_chaos_damage")),
    ];
    static readonly (uint Min, uint Max)[] AttackAddedStats =
    [
        (Stat.Of("attack_minimum_added_physical_damage"), Stat.Of("attack_maximum_added_physical_damage")),
        (Stat.Of("attack_minimum_added_lightning_damage"), Stat.Of("attack_maximum_added_lightning_damage")),
        (Stat.Of("attack_minimum_added_cold_damage"), Stat.Of("attack_maximum_added_cold_damage")),
        (Stat.Of("attack_minimum_added_fire_damage"), Stat.Of("attack_maximum_added_fire_damage")),
        (Stat.Of("attack_minimum_added_chaos_damage"), Stat.Of("attack_maximum_added_chaos_damage")),
    ];
    static readonly (uint Min, uint Max)[] SpellAddedStats =
    [
        (Stat.Of("spell_minimum_added_physical_damage"), Stat.Of("spell_maximum_added_physical_damage")),
        (Stat.Of("spell_minimum_added_lightning_damage"), Stat.Of("spell_maximum_added_lightning_damage")),
        (Stat.Of("spell_minimum_added_cold_damage"), Stat.Of("spell_maximum_added_cold_damage")),
        (Stat.Of("spell_minimum_added_fire_damage"), Stat.Of("spell_maximum_added_fire_damage")),
        (Stat.Of("spell_minimum_added_chaos_damage"), Stat.Of("spell_maximum_added_chaos_damage")),
    ];
    static readonly uint BareMinAddedPhysical = Stat.Of("minimum_added_physical_damage"),
        BareMaxAddedPhysical = Stat.Of("maximum_added_physical_damage");

    /// <summary>The additive increase bucket for an attack damage type in its actual skill context
    /// (<paramref name="wieldingWand"/> and <paramref name="retaliation"/> select Arcane Might's conditional grants).</summary>
    public static double AttackIncrease(Func<uint, int> get, DamageType type, bool melee,
        bool area = false, bool projectile = false, bool wieldingWand = false, bool retaliation = false) =>
        GlobalDamageIncrease(get) + get(Stat.AttackDamagePlusPct) + get(TypeDamageIncreaseStats[(int)type])
        + (DamageTypes.IsElemental(type)
            ? (double)get(Stat.ElementalDamagePlusPct) + get(Stat.ElementalDamageWithAttackSkillsPlusPct)
                + get(type switch
                {
                    DamageType.Fire => Stat.FireDamageWithAttackSkillsPlusPct,
                    DamageType.Cold => Stat.ColdDamageWithAttackSkillsPlusPct,
                    _ => Stat.LightningDamageWithAttackSkillsPlusPct,
                })
            : 0)
        + (melee ? get(Stat.MeleeDamagePlusPct) : 0)
        + (type == DamageType.Physical ? (double)get(Stat.PhysicalAttackDamagePlusPct)
            + (melee ? get(Stat.MeleePhysicalDamagePlusPct) : 0) : 0)
        + (area ? get(Stat.AreaDamagePlusPct) : 0) + (projectile ? get(Stat.ProjectileDamagePlusPct) : 0)
        + SpellAttackIncrease(get, wieldingWand, retaliation, includeIronWill: false)
        + AttackStrengthBonus(get, melee, projectile, type == DamageType.Physical, wieldingWand, retaliation);

    internal static long InherentStrengthDamage(long strength, bool ironFortress) =>
        ironFortress ? Math.Max(0, strength) / 10 * 3 : Math.Max(0, strength) / 5;
    public static double StrengthDamageBonus(Func<uint, int> get)
    {
        int disabled = get(Stat.GainNoInherentBonusFromStrength) != 0 ? 1 : 0;
        long strength = (long)get(Stat.Strength) + get(Stat.MeleeDamageBonusAttributesFromJewels);
        double code = disabled != 0 ? 0 : InherentStrengthDamage(strength,
            get(Stat.StrengthDamageBonusGrantsMeleePhysicalDamagePlus3PctPer10StrengthInstead) != 0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("strength_damage_bonus", code, StrengthBonusInputs, [strength, disabled]);
    }

    /// <summary>"Attack skills have added lightning damage equal to % of maximum mana" (Stats.dat row 11881, client key
    /// 11882): PassiveSkills.dat graph id 22720, Whisperer "we know all", grants row 11881 with the value 6.</summary>
    public const uint MaxManaAddedLightning = Stat.AttackSkillsHaveAddedLightningDamageEqualToPctOfMaximumMana;

    // Raw attack-only added damage, before increases, effectiveness, support restrictions and conversion.
    // Read maximum mana, so spending or reserving the current pool cannot change the grant.
    public static double ManaAddedLightning(Func<uint, int> get)
    {
        int mana = get(Stat.MaximumMana), pct = get(MaxManaAddedLightning);
        double code = mana > 0 ? mana * (pct / 100.0) : 0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("mana_added_damage_from_pct", code, PoolAddedInputs, [mana, pct]);
    }

    public static double ManaAddedPhysical(Func<uint, int> get)
    {
        int mana = get(Stat.MaximumMana), pct = get(Stat.AddedPhysicalDamageToAttacksEqualToPctMaximumMana);
        double code = mana > 0 ? mana * (pct / 100.0) : 0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("mana_added_damage_from_pct", code, PoolAddedInputs, [mana, pct]);
    }

    // Burning Arrow of Vigour (GEPL AdditionalStats, 21–32): attack fire added from maximum life, as the mana grants above.
    public static double LifeAddedFire(Func<uint, int> get)
    {
        int life = get(Stat.MaximumLife), pct = get(Stat.AddedFireDamageToAttacksEqualToPctMaximumLife);
        double code = life > 0 ? life * (pct / 100.0) : 0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("damage_stats_life_added_fire", code, LifeFireInputs, [life, pct]);
    }

    /// <summary>Nightgrip's global added chaos damage equal to % of maximum Ward, shared by attacks and spells.
    /// Native 3.29.3c FUN_14260d8d0 / FUN_14260eb30 rounds half away from zero to an integer before effectiveness.</summary>
    public static double WardAddedChaos(Func<uint, int> get)
    {
        int pct = get(Stat.GlobalAddedChaosDamagePctOfWard), ward = get(Stat.Ward);
        double code = pct > 0 && ward > 0 ? ((long)ward * pct + 50) / 100 : 0;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("damage_stats_ward_added_chaos", code, WardChaosInputs, [ward, pct]);
    }

    /// <summary>Global "Adds X to Y Damage to Attacks per N Attribute": the minimum and maximum stats, the final
    /// attribute and the size of one group. The groups are read from the client's stat descriptions, not from the stat
    /// ids: the Replica Alberon's Warpath pair is named <c>_per_50_strength</c>, but its description (and PoB's and
    /// RePoE's text, "Adds 1 to 80 Chaos Damage to Attacks per 80 Strength") applies it per 80. Weapon-local "with this
    /// Weapon" coefficients have a separate consumer.</summary>
    public static readonly (DamageType Type, uint Minimum, uint Maximum, uint Attribute, int Per)[]
        AttackAddedPerAttribute =
    [
        (DamageType.Physical, Stat.AttackMinimumAddedPhysicalDamagePer25Strength,
            Stat.AttackMaximumAddedPhysicalDamagePer25Strength, Stat.Strength, 25),
        (DamageType.Physical, Stat.AttackMinimumAddedPhysicalDamagePer25Dexterity,
            Stat.AttackMaximumAddedPhysicalDamagePer25Dexterity, Stat.Dexterity, 25),
        (DamageType.Fire, Stat.MinimumAddedFireDamageToAttacksPer10Strength,
            Stat.MaximumAddedFireDamageToAttacksPer10Strength, Stat.Strength, 10),
        (DamageType.Cold, Stat.MinimumAddedColdDamageToAttacksPer10Dexterity,
            Stat.MaximumAddedColdDamageToAttacksPer10Dexterity, Stat.Dexterity, 10),
        (DamageType.Lightning, Stat.MinimumAddedLightningDamageToAttacksPer10Intelligence,
            Stat.MaximumAddedLightningDamageToAttacksPer10Intelligence, Stat.Intelligence, 10),
        (DamageType.Chaos, Stat.MinimumAddedChaosDamageToAttacksPer50Strength,
            Stat.MaximumAddedChaosDamageToAttacksPer50Strength, Stat.Strength, 80),
        (DamageType.Lightning, Stat.AttackMinimumAddedLightningDamagePer10Dex,
            Stat.AttackMaximumAddedLightningDamagePer10Dex, Stat.Dexterity, 10),
        (DamageType.Physical, Stat.AttackMinimumAddedPhysicalDamagePerLevel,
            Stat.AttackMaximumAddedPhysicalDamagePerLevel, Stat.Level, 1),
        (DamageType.Chaos, Stat.MinAttackAddedChaosDamagePer100Mana,
            Stat.MaxAttackAddedChaosDamagePer100Mana, Stat.MaximumMana, 100),
        (DamageType.Physical, Stat.AttackMinimumAddedPhysicalDamagePer10Rage,
            Stat.AttackMaximumAddedPhysicalDamagePer10Rage, Stat.EffectiveRageForPerRageEffects, 10),
    ];

    public static readonly (DamageType Type, uint Minimum, uint Maximum, uint Attribute, int Per)[]
        SpellAddedPerAttribute =
    [
        (DamageType.Lightning, Stat.SpellMinimumAddedLightningDamagePer10Intelligence,
            Stat.SpellMaximumAddedLightningDamagePer10Intelligence, Stat.Intelligence, 10),
        (DamageType.Physical, Stat.SpellMinimumAddedPhysicalDamagePer3Levels,
            Stat.SpellMaximumAddedPhysicalDamagePer3Levels, Stat.Level, 3),
    ];

    public static DamageRange AttributeAdded(Func<uint, int> get, DamageType type) => AttributeAdded(get, type, spell: false);

    // Raw added damage from complete groups of the final attribute, level or maximum mana.
    // Joins the added range before increases and damage conversion.
    public static DamageRange AttributeAdded(Func<uint, int> get, DamageType type, bool spell)
    {
        double min = 0, max = 0;
        foreach (var (rowType, minimum, maximum, attribute, per) in spell ? SpellAddedPerAttribute : AttackAddedPerAttribute)
        {
            if (rowType != type) continue;
            int low = get(minimum), high = get(maximum);
            if (low == 0 && high == 0) continue;
            long groups = Math.Max(0, get(attribute)) / per;
            min += groups * (double)low;
            max += groups * (double)high;
        }
        return new(min, max);
    }

    // The 3.29 item prohibitions of whole damage types (RePoE mods.json; PoB ModParser "deal no <type> damage",
    // "deal no non-<type> damage" through dealNoNonDamageType, "deal no non-elemental damage" and "deal no physical or
    // elemental damage"), each with the final types it removes. Skill-, critical- and condition-scoped ones are not
    // here.
    static readonly (uint Stat, DamageType[] Types)[] TypeProhibitions =
    [
        (Stat.BaseDealNoPhysicalDamage, [DamageType.Physical]),
        (Stat.BaseDealNoLightningDamage, [DamageType.Lightning]),
        (Stat.BaseDealNoColdDamage, [DamageType.Cold]),
        (Stat.BaseDealNoFireDamage, [DamageType.Fire]),
        (Stat.BaseDealNoChaosDamage, [DamageType.Chaos]),
        (Stat.DealNoElementalDamage, [DamageType.Lightning, DamageType.Cold, DamageType.Fire]),
        (Stat.DealNoElementalPhysicalDamage,
            [DamageType.Physical, DamageType.Lightning, DamageType.Cold, DamageType.Fire]),
        (Stat.DealNoNonPhysicalDamage, [DamageType.Lightning, DamageType.Cold, DamageType.Fire, DamageType.Chaos]),
        (Stat.DealNoNonLightningDamage, [DamageType.Physical, DamageType.Cold, DamageType.Fire, DamageType.Chaos]),
        (Stat.DealNoNonColdDamage, [DamageType.Physical, DamageType.Lightning, DamageType.Fire, DamageType.Chaos]),
        (Stat.DealNoNonFireDamage, [DamageType.Physical, DamageType.Lightning, DamageType.Cold, DamageType.Chaos]),
        (Stat.DealNoNonElementalDamage, [DamageType.Physical, DamageType.Chaos]),
        (Stat.DealNoNonChaosDamage, [DamageType.Physical, DamageType.Lightning, DamageType.Cold, DamageType.Fire]),
    ];

    /// <summary>Whether a portion of final damage type <paramref name="finalType"/> is prohibited: "Deal no Damage",
    /// the whole-type prohibitions above and, for an <paramref name="attack"/>, "Attacks deal no Physical Damage".
    /// Prohibitions constrain the damage dealt, not a type a converted portion used to have (PoB CalcOffence canDeal,
    /// which gates hits, each ailment on its own type, and DoT).</summary>
    public static bool Prohibited(DamageType finalType, Func<uint, int> get, bool attack = false)
    {
        if (get(Stat.BaseDealNoDamage) != 0 || get(Stat.DealNoDamage) != 0) return true;
        if (attack && finalType == DamageType.Physical && get(Stat.AttacksDealNoPhysicalDamage) != 0) return true;
        foreach (var (stat, types) in TypeProhibitions)
            if (Array.IndexOf(types, finalType) >= 0 && get(stat) != 0) return true;
        // Skill and modifier dictionaries can carry either the base or the resolved restriction.
        return finalType switch
        {
            DamageType.Fire => get(Stat.DealNoFireDamage) != 0,
            DamageType.Cold => get(Stat.DealNoColdDamage) != 0,
            DamageType.Lightning => get(Stat.DealNoLightningDamage) != 0,
            DamageType.Physical => get(Stat.DealNoPhysicalDamage) != 0,
            DamageType.Chaos => get(Stat.DealNoChaosDamage) != 0,
            _ => false,
        };
    }

    // A secondary hit can be created by a spell without dealing spell damage.
    // These restrictions only affect hits. Ailments check their own final damage type.
    public static bool HitProhibited(DamageType type, Func<uint, int> get, bool spell, bool secondary)
    {
        if (Prohibited(type, get, attack: !spell && !secondary)) return true;
        if (secondary)
            return get(Stat.BaseDealNoSecondaryDamage) != 0 || get(Stat.DealNoSecondaryDamage) != 0
                || get(type switch
                {
                    DamageType.Physical => Stat.DealNoSecondaryPhysicalDamage,
                    DamageType.Fire => Stat.DealNoSecondaryFireDamage,
                    DamageType.Cold => Stat.DealNoSecondaryColdDamage,
                    DamageType.Lightning => Stat.DealNoSecondaryLightningDamage,
                    DamageType.Chaos => Stat.DealNoSecondaryChaosDamage,
                    _ => 0u,
                }) != 0;
        if (spell)
            return get(Stat.BaseDealNoSpellDamage) != 0 || get(Stat.DealNoSpellDamage) != 0
                || get(Stat.SpellSkillsDealNoDamage) != 0 || get(type switch
                {
                    DamageType.Physical => Stat.DealNoSpellPhysicalDamage,
                    DamageType.Fire => Stat.DealNoSpellFireDamage,
                    DamageType.Cold => Stat.DealNoSpellColdDamage,
                    DamageType.Lightning => Stat.DealNoSpellLightningDamage,
                    DamageType.Chaos => Stat.DealNoSpellChaosDamage,
                    _ => 0u,
                }) != 0;
        return get(Stat.BaseDealNoAttackDamage) != 0 || get(Stat.DealNoAttackDamage) != 0;
    }

    // Check the type dealt by the effect, even when its hit was of a different type.
    public static bool ProhibitedOverTime(DamageType type, Func<uint, int> get, bool attack = false)
    {
        if (Prohibited(type, get, attack)
            || get(Stat.DealNoDamageOverTime) != 0 || get(Stat.BaseDealNoDamageOverTime) != 0) return true;
        return type switch
        {
            DamageType.Fire => get(Stat.DealNoFireDamageOverTime) != 0,
            DamageType.Cold => get(Stat.DealNoColdDamageOverTime) != 0,
            DamageType.Lightning => get(Stat.DealNoLightningDamageOverTime) != 0,
            DamageType.Physical => get(Stat.DealNoPhysicalDamageOverTime) != 0,
            DamageType.Chaos => get(Stat.DealNoChaosDamageOverTime) != 0,
            _ => false,
        };
    }

    static DamageRange GlobalAdded(DamageType type, Func<uint, int> get)
    {
        var (minStat, maxStat) = GlobalAddedStats[(int)type];
        return new(get(minStat), get(maxStat));
    }

    public static DamagePacket AddGlobalBaseDamage(DamagePacket hit, Func<uint, int> get)
    {
        // Only global_*_added_* ranges enter here (never Elemental Hit's own added stats).
        var retyper = addedDamageRetype?.Invoke(get);
        if (retyper is null)
        {
            for (int i = 0; i < Types.Length; i++)
            {
                var type = Types[i];
                var range = GlobalAdded(type, get);
                if (!range.IsZero) hit = hit.Add(type, range);
            }
            return hit;
        }
        var added = DamagePacket.Empty;
        for (int i = 0; i < Types.Length; i++)
        {
            var type = Types[i];
            var range = GlobalAdded(type, get);
            if (!range.IsZero) added = added.Add(type, range);
        }
        if (added.IsZero) return hit;
        added = retyper(added, spell: true, effectiveness: 1);
        return hit.IsZero ? added : hit.Add(added);
    }

    /// <summary>Re-types the added-damage packet of one hit (its ranges, whether it is a spell hit, the effectiveness they
    /// were scaled by); the module that supplies it decides what moves and what stays.</summary>
    public delegate DamagePacket AddedRetype(DamagePacket added, bool spell, double effectiveness);

    /// <summary>A module's rule that re-types the added damage a hit gets: for the hit's stats, the function that does it, or
    /// null for none. Set through <see cref="UseAddedDamageRetype"/>; costs one delegate call per hit while a module has set it.</summary>
    static volatile Func<Func<uint, int>, AddedRetype?>? addedDamageRetype;

    public static IDisposable UseAddedDamageRetype(Func<Func<uint, int>, AddedRetype?> rule)
    {
        addedDamageRetype = rule;
        return new AddedRetypeUse(rule);
    }

    sealed class AddedRetypeUse(Func<Func<uint, int>, AddedRetype?> rule) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref addedDamageRetype, null, rule);
    }

    /// <summary>The re-typing a module's rule applies to this hit's added damage, or null.</summary>
    public static AddedRetype? AddedRetyper(Func<uint, int> get) => addedDamageRetype?.Invoke(get);

    /// <summary>Raw added damage, with effectiveness but without increased/more modifiers or conversion.</summary>
    public static DamagePacket RawAdded(DamagePacket hit, Func<uint, int> get, bool spell, double effectiveness = 1) =>
        RawAdded(hit, get, spell, effectiveness, retype: true);

    /// <summary>Raw added damage, with effectiveness but without increased/more modifiers or conversion.</summary>
    /// <param name="retype">False when the caller applies <see cref="AddedRetyper"/> itself to the packet it builds.</param>
    public static DamagePacket RawAdded(DamagePacket hit, Func<uint, int> get, bool spell, double effectiveness, bool retype)
    {
        var retyper = retype ? addedDamageRetype?.Invoke(get) : null;
        bool retyping = retyper is not null;
        var retyped = DamagePacket.Empty;
        var scoped = spell ? SpellAddedStats : AttackAddedStats;
        for (int i = 0; i < Types.Length; i++)
        {
            var type = Types[i];
            int idx = (int)type;
            var (minStat, maxStat) = scoped[idx];
            // Global added damage applies to attacks and spells alike (a ring's "Adds # to # Fire Damage"); the
            // attack-/spell-specific stats are extra on top, not a replacement.
            var range = new DamageRange(get(minStat), get(maxStat)).Add(GlobalAdded(type, get));
            // The charm's "Adds X to Y Physical Damage if you've dealt a Critical Strike Recently" is a global physical
            // added range whose id keeps its condition, so StatConditions leaves it under that id.
            if (type == DamageType.Physical)
            {
                range = range.Add(new DamageRange(get(BareMinAddedPhysical), get(BareMaxAddedPhysical)))
                    .Add(new DamageRange(get(Stat.MinimumAddedPhysicalDamageIfHaveCritRecently),
                        get(Stat.MaximumAddedPhysicalDamageIfHaveCritRecently)));
                if (!spell && get(Stat.CurrentRage) >= 10)
                    range = range.Add(new DamageRange(
                        get(Stat.AttackMinimumAddedPhysicalDamageWithAtLeast10Rage),
                        get(Stat.AttackMaximumAddedPhysicalDamageWithAtLeast10Rage)));
            }
            range = range.Add(AttributeAdded(get, type, spell));
            if (!spell && type == DamageType.Lightning)
            {
                // PoB ModParser 16de4b82 lines 5636–5639 grants both attack LightningMin and LightningMax.
                double added = ManaAddedLightning(get);
                range = range.Add(new DamageRange(added, added));
            }
            if (!spell && type == DamageType.Physical)
            {
                double added = ManaAddedPhysical(get);
                range = range.Add(new DamageRange(added, added));
            }
            if (!spell && type == DamageType.Fire)
            {
                double added = LifeAddedFire(get);
                range = range.Add(new DamageRange(added, added));
            }
            if (type == DamageType.Chaos)
            {
                double added = WardAddedChaos(get);
                if (spell)
                    added += (double)get(Stat.MaximumLife) * get(Stat.AdditionalChaosDamageToSpellsEqualToPctMaximumLife) / 100;
                if (added > 0) range = range.Add(new DamageRange(added, added));
            }
            if (retyping) retyped = retyped.Add(type, range.Scale(effectiveness));
            else hit = hit.Add(type, range.Scale(effectiveness));
        }
        return retyping ? hit.Add(retyper!(retyped, spell, effectiveness)) : hit;
    }
    private static readonly DamageType[] Types =
        [DamageType.Physical, DamageType.Lightning, DamageType.Cold, DamageType.Fire, DamageType.Chaos];


    private static string Slug(DamageType type) => type switch
    {
        DamageType.Physical => "physical",
        DamageType.Lightning => "lightning",
        DamageType.Cold => "cold",
        DamageType.Fire => "fire",
        DamageType.Chaos => "chaos",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Existing combat precedence: player keys win, then the skill fills missing conversion inputs.</summary>
    public static DamageConversion Conversion(IReadOnlyDictionary<uint, int> player, IEnumerable<(uint, int)> own,
        StatCatalog catalog, bool attack)
    {
        var stats = new Dictionary<uint, int>(player);
        foreach (var (key, value) in own) stats.TryAdd(key, value);
        return Conversion(stats, catalog, attack);
    }

    /// <summary>Conversion for a hit. <paramref name="attack"/> selects the attack-only stats; spells use the spell
    /// stats instead, and a hit that is neither (an explosion, null) only the global ones. Conditional stats (while affected
    /// by an aura, against a frozen enemy, …) are ignored.</summary>
    // Every damage type pair in conversion order with its convert and gain stats ({from}_damage_%_to_convert_to_{to},
    // base_…, skill_…, attack_/spell_…, {from}_damage_%_to_add_as_{to}, skill_…, attack_/spell_physical_…), built once.
    static readonly (DamageType From, DamageType To, uint Convert, uint BaseConvert, uint SkillConvert, uint AttackConvert,
        uint SpellConvert, uint Gain, uint SkillGain, uint AttackGain, uint SpellGain)[] ConversionPairs =
        [.. Enumerable.Range(0, Types.Length - 1).SelectMany(i => Enumerable.Range(i + 1, Types.Length - i - 1).Select(j =>
        {
            string source = Slug(Types[i]), target = Slug(Types[j]);
            return (Types[i], Types[j], Stat.Of($"{source}_damage_%_to_convert_to_{target}"),
                Stat.Of($"base_{source}_damage_%_to_convert_to_{target}"), Stat.Of($"skill_{source}_damage_%_to_convert_to_{target}"),
                Stat.Of($"attack_{source}_damage_%_to_convert_to_{target}"), Stat.Of($"spell_{source}_damage_%_to_convert_to_{target}"),
                Stat.Of($"{source}_damage_%_to_add_as_{target}"), Stat.Of($"skill_{source}_damage_%_to_add_as_{target}"),
                Stat.Of($"attack_physical_damage_%_to_add_as_{target}"), Stat.Of($"spell_physical_damage_%_to_add_as_{target}"));
        }))];

    public static DamageConversion Conversion(IReadOnlyDictionary<uint, int> stats, StatCatalog catalog, bool? attack)
    {
        return BuildConversion(stats, attack, includeRandom: true);
    }

    /// <summary>Shared conversion and gain rules for callers that roll random elements separately at release.</summary>
    public static DamageConversion FixedConversion(IReadOnlyDictionary<uint, int> stats, bool? attack) =>
        BuildConversion(stats, attack, includeRandom: false);

    static DamageConversion BuildConversion(IReadOnlyDictionary<uint, int> stats, bool? attack, bool includeRandom)
    {
        var conversion = new DamageConversion();
        // Use direct lookups for player and skill dictionaries. Derived types can reimplement the interface.
        var dictionary = stats.GetType() == typeof(Dictionary<uint, int>) ? (Dictionary<uint, int>)stats : null;
        int Get(uint key)
        {
            if (dictionary is null) return stats.GetValueOrDefault(key);
            return dictionary.TryGetValue(key, out int value) ? value : 0;
        }
        void Add(uint name, DamageType from, DamageType to, bool skill = false)
        {
            int percent = Get(name);
            if (percent > 0)
            {
                if (skill) conversion.AddSkill(from, to, percent);
                else conversion.AddGlobal(from, to, percent);
            }
        }
        void Gain(uint name, DamageType from, DamageType to)
        {
            int percent = Get(name);
            if (percent > 0) conversion.AddGain(from, to, percent);
        }

        foreach (var p in ConversionPairs)
        {
            Add(p.Convert, p.From, p.To);
            Add(p.BaseConvert, p.From, p.To);
            Add(p.SkillConvert, p.From, p.To, skill: true);
            if (attack is bool a) Add(a ? p.AttackConvert : p.SpellConvert, p.From, p.To);
            Gain(p.Gain, p.From, p.To);
            Gain(p.SkillGain, p.From, p.To);
            if (p.From == DamageType.Physical && attack is bool b) Gain(b ? p.AttackGain : p.SpellGain, p.From, p.To);
        }

        if (Get(Stat.ConvertAllElementalDamageToChaos) != 0)
            foreach (var type in Types)
                if (DamageTypes.IsElemental(type)) conversion.AddGlobal(type, DamageType.Chaos, 100);
        if (Get(HasFinalConversion) != 0)
        {
            if (Get(ConvertAllElementalToFire) != 0) conversion.SetFinalElementalTo(DamageType.Fire);
            else if (Get(ConvertAllElementalToCold) != 0) conversion.SetFinalElementalTo(DamageType.Cold);
            else if (Get(ConvertAllElementalToLightning) != 0) conversion.SetFinalElementalTo(DamageType.Lightning);
            else if (Get(ConvertAllElementalToPhysical) != 0) conversion.SetFinalElementalTo(DamageType.Physical);
            else if (Get(ConvertAllElementalToChaos) != 0) conversion.SetFinalElementalTo(DamageType.Chaos);
            if (Get(ConvertAllPhysicalToCold) != 0) conversion.SetFinalPhysicalTo(DamageType.Cold);
            else if (Get(ConvertAllPhysicalToLightning) != 0) conversion.SetFinalPhysicalTo(DamageType.Lightning);
            else if (Get(ConvertAllPhysicalToChaos) != 0) conversion.SetFinalPhysicalTo(DamageType.Chaos);
            if (Get(ConvertAllChaosToFire) != 0) conversion.SetFinalChaosTo(DamageType.Fire);
            else if (Get(ConvertAllChaosToCold) != 0) conversion.SetFinalChaosTo(DamageType.Cold);
            else if (Get(ConvertAllChaosToLightning) != 0) conversion.SetFinalChaosTo(DamageType.Lightning);
            else if (Get(ConvertAllChaosToPhysical) != 0) conversion.SetFinalChaosTo(DamageType.Physical);
        }
        if (Get(Stat.ConvertAllPhysicalDamageToFire) != 0) conversion.SetFinalPhysicalTo(DamageType.Fire);

        // Non-chaos to chaos is a common wording (e.g. "gain 15% of non-chaos damage as extra chaos damage").
        int nonChaos = Get(Stat.NonChaosDamageToAddAsChaosDamagePct);
        if (nonChaos > 0)
            foreach (var type in Types)
                if (type != DamageType.Chaos) conversion.AddGain(type, DamageType.Chaos, nonChaos);
        int elementalChaos = Get(Stat.ElementalDamagePctToAddAsChaos);
        if (elementalChaos > 0)
            foreach (var type in Types)
                if (DamageTypes.IsElemental(type)) conversion.AddGain(type, DamageType.Chaos, elementalChaos);
        if (!includeRandom) return conversion;
        int randEleGain = Get(Stat.PhysicalDamagePctToAddAsRandomElement);
        if (randEleGain > 0) conversion.AddPhysicalRandomElementGain(randEleGain);
        int randEleConvert = Get(Stat.BaseConvertPctPhysicalDamageToRandomElement);
        if (randEleConvert > 0) conversion.AddPhysicalRandomElementConvert(randEleConvert);
        int randEleChance = Get(Stat.Deal300PctOfPhysicalDamageAsRandomAilmentPctChance);
        if (randEleChance > 0) conversion.AddPhysicalRandomElementChanceGain(randEleChance, 300);

        return conversion;
    }
}
