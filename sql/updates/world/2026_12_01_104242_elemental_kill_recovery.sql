INSERT INTO fx_rules (id, book, title, replaces, status) VALUES
('life_on_ignited_kill', 'recovery', 'Gain Life on Killing an Ignited Enemy', 'life_gained_on_killing_ignited_enemies', 'built'),
('percent_life_on_chilled_kill', 'recovery', 'Recover a Percentage of Maximum Life on Killing a Chilled Enemy', 'recover_%_maximum_life_on_killing_chilled_enemy', 'built'),
('energy_shield_on_shocked_kill', 'recovery', 'Gain Energy Shield on Killing a Shocked Enemy', 'gain_X_energy_shield_on_killing_shocked_enemy', 'built'),
('mana_on_frozen_kill', 'recovery', 'Gain Mana on Killing a Frozen Enemy', 'recover_X_mana_on_killing_frozen_enemy', 'built');

INSERT INTO fx_rule_sources (rule, kind, key)
SELECT id, 'stat', replaces FROM fx_rules WHERE id IN (
    'life_on_ignited_kill', 'percent_life_on_chilled_kill', 'energy_shield_on_shocked_kill', 'mana_on_frozen_kill'
);

INSERT INTO fx_rule_when (rule, trigger) VALUES
('life_on_ignited_kill', 'kill'),
('percent_life_on_chilled_kill', 'kill'),
('energy_shield_on_shocked_kill', 'kill'),
('mana_on_frozen_kill', 'kill');

INSERT INTO fx_rule_if (rule, ord, condition, args) VALUES
('life_on_ignited_kill', 0, 'enemy_ignited_at_death', '{}'),
('percent_life_on_chilled_kill', 0, 'enemy_chilled_at_death', '{}'),
('energy_shield_on_shocked_kill', 0, 'enemy_shocked_at_death', '{}'),
('mana_on_frozen_kill', 0, 'enemy_frozen_at_death', '{}');

INSERT INTO fx_rule_do (rule, action, args, target, value) VALUES
('life_on_ignited_kill', 'recover', '{"pool":"life"}', 'self', '{"from":"roll"}'),
('percent_life_on_chilled_kill', 'recover', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll"}'),
('energy_shield_on_shocked_kill', 'recover', '{"pool":"energy shield"}', 'self', '{"from":"roll"}'),
('mana_on_frozen_kill', 'recover', '{"pool":"mana"}', 'self', '{"from":"roll"}');
