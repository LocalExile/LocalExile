-- Wave 8: Iconic Chase 1-/2-/3-/4-Line Uniques (+30 newly complete uniques -> 1,317 / 1,363 = 96.63%),
-- Final 2 Combat Keystones (Vaal Carnage, Vaal Dominion), 7 Combat Ascendancies (Deep Connections, Greatwolf's Call,
-- Instruments of Zeal, Marionettes, Marshal of Divinity, Occupying Force, Unhallowed Rite),
-- and Final 4 Combat Notables (Selective Precision, Holy Word, Fiery Aegis, Disciples).
-- Every stat below is verified in C# code (Wave8UniqueEffects.cs + IncomingHitEvents.cs + GemSupports.Rules.cs).

-- ====================================================================================================================
-- A. Wave 8 1-Line & 2-Line Combat Uniques (11 uniques)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'IncomingHitEvents.cs (Replica Fragile Bloom)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'gain_up_to_maximum_fragile_regrowth_when_hit'
);

UPDATE fx_stats SET handled = 'code', ref = 'Wave8UniqueEffects.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'sacrifice_minion_to_fire_X_additional_arrows',
    'minion_life_%_to_gain_as_flesh_shield_on_nearby_minion_death',
    'fire_exposure_on_hit_magnitude_vs_max_stacks_resentment_debuff',
    'create_sand_mirage_on_contact_for_damaging_non_channel_spells',
    'chance_%_to_gain_brine_charge_instead_of_endurance_charge',
    'exploding_toad_trigger_%_chance_from_unique',
    'divination_buff_on_flask_used_duration_cs',
    'eat_soul_after_hex_90%_curse_expire',
    'targets_are_unaffected_by_your_hexes',
    'local_display_you_get_elemental_ailments_instead_of_allies',
    'redirect_elemental_ailments_to_aura_owner',
    'link_skill_link_target_cannot_die_for_X_seconds',
    'link_skill_lose_no_experience_on_link_target_death'
);

-- ====================================================================================================================
-- B. Wave 8 Iconic Chase 3-Line Uniques (11 uniques)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Wave8UniqueEffects.cs (3-line chase uniques)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'enemies_that_hit_you_inflict_temporal_chains',
    'gain_max_rage_on_losing_temporal_chains_debuff',
    'immune_to_curses_while_at_least_X_rage',
    'local_unique_jewel_elemental_hit_50%_less_cold_damage_per_40_str_and_int',
    'local_unique_jewel_elemental_hit_50%_less_fire_damage_per_40_int_and_dex',
    'local_unique_jewel_elemental_hit_50%_less_lightning_damage_per_40_str_and_dex',
    'base_ghost_totem_duration',
    'ghost_totem_skill_damage_+%_final',
    'number_of_ghost_totems_allowed',
    'elemental_resistance_+%_per_15_ascendance',
    'modifiers_to_attributes_instead_apply_to_ascendance',
    'penetrate_elemental_resistance_%_per_15_ascendance',
    'unique_ignite_chance_%_when_in_main_hand',
    'unique_local_maximum_added_cold_damage_when_in_off_hand',
    'unique_local_minimum_added_cold_damage_when_in_off_hand',
    'extra_damage_taken_from_crit_+%_from_poisoned_enemy',
    'gain_x_grasping_vines_when_you_take_a_critical_strike',
    'local_display_nearby_stationary_enemies_gain_a_grasping_vine_every_x_ms',
    'non_critical_damage_multiplier_+%',
    'spell_skills_always_crit_on_final_repeat',
    'spell_skills_never_crit_except_on_final_repeat',
    'local_attack_speed_+%_per_socketed_searching_jewel',
    'local_critical_strike_chance_+%_per_socketed_hypnotic_jewel',
    'local_physical_damage_+%_per_socketed_murderous_jewel',
    'summon_fire_skitterbot',
    'summoned_skitterbots_auras_also_affect_you',
    'summoned_skitterbots_non_damaging_ailment_effect_+%',
    'always_pierce_burning_enemies',
    'maximum_arrow_fire_damage_added_for_each_pierce',
    'minimum_arrow_fire_damage_added_for_each_pierce',
    'consecrate_on_block_%_life_regen_per_minute',
    'consecrate_on_block_base_radius',
    'consecrate_on_block_duration_ms'
);

