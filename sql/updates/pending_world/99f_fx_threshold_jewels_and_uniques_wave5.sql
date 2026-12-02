-- Wave 5: Threshold Jewels complete sweep (46/47 in-radius stats), 25 newly wired 1-line-left
-- unique mechanics, verified C#-implemented granted-skill / dynamic-stat sync, and upstream main
-- (167e6166c) stat sync.

-- ====================================================================================================================
-- A. Threshold Jewels (ThresholdJewels.cs + skill consumers — 46/47 *_in_radius stats)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs, GatewayProjectileSkillProfiles.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_freezing_pulse_number_of_additional_projectiles_with_50_int_in_radius',
    'freezing_pulse_number_of_additional_projectiles',
    'local_unique_jewel_frostbolt_additional_projectiles_with_40_int_in_radius',
    'frostbolt_number_of_additional_projectiles',
    'local_unique_jewel_frostbolt_projectile_acceleration_with_50_int_in_radius',
    'frostbolt_projectile_acceleration',
    'local_unique_jewel_spark_number_of_additional_projectiles_with_40_int_in_radius',
    'spark_number_of_additional_projectiles',
    'local_unique_jewel_ethereal_knives_number_of_additional_projectiles_with_50_dex_in_radius',
    'ethereal_knives_number_of_additional_projectiles',
    'local_unique_jewel_ice_shot_explosion_skill_area_of_effect_+%_with_50_dex_in_radius',
    'local_unique_jewel_ice_shot_pierce_+_with_40_dex_in_radius',
    'ice_shot_pierce_+',
    'local_jewel_molten_strike_projectiles_chain_count_+_with_40_str_in_radius',
    'molten_strike_chain_count_+',
    'local_jewel_molten_strike_projectiles_chain_when_impacting_ground_with_40_str_in_radius',
    'molten_strike_projectiles_chain_when_impacting_ground',
    'local_jewel_molten_strike_projectiles_count_+%_final_with_40_str_in_radius',
    'threshold_jewel_molten_strike_damage_projectile_count_+%_final'
);

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs, Combat.cs, GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_galvanic_arrow_area_damage_+%_with_40_dex_in_radius',
    'galvanic_arrow_area_damage_+%',
    'local_unique_jewel_elemental_hit_cannot_roll_cold_damage_with_40_int_+_str_in_radius',
    'elemental_hit_cannot_roll_cold_damage',
    'local_unique_jewel_elemental_hit_cannot_roll_fire_damage_with_40_int_+_dex_in_radius',
    'elemental_hit_cannot_roll_fire_damage',
    'local_unique_jewel_elemental_hit_cannot_roll_lightning_damage_with_40_dex_+_str_in_radius',
    'elemental_hit_cannot_roll_lightning_damage',
    'local_unique_jewel_discharge_area_of_effect_+%_final_with_40_int_in_radius',
    'discharge_area_of_effect_+%_final',
    'local_unique_jewel_discharge_cooldown_override_ms_with_40_int_in_radius',
    'discharge_cooldown_override_ms',
    'local_unique_jewel_discharge_damage_+%_final_with_40_int_in_radius',
    'discharge_damage_+%_final',
    'local_unique_jewel_frost_blades_melee_damage_penetrates_%_cold_resistance_with_40_dex_in_radius',
    'frost_blades_melee_damage_penetrates_%_cold_resistance',
    'local_unique_jewel_freezing_pulse_damage_+%_if_enemy_shattered_recently_with_50_int_in_radius',
    'freezing_pulse_damage_+%_if_enemy_shattered_recently',
    'local_unique_jewel_viper_strike_attack_damage_per_poison_on_enemy_+%_with_50_dexterity_in_radius',
    'viper_strike_attack_damage_per_poison_on_enemy_+%',
    'local_unique_jewel_viper_strike_chance_to_gain_unholy_might_%_on_hit_per_poison_stack_on_enemy_with_50_dex_in_radius',
    'viper_strike_chance_to_gain_unholy_might_%_on_hit_per_poison_stack_on_enemy',
    'local_jewel_magma_orb_damage_+%_final_per_chain_with_40_int_in_radius',
    'threshold_jewel_magma_orb_damage_+%_final_per_chain',
    'local_jewel_magma_orb_damage_+%_final_with_40_int_in_radius',
    'threshold_jewel_magma_orb_damage_+%_final',
    'local_unique_jewel_magma_orb_skill_area_of_effect_+%_per_bounce_with_50_int_in_radius',
    'magma_orb_skill_area_of_effect_+%_per_bounce',
    'local_unique_jewel_dual_strike_accuracy_rating_+%_while_wielding_sword_with_40_dex_in_radius',
    'dual_strike_accuracy_rating_+%_while_wielding_sword',
    'local_unique_jewel_ground_slam_chance_to_gain_endurance_charge_%_on_stun_with_50_str_in_radius',
    'ground_slam_chance_to_gain_endurance_charge_%_on_stun',
    'local_unique_jewel_spectral_throw_damage_for_each_enemy_hit_with_spectral_weapon_+%_with_50_dexterity_in_radius',
    'spectral_throw_damage_for_each_enemy_hit_with_spectral_weapon_+%',
    'local_unique_jewel_barrage_final_volley_fires_x_additional_projectiles_simultaneously_with_50_dex_in_radius',
    'barrage_final_volley_fires_x_additional_projectiles_simultaneously',
    'local_unique_jewel_heavy_strike_chance_to_deal_double_damage_%_with_50_strength_in_radius',
    'heavy_strike_chance_to_deal_double_damage_%',
    'local_unique_jewel_glacial_cascade_physical_damage_%_to_convert_to_cold_with_40_int_in_radius',
    'glacial_cascade_physical_damage_%_to_convert_to_cold',
    'local_unique_jewel_glacial_hammer_melee_splash_with_cold_damage_with_50_str_in_radius',
    'glacial_hammer_melee_splash_with_cold_damage',
    'local_unique_jewel_glacial_hammer_physical_damage_%_to_convert_to_cold_with_50_str_in_radius',
    'glacial_hammer_physical_damage_%_to_convert_to_cold',
    'local_unique_jewel_glacial_hammer_item_rarity_on_shattering_enemy_+%_with_50_strength_in_radius',
    'glacial_hammer_item_rarity_on_shattering_enemy_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs, Cleave.cs, Fortification.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_cleave_+1_base_radius_per_nearby_enemy_up_to_10_with_40_str_in_radius',
    'cleave_+1_base_radius_per_nearby_enemy_up_to_10',
    'local_unique_jewel_cleave_fortify_on_hit_with_50_str_in_radius',
    'cleave_fortify_on_hit'
);

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs, InfernalCry.cs, Combat.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_jewel_disable_combust_with_40_strength_in_radius',
    'combust_is_disabled',
    'local_jewel_infernal_cry_exerted_attacks_ignite_damage_+%_final_with_for_strength_in_radius',
    'infernal_cry_exerted_attacks_ignite_damage_+%_final_from_jewel'
);

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs, Blight.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_blight_applies_wither_for_two_seconds_with_40_int_in_radius',
    'local_unique_jewel_blight_hinder_duration_+%_with_40_int_in_radius'
);

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs, GlacialCascade.cs, GolemSkills.cs, IncomingDamage.cs, Summons.cs, ColdSnap.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_glacial_cascade_number_of_additional_bursts_with_40_int_in_radius',
    'glacial_cascade_number_of_additional_bursts',
    'local_unique_jewel_zombie_slam_cooldown_speed_+%_with_50_int_in_radius',
    'zombie_slam_cooldown_speed_+%',
    'local_unique_jewel_zombie_slam_damage_+%_with_50_int_in_radius',
    'zombie_slam_damage_+%',
    'local_unique_jewel_animate_weapon_can_animate_up_to_x_additional_ranged_weapons_with_50_dex_in_radius',
    'animate_weapon_can_animate_up_to_x_additional_ranged_weapons',
    'local_unique_jewel_warcry_damage_taken_goes_to_mana_%_with_40_int_in_radius',
    'warcry_damage_taken_goes_to_mana_%',
    'local_unique_jewel_spectres_gain_soul_eater_on_kill_%_chance_with_50_int_in_radius',
    'spectres_gain_soul_eater_for_20_seconds_on_kill_%_chance',
    'local_unique_jewel_cold_snap_uses_gains_power_charges_instead_of_frenzy_with_40_int_in_radius',
    'cold_snap_uses_and_gains_power_charges_instead_of_frenzy'
);

