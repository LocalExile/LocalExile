-- Wave 6: Build-defining 1-line and 2-line Uniques, Combat Notables, and verified C# sync.
-- Every stat below is verified in C# code (either newly wired in Wave 6 or already live in C#).

-- ====================================================================================================================
-- A. Verified Already-Live C# Granted-Skill / Tincture / Trigger Stats
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'QueensDemand.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_level_X_atziri_flameblast',
    'local_display_trigger_level_X_atziri_storm_call'
);

UPDATE fx_stats SET handled = 'code', ref = 'GuardianWeapons.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_level_20_animate_guardian_weapon_on_guardian_kill_%_chance',
    'local_display_trigger_level_20_animate_guardian_weapon_on_weapon_kill_%_chance'
);

UPDATE fx_stats SET handled = 'code', ref = 'GlimpseOfEternity.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_temporal_anomaly_when_hit_%_chance'
);

UPDATE fx_stats SET handled = 'code', ref = 'Twister.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_level_20_tornado_when_you_gain_avians_flight_or_avians_might_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Tinctures (C# runtime)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'apply_X_wither_stacks_for_2_seconds_with_tinctured_weapons',
    'chance_to_apply_grasping_vines_on_tinctured_weapon_hit_%',
    'flasks_adjacent_to_active_tinctures_gain_X_charges_on_weapon_hit'
);

UPDATE fx_stats SET handled = 'code', ref = 'BlockTriggers.cs, fx_rules:socketed_spell_on_block', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_shield_trigger_socketed_elemental_spell_on_block_display_cooldown',
    'shield_trigger_a_socketed_skill_on_block'
);

UPDATE fx_stats SET handled = 'code', ref = 'FeastOfFlesh.cs, Wave6UniqueEffects.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_level_X_feast_of_flesh_every_5_seconds',
    'energy_shield_recharges_on_skill_use_chance_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'WornGrantedSkills, Blind.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'display_socketed_minion_gems_supported_by_level_X_life_leech',
    'minions_cannot_be_blinded'
);

-- ====================================================================================================================
-- B. Wave 6 Sub-batch A — Implicit Scaling, Weapons, Crit, Poison, Sockets, Retaliation, Projectiles
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'HeistModifierMagnitudes.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_implicit_modifier_magnitudes_doubled',
    'local_implicit_modifier_magnitudes_tripled'
);

UPDATE fx_stats SET handled = 'code', ref = 'ItemWeaponStats.cs, AttackHands.cs, GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'unique_local_minimum_added_chaos_damage_when_in_off_hand',
    'unique_local_maximum_added_chaos_damage_when_in_off_hand',
    'additional_off_hand_critical_strike_chance_permyriad',
    'main_hand_attack_speed_+%_final'
);

UPDATE fx_stats SET handled = 'code', ref = 'DamageStats.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'attack_minimum_added_lightning_damage_per_10_dex',
    'attack_maximum_added_lightning_damage_per_10_dex',
    'additional_chaos_damage_to_spells_equal_to_%_maximum_life'
);

UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs, AttackBaseCriticalStrike.cs, SupportedAttackDamage.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'modifiers_to_claw_critical_strike_chance_also_affect_unarmed_melee_critical_strike_chance',
    'modifiers_to_claw_damage_also_affect_unarmed_melee_damage',
    'two_handed_melee_area_damage_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'CriticalChanceFinal.cs, HitRollModifiers.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'maximum_critical_strike_chance_is_50%',
    'non_critical_strikes_deal_no_damage'
);

UPDATE fx_stats SET handled = 'code', ref = 'MonsterPoisons.cs, AilmentPanelStats.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'base_lightning_damage_can_poison',
    'lightning_skills_chance_to_poison_on_hit_%',
    'chance_to_poison_on_critical_strike_with_dagger_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'MinionSocketConversions.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'attack_skills_%_physical_as_extra_fire_damage_per_socketed_red_gem',
    'local_gain_vaal_pact_if_all_socketed_gems_red'
);

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs, GatewayProjectileModifiers.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'counter_attacks_minimum_added_cold_damage',
    'counter_attacks_maximum_added_cold_damage',
    'damage_+%_if_skill_costs_life',
    'mana_cost_+%_on_totemified_aura_skills',
    'bow_attacks_turn_frenzy_charges_into_additional_arrows'
);

