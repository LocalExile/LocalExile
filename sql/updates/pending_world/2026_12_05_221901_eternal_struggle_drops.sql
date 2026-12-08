-- The dominant side is set by the encounter. A 5% base chance is an estimate from invitation drop observations.
UPDATE unique_items SET encounter_only = 1 WHERE name = 'The Eternal Struggle';

INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes) VALUES
('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'The Eternal Struggle', 'unique', 0.05, 'estimated', 'PoE Wiki: The Black Star', 'Searing Exarch dominant'),
('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'The Eternal Struggle', 'unique', 0.05, 'estimated', 'PoE Wiki: The Infinite Hunger', 'Eater of Worlds dominant');
