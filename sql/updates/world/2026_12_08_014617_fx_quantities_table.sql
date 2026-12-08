-- Opt-in compiled quantity formulas (Formula.cs). All shipped rows keep formula = 'code' by default so retail hot paths pay zero formula dispatch overhead unless overridden.

CREATE TABLE fx_quantities (
    id TEXT PRIMARY KEY,
    unit TEXT NOT NULL DEFAULT '',
    formula TEXT NOT NULL DEFAULT 'code' CHECK (formula IN ('code', 'table')),
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL,
    expression TEXT
) STRICT;

INSERT INTO fx_quantities (id, unit, formula, takes, built, origin, note, expression) VALUES
    ('ailment_panel_base_dps', 'dps', 'code', 'code; raw_damage, share_percent, more_factor', 1, 'AilmentPanelStats.cs', 'Base ailment DPS from scaled hit damage, ailment share percent, and global more multiplier.', 'raw_damage * share_percent / 100 * more_factor'),
    ('ailment_panel_dot_multiplier', 'factor', 'code', 'code; perfect_agony, crit_multi_plus, dot_multi_sum', 1, 'AilmentPanelStats.cs', 'Ailment damage-over-time multiplier, or Critical Strike Multiplier under Perfect Agony.', 'perfect_agony != 0 ? max(0, (150 + crit_multi_plus) / 100) : max(0, 1 + dot_multi_sum / 100)'),
    ('ailment_panel_per_minute', 'damage/min', 'code', 'code; per_second', 1, 'AilmentPanelStats.cs', 'Panel ailment damage per minute, rounded to even and clamped to signed int32.', 'per_second <= 0 ? 0 : min(2147483647, round_even(per_second * 60))'),
    ('alternate_ailment_effect', '%', 'code', 'code; damage, threshold, cap, base_value, modifiers', 1, 'MonsterAlternateAilments.cs', 'Hit-based Scorch, Brittle, or Sap magnitude from damage/threshold power 0.4 scaled by effect modifiers.', 'damage <= 0 || threshold <= 0 ? 0 : min(cap, floor(base_value * pow(damage / threshold, 0.4) * max(0, modifiers)))'),
    ('alternate_ailment_non_hit_effect', '%', 'code', 'code; cap, without_hit, modifiers', 1, 'MonsterAlternateAilments.cs', 'Reflected or non-hit alternate ailment magnitude scaled by target effect on self and capped.', 'min(cap, floor(without_hit * modifiers))'),
    ('attack_base_milliseconds', 'ms', 'code', 'code; weapon_local_ms, additional_ms', 1, 'SkillAttackTiming.cs', 'Weapon base attack duration plus flat additional milliseconds.', 'clamp(max(1, weapon_local_ms) + additional_ms, 1, 2147483647)'),
    ('attack_final_speed_pct', '%', 'code', 'code; increased, more', 1, 'SkillAttackTiming.cs', 'Float32-quantized final attack speed modifier floored at -99%.', 'max(-99, round(float32(float32(float32(increased + 100) * float32(more)) - 100)))'),
    ('attack_timing_seconds', 's', 'code', 'code; min_seconds, base_ms, final_speed_pct, action_speed', 1, 'SkillAttackTiming.cs', 'Final attack duration in seconds after final attack speed and action speed.', 'max(min_seconds, base_ms / 1000 / (1 + final_speed_pct / 100) / action_speed)'),
    ('bleed_base_duration_seconds', 's', 'code', 'code; base_seconds, increased', 1, 'MonsterBleeds.cs', 'Bleed duration after increased bleed and ailment duration modifiers (before faster bleed).', 'base_seconds * max(0, 1 + increased / 100)'),
    ('bleed_faster_multiplier', 'factor', 'code', 'code; faster', 1, 'MonsterBleeds.cs', 'Bleed and damaging-ailment faster multiplier.', 'max(0, 1 + faster / 100)'),
    ('blind_applied_rating', 'rating', 'code', 'code; rating, less', 1, 'TimedBlind.cs', 'Accuracy or Evasion rating after Blind less modifier.', 'trunc(max(0, rating) * (100 - less) / 100)'),
    ('blind_less_pct', '%', 'code', 'code; effect_percent', 1, 'TimedBlind.cs', 'Blind magnitude percent scaled by Blind effect and clamped to 0..100.', 'clamp(trunc(20 * max(0, 100 + effect_percent) / 100), 0, 100)'),
    ('elusive_avoid_pct', '%', 'code', 'code; factor', 1, 'Elusive.cs', 'Attack/spell hit avoidance percent from active Elusive effect factor.', 'floor(15 * factor + 0.000000001)'),
    ('elusive_movement_pct', '%', 'code', 'code; factor', 1, 'Elusive.cs', 'Movement speed bonus percent from active Elusive effect factor.', 'floor(30 * factor + 0.000000001)'),
    ('fortification_duration_seconds', 's', 'code', 'code; base_seconds, increased', 1, 'FortificationState.cs', 'Fortification grant duration in seconds scaled by Fortify duration modifiers.', 'base_seconds * max(0, 1 + increased / 100)'),
    ('fortification_hit_damage_factor', 'factor', 'code', 'code; stacks', 1, 'FortificationState.cs', 'Remaining hit damage factor after Fortification reduction (1% less per stack).', 'max(0, 1 - stacks / 100)'),
    ('fortification_maximum', 'stacks', 'code', 'code; added_maximum', 1, 'FortificationState.cs', 'Maximum Fortification stacks from base 20 plus added maximum.', 'clamp(20 + added_maximum, 0, 2147483647)'),
    ('fortification_stack_bonus', '%', 'code', 'code; stacks, per_stack', 1, 'FortificationState.cs', 'Per-stack Fortification bonus scaled by effective stacks.', 'clamp(stacks * per_stack, -2147483648, 2147483647)'),
    ('skill_area_base_mod', 'factor', 'code', 'code; increased', 1, 'SkillArea.cs', 'Increased area-of-effect multiplier floored at 0.', 'max(0, 1 + increased / 100)'),
    ('skill_area_charge_more', 'factor', 'code', 'code; per_charge, removable_charges', 1, 'SkillArea.cs', 'Discharge more area-of-effect multiplier per removable charge.', 'max(0, 1 + per_charge * removable_charges / 100)'),
    ('skill_area_radius_multiplier', 'factor', 'code', 'code; more_area', 1, 'SkillArea.cs', 'Square-root radius multiplier converted from a more-area percent.', 'sqrt(max(0, 1 + more_area / 100))'),
    ('skill_area_radius_percent', '%', 'code', 'code; area_modifier, radius_final', 1, 'SkillArea.cs', 'Client display skill radius percentage derived from total area modifier and final radius modifier.', 'clamp(trunc(floor(100 * sqrt(max(0, area_modifier))) * max(0, 100 + radius_final) / 100) - 100, -100, 2147483647)'),
    ('skill_effect_duration_seconds', 's', 'code', 'code; base_ms, increased, more_product', 1, 'SkillDurationModifiers.cs', 'Skill duration in seconds after increased and more multipliers, capped at 86400s.', 'min(86400, max(0, base_ms) / 1000 * max(0, 1 + increased / 100) * more_product)'),
    ('spell_cast_adjusted_ms', 'ms', 'code', 'code; base_ms, cast_speed', 1, 'SpellCastTiming.cs', 'Unrounded spell cast time in milliseconds before server integer rounding.', 'base_ms * 100 / (100 + cast_speed)'),
    ('spell_cast_duration_ms', 'ms', 'code', 'code; adjusted', 1, 'SpellCastTiming.cs', 'Rounded spell cast duration in milliseconds (minimum 1 ms).', 'max(1, round_even(adjusted))'),
    ('spell_cast_hundred_cps', '0.01/s', 'code', 'code; duration_ms', 1, 'SpellCastTiming.cs', 'Displayed hundredths of casts per second from spell duration ms.', 'round_even(100000 / duration_ms)'),
    ('vaal_soul_capacity', 'souls', 'code', 'code; required, stored_uses', 1, 'VaalSoulCost.cs', 'Total Vaal soul storage capacity across stored uses.', 'clamp(required * stored_uses, 0, 2147483647)'),
    ('vaal_soul_cost_required', 'souls', 'code', 'code; no_souls, base_cost, mult_pct, final_pct', 1, 'VaalSoulCost.cs', 'Required Vaal souls per use with sequential truncating integer scaling.', 'no_souls != 0 ? 0 : clamp(base_cost + trunc(base_cost * mult_pct / 100) + trunc((base_cost + trunc(base_cost * mult_pct / 100)) * final_pct / 100), 0, 2147483647)');
