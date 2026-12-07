-- Ritual prices use single precision before the final integer rounding in the client.
UPDATE fx_quantities
SET expression = 'float32: ' || expression
WHERE id IN ('wave18_ritual_reroll_cost_live', 'wave18_ritual_defer_cost_live', 'wave18_ritual_defer_discount')
  AND expression NOT LIKE 'float32:%';
