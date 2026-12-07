-- EncounterJewels owns the boss-specific dominant influence roll.
UPDATE drop_boss_pools
SET enabled = 0
WHERE boss_id = 'Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss'
  AND pool_group = 'independent' AND item_id = 'The Eternal Struggle';
