-- Map item modifiers to the skill families and outputs listed in ActiveSkills.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('rain_of_arrows_rain_of_arrows_additional_sequence_chance_%', 0, 'rain_of_arrows', 'rain_of_arrows_additional_sequence_chance_%', 1, 1, 1, NULL),
    ('storm_burst_avoid_interruption_while_casting_%', 0, 'storm_burst', 'avoid_interruption_while_casting_%', 1, 1, 1, NULL);
