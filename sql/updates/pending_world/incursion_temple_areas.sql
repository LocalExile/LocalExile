-- IncursionBrackets.Template_WorldAreasKey. The present temple requires a 36-byte plan.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES
    ('Incursion_Temple1', 1, NULL),
    ('Incursion_Temple2', 1, NULL),
    ('Incursion_Temple3', 1, NULL),
    ('Incursion_Temple4', 1, NULL),
    ('Incursion_Temple5', 1, NULL),
    ('Incursion_Temple6', 1, NULL),
    ('Incursion_Temple7_', 1, NULL),
    ('Incursion_Temple8', 1, NULL),
    ('Incursion_Temple9', 1, NULL),
    ('Incursion_Temple10', 1, NULL)
ON CONFLICT(area_id) DO UPDATE SET generated = 1, seed_in_place_of_one = NULL;
