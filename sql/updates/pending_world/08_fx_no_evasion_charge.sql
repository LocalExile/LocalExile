-- Ceaseless Feast checks the target's evasion immediately after it checks armour.
INSERT INTO fx_conditions (id, takes, built, origin, note)
VALUES ('enemy_no_evasion', '', 1, 'Ceaseless Feast',
        'The target had zero Evasion Rating when the hit was recorded.');

INSERT INTO fx_rules (id, book, title, replaces, status, position)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 'charges',
        'Chance to gain a Frenzy Charge on Hitting an Enemy with no Evasion Rating',
        'frenzy_charge_on_hit_%_vs_no_evasion_rating', 'built',
        (SELECT position + 1 FROM fx_rules WHERE id = 'endurance_charge_on_hit_%_vs_no_armour'));

INSERT INTO fx_rule_sources (rule, kind, key)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 'stat', 'frenzy_charge_on_hit_%_vs_no_evasion_rating');
INSERT INTO fx_rule_when (rule, ord, trigger, args)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 0, 'hit', '{}');
INSERT INTO fx_rule_if (rule, ord, condition, args) VALUES
('frenzy_charge_on_hit_%_vs_no_evasion_rating', 0, 'chance', '{"percent":{"from":"roll"}}'),
('frenzy_charge_on_hit_%_vs_no_evasion_rating', 1, 'enemy_no_evasion', '{}');
INSERT INTO fx_rule_do (rule, ord, action, args)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 0, 'charge', '{"charge":"frenzy"}');

UPDATE fx_stats SET handled = 'rule', ref = stat, code = 'EffectRules.FastPaths.cs'
WHERE stat IN ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 'endurance_charge_on_hit_%_vs_no_armour');
