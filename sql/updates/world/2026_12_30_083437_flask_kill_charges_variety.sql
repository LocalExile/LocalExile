UPDATE fx_quantities
SET takes = 'code' || char(59) || ' kill_base (1), rarity_increase (0/250/500/1000 by rarity, + variety bonus), '
    || 'granted_pct (extra %)'
WHERE id = 'flask_kill_charges';
