using System.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using Xunit.Abstractions;

namespace GameServer.Gateway.Tests;

public sealed class QuantityFormulaParityTests(ITestOutputHelper output)
{
    static readonly string[] NewQuantityIds =
    [
        "chill_duration_seconds", "shock_duration_seconds", "chill_shock_effect", "freeze_duration_seconds",
        "energy_shield_recharge_delay_seconds", "energy_shield_recharge_base_per_minute",
        "energy_shield_recharge_per_minute", "energy_shield_regeneration_per_minute",
        "stun_effective_damage", "stun_chance", "monster_stun_duration_seconds",
        "player_stun_duration_seconds", "player_block_recovery_seconds",
        "flask_recovery_amount", "flask_recovery_seconds",
        "experience_effective_monster_level", "experience_level_penalty", "monster_experience_from_rarity",
        "monster_base_damage", "monster_damage_+%_from_rarity", "monster_attack_speed_+%_from_rarity",
        "impale_hits_per_stack", "impale_duration_seconds", "impale_stored_damage_%", "impale_stored_damage",
        "ward_restoration_delay_seconds", "maximum_ward", "ward_bypass_damage",
        "flask_charges_per_use", "flask_max_charges", "flask_kill_charges", "flask_charge_gain_multiplier", "flask_effect_multiplier",
        "alternate_ailment_duration_seconds", "alternate_ailment_effect", "alternate_ailment_non_hit_effect",
        "accuracy_rating_final", "skill_area_radius_multiplier", "skill_area_radius_percent",
        "projectile_far_shot_multiplier", "projectile_point_blank_multiplier",
        "projectile_distance_damage_factor", "deadeye_far_shot_multiplier",
        "skill_effect_duration_seconds", "poison_base_duration_seconds", "poison_faster_multiplier",
        "cost_after_efficiency", "aura_distance_effect", "pride_physical_more",
        "ignite_base_duration_seconds", "ignite_faster_multiplier", "ignite_self_duration_multiplier",
        "ailment_faster_duration_multiplier", "bleed_base_duration_seconds", "bleed_faster_multiplier",
        "bleed_moving_multiplier", "reservation_efficiency_factor", "reservation_flat_after_efficiency",
        "reservation_required_total", "cooldown_recovery_rate", "attack_speed_combined_pct",
        "trap_base_throw_seconds", "mine_base_throw_seconds", "placed_throw_seconds",
        "totem_placement_seconds", "totem_duration_factor", "overcap_resistance",
        "effective_suppression_chance", "effective_block_chance", "resistance_mitigated_damage",
        "leech_instance_permyriad", "leech_rate_permyriad_per_minute",
        "monster_base_evasion", "monster_base_armour", "monster_base_energy_shield",
        "life_gained_on_kill", "life_%_recovered_on_kill",
        "mana_gained_on_kill", "mana_%_recovered_on_kill",
        "energy_shield_gained_on_kill", "energy_shield_%_recovered_on_kill",
        "fortification_maximum", "fortification_hit_damage_factor",
        "fortification_duration_seconds", "fortification_stack_bonus",
        "rage_maximum", "rage_loss_delay_seconds", "rage_loss_per_second", "rage_effective",
        "elusive_avoid_pct", "elusive_movement_pct",
        "blind_less_pct", "blind_applied_rating",
        "charge_duration_ms", "charge_damage_more_factor",
        "recoup_rate_per_second", "taunt_duration_seconds",
        "placed_duration_seconds", "trap_trigger_radius",
        "mana_cost_life_split_pct", "evasion_chance_clamped",
        "low_life_threshold_pct", "low_life_maximum",
        "petrified_blood_life_cost", "petrified_blood_reserved_total",
        "petrified_blood_immediate_loss", "petrified_blood_deferred_loss",
        "recipient_effect_time_rate", "recipient_retimed_deadline",
        "incoming_attribute_less_taken_pct", "incoming_final_taken_base_factor", "es_bypass_damage_share",
        "elemental_more_factor", "strength_damage_bonus", "attack_range_scaled_value",
        "herald_of_the_hive_more_factor", "mana_added_damage_from_pct",
        "projectile_armour_rating", "panel_physical_reduction_estimate", "omniscience_attribute_requirement",
        "mitigated_damage_rounded", "monster_life_regen_per_second", "monster_area_scale_factor",
        "soul_eater_decay_lost", "vaal_soul_cost_required", "vaal_soul_capacity",
        "attack_base_milliseconds", "attack_final_speed_pct", "attack_timing_seconds",
        "dot_mitigated_damage", "physical_hit_mitigated", "additional_reduction_mitigated", "evade_chance_from_hit",
        "monster_movement_speed", "monster_max_resistance", "monster_physical_reduction_capped",
        "monster_armour_final", "monster_max_energy_shield", "monster_accuracy_final", "monster_evasion_final",
        "monster_critical_chance_permyriad", "monster_crit_multiplier_on_player",
        "monster_block_chance", "monster_spell_block_chance",
        "monster_attack_seconds", "monster_attack_debuffed_seconds",
        "monster_damage_taken_base_factor", "monster_over_time_base_dps", "monster_species_experience_bonus_pct",
        "rampage_damage_pct", "rampage_movement_pct", "rampage_remaining_seconds",
        "ward_break_stun_recovery_per_second", "ward_break_integrated_recovery", "timed_recovery_integrated",
        "recovery_pool_clamped_target", "self_damaging_ailment_duration_factor", "incoming_dot_earned_damage",
        "quill_rain_damage_more", "essence_low_life_more", "essence_dot_more",
        "player_ailment_damage_taken_factor", "player_ailment_action_factor",
        "physical_aegis_absorbed_damage", "petrified_blood_recovery_ceiling_life",
        "spirit_charge_maximum", "omniscience_total_value", "omniscience_step_bonus", "hallowing_flame_added_fire_pct",
        "attribute_final_value", "character_additional_life_sources", "character_additional_mana_sources",
        "strength_mana_flat", "strength_mana_maximum",
        "character_suppression_chance_capped", "character_spell_dodge_chance",
        "character_suppression_effect", "character_suppression_from_dex",
        "character_accuracy_after_more", "character_versatile_max_block",
        "character_attack_speed_with_accuracy", "character_ward_final", "character_defence_more_scaled",
        "life_reservation_item_amount", "life_reservation_unreserved", "life_reservation_es_bonus",
        "charge_maximum_standard", "charge_maximum_mirrored",
        "aura_commander_speed", "aura_defence_scaled_stat", "aura_general_scaled_stat",
        "arcane_might_ratio_pct", "arcane_might_attack_increase",
        "attack_effectiveness_factor", "spell_damage_per_use_display", "spell_damage_dps_display",
        "spell_hit_more_factor", "hit_per_count_more_factor", "ryslatha_min_damage_scaled",
        "support_more_damage_factor", "damage_taken_window_seconds", "damage_taken_window_moving_seconds",
        "impale_chance_capped", "impale_hits_total", "impale_duration_scaled", "impale_reflected_total",
        "lifetap_duration_seconds", "lifetap_ongoing_paid_life", "incoming_poison_per_stack_bonus",
        "penetration_target_total", "poison_dps_from_per_minute", "poison_effective_seconds",
        "mana_cost_reduced_base", "mana_cost_scaled_increased", "mana_cost_final_multiplied",
        "blood_phylactery_max", "blood_phylactery_gain", "farewell_herald_reserved_more_pct",
        "unlight_silhouette_added_chaos",
    ];

