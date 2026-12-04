-- Passives, ascendancies, and unique items batch 1 + #9 recount audit updates.
--
-- Summary:
--   A. Marks 48 already-built dynamically-read / code-handled stats accurately in fx_stats (#9 recount).
--   B. Adds 20 unbuilt ring-slot unique mods via fx_item_local (left_ring / right_ring).
--   C. Adds 3 high-impact passive & ascendancy aliases via fx_aliases (Shadowed Blood, Anointed Flesh, Indomitable Resolve).
--   D. Adds 26 unbuilt conditional passives, cluster notables, ascendancies & uniques via fx_modifiers.
--   E. Adds 38 brand-new engine='effects' rules via fx_rules (notables, ascendancies, flasks, shields, and uniques).

-- ====================================================================================================================
-- A. #9 Recount: mark dynamically-read and already-coded stats accurately in fx_stats
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'Reservations.ReservationContext', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'anger_mana_reservation_efficiency_+%',
    'arctic_armour_mana_reservation_efficiency_+%',
    'blood_sand_mana_reservation_efficiency_+%',
    'clarity_mana_reservation_efficiency_+%',
    'determination_mana_reservation_efficiency_+%',
    'discipline_mana_reservation_efficiency_+%',
    'flesh_stone_mana_reservation_efficiency_+%',
    'grace_mana_reservation_efficiency_+%',
    'haste_mana_reservation_efficiency_+%',
    'hatred_mana_reservation_efficiency_+%',
    'herald_of_agony_mana_reservation_efficiency_+%',
    'herald_of_ash_mana_reservation_efficiency_+%',
    'herald_of_ice_mana_reservation_efficiency_+%',
    'herald_of_purity_mana_reservation_efficiency_+%',
    'herald_of_thunder_mana_reservation_efficiency_+%',
    'malevolence_mana_reservation_efficiency_+%',
    'petrified_blood_mana_reservation_efficiency_+%',
    'precision_mana_reservation_efficiency_+%',
    'pride_mana_reservation_efficiency_+%',
    'purity_of_elements_mana_reservation_efficiency_+%',
    'purity_of_fire_mana_reservation_efficiency_+%',
    'purity_of_ice_mana_reservation_efficiency_+%',
    'purity_of_lightning_mana_reservation_efficiency_+%',
    'skitterbots_mana_reservation_efficiency_+%',
    'spellslinger_mana_reservation_efficiency_+%',
    'vitality_mana_reservation_efficiency_+%',
    'wrath_mana_reservation_efficiency_+%',
    'zealotry_mana_reservation_efficiency_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'AccuracyRating (weapon family)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'axe_accuracy_rating', 'axe_accuracy_rating_+%',
    'bow_accuracy_rating', 'bow_accuracy_rating_+%',
    'claw_accuracy_rating', 'claw_accuracy_rating_+%',
    'dagger_accuracy_rating', 'dagger_accuracy_rating_+%',
    'mace_accuracy_rating', 'mace_accuracy_rating_+%',
    'staff_accuracy_rating', 'staff_accuracy_rating_+%',
    'sword_accuracy_rating', 'sword_accuracy_rating_+%',
    'wand_accuracy_rating', 'wand_accuracy_rating_+%'
);

UPDATE fx_stats SET handled = 'code', ref = CASE stat
    WHEN 'trickster_damage_over_time_+%_final' THEN 'AilmentPanelStats'
    WHEN 'elementalist_ignite_damage_+%_final' THEN 'AilmentPanelStats'
    WHEN 'chance_to_gain_unholy_might_on_kill_for_4_seconds_%' THEN 'MinionOutcomes'
    WHEN 'cover_in_frost_on_hit' THEN 'GolemCombat'
    WHEN 'cover_in_frost_on_hit_%' THEN 'GolemCombat'
    WHEN 'adrenaline_on_vaal_skill_use_duration_ms' THEN 'VaalUses'
    WHEN 'gain_adrenaline_for_X_seconds_on_low_life_unless_you_have_adrenaline' THEN 'AscendancyBuffs'
    WHEN 'fire_skill_chance_to_inflict_fire_exposure_%' THEN 'MonsterAilments'
    WHEN 'cold_skill_chance_to_inflict_cold_exposure_%' THEN 'MonsterAilments'
    WHEN 'chance_to_create_consecrated_ground_on_melee_kill_%' THEN 'MonsterAilments'
    WHEN 'chance_to_intimidate_nearby_enemies_on_melee_kill_%' THEN 'MonsterAilments'
    END, why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'trickster_damage_over_time_+%_final',
    'elementalist_ignite_damage_+%_final',
    'chance_to_gain_unholy_might_on_kill_for_4_seconds_%',
    'cover_in_frost_on_hit',
    'cover_in_frost_on_hit_%',
    'adrenaline_on_vaal_skill_use_duration_ms',
    'gain_adrenaline_for_X_seconds_on_low_life_unless_you_have_adrenaline',
    'fire_skill_chance_to_inflict_fire_exposure_%',
    'cold_skill_chance_to_inflict_cold_exposure_%',
    'chance_to_create_consecrated_ground_on_melee_kill_%',
    'chance_to_intimidate_nearby_enemies_on_melee_kill_%'
);

