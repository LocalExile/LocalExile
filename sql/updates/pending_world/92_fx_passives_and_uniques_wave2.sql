-- Wave 2 of Priority #9 + #10:
--   A. Mark already-coded dynamic LeechSources & Reservations stats and newly wired Wave 3 C# passives/ascendancies.
--   B. 1 reservation efficiency alias (fx_aliases).
--   C. 10 verified conditional passives, ascendancies, and uniques (fx_modifiers).
--   D. 6 real event & standing rules (fx_rules, engine = 'effects'):
--      local Intimidate on hit, Vessel of Vinktar shock effect, per-500-maximum-mana scaling (x3),
--      and Garb of the Ephemeral nearby enemies cannot crit.

-- ====================================================================================================================
-- A. Dynamic C# code audit & Wave 3 C# passive/ascendancy hooks (fx_stats)
-- ====================================================================================================================

UPDATE fx_stats SET handled = 'code', ref = 'LeechSources.cs', why = NULL, fit = NULL
WHERE stat IN (
    'energy_shield_leech_from_any_damage_permyriad',
    'base_energy_shield_leech_from_spell_damage_permyriad',
    'base_energy_shield_leech_from_fire_damage_permyriad',
    'base_energy_shield_leech_from_cold_damage_permyriad'
);

UPDATE fx_stats SET handled = 'code', ref = 'Reservations.cs', why = NULL, fit = NULL
WHERE stat IN (
    'anger_mana_reservation_efficiency_-2%_per_1',
    'arctic_armour_mana_reservation_efficiency_-2%_per_1',
    'clarity_mana_reservation_efficiency_-2%_per_1',
    'determination_mana_reservation_efficiency_-2%_per_1',
    'discipline_mana_reservation_efficiency_-2%_per_1',
    'flesh_stone_mana_reservation_efficiency_-2%_per_1',
    'grace_mana_reservation_efficiency_-2%_per_1',
    'haste_mana_reservation_efficiency_-2%_per_1',
    'hatred_mana_reservation_efficiency_-2%_per_1',
    'herald_of_agony_mana_reservation_efficiency_-2%_per_1',
    'herald_of_ash_mana_reservation_efficiency_-2%_per_1',
    'herald_of_ice_mana_reservation_efficiency_-2%_per_1',
    'herald_of_purity_mana_reservation_efficiency_-2%_per_1',
    'herald_of_thunder_mana_reservation_efficiency_-2%_per_1',
    'malevolence_mana_reservation_efficiency_-2%_per_1',
    'petrified_blood_mana_reservation_efficiency_-2%_per_1',
    'precision_mana_reservation_efficiency_-2%_per_1',
    'pride_mana_reservation_efficiency_-2%_per_1',
    'purity_of_elements_mana_reservation_efficiency_-2%_per_1',
    'purity_of_fire_mana_reservation_efficiency_-2%_per_1',
    'purity_of_ice_mana_reservation_efficiency_-2%_per_1',
    'purity_of_lightning_mana_reservation_efficiency_-2%_per_1',
    'skitterbots_mana_reservation_efficiency_-2%_per_1',
    'spellslinger_mana_reservation_efficiency_-2%_per_1',
    'vitality_mana_reservation_efficiency_-2%_per_1',
    'wrath_mana_reservation_efficiency_-2%_per_1',
    'zealotry_mana_reservation_efficiency_-2%_per_1'
);

UPDATE fx_stats SET handled = 'code', ref = 'LeechSession.cs', why = NULL, fit = NULL
WHERE stat = 'energy_shield_leech_speed_+%';

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL
WHERE stat IN (
    'chaos_damage_resistance_is_doubled',
    'zero_chaos_resistance'
);

UPDATE fx_stats SET handled = 'code', ref = 'Curses.cs', why = NULL, fit = NULL
WHERE stat IN (
    'marked_enemy_damage_taken_+%',
    'enemies_you_curse_are_unnerved'
);

UPDATE fx_stats SET handled = 'code', ref = 'HitDebuffs.cs', why = NULL, fit = NULL
WHERE stat = 'hinder_enemy_chaos_damage_taken_+%';

UPDATE fx_stats SET handled = 'code', ref = 'FlaskCharges.cs', why = NULL, fit = NULL
WHERE stat = 'flasks_%_chance_to_not_consume_charges';

UPDATE fx_stats SET handled = 'code', ref = 'AilmentPanelStats.cs', why = NULL, fit = NULL
WHERE stat IN (
    'trickster_damage_over_time_+%_final',
    'elementalist_ignite_damage_+%_final'
);

-- ====================================================================================================================
-- B. Reservation Efficiency Alias (fx_aliases)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_aliases (stat, ord, counts_as, scale, note) VALUES
('reservation_efficiency_-2%_per_1', 0, 'reservation_efficiency_+%', -2, 'Reservation efficiency penalty (-2% per 1) scaled onto reservation_efficiency_+%');

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_aliases', why = NULL, fit = NULL
WHERE stat = 'reservation_efficiency_-2%_per_1';

