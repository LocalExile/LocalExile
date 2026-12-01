INSERT INTO fx_rules (id, book, title, replaces, status) VALUES
('life_on_kill_per_level', 'recovery', 'Gain Life per Level per Enemy Killed', 'life_gained_on_enemy_death_per_level', 'built'),
('mana_on_kill_per_level', 'recovery', 'Gain Mana per Level per Enemy Killed', 'mana_gained_on_enemy_death_per_level', 'built'),
('energy_shield_on_kill_per_level', 'recovery', 'Gain Energy Shield per Level per Enemy Killed', 'energy_shield_gained_on_enemy_death_per_level', 'built'),
('percent_life_on_kill', 'recovery', 'Recover a Percentage of Maximum Life on Kill', 'recover_%_maximum_life_on_kill', 'built'),
('percent_mana_on_kill', 'recovery', 'Recover a Percentage of Maximum Mana on Kill', 'recover_%_maximum_mana_on_kill', 'built'),
('maximum_mana_percent_gained_on_kill', 'recovery', 'Gain a Percentage of Maximum Mana on Kill', 'maximum_mana_%_gained_on_kill', 'built'),
('percent_energy_shield_on_kill', 'recovery', 'Recover a Percentage of Maximum Energy Shield on Kill', 'recover_energy_shield_%_on_kill', 'built');

INSERT INTO fx_rule_sources (rule, kind, key)
SELECT id, 'stat', replaces FROM fx_rules WHERE id IN (
    'life_on_kill_per_level', 'mana_on_kill_per_level', 'energy_shield_on_kill_per_level',
    'percent_life_on_kill', 'percent_mana_on_kill', 'maximum_mana_percent_gained_on_kill', 'percent_energy_shield_on_kill'
);

INSERT INTO fx_rule_when (rule, trigger) VALUES
('life_on_kill_per_level', 'kill'),
('mana_on_kill_per_level', 'kill'),
('energy_shield_on_kill_per_level', 'kill'),
('percent_life_on_kill', 'kill'),
('percent_mana_on_kill', 'kill'),
('maximum_mana_percent_gained_on_kill', 'kill'),
('percent_energy_shield_on_kill', 'kill');

INSERT INTO fx_rule_do (rule, action, args, target, value) VALUES
('life_on_kill_per_level', 'recover', '{"pool":"life"}', 'self', '{"from":"roll","per":"level"}'),
('mana_on_kill_per_level', 'recover', '{"pool":"mana"}', 'self', '{"from":"roll","per":"level"}'),
('energy_shield_on_kill_per_level', 'recover', '{"pool":"energy shield"}', 'self', '{"from":"roll","per":"level"}'),
('percent_life_on_kill', 'recover', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll"}'),
('percent_mana_on_kill', 'recover', '{"pool":"mana","of":"maximum"}', 'self', '{"from":"roll"}'),
('maximum_mana_percent_gained_on_kill', 'recover', '{"pool":"mana","of":"maximum"}', 'self', '{"from":"roll"}'),
('percent_energy_shield_on_kill', 'recover', '{"pool":"energy shield","of":"maximum"}', 'self', '{"from":"roll"}');
