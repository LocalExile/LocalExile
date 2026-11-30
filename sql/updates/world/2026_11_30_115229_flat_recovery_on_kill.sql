INSERT INTO fx_rules (id, book, title, replaces, status) VALUES
('flat_life_on_kill', 'recovery', 'Gain Life per Enemy Killed', 'base_life_gained_on_enemy_death', 'built'),
('flat_mana_on_kill', 'recovery', 'Gain Mana per Enemy Killed', 'base_mana_gained_on_enemy_death', 'built'),
('flat_energy_shield_on_kill', 'recovery', 'Gain Energy Shield per Enemy Killed', 'base_energy_shield_gained_on_enemy_death', 'built');

INSERT INTO fx_rule_sources (rule, kind, key)
SELECT id, 'stat', replaces FROM fx_rules WHERE id IN ('flat_life_on_kill', 'flat_mana_on_kill', 'flat_energy_shield_on_kill');

INSERT INTO fx_rule_when (rule, trigger) VALUES
('flat_life_on_kill', 'kill'),
('flat_mana_on_kill', 'kill'),
('flat_energy_shield_on_kill', 'kill');

INSERT INTO fx_rule_do (rule, action, args, target, value) VALUES
('flat_life_on_kill', 'recover', '{"pool":"life"}', 'self', '{"from":"roll"}'),
('flat_mana_on_kill', 'recover', '{"pool":"mana"}', 'self', '{"from":"roll"}'),
('flat_energy_shield_on_kill', 'recover', '{"pool":"energy shield"}', 'self', '{"from":"roll"}');
