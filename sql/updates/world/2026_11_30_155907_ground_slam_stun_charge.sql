INSERT INTO fx_rules (id, book, title, replaces, status, position) VALUES
('ground_slam_chance_to_gain_endurance_charge_%_on_stun', 'charges',
 'Chance to gain an Endurance Charge when Ground Slam Stuns an Enemy',
 'ground_slam_chance_to_gain_endurance_charge_%_on_stun', 'built', 485);

INSERT INTO fx_rule_sources (rule, kind, key) VALUES
('ground_slam_chance_to_gain_endurance_charge_%_on_stun', 'stat', 'ground_slam_chance_to_gain_endurance_charge_%_on_stun');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('ground_slam_chance_to_gain_endurance_charge_%_on_stun', 0, 'stun', '{}');

INSERT INTO fx_rule_if (rule, ord, condition, negate, args) VALUES
('ground_slam_chance_to_gain_endurance_charge_%_on_stun', 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('ground_slam_chance_to_gain_endurance_charge_%_on_stun', 1, 'used_skill', 0, '{"ids":["GroundSlam","VaalGroundSlam"]}');

INSERT INTO fx_rule_do (rule, ord, action, args) VALUES
('ground_slam_chance_to_gain_endurance_charge_%_on_stun', 0, 'charge', '{"charge":"endurance"}');