-- ====================================================================================================================
-- C. 10 Conditional Passives, Ascendancies & Uniques (fx_modifiers)
-- ====================================================================================================================

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('spell_block_%_while_at_max_power_charges', 0, 'base_spell_block_%', 'flat', 1.0, '[{"if":"state","is":"while_at_maximum_power_charges"}]', 'self', 1, 0, 'Powerful Ward: +#% Chance to Block Spell Damage while at Maximum Power Charges', 'base_spell_block_%', NULL),
('physical_dot_multiplier_+_if_spent_life_recently', 0, 'physical_dot_multiplier_+', 'flat', 1.0, '[{"if":"recently","event":"spent_life"}]', 'self', 1, 0, 'Blood Artist: +#% to Physical Damage over Time Multiplier if you have Spent Life Recently', 'physical_dot_multiplier_+', NULL),
('movement_speed_+%_if_placed_trap_or_mine_recently', 0, 'base_movement_velocity_+%', 'increased', 1.0, '[{"if":"recently","event":"placed_trap_or_mine"}]', 'self', 1, 0, 'Guerilla Tactics: #% increased Movement Speed if you have thrown a Trap or Mine Recently', 'base_movement_velocity_+%', NULL),
('movement_speed_+%_if_cast_a_mark_spell_recently', 0, 'base_movement_velocity_+%', 'increased', 1.0, '[{"if":"recently","event":"cast_a_mark_spell"}]', 'self', 1, 0, 'Relentless Pursuit: #% increased Movement Speed if you cast a Mark Spell Recently', 'base_movement_velocity_+%', NULL),
('mana_regeneration_rate_per_minute_%_if_inflicted_exposure_recently', 0, 'mana_regeneration_rate_per_minute_%', 'flat', 1.0, '[{"if":"recently","event":"inflicted_exposure"}]', 'self', 1, 0, 'Elementalist Mastermind of Discord: Regenerate #% of Mana per second if you have inflicted Exposure Recently', 'mana_regeneration_rate_per_minute_%', NULL),
('mana_regeneration_rate_per_minute_while_wielding_staff', 0, 'base_mana_regeneration_rate_per_minute', 'flat', 1.0, '[{"if":"state","is":"while_wielding_staff"}]', 'self', 1, 0, 'Uniques: Regenerate # Mana per second while wielding a Staff', 'base_mana_regeneration_rate_per_minute', NULL),
('mana_regeneration_rate_per_minute_while_holding_shield', 0, 'base_mana_regeneration_rate_per_minute', 'flat', 1.0, '[{"if":"weapon","is":"shield"}]', 'self', 1, 0, 'Uniques: Regenerate # Mana per second while holding a Shield', 'base_mana_regeneration_rate_per_minute', NULL),
('mana_regeneration_rate_per_minute_while_dual_wielding', 0, 'base_mana_regeneration_rate_per_minute', 'flat', 1.0, '[{"if":"weapon","is":"dual wielding"}]', 'self', 1, 0, 'Uniques: Regenerate # Mana per second while Dual Wielding', 'base_mana_regeneration_rate_per_minute', NULL),
('projectiles_pierce_while_phasing', 0, 'always_pierce', 'flag', 1.0, '[{"if":"state","is":"while_phasing"}]', 'self', 1, 0, 'Uniques: Projectiles Pierce all Targets while you have Phasing', 'always_pierce', NULL),
('your_ailments_deal_damage_faster_%_while_affected_by_malevolence', 0, 'damaging_ailments_deal_damage_+%_faster', 'increased', 1.0, '[{"if":"affected_by","aura":"malevolence"}]', 'self', 1, 0, 'Watcher''s Eye: Damaging Ailments you inflict deal damage #% faster while affected by Malevolence', 'damaging_ailments_deal_damage_+%_faster', NULL);

UPDATE fx_stats SET handled = 'modifier', ref = 'fx_modifiers', why = NULL, fit = NULL
WHERE stat IN (
    'spell_block_%_while_at_max_power_charges',
    'physical_dot_multiplier_+_if_spent_life_recently',
    'movement_speed_+%_if_placed_trap_or_mine_recently',
    'movement_speed_+%_if_cast_a_mark_spell_recently',
    'mana_regeneration_rate_per_minute_%_if_inflicted_exposure_recently',
    'mana_regeneration_rate_per_minute_while_wielding_staff',
    'mana_regeneration_rate_per_minute_while_holding_shield',
    'mana_regeneration_rate_per_minute_while_dual_wielding',
    'projectiles_pierce_while_phasing',
    'your_ailments_deal_damage_faster_%_while_affected_by_malevolence'
);

