-- Remove duplicate Maven boss drop rows from TheMaven so only the final killable Nucleus
-- (MavenBrainBoss) rolls Maven's boss currency and unique pool once per encounter.
DELETE FROM drop_boss_items
WHERE boss_id = 'Metadata/Monsters/MavenBoss/TheMaven';