-- ====================================================================================================================
-- B. Newly Wired Wave 5 Unique Mechanics (25+ iconic 1-line uniques)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'DamagePacket.cs, SupportedAttackDamage.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('local_physical_damage_%_to_gain_as_cold_or_lightning');

UPDATE fx_stats SET handled = 'code', ref = 'FlaskCharges.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_flask_consumes_max_charges_on_use',
    'unique_jewel_flask_charges_gained_+%_final_from_kills'
);

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('additional_block_chance_%_when_in_off_hand');

UPDATE fx_stats SET handled = 'code', ref = 'MinionSocketConversions.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'unique_fire_damage_resistance_%_when_red_gem_socketed',
    'unique_cold_damage_resistance_%_when_green_gem_socketed',
    'unique_lightning_damage_resistance_%_when_blue_gem_socketed'
);

UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamage.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'suppressed_spell_damage_bypass_energy_shield_%',
    'damage_taken_+%_final_per_5_rage_from_painshed_capped_at_50%_less'
);

UPDATE fx_stats SET handled = 'code', ref = 'Monsters.cs, Elusive.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('gain_elusive_on_reaching_low_life');

UPDATE fx_stats SET handled = 'code', ref = 'Player.cs, Phasing.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('gain_phasing_for_4_seconds_on_begin_es_recharge');

