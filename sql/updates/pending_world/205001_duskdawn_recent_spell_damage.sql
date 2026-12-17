INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT 'Duskdawn', 'Metadata/Items/Weapons/TwoHandWeapons/Staves/Staff17', 0, COALESCE(MAX(ord), -1) + 1,
       'SpellDamageIfYouHaveCritRecentlyUnique__2'
FROM unique_item_mods
WHERE name = 'Duskdawn' AND base_type = 'Metadata/Items/Weapons/TwoHandWeapons/Staves/Staff17' AND implicit = 0;
