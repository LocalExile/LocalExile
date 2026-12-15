-- #2086 follow-ups: BuffTemplates.AuraRadius fixes on standing nearby rules
UPDATE fx_rule_do SET target_args = '{"radius":30}' WHERE rule = 'xophs_heart_ash_nearby' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":35}' WHERE rule = 'singularity_hinder_nearby' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":30}' WHERE rule = 'vile_imprecations_nearby_malediction' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":30}' WHERE rule = 'eye_of_malice_fire_cold_res_debuff' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":50,"exclude_self":true}' WHERE rule = 'nearby_allies_action_speed_floor' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":50,"exclude_self":true}' WHERE rule = 'nearby_allies_lucky_damage' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":50,"exclude_self":true}' WHERE rule = 'nearby_allies_movement_speed' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":75,"exclude_self":true}' WHERE rule = 'nearby_allies_mana_regeneration' AND ord = 0;
UPDATE fx_rule_do SET target_args = '{"radius":75}' WHERE rule = 'nearby_enemies_curse_effect' AND ord = 0;

-- #2086 follow-ups: Domain 29 monster altar downsides use kind = 'monster'
UPDATE fx_rule_sources SET kind = 'monster' WHERE rule = 'consecrated_ground_on_death_6s' AND ord = 0 AND key = 'consecrated_ground_on_death';
UPDATE fx_rule_sources SET kind = 'monster' WHERE rule = 'consecrated_ground_on_hit_6s' AND ord = 0 AND key = 'consecrated_ground_on_hit';

-- #2086 follow-up: consecrate_ground_for_3_seconds_when_hit_% stat_descriptions states 8 seconds
UPDATE fx_rules
   SET title = '#% chance to create Consecrated Ground when Hit, lasting 8 seconds',
       note = 'Creates Consecrated Ground at self for 8s when hit (stat_descriptions).'
 WHERE id = 'consecrated_ground_when_hit_3s';
UPDATE fx_rule_do
   SET timers = '[{"timer":"duration","seconds":8}]'
 WHERE rule = 'consecrated_ground_when_hit_3s' AND ord = 0;

-- Blasphemer's Grasp: Remove 1 Random Ailment on Flask Use if all Equipped Items are Elder Items
INSERT OR IGNORE INTO fx_rules (id, book, title, replaces, status, enabled, checked, origin, note) VALUES
    ('blasphemers_grasp_cleanse_ailment_flask', 'debuff', 'Remove a Random Ailment on Flask use if all Equipped Items are Elder Items', NULL, 'built', 1, 1, 'parts', 'Removes 1 random active ailment on flask use when all active equipped items have Elder influence.');
INSERT OR IGNORE INTO fx_rule_sources (rule, ord, kind, key) VALUES
    ('blasphemers_grasp_cleanse_ailment_flask', 0, 'stat', 'remove_random_ailment_on_flask_use_if_all_equipped_items_are_elder');
INSERT OR IGNORE INTO fx_rule_when (rule, ord, trigger, args) VALUES
    ('blasphemers_grasp_cleanse_ailment_flask', 0, 'flask_use', '{}');
INSERT OR IGNORE INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
    ('blasphemers_grasp_cleanse_ailment_flask', 0, 0, 'all_equipped_elder', 0, '{}');
INSERT OR IGNORE INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
    ('blasphemers_grasp_cleanse_ailment_flask', 0, 'remove', '{"what":"random_ailment"}', 'self', '{}', '{}', '[]');

-- Blinding Aura (worn granted skill): blind nearby enemies while active (depends on PR 2 source_is)
INSERT OR IGNORE INTO fx_rules (id, book, title, replaces, status, enabled, checked, origin, note) VALUES
    ('cast_on_gain_skill:BlindingAura', 'debuff', 'Blinding Aura blinds nearby enemies', NULL, 'built', 1, 1, 'parts', 'Active BlindingAura skill grants virtual_nearby_enemies_are_blinded = 1.');
INSERT OR IGNORE INTO fx_rule_sources (rule, ord, kind, key) VALUES
    ('cast_on_gain_skill:BlindingAura', 0, 'skill', 'cast_on_gain_skill');
INSERT OR IGNORE INTO fx_rule_when (rule, ord, trigger, args) VALUES
    ('cast_on_gain_skill:BlindingAura', 0, 'active', '{}');
INSERT OR IGNORE INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
    ('cast_on_gain_skill:BlindingAura', 0, 0, 'source_is', 0, '{"name":"BlindingAura"}');
INSERT OR IGNORE INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
    ('cast_on_gain_skill:BlindingAura', 0, 'quantity', '{"stats":{"virtual_nearby_enemies_are_blinded":1}}', 'self', '{}', '{}', '[{"timer":"source"}]');
