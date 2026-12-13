-- The Atlas encounter multiplier applies after this subtotal. Keep values above
-- 100 until then, including when the built-in expression runs in table mode.
UPDATE fx_quantities
SET expression = 'clamp(trunc(base_chance * max(0, 100 + increased) / 100) + add_league + add_abyss, 0, 10000)'
WHERE id = 'wave18_abyss_spawn_chance_live'
  AND expression = 'clamp(trunc(base_chance * max(0, 100 + increased) / 100) + add_league + add_abyss, 0, 100)';
