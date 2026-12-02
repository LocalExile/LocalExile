using GameServer.Core.World;

/// <summary>
/// The damage model's formula hooks (DamageModel.*Formula), set while the game data holds a formula for the quantity
/// (fx_quantities "critical_strike_chance", "hit_chance", "armour_damage_reduction", "effective_resistance",
/// "suppressed_damage", "critical_damage") and cleared when it holds none, so
/// a hit without a formula costs nothing more than before.
/// </summary>
public static class QuantityHooks
{
    static readonly string[] CriticalInputs = ["base", "increased"], HitInputs = ["evasion", "accuracy"], ArmourInputs = ["armour", "damage"],
        ResistanceInputs = ["resistance", "maximum"], SuppressInputs = ["damage", "effect"], CriticalDamageInputs = ["damage", "multiplier"],
        ChillShockInputs = ["damage", "threshold", "modifiers", "cap", "minimum"], FreezeDurationInputs = ["damage", "threshold"],
        EsDelayInputs = ["faster_start"], EsBaseRechargeInputs = ["maximum", "rate_increased", "more_factor", "wicked_ward", "eldritch_battery"],
        EsRechargeInputs = ["base_rate", "recovery_increased", "map_multiplier", "blocked"],
        EsRegenInputs = ["maximum", "flat_per_minute", "flat_per_second", "percent_per_minute", "multiplier"],
        StunEffectiveDamageInputs = ["damage", "physical_share", "melee"],
        PlayerStunDurationInputs = ["duration_increased", "recovery_increased", "action_speed", "melee"],
        PlayerBlockDurationInputs = ["recovery_increased", "action_speed"],
        FlaskAmountInputs = ["base_amount", "quality", "local_increased", "character_increased", "effect", "low_life_more"],
        FlaskSecondsInputs = ["base_seconds", "local_duration", "character_duration", "common_rate", "typed_rate", "instant"],
        EffectiveMonsterLevelInputs = ["monster_level"], LevelPenaltyInputs = ["player_level", "effective_monster_level"],
        RarityInputs = ["rarity"],
        ImpaleStoredInputs = ["physical_damage", "stored_share", "effect_percent"],
        WardDelayInputs = ["override_ms", "recovery_increased"],
        WardMaxInputs = ["flat", "increased", "equipment_ward", "equipment_increased", "more"],
        WardBypassInputs = ["amount", "bypass_pct"],
        FlaskChargesPerUseInputs = ["base_used", "local_used", "character_used"],
        FlaskMaxChargesInputs = ["base_max", "local_extra"],
        FlaskKillChargesInputs = ["kill_base", "rarity_increase", "granted_pct"],
        FlaskGainMultInputs = ["character_gained", "area_increase", "local_added"],
        FlaskEffectMultInputs = ["global_increase", "local_increase", "magic_increase", "self_increase", "final_multiplier"],
        AccuracyFinalInputs = ["basis", "increased"],
        PoisonBaseDurInputs = ["base_seconds", "increased"], PoisonFasterInputs = ["faster"],
        AuraDistanceInputs = ["distance", "radius"], PrideMoreInputs = ["min_more", "max_more", "seconds"],
        IgniteBaseDurInputs = ["base_seconds", "increased"], IgniteFasterInputs = ["faster"],
        IgniteSelfDurInputs = ["self_minus"], AilmentMoreDurInputs = ["more_duration"],
        ResEffInputs = ["fixed", "global_efficiency", "skill_efficiency"],
        ResFlatInputs = ["flat_cost", "efficiency"],
        ResTotalInputs = ["flat", "maximum", "percent"],
        CooldownRateInputs = ["recovery_percent"],
        AttackSpeedCombinedInputs = ["increased", "more"],
        OvercapInputs = ["resistance", "max_resistance"],
        LuckyChanceInputs = ["chance", "lucky", "unlucky"],
        MitigateByInputs = ["damage", "effective_resistance"],
        MonsterEvasionInputs = ["base_evasion", "evasive_evasion", "pct"],
        MonsterArmourInputs = ["level_armour", "pct"],
        MonsterEsInputs = ["base_life", "es_ratio", "pct"],
        RageMaxInputs = ["maximum_bonus", "half_maximum"],
        RageDelayInputs = ["loss_delay_ms", "recovery_pct"],
        RageLossInputs = ["loss_rate_pct"],
        RageEffectiveInputs = ["current", "effect_pct"],
        ChargeDurationInputs = ["increased", "more"],
        ChargeMoreInputs = ["per_charge", "charges"],
        RecoupRateInputs = ["amount", "seconds"],
        EvadeClampedInputs = ["base_evade", "bonus_evade"],
        LowLifeThresholdInputs = ["override_pct", "threshold_pct"],
        LowLifeMaxInputs = ["max_life", "threshold_pct"],
        PbLifeCostInputs = ["mana_cost", "life_cost_pct"],
        PbRequiredInputs = ["maximum", "efficiency_pct", "percent", "additional_efficiency"],
        PbImmediateInputs = ["life", "max_life", "life_loss", "prevent_pct"],
        PbDeferredInputs = ["life", "max_life", "life_loss", "prevent_pct", "lose_over_time_pct", "immediate"],
        RecipientRateInputs = ["total_pct"],
        RetimedDeadlineInputs = ["deadline", "now", "previous_rate", "rate"],
        AttrLessInputs = ["attribute", "per"],
        FinalTakenBaseInputs = ["taken_pct", "conditional_pct", "less_pct"],
        EsBypassInputs = ["damage", "bypass_pct"],
        ElementalMoreInputs = ["percent"],
        StrengthBonusInputs = ["strength", "disabled"],
        AttackRangeScaleInputs = ["value", "increased"],
        HeraldMoreInputs = ["per_herald", "active_heralds"],
        PoolAddedDmgInputs = ["pool_max", "percent"],
        ProjArmourInputs = ["armour", "armour_pct", "projectile_pct"],
        PhysRedEstInputs = ["armour_pdr", "extra_pdr", "disabled"],
        OmniReqInputs = ["omniscience", "percent"],
        MitigatedRoundedInputs = ["damage", "capped_resistance"],
        MonsterRegenInputs = ["max_life", "pct_per_min", "rate_pct"],
        MonsterAreaInputs = ["area_pct"],
        SoulEaterDecayInputs = ["idle_seconds", "interval_seconds"],
        DotMitigatedInputs = ["damage", "capped_resistance"],
        PhysHitMitInputs = ["damage", "armour_pdr", "extra_pdr"],
        AddRedMitInputs = ["damage", "reduction"],
        EvadeHitInputs = ["hit_chance"],
        MonMoveInputs = ["base_speed", "movement_pct"],
        MonMaxResInputs = ["all_bonus", "elemental_bonus", "is_elemental"],
        MonFlatPdrInputs = ["flat_pdr"],
        MonArmourFinalInputs = ["base_armour", "flat_armour", "increased_pct"],
        MonMaxEsInputs = ["base_es", "max_life", "add_pct", "increased_pct"],
        MonStatIncInputs = ["base_val", "increased_pct"],
        MonCritPermInputs = ["base_permyriad", "increased_pct", "against_target_pct", "always_crit"],
        MonCritMultInputs = ["self_reduction"],
        MonBlockInputs = ["base_block", "shield_block", "max_bonus"],
        MonSpellBlockInputs = ["base_spell_block", "max_bonus"],
        MonAtkSecInputs = ["base_seconds", "total_inc", "skill_more", "rarity_speed", "base_type_speed"],
        MonAtkDebuffInputs = ["seconds", "own_pct", "extra_pct"],
        MonTakenBaseInputs = ["base_taken", "increased_pct", "spell_less", "atlas_more", "is_spell"],
        MonDotBaseInputs = ["per_second", "total_inc", "dot_multi", "rarity_more", "map_more", "rarity_minus"],
        MonXpBonusInputs = ["total_xp_pct", "innate_xp_pct"],
        RampageStackInputs = ["stacks"],
        RampageRemInputs = ["until", "now"],
        WbStunRecInputs = ["max_life", "percent"],
        IntegratedRecInputs = ["now", "until", "last_at", "rate"],
        PoolClampInputs = ["current", "whole", "minimum", "maximum"],
        SelfAilDurInputs = ["increased", "final_pct", "combined_final_pct", "pantheon_final", "time_passed"],
        DotEarnedInputs = ["damage", "total_inc", "reduction_pct", "over_time_factor", "final_taken_pct", "carry"],
        QuillRainInputs = ["more_pct"],
        EssenceLowLifeInputs = ["bonus_pct", "on_low_life"],
        EssenceDotInputs = ["dot_more", "ele_more_factor", "low_life_factor"],
        PlayerAilTakenInputs = ["shock_pct", "source_taken_pct", "suppressed"],
        PlayerAilActInputs = ["freeze", "chill", "reversed", "stat_reduction", "floor_val", "ceiling_val"],
        AegisAbsorbInputs = ["current", "amount"],
        PbCeilLifeInputs = ["max_life", "ceiling_pct"],
        AttrFinalInputs = ["flat", "increased"],
        AddLifeSrcInputs = ["level", "per_level", "dex", "per_10_dex", "intel", "per_10_int", "per_4_dex", "per_2_int"],
        AddManaSrcInputs = ["level", "per_level", "intel", "per_2_int"],
        StrManaFlatInputs = ["str", "per_4_str"],
        StrManaMaxInputs = ["flat_mana", "str", "per_4_str", "inc_pct"],
        SuppChanceInputs = ["uncapped", "converted"],
        SpellDodgeInputs = ["base_dodge", "uncapped", "converted"],
        SuppEffInputs = ["bonus"],
        DexSuppInputs = ["base_chance", "dex", "per_15_dex"],
        AccMoreInputs = ["accuracy", "more_pct"],
        VersBlockInputs = ["max_block", "versatile"],
        AtkSpdAccInputs = ["base_pct", "accuracy", "per_150_acc"],
        WardFinalInputs = ["ward_total", "more_pct"],
        DefMoreInputs = ["value", "more_pct"],
        LifeResItemInputs = ["maximum", "item_pct"],
        LifeResUnresInputs = ["maximum", "item_reserved", "skill_required"],
        LifeResEsInputs = ["reserved", "per_hundred"],
        ChargeStdMaxInputs = ["base_mod", "bonus", "shared", "all_mod"],
        ChargeMirInputs = ["flag", "standard_max"],
        AuraScaleInputs = ["val", "effect_pct", "more_pct"],
        ArcaneRatioInputs = ["basic", "fixed150", "ratio", "skill", "wand", "wielding_wand", "retal", "retaliation"],
        ArcaneIncInputs = ["ratio", "spell_inc", "str_bonus", "include_iw", "strong_casting"],
        SpellEffInputs = ["permyriad"],
        SpellUseInputs = ["hit_min", "hit_max", "damage_factor"],
        SpellDpsInputs = ["hit_min", "hit_max", "damage_factor", "uses_per_sec"],
        SpellHitMoreInputs = ["aura_more", "rf_more", "vrf_more", "surge_more", "pain_attune", "low_life", "rage_spell", "rage_more", "is_lightning", "wrath_more"],
        PerCountMoreInputs = ["per_unit", "count"],
        RyslathaInputs = ["val", "more_pct"],
        SupportMoreInputs = ["value"],
        WinSecInputs = ["from_t", "until", "start_t", "end_t", "mult"],
        WinMovInputs = ["from_t", "until", "start_t", "end_t", "mult", "moved", "moved_overlap"],
        ImpaleChInputs = ["raw_chance"],
        ImpaleHitsInputs = ["base_hits", "extra_hits"],
        ImpaleDurInputs = ["base_dur", "inc_pct"],
        ImpaleRefInputs = ["direct", "reflected"],
        LifetapDurInputs = ["duration_ms"],
        LifetapPaidInputs = ["life", "carry", "cost"],
        PoisonStackInputs = ["per_stack", "stacks", "cap"],
        PenTotalInputs = ["blocked", "general", "attack_only", "with_weapon", "local_pen", "extra"],
        PoisonDpsMinInputs = ["per_minute", "faster"],
        PoisonEffSecInputs = ["base_sec", "faster", "dur_mult"];
    static int _installed;

    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        Quantities.Changed += Refresh;
        Refresh();
    }

    static int Whole(decimal value) => (int)Math.Clamp(decimal.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
    static int Whole(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    static double Constant(string id, double code) => Quantities.Constant(id, code);

    static void Refresh()
    {
        // Each hook keeps its compiled formula: a hit costs the formula alone, no lookup. The critical chance's code
        // works in decimals; the hit chance's and armour's in doubles, as their formulas then do.
        // The ailments' base durations and damage shares: numbers with no inputs.
        Ailments.IgniteDurationSeconds = Constant("ignite_duration_seconds", 4);
        Ailments.BleedDurationSeconds = Constant("bleed_duration_seconds", 5);
        Ailments.PoisonDurationSeconds = Constant("poison_duration_seconds", 2);
        Ailments.IgniteShare = Constant("ignite_damage_per_second_%", 90) / 100;
        Ailments.BleedShare = Constant("bleed_damage_per_second_%", 70) / 100;
        Ailments.PoisonShare = Constant("poison_damage_per_second_%", 30) / 100;
        MonsterElementalAilments.ChillDurationSeconds = Constant("chill_duration_seconds", 2);
        MonsterElementalAilments.ShockDurationSeconds = Constant("shock_duration_seconds", 2);
        var chillShock = Quantities.For("chill_shock_effect", ChillShockInputs, inDoubles: true);
        MonsterElementalAilments.EffectivenessFormula = chillShock is null ? null
            : (damage, threshold, modifiers, cap, minimum, code) => Whole(Quantities.RunDouble(chillShock, code, [damage, threshold, modifiers, cap, minimum]));
        var freezeDur = Quantities.For("freeze_duration_seconds", FreezeDurationInputs, inDoubles: true);
        MonsterElementalAilments.FreezeDurationFormula = freezeDur is null ? null
            : (damage, threshold, code) => Quantities.RunDouble(freezeDur, code, [damage, threshold]);

        var esDelay = Quantities.For("energy_shield_recharge_delay_seconds", EsDelayInputs, inDoubles: true);
        EnergyShield.DelayFormula = esDelay is null ? null
            : (fasterStart, code) => Quantities.RunDouble(esDelay, code, [fasterStart]);
        var esBaseRecharge = Quantities.For("energy_shield_recharge_base_per_minute", EsBaseRechargeInputs, inDoubles: true);
        EnergyShield.BaseRechargeFormula = esBaseRecharge is null ? null
            : (max, rateInc, more, wickedWard, eldritchBattery, code) => Quantities.RunDouble(esBaseRecharge, code, [max, rateInc, more, wickedWard ? 1 : 0, eldritchBattery ? 1 : 0]);
        var esRecharge = Quantities.For("energy_shield_recharge_per_minute", EsRechargeInputs, inDoubles: true);
        EnergyShield.RechargeFormula = esRecharge is null ? null
            : (baseRate, recoveryInc, mapMult, blocked, code) => Quantities.RunDouble(esRecharge, code, [baseRate, recoveryInc, mapMult, blocked ? 1 : 0]);
        var esRegen = Quantities.For("energy_shield_regeneration_per_minute", EsRegenInputs, inDoubles: true);
        EnergyShield.RegenFormula = esRegen is null ? null
            : (max, flatMin, flatSec, pctMin, mult, code) => Quantities.RunDouble(esRegen, code, [max, flatMin, flatSec, pctMin, mult]);

        var stunDamage = Quantities.For("stun_effective_damage", StunEffectiveDamageInputs, inDoubles: true);
        PlayerHitRecovery.EffectiveDamageFormula = stunDamage is null ? null
            : (damage, physShare, melee, code) => Quantities.RunDouble(stunDamage, code, [damage, physShare, melee ? 1 : 0]);
        var playerStunDur = Quantities.For("player_stun_duration_seconds", PlayerStunDurationInputs, inDoubles: true);
        PlayerHitRecovery.StunDurationFormula = playerStunDur is null ? null
            : (durInc, recInc, actionSpeed, melee, code) => Quantities.RunDouble(playerStunDur, code, [durInc, recInc, actionSpeed, melee ? 1 : 0]);
        var playerBlockDur = Quantities.For("player_block_recovery_seconds", PlayerBlockDurationInputs, inDoubles: true);
        PlayerHitRecovery.BlockDurationFormula = playerBlockDur is null ? null
            : (recInc, actionSpeed, code) => Quantities.RunDouble(playerBlockDur, code, [recInc, actionSpeed]);

        var flaskAmount = Quantities.For("flask_recovery_amount", FlaskAmountInputs, inDoubles: true);
        FlaskRecovery.AmountFormula = flaskAmount is null ? null
            : (baseAmt, quality, localInc, charInc, effect, lowLifeMore, code) => Quantities.RunDouble(flaskAmount, code, [baseAmt, quality, localInc, charInc, effect, lowLifeMore]);
        var flaskSeconds = Quantities.For("flask_recovery_seconds", FlaskSecondsInputs, inDoubles: true);
        FlaskRecovery.SecondsFormula = flaskSeconds is null ? null
            : (baseSec, localDur, charDur, commonRate, typedRate, instant, code) => Quantities.RunDouble(flaskSeconds, code, [baseSec, localDur, charDur, commonRate, typedRate, instant]);

        var effLevel = Quantities.For("experience_effective_monster_level", EffectiveMonsterLevelInputs, inDoubles: true);
        Progression.EffectiveMonsterLevelFormula = effLevel is null ? null
            : (monsterLevel, code) => Quantities.RunDouble(effLevel, code, [monsterLevel]);
        var levelPenalty = Quantities.For("experience_level_penalty", LevelPenaltyInputs, inDoubles: true);
        Progression.LevelPenaltyFormula = levelPenalty is null ? null
            : (playerLevel, effectiveMonsterLevel, code) => Quantities.RunDouble(levelPenalty, code, [playerLevel, effectiveMonsterLevel]);
        var xpRarity = Quantities.For("monster_experience_from_rarity", RarityInputs, inDoubles: true);
        Progression.RarityMultiplierFormula = xpRarity is null ? null
            : (rarity, code) => Quantities.RunDouble(xpRarity, code, [rarity]);

        ImpaleState.HitsPerStack = Math.Max(0, Whole(Constant("impale_hits_per_stack", ImpaleState.DefaultHitsPerStack)));
        ImpaleState.BaseDuration = Constant("impale_duration_seconds", ImpaleState.DefaultBaseDuration);
        ImpaleState.StoredShare = Constant("impale_stored_damage_%", 10) / 100;
        var impaleStored = Quantities.For("impale_stored_damage", ImpaleStoredInputs, inDoubles: true);
        ImpaleState.StoredDamageFormula = impaleStored is null ? null
            : (phys, share, eff, code) => Quantities.RunDouble(impaleStored, code, [phys, share, eff]);

        var wardDelay = Quantities.For("ward_restoration_delay_seconds", WardDelayInputs, inDoubles: true);
        WardState.DelayFormula = wardDelay is null ? null
            : (overrideMs, recInc, code) => Quantities.RunDouble(wardDelay, code, [overrideMs, recInc]);
        var wardMax = Quantities.For("maximum_ward", WardMaxInputs);
        WardState.MaxFormula = wardMax is null ? null
            : (flat, inc, eqWard, eqInc, more, code) => (uint)Math.Clamp(Quantities.Run(wardMax, code, [flat, inc, eqWard, eqInc, more]), 0, int.MaxValue);
        var wardBypass = Quantities.For("ward_bypass_damage", WardBypassInputs);
        WardState.BypassFormula = wardBypass is null ? null
            : (amount, pct, code) => Whole(Quantities.Run(wardBypass, code, [amount, pct]));

        var flaskPerUse = Quantities.For("flask_charges_per_use", FlaskChargesPerUseInputs, inDoubles: true);
        FlaskCharges.ChargesPerUseFormula = flaskPerUse is null ? null
            : (b, loc, ch, code) => Whole(Quantities.RunDouble(flaskPerUse, code, [b, loc, ch]));
        var flaskMaxCh = Quantities.For("flask_max_charges", FlaskMaxChargesInputs, inDoubles: true);
        FlaskCharges.MaxChargesFormula = flaskMaxCh is null ? null
            : (b, extra, code) => Whole(Quantities.RunDouble(flaskMaxCh, code, [b, extra]));
        var flaskKillCh = Quantities.For("flask_kill_charges", FlaskKillChargesInputs, inDoubles: true);
        FlaskCharges.KillChargesFormula = flaskKillCh is null ? null
            : (b, rarInc, granted, code) => Quantities.RunDouble(flaskKillCh, code, [b, rarInc, granted]);
        var flaskGainMult = Quantities.For("flask_charge_gain_multiplier", FlaskGainMultInputs, inDoubles: true);
        FlaskCharges.GainMultiplierFormula = flaskGainMult is null ? null
            : (chGain, areaInc, locAdd, code) => Quantities.RunDouble(flaskGainMult, code, [chGain, areaInc, locAdd]);
        var flaskEffMult = Quantities.For("flask_effect_multiplier", FlaskEffectMultInputs, inDoubles: true);
        FlaskEffectScaling.MultiplierFormula = flaskEffMult is null ? null
            : (glob, loc, mag, self, fin, code) => Quantities.RunDouble(flaskEffMult, code, [glob, loc, mag, self, fin]);

        var accFinal = Quantities.For("accuracy_rating_final", AccuracyFinalInputs);
        AccuracyRating.CalculateFormula = accFinal is null ? null
            : (basis, inc, code) => (int)Math.Clamp(Quantities.Run(accFinal, code, [basis, inc]), 0, int.MaxValue);

        var poisonBaseDur = Quantities.For("poison_base_duration_seconds", PoisonBaseDurInputs, inDoubles: true);
        MonsterPoisons.BaseSecondsFormula = poisonBaseDur is null ? null
            : (b, inc, code) => Quantities.RunDouble(poisonBaseDur, code, [b, inc]);
        var poisonFaster = Quantities.For("poison_faster_multiplier", PoisonFasterInputs, inDoubles: true);
        MonsterPoisons.FasterFormula = poisonFaster is null ? null
            : (f, code) => Quantities.RunDouble(poisonFaster, code, [f]);
        var auraDist = Quantities.For("aura_distance_effect", AuraDistanceInputs, inDoubles: true);
        AuraCatalog.DistanceEffectFormula = auraDist is null ? null
            : (d, r, code) => Quantities.RunDouble(auraDist, code, [d, r]);
        var prideMore = Quantities.For("pride_physical_more", PrideMoreInputs, inDoubles: true);
        AuraCatalog.PridePhysicalMoreFormula = prideMore is null ? null
            : (lo, hi, s, code) => Quantities.RunDouble(prideMore, code, [lo, hi, s]);

        var critical = Quantities.For("critical_strike_chance", CriticalInputs);
        DamageModel.CriticalChanceFormula = critical is null ? null : (b, increased, code) => Whole(Quantities.Run(critical, code, [b, increased]));
        var hit = Quantities.For("hit_chance", HitInputs, inDoubles: true);
        DamageModel.HitChanceFormula = hit is null ? null : (evasion, accuracy, code) => Whole(Quantities.RunDouble(hit, code, [evasion, accuracy]));
        var armour = Quantities.For("armour_damage_reduction", ArmourInputs, inDoubles: true);
        DamageModel.ArmourReductionFormula = armour is null ? null : (rating, damage, code) => Whole(Quantities.RunDouble(armour, code, [rating, damage]));
        var resistance = Quantities.For("effective_resistance", ResistanceInputs, inDoubles: true);
        DamageModel.CappedResistanceFormula = resistance is null ? null : (value, maximum, code) => Whole(Quantities.RunDouble(resistance, code, [value, maximum]));
        var suppress = Quantities.For("suppressed_damage", SuppressInputs, inDoubles: true);
        DamageModel.SuppressFormula = suppress is null ? null : (damage, effect, code) => Whole(Quantities.RunDouble(suppress, code, [damage, effect]));
        var critical_damage = Quantities.For("critical_damage", CriticalDamageInputs, inDoubles: true);
        DamageModel.CriticalDamageFormula = critical_damage is null ? null : (damage, multiplier, code) => Whole(Quantities.RunDouble(critical_damage, code, [damage, multiplier]));

        // Wave 6 formulas: Ignite, Reservations, Cooldowns, Attack Speed, Defences & Monster Scaling.
        var igniteBase = Quantities.For("ignite_base_duration_seconds", IgniteBaseDurInputs, inDoubles: true);
        MonsterIgnites.BaseSecondsFormula = igniteBase is null ? null
            : (b, inc, code) => Quantities.RunDouble(igniteBase, code, [b, inc]);
        var igniteFaster = Quantities.For("ignite_faster_multiplier", IgniteFasterInputs, inDoubles: true);
        MonsterIgnites.FasterFormula = igniteFaster is null ? null
            : (f, code) => Quantities.RunDouble(igniteFaster, code, [f]);
        var igniteSelf = Quantities.For("ignite_self_duration_multiplier", IgniteSelfDurInputs, inDoubles: true);
        MonsterIgnites.SelfDurationFormula = igniteSelf is null ? null
            : (minus, code) => Quantities.RunDouble(igniteSelf, code, [minus]);
        var ailmentMore = Quantities.For("ailment_faster_duration_multiplier", AilmentMoreDurInputs, inDoubles: true);
        MonsterIgnites.DurationMultiplierFormula = ailmentMore is null ? null
            : (more, code) => Quantities.RunDouble(ailmentMore, code, [more]);

        var resEff = Quantities.For("reservation_efficiency_factor", ResEffInputs, inDoubles: true);
        AuraCatalog.ReservationEfficiencyFormula = resEff is null ? null
            : (fix, glob, skill, code) => Quantities.RunDouble(resEff, code, [fix, glob, skill]);
        var resFlat = Quantities.For("reservation_flat_after_efficiency", ResFlatInputs, inDoubles: true);
        AuraCatalog.ReservationFlatFormula = resFlat is null ? null
            : (flat, eff, code) => Quantities.RunDouble(resFlat, code, [flat, eff]);
        var resTotal = Quantities.For("reservation_required_total", ResTotalInputs, inDoubles: true);
        AuraCatalog.ReservationTotalFormula = resTotal is null ? null
            : (flat, max, pct, code) => Whole(Quantities.RunDouble(resTotal, code, [flat, max, pct]));

        var cdRate = Quantities.For("cooldown_recovery_rate", CooldownRateInputs, inDoubles: true);
        SingleUseCooldown.RecoveryRateFormula = cdRate is null ? null
            : (pct, code) => Quantities.RunDouble(cdRate, code, [pct]);
        var atkSpeed = Quantities.For("attack_speed_combined_pct", AttackSpeedCombinedInputs, inDoubles: true);
        CharacterStats.AttackSpeedCombinedFormula = atkSpeed is null ? null
            : (inc, more, code) => Whole(Quantities.RunDouble(atkSpeed, code, [inc, more]));

        var overcap = Quantities.For("overcap_resistance", OvercapInputs, inDoubles: true);
        DamageModel.OvercapFormula = overcap is null ? null
            : (res, max, code) => Whole(Quantities.RunDouble(overcap, code, [res, max]));
        var effSupp = Quantities.For("effective_suppression_chance", LuckyChanceInputs, inDoubles: true);
        DamageModel.EffectiveSuppressionFormula = effSupp is null ? null
            : (ch, l, u, code) => Quantities.RunDouble(effSupp, code, [ch, l ? 1 : 0, u ? 1 : 0]);
        var effBlock = Quantities.For("effective_block_chance", LuckyChanceInputs, inDoubles: true);
        DamageModel.EffectiveBlockFormula = effBlock is null ? null
            : (ch, l, u, code) => Quantities.RunDouble(effBlock, code, [ch, l ? 1 : 0, u ? 1 : 0]);
        var mitBy = Quantities.For("resistance_mitigated_damage", MitigateByInputs, inDoubles: true);
        DamageModel.ResistanceMitigatedFormula = mitBy is null ? null
            : (dmg, eff, code) => Quantities.RunDouble(mitBy, code, [dmg, eff]);

        var monEva = Quantities.For("monster_base_evasion", MonsterEvasionInputs, inDoubles: true);
        MonsterCatalog.BaseEvasionFormula = monEva is null ? null
            : (b, e, pct, code) => Whole(Quantities.RunDouble(monEva, code, [b, e, pct]));
        var monArm = Quantities.For("monster_base_armour", MonsterArmourInputs, inDoubles: true);
        MonsterCatalog.BaseArmourFormula = monArm is null ? null
            : (a, pct, code) => Whole(Quantities.RunDouble(monArm, code, [a, pct]));
        var monEs = Quantities.For("monster_base_energy_shield", MonsterEsInputs, inDoubles: true);
        MonsterCatalog.BaseEnergyShieldFormula = monEs is null ? null
            : (life, ratio, pct, code) => Whole(Quantities.RunDouble(monEs, code, [life, ratio, pct]));

        // Wave 8 formulas: Rage, Charges, Recoup, Evasion clamping.
        var rageMax = Quantities.For("rage_maximum", RageMaxInputs);
        RageState.MaximumFormula = rageMax is null ? null
            : (bonus, half, code) => Whole(Quantities.Run(rageMax, code, [bonus, half ? 1 : 0]));
        var rageDelay = Quantities.For("rage_loss_delay_seconds", RageDelayInputs, inDoubles: true);
        RageState.LossDelayFormula = rageDelay is null ? null
            : (delayMs, recPct, code) => Quantities.RunDouble(rageDelay, code, [delayMs, recPct]);
        var rageLoss = Quantities.For("rage_loss_per_second", RageLossInputs, inDoubles: true);
        RageState.LossPerSecondFormula = rageLoss is null ? null
            : (lossPct, code) => Quantities.RunDouble(rageLoss, code, [lossPct]);
        var rageEff = Quantities.For("rage_effective", RageEffectiveInputs);
        RageState.EffectiveFormula = rageEff is null ? null
            : (cur, effPct, code) => Whole(Quantities.Run(rageEff, code, [cur, effPct]));
        var chargeDur = Quantities.For("charge_duration_ms", ChargeDurationInputs, inDoubles: true);
        Charges.DurationMsFormula = chargeDur is null ? null
            : (inc, more, code) => Quantities.RunDouble(chargeDur, code, [inc, more]);
        var chargeMore = Quantities.For("charge_damage_more_factor", ChargeMoreInputs, inDoubles: true);
        ChargeEffects.DamageMoreFormula = chargeMore is null ? null
            : (per, count, code) => Quantities.RunDouble(chargeMore, code, [per, count]);
        var recoupRate = Quantities.For("recoup_rate_per_second", RecoupRateInputs, inDoubles: true);
        RecoupRecovery.RatePerSecondFormula = recoupRate is null ? null
            : (amount, secs, code) => Quantities.RunDouble(recoupRate, code, [amount, secs]);
        var evadeClamp = Quantities.For("evasion_chance_clamped", EvadeClampedInputs);
        PanelStats.EvadeChanceClampedFormula = evadeClamp is null ? null
            : (baseEv, bonusEv, code) => Whole(Quantities.Run(evadeClamp, code, [baseEv, bonusEv]));

        // Wave 9 formulas: Low Life, Petrified Blood, Recipient Time, Incoming Defences, DamageStats, PanelStats, Monster Regen/Area, Soul Eater.
        var llThresh = Quantities.For("low_life_threshold_pct", LowLifeThresholdInputs);
        LowLife.ThresholdFormula = llThresh is null ? null
            : (ov, th, code) => Whole(Quantities.Run(llThresh, code, [ov, th]));
        var llMax = Quantities.For("low_life_maximum", LowLifeMaxInputs);
        PetrifiedBlood.LowLifeMaxFormula = llMax is null ? null
            : (ml, th, code) => (uint)Math.Clamp(Quantities.Run(llMax, code, [ml, th]), 0, uint.MaxValue);
        var pbCost = Quantities.For("petrified_blood_life_cost", PbLifeCostInputs, inDoubles: true);
        PetrifiedBlood.LifeCostFormula = pbCost is null ? null
            : (mc, pct, code) => Whole(Quantities.RunDouble(pbCost, code, [mc, pct]));
        var pbReq = Quantities.For("petrified_blood_reserved_total", PbRequiredInputs, inDoubles: true);
        PetrifiedBlood.RequiredFormula = pbReq is null ? null
            : (max, eff, pct, addEff, code) => Whole(Quantities.RunDouble(pbReq, code, [max, eff, pct, addEff]));
        var pbImm = Quantities.For("petrified_blood_immediate_loss", PbImmediateInputs, inDoubles: true);
        PetrifiedBlood.ImmediateLossFormula = pbImm is null ? null
            : (life, ml, loss, prev, code) => Whole(Quantities.RunDouble(pbImm, code, [life, ml, loss, prev]));
        var pbDef = Quantities.For("petrified_blood_deferred_loss", PbDeferredInputs, inDoubles: true);
        PetrifiedBlood.DeferredLossFormula = pbDef is null ? null
            : (life, ml, loss, prev, lot, imm, code) => Quantities.RunDouble(pbDef, code, [life, ml, loss, prev, lot, imm]);
        var recRate = Quantities.For("recipient_effect_time_rate", RecipientRateInputs, inDoubles: true);
        RecipientEffectTime.RateFormula = recRate is null ? null
            : (tot, code) => Quantities.RunDouble(recRate, code, [tot]);
        var retime = Quantities.For("recipient_retimed_deadline", RetimedDeadlineInputs, inDoubles: true);
        RecipientEffectTime.RetimedDeadlineFormula = retime is null ? null
            : (dl, now, prev, rate, code) => Quantities.RunDouble(retime, code, [dl, now, prev, rate]);
        var attrLess = Quantities.For("incoming_attribute_less_taken_pct", AttrLessInputs);
        IncomingResourceDefences.AttributeLessFormula = attrLess is null ? null
            : (attr, per, code) => Whole(Quantities.Run(attrLess, code, [attr, per]));
        var finalTaken = Quantities.For("incoming_final_taken_base_factor", FinalTakenBaseInputs, inDoubles: true);
        IncomingResourceDefences.FinalTakenBaseFormula = finalTaken is null ? null
            : (t, c, l, code) => Quantities.RunDouble(finalTaken, code, [t, c, l]);
        var esBypass = Quantities.For("es_bypass_damage_share", EsBypassInputs);
        IncomingResourceDefences.EsBypassFormula = esBypass is null ? null
            : (d, pct, code) => Whole(Quantities.Run(esBypass, code, [d, pct]));
        var eleMore = Quantities.For("elemental_more_factor", ElementalMoreInputs, inDoubles: true);
        DamageStats.ElementalMoreFormula = eleMore is null ? null
            : (pct, code) => Quantities.RunDouble(eleMore, code, [pct]);
        var strBonus = Quantities.For("strength_damage_bonus", StrengthBonusInputs);
        DamageStats.StrengthBonusFormula = strBonus is null ? null
            : (s, dis, code) => (double)Quantities.Run(strBonus, (decimal)code, [s, dis ? 1 : 0]);
        var atkScale = Quantities.For("attack_range_scaled_value", AttackRangeScaleInputs, inDoubles: true);
        DamageStats.AttackRangeScaleFormula = atkScale is null ? null
            : (v, inc, code) => Quantities.RunDouble(atkScale, code, [v, inc]);
        var heraldMore = Quantities.For("herald_of_the_hive_more_factor", HeraldMoreInputs, inDoubles: true);
        DamageStats.HeraldMoreFormula = heraldMore is null ? null
            : (per, cnt, code) => Quantities.RunDouble(heraldMore, code, [per, cnt]);
        var poolAdded = Quantities.For("mana_added_damage_from_pct", PoolAddedDmgInputs, inDoubles: true);
        DamageStats.PoolAddedDamageFormula = poolAdded is null ? null
            : (max, pct, code) => Quantities.RunDouble(poolAdded, code, [max, pct]);
        var projArm = Quantities.For("projectile_armour_rating", ProjArmourInputs);
        PanelStats.ProjectileArmourFormula = projArm is null ? null
            : (arm, pct, ppct, code) => Whole(Quantities.Run(projArm, code, [arm, pct, ppct]));
        var pdrEst = Quantities.For("panel_physical_reduction_estimate", PhysRedEstInputs);
        PanelStats.PhysicalReductionEstimateFormula = pdrEst is null ? null
            : (a, e, dis, code) => Whole(Quantities.Run(pdrEst, code, [a, e, dis ? 1 : 0]));
        var omniReq = Quantities.For("omniscience_attribute_requirement", OmniReqInputs);
        PanelStats.OmniscienceReqFormula = omniReq is null ? null
            : (o, p, code) => Whole(Quantities.Run(omniReq, code, [o, p]));
        var mitRnd = Quantities.For("mitigated_damage_rounded", MitigatedRoundedInputs, inDoubles: true);
        DamageModel.MitigatedRoundedFormula = mitRnd is null ? null
            : (d, r, code) => Whole(Quantities.RunDouble(mitRnd, code, [d, r]));
        var monRegen = Quantities.For("monster_life_regen_per_second", MonsterRegenInputs, inDoubles: true);
        MonsterModEffects.LifeRegenPerSecondFormula = monRegen is null ? null
            : (ml, pm, rp, code) => Quantities.RunDouble(monRegen, code, [ml, pm, rp]);
        var monArea = Quantities.For("monster_area_scale_factor", MonsterAreaInputs, inDoubles: true);
        MonsterModEffects.AreaScaleFactorFormula = monArea is null ? null
            : (ap, code) => Quantities.RunDouble(monArea, code, [ap]);
        var seDecay = Quantities.For("soul_eater_decay_lost", SoulEaterDecayInputs, inDoubles: true);
        SoulEaterState.DecayLostFormula = seDecay is null ? null
            : (idle, iv, code) => Whole(Quantities.RunDouble(seDecay, code, [idle, iv]));

        // Wave 10 formulas: DamageModel DoT/Phys/Reduce/Evade, MonsterMods (16), Rampage, WardBreak, TimedRecovery, RecoveryPool, Ailments, DamageStats, Aegis, PB Ceiling.
        var dotMit = Quantities.For("dot_mitigated_damage", DotMitigatedInputs, inDoubles: true);
        DamageModel.DotMitigatedFormula = dotMit is null ? null
            : (d, r, code) => Quantities.RunDouble(dotMit, code, [d, r]);
        var physMit = Quantities.For("physical_hit_mitigated", PhysHitMitInputs, inDoubles: true);
        DamageModel.MitigatePhysicalFormula = physMit is null ? null
            : (d, ap, ep, code) => Whole(Quantities.RunDouble(physMit, code, [d, ap, ep]));
        var addRed = Quantities.For("additional_reduction_mitigated", AddRedMitInputs, inDoubles: true);
        DamageModel.ReduceFormula = addRed is null ? null
            : (d, r, code) => Whole(Quantities.RunDouble(addRed, code, [d, r]));
        var evHit = Quantities.For("evade_chance_from_hit", EvadeHitInputs);
        DamageModel.EvadeFromHitFormula = evHit is null ? null
            : (h, code) => Whole(Quantities.Run(evHit, code, [h]));

        var mMove = Quantities.For("monster_movement_speed", MonMoveInputs, inDoubles: true);
        MonsterModEffects.MovementSpeedFormula = mMove is null ? null
            : (bs, mp, code) => Quantities.RunDouble(mMove, code, [bs, mp]);
        var mMaxR = Quantities.For("monster_max_resistance", MonMaxResInputs);
        MonsterModEffects.MaxResistanceFormula = mMaxR is null ? null
            : (ab, eb, ie, code) => Whole(Quantities.Run(mMaxR, code, [ab, eb, ie ? 1 : 0]));
        var mPdr = Quantities.For("monster_physical_reduction_capped", MonFlatPdrInputs);
        MonsterModEffects.PhysicalReductionFormula = mPdr is null ? null
            : (fp, code) => Whole(Quantities.Run(mPdr, code, [fp]));
        var mArmF = Quantities.For("monster_armour_final", MonArmourFinalInputs, inDoubles: true);
        MonsterModEffects.ArmourFinalFormula = mArmF is null ? null
            : (ba, fa, ip, code) => Whole(Quantities.RunDouble(mArmF, code, [ba, fa, ip]));
        var mEsF = Quantities.For("monster_max_energy_shield", MonMaxEsInputs, inDoubles: true);
        MonsterModEffects.MaxEnergyShieldFormula = mEsF is null ? null
            : (be, ml, ap, ip, code) => (uint)Math.Clamp(Quantities.RunDouble(mEsF, code, [be, ml, ap, ip]), 0, int.MaxValue);
        var mAccF = Quantities.For("monster_accuracy_final", MonStatIncInputs, inDoubles: true);
        MonsterModEffects.AccuracyFinalFormula = mAccF is null ? null
            : (bv, ip, code) => Whole(Quantities.RunDouble(mAccF, code, [bv, ip]));
        var mEvaF = Quantities.For("monster_evasion_final", MonStatIncInputs, inDoubles: true);
        MonsterModEffects.EvasionFinalFormula = mEvaF is null ? null
            : (bv, ip, code) => Whole(Quantities.RunDouble(mEvaF, code, [bv, ip]));
        var mCrit = Quantities.For("monster_critical_chance_permyriad", MonCritPermInputs);
        MonsterModEffects.CriticalChanceWithFormula = mCrit is null ? null
            : (bp, ip, at, ac, code) => Whole(Quantities.Run(mCrit, code, [bp, ip, at, ac ? 1 : 0]));
        var mCritM = Quantities.For("monster_crit_multiplier_on_player", MonCritMultInputs);
        MonsterModEffects.CriticalMultiplierOnPlayerFormula = mCritM is null ? null
            : (sr, code) => Whole(Quantities.Run(mCritM, code, [sr]));
        var mBlk = Quantities.For("monster_block_chance", MonBlockInputs);
        MonsterModEffects.BlockChanceFormula = mBlk is null ? null
            : (bb, sb, mb, code) => Whole(Quantities.Run(mBlk, code, [bb, sb, mb]));
        var mSBlk = Quantities.For("monster_spell_block_chance", MonSpellBlockInputs);
        MonsterModEffects.SpellBlockChanceFormula = mSBlk is null ? null
            : (bs, mb, code) => Whole(Quantities.Run(mSBlk, code, [bs, mb]));
        var mAtkS = Quantities.For("monster_attack_seconds", MonAtkSecInputs, inDoubles: true);
        MonsterModEffects.AttackSecondsFormula = mAtkS is null ? null
            : (bs, ti, sm, rs, bts, code) => Quantities.RunDouble(mAtkS, code, [bs, ti, sm, rs, bts]);
        var mAtkD = Quantities.For("monster_attack_debuffed_seconds", MonAtkDebuffInputs, inDoubles: true);
        MonsterModEffects.AttackDebuffedSecondsFormula = mAtkD is null ? null
            : (s, op, ep, code) => Quantities.RunDouble(mAtkD, code, [s, op, ep]);
        var mTkn = Quantities.For("monster_damage_taken_base_factor", MonTakenBaseInputs, inDoubles: true);
        MonsterModEffects.DamageTakenBaseFormula = mTkn is null ? null
            : (bt, ip, sl, am, sp, code) => Quantities.RunDouble(mTkn, code, [bt, ip, sl, am, sp ? 1 : 0]);
        var mDot = Quantities.For("monster_over_time_base_dps", MonDotBaseInputs, inDoubles: true);
        MonsterModEffects.OverTimeBaseFormula = mDot is null ? null
            : (ps, ti, dm, rm, mm, rmn, code) => Quantities.RunDouble(mDot, code, [ps, ti, dm, rm, mm, rmn]);
        var mXp = Quantities.For("monster_species_experience_bonus_pct", MonXpBonusInputs);
        MonsterModEffects.SpeciesXpBonusFormula = mXp is null ? null
            : (tx, ix, code) => Whole(Quantities.Run(mXp, code, [tx, ix]));

        var rDmg = Quantities.For("rampage_damage_pct", RampageStackInputs);
        RampageState.DamagePercentFormula = rDmg is null ? null
            : (s, code) => Whole(Quantities.Run(rDmg, code, [s]));
        var rMov = Quantities.For("rampage_movement_pct", RampageStackInputs);
        RampageState.MovementPercentFormula = rMov is null ? null
            : (s, code) => Whole(Quantities.Run(rMov, code, [s]));
        var rRem = Quantities.For("rampage_remaining_seconds", RampageRemInputs, inDoubles: true);
        RampageState.RemainingSecondsFormula = rRem is null ? null
            : (u, n, code) => Quantities.RunDouble(rRem, code, [u, n]);

        var wbStun = Quantities.For("ward_break_stun_recovery_per_second", WbStunRecInputs, inDoubles: true);
        WardBreakState.StunRecoveryPerSecondFormula = wbStun is null ? null
            : (ml, p, code) => Quantities.RunDouble(wbStun, code, [ml, p]);
        var wbInt = Quantities.For("ward_break_integrated_recovery", IntegratedRecInputs, inDoubles: true);
        WardBreakState.IntegratedRecoveryFormula = wbInt is null ? null
            : (n, u, la, r, code) => Quantities.RunDouble(wbInt, code, [n, u, la, r]);
        var trInt = Quantities.For("timed_recovery_integrated", IntegratedRecInputs, inDoubles: true);
        TimedLifeRecovery.IntegratedFormula = trInt is null ? null
            : (n, u, la, r, code) => Quantities.RunDouble(trInt, code, [n, u, la, r]);
        var rpClm = Quantities.For("recovery_pool_clamped_target", PoolClampInputs, inDoubles: true);
        RecoveryPool.ClampedTargetFormula = rpClm is null ? null
            : (cur, wh, mn, mx, code) => (uint)Math.Clamp(Quantities.RunDouble(rpClm, code, [cur, wh, mn, mx]), 0, uint.MaxValue);

        var sAilD = Quantities.For("self_damaging_ailment_duration_factor", SelfAilDurInputs, inDoubles: true);
        IncomingDamagingAilments.SelfDurationFormula = sAilD is null ? null
            : (inc, fp, cfp, pf, tp, code) => Quantities.RunDouble(sAilD, code, [inc, fp, cfp, pf, tp]);
        var dotErn = Quantities.For("incoming_dot_earned_damage", DotEarnedInputs, inDoubles: true);
        IncomingResourceDefences.TakenOverTimeEarnedFormula = dotErn is null ? null
            : (d, ti, rp, otf, ftp, c, code) => Quantities.RunDouble(dotErn, code, [d, ti, rp, otf, ftp, c]);
        var qrMore = Quantities.For("quill_rain_damage_more", QuillRainInputs, inDoubles: true);
        DamageStats.QuillRainMoreFormula = qrMore is null ? null
            : (mp, code) => Quantities.RunDouble(qrMore, code, [mp]);
        var esLl = Quantities.For("essence_low_life_more", EssenceLowLifeInputs, inDoubles: true);
        DamageStats.EssenceLowLifeMoreFormula = esLl is null ? null
            : (bp, ll, code) => Quantities.RunDouble(esLl, code, [bp, ll ? 1 : 0]);
        var esDot = Quantities.For("essence_dot_more", EssenceDotInputs, inDoubles: true);
        DamageStats.EssenceDotMoreFormula = esDot is null ? null
            : (dm, emf, llf, code) => Quantities.RunDouble(esDot, code, [dm, emf, llf]);
        var pAilTk = Quantities.For("player_ailment_damage_taken_factor", PlayerAilTakenInputs, inDoubles: true);
        PlayerElementalAilments.DamageTakenFactorFormula = pAilTk is null ? null
            : (sp, ip, sup, code) => Quantities.RunDouble(pAilTk, code, [sp, ip, sup ? 1 : 0]);
        var pAilAc = Quantities.For("player_ailment_action_factor", PlayerAilActInputs, inDoubles: true);
        PlayerElementalAilments.ActionFactorFormula = pAilAc is null ? null
            : (fr, ch, rev, sr, fl, cl, code) => Quantities.RunDouble(pAilAc, code, [fr, ch, rev ? 1 : 0, sr, fl, cl]);
        var aegAbs = Quantities.For("physical_aegis_absorbed_damage", AegisAbsorbInputs);
        PhysicalAegisState.AbsorbedFormula = aegAbs is null ? null
            : (cur, amt, code) => Whole(Quantities.Run(aegAbs, code, [cur, amt]));
        var pbCeil = Quantities.For("petrified_blood_recovery_ceiling_life", PbCeilLifeInputs);
        PetrifiedBlood.RecoveryCeilingLifeFormula = pbCeil is null ? null
            : (ml, cp, code) => (uint)Math.Clamp(Quantities.Run(pbCeil, code, [ml, cp]), 0, uint.MaxValue);

        // Wave 11 formulas (43 Gateway hooks + 3 ManaRecovery + 4 Wave9 = 50 new table-driven formulas -> 252 total!).
        var attrFin = Quantities.For("attribute_final_value", AttrFinalInputs);
        AttributeModifiers.FinalFormula = attrFin is null ? null
            : (fl, inc, code) => Whole(Quantities.Run(attrFin, code, [fl, inc]));
        var addLife = Quantities.For("character_additional_life_sources", AddLifeSrcInputs);
        LifeManaPoolSources.AdditionalLifeFormula = addLife is null ? null
            : (lv, pl, dx, p10d, it, p10i, p4d, p2i, code) => (long)decimal.Truncate(Quantities.Run(addLife, code, [lv, pl, dx, p10d, it, p10i, p4d, p2i]));
        var addMana = Quantities.For("character_additional_mana_sources", AddManaSrcInputs);
        LifeManaPoolSources.AdditionalManaFormula = addMana is null ? null
            : (lv, pl, it, p2i, code) => (long)decimal.Truncate(Quantities.Run(addMana, code, [lv, pl, it, p2i]));
        var strMFlat = Quantities.For("strength_mana_flat", StrManaFlatInputs);
        StrengthMana.FlatFormula = strMFlat is null ? null
            : (s, p4, code) => (long)decimal.Truncate(Quantities.Run(strMFlat, code, [s, p4]));
        var strMMax = Quantities.For("strength_mana_maximum", StrManaMaxInputs);
        StrengthMana.MaximumFormula = strMMax is null ? null
            : (fm, s, p4, ip, code) => (uint)Math.Clamp(Quantities.Run(strMMax, code, [fm, s, p4, ip]), 0, uint.MaxValue);
        var suppCh = Quantities.For("character_suppression_chance_capped", SuppChanceInputs);
        CharacterStats.SuppressionChanceFormula = suppCh is null ? null
            : (uc, cv, code) => Whole(Quantities.Run(suppCh, code, [uc, cv ? 1 : 0]));
        var splDdg = Quantities.For("character_spell_dodge_chance", SpellDodgeInputs);
        CharacterStats.SpellDodgeChanceFormula = splDdg is null ? null
            : (bd, uc, cv, code) => Whole(Quantities.Run(splDdg, code, [bd, uc, cv ? 1 : 0]));
        var suppEf = Quantities.For("character_suppression_effect", SuppEffInputs);
        CharacterStats.SuppressionEffectFormula = suppEf is null ? null
            : (b, code) => Whole(Quantities.Run(suppEf, code, [b]));
        var dexSup = Quantities.For("character_suppression_from_dex", DexSuppInputs);
        CharacterStats.DexSuppressionFormula = dexSup is null ? null
            : (bc, dx, p15, code) => Whole(Quantities.Run(dexSup, code, [bc, dx, p15]));
        var accMr = Quantities.For("character_accuracy_after_more", AccMoreInputs, inDoubles: true);
        CharacterStats.AccuracyAfterMoreFormula = accMr is null ? null
            : (ac, mp, code) => Whole(Quantities.RunDouble(accMr, code, [ac, mp]));
        var versBlk = Quantities.For("character_versatile_max_block", VersBlockInputs);
        CharacterStats.VersatileMaxBlockFormula = versBlk is null ? null
            : (mb, v, code) => Whole(Quantities.Run(versBlk, code, [mb, v ? 1 : 0]));
        var atkAcc = Quantities.For("character_attack_speed_with_accuracy", AtkSpdAccInputs);
        CharacterStats.AttackSpeedWithAccuracyFormula = atkAcc is null ? null
            : (bp, ac, p150, code) => Whole(Quantities.Run(atkAcc, code, [bp, ac, p150]));
        var wrdFin = Quantities.For("character_ward_final", WardFinalInputs);
        CharacterStats.WardFinalFormula = wrdFin is null ? null
            : (wt, mp, code) => (uint)Math.Clamp(Quantities.Run(wrdFin, code, [wt, mp]), 0, uint.MaxValue);
        var defMr = Quantities.For("character_defence_more_scaled", DefMoreInputs);
        CharacterStats.DefenceMoreFormula = defMr is null ? null
            : (v, mp, code) => Quantities.Run(defMr, code, [v, mp]);

        var lrItem = Quantities.For("life_reservation_item_amount", LifeResItemInputs, inDoubles: true);
        LifeReservation.ItemReservedFormula = lrItem is null ? null
            : (mx, ip, code) => Whole(Quantities.RunDouble(lrItem, code, [mx, ip]));
        var lrUnres = Quantities.For("life_reservation_unreserved", LifeResUnresInputs);
        LifeReservation.UnreservedFormula = lrUnres is null ? null
            : (mx, ir, sr, code) => Whole(Quantities.Run(lrUnres, code, [mx, ir, sr]));
        var lrEs = Quantities.For("life_reservation_es_bonus", LifeResEsInputs);
        LifeReservation.EnergyShieldFormula = lrEs is null ? null
            : (r, ph, code) => Whole(Quantities.Run(lrEs, code, [r, ph]));
        var chStd = Quantities.For("charge_maximum_standard", ChargeStdMaxInputs);
        ChargePanelStats.StandardMaximumFormula = chStd is null ? null
            : (bm, b, sh, am, code) => Whole(Quantities.Run(chStd, code, [bm, b, sh, am]));
        var chMir = Quantities.For("charge_maximum_mirrored", ChargeMirInputs);
        ChargePanelStats.MirroredMaximumFormula = chMir is null ? null
            : (fl, sm, code) => Whole(Quantities.Run(chMir, code, [fl ? 1 : 0, sm]));

        var auCmd = Quantities.For("aura_commander_speed", AuraScaleInputs);
        AuraCatalog.CommanderSpeedFormula = auCmd is null ? null
            : (v, ef, mp, code) => Whole(Quantities.Run(auCmd, code, [v, ef, mp]));
        var auDef = Quantities.For("aura_defence_scaled_stat", AuraScaleInputs);
        AuraCatalog.DefenceStatValueFormula = auDef is null ? null
            : (v, ef, mp, code) => Whole(Quantities.Run(auDef, code, [v, ef, mp]));
        var auGen = Quantities.For("aura_general_scaled_stat", AuraScaleInputs, inDoubles: true);
        AuraCatalog.GeneralStatValueFormula = auGen is null ? null
            : (v, ef, mp, code) => Whole(Quantities.RunDouble(auGen, code, [v, ef, mp]));

        var arcRat = Quantities.For("arcane_might_ratio_pct", ArcaneRatioInputs);
        ArcaneMight.RatioPercentFormula = arcRat is null ? null
            : (bs, f150, rt, sk, wn, ww, rl, ret, code) => Whole(Quantities.Run(arcRat, code, [bs, f150, rt, sk, wn, ww ? 1 : 0, rl, ret ? 1 : 0]));
        var arcInc = Quantities.For("arcane_might_attack_increase", ArcaneIncInputs, inDoubles: true);
        ArcaneMight.IncreaseFormula = arcInc is null ? null
            : (rt, si, sb, iw, sc, code) => Quantities.RunDouble(arcInc, code, [rt, si, sb, iw ? 1 : 0, sc ? 1 : 0]);
        var splEff = Quantities.For("attack_effectiveness_factor", SpellEffInputs, inDoubles: true);
        SpellDamage.EffectivenessFactorFormula = splEff is null ? null
            : (pm, code) => Quantities.RunDouble(splEff, code, [pm]);
        var splUse = Quantities.For("spell_damage_per_use_display", SpellUseInputs, inDoubles: true);
        SpellDamage.DisplayPerUseFormula = splUse is null ? null
            : (mn, mx, df, code) => Whole(Quantities.RunDouble(splUse, code, [mn, mx, df]));
        var splDps = Quantities.For("spell_damage_dps_display", SpellDpsInputs, inDoubles: true);
        SpellDamage.DisplayPerSecondFormula = splDps is null ? null
            : (mn, mx, df, ups, code) => Whole(Quantities.RunDouble(splDps, code, [mn, mx, df, ups]));
        var splMore = Quantities.For("spell_hit_more_factor", SpellHitMoreInputs, inDoubles: true);
        PlayerHitDamage.SpellDamageMoreFormula = splMore is null ? null
            : (am, rf, vrf, sg, pa, ll, rs, rm, il, wm, code) => Quantities.RunDouble(splMore, code, [am, rf, vrf, sg, pa ? 1 : 0, ll ? 1 : 0, rs ? 1 : 0, rm, il ? 1 : 0, wm]);
        var pcMore = Quantities.For("hit_per_count_more_factor", PerCountMoreInputs, inDoubles: true);
        PlayerHitDamage.PerCountMoreFormula = pcMore is null ? null
            : (pu, ct, code) => Quantities.RunDouble(pcMore, code, [pu, ct]);
        var rysBnd = Quantities.For("ryslatha_min_damage_scaled", RyslathaInputs, inDoubles: true);
        PlayerHitDamage.RyslathaBoundFormula = rysBnd is null ? null
            : (v, mp, code) => Quantities.RunDouble(rysBnd, code, [v, mp]);
        var supMore = Quantities.For("support_more_damage_factor", SupportMoreInputs, inDoubles: true);
        GemSupportDamage.MoreFactorFormula = supMore is null ? null
            : (v, code) => Quantities.RunDouble(supMore, code, [v]);
        var winSec = Quantities.For("damage_taken_window_seconds", WinSecInputs, inDoubles: true);
        DamageTakenWindow.SecondsFormula = winSec is null ? null
            : (fr, un, st, en, mu, code) => Quantities.RunDouble(winSec, code, [fr, un, st, en, mu]);
        var winMov = Quantities.For("damage_taken_window_moving_seconds", WinMovInputs, inDoubles: true);
        DamageTakenWindow.MovingSecondsFormula = winMov is null ? null
            : (fr, un, st, en, mu, mv, mo, code) => Quantities.RunDouble(winMov, code, [fr, un, st, en, mu, mv, mo]);

        var impCh = Quantities.For("impale_chance_capped", ImpaleChInputs);
        ImpaleStats.ChanceFormula = impCh is null ? null
            : (rc, code) => Whole(Quantities.Run(impCh, code, [rc]));
        var impHts = Quantities.For("impale_hits_total", ImpaleHitsInputs);
        ImpaleStats.HitsFormula = impHts is null ? null
            : (bh, eh, code) => Whole(Quantities.Run(impHts, code, [bh, eh]));
        var impDur = Quantities.For("impale_duration_scaled", ImpaleDurInputs, inDoubles: true);
        ImpaleStats.DurationFormula = impDur is null ? null
            : (bd, ip, code) => Quantities.RunDouble(impDur, code, [bd, ip]);
        var impRef = Quantities.For("impale_reflected_total", ImpaleRefInputs);
        ImpaleStats.ReflectedTotalFormula = impRef is null ? null
            : (d, r, code) => Whole(Quantities.Run(impRef, code, [d, r]));
        var ltDur = Quantities.For("lifetap_duration_seconds", LifetapDurInputs, inDoubles: true);
        Lifetap.DurationSecondsFormula = ltDur is null ? null
            : (ms, code) => Quantities.RunDouble(ltDur, code, [ms]);
        var ltPaid = Quantities.For("lifetap_ongoing_paid_life", LifetapPaidInputs, inDoubles: true);
        Lifetap.OngoingPaidFormula = ltPaid is null ? null
            : (lf, cr, cs, code) => (uint)Math.Clamp(Quantities.RunDouble(ltPaid, code, [lf, cr, cs]), 0, uint.MaxValue);
        var psStk = Quantities.For("incoming_poison_per_stack_bonus", PoisonStackInputs);
        IncomingAilmentEffects.PerStackBonusFormula = psStk is null ? null
            : (ps, st, cp, code) => (long)decimal.Truncate(Quantities.Run(psStk, code, [ps, st, cp]));
        var penTot = Quantities.For("penetration_target_total", PenTotalInputs);
        Penetration.TotalFormula = penTot is null ? null
            : (bl, gn, ao, ww, lp, ex, code) => Whole(Quantities.Run(penTot, code, [bl ? 1 : 0, gn, ao, ww, lp, ex]));
        var psDps = Quantities.For("poison_dps_from_per_minute", PoisonDpsMinInputs, inDoubles: true);
        MonsterPoisons.DpsFromPerMinuteFormula = psDps is null ? null
            : (pm, fs, code) => Quantities.RunDouble(psDps, code, [pm, fs]);
        var psSec = Quantities.For("poison_effective_seconds", PoisonEffSecInputs, inDoubles: true);
        MonsterPoisons.EffectiveSecondsFormula = psSec is null ? null
            : (bs, fs, dm, code) => Quantities.RunDouble(psSec, code, [bs, fs, dm]);
    }
}
