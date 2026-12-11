-- Calibrate T0 and T1 unique drop weights, unique pool weight cap, Ritual-exclusive
-- encounter_only flags, and tweakable Orb of Chance / T0 system settings for PoE 3.29 parity.
--
-- Estimated relative tier weights (poewiki Guide:Analysis of gold gambling):
--   T5 = 3000, T4 = 2200, T3 = 400, T2 = 70, T1 = 35, T0 = 2.
-- These global weight overrides affect world drops, encounter rewards and Ancient Orbs too.
-- On LocalExile's T5 = 0.42 scale (2026_11_24_023137_unique_weights_from_counted_drops.sql):
--   T0 = 0.42 * 2 / 3000  = 0.00028 (Ruthless 0.50x = 0.00014)
--   T1 = 0.42 * 35 / 3000 = 0.0049  (Ruthless 0.60x = 0.00294)
--   Pool weight cap (poewiki Guide:Analysis of gold gambling: ~2900 / 3000 of T5) = 0.406.

UPDATE unique_weight_overrides
   SET weight = 0.00028,
       ruthless_weight = 0.00014,
       source = 'poewiki Guide:Analysis of gold gambling (T0 = 2/3000 of T5=0.42, Ruthless 0.50x)',
       confidence = 'estimated'
 WHERE name IN (SELECT name FROM unique_drop_levels WHERE tier = 'T0');

UPDATE unique_weight_overrides
   SET weight = 0.0049,
       ruthless_weight = 0.00294,
       source = 'poewiki Guide:Analysis of gold gambling (T1 = 35/3000 of T5=0.42, Ruthless 0.60x)',
       confidence = 'estimated'
 WHERE name IN (SELECT name FROM unique_drop_levels WHERE tier = 'T1');

-- Ritual-exclusive uniques cannot drop globally or be created by an Orb of Chance
-- (matching Blackflame, Qotra's Regulator, and Rotblood Promise).
UPDATE unique_items
   SET encounter_only = 1
 WHERE encounter_only = 0
   AND name IN ('Survivor''s Guilt', 'Hand of the Fervent');

-- The cap applies to Chance, bench Action 7 and gold gambling. World and encounter drops keep their 1.0 cap.
INSERT OR REPLACE INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('drop_engine.unique_pool_weight_cap', 0.406, 'poewiki Guide:Analysis of gold gambling (2900/3000 of T5=0.42)', 'estimated', 'Total unique pool weight cap (just under 1x T5 = 0.42) for Orb of Chance, bench Action 7 and gambling');

-- Tweakable 3.29 parity knobs (editable in world.db and live-reloaded via /reload):
--   chance_orb_base_unique_chance_pct: capped-base unique chance % for Orb of Chance and Bench Action 7 (estimated at 0.4 for 3.29).
--   unique_t0_weight_multiplier: multiplier on T0 unique weights across drops, chancing, bench, Omen of Fortune, gambling, and Ancient Orbs.
INSERT OR REPLACE INTO system_settings (key, value) VALUES
    ('chance_orb_base_unique_chance_pct', 0.4),
    ('unique_t0_weight_multiplier', 1.0);
