-- Rogue's Marker drops from monsters only in map areas whose Heist encounter (Smuggler's Cache) is present.
-- The values were hardcoded estimates in HeistRewards.MonsterLoot; they remain server estimates (no retail rate
-- is published).
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('heist.marker.map_monster.rate', 0.03, 'server estimate (no retail source)', 'unknown', 'HeistRewards.MonsterLoot: fraction of expected currency chance per monster kill in a map with a Smuggler''s Cache'),
    ('heist.marker.map_monster.stack_min', 5, 'server estimate (no retail source)', 'unknown', 'HeistRewards.MonsterLoot: minimum Markers in a map-monster drop stack'),
    ('heist.marker.map_monster.stack_max', 10, 'server estimate (no retail source)', 'unknown', 'HeistRewards.MonsterLoot: maximum Markers in a map-monster drop stack before the level bonus'),
    ('heist.marker.map_monster.stack_per_level_divisor', 3, 'server estimate (no retail source)', 'unknown', 'HeistRewards.MonsterLoot: one extra Marker per this many levels above the item DropLevel');
