-- Additional physical damage reduction may be negative (Eldritch Altar downside): negative PDR increases hit damage taken.
UPDATE fx_quantities
SET expression = 'no_pdr != 0 ? 0 : clamp(flat_pdr, -2147483648, 90)'
WHERE id = 'charge_physical_reduction_capped'
  AND expression = 'no_pdr != 0 ? 0 : clamp(flat_pdr, 0, 90)';
