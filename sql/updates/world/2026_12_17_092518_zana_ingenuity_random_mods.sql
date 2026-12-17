-- Zana's Ingenuity keeps +(-15-15)% to all Elemental Resistances and rolls one speed line, one Life, Energy Shield
-- or Mana line, and two different lines of its other 13 (Path of Building src/Data/Uniques/ring.lua: {group:1},
-- {group:2} and {group:3,4}; poedb). Attack Speed and the charge line were fixed rows until now.
DELETE FROM unique_item_mods
WHERE name = 'Zana''s Ingenuity' AND base_type = 'Metadata/Items/Rings/Ring8'
  AND implicit = 0 AND mod IN ('IncreasedAttackSpeedUnique__9', 'UniqueYourChargesCannotBeStolen__1');

INSERT OR IGNORE INTO unique_item_roll_groups (name, base_type, grp, count) VALUES
    ('Zana''s Ingenuity', 'Metadata/Items/Rings/Ring8', 0, 1),
    ('Zana''s Ingenuity', 'Metadata/Items/Rings/Ring8', 1, 1),
    ('Zana''s Ingenuity', 'Metadata/Items/Rings/Ring8', 2, 2);

WITH options(grp, ord, mod) AS (VALUES
    (0, 0, 'IncreasedAttackSpeedUnique__9'),
    (0, 1, 'IncreasedCastSpeedUnique__27'),
    (1, 0, 'MaximumLifeUnique__27'),
    (1, 1, 'IncreasedEnergyShieldPercentUnique__6'),
    (1, 2, 'MaximumManaUnique__10'),
    (2, 0, 'DamageCannotBeReflectedUnique__2'),
    (2, 1, 'UniqueReducedExtraDamageFromCrits__1'),
    (2, 2, 'UniqueYourSpellsCannotBeSuppressed__1'),
    (2, 3, 'UniqueElementalResistancesCannotBePenetrated__1'),
    (2, 4, 'UniqueYourChargesCannotBeStolen__1'),
    (2, 5, 'UniqueUnaffectedByBurningGround__1'),
    (2, 6, 'UniqueUnaffectedByShockedGround__1'),
    (2, 7, 'UniqueUnaffectedByDesecratedGround__1'),
    (2, 8, 'UniqueUnaffectedByChilledGround__1'),
    (2, 9, 'UniqueEnemiesCantLifeLeech__1'),
    (2, 10, 'ReducedCurseEffectUnique__2'),
    (2, 11, 'UniqueYourAttacksCannotBeBlocked__1'),
    (2, 12, 'UniqueAvoidChainingProjectiles__1')
)
INSERT OR IGNORE INTO unique_item_roll_options (name, base_type, grp, ord, mod)
SELECT 'Zana''s Ingenuity', 'Metadata/Items/Rings/Ring8', grp, ord, mod FROM options;
