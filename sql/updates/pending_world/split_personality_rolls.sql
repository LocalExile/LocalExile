-- Split Personality retains the path-effect modifier and draws two distinct Mods rows (23115-23123).
DELETE FROM unique_item_mods
WHERE name = 'Split Personality' AND base_type = 'Metadata/Items/Jewels/JewelStr'
  AND implicit = 0 AND mod = 'AccuracyPerPointToClassStartUnique__1';

INSERT INTO unique_item_roll_groups (name, base_type, grp, count)
VALUES ('Split Personality', 'Metadata/Items/Jewels/JewelStr', 0, 2);

WITH options(ord, mod) AS (VALUES
    (0, 'StrengthPerPointToClassStartUnique__1'),
    (1, 'DexterityPerPointToClassStartUnique__1'),
    (2, 'IntelligencePerPointToClassStartUnique__1'),
    (3, 'LifePerPointToClassStartUnique__1_'),
    (4, 'ManaPerPointToClassStartUnique__1'),
    (5, 'EnergyShieldPerPointToClassStartUnique__1'),
    (6, 'ArmourPerPointToClassStartUnique__1'),
    (7, 'EvasionPerPointToClassStartUnique__1'),
    (8, 'AccuracyPerPointToClassStartUnique__1')
)
INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod)
SELECT 'Split Personality', 'Metadata/Items/Jewels/JewelStr', 0, ord, mod FROM options;