-- ====================================================================================================================
-- B. 20 Unbuilt Ring-Slot Unique Mods (fx_item_local)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_item_local (stat, ord, slot, counts_as, scale, note) VALUES
('local_left_ring_slot_base_all_ailment_duration_on_self_+%', 0, 'left_ring', 'base_all_ailment_duration_on_self_+%', 1, 'Left ring slot: #% increased Duration of Ailments on You'),
('local_right_ring_slot_base_all_ailment_duration_on_self_+%', 0, 'right_ring', 'base_all_ailment_duration_on_self_+%', 1, 'Right ring slot: #% increased Duration of Ailments on You'),
('local_left_ring_slot_cold_damage_taken_%_as_fire', 0, 'left_ring', 'cold_damage_taken_%_as_fire', 1, 'Left ring slot: #% of Cold Damage from Hits taken as Fire Damage'),
('local_left_ring_slot_fire_damage_taken_%_as_lightning', 0, 'left_ring', 'fire_damage_taken_%_as_lightning', 1, 'Left ring slot: #% of Fire Damage from Hits taken as Lightning Damage'),
('local_left_ring_slot_lightning_damage_taken_%_as_cold', 0, 'left_ring', 'lightning_damage_taken_%_as_cold', 1, 'Left ring slot: #% of Lightning Damage from Hits taken as Cold Damage'),
('local_right_ring_slot_cold_damage_taken_%_as_lightning', 0, 'right_ring', 'cold_damage_taken_%_as_lightning', 1, 'Right ring slot: #% of Cold Damage from Hits taken as Lightning Damage'),
('local_right_ring_slot_fire_damage_taken_%_as_cold', 0, 'right_ring', 'fire_damage_taken_%_as_cold', 1, 'Right ring slot: #% of Fire Damage from Hits taken as Cold Damage'),
('local_right_ring_slot_lightning_damage_taken_%_as_fire', 0, 'right_ring', 'lightning_damage_taken_%_as_fire', 1, 'Right ring slot: #% of Lightning Damage from Hits taken as Fire Damage'),
('local_left_ring_slot_curse_effect_on_self_+%', 0, 'left_ring', 'curse_effect_on_self_+%', 1, 'Left ring slot: #% increased Effect of Curses on you'),
('local_right_ring_slot_curse_effect_on_self_+%', 0, 'right_ring', 'curse_effect_on_self_+%', 1, 'Right ring slot: #% increased Effect of Curses on you'),
('local_left_ring_slot_evasion_rating', 0, 'left_ring', 'base_evasion_rating', 1, 'Left ring slot: +# to Evasion Rating'),
('local_right_ring_slot_physical_damage_reduction_rating', 0, 'right_ring', 'base_physical_damage_reduction_rating', 1, 'Right ring slot: +# to Armour'),
('local_left_ring_slot_mana_regeneration_rate_+%', 0, 'left_ring', 'mana_regeneration_rate_+%', 1, 'Left ring slot: #% increased Mana Regeneration Rate'),
('local_left_ring_slot_minion_damage_taken_+%', 0, 'left_ring', 'minion_damage_taken_+%', 1, 'Left ring slot: Minions take #% increased Damage'),
('local_right_ring_slot_minion_damage_taken_+%', 0, 'right_ring', 'minion_damage_taken_+%', 1, 'Right ring slot: Minions take #% increased Damage'),
('local_left_ring_slot_projectiles_from_spells_cannot_chain', 0, 'left_ring', 'projectiles_from_spells_cannot_chain', 1, 'Snakepit left ring slot: Projectiles from Spells cannot Chain'),
('local_left_ring_slot_projectiles_from_spells_fork', 0, 'left_ring', 'projectiles_from_spells_fork', 1, 'Snakepit left ring slot: Projectiles from Spells Fork'),
('local_right_ring_slot_projectiles_from_spells_cannot_fork', 0, 'right_ring', 'projectiles_from_spells_cannot_fork', 1, 'Snakepit right ring slot: Projectiles from Spells cannot Fork'),
('local_left_ring_slot_skill_effect_duration_+%', 0, 'left_ring', 'skill_effect_duration_+%', 1, 'Left ring slot: #% increased Skill Effect Duration'),
('local_right_ring_slot_skill_effect_duration_+%', 0, 'right_ring', 'skill_effect_duration_+%', 1, 'Right ring slot: #% increased Skill Effect Duration');

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_item_local', why = NULL, fit = NULL
WHERE stat IN (
    'local_left_ring_slot_base_all_ailment_duration_on_self_+%',
    'local_right_ring_slot_base_all_ailment_duration_on_self_+%',
    'local_left_ring_slot_cold_damage_taken_%_as_fire',
    'local_left_ring_slot_fire_damage_taken_%_as_lightning',
    'local_left_ring_slot_lightning_damage_taken_%_as_cold',
    'local_right_ring_slot_cold_damage_taken_%_as_lightning',
    'local_right_ring_slot_fire_damage_taken_%_as_cold',
    'local_right_ring_slot_lightning_damage_taken_%_as_fire',
    'local_left_ring_slot_curse_effect_on_self_+%',
    'local_right_ring_slot_curse_effect_on_self_+%',
    'local_left_ring_slot_evasion_rating',
    'local_right_ring_slot_physical_damage_reduction_rating',
    'local_left_ring_slot_mana_regeneration_rate_+%',
    'local_left_ring_slot_minion_damage_taken_+%',
    'local_right_ring_slot_minion_damage_taken_+%',
    'local_left_ring_slot_projectiles_from_spells_cannot_chain',
    'local_left_ring_slot_projectiles_from_spells_fork',
    'local_right_ring_slot_projectiles_from_spells_cannot_fork',
    'local_left_ring_slot_skill_effect_duration_+%',
    'local_right_ring_slot_skill_effect_duration_+%'
);

-- ====================================================================================================================
-- C. Passive & Ascendancy Multi-Stat Aliases (fx_aliases)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_aliases (stat, ord, counts_as, scale, note) VALUES
('unaffected_by_damaging_ailments', 0, 'unaffected_by_ignite', 1, 'Assassin Shadowed Blood + uniques: Unaffected by Damaging Ailments'),
('unaffected_by_damaging_ailments', 1, 'base_unaffected_by_bleeding', 1, NULL),
('unaffected_by_damaging_ailments', 2, 'base_unaffected_by_poison', 1, NULL),
('shocked_chilled_effect_on_self_+%', 0, 'chill_effectiveness_on_self_+%', 1, 'Anointed Flesh & elemental resistance notables: reduced Effect of Chill and Shock on you'),
('shocked_chilled_effect_on_self_+%', 1, 'shocked_effect_on_self_+%', 1, NULL),
('marauder_hidden_ascendancy_damage_taken_+%_final', 0, 'damage_taken_+%_final', 1, 'Berserker Indomitable Resolve: Take #% more/less Damage');

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_aliases', why = NULL, fit = NULL
WHERE stat IN (
    'unaffected_by_damaging_ailments',
    'shocked_chilled_effect_on_self_+%',
    'marauder_hidden_ascendancy_damage_taken_+%_final'
);

