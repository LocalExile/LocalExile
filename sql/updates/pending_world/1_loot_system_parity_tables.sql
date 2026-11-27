-- Data-driven boss drop pools, league/container reward pools, and unique effective drop levels
-- for full official Path of Exile 3.29 loot parity and future-proof expansion.

CREATE TABLE IF NOT EXISTS drop_boss_pools (
    boss_id TEXT NOT NULL,
    pool_group TEXT NOT NULL,
    item_id TEXT NOT NULL,
    item_kind TEXT NOT NULL CHECK (item_kind IN ('unique', 'currency', 'gem', 'card', 'other')),
    weight_or_chance REAL NOT NULL CHECK (weight_or_chance >= 0),
    min_count INTEGER NOT NULL DEFAULT 1 CHECK (min_count >= 1),
    max_count INTEGER NOT NULL DEFAULT 1 CHECK (max_count >= min_count),
    uber_only INTEGER NOT NULL DEFAULT 0 CHECK (uber_only IN (0, 1)),
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    confidence TEXT NOT NULL CHECK (confidence IN ('verified', 'estimated', 'unknown')),
    source TEXT NOT NULL,
    notes TEXT,
    PRIMARY KEY (boss_id, pool_group, item_id)
) STRICT;

CREATE TABLE IF NOT EXISTS drop_reward_pools (
    pool_id TEXT NOT NULL,
    entry_id TEXT NOT NULL,
    weight REAL NOT NULL CHECK (weight >= 0),
    min_level INTEGER NOT NULL DEFAULT 1 CHECK (min_level >= 0),
    min_stack INTEGER NOT NULL DEFAULT 1 CHECK (min_stack >= 1),
    max_stack INTEGER NOT NULL DEFAULT 1 CHECK (max_stack >= min_stack),
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    source TEXT NOT NULL,
    notes TEXT,
    PRIMARY KEY (pool_id, entry_id)
) STRICT;

CREATE TABLE IF NOT EXISTS unique_drop_levels (
    name TEXT PRIMARY KEY,
    tier TEXT NOT NULL CHECK (tier IN ('T0', 'T1', 'T2', 'T3', 'T4', 'T5', 'TF', 'boss', 'league')),
    min_drop_level INTEGER NOT NULL CHECK (min_drop_level >= 1),
    source TEXT NOT NULL
) STRICT;
