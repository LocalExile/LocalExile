-- ActiveSkills.Input_StatKeys and Output_StatKeys, paired by slot for each skill.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('molten_shell_buff_effect_+%', 0, 'molten_shell', 'skill_buff_effect_+%', 1, 1, 1, NULL),
    ('quick_guard_additional_physical_damage_reduction_%', 0, 'steelskin', 'base_additional_physical_damage_reduction_%', 1, 1, 1, NULL);
