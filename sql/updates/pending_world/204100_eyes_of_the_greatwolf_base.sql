-- Move the definition only. Saved items keep their original base and mods.
-- Create both parent rows before moving any children with immediate foreign keys.
INSERT INTO unique_items
    (name, base_type, item_level, corrupted, own_implicits, mirrored, influences, fractured,
     encounter_only, jewel_limit, enabled, encounter_item_level_bonus, roll_corrupted_implicit)
SELECT name, 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf', item_level, corrupted,
       own_implicits, mirrored, influences, fractured, encounter_only, jewel_limit, enabled,
       encounter_item_level_bonus, roll_corrupted_implicit
FROM unique_items
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

INSERT INTO unique_item_roll_groups (name, base_type, grp, count, high_level, high_level_count, section)
SELECT name, 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf', grp, count, high_level, high_level_count, section
FROM unique_item_roll_groups
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE unique_item_mods SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE unique_item_roll_options SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE divination_reward_members SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE member_kind = 'unique' AND member_id = 'Eyes of the Greatwolf'
  AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

DELETE FROM unique_item_roll_groups
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

DELETE FROM unique_items
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';
