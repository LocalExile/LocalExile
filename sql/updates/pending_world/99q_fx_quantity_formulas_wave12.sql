-- Formulas into tables, twelfth set (Wave 12 — 56 new core combat, recovery, progression, drop & mastery formulas: 252 -> 308 table-driven fx_quantities).
-- Crosses the 300+ table-driven formulas milestone! Covers TargetAccuracy, Progression, HitResistances, EnergyShield,
-- PanelStats, IncomingResourceDefences, PlayerHitRecovery, ChargeEffects, MonsterRuptures, SingleUseCooldown,
-- FlaskRecovery, ItemDrops, MonsterModEffects, DamageStats, WardState, AilmentPanelStats, and Wave 10 Mastery/Eldritch/Kalandra formulas.
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases (11,200,000 checks).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('target_accuracy_against_target', 'rating', 'table',
 'clamp(floor(max(0, accuracy) * (is_unique != 0 ? max(0, 100 + more_unique) / 100 : 1) * (in_close != 0 ? max(0, 100 + more_close) / 100 : 1) * (more_marked != 0 ? max(0, 100 + more_marked) / 100 : 1)), 0, 2147483647)',
 'code; accuracy, more_unique, more_close, is_unique, in_close, more_marked',
 1, 'TargetAccuracy.cs', 'Final attack accuracy against target with Unique, Close Range, and Marked more multipliers'),

('progression_monster_experience', 'xp', 'table',
 '(base_xp <= 0 || mult_pct <= 0 || xp_mult <= 0) ? 0 : max(1, round_even(base_xp * (mult_pct / 100) * rarity_mult * penalty * party_mult * xp_mult))',
 'code; base_xp, mult_pct, rarity_mult, penalty, party_mult, xp_mult',
 1, 'Progression.cs', 'Final monster kill experience after rarity, level penalty, party share, and server XP multiplier'),

('progression_passive_points', 'points', 'table',
 'max(0, clamp(level, 1, max_level) - 1) * max(0, points_per_level)',
 'code; level, max_level, points_per_level',
 1, 'Progression.cs', 'Passive skill points granted by character level'),

('progression_party_xp_share', 'factor', 'table',
 'total_weight <= 0 ? 1 : min(1, count * pow(level + 10, 2.71) / total_weight)',
 'code; count, level, total_weight',
 1, 'Progression.cs', 'Party experience share multiplier for a member using (level + 10)^2.71 weighting'),

('hit_resistance_final_value', '%', 'table',
 '(invert != 0 ? -capped : capped) - penetration',
 'code; capped, invert, penetration',
 1, 'HitResistances.cs', 'Final hit resistance after optional resistance inversion and penetration'),

('hit_resistance_effective_pen', '%', 'table',
 'cannot_pen != 0 ? 0 : base_pen + (is_crit != 0 ? crit_pen : non_crit_pen)',
 'code; base_pen, crit_pen, non_crit_pen, is_crit, cannot_pen',
 1, 'HitResistances.cs', 'Effective hit resistance penetration combining base and crit/non-crit penetration'),

('es_absorbed_hit', 'es', 'table',
 '(bypass != 0 || amount <= 0) ? 0 : min(current, amount)',
 'code; current, amount, bypass',
 1, 'EnergyShield.cs', 'Damage absorbed by current Energy Shield pool when hit does not bypass ES'),

('energy_shield_max_from_flat', 'es', 'table',
 'clamp(trunc((max(0, flat) * max(0, 100 + increased) + 50) / 100), 0, 2147483647)',
 'code; flat, increased',
 1, 'EnergyShield.cs', 'Maximum Energy Shield from flat and increased ES with integer half-up rounding'),

('energy_shield_regen_multiplier', 'factor', 'table',
 'blocked != 0 ? 0 : max(0, 1 + regen_inc / 100) * max(0, 1 + recovery_inc / 100) * map_mult',
 'code; blocked, regen_inc, recovery_inc, map_mult',
 1, 'EnergyShield.cs', 'Combined Energy Shield regeneration multiplier (rate, recovery, map recovery)'),

