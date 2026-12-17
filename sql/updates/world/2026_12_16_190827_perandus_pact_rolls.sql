-- The Perandus Pact draws one radius bonus from the same 13 Mods rows as The Light of Meaning.
DELETE FROM unique_item_mods
WHERE name = 'The Perandus Pact' AND base_type = 'Metadata/Items/Jewels/JewelPrismatic'
  AND implicit = 0 AND mod = 'UniqueJewelNodeIncreasedLifeUnique__1';

INSERT OR IGNORE INTO unique_item_roll_groups (name, base_type, grp, count)
VALUES ('The Perandus Pact', 'Metadata/Items/Jewels/JewelPrismatic', 0, 1);

WITH options(ord, mod) AS (VALUES
    (0, 'UniqueJewelNodeIncreasedLifeUnique__1'),
    (1, 'UniqueJewelNodeIncreasedManaUnique__1'),
    (2, 'UniqueJewelNodeCriticalStrikeChanceUnique__1'),
    (3, 'UniqueJewelNodeAllAttributesUnique__1'),
    (4, 'UniqueJewelNodeChaosResistUnique__1'),
    (5, 'UniqueJewelNodePhysicalDamageUnique__1'),
    (6, 'UniqueJewelNodeFireDamageUnique__1'),
    (7, 'UniqueJewelNodeColdDamageUnique__1'),
    (8, 'UniqueJewelNodeLightningDamageUnique__1'),
    (9, 'UniqueJewelNodeChaosDamageUnique__1'),
    (10, 'UniqueJewelNodeArmourUnique__1'),
    (11, 'UniqueJewelNodeEvasionUnique__1'),
    (12, 'UniqueJewelNodeEnergyShieldUnique__1')
)
INSERT OR IGNORE INTO unique_item_roll_options (name, base_type, grp, ord, mod)
SELECT 'The Perandus Pact', 'Metadata/Items/Jewels/JewelPrismatic', 0, ord, mod FROM options;
