-- Formulas into tables, ninth set (Wave 9 — 28 new core combat formulas: 134 -> 162 table-driven fx_quantities).
-- Covers Low Life, Petrified Blood, Recipient Effect Time, Incoming Resource Defences, DamageStats, PanelStats,
-- DamageModel.Mitigate, Monster Regen & Area Scale, Soul Eater Decay, Vaal Soul Cost/Capacity, and Skill Attack Timing.
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases.

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('low_life_threshold_pct', '%', 'table',
 'clamp(override_pct > 0 ? override_pct : (threshold_pct > 0 ? threshold_pct : 50), 0, 100)',
 'code; override_pct (low_life_threshold_%_override), threshold_pct (low_life_threshold_%)',
 1, 'LowLife.cs', 'Low Life threshold percentage (default 50%, override takes precedence)'),

('low_life_maximum', 'life', 'table',
 'floor(max_life * threshold_pct / 100)',
 'code; max_life (maximum Life), threshold_pct (Low Life threshold %)',
 1, 'PetrifiedBlood.cs', 'Largest whole Life value that is still on Low Life'),

('petrified_blood_life_cost', 'life', 'table',
 'mana_cost <= 0 ? 0 : round(mana_cost * life_cost_pct / 100)',
 'code; mana_cost (skill mana cost), life_cost_pct (Petrified Blood life cost %)',
 1, 'PetrifiedBlood.cs', 'Additional Life cost added by Petrified Blood while not on Low Life'),

('petrified_blood_reserved_total', 'pool', 'table',
 'percent <= 0 ? 0 : clamp(ceil(maximum * (round((percent / 100 / (max(-99, efficiency_pct + additional_efficiency) / 100 + 1)) * 100) / 100) / 100), 0, 2147483647)',
 'code; maximum (pool max), efficiency_pct (global reservation efficiency), percent (permyriad), additional_efficiency (skill efficiency)',
 1, 'PetrifiedBlood.cs', 'Pool points reserved by Petrified Blood after reservation efficiency'),

('petrified_blood_immediate_loss', 'life', 'table',
 'life_loss <= 0 ? life_loss : round(life_loss - max(0, life_loss - min(life_loss, max(0, life - floor(max_life / 2)))) * prevent_pct / 100)',
 'code; life (current Life), max_life (maximum Life), life_loss (hit loss), prevent_pct (prevented %)',
 1, 'PetrifiedBlood.cs', 'Immediate hit Life loss after Petrified Blood prevents a share below half Life'),

('petrified_blood_deferred_loss', 'life', 'table',
 'life_loss <= 0 ? 0 : min(max(0, life_loss - min(life_loss, max(0, life - floor(max_life / 2)))) * prevent_pct / 100 * lose_over_time_pct / 100, max(0, life_loss - immediate))',
 'code; life, max_life, life_loss, prevent_pct, lose_over_time_pct, immediate',
 1, 'PetrifiedBlood.cs', 'Deferred hit Life loss scheduled over 4 seconds by Petrified Blood'),

('recipient_effect_time_rate', 'factor', 'table',
 'max(0.25, 1 + total_pct / 100)',
 'code; total_pct (combined buff/debuff time passed +%)',
 1, 'RecipientEffectTime.cs', 'Buff/debuff expiry speed multiplier (floored at 0.25x)'),

('recipient_retimed_deadline', 'seconds', 'table',
 'deadline <= now ? deadline : now + (deadline - now) * previous_rate / max(0.25, rate)',
 'code; deadline, now, previous_rate, rate',
 1, 'RecipientEffectTime.cs', 'Rescaled effect expiry deadline when expiry rate changes'),

('incoming_attribute_less_taken_pct', '%', 'table',
 'per > 0 ? clamp(floor(attribute / per), 0, 100) : 0',
 'code; attribute (Str/Dex/Int), per (attribute points per 1% less damage taken)',
 1, 'IncomingResourceDefences.cs', 'Percent less damage taken from Eater attribute implicits'),

('incoming_final_taken_base_factor', 'factor', 'table',
 'max(0, 1 + taken_pct / 100) * max(0, 1 + conditional_pct / 100) * max(0, 1 - clamp(less_pct, 0, 100) / 100)',
 'code; taken_pct, conditional_pct, less_pct',
 1, 'IncomingResourceDefences.cs', 'Base final incoming damage multiplier before handed-over modifiers'),

('es_bypass_damage_share', 'damage', 'table',
 'floor(max(0, damage) * clamp(bypass_pct, 0, 100) / 100)',
 'code; damage (incoming non-chaos hit), bypass_pct (ES bypass %)',
 1, 'IncomingResourceDefences.cs', 'Portion of hit damage that bypasses Energy Shield'),

('elemental_more_factor', 'factor', 'table',
 'max(0, 1 + percent / 100)',
 'code; percent (combined_elemental_damage_+%_final)',
 1, 'DamageStats.cs', 'Elemental more/less damage multiplier'),

('strength_damage_bonus', '%', 'table',
 'disabled != 0 ? 0 : floor(max(0, strength) / 5)',
 'code; strength (Strength), disabled (1 if gain_no_inherent_bonus_from_strength else 0)',
 1, 'DamageStats.cs', 'Inherent Strength melee/Iron Will/Iron Grip increased damage bonus (floor(Str / 5))'),

