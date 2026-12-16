-- Map pack rarity calibrated from official white/blue/yellow map population measurements:
-- normal/magic/rare counts match at 12% base magic packs and 10% base rare packs (before Atlas increases).
UPDATE system_settings SET value = 12.0 WHERE key = 'map_pack_magic_chance_pct';
UPDATE system_settings SET value = 10.0 WHERE key = 'map_pack_rare_chance_pct';
