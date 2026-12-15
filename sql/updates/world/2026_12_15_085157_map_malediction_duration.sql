-- The map stat uses ReminderTextMalediction (ReminderText[123]).
UPDATE fx_rule_do
   SET timers = '[{"timer":"duration","seconds":2}]'
 WHERE rule = 'monster_malediction_on_hit' AND ord = 0;

UPDATE fx_rules
   SET note = 'Monster hit rule: inflicts 2s Malediction (-10% damage dealt, +10% damage taken) on the hit player.'
 WHERE id = 'monster_malediction_on_hit';