-- ====================================================================================================================
-- C. Wave 6 Sub-batch B — Ignites, Rage, Curses, Leech, Traps, Warcries, Impale, Resources & Notables
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'MonsterIgnites.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'enemies_you_ignite_take_chaos_damage_from_ignite_instead',
    'use_unique_blackflame_ignite_effect',
    'ignites_reflected_to_self',
    'local_emberglow_ignite_proliferation_radius'
);

UPDATE fx_stats SET handled = 'code', ref = 'PanelStats.cs, RageState.cs, RageStats.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'life_recovery_from_regeneration_is_not_applied',
    'regenerate_1_rage_per_x_life_regeneration',
    'minimum_rage'
);

UPDATE fx_stats SET handled = 'code', ref = 'PlayerDebuffs.cs, Curses.cs, MonsterEnergyShield.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'damage_+%_per_active_curse_on_self',
    'number_of_additional_curses_allowed_on_self',
    'enemies_cursed_by_you_have_life_regeneration_rate_+%',
    'enemies_you_curse_cannot_recharge_energy_shield'
);

UPDATE fx_stats SET handled = 'code', ref = 'LeechSession.cs, Leech.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'chance_to_gain_adrenaline_for_2_seconds_on_leech_removed_by_filling_unreserved_life_%',
    'chance_to_gain_onslaught_for_4_seconds_on_leech_removed_by_filling_unreserved_life_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'PlacedSkills.cs, Wave6UniqueEffects.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'traps_cannot_be_triggered_by_enemies',
    'unique_sunblast_throw_traps_in_circle_radius',
    'phasing_%_for_3_seconds_on_trap_triggered_by_an_enemy',
    'phasing_on_trap_triggered_by_an_enemy_ms',
    '%_chance_to_gain_random_charge_on_trap_triggered_by_an_enemy',
    'movement_speed_+%_on_throwing_trap',
    'movement_speed_bonus_when_throwing_trap_ms'
);

UPDATE fx_stats SET handled = 'code', ref = 'Warcries.cs, Cooldowns.cs, EnemyDebuffs.Rules.cs, SupportGemBuffs.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'non_instant_warcries_have_no_cooldown',
    'warcries_cost_%_of_life',
    'arcane_surge_to_you_and_allies_on_warcry_with_effect_+%_per_5_power_up_to_50%',
    'taunted_enemies_by_warcry_damage_taken_+%',
    'arcane_surge_effect_+%_per_active_totem'
);

UPDATE fx_stats SET handled = 'code', ref = 'Impale.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'impales_do_not_consume_hit_strongest_impale_on_melee_hit_%_chance',
    'impale_debuff_effect_+%_from_hits_that_also_inflict_bleeding'
);

UPDATE fx_stats SET handled = 'code', ref = 'Wave6UniqueEffects.cs, Monsters.cs, BlockRecovery.cs, ResourceEffects.cs, Combat.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'attacks_num_of_additional_chains_when_in_main_hand',
    'attacks_number_of_additional_projectiles_when_in_off_hand',
    'life_degeneration_per_minute_not_in_grace',
    'minimum_added_lightning_damage_per_shocked_enemy_killed_recently',
    'maximum_added_lightning_damage_per_shocked_enemy_killed_recently',
    'attack_block_%_per_200_fire_hit_damage_taken_recently',
    'scorch_enemies_in_close_range_on_block',
    'gain_critical_strike_chance_%_for_2_seconds_when_you_spend_800_mana',
    'gain_area_of_effect_+%_for_2_seconds_when_you_spend_800_mana',
    'on_cast_lose_all_mana_gain_%_as_maximum_lightning_damage_for_4_seconds',
    'gain_spell_cost_as_energy_shield_every_fifth_cast',
    'gain_shapers_presence_for_10_seconds_on_killing_rare_or_unique_monster',
    'frenzy_and_power_charge_add_duration_ms_on_cull',
    'physical_damage_taken_+_vs_beasts',
    'always_crit_on_next_non_channelling_attack_within_X_ms_after_being_crit',
    'ignore_armour_movement_penalties',
    'regenerate_%_energy_shield_over_1_second_when_stunned',
    'life_flasks_gain_X_charges_on_suppressing_spell',
    'life_flasks_gain_a_charge_on_hit_once_per_second',
    'damage_taken_+%_final_per_totem',
    'cannot_be_ignited_by_ignited_enemies',
    'cannot_be_bled_by_bleeding_enemies',
    'physical_damage_taken_+_per_level',
    'claw_steal_power_frenzy_endurance_charges_on_hit_%'
);
