-- The Incarnations of Fear and Dread (normal and Uber) drop from their drop_boss_items rows, which main added with
-- AtlasBosses.Drops: that handler picks the guaranteed unique from the shares and rolls the chance uniques, and
-- ItemDrops.BossDrops rolls the Astrolabe, currency, gem and key rows. The drop_boss_pools rows the loot parity work
-- added for these bosses list the same items and shares; with both, every kill would drop two uniques.

DELETE FROM drop_boss_pools WHERE boss_id IN (
    'Metadata/Monsters/AtlasMemory/AngerBoss',
    'Metadata/Monsters/AtlasMemory/AngerBossUBER',
    'Metadata/Monsters/AtlasMemory/BenevolenceBoss',
    'Metadata/Monsters/AtlasMemory/BenevolenceBossUBER'
);
