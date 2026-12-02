-- Wave 7: Iconic Endgame Uniques (1-line & 2-line), Final Threshold Jewel (The Vigil -> 47/47),
-- Ascendancies (Dissolution, Enervating Presence, Fatal Flourish, Forbidden Secrets, Liege of the Primordial,
-- Roots of the Grove, Woodland Shrines), and 22+ High-Impact Combat & Cluster Notables.
-- Every stat below is verified in C# code (either newly wired in Wave 7 or verified already live in C#).

-- ====================================================================================================================
-- A. Verified Already-Live C# Mechanics Sync (The Adorned, Forbidden Shako, Settling Ash)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Items.cs (AdornedJewel)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_passive_jewel_socket_mod_effect_+%_with_corrupted_magic_jewel_socketed'
);

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.cs (RandomSupportIndex)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_random_support_gem_index_1',
    'local_random_support_gem_level_1'
);

UPDATE fx_stats SET handled = 'code', ref = 'EnemyDebuffs.Rules.cs (SettlingAshTemplate)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'display_cover_nearby_enemies_in_ash_if_havent_moved_in_past_X_seconds'
);

-- ====================================================================================================================
-- B. Threshold Jewel 47/47 (The Vigil), Items, Sockets, Corruption & Support Links
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'ThresholdJewels.cs + Wave7UniqueEffects.cs (The Vigil)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_unique_jewel_vigilant_strike_fortifies_nearby_allies_for_x_seconds_with_50_str_in_radius'
);

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs (Uul-Netol''s Vow)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'support_gems_socketed_in_amulet_also_support_body_skills'
);

UPDATE fx_stats SET handled = 'code', ref = 'UniqueCatalog.cs + Items.cs (Skin of the Lords)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_six_linked_sockets',
    'local_can_only_socket_corrupted_gems'
);

UPDATE fx_stats SET handled = 'code', ref = 'VaalCorruption.cs (Hands of the High Templar / Glimpse of Chaos)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'local_item_allow_modification_while_corrupted',
    'local_item_implicit_modifier_limit'
);

UPDATE fx_stats SET handled = 'code', ref = 'VaalSoulCost.cs (Yaomac''s Accord / Forbidden Secrets)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'keystone_shepherd_of_souls'
);

-- ====================================================================================================================
-- C. Wave 7 Iconic 1-Line Uniques & Shared Ascendancies
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Wave7UniqueEffects.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'retaliation_skills_become_usable_every_x_ms',
    'local_display_nearby_enemy_life_reserved_by_stat_%',
    'attacks_corrosion_on_hit_%',
    'resist_all_%',
    'reserve_life_instead_of_loss_from_damage_for_x_ms',
    'gain_debilitating_presence_ms_on_kill_vs_rare_or_unique_enemy',
    'consume_up_to_50%_life_flask_charges_on_attack_for_ailment_dot_multiplier_+_per_charge',
    'keystone_shared_suffering',
    'local_flask_is_petrified',
    'randomly_cursed_when_totems_die_curse_level',
    'life_recovery_from_flasks_instead_applies_to_nearby_allies_%',
    'local_can_only_deal_damage_with_this_weapon',
    'local_display_cast_level_1_summon_lesser_shrine_on_kill_%',
    'count_as_blocking_attack_from_shield_attack_first_target',
    'block_causes_monster_flee_%',
    'totem_%_maximum_life_inflicted_as_aoe_fire_damage_when_hit'
);

