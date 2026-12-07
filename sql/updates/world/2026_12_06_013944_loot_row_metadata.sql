-- Loot row metadata: every loot data row says where it comes from (source) and how far it can be trusted
-- (confidence: verified, estimated or unknown), and retired content stays as enabled = 0 instead of being deleted.
-- Columns are added with defaults, so INSERTs with a column list keep working; nothing here is marked 'verified'.

ALTER TABLE drop_bosses ADD COLUMN source TEXT NOT NULL DEFAULT 'unknown';
ALTER TABLE drop_bosses ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));
ALTER TABLE unique_weights ADD COLUMN source TEXT NOT NULL DEFAULT 'unknown';
ALTER TABLE unique_weights ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));
ALTER TABLE unique_weight_overrides ADD COLUMN source TEXT NOT NULL DEFAULT 'unknown';
ALTER TABLE unique_weight_overrides ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));
ALTER TABLE valdo_box_outcomes ADD COLUMN source TEXT NOT NULL DEFAULT 'unknown';
ALTER TABLE valdo_box_outcomes ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));
ALTER TABLE drop_card_areas ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));
ALTER TABLE drop_reward_pools ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));
ALTER TABLE unique_drop_levels ADD COLUMN confidence TEXT NOT NULL DEFAULT 'unknown' CHECK (confidence IN ('verified', 'estimated', 'unknown'));

ALTER TABLE drop_boss_items ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1));
ALTER TABLE drop_card_areas ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1));
ALTER TABLE drop_card_sources ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1));

-- Origins of the existing rows (seed files named in the comments).
-- drop_bosses: the boss registry from the drop_tables, Harvest and Breach updates; no per-row origin was recorded
-- (the per-item origin is in drop_boss_items.source).
UPDATE drop_bosses SET source = 'boss registry seed (drop_tables, Harvest and Breach updates)', confidence = 'unknown';

-- unique_weights: 1 / the client's VillageUniqueDisenchantValues (2026_11_10_002535_unique_weights.sql), a rarity proxy
-- and not a published drop rate.
UPDATE unique_weights SET source = 'client VillageUniqueDisenchantValues, min(1, 1 / value)', confidence = 'estimated';

-- unique_weight_overrides: tier weights (2026_11_24_023137: poewiki "Analysis of unique item tiers" and a players' log of
-- 23,872 unique drops) and the loot parity rounds 1 to 3 (pending 2, 4 and 5) that tuned them per tier.
UPDATE unique_weight_overrides SET source = 'tier-calibrated estimate (poewiki unique tiers, players'' drop log, loot parity rounds 1-3)', confidence = 'estimated';

-- valdo_box_outcomes: the foil maps poewiki lists (trade data, read 2026-11-27) weighted by the reward's unique_weights;
-- the Forbidden Flame/Flesh class variants share one ordinary outcome's weight.
UPDATE valdo_box_outcomes SET source = 'poewiki List of Valdo''s Puzzle Box foil maps (2026-11-27), weight from unique_weights', confidence = 'estimated';
UPDATE valdo_box_outcomes SET source = 'derived: Forbidden Flame/Flesh unique_weights / 7 per class variant', confidence = 'estimated'
WHERE map_name = 'Valdo Map' AND reward LIKE 'Forbidden F%(%)';

-- drop_card_areas: scraped from community databases (see source), not read from game data.
UPDATE drop_card_areas SET confidence = 'estimated';

-- drop_reward_pools: poewiki descriptions with calibrated weights (pending 3, 4 and 5).
UPDATE drop_reward_pools SET confidence = 'estimated';

-- unique_drop_levels: derived from VillageUniqueDisenchantValues by a formula, not published.
UPDATE unique_drop_levels SET confidence = 'estimated';
