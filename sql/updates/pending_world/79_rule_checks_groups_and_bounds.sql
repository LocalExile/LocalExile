-- The shape of a rule's conditions, settled before more rules are written on it:
-- * Several groups of conditions: a rule passes when every condition of any one group holds ("A and B, or C").
--   Before, several groups could hold one condition each.
-- * A condition can hold a number of the event against bounds that are values (a fixed number, the line's roll or
--   another stat), in place of a fact with its number in code. The first one is how many poisons are on the enemy
--   (a hit's target, or a kill's at its death); "five_poisons" is kept for rows written before.
-- * stat_at_least takes values for min and max (a stat can set the threshold).

INSERT INTO fx_conditions (id, takes, built, origin, note) VALUES
('enemy_poison_count', 'at_least, at_most: values (either or both); on a hit, the poisons on the target; on a kill, on the enemy at its death', 1, 'parts', 'A number of the event held against bounds. Negated: outside the bounds.');
UPDATE fx_conditions SET takes = 'stat; min, max: values (either or both)' WHERE id = 'stat_at_least';
UPDATE fx_conditions SET takes = 'is: frozen, ignited, bleeding, poisoned, chilled, shocked, marked, killed (five_poisons, kept for older rows: use enemy_poison_count)' WHERE id = 'enemy_state';

UPDATE fx_rule_if SET condition = 'enemy_poison_count', args = '{"at_least":5}'
WHERE rule IN ('gain_frenzy_charge_on_kill_vs_enemies_with_5+_poisons_%', 'gain_power_charge_on_kill_vs_enemies_with_less_than_5_poisons_%')
  AND condition = 'enemy_state' AND args = '{"is":"five_poisons"}';
