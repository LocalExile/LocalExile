-- Map pack rarity calibrated from official white/blue/yellow map population measurements:
-- normal/magic/rare counts match at 12% base magic packs and 10% base rare packs (before Atlas increases).
INSERT OR REPLACE INTO system_settings (key, value) VALUES
('map_pack_magic_chance_pct', 12.0),
('map_pack_rare_chance_pct', 10.0);