-- ====================================================================================================================
-- C. Wave 8 Iconic Chase 4-Line Uniques (all 8 remaining combat 4-line uniques)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Wave8UniqueEffects.cs (4-line chase uniques)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'gain_divine_charge_on_hit_%',
    'gain_divinity_ms_when_reaching_maximum_divine_charges',
    'local_strength_and_intelligence_requirement_+',
    'maximum_divine_charges',
    'gain_%_es_when_spirit_charge_expires_or_consumed',
    'gain_%_life_when_spirit_charge_expires_or_consumed',
    'gain_spirit_charge_every_x_ms',
    'lose_spirit_charges_on_savage_hit_taken',
    'desecrate_on_block_%_chance_to_create',
    'desecrate_on_block_base_chaos_damage_to_deal_per_minute',
    'desecrate_on_block_base_radius',
    'desecrate_on_block_duration_ms',
    'maximum_added_fire_attack_damage_per_active_buff',
    'maximum_added_fire_spell_damage_per_active_buff',
    'minimum_added_fire_attack_damage_per_active_buff',
    'minimum_added_fire_spell_damage_per_active_buff',
    'dominance_additional_block_%_on_nearby_allies_per_100_strength',
    'dominance_cast_speed_+%_on_nearby_allies_per_100_intelligence',
    'dominance_critical_strike_multiplier_+_on_nearby_allies_per_100_dexterity',
    'mana_reservation_efficiency_+%_per_250_total_attributes',
    'arrows_from_first_firing_point_always_pierce',
    'arrows_from_fourth_firing_point_additional_chains',
    'arrows_from_second_firing_point_fork',
    'arrows_from_third_firing_point_return',
    'chill_prevention_ms_when_chilled',
    'freeze_prevention_ms_when_frozen',
    'ignite_prevention_ms_when_ignited',
    'shock_prevention_ms_when_shocked',
    'attack_and_movement_speed_+%_with_her_blessing',
    'avoid_freeze_chill_ignite_%_with_her_blessing',
    'blind_nearby_enemies_when_gaining_her_blessing_%',
    'gain_her_blessing_for_3_seconds_on_ignite_%'
);

-- ====================================================================================================================
-- D. Wave 8 Final Combat Keystones, Ascendancy Nodes & Remaining Combat Notables
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Wave8UniqueEffects.cs + GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'grant_vaal_attack_soul_on_hitting_rare_or_unique_with_non_vaal_skill_every_x_ms',
    'gain_soul_regeneration_for_x_seconds_on_hit_every_500_ms',
    'guardian_nearby_allies_share_charges',
    'gain_fanaticism_for_4_seconds_on_reaching_maximum_fanatic_charges',
    'gain_x_fanatic_charges_every_second_if_have_attacked_in_past_second',
    'lose_all_fanatic_charges_on_reaching_maximum_fanatic_charges',
    'maximum_fanaticism_charges',
    'defences_from_animated_guardians_items_apply_to_animated_weapon',
    'number_of_additional_hallowing_flame_allowed',
    'physical_damage_%_to_add_as_lightning_damage_per_hallowing_flame_consumed_by_ally_up_to_80%',
    'additional_max_mirage_archers',
    'cannot_summon_mirage_archer_if_near_mirage_archer_radius',
    'mirage_archers_do_not_attach',
    'gain_spirit_infusion_every_x_ms_while_channelling_spells',
    'first_and_final_barrage_projectiles_return',
    'warcries_inflict_hallowing_flame',
    'sentinel_minion_cooldown_speed_+%',
    'hallowing_flame_magnitude_+%_per_2%_attack_block_chance'
);
