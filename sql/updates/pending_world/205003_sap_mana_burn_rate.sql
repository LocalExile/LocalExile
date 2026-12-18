INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT 'Sap of the Seasons', 'Metadata/Items/Tinctures/Tincture1', 0, COALESCE(MAX(ord), -1) + 1,
       'TinctureToxicityRateUnique__2'
FROM unique_item_mods
WHERE name = 'Sap of the Seasons' AND base_type = 'Metadata/Items/Tinctures/Tincture1' AND implicit = 0;