-- ====================================================================================================================
-- D. 6 Real Event & Standing Rules (fx_rules, engine = 'effects')
-- ====================================================================================================================

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('local_intimidate_on_hit', 'debuffs', '#% chance to Intimidate Enemies for 4 seconds on Hit', NULL, 'built', 'parts', 'Local weapon/item Intimidate on Hit.', 'effects'),
('vinktar_shock_effect_during_flask', 'flasks', '#% increased Effect of Shock during Effect', NULL, 'built', 'parts', 'Vessel of Vinktar: grants shock_effect_+% while flask is active.', 'effects'),
('spell_damage_per_500_max_mana', 'buffs', '#% increased Spell Damage per 500 Maximum Mana', NULL, 'built', 'parts', 'Standing self grant scaled per 500 quantity:maximum_mana.', 'effects'),
('attack_damage_per_500_max_mana', 'buffs', '#% increased Attack Damage per 500 Maximum Mana', NULL, 'built', 'parts', 'Standing self grant scaled per 500 quantity:maximum_mana.', 'effects'),
('evasion_per_500_max_mana', 'buffs', '#% increased Evasion Rating per 500 Maximum Mana', NULL, 'built', 'parts', 'Standing self grant scaled per 500 quantity:maximum_mana.', 'effects'),
('garb_nearby_enemies_cannot_crit', 'nearby', 'Nearby Enemies cannot deal Critical Strikes', NULL, 'built', 'parts', 'Garb of the Ephemeral: grants global_cannot_crit to nearby enemies.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('local_intimidate_on_hit', 0, 'item', 'local_chance_to_intimidate_on_hit_%'),
('vinktar_shock_effect_during_flask', 0, 'item', 'local_unique_vinktars_flask_shock_effect_+%_during_flask_effect'),
('spell_damage_per_500_max_mana', 0, 'stat', 'spell_damage_+%_per_500_maximum_mana'),
('attack_damage_per_500_max_mana', 0, 'stat', 'attack_damage_+%_per_500_maximum_mana'),
('evasion_per_500_max_mana', 0, 'stat', 'evasion_rating_+%_per_500_maximum_mana'),
('garb_nearby_enemies_cannot_crit', 0, 'item', 'local_display_nearby_enemies_cannot_crit');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('local_intimidate_on_hit', 0, 'hit', '{}'),
('vinktar_shock_effect_during_flask', 0, 'active', '{}'),
('spell_damage_per_500_max_mana', 0, 'active', '{}'),
('attack_damage_per_500_max_mana', 0, 'active', '{}'),
('evasion_per_500_max_mana', 0, 'active', '{}'),
('garb_nearby_enemies_cannot_crit', 0, 'active', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('local_intimidate_on_hit', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('local_intimidate_on_hit', 0, 'debuff', '{"debuff":"intimidated"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"fixed":4}}]'),
('vinktar_shock_effect_during_flask', 0, 'grant', '{"bundle":{"name":"Vessel of Vinktar Shock Effect","stats":{"shock_effect_+%":{"from":"roll"}}}}', 'self', '{}', '{}', '[]'),
('spell_damage_per_500_max_mana', 0, 'grant', '{"bundle":{"name":"Spell Damage per 500 Mana","stats":{"spell_damage_+%":100}},"effect":{"from":"roll","per":{"of":"quantity:maximum_mana","every":500}}}', 'self', '{}', '{}', '[]'),
('attack_damage_per_500_max_mana', 0, 'grant', '{"bundle":{"name":"Attack Damage per 500 Mana","stats":{"attack_damage_+%":100}},"effect":{"from":"roll","per":{"of":"quantity:maximum_mana","every":500}}}', 'self', '{}', '{}', '[]'),
('evasion_per_500_max_mana', 0, 'grant', '{"bundle":{"name":"Evasion per 500 Mana","stats":{"evasion_rating_+%":100}},"effect":{"from":"roll","per":{"of":"quantity:maximum_mana","every":500}}}', 'self', '{}', '{}', '[]'),
('garb_nearby_enemies_cannot_crit', 0, 'grant', '{"bundle":{"name":"Nearby Enemies Cannot Crit","stats":{"global_cannot_crit":1}}}', 'enemies_near', '{"radius":60}', '{}', '[]');

UPDATE fx_stats SET handled = 'rule', ref = 'local_intimidate_on_hit', why = NULL, fit = NULL
WHERE stat = 'local_chance_to_intimidate_on_hit_%';
UPDATE fx_stats SET handled = 'rule', ref = 'vinktar_shock_effect_during_flask', why = NULL, fit = NULL
WHERE stat = 'local_unique_vinktars_flask_shock_effect_+%_during_flask_effect';
UPDATE fx_stats SET handled = 'rule', ref = 'spell_damage_per_500_max_mana', why = NULL, fit = NULL
WHERE stat = 'spell_damage_+%_per_500_maximum_mana';
UPDATE fx_stats SET handled = 'rule', ref = 'attack_damage_per_500_max_mana', why = NULL, fit = NULL
WHERE stat = 'attack_damage_+%_per_500_maximum_mana';
UPDATE fx_stats SET handled = 'rule', ref = 'evasion_per_500_max_mana', why = NULL, fit = NULL
WHERE stat = 'evasion_rating_+%_per_500_maximum_mana';
UPDATE fx_stats SET handled = 'rule', ref = 'garb_nearby_enemies_cannot_crit', why = NULL, fit = NULL
WHERE stat = 'local_display_nearby_enemies_cannot_crit';
