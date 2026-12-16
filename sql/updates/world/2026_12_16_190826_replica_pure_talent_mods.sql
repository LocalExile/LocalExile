-- Replica Pure Talent's seven fixed class-start mods and its native one-jewel limit.
UPDATE unique_items SET jewel_limit = 1
WHERE name = 'Replica Pure Talent' AND base_type = 'Metadata/Items/Jewels/JewelDex';

INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod) VALUES
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 0, 'StarterPassiveJewelUnique__8'),
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 1, 'StarterPassiveJewelUnique__9_'),
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 2, 'StarterPassiveJewelUnique__10__'),
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 3, 'StarterPassiveJewelUnique__11__'),
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 4, 'StarterPassiveJewelUnique__12__'),
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 5, 'StarterPassiveJewelUnique__13'),
('Replica Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 6, 'StarterPassiveJewelUnique__14_');
