-- Ensure all Legion timeless jewels list their alternate-tree mod in unique_item_mods.
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod)
VALUES ('Glorious Vanity', 'Metadata/Items/Jewels/JewelTimeless', 0, 0, 'UniqueJewelAlternateTreeInRadiusVaal');
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod)
VALUES ('Lethal Pride', 'Metadata/Items/Jewels/JewelTimeless', 0, 0, 'UniqueJewelAlternateTreeInRadiusKarui');
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod)
VALUES ('Militant Faith', 'Metadata/Items/Jewels/JewelTimeless', 0, 1, 'UniqueJewelAlternateTreeInRadiusTemplar');
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod)
VALUES ('Elegant Hubris', 'Metadata/Items/Jewels/JewelTimeless', 0, 0, 'UniqueJewelAlternateTreeInRadiusEternal');
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod)
VALUES ('Heroic Tragedy', 'Metadata/Items/Jewels/JewelTimeless', 0, 0, 'UniqueJewelAlternateTreeInRadiusKalguur');
