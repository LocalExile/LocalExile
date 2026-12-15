-- 3.29.0: Abyss is the only source of Abyss Jewels and Stygian Vises (Delve's Abyss biomes aside).
-- The Blight chest category 'Abyss' (Abyss Jewels / Stygian Vise) is retired; the code no longer rolls it.
UPDATE drop_reward_pools SET enabled = 0 WHERE pool_id = 'blight_chest_categories' AND entry_id = 'Abyss';
-- Legion no longer rolls the Abyss reward icon (row 7); its Abyss loot constants are read by no code.
UPDATE drop_reward_pools SET enabled = 0 WHERE pool_id = 'legion_reward_icons' AND entry_id = '7';
DELETE FROM loot_constants WHERE key LIKE 'legion.abyss%';

-- The Abyssal Liches (Ulaman = AbyssLichBoss1, Amanamu = AbyssLichBoss2) can drop a Stygian Vise.
-- The 0.05 chance (5% per kill) is ESTIMATED: neither client data nor the patch notes give a number.
-- 'independent' rows are materialised straight from the catalog, so BeltAbyss's not_for_sale flag does not keep it out.
INSERT OR IGNORE INTO drop_boss_pools
    (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
VALUES
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'independent', 'Metadata/Items/Belts/BeltAbyss', 'other', 0.05, 1, 1, 0, 1, 'estimated', 'project tracker (3.29 Abyss parity); chance ESTIMATED', 'Ulaman Stygian Vise'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'independent', 'Metadata/Items/Belts/BeltAbyss', 'other', 0.05, 1, 1, 0, 1, 'estimated', 'project tracker (3.29 Abyss parity); chance ESTIMATED', 'Amanamu Stygian Vise');
