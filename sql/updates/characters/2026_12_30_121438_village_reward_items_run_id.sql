ALTER TABLE village_reward_items ADD COLUMN run_id INTEGER NOT NULL DEFAULT 0;
CREATE INDEX village_reward_items_run_lookup
    ON village_reward_items (account, league, source_kind, source_index, run_id);