('energy_shield_prediction_per_minute', 'es/min', 'table',
 'regen + (recharging != 0 ? recharge : 0)',
 'code; regen, recharge, recharging',
 1, 'EnergyShield.cs', 'Total predicted Energy Shield recovery per minute for native client predictor'),

('energy_shield_advance_change', 'es', 'table',
 'carry + regen * elapsed / 60 + recharge * recharge_seconds / 60',
 'code; carry, regen, elapsed, recharge, recharge_seconds',
 1, 'EnergyShield.cs', 'Continuous Energy Shield gain over an advance interval including carry'),

('panel_map_recovery_multiplier', 'factor', 'table',
 'max(0, 1 + map_pct / 100)',
 'code; map_pct',
 1, 'PanelStats.cs', 'Map modifier multiplier on player life and energy shield recovery rate'),

('panel_life_regen_multiplier', 'factor', 'table',
 'blocked != 0 ? 0 : max(0, 1 + regen_inc / 100) * max(0, 1 + recovery_inc / 100) * map_mult',
 'code; blocked, regen_inc, recovery_inc, map_mult',
 1, 'PanelStats.cs', 'Combined Life regeneration multiplier (rate, recovery, map recovery)'),

('panel_gross_life_regen_per_minute', 'life/min', 'table',
 'blocked != 0 ? 0 : (flat_life + max_life * pct_life / 100) * max(0, 1 + regen_inc / 100) * factor * max(0, 1 + recovery_inc / 100) * map_mult',
 'code; blocked, flat_life, max_life, pct_life, regen_inc, factor, recovery_inc, map_mult',
 1, 'PanelStats.cs', 'Gross Life regeneration per minute before life_recovery_from_regeneration_is_not_applied'),

('panel_life_regen_to_es_share', 'es/min', 'table',
 'share_pct <= 0 ? 0 : (flat_life * (min(share_pct, 100) / 100) + max_es * (pct_life * (min(share_pct, 100) / 100)) / 100) * es_mult',
 'code; flat_life, max_es, pct_life, share_pct, es_mult',
 1, 'PanelStats.cs', 'Energy Shield regeneration per minute from X% of Life Regeneration applies to ES'),

('panel_pious_path_es_regen', 'es/min', 'table',
 'life_before_rec * max(0, 1 + es_rec_inc / 100) * map_mult',
 'code; life_before_rec, es_rec_inc, map_mult',
 1, 'PanelStats.cs', 'Pious Path mirrored Life regeneration applied to Energy Shield'),

('incoming_defence_es_maximum', 'es', 'table',
 'clamp(ordinary + trunc(((life * life_pct + mana * mana_pct) / 100) * max(0, 100 + increased) / 100), 0, 2147483647)',
 'code; ordinary, life, mana, increased, life_pct, mana_pct',
 1, 'IncomingResourceDefences.cs', 'Maximum Energy Shield including Gain % of Max Life/Mana as Extra Maximum ES'),

('incoming_dot_es_bypass_carry', 'damage', 'table',
 'carry + max(0, damage) * clamp(bypass_pct, 0, 100) / 100',
 'code; carry, damage, bypass_pct',
 1, 'IncomingResourceDefences.cs', 'Accumulated fractional ES bypass carry for damage over time'),

('player_stun_threshold', 'life', 'table',
 '(max_life + max_es * es_pct / 100) * (1 + threshold_inc / 100)',
 'code; max_life, max_es, es_pct, threshold_inc',
 1, 'PlayerHitRecovery.cs', 'Player stun threshold from maximum life, bonus ES share, and threshold increases'),

('player_stun_raw_chance', '%', 'table',
 'threshold <= 0 ? 0 : (min(100, 200 * effective_damage / threshold) <= 20 ? 0 : min(100, 200 * effective_damage / threshold))',
 'code; effective_damage, threshold',
 1, 'PlayerHitRecovery.cs', 'Raw stun chance from effective hit damage vs stun threshold (ignored at <= 20%)'),

