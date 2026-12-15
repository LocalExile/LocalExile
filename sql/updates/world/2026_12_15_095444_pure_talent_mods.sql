-- Pure Talent's seven fixed class-start mods and its native one-jewel limit.
UPDATE unique_items SET jewel_limit = 1
WHERE name = 'Pure Talent' AND base_type = 'Metadata/Items/Jewels/JewelDex';

INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod) VALUES
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 0, 'StarterPassiveTreeJewelUnique__7'),
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 1, 'StarterPassiveTreeJewelUnique__1_'),
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 2, 'StarterPassiveTreeJewelUnique__2'),
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 3, 'StarterPassiveTreeJewelUnique__3'),
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 4, 'StarterPassiveTreeJewelUnique__4'),
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 5, 'StarterPassiveTreeJewelUnique__5'),
('Pure Talent', 'Metadata/Items/Jewels/JewelDex', 0, 6, 'StarterPassiveTreeJewelUnique__6');
