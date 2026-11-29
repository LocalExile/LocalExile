-- The ring has one EmbraceBuffOnKill unique modifier (client Mods family 6259).
-- Its ordinary unique generator gives the ten variants equal weights.
INSERT OR IGNORE INTO unique_item_variants (name, base_type, variant, variant_base_type, weight) VALUES
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Kaom', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Utula', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Akoya', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Kahuturoa', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Rakiata', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Ikiaho', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Ahuana', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Tawhanuku', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Maata', NULL, 1),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Kiloava', NULL, 1);

INSERT OR IGNORE INTO unique_item_variant_mods (name, base_type, variant, ord, mod) VALUES
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Kaom', 0, 'NgamahusEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Utula', 0, 'KitavasEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Akoya', 0, 'TukohamasEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Kahuturoa', 0, 'RongokuraisEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Rakiata', 0, 'TasaliosEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Ikiaho', 0, 'ArohonguisEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Ahuana', 0, 'RamakosEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Tawhanuku', 0, 'HinekorasEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Maata', 0, 'TawhoasEmbraceOnKillUnique__1'),
('Honoured Alliance', 'Metadata/Items/Rings/Ring2', 'Kiloava', 0, 'ValakosEmbraceOnKillUnique__1');
