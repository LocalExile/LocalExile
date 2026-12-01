-- Main's newly added fx_rules in sql/updates/world/ (2026_11_30_155907_ground_slam_stun_charge.sql,
-- 2026_12_01_031430_scaled_recovery_on_kill.sql, 2026_12_01_104242_elemental_kill_recovery.sql) belong to
-- main's engine (engine NULL), whichever order world/ and pending_world/ ran in (73_fx_rules_engine.sql
-- marks earlier world/ rows as 'effects' on a fresh world.db build).
UPDATE fx_rules SET engine = NULL
WHERE id IN (
    'ground_slam_chance_to_gain_endurance_charge_%_on_stun',
    'life_on_kill_per_level', 'mana_on_kill_per_level', 'energy_shield_on_kill_per_level',
    'percent_life_on_kill', 'percent_mana_on_kill', 'maximum_mana_percent_gained_on_kill', 'percent_energy_shield_on_kill',
    'life_on_ignited_kill', 'percent_life_on_chilled_kill', 'energy_shield_on_shocked_kill', 'mana_on_frozen_kill'
);

-- Main's 'granted_mark' rule now runs trigger_on_hit_against_rare_or_unique_if_no_marked_enemy via
-- ItemMarksOnHitLocked (with YourSpellsAreDisabled, SkillReadyAt, and mana-gated cooldowns). Retire our
-- older duplicate rule from 17_fx_rules_first.sql so it does not intercept granted marks.
UPDATE fx_rules SET enabled = 0
WHERE id = 'trigger_on_hit_against_rare_or_unique_if_no_marked_enemy' AND engine = 'effects';

UPDATE effect_rules SET enabled = 0
WHERE stat = 'trigger_on_hit_against_rare_or_unique_if_no_marked_enemy';
