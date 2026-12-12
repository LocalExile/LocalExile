-- Caravan's seed 1 has an unmatched overlap tile. Use a verified layout when seeds are pinned.
-- The Gateway retries other unbuildable random seeds through ServerLevels.PlayableSeed.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES ('BetrayalSafeHouseCaravan', 1, 980030625)
ON CONFLICT(area_id) DO UPDATE SET generated = excluded.generated, seed_in_place_of_one = excluded.seed_in_place_of_one;
