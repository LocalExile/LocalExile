-- Keep the level 1 foil default. Boss drops supply their own item level.
INSERT INTO unique_items (name, base_type, item_level, corrupted, encounter_only, jewel_limit)
VALUES ('Impossible Escape', 'Metadata/Items/Jewels/JewelDex', 1, 1, 1, 1)
ON CONFLICT (name, base_type) DO NOTHING;

INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
VALUES ('Impossible Escape', 'Metadata/Items/Jewels/JewelDex', 0, 0, 'JewelUniqueAllocateDisconnectedPassivesAroundKeystone')
ON CONFLICT (name, base_type, implicit, ord) DO NOTHING;
