-- Move the definition only. Saved items keep their original base and mods.
-- Create or reuse the parent rows before moving any children with immediate foreign keys.
INSERT OR IGNORE INTO unique_items
    (name, base_type, item_level, corrupted, own_implicits, mirrored, influences, fractured,
     encounter_only, jewel_limit, enabled, encounter_item_level_bonus, roll_corrupted_implicit)
SELECT name, 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf', item_level, corrupted,
       own_implicits, mirrored, influences, fractured, encounter_only, jewel_limit, enabled,
       encounter_item_level_bonus, roll_corrupted_implicit
FROM unique_items
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

INSERT OR IGNORE INTO unique_item_roll_groups (name, base_type, grp, count, high_level, high_level_count, section)
SELECT name, 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf', grp, count, high_level, high_level_count, section
FROM unique_item_roll_groups
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE unique_item_mods SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE unique_item_roll_options SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE unique_item_ranges SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE unique_item_identities SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

-- unique_item_variant_mods references unique_item_variants with an immediate foreign key, so copy the parent
-- variants first, move/copy their mods, then remove the old rows before deleting the old unique_items row.
INSERT OR IGNORE INTO unique_item_variants (name, base_type, variant, variant_base_type, weight)
SELECT name, 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf', variant, variant_base_type, weight
FROM unique_item_variants
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

INSERT OR IGNORE INTO unique_item_variant_mods (name, base_type, variant, ord, mod)
SELECT name, 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf', variant, ord, mod
FROM unique_item_variant_mods
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

DELETE FROM unique_item_variant_mods
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

DELETE FROM unique_item_variants
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

UPDATE divination_reward_members SET base_type = 'Metadata/Items/Amulets/Talismans/TalismanGreatwolf'
WHERE member_kind = 'unique' AND member_id = 'Eyes of the Greatwolf'
  AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

DELETE FROM unique_item_roll_groups
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';

DELETE FROM unique_items
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';
