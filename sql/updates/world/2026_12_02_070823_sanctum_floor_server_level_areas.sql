-- Enable server-side level generation for the four Forbidden Sanctum floor areas
-- (SanctumPlugin 3-byte state [encounterRoomRow, rewardRoomRow, 0]) so players arrive
-- at each encounter room's default spawn with full walkability and projectile grids.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES
    ('SanctumCellar', 1, NULL),
    ('SanctumVaults', 1, NULL),
    ('SanctumNave',   1, NULL),
    ('SanctumCrypt',  1, NULL)
ON CONFLICT(area_id) DO UPDATE SET generated = 1, seed_in_place_of_one = NULL;
