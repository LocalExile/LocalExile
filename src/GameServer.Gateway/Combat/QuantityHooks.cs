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
        AuraDistanceInputs = ["distance", "radius"], PrideMoreInputs = ["min_more", "max_more", "seconds"];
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
    }
}
