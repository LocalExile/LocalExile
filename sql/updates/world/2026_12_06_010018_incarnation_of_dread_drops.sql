-- The Incarnation of Dread's drops as poewiki lists them: one guaranteed unique by its shares (AtlasBosses.Drops picks it
-- from the rows noted "guaranteed unique"), Bound By Destiny, Congregation Support, Orb of Unravelling and one
-- guaranteed Astrolabe (ItemDrops.BossDrops picks one of the "other" rows); the uber adds the Reverent Reliquary Key.
-- The uber's Mantle of Dreams is not in the 3.29 client (no unique of that name), so its pool is the other four; the
-- Memory Strand items are AtlasBosses.Drops' (the kill's equipment). Replaces the unpublished pool rows and the
-- estimated Orb of Conflict, which poewiki does not list.
DELETE FROM drop_boss_items WHERE boss_id IN ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Monsters/AtlasMemory/BenevolenceBossUBER');
INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes) VALUES
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Bonemeld', 'unique', 0.55, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'The Dark Monarch', 'unique', 0.35, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Seven Teachings', 'unique', 0.08, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Wine of the Prophet', 'unique', 0.02, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Bound By Destiny', 'unique', 0.1, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'additional unique'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Gems/SupportGemCongregation', 'gem', 0.05, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'Congregation Support (no share on poewiki: Greater Devours from Fear)'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/CurrencyRemoveZanaInfluence', 'currency', 0.33, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'Orb of Unravelling'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeGeneric', 'other', 0.33, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: Templar 33%'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeHarvest', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeAbyss', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeBreach', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeRitual', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeBlight', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeUltimatum', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeDelirium', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeLegion', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeExpedition', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/AstrolabeSettlers', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'The Hallowed Monarch', 'unique', 0.54, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Whispers of Infinity', 'unique', 0.3, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Wellwater Phylactery', 'unique', 0.14, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'The Golden Charlatan', 'unique', 0.02, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed unique: share of the one unique the kill drops'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Bound By Destiny', 'unique', 0.1, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'additional unique'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Gems/SupportGemCongregation', 'gem', 0.05, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'Congregation Support (no share on poewiki: Greater Devours from Fear)'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/CurrencyRemoveZanaInfluence', 'currency', 0.33, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'Orb of Unravelling'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeGeneric', 'other', 0.33, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: Templar 33%'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeHarvest', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeAbyss', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeBreach', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeRitual', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeBlight', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeUltimatum', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeDelirium', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeLegion', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeExpedition', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/AstrolabeSettlers', 'other', 0.067, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'guaranteed Astrolabe: another type'),
('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/MapFragments/UberBenevolenceVaultKey', 'currency', 0.01, 'estimated', 'poewiki Incarnation of Dread drops (3.26)', 'Reverent Reliquary Key (~1%)');

-- The boss-exclusive uniques of its pool stay out of the general drop pool (the others already are).
UPDATE unique_items
SET encounter_only = 1
WHERE name IN (
    'Seven Teachings',
    'The Golden Charlatan',
    'Wellwater Phylactery'
);
