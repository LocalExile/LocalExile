-- Three lines that were code become rows: "Recover # Life when you Suppress Spell Damage" (Elevore), "Recover #% of
-- Life when you Ignite an Enemy" (Razor of the Seventh Sun) and "#% chance to gain a Power Charge if you Knock an Enemy
-- Back with Melee Damage" (Hegemony's Era). The code stays for the rules' off switch (it steps aside while a rule is live).
-- New: the "inflict" trigger (the character's hit put an ailment or effect on a monster: ignite, chill, freeze, shock,
-- bleed, poison, knockback), its "inflicted" condition, and the "suppressed" condition of when_hit.

INSERT OR IGNORE INTO fx_triggers (id, takes, built, origin, note) VALUES
('inflict', '', 1, 'parts', 'The character''s hit put an ailment or effect on a monster, where it lands (after the hit). Facts: what it was (inflicted), melee, spell, attack, the monster''s rarity.');
INSERT OR IGNORE INTO fx_conditions (id, takes, built, origin, note) VALUES
('inflicted', 'is: ignite, chill, freeze, shock, bleed, poison or knockback', 1, 'parts', 'For the "inflict" trigger: what the hit put on the monster.'),
('suppressed', '', 1, 'parts', 'For "when_hit": the player suppressed the spell''s damage.');

INSERT INTO fx_rules (id, book, title, replaces, status, origin, engine, note) VALUES
('recover_life_on_suppress', 'items', 'Recover # Life when you Suppress Spell Damage', 'Monsters.cs', 'built', 'parts', 'effects', 'Elevore.'),
('recover_pct_life_on_ignite', 'items', 'Recover #% of Life when you Ignite an Enemy', 'MonsterIgnites.cs', 'built', 'parts', 'effects', 'Razor of the Seventh Sun.'),
('power_charge_on_melee_knockback', 'items', '#% chance to gain a Power Charge if you Knock an Enemy Back with Melee Damage', 'MonsterAilments.cs', 'built', 'parts', 'effects', 'Hegemony''s Era.');
INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('recover_life_on_suppress', 0, 'stat', 'recover_X_life_on_suppressing_spell'),
('recover_pct_life_on_ignite', 0, 'stat', 'recover_%_maximum_life_on_enemy_ignited'),
('power_charge_on_melee_knockback', 0, 'stat', 'unique_add_power_charge_on_melee_knockback_%');
INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('recover_life_on_suppress', 0, 'when_hit', '{}'),
('recover_pct_life_on_ignite', 0, 'inflict', '{}'),
('power_charge_on_melee_knockback', 0, 'inflict', '{}');
INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('recover_life_on_suppress', 0, 0, 'suppressed', 0, '{}'),
('recover_pct_life_on_ignite', 0, 0, 'inflicted', 0, '{"is":"ignite"}'),
('power_charge_on_melee_knockback', 0, 0, 'inflicted', 0, '{"is":"knockback"}'),
('power_charge_on_melee_knockback', 0, 1, 'skill_type', 0, '{"is":"melee"}'),
('power_charge_on_melee_knockback', 0, 2, 'chance', 0, '{"percent":{"from":"roll"}}');
INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('recover_life_on_suppress', 0, 'recover', '{"pool":"life"}', 'self', '{}', '{"from":"roll"}', '[]'),
('recover_pct_life_on_ignite', 0, 'recover', '{"pool":"life","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('power_charge_on_melee_knockback', 0, 'charge', '{"type":"power"}', 'self', '{}', '{"fixed":1}', '[]');

UPDATE fx_stats SET handled = 'rule', ref = 'recover_life_on_suppress', why = NULL, fit = 'exact' WHERE stat = 'recover_X_life_on_suppressing_spell';
UPDATE fx_stats SET handled = 'rule', ref = 'recover_pct_life_on_ignite', why = NULL, fit = 'exact' WHERE stat = 'recover_%_maximum_life_on_enemy_ignited';
UPDATE fx_stats SET handled = 'rule', ref = 'power_charge_on_melee_knockback', why = NULL, fit = 'exact' WHERE stat = 'unique_add_power_charge_on_melee_knockback_%';
