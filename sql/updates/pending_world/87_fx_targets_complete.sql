-- Complete all 11 fx_targets (from 5/11 to 11/11) and add real rules powered by the new targets.
--
-- Targets finished here:
--   allies_near   allies within "radius" cells (players and minions unless players_only; includes self unless exclude_self)
--   minions       the actor's living minions (optional "kinds" filter and optional "radius")
--   item_self     the item the rule comes from (its carrier)
--   item_target   the item an event acted on (CombatEvent.TargetItem)
--   area          the area itself (area-source grants and standing/timed player grants on the area)
--   ground        point(s) on walkable ground (at: self, enemy, random; of: self, enemy; count; radius)
-- Upgraded existing targets:
--   enemies_near  now also supports event actions (grant, debuff, curse, ailment, damage), "of": "enemy", and "count" (N nearest)
--   enemies_area  now also supports event actions (grant, debuff, curse, ailment, damage)
--   players_area  now also supports event actions (grant, buff, onslaught, phasing, arcane_surge, recover, charge, remove)
--
-- New real game rules built from parts (engine = 'effects'):
--   nearby_allies_movement_speed      Victario's Flight: nearby allies gain #% increased Movement Speed
--   nearby_allies_item_rarity         nearby allies gain #% increased Item Rarity
--   nearby_allies_mana_regeneration   nearby allies gain #% increased Mana Regeneration Rate
--   nearby_allies_action_speed_floor  Garb of the Ephemeral: nearby allies' Action Speed cannot be reduced below base
--   nearby_allies_lucky_damage        Perquil's Toe: nearby allies' Damage with Hits is Lucky
--   nearby_enemies_curse_effect       Dying Breath: nearby enemies have #% increased Effect of Curses on them
--   nearby_enemies_chilled_on_block   Chill nearby enemies when you Block

UPDATE fx_targets SET
    takes = 'radius, of: self or enemy, count',
    note = 'Enemies within the radius (10 cells are 1 metre). Supports standing grants (with optional template reach and count cap) and event actions (grant, debuff, curse, ailment, damage) around self or the trigger''s enemy.'
WHERE id = 'enemies_near';

UPDATE fx_targets SET
    note = 'Every living enemy of the actor in the area. Supports area modifiers, standing grants, and event actions (grant, debuff, curse, ailment, damage).'
WHERE id = 'enemies_area';

UPDATE fx_targets SET
    note = 'Every active player in the area, the actor included. Supports area modifiers, standing grants, and event actions (grant, buff, recover, charge, remove).'
WHERE id = 'players_area';

UPDATE fx_targets SET
    built = 1,
    takes = 'radius, players_only, exclude_self',
    note = 'Allies within the radius (players and living minions unless players_only; includes self unless exclude_self). Supports standing grants with live range tracking and event actions (grant, buff, onslaught, phasing, arcane_surge, recover, charge, remove).'
WHERE id = 'allies_near';

UPDATE fx_targets SET
    built = 1,
    takes = 'kinds, radius',
    note = 'The actor''s living minions (optional kinds filter matching kind/skill/variety and optional radius). Supports standing and timed grants, recover, charge, and onslaught.'
WHERE id = 'minions';

UPDATE fx_targets SET
    built = 1,
    takes = '',
    note = 'The item the rule comes from (item carrier). Supports standing and timed grants and quantity stats attached to the giving item.'
WHERE id = 'item_self';

UPDATE fx_targets SET
    built = 1,
    takes = '',
    note = 'The item an event acted on (CombatEvent.TargetItem / item_use). Supports timed or permanent grants attached to the target item.'
WHERE id = 'item_target';

UPDATE fx_targets SET
    built = 1,
    takes = '',
    note = 'The area itself. Supports area-source grants (FxRules.AreaGrants) as well as standing/timed grants and quantity stats stored on the area.'
WHERE id = 'area';

UPDATE fx_targets SET
    built = 1,
    takes = 'at: self, enemy, random; of: self, enemy; count; radius',
    note = 'One or more walkable points on the ground. Supports ground patches (action "ground") and triggered skills (action "skill") placed at the resolved point(s).'
WHERE id = 'ground';

UPDATE fx_actions SET
    built = 1,
    takes = 'kind: consecrated_ground, chilled_ground, shocked_ground, profane_ground, smoke_cloud; radius (value)',
    note = 'Places ground patch(es) at the resolved ground, self, or enemy point(s) for the duration timer.'
