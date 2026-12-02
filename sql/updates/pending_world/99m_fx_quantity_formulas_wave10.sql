-- Formulas into tables, tenth set (Wave 10 — 40 new core combat formulas: 162 -> 202 table-driven fx_quantities).
-- Crosses the 200+ table-driven formulas milestone! Covers DamageModel (DoT, Physical, Reduce, Evade),
-- MonsterModEffects (16 core combat formulas), Rampage, WardBreak, TimedLifeRecovery, RecoveryPool,
-- IncomingDamagingAilments, IncomingResourceDefences DoT, DamageStats, PlayerElementalAilments,
-- PhysicalAegis, PetrifiedBlood ceiling, SpiritCharges, Crystallised Omniscience, and Hallowing Flame.
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases.

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('dot_mitigated_damage', 'damage', 'table',
 'damage <= 0 ? 0 : damage * (100 - capped_resistance) / 100',
 'code; damage (fractional DoT damage), capped_resistance (effective capped resistance)',
 1, 'DamageModel.cs', 'Fractional damage over time remaining after resistance'),

('physical_hit_mitigated', 'damage', 'table',
 'damage <= 0 ? 0 : max(0, round_even(damage * (100 - clamp(armour_pdr + max(0, extra_pdr), 0, 90)) / 100))',
 'code; damage, armour_pdr (armour PDR %), extra_pdr (additional flat PDR %)',
 1, 'DamageModel.cs', 'Rounded physical hit damage after armour and additional PDR (capped at 90%)'),

('additional_reduction_mitigated', 'damage', 'table',
 'damage <= 0 ? 0 : max(0, round_even(damage * (100 - clamp(reduction, 0, 90)) / 100))',
 'code; damage, reduction (additional elemental/generic reduction %)',
 1, 'DamageModel.cs', 'Rounded hit damage after additional damage reduction (capped at 90%)'),

('evade_chance_from_hit', '%', 'table',
 '100 - hit_chance',
 'code; hit_chance (attacker chance to hit %)',
 1, 'DamageModel.cs', 'Chance to evade an attack from attacker hit chance'),

('monster_movement_speed', 'units/s', 'table',
 'max(1, base_speed * (100 + movement_pct) / 100)',
 'code; base_speed, movement_pct (base_movement_velocity_+%)',
 1, 'MonsterMods.cs', 'Monster final movement speed (floored at 1)'),

('monster_max_resistance', '%', 'table',
 'clamp(75 + all_bonus + (is_elemental != 0 ? elemental_bonus : 0), 0, 90)',
 'code; all_bonus, elemental_bonus, is_elemental',
 1, 'MonsterMods.cs', 'Monster maximum resistance cap (base 75%, hard cap 90%)'),

('monster_physical_reduction_capped', '%', 'table',
 'clamp(flat_pdr, 0, 75)',
 'code; flat_pdr (base_additional_physical_damage_reduction_%)',
 1, 'MonsterMods.cs', 'Monster flat physical damage reduction capped at 75%'),

('monster_armour_final', 'armour', 'table',
 'clamp(round_even((max(0, base_armour) + flat_armour) * max(0, 1 + increased_pct / 100)), 0, 2147483647)',
 'code; base_armour, flat_armour, increased_pct',
 1, 'MonsterMods.cs', 'Monster final Armour rating after flat and increased modifiers'),

('monster_max_energy_shield', 'es', 'table',
 'clamp(floor((max(0, base_es) + max_life * max(0, add_pct) / 100) * max(0, 1 + increased_pct / 100)), 0, 2147483647)',
 'code; base_es, max_life, add_pct (life % added as ES), increased_pct',
 1, 'MonsterMods.cs', 'Monster maximum Energy Shield'),

('monster_accuracy_final', 'rating', 'table',
 'round_even(base_val * (1 + increased_pct / 100))',
 'code; base_val (base accuracy), increased_pct (accuracy_rating_+%)',
 1, 'MonsterMods.cs', 'Monster final Accuracy rating'),

('monster_evasion_final', 'rating', 'table',
 'round_even(base_val * (1 + increased_pct / 100))',
 'code; base_val (base evasion), increased_pct (evasion_rating_+%)',
 1, 'MonsterMods.cs', 'Monster final Evasion rating'),

('monster_critical_chance_permyriad', 'permyriad', 'table',
 'always_crit != 0 ? 10000 : (base_permyriad <= 0 ? 0 : clamp(trunc(base_permyriad * max(0, 100 + increased_pct + against_target_pct) / 100), 0, 10000))',
 'code; base_permyriad, increased_pct, against_target_pct, always_crit',
 1, 'MonsterMods.cs', 'Monster critical strike chance in permyriad (0..10000)'),

