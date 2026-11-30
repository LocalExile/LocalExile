-- Formulas into tables: leech (measured against the code: H83).
-- Leech: the base limits and the rate of one instance.
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('leech_instance_maximum_%', '%', 'table', '10', 'code', 1, 'LeechLimits.cs', 'One leech instance recovers at most this % of the pool.'),
('leech_rate_maximum_%_per_minute', '%', 'table', '1200', 'code', 1, 'LeechLimits.cs', 'Life and mana leech recover at most this % of the pool per minute (20% per second).'),
('energy_shield_leech_rate_maximum_%_per_minute', '%', 'table', '600', 'code', 1, 'LeechLimits.cs', 'Energy shield leech recovers at most this % of the pool per minute (10% per second).'),
('leech_instance_rate_%_per_second', '%', 'table', '2', 'code', 1, 'LeechRecoveryState.cs', 'One leech instance recovers this % of the pool per second.');
