-- Map item modifiers to the skill families and outputs listed in ActiveSkills.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('caustic_and_scourge_arrow_number_of_projectiles_+%_final_from_skill', 0, 'caustic_arrow', 'number_of_projectiles_+%_final_from_skill', 1, 1, 1, NULL),
    ('ice_and_lightning_trap_can_be_triggered_by_warcries', 0, 'lightning_trap', 'trap_can_be_triggered_by_warcries', 1, 1, 1, NULL),
    ('ice_and_lightning_traps_cannot_be_triggered_by_enemies', 0, 'lightning_trap', 'traps_cannot_be_triggered_by_enemies', 1, 1, 1, NULL),
    ('ice_and_lightning_trap_base_penetrate_elemental_resistances_%', 0, 'lightning_trap', 'base_penetrate_elemental_resistances_%', 1, 1, 1, NULL),
    ('siege_and_shrapnel_ballista_attack_speed_+%_per_maximum_totem', 0, 'siege_ballista', 'attack_speed_+%_per_maximum_totem', 1, 1, 1, NULL),
    ('siege_ballista_totems_from_this_skill_grant_siege_ballista_attack_speed_-%', 0, 'siege_ballista', 'totems_from_this_skill_grant_siege_ballista_attack_speed_-%', 1, 1, 1, NULL),
    ('shattering_steel_%_chance_to_not_consume_ammo', 0, 'shattering_steel', 'steel_skill_%_chance_to_not_consume_ammo', 1, 1, 1, NULL),
    ('shrapnel_ballista_totems_from_this_skill_grant_shrapnel_ballista_attack_speed_-%', 0, 'shrapnel_ballista', 'totems_from_this_skill_grant_shrapnel_ballista_attack_speed_-%', 1, 1, 1, NULL),
    ('impacting_steel_%_chance_to_not_consume_ammo', 0, 'splitting_steel', 'steel_skill_%_chance_to_not_consume_ammo', 1, 1, 1, NULL),
    ('lancing_steel_%_chance_to_not_consume_ammo', 0, 'lancing_steel_new', 'steel_skill_%_chance_to_not_consume_ammo', 1, 1, 1, NULL);