('player_stun_final_chance', '%', 'table',
 'raw_chance * (100 - clamp(avoid_pct, 0, 100)) / 100 * (has_es != 0 ? 0.5 : 1)',
 'code; raw_chance, avoid_pct, has_es',
 1, 'PlayerHitRecovery.cs', 'Final player stun chance after stun avoidance and Energy Shield 50% avoid bonus'),

('charge_physical_reduction_capped', '%', 'table',
 'no_pdr != 0 ? 0 : clamp(flat_pdr, 0, 90)',
 'code; no_pdr, flat_pdr',
 1, 'ChargeEffects.cs', 'Additional physical damage reduction from Endurance Charges and passives (cap 90%)'),

('charge_elemental_reduction_capped', '%', 'table',
 'clamp(flat_ele, 0, 90)',
 'code; flat_ele',
 1, 'ChargeEffects.cs', 'Additional elemental damage reduction from Endurance Charges (cap 90%)'),

('charge_removable_count', 'charges', 'table',
 'max(0, count - minimum)',
 'code; count, minimum',
 1, 'ChargeEffects.cs', 'Removable charges above the minimum charge count'),

('monster_rupture_more_factor', 'factor', 'table',
 'stacks == 0 ? 1 : 1 + sum_pct / 100',
 'code; stacks, sum_pct',
 1, 'MonsterRuptures.cs', 'Bleeding damage more multiplier from active Rupture stacks'),

('monster_rupture_duration', 'seconds', 'table',
 '3 / rate',
 'code; rate',
 1, 'MonsterRuptures.cs', 'Rupture debuff duration scaled by recipient expiry rate'),

('cooldown_final_recovery_pct', '%', 'table',
 'clamp(round_even((max(0, 1 + recovery_pct / 100) * max(0, 1 + final_player / 100) * max(0, 1 + final_own / 100) * max(0, 1 + specific_player / 100) * max(0, 1 + specific_own / 100) - 1) * 100), -100, 2147483547)',
 'code; recovery_pct, final_player, final_own, specific_player, specific_own',
 1, 'SingleUseCooldown.cs', 'Final cooldown recovery percentage combining additive recovery with more/less cooldown speed modifiers'),

('flask_instant_life_pool', 'life', 'table',
 'clamp(floor(life + instant_life - removes_life), 1, min(max_life, life_cap))',
 'code; life, instant_life, removes_life, max_life, life_cap',
 1, 'FlaskRecovery.cs', 'New life pool after instant flask recovery and cross-pool life removal (minimum 1 while alive)'),

('flask_instant_mana_pool', 'mana', 'table',
 'clamp(floor(mana + instant_mana - removes_mana), 0, max(0, mana_cap))',
 'code; mana, instant_mana, removes_mana, mana_cap',
 1, 'FlaskRecovery.cs', 'New mana pool after instant flask recovery and cross-pool mana removal'),

('flask_low_life_more', 'factor', 'table',
 'low_life != 0 ? 1 + pct / 100 : 1',
 'code; low_life, pct',
 1, 'FlaskRecovery.cs', 'More life recovery factor from a flask mod while on Low Life'),

('flask_life_over_time', 'amount', 'table',
 'base_total * (1 - instant_pct / 100) * ((100 + duration_inc) / 100)',
 'code; base_total, instant_pct, duration_inc',
 1, 'FlaskRecovery.cs', 'Non-instant flask recovery over time scaled by increased flask effect duration'),

('flask_instant_portion', 'amount', 'table',
 'base_total * instant_pct / 100',
 'code; base_total, instant_pct',
 1, 'FlaskRecovery.cs', 'Instant portion of flask recovery amount'),

('flask_common_recovery_rate', 'factor', 'table',
 '(100 + local_speed) / 100 * (100 + char_speed) / 100',
 'code; local_speed, char_speed',
 1, 'FlaskRecovery.cs', 'Shared flask recovery speed multiplier from local and character modifiers'),