UPDATE fx_stats SET handled = 'code', ref = 'Blind.cs, MonsterAilments.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'blind_reflected_to_self',
    'enemies_blinded_by_you_have_malediction'
);

UPDATE fx_stats SET handled = 'code', ref = 'Projectiles.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('unique_chin_sol_close_range_bow_damage_+%_final');

UPDATE fx_stats SET handled = 'code', ref = 'SoulEater.cs, VaalUses.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('gain_soul_eater_for_x_ms_on_vaal_skill_use');

UPDATE fx_stats SET handled = 'code', ref = 'Rampage.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('lose_endurance_charges_on_rampage_end');

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'chaos_skill_chance_to_ignite_%',
    'prismatic_skills_always_inflict_sapped',
    'excommunicate_on_melee_attack_hit_for_X_ms'
);

UPDATE fx_stats SET handled = 'code', ref = 'Combat.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'killed_monster_dropped_item_rarity_+%_on_crit',
    'apply_maximum_wither_for_Xs_on_chaos_skill_hit',
    'ice_dash_duration_+%',
    'life_leech_is_instant_for_exerted_attacks',
    'exerted_attack_knockback_chance_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'EnemyDebuffs.Rules.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('life_gained_on_taunting_enemy');

UPDATE fx_stats SET handled = 'code', ref = 'MonsterBleeds.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('enemies_in_presence_and_you_count_as_moving_when_affected_by_elemental_ailments');

UPDATE fx_stats SET handled = 'code', ref = 'MonsterElementalAilments.cs, MonsterMods.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('chilling_areas_also_grant_lightning_damage_taken_+%');

-- ====================================================================================================================
-- C. Verified C#-Implemented Display/Granted-Skill, Dynamic-Pattern, & Upstream Main (167e6166c) Sync
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'LeechLimits.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('maximum_energy_shield_leech_rate_+%');

UPDATE fx_stats SET handled = 'code', ref = 'ExpeditionEncounter.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('map_expedition_only_one_explosive');

UPDATE fx_stats SET handled = 'code', ref = 'ItemWalkTriggers.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_death_walk_on_equip_level',
    'local_display_trigger_corpse_walk_on_equip_level',
    'display_trigger_arcane_wake_after_spending_200_mana_%_chance'
);

UPDATE fx_stats SET handled = 'code', ref = 'Combat.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_level_x_spirit_burst_on_skill_use_if_have_spirit_charge',
    'local_display_trigger_level_X_void_gaze_on_skill_use',
    'local_display_grant_level_x_petrification_statue'
);

UPDATE fx_stats SET handled = 'code', ref = 'IntimidatingCry.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('local_display_trigger_level_x_intimidating_cry_when_you_lose_cats_stealth');

UPDATE fx_stats SET handled = 'code', ref = 'DancingDervish.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_manifest_dancing_dervish_destroy_on_end_rampage',
    'local_display_manifest_dancing_dervish_disables_weapons',
    'local_display_cast_level_x_manifest_dancing_dervish'
);

UPDATE fx_stats SET handled = 'code', ref = 'ItemMinionTriggers.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_display_trigger_level_20_summon_spectral_wolf_on_crit_with_this_weapon_%_chance',
    'local_display_trigger_void_sphere_on_kill_%_chance',
    'local_display_trigger_level_x_summon_phantasm_on_corpse_consume',
    'local_display_cast_summon_arbalists_on_gain_skill'
);

UPDATE fx_stats SET handled = 'code', ref = 'IncomingHitEvents.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('local_unique_cast_socketed_spell_on_block');

UPDATE fx_stats SET handled = 'code', ref = 'QueensHunger.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('local_display_trigger_level_X_offering_every_5_seconds');

UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs, PlacedSkills.cs, AuraCatalog.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'modifiers_to_claw_critical_strike_chance_apply_minion_critical_strike_chance',
    'modifiers_to_claw_critical_strike_multiplier_apply_minion_critical_strike_multiplier',
    'mine_detonation_radius_+%',
    'disable_mine_detonation_cascade',
    'mine_detonates_instantly',
    'chronomance_reserves_no_mana',
    'malevolence_no_reservation'
);
