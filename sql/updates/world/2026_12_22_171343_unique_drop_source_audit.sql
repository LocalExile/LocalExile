-- Unique drop-pool audit (2026-12-19, 3.29.3): move restricted/legacy/drop-disabled
-- items out of the global unique pool and attach the substantiated 3.29 sources.
-- No global unique_weight_overrides / unique_weights values are changed.
--
-- 3.29.3 substantiated source moves in this file:
--   * Corrupt-only unique jewels (3.20.0 Vaal Orb corruption outcomes; kept in VaalCorruption pool) and the
--     two Vaal upgrade results (Blood of Corruption, Malachai's Vision; UniqueTransforms).
--   * Harvest T4 seed boss exclusives: Bear's Girdle / Ersi, Plume of Pursuit / Janaar, The Felbog Fang /
--     Namharim (poewiki/poedb Harvest T4 uniques).
--   * Twilight Temple guaranteed uniques: Invictus Solaris / Helial, Vix Lunaris / Selenia (poewiki).
--   * Gorgon's Gaze: Talin, Faithbreaker in Pillars of Arun (poewiki/PoEDB; exact rate unpublished).
--   * Grand Heist Curio Display (Font of Thunder, existing heist_curio_rewards row) and Kingsmarch shipping
--     Port Quota rows (Tawhoa's Felling, Kaom's Command; poewiki/Kingsmarch, 3.25/3.28 shipping).
--
-- All LocalExile custom policies are NOT in stock world.db. They live in the opt-in LocalExile-Mods
-- `legacydrops` mod (runtime drop-pool overlays and GameEvents hooks), so a stock server stays 3.29-only:
--   * Atziri's Mirror (retired in 3.17.0) enabled on Uber Atziri at half Atziri's Reflection weight;
--   * legacy/drop-disabled items assigned to bosses/content, Delve Primordial jewels mapped to Aul, Mirage
--     Coin of Restoration substitutes mapped to Ridan/Saresh, shipping assignments for Honoured Alliance /
--     Warrior's Tale / Serle's Masterwork, Rotting Legion on Blighted/Blight-ravaged chests, and the
--     Armourer's Scrap / Blacksmith's Whetstone half-weight balance change.
-- The item names remain encounter_only in section 1 either way.

-- 1. Remove every non-core audited item from the global unique pool.
-- 79 rows
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Ancient Waystones', 'Atziri''s Mirror', 'Atziri''s Reign', 'Bear''s Girdle', 'Bisco''s Collar', 'Blood Sacrifice', 'Blood of Corruption', 'Bloodboil');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Brittle Barrier', 'Broadstroke', 'Brute Force Solution', 'Careful Planning', 'Chill of Corruption', 'Combustibles', 'Corrupted Energy', 'Divide and Conquer');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Efficient Training', 'El''Abin''s Visage', 'Endless Misery', 'Energised Armour', 'Energy From Within', 'Fertile Mind', 'Fevered Mind', 'Fleshrender');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Fluid Motion', 'Font of Thunder', 'Fortress Covenant', 'Fragility', 'From Dust', 'Gorgon''s Gaze', 'Hair Trigger', 'Healthy Mind');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Hidden Potential', 'Honoured Alliance', 'Hotfooted', 'Hungry Abyss', 'Inertia', 'Invictus Solaris', 'Iron Heart', 'Kaom''s Command');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Khatal''s Geyser', 'Khatal''s Weeping', 'Malachai''s Vision', 'Martial Artistry', 'Mutated Growth', 'Pacifism', 'Plume of Pursuit', 'Powerlessness');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Primordial Eminence', 'Primordial Harmony', 'Primordial Might', 'Quickening Covenant', 'Rain of Splinters', 'Rotting Legion', 'Sacrificial Harvest', 'Self-Flagellation');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('Serle''s Masterwork', 'Skysunder', 'Solerai''s Radiance', 'Spine of the First Claimant', 'Spirited Response', 'Tawhoa''s Felling', 'The Ascetic', 'The Bane of Hope');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('The Desecrated Chalice', 'The Felbog Fang', 'The Flame of Hope', 'The Geomantic Gyre', 'The Golden Rule', 'The Peregrine', 'The Redblade', 'The Sacred Chalice');
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN ('To Dust', 'Unstable Payload', 'Vaal Sentencing', 'Vix Lunaris', 'Warrior''s Tale', 'Weight of Sin', 'Worldcarver');