WHERE id = 'ground';

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('nearby_allies_movement_speed', 'nearby', '#% increased Movement Speed for you and nearby Allies', NULL, 'built', 'parts', 'Victario''s Flight: the item''s paired base_movement_velocity_+% already applies to self, so the aura grants to nearby allies excluding self.', 'effects'),
('nearby_allies_item_rarity', 'nearby', 'You and Nearby Allies have #% increased Item Rarity', NULL, 'built', 'parts', 'The item''s paired base_item_found_rarity_+% already applies to self, so the aura grants to nearby allies excluding self.', 'effects'),
('nearby_allies_mana_regeneration', 'nearby', 'You and nearby Allies have #% increased Mana Regeneration Rate', NULL, 'built', 'parts', 'The item''s paired mana_regeneration_rate_+% already applies to self, so the aura grants to nearby allies excluding self.', 'effects'),
('nearby_allies_action_speed_floor', 'nearby', 'Nearby Allies'' Action Speed cannot be modified to below Base Value', NULL, 'built', 'parts', 'Garb of the Ephemeral: the item''s paired stat already applies to self, so the aura grants to nearby allies excluding self.', 'effects'),
('nearby_allies_lucky_damage', 'nearby', 'Nearby Allies'' Damage with Hits is Lucky', NULL, 'built', 'parts', 'Perquil''s Toe: grants lucky hit damage rolls to nearby allies (excluding self).', 'effects'),
('nearby_enemies_curse_effect', 'nearby', 'Nearby Enemies have #% increased Effect of Curses on them', NULL, 'built', 'parts', 'Dying Breath: grants increased curse effect taken to nearby enemies.', 'effects'),
('nearby_enemies_chilled_on_block', 'nearby', 'Chill Nearby Enemies when you Block', NULL, 'built', 'parts', 'Chills nearby hostile enemies for 4 seconds when you Block.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('nearby_allies_movement_speed', 0, 'stat', 'local_display_movement_speed_+%_for_you_and_nearby_allies'),
('nearby_allies_item_rarity', 0, 'item', 'local_display_item_found_rarity_+%_for_you_and_nearby_allies'),
('nearby_allies_mana_regeneration', 0, 'item', 'local_display_mod_aura_mana_regeration_rate_+%'),
('nearby_allies_action_speed_floor', 0, 'item', 'local_display_nearby_allies_action_speed_cannot_be_reduced_below_base'),
('nearby_allies_lucky_damage', 0, 'stat', 'local_display_nearby_allies_extra_damage_rolls'),
('nearby_enemies_curse_effect', 0, 'item', 'local_display_aura_curse_effect_on_self_+%'),
('nearby_enemies_chilled_on_block', 0, 'stat', 'nearby_enemies_chilled_on_block');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('nearby_allies_movement_speed', 0, 'active', '{}'),
('nearby_allies_item_rarity', 0, 'active', '{}'),
('nearby_allies_mana_regeneration', 0, 'active', '{}'),
('nearby_allies_action_speed_floor', 0, 'active', '{}'),
('nearby_allies_lucky_damage', 0, 'active', '{}'),
('nearby_enemies_curse_effect', 0, 'active', '{}'),
('nearby_enemies_chilled_on_block', 0, 'block', '{}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('nearby_allies_movement_speed', 0, 'grant', '{"bundle":{"name":"nearby_allies_movement_speed","stats":{"base_movement_velocity_+%":{"from":"roll"}}}}', 'allies_near', '{"radius":60,"exclude_self":true}', '{}', '[{"timer":"source"}]'),
('nearby_allies_item_rarity', 0, 'grant', '{"bundle":{"name":"nearby_allies_item_rarity","stats":{"base_item_found_rarity_+%":{"from":"roll"}}}}', 'allies_near', '{"radius":60,"exclude_self":true}', '{}', '[{"timer":"source"}]'),
('nearby_allies_mana_regeneration', 0, 'grant', '{"bundle":{"name":"nearby_allies_mana_regeneration","stats":{"mana_regeneration_rate_+%":{"from":"roll"}}}}', 'allies_near', '{"radius":60,"exclude_self":true}', '{}', '[{"timer":"source"}]'),
('nearby_allies_action_speed_floor', 0, 'grant', '{"bundle":{"name":"nearby_allies_action_speed_floor","stats":{"action_speed_cannot_be_reduced_below_base":1}}}', 'allies_near', '{"radius":60,"exclude_self":true}', '{}', '[{"timer":"source"}]'),
('nearby_allies_lucky_damage', 0, 'grant', '{"bundle":{"name":"nearby_allies_lucky_damage","stats":{"base_extra_damage_rolls":1}}}', 'allies_near', '{"radius":60,"exclude_self":true}', '{}', '[{"timer":"source"}]'),
('nearby_enemies_curse_effect', 0, 'grant', '{"bundle":{"name":"nearby_enemies_curse_effect","stats":{"curse_effect_on_self_+%":{"from":"roll"}}}}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"source"}]'),
('nearby_enemies_chilled_on_block', 0, 'ailment', '{"ailment":"chill"}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"duration","seconds":4}]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'local_display_movement_speed_+%_for_you_and_nearby_allies' THEN 'nearby_allies_movement_speed'
    WHEN 'local_display_item_found_rarity_+%_for_you_and_nearby_allies' THEN 'nearby_allies_item_rarity'
    WHEN 'local_display_mod_aura_mana_regeration_rate_+%' THEN 'nearby_allies_mana_regeneration'
    WHEN 'local_display_nearby_allies_action_speed_cannot_be_reduced_below_base' THEN 'nearby_allies_action_speed_floor'
    WHEN 'local_display_nearby_allies_extra_damage_rolls' THEN 'nearby_allies_lucky_damage'
    WHEN 'local_display_aura_curse_effect_on_self_+%' THEN 'nearby_enemies_curse_effect'
    WHEN 'nearby_enemies_chilled_on_block' THEN 'nearby_enemies_chilled_on_block'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'local_display_movement_speed_+%_for_you_and_nearby_allies',
    'local_display_item_found_rarity_+%_for_you_and_nearby_allies',
    'local_display_mod_aura_mana_regeration_rate_+%',
    'local_display_nearby_allies_action_speed_cannot_be_reduced_below_base',
    'local_display_nearby_allies_extra_damage_rolls',
    'local_display_aura_curse_effect_on_self_+%',
    'nearby_enemies_chilled_on_block'
);
