-- Wave 4a (Workstream #1): Focus (_while_focused / _during_focus / on-focus triggers),
-- Abyss Jewels & Abyssal Gazes (Amanamu's, Kurgal's, Ulaman's, Tecrod's, Command of the Pit, Tombfist),
-- and the remaining "Condition Decided" stats.

-- ====================================================================================================================
-- A. Focus & Condition-Decided Conditional Modifiers (fx_modifiers)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('attack_and_cast_speed_+%_while_focused', 0, 'attack_and_cast_speed_+%', 'increased', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, '#% increased Attack and Cast Speed while Focused', 'attack_and_cast_speed_+%', NULL),
('chance_to_deal_double_damage_%_while_focused', 0, 'chance_to_deal_double_damage_%', 'flat', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, '#% chance to deal Double Damage while Focused', 'chance_to_deal_double_damage_%', NULL),
('damage_removed_from_mana_before_life_%_while_focused', 0, 'base_damage_removed_from_mana_before_life_%', 'flat', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, '#% of Damage is taken from Mana before Life while Focused', 'base_damage_removed_from_mana_before_life_%', NULL),
('gain_vaal_pact_while_focused', 0, 'keystone_vaal_pact', 'flag', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, 'You have Vaal Pact while Focused', 'keystone_vaal_pact', NULL),
('immune_to_status_ailments_while_focused', 0, 'immune_to_status_ailments', 'flag', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, 'Immune to Elemental Ailments while Focused', 'immune_to_status_ailments', NULL),
('life_leech_from_any_damage_permyriad_while_focused', 0, 'life_leech_from_any_damage_permyriad', 'flat', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, '#% of Damage Leeched as Life while Focused', 'life_leech_from_any_damage_permyriad', NULL),
('max_fortification_while_focused_+1_per_5', 0, 'max_fortification_+1_per_5', 'flat', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, '+1 to Maximum Fortification per 5 value while Focused', 'max_fortification_+1_per_5', NULL),
('status_ailments_you_inflict_duration_+%_while_focused', 0, 'base_elemental_status_ailment_duration_+%', 'increased', 1.0, '[{"if":"state","is":"while_focused"}]', 'self', 1, 0, '#% increased Duration of Ailments you inflict while Focused', 'base_elemental_status_ailment_duration_+%', NULL),
('additional_physical_damage_reduction_%_during_focus', 0, 'additional_physical_damage_reduction_%', 'flat', 1.0, '[{"if":"state","is":"during_focus"}]', 'self', 1, 0, '#% additional Physical Damage Reduction while Focused', 'additional_physical_damage_reduction_%', NULL),
('evasion_rating_+%_during_focus', 0, 'evasion_rating_+%', 'increased', 1.0, '[{"if":"state","is":"during_focus"}]', 'self', 1, 0, '#% increased Evasion Rating while Focused', 'evasion_rating_+%', NULL),
('gain_endurance_charge_per_second_if_have_been_hit_recently_if_4_warlord_items', 0, 'gain_endurance_charge_per_second_if_have_been_hit_recently', 'flat', 1.0, '[]', 'self', 1, 0, 'Gain 1 Endurance Charge every second if you have been Hit Recently if 4 Warlord Items are Equipped', 'gain_endurance_charge_per_second_if_have_been_hit_recently', NULL),
('gain_life_regeneration_per_minute_%_for_1_second_every_4_seconds_if_2_hunter_items', 0, 'virtual_gain_life_regeneration_per_minute_%_for_1_second_every_4_seconds', 'flat', 1.0, '[]', 'self', 1, 0, 'Every 4 seconds, Regenerate #% of Life over one second if 2 Hunter Items are Equipped', 'virtual_gain_life_regeneration_per_minute_%_for_1_second_every_4_seconds', NULL),
('gain_rampage_while_at_maximum_endurance_charges', 0, 'player_gain_rampage_stacks', 'flag', 1.0, '[{"if":"state","is":"while_at_maximum_endurance_charges"}]', 'self', 1, 0, 'Gain Rampage while at Maximum Endurance Charges', 'player_gain_rampage_stacks', NULL),
('you_have_feeding_frenzy_if_have_blocked_recently', 0, 'virtual_you_have_feeding_frenzy', 'flag', 1.0, '[{"if":"recently","event":"blocked"}]', 'self', 1, 0, 'You have Feeding Frenzy if you have Blocked Recently', 'virtual_you_have_feeding_frenzy', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'attack_and_cast_speed_+%_while_focused',
    'chance_to_deal_double_damage_%_while_focused',
    'damage_removed_from_mana_before_life_%_while_focused',
    'gain_vaal_pact_while_focused',
    'immune_to_status_ailments_while_focused',
    'life_leech_from_any_damage_permyriad_while_focused',
    'max_fortification_while_focused_+1_per_5',
    'status_ailments_you_inflict_duration_+%_while_focused',
    'additional_physical_damage_reduction_%_during_focus',
    'evasion_rating_+%_during_focus',
    'gain_endurance_charge_per_second_if_have_been_hit_recently_if_4_warlord_items',
    'gain_life_regeneration_per_minute_%_for_1_second_every_4_seconds_if_2_hunter_items',
    'gain_rampage_while_at_maximum_endurance_charges',
    'you_have_feeding_frenzy_if_have_blocked_recently'
);

-- ====================================================================================================================
-- B. Abyssal Socketed-Jewel Effect Rules (fx_rules, engine = 'effects')
-- ====================================================================================================================

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('command_of_the_pit_arcane_surge', 'buffs', 'With a Ghastly/Hypnotic Eye Jewel Socketed, Spells gain Arcane Surge on Hit', NULL, 'built', 'parts', 'Command of the Pit: grants Arcane Surge on spell hit when a Caster Abyss Jewel is socketed.', 'effects'),
('tombfist_intimidate_melee_abyss', 'debuffs', 'With a Murderous Eye Jewel Socketed, Intimidate Enemies for 4 seconds on Hit with Attacks', NULL, 'built', 'parts', 'Tombfist: Intimidates enemies on attack hit when a Melee Abyss Jewel is socketed.', 'effects'),
('tombfist_maim_ranged_abyss', 'debuffs', 'With a Searching Eye Jewel Socketed, Maim Enemies for 4 seconds on Hit with Attacks', NULL, 'built', 'parts', 'Tombfist: Maims enemies on attack hit when a Ranged Abyss Jewel is socketed.', 'effects'),
('abyss_ranged_blind_on_attack_hit', 'debuffs', 'With a Searching Eye Jewel Socketed, Blind Enemies on Attack Hit', NULL, 'built', 'parts', 'Abyssal socket bonus: Blinds enemies on attack hit when a Ranged Abyss Jewel is socketed.', 'effects'),
('abyss_ranged_onslaught_on_kill', 'buffs', 'With a Searching Eye Jewel Socketed, #% chance to gain Onslaught on Attack Kill', NULL, 'built', 'parts', 'Abyssal socket bonus: grants Onslaught on attack kill when a Ranged Abyss Jewel is socketed.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('command_of_the_pit_arcane_surge', 0, 'item', 'local_spells_gain_arcane_surge_on_hit_with_caster_abyss_jewel_socketed'),
('tombfist_intimidate_melee_abyss', 0, 'item', 'local_attacks_intimidate_on_hit_for_4_seconds_with_melee_abyss_jewel_socketed'),
('tombfist_maim_ranged_abyss', 0, 'item', 'local_attacks_maim_on_hit_for_4_seconds_with_ranged_abyss_jewel_socketed'),
('abyss_ranged_blind_on_attack_hit', 0, 'item', 'local_blind_enemies_on_attack_hits_with_ranged_abyss_jewel_socketed'),
('abyss_ranged_onslaught_on_kill', 0, 'item', 'local_attacks_grant_onslaught_on_kill_chance_%_with_ranged_abyss_jewel_socketed');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('command_of_the_pit_arcane_surge', 0, 'hit', '{}'),
('tombfist_intimidate_melee_abyss', 0, 'hit', '{}'),
('tombfist_maim_ranged_abyss', 0, 'hit', '{}'),
('abyss_ranged_blind_on_attack_hit', 0, 'hit', '{}'),
('abyss_ranged_onslaught_on_kill', 0, 'kill', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('command_of_the_pit_arcane_surge', 0, 0, 'skill_type', 0, '{"is":"spell"}'),
('command_of_the_pit_arcane_surge', 0, 1, 'count', 0, '{"of":"stat:number_of_caster_abyss_jewels","at_least":1}'),
('tombfist_intimidate_melee_abyss', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('tombfist_intimidate_melee_abyss', 0, 1, 'count', 0, '{"of":"stat:number_of_melee_abyss_jewels","at_least":1}'),
('tombfist_maim_ranged_abyss', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('tombfist_maim_ranged_abyss', 0, 1, 'count', 0, '{"of":"stat:number_of_ranged_abyss_jewels","at_least":1}'),
('abyss_ranged_blind_on_attack_hit', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('abyss_ranged_blind_on_attack_hit', 0, 1, 'count', 0, '{"of":"stat:number_of_ranged_abyss_jewels","at_least":1}'),
('abyss_ranged_onslaught_on_kill', 0, 0, 'count', 0, '{"of":"stat:number_of_ranged_abyss_jewels","at_least":1}'),
('abyss_ranged_onslaught_on_kill', 0, 1, 'chance', 0, '{"percent":{"from":"roll"}}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('command_of_the_pit_arcane_surge', 0, 'buff', '{"buff":"arcane_surge"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('tombfist_intimidate_melee_abyss', 0, 'debuff', '{"debuff":"intimidated"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('tombfist_maim_ranged_abyss', 0, 'debuff', '{"debuff":"maimed"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('abyss_ranged_blind_on_attack_hit', 0, 'debuff', '{"debuff":"blinded"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('abyss_ranged_onslaught_on_kill', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'local_spells_gain_arcane_surge_on_hit_with_caster_abyss_jewel_socketed' THEN 'command_of_the_pit_arcane_surge'
    WHEN 'local_attacks_intimidate_on_hit_for_4_seconds_with_melee_abyss_jewel_socketed' THEN 'tombfist_intimidate_melee_abyss'
    WHEN 'local_attacks_maim_on_hit_for_4_seconds_with_ranged_abyss_jewel_socketed' THEN 'tombfist_maim_ranged_abyss'
    WHEN 'local_blind_enemies_on_attack_hits_with_ranged_abyss_jewel_socketed' THEN 'abyss_ranged_blind_on_attack_hit'
    WHEN 'local_attacks_grant_onslaught_on_kill_chance_%_with_ranged_abyss_jewel_socketed' THEN 'abyss_ranged_onslaught_on_kill'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'local_spells_gain_arcane_surge_on_hit_with_caster_abyss_jewel_socketed',
    'local_attacks_intimidate_on_hit_for_4_seconds_with_melee_abyss_jewel_socketed',
    'local_attacks_maim_on_hit_for_4_seconds_with_ranged_abyss_jewel_socketed',
    'local_blind_enemies_on_attack_hits_with_ranged_abyss_jewel_socketed',
    'local_attacks_grant_onslaught_on_kill_chance_%_with_ranged_abyss_jewel_socketed'
);

-- ====================================================================================================================
-- C. Code-Handled Focus, Abyssal Gaze, Unique Jewel & Condition-Decided Stats (fx_stats)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Focus.cs', why = NULL, fit = NULL
WHERE stat IN (
    'restore_energy_shield_and_mana_when_you_focus_%',
    'minions_recover_%_maximum_life_when_you_focus',
    'chill_nearby_enemies_when_you_focus',
    'shock_nearby_enemies_for_x_ms_when_you_focus',
    'shock_self_for_x_ms_when_you_focus'
);

UPDATE fx_stats SET handled = 'code', ref = 'Skills.cs, Player.cs', why = NULL, fit = NULL
WHERE stat = 'skills_cost_no_mana_while_focused';

UPDATE fx_stats SET handled = 'code', ref = 'PlayerStatSteps.cs', why = NULL, fit = NULL
WHERE stat IN (
    'evasion_rating_%_as_life_regeneration_per_minute_during_focus',
    'gain_+%_physical_damage_as_random_element_if_cast_elemental_weakness_in_past_10_seconds',
    'abyssal_gaze_unholy_might_on_you_penetrate_enemy_chaos_resistance_%_if_enough_minion_abyss_jewels',
    'abyssal_gaze_unholy_might_on_you_withered_effect_+%_if_enough_minion_abyss_jewels',
    'abyssal_gaze_minion_abyss_jewels_needed'
);

UPDATE fx_stats SET handled = 'code', ref = 'CriticalStrikes.cs', why = NULL, fit = NULL
WHERE stat = 'extra_critical_rolls_during_focus';

UPDATE fx_stats SET handled = 'code', ref = 'AbyssJewels.cs', why = NULL, fit = NULL
WHERE stat IN (
    'damage_+%_per_abyss_jewel_type',
    'movement_velocity_+%_with_magic_abyss_jewel_socketed',
    'elemental_ailment_on_self_duration_+%_with_rare_abyss_jewel_socketed',
    'reservation_efficiency_+%_with_unique_abyss_jewel_socketed',
    'local_minion_accuracy_rating_with_minion_abyss_jewel_socketed'
);

UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs', why = NULL, fit = NULL
WHERE stat = 'minion_damage_over_time_multiplier_+_per_minion_abyss_jewel_up_to_+30';

UPDATE fx_stats SET handled = 'code', ref = 'SupportGemBuffs.cs', why = NULL, fit = NULL
WHERE stat IN (
    'arcane_surge_effect_on_self_+%_per_caster_abyss_jewel_up_to_+40%',
    'abyssal_gaze_arcane_surge_on_you_damage_taken_goes_to_mana_%_if_enough_caster_abyss_jewels',
    'abyssal_gaze_arcane_surge_on_you_mana_cost_efficiency_+%_if_enough_caster_abyss_jewels',
    'abyssal_gaze_caster_abyss_jewels_needed'
);

UPDATE fx_stats SET handled = 'code', ref = 'GatewayProjectileModifiers.cs', why = NULL, fit = NULL
WHERE stat = 'projecitle_chance_to_be_able_to_chain_from_terrain_%_per_ranged_abyss_jewel_up_to_20%';

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL
WHERE stat = 'main_hand_critical_strike_chance_+%_per_melee_abyss_jewel_up_to_+200%';

UPDATE fx_stats SET handled = 'code', ref = 'OffHandPanel.cs, GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE stat = 'off_hand_critical_strike_multiplier_+_per_melee_abyss_jewel_up_to_+100';

UPDATE fx_stats SET handled = 'code', ref = 'Monsters.cs, TargetStateModifiers.cs', why = NULL, fit = NULL
WHERE stat IN (
    'abyssal_gaze_maim_you_apply_causes_cannot_deal_critical_strikes_if_enough_ranged_abyss_jewels',
    'abyssal_gaze_ranged_abyss_jewels_needed',
    'abyssal_gaze_intimidate_you_apply_causes_damage_+%_final_if_enough_melee_abyss_jewels',
    'abyssal_gaze_intimidate_you_apply_causes_attack_damage_taken_+%_if_enough_melee_abyss_jewels',
    'abyssal_gaze_melee_abyss_jewels_needed'
);

UPDATE fx_stats SET handled = 'code', ref = 'GemLevels.cs', why = NULL, fit = NULL
WHERE stat IN (
    'base_elemental_skill_gem_level_+_if_6_unique_influence_amoung_equipped_non_amulet_items',
    'base_elemental_support_gem_level_+_if_6_unique_influence_amoung_equipped_non_amulet_items'
);

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE stat IN (
    'inflict_hallowing_flame_on_hit_while_on_consecrated_ground',
    'local_inflict_hallowing_flame_on_hit',
    'inflict_hallowing_flame_on_melee_hit_chance_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Penetration.cs', why = NULL, fit = NULL
WHERE stat = 'manabond_lightning_penetration_%_while_on_low_mana';

UPDATE fx_stats SET handled = 'code', ref = 'ItemUtilityFlaskSources.cs, IncomingDamage.cs', why = NULL, fit = NULL
WHERE stat IN (
    'local_unique_soul_ripper_flask_cannot_gain_flask_charges_during_flask_effect',
    'local_unique_vinktars_flask_shock_proliferation_radius_during_flask_effect',
    'local_flask_life_leech_on_damage_taken_%_permyriad_during_flask_effect'
);

UPDATE fx_stats SET handled = 'code', ref = 'PlayerAilments.cs', why = NULL, fit = NULL
WHERE stat = 'map_players_action_speed_+%_while_chilled';

UPDATE fx_stats SET handled = 'code', ref = 'PlayerStatSteps.cs, PlayerHitDamage.cs, AilmentPanelStats.cs', why = NULL, fit = NULL
WHERE stat = 'map_players_damage_+%_final_per_equipped_item';

UPDATE fx_stats SET handled = 'code', ref = 'Mageblood.cs', why = NULL, fit = NULL
WHERE stat = 'map_players_gain_onslaught_during_flask_effect';