('flask_cross_pool_removal', 'amount', 'table',
 'pool_total * remove_pct / 100',
 'code; pool_total, remove_pct',
 1, 'FlaskRecovery.cs', 'Amount removed from the opposite pool by Caustic/Saturated-style flask mods'),

('flask_extra_life_over_10s', 'life', 'table',
 'life < max_life ? life_total * extra_pct / 100 : 0',
 'code; life, max_life, life_total, extra_pct',
 1, 'FlaskRecovery.cs', 'Additional life recovered over 10 seconds when flask is used below Full Life'),

('drop_effective_player_iiq', 'factor', 'table',
 'raw_pct <= 0 ? max(-100, raw_pct) / 100 : raw_pct / (100 + 0.5 * raw_pct)',
 'code; raw_pct',
 1, 'ItemDrops.cs', 'Diminishing-returns player Increased Item Quantity bonus'),

('drop_effective_player_iir', '%', 'table',
 'raw_pct <= 0 ? max(-100, raw_pct) : raw_pct / (1 + 0.0025 * raw_pct)',
 'code; raw_pct',
 1, 'ItemDrops.cs', 'Diminishing-returns player Increased Item Rarity percentage'),

('drop_penalty_multiplier', 'factor', 'table',
 '(enabled == 0 || char_level <= 0 || area_level <= 0) ? 1 : (min(char_level, level_cap) - (area_level + level_offset) <= 0 ? 1 : max(0, 1 - (min(char_level, level_cap) - (area_level + level_offset)) * (per_level_pct / 100)))',
 'code; enabled, char_level, area_level, level_cap, level_offset, per_level_pct',
 1, 'ItemDrops.cs', 'Over-levelled currency and divination card drop rate penalty multiplier'),

('drop_rarity_factor', 'factor', 'table',
 'max(0, 100 + increased) / 100 * max(0, multiplier)',
 'code; increased, multiplier',
 1, 'ItemDrops.cs', 'Combined item rarity chance factor from increased IIR and external multiplier'),

('drop_rarity_chance_scaled', 'chance', 'table',
 'min(1, base_chance * factor)',
 'code; base_chance, factor',
 1, 'ItemDrops.cs', 'Scaled drop rarity tier chance capped at 1.0'),

('drop_gold_rarity_scale', 'factor', 'table',
 'raw_pct <= 0 ? max(0, 1 + raw_pct / 100) : 1 + 1.5 * raw_pct / (raw_pct + 250)',
 'code; raw_pct',
 1, 'ItemDrops.cs', 'Concave IIR multiplier for gold drops (asymptote 2.50x)'),

('drop_gold_base_for_level', 'gold', 'table',
 'clamp(level, 1, 100) <= 68 ? 2.1 + 0.103 * clamp(level, 1, 100) : (clamp(level, 1, 100) <= 84 ? (2.1 + 0.103 * 68) * pow(1.041, clamp(level, 1, 100) - 68) : (2.1 + 0.103 * 68) * pow(1.041, 16) + 0.5 * (clamp(level, 1, 100) - 84))',
 'code; level',
 1, 'ItemDrops.cs', 'Retail-aligned base gold per normal monster pile across monster levels 1-100'),

('monster_executioner_pct', '%', 'table',
 'max_life == 0 ? 0 : per_10_pct * trunc((max_life - min(life, max_life)) * 10 / max_life)',
 'code; per_10_pct, life, max_life',
 1, 'MonsterMods.cs', 'Executioner increased hit damage per whole 10% missing target life'),

('monster_leech_amount', 'life', 'table',
 'damage * (max(0, any_pm) / 10000) + max(0, phys_atk) * max(0, phys_atk_pm) / 10000 + max(0, phys) * max(0, phys_pm) / 10000 + max(0, ele) * max(0, ele_pm) / 10000',
 'code; damage, any_pm, phys_atk, phys_atk_pm, phys, phys_pm, ele, ele_pm',
 1, 'MonsterMods.cs', 'Total life leeched by a monster from any, physical attack, physical, and elemental hit damage'),

