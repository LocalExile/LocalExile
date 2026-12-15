-- Fated End: the -20 to 20 roll of its hex limit is a modifier of its own (HexDoomGainUnique__1, hex_remove_at_effect_variance).
-- The catalogue had the roll on the fixed modifier (HexExpiresMaxDoomUnique__1), where it replaced the 1 that turns the limit on.
DELETE FROM unique_item_ranges
WHERE name = 'Fated End' AND base_type = 'Metadata/Items/Rings/Ring3' AND mod = 'HexExpiresMaxDoomUnique__1';
INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT item.name, item.base_type, 0,
       COALESCE((SELECT MAX(m.ord) FROM unique_item_mods m
                 WHERE m.name = item.name AND m.base_type = item.base_type AND m.implicit = 0), -1) + 1,
       'HexDoomGainUnique__1'
FROM unique_items item
WHERE item.name = 'Fated End' AND item.base_type = 'Metadata/Items/Rings/Ring3'
  AND NOT EXISTS (SELECT 1 FROM unique_item_mods m
                  WHERE m.name = item.name AND m.base_type = item.base_type AND m.implicit = 0
                    AND m.mod = 'HexDoomGainUnique__1');
