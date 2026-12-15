-- ActiveSkills input/output pairs for legacy pierce and per-hand projectile speed variation.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('ice_shot_additional_pierce_per_10_old', 0, 'ice_shot', 'projectiles_pierce_1_additional_target_per_10_stat_value', 1, 1, 1, NULL),
    ('lightning_strike_additional_pierce_per_10_old', 0, 'lightning_strike', 'projectiles_pierce_1_additional_target_per_10_stat_value', 1, 1, 1, NULL),
    ('lightning_trap_additional_pierce_per_10_old', 0, 'lightning_trap', 'projectiles_pierce_1_additional_target_per_10_stat_value', 1, 1, 1, NULL),
    ('spectral_throw_and_spectral_helix_active_skill_projectile_speed_+%_variation_final_from_main_hand', 0, 'spectral_throw', 'active_skill_projectile_speed_+%_variation_final', 1, 1, 1, NULL),
    ('spectral_throw_and_spectral_helix_active_skill_projectile_speed_+%_variation_final_from_off_hand', 0, 'spectral_throw', 'active_skill_projectile_speed_+%_variation_final_from_off_hand', 1, 1, 1, NULL);
