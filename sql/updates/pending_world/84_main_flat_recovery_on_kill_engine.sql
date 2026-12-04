-- Main's flat recovery-on-kill rules (PR #1772, 2026_11_30_115229_flat_recovery_on_kill.sql) belong to main's
-- engine (engine NULL), whichever order world/ and pending_world/ ran in (73_fx_rules_engine.sql marks rows
-- inserted earlier by world/ as 'effects' on a fresh world.db build).
UPDATE fx_rules SET engine = NULL
WHERE id IN ('flat_life_on_kill', 'flat_mana_on_kill', 'flat_energy_shield_on_kill');
