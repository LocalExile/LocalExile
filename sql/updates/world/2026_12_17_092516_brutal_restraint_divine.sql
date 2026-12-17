-- The Maraketh mod already rolls its seed in slot 1. Slot 0 identifies the tree.
DELETE FROM unique_item_ranges
WHERE name = 'Brutal Restraint' AND base_type = 'Metadata/Items/Jewels/JewelTimeless'
  AND mod = 'UniqueJewelAlternateTreeInRadiusMaraketh' AND stat = 0
  AND min = 500 AND max = 8000 AND implicit = 0;
