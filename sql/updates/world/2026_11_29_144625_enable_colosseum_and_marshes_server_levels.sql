-- Enable server-side level generation for Colosseum (MapWorldsColosseum) and Marshes (MapWorldsMarshes), the only two
-- exposed 3.29 Atlas maps missing from server_level_areas. Both fail generation at seed 1, so each carries a verified
-- seed_in_place_of_one that succeeds across Standard, Allflame, and extra-feature rolls, allowing ServerLevels.PlayableSeed
-- to reject unbuildable seeds before sending 0x1d to the client and providing full server walkability, monsters, and transitions.
INSERT INTO server_level_areas (area_id, generated, seed_in_place_of_one)
VALUES
    ('MapWorldsColosseum', 1, 8),
    ('MapWorldsMarshes', 1, 3)
ON CONFLICT(area_id) DO UPDATE SET
    generated = excluded.generated,
    seed_in_place_of_one = excluded.seed_in_place_of_one;