('monster_crit_multiplier_on_player', '%', 'table',
 'max(100, 130 - self_reduction)',
 'code; self_reduction (player base_self_critical_strike_multiplier_-%)',
 1, 'MonsterMods.cs', 'Monster critical multiplier against player (base 130%, floored at 100%)'),

('monster_block_chance', '%', 'table',
 'clamp(base_block + shield_block, 0, clamp(75 + max_bonus, 0, 100))',
 'code; base_block, shield_block, max_bonus',
 1, 'MonsterMods.cs', 'Monster attack block chance capped at maximum block'),

('monster_spell_block_chance', '%', 'table',
 'clamp(base_spell_block, 0, clamp(75 + max_bonus, 0, 100))',
 'code; base_spell_block, max_bonus',
 1, 'MonsterMods.cs', 'Monster spell block chance capped at maximum spell block'),

('monster_attack_seconds', 'seconds', 'table',
 'base_seconds / max(0.1, 1 + total_inc / 100) / max(0.1, 1 + skill_more / 100) / (1 + rarity_speed / 100) / max(0.1, 1 + base_type_speed / 100)',
 'code; base_seconds, total_inc, skill_more, rarity_speed, base_type_speed',
 1, 'MonsterMods.cs', 'Monster attack/cast duration after increased, skill more, rarity, and species speed'),

('monster_attack_debuffed_seconds', 'seconds', 'table',
 'extra_pct == 0 ? seconds : seconds * max(0.1, 1 + own_pct / 100) / max(0.1, 1 + (own_pct + extra_pct) / 100)',
 'code; seconds, own_pct, extra_pct',
 1, 'MonsterMods.cs', 'Monster attack time adjusted by an additive attack speed debuff'),

('monster_damage_taken_base_factor', 'factor', 'table',
 'max(0, 1 + (base_taken + increased_pct) / 100) * (is_spell != 0 ? max(0, 1 + spell_less / 100) : 1) * max(0, 1 + atlas_more / 100)',
 'code; base_taken, increased_pct, spell_less, atlas_more, is_spell',
 1, 'MonsterMods.cs', 'Monster base incoming damage taken multiplier'),

('monster_over_time_base_dps', 'dps', 'table',
 'max(0, per_second) * max(0, 1 + total_inc / 100) * max(0, 1 + dot_multi / 100) * max(0, 1 + rarity_more / 100) * max(0, 1 + map_more / 100) * max(0, 1 - rarity_minus / 100)',
 'code; per_second, total_inc, dot_multi, rarity_more, map_more, rarity_minus',
 1, 'MonsterMods.cs', 'Monster outgoing DoT DPS base scaling before extra more multipliers'),

('monster_species_experience_bonus_pct', '%', 'table',
 'max(0, total_xp_pct - innate_xp_pct)',
 'code; total_xp_pct, innate_xp_pct',
 1, 'MonsterMods.cs', 'Monster species/boss experience bonus excluding innate rarity XP'),

('rampage_damage_pct', '%', 'table',
 'floor(clamp(stacks, 0, 1000) / 20) * 2',
 'code; stacks (Rampage kill streak)',
 1, 'RampageState.cs', 'Rampage increased damage percent (+2% per 20 stacks, capped at 1000)'),

('rampage_movement_pct', '%', 'table',
 'floor(clamp(stacks, 0, 1000) / 20)',
 'code; stacks (Rampage kill streak)',
 1, 'RampageState.cs', 'Rampage increased movement speed percent (+1% per 20 stacks, capped at 1000)'),

('rampage_remaining_seconds', 'seconds', 'table',
 'clamp(until - now, 0, 5)',
 'code; until, now',
 1, 'RampageState.cs', 'Remaining Rampage streak duration (0..5s)'),

('ward_break_stun_recovery_per_second', 'life/s', 'table',
 'max_life * max(0, percent) / 100',
 'code; max_life, percent',
 1, 'WardBreakState.cs', 'Life recovered per second over 1s when stunned with Turtle Shell'),

('ward_break_integrated_recovery', 'life', 'table',
 'max(0, min(now, until) - last_at) * rate',
 'code; now, until, last_at, rate',
 1, 'WardBreakState.cs', 'Integrated recovery slice for WardBreak stun recovery'),

('timed_recovery_integrated', 'life', 'table',
 'max(0, min(now, until) - last_at) * rate',
 'code; now, until, last_at, rate',
 1, 'TimedLifeRecovery.cs', 'Integrated recovery slice for timed skill recovery'),

('recovery_pool_clamped_target', 'pool', 'table',
 'clamp(current + whole, min(minimum, maximum), maximum)',
 'code; current, whole, minimum, maximum',
 1, 'RecoveryPool.cs', 'Clamped next resource pool total after adding whole points'),

