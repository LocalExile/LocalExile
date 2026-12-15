-- Align shipped monster defence and regeneration formulas with the new enemy aura inputs.
UPDATE fx_quantities
SET takes = 'code' || char(59) || ' base_armour, flat_armour, increased_pct, final_pct',
    expression = CASE
        WHEN expression = 'clamp(round_even((max(0, base_armour) + flat_armour) * max(0, 1 + increased_pct / 100)), 0, 2147483647)'
            THEN 'clamp(round_even((max(0, base_armour) + flat_armour) * max(0, 1 + increased_pct / 100) * max(0, 1 + final_pct / 100)), 0, 2147483647)'
        ELSE expression
    END
WHERE id = 'monster_armour_final';

UPDATE fx_quantities
SET takes = 'code' || char(59) || ' base_val (base accuracy), flat_accuracy (accuracy_rating), increased_pct (accuracy_rating_+%)',
    expression = CASE
        WHEN expression = 'round_even(base_val * (1 + increased_pct / 100))'
            THEN 'clamp(round_even((max(0, base_val) + flat_accuracy) * max(0, 1 + increased_pct / 100)), 0, 2147483647)'
        ELSE expression
    END
WHERE id = 'monster_accuracy_final';

UPDATE fx_quantities
SET takes = 'code' || char(59) || ' base_val (base evasion), flat_evasion (base_evasion_rating), increased_pct (evasion_rating_+%), additional_pct, final_pct',
    expression = CASE
        WHEN expression = 'round_even(base_val * (1 + increased_pct / 100))'
            THEN 'clamp(round_even((base_val + flat_evasion) * max(0, 1 + (increased_pct + additional_pct) / 100) * max(0, 1 + final_pct / 100)), 0, 2147483647)'
        ELSE expression
    END
WHERE id = 'monster_evasion_final';

UPDATE fx_quantities
SET takes = 'code' || char(59) || ' max_life, pct_per_min (life_regeneration_rate_per_minute_%), rate_pct (life_regeneration_rate_+%), flat_per_min (base_life_regeneration_rate_per_minute)',
    expression = CASE
        WHEN expression = 'max_life * pct_per_min / 6000 * max(0, 1 + rate_pct / 100)'
            THEN '(flat_per_min / 60 + max_life * pct_per_min / 6000) * max(0, 1 + rate_pct / 100)'
        ELSE expression
    END
WHERE id = 'monster_life_regen_per_second';
