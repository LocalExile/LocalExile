-- Mark Uber Incarnation of Fear boss-exclusive uniques as encounter_only so they never leak into the core drop pool.
UPDATE unique_items
SET encounter_only = 1
WHERE name IN (
    'The Caged Mammoth',
    'Wing of the Wyvern',
    'Woespike'
);

-- The Incarnation of Fear's drops as poewiki lists them for 3.26: one guaranteed unique by its shares (AtlasBosses.Drops
-- picks it from the rows noted "guaranteed unique"), Bound By Destiny, Greater Devour, Orb of Intention and one
-- guaranteed Astrolabe (ItemDrops.BossDrops picks one of the "other" rows); the uber adds the Traumatic Reliquary Key.
DELETE FROM drop_boss_items WHERE boss_id IN ('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Monsters/AtlasMemory/AngerBossUBER');
INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes) VALUES
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Servant of Decay', 'unique', 0.5, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'The Unseen Hue', 'unique', 0.37, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Enmity''s Embrace', 'unique', 0.11, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Starcaller', 'unique', 0.02, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Bound By Destiny', 'unique', 0.1, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'additional unique'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Gems/SupportGemGreaterDevour', 'gem', 0.05, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'Greater Devour Support'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/CurrencyMoreZanaInfluencedItems', 'currency', 0.5, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'Orb of Intention'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeGeneric', 'other', 0.33, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: Templar 33%'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeHarvest', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeAbyss', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeBreach', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeRitual', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeBlight', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeUltimatum', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeDelirium', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeLegion', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeExpedition', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/AstrolabeSettlers', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'The Caged Mammoth', 'unique', 0.6, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Coiling Whisper', 'unique', 0.36, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Wing of the Wyvern', 'unique', 0.02, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Woespike', 'unique', 0.02, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Bound By Destiny', 'unique', 0.1, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'additional unique'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Gems/SupportGemGreaterDevour', 'gem', 0.05, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'Greater Devour Support'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/CurrencyMoreZanaInfluencedItems', 'currency', 0.5, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'Orb of Intention'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeGeneric', 'other', 0.33, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: Templar 33%'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeHarvest', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeAbyss', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeBreach', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeRitual', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeBlight', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeUltimatum', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeDelirium', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeLegion', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeExpedition', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/AstrolabeSettlers', 'other', 0.067, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/MapFragments/UberIgnoranceVaultKey', 'currency', 0.01, 'estimated', 'poewiki Incarnation of Fear drops (3.26)', 'Traumatic Reliquary Key (~1%)');