-- ====================================================================================================================
-- D. 26 Conditional Passives, Cluster Notables, Ascendancies & Uniques (fx_modifiers)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('occultist_immune_to_stun_while_has_energy_shield', 0, 'base_cannot_be_stunned', 'flag', 1.0, '[{"if":"state","key":"_while_you_have_energy_shield"}]', 'self', 1, 0, 'Occultist Vile Bastion / Ascendant Occultist: Cannot be Stunned while you have Energy Shield', 'base_cannot_be_stunned', NULL),
('spell_damage_+%_while_not_low_mana', 0, 'spell_damage_+%', 'increased', 1.0, '[{"if":"state","is":"while_not_on_low_mana"}]', 'self', 1, 0, 'Sharp Intellect / DAMAGE FROM MANA', 'spell_damage_+%', NULL),
('cast_speed_+%_while_holding_staff', 0, 'base_cast_speed_+%', 'increased', 1.0, '[{"if":"state","is":"while_holding_staff"}]', 'self', 1, 0, 'Staff Cast Speed and Block + uniques', 'base_cast_speed_+%', NULL),
('global_critical_strike_chance_while_dual_wielding_+%', 0, 'critical_strike_chance_+%', 'increased', 1.0, '[{"if":"weapon","is":"dual wielding"}]', 'self', 1, 0, 'Twin Savagery: #% increased Critical Strike Chance while Dual Wielding', 'critical_strike_chance_+%', NULL),
('elemental_ailment_duration_on_self_+%_while_holding_shield', 0, 'self_elemental_status_duration_-%', 'increased', -1.0, '[{"if":"weapon","is":"shield"}]', 'self', 1, 0, 'Arcane Sanctuary: #% reduced Elemental Ailment Duration on you while holding a Shield', 'self_elemental_status_duration_-%', NULL),
('elemental_damage_+%_if_enemy_chilled_recently', 0, 'elemental_damage_+%', 'increased', 1.0, '[{"if":"recently","event":"chilled_enemy"}]', 'self', 1, 0, 'Sadist: #% increased Elemental Damage if you have Chilled an Enemy Recently', 'elemental_damage_+%', NULL),
('elemental_damage_+%_if_enemy_ignited_recently', 0, 'elemental_damage_+%', 'increased', 1.0, '[{"if":"recently","event":"ignited_enemy"}]', 'self', 1, 0, 'Sadist: #% increased Elemental Damage if you have Ignited an Enemy Recently', 'elemental_damage_+%', NULL),
('elemental_damage_+%_if_enemy_shocked_recently', 0, 'elemental_damage_+%', 'increased', 1.0, '[{"if":"recently","event":"shocked_enemy"}]', 'self', 1, 0, 'Sadist: #% increased Elemental Damage if you have Shocked an Enemy Recently', 'elemental_damage_+%', NULL),
('mana_regeneration_rate_+%_if_enemy_frozen_recently', 0, 'mana_regeneration_rate_+%', 'increased', 1.0, '[{"if":"recently","event":"froze_enemy"}]', 'self', 1, 0, 'Inspired Oppression: #% increased Mana Regeneration Rate if you have Frozen an Enemy Recently', 'mana_regeneration_rate_+%', NULL),
('mana_regeneration_rate_+%_if_enemy_shocked_recently', 0, 'mana_regeneration_rate_+%', 'increased', 1.0, '[{"if":"recently","event":"shocked_enemy"}]', 'self', 1, 0, 'Inspired Oppression: #% increased Mana Regeneration Rate if you have Shocked an Enemy Recently', 'mana_regeneration_rate_+%', NULL),
('attack_and_cast_speed_+%_during_onslaught', 0, 'attack_and_cast_speed_+%', 'increased', 1.0, '[{"if":"state","is":"during_onslaught"}]', 'self', 1, 0, '#% increased Attack and Cast Speed during Onslaught', 'attack_and_cast_speed_+%', NULL),
('accuracy_rating_+%_during_onslaught', 0, 'accuracy_rating_+%', 'increased', 1.0, '[{"if":"state","is":"during_onslaught"}]', 'self', 1, 0, '#% increased Accuracy Rating during Onslaught', 'accuracy_rating_+%', NULL),
('armour_and_evasion_+%_during_onslaught', 0, 'physical_damage_reduction_rating_+%', 'increased', 1.0, '[{"if":"state","is":"during_onslaught"}]', 'self', 1, 0, '#% increased Armour and Evasion during Onslaught', 'physical_damage_reduction_rating_+%', NULL),
('armour_and_evasion_+%_during_onslaught', 1, 'evasion_rating_+%', 'increased', 1.0, '[{"if":"state","is":"during_onslaught"}]', 'self', 1, 0, NULL, 'evasion_rating_+%', NULL),
('armour_and_evasion_rating_+_while_fortified', 0, 'base_physical_damage_reduction_rating', 'flat', 1.0, '[{"if":"state","is":"while_fortified"}]', 'self', 1, 0, '+# to Armour and Evasion Rating while Fortified', 'base_physical_damage_reduction_rating', NULL),
('armour_and_evasion_rating_+_while_fortified', 1, 'base_evasion_rating', 'flat', 1.0, '[{"if":"state","is":"while_fortified"}]', 'self', 1, 0, NULL, 'base_evasion_rating', NULL),
('attack_block_%_while_at_max_endurance_charges', 0, 'additional_block_%', 'flat', 1.0, '[{"if":"state","is":"while_at_maximum_endurance_charges"}]', 'self', 1, 0, 'Enduring Ward: +#% Chance to Block Attack Damage while at Maximum Endurance Charges', 'additional_block_%', NULL),
('chance_to_block_attack_damage_if_used_retaliation_recently_%', 0, 'additional_block_%', 'flat', 1.0, '[{"if":"recently","event":"used_retaliation"}]', 'self', 1, 0, 'Careful Counterattack: +#% Chance to Block Attack Damage if you used a Retaliation Skill Recently', 'additional_block_%', NULL),
('chance_to_block_spells_%_if_cast_a_spell_recently', 0, 'base_spell_block_%', 'flat', 1.0, '[{"if":"recently","event":"cast_spell"}]', 'self', 1, 0, 'Conjured Wall: +#% Chance to Block Spell Damage if you Cast a Spell Recently', 'base_spell_block_%', NULL),
('chance_to_block_attacks_%_while_channelling', 0, 'additional_block_%', 'flat', 1.0, '[{"if":"state","is":"while_channelling"}]', 'self', 1, 0, 'Stoic Focus: +#% Chance to Block Attack Damage while Channelling', 'additional_block_%', NULL),
('attack_speed_+%_if_cast_a_mark_spell_recently', 0, 'attack_speed_+%', 'increased', 1.0, '[{"if":"recently","event":"cast_a_mark_spell"}]', 'self', 1, 0, 'Relentless Pursuit: #% increased Attack Speed if you cast a Mark Spell Recently', 'attack_speed_+%', NULL),
('critical_strike_multiplier_+_if_crit_with_a_herald_skill_recently', 0, 'base_critical_strike_multiplier_+', 'flat', 1.0, '[{"if":"recently","event":"crit_with_a_herald_skill"}]', 'self', 1, 0, 'Self-Fulfilling Prophecy: +#% to Critical Strike Multiplier if you dealt a Critical Strike with a Herald Skill Recently', 'base_critical_strike_multiplier_+', NULL),
('life_regeneration_%_per_minute_if_stunned_an_enemy_recently', 0, 'life_regeneration_rate_per_minute_%', 'flat', 1.0, '[{"if":"recently","event":"stunned_an_enemy"}]', 'self', 1, 0, 'Relentless: Regenerate #% of Life per second if you have Stunned an Enemy Recently', 'life_regeneration_rate_per_minute_%', NULL),
('gain_perfect_agony_if_you_have_crit_recently', 0, 'keystone_ailment_crit', 'flag', 1.0, '[{"if":"recently","event":"crit"}]', 'self', 1, 0, 'You have Perfect Agony if you have dealt a Critical Strike Recently', 'keystone_ailment_crit', NULL),
('gain_vaal_pact_if_you_have_crit_recently', 0, 'keystone_vaal_pact', 'flag', 1.0, '[{"if":"recently","event":"crit"}]', 'self', 1, 0, 'You have Vaal Pact if you have dealt a Critical Strike Recently', 'keystone_vaal_pact', NULL),
('cannot_be_chilled_while_burning', 0, 'base_immune_to_chill', 'flag', 1.0, '[{"if":"state","key":"_while_burning"}]', 'self', 1, 0, 'Wrapped in Flame: Cannot be Chilled while Burning', 'base_immune_to_chill', NULL),
('attack_and_cast_speed_+%_while_leeching_energy_shield', 0, 'attack_and_cast_speed_+%', 'increased', 1.0, '[{"if":"state","is":"while_leeching_energy_shield"}]', 'self', 1, 0, 'Essence Rush: #% increased Attack and Cast Speed while Leeching Energy Shield', 'attack_and_cast_speed_+%', NULL),
('life_and_mana_leech_from_attack_damage_permyriad_if_killed_recently', 0, 'base_life_leech_from_attack_damage_permyriad', 'flat', 1.0, '[{"if":"recently","event":"killed_enemy"}]', 'self', 1, 0, 'Ascendant Berserker: #% of Attack Damage Leeched as Life and Mana if you have Killed Recently', 'base_life_leech_from_attack_damage_permyriad', NULL),
('life_and_mana_leech_from_attack_damage_permyriad_if_killed_recently', 1, 'base_mana_leech_from_attack_damage_permyriad', 'flat', 1.0, '[{"if":"recently","event":"killed_enemy"}]', 'self', 1, 0, NULL, 'base_mana_leech_from_attack_damage_permyriad', NULL),
('avoid_ailments_%_on_consecrated_ground', 0, 'base_avoid_chill_%', 'flat', 1.0, '[{"if":"state","is":"while_on_consecrated_ground"}]', 'self', 1, 0, '#% chance to Avoid Elemental Ailments while on Consecrated Ground', 'base_avoid_chill_%', NULL),
('avoid_ailments_%_on_consecrated_ground', 1, 'base_avoid_freeze_%', 'flat', 1.0, '[{"if":"state","is":"while_on_consecrated_ground"}]', 'self', 1, 0, NULL, 'base_avoid_freeze_%', NULL),
('avoid_ailments_%_on_consecrated_ground', 2, 'base_avoid_ignite_%', 'flat', 1.0, '[{"if":"state","is":"while_on_consecrated_ground"}]', 'self', 1, 0, NULL, 'base_avoid_ignite_%', NULL),
('avoid_ailments_%_on_consecrated_ground', 3, 'base_avoid_shock_%', 'flat', 1.0, '[{"if":"state","is":"while_on_consecrated_ground"}]', 'self', 1, 0, NULL, 'base_avoid_shock_%', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'occultist_immune_to_stun_while_has_energy_shield',
    'spell_damage_+%_while_not_low_mana',
    'cast_speed_+%_while_holding_staff',
    'global_critical_strike_chance_while_dual_wielding_+%',
    'elemental_ailment_duration_on_self_+%_while_holding_shield',
    'elemental_damage_+%_if_enemy_chilled_recently',
    'elemental_damage_+%_if_enemy_ignited_recently',
    'elemental_damage_+%_if_enemy_shocked_recently',
    'mana_regeneration_rate_+%_if_enemy_frozen_recently',
    'mana_regeneration_rate_+%_if_enemy_shocked_recently',
    'attack_and_cast_speed_+%_during_onslaught',
    'accuracy_rating_+%_during_onslaught',
    'armour_and_evasion_+%_during_onslaught',
    'armour_and_evasion_rating_+_while_fortified',
    'attack_block_%_while_at_max_endurance_charges',
    'chance_to_block_attack_damage_if_used_retaliation_recently_%',
    'chance_to_block_spells_%_if_cast_a_spell_recently',
    'chance_to_block_attacks_%_while_channelling',
    'attack_speed_+%_if_cast_a_mark_spell_recently',
    'critical_strike_multiplier_+_if_crit_with_a_herald_skill_recently',
    'life_regeneration_%_per_minute_if_stunned_an_enemy_recently',
    'gain_perfect_agony_if_you_have_crit_recently',
    'gain_vaal_pact_if_you_have_crit_recently',
    'cannot_be_chilled_while_burning',
    'attack_and_cast_speed_+%_while_leeching_energy_shield',
    'life_and_mana_leech_from_attack_damage_permyriad_if_killed_recently',
    'avoid_ailments_%_on_consecrated_ground'
);