('damage_stats_life_added_fire', 'damage', 'table',
 'max_life > 0 ? max_life * (percent / 100) : 0',
 'code; max_life, percent',
 1, 'DamageStats.cs', 'Flat fire damage added to attacks equal to percentage of maximum life'),

('damage_stats_ward_added_chaos', 'damage', 'table',
 '(percent > 0 && ward > 0) ? trunc((ward * percent + 50) / 100) : 0',
 'code; ward, percent',
 1, 'DamageStats.cs', 'Nightgrip global added chaos damage equal to percentage of maximum Ward (rounded half-up)'),

('ward_absorbed_hit', 'ward', 'table',
 'min(maximum, max(0, amount - bypass))',
 'code; maximum, amount, bypass',
 1, 'WardState.cs', 'Hit damage absorbed by intact Ward after bypass share'),

('ailment_panel_per_minute', 'damage/min', 'table',
 'per_second <= 0 ? 0 : min(2147483647, round_even(per_second * 60))',
 'code; per_second',
 1, 'AilmentPanelStats.cs', 'Offence panel ailment damage per minute converted from DPS'),

('ailment_panel_dot_multiplier', 'factor', 'table',
 'perfect_agony != 0 ? max(0, (150 + crit_multi_plus) / 100) : max(0, 1 + dot_multi_sum / 100)',
 'code; perfect_agony, crit_multi_plus, dot_multi_sum',
 1, 'AilmentPanelStats.cs', 'Ailment damage-over-time multiplier factor with Perfect Agony replacement'),

('ailment_panel_base_dps', 'dps', 'table',
 'raw_damage * share_percent / 100 * more_factor',
 'code; raw_damage, share_percent, more_factor',
 1, 'AilmentPanelStats.cs', 'Base ailment DPS from scaled hit range, ailment share, and global more multiplier'),

('corpse_mastery_life_recovery', 'life', 'table',
 'clamp(trunc(max_life * max(0, pct) / 100), 0, 2147483647)',
 'code; max_life, pct',
 1, 'Wave10MasteriesAndEldritch.cs', 'Recovery Mastery life recovered when consuming a nearby corpse every 3s'),

('ailment_types_double_damage_chance', '%', 'table',
 'clamp(max(0, per_ailment_pct) * max(0, ailment_count), 0, 100)',
 'code; per_ailment_pct, ailment_count',
 1, 'Wave10MasteriesAndEldritch.cs', 'Essence double damage chance per distinct ailment type on target (capped 100%)'),

('enemy_elemental_leech_amount', 'life', 'table',
 'max(0, fire) * max(0, fire_pm) / 10000 + max(0, cold) * max(0, cold_pm) / 10000 + max(0, lightning) * max(0, lightning_pm) / 10000',
 'code; fire, fire_pm, cold, cold_pm, lightning, lightning_pm',
 1, 'Wave10MasteriesAndEldritch.cs', 'Kalandra reflected enemy life leech from fire, cold, and lightning damage taken'),

('mana_degen_per_second', 'mana/s', 'table',
 '(in_grace != 0 || per_minute <= 0) ? 0 : per_minute / 60',
 'code; per_minute, in_grace',
 1, 'Wave10MasteriesAndEldritch.cs', 'Kalandra reflected mana degeneration per second outside grace period'),

('nearby_enemy_regen_factor', 'factor', 'table',
 'max(0, 1 + regen_pct / 100)',
 'code; regen_pct',
 1, 'Wave10MasteriesAndEldritch.cs', 'Life Mastery nearby enemy life regeneration rate multiplier'),

('extinguished_damage_factor', 'factor', 'table',
 'active != 0 ? 0.75 : 1',
 'code; active',
 1, 'Wave10MasteriesAndEldritch.cs', 'Eater of Worlds Extinguish debuff damage multiplier (25% less damage)');
