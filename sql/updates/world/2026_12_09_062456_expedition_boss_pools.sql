-- Complete Expedition boss unique pools (Starlight Chalice on Uhtred, Nightgrip on Medved and Vorana)
-- and reconcile Olroth's legacy unchanced drop_boss_items duplicates that drop_boss_pools supersedes.

INSERT OR REPLACE INTO drop_boss_pools
    (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
VALUES
    ('Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpedition', 'guaranteed_unique', 'Faithguard', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Uhtred helmet'),
    ('Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpedition', 'guaranteed_unique', 'Cadigan''s Authority', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Uhtred sceptre'),
    ('Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpedition', 'guaranteed_unique', 'Starlight Chalice', 'unique', 30.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Uhtred flask'),
    ('Metadata/Monsters/LeagueExpedition/ReaperBoss/ReaperBoss_', 'guaranteed_unique', 'Vorana''s March', 'unique', 45.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Vorana boots'),
    ('Metadata/Monsters/LeagueExpedition/ReaperBoss/ReaperBoss_', 'guaranteed_unique', 'Vorana''s Preparation', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Vorana flask'),
    ('Metadata/Monsters/LeagueExpedition/ReaperBoss/ReaperBoss_', 'guaranteed_unique', 'Nightgrip', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (Expedition exclusive); weight: server estimate (no retail source)', 'Expedition Runic gloves'),
    ('Metadata/Monsters/LeagueExpedition/Medved/MedvedBoss', 'guaranteed_unique', 'Cadigan''s Crown', 'unique', 45.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Medved helmet'),
    ('Metadata/Monsters/LeagueExpedition/Medved/MedvedBoss', 'guaranteed_unique', 'Medved''s Challenge', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (drop source); weight: server estimate (no retail source)', 'Medved flask'),
    ('Metadata/Monsters/LeagueExpedition/Medved/MedvedBoss', 'guaranteed_unique', 'Nightgrip', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'poewiki 3.29 (Expedition exclusive); weight: server estimate (no retail source)', 'Expedition Runic gloves');

DELETE FROM drop_boss_items
WHERE boss_id = 'Metadata/Monsters/LeagueExpedition/Olroth/Olroth'
  AND item_kind = 'unique'
  AND chance IS NULL;
