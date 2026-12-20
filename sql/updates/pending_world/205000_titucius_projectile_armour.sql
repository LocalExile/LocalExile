INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT 'Titucius'' Span', 'Metadata/Items/Armours/Shields/ShieldStr6', 0, COALESCE(MAX(ord), -1) + 1,
       'ArmourPercent VsProjectilesUniqueShieldStr2'
FROM unique_item_mods
WHERE name = 'Titucius'' Span' AND base_type = 'Metadata/Items/Armours/Shields/ShieldStr6' AND implicit = 0;
