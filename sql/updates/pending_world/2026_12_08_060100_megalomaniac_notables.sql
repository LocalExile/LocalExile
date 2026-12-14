-- Megalomaniac draws three distinct notables with current cluster-jewel spawn eligibility.
DELETE FROM unique_item_roll_options
WHERE name = 'Megalomaniac'
  AND base_type = 'Metadata/Items/Jewels/JewelPassiveTreeExpansionMedium'
  AND grp = 0
  AND mod IN (
    'AfflictionNotableMasterofFear',
    'AfflictionNotableSupercharge',
    'AfflictionNotableWardbreaker_',
    'AfflictionNotableWhispersofDeath',
    'AfflictionNotableWishforDeath_'
  );

WITH eligible(mod) AS (
  VALUES ('AfflictionNotableBloodArtist'),
         ('AfflictionNotablePhlebotomist'),
         ('AfflictionNotableEvilEye'),
         ('AfflictionNotableHoundsMark'),
         ('AfflictionNotableDoedresGluttony'),
         ('AfflictionNotableDoedresApathy____'),
         ('AfflictionNotableMasterOfTheMaelstrom_'),
         ('AfflictionNotableAggressiveDefence'),
         ('AfflictionNotableHolyWord'),
         ('AfflictionNotableFieryAegis')
)
INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod)
SELECT g.name, g.base_type, g.grp,
       COALESCE((SELECT MAX(o.ord) FROM unique_item_roll_options o
                 WHERE o.name = g.name AND o.base_type = g.base_type AND o.grp = g.grp), -1)
         + ROW_NUMBER() OVER (ORDER BY eligible.mod),
       eligible.mod
FROM unique_item_roll_groups g CROSS JOIN eligible
WHERE g.name = 'Megalomaniac'
  AND g.base_type = 'Metadata/Items/Jewels/JewelPassiveTreeExpansionMedium'
  AND g.grp = 0
  AND NOT EXISTS (SELECT 1 FROM unique_item_roll_options o
                  WHERE o.name = g.name AND o.base_type = g.base_type
                    AND o.grp = g.grp AND o.mod = eligible.mod);
