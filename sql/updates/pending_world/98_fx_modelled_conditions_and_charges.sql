-- Goal Wave 2 (#1 — Modelled Conditions & Per-Charge Scaling):
--   A. 18 recent-event conditional stats (already recorded in RecentEvents) via fx_modifiers.
--   B. 6 per-charge scaling stats (Endurance/Frenzy/Power charges) via fx_modifiers ("per") + ChargeEffects.
--   C. 19 newly modelled state/equipment/aura/attribute/rage conditions via fx_modifiers & fx_rules (engine='effects').
--   D. Mark Cryonic/Synaptic ring resistance ignore stats wired in Combat.cs + NamedItemConditions.cs.

-- ====================================================================================================================
-- A. Recent-Event Conditional Modifiers (fx_modifiers — events already recorded in RecentEvents)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('additional_physical_damage_reduction_%_if_not_damaged_by_a_hit_recently', 0, 'base_additional_physical_damage_reduction_%', 'flat', 1.0, '[{"if":"recently","event":"Item.DamagedByHit","not":true}]', 'self', 1, 0, '#% additional Physical Damage Reduction if you haven''t been Hit Recently', 'base_additional_physical_damage_reduction_%', NULL),
('movement_speed_+%_if_have_not_taken_damage_recently', 0, 'base_movement_velocity_+%', 'increased', 1.0, '[{"if":"recently","event":"Item.DamagedByHit","not":true}]', 'self', 1, 0, '#% increased Movement Speed if you haven''t Taken Damage Recently', 'base_movement_velocity_+%', NULL),
('chance_to_block_spells_%_if_damaged_by_a_hit_recently', 0, 'base_spell_block_%', 'flat', 1.0, '[{"if":"recently","event":"Item.DamagedByHit"}]', 'self', 1, 0, '+#% Chance to Block Spell Damage if you were Damaged by a Hit Recently', 'base_spell_block_%', NULL),
('area_of_effect_+%_if_culled_recently', 0, 'base_skill_area_of_effect_+%', 'increased', 1.0, '[{"if":"recently","event":"culled"}]', 'self', 1, 0, '#% increased Area of Effect if you have Culled an Enemy Recently', 'base_skill_area_of_effect_+%', NULL),
('area_of_effect_+%_if_enemy_stunned_with_two_handed_melee_weapon_recently', 0, 'base_skill_area_of_effect_+%', 'increased', 1.0, '[{"if":"recently","event":"stunned_with_two_handed_melee_weapon"}]', 'self', 1, 0, '#% increased Area of Effect if you have Stunned an Enemy with a Two Handed Melee Weapon Recently', 'base_skill_area_of_effect_+%', NULL),
('attack_speed_+%_if_enemy_hit_with_main_hand_weapon_recently', 0, 'attack_speed_+%', 'increased', 1.0, '[{"if":"recently","event":"hit_with_main_hand_weapon"}]', 'self', 1, 0, '#% increased Attack Speed if you have Hit an Enemy with your Main Hand Weapon Recently', 'attack_speed_+%', NULL),
('movement_speed_+%_if_enemy_hit_with_off_hand_weapon_recently', 0, 'base_movement_velocity_+%', 'increased', 1.0, '[{"if":"recently","event":"hit_with_off_hand_weapon"}]', 'self', 1, 0, '#% increased Movement Speed if you have Hit an Enemy with your Off Hand Weapon Recently', 'base_movement_velocity_+%', NULL),
('chance_to_deal_double_damage_%_if_crit_with_two_handed_melee_weapon_recently', 0, 'chance_to_deal_double_damage_%', 'flat', 1.0, '[{"if":"recently","event":"crit_with_two_handed_melee_weapon"}]', 'self', 1, 0, '#% chance to deal Double Damage if you have dealt a Critical Strike with a Two Handed Melee Weapon Recently', 'chance_to_deal_double_damage_%', NULL),
('critical_strike_chance_+%_if_have_been_shocked_recently', 0, 'critical_strike_chance_+%', 'increased', 1.0, '[{"if":"recently","event":"been_shocked"}]', 'self', 1, 0, '#% increased Critical Strike Chance if you have been Shocked Recently', 'critical_strike_chance_+%', NULL),
('cannot_be_shocked_if_you_have_been_shocked_recently', 0, 'base_cannot_be_shocked', 'flag', 1.0, '[{"if":"recently","event":"been_shocked"}]', 'self', 1, 0, 'Cannot be Shocked if you have been Shocked Recently', 'base_cannot_be_shocked', NULL),
('damage_+%_if_have_been_ignited_recently', 0, 'damage_+%', 'increased', 1.0, '[{"if":"recently","event":"been_ignited"}]', 'self', 1, 0, '#% increased Damage if you have been Ignited Recently', 'damage_+%', NULL),
('cannot_be_ignited_if_you_have_been_ignited_recently', 0, 'base_cannot_be_ignited', 'flag', 1.0, '[{"if":"recently","event":"been_ignited"}]', 'self', 1, 0, 'Cannot be Ignited if you have been Ignited Recently', 'base_cannot_be_ignited', NULL),
('elemental_damage_+%_if_cursed_enemy_killed_recently', 0, 'elemental_damage_+%', 'increased', 1.0, '[{"if":"recently","event":"killed_cursed_enemy"}]', 'self', 1, 0, '#% increased Elemental Damage if you have Killed a Cursed Enemy Recently', 'elemental_damage_+%', NULL),
('self_take_no_extra_damage_from_critical_strikes_if_energy_shield_recharge_started_recently', 0, 'self_take_no_extra_damage_from_critical_strikes', 'flag', 1.0, '[{"if":"recently","event":"energy_shield_recharge_started"}]', 'self', 1, 0, 'Take no Extra Damage from Critical Strikes if Energy Shield Recharge started Recently', 'self_take_no_extra_damage_from_critical_strikes', NULL),
('spell_suppression_chance_%_if_taken_spell_damage_recently', 0, 'base_spell_suppression_chance_%', 'flat', 1.0, '[{"if":"recently","event":"taken_spell_damage"}]', 'self', 1, 0, '+#% chance to Suppress Spell Damage if you have taken Spell Damage Recently', 'base_spell_suppression_chance_%', NULL),
('cast_speed_+%_if_player_minion_has_been_killed_recently', 0, 'base_cast_speed_+%', 'increased', 1.0, '[{"if":"recently","event":"player_minion_died"}]', 'self', 1, 0, '#% increased Cast Speed if a Minion has been Killed Recently', 'base_cast_speed_+%', NULL),
('minion_attack_and_cast_speed_+%_if_you_or_minions_have_killed_enemy_recently', 0, 'minion_attack_and_cast_speed_+%', 'increased', 1.0, '[{"if":"recently","event":"killed_enemy"}]', 'self', 1, 0, 'Minions have #% increased Attack and Cast Speed if you or your Minions have Killed Recently', 'minion_attack_and_cast_speed_+%', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'additional_physical_damage_reduction_%_if_not_damaged_by_a_hit_recently',
    'movement_speed_+%_if_have_not_taken_damage_recently',
    'chance_to_block_spells_%_if_damaged_by_a_hit_recently',
    'area_of_effect_+%_if_culled_recently',
    'area_of_effect_+%_if_enemy_stunned_with_two_handed_melee_weapon_recently',
    'attack_speed_+%_if_enemy_hit_with_main_hand_weapon_recently',
    'movement_speed_+%_if_enemy_hit_with_off_hand_weapon_recently',
    'chance_to_deal_double_damage_%_if_crit_with_two_handed_melee_weapon_recently',
    'critical_strike_chance_+%_if_have_been_shocked_recently',
    'cannot_be_shocked_if_you_have_been_shocked_recently',
    'damage_+%_if_have_been_ignited_recently',
    'cannot_be_ignited_if_you_have_been_ignited_recently',
    'elemental_damage_+%_if_cursed_enemy_killed_recently',
    'self_take_no_extra_damage_from_critical_strikes_if_energy_shield_recharge_started_recently',
    'spell_suppression_chance_%_if_taken_spell_damage_recently',
    'cast_speed_+%_if_player_minion_has_been_killed_recently',
    'minion_attack_and_cast_speed_+%_if_you_or_minions_have_killed_enemy_recently'
);

-- ====================================================================================================================
-- B. Per-Charge Modifiers (fx_modifiers "per" -> ChargeEffects.LoadTable)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('bleed_damage_+%_per_endurance_charge', 0, 'bleeding_damage_+%', 'increased', 1.0, '[]', 'self', 1, 0, '#% increased Damage with Bleeding per Endurance Charge', 'bleeding_damage_+%', '{"of":"endurance_charge"}'),
('cold_damage_over_time_multiplier_+_per_power_charge', 0, 'cold_dot_multiplier_+', 'flat', 1.0, '[]', 'self', 1, 0, '+#% to Cold Damage over Time Multiplier per Power Charge', 'cold_dot_multiplier_+', '{"of":"power_charge"}'),
('elemental_damage_taken_+%_per_endurance_charge', 0, 'fire_damage_taken_+%', 'increased', 1.0, '[]', 'self', 1, 0, '#% increased Elemental Damage taken per Endurance Charge', 'fire_damage_taken_+%', '{"of":"endurance_charge"}'),
('elemental_damage_taken_+%_per_endurance_charge', 1, 'cold_damage_taken_+%', 'increased', 1.0, '[]', 'self', 1, 0, NULL, 'cold_damage_taken_+%', '{"of":"endurance_charge"}'),
('elemental_damage_taken_+%_per_endurance_charge', 2, 'lightning_damage_taken_+%', 'increased', 1.0, '[]', 'self', 1, 0, NULL, 'lightning_damage_taken_+%', '{"of":"endurance_charge"}'),
('life_mana_es_recovery_rate_+%_per_endurance_charge', 0, 'life_recovery_rate_+%', 'increased', 1.0, '[]', 'self', 1, 0, '#% increased Life, Mana and Energy Shield Recovery Rate per Endurance Charge', 'life_recovery_rate_+%', '{"of":"endurance_charge"}'),
('life_mana_es_recovery_rate_+%_per_endurance_charge', 1, 'mana_recovery_rate_+%', 'increased', 1.0, '[]', 'self', 1, 0, NULL, 'mana_recovery_rate_+%', '{"of":"endurance_charge"}'),
('life_mana_es_recovery_rate_+%_per_endurance_charge', 2, 'energy_shield_recovery_rate_+%', 'increased', 1.0, '[]', 'self', 1, 0, NULL, 'energy_shield_recovery_rate_+%', '{"of":"endurance_charge"}'),
('mana_cost_-%_per_endurance_charge', 0, 'mana_cost_+%', 'increased', -1.0, '[]', 'self', 1, 0, '#% reduced Mana Cost of Skills per Endurance Charge', 'mana_cost_+%', '{"of":"endurance_charge"}'),
('penetrate_elemental_resistance_per_frenzy_charge_%', 0, 'base_penetrate_elemental_resistances_%', 'flat', 1.0, '[]', 'self', 1, 0, 'Damage Penetrates #% Elemental Resistances per Frenzy Charge', 'base_penetrate_elemental_resistances_%', '{"of":"frenzy_charge"}');

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'bleed_damage_+%_per_endurance_charge',
    'cold_damage_over_time_multiplier_+_per_power_charge',
    'elemental_damage_taken_+%_per_endurance_charge',
    'life_mana_es_recovery_rate_+%_per_endurance_charge',
    'mana_cost_-%_per_endurance_charge',
    'penetrate_elemental_resistance_per_frenzy_charge_%'
);

