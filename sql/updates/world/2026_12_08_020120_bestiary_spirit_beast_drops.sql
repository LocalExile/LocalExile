-- The four Spirit Beasts (the Blood Altar's portal recipes) each drop one of their four uniques: rows without a chance
-- form the boss's unique pool, of which BossDrops picks one per kill. Fenumus has a second variety in his arena.
INSERT OR IGNORE INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes) VALUES
('Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBoss', 'Farrul''s Fur', 'unique', NULL, 'unknown', 'poewiki Farrul, First of the Plains', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBoss', 'Farrul''s Pounce', 'unique', NULL, 'unknown', 'poewiki Farrul, First of the Plains', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBoss', 'Farrul''s Chase', 'unique', NULL, 'unknown', 'poewiki Farrul, First of the Plains', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBoss', 'Farrul''s Bite', 'unique', NULL, 'unknown', 'poewiki Farrul, First of the Plains', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBoss', 'Saqawal''s Flock', 'unique', NULL, 'unknown', 'poewiki Saqawal, First of the Sky', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBoss', 'Saqawal''s Talons', 'unique', NULL, 'unknown', 'poewiki Saqawal, First of the Sky', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBoss', 'Saqawal''s Nest', 'unique', NULL, 'unknown', 'poewiki Saqawal, First of the Sky', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBoss', 'Saqawal''s Winds', 'unique', NULL, 'unknown', 'poewiki Saqawal, First of the Sky', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBoss', 'Fenumus'' Toxins', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBoss', 'Fenumus'' Weave', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBoss', 'Fenumus'' Shroud', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBoss', 'Fenumus'' Spinnerets', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMine', 'Fenumus'' Toxins', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMine', 'Fenumus'' Weave', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMine', 'Fenumus'' Shroud', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMine', 'Fenumus'' Spinnerets', 'unique', NULL, 'unknown', 'poewiki Fenumus, First of the Night', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss', 'Craiceann''s Carapace', 'unique', NULL, 'unknown', 'poewiki Craiceann, First of the Deep', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss', 'Craiceann''s Chitin', 'unique', NULL, 'unknown', 'poewiki Craiceann, First of the Deep', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss', 'Craiceann''s Pincers', 'unique', NULL, 'unknown', 'poewiki Craiceann, First of the Deep', 'one of four, no chance published'),
('Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss', 'Craiceann''s Tracks', 'unique', NULL, 'unknown', 'poewiki Craiceann, First of the Deep', 'one of four, no chance published');

-- They drop only from their Spirit Beast, never from the ordinary unique pool.
UPDATE unique_items SET encounter_only = 1
WHERE encounter_only = 0
  AND name IN (SELECT item_id FROM drop_boss_items WHERE item_kind = 'unique' AND boss_id LIKE 'Metadata/Monsters/LeagueBestiary/%SpiritBoss%');
