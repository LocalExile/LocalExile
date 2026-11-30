ALTER TABLE unique_items ADD COLUMN roll_corrupted_implicit INTEGER NOT NULL DEFAULT 0 CHECK (roll_corrupted_implicit IN (0, 1));

UPDATE unique_items SET roll_corrupted_implicit = 1
WHERE name = 'Doryani''s Delusion';

INSERT INTO unique_item_variants (name, base_type, variant, weight)
SELECT name, base_type, element, 1
FROM unique_items
CROSS JOIN (SELECT 'Fire' AS element UNION ALL SELECT 'Ice' UNION ALL SELECT 'Lightning')
WHERE name = 'Doryani''s Delusion';

WITH elemental_mods (variant, ord, mod) AS (
    VALUES ('Fire', 0, 'GrantsPurityOfFireUnique__1'), ('Fire', 1, 'AddedFireDamageUnique__2'),
           ('Ice', 0, 'GrantsPurityOfIceUnique__1'), ('Ice', 1, 'AddedColdDamageUnique__2'),
           ('Lightning', 0, 'GrantsPurityOfLightningUnique__1'), ('Lightning', 1, 'AddedLightningDamageUnique__2_')
)
INSERT INTO unique_item_variant_mods (name, base_type, variant, ord, mod)
SELECT variants.name, variants.base_type, variants.variant, elemental_mods.ord, elemental_mods.mod
FROM unique_item_variants AS variants JOIN elemental_mods USING (variant)
WHERE variants.name = 'Doryani''s Delusion';
