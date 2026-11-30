-- [ESTIMATE] Base magic and rare pack chances in map areas (WorldAreas.IsMapArea = 1).
-- Retune live in world.db and reload via /reload.
INSERT OR IGNORE INTO system_settings (key, value) VALUES
('map_pack_magic_chance_pct', 20.0),
('map_pack_rare_chance_pct', 30.0);
