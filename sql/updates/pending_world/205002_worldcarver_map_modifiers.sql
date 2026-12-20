WITH modifiers(offset, mod) AS (VALUES
    (0, 'AttackSpeedPerMapModUnique__1'),
    (1, 'AttackDamagePerMapModUnique__1')
), position(ord) AS (
    SELECT COALESCE(MAX(ord), -1) + 1
    FROM unique_item_mods
    WHERE name = 'Worldcarver' AND base_type = 'Metadata/Items/Armours/Gloves/GlovesStrDex8' AND implicit = 0
)
INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT 'Worldcarver', 'Metadata/Items/Armours/Gloves/GlovesStrDex8', 0, ord + offset, mod
FROM modifiers CROSS JOIN position;
