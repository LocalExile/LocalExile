-- Regular Bunker contracts roll at 48+ and share the same graph across all three brackets.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES
    ('HeistBunker7', 1, NULL),
    ('HeistBunker8', 1, NULL),
    ('HeistBunker9', 1, NULL)
ON CONFLICT(area_id) DO UPDATE SET generated = 1, seed_in_place_of_one = NULL;
