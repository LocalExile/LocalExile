-- Unique-jewel catalogue consistency fixes.

-- Client UniqueJewelLimits limits for the three Dream jewels (the radius catalogue had 0).
UPDATE radius_jewels SET jewel_limit = 1
WHERE kind = 'radius' AND name IN ('The Blue Dream', 'The Green Dream', 'The Red Dream');

-- The nine conversion jewels are corrupted in unique_items/PoB; align the radius catalogue copies.
UPDATE radius_jewels SET corrupted = 1
WHERE kind = 'radius' AND name IN (
  'Brute Force Solution', 'Careful Planning', 'Efficient Training',
  'Energised Armour', 'Energy From Within', 'Fertile Mind', 'Fluid Motion',
  'Healthy Mind', 'Inertia');

-- Both StrengthUniqueJewel34 and StrengthUniqueJewel37 grant the same +(16-24) Strength; keep each item on one row.
UPDATE unique_item_mods SET mod = 'StrengthUniqueJewel34'
WHERE name = 'Efficient Training' AND base_type = 'Metadata/Items/Jewels/JewelStr'
  AND mod = 'StrengthUniqueJewel37';
UPDATE unique_item_mods SET mod = 'StrengthUniqueJewel37'
WHERE name = 'Inertia' AND base_type = 'Metadata/Items/Jewels/JewelStr'
  AND mod = 'StrengthUniqueJewel34';

-- Normal The Vigil generation omitted the global Armour% modifier the radius catalogue carries.
INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT 'The Vigil', 'Metadata/Items/Jewels/JewelStr', 0,
       COALESCE((SELECT MAX(ord) + 1 FROM unique_item_mods m
                 WHERE m.name = 'The Vigil'
                   AND m.base_type = 'Metadata/Items/Jewels/JewelStr'
                   AND m.implicit = 0), 0),
       'IncreasedPhysicalDamageReductionRatingPercentUnique__1'
WHERE NOT EXISTS (
    SELECT 1 FROM unique_item_mods m
    WHERE m.name = 'The Vigil'
      AND m.base_type = 'Metadata/Items/Jewels/JewelStr'
      AND m.mod = 'IncreasedPhysicalDamageReductionRatingPercentUnique__1');

-- Might and Influence (3.11+): fixed 10-15% increased Attack Damage plus two randomly selected weapon-specific
-- threshold mods from the five-row pool. Old catalogues also carried a fixed Sword row and an Axe extra mod.
DELETE FROM unique_item_mods
WHERE name = 'Might and Influence' AND base_type = 'Metadata/Items/Jewels/JewelDex'
  AND mod = 'DualStrikeThresholdJewelSword_';
DELETE FROM radius_jewel_mods
WHERE name = 'Might and Influence' AND base = 'Viridian Jewel' AND mod = 'DualStrikeThresholdJewelAxe';
INSERT OR IGNORE INTO unique_item_roll_groups (name, base_type, grp, count)
VALUES ('Might and Influence', 'Metadata/Items/Jewels/JewelDex', 0, 2);
INSERT OR IGNORE INTO unique_item_roll_options (name, base_type, grp, ord, mod) VALUES
('Might and Influence', 'Metadata/Items/Jewels/JewelDex', 0, 0, 'DualStrikeThresholdJewelAxe'),
('Might and Influence', 'Metadata/Items/Jewels/JewelDex', 0, 1, 'DualStrikeThresholdJewelClaw'),
('Might and Influence', 'Metadata/Items/Jewels/JewelDex', 0, 2, 'DualStrikeThresholdJewelDagger'),
('Might and Influence', 'Metadata/Items/Jewels/JewelDex', 0, 3, 'DualStrikeThresholdJewelMace'),
('Might and Influence', 'Metadata/Items/Jewels/JewelDex', 0, 4, 'DualStrikeThresholdJewelSword_');

-- The Anima Stone's unconditional +1 maximum golem, plus the 3-Primordial-items conditional +1 it already had.
INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT 'The Anima Stone', 'Metadata/Items/Jewels/JewelPrismatic', 0,
       COALESCE((SELECT MAX(ord) + 1 FROM unique_item_mods m
                 WHERE m.name = 'The Anima Stone'
                   AND m.base_type = 'Metadata/Items/Jewels/JewelPrismatic'
                   AND m.implicit = 0), 0),
       'MaximumGolemsUnique__2'
WHERE NOT EXISTS (
    SELECT 1 FROM unique_item_mods m
    WHERE m.name = 'The Anima Stone'
      AND m.base_type = 'Metadata/Items/Jewels/JewelPrismatic'
      AND m.mod = 'MaximumGolemsUnique__2');

-- Lord of Steel's three retail variants: Impale Chance (AoE + Reflect), Impale Effect (AoE + Use Speed), and
-- Overwhelm (Use Speed + Reflect). Each rolls one impale mod and two Call of Steel modifiers.
INSERT OR IGNORE INTO unique_item_variants (name, base_type, variant, variant_base_type, weight) VALUES
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Chance', NULL, 1),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Effect', NULL, 1),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Overwhelm', NULL, 1);

INSERT OR IGNORE INTO unique_item_variant_mods (name, base_type, variant, ord, mod) VALUES
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Chance', 0, 'ChanceToImpaleUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Chance', 1, 'CallOfSteelAreaOfEffectUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Chance', 2, 'CallOfSteelReflectDamageUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Effect', 0, 'ImpaleEffectUnique__2'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Effect', 1, 'CallOfSteelAreaOfEffectUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Impale Effect', 2, 'CallOfSteelUseSpeedUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Overwhelm', 0, 'ImpalePhysicalReductionPenaltyUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Overwhelm', 1, 'CallOfSteelUseSpeedUnique__1'),
('Lord of Steel', 'Metadata/Items/Jewels/JewelDex', 'Overwhelm', 2, 'CallOfSteelReflectDamageUnique__1');
