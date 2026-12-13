INSERT OR IGNORE INTO fx_rules (id, book, title, replaces, status, enabled, checked, origin) VALUES
    ('recover_es_from_evasion_on_block', 'recovery', 'Recover Energy Shield equal to % of Evasion Rating on Block',
     'energy_shield_%_of_evasion_rating_gained_on_block', 'built', 1, 0, 'parts');
INSERT OR IGNORE INTO fx_rule_sources (rule, ord, kind, key) VALUES
    ('recover_es_from_evasion_on_block', 0, 'stat', 'energy_shield_%_of_evasion_rating_gained_on_block');
INSERT OR IGNORE INTO fx_rule_when (rule, ord, trigger, args) VALUES
    ('recover_es_from_evasion_on_block', 0, 'block', '{}');
INSERT OR IGNORE INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
    ('recover_es_from_evasion_on_block', 0, 'recover', '{"pool":"energy shield","of":"evasion"}', 'self', '{}', '{"from":"roll"}', '[]');
