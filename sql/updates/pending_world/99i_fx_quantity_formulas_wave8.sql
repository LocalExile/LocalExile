-- Formulas into tables, eighth set (Wave 8 — 20 new core combat formulas: 114 -> 134 table-driven fx_quantities).
-- Covers Fortification, Rage, Elusive, Blind, Charges, Recoup, Taunt, Placed Skills, Mana/Life Cost Split, and Evasion Cap.
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases.

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('fortification_maximum', 'stacks', 'table',
 'clamp(20 + added_maximum, 0, 2147483647)',
 'code; added_maximum (base_max_fortification)',
 1, 'FortificationState.cs', 'Maximum Fortification stacks (base 20 + added_maximum, clamped >= 0)'),

('fortification_hit_damage_factor', 'factor', 'table',
 'max(0, 1 - stacks / 100)',
 'code; stacks (current Fortification stacks)',
 1, 'FortificationState.cs', 'Hit damage multiplier from Fortification (1% less damage taken per stack)'),

('fortification_duration_seconds', 'seconds', 'table',
 'base_seconds * max(0, 1 + increased / 100)',
 'code; base_seconds (base duration), increased (fortify_duration_+%)',
 1, 'FortificationState.cs', 'Fortification grant duration after duration modifiers'),

('fortification_stack_bonus', '%', 'table',
 'clamp(stacks * per_stack, -2147483648, 2147483647)',
 'code; stacks (current Fortification stacks), per_stack (per-stack stat)',
 1, 'FortificationState.cs', 'Fortification linear per-stack bonus (attack speed, life regeneration)'),

('rage_maximum', 'rage', 'table',
 'floor(clamp(30 + maximum_bonus, 0, 2147483647) / (1 + half_maximum))',
 'code; maximum_bonus (maximum_rage), half_maximum (1 if maximum_rage_is_halved else 0)',
 1, 'RageState.cs', 'Maximum Rage capacity (base 30 + bonus, halved when maximum_rage_is_halved)'),

('rage_loss_delay_seconds', 'seconds', 'table',
 'max(0, 2000 + loss_delay_ms) / (10 * (100 + recovery_pct))',
 'code; loss_delay_ms (rage_loss_delay_ms), recovery_pct (rage_loss_delay_recovery_rate_+%)',
 1, 'RageState.cs', 'Delay before inherent Rage decay begins (positive recovery rate)'),

('rage_loss_per_second', 'rage/s', 'table',
 '10 * max(0, 1 + loss_rate_pct / 100)',
 'code; loss_rate_pct (rage_decay_speed_+%)',
 1, 'RageState.cs', 'Inherent Rage loss rate per second (base 10/s)'),

('rage_effective', 'rage', 'table',
 'clamp(floor(current * max(0, 100 + effect_pct) / 100), 0, 2147483647)',
 'code; current (current Rage >= 0), effect_pct (rage_effect_+%)',
 1, 'RageState.cs', 'Effective Rage after increased Rage effect (truncated toward zero)'),

('elusive_avoid_pct', '%', 'table',
 'floor(15 * factor + 0.000000001)',
 'code; factor (Elusive effect / 100)',
 1, 'Elusive.cs', 'Elusive chance to avoid hit damage (15% at 100% effect)'),

('elusive_movement_pct', '%', 'table',
 'floor(30 * factor + 0.000000001)',
 'code; factor (Elusive effect / 100)',
 1, 'Elusive.cs', 'Elusive movement speed bonus (30% at 100% effect)'),

('blind_less_pct', '%', 'table',
 'clamp(floor(20 * max(0, 100 + effect_percent) / 100), 0, 100)',
 'code; effect_percent (blind_effect_+%)',
 1, 'TimedBlind.cs', 'Blind accuracy/evasion penalty percent (base 20%, scaled by blind effect)'),

('blind_applied_rating', 'rating', 'table',
 'floor(max(0, rating) * (100 - less) / 100)',
 'code; rating (accuracy or evasion rating), less (Blind penalty <= 100)',
 1, 'TimedBlind.cs', 'Accuracy or evasion rating after applying Blind penalty'),

('charge_duration_ms', 'ms', 'table',
 '10000 * max(0, 100 + increased) / 100 * max(0, 100 + more) / 100',
 'code; increased (total increased charge duration %), more (final duration %)',
 1, 'Charges.cs', 'Charge duration in milliseconds (base 10,000 ms)'),

('charge_damage_more_factor', 'factor', 'table',
 'max(0, 100 + per_charge * charges) / 100',
 'code; per_charge (% more damage per charge), charges (effective charge count)',
 1, 'ChargeEffects.cs', 'More damage multiplier from Frenzy, Power, or Affliction charges'),

('recoup_rate_per_second', 'amount/s', 'table',
 'amount / seconds',
 'code; amount (recoupable damage share), seconds (recoup duration > 0)',
 1, 'RecoupRecovery.cs', 'Per-second recovery rate of a single recoup instance'),

('taunt_duration_seconds', 'seconds', 'table',
 'base_seconds * max(0, 1 + increased / 100)',
 'code; base_seconds (3s base taunt), increased (taunt_duration_+%)',
 1, 'EnemyDebuffs.Rules.cs', 'Player taunt duration after taunt_duration_+%'),

('placed_duration_seconds', 'seconds', 'table',
 'max(0, base_seconds) * max(0.01, 1 + increased / 100)',
 'code; base_seconds (4s trap / 5s mine / override), increased (trap/mine duration +%)',
 1, 'PlacedSkills.cs', 'Thrown trap or mine lifetime in seconds'),

('trap_trigger_radius', 'cells', 'table',
 '10 * max(0, 1 + increased / 100)',
 'code; increased (trap_trigger_radius_+%)',
 1, 'PlacedSkills.cs', 'Trap trigger proximity radius in cells (base 10)'),

('mana_cost_life_split_pct', '%', 'table',
 'clamp(base_split + attack_split, 0, 100)',
 'code; base_split (base_skill_cost_life_instead_of_mana_%), attack_split (base_attack_skill_cost_life_instead_of_mana_%)',
 1, 'ManaRecovery.cs', 'Clamped percentage of Mana cost paid as Life instead'),

('evasion_chance_clamped', '%', 'table',
 'clamp(base_evade + bonus_evade, 0, 95)',
 'code; base_evade (evade chance from rating), bonus_evade (chance_to_evade_attacks_%)',
 1, 'PanelStats.cs', 'Final clamped chance to evade attacks (0..95%)');
