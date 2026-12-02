-- Wave 9: Final 29 Real Combat Notables (47 stats -> 100% of real combat passive tree:
-- Uniques, Keystones, Ascendancies, and Combat Notables all complete).
-- Every stat below is verified in C# code (Wave9CombatNotables.cs, Progression.cs, SourcePhasing.cs,
-- StatSnapshotCache.cs, IncomingDamagingAilments.cs, and CorruptedBlood.cs).

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs (Magebane)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'spell_block_equals_attack_block'
);

UPDATE fx_stats SET handled = 'code', ref = 'SourcePhasing.cs + StatSnapshotCache.cs (Blurred Form)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'base_phasing_without_visual'
);

UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamagingAilments.cs + CorruptedBlood.cs (Acquired Tolerance)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'base_physical_damage_over_time_taken_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Wave9CombatNotables.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'offerings_kill_affected_damagable_targets_when_offering_duration_expires',
    'minions_have_damage_+%_per_second_they_have_been_alive',
    'minions_have_damage_taken_+%_per_second_they_have_been_alive',
    'profane_ground_you_create_inflicts_malediction_on_enemies',
    'your_profane_ground_also_affects_allies_granting_chaotic_might',
    'saresh_bloodline_main_hand_supported_by_cruelty',
    'maximum_blood_phylactery_%_of_life',
    'gain_x_blood_phylactery_per_20_life_spent_on_upfront_cost_of_spells',
    'recover_from_blood_phylactery_on_savage_hit_taken',
    'keystone_shepherd_of_souls_if_at_least_4_corrupted_items_equipped',
    'keystone_sacrifice_of_blood_if_at_least_8_corrupted_items_equipped',
    'every_fourth_retaliation_used_is_a_critical_strike',
    'retaliation_skills_fortify_on_melee_hit',
    'all_added_damage_treated_as_added_lightning_damage_if_int_higher_than_dex_and_strength',
    'all_added_damage_treated_as_added_cold_damage_if_dex_higher_than_int_and_strength',
    'display_added_damage_type_replacement_no_elemental_hit',
    'lightning_skill_gem_level_+_if_at_least_4_foulborn_uniques_equipped',
    'cold_skill_gem_level_+_if_at_least_4_foulborn_uniques_equipped',
    'alternate_ascendancy_herald_buff_effect_+%_final_per_1%_mana_reserved',
    'alternate_ascendancy_herald_minion_and_herald_damage_+%_final_per_1%_life_reserved',
    'retaliation_skills_gain_X_rage_per_enemy_hit',
    'penance_mark_phantasms_grant_%_increased_flask_charges',
    'penance_mark_phantasms_chance_to_grant_vaal_soul_on_death_%',
    'local_display_grants_level_x_misty_reflection',
    'unique_insanity_do_weird_things',
    'traps_invulnerable_for_duration_ms',
    'gain_random_retaliation_requirement_on_retaliation_used_chance_%',
    'berserker_gain_rage_on_attack_hit_cooldown_ms',
    'minions_cannot_be_killed_but_die_x_seconds_after_reaching_1_life',
    'minion_damage_+%_final_while_on_low_life_from_catarina_bloodline',
    'guardian_with_nearby_ally_damage_+%_final_for_you_and_allies',
    'guardian_with_5_nearby_allies_you_and_allies_have_onslaught',
    'socketed_non_cluster_jewels_have_no_effect',
    'alternate_ascendancy_rapid_fire_support_use_damage_+%_final_per_reoccurance',
    'elusive_has_50%_chance_to_be_removed_and_reapplied_at_%_elusive_effect',
    'life_es_and_mana_recovery_+%_for_4_seconds_on_killing_enemies_affected_by_your_degen',
    'global_defences_+%_per_raised_spectre',
    'movement_speed_+%_per_summoned_phantasm',
    'added_chaos_damage_%_life_cost_if_payable',
    'local_display_trigger_level_X_ward_shatter_on_ward_break',
    'has_trigger_when_ward_breaks',
    'track_ward_broken_in_the_past_2_seconds',
    'inflict_mania_on_nearby_enemies_every_second_while_affected_by_glorious_madness'
);
