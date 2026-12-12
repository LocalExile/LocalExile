-- A single-wing contract selects a bracket via the area's ordered WorldAreas rows.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES
    ('HeistCourts7', 1, NULL),
    ('HeistCourts8', 1, NULL),
    ('HeistCourts9_', 1, NULL),
    ('HeistDungeon7', 1, NULL),
    ('HeistDungeon8', 1, NULL),
    ('HeistDungeon9', 1, NULL),
    ('HeistLibrary7', 1, NULL),
    ('HeistLibrary8_', 1, NULL),
    ('HeistLibrary9', 1, NULL),
    ('HeistMansion7', 1, NULL),
    ('HeistMansion8', 1, NULL),
    ('HeistMansion9', 1, NULL),
    ('HeistMines7', 1, NULL),
    ('HeistMines8', 1, NULL),
    ('HeistMines9', 1, NULL),
    ('HeistReliquary7', 1, NULL),
    ('HeistReliquary8', 1, NULL),
    ('HeistReliquary9', 1, NULL),
    ('HeistRobotTunnels7', 1, NULL),
    ('HeistRobotTunnels8', 1, NULL),
    ('HeistRobotTunnels9', 1, NULL),
    ('HeistSewers7', 1, NULL),
    ('HeistSewers8', 1, NULL),
    ('HeistSewers9', 1, NULL)
ON CONFLICT(area_id) DO UPDATE SET generated = 1, seed_in_place_of_one = NULL;
