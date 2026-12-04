-- Void Charges (Voidfletcher) as rows: a counted charge of the tables' own (CountedCharges.cs), gained by a timed rule
-- and spent by the "charge" action. The code that kept them (VoidCharges.cs) and the "skill" action's own check are gone.

-- "Gain a Void Charge every # seconds" up to "# Maximum Void Charges": the stat is the period in milliseconds, and the
-- charge names the stat that holds its maximum. Counted when looked at, so no timer runs.
INSERT INTO fx_rules (id, book, title, replaces, status, origin, engine, note) VALUES
('void_charge_every_x_ms', 'items', 'Gain a Void Charge every # seconds', 'VoidCharges.cs', 'built', 'parts', 'effects',
 'Voidfletcher. A counted charge: the "charge" action with a type that is not Endurance, Frenzy or Power and a "maximum" stat.');
INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES ('void_charge_every_x_ms', 0, 'stat', 'grant_void_arrow_every_x_ms');
INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES ('void_charge_every_x_ms', 0, 'interval', '{"seconds":{"from":"roll","scale":0.001}}');
INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('void_charge_every_x_ms', 0, 'charge', '{"type":"void","maximum":{"stat":"maximum_void_arrows"}}', 'self', '{}', '1', '[]');

-- Void Shot spends one first: with none held, the "charge" action stops the rule and the skill is not released.
UPDATE fx_rule_do SET ord = 1 WHERE rule = 'trigger_on_skill_use_%_if_you_have_a_void_arrow' AND ord = 0;
INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('trigger_on_skill_use_%_if_you_have_a_void_arrow', 0, 'charge', '{"type":"void","does":"lose_one"}', 'self', '{}', '{}', '[]');
UPDATE fx_rules SET note = 'Voidfletcher. Spends a Void Charge (the "charge" action, lose_one), then releases the skill.'
WHERE id = 'trigger_on_skill_use_%_if_you_have_a_void_arrow';

UPDATE fx_stats SET handled = 'rule', ref = 'void_charge_every_x_ms', why = NULL, fit = 'approximate'
WHERE stat IN ('maximum_void_arrows', 'grant_void_arrow_every_x_ms');