    static void LoadWorldFormulas()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        Quantities.UseTable = true;
    }

    [Fact]
    public void All_new_quantity_formulas_load_and_compile()
    {
        LoadWorldFormulas();
        foreach (string id in NewQuantityIds)
        {
            Assert.True(Quantities.Active(id), $"Expected active formula for {id}");
            Assert.False(string.IsNullOrWhiteSpace(Quantities.Text(id)), $"Expected expression for {id}");
        }
        Assert.NotNull(MonsterElementalAilments.EffectivenessFormula);
        Assert.NotNull(MonsterElementalAilments.FreezeDurationFormula);
        Assert.NotNull(EnergyShield.DelayFormula);
        Assert.NotNull(EnergyShield.BaseRechargeFormula);
        Assert.NotNull(EnergyShield.RechargeFormula);
        Assert.NotNull(EnergyShield.RegenFormula);
        Assert.NotNull(PlayerHitRecovery.EffectiveDamageFormula);
        Assert.NotNull(PlayerHitRecovery.StunDurationFormula);
        Assert.NotNull(PlayerHitRecovery.BlockDurationFormula);
        Assert.NotNull(FlaskRecovery.AmountFormula);
        Assert.NotNull(FlaskRecovery.SecondsFormula);
        Assert.NotNull(Progression.EffectiveMonsterLevelFormula);
        Assert.NotNull(Progression.LevelPenaltyFormula);
        Assert.NotNull(Progression.RarityMultiplierFormula);
        Assert.NotNull(ImpaleState.StoredDamageFormula);
        Assert.NotNull(WardState.DelayFormula);
        Assert.NotNull(WardState.MaxFormula);
        Assert.NotNull(WardState.BypassFormula);
        Assert.NotNull(FlaskCharges.ChargesPerUseFormula);
        Assert.NotNull(FlaskCharges.MaxChargesFormula);
        Assert.NotNull(FlaskCharges.KillChargesFormula);
        Assert.NotNull(FlaskCharges.GainMultiplierFormula);
        Assert.NotNull(RageState.MaximumFormula);
        Assert.NotNull(RageState.LossDelayFormula);
        Assert.NotNull(RageState.LossPerSecondFormula);
        Assert.NotNull(RageState.EffectiveFormula);
        Assert.NotNull(Charges.DurationMsFormula);
        Assert.NotNull(ChargeEffects.DamageMoreFormula);
        Assert.NotNull(RecoupRecovery.RatePerSecondFormula);
        Assert.NotNull(PanelStats.EvadeChanceClampedFormula);
        Assert.NotNull(LowLife.ThresholdFormula);
        Assert.NotNull(PetrifiedBlood.LowLifeMaxFormula);
        Assert.NotNull(PetrifiedBlood.LifeCostFormula);
        Assert.NotNull(PetrifiedBlood.RequiredFormula);
        Assert.NotNull(PetrifiedBlood.ImmediateLossFormula);
        Assert.NotNull(PetrifiedBlood.DeferredLossFormula);
        Assert.NotNull(RecipientEffectTime.RateFormula);
        Assert.NotNull(RecipientEffectTime.RetimedDeadlineFormula);
        Assert.NotNull(IncomingResourceDefences.AttributeLessFormula);
        Assert.NotNull(IncomingResourceDefences.FinalTakenBaseFormula);
        Assert.NotNull(IncomingResourceDefences.EsBypassFormula);
        Assert.NotNull(DamageStats.ElementalMoreFormula);
        Assert.NotNull(DamageStats.StrengthBonusFormula);
        Assert.NotNull(DamageStats.AttackRangeScaleFormula);
        Assert.NotNull(DamageStats.HeraldMoreFormula);
        Assert.NotNull(DamageStats.PoolAddedDamageFormula);
        Assert.NotNull(PanelStats.ProjectileArmourFormula);
        Assert.NotNull(PanelStats.PhysicalReductionEstimateFormula);
        Assert.NotNull(PanelStats.OmniscienceReqFormula);
        Assert.NotNull(DamageModel.MitigatedRoundedFormula);
        Assert.NotNull(MonsterModEffects.LifeRegenPerSecondFormula);
        Assert.NotNull(MonsterModEffects.AreaScaleFactorFormula);
        Assert.NotNull(SoulEaterState.DecayLostFormula);
        Assert.NotNull(FlaskEffectScaling.MultiplierFormula);
        Assert.NotNull(AccuracyRating.CalculateFormula);
        // Wave 10 (36 Gateway/Core delegate hooks + 4 Game-module lazy hooks = 40 new table-driven formulas)
        Assert.NotNull(DamageModel.DotMitigatedFormula);
        Assert.NotNull(DamageModel.MitigatePhysicalFormula);
        Assert.NotNull(DamageModel.ReduceFormula);
        Assert.NotNull(DamageModel.EvadeFromHitFormula);
        Assert.NotNull(MonsterModEffects.MovementSpeedFormula);
        Assert.NotNull(MonsterModEffects.MaxResistanceFormula);
        Assert.NotNull(MonsterModEffects.PhysicalReductionFormula);
        Assert.NotNull(MonsterModEffects.ArmourFinalFormula);
        Assert.NotNull(MonsterModEffects.MaxEnergyShieldFormula);
        Assert.NotNull(MonsterModEffects.AccuracyFinalFormula);
        Assert.NotNull(MonsterModEffects.EvasionFinalFormula);
        Assert.NotNull(MonsterModEffects.CriticalChanceWithFormula);
        Assert.NotNull(MonsterModEffects.CriticalMultiplierOnPlayerFormula);
        Assert.NotNull(MonsterModEffects.BlockChanceFormula);
        Assert.NotNull(MonsterModEffects.SpellBlockChanceFormula);
        Assert.NotNull(MonsterModEffects.AttackSecondsFormula);
        Assert.NotNull(MonsterModEffects.AttackDebuffedSecondsFormula);
        Assert.NotNull(MonsterModEffects.DamageTakenBaseFormula);
        Assert.NotNull(MonsterModEffects.OverTimeBaseFormula);
        Assert.NotNull(MonsterModEffects.SpeciesXpBonusFormula);
        Assert.NotNull(RampageState.DamagePercentFormula);
        Assert.NotNull(RampageState.MovementPercentFormula);
        Assert.NotNull(RampageState.RemainingSecondsFormula);
        Assert.NotNull(WardBreakState.StunRecoveryPerSecondFormula);
        Assert.NotNull(WardBreakState.IntegratedRecoveryFormula);
        Assert.NotNull(TimedLifeRecovery.IntegratedFormula);
        Assert.NotNull(RecoveryPool.ClampedTargetFormula);
        Assert.NotNull(IncomingDamagingAilments.SelfDurationFormula);
        Assert.NotNull(IncomingResourceDefences.TakenOverTimeEarnedFormula);
        Assert.NotNull(DamageStats.QuillRainMoreFormula);
        Assert.NotNull(DamageStats.EssenceLowLifeMoreFormula);
        Assert.NotNull(DamageStats.EssenceDotMoreFormula);
        Assert.NotNull(PlayerElementalAilments.DamageTakenFactorFormula);
        Assert.NotNull(PlayerElementalAilments.ActionFactorFormula);
        Assert.NotNull(PhysicalAegisState.AbsorbedFormula);
        Assert.NotNull(PetrifiedBlood.RecoveryCeilingLifeFormula);
        // Wave 11 (43 Gateway hooks + 3 ManaRecovery + 4 Wave9 = 50 new table-driven formulas -> 252 total)
        Assert.NotNull(AttributeModifiers.FinalFormula);
        Assert.NotNull(LifeManaPoolSources.AdditionalLifeFormula);
        Assert.NotNull(LifeManaPoolSources.AdditionalManaFormula);
        Assert.NotNull(StrengthMana.FlatFormula);
        Assert.NotNull(StrengthMana.MaximumFormula);
        Assert.NotNull(CharacterStats.SuppressionChanceFormula);
        Assert.NotNull(CharacterStats.SpellDodgeChanceFormula);
        Assert.NotNull(CharacterStats.SuppressionEffectFormula);
        Assert.NotNull(CharacterStats.DexSuppressionFormula);
        Assert.NotNull(CharacterStats.AccuracyAfterMoreFormula);
        Assert.NotNull(CharacterStats.VersatileMaxBlockFormula);
        Assert.NotNull(CharacterStats.AttackSpeedWithAccuracyFormula);
        Assert.NotNull(CharacterStats.WardFinalFormula);
        Assert.NotNull(CharacterStats.DefenceMoreFormula);
        Assert.NotNull(LifeReservation.ItemReservedFormula);
        Assert.NotNull(LifeReservation.UnreservedFormula);
        Assert.NotNull(LifeReservation.EnergyShieldFormula);
        Assert.NotNull(ChargePanelStats.StandardMaximumFormula);
        Assert.NotNull(ChargePanelStats.MirroredMaximumFormula);
        Assert.NotNull(AuraCatalog.CommanderSpeedFormula);
        Assert.NotNull(AuraCatalog.DefenceStatValueFormula);
        Assert.NotNull(AuraCatalog.GeneralStatValueFormula);
        Assert.NotNull(ArcaneMight.RatioPercentFormula);
        Assert.NotNull(ArcaneMight.IncreaseFormula);
        Assert.NotNull(SpellDamage.EffectivenessFactorFormula);
        Assert.NotNull(SpellDamage.DisplayPerUseFormula);
        Assert.NotNull(SpellDamage.DisplayPerSecondFormula);
        Assert.NotNull(PlayerHitDamage.SpellDamageMoreFormula);
        Assert.NotNull(PlayerHitDamage.PerCountMoreFormula);
        Assert.NotNull(PlayerHitDamage.RyslathaBoundFormula);
        Assert.NotNull(GemSupportDamage.MoreFactorFormula);
        Assert.NotNull(DamageTakenWindow.SecondsFormula);
        Assert.NotNull(DamageTakenWindow.MovingSecondsFormula);
        Assert.NotNull(ImpaleStats.ChanceFormula);
        Assert.NotNull(ImpaleStats.HitsFormula);
        Assert.NotNull(ImpaleStats.DurationFormula);
        Assert.NotNull(ImpaleStats.ReflectedTotalFormula);
        Assert.NotNull(Lifetap.DurationSecondsFormula);
        Assert.NotNull(Lifetap.OngoingPaidFormula);
        Assert.NotNull(IncomingAilmentEffects.PerStackBonusFormula);
        Assert.NotNull(Penetration.TotalFormula);
        Assert.NotNull(MonsterPoisons.DpsFromPerMinuteFormula);
        Assert.NotNull(MonsterPoisons.EffectiveSecondsFormula);
    }

    [Fact]
    public void Non_damaging_ailment_formulas_match_code_on_one_million_cases()
    {
        LoadWorldFormulas();
        const int cases = 1_000_000;
        var rng = new Random(101);
        var damages = new double[cases];
        var thresholds = new double[cases];
        var mods = new double[cases];
        var caps = new int[cases];
        var mins = new int[cases];
        for (int i = 0; i < cases; i++)
        {
            damages[i] = i % 25 == 0 ? 0 : rng.NextDouble() * 50_000;
            thresholds[i] = i % 40 == 0 ? 0 : 1 + rng.NextDouble() * 100_000;
            mods[i] = rng.NextDouble() * 3.5;
            caps[i] = rng.Next(0, 2) == 0 ? 30 : 50 + rng.Next(0, 56);
            mins[i] = i % 5 == 0 ? rng.Next(0, 25) : 0;
        }

        var codeEffects = new int[cases];
        var codeFreezes = new double[cases];
        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            codeEffects[i] = MonsterElementalAilments.Effectiveness(damages[i], thresholds[i], mods[i], caps[i], mins[i]);
            codeFreezes[i] = MonsterElementalAilments.FreezeBaseDuration(damages[i], thresholds[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            int actualEffect = MonsterElementalAilments.Effectiveness(damages[i], thresholds[i], mods[i], caps[i], mins[i]);
            double actualFreeze = MonsterElementalAilments.FreezeBaseDuration(damages[i], thresholds[i]);
            if (actualEffect != codeEffects[i])
                Assert.Fail($"chill_shock_effect mismatch at {i}: code={codeEffects[i]} table={actualEffect}");
            if (actualFreeze != codeFreezes[i])
                Assert.Fail($"freeze_duration_seconds mismatch at {i}: code={codeFreezes[i]} table={actualFreeze}");
        }
        swTable.Stop();
        output.WriteLine($"Ailments ({cases:N0} cases x2): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Energy_shield_recharge_and_regen_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(202);
        var maxes = new uint[cases];
        var stats = new int[cases][];
        for (int i = 0; i < cases; i++)
        {
            maxes[i] = (uint)rng.Next(0, 30_000);
            stats[i] =
            [
                rng.Next(-120, 250), // delay-%
                rng.Next(-120, 300), // recharge rate+%
                rng.Next(-120, 200), // recovery rate+%
                rng.Next(0, 5) == 0 ? 1 : 0, // wicked ward
                rng.Next(0, 5) == 0 ? 1 : 0, // eldritch battery
                rng.Next(0, 10) == 0 ? 1 : 0, // blocked
                rng.Next(0, 6000), // flat/min
                rng.Next(0, 300), // flat/sec
                rng.Next(0, 1500), // pct/min
                rng.Next(-120, 250), // regen rate+%
            ];
        }

        double[] dCode = new double[cases], bCode = new double[cases], rCode = new double[cases], gCode = new double[cases];
        Func<uint, int> MakeGet(int[] s) => key => key switch
        {
            Stat.EnergyShieldDelayMinusPct => s[0],
            Stat.EnergyShieldRechargeRatePlusPct => s[1],
            Stat.EnergyShieldRecoveryRatePlusPct => s[2],
            Stat.KeystoneWickedWard => s[3],
            Stat.KeystoneEldritchBattery => s[4],
            Stat.KeystoneGhostReaver => s[5],
            Stat.BaseEnergyShieldRegenerationRatePerMinute => s[6],
            Stat.EnergyShieldRegenerationRatePerSecond => s[7],
            Stat.BaseEnergyShieldRegenerationRatePerMinutePct => s[8],
            Stat.EnergyShieldRegenerationRatePlusPct => s[9],
            _ => 0,
        };

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var get = MakeGet(stats[i]);
            dCode[i] = EnergyShield.Delay(get);
            bCode[i] = EnergyShield.BaseRechargePerMinute(maxes[i], get);
            rCode[i] = EnergyShield.RechargePerMinute(maxes[i], get);
            gCode[i] = EnergyShield.RegenPerMinute(maxes[i], get);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var get = MakeGet(stats[i]);
            Assert.Equal(dCode[i], EnergyShield.Delay(get));
            Assert.Equal(bCode[i], EnergyShield.BaseRechargePerMinute(maxes[i], get));
            Assert.Equal(rCode[i], EnergyShield.RechargePerMinute(maxes[i], get));
            Assert.Equal(gCode[i], EnergyShield.RegenPerMinute(maxes[i], get));
        }
        swTable.Stop();
        output.WriteLine($"EnergyShield ({cases:N0} cases x4): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Stun_formulas_match_code_on_one_million_hit_cases_and_200k_recovery_cases()
    {
        LoadWorldFormulas();
        const int hitCases = 1_000_000;
        var rng = new Random(303);
        var damages = new double[hitCases];
        var physShares = new double[hitCases];
        var melees = new bool[hitCases];
        var thresholds = new double[hitCases];
        var reductions = new int[hitCases];
        var guaranteeds = new bool[hitCases];
        for (int i = 0; i < hitCases; i++)
        {
            damages[i] = i % 30 == 0 ? 0 : rng.NextDouble() * 50_000;
            physShares[i] = rng.NextDouble();
            melees[i] = rng.Next(0, 2) == 0;
            thresholds[i] = 1 + rng.NextDouble() * 100_000;
            reductions[i] = rng.Next(-50, 180);
            guaranteeds[i] = i % 20 == 0;
        }

        var codeDmg = new double[hitCases];
        var codeChance = new double[hitCases];
        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < hitCases; i++)
        {
            codeDmg[i] = HitReaction.StunningDamage(damages[i], physShares[i], melees[i]);
            codeChance[i] = HitReaction.Chance(new StunHit(codeDmg[i], reductions[i], Guaranteed: guaranteeds[i]), thresholds[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < hitCases; i++)
        {
            double actualDmg = HitReaction.StunningDamage(damages[i], physShares[i], melees[i]);
            double actualChance = HitReaction.Chance(new StunHit(actualDmg, reductions[i], Guaranteed: guaranteeds[i]), thresholds[i]);
            if (actualDmg != codeDmg[i])
                Assert.Fail($"stun_effective_damage mismatch at {i}: code={codeDmg[i]} table={actualDmg}");
            if (actualChance != codeChance[i])
                Assert.Fail($"stun_chance mismatch at {i}: code={codeChance[i]} table={actualChance}");
        }
        swTable.Stop();
        output.WriteLine($"Monster stun ({hitCases:N0} cases x2): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");

        // Player stun & block duration + chance (200k cases)
        const int recCases = 200_000;
        var durIncs = new int[recCases];
        var recIncs = new int[recCases];
        var speeds = new double[recCases];
        var pMelees = new bool[recCases];
        for (int i = 0; i < recCases; i++)
        {
            durIncs[i] = rng.Next(-120, 300);
            recIncs[i] = rng.Next(-120, 300);
            speeds[i] = i % 50 == 0 ? 0 : 0.25 + rng.NextDouble() * 2.5;
            pMelees[i] = rng.Next(0, 2) == 0;
        }
        var pStunCode = new float[recCases];
        var pBlockCode = new float[recCases];
        var pChanceCode = new double[recCases];
        Quantities.UseTable = false;
        for (int i = 0; i < recCases; i++)
        {
            int d = durIncs[i], r = recIncs[i];
            Func<uint, int> get = k => k switch
            {
                Stat.StunDurationOnSelfPlusPct => d,
                Stat.StunRecoveryPlusPct => r,
                Stat.VirtualBlockRecoveryPlusPct => r,
                Stat.StunThresholdPlusPct => d,
                _ => 0,
            };
            pStunCode[i] = PlayerHitRecovery.Duration(get, speeds[i], pMelees[i]);
            pBlockCode[i] = PlayerHitRecovery.BlockDuration(get, speeds[i]);
            pChanceCode[i] = PlayerHitRecovery.Chance((int)(damages[i] % 5000), 4000, get,
                new PlayerHitRecovery.HitContext(pMelees[i], physShares[i]));
        }
        Quantities.UseTable = true;
        for (int i = 0; i < recCases; i++)
        {
            int d = durIncs[i], r = recIncs[i];
            Func<uint, int> get = k => k switch
            {
                Stat.StunDurationOnSelfPlusPct => d,
                Stat.StunRecoveryPlusPct => r,
                Stat.VirtualBlockRecoveryPlusPct => r,
                Stat.StunThresholdPlusPct => d,
                _ => 0,
            };
            Assert.Equal(pStunCode[i], PlayerHitRecovery.Duration(get, speeds[i], pMelees[i]));
            Assert.Equal(pBlockCode[i], PlayerHitRecovery.BlockDuration(get, speeds[i]));
            Assert.Equal(pChanceCode[i], PlayerHitRecovery.Chance((int)(damages[i] % 5000), 4000, get,
                new PlayerHitRecovery.HitContext(pMelees[i], physShares[i])));
        }
    }

    [Fact]
    public void Flask_recovery_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(404);
        var flasks = new Flasks.Flask[cases];
        var items = new Item[cases];
        var locals = new Dictionary<uint, int>[cases];
        var charStats = new int[cases][];
        var lives = new uint[cases];
        for (int i = 0; i < cases; i++)
        {
            flasks[i] = new Flasks.Flask(rng.Next(0, 3000), rng.Next(0, 1500), 1 + rng.NextDouble() * 8, 10, 30);
            items[i] = new Item(1, [], 0) { Quality = (byte)rng.Next(0, 31) };
            locals[i] = new Dictionary<uint, int>
            {
                [Stat.LocalFlaskAmountToRecoverPlusPct] = rng.Next(-50, 120),
                [Stat.LocalFlaskLifeToRecoverPlusPct] = rng.Next(-30, 80),
                [Stat.LocalFlaskManaToRecoverPlusPct] = rng.Next(-30, 80),
                [Stat.LocalFlaskDurationPlusPct] = rng.Next(-50, 100),
                [Stat.LocalFlaskRecoverySpeedPlusPct] = rng.Next(-40, 100),
                [Stat.LocalFlaskEffectPlusPct] = rng.Next(-30, 70),
                [Stat.LocalFlaskRecoveryAmountPctToRecoverInstantly] = i % 4 == 0 ? 50 : 0,
                [Stat.LocalFlaskRecoversInstantly] = i % 15 == 0 ? 1 : 0,
                [Stat.LocalFlaskAmountToRecoverPlusPctWhenOnLowLife] = i % 3 == 0 ? 135 : 0,
            };
            charStats[i] =
            [
                rng.Next(-30, 150), rng.Next(-30, 150), rng.Next(-30, 100),
                rng.Next(-30, 150), rng.Next(-30, 150), rng.Next(-30, 150),
                rng.Next(-30, 100), rng.Next(-30, 100),
            ];
            lives[i] = (uint)rng.Next(1, 4001);
        }

        Func<uint, int> MakeChar(int[] s) => k => k switch
        {
            Stat.FlaskLifeToRecoverPlusPct => s[0],
            Stat.FlaskManaToRecoverPlusPct => s[1],
            Stat.FlaskLifeAndManaToRecoverPlusPct => s[2],
            Stat.FlaskRecoverySpeedPlusPct => s[3],
            Stat.FlaskLifeRecoveryRatePlusPct => s[4],
            Stat.FlaskManaRecoveryRatePlusPct => s[5],
            Stat.FlaskDurationPlusPct => s[6],
            Stat.FlaskEffectPlusPct => s[7],
            _ => 0,
        };

        var expected = new FlaskRecovery.Use[cases];
        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
            expected[i] = FlaskRecovery.For(flasks[i], items[i], locals[i], MakeChar(charStats[i]), lives[i], 4000);
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var actual = FlaskRecovery.For(flasks[i], items[i], locals[i], MakeChar(charStats[i]), lives[i], 4000);
            Assert.Equal(expected[i], actual);
        }
        swTable.Stop();
        output.WriteLine($"FlaskRecovery ({cases:N0} cases): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Experience_and_monster_damage_formulas_match_code_across_all_levels_and_rarities()
    {
        LoadWorldFormulas();
        var rarities = new[] { MonsterRarity.Normal, MonsterRarity.Magic, MonsterRarity.Rare, MonsterRarity.Unique };

        // All 100 x 100 player/monster levels x 4 rarities
        var xpCode = new uint[100 * 100 * 4];
        var penCode = new double[100 * 100];
        var effCode = new double[100];
        Quantities.UseTable = false;
        for (int m = 1; m <= 100; m++) effCode[m - 1] = Progression.EffectiveMonsterLevel(m);
        int idx = 0;
        for (int p = 1; p <= 100; p++)
        for (int m = 1; m <= 100; m++)
        {
            penCode[(p - 1) * 100 + (m - 1)] = Progression.LevelPenalty(p, m);
            foreach (var r in rarities)
                xpCode[idx++] = Progression.MonsterExperience(1000 + m * 50, 125, r, p, m);
        }

        Quantities.UseTable = true;
        for (int m = 1; m <= 100; m++) Assert.Equal(effCode[m - 1], Progression.EffectiveMonsterLevel(m));
        idx = 0;
        for (int p = 1; p <= 100; p++)
        for (int m = 1; m <= 100; m++)
        {
            Assert.Equal(penCode[(p - 1) * 100 + (m - 1)], Progression.LevelPenalty(p, m));
            foreach (var r in rarities)
                Assert.Equal(xpCode[idx++], Progression.MonsterExperience(1000 + m * 50, 125, r, p, m));
        }

        // Monster rarity attack factors
        var rarityCode = new (double, double)[rarities.Length];
        Quantities.UseTable = false;
        for (int i = 0; i < rarities.Length; i++) rarityCode[i] = MonsterCatalog.RarityAttack(rarities[i]);
        Quantities.UseTable = true;
        for (int i = 0; i < rarities.Length; i++) Assert.Equal(rarityCode[i], MonsterCatalog.RarityAttack(rarities[i]));

        // monster_base_damage & monster_stun_duration_seconds direct parity (200k random cases each)
        var rng = new Random(505);
        var dmgFormula = Quantities.For("monster_base_damage", ["column", "multiplier", "attack_ms", "ignores_attack_speed", "level"], inDoubles: true);
        Assert.NotNull(dmgFormula);
        var stunDurFormula = Quantities.For("monster_stun_duration_seconds", ["base_seconds", "duration_increased", "final_duration_pct", "melee", "target_recovery"], inDoubles: true);
        Assert.NotNull(stunDurFormula);
        for (int i = 0; i < 200_000; i++)
        {
            double col = 1 + rng.NextDouble() * 2000;
            int mult = rng.Next(20, 400);
            int atkMs = rng.Next(500, 3000);
            bool ign = rng.Next(0, 4) == 0;
            int lvl = rng.Next(1, 101);
            double codeDmg = col * mult / 100.0 * (ign ? 1 : atkMs / 1000.0);
            Assert.Equal(codeDmg, Quantities.RunDouble(dmgFormula, codeDmg, [col, mult, atkMs, ign ? 1 : 0, lvl]));

            double baseSec = i % 3 == 0 ? 0 : 0.2 + rng.NextDouble();
            int durInc = rng.Next(-120, 300);
            int finalPct = rng.Next(-120, 200);
            bool melee = rng.Next(0, 2) == 0;
            int targetRec = rng.Next(-120, 300);
            double codeDur = (baseSec > 0 ? baseSec : 0.35)
                * Math.Max(0, 1 + durInc / 100.0)
                * Math.Max(0, 1 + finalPct / 100.0)
                * (melee ? 1.5 : 1) / Math.Max(0.01, 1 + targetRec / 100.0);
            Assert.Equal(codeDur, Quantities.RunDouble(stunDurFormula, codeDur, [baseSec, durInc, finalPct, melee ? 1 : 0, targetRec]));
        }

        // Live formula override & broken-formula fallback
        try
        {
            Quantities.Set("chill_shock_effect", "42");
            Assert.Equal(42, MonsterElementalAilments.Effectiveness(10, 1000, 1, 50));
            Quantities.Set("chill_shock_effect", "invalid + + syntax");
            Assert.Equal(37, MonsterElementalAilments.Effectiveness(500, 1000, 1, 50));
        }
        finally
        {
            Quantities.Set("chill_shock_effect", null);
        }
    }

    [Fact]
    public void Impale_ward_flask_charges_alternate_ailments_accuracy_and_area_match_code()
    {
        LoadWorldFormulas();
        var rng = new Random(606);

        // 1. Alternate ailments (1,000,000 cases)
        const int altCases = 1_000_000;
        var altKinds = new int[altCases];
        var altDmg = new double[altCases];
        var altThr = new double[altCases];
        var altMod = new double[altCases];
        for (int i = 0; i < altCases; i++)
        {
            altKinds[i] = i % 3;
            altDmg[i] = i % 25 == 0 ? 0 : rng.NextDouble() * 50_000;
            altThr[i] = i % 40 == 0 ? 0 : 1 + rng.NextDouble() * 100_000;
            altMod[i] = rng.NextDouble() * 3.5;
        }
        var altCode = new int[altCases];
        Quantities.UseTable = false;
        var swAltCode = Stopwatch.StartNew();
        for (int i = 0; i < altCases; i++)
            altCode[i] = Game.AlternateMagnitude(Game.AlternateAilments[altKinds[i]], altDmg[i], altThr[i], altMod[i]);
        swAltCode.Stop();

        Quantities.UseTable = true;
        var swAltTable = Stopwatch.StartNew();
        for (int i = 0; i < altCases; i++)
        {
            int actual = Game.AlternateMagnitude(Game.AlternateAilments[altKinds[i]], altDmg[i], altThr[i], altMod[i]);
            if (actual != altCode[i]) Assert.Fail($"alternate_ailment_effect mismatch at {i}: code={altCode[i]} table={actual}");
        }
        swAltTable.Stop();
        output.WriteLine($"AlternateAilments ({altCases:N0} cases): code={swAltCode.ElapsedMilliseconds}ms, table={swAltTable.ElapsedMilliseconds}ms");

        // 2. Impale, Ward, FlaskCharges, FlaskEffectScaling, AccuracyRating, SkillArea (200,000 cases each)
        const int cases = 200_000;
        var phys = new double[cases];
        var effPct = new int[cases];
        var wardFlat = new decimal[cases];
        var wardInc = new int[cases];
        var wardEq = new decimal[cases];
        var wardEqInc = new int[cases];
        var wardMore = new decimal[cases];
        var wardDelayOv = new int[cases];
        var wardRecInc = new int[cases];
        var wardHit = new int[cases];
        var wardBypassPct = new int[cases];
        var accBasis = new long[cases];
        var accInc = new long[cases];
        var areaInc = new int[cases];
        var areaRadFinal = new int[cases];
        var flBaseUsed = new int[cases];
        var flBaseMax = new int[cases];
        var flLocUsed = new int[cases];
        var flCharUsed = new int[cases];
        var flLocExtra = new int[cases];
        var flCharGain = new int[cases];
        var flLocAdd = new int[cases];
        var flEffGlob = new int[cases];
        var flEffLoc = new int[cases];
        for (int i = 0; i < cases; i++)
        {
            phys[i] = rng.NextDouble() * 50_000;
            effPct[i] = rng.Next(-120, 350);
            wardFlat[i] = rng.Next(0, 5000);
            wardInc[i] = rng.Next(-120, 400);
            wardEq[i] = rng.Next(0, 4000);
            wardEqInc[i] = rng.Next(-120, 400);
            wardMore[i] = rng.Next(-120, 200);
            wardDelayOv[i] = i % 4 == 0 ? rng.Next(500, 6000) : 0;
            wardRecInc[i] = rng.Next(-120, 300);
            wardHit[i] = rng.Next(0, 10_000);
            wardBypassPct[i] = rng.Next(-10, 110);
            accBasis[i] = rng.Next(-50, 20_000);
            accInc[i] = rng.Next(-120, 500);
            areaInc[i] = rng.Next(-120, 500);
            areaRadFinal[i] = rng.Next(-120, 200);
            flBaseUsed[i] = rng.Next(5, 60);
            flBaseMax[i] = rng.Next(20, 100);
            flLocUsed[i] = rng.Next(-50, 100);
            flCharUsed[i] = rng.Next(-50, 100);
            flLocExtra[i] = rng.Next(-10, 50);
            flCharGain[i] = rng.Next(-120, 250);
            flLocAdd[i] = rng.Next(-120, 200);
            flEffGlob[i] = rng.Next(-120, 250);
            flEffLoc[i] = rng.Next(-50, 100);
        }

        var impCode = new double[cases];
        var wMaxCode = new uint[cases];
        var wDelCode = new double[cases];
        var wDmgCode = new int[cases];
        var aCode = new int[cases];
        var areaMultCode = new double[cases];
        var areaPctCode = new int[cases];
        var flUsedCode = new int[cases];
        var flMaxCode = new int[cases];
        var flGainCode = new double[cases];
        var flEffCode = new double[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var imp = new ImpaleState();
            imp.Apply(phys[i], 0, effPct[i]);
            impCode[i] = imp.Bonus;

            wMaxCode[i] = WardState.Max(wardFlat[i], wardInc[i], wardEq[i], wardEqInc[i], wardMore[i]);
            int ov = wardDelayOv[i], wr = wardRecInc[i], wb = wardBypassPct[i];
            Func<uint, int> wGet = k => k switch
            {
                Stat.BaseWardDelayOverride => ov,
                Stat.WardDelayRecoveryPlusPct => wr,
                Stat.BaseDamageBypassWardPct => wb,
                _ => 0,
            };
            wDelCode[i] = WardState.Delay(wGet);
            var ws = new WardState();
            ws.SetMaximum(1000);
            wDmgCode[i] = ws.Damage(wardHit[i], 0, wGet);

            aCode[i] = AccuracyRating.Calculate(accBasis[i], accInc[i]);
            areaMultCode[i] = SkillArea.RadiusMultiplier(areaInc[i]);
            int ai = areaInc[i], ar = areaRadFinal[i];
            areaPctCode[i] = SkillArea.RadiusPercent(k => k switch
            {
                Stat.SkillAreaOfEffectPlusPct => ai,
                Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal => ar,
                _ => 0,
            }, spell: false);

            var loc = new Dictionary<uint, int>
            {
                [Stat.LocalChargesUsedPlusPct] = flLocUsed[i],
                [Stat.LocalExtraMaxCharges] = flLocExtra[i],
                [Stat.LocalChargesAddedPlusPct] = flLocAdd[i],
            };
            int cu = flCharUsed[i], cg = flCharGain[i], fe = flEffGlob[i];
            Func<uint, int> fGet = k => k switch
            {
                Stat.FlaskChargesUsedPlusPct => cu,
                Stat.FlaskChargesGainedPlusPct => cg,
                Stat.FlaskEffectPlusPct => fe,
                _ => 0,
            };
            var fl = FlaskCharges.Of(new Flasks.Flask(100, 0, 4, flBaseUsed[i], flBaseMax[i]), loc, fGet);
            flUsedCode[i] = fl.ChargesPerUse;
            flMaxCode[i] = fl.MaxCharges;
            flGainCode[i] = FlaskCharges.GainMultiplier(loc, fGet, 10);
            flEffCode[i] = FlaskEffectScaling.Multiplier(fGet, 50, flEffLoc[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            var imp = new ImpaleState();
            imp.Apply(phys[i], 0, effPct[i]);
            Assert.Equal(impCode[i], imp.Bonus);

            Assert.Equal(wMaxCode[i], WardState.Max(wardFlat[i], wardInc[i], wardEq[i], wardEqInc[i], wardMore[i]));
            int ov = wardDelayOv[i], wr = wardRecInc[i], wb = wardBypassPct[i];
            Func<uint, int> wGet = k => k switch
            {
                Stat.BaseWardDelayOverride => ov,
                Stat.WardDelayRecoveryPlusPct => wr,
                Stat.BaseDamageBypassWardPct => wb,
                _ => 0,
            };
            Assert.Equal(wDelCode[i], WardState.Delay(wGet));
            var ws = new WardState();
            ws.SetMaximum(1000);
            Assert.Equal(wDmgCode[i], ws.Damage(wardHit[i], 0, wGet));

            Assert.Equal(aCode[i], AccuracyRating.Calculate(accBasis[i], accInc[i]));
            Assert.Equal(areaMultCode[i], SkillArea.RadiusMultiplier(areaInc[i]));
            int ai = areaInc[i], ar = areaRadFinal[i];
            Assert.Equal(areaPctCode[i], SkillArea.RadiusPercent(k => k switch
            {
                Stat.SkillAreaOfEffectPlusPct => ai,
                Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal => ar,
                _ => 0,
            }, spell: false));

            var loc = new Dictionary<uint, int>
            {
                [Stat.LocalChargesUsedPlusPct] = flLocUsed[i],
                [Stat.LocalExtraMaxCharges] = flLocExtra[i],
                [Stat.LocalChargesAddedPlusPct] = flLocAdd[i],
            };
            int cu = flCharUsed[i], cg = flCharGain[i], fe = flEffGlob[i];
            Func<uint, int> fGet = k => k switch
            {
                Stat.FlaskChargesUsedPlusPct => cu,
                Stat.FlaskChargesGainedPlusPct => cg,
                Stat.FlaskEffectPlusPct => fe,
                _ => 0,
            };
            var fl = FlaskCharges.Of(new Flasks.Flask(100, 0, 4, flBaseUsed[i], flBaseMax[i]), loc, fGet);
            Assert.Equal(flUsedCode[i], fl.ChargesPerUse);
            Assert.Equal(flMaxCode[i], fl.MaxCharges);
            Assert.Equal(flGainCode[i], FlaskCharges.GainMultiplier(loc, fGet, 10));
            Assert.Equal(flEffCode[i], FlaskEffectScaling.Multiplier(fGet, 50, flEffLoc[i]));
        }
        swTable.Stop();
        output.WriteLine($"Batch 4 combined ({cases:N0} cases x11): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_5_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        Assert.NotNull(MonsterPoisons.BaseSecondsFormula);
        Assert.NotNull(MonsterPoisons.FasterFormula);
        Assert.NotNull(AuraCatalog.DistanceEffectFormula);
        Assert.NotNull(AuraCatalog.PridePhysicalMoreFormula);

        const int cases = 200_000;
        var rng = new Random(505);
        var dist = new double[cases];
        var closePct = new int[cases];
        var farPct = new int[cases];
        var durMs = new int[cases];
        var durInc = new int[cases];
        var durMore = new int[cases];
        var poisInc = new int[cases];
        var poisFast = new int[cases];
        var costScaled = new decimal[cases];
        var costEff = new long[cases];
        var auraRad = new double[cases];
        var prideMin = new int[cases];
        var prideMax = new int[cases];
        var prideSec = new double[cases];

        for (int i = 0; i < cases; i++)
        {
            dist[i] = i % 20 == 0 ? rng.Next(0, 140) : rng.NextDouble() * 140;
            closePct[i] = i % 5 == 0 ? 0 : rng.Next(-40, 120);
            farPct[i] = i % 5 == 0 ? 0 : rng.Next(-40, 120);
            durMs[i] = rng.Next(0, 15_000);
            durInc[i] = rng.Next(-120, 300);
            durMore[i] = rng.Next(-60, 100);
            poisInc[i] = rng.Next(-120, 300);
            poisFast[i] = rng.Next(-120, 250);
            costScaled[i] = rng.Next(0, 500);
            costEff[i] = i % 15 == 0 ? -100 : rng.Next(-150, 250);
            auraRad[i] = i % 30 == 0 ? 0 : 10 + rng.NextDouble() * 80;
            prideMin[i] = rng.Next(10, 25);
            prideMax[i] = prideMin[i] + rng.Next(0, 30);
            prideSec[i] = rng.NextDouble() * 6.0;
        }

        var fsCode = new double[cases];
        var pbCode = new double[cases];
        var pdCode = new double[cases];
        var dfCode = new double[cases];
        var sdCode = new double[cases];
        var poDurCode = new double[cases];
        var poFastCode = new double[cases];
        var ceCode = new decimal[cases];
        var adCode = new double[cases];
        var prCode = new double[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            fsCode[i] = WardBreakEffects.FarShot(dist[i]);
            pbCode[i] = WardBreakEffects.PointBlank(dist[i]);
            pdCode[i] = Game.ProjectileDistanceDamageFactor(dist[i], closePct[i], farPct[i]);
            dfCode[i] = Game.DeadeyeFarShotMultiplier(dist[i], farPct[i]);
            int di = durInc[i], dm = durMore[i];
            sdCode[i] = SkillDurationModifiers.Seconds(durMs[i],
                k => k == Stat.SkillEffectDurationPlusPct ? di : 0,
                k => k == Stat.SupportMoreDurationSkillEffectDurationPlusPctFinal ? dm : 0,
                SkillDurationModifiers.Kinds.None);
            int pi = poisInc[i], pf = poisFast[i];
            poDurCode[i] = MonsterPoisons.BaseSeconds(k => k == Stat.PoisonDurationPlusPct ? pi : 0);
            poFastCode[i] = MonsterPoisons.Faster(k => k == Stat.FasterPoisonPct ? pf : 0);
            ceCode[i] = ManaRecoveryRules.ApplyCostEfficiency(costScaled[i], costEff[i]);
            adCode[i] = AuraCatalog.DistanceEffect(dist[i], auraRad[i]);
            prCode[i] = AuraCatalog.PridePhysicalMore(prideMin[i], prideMax[i], prideSec[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(fsCode[i], WardBreakEffects.FarShot(dist[i]), 12);
            Assert.Equal(pbCode[i], WardBreakEffects.PointBlank(dist[i]), 12);
            Assert.Equal(pdCode[i], Game.ProjectileDistanceDamageFactor(dist[i], closePct[i], farPct[i]), 12);
            Assert.Equal(dfCode[i], Game.DeadeyeFarShotMultiplier(dist[i], farPct[i]), 12);
            int di = durInc[i], dm = durMore[i];
            Assert.Equal(sdCode[i], SkillDurationModifiers.Seconds(durMs[i],
                k => k == Stat.SkillEffectDurationPlusPct ? di : 0,
                k => k == Stat.SupportMoreDurationSkillEffectDurationPlusPctFinal ? dm : 0,
                SkillDurationModifiers.Kinds.None), 12);
            int pi = poisInc[i], pf = poisFast[i];
            Assert.Equal(poDurCode[i], MonsterPoisons.BaseSeconds(k => k == Stat.PoisonDurationPlusPct ? pi : 0), 12);
            Assert.Equal(poFastCode[i], MonsterPoisons.Faster(k => k == Stat.FasterPoisonPct ? pf : 0), 12);
            Assert.Equal(ceCode[i], ManaRecoveryRules.ApplyCostEfficiency(costScaled[i], costEff[i]));
            Assert.Equal(adCode[i], AuraCatalog.DistanceEffect(dist[i], auraRad[i]), 12);
            Assert.Equal(prCode[i], AuraCatalog.PridePhysicalMore(prideMin[i], prideMax[i], prideSec[i]), 12);
        }
        swTable.Stop();
        output.WriteLine($"Batch 5 combined ({cases:N0} cases x10): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_6_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(808);

        var baseSec = new double[cases];
        var incPct = new int[cases];
        var fastPct = new int[cases];
        var selfMinus = new int[cases];
        var sadismMore = new int[cases];
        var fixRes = new bool[cases];
        var globEff = new int[cases];
        var skillEff = new int[cases];
        var flatRes = new int[cases];
        var maxPool = new uint[cases];
        var pctRes = new int[cases];
        var cdPct = new int[cases];
        var atkInc = new int[cases];
        var atkMore = new int[cases];
        var throwSpd = new double[cases];
        var totemSpd = new int[cases];
        var actFactor = new double[cases];
        var resist = new int[cases];
        var maxResist = new int[cases];
        var chance = new int[cases];
        var lucky = new bool[cases];
        var unlucky = new bool[cases];
        var dmg = new double[cases];
        var effRes = new int[cases];
        var leechBase = new int[cases];
        var leechInc = new int[cases];
        var monEvaBase = new int[cases];
        var monEvaEvasive = new int[cases];
        var monPct = new int[cases];
        var monArm = new int[cases];
        var monLife = new long[cases];

        for (int i = 0; i < cases; i++)
        {
            baseSec[i] = 0.3 + rng.NextDouble() * 8;
            incPct[i] = rng.Next(-130, 300);
            fastPct[i] = rng.Next(-130, 300);
            selfMinus[i] = rng.Next(-50, 150);
            sadismMore[i] = rng.Next(-120, 150);
            fixRes[i] = rng.Next(0, 5) == 0;
            globEff[i] = rng.Next(-80, 150);
            skillEff[i] = rng.Next(-80, 150);
            flatRes[i] = rng.Next(0, 500);
            maxPool[i] = (uint)rng.Next(50, 15_000);
            pctRes[i] = rng.Next(0, 5000);
            cdPct[i] = rng.Next(-120, 300);
            atkInc[i] = rng.Next(-120, 400);
            atkMore[i] = rng.Next(-90, 200);
            throwSpd[i] = rng.NextDouble() * 5;
            totemSpd[i] = rng.Next(-120, 300);
            actFactor[i] = rng.NextDouble() * 2.5;
            resist[i] = rng.Next(-220, 250);
            maxResist[i] = rng.Next(50, 110);
            chance[i] = rng.Next(-10, 120);
            lucky[i] = rng.Next(0, 3) == 0;
            unlucky[i] = rng.Next(0, 4) == 0;
            dmg[i] = i % 20 == 0 ? -5 : rng.NextDouble() * 50_000;
            effRes[i] = rng.Next(-200, 105);
            leechBase[i] = rng.Next(-5, 2000);
            leechInc[i] = rng.Next(-120, 300);
            monEvaBase[i] = rng.Next(10, 20_000);
            monEvaEvasive[i] = monEvaBase[i] + rng.Next(0, 10_000);
            monPct[i] = rng.Next(-10, 180);
            monArm[i] = rng.Next(0, 50_000);
            monLife[i] = rng.Next(0, 1_000_000);
        }

        var cIgnDur = new double[cases];
        var cIgnFast = new double[cases];
        var cIgnSelf = new double[cases];
        var cAilMore = new double[cases];
        var cBldDur = new double[cases];
        var cBldFast = new double[cases];
        var cResEff = new double[cases];
        var cResReq = new int[cases];
        var cCdRate = new double[cases];
        var cAtkSpd = new int[cases];
        var cThrow = new double[cases];
        var cTotPlace = new double[cases];
        var cTotDur = new double[cases];
        var cOvercap = new int[cases];
        var cSupp = new double[cases];
        var cBlock = new double[cases];
        var cMit = new double[cases];
        var cLeechInst = new decimal[cases];
        var cLeechRate = new decimal[cases];
        var cMonEva = new int[cases];
        var cMonArm = new int[cases];
        var cMonEs = new int[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cIgnDur[i] = MonsterIgnites.BaseSeconds(baseSec[i], incPct[i]);
            int fp = fastPct[i], sm = selfMinus[i], sd = sadismMore[i];
            cIgnFast[i] = MonsterIgnites.Faster(k => k == Stat.FasterBurnPct ? fp : 0);
            cIgnSelf[i] = MonsterIgnites.SelfDuration(k => k == Stat.BaseSelfIgniteDurationMinusPct ? sm : 0);
            cAilMore[i] = MonsterIgnites.DurationMultiplier(k => k == Stat.SupportFasterAilmentsAilmentDurationPlusPctFinal ? sd : 0);
            cBldDur[i] = Game.BleedBaseSeconds(baseSec[i], incPct[i]);
            cBldFast[i] = Game.BleedFasterMultiplier(fp);
            cResEff[i] = AuraCatalog.ReservationEfficiency(fixRes[i], globEff[i], skillEff[i]);
            var aura = new AuraCatalog.Aura(1, 1, "Test", "Test", 1, 1, flatRes[i], pctRes[i], ReservationEfficiencyPct: skillEff[i])
            {
                FixedManaReservation = fixRes[i],
            };
            cResReq[i] = AuraCatalog.Required(maxPool[i], globEff[i], [aura], life: false);
            cCdRate[i] = new SingleUseCooldown(4000, cdPct[i]).RecoveryRate;
            cAtkSpd[i] = CharacterStats.ResolveAttackSpeed(atkInc[i], atkMore[i]);
            cThrow[i] = Game.PlacedThrowTime(0.5, throwSpd[i]);
            cTotPlace[i] = Game.TotemPlacementTime(0.6, totemSpd[i], actFactor[i]);
            cTotDur[i] = Game.TotemDurationFactor(incPct[i]);
            cOvercap[i] = DamageModel.Overcap(resist[i], maxResist[i]);
            cSupp[i] = DamageModel.EffectiveSuppressionChance(chance[i], lucky[i], unlucky[i]);
            cBlock[i] = DamageModel.EffectiveBlockChance(chance[i], lucky[i], unlucky[i]);
            cMit[i] = DamageModel.MitigateBy(dmg[i], effRes[i]);
            cLeechInst[i] = LeechLimits.ComputeInstancePermyriad(leechBase[i], leechInc[i]);
            cLeechRate[i] = LeechLimits.ComputeRatePermyriadPerMinute(leechBase[i], leechInc[i]);
            cMonEva[i] = MonsterCatalog.ComputeBaseEvasion(monEvaBase[i], monEvaEvasive[i], monPct[i]);
            cMonArm[i] = MonsterCatalog.ComputeBaseArmour(monArm[i], monPct[i]);
            cMonEs[i] = MonsterCatalog.ComputeBaseEnergyShield(monLife[i], 40, monPct[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        Assert.Equal(3.0, Game.BleedMovingMore);
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cIgnDur[i], MonsterIgnites.BaseSeconds(baseSec[i], incPct[i]), 12);
            int fp = fastPct[i], sm = selfMinus[i], sd = sadismMore[i];
            Assert.Equal(cIgnFast[i], MonsterIgnites.Faster(k => k == Stat.FasterBurnPct ? fp : 0), 12);
            Assert.Equal(cIgnSelf[i], MonsterIgnites.SelfDuration(k => k == Stat.BaseSelfIgniteDurationMinusPct ? sm : 0), 12);
            Assert.Equal(cAilMore[i], MonsterIgnites.DurationMultiplier(k => k == Stat.SupportFasterAilmentsAilmentDurationPlusPctFinal ? sd : 0), 12);
            Assert.Equal(cBldDur[i], Game.BleedBaseSeconds(baseSec[i], incPct[i]), 12);
            Assert.Equal(cBldFast[i], Game.BleedFasterMultiplier(fp), 12);
            Assert.Equal(cResEff[i], AuraCatalog.ReservationEfficiency(fixRes[i], globEff[i], skillEff[i]), 12);
            var aura = new AuraCatalog.Aura(1, 1, "Test", "Test", 1, 1, flatRes[i], pctRes[i], ReservationEfficiencyPct: skillEff[i])
            {
                FixedManaReservation = fixRes[i],
            };
            Assert.Equal(cResReq[i], AuraCatalog.Required(maxPool[i], globEff[i], [aura], life: false));
            Assert.Equal(cCdRate[i], new SingleUseCooldown(4000, cdPct[i]).RecoveryRate, 12);
            Assert.Equal(cAtkSpd[i], CharacterStats.ResolveAttackSpeed(atkInc[i], atkMore[i]));
            Assert.Equal(cThrow[i], Game.PlacedThrowTime(0.5, throwSpd[i]), 12);
            Assert.Equal(cTotPlace[i], Game.TotemPlacementTime(0.6, totemSpd[i], actFactor[i]), 12);
            Assert.Equal(cTotDur[i], Game.TotemDurationFactor(incPct[i]), 12);
            Assert.Equal(cOvercap[i], DamageModel.Overcap(resist[i], maxResist[i]));
            Assert.Equal(cSupp[i], DamageModel.EffectiveSuppressionChance(chance[i], lucky[i], unlucky[i]), 10);
            Assert.Equal(cBlock[i], DamageModel.EffectiveBlockChance(chance[i], lucky[i], unlucky[i]), 10);
            Assert.Equal(cMit[i], DamageModel.MitigateBy(dmg[i], effRes[i]), 9);
            Assert.Equal(cLeechInst[i], LeechLimits.ComputeInstancePermyriad(leechBase[i], leechInc[i]));
            Assert.Equal(cLeechRate[i], LeechLimits.ComputeRatePermyriadPerMinute(leechBase[i], leechInc[i]));
            Assert.Equal(cMonEva[i], MonsterCatalog.ComputeBaseEvasion(monEvaBase[i], monEvaEvasive[i], monPct[i]));
            Assert.Equal(cMonArm[i], MonsterCatalog.ComputeBaseArmour(monArm[i], monPct[i]));
            Assert.Equal(cMonEs[i], MonsterCatalog.ComputeBaseEnergyShield(monLife[i], 40, monPct[i]));
        }
        swTable.Stop();
        output.WriteLine($"Batch 6 combined ({cases:N0} cases x26): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch7_KillRecovery_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(707);

        var baseAmt = new int[cases];
        var perLvl = new int[cases];
        var level = new int[cases];
        var pctA = new int[cases];
        var pctB = new int[cases];
        var allow = new bool[cases];

        for (int i = 0; i < cases; i++)
        {
            baseAmt[i] = i % 100 == 0 ? rng.Next(-2000, 2000) : rng.Next(-50, 500);
            perLvl[i] = rng.Next(-10, 40);
            level[i] = rng.Next(1, 101);
            pctA[i] = rng.Next(-20, 100);
            pctB[i] = rng.Next(-10, 50);
            allow[i] = (i & 1) == 0;
        }

        var cLife = new int[cases];
        var cLifePct = new int[cases];
        var cMana = new int[cases];
        var cManaPct = new int[cases];
        var cEs = new int[cases];
        var cEsPct = new int[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cLife[i] = KillRecovery.ComputeLifeGained(baseAmt[i], perLvl[i], level[i], allow[i]);
            cLifePct[i] = KillRecovery.ComputeLifePct(pctA[i], allow[i]);
            cMana[i] = KillRecovery.ComputeManaGained(baseAmt[i], perLvl[i], level[i]);
            cManaPct[i] = KillRecovery.ComputeManaPct(pctA[i], pctB[i]);
            cEs[i] = KillRecovery.ComputeEnergyShieldGained(baseAmt[i], perLvl[i], level[i], allow[i]);
            cEsPct[i] = KillRecovery.ComputeEnergyShieldPct(pctA[i], allow[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cLife[i], KillRecovery.ComputeLifeGained(baseAmt[i], perLvl[i], level[i], allow[i]));
            Assert.Equal(cLifePct[i], KillRecovery.ComputeLifePct(pctA[i], allow[i]));
            Assert.Equal(cMana[i], KillRecovery.ComputeManaGained(baseAmt[i], perLvl[i], level[i]));
            Assert.Equal(cManaPct[i], KillRecovery.ComputeManaPct(pctA[i], pctB[i]));
            Assert.Equal(cEs[i], KillRecovery.ComputeEnergyShieldGained(baseAmt[i], perLvl[i], level[i], allow[i]));
            Assert.Equal(cEsPct[i], KillRecovery.ComputeEnergyShieldPct(pctA[i], allow[i]));
        }
        swTable.Stop();
        output.WriteLine($"Batch 7 KillRecovery ({cases:N0} cases x6): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_8_CoreCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(8808);

        var addedMax = new int[cases];
        var stacks = new int[cases];
        var perStack = new int[cases];
        var baseSec = new double[cases];
        var incPct = new int[cases];
        var halfMax = new bool[cases];
        var delayMs = new int[cases];
        var recPct = new int[cases];
        var currentRage = new int[cases];
        var factor = new double[cases];
        var rating = new int[cases];
        var less = new int[cases];
        var morePct = new int[cases];
        var chargeCount = new int[cases];
        var amount = new double[cases];
        var splitA = new int[cases];
        var splitB = new int[cases];

        for (int i = 0; i < cases; i++)
        {
            addedMax[i] = rng.Next(-40, 100);
            stacks[i] = rng.Next(0, 130);
            perStack[i] = rng.Next(-20, 40);
            baseSec[i] = 0.5 + rng.NextDouble() * 12.0;
            incPct[i] = rng.Next(-130, 350);
            halfMax[i] = (i & 1) == 0;
            delayMs[i] = rng.Next(-2500, 6000);
            recPct[i] = rng.Next(-95, 250);
            currentRage[i] = rng.Next(0, 120);
            factor[i] = rng.NextDouble() * 3.5;
            rating[i] = rng.Next(-100, 100_000);
            less[i] = rng.Next(0, 101);
            morePct[i] = rng.Next(-120, 200);
            chargeCount[i] = rng.Next(0, 16);
            amount[i] = 1.0 + rng.NextDouble() * 50_000;
            splitA[i] = rng.Next(-20, 110);
            splitB[i] = rng.Next(-20, 110);
        }

        var cFortMax = new int[cases];
        var cFortFac = new double[cases];
        var cFortDur = new double[cases];
        var cFortBon = new int[cases];
        var cRageMax = new int[cases];
        var cRageDel = new double[cases];
        var cRageLos = new double[cases];
        var cRageEff = new int[cases];
        var cEluAv = new int[cases];
        var cEluMv = new int[cases];
        var cBldLs = new int[cases];
        var cBldAp = new int[cases];
        var cChgDu = new double[cases];
        var cChgMr = new double[cases];
        var cRecup = new double[cases];
        var cTaunt = new double[cases];
        var cPlcDu = new double[cases];
        var cTrpRd = new double[cases];
        var cSplit = new int[cases];
        var cEvade = new int[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cFortMax[i] = FortificationState.Maximum(addedMax[i]);
            cFortFac[i] = FortificationState.ComputeHitDamageFactor(stacks[i]);
            cFortDur[i] = FortificationState.DurationSeconds(baseSec[i], incPct[i]);
            cFortBon[i] = FortificationState.StackBonus(stacks[i], perStack[i]);
            cRageMax[i] = RageState.ComputeMaximum(addedMax[i], halfMax[i]);
            cRageDel[i] = RageState.ComputeLossDelaySeconds(delayMs[i], recPct[i]);
            cRageLos[i] = RageState.ComputeLossPerSecond(incPct[i]);
            cRageEff[i] = RageState.ComputeEffective(currentRage[i], incPct[i]);
            cEluAv[i] = Game.ElusiveAvoidPctFromFactor(factor[i]);
            cEluMv[i] = Game.ElusiveMovementPctFromFactor(factor[i]);
            cBldLs[i] = TimedBlind.LessPercent(incPct[i]);
            cBldAp[i] = TimedBlind.Apply(rating[i], less[i]);
            cChgDu[i] = Charges.ComputeDurationMs(incPct[i], morePct[i]);
            cChgMr[i] = ChargeEffects.MoreFactor(perStack[i], chargeCount[i]);
            cRecup[i] = RecoupRecovery.RatePerSecond(amount[i], baseSec[i]);
            cTaunt[i] = Game.ComputeTauntSeconds(baseSec[i], incPct[i]);
            cPlcDu[i] = Game.ComputePlacedDurationSeconds(baseSec[i], incPct[i]);
            cTrpRd[i] = Game.ComputeTrapTriggerRadius(incPct[i]);
            cSplit[i] = ManaRecoveryRules.ComputeLifeCostSplitPct(splitA[i], splitB[i]);
            cEvade[i] = PanelStats.ClampedEvadeChance(splitA[i], splitB[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cFortMax[i], FortificationState.Maximum(addedMax[i]));
            Assert.Equal(cFortFac[i], FortificationState.ComputeHitDamageFactor(stacks[i]), 12);
            Assert.Equal(cFortDur[i], FortificationState.DurationSeconds(baseSec[i], incPct[i]), 12);
            Assert.Equal(cFortBon[i], FortificationState.StackBonus(stacks[i], perStack[i]));
            Assert.Equal(cRageMax[i], RageState.ComputeMaximum(addedMax[i], halfMax[i]));
            Assert.Equal(cRageDel[i], RageState.ComputeLossDelaySeconds(delayMs[i], recPct[i]), 12);
            Assert.Equal(cRageLos[i], RageState.ComputeLossPerSecond(incPct[i]), 12);
            Assert.Equal(cRageEff[i], RageState.ComputeEffective(currentRage[i], incPct[i]));
            Assert.Equal(cEluAv[i], Game.ElusiveAvoidPctFromFactor(factor[i]));
            Assert.Equal(cEluMv[i], Game.ElusiveMovementPctFromFactor(factor[i]));
            Assert.Equal(cBldLs[i], TimedBlind.LessPercent(incPct[i]));
            Assert.Equal(cBldAp[i], TimedBlind.Apply(rating[i], less[i]));
            Assert.Equal(cChgDu[i], Charges.ComputeDurationMs(incPct[i], morePct[i]), 9);
            Assert.Equal(cChgMr[i], ChargeEffects.MoreFactor(perStack[i], chargeCount[i]), 12);
            Assert.Equal(cRecup[i], RecoupRecovery.RatePerSecond(amount[i], baseSec[i]), 9);
            Assert.Equal(cTaunt[i], Game.ComputeTauntSeconds(baseSec[i], incPct[i]), 12);
            Assert.Equal(cPlcDu[i], Game.ComputePlacedDurationSeconds(baseSec[i], incPct[i]), 12);
            Assert.Equal(cTrpRd[i], Game.ComputeTrapTriggerRadius(incPct[i]), 12);
            Assert.Equal(cSplit[i], ManaRecoveryRules.ComputeLifeCostSplitPct(splitA[i], splitB[i]));
            Assert.Equal(cEvade[i], PanelStats.ClampedEvadeChance(splitA[i], splitB[i]));
        }
        swTable.Stop();
        output.WriteLine($"Batch 8 CoreCombat ({cases:N0} cases x20): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_9_CoreCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(9909);

        var ovPct = new int[cases];
        var thPct = new int[cases];
        var maxLife = new uint[cases];
        var curLife = new long[cases];
        var hitLoss = new int[cases];
        var prevPct = new int[cases];
        var lotPct = new int[cases];
        var manaCost = new int[cases];
        var effPct = new int[cases];
        var addEffPct = new int[cases];
        var resPct = new int[cases];
        var timePct = new int[cases];
        var dl = new double[cases];
        var nowAt = new double[cases];
        var prevRate = new double[cases];
        var newRate = new double[cases];
        var attrVal = new int[cases];
        var attrPer = new int[cases];
        var takenA = new int[cases];
        var takenB = new int[cases];
        var lessC = new int[cases];
        var bypassPct = new int[cases];
        var dmgVal = new double[cases];
        var incVal = new int[cases];
        var flagA = new bool[cases];
        var flagB = new bool[cases];
        var armourVal = new int[cases];
        var armourPct = new int[cases];
        var projPct = new int[cases];
        var resistVal = new int[cases];
        var areaPct = new int[cases];
        var idleSec = new double[cases];
        var baseSouls = new int[cases];
        var soulMult = new int[cases];
        var soulFinal = new int[cases];
        var storedUses = new int[cases];
        var wpnMs = new int[cases];
        var addMs = new int[cases];
        var moreSpd = new double[cases];
        var actSpd = new double[cases];

        for (int i = 0; i < cases; i++)
        {
            ovPct[i] = i % 3 == 0 ? 0 : rng.Next(-10, 110);
            thPct[i] = i % 4 == 0 ? 0 : rng.Next(-10, 110);
            maxLife[i] = (uint)rng.Next(100, 20_000);
            curLife[i] = rng.Next(1, (int)maxLife[i] + 1);
            hitLoss[i] = i % 20 == 0 ? -5 : rng.Next(0, 15_000);
            prevPct[i] = rng.Next(0, 80);
            lotPct[i] = rng.Next(50, 101);
            manaCost[i] = rng.Next(-5, 300);
            effPct[i] = rng.Next(-60, 150);
            addEffPct[i] = rng.Next(-40, 100);
            resPct[i] = i % 15 == 0 ? 0 : rng.Next(500, 5000);
            timePct[i] = rng.Next(-100, 200);
            nowAt[i] = rng.NextDouble() * 100.0;
            dl[i] = nowAt[i] + (i % 10 == 0 ? -2.0 : rng.NextDouble() * 30.0);
            prevRate[i] = 0.25 + rng.NextDouble() * 2.5;
            newRate[i] = 0.1 + rng.NextDouble() * 2.5;
            attrVal[i] = rng.Next(0, 2500);
            attrPer[i] = i % 10 == 0 ? 0 : rng.Next(10, 200);
            takenA[i] = rng.Next(-80, 150);
            takenB[i] = rng.Next(-80, 150);
            lessC[i] = rng.Next(-10, 110);
            bypassPct[i] = rng.Next(-10, 115);
            dmgVal[i] = rng.NextDouble() * 5000;
            incVal[i] = rng.Next(-120, 400);
            flagA[i] = (i & 1) == 0;
            flagB[i] = (i & 2) == 0;
            armourVal[i] = rng.Next(0, 60_000);
            armourPct[i] = rng.Next(-110, 400);
            projPct[i] = rng.Next(-100, 300);
            resistVal[i] = rng.Next(-200, 90);
            areaPct[i] = rng.Next(-95, 200);
            idleSec[i] = i % 10 == 0 ? -0.5 : rng.NextDouble() * 30.0;
            baseSouls[i] = rng.Next(0, 100);
            soulMult[i] = rng.Next(-80, 100);
            soulFinal[i] = rng.Next(-80, 100);
            storedUses[i] = rng.Next(1, 6);
            wpnMs[i] = rng.Next(100, 2000);
            addMs[i] = rng.Next(-200, 500);
            moreSpd[i] = 0.5 + rng.NextDouble() * 1.5;
            actSpd[i] = 0.3 + rng.NextDouble() * 2.0;
        }

        var cLlTh = new int[cases];
        var cLlMax = new uint[cases];
        var cPbCost = new int[cases];
        var cPbReq = new int[cases];
        var cPbImm = new int[cases];
        var cPbDef = new double[cases];
        var cRecRate = new double[cases];
        var cRetime = new double[cases];
        var cAttrLess = new int[cases];
        var cFinalTkn = new double[cases];
        var cEsByp = new int[cases];
        var cEleMore = new double[cases];
        var cStrBon = new double[cases];
        var cAtkScl = new double[cases];
        var cHerMore = new double[cases];
        var cPoolAdd = new double[cases];
        var cProjArm = new int[cases];
        var cPdrEst = new int[cases];
        var cOmniReq = new int[cases];
        var cMitRnd = new int[cases];
        var cMonReg = new double[cases];
        var cMonArea = new double[cases];
        var cSeDec = new int[cases];
        var cVaalReq = new int[cases];
        var cVaalCap = new uint[cases];
        var cAtkMs = new int[cases];
        var cAtkSpd = new int[cases];
        var cAtkSec = new double[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cLlTh[i] = LowLife.Threshold(ovPct[i], thPct[i]);
            cLlMax[i] = PetrifiedBlood.LowLifeMaximum(maxLife[i], cLlTh[i]);
            cPbCost[i] = PetrifiedBlood.ComputeLifeCost(manaCost[i], prevPct[i]);
            cPbReq[i] = PetrifiedBlood.Required(maxLife[i], effPct[i], resPct[i], addEffPct[i]);
            (cPbImm[i], cPbDef[i]) = PetrifiedBlood.SplitHitLoss(curLife[i], maxLife[i], hitLoss[i], prevPct[i], lotPct[i]);
            int tp = timePct[i];
            cRecRate[i] = RecipientEffectTime.Rate(0, k => k == Stat.BuffTimePassedPlusPct ? tp : 0, temporalChains: true);
            cRetime[i] = RecipientEffectTime.RetimedDeadline(dl[i], nowAt[i], prevRate[i], newRate[i]);
            cAttrLess[i] = IncomingResourceDefences.Per(attrVal[i], attrPer[i]);
            int ta = takenA[i], tb = takenB[i];
            cFinalTkn[i] = IncomingResourceDefences.FinalTakenFactor(
                k => k == IncomingResourceDefences.TakenStat ? ta : k == IncomingResourceDefences.ConditionalTakenStat ? tb : 0,
                lessC[i]);
            cEsByp[i] = IncomingResourceDefences.EsBypassShare(hitLoss[i], bypassPct[i]);
            cEleMore[i] = DamageStats.ElementalMore(incVal[i]);
            cStrBon[i] = DamageStats.ComputeStrengthDamageBonus(attrVal[i], flagA[i]);
            cAtkScl[i] = DamageStats.ScaleAttackValue(dmgVal[i], incVal[i]);
            cHerMore[i] = DamageStats.ComputeHeraldMore(takenA[i], storedUses[i]);
            cPoolAdd[i] = DamageStats.ComputePoolAddedDamage((int)maxLife[i], prevPct[i]);
            cProjArm[i] = PanelStats.ComputeProjectileArmour(armourVal[i], armourPct[i], projPct[i]);
            cPdrEst[i] = PanelStats.ComputePhysicalReductionEstimate(prevPct[i], lessC[i], flagA[i]);
            cOmniReq[i] = PanelStats.ComputeOmniscienceRequirement(attrVal[i], prevPct[i]);
            cMitRnd[i] = DamageModel.Mitigate(hitLoss[i], resistVal[i], 90);
            cMonReg[i] = MonsterModEffects.ComputeLifeRegenPerSecond(maxLife[i], prevPct[i], incVal[i]);
            cMonArea[i] = MonsterModEffects.ComputeAreaScaleFactor(areaPct[i]);
            cSeDec[i] = SoulEaterState.ComputeDecayLost(idleSec[i], 0.5);
            cVaalReq[i] = VaalSoulCost.ComputeRequired(baseSouls[i], soulMult[i], soulFinal[i], flagA[i], flagB[i]);
            cVaalCap[i] = VaalSoulCost.Capacity(cVaalReq[i], storedUses[i]);
            cAtkMs[i] = SkillAttackTiming.BaseMilliseconds(wpnMs[i], addMs[i]);
            cAtkSpd[i] = SkillAttackTiming.FinalSpeedPercent(incVal[i], moreSpd[i]);
            cAtkSec[i] = SkillAttackTiming.Seconds(wpnMs[i], incVal[i], moreSpd[i], addMs[i], actSpd[i], flagA[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cLlTh[i], LowLife.Threshold(ovPct[i], thPct[i]));
            Assert.Equal(cLlMax[i], PetrifiedBlood.LowLifeMaximum(maxLife[i], cLlTh[i]));
            Assert.Equal(cPbCost[i], PetrifiedBlood.ComputeLifeCost(manaCost[i], prevPct[i]));
            Assert.Equal(cPbReq[i], PetrifiedBlood.Required(maxLife[i], effPct[i], resPct[i], addEffPct[i]));
            var (imm, def) = PetrifiedBlood.SplitHitLoss(curLife[i], maxLife[i], hitLoss[i], prevPct[i], lotPct[i]);
            Assert.Equal(cPbImm[i], imm);
            Assert.Equal(cPbDef[i], def, 9);
            int tp = timePct[i];
            Assert.Equal(cRecRate[i], RecipientEffectTime.Rate(0, k => k == Stat.BuffTimePassedPlusPct ? tp : 0, temporalChains: true), 12);
            Assert.Equal(cRetime[i], RecipientEffectTime.RetimedDeadline(dl[i], nowAt[i], prevRate[i], newRate[i]), 10);
            Assert.Equal(cAttrLess[i], IncomingResourceDefences.Per(attrVal[i], attrPer[i]));
            int ta = takenA[i], tb = takenB[i];
            Assert.Equal(cFinalTkn[i], IncomingResourceDefences.FinalTakenFactor(
                k => k == IncomingResourceDefences.TakenStat ? ta : k == IncomingResourceDefences.ConditionalTakenStat ? tb : 0,
                lessC[i]), 12);
            Assert.Equal(cEsByp[i], IncomingResourceDefences.EsBypassShare(hitLoss[i], bypassPct[i]));
            Assert.Equal(cEleMore[i], DamageStats.ElementalMore(incVal[i]), 12);
            Assert.Equal(cStrBon[i], DamageStats.ComputeStrengthDamageBonus(attrVal[i], flagA[i]), 12);
            Assert.Equal(cAtkScl[i], DamageStats.ScaleAttackValue(dmgVal[i], incVal[i]), 9);
            Assert.Equal(cHerMore[i], DamageStats.ComputeHeraldMore(takenA[i], storedUses[i]), 12);
            Assert.Equal(cPoolAdd[i], DamageStats.ComputePoolAddedDamage((int)maxLife[i], prevPct[i]), 9);
            Assert.Equal(cProjArm[i], PanelStats.ComputeProjectileArmour(armourVal[i], armourPct[i], projPct[i]));
            Assert.Equal(cPdrEst[i], PanelStats.ComputePhysicalReductionEstimate(prevPct[i], lessC[i], flagA[i]));
            Assert.Equal(cOmniReq[i], PanelStats.ComputeOmniscienceRequirement(attrVal[i], prevPct[i]));
            Assert.Equal(cMitRnd[i], DamageModel.Mitigate(hitLoss[i], resistVal[i], 90));
            Assert.Equal(cMonReg[i], MonsterModEffects.ComputeLifeRegenPerSecond(maxLife[i], prevPct[i], incVal[i]), 9);
            Assert.Equal(cMonArea[i], MonsterModEffects.ComputeAreaScaleFactor(areaPct[i]), 12);
            Assert.Equal(cSeDec[i], SoulEaterState.ComputeDecayLost(idleSec[i], 0.5));
            Assert.Equal(cVaalReq[i], VaalSoulCost.ComputeRequired(baseSouls[i], soulMult[i], soulFinal[i], flagA[i], flagB[i]));
            Assert.Equal(cVaalCap[i], VaalSoulCost.Capacity(cVaalReq[i], storedUses[i]));
            Assert.Equal(cAtkMs[i], SkillAttackTiming.BaseMilliseconds(wpnMs[i], addMs[i]));
            Assert.Equal(cAtkSpd[i], SkillAttackTiming.FinalSpeedPercent(incVal[i], moreSpd[i]));
            Assert.Equal(cAtkSec[i], SkillAttackTiming.Seconds(wpnMs[i], incVal[i], moreSpd[i], addMs[i], actSpd[i], flagA[i]), 12);
        }
        swTable.Stop();
        output.WriteLine($"Batch 9 CoreCombat ({cases:N0} cases x28): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_10_CoreCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(1010);

        var dotDmg = new double[cases];
        var hitDmg = new int[cases];
        var armour = new int[cases];
        var extraPdr = new int[cases];
        var resist = new int[cases];
        var evasion = new int[cases];
        var accuracy = new int[cases];
        var baseSpd = new double[cases];
        var incPctA = new int[cases];
        var incPctB = new int[cases];
        var incPctC = new int[cases];
        var incPctD = new int[cases];
        var raritySpd = new int[cases];
        var maxLife = new uint[cases];
        var curPool = new uint[cases];
        var minPool = new uint[cases];
        var wholeAdd = new double[cases];
        var basePerm = new int[cases];
        var flagA = new bool[cases];
        var flagB = new bool[cases];
        var stacks = new int[cases];
        var nowAt = new double[cases];
        var untilAt = new double[cases];
        var lastAt = new double[cases];
        var rateVal = new double[cases];
        var carryVal = new double[cases];
        var factorA = new double[cases];
        var factorB = new double[cases];
        var chillVal = new double[cases];
        var freezeVal = new double[cases];
        var floorVal = new double[cases];
        var ceilVal = new double[cases];
        var aegisCur = new int[cases];
        var omniA = new int[cases];
        var omniB = new int[cases];
        var omniC = new int[cases];

        for (int i = 0; i < cases; i++)
        {
            dotDmg[i] = i % 20 == 0 ? -5.0 : rng.NextDouble() * 5000.0;
            hitDmg[i] = i % 20 == 0 ? -5 : rng.Next(0, 20_000);
            armour[i] = rng.Next(0, 60_000);
            extraPdr[i] = rng.Next(-20, 110);
            resist[i] = rng.Next(-150, 95);
            evasion[i] = rng.Next(0, 50_000);
            accuracy[i] = rng.Next(1, 20_000);
            baseSpd[i] = 0.4 + rng.NextDouble() * 60.0;
            incPctA[i] = rng.Next(-110, 300);
            incPctB[i] = rng.Next(-110, 300);
            incPctC[i] = rng.Next(-110, 300);
            incPctD[i] = rng.Next(-110, 300);
            raritySpd[i] = rng.Next(-80, 200);
            maxLife[i] = (uint)rng.Next(100, 30_000);
            curPool[i] = (uint)rng.Next(0, (int)maxLife[i] + 1);
            minPool[i] = i % 5 == 0 ? (uint)rng.Next(0, (int)maxLife[i] + 100) : 0;
            wholeAdd[i] = rng.Next(-5000, 5000);
            basePerm[i] = i % 15 == 0 ? 0 : rng.Next(100, 2500);
            flagA[i] = (i & 1) == 0;
            flagB[i] = (i & 2) == 0;
            stacks[i] = rng.Next(-10, 1200);
            nowAt[i] = rng.NextDouble() * 100.0;
            untilAt[i] = nowAt[i] + (i % 10 == 0 ? -1.5 : rng.NextDouble() * 8.0);
            lastAt[i] = nowAt[i] - rng.NextDouble() * 4.0;
            rateVal[i] = rng.NextDouble() * 500.0;
            carryVal[i] = rng.NextDouble();
            factorA[i] = 0.2 + rng.NextDouble() * 2.5;
            factorB[i] = 0.2 + rng.NextDouble() * 2.5;
            chillVal[i] = rng.Next(0, 40);
            freezeVal[i] = i % 5 == 0 ? 100.0 : 0.0;
            floorVal[i] = i % 4 == 0 ? 1.0 : 0.0;
            ceilVal[i] = i % 3 == 0 ? double.PositiveInfinity : 1.0 + rng.NextDouble();
            aegisCur[i] = rng.Next(0, 5000);
            omniA[i] = rng.Next(-50, 800);
            omniB[i] = rng.Next(-50, 800);
            omniC[i] = rng.Next(-50, 800);
        }

        var cDotMit = new double[cases];
        var cPhysMit = new int[cases];
        var cRedMit = new int[cases];
        var cEvade = new int[cases];
        var cMonMove = new double[cases];
        var cMonMaxRes = new int[cases];
        var cMonPdr = new int[cases];
        var cMonArm = new int[cases];
        var cMonEs = new uint[cases];
        var cMonAcc = new int[cases];
        var cMonEva = new int[cases];
        var cMonCrit = new int[cases];
        var cMonCritM = new int[cases];
        var cMonBlk = new int[cases];
        var cMonSBlk = new int[cases];
        var cMonAtk = new double[cases];
        var cMonAtkD = new double[cases];
        var cMonTkn = new double[cases];
        var cMonDot = new double[cases];
        var cMonXp = new int[cases];
        var cRampDmg = new int[cases];
        var cRampMov = new int[cases];
        var cRampRem = new double[cases];
        var cWbStun = new double[cases];
        var cWbInt = new double[cases];
        var cTrInt = new double[cases];
        var cPoolClm = new uint[cases];
        var cSelfAil = new double[cases];
        var cDotErn = new double[cases];
        var cQuill = new double[cases];
        var cEssLl = new double[cases];
        var cEssDot = new double[cases];
        var cPAilTkn = new double[cases];
        var cPAilAct = new double[cases];
        var cAegis = new int[cases];
        var cPbCeil = new uint[cases];
        var cSpMax = new int[cases];
        var cOmniTot = new int[cases];
        var cOmniStp = new int[cases];
        var cHallow = new double[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cDotMit[i] = DamageModel.Mitigate(dotDmg[i], resist[i], 90);
            cPhysMit[i] = DamageModel.MitigatePhysical(hitDmg[i], armour[i], extraPdr[i]);
            cRedMit[i] = DamageModel.Reduce(hitDmg[i], extraPdr[i]);
            cEvade[i] = DamageModel.EvadeChance(evasion[i], accuracy[i]);
            cMonMove[i] = MonsterModEffects.ComputeMovementSpeed(baseSpd[i], incPctA[i]);
            cMonMaxRes[i] = MonsterModEffects.ComputeMaximumResistance(extraPdr[i] / 4, incPctB[i] / 10, flagA[i]);
            cMonPdr[i] = MonsterModEffects.ComputePhysicalReduction(extraPdr[i]);
            cMonArm[i] = MonsterModEffects.ComputeArmour(armour[i], hitDmg[i], incPctA[i]);
            cMonEs[i] = MonsterModEffects.ComputeMaxEnergyShield(aegisCur[i], maxLife[i], extraPdr[i], incPctB[i]);
            cMonAcc[i] = MonsterModEffects.ComputeAccuracy(accuracy[i], incPctA[i]);
            cMonEva[i] = MonsterModEffects.ComputeEvasion(evasion[i], incPctB[i]);
            cMonCrit[i] = MonsterModEffects.ComputeCriticalChanceWith(basePerm[i], incPctA[i], incPctB[i], flagA[i]);
            cMonCritM[i] = MonsterModEffects.CriticalMultiplierOnPlayer(extraPdr[i]);
            cMonBlk[i] = MonsterModEffects.ComputeBlockChance(extraPdr[i], incPctA[i] / 5, incPctB[i] / 10);
            cMonSBlk[i] = MonsterModEffects.ComputeSpellBlockChance(extraPdr[i], incPctB[i] / 10);
            cMonAtk[i] = MonsterModEffects.ComputeAttackSeconds(baseSpd[i], incPctA[i], incPctB[i], raritySpd[i], incPctC[i]);
            cMonAtkD[i] = MonsterModEffects.ComputeAttackDebuffedSeconds(baseSpd[i], incPctA[i], incPctB[i]);
            cMonTkn[i] = MonsterModEffects.ComputeDamageTakenBase(incPctA[i], incPctB[i], incPctC[i], incPctD[i], flagA[i]);
            cMonDot[i] = MonsterModEffects.ComputeOverTimeBase(dotDmg[i], incPctA[i], incPctB[i], incPctC[i], incPctD[i], extraPdr[i]);
            cMonXp[i] = MonsterModEffects.ComputeSpeciesXpBonus(incPctA[i] + 500, extraPdr[i] * 5);
            cRampDmg[i] = RampageState.ComputeDamagePercent(stacks[i]);
            cRampMov[i] = RampageState.ComputeMovementPercent(stacks[i]);
            cRampRem[i] = RampageState.ComputeRemainingSeconds(untilAt[i], nowAt[i]);
            cWbStun[i] = WardBreakState.ComputeStunRecoveryPerSecond(maxLife[i], extraPdr[i]);
            cWbInt[i] = WardBreakState.ComputeIntegratedRecovery(nowAt[i], untilAt[i], lastAt[i], rateVal[i]);
            cTrInt[i] = TimedLifeRecovery.ComputeIntegrated(nowAt[i], untilAt[i], lastAt[i], rateVal[i]);
            cPoolClm[i] = RecoveryPool.ComputeClampedTarget(curPool[i], wholeAdd[i], minPool[i], maxLife[i]);
            cSelfAil[i] = IncomingDamagingAilments.ComputeSelfDuration(incPctA[i], incPctB[i], incPctC[i], incPctD[i], raritySpd[i]);
            cDotErn[i] = IncomingResourceDefences.ComputeTakenOverTimeEarned(dotDmg[i], incPctA[i], extraPdr[i], factorA[i], incPctB[i], carryVal[i]);
            cQuill[i] = DamageStats.ComputeQuillRainMore(incPctA[i]);
            cEssLl[i] = DamageStats.ComputeEssenceLowLifeMore(incPctB[i], flagA[i]);
            cEssDot[i] = DamageStats.ComputeEssenceDotMore(incPctC[i], factorA[i], factorB[i]);
            cPAilTkn[i] = PlayerElementalAilments.ComputeDamageTakenFactor(chillVal[i], incPctA[i], flagA[i]);
            cPAilAct[i] = PlayerElementalAilments.ComputeActionFactor(freezeVal[i], chillVal[i], flagA[i], extraPdr[i] / 5.0, floorVal[i], ceilVal[i]);
            cAegis[i] = PhysicalAegisState.ComputeAbsorbed(aegisCur[i], hitDmg[i]);
            cPbCeil[i] = PetrifiedBlood.ComputeRecoveryCeilingLife(maxLife[i], Math.Clamp(extraPdr[i], 1, 99));
            cSpMax[i] = Game.SpiritChargeLimit(extraPdr[i], incPctA[i] / 30, Math.Clamp(stacks[i] / 100, 0, 10));
            cOmniTot[i] = Game.ComputeOmniscienceTotal(omniA[i], omniB[i], omniC[i], incPctA[i], incPctB[i]);
            cOmniStp[i] = Game.ComputeOmniscienceStepBonus(cOmniTot[i], Math.Clamp(extraPdr[i] / 20, -5, 5));
            cHallow[i] = Game.ComputeHallowingFlameAddedFirePct(incPctA[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cDotMit[i], DamageModel.Mitigate(dotDmg[i], resist[i], 90), 9);
            Assert.Equal(cPhysMit[i], DamageModel.MitigatePhysical(hitDmg[i], armour[i], extraPdr[i]));
            Assert.Equal(cRedMit[i], DamageModel.Reduce(hitDmg[i], extraPdr[i]));
            Assert.Equal(cEvade[i], DamageModel.EvadeChance(evasion[i], accuracy[i]));
            Assert.Equal(cMonMove[i], MonsterModEffects.ComputeMovementSpeed(baseSpd[i], incPctA[i]), 10);
            Assert.Equal(cMonMaxRes[i], MonsterModEffects.ComputeMaximumResistance(extraPdr[i] / 4, incPctB[i] / 10, flagA[i]));
            Assert.Equal(cMonPdr[i], MonsterModEffects.ComputePhysicalReduction(extraPdr[i]));
            Assert.Equal(cMonArm[i], MonsterModEffects.ComputeArmour(armour[i], hitDmg[i], incPctA[i]));
            Assert.Equal(cMonEs[i], MonsterModEffects.ComputeMaxEnergyShield(aegisCur[i], maxLife[i], extraPdr[i], incPctB[i]));
            Assert.Equal(cMonAcc[i], MonsterModEffects.ComputeAccuracy(accuracy[i], incPctA[i]));
            Assert.Equal(cMonEva[i], MonsterModEffects.ComputeEvasion(evasion[i], incPctB[i]));
            Assert.Equal(cMonCrit[i], MonsterModEffects.ComputeCriticalChanceWith(basePerm[i], incPctA[i], incPctB[i], flagA[i]));
            Assert.Equal(cMonCritM[i], MonsterModEffects.CriticalMultiplierOnPlayer(extraPdr[i]));
            Assert.Equal(cMonBlk[i], MonsterModEffects.ComputeBlockChance(extraPdr[i], incPctA[i] / 5, incPctB[i] / 10));
            Assert.Equal(cMonSBlk[i], MonsterModEffects.ComputeSpellBlockChance(extraPdr[i], incPctB[i] / 10));
            Assert.Equal(cMonAtk[i], MonsterModEffects.ComputeAttackSeconds(baseSpd[i], incPctA[i], incPctB[i], raritySpd[i], incPctC[i]), 9);
            Assert.Equal(cMonAtkD[i], MonsterModEffects.ComputeAttackDebuffedSeconds(baseSpd[i], incPctA[i], incPctB[i]), 9);
            Assert.Equal(cMonTkn[i], MonsterModEffects.ComputeDamageTakenBase(incPctA[i], incPctB[i], incPctC[i], incPctD[i], flagA[i]), 10);
            Assert.Equal(cMonDot[i], MonsterModEffects.ComputeOverTimeBase(dotDmg[i], incPctA[i], incPctB[i], incPctC[i], incPctD[i], extraPdr[i]), 7);
            Assert.Equal(cMonXp[i], MonsterModEffects.ComputeSpeciesXpBonus(incPctA[i] + 500, extraPdr[i] * 5));
            Assert.Equal(cRampDmg[i], RampageState.ComputeDamagePercent(stacks[i]));
            Assert.Equal(cRampMov[i], RampageState.ComputeMovementPercent(stacks[i]));
            Assert.Equal(cRampRem[i], RampageState.ComputeRemainingSeconds(untilAt[i], nowAt[i]), 12);
            Assert.Equal(cWbStun[i], WardBreakState.ComputeStunRecoveryPerSecond(maxLife[i], extraPdr[i]), 9);
            Assert.Equal(cWbInt[i], WardBreakState.ComputeIntegratedRecovery(nowAt[i], untilAt[i], lastAt[i], rateVal[i]), 9);
            Assert.Equal(cTrInt[i], TimedLifeRecovery.ComputeIntegrated(nowAt[i], untilAt[i], lastAt[i], rateVal[i]), 9);
            Assert.Equal(cPoolClm[i], RecoveryPool.ComputeClampedTarget(curPool[i], wholeAdd[i], minPool[i], maxLife[i]));
            Assert.Equal(cSelfAil[i], IncomingDamagingAilments.ComputeSelfDuration(incPctA[i], incPctB[i], incPctC[i], incPctD[i], raritySpd[i]), 10);
            Assert.Equal(cDotErn[i], IncomingResourceDefences.ComputeTakenOverTimeEarned(dotDmg[i], incPctA[i], extraPdr[i], factorA[i], incPctB[i], carryVal[i]), 8);
            Assert.Equal(cQuill[i], DamageStats.ComputeQuillRainMore(incPctA[i]), 12);
            Assert.Equal(cEssLl[i], DamageStats.ComputeEssenceLowLifeMore(incPctB[i], flagA[i]), 12);
            Assert.Equal(cEssDot[i], DamageStats.ComputeEssenceDotMore(incPctC[i], factorA[i], factorB[i]), 10);
            Assert.Equal(cPAilTkn[i], PlayerElementalAilments.ComputeDamageTakenFactor(chillVal[i], incPctA[i], flagA[i]), 12);
            Assert.Equal(cPAilAct[i], PlayerElementalAilments.ComputeActionFactor(freezeVal[i], chillVal[i], flagA[i], extraPdr[i] / 5.0, floorVal[i], ceilVal[i]), 12);
            Assert.Equal(cAegis[i], PhysicalAegisState.ComputeAbsorbed(aegisCur[i], hitDmg[i]));
            Assert.Equal(cPbCeil[i], PetrifiedBlood.ComputeRecoveryCeilingLife(maxLife[i], Math.Clamp(extraPdr[i], 1, 99)));
            Assert.Equal(cSpMax[i], Game.SpiritChargeLimit(extraPdr[i], incPctA[i] / 30, Math.Clamp(stacks[i] / 100, 0, 10)));
            Assert.Equal(cOmniTot[i], Game.ComputeOmniscienceTotal(omniA[i], omniB[i], omniC[i], incPctA[i], incPctB[i]));
            Assert.Equal(cOmniStp[i], Game.ComputeOmniscienceStepBonus(cOmniTot[i], Math.Clamp(extraPdr[i] / 20, -5, 5)));
            Assert.Equal(cHallow[i], Game.ComputeHallowingFlameAddedFirePct(incPctA[i]), 10);
        }
        swTable.Stop();
        output.WriteLine($"Batch 10 CoreCombat ({cases:N0} cases x40): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_11_CharacterAndCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(1111);

        var flatA = new int[cases];
        var incA = new int[cases];
        var incB = new int[cases];
        var incC = new int[cases];
        var incD = new int[cases];
        var level = new int[cases];
        var str = new int[cases];
        var dex = new int[cases];
        var intel = new int[cases];
        var perA = new int[cases];
        var perB = new int[cases];
        var perC = new int[cases];
        var perD = new int[cases];
        var acc = new int[cases];
        var maxLife = new uint[cases];
        var flagA = new bool[cases];
        var flagB = new bool[cases];
        var flagC = new bool[cases];
        var decVal = new decimal[cases];
        var decMore = new decimal[cases];
        var dblMin = new double[cases];
        var dblMax = new double[cases];
        var dblFac = new double[cases];
        var dblUps = new double[cases];
        var tFrom = new double[cases];
        var tUntil = new double[cases];
        var tStart = new double[cases];
        var tEnd = new double[cases];
        var moved = new double[cases];
        var overlap = new double[cases];

        for (int i = 0; i < cases; i++)
        {
            flatA[i] = rng.Next(-200, 3000);
            incA[i] = rng.Next(-120, 300);
            incB[i] = rng.Next(-120, 300);
            incC[i] = rng.Next(-120, 300);
            incD[i] = rng.Next(-120, 300);
            level[i] = rng.Next(1, 101);
            str[i] = rng.Next(-20, 1500);
            dex[i] = rng.Next(-20, 1500);
            intel[i] = rng.Next(-20, 1500);
            perA[i] = rng.Next(-12, 20);
            perB[i] = rng.Next(-5, 15);
            perC[i] = rng.Next(-5, 15);
            perD[i] = rng.Next(-5, 15);
            acc[i] = rng.Next(0, 20_000);
            maxLife[i] = (uint)rng.Next(100, 25_000);
            flagA[i] = (i & 1) == 0;
            flagB[i] = (i & 2) == 0;
            flagC[i] = (i & 4) == 0;
            decVal[i] = rng.Next(0, 50_000) / 10m;
            decMore[i] = rng.Next(-100, 250);
            dblMin[i] = rng.NextDouble() * 4000.0;
            dblMax[i] = dblMin[i] + rng.NextDouble() * 4000.0;
            dblFac[i] = i % 15 == 0 ? 0.0 : 0.25 + rng.NextDouble() * 3.0;
            dblUps[i] = 0.2 + rng.NextDouble() * 10.0;
            tFrom[i] = rng.NextDouble() * 50.0;
            tUntil[i] = tFrom[i] + (i % 10 == 0 ? -1.0 : rng.NextDouble() * 10.0);
            tStart[i] = tFrom[i] + rng.NextDouble() * 6.0 - 2.0;
            tEnd[i] = tStart[i] + rng.NextDouble() * 8.0;
            moved[i] = rng.NextDouble() * 8.0;
            overlap[i] = rng.NextDouble() * 8.0;
        }

        var cAttrFin = new int[cases];
        var cAddLife = new long[cases];
        var cAddMana = new long[cases];
        var cStrMFlat = new long[cases];
        var cStrMMax = new uint[cases];
        var cSuppCh = new int[cases];
        var cSplDdg = new int[cases];
        var cSuppEf = new int[cases];
        var cDexSup = new int[cases];
        var cAccMr = new int[cases];
        var cVersBlk = new int[cases];
        var cAtkAcc = new int[cases];
        var cWrdFin = new uint[cases];
        var cDefMr = new decimal[cases];
        var cLrItem = new int[cases];
        var cLrUnres = new int[cases];
        var cLrEs = new int[cases];
        var cChStd = new int[cases];
        var cChMir = new int[cases];
        var cAuCmd = new int[cases];
        var cAuDef = new int[cases];
        var cAuGen = new int[cases];
        var cArcRat = new int[cases];
        var cArcInc = new double[cases];
        var cSplEff = new double[cases];
        var cSplUse = new int[cases];
        var cSplDps = new int[cases];
        var cSplMore = new double[cases];
        var cPcMore = new double[cases];
        var cRysBnd = new double[cases];
        var cSupMore = new double[cases];
        var cWinSec = new double[cases];
        var cWinMov = new double[cases];
        var cImpCh = new int[cases];
        var cImpHts = new int[cases];
        var cImpDur = new double[cases];
        var cImpRef = new int[cases];
        var cLtDur = new double[cases];
        var cLtPaid = new uint[cases];
        var cPsStk = new long[cases];
        var cPenTot = new int[cases];
        var cPsDps = new double[cases];
        var cPsSec = new double[cases];
        var cMcRed = new decimal[cases];
        var cMcInc = new decimal[cases];
        var cMcFin = new decimal[cases];
        var cBpMax = new int[cases];
        var cBpGain = new int[cases];
        var cFwMore = new int[cases];
        var cUnlCh = new int[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cAttrFin[i] = AttributeModifiers.ComputeFinal(flatA[i], incA[i]);
            cAddLife[i] = LifeManaPoolSources.ComputeAdditionalLife(level[i], perA[i], dex[i], perB[i], intel[i], perC[i], perD[i], perB[i]);
            cAddMana[i] = LifeManaPoolSources.ComputeAdditionalMana(level[i], perA[i], intel[i], perC[i]);
            cStrMFlat[i] = StrengthMana.Flat(str[i], perB[i]);
            cStrMMax[i] = StrengthMana.Maximum(flatA[i] + 300, str[i], perB[i], incA[i]);
            cSuppCh[i] = CharacterStats.ComputeSuppressionChance(incA[i], flagA[i]);
            cSplDdg[i] = CharacterStats.ComputeSpellDodgeChance(Math.Max(0, perA[i]), incA[i], flagA[i]);
            cSuppEf[i] = CharacterStats.ComputeSuppressionEffect(incB[i]);
            cDexSup[i] = CharacterStats.ComputeDexSuppression(incA[i], dex[i], perB[i]);
            cAccMr[i] = CharacterStats.ComputeAccuracyAfterMore(acc[i], incB[i]);
            cVersBlk[i] = CharacterStats.ComputeVersatileMaxBlock(Math.Clamp(incA[i], 0, 100), flagA[i]);
            cAtkAcc[i] = CharacterStats.ComputeAttackSpeedIncreased(incA[i], acc[i], perB[i]);
            cWrdFin[i] = CharacterStats.ComputeWardFinal(decVal[i], decMore[i]);
            cDefMr[i] = CharacterStats.ComputeDefenceMore(decVal[i], decMore[i]);
            cLrItem[i] = LifeReservation.ComputeItemReserved((int)maxLife[i], incA[i]);
            cLrUnres[i] = LifeReservation.ComputeUnreserved((int)maxLife[i], cLrItem[i], Math.Max(0, flatA[i]));
            cLrEs[i] = LifeReservation.EnergyShield(Math.Max(0, flatA[i]), perA[i]);
            cChStd[i] = ChargePanelStats.ComputeMaximum(perA[i], perB[i], perC[i], perD[i]);
            cChMir[i] = ChargePanelStats.ComputeMirrored(flagA[i], flatA[i]);
            cAuCmd[i] = AuraCatalog.ComputeCommanderSpeed(perA[i], incA[i], incB[i]);
            cAuDef[i] = AuraCatalog.ComputeDefenceStatValue(flatA[i], incA[i], incB[i]);
            cAuGen[i] = AuraCatalog.ComputeGeneralStatValue(flatA[i], incA[i], incB[i]);
            cArcRat[i] = ArcaneMight.ComputeRatioPercent(flagA[i] ? 1 : 0, flagB[i] ? 1 : 0, Math.Max(0, incA[i]), Math.Max(0, incB[i]), Math.Max(0, incC[i]), flagC[i], Math.Max(0, incD[i]), flagA[i]);
            cArcInc[i] = ArcaneMight.ComputeIncrease(cArcRat[i], incA[i], dblFac[i] * 20.0, flagA[i], flagB[i]);
            cSplEff[i] = SpellDamage.ComputeEffectivenessFactor(acc[i]);
            cSplUse[i] = SpellDamage.ComputeDisplayPerUse(dblMin[i], dblMax[i], dblFac[i]);
            cSplDps[i] = SpellDamage.ComputeDisplayPerSecond(dblMin[i], dblMax[i], dblFac[i], dblUps[i]);
            cSplMore[i] = PlayerHitDamage.ComputeSpellDamageMore(incA[i], incB[i], incC[i], incD[i], flagA[i], flagB[i], flagC[i], perA[i] * 2, flagA[i], incB[i]);
            cPcMore[i] = PlayerHitDamage.ComputePerCountMore(perA[i], Math.Max(0, perB[i]));
            cRysBnd[i] = PlayerHitDamage.ComputeRyslathaBound(dblMin[i], incA[i]);
            cSupMore[i] = GemSupportDamage.ComputeMoreFactor(incA[i]);
            cWinSec[i] = DamageTakenWindow.ComputeSeconds(tFrom[i], tUntil[i], tStart[i], tEnd[i], dblFac[i]);
            cWinMov[i] = DamageTakenWindow.ComputeMovingSeconds(tFrom[i], tUntil[i], tStart[i], tEnd[i], dblFac[i], moved[i], overlap[i]);
            cImpCh[i] = ImpaleStats.ComputeChance(incA[i]);
            cImpHts[i] = ImpaleStats.ComputeHits(5, perA[i]);
            cImpDur[i] = ImpaleStats.ComputeDuration(8.0, incB[i]);
            cImpRef[i] = ImpaleStats.AddReflected(Math.Max(0, flatA[i]), Math.Max(0, acc[i]));
            cLtDur[i] = Lifetap.ComputeDurationSeconds(flatA[i] * 2);
            cLtPaid[i] = Lifetap.ComputeOngoingPaid(maxLife[i], dblFac[i], dblUps[i] * 5.0);
            cPsStk[i] = IncomingAilmentEffects.ComputePerStackBonus(perA[i], Math.Max(-2, perB[i]), flagA[i] ? 50 : 0);
            cPenTot[i] = Penetration.ComputeTotal(flagA[i], perA[i], perB[i], perC[i], perD[i], incA[i]);
            cPsDps[i] = MonsterPoisons.ComputeDpsFromPerMinute(acc[i], dblFac[i]);
            cPsSec[i] = MonsterPoisons.ComputeEffectiveSeconds(dblUps[i], dblFac[i], 1.0 + Math.Max(0, perB[i]) / 10.0);
            cMcRed[i] = ManaRecoveryRules.ComputeReducedBase(flatA[i], incA[i]);
            cMcInc[i] = ManaRecoveryRules.ComputeIncreasedScaled(cMcRed[i], incB[i]);
            cMcFin[i] = ManaRecoveryRules.ComputeFinalMultiplied(cMcInc[i], flagA[i] ? 0 : incC[i], flagB[i] ? 0 : incD[i]);
            cBpMax[i] = Game.ComputeBloodPhylacteryMax(maxLife[i], incA[i]);
            cBpGain[i] = Game.ComputeBloodPhylacteryGain(flatA[i], perA[i]);
            cFwMore[i] = Game.ComputeFarewellHeraldMorePct(Math.Clamp(incA[i], -10, 100), perB[i]);
            cUnlCh[i] = Game.ComputeUnlightSilhouetteAddedChaos(flatA[i], incB[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cAttrFin[i], AttributeModifiers.ComputeFinal(flatA[i], incA[i]));
            Assert.Equal(cAddLife[i], LifeManaPoolSources.ComputeAdditionalLife(level[i], perA[i], dex[i], perB[i], intel[i], perC[i], perD[i], perB[i]));
            Assert.Equal(cAddMana[i], LifeManaPoolSources.ComputeAdditionalMana(level[i], perA[i], intel[i], perC[i]));
            Assert.Equal(cStrMFlat[i], StrengthMana.Flat(str[i], perB[i]));
            Assert.Equal(cStrMMax[i], StrengthMana.Maximum(flatA[i] + 300, str[i], perB[i], incA[i]));
            Assert.Equal(cSuppCh[i], CharacterStats.ComputeSuppressionChance(incA[i], flagA[i]));
            Assert.Equal(cSplDdg[i], CharacterStats.ComputeSpellDodgeChance(Math.Max(0, perA[i]), incA[i], flagA[i]));
            Assert.Equal(cSuppEf[i], CharacterStats.ComputeSuppressionEffect(incB[i]));
            Assert.Equal(cDexSup[i], CharacterStats.ComputeDexSuppression(incA[i], dex[i], perB[i]));
            Assert.Equal(cAccMr[i], CharacterStats.ComputeAccuracyAfterMore(acc[i], incB[i]));
            Assert.Equal(cVersBlk[i], CharacterStats.ComputeVersatileMaxBlock(Math.Clamp(incA[i], 0, 100), flagA[i]));
            Assert.Equal(cAtkAcc[i], CharacterStats.ComputeAttackSpeedIncreased(incA[i], acc[i], perB[i]));
            Assert.Equal(cWrdFin[i], CharacterStats.ComputeWardFinal(decVal[i], decMore[i]));
            Assert.Equal(cDefMr[i], CharacterStats.ComputeDefenceMore(decVal[i], decMore[i]));
            Assert.Equal(cLrItem[i], LifeReservation.ComputeItemReserved((int)maxLife[i], incA[i]));
            Assert.Equal(cLrUnres[i], LifeReservation.ComputeUnreserved((int)maxLife[i], cLrItem[i], Math.Max(0, flatA[i])));
            Assert.Equal(cLrEs[i], LifeReservation.EnergyShield(Math.Max(0, flatA[i]), perA[i]));
            Assert.Equal(cChStd[i], ChargePanelStats.ComputeMaximum(perA[i], perB[i], perC[i], perD[i]));
            Assert.Equal(cChMir[i], ChargePanelStats.ComputeMirrored(flagA[i], flatA[i]));
            Assert.Equal(cAuCmd[i], AuraCatalog.ComputeCommanderSpeed(perA[i], incA[i], incB[i]));
            Assert.Equal(cAuDef[i], AuraCatalog.ComputeDefenceStatValue(flatA[i], incA[i], incB[i]));
            Assert.Equal(cAuGen[i], AuraCatalog.ComputeGeneralStatValue(flatA[i], incA[i], incB[i]));
            Assert.Equal(cArcRat[i], ArcaneMight.ComputeRatioPercent(flagA[i] ? 1 : 0, flagB[i] ? 1 : 0, Math.Max(0, incA[i]), Math.Max(0, incB[i]), Math.Max(0, incC[i]), flagC[i], Math.Max(0, incD[i]), flagA[i]));
            Assert.Equal(cArcInc[i], ArcaneMight.ComputeIncrease(cArcRat[i], incA[i], dblFac[i] * 20.0, flagA[i], flagB[i]), 10);
            Assert.Equal(cSplEff[i], SpellDamage.ComputeEffectivenessFactor(acc[i]), 12);
            Assert.Equal(cSplUse[i], SpellDamage.ComputeDisplayPerUse(dblMin[i], dblMax[i], dblFac[i]));
            Assert.Equal(cSplDps[i], SpellDamage.ComputeDisplayPerSecond(dblMin[i], dblMax[i], dblFac[i], dblUps[i]));
            Assert.Equal(cSplMore[i], PlayerHitDamage.ComputeSpellDamageMore(incA[i], incB[i], incC[i], incD[i], flagA[i], flagB[i], flagC[i], perA[i] * 2, flagA[i], incB[i]), 9);
            Assert.Equal(cPcMore[i], PlayerHitDamage.ComputePerCountMore(perA[i], Math.Max(0, perB[i])), 12);
            Assert.Equal(cRysBnd[i], PlayerHitDamage.ComputeRyslathaBound(dblMin[i], incA[i]), 9);
            Assert.Equal(cSupMore[i], GemSupportDamage.ComputeMoreFactor(incA[i]), 12);
            Assert.Equal(cWinSec[i], DamageTakenWindow.ComputeSeconds(tFrom[i], tUntil[i], tStart[i], tEnd[i], dblFac[i]), 9);
            Assert.Equal(cWinMov[i], DamageTakenWindow.ComputeMovingSeconds(tFrom[i], tUntil[i], tStart[i], tEnd[i], dblFac[i], moved[i], overlap[i]), 9);
            Assert.Equal(cImpCh[i], ImpaleStats.ComputeChance(incA[i]));
            Assert.Equal(cImpHts[i], ImpaleStats.ComputeHits(5, perA[i]));
            Assert.Equal(cImpDur[i], ImpaleStats.ComputeDuration(8.0, incB[i]), 10);
            Assert.Equal(cImpRef[i], ImpaleStats.AddReflected(Math.Max(0, flatA[i]), Math.Max(0, acc[i])));
            Assert.Equal(cLtDur[i], Lifetap.ComputeDurationSeconds(flatA[i] * 2), 12);
            Assert.Equal(cLtPaid[i], Lifetap.ComputeOngoingPaid(maxLife[i], dblFac[i], dblUps[i] * 5.0));
            Assert.Equal(cPsStk[i], IncomingAilmentEffects.ComputePerStackBonus(perA[i], Math.Max(-2, perB[i]), flagA[i] ? 50 : 0));
            Assert.Equal(cPenTot[i], Penetration.ComputeTotal(flagA[i], perA[i], perB[i], perC[i], perD[i], incA[i]));
            Assert.Equal(cPsDps[i], MonsterPoisons.ComputeDpsFromPerMinute(acc[i], dblFac[i]), 9);
            Assert.Equal(cPsSec[i], MonsterPoisons.ComputeEffectiveSeconds(dblUps[i], dblFac[i], 1.0 + Math.Max(0, perB[i]) / 10.0), 9);
            Assert.Equal(cMcRed[i], ManaRecoveryRules.ComputeReducedBase(flatA[i], incA[i]));
            Assert.Equal(cMcInc[i], ManaRecoveryRules.ComputeIncreasedScaled(cMcRed[i], incB[i]));
            Assert.Equal(cMcFin[i], ManaRecoveryRules.ComputeFinalMultiplied(cMcInc[i], flagA[i] ? 0 : incC[i], flagB[i] ? 0 : incD[i]));
            Assert.Equal(cBpMax[i], Game.ComputeBloodPhylacteryMax(maxLife[i], incA[i]));
            Assert.Equal(cBpGain[i], Game.ComputeBloodPhylacteryGain(flatA[i], perA[i]));
            Assert.Equal(cFwMore[i], Game.ComputeFarewellHeraldMorePct(Math.Clamp(incA[i], -10, 100), perB[i]));
            Assert.Equal(cUnlCh[i], Game.ComputeUnlightSilhouetteAddedChaos(flatA[i], incB[i]));
        }
        swTable.Stop();
        output.WriteLine($"Batch 11 CharacterAndCombat ({cases:N0} cases x50): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_12_CoreCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(1212);

        var acc = new int[cases];
        var incA = new int[cases];
        var incB = new int[cases];
        var incC = new int[cases];
        var incD = new int[cases];
        var incE = new int[cases];
        var flagA = new bool[cases];
        var flagB = new bool[cases];
        var flagC = new bool[cases];
        var maxLife = new uint[cases];
        var maxEs = new uint[cases];
        var curPool = new uint[cases];
        var capPool = new uint[cases];
        var amtInt = new int[cases];
        var pctA = new int[cases];
        var pctB = new int[cases];
        var level = new int[cases];
        var areaLevel = new int[cases];
        var dblA = new double[cases];
        var dblB = new double[cases];
        var dblC = new double[cases];
        var dblD = new double[cases];
        var dblE = new double[cases];
        var rawPct = new int[cases];
        var dmgLong = new long[cases];

        for (int i = 0; i < cases; i++)
        {
            acc[i] = i % 25 == 0 ? 0 : rng.Next(-100, 12_000);
            incA[i] = rng.Next(-120, 350);
            incB[i] = rng.Next(-120, 350);
            incC[i] = rng.Next(-120, 350);
            incD[i] = rng.Next(-120, 350);
            incE[i] = rng.Next(-120, 350);
            flagA[i] = (i & 1) == 0;
            flagB[i] = (i & 2) == 0;
            flagC[i] = (i & 4) == 0;
            maxLife[i] = (uint)rng.Next(100, 25_000);
            maxEs[i] = (uint)rng.Next(0, 15_000);
            curPool[i] = (uint)rng.Next(1, (int)maxLife[i] + 1);
            capPool[i] = (uint)rng.Next(1, (int)maxLife[i] + 500);
            amtInt[i] = i % 20 == 0 ? -50 : rng.Next(0, 20_000);
            pctA[i] = rng.Next(-20, 120);
            pctB[i] = rng.Next(0, 100);
            level[i] = rng.Next(0, 105);
            areaLevel[i] = rng.Next(0, 86);
            dblA[i] = i % 20 == 0 ? 0.0 : rng.NextDouble() * 4000.0;
            dblB[i] = rng.NextDouble() * 1500.0;
            dblC[i] = 0.25 + rng.NextDouble() * 3.5;
            dblD[i] = rng.NextDouble() * 2.0;
            dblE[i] = rng.NextDouble() * 10.0;
            rawPct[i] = rng.Next(-150, 800);
            dmgLong[i] = rng.Next(0, 50_000);
        }

        var cTgtAcc = new int[cases];
        var cPrgXp = new uint[cases];
        var cPrgPas = new int[cases];
        var cPrgPty = new double[cases];
        var cHrFin = new double[cases];
        var cHrPen = new int[cases];
        var cEsAbs = new uint[cases];
        var cEsMax = new uint[cases];
        var cEsRgM = new double[cases];
        var cEsPrd = new double[cases];
        var cEsAdv = new double[cases];
        var cMapRc = new double[cases];
        var cLfRgM = new double[cases];
        var cGrsLf = new double[cases];
        var cLfEsS = new double[cases];
        var cPpEs = new double[cases];
        var cIncEs = new uint[cases];
        var cIncDb = new double[cases];
        var cStThr = new double[cases];
        var cStRaw = new double[cases];
        var cStFin = new double[cases];
        var cChPhy = new int[cases];
        var cChEle = new int[cases];
        var cChRem = new int[cases];
        var cRupMr = new double[cases];
        var cRupDr = new double[cases];
        var cCdFin = new int[cases];
        var cFlInL = new uint[cases];
        var cFlInM = new uint[cases];
        var cFlLl = new double[cases];
        var cFlOt = new double[cases];
        var cFlIp = new double[cases];
        var cFlCr = new double[cases];
        var cFlCp = new double[cases];
        var cFlEx = new double[cases];
        var cDrIiq = new double[cases];
        var cDrIir = new double[cases];
        var cDrPen = new double[cases];
        var cDrRf = new double[cases];
        var cDrRc = new double[cases];
        var cDrGr = new double[cases];
        var cDrGb = new double[cases];
        var cMExe = new int[cases];
        var cMLch = new double[cases];
        var cDsLf = new double[cases];
        var cDsWc = new double[cases];
        var cWdAb = new int[cases];
        var cAilPm = new int[cases];
        var cAilDm = new double[cases];
        var cAilBd = new double[cases];
        var cCrpRc = new int[cases];
        var cAilDd = new int[cases];
        var cEnLch = new double[cases];
        var cMnDeg = new double[cases];
        var cNbReg = new double[cases];
        var cExtFc = new double[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cTgtAcc[i] = TargetAccuracy.AgainstTarget(acc[i], incA[i], incB[i], flagA[i], flagB[i], incC[i]);
            cPrgXp[i] = Progression.ComputeMonsterExperience(amtInt[i], incA[i], dblC[i], dblD[i], Math.Min(1.0, dblD[i]), dblC[i]);
            cPrgPas[i] = Progression.PassivePoints(level[i], Math.Max(1, pctB[i] % 5));
            cPrgPty[i] = Progression.ComputePartyShare(1 + (i % 6), Math.Max(1, level[i]), i % 30 == 0 ? 0.0 : dblA[i] * 100.0);
            cHrFin[i] = HitResistances.ComputeFinalValue(incA[i], flagA[i], pctA[i]);
            cHrPen[i] = HitResistances.ComputeEffectivePenetration(pctA[i], pctB[i], incB[i], flagA[i], flagB[i]);
            cEsAbs[i] = EnergyShield.ComputeAbsorbed(maxEs[i], amtInt[i], flagA[i]);
            cEsMax[i] = EnergyShield.Max(amtInt[i], incA[i]);
            cEsRgM[i] = EnergyShield.ComputeRegenerationMultiplier(flagA[i], incA[i], incB[i], dblC[i]);
            cEsPrd[i] = EnergyShield.ComputePredictionPerMinute(dblA[i], dblB[i], flagA[i]);
            cEsAdv[i] = EnergyShield.ComputeAdvanceChange(dblD[i], dblA[i], dblE[i], dblB[i], dblE[i] * 0.5);
            cMapRc[i] = PanelStats.ComputeMapRecoveryMultiplier(incA[i]);
            cLfRgM[i] = PanelStats.ComputeLifeRegenerationMultiplier(flagA[i], incA[i], incB[i], dblC[i]);
            cGrsLf[i] = PanelStats.ComputeGrossLifeRegenerationPerMinute(flagA[i], dblA[i], maxLife[i], pctA[i], incA[i], dblC[i], incB[i], dblD[i]);
            cLfEsS[i] = PanelStats.ComputeLifeToEsShareRegen(dblA[i], maxEs[i], pctA[i], pctB[i], dblC[i]);
            cPpEs[i] = PanelStats.ComputePiousPathEsRegen(dblA[i], incA[i], dblC[i]);
            cIncEs[i] = IncomingResourceDefences.Maximum(maxEs[i], maxLife[i], curPool[i], incA[i], pctB[i], Math.Max(0, pctA[i]));
            cIncDb[i] = IncomingResourceDefences.ComputeDotBypassCarry(dblD[i], amtInt[i], pctA[i]);
            cStThr[i] = PlayerHitRecovery.ComputeStunThreshold(maxLife[i], maxEs[i], pctB[i], incA[i]);
            cStRaw[i] = PlayerHitRecovery.ComputeStunRawChance(dblA[i], i % 25 == 0 ? 0.0 : cStThr[i]);
            cStFin[i] = PlayerHitRecovery.ComputeStunFinalChance(cStRaw[i], pctA[i], flagA[i]);
            cChPhy[i] = ChargeEffects.ComputePhysicalReduction(flagA[i], pctA[i]);
            cChEle[i] = ChargeEffects.ComputeElementalReduction(pctA[i]);
            cChRem[i] = ChargeEffects.ComputeRemovableCount(pctB[i], Math.Max(0, pctA[i]));
            cRupMr[i] = MonsterRuptures.ComputeMore(i % 5, dblB[i]);
            cRupDr[i] = MonsterRuptures.ComputeDuration(dblC[i]);
            cCdFin[i] = SingleUseCooldown.ComputeFinalRecoveryPct(incA[i], incB[i], incC[i], incD[i], incE[i]);
            cFlInL[i] = FlaskRecovery.ComputeInstantLife(curPool[i], dblA[i], dblB[i], maxLife[i], capPool[i]);
            cFlInM[i] = FlaskRecovery.ComputeInstantMana(curPool[i], dblA[i], dblB[i], amtInt[i]);
            cFlLl[i] = FlaskRecovery.ComputeLowLifeMore(flagA[i], incA[i]);
            cFlOt[i] = FlaskRecovery.ComputeOverTime(dblA[i], pctB[i], incA[i]);
            cFlIp[i] = FlaskRecovery.ComputeInstantPortion(dblA[i], pctB[i]);
            cFlCr[i] = FlaskRecovery.ComputeCommonRate(incA[i], incB[i]);
            cFlCp[i] = FlaskRecovery.ComputeCrossPoolRemoval(dblA[i], pctB[i]);
            cFlEx[i] = FlaskRecovery.ComputeExtraLife(curPool[i], maxLife[i], dblA[i], pctB[i]);
            cDrIiq[i] = ItemDrops.EffectivePlayerIiq(rawPct[i]);
            cDrIir[i] = ItemDrops.EffectivePlayerIir(rawPct[i]);
            cDrPen[i] = ItemDrops.ComputeDropPenalty(flagA[i], level[i], areaLevel[i], 68, 2, 2.5);
            cDrRf[i] = ItemDrops.ComputeRarityFactor(rawPct[i], dblC[i]);
            cDrRc[i] = ItemDrops.ComputeRarityChanceScaled(dblD[i] * 0.25, cDrRf[i]);
            cDrGr[i] = ItemDrops.GoldRarityScale(rawPct[i]);
            cDrGb[i] = ItemDrops.GoldBaseForLevel(level[i]);
            cMExe[i] = MonsterModEffects.ComputeExecutionerPct(pctB[i], curPool[i], i % 25 == 0 ? 0u : maxLife[i]);
            cMLch[i] = MonsterModEffects.ComputeMonsterLeechAmount(dmgLong[i], pctA[i] * 5, dmgLong[i] / 2, pctB[i] * 4, dblA[i], pctA[i] * 3, dblB[i], pctB[i] * 2);
            cDsLf[i] = DamageStats.ComputeLifeAddedFire(amtInt[i], pctA[i]);
            cDsWc[i] = DamageStats.ComputeWardAddedChaos(amtInt[i], pctA[i]);
            cWdAb[i] = WardState.ComputeAbsorbed(maxEs[i], Math.Max(0, amtInt[i]), Math.Min(Math.Max(0, amtInt[i]), Math.Max(0, pctA[i])));
            cAilPm[i] = AilmentPanelStats.PerMinute(i % 25 == 0 ? -10.0 : dblA[i]);
            cAilDm[i] = AilmentPanelStats.ComputeDotMultiplier(flagA[i], incA[i], incB[i]);
            cAilBd[i] = AilmentPanelStats.ComputeBaseDps(dblA[i], pctB[i], dblC[i]);
            cCrpRc[i] = Game.ComputeCorpseMasteryLifeRecovery(maxLife[i], pctA[i]);
            cAilDd[i] = Game.ComputeAilmentTypesDoubleDamageChance(pctA[i], i % 7);
            cEnLch[i] = Game.ComputeEnemyElementalLeechAmount(dblA[i], pctA[i] * 5, dblB[i], pctB[i] * 5, dblC[i] * 200.0, pctA[i] * 2);
            cMnDeg[i] = Game.ComputeManaDegenPerSecond(amtInt[i], flagA[i]);
            cNbReg[i] = Game.ComputeNearbyEnemyRegenFactor(incA[i]);
            cExtFc[i] = Game.ComputeExtinguishedDamageFactor(flagA[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cTgtAcc[i], TargetAccuracy.AgainstTarget(acc[i], incA[i], incB[i], flagA[i], flagB[i], incC[i]));
            Assert.Equal(cPrgXp[i], Progression.ComputeMonsterExperience(amtInt[i], incA[i], dblC[i], dblD[i], Math.Min(1.0, dblD[i]), dblC[i]));
            Assert.Equal(cPrgPas[i], Progression.PassivePoints(level[i], Math.Max(1, pctB[i] % 5)));
            Assert.Equal(cPrgPty[i], Progression.ComputePartyShare(1 + (i % 6), Math.Max(1, level[i]), i % 30 == 0 ? 0.0 : dblA[i] * 100.0), 12);
            Assert.Equal(cHrFin[i], HitResistances.ComputeFinalValue(incA[i], flagA[i], pctA[i]), 12);
            Assert.Equal(cHrPen[i], HitResistances.ComputeEffectivePenetration(pctA[i], pctB[i], incB[i], flagA[i], flagB[i]));
            Assert.Equal(cEsAbs[i], EnergyShield.ComputeAbsorbed(maxEs[i], amtInt[i], flagA[i]));
            Assert.Equal(cEsMax[i], EnergyShield.Max(amtInt[i], incA[i]));
            Assert.Equal(cEsRgM[i], EnergyShield.ComputeRegenerationMultiplier(flagA[i], incA[i], incB[i], dblC[i]), 12);
            Assert.Equal(cEsPrd[i], EnergyShield.ComputePredictionPerMinute(dblA[i], dblB[i], flagA[i]), 12);
            Assert.Equal(cEsAdv[i], EnergyShield.ComputeAdvanceChange(dblD[i], dblA[i], dblE[i], dblB[i], dblE[i] * 0.5), 10);
            Assert.Equal(cMapRc[i], PanelStats.ComputeMapRecoveryMultiplier(incA[i]), 12);
            Assert.Equal(cLfRgM[i], PanelStats.ComputeLifeRegenerationMultiplier(flagA[i], incA[i], incB[i], dblC[i]), 12);
            Assert.Equal(cGrsLf[i], PanelStats.ComputeGrossLifeRegenerationPerMinute(flagA[i], dblA[i], maxLife[i], pctA[i], incA[i], dblC[i], incB[i], dblD[i]), 8);
            Assert.Equal(cLfEsS[i], PanelStats.ComputeLifeToEsShareRegen(dblA[i], maxEs[i], pctA[i], pctB[i], dblC[i]), 8);
            Assert.Equal(cPpEs[i], PanelStats.ComputePiousPathEsRegen(dblA[i], incA[i], dblC[i]), 9);
            Assert.Equal(cIncEs[i], IncomingResourceDefences.Maximum(maxEs[i], maxLife[i], curPool[i], incA[i], pctB[i], Math.Max(0, pctA[i])));
            Assert.Equal(cIncDb[i], IncomingResourceDefences.ComputeDotBypassCarry(dblD[i], amtInt[i], pctA[i]), 9);
            Assert.Equal(cStThr[i], PlayerHitRecovery.ComputeStunThreshold(maxLife[i], maxEs[i], pctB[i], incA[i]), 9);
            Assert.Equal(cStRaw[i], PlayerHitRecovery.ComputeStunRawChance(dblA[i], i % 25 == 0 ? 0.0 : cStThr[i]), 10);
            Assert.Equal(cStFin[i], PlayerHitRecovery.ComputeStunFinalChance(cStRaw[i], pctA[i], flagA[i]), 10);
            Assert.Equal(cChPhy[i], ChargeEffects.ComputePhysicalReduction(flagA[i], pctA[i]));
            Assert.Equal(cChEle[i], ChargeEffects.ComputeElementalReduction(pctA[i]));
            Assert.Equal(cChRem[i], ChargeEffects.ComputeRemovableCount(pctB[i], Math.Max(0, pctA[i])));
            Assert.Equal(cRupMr[i], MonsterRuptures.ComputeMore(i % 5, dblB[i]), 12);
            Assert.Equal(cRupDr[i], MonsterRuptures.ComputeDuration(dblC[i]), 12);
            Assert.Equal(cCdFin[i], SingleUseCooldown.ComputeFinalRecoveryPct(incA[i], incB[i], incC[i], incD[i], incE[i]));
            Assert.Equal(cFlInL[i], FlaskRecovery.ComputeInstantLife(curPool[i], dblA[i], dblB[i], maxLife[i], capPool[i]));
            Assert.Equal(cFlInM[i], FlaskRecovery.ComputeInstantMana(curPool[i], dblA[i], dblB[i], amtInt[i]));
            Assert.Equal(cFlLl[i], FlaskRecovery.ComputeLowLifeMore(flagA[i], incA[i]), 12);
            Assert.Equal(cFlOt[i], FlaskRecovery.ComputeOverTime(dblA[i], pctB[i], incA[i]), 9);
            Assert.Equal(cFlIp[i], FlaskRecovery.ComputeInstantPortion(dblA[i], pctB[i]), 9);
            Assert.Equal(cFlCr[i], FlaskRecovery.ComputeCommonRate(incA[i], incB[i]), 12);
            Assert.Equal(cFlCp[i], FlaskRecovery.ComputeCrossPoolRemoval(dblA[i], pctB[i]), 9);
            Assert.Equal(cFlEx[i], FlaskRecovery.ComputeExtraLife(curPool[i], maxLife[i], dblA[i], pctB[i]), 9);
            Assert.Equal(cDrIiq[i], ItemDrops.EffectivePlayerIiq(rawPct[i]), 12);
            Assert.Equal(cDrIir[i], ItemDrops.EffectivePlayerIir(rawPct[i]), 10);
            Assert.Equal(cDrPen[i], ItemDrops.ComputeDropPenalty(flagA[i], level[i], areaLevel[i], 68, 2, 2.5), 12);
            Assert.Equal(cDrRf[i], ItemDrops.ComputeRarityFactor(rawPct[i], dblC[i]), 10);
            Assert.Equal(cDrRc[i], ItemDrops.ComputeRarityChanceScaled(dblD[i] * 0.25, cDrRf[i]), 12);
            Assert.Equal(cDrGr[i], ItemDrops.GoldRarityScale(rawPct[i]), 12);
            Assert.Equal(cDrGb[i], ItemDrops.GoldBaseForLevel(level[i]), 12);
            Assert.Equal(cMExe[i], MonsterModEffects.ComputeExecutionerPct(pctB[i], curPool[i], i % 25 == 0 ? 0u : maxLife[i]));
            Assert.Equal(cMLch[i], MonsterModEffects.ComputeMonsterLeechAmount(dmgLong[i], pctA[i] * 5, dmgLong[i] / 2, pctB[i] * 4, dblA[i], pctA[i] * 3, dblB[i], pctB[i] * 2), 9);
            Assert.Equal(cDsLf[i], DamageStats.ComputeLifeAddedFire(amtInt[i], pctA[i]), 9);
            Assert.Equal(cDsWc[i], DamageStats.ComputeWardAddedChaos(amtInt[i], pctA[i]), 12);
            Assert.Equal(cWdAb[i], WardState.ComputeAbsorbed(maxEs[i], Math.Max(0, amtInt[i]), Math.Min(Math.Max(0, amtInt[i]), Math.Max(0, pctA[i]))));
            Assert.Equal(cAilPm[i], AilmentPanelStats.PerMinute(i % 25 == 0 ? -10.0 : dblA[i]));
            Assert.Equal(cAilDm[i], AilmentPanelStats.ComputeDotMultiplier(flagA[i], incA[i], incB[i]), 12);
            Assert.Equal(cAilBd[i], AilmentPanelStats.ComputeBaseDps(dblA[i], pctB[i], dblC[i]), 9);
            Assert.Equal(cCrpRc[i], Game.ComputeCorpseMasteryLifeRecovery(maxLife[i], pctA[i]));
            Assert.Equal(cAilDd[i], Game.ComputeAilmentTypesDoubleDamageChance(pctA[i], i % 7));
            Assert.Equal(cEnLch[i], Game.ComputeEnemyElementalLeechAmount(dblA[i], pctA[i] * 5, dblB[i], pctB[i] * 5, dblC[i] * 200.0, pctA[i] * 2), 9);
            Assert.Equal(cMnDeg[i], Game.ComputeManaDegenPerSecond(amtInt[i], flagA[i]), 10);
            Assert.Equal(cNbReg[i], Game.ComputeNearbyEnemyRegenFactor(incA[i]), 12);
            Assert.Equal(cExtFc[i], Game.ComputeExtinguishedDamageFactor(flagA[i]), 12);
        }
        swTable.Stop();
        output.WriteLine($"Batch 12 CoreCombat ({cases:N0} cases x56): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_13_CoreCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(1313);

        var rawPctL = new long[cases];
        var baseSec = new double[cases];
        var incA = new int[cases];
        var incB = new int[cases];
        var incC = new int[cases];
        var incD = new int[cases];
        var stacks = new int[cases];
        var ignored = new int[cases];
        var maxPool = new uint[cases];
        var tNow = new double[cases];
        var tUntil = new double[cases];
        var tPaid = new double[cases];
        var dblA = new double[cases];
        var dblB = new double[cases];
        var dblC = new double[cases];
        var dblD = new double[cases];
        var dblE = new double[cases];
        var intA = new int[cases];
        var intB = new int[cases];
        var intC = new int[cases];
        var intD = new int[cases];
        var flagA = new bool[cases];
        var decA = new decimal[cases];
        var decB = new decimal[cases];

        for (int i = 0; i < cases; i++)
        {
            rawPctL[i] = rng.Next(-150, 400);
            baseSec[i] = 0.2 + rng.NextDouble() * 12.0;
            incA[i] = rng.Next(-120, 350);
            incB[i] = rng.Next(-120, 350);
            incC[i] = rng.Next(-90, 250);
            incD[i] = rng.Next(-90, 250);
            stacks[i] = rng.Next(-2, 40);
            ignored[i] = rng.Next(-1, 10);
            maxPool[i] = i % 25 == 0 ? 0u : (uint)rng.Next(50, 25_000);
            tNow[i] = rng.NextDouble() * 500.0;
            tUntil[i] = tNow[i] + (i % 8 == 0 ? -5.0 : rng.NextDouble() * 20.0);
            tPaid[i] = tNow[i] - (i % 6 == 0 ? -2.0 : rng.NextDouble() * 10.0);
            dblA[i] = rng.NextDouble() * 2000.0;
            dblB[i] = 0.25 + rng.NextDouble() * 4.0;
            dblC[i] = 0.1 + rng.NextDouble() * 3.0;
            dblD[i] = rng.NextDouble() * 100.0;
            dblE[i] = -0.5 + rng.NextDouble() * 2.0;
            intA[i] = rng.Next(-50, 5000);
            intB[i] = rng.Next(0, 120);
            intC[i] = rng.Next(-30, 150);
            intD[i] = rng.Next(0, 15);
            flagA[i] = (i & 1) == 0;
            decA[i] = rng.Next(0, 5000);
            decB[i] = rng.Next(-20, 40);
        }

        var cTcEff = new double[cases];
        var cTcDb = new double[cases];
        var cTcCd = new double[cases];
        var cTcBn = new double[cases];
        var cTcRm = new double[cases];
        var cUfDr = new double[cases];
        var cUfOn = new double[cases];
        var cUfEx = new double[cases];
        var cUfBs = new double[cases];
        var cFlGn = new int[cases];
        var cFlRr = new double[cases];
        var cFlQr = new double[cases];
        var cImSc = new int[cases];
        var cImSb = new int[cases];
        var cImAr = new int[cases];
        var cImLv = new int[cases];
        var cAlCc = new int[cases];
        var cAlSc = new int[cases];
        var cAlEm = new double[cases];
        var cAlNd = new double[cases];
        var cAlSd = new double[cases];
        var cAlTc = new double[cases];
        var cIgDm = new double[cases];
        var cIgEs = new double[cases];
        var cIgCc = new int[cases];
        var cIgSt = new int[cases];
        var cCnUn = new double[cases];
        var cCnSg = new double[cases];
        var cCnSm = new double[cases];
        var cEdLc = new double[cases];
        var cEdKt = new double[cases];
        var cTtRd = new int[cases];
        var cTtSl = new int[cases];
        var cCgMn = new int[cases];
        var cSwUn = new double[cases];
        var cRcSg = new double[cases];
        var cHtMr = new double[cases];
        var cHtMx = new double[cases];
        var cHtSp = new double[cases];
        var cLcMi = new double[cases];
        var cLcMs = new double[cases];
        var cLcWr = new int[cases];
        var cLcRl = new decimal[cases];
        var cLcCg = new double[cases];
        var cLcIp = new double[cases];
        var cLcEx = new double[cases];
        var cLcDp = new int[cases];
        var cLcAc = new double[cases];
        var cW11Cd = new int[cases];
        var cW11Pf = new int[cases];
        var cW11Ld = new double[cases];
        var cW11Ed = new double[cases];
        var cW11Cf = new int[cases];
        var cW11Lm = new int[cases];
        var cW11El = new double[cases];
        var cW11As = new int[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cTcEff[i] = Tinctures.ComputeEffectMultiplier(rawPctL[i]);
            cTcDb[i] = Tinctures.ComputeDebuffInterval(baseSec[i], incA[i], incB[i], incC[i]);
            cTcCd[i] = Tinctures.ComputeCooldownSeconds(baseSec[i], incA[i], incB[i]);
            cTcBn[i] = Tinctures.BurnPerSecond(stacks[i], maxPool[i], ignored[i]);
            cTcRm[i] = Tinctures.ComputeCooldownRemaining(tUntil[i], tNow[i]);
            cUfDr[i] = UtilityFlasks.ComputeDurationSeconds(baseSec[i], incA[i], incB[i], intB[i] % 31, incC[i]);
            cUfOn[i] = UtilityFlasks.ComputeOnslaughtEffect(dblB[i], incA[i]);
            cUfEx[i] = UtilityFlasks.ComputeExpiryDeadline(tNow[i], tUntil[i], dblB[i]);
            cUfBs[i] = UtilityFlasks.ComputeBaseSeconds(intB[i]);
            cFlGn[i] = Flasks.ComputeGainedCharges(intB[i], 80, intD[i]);
            cFlRr[i] = Flasks.ComputeRecoveryRate(dblA[i], baseSec[i]);
            cFlQr[i] = Flasks.ComputeQueueRate((i % 2) + 1, dblA[i], dblD[i], dblC[i] * 50.0, tNow[i], tUntil[i]);
            cImSc[i] = ItemModStats.Scale(intA[i], rawPctL[i]);
            cImSb[i] = ItemModStats.ComputeShieldBlock(flagA[i], intB[i] % 35, intD[i], incA[i]);
            cImAr[i] = ItemModStats.ComputeAttributeRequirement(intB[i], intC[i], incA[i], incB[i]);
            cImLv[i] = ItemModStats.ComputeModLevelRequirement(intB[i]);
            cAlCc[i] = MonsterElementalAilments.ComputeChillCap(i % 3 == 0 ? 0 : intB[i] % 50);
            cAlSc[i] = MonsterElementalAilments.ComputeShockCap(flagA[i], intC[i]);
            cAlEm[i] = MonsterElementalAilments.ComputeEffectModifier(incA[i], incB[i], incC[i]);
            cAlNd[i] = MonsterElementalAilments.ComputeWithoutDamageMagnitude(50, intD[i] + 5, dblB[i]);
            cAlSd[i] = MonsterElementalAilments.ComputeScaledDuration(baseSec[i], incA[i], incB[i], intB[i], intD[i]);
            cAlTc[i] = MonsterElementalAilments.ComputeThawChillDuration(incA[i], incB[i]);
            cIgDm[i] = MonsterIgnites.ComputeDpsFromPerMinute(Math.Max(0, intA[i]), dblB[i]);
            cIgEs[i] = MonsterIgnites.ComputeEffectiveSeconds(baseSec[i], dblB[i], dblC[i]);
            cIgCc[i] = MonsterIgnites.ComputeChanceClamped(rawPctL[i]);
            cIgSt[i] = MonsterIgnites.ComputeStacksAllowed(incC[i]);
            cCnUn[i] = MonsterContagion.ComputeEffectiveUntil(tNow[i], baseSec[i], dblB[i]);
            cCnSg[i] = MonsterContagion.ComputeSegmentDamage(dblA[i], baseSec[i], dblE[i]);
            cCnSm[i] = MonsterContagion.ComputeSampleTime(tPaid[i], tNow[i], dblE[i]);
            cEdLc[i] = MonsterEssenceDrain.ComputeSegmentLeech(dblA[i], intB[i]);
            cEdKt[i] = MonsterEssenceDrain.ComputeKillTime(tNow[i], tNow[i] + baseSec[i], dblA[i] + 100.0, dblD[i], dblB[i] * 50.0);
            cTtRd[i] = TotemState.ComputeRedirectShare(Math.Max(0, intA[i]), intC[i], maxPool[i]);
            cTtSl[i] = TotemState.ComputeSharedLimit(intD[i], intB[i] % 10, intC[i] % 5);
            cCgMn[i] = Charges.ComputeMinimumClamped(intD[i] % 5, intC[i] % 4, intB[i] % 10);
            cSwUn[i] = SpiderWebState.ComputeUntil(tNow[i], baseSec[i], dblB[i]);
            cRcSg[i] = RecoupRecovery.ComputeSegmentGain(tNow[i], tUntil[i], tPaid[i], dblD[i]);
            cHtMr[i] = PlayerHitDamage.ComputeMoreFactor(incA[i]);
            cHtMx[i] = PlayerHitDamage.ComputeMaxBoundScaled(dblD[i], dblD[i] + dblA[i], incA[i]);
            cHtSp[i] = PlayerHitDamage.ComputeSpellScaleFactor(incA[i], dblB[i], dblC[i]);
            cLcMi[i] = LeechLimits.ComputeMaxPerInstance(maxPool[i], decA[i]);
            cLcMs[i] = LeechLimits.ComputeMaxPerSecond(maxPool[i], decA[i]);
            cLcWr[i] = LeechLimits.OfPool(maxPool[i], decA[i]);
            cLcRl[i] = LeechLimits.ComputeReservedLifeInstanceInc(intA[i], maxPool[i], decB[i]);
            cLcCg[i] = LeechRecoveryState.ComputeClampedGrant(dblA[i] - 200.0, dblD[i] * 10.0);
            cLcIp[i] = LeechRecoveryState.ComputeInstantPortion(dblA[i], intC[i]);
            cLcEx[i] = LeechRecoveryState.ComputeInstanceExpiry(tNow[i], dblA[i], dblB[i] * 10.0);
            cLcDp[i] = LeechRecoveryState.ComputeDisplayPerMinute(dblD[i], dblB[i], dblA[i], dblC[i]);
            cLcAc[i] = LeechRecoveryState.ComputeAccruedRecovery(baseSec[i], dblD[i], dblB[i], dblA[i], dblC[i]);
            cW11Cd[i] = Game.ComputeDamageVsCursedPerCurse(intC[i], intD[i] - 2);
            cW11Pf[i] = Game.ComputePhysAsFirePerLifeReserved(intB[i], intD[i] % 8);
            cW11Ld[i] = Game.ComputeLifeDegenPerSecondNotInGrace(maxPool[i], intC[i], flagA[i]);
            cW11Ed[i] = Game.ComputeEsDegenPerSecondNotInGrace(maxPool[i], intC[i], flagA[i]);
            cW11Cf[i] = Game.ComputeColdTakenPerFrenzy(intC[i], intD[i] - 2);
            cW11Lm[i] = Game.ComputeLose10PctMaxMana(maxPool[i]);
            cW11El[i] = Game.ComputeEnemyPhysChaosLeech(dblA[i], intC[i], dblD[i], intB[i]);
            cW11As[i] = Game.ComputeAbyssJewelScaledStat(intA[i], incA[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cTcEff[i], Tinctures.ComputeEffectMultiplier(rawPctL[i]), 12);
            Assert.Equal(cTcDb[i], Tinctures.ComputeDebuffInterval(baseSec[i], incA[i], incB[i], incC[i]), 12);
            Assert.Equal(cTcCd[i], Tinctures.ComputeCooldownSeconds(baseSec[i], incA[i], incB[i]), 12);
            Assert.Equal(cTcBn[i], Tinctures.BurnPerSecond(stacks[i], maxPool[i], ignored[i]), 10);
            Assert.Equal(cTcRm[i], Tinctures.ComputeCooldownRemaining(tUntil[i], tNow[i]), 12);
            Assert.Equal(cUfDr[i], UtilityFlasks.ComputeDurationSeconds(baseSec[i], incA[i], incB[i], intB[i] % 31, incC[i]), 10);
            Assert.Equal(cUfOn[i], UtilityFlasks.ComputeOnslaughtEffect(dblB[i], incA[i]), 12);
            Assert.Equal(cUfEx[i], UtilityFlasks.ComputeExpiryDeadline(tNow[i], tUntil[i], dblB[i]), 12);
            Assert.Equal(cUfBs[i], UtilityFlasks.ComputeBaseSeconds(intB[i]), 12);
            Assert.Equal(cFlGn[i], Flasks.ComputeGainedCharges(intB[i], 80, intD[i]));
            Assert.Equal(cFlRr[i], Flasks.ComputeRecoveryRate(dblA[i], baseSec[i]), 10);
            Assert.Equal(cFlQr[i], Flasks.ComputeQueueRate((i % 2) + 1, dblA[i], dblD[i], dblC[i] * 50.0, tNow[i], tUntil[i]), 10);
            Assert.Equal(cImSc[i], ItemModStats.Scale(intA[i], rawPctL[i]));
            Assert.Equal(cImSb[i], ItemModStats.ComputeShieldBlock(flagA[i], intB[i] % 35, intD[i], incA[i]));
            Assert.Equal(cImAr[i], ItemModStats.ComputeAttributeRequirement(intB[i], intC[i], incA[i], incB[i]));
            Assert.Equal(cImLv[i], ItemModStats.ComputeModLevelRequirement(intB[i]));
            Assert.Equal(cAlCc[i], MonsterElementalAilments.ComputeChillCap(i % 3 == 0 ? 0 : intB[i] % 50));
            Assert.Equal(cAlSc[i], MonsterElementalAilments.ComputeShockCap(flagA[i], intC[i]));
            Assert.Equal(cAlEm[i], MonsterElementalAilments.ComputeEffectModifier(incA[i], incB[i], incC[i]), 12);
            Assert.Equal(cAlNd[i], MonsterElementalAilments.ComputeWithoutDamageMagnitude(50, intD[i] + 5, dblB[i]), 12);
            Assert.Equal(cAlSd[i], MonsterElementalAilments.ComputeScaledDuration(baseSec[i], incA[i], incB[i], intB[i], intD[i]), 10);
            Assert.Equal(cAlTc[i], MonsterElementalAilments.ComputeThawChillDuration(incA[i], incB[i]), 12);
            Assert.Equal(cIgDm[i], MonsterIgnites.ComputeDpsFromPerMinute(Math.Max(0, intA[i]), dblB[i]), 10);
            Assert.Equal(cIgEs[i], MonsterIgnites.ComputeEffectiveSeconds(baseSec[i], dblB[i], dblC[i]), 10);
            Assert.Equal(cIgCc[i], MonsterIgnites.ComputeChanceClamped(rawPctL[i]));
            Assert.Equal(cIgSt[i], MonsterIgnites.ComputeStacksAllowed(incC[i]));
            Assert.Equal(cCnUn[i], MonsterContagion.ComputeEffectiveUntil(tNow[i], baseSec[i], dblB[i]), 12);
            Assert.Equal(cCnSg[i], MonsterContagion.ComputeSegmentDamage(dblA[i], baseSec[i], dblE[i]), 9);
            Assert.Equal(cCnSm[i], MonsterContagion.ComputeSampleTime(tPaid[i], tNow[i], dblE[i]), 12);
            Assert.Equal(cEdLc[i], MonsterEssenceDrain.ComputeSegmentLeech(dblA[i], intB[i]), 12);
            Assert.Equal(cEdKt[i], MonsterEssenceDrain.ComputeKillTime(tNow[i], tNow[i] + baseSec[i], dblA[i] + 100.0, dblD[i], dblB[i] * 50.0), 12);
            Assert.Equal(cTtRd[i], TotemState.ComputeRedirectShare(Math.Max(0, intA[i]), intC[i], maxPool[i]));
            Assert.Equal(cTtSl[i], TotemState.ComputeSharedLimit(intD[i], intB[i] % 10, intC[i] % 5));
            Assert.Equal(cCgMn[i], Charges.ComputeMinimumClamped(intD[i] % 5, intC[i] % 4, intB[i] % 10));
            Assert.Equal(cSwUn[i], SpiderWebState.ComputeUntil(tNow[i], baseSec[i], dblB[i]), 12);
            Assert.Equal(cRcSg[i], RecoupRecovery.ComputeSegmentGain(tNow[i], tUntil[i], tPaid[i], dblD[i]), 9);
            Assert.Equal(cHtMr[i], PlayerHitDamage.ComputeMoreFactor(incA[i]), 12);
            Assert.Equal(cHtMx[i], PlayerHitDamage.ComputeMaxBoundScaled(dblD[i], dblD[i] + dblA[i], incA[i]), 9);
            Assert.Equal(cHtSp[i], PlayerHitDamage.ComputeSpellScaleFactor(incA[i], dblB[i], dblC[i]), 10);
            Assert.Equal(cLcMi[i], LeechLimits.ComputeMaxPerInstance(maxPool[i], decA[i]), 10);
            Assert.Equal(cLcMs[i], LeechLimits.ComputeMaxPerSecond(maxPool[i], decA[i]), 10);
            Assert.Equal(cLcWr[i], LeechLimits.OfPool(maxPool[i], decA[i]));
            Assert.Equal(cLcRl[i], LeechLimits.ComputeReservedLifeInstanceInc(intA[i], maxPool[i], decB[i]));
            Assert.Equal(cLcCg[i], LeechRecoveryState.ComputeClampedGrant(dblA[i] - 200.0, dblD[i] * 10.0), 12);
            Assert.Equal(cLcIp[i], LeechRecoveryState.ComputeInstantPortion(dblA[i], intC[i]), 10);
            Assert.Equal(cLcEx[i], LeechRecoveryState.ComputeInstanceExpiry(tNow[i], dblA[i], dblB[i] * 10.0), 10);
            Assert.Equal(cLcDp[i], LeechRecoveryState.ComputeDisplayPerMinute(dblD[i], dblB[i], dblA[i], dblC[i]));
            Assert.Equal(cLcAc[i], LeechRecoveryState.ComputeAccruedRecovery(baseSec[i], dblD[i], dblB[i], dblA[i], dblC[i]), 8);
            Assert.Equal(cW11Cd[i], Game.ComputeDamageVsCursedPerCurse(intC[i], intD[i] - 2));
            Assert.Equal(cW11Pf[i], Game.ComputePhysAsFirePerLifeReserved(intB[i], intD[i] % 8));
            Assert.Equal(cW11Ld[i], Game.ComputeLifeDegenPerSecondNotInGrace(maxPool[i], intC[i], flagA[i]), 10);
            Assert.Equal(cW11Ed[i], Game.ComputeEsDegenPerSecondNotInGrace(maxPool[i], intC[i], flagA[i]), 10);
            Assert.Equal(cW11Cf[i], Game.ComputeColdTakenPerFrenzy(intC[i], intD[i] - 2));
            Assert.Equal(cW11Lm[i], Game.ComputeLose10PctMaxMana(maxPool[i]));
            Assert.Equal(cW11El[i], Game.ComputeEnemyPhysChaosLeech(dblA[i], intC[i], dblD[i], intB[i]), 10);
            Assert.Equal(cW11As[i], Game.ComputeAbyssJewelScaledStat(intA[i], incA[i]));
        }
        swTable.Stop();
        output.WriteLine($"Batch 13 CoreCombat ({cases:N0} cases x56): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Batch_14_CoreCombat_formulas_match_code_on_200k_cases()
    {
        LoadWorldFormulas();
        const int cases = 200_000;
        var rng = new Random(1414);

        var dblA = new double[cases];
        var dblB = new double[cases];
        var dblC = new double[cases];
        var dblD = new double[cases];
        var tNow = new double[cases];
        var tUntil = new double[cases];
        var tCur = new double[cases];
        var baseSec = new double[cases];
        var incA = new int[cases];
        var incB = new int[cases];
        var incC = new int[cases];
        var intA = new int[cases];
        var intB = new int[cases];
        var intC = new int[cases];
        var intD = new int[cases];
        var maxPool = new uint[cases];
        var curPool = new uint[cases];
        var prevPool = new uint[cases];
        var rawPctL = new long[cases];
        var decA = new decimal[cases];
        var decB = new decimal[cases];
        var flagA = new bool[cases];

        for (int i = 0; i < cases; i++)
        {
            dblA[i] = i % 25 == 0 ? 0.0 : rng.NextDouble() * 10_000.0;
            dblB[i] = 0.25 + rng.NextDouble() * 3.0;
            dblC[i] = 0.25 + rng.NextDouble() * 2.5;
            dblD[i] = rng.NextDouble() * 2500.0;
            tNow[i] = rng.NextDouble() * 100.0;
            baseSec[i] = 0.1 + rng.NextDouble() * 15.0;
            tUntil[i] = tNow[i] + baseSec[i];
            tCur[i] = tNow[i] + (rng.NextDouble() - 0.5) * 10.0;
            incA[i] = rng.Next(-120, 350);
            incB[i] = rng.Next(-120, 350);
            incC[i] = rng.Next(-80, 200);
            intA[i] = rng.Next(-200, 10_000);
            intB[i] = rng.Next(0, 500);
            intC[i] = rng.Next(-20, 150);
            intD[i] = rng.Next(0, 25);
            maxPool[i] = (uint)rng.Next(1, 30_000);
            curPool[i] = (uint)rng.Next(0, 30_000);
            prevPool[i] = i % 10 == 0 ? 0u : (uint)rng.Next(1, 30_000);
            rawPctL[i] = rng.Next(-50, 250);
            decA[i] = Math.Round((decimal)(rng.NextDouble() * 5000.0), 2);
            decB[i] = Math.Round((decimal)(rng.NextDouble() * 200.0 - 50.0), 2);
            flagA[i] = (i & 1) == 0;
        }

        var cW12Ra = new double[cases];
        var cW12Ae = new double[cases];
        var cW12Pe = new double[cases];
        var cW12Cs = new int[cases];
        var cW12Fr = new int[cases];
        var cW12Fo = new int[cases];
        var cW12Mt = new int[cases];
        var cW12Md = new int[cases];
        var cW12Sa = new double[cases];
        var cW12Wr = new int[cases];
        var cInSec = new double[cases];
        var cInRch = new double[cases];
        var cBfFrq = new int[cases];
        var cBfMpm = new int[cases];
        var cGsBon = new int[cases];
        var cImRef = new double[cases];
        var cImRem = new int[cases];
        var cPsCh = new int[cases];
        var cPsPch = new int[cases];
        var cPsUn = new double[cases];
        var cPsSm = new double[cases];
        var cPsRd = new double[cases];
        var cPaCt = new double[cases];
        var cPaIg = new double[cases];
        var cPaCm = new double[cases];
        var cPaSm = new double[cases];
        var cPaSd = new double[cases];
        var cPaSo = new int[cases];
        var cPaRm = new double[cases];
        var cEsRsz = new uint[cases];
        var cEsRcv = new uint[cases];
        var cEsGcp = new uint[cases];
        var cChPf = new int[cases];
        var cChSl = new int[cases];
        var cChIm = new int[cases];
        var cChLm = new decimal[cases];
        var cChEi = new long[cases];
        var cChEs = new long[cases];
        var cChWt = new decimal[cases];
        var cChRr = new int[cases];
        var cLrReq = new int[cases];
        var cLrClm = new uint[cases];
        var cLrSk = new int[cases];
        var cIaUn = new double[cases];
        var cIaEs = new double[cases];
        var cIaPr = new double[cases];
        var cScAdj = new decimal[cases];
        var cScDur = new int[cases];
        var cScCps = new int[cases];
        var cMcMr = new decimal[cases];
        var cMcIn = new decimal[cases];
        var cMcFc = new decimal[cases];
        var cMrTt = new decimal[cases];
        var cMrRt = new decimal[cases];
        var cSaBm = new double[cases];
        var cSaCm = new double[cases];

        Quantities.UseTable = false;
        var swCode = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            cW12Ra[i] = Game.ComputeRangedArmourEffective(dblA[i], incA[i]);
            cW12Ae[i] = Game.ComputeArmourEvasionRegenLife(dblA[i], dblD[i], intC[i]);
            cW12Pe[i] = Game.ComputePhysHitEsRecovery(dblD[i], intC[i]);
            cW12Cs[i] = Game.ComputeChaosSkillSelfLoss(maxPool[i], intC[i]);
            cW12Fr[i] = Game.ComputeFreezePermanentDamagePct(intC[i], intD[i]);
            cW12Fo[i] = Game.ComputeFortifyExpireLifeRecovery(intB[i], intD[i]);
            cW12Mt[i] = Game.ComputeMineAuraDamageTakenPct(intD[i] % 5, intD[i]);
            cW12Md[i] = Game.ComputeMineAuraEnemyDamagePct(-(intD[i] % 5), intD[i]);
            cW12Sa[i] = Game.ComputeStunAdrenalineSeconds(dblD[i], intB[i]);
            cW12Wr[i] = Game.ComputeWarcryRageFromPower(intB[i], intD[i] % 6);
            cInSec[i] = IceNovaRing.Seconds(i % 5);
            cInRch[i] = IceNovaRing.Reach(dblD[i] * 0.02, intB[i] % 60, i % 5);
            cBfFrq[i] = BladefallVolleys.FrequencyMs(intB[i] * 4, intD[i], maxPool[i]);
            cBfMpm[i] = BladefallVolleys.ManaPerMinute(intB[i], maxPool[i]);
            cGsBon[i] = GrandSpectrum.ComputeTotalBonus(intA[i], intC[i], intD[i] % 6);
            cImRef[i] = ImpaleState.ComputeReflectedAmount(dblD[i], intD[i], flagA[i]);
            cImRem[i] = ImpaleState.ComputeRemainingHits(intD[i]);
            cPsCh[i] = MonsterPoisons.ComputeChanceClamped(rawPctL[i]);
            cPsPch[i] = MonsterPoisons.ComputeProjectileChanceClamped(intC[i]);
            cPsUn[i] = MonsterPoisons.ComputeEffectiveUntil(tNow[i], baseSec[i], dblB[i]);
            cPsSm[i] = MonsterPoisons.ComputeSegmentMitigated(dblA[i], dblC[i] - 0.5);
            cPsRd[i] = MonsterPoisons.ComputeRemainingDamage(dblD[i], tUntil[i], tNow[i], dblB[i]);
            cPaCt[i] = PlayerElementalAilments.ComputeColdThreshold(maxPool[i], curPool[i], intC[i]);
            cPaIg[i] = PlayerElementalAilments.ComputeIgniteDps(dblA[i], flagA[i], incA[i], incB[i]);
            cPaCm[i] = PlayerElementalAilments.ComputeChillMod(incA[i], incB[i]);
            cPaSm[i] = PlayerElementalAilments.ComputeShockMod(incA[i], incB[i]);
            cPaSd[i] = PlayerElementalAilments.ComputeSelfDurationFactor(flagA[i], intC[i], incA[i]);
            cPaSo[i] = PlayerElementalAilments.ComputeSolipsismReduction(intA[i]);
            cPaRm[i] = PlayerElementalAilments.ComputeReflectedMagnitude(dblD[i] * 0.05, 50, incA[i]);
            cEsRsz[i] = EnergyShield.ComputeResizedCurrent(curPool[i], maxPool[i], prevPool[i]);
            cEsRcv[i] = EnergyShield.ComputeRecoveredClamped(curPool[i], (uint)intB[i], maxPool[i]);
            cEsGcp[i] = EnergyShield.ComputeGainCap(curPool[i], prevPool[i], maxPool[i]);
            cChPf[i] = CharacterStats.ComputePercentFloored(intA[i], incA[i]);
            cChSl[i] = CharacterStats.ComputeStrengthLifeGrant(intA[i], flagA[i]);
            cChIm[i] = CharacterStats.ComputeIntelligenceManaGrant(intA[i], flagA[i]);
            cChLm[i] = CharacterStats.ComputeLifeMoreFactor(decB[i]);
            cChEi[i] = CharacterStats.ComputeEvasionIntPct(intC[i], intA[i]);
            cChEs[i] = CharacterStats.ComputeEnergyShieldStrPct(intC[i], intA[i]);
            cChWt[i] = CharacterStats.ComputeWardTerm(decA[i], incA[i], incB[i]);
            cChRr[i] = CharacterStats.ComputeRatingRounded(decA[i] - 500m);
            cLrReq[i] = LifeReservation.ComputeRequiredTotal(intB[i] * 10, intC[i] + 50);
            cLrClm[i] = LifeReservation.ComputeClampedLife(curPool[i], intA[i]);
            cLrSk[i] = LifeReservation.ComputeSkillLifeTotal(intB[i] * 5, intC[i]);
            cIaUn[i] = IncomingDamagingAilments.ComputeBleedUntil(tNow[i], baseSec[i]);
            cIaEs[i] = IncomingDamagingAilments.ComputeEffectiveSeconds(baseSec[i], dblB[i], dblC[i], flagA[i]);
            cIaPr[i] = IncomingDamagingAilments.ComputeProtectedUntil(tCur[i], tNow[i], baseSec[i]);
            cScAdj[i] = SpellCastTiming.ComputeAdjustedMs(intB[i] * 4 + 100, Math.Max(-90, incA[i]));
            cScDur[i] = SpellCastTiming.ComputeDurationMs(decA[i] * 0.5m);
            cScCps[i] = SpellCastTiming.ComputeHundredCps(intB[i] + 50);
            cMcMr[i] = ManaRecoveryRules.ComputeMoreScaled(decA[i], dblB[i]);
            cMcIn[i] = ManaRecoveryRules.ComputeInspirationScaled(decA[i], incC[i]);
            cMcFc[i] = ManaRecoveryRules.ComputeFocusedScaled(decA[i], i % 4 == 0 ? 100 : intB[i] % 150);
            cMrTt[i] = ManaRecoupState.ComputeRecoupTotal(intB[i] * 10 + 1, intD[i] + 1, Math.Round(dblB[i], 3));
            cMrRt[i] = ManaRecoupState.ComputeRecoupRatePerSec(decA[i] + 1m, Math.Round(baseSec[i], 2));
            cSaBm[i] = SkillArea.ComputeBaseAreaMod(incA[i]);
            cSaCm[i] = SkillArea.ComputeChargeMoreArea(intC[i], intD[i]);
        }
        swCode.Stop();

        Quantities.UseTable = true;
        var swTable = Stopwatch.StartNew();
        for (int i = 0; i < cases; i++)
        {
            Assert.Equal(cW12Ra[i], Game.ComputeRangedArmourEffective(dblA[i], incA[i]), 9);
            Assert.Equal(cW12Ae[i], Game.ComputeArmourEvasionRegenLife(dblA[i], dblD[i], intC[i]), 9);
            Assert.Equal(cW12Pe[i], Game.ComputePhysHitEsRecovery(dblD[i], intC[i]), 9);
            Assert.Equal(cW12Cs[i], Game.ComputeChaosSkillSelfLoss(maxPool[i], intC[i]));
            Assert.Equal(cW12Fr[i], Game.ComputeFreezePermanentDamagePct(intC[i], intD[i]));
            Assert.Equal(cW12Fo[i], Game.ComputeFortifyExpireLifeRecovery(intB[i], intD[i]));
            Assert.Equal(cW12Mt[i], Game.ComputeMineAuraDamageTakenPct(intD[i] % 5, intD[i]));
            Assert.Equal(cW12Md[i], Game.ComputeMineAuraEnemyDamagePct(-(intD[i] % 5), intD[i]));
            Assert.Equal(cW12Sa[i], Game.ComputeStunAdrenalineSeconds(dblD[i], intB[i]), 10);
            Assert.Equal(cW12Wr[i], Game.ComputeWarcryRageFromPower(intB[i], intD[i] % 6));
            Assert.Equal(cInSec[i], IceNovaRing.Seconds(i % 5), 12);
            Assert.Equal(cInRch[i], IceNovaRing.Reach(dblD[i] * 0.02, intB[i] % 60, i % 5), 12);
            Assert.Equal(cBfFrq[i], BladefallVolleys.FrequencyMs(intB[i] * 4, intD[i], maxPool[i]));
            Assert.Equal(cBfMpm[i], BladefallVolleys.ManaPerMinute(intB[i], maxPool[i]));
            Assert.Equal(cGsBon[i], GrandSpectrum.ComputeTotalBonus(intA[i], intC[i], intD[i] % 6));
            Assert.Equal(cImRef[i], ImpaleState.ComputeReflectedAmount(dblD[i], intD[i], flagA[i]), 9);
            Assert.Equal(cImRem[i], ImpaleState.ComputeRemainingHits(intD[i]));
            Assert.Equal(cPsCh[i], MonsterPoisons.ComputeChanceClamped(rawPctL[i]));
            Assert.Equal(cPsPch[i], MonsterPoisons.ComputeProjectileChanceClamped(intC[i]));
            Assert.Equal(cPsUn[i], MonsterPoisons.ComputeEffectiveUntil(tNow[i], baseSec[i], dblB[i]), 12);
            Assert.Equal(cPsSm[i], MonsterPoisons.ComputeSegmentMitigated(dblA[i], dblC[i] - 0.5), 9);
            Assert.Equal(cPsRd[i], MonsterPoisons.ComputeRemainingDamage(dblD[i], tUntil[i], tNow[i], dblB[i]), 8);
            Assert.Equal(cPaCt[i], PlayerElementalAilments.ComputeColdThreshold(maxPool[i], curPool[i], intC[i]), 10);
            Assert.Equal(cPaIg[i], PlayerElementalAilments.ComputeIgniteDps(dblA[i], flagA[i], incA[i], incB[i]), 8);
            Assert.Equal(cPaCm[i], PlayerElementalAilments.ComputeChillMod(incA[i], incB[i]), 12);
            Assert.Equal(cPaSm[i], PlayerElementalAilments.ComputeShockMod(incA[i], incB[i]), 12);
            Assert.Equal(cPaSd[i], PlayerElementalAilments.ComputeSelfDurationFactor(flagA[i], intC[i], incA[i]), 12);
            Assert.Equal(cPaSo[i], PlayerElementalAilments.ComputeSolipsismReduction(intA[i]));
            Assert.Equal(cPaRm[i], PlayerElementalAilments.ComputeReflectedMagnitude(dblD[i] * 0.05, 50, incA[i]), 12);
            Assert.Equal(cEsRsz[i], EnergyShield.ComputeResizedCurrent(curPool[i], maxPool[i], prevPool[i]));
            Assert.Equal(cEsRcv[i], EnergyShield.ComputeRecoveredClamped(curPool[i], (uint)intB[i], maxPool[i]));
            Assert.Equal(cEsGcp[i], EnergyShield.ComputeGainCap(curPool[i], prevPool[i], maxPool[i]));
            Assert.Equal(cChPf[i], CharacterStats.ComputePercentFloored(intA[i], incA[i]));
            Assert.Equal(cChSl[i], CharacterStats.ComputeStrengthLifeGrant(intA[i], flagA[i]));
            Assert.Equal(cChIm[i], CharacterStats.ComputeIntelligenceManaGrant(intA[i], flagA[i]));
            Assert.Equal(cChLm[i], CharacterStats.ComputeLifeMoreFactor(decB[i]));
            Assert.Equal(cChEi[i], CharacterStats.ComputeEvasionIntPct(intC[i], intA[i]));
            Assert.Equal(cChEs[i], CharacterStats.ComputeEnergyShieldStrPct(intC[i], intA[i]));
            Assert.Equal(cChWt[i], CharacterStats.ComputeWardTerm(decA[i], incA[i], incB[i]));
            Assert.Equal(cChRr[i], CharacterStats.ComputeRatingRounded(decA[i] - 500m));
            Assert.Equal(cLrReq[i], LifeReservation.ComputeRequiredTotal(intB[i] * 10, intC[i] + 50));
            Assert.Equal(cLrClm[i], LifeReservation.ComputeClampedLife(curPool[i], intA[i]));
            Assert.Equal(cLrSk[i], LifeReservation.ComputeSkillLifeTotal(intB[i] * 5, intC[i]));
            Assert.Equal(cIaUn[i], IncomingDamagingAilments.ComputeBleedUntil(tNow[i], baseSec[i]), 12);
            Assert.Equal(cIaEs[i], IncomingDamagingAilments.ComputeEffectiveSeconds(baseSec[i], dblB[i], dblC[i], flagA[i]), 10);
            Assert.Equal(cIaPr[i], IncomingDamagingAilments.ComputeProtectedUntil(tCur[i], tNow[i], baseSec[i]), 12);
            Assert.Equal(cScAdj[i], SpellCastTiming.ComputeAdjustedMs(intB[i] * 4 + 100, Math.Max(-90, incA[i])));
            Assert.Equal(cScDur[i], SpellCastTiming.ComputeDurationMs(decA[i] * 0.5m));
            Assert.Equal(cScCps[i], SpellCastTiming.ComputeHundredCps(intB[i] + 50));
            Assert.Equal(cMcMr[i], ManaRecoveryRules.ComputeMoreScaled(decA[i], dblB[i]));
            Assert.Equal(cMcIn[i], ManaRecoveryRules.ComputeInspirationScaled(decA[i], incC[i]));
            Assert.Equal(cMcFc[i], ManaRecoveryRules.ComputeFocusedScaled(decA[i], i % 4 == 0 ? 100 : intB[i] % 150));
            Assert.Equal(cMrTt[i], ManaRecoupState.ComputeRecoupTotal(intB[i] * 10 + 1, intD[i] + 1, Math.Round(dblB[i], 3)));
            Assert.Equal(cMrRt[i], ManaRecoupState.ComputeRecoupRatePerSec(decA[i] + 1m, Math.Round(baseSec[i], 2)));
            Assert.Equal(cSaBm[i], SkillArea.ComputeBaseAreaMod(incA[i]), 12);
            Assert.Equal(cSaCm[i], SkillArea.ComputeChargeMoreArea(intC[i], intD[i]), 12);
        }
        swTable.Stop();
        output.WriteLine($"Batch 14 CoreCombat ({cases:N0} cases x56): code={swCode.ElapsedMilliseconds}ms, table={swTable.ElapsedMilliseconds}ms");
    }
}
