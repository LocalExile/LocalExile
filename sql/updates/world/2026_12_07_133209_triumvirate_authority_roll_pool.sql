-- Configure Triumvirate Authority's native 13-modifier random Vaal support pool (3 distinct mods rolled per drop).
DELETE FROM unique_item_mods
WHERE name = 'Triumvirate Authority'
  AND base_type = 'Metadata/Items/Rings/Ring15'
  AND mod = 'LocalVaalAuraEffectUnique__1';

DELETE FROM unique_item_roll_options
WHERE name = 'Triumvirate Authority'
  AND base_type = 'Metadata/Items/Rings/Ring15';

DELETE FROM unique_item_roll_groups
WHERE name = 'Triumvirate Authority'
  AND base_type = 'Metadata/Items/Rings/Ring15';

INSERT INTO unique_item_roll_groups (name, base_type, grp, count) VALUES
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 3);

INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod, weight) VALUES
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 0, 'LocalVaalDamageUnique__1_', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 1, 'LocalVaalSoulRequirementUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 2, 'LocalVaalUsesToStoreUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 3, 'LocalVaalIgnoreMonsterResistancesUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 4, 'LocalVaalIgnoreMonsterPhysicalReductionUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 5, 'LocalVaalElusiveOnUseUnique__1_', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 6, 'LocalVaalTailwindIfUsedRecentlyUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 7, 'LocalVaalAreaOfEffectUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 8, 'LocalVaalProjectileSpeedUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 9, 'LocalVaalSkillEffectDurationUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 10, 'LocalVaalSoulGainPreventionUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 11, 'LocalVaalLuckyDamageUnique__1', 1000),
('Triumvirate Authority', 'Metadata/Items/Rings/Ring15', 0, 12, 'LocalVaalAuraEffectUnique__1', 1000);
