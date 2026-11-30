-- The "inflict" trigger now fires wherever the character puts an ailment on a monster (hits, auras, spreads, rules:
-- every MonsterAilments.InflictedLocked), for ignite, chill, freeze, shock, bleed and poison; knockback stays where the
-- hit knocks back. The event also answers the monster's state once the ailment is on (chilled, shocked, frozen,
-- ignited, bleeding, poisoned), and the "debuff" action can Cover in Frost. Five lines that no code read become rows.

UPDATE fx_triggers SET note = 'The character put an ailment or effect on a monster (a hit, an aura, a spread, a rule), where it lands. Facts: what it was (inflicted), melee, spell, attack, the monster''s state once it is on (enemy_state: chilled, shocked, frozen, ignited, bleeding, poisoned) and rarity.' WHERE id = 'inflict';
UPDATE fx_conditions SET takes = 'is: frozen, ignited, bleeding, poisoned, chilled, shocked, marked, killed' WHERE id = 'enemy_state';
UPDATE fx_actions SET takes = 'debuff: intimidated, unnerved, crushed, hindered, maimed, blinded, withered, fire/cold/lightning_exposure, covered_in_ash, covered_in_frost' WHERE id = 'debuff';

INSERT INTO fx_rules (id, book, title, replaces, status, origin, engine, note) VALUES
('cover_in_ash_on_ignite', 'items', 'Cover Enemies in Ash for # seconds when you Ignite them', NULL, 'built', 'parts', 'effects', 'No code read the stat.'),
('cover_in_frost_on_freeze', 'items', 'Cover Enemies in Frost for # seconds when you Freeze them', NULL, 'built', 'parts', 'effects', 'No code read the stat.'),
('power_charge_on_shocking_chilled', 'items', '#% chance to gain a Power Charge when you Shock a Chilled Enemy', NULL, 'built', 'parts', 'effects', 'No code read the stat.'),
('chill_non_chilled_on_bleed', 'items', 'Non-Chilled Enemies you inflict Bleeding on are Chilled', NULL, 'built', 'parts', 'effects', 'No code read the stat. A chill of its own: 2 seconds, the base effect.'),
('chill_non_chilled_on_poison', 'items', 'Non-Chilled Enemies you Poison are Chilled', NULL, 'built', 'parts', 'effects', 'No code read the stat. A chill of its own: 2 seconds, the base effect.');
INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('cover_in_ash_on_ignite', 0, 'stat', 'cover_in_ash_for_x_seconds_when_igniting_enemy'),
('cover_in_frost_on_freeze', 0, 'stat', 'cover_in_frost_for_x_seconds_when_freezing_enemy'),
('power_charge_on_shocking_chilled', 0, 'stat', 'chance_to_grant_power_charge_on_shocking_chilled_enemy_%'),
('chill_non_chilled_on_bleed', 0, 'stat', 'non_chilled_enemies_you_bleed_are_chilled'),
('chill_non_chilled_on_poison', 0, 'stat', 'non_chilled_enemies_you_poison_are_chilled');
INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('cover_in_ash_on_ignite', 0, 'inflict', '{}'),
('cover_in_frost_on_freeze', 0, 'inflict', '{}'),
('power_charge_on_shocking_chilled', 0, 'inflict', '{}'),
('chill_non_chilled_on_bleed', 0, 'inflict', '{}'),
('chill_non_chilled_on_poison', 0, 'inflict', '{}');
INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('cover_in_ash_on_ignite', 0, 0, 'inflicted', 0, '{"is":"ignite"}'),
('cover_in_frost_on_freeze', 0, 0, 'inflicted', 0, '{"is":"freeze"}'),
('power_charge_on_shocking_chilled', 0, 0, 'inflicted', 0, '{"is":"shock"}'),
('power_charge_on_shocking_chilled', 0, 1, 'enemy_state', 0, '{"is":"chilled"}'),
('power_charge_on_shocking_chilled', 0, 2, 'chance', 0, '{"percent":{"from":"roll"}}'),
('chill_non_chilled_on_bleed', 0, 0, 'inflicted', 0, '{"is":"bleed"}'),
('chill_non_chilled_on_bleed', 0, 1, 'enemy_state', 1, '{"is":"chilled"}'),
('chill_non_chilled_on_poison', 0, 0, 'inflicted', 0, '{"is":"poison"}'),
('chill_non_chilled_on_poison', 0, 1, 'enemy_state', 1, '{"is":"chilled"}');
INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('cover_in_ash_on_ignite', 0, 'debuff', '{"debuff":"covered_in_ash"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll"}}]'),
('cover_in_frost_on_freeze', 0, 'debuff', '{"debuff":"covered_in_frost"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll"}}]'),
('power_charge_on_shocking_chilled', 0, 'charge', '{"type":"power"}', 'self', '{}', '{"fixed":1}', '[]'),
('chill_non_chilled_on_bleed', 0, 'ailment', '{"ailment":"chill"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"fixed":2}}]'),
('chill_non_chilled_on_poison', 0, 'ailment', '{"ailment":"chill"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"fixed":2}}]');

UPDATE fx_stats SET handled = 'rule', ref = 'cover_in_ash_on_ignite', why = NULL, fit = 'exact' WHERE stat = 'cover_in_ash_for_x_seconds_when_igniting_enemy';
UPDATE fx_stats SET handled = 'rule', ref = 'cover_in_frost_on_freeze', why = NULL, fit = 'exact' WHERE stat = 'cover_in_frost_for_x_seconds_when_freezing_enemy';
UPDATE fx_stats SET handled = 'rule', ref = 'power_charge_on_shocking_chilled', why = NULL, fit = 'exact' WHERE stat = 'chance_to_grant_power_charge_on_shocking_chilled_enemy_%';
UPDATE fx_stats SET handled = 'rule', ref = 'chill_non_chilled_on_bleed', why = NULL, fit = 'close' WHERE stat = 'non_chilled_enemies_you_bleed_are_chilled';
UPDATE fx_stats SET handled = 'rule', ref = 'chill_non_chilled_on_poison', why = NULL, fit = 'close' WHERE stat = 'non_chilled_enemies_you_poison_are_chilled';