-- 2. Twilight Temple bosses: guaranteed drops (PoEDB/poewiki: always drop).
INSERT OR IGNORE INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES ('Metadata/Monsters/LunarisSolaris/SolarisUniqueMap', 'guaranteed_unique', 'Invictus Solaris', 'unique', 100.0, 1, 1, 0, 1, 'estimated', 'PoEDB/poewiki The Twilight Temple: Helial, the Day Unending always drops Invictus Solaris (MapWorldsMoonTempleUnique)', 'Always drops (100%).');
INSERT OR IGNORE INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES ('Metadata/Monsters/LunarisSolaris/LunarisUniqueMap', 'guaranteed_unique', 'Vix Lunaris', 'unique', 100.0, 1, 1, 0, 1, 'estimated', 'PoEDB/poewiki The Twilight Temple: Selenia, the Endless Night always drops Vix Lunaris (MapWorldsMoonTempleUnique)', 'Always drops (100%).');

-- 3. Harvest T4 seed bosses: exclusive uniques rolled once through EncounterJewels (drop_boss_items chance rows;
-- KillRewards skips BossDrops for these bosses because HarvestLifeforce rolls the Sacred Blossom separately).
INSERT OR IGNORE INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES ('Metadata/Monsters/LeagueHarvest/Red/HarvestBearBoss', 'Bear''s Girdle', 'unique', 0.00315, 'estimated', 'PoEDB/poewiki Ersi, Mother of Thorns unique tab, no retail rate: server policy chance = unchanged global weight / 100', 'Harvest T4 boss exclusive, rolled by ItemDrops.EncounterJewels', 1);
INSERT OR IGNORE INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES ('Metadata/Monsters/LeagueHarvest/Blue/HarvestBirdBoss', 'Plume of Pursuit', 'unique', 0.00315, 'estimated', 'PoEDB/poewiki Janaar, the Omen unique tab, no retail rate: server policy chance = unchanged global weight / 100', 'Harvest T4 boss exclusive, rolled by ItemDrops.EncounterJewels', 1);
INSERT OR IGNORE INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES ('Metadata/Monsters/LeagueHarvest/Green/HarvestCatBoss', 'The Felbog Fang', 'unique', 0.00315, 'estimated', 'PoEDB/poewiki Namharim, Born of Night unique tab, no retail rate: server policy chance = unchanged global weight / 100', 'Harvest T4 boss exclusive, rolled by ItemDrops.EncounterJewels', 1);
-- Remove the legacy T4 drop_boss_pools Sacred Blossom rows so the Sacred Blossom rolls once through its
-- drop_boss_items row in HarvestLifeforce (KillRewards already skips BossDrops for LeagueHarvest bosses).
DELETE FROM drop_boss_pools WHERE item_id = 'Metadata/Items/MapFragments/CurrencyHarvestBossKey' AND boss_id IN ('Metadata/Monsters/LeagueHarvest/Blue/HarvestBirdBoss', 'Metadata/Monsters/LeagueHarvest/Green/HarvestCatBoss', 'Metadata/Monsters/LeagueHarvest/Red/HarvestBearBoss');

-- 4. Restricted boss drop: Gorgon's Gaze on Talin, Faithbreaker in Pillars of Arun.
INSERT OR IGNORE INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES ('Metadata/Monsters/Statue/StatueChurchMapBossVastiri', 'independent', 'Gorgon''s Gaze', 'unique', 0.000605, 1, 1, 0, 1, 'estimated', 'poewiki Gorgon''s Gaze: drops from Talin, Faithbreaker in Pillars of Arun, no retail rate: server policy chance = unchanged global weight / 100', 'Talin, Faithbreaker (Metadata/Monsters/Statue/StatueChurchMapBossVastiri) in Pillars of Arun (MapWorldsDunesUnique)');

-- 5. Kingsmarch shipping special rewards (VillageShippingService.AddSpecialShippingRewards).
INSERT OR IGNORE INTO drop_reward_pools (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, notes, confidence, entry_kind) VALUES ('settlers_shipping_special_uniques', 'Tawhoa''s Felling', 0.315, 61, 1, 1, 1, 'poewiki Tawhoa''s Felling / Kingsmarch: Port Quota completion reward to Ngakanu or Te Onui at level 61+, weight unchanged global value used as percent chance', 'ports=NgakanuIsland,TeOnui' || char(59) || 'quota=1', 'estimated', 'unique');
INSERT OR IGNORE INTO drop_reward_pools (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, notes, confidence, entry_kind) VALUES ('settlers_shipping_special_uniques', 'Kaom''s Command', 0.0605, 52, 1, 1, 1, 'poewiki Kaom''s Command / Kingsmarch: Port Quota completion reward to Ngakanu or Te Onui at level 52+, weight unchanged global value used as percent chance', 'ports=NgakanuIsland,TeOnui' || char(59) || 'quota=1', 'estimated', 'unique');