-- ====================================================================================================================
-- E. 38 Real Event & Standing Rules (fx_rules, engine = 'effects')
-- ====================================================================================================================

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('unholy_might_on_crit_4s', 'buffs', '#% chance to gain Unholy Might for 4 seconds on Critical Strike', NULL, 'built', 'parts', 'Overwhelming Malice cluster notable + unique.', 'effects'),
('unholy_might_on_block_3s', 'buffs', '#% chance to gain Unholy Might on Block for 3 seconds', NULL, 'built', 'parts', 'Unique shields: Unholy Might on Block.', 'effects'),
('unholy_might_on_kill_3s', 'buffs', '#% chance to gain Unholy Might for 3 seconds on Kill', NULL, 'built', 'parts', 'Unique items: Unholy Might for 3 seconds on Kill.', 'effects'),
('unholy_might_on_melee_kill_4s', 'buffs', '#% chance to gain Unholy Might for 4 seconds on Melee Kill', NULL, 'built', 'parts', 'Unique items: Unholy Might for 4 seconds on Melee Kill.', 'effects'),
('nearby_enemies_chaotic_might_on_kill', 'nearby', '#% chance to grant Chaotic Might to nearby Enemies on Kill', NULL, 'built', 'parts', 'Grants Chaotic/Unholy Might bundle to nearby enemies on Kill.', 'effects'),
('minion_unholy_might_on_kill_4s', 'minions', 'Minions have #% chance to gain Unholy Might for 4 seconds on Kill', NULL, 'built', 'parts', 'Grants Unholy Might bundle to minions when a minion kills.', 'effects'),
('smoke_cloud_when_hit', 'ground', '#% chance to create a Smoke Cloud when Hit', NULL, 'built', 'parts', 'Master of Immolation notable + unique.', 'effects'),
('smoke_cloud_on_kill', 'ground', '#% chance to create a Smoke Cloud on Kill', NULL, 'built', 'parts', 'Smoking Remains cluster notable.', 'effects'),
('chilled_ground_on_freeze_3s', 'ground', '#% chance to create Chilled Ground when you Freeze an Enemy', NULL, 'built', 'parts', 'Creates Chilled Ground at enemy for 3s on Freeze.', 'effects'),
('chilled_ground_when_hit_by_attack', 'ground', '#% chance to create Chilled Ground when Hit with an Attack', NULL, 'built', 'parts', 'Creates Chilled Ground at self for 4s when hit by an attack.', 'effects'),
('enemies_drop_chilled_ground_when_hitting_you', 'ground', '#% chance for Enemies to drop Chilled Ground when Hitting you', NULL, 'built', 'parts', '2s cooldown: drops Chilled Ground at attacker.', 'effects'),
('enemies_drop_shocked_ground_when_hitting_you', 'ground', '#% chance for Enemies to drop Shocked Ground when Hitting you', NULL, 'built', 'parts', '2s cooldown: drops Shocked Ground at attacker.', 'effects'),
('consecrated_ground_when_hit_8s', 'ground', '#% chance to create Consecrated Ground when Hit, lasting 8 seconds', NULL, 'built', 'parts', 'Creates Consecrated Ground at self for 8s when hit.', 'effects'),
('consecrated_ground_on_block', 'ground', '#% chance to create Consecrated Ground when you Block', NULL, 'built', 'parts', 'Creates Consecrated Ground at self for 4s on block.', 'effects'),
('consecrated_ground_on_crit', 'ground', 'Creates Consecrated Ground on Critical Strike', NULL, 'built', 'parts', 'Creates Consecrated Ground at self for 4s on critical strike.', 'effects'),
('consecrated_ground_on_hit_6s', 'ground', '#% chance to create Consecrated Ground on Hit, lasting 6 seconds', NULL, 'built', 'parts', 'Creates Consecrated Ground at enemy for 6s on hit.', 'effects'),
('consecrated_ground_on_death_6s', 'ground', '#% chance to create Consecrated Ground on Death, lasting 6 seconds', NULL, 'built', 'parts', 'Creates Consecrated Ground at self for 6s on self death.', 'effects'),
('life_200_on_attack_hit', 'recovery', '#% chance to gain 200 Life on Hit with Attacks', NULL, 'built', 'parts', 'Excess Sustenance cluster notable.', 'effects'),
('recover_es_on_spell_block', 'recovery', 'Recover # Energy Shield when you Block Spell Damage', NULL, 'built', 'parts', 'Safeguard passive notable.', 'effects'),
('recover_es_on_spell_suppress', 'recovery', 'Recover # Energy Shield when you Suppress Spell Damage', NULL, 'built', 'parts', 'Instinct passive notable.', 'effects'),
('recover_mana_pct_on_cursed_kill', 'recovery', 'Recover #% of Mana when you Kill a Cursed Enemy', NULL, 'built', 'parts', 'Curse cluster notables: recover % maximum mana on killing cursed enemy.', 'effects'),
('recover_es_from_evasion_on_block', 'recovery', 'Recover Energy Shield equal to #% of Evasion Rating when you Block', NULL, 'built', 'parts', 'Uses quantity:evasion scaled by 0.01 (per-roll %).', 'effects'),
('curse_punishment_on_melee_block', 'curses', 'Curse Enemies with Punishment when you Block their Melee Damage, ignoring Curse Limit', NULL, 'built', 'parts', 'Unique shields: level 15 Punishment on melee block.', 'effects'),
('curse_elemental_weakness_on_spell_block', 'curses', 'Curse Enemies with Elemental Weakness when you Block their Spell Damage, ignoring Curse Limit', NULL, 'built', 'parts', 'Unique shields: level 15 Elemental Weakness on spell block.', 'effects'),
('curse_temporal_chains_on_projectile_block', 'curses', 'Curse Enemies with Temporal Chains when you Block their Projectile Attack Damage, ignoring Curse Limit', NULL, 'built', 'parts', 'Unique shields: level 15 Temporal Chains on projectile block.', 'effects'),
('curse_flammability_on_block', 'curses', 'Curse Enemies with Flammability on Block', NULL, 'built', 'parts', 'Unique shield: Flammability on block.', 'effects'),
('magmatic_strikes_every_10s', 'buffs', 'Every 10 seconds, gain #% of Physical Damage as Extra Fire Damage for 4 seconds', NULL, 'built', 'parts', 'Magmatic Strikes cluster notable using active + repeat timer.', 'effects'),
('elemental_overload_every_16s', 'buffs', 'Every 16 seconds you gain Elemental Overload for 8 seconds', NULL, 'built', 'parts', 'Unique rotating Elemental Overload buff using active + repeat timer.', 'effects'),
('prayer_of_glory_warcry_allies', 'buffs', 'If you have Warcried Recently, you and nearby allies have #% increased Attack, Cast and Movement Speed', NULL, 'built', 'parts', 'Guardian Prayer of Glory + unique: 4s grant to nearby allies on Warcry.', 'effects'),
('flask_unholy_might_during_effect', 'flasks', 'Unholy Might during Effect', NULL, 'built', 'parts', 'Sin''s Rebirth: grants Unholy Might while the flask effect stands.', 'effects'),
('flask_all_exposure_nearby_on_use', 'flasks', 'Inflict Fire, Cold and Lightning Exposure on nearby Enemies when used', NULL, 'built', 'parts', 'Flask-use rule applying Fire, Cold, and Lightning Exposure to nearby enemies.', 'effects'),
('flask_hinder_nearby_if_not_full_life', 'flasks', 'Hinders nearby Enemies if used while not on Full Life', NULL, 'built', 'parts', 'Flask-use rule hindering nearby enemies for 4s when not on full life.', 'effects'),
('vinktar_shock_nearby_during_flask', 'flasks', 'Shocks nearby Enemies during Effect, causing 10% increased Damage taken', NULL, 'built', 'parts', 'Vessel of Vinktar: pulses 10% Shock onto nearby enemies while flask is active.', 'effects'),
('kaoms_binding_nearby_phys_to_fire', 'nearby', 'Nearby Enemies Convert #% of their Physical Damage to Fire', NULL, 'built', 'parts', 'Kaom''s Binding belt + Juggernaut Born under Fire + Reliquarian Kaom''s Binding.', 'effects'),
('vile_imprecations_nearby_malediction', 'nearby', 'Nearby Enemies have Malediction', NULL, 'built', 'parts', 'Necromancer Vile Imprecations + unique: standing Malediction aura on nearby enemies.', 'effects'),
('local_wither_on_hit_vs_poisoned', 'debuffs', 'Wither on Hit against Enemies with at least # Poison on them', NULL, 'built', 'parts', 'Unique weapon: applies Withered on hit when target has at least roll poisons.', 'effects'),
('vanquisher_crush_full_life', 'debuffs', 'Crush Enemies for # seconds when you Hit them while they are on Full Life', NULL, 'built', 'parts', 'Vanquisher passive notable: Crushes full-life enemies on hit.', 'effects'),
('primal_spirit_mana_on_attack_hit', 'recovery', 'Gain # Mana per Enemy Hit with Attacks if you have used a Mana Flask in the past 10 seconds', NULL, 'built', 'parts', 'Primal Spirit passive notable using recently with 10s window.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('unholy_might_on_crit_4s', 0, 'stat', 'chance_to_gain_unholy_might_on_crit_for_4_seconds_%'),
('unholy_might_on_block_3s', 0, 'stat', 'chance_to_gain_unholy_might_on_block_%'),
('unholy_might_on_kill_3s', 0, 'stat', 'chance_to_gain_unholy_might_on_kill_for_3_seconds_%'),
('unholy_might_on_melee_kill_4s', 0, 'stat', 'chance_to_gain_unholy_might_on_melee_kill_%'),
('nearby_enemies_chaotic_might_on_kill', 0, 'stat', 'chance_to_grant_nearby_enemies_old_unholy_might_on_kill_%'),
('minion_unholy_might_on_kill_4s', 0, 'stat', 'minion_chance_to_gain_unholy_might_on_kill_for_4_seconds_%'),
('smoke_cloud_when_hit', 0, 'stat', 'ground_smoke_when_hit_%'),
('smoke_cloud_on_kill', 0, 'stat', 'create_smoke_cloud_on_kill_%_chance'),
('chilled_ground_on_freeze_3s', 0, 'stat', 'chilled_ground_on_freeze_%_chance_for_3_seconds'),
('chilled_ground_when_hit_by_attack', 0, 'stat', 'chilled_ground_when_hit_with_attack_%'),
('enemies_drop_chilled_ground_when_hitting_you', 0, 'stat', 'enemies_hitting_you_drop_chilled_ground_%'),
('enemies_drop_shocked_ground_when_hitting_you', 0, 'stat', 'enemies_hitting_you_drop_shocked_ground_%'),
('consecrated_ground_when_hit_8s', 0, 'stat', 'consecrate_ground_for_3_seconds_when_hit_%'),
('consecrated_ground_on_block', 0, 'stat', 'consecrate_on_block_%_chance_to_create'),
('consecrated_ground_on_crit', 0, 'stat', 'consecrate_on_crit_%_chance_to_create'),
('consecrated_ground_on_hit_6s', 0, 'stat', 'consecrated_ground_on_hit'),
('consecrated_ground_on_death_6s', 0, 'stat', 'consecrated_ground_on_death'),
('life_200_on_attack_hit', 0, 'stat', 'chance_to_gain_200_life_on_hit_with_attacks_%'),
('recover_es_on_spell_block', 0, 'stat', 'recover_x_energy_shield_on_spell_block'),
('recover_es_on_spell_suppress', 0, 'stat', 'recover_x_energy_shield_on_suppressing_spell'),
('recover_mana_pct_on_cursed_kill', 0, 'stat', 'recover_%_maximum_mana_on_killing_cursed_enemy'),
('recover_es_from_evasion_on_block', 0, 'stat', 'energy_shield_%_of_evasion_rating_gained_on_block'),
('curse_punishment_on_melee_block', 0, 'stat', 'curse_on_melee_block_level_15_punishment'),
('curse_elemental_weakness_on_spell_block', 0, 'stat', 'curse_on_spell_block_level_15_elemental_weakness'),
('curse_temporal_chains_on_projectile_block', 0, 'stat', 'curse_on_projectile_block_level_15_temporal_chains'),
('curse_flammability_on_block', 0, 'stat', 'curse_on_block_%_chance_flammability_with_+20%_effect'),
('magmatic_strikes_every_10s', 0, 'stat', 'every_10_seconds_physical_damage_%_to_add_as_fire_for_3_seconds'),
('elemental_overload_every_16s', 0, 'stat', 'elemental_overload_rotation_active'),
('prayer_of_glory_warcry_allies', 0, 'stat', 'guardian_warcry_grant_attack_cast_and_movement_speed_to_you_and_nearby_allies_+%'),
('flask_unholy_might_during_effect', 0, 'item', 'local_flask_unholy_might_during_flask_effect'),
('flask_all_exposure_nearby_on_use', 0, 'item', 'local_flask_inflict_fire_cold_lightning_exposure_on_nearby_enemies_on_use'),
('flask_hinder_nearby_if_not_full_life', 0, 'item', 'local_flask_hinder_nearby_enemies_%_for_4_seconds_if_not_on_full_life'),
('vinktar_shock_nearby_during_flask', 0, 'item', 'local_unique_flask_shock_nearby_enemies_during_flask_effect'),
('kaoms_binding_nearby_phys_to_fire', 0, 'stat', 'local_nearby_enemies_base_physical_damage_%_to_convert_to_fire'),
('kaoms_binding_nearby_phys_to_fire', 1, 'item', 'local_nearby_enemies_base_physical_damage_%_to_convert_to_fire'),
('vile_imprecations_nearby_malediction', 0, 'stat', 'local_display_nearby_enemies_have_malediction'),
('vile_imprecations_nearby_malediction', 1, 'item', 'local_display_nearby_enemies_have_malediction'),
('local_wither_on_hit_vs_poisoned', 0, 'item', 'local_wither_on_hit_vs_enemies_with_X_or_higher_poisons'),
('vanquisher_crush_full_life', 0, 'stat', 'crush_on_hit_ms_vs_full_life_enemies'),
('primal_spirit_mana_on_attack_hit', 0, 'stat', 'mana_gained_on_attack_hit_if_used_mana_flask_in_past_10_seconds');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('unholy_might_on_crit_4s', 0, 'critical', '{}'),
('unholy_might_on_block_3s', 0, 'block', '{}'),
('unholy_might_on_kill_3s', 0, 'kill', '{}'),
('unholy_might_on_melee_kill_4s', 0, 'hit', '{}'),
('nearby_enemies_chaotic_might_on_kill', 0, 'kill', '{}'),
('minion_unholy_might_on_kill_4s', 0, 'kill', '{"who":"minion"}'),
('smoke_cloud_when_hit', 0, 'when_hit', '{}'),
('smoke_cloud_on_kill', 0, 'kill', '{}'),
('chilled_ground_on_freeze_3s', 0, 'inflict', '{}'),
('chilled_ground_when_hit_by_attack', 0, 'when_hit', '{}'),
('enemies_drop_chilled_ground_when_hitting_you', 0, 'when_hit', '{}'),
('enemies_drop_shocked_ground_when_hitting_you', 0, 'when_hit', '{}'),
('consecrated_ground_when_hit_8s', 0, 'when_hit', '{}'),
('consecrated_ground_on_block', 0, 'block', '{}'),
('consecrated_ground_on_crit', 0, 'critical', '{}'),
('consecrated_ground_on_hit_6s', 0, 'hit', '{}'),
('consecrated_ground_on_death_6s', 0, 'death', '{"whose":"self"}'),
('life_200_on_attack_hit', 0, 'hit', '{}'),
('recover_es_on_spell_block', 0, 'block', '{}'),
('recover_es_on_spell_suppress', 0, 'when_hit', '{}'),
('recover_mana_pct_on_cursed_kill', 0, 'kill', '{}'),
('recover_es_from_evasion_on_block', 0, 'block', '{}'),
('curse_punishment_on_melee_block', 0, 'block', '{}'),
('curse_elemental_weakness_on_spell_block', 0, 'block', '{}'),
('curse_temporal_chains_on_projectile_block', 0, 'block', '{}'),
('curse_flammability_on_block', 0, 'block', '{}'),
('magmatic_strikes_every_10s', 0, 'active', '{}'),
('elemental_overload_every_16s', 0, 'active', '{}'),
('prayer_of_glory_warcry_allies', 0, 'skill_use', '{}'),
('flask_unholy_might_during_effect', 0, 'active', '{}'),
('flask_all_exposure_nearby_on_use', 0, 'flask_use', '{}'),
('flask_hinder_nearby_if_not_full_life', 0, 'flask_use', '{}'),
('vinktar_shock_nearby_during_flask', 0, 'active', '{}'),
('kaoms_binding_nearby_phys_to_fire', 0, 'active', '{}'),
('vile_imprecations_nearby_malediction', 0, 'active', '{}'),
('local_wither_on_hit_vs_poisoned', 0, 'hit', '{}'),
('vanquisher_crush_full_life', 0, 'hit', '{}'),
('primal_spirit_mana_on_attack_hit', 0, 'hit', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('unholy_might_on_crit_4s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('unholy_might_on_block_3s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('unholy_might_on_kill_3s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('unholy_might_on_melee_kill_4s', 0, 0, 'skill_type', 0, '{"is":"melee"}'),
('unholy_might_on_melee_kill_4s', 0, 1, 'enemy_state', 0, '{"is":"killed"}'),
('unholy_might_on_melee_kill_4s', 0, 2, 'chance', 0, '{"percent":{"from":"roll"}}'),
('nearby_enemies_chaotic_might_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('minion_unholy_might_on_kill_4s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('smoke_cloud_when_hit', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('smoke_cloud_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('chilled_ground_on_freeze_3s', 0, 0, 'inflicted', 0, '{"is":"freeze"}'),
('chilled_ground_on_freeze_3s', 0, 1, 'chance', 0, '{"percent":{"from":"roll"}}'),
('chilled_ground_when_hit_by_attack', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('chilled_ground_when_hit_by_attack', 0, 1, 'chance', 0, '{"percent":{"from":"roll"}}'),
('enemies_drop_chilled_ground_when_hitting_you', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('enemies_drop_chilled_ground_when_hitting_you', 0, 1, 'cooldown', 0, '{"seconds":2}'),
('enemies_drop_shocked_ground_when_hitting_you', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('enemies_drop_shocked_ground_when_hitting_you', 0, 1, 'cooldown', 0, '{"seconds":2}'),
('consecrated_ground_when_hit_8s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('consecrated_ground_on_block', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('consecrated_ground_on_crit', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('consecrated_ground_on_hit_6s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('consecrated_ground_on_death_6s', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('life_200_on_attack_hit', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('life_200_on_attack_hit', 0, 1, 'chance', 0, '{"percent":{"from":"roll"}}'),
('recover_es_on_spell_block', 0, 0, 'skill_type', 0, '{"is":"spell"}'),
('recover_es_on_spell_suppress', 0, 0, 'suppressed', 0, '{}'),
('recover_mana_pct_on_cursed_kill', 0, 0, 'enemy_state', 0, '{"is":"cursed"}'),
('curse_punishment_on_melee_block', 0, 0, 'skill_type', 0, '{"is":"melee"}'),
('curse_elemental_weakness_on_spell_block', 0, 0, 'skill_type', 0, '{"is":"spell"}'),
('curse_temporal_chains_on_projectile_block', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('curse_temporal_chains_on_projectile_block', 0, 1, 'skill_type', 1, '{"is":"melee"}'),
('curse_flammability_on_block', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('prayer_of_glory_warcry_allies', 0, 0, 'skill_type', 0, '{"is":"warcry"}'),
('flask_hinder_nearby_if_not_full_life', 0, 0, 'full_life', 1, '{}'),
('local_wither_on_hit_vs_poisoned', 0, 0, 'enemy_poison_count', 0, '{"at_least":{"from":"roll"}}'),
('vanquisher_crush_full_life', 0, 0, 'enemy_state', 0, '{"is":"full_life"}'),
('primal_spirit_mana_on_attack_hit', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('primal_spirit_mana_on_attack_hit', 0, 1, 'recently', 0, '{"event":"used_mana_flask","seconds":10}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('unholy_might_on_crit_4s', 0, 'buff', '{"buff":"old_unholy_might","values":[{"fixed":30}]}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('unholy_might_on_block_3s', 0, 'buff', '{"buff":"old_unholy_might","values":[{"fixed":30}]}', 'self', '{}', '{}', '[{"timer":"duration","seconds":3}]'),
('unholy_might_on_kill_3s', 0, 'buff', '{"buff":"old_unholy_might","values":[{"fixed":30}]}', 'self', '{}', '{}', '[{"timer":"duration","seconds":3}]'),
('unholy_might_on_melee_kill_4s', 0, 'buff', '{"buff":"old_unholy_might","values":[{"fixed":30}]}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('nearby_enemies_chaotic_might_on_kill', 0, 'grant', '{"bundle":{"buff":"unholy_might"}}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"duration","seconds":4}]'),
('minion_unholy_might_on_kill_4s', 0, 'grant', '{"bundle":{"buff":"unholy_might"}}', 'minions', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('smoke_cloud_when_hit', 0, 'ground', '{"kind":"smoke_cloud","radius":14}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('smoke_cloud_on_kill', 0, 'ground', '{"kind":"smoke_cloud","radius":14}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('chilled_ground_on_freeze_3s', 0, 'ground', '{"kind":"chilled_ground","radius":14}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":3}]'),
('chilled_ground_when_hit_by_attack', 0, 'ground', '{"kind":"chilled_ground","radius":14}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('enemies_drop_chilled_ground_when_hitting_you', 0, 'ground', '{"kind":"chilled_ground","radius":14}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('enemies_drop_shocked_ground_when_hitting_you', 0, 'ground', '{"kind":"shocked_ground","radius":14}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('consecrated_ground_when_hit_8s', 0, 'ground', '{"kind":"consecrated_ground","radius":14}', 'self', '{}', '{}', '[{"timer":"duration","seconds":8}]'),
('consecrated_ground_on_block', 0, 'ground', '{"kind":"consecrated_ground","radius":14}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('consecrated_ground_on_crit', 0, 'ground', '{"kind":"consecrated_ground","radius":14}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('consecrated_ground_on_hit_6s', 0, 'ground', '{"kind":"consecrated_ground","radius":14}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":6}]'),
('consecrated_ground_on_death_6s', 0, 'ground', '{"kind":"consecrated_ground","radius":14}', 'self', '{}', '{}', '[{"timer":"duration","seconds":6}]'),
('life_200_on_attack_hit', 0, 'recover', '{"pool":"life"}', 'self', '{}', '200', '[]'),
('recover_es_on_spell_block', 0, 'recover', '{"pool":"energy_shield"}', 'self', '{}', '{"from":"roll"}', '[]'),
('recover_es_on_spell_suppress', 0, 'recover', '{"pool":"energy_shield"}', 'self', '{}', '{"from":"roll"}', '[]'),
('recover_mana_pct_on_cursed_kill', 0, 'recover', '{"pool":"mana","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('recover_es_from_evasion_on_block', 0, 'recover', '{"pool":"energy_shield"}', 'self', '{}', '{"from":"roll","scale":0.01,"per":"quantity:evasion"}', '[]'),
('curse_punishment_on_melee_block', 0, 'curse', '{"curse":"punishment","ignore":"curse_limit"}', 'enemy', '{}', '15', '[]'),
('curse_elemental_weakness_on_spell_block', 0, 'curse', '{"curse":"elemental_weakness","ignore":"curse_limit"}', 'enemy', '{}', '15', '[]'),
('curse_temporal_chains_on_projectile_block', 0, 'curse', '{"curse":"temporal_chains","ignore":"curse_limit"}', 'enemy', '{}', '15', '[]'),
('curse_flammability_on_block', 0, 'curse', '{"curse":"flammability"}', 'enemy', '{}', '15', '[]'),
('magmatic_strikes_every_10s', 0, 'grant', '{"bundle":{"name":"magmatic_strikes","stats":{"physical_damage_%_to_add_as_fire":{"from":"roll"}}}}', 'self', '{}', '{}', '[{"timer":"repeat","seconds":10},{"timer":"duration","seconds":4}]'),
('elemental_overload_every_16s', 0, 'grant', '{"bundle":{"name":"elemental_overload_rotation","stats":{"keystone_elemental_overload":1}}}', 'self', '{}', '{}', '[{"timer":"repeat","seconds":16},{"timer":"duration","seconds":8}]'),
('prayer_of_glory_warcry_allies', 0, 'grant', '{"bundle":{"name":"prayer_of_glory","stats":{"attack_speed_+%":{"from":"roll"},"base_cast_speed_+%":{"from":"roll"},"base_movement_velocity_+%":{"from":"roll"}}}}', 'allies_near', '{"radius":60}', '{}', '[{"timer":"duration","seconds":4}]'),
('flask_unholy_might_during_effect', 0, 'grant', '{"bundle":{"buff":"unholy_might"}}', 'self', '{}', '{}', '[{"timer":"source"}]'),
('flask_all_exposure_nearby_on_use', 0, 'debuff', '{"debuff":"fire_exposure"}', 'enemies_near', '{"radius":60}', '-10', '[{"timer":"duration","seconds":4}]'),
('flask_all_exposure_nearby_on_use', 1, 'debuff', '{"debuff":"cold_exposure"}', 'enemies_near', '{"radius":60}', '-10', '[{"timer":"duration","seconds":4}]'),
('flask_all_exposure_nearby_on_use', 2, 'debuff', '{"debuff":"lightning_exposure"}', 'enemies_near', '{"radius":60}', '-10', '[{"timer":"duration","seconds":4}]'),
('flask_hinder_nearby_if_not_full_life', 0, 'debuff', '{"debuff":"hindered"}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"duration","seconds":4}]'),
('vinktar_shock_nearby_during_flask', 0, 'ailment', '{"ailment":"shock"}', 'enemies_near', '{"radius":60}', '10', '[{"timer":"repeat","seconds":1},{"timer":"duration","seconds":2}]'),
('kaoms_binding_nearby_phys_to_fire', 0, 'grant', '{"bundle":{"name":"kaoms_binding","stats":{"base_physical_damage_%_to_convert_to_fire":{"from":"roll"}}}}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"source"}]'),
('vile_imprecations_nearby_malediction', 0, 'grant', '{"bundle":{"name":"malediction","shows":"malediction","stats":{"damage_+%":-10,"base_damage_taken_+%":10}}}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"source"}]'),
('local_wither_on_hit_vs_poisoned', 0, 'debuff', '{"debuff":"withered"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":2}]'),
('vanquisher_crush_full_life', 0, 'debuff', '{"debuff":"crushed"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll","scale":0.001}}]'),
('primal_spirit_mana_on_attack_hit', 0, 'recover', '{"pool":"mana"}', 'self', '{}', '{"from":"roll"}', '[]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'chance_to_gain_unholy_might_on_crit_for_4_seconds_%' THEN 'unholy_might_on_crit_4s'
    WHEN 'chance_to_gain_unholy_might_on_block_%' THEN 'unholy_might_on_block_3s'
    WHEN 'chance_to_gain_unholy_might_on_kill_for_3_seconds_%' THEN 'unholy_might_on_kill_3s'
    WHEN 'chance_to_gain_unholy_might_on_melee_kill_%' THEN 'unholy_might_on_melee_kill_4s'
    WHEN 'chance_to_grant_nearby_enemies_old_unholy_might_on_kill_%' THEN 'nearby_enemies_chaotic_might_on_kill'
    WHEN 'minion_chance_to_gain_unholy_might_on_kill_for_4_seconds_%' THEN 'minion_unholy_might_on_kill_4s'
    WHEN 'ground_smoke_when_hit_%' THEN 'smoke_cloud_when_hit'
    WHEN 'create_smoke_cloud_on_kill_%_chance' THEN 'smoke_cloud_on_kill'
    WHEN 'chilled_ground_on_freeze_%_chance_for_3_seconds' THEN 'chilled_ground_on_freeze_3s'
    WHEN 'chilled_ground_when_hit_with_attack_%' THEN 'chilled_ground_when_hit_by_attack'
    WHEN 'enemies_hitting_you_drop_chilled_ground_%' THEN 'enemies_drop_chilled_ground_when_hitting_you'
    WHEN 'enemies_hitting_you_drop_shocked_ground_%' THEN 'enemies_drop_shocked_ground_when_hitting_you'
    WHEN 'consecrate_ground_for_3_seconds_when_hit_%' THEN 'consecrated_ground_when_hit_8s'
    WHEN 'consecrate_on_block_%_chance_to_create' THEN 'consecrated_ground_on_block'
    WHEN 'consecrate_on_crit_%_chance_to_create' THEN 'consecrated_ground_on_crit'
    WHEN 'consecrated_ground_on_hit' THEN 'consecrated_ground_on_hit_6s'
    WHEN 'consecrated_ground_on_death' THEN 'consecrated_ground_on_death_6s'
    WHEN 'chance_to_gain_200_life_on_hit_with_attacks_%' THEN 'life_200_on_attack_hit'
    WHEN 'recover_x_energy_shield_on_spell_block' THEN 'recover_es_on_spell_block'
    WHEN 'recover_x_energy_shield_on_suppressing_spell' THEN 'recover_es_on_spell_suppress'
    WHEN 'recover_%_maximum_mana_on_killing_cursed_enemy' THEN 'recover_mana_pct_on_cursed_kill'
    WHEN 'energy_shield_%_of_evasion_rating_gained_on_block' THEN 'recover_es_from_evasion_on_block'
    WHEN 'curse_on_melee_block_level_15_punishment' THEN 'curse_punishment_on_melee_block'
    WHEN 'curse_on_spell_block_level_15_elemental_weakness' THEN 'curse_elemental_weakness_on_spell_block'
    WHEN 'curse_on_projectile_block_level_15_temporal_chains' THEN 'curse_temporal_chains_on_projectile_block'
    WHEN 'curse_on_block_%_chance_flammability_with_+20%_effect' THEN 'curse_flammability_on_block'
    WHEN 'every_10_seconds_physical_damage_%_to_add_as_fire_for_3_seconds' THEN 'magmatic_strikes_every_10s'
    WHEN 'elemental_overload_rotation_active' THEN 'elemental_overload_every_16s'
    WHEN 'guardian_warcry_grant_attack_cast_and_movement_speed_to_you_and_nearby_allies_+%' THEN 'prayer_of_glory_warcry_allies'
    WHEN 'local_flask_unholy_might_during_flask_effect' THEN 'flask_unholy_might_during_effect'
    WHEN 'local_flask_inflict_fire_cold_lightning_exposure_on_nearby_enemies_on_use' THEN 'flask_all_exposure_nearby_on_use'
    WHEN 'local_flask_hinder_nearby_enemies_%_for_4_seconds_if_not_on_full_life' THEN 'flask_hinder_nearby_if_not_full_life'
    WHEN 'local_unique_flask_shock_nearby_enemies_during_flask_effect' THEN 'vinktar_shock_nearby_during_flask'
    WHEN 'local_nearby_enemies_base_physical_damage_%_to_convert_to_fire' THEN 'kaoms_binding_nearby_phys_to_fire'
    WHEN 'local_display_nearby_enemies_have_malediction' THEN 'vile_imprecations_nearby_malediction'
    WHEN 'local_wither_on_hit_vs_enemies_with_X_or_higher_poisons' THEN 'local_wither_on_hit_vs_poisoned'
    WHEN 'crush_on_hit_ms_vs_full_life_enemies' THEN 'vanquisher_crush_full_life'
    WHEN 'mana_gained_on_attack_hit_if_used_mana_flask_in_past_10_seconds' THEN 'primal_spirit_mana_on_attack_hit'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'chance_to_gain_unholy_might_on_crit_for_4_seconds_%',
    'chance_to_gain_unholy_might_on_block_%',
    'chance_to_gain_unholy_might_on_kill_for_3_seconds_%',
    'chance_to_gain_unholy_might_on_melee_kill_%',
    'chance_to_grant_nearby_enemies_old_unholy_might_on_kill_%',
    'minion_chance_to_gain_unholy_might_on_kill_for_4_seconds_%',
    'ground_smoke_when_hit_%',
    'create_smoke_cloud_on_kill_%_chance',
    'chilled_ground_on_freeze_%_chance_for_3_seconds',
    'chilled_ground_when_hit_with_attack_%',
    'enemies_hitting_you_drop_chilled_ground_%',
    'enemies_hitting_you_drop_shocked_ground_%',
    'consecrate_ground_for_3_seconds_when_hit_%',
    'consecrate_on_block_%_chance_to_create',
    'consecrate_on_crit_%_chance_to_create',
    'consecrated_ground_on_hit',
    'consecrated_ground_on_death',
    'chance_to_gain_200_life_on_hit_with_attacks_%',
    'recover_x_energy_shield_on_spell_block',
    'recover_x_energy_shield_on_suppressing_spell',
    'recover_%_maximum_mana_on_killing_cursed_enemy',
    'energy_shield_%_of_evasion_rating_gained_on_block',
    'curse_on_melee_block_level_15_punishment',
    'curse_on_spell_block_level_15_elemental_weakness',
    'curse_on_projectile_block_level_15_temporal_chains',
    'curse_on_block_%_chance_flammability_with_+20%_effect',
    'every_10_seconds_physical_damage_%_to_add_as_fire_for_3_seconds',
    'elemental_overload_rotation_active',
    'guardian_warcry_grant_attack_cast_and_movement_speed_to_you_and_nearby_allies_+%',
    'local_flask_unholy_might_during_flask_effect',
    'local_flask_inflict_fire_cold_lightning_exposure_on_nearby_enemies_on_use',
    'local_flask_hinder_nearby_enemies_%_for_4_seconds_if_not_on_full_life',
    'local_unique_flask_shock_nearby_enemies_during_flask_effect',
    'local_nearby_enemies_base_physical_damage_%_to_convert_to_fire',
    'local_display_nearby_enemies_have_malediction',
    'local_wither_on_hit_vs_enemies_with_X_or_higher_poisons',
    'crush_on_hit_ms_vs_full_life_enemies',
    'mana_gained_on_attack_hit_if_used_mana_flask_in_past_10_seconds'
);