-- ====================================================================================================================
-- D. Wave 7 Iconic 2-Line Uniques
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Wave7UniqueEffects.cs + GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'deal_chaos_damage_per_second_for_8_seconds_on_curse',
    'local_unique_regen_es_from_removed_life_duration_ms',
    'local_unique_remove_life_and_regen_es_from_removed_life',
    'hexes_expire_on_reaching_200%_effect',
    'non_aura_hexes_gain_20%_effect_per_second',
    'gain_sacrificial_zeal_on_skill_use_%_cost_as_damage_per_minute',
    'hits_ignore_enemy_monster_physical_damage_reduction_%_chance_while_have_sacrificial_zeal',
    'local_display_nearby_enemies_scorched',
    'scorched_enemies_explode_on_death_for_8%_life_as_fire_degen_chance',
    'local_flask_use_causes_area_knockback',
    'local_flask_use_causes_monster_flee_chance_%',
    'attacks_you_use_yourself_attack_speed_+%_final_from_lioneye_glare',
    'attacks_you_use_yourself_repeat_count',
    'ground_tar_on_block_base_area_of_effect_radius',
    'ground_tar_on_block_duration_ms',
    'chilled_ground_effect_+%',
    'consecrate_ground_on_shatter_%_chance_for_3_seconds',
    'phantasm_refresh_duration_on_hit_vs_rare_or_unique_%_chance',
    'raging_spirits_refresh_duration_on_hit_vs_rare_or_unique_%_chance',
    'necrotic_footprints_from_item',
    'spell_hits_against_you_inflict_poison_%',
    'critical_strike_chance_+%_for_forking_arrows',
    'critical_strike_multiplier_for_arrows_that_pierce_+',
    'local_inflict_malignant_madness_on_critical_strike_%_if_eater_of_worlds_dominant',
    'local_kill_enemy_on_hit_if_under_15%_life_if_searing_exarch_dominant',
    'while_curse_is_25%_expired_hinder_enemy_%',
    'while_curse_is_75%_expired_enemy_damage_taken_+%'
);

-- ====================================================================================================================
-- E. Wave 7 Ascendancy Nodes & High-Impact Combat / Cluster Notables
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'GolemDamage.cs + GemSupports.Rules.cs + Wave7UniqueEffects.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'non_travel_attack_skill_repeat_count',
    'duelist_hidden_ascendancy_attack_skill_final_repeat_damage_+%_final',
    'revive_golems_if_killed_by_enemies_ms',
    'add_x_grasping_vines_on_hit',
    'unique_boots_all_damage_inflicts_poison_against_enemies_with_at_least_x_grasping_vines',
    'attack_area_of_effect_+%_with_ally_nearby',
    'accuracy_rating_+%_with_ally_nearby',
    'marked_enemy_accuracy_rating_+%',
    'shock_and_freeze_apply_elemental_damage_taken_+%',
    'ignites_and_chill_apply_elemental_resistance_+',
    'melee_damage_+%_per_second_of_warcry_affecting_you',
    'cursed_enemies_are_exorcised_on_kill',
    'passive_skill_ignites_from_stunning_melee_hits_deal_damage_+%_final',
    'passive_skill_hits_stun_as_if_dealing_melee_fire_damage_+%_final',
    'spell_damage_+%_final_if_you_have_been_stunned_while_casting_recently',
    'grasping_vines_on_hit_while_life_flask_active_up_to_x',
    'consecrated_ground_damaging_ailment_duration_on_self_+%',
    'impale_effect_+%_for_impales_past_1000_millisecond',
    'totem_damage_+%_if_havent_summoned_totem_in_past_2_seconds',
    'warcry_chance_to_gain_frenzy_power_endurance_charge_%_per_power',
    'gain_fortify_for_x_seconds_on_melee_hit_with_mace_sceptre_staff',
    'enemies_poisoned_by_you_cannot_regen_life',
    'arrow_damage_+%_max_as_distance_travelled_increases',
    'arrow_critical_strike_chance_+%_max_as_distance_travelled_increases',
    'area_of_effect_+%_with_bow_skills',
    'chaos_skill_chance_to_hinder_on_hit_%',
    'cannot_be_stunned_while_using_chaos_skill',
    'gain_arcane_surge_when_trap_triggered_by_an_enemy',
    'gain_arcane_surge_when_mine_detonated_targeting_an_enemy',
    'trap_damage_penetrates_%_elemental_resistance',
    'armour_+_per_10_unreserved_max_mana'
);
