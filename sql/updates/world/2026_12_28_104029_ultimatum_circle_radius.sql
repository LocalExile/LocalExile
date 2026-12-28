-- The base capture radius of an Ultimatum stone circle: 23 cells, not 8.
UPDATE fx_quantities
SET expression = 'clamp(23 * (1 + radius_inc_pct / 100), 1, 60)'
WHERE id = 'wave18_ultimatum_conquer_radius'
  AND expression = 'clamp(8 * (1 + radius_inc_pct / 100), 1, 30)';
