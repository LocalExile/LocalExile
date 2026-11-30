-- The granularity review, second part.
-- * "For each" ("per") on any value, and counts as values and in checks: a value is multiplied by a count
--   ({"per":"poisons"}, {"per":{"of":"stat:strength","every":10,"max":5}}), or is a count ({"from":"count","name":...}),
--   and a check holds a count against bounds (condition "count": {"of":..., "at_least":..., "at_most":...}).
--   Counts (EffectRules.Counters, open to mods): read when the rule fires: poisons (hit, kill), curses (hit),
--   physical_taken (when hit, block), life, mana, maximum_life, maximum_mana, missing_life, missing_mana,
--   endurance_charges, frenzy_charges, power_charges, charges; read at the stat build: stat:<any stat>,
--   equipped:<total, normal, magic, rare, unique, corrupted, uncorrupted, dagger, one_handed_sword, shaper, elder,
--   crusader, redeemer, hunter, warlord, magic_ring_equipped, shield_block_chance>.
-- * A timed rule takes several conditions (all must hold); "not hit recently" is one.
-- * A "recently" condition takes "seconds" for a window other than four. The event names that had their seconds in
--   them become the event and a number (the keys they read stay the ones the game records).
-- * The buff action's "values" can be values (a fixed number, the roll or another stat).

UPDATE fx_values SET takes = 'name: a count read when the rule fires (poisons, curses, physical_taken, life, mana, missing_life, charges ...); see counter', built = 1 WHERE id = 'event';
UPDATE fx_values SET takes = 'name: any count (EffectRules.Counters: the live ones of event, stat:<stat>, equipped:<kind>); a mod can add its own', built = 1 WHERE id = 'counter';
UPDATE fx_values SET takes = takes || '. On any value of a rule: "per": a count, or {"of": a count, "every": whole steps of this many, "max": at most this many steps} ("for each")' WHERE id = 'per';
UPDATE fx_conditions SET takes = takes || '. In a rule: {"of": any count, "at_least", "at_most": values}', built = 1 WHERE id = 'count';
UPDATE fx_conditions SET takes = REPLACE(takes, 'crit, crit_8_seconds,', 'crit,') WHERE id = 'recently';
UPDATE fx_conditions SET takes = REPLACE(takes, 'cast_conductivity_past_10_seconds, cast_dispair_past_10_seconds, cast_elemental_weakness_past_10_seconds, cast_enfeeble_past_10_seconds, cast_flammability_past_10_seconds, cast_frostbite_past_10_seconds, cast_punishment_past_10_seconds, cast_temporal_chains_past_10_seconds, cast_vulnerability_past_10_seconds, ', 'cast_conductivity, cast_dispair, cast_elemental_weakness, cast_enfeeble, cast_flammability, cast_frostbite, cast_punishment, cast_temporal_chains, cast_vulnerability (each with "seconds": 10), ') WHERE id = 'recently';
UPDATE fx_conditions SET takes = REPLACE(takes, 'seconds (4 unless said)', 'seconds: the window (4 unless said; crit is also kept for 8)') WHERE id = 'recently';
UPDATE fx_actions SET takes = takes || '; values: the buff''s stat values, each a number or a value' WHERE id = 'buff' AND takes NOT LIKE '%values:%';

UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"crit_8_seconds"', '"event":"crit","seconds":8') WHERE conditions LIKE '%"crit_8_seconds"%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_conductivity_past_10_seconds"', '"event":"cast_conductivity","seconds":10') WHERE conditions LIKE '%cast_conductivity_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_dispair_past_10_seconds"', '"event":"cast_dispair","seconds":10') WHERE conditions LIKE '%cast_dispair_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_elemental_weakness_past_10_seconds"', '"event":"cast_elemental_weakness","seconds":10') WHERE conditions LIKE '%cast_elemental_weakness_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_enfeeble_past_10_seconds"', '"event":"cast_enfeeble","seconds":10') WHERE conditions LIKE '%cast_enfeeble_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_flammability_past_10_seconds"', '"event":"cast_flammability","seconds":10') WHERE conditions LIKE '%cast_flammability_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_frostbite_past_10_seconds"', '"event":"cast_frostbite","seconds":10') WHERE conditions LIKE '%cast_frostbite_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_punishment_past_10_seconds"', '"event":"cast_punishment","seconds":10') WHERE conditions LIKE '%cast_punishment_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_temporal_chains_past_10_seconds"', '"event":"cast_temporal_chains","seconds":10') WHERE conditions LIKE '%cast_temporal_chains_past_10_seconds%';
UPDATE fx_modifiers SET conditions = REPLACE(conditions, '"event":"cast_vulnerability_past_10_seconds"', '"event":"cast_vulnerability","seconds":10') WHERE conditions LIKE '%cast_vulnerability_past_10_seconds%';

-- A line whose window could not be written before.
INSERT INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
('life_regeneration_rate_per_minute_%_if_used_life_flask_in_past_10_seconds', 0, 'life_regeneration_rate_per_minute_%', 'flat', 1.0, '[{"if":"recently","event":"used_life_flask","seconds":10}]', 'self', 1, 0, 'Regenerate #% of Life per second if you''ve used a Life Flask in the past 10 seconds', 'life_regeneration_rate_per_minute_%', NULL);
UPDATE fx_stats SET handled = 'modifier', ref = 'counts as life_regeneration_rate_per_minute_%', why = NULL, fit = NULL
WHERE stat = 'life_regeneration_rate_per_minute_%_if_used_life_flask_in_past_10_seconds';

-- "Recover #% of Life per Poison affecting Enemies you Kill": a value per the kill's poisons.
INSERT INTO fx_rules (id, book, title, replaces, status, origin, engine, note) VALUES
('recover_life_per_poison_on_kill', 'items', 'Recover #% of Life per Poison affecting Enemies you Kill', NULL, 'built', 'parts', 'effects', 'No code read the stat. The value is the line''s permyriad as a percent, per poison on the enemy at its death.');
INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('recover_life_per_poison_on_kill', 0, 'stat', 'recover_permyriad_maximum_life_per_poison_on_enemy_on_kill');
INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('recover_life_per_poison_on_kill', 0, 'kill', '{}');
INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('recover_life_per_poison_on_kill', 0, 'recover', '{"pool":"life","of":"maximum"}', 'self', '{}', '{"from":"roll","scale":0.01,"per":"poisons"}', '[]');
UPDATE fx_stats SET handled = 'rule', ref = 'recover_life_per_poison_on_kill', why = NULL, fit = NULL
WHERE stat = 'recover_permyriad_maximum_life_per_poison_on_enemy_on_kill';

UPDATE fx_rule_do SET args = '{"buff":"old_unholy_might","values":[{"fixed":30}]}' WHERE rule = 'chaotic_might_on_kill' AND args = '{"buff":"old_unholy_might","values":[30]}';
