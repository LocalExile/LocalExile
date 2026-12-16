UPDATE drop_currency_sources SET enabled = 0
WHERE currency_id = 'Metadata/Items/Currency/ReflectiveMist'
  AND source_kind = 'core' AND source_id = 'GlobalRare';

UPDATE drop_boss_pools SET pool_group = 'optional_fragment'
WHERE boss_id = 'Metadata/Monsters/Atziri/Atziri' AND pool_group = 'independent'
  AND item_id IN ('Metadata/Items/MapFragments/CurrencyVaalFragment2_1', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_2',
                  'Metadata/Items/MapFragments/CurrencyVaalFragment2_3', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_4');

UPDATE drop_boss_items SET enabled = 0
WHERE boss_id IN ('Metadata/Monsters/MavenBoss/TheMaven', 'Metadata/Monsters/MavenBoss/MavenBrainBoss')
  AND item_id = 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod';

UPDATE drop_currency_sources SET enabled = 0
WHERE currency_id = 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod'
  AND source_kind = 'boss' AND source_id = 'Maven';

UPDATE drop_boss_pools SET enabled = 1
WHERE pool_group = 'independent' AND (boss_id, item_id) IN (VALUES
 ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Forbidden Flame'),
 ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Forbidden Flesh'));

UPDATE drop_boss_pools SET pool_group = 'area_quantity'
WHERE pool_group = 'independent' AND (boss_id, item_id) IN (VALUES
 ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyEldritchEmber4'),
 ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyEldritchIchor4'));

INSERT OR IGNORE INTO drop_boss_pools
 (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
VALUES ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'independent', 'The Eternal Struggle',
        'unique', 0.05, 1, 1, 0, 1, 'estimated', 'https://www.poewiki.net/wiki/The_Infinite_Hunger',
        'Chance estimated from the base value for the same amulet from the Black Star');

DELETE FROM loot_constants WHERE key = 'legion.fragment.weight.mavenkeyfragment';

UPDATE loot_constants SET value = 6 WHERE key = 'maven.crescent_splinters.void5';
UPDATE loot_constants SET value = 3 WHERE key = 'maven.crescent_splinters.void_other';

UPDATE drop_reward_pools SET enabled = 0 WHERE pool_id = 'blight_chest_categories' AND entry_id = 'Fossils';

UPDATE drop_reward_pools SET enabled = 0
WHERE pool_id = 'ritual_omens' AND entry_id IN (
 'Metadata/Items/Currency/AncestralOmenOnCriticalLifeRecoupLife',
 'Metadata/Items/Currency/AncestralOmenOnDeathGemsGainExperience',
 'Metadata/Items/Currency/AncestralOmenOnDeathNearbyEnemiesMoreDamage',
 'Metadata/Items/Currency/AncestralOmenOnLevelingUpSpawnAccelerationShrine');
