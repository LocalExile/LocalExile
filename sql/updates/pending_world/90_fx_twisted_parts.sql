-- Data-driven parts for resistance overrides (zero / equal_to_source across any damage type) and full damage conversion
-- across any damage types so previously-hardcoded signature unique effects (Original Sin, Doryani's Prototype, etc.)
-- decompose cleanly into parts that Twisted Replicas and mods can recombine freely.

INSERT OR REPLACE INTO fx_actions (id, built, takes, note) VALUES
('override_resistance', 1, 'damage_type: fire|cold|lightning|chaos|elemental|physical; mode: zero|equal_to_source; target: self|enemies_near|enemies_area; radius (value)', 'Overrides target resistance of any damage type to 0 or equal to the wearer''s capped resistance.'),
('convert_all', 1, 'from: elemental|physical|chaos; to: fire|cold|lightning|chaos|physical', 'Redirects all remaining damage of the source family to any target damage type (including reverse conversion order for Twisted Replicas).');