('self_damaging_ailment_duration_factor', 'factor', 'table',
 'max(0, 1 + increased / 100) * max(0, 1 + final_pct / 100) * max(0, 1 + combined_final_pct / 100) * max(0, 1 + pantheon_final / 100) / (time_passed != 0 ? max(0.1, 1 + time_passed / 100) : 1)',
 'code; increased, final_pct, combined_final_pct, pantheon_final, time_passed',
 1, 'IncomingDamagingAilments.cs', 'Duration multiplier for incoming Bleed and Poison on player'),

('incoming_dot_earned_damage', 'damage', 'table',
 'max(0, damage) * max(0, 1 + total_inc / 100) * max(0, 1 - clamp(reduction_pct, 0, 100) / 100) * over_time_factor * max(0, 1 + final_taken_pct / 100) + carry',
 'code; damage, total_inc, reduction_pct, over_time_factor, final_taken_pct, carry',
 1, 'IncomingResourceDefences.cs', 'Earned continuous DoT damage taken by player before integer flooring'),

('quill_rain_damage_more', 'factor', 'table',
 'more_pct == 0 ? 1 : max(0, 1 + more_pct / 100)',
 'code; more_pct (unique_quill_rain_damage_+%_final)',
 1, 'DamageStats.cs', 'Quill Rain less/more damage multiplier'),

('essence_low_life_more', 'factor', 'table',
 '(bonus_pct != 0 && on_low_life != 0) ? max(0, 1 + bonus_pct / 100) : 1',
 'code; bonus_pct, on_low_life',
 1, 'DamageStats.cs', 'Essence of Hysteria Low Life more damage multiplier'),

('essence_dot_more', 'factor', 'table',
 'max(0, 1 + dot_more / 100) * ele_more_factor * low_life_factor',
 'code; dot_more, ele_more_factor, low_life_factor',
 1, 'DamageStats.cs', 'Combined Essence support DoT more multiplier'),

('player_ailment_damage_taken_factor', 'factor', 'table',
 'max(0, 1 + ((suppressed != 0 ? 0 : shock_pct) + source_taken_pct) / 100)',
 'code; shock_pct, source_taken_pct, suppressed',
 1, 'PlayerElementalAilments.cs', 'Player incoming damage taken factor from Shock and source debuffs'),

('player_ailment_action_factor', 'factor', 'table',
 'min(ceiling_val, max(floor_val, 1 + ((reversed != 0 && freeze <= 0 ? chill : -max(freeze, reversed != 0 ? 0 : chill)) - stat_reduction) / 100))',
 'code; freeze, chill, reversed, stat_reduction, floor_val, ceiling_val',
 1, 'PlayerElementalAilments.cs', 'Player action speed factor from Chill, Freeze, Winterweave, and Kaom''s Roots clamps'),

('physical_aegis_absorbed_damage', 'damage', 'table',
 'amount <= 0 ? 0 : min(current, amount)',
 'code; current, amount',
 1, 'PhysicalAegisState.cs', 'Damage absorbed by active Physical Aegis shield'),

('petrified_blood_recovery_ceiling_life', 'life', 'table',
 'floor(max_life * ceiling_pct / 100)',
 'code; max_life, ceiling_pct',
 1, 'PetrifiedBlood.cs', 'Maximum Life reachable under a percentage recovery ceiling'),

('spirit_charge_maximum', 'charges', 'table',
 'clamp(base_max + per_jewel * jewels, 0, 65535)',
 'code; base_max, per_jewel, jewels',
 1, 'SpiritCharges.cs', 'Maximum Spirit Charges from base and Abyss Jewels'),

('omniscience_total_value', 'omniscience', 'table',
 'clamp(max(0, base_omni + added_omni + max(0, str) + max(0, dex) + max(0, intel)), 0, 2147483647)',
 'code; base_omni, added_omni, str, dex, intel',
 1, 'Wave8UniqueEffects.cs', 'Total Crystallised Omniscience converted from base and attribute modifiers'),

('omniscience_step_bonus', '%', 'table',
 'clamp(floor(total_omni / 15) * per_15, -2147483648, 2147483647)',
 'code; total_omni, per_15',
 1, 'Wave8UniqueEffects.cs', 'Elemental Resistance or Elemental Penetration bonus per 15 Omniscience'),

('hallowing_flame_added_fire_pct', '%', 'table',
 '25 * max(0, 1 + magnitude_pct / 100)',
 'code; magnitude_pct (Hallowing Flame magnitude +%)',
 1, 'GemSupports.Rules.cs', 'Percentage of physical attack damage added as fire by Hallowing Flame');
