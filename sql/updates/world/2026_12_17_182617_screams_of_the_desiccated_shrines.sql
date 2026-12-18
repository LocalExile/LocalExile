-- Screams of the Desiccated (Belt3) rolls one of 13 shrine modifiers, or (about 6.5%, poewiki) one offensive and one
-- defensive shrine. The shrines are equally weighted: poewiki's probabilities are approximate, not official weights.
-- Path of Building belt.lua lists the modifiers.
ALTER TABLE unique_item_roll_groups ADD COLUMN variant TEXT;

DELETE FROM unique_item_mods
WHERE name = 'Screams of the Desiccated' AND base_type = 'Metadata/Items/Belts/Belt3' AND implicit = 0
  AND mod = 'SoulcordAccelerationShrineUnique__1';

INSERT INTO unique_item_variants (name, base_type, variant, variant_base_type, weight) VALUES
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 'One shrine', NULL, 935),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 'Two shrines', NULL, 65);

INSERT INTO unique_item_roll_groups (name, base_type, grp, count, section, variant) VALUES
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 1, 5, 'One shrine'),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 1, 5, 'Two shrines'),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 2, 1, 5, 'Two shrines');

INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod, weight) VALUES
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 0, 'SoulcordAccelerationShrineUnique__1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 1, 'SoulcordBrutalShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 2, 'SoulcordDiamondShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 3, 'SoulcordEchoingShrineUnique__1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 4, 'SoulcordGloomShrineUnique__1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 5, 'SoulcordResonatingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 6, 'SoulcordChillingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 7, 'SoulcordShockingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 8, 'SoulcordSkeletonShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 9, 'SoulcordImpenetrableShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 10, 'SoulcordMassiveShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 11, 'SoulcordReplenishingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 0, 12, 'SoulcordResistanceShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 0, 'SoulcordAccelerationShrineUnique__1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 1, 'SoulcordBrutalShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 2, 'SoulcordDiamondShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 3, 'SoulcordEchoingShrineUnique__1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 4, 'SoulcordGloomShrineUnique__1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 5, 'SoulcordResonatingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 6, 'SoulcordChillingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 7, 'SoulcordShockingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 1, 8, 'SoulcordSkeletonShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 2, 0, 'SoulcordImpenetrableShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 2, 1, 'SoulcordMassiveShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 2, 2, 'SoulcordReplenishingShrineUnique_1', 1000),
('Screams of the Desiccated', 'Metadata/Items/Belts/Belt3', 2, 3, 'SoulcordResistanceShrineUnique_1', 1000);
