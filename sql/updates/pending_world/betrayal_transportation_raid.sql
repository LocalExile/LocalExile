-- Caravan seed 1 cannot resolve the overlap at (12,69). Seed 3 builds the full 39 by 147 layout.
-- Preserve an existing seed override when another update already enabled the area.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES ('BetrayalSafeHouseCaravan', 1, 3)
ON CONFLICT(area_id) DO UPDATE SET generated = 1,
    seed_in_place_of_one = COALESCE(NULLIF(server_level_areas.seed_in_place_of_one, 0), excluded.seed_in_place_of_one);
