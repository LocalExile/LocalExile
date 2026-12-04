-- Formulas into tables, the first three: a quantity whose formula is 'table' is worked out from its new
-- "expression" column (Formula.cs, Quantities); 'code' leaves the code's own arithmetic.
-- "takes" lists the inputs the code hands over ("code" is always one: the value the code worked out, for a case the
-- formula does not cover). Each formula below was measured against the code it replaces (H82: equal on every case).
-- The numbers that were in the code are now here: 12 life and 6 mana per level, 1 per 2 Strength and Intelligence,
-- 2 accuracy per level, 2 per Dexterity (3 with the Accuracy Mastery's notable).

ALTER TABLE fx_quantities ADD COLUMN expression TEXT;

UPDATE fx_quantities SET formula = 'table',
  expression = 'chaos_inoculation ? 1 : clamp(floor((base + 12 * level + (no_life_from_strength ? 0 : trunc(strength / 2)) + flat) * (100 + increased) / 100 * (max(0, 100 + more) / 100) * (100 - clamp(to_energy_shield, 0, 100)) / 100), 1, 2147483647)',
  takes = 'code; base (the class''s life, Characters.dat), level, strength, no_life_from_strength (1 or 0), flat (+# life, per-level and attribute additions), increased, more, to_energy_shield (% of life converted), chaos_inoculation (1 or 0)'
WHERE id = 'maximum_life';

UPDATE fx_quantities SET formula = 'table',
  expression = 'per_four_strength != 0 ? code : clamp(floor((base + 6 * level + (no_mana_from_intelligence ? 0 : trunc(intelligence / 2)) + flat) * (100 + increased) / 100), 0, 2147483647)',
  takes = 'code; base (the class''s mana), level, intelligence, no_mana_from_intelligence (1 or 0), flat, increased (with the per-Strength increase), per_four_strength (the Strength-for-mana keystone; its own code then)'
WHERE id = 'maximum_mana';

INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('accuracy_rating_base', '', 'table',
 '(2 + per_level_extra) * level + (no_dexterity_bonuses ? 0 : dexterity_triple ? 3 : 2) * dexterity + flat + from_intelligence + from_strength',
 'code; level, per_level_extra (the Accuracy Mastery''s), dexterity, no_dexterity_bonuses (1 or 0), dexterity_triple (1 or 0), flat, from_intelligence (Accuracy equal to Intelligence, or 0), from_strength (the share of Strength added)',
 1, 'CharacterStats.cs', 'The accuracy rating before its increases: AccuracyRating.Calculate raises it by increased accuracy.');

-- The attribute bonuses, the base evasion, and the maxima (each its own quantity, so each number can be edited).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('evasion_rating_+%_from_dexterity', '%', 'table', 'none ? 0 : trunc(attribute / 5)', 'code; attribute (final Dexterity), none (1 when Dexterity grants no evasion)', 1, 'CharacterStats.cs', 'Increased evasion rating from Dexterity.'),
('energy_shield_+%_from_intelligence', '%', 'table', 'none ? 0 : trunc(attribute / 10)', 'code; attribute (final Intelligence), none (1 when Intelligence grants no energy shield)', 1, 'CharacterStats.cs', 'Increased maximum energy shield from Intelligence.'),
('melee_physical_damage_+%_from_strength', '%', 'table', 'none ? 0 : trunc(attribute / 5)', 'code; attribute (final Strength), none (1 when Strength grants nothing)', 1, 'CharacterStats.cs', 'Increased melee physical damage from Strength.'),
('evasion_rating_base', '', 'table', '15 + flat + per_ten_life * trunc(life / 10)', 'code; flat (+# evasion rating), per_ten_life (evasion per 10 maximum life), life (maximum life)', 1, 'CharacterStats.cs', 'The evasion rating before its increases: the character''s 15, flat evasion, evasion per maximum life.'),
('maximum_resistance', '%', 'table', 'min(90, 75 + bonus)', 'code; bonus (+#% to maximum resistance of that element)', 1, 'CharacterStats.cs', 'Each elemental and the chaos maximum resistance: 75 and its bonus, at most 90.'),
('maximum_block_chance', '%', 'table', 'min(90, 75 + bonus)', 'code; bonus (+#% to maximum chance to block attacks)', 1, 'CharacterStats.cs', 'Maximum chance to block attack damage, before Versatile Combatant.'),
('maximum_spell_block_chance', '%', 'table', 'min(90, 75 + bonus)', 'code; bonus (+#% to maximum chance to block spells)', 1, 'CharacterStats.cs', 'Maximum chance to block spell damage, before Versatile Combatant.');

-- Three formulas worked out on every hit (the damage model's hooks: QuantityHooks.cs); measured equal to the code on a
-- million random cases each.
UPDATE fx_quantities SET unit = 'permyriad', formula = 'table', expression = 'round(clamp(base * (100 + increased) / 100, 0, 10000))',
  takes = 'code; base (the skill''s or weapon''s chance, permyriad), increased (%)', origin = 'DamageModel.cs',
  note = 'A hit''s critical strike chance, permyriad: at most 100%.'
WHERE id = 'critical_strike_chance';
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('hit_chance', '%', 'table', 'accuracy <= 0 ? 5 : clamp(floor(accuracy / (accuracy + pow(max(0, evasion) / 5, 0.9)) * 125 + 0.5), 5, 100)', 'code; evasion (the defender''s rating), accuracy (the attacker''s rating)', 1, 'DamageModel.cs', 'An attack''s chance to hit, at least 5%, at most 100% (Path of Building''s hitChance).'),
('armour_damage_reduction', '%', 'table', 'armour <= 0 || damage <= 0 ? 0 : clamp(floor(armour / (armour + damage * 5) * 100 + 0.5), 0, 90)', 'code; armour (the defender''s rating), damage (the hit''s physical damage)', 1, 'DamageModel.cs', 'Physical damage reduction from armour against one hit, at most 90%.');
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('effective_resistance', '%', 'table', 'clamp(resistance, -200, min(maximum, 90))', 'code; resistance (the uncapped value), maximum (its maximum resistance)', 1, 'DamageModel.cs', 'The resistance a hit uses: at most its maximum and 90, at least -200.'),
('suppressed_damage', '', 'table', 'damage <= 0 ? 0 : max(0, round_even(damage * (100 - max(0, effect)) / 100))', 'code; damage, effect (the suppression''s % of damage prevented)', 1, 'DamageModel.cs', 'A suppressed spell hit''s damage.'),
('critical_damage', '', 'table', 'damage <= 0 ? 0 : min(2147483647, round_even(damage * max(0, multiplier) / 100))', 'code; damage, multiplier (%, 150 unless raised)', 1, 'DamageModel.cs', 'A critical hit''s damage.');
