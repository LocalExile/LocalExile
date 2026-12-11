-- Reward pools say how their entries resolve (entry_kind), so the start-up audit checks them the way their reader does:
-- item = an item id from the catalogue (the default), unique = a unique item name, opaque = the reader's own keys
-- (categories, id suffixes, tier labels, icon indices) with nothing to check against a catalogue.

ALTER TABLE drop_reward_pools ADD COLUMN entry_kind TEXT NOT NULL DEFAULT 'item' CHECK (entry_kind IN ('item', 'unique', 'opaque'));

UPDATE drop_reward_pools SET entry_kind = 'opaque' WHERE pool_id IN
    ('blight_chest_categories', 'blight_chest_categories_hardmode', 'mercenary_rucksack', 'legion_reward_icons', 'ritual_unique_tier_price');
UPDATE drop_reward_pools SET entry_kind = 'unique' WHERE pool_id IN
    ('settlers_admiral_uniques', 'settlers_bandit_lord_uniques', 'settlers_black_knight_uniques');
