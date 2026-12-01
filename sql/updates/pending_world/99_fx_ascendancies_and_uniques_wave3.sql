-- Goal Wave 3 (#2 — Ascendancies & High-Impact 1-Line-Away Uniques):
--   A. Mark 56 newly implemented Ascendancy & Unique mechanics in fx_stats (handled = 'code').
--   B. Add data-driven fx_modifiers for The Eternity Shroud & Replica Eternity Shroud (StatConditions.EquipmentAmountId).
--   C. Add engine='effects' fx_rule for Malachai's Loop (self-shock at max Power Charges).
--   D. Mark remaining purely visual / crafting display stats.

-- ====================================================================================================================
-- A. Wave 3 Newly Implemented Ascendancy & Unique Mechanics
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'OwnAuras.cs', why = NULL, fit = NULL
WHERE stat = 'base_your_auras_are_disabled';

UPDATE fx_stats SET handled = 'code', ref = 'PlacedSkills.cs, Progression.cs', why = NULL, fit = NULL
WHERE stat = 'life_regeneration_rate_per_minute_%_per_trap_triggered_recently_up_to_20%';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterElementalAilments.cs', why = NULL, fit = NULL
WHERE stat = 'ranger_hidden_ascendancy_non_damaging_elemental_ailment_effect_+%_final';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterElementalAilments.cs, MonsterIgnites.cs', why = NULL, fit = NULL
WHERE stat IN (
    'chaos_damage_can_ignite_chill_and_shock',
    'local_hits_always_inflict_elemental_ailments'
);

UPDATE fx_stats SET handled = 'code', ref = 'SkillDurationModifiers.cs', why = NULL, fit = NULL
WHERE stat IN (
    'chaos_skill_effect_duration_+%',
    'blight_secondary_skill_effect_duration_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'BallistaTotems.cs', why = NULL, fit = NULL
WHERE stat = 'number_of_additional_shrapnel_ballistae_per_200_strength';

UPDATE fx_stats SET handled = 'code', ref = 'Projectiles.cs', why = NULL, fit = NULL
WHERE stat IN (
    'close_range_enemies_avoid_your_projectiles',
    'deadeye_projectile_damage_+%_final_max_as_distance_travelled_increases',
    'unique_bow_arborix_close_range_bow_damage_+%_final_while_have_iron_reflexes',
    'piercing_projectiles_critical_strike_chance_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Charges.cs', why = NULL, fit = NULL
WHERE stat IN (
    'additional_elemental_damage_reduction_as_half_of_chaos_resistance',
    'warcries_are_instant',
    'warcries_knock_back_enemies'
);

UPDATE fx_stats SET handled = 'code', ref = 'Player.cs, Skills.cs', why = NULL, fit = NULL
WHERE stat = 'warcries_cost_no_mana';

UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamage.cs', why = NULL, fit = NULL
WHERE stat IN (
    'chaos_damage_over_time_heals_while_leeching_life',
    'damage_from_hits_always_and_only_bypasses_energy_shield_when_not_blocked',
    'half_physical_bypasses_es_half_chaos_damages_es_when_X_corrupted_items_equipped',
    'elemental_damage_taken_+%_final_per_raised_zombie',
    'local_display_trickster_heartstopper_rotating_buff',
    'take_no_fire_damage_over_time_if_stopped_taking_fire_damage_over_time_recently',
    'gain_defiance_when_lose_life_to_hit_once_per_x_ms',
    'missing_unreserved_life_%_gained_as_life_before_hit_per_defiance',
    'lose_all_defiance_on_reaching_x_defiance'
);

UPDATE fx_stats SET handled = 'code', ref = 'HitRollModifiers.cs, Projectiles.cs', why = NULL, fit = NULL
WHERE stat IN (
    '%_chance_to_deal_150%_area_damage_+%_final',
    '%_chance_to_gain_25%_non_chaos_damage_to_add_as_chaos_damage',
    '%_chance_to_gain_50%_non_chaos_damage_to_add_as_chaos_damage',
    '%_chance_to_gain_100%_non_chaos_damage_to_add_as_chaos_damage',
    'lightning_damage_%_to_add_as_cold_per_2%_shock_effect_on_enemy'
);

UPDATE fx_stats SET handled = 'code', ref = 'AuraCatalog.cs', why = NULL, fit = NULL
WHERE stat = 'arctic_armour_no_reservation';

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE stat = 'spellslinger_mana_reservation_+%';

UPDATE fx_stats SET handled = 'code', ref = 'Cooldowns.cs', why = NULL, fit = NULL
WHERE stat = 'spellslinger_cooldown_duration_+%';

UPDATE fx_stats SET handled = 'code', ref = 'LeechSources.cs, Leech.cs', why = NULL, fit = NULL
WHERE stat IN (
    'life_leech_uses_chaos_damage_when_X_corrupted_items_equipped',
    'life_leech_applies_to_enemies_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Leech.cs, MinionOutcomes.cs', why = NULL, fit = NULL
WHERE stat IN (
    'zombie_damage_leeched_as_life_to_you_permyriad_if_over_1000_strength',
    'zombie_damage_leeched_as_energy_shield_to_you_permyriad_if_over_1000_intelligence'
);

UPDATE fx_stats SET handled = 'code', ref = 'GolemSkills.cs', why = NULL, fit = NULL
WHERE stat IN (
    'minion_elemental_damage_%_to_add_as_chaos',
    'minion_deal_no_non_cold_damage'
);

UPDATE fx_stats SET handled = 'code', ref = 'PlayerElementalAilments.cs, PlayerAilments.cs', why = NULL, fit = NULL
WHERE stat IN (
    'chill_and_freeze_duration_based_on_%_energy_shield',
    'reflect_shocks_to_enemies_in_radius'
);

UPDATE fx_stats SET handled = 'code', ref = 'MonsterAilments.cs', why = NULL, fit = NULL
WHERE stat = 'chills_from_your_hits_cause_shattering';

UPDATE fx_stats SET handled = 'code', ref = 'VaalSouls.cs', why = NULL, fit = NULL
WHERE stat = 'chance_to_gain_vaal_soul_on_enemy_shatter_%';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterPoisons.cs', why = NULL, fit = NULL
WHERE stat IN (
    'poison_duration_+%_per_poison_applied_recently',
    'cannot_poison_enemies_with_x_poisons',
    'traps_and_mines_%_chance_to_poison',
    'local_chance_for_poison_damage_+300%_final_inflicted_with_weapon'
);

UPDATE fx_stats SET handled = 'code', ref = 'PlacedSkills.cs', why = NULL, fit = NULL
WHERE stat IN (
    'mines_hinder_nearby_enemies_for_x_ms_on_arming',
    'gain_x_life_on_trap_triggered_by_an_enemy',
    'mine_extra_uses'
);

UPDATE fx_stats SET handled = 'code', ref = 'Monsters.cs', why = NULL, fit = NULL
WHERE stat IN (
    'enemies_shocked_by_you_have_physical_damage_%_converted_to_lightning',
    'damage_taken_+%_final_from_enemies_near_marked_enemy',
    'taunted_enemies_damage_+%_final_vs_non_taunt_target',
    'damage_taken_+%_to_an_element_for_4_seconds_when_hit_by_damage_from_an_element',
    'enemies_blinded_by_you_cannot_inflict_damaging_ailments'
);

UPDATE fx_stats SET handled = 'code', ref = 'Player.cs', why = NULL, fit = NULL
WHERE stat = 'mana_degeneration_per_minute_%';

-- ====================================================================================================================
-- B. Data-Driven fx_modifiers (The Eternity Shroud & Replica Eternity Shroud via StatConditions.EquipmentAmountId)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('gain_%_of_phys_as_extra_chaos_per_elder_item_equipped', 0, 'physical_damage_%_to_add_as_chaos', 'flat', 1.0, '[{"if":"count","of":"equipped_elder","not":true}]', 'self', 1, 0, 'Replica Eternity Shroud: Gain #% of Physical Damage as Extra Chaos Damage per Elder Item Equipped', 'physical_damage_%_to_add_as_chaos', NULL),
('elemental_damage_%_to_add_as_chaos_per_shaper_item_equipped', 0, 'elemental_damage_%_to_add_as_chaos', 'flat', 1.0, '[{"if":"count","of":"equipped_shaper","not":true}]', 'self', 1, 0, 'The Eternity Shroud: Gain #% of Elemental Damage as Extra Chaos Damage per Shaper Item Equipped', 'elemental_damage_%_to_add_as_chaos', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'gain_%_of_phys_as_extra_chaos_per_elder_item_equipped',
    'elemental_damage_%_to_add_as_chaos_per_shaper_item_equipped'
);

-- ====================================================================================================================
-- C. Data-Driven fx_rules (engine = 'effects')
-- ====================================================================================================================

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('malachais_loop_self_shock_max_power', 'ailments', 'Shocked for 4 seconds on reaching Maximum Power Charges', NULL, 'built', 'parts', 'Malachai''s Loop: self-shocks the player while at maximum Power Charges on hit.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('malachais_loop_self_shock_max_power', 0, 'stat', 'shocked_for_4_seconds_on_reaching_maximum_power_charges');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('malachais_loop_self_shock_max_power', 0, 'hit', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('malachais_loop_self_shock_max_power', 0, 0, 'count', 0, '{"of":"stat:current_power_charges","at_least":{"from":"stat","stat":"virtual_maximum_power_charges"}}'),
('malachais_loop_self_shock_max_power', 0, 1, 'count', 0, '{"of":"stat:current_power_charges","at_least":1}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('malachais_loop_self_shock_max_power', 0, 'ailment', '{"ailment":"shock","magnitude":50}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]');

UPDATE fx_stats SET handled = 'rule', ref = 'malachais_loop_self_shock_max_power', why = NULL, fit = NULL
WHERE stat = 'shocked_for_4_seconds_on_reaching_maximum_power_charges';

-- ====================================================================================================================
-- D. Remaining Visual / Crafting Display Markers
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'display', ref = 'client visual / crafting display only', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'golem_scale_+%',
    'local_maximum_quality_is_%',
    'consume_abyssal_jewel_when_socketed_display_stat'
);
