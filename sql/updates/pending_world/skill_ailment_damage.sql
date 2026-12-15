-- Each source and destination share a slot in ActiveSkills.Input_StatKeys and Output_StatKeys.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('cobra_lash_and_venom_gyre_bleeding_damage_+100%_final_chance', 0, 'cobra_lash', 'bleeding_damage_+100%_final_chance', 1, 1, 1, NULL),
    ('lightning_arrow_and_ice_shot_ignite_damage_+100%_final_chance', 0, 'lightning_arrow', 'ignite_damage_+100%_final_chance', 1, 1, 1, NULL),
    ('lightning_strike_and_frost_blades_ignite_damage_+100%_final_chance', 0, 'lightning_strike', 'ignite_damage_+100%_final_chance', 1, 1, 1, NULL),
    ('shock_nova_and_storm_call_ignite_damage_+100%_final_chance', 0, 'storm_call', 'ignite_damage_+100%_final_chance', 1, 1, 1, NULL);
