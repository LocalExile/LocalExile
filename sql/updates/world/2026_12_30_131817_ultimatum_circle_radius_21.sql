-- The base capture radius of an Ultimatum stone circle: 21 cells, where the client's rune arrow turns back on.
UPDATE fx_quantities
SET expression = 'clamp(21 * (1 + radius_inc_pct / 100), 1, 60)'
WHERE id = 'wave18_ultimatum_conquer_radius'
  AND expression = 'clamp(23 * (1 + radius_inc_pct / 100), 1, 60)';
