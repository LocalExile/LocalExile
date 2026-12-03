-- Composable Unique & Mod Bundle projection actions for EffectRules:
-- Allows any item, map modifier, passive, or monster modifier to project any unique item's full stats + fx_rules
-- (e.g. "Enemies in Area have Kaom's Roots") or any set of Mods onto enemies_area, enemies_near, allies_near,
-- minions, players_area, self, area, item_self, or item_target.

INSERT OR REPLACE INTO fx_actions (id, built, takes, note) VALUES
('grant_unique_bundle', 1, 'unique (unique item name), optional variant, roll (0-100), effect (%), include_rules (bool), exclude_stats (string[]), shows (BuffDefinitions id)', 'Projects a unique item''s full non-local stats and stat-bound fx_rules onto any target (enemies_area, enemies_near, allies_near, minions, players_area, self, area, item).'),
('grant_mod_bundle', 1, 'mod or mods (Mods id or string[]), optional stats ({stat: val}), roll (0-100), effect (%), include_rules (bool), exclude_stats (string[]), shows, name', 'Projects one or more Mods (and optional explicit stats) plus their stat-bound fx_rules onto any target.');
