-- ActiveSkills.Input_StatKeys and Output_StatKeys, paired by slot for each skill.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('artillery_ballista_fire_pen_+%', 0, 'artillery_ballista', 'base_reduce_enemy_fire_resistance_%', 1, 1, 1, NULL),
    ('boneshatter_stun_duration_+%', 0, 'boneshatter', 'base_stun_duration_+%', 1, 1, 1, NULL),
    ('caustic_arrow_withered_base_duration_ms', 0, 'caustic_arrow', 'active_skill_withered_base_duration_ms', 1, 1, 1, NULL),
    ('caustic_arrow_withered_on_hit_%', 0, 'caustic_arrow', 'withered_on_hit_chance_%', 1, 1, 1, NULL),
    ('discharge_radius_+', 0, 'discharge', 'active_skill_base_radius_+', 1, 1, 1, NULL),
    ('frost_globe_added_cooldown_count', 0, 'frost_shield', 'base_added_cooldown_count', 1, 1, 1, NULL),
    ('ice_dash_travel_distance_+%', 0, 'frostblink', 'skill_maximum_travel_distance_+%', 1, 1, 1, NULL),
    ('ice_nova_chill_minimum_slow_%', 0, 'ice_nova', 'chill_minimum_slow_%_from_skill', 1, 1, 1, NULL),
    ('lancing_steel_impale_chance_%', 0, 'lancing_steel_new', 'attacks_impale_on_hit_%_chance', 1, 1, 1, NULL),
    ('purge_additional_enemy_resistance_%', 0, 'wave_of_conviction', 'purge_expose_resist_%_matching_highest_element_damage', 1, 1, 1, NULL),
    ('quick_dodge_travel_distance_+%', 0, 'dash', 'skill_travel_distance_+%', 1, 1, 1, NULL),
    ('searing_totem_elemental_resistance_+%', 0, 'searing_bond', 'totem_elemental_resistance_%', 1, 1, 1, NULL),
    ('smoke_mine_base_movement_velocity_+%', 0, 'smoke_mine', 'base_movement_velocity_+%', 1, 1, 1, NULL),
    ('snapping_adder_withered_on_hit_for_2_seconds_%_chance', 0, 'venom_gyre', 'withered_on_hit_for_2_seconds_%_chance', 1, 1, 1, NULL),
    ('vigilant_strike_fortify_duration_+%', 0, 'vigilant_strike', 'fortify_duration_+%', 1, 1, 1, NULL);
