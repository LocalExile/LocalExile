-- Goal #1: Build-Defining Keystones + Standout Notables, Ascendancies & Unique Item Effects
--   A. 2 standing fx_rules (engine = 'effects'):
--      - Necromancer: Fell Fen (nearby enemies' Chaos Resistance is 0)
--      - Self Crushed (-15% physical damage reduction while worn)
--   B. Update fx_stats for all newly implemented Keystones, Notables, Ascendancies, and Unique Item Effects,
--      plus audit-verified Ghost Dance & Divine Shield (already in IncomingDamage.cs).

-- ====================================================================================================================
-- A. Standing Effect Rules (fx_rules, engine = 'effects')
-- ====================================================================================================================

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('fell_fen_nearby_zero_chaos_res', 'nearby', 'Nearby Enemies'' Chaos Resistance is 0', NULL, 'built', 'parts', 'Necromancer Fell Fen + unique: sets nearby enemies Chaos Resistance to 0.', 'effects'),
('self_crushed_penalty', 'buffs', 'You are Crushed', NULL, 'built', 'parts', 'Unique items: applies -15% physical damage reduction while worn.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('fell_fen_nearby_zero_chaos_res', 0, 'stat', 'local_display_nearby_enemy_no_chaos_damage_resistance'),
('fell_fen_nearby_zero_chaos_res', 1, 'item', 'local_display_nearby_enemy_no_chaos_damage_resistance'),
('self_crushed_penalty', 0, 'item', 'local_display_self_crushed');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('fell_fen_nearby_zero_chaos_res', 0, 'active', '{}'),
('self_crushed_penalty', 0, 'active', '{}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('fell_fen_nearby_zero_chaos_res', 0, 'grant', '{"bundle":{"name":"Nearby Enemies Zero Chaos Resistance","stats":{"zero_chaos_resistance":1}}}', 'enemies_near', '{"radius":60}', '{}', '[]'),
('self_crushed_penalty', 0, 'grant', '{"bundle":{"name":"Crushed","stats":{"base_additional_physical_damage_reduction_%":-15}}}', 'self', '{}', '{}', '[]');

UPDATE fx_stats SET handled = 'rule', ref = 'fell_fen_nearby_zero_chaos_res', why = NULL, fit = NULL
WHERE stat = 'local_display_nearby_enemy_no_chaos_damage_resistance';

UPDATE fx_stats SET handled = 'rule', ref = 'self_crushed_penalty', why = NULL, fit = NULL
WHERE stat = 'local_display_self_crushed';

-- ====================================================================================================================
-- B. Keystones, Standout Notables, Ascendancies & Unique Item Effects (fx_stats)
-- ====================================================================================================================

-- Keystones
UPDATE fx_stats SET handled = 'code', ref = 'KeystoneMechanics.cs', why = NULL, fit = NULL
WHERE stat IN (
    'keystone_hollow_palm_technique',
    'keystone_herald_of_doom',
    'keystone_disciple_of_kitava',
    'keystone_natures_presence',
    'keystone_veterans_awareness',
    'keystone_retaliation_hits'
);

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL
WHERE stat = 'keystone_phase_acrobatics';

UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamage.cs', why = NULL, fit = NULL
WHERE stat IN (
    'keystone_ghost_dance',
    'keystone_divine_shield'
);

-- Standout Notables & Ascendancies
UPDATE fx_stats SET handled = 'code', ref = 'HitRollModifiers.cs', why = NULL, fit = NULL
WHERE stat = 'extra_damage_rolls_with_lightning_damage_on_non_critical_hits';

UPDATE fx_stats SET handled = 'code', ref = 'ProjectileRelease.cs', why = NULL, fit = NULL
WHERE stat = 'projectiles_pierce_all_nearby_targets';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterMods.cs', why = NULL, fit = NULL
WHERE stat = 'hits_against_marked_enemy_cannot_be_blocked_or_suppressed';

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE stat IN (
    'spells_you_cast_gain_added_physical_damage_%_life_cost_if_payable',
    'added_chaos_damage_%_mana_cost_if_payable',
    'attacks_use_life_in_place_of_mana',
    'triggered_spell_spell_damage_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL
WHERE stat IN (
    'physical_damage_reduction_rating_per_5_evasion_on_shield',
    'maximum_energy_shield_+_per_5_armour_on_shield',
    'evasion_rating_+_per_5_maximum_energy_shield_on_shield',
    'movement_speed_+%_per_nearby_corpse'
);

UPDATE fx_stats SET handled = 'code', ref = 'Monsters.cs', why = NULL, fit = NULL
WHERE stat = 'enemies_you_blind_have_critical_strike_chance_+%';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterPoisons.cs', why = NULL, fit = NULL
WHERE stat = 'additional_poison_chance_%_when_inflicting_poison';

UPDATE fx_stats SET handled = 'code', ref = 'SkillDurationModifiers.cs', why = NULL, fit = NULL
WHERE stat = 'skill_effect_duration_+%_with_non_curse_aura_skills';

-- Standout Unique Item Effects
UPDATE fx_stats SET handled = 'code', ref = 'Projectiles.cs', why = NULL, fit = NULL
WHERE stat = 'projectile_non_chaos_damage_to_add_as_chaos_damage_%_if_chained';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterAilments.cs', why = NULL, fit = NULL
WHERE stat = 'elemental_ailments_reflected_to_self';

UPDATE fx_stats SET handled = 'code', ref = 'Cooldowns.cs', why = NULL, fit = NULL
WHERE stat IN (
    'warcry_skills_cooldown_is_4_seconds',
    'warcry_cooldown_modifier_ms'
);

UPDATE fx_stats SET handled = 'code', ref = 'AilmentPanelStats.cs', why = NULL, fit = NULL
WHERE stat = 'base_chaos_damage_can_ignite';

UPDATE fx_stats SET handled = 'code', ref = 'ItemWeaponStats.cs', why = NULL, fit = NULL
WHERE stat IN (
    'local_critical_strike_chance_+%_per_4%_quality',
    'local_attack_speed_+%_per_8%_quality',
    'unique_local_minimum_added_fire_damage_when_in_main_hand',
    'unique_local_maximum_added_fire_damage_when_in_main_hand'
);