-- ====================================================================================================================
-- C. Newly Modelled State, Equipment, Charge-Min, Rage & Attribute Conditions (fx_modifiers & fx_rules)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('physical_damage_reduction_rating_+%_while_chilled_or_frozen', 0, 'physical_damage_reduction_rating_+%', 'increased', 1.0, '[{"if":"state","is":"while_chilled_or_frozen"}]', 'self', 1, 0, '#% increased Armour while Chilled or Frozen', 'physical_damage_reduction_rating_+%', NULL),
('curse_effect_on_self_+%_while_under_effect_of_life_or_mana_flask', 0, 'curse_effect_on_self_+%', 'increased', 1.0, '[{"if":"state","is":"while_under_effect_of_life_or_mana_flask"}]', 'self', 1, 0, '#% increased Effect of Curses on you while under the effect of a Life or Mana Flask', 'curse_effect_on_self_+%', NULL),
('non_damaging_ailment_effect_+%_on_self_while_under_effect_of_life_or_mana_flask', 0, 'non_damaging_ailment_effect_+%_on_self', 'increased', 1.0, '[{"if":"state","is":"while_under_effect_of_life_or_mana_flask"}]', 'self', 1, 0, '#% increased Effect of Non-Damaging Ailments on you while under the effect of a Life or Mana Flask', 'non_damaging_ailment_effect_+%_on_self', NULL),
('attacks_poison_while_at_max_frenzy_charges', 0, 'global_poison_on_hit', 'flag', 1.0, '[{"if":"state","is":"while_at_max_frenzy_charges"}]', 'self', 1, 0, 'Attacks Poison on Hit while at Maximum Frenzy Charges', 'global_poison_on_hit', NULL),
('determination_aura_effect_+%_while_at_minimum_endurance_charges', 0, 'determination_aura_effect_+%', 'increased', 1.0, '[{"if":"state","is":"while_at_minimum_endurance_charges"}]', 'self', 1, 0, 'Determination has #% increased Aura Effect while at Minimum Endurance Charges', 'determination_aura_effect_+%', NULL),
('grace_aura_effect_+%_while_at_minimum_frenzy_charges', 0, 'grace_aura_effect_+%', 'increased', 1.0, '[{"if":"state","is":"while_at_minimum_frenzy_charges"}]', 'self', 1, 0, 'Grace has #% increased Aura Effect while at Minimum Frenzy Charges', 'grace_aura_effect_+%', NULL),
('discipline_aura_effect_+%_while_at_minimum_power_charges', 0, 'discipline_aura_effect_+%', 'increased', 1.0, '[{"if":"state","is":"while_at_minimum_power_charges"}]', 'self', 1, 0, 'Discipline has #% increased Aura Effect while at Minimum Power Charges', 'discipline_aura_effect_+%', NULL),
('double_damage_%_chance_while_wielding_mace_sceptre_staff', 0, 'chance_to_deal_double_damage_%', 'flat', 1.0, '[{"if":"state","is":"while_wielding_mace_sceptre_staff"}]', 'self', 1, 0, '#% chance to deal Double Damage while wielding a Mace, Sceptre or Staff', 'chance_to_deal_double_damage_%', NULL),
('attack_cast_and_movement_speed_+%_while_do_not_have_iron_reflexes', 0, 'attack_and_cast_speed_+%', 'increased', 1.0, '[{"if":"state","is":"while_do_not_have_iron_reflexes"}]', 'self', 1, 0, 'Arborix: #% increased Attack, Cast and Movement Speed while you do not have Iron Reflexes', 'attack_and_cast_speed_+%', NULL),
('attack_cast_and_movement_speed_+%_while_do_not_have_iron_reflexes', 1, 'base_movement_velocity_+%', 'increased', 1.0, '[{"if":"state","is":"while_do_not_have_iron_reflexes"}]', 'self', 1, 0, NULL, 'base_movement_velocity_+%', NULL),
('gain_player_far_shot_while_do_not_have_iron_reflexes', 0, 'player_far_shot', 'flag', 1.0, '[{"if":"state","is":"while_do_not_have_iron_reflexes"}]', 'self', 1, 0, 'Arborix: You have Far Shot while you do not have Iron Reflexes', 'player_far_shot', NULL),
('gain_scorching_sapping_brittle_confluxes_while_two_highest_attributes_equal', 0, 'virtual_always_inflict_scorch', 'flag', 1.0, '[{"if":"state","is":"while_two_highest_attributes_equal"}]', 'self', 1, 0, 'Leadership''s Price: You have Scorching, Brittle and Sapping Conflux while your two highest Attributes are equal', 'virtual_always_inflict_scorch', NULL),
('gain_scorching_sapping_brittle_confluxes_while_two_highest_attributes_equal', 1, 'virtual_always_inflict_frostburn', 'flag', 1.0, '[{"if":"state","is":"while_two_highest_attributes_equal"}]', 'self', 1, 0, NULL, 'virtual_always_inflict_frostburn', NULL),
('gain_scorching_sapping_brittle_confluxes_while_two_highest_attributes_equal', 2, 'virtual_always_inflict_sapped', 'flag', 1.0, '[{"if":"state","is":"while_two_highest_attributes_equal"}]', 'self', 1, 0, NULL, 'virtual_always_inflict_sapped', NULL),
('maximum_life_+_if_no_life_modifiers_on_equipment_except_body_armour', 0, 'base_maximum_life', 'flat', 1.0, '[{"if":"state","key":"_if_no_life_modifiers_on_equipment_except_body_armour"}]', 'self', 1, 0, 'Utula''s Hunger / Kitava''s Hunger: +# to maximum Life if there are no Life Modifiers on other Equipped Items', 'base_maximum_life', NULL),
('global_defences_+%_if_no_defence_modifiers_on_equipment_except_body_armour', 0, 'global_defences_+%', 'increased', 1.0, '[{"if":"state","key":"_if_no_defence_modifiers_on_equipment_except_body_armour"}]', 'self', 1, 0, '#% increased Global Defences if there are no Defence Modifiers on other Equipped Items', 'global_defences_+%', NULL),
('maximum_energy_shield_+_if_no_defence_modifiers_on_equipment_except_body_armour', 0, 'base_maximum_energy_shield', 'flat', 1.0, '[{"if":"state","key":"_if_no_defence_modifiers_on_equipment_except_body_armour"}]', 'self', 1, 0, '+# to maximum Energy Shield if there are no Defence Modifiers on other Equipped Items', 'base_maximum_energy_shield', NULL),
('max_fortification_while_stationary_+1_per_5', 0, 'max_fortification_+1_per_5', 'flat', 1.0, '[{"if":"state","is":"while_stationary"}]', 'self', 1, 0, '+1 to Maximum Fortification per 5 value while Stationary', 'max_fortification_+1_per_5', NULL),
('damage_+%_while_dead', 0, 'damage_+%', 'increased', 1.0, '[{"if":"state","is":"while_dead"}]', 'self', 1, 0, '#% increased Damage while Dead', 'damage_+%', NULL),
('unique_attacks_fire_X_additional_projectiles_while_in_off_hand', 0, 'number_of_additional_projectiles', 'flat', 1.0, '[]', 'self', 1, 0, 'Attacks fire # additional Projectiles while in Off Hand (gated by StatConditions)', 'number_of_additional_projectiles', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'physical_damage_reduction_rating_+%_while_chilled_or_frozen',
    'curse_effect_on_self_+%_while_under_effect_of_life_or_mana_flask',
    'non_damaging_ailment_effect_+%_on_self_while_under_effect_of_life_or_mana_flask',
    'attacks_poison_while_at_max_frenzy_charges',
    'determination_aura_effect_+%_while_at_minimum_endurance_charges',
    'grace_aura_effect_+%_while_at_minimum_frenzy_charges',
    'discipline_aura_effect_+%_while_at_minimum_power_charges',
    'double_damage_%_chance_while_wielding_mace_sceptre_staff',
    'attack_cast_and_movement_speed_+%_while_do_not_have_iron_reflexes',
    'gain_player_far_shot_while_do_not_have_iron_reflexes',
    'gain_scorching_sapping_brittle_confluxes_while_two_highest_attributes_equal',
    'maximum_life_+_if_no_life_modifiers_on_equipment_except_body_armour',
    'global_defences_+%_if_no_defence_modifiers_on_equipment_except_body_armour',
    'maximum_energy_shield_+_if_no_defence_modifiers_on_equipment_except_body_armour',
    'max_fortification_while_stationary_+1_per_5',
    'damage_+%_while_dead',
    'unique_attacks_fire_X_additional_projectiles_while_in_off_hand'
);