('attack_range_scaled_value', 'damage', 'table',
 'value * max(0, 100 + increased) / 100',
 'code; value (min or max damage), increased (additive increased %)',
 1, 'DamageStats.cs', 'Multiply-before-divide attack damage scaling'),

('herald_of_the_hive_more_factor', 'factor', 'table',
 'per_herald == 0 ? 1 : max(0, 1 + per_herald * active_heralds / 100)',
 'code; per_herald (% more per Herald), active_heralds (active Herald count)',
 1, 'DamageStats.cs', 'More damage multiplier per active Herald skill'),

('mana_added_damage_from_pct', 'damage', 'table',
 'pool_max > 0 ? pool_max * (percent / 100) : 0',
 'code; pool_max (maximum Mana or Life), percent (added damage % of pool)',
 1, 'DamageStats.cs', 'Flat added attack damage derived from a percentage of maximum Mana or Life'),

('projectile_armour_rating', 'armour', 'table',
 '(projectile_pct == 0 || armour <= 0 || 100 + armour_pct <= 0) ? armour : clamp(floor(armour * max(0, 100 + armour_pct + projectile_pct) / (100 + armour_pct)), 0, 2147483647)',
 'code; armour (base armour), armour_pct (increased armour %), projectile_pct (increased armour against projectiles %)',
 1, 'PanelStats.cs', 'Effective Armour rating against incoming projectile hits'),

('panel_physical_reduction_estimate', '%', 'table',
 'disabled != 0 ? 0 : clamp(armour_pdr + max(0, extra_pdr), 0, 90)',
 'code; armour_pdr (armour PDR %), extra_pdr (additional flat PDR %), disabled (no_physical_damage_reduction)',
 1, 'PanelStats.cs', 'Estimated Defence panel physical damage reduction (capped at 90%)'),

('omniscience_attribute_requirement', 'omniscience', 'table',
 'clamp(trunc(omniscience * percent / 100), -2147483648, 2147483647)',
 'code; omniscience (total Omniscience), percent (satisfaction %)',
 1, 'PanelStats.cs', 'Effective attribute value supplied by Crystallised Omniscience'),

('mitigated_damage_rounded', 'damage', 'table',
 'damage <= 0 ? 0 : max(0, round_even(damage * (100 - capped_resistance) / 100))',
 'code; damage (incoming damage), capped_resistance (effective capped resistance)',
 1, 'DamageModel.cs', 'Rounded integer hit damage remaining after resistance mitigation'),

('monster_life_regen_per_second', 'life/s', 'table',
 'max_life * pct_per_min / 6000 * max(0, 1 + rate_pct / 100)',
 'code; max_life, pct_per_min (life_regeneration_rate_per_minute_%), rate_pct (life_regeneration_rate_+%)',
 1, 'MonsterMods.cs', 'Monster Life regeneration per second'),

('monster_area_scale_factor', 'factor', 'table',
 'area_pct == 0 ? 1 : sqrt(max(0.1, 1 + area_pct / 100))',
 'code; area_pct (base_skill_area_of_effect_+%)',
 1, 'MonsterMods.cs', 'Monster skill radius multiplier from area of effect (sqrt(max(0.1, 1 + pct/100)))'),

('soul_eater_decay_lost', 'stacks', 'table',
 'idle_seconds < 0 ? 0 : floor(idle_seconds / interval_seconds)',
 'code; idle_seconds (seconds past 4s window), interval_seconds (0.5s decay interval)',
 1, 'SoulEaterState.cs', 'Soul Eater stacks lost after idle period without eating a soul'),

('vaal_soul_cost_required', 'souls', 'table',
 'no_souls != 0 ? 0 : clamp(trunc((trunc(base_cost + trunc(base_cost * mult_pct / 100)) + trunc(trunc(base_cost + trunc(base_cost * mult_pct / 100)) * final_pct / 100)) * (shepherd != 0 ? 20 : 100) / 100), 0, 2147483647)',
 'code; base_cost, mult_pct, final_pct, no_souls, shepherd (Shepherd of Souls 80% less)',
 1, 'VaalSoulCost.cs', 'Vaal skill soul cost required per use (with Shepherd of Souls support)'),

('vaal_soul_capacity', 'souls', 'table',
 'clamp(required * stored_uses, 0, 2147483647)',
 'code; required (souls per use), stored_uses (maximum stored uses)',
 1, 'VaalSoulCost.cs', 'Maximum Vaal souls storable for a Vaal skill'),

('attack_base_milliseconds', 'ms', 'table',
 'clamp(max(1, weapon_local_ms) + additional_ms, 1, 2147483647)',
 'code; weapon_local_ms (local weapon attack time ms), additional_ms (additional_weapon_base_attack_time_ms)',
 1, 'SkillAttackTiming.cs', 'Total base weapon attack time in milliseconds'),

('attack_final_speed_pct', '%', 'table',
 'max(-99, round(scaled - 100))',
 'code; scaled ((increased + 100) * (float)more)',
 1, 'SkillAttackTiming.cs', 'Quantized final attack speed percentage (floored at -99%)'),

('attack_timing_seconds', 'seconds', 'table',
 'max(min_seconds, base_ms / 1000 / (1 + final_speed_pct / 100) / action_speed)',
 'code; base_ms, final_speed_pct, action_speed, min_seconds',
 1, 'SkillAttackTiming.cs', 'Final attack swing duration in seconds');
