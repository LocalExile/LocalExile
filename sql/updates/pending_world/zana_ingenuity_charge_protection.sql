INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod)
SELECT item.name, item.base_type, 0,
       COALESCE((SELECT MAX(m.ord) FROM unique_item_mods m
                 WHERE m.name = item.name AND m.base_type = item.base_type AND m.implicit = 0), -1) + 1,
       'UniqueYourChargesCannotBeStolen__1'
FROM unique_items item
WHERE item.name = 'Zana''s Ingenuity' AND item.base_type = 'Metadata/Items/Rings/Ring8'
  AND NOT EXISTS (SELECT 1 FROM unique_item_mods m
                  WHERE m.name = item.name AND m.base_type = item.base_type AND m.implicit = 0
                    AND m.mod = 'UniqueYourChargesCannotBeStolen__1');