-- Standing & event fx_rules for newly modelled conditions (engine = 'effects')
INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('grey_wind_fire_exposure_max_rage', 'nearby', 'Nearby Enemies have Fire Exposure while at Maximum Rage', NULL, 'built', 'parts', 'The Grey Wind: applies Fire Exposure to nearby enemies while at maximum Rage (gated by StatConditions).', 'effects'),
('recover_life_pct_on_kill_with_rage', 'recovery', 'Recover #% of Life on Kill while you have Rage', NULL, 'built', 'parts', 'Rage mastery: recovers % of maximum Life on kill while player has Rage.', 'effects'),
('cover_in_ash_on_hit_while_burning', 'debuffs', '#% chance to Cover Enemies in Ash on Hit while Burning', NULL, 'built', 'parts', 'Covers enemy in Ash for 4s on hit while burning (gated by StatConditions).', 'effects'),
('onslaught_on_stance_swap_recently', 'buffs', 'You have Onslaught if you have Changed Stance Recently', NULL, 'built', 'parts', 'Grants Onslaught while changed stance recently (gated by StatConditions).', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('grey_wind_fire_exposure_max_rage', 0, 'stat', 'nearby_enemies_have_fire_exposure_while_you_are_at_maximum_rage'),
('recover_life_pct_on_kill_with_rage', 0, 'stat', 'recover_%_maximum_life_on_killing_enemy_while_you_have_rage'),
('cover_in_ash_on_hit_while_burning', 0, 'stat', 'cover_in_ash_on_hit_%_while_you_are_burning'),
('onslaught_on_stance_swap_recently', 0, 'stat', 'gain_onslaught_if_you_have_swapped_stance_recently');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('grey_wind_fire_exposure_max_rage', 0, 'active', '{}'),
('recover_life_pct_on_kill_with_rage', 0, 'kill', '{}'),
('cover_in_ash_on_hit_while_burning', 0, 'hit', '{}'),
('onslaught_on_stance_swap_recently', 0, 'active', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('cover_in_ash_on_hit_while_burning', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('grey_wind_fire_exposure_max_rage', 0, 'debuff', '{"debuff":"fire_exposure"}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('recover_life_pct_on_kill_with_rage', 0, 'recover', '{"pool":"life","does":"gain","unit":"percent"}', 'self', '{}', '{"from":"roll"}', '[]'),
('cover_in_ash_on_hit_while_burning', 0, 'debuff', '{"debuff":"covered_in_ash"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('onslaught_on_stance_swap_recently', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'nearby_enemies_have_fire_exposure_while_you_are_at_maximum_rage' THEN 'grey_wind_fire_exposure_max_rage'
    WHEN 'recover_%_maximum_life_on_killing_enemy_while_you_have_rage' THEN 'recover_life_pct_on_kill_with_rage'
    WHEN 'cover_in_ash_on_hit_%_while_you_are_burning' THEN 'cover_in_ash_on_hit_while_burning'
    WHEN 'gain_onslaught_if_you_have_swapped_stance_recently' THEN 'onslaught_on_stance_swap_recently'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'nearby_enemies_have_fire_exposure_while_you_are_at_maximum_rage',
    'recover_%_maximum_life_on_killing_enemy_while_you_have_rage',
    'cover_in_ash_on_hit_%_while_you_are_burning',
    'gain_onslaught_if_you_have_swapped_stance_recently'
);

-- ====================================================================================================================
-- D. Cryonic & Synaptic Ring Resistance Ignore (Combat.cs + NamedItemConditions.cs)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Combat.cs', why = NULL, fit = NULL
WHERE stat IN (
    'hits_ignore_enemy_cold_resistance_if_all_equipped_rings_are_cryonic',
    'hits_ignore_enemy_lightning_resistance_if_all_equipped_rings_are_synaptic'
);
