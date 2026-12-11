-- A normal monster drops an item about 8% of the time (poewiki Drop rate, an estimate from Kalandra and Sanctum
-- testing); magic, rare and unique monsters scale it by their own item quantity (x7, x15, x29.5). Was 16.
UPDATE system_settings SET value = 8.0 WHERE key = 'drop_normal_chance_pct';
