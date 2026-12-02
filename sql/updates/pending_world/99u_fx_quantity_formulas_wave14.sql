-- Formulas into tables, fourteenth set (Wave 14 — 56 new core combat, ailment, Energy Shield, CharacterStats,
-- LifeReservation, SpellCastTiming, ManaRecovery, SkillArea, IceNovaRing, BladefallVolleys, GrandSpectrum, Impale,
-- MonsterPoisons & Wave 12 Mastery/Passive formulas: 364 -> 420 table-driven fx_quantities).
-- Crosses the 400+ table-driven formulas milestone!
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases (11,200,000 checks).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('wave12_ranged_armour_effective', 'armour', 'table',
 'max(0, armour) * max(0, defend_pct) / 100',
 'code; armour, defend_pct',
 1, 'Wave12MasteriesAndPassives.cs', 'Effective armour against ranged attacks (Armour mastery)'),

('wave12_armour_evasion_regen_life', 'life', 'table',
 'max(0, armour + evasion) * max(0, pct) / 100',
 'code; armour, evasion, pct',
 1, 'Wave12MasteriesAndPassives.cs', 'Periodic 1s life regeneration pulse from combined armour and evasion'),

('wave12_phys_hit_es_recovery', 'es', 'table',
 'max(0, phys_taken) * max(0, pct) / 100',
 'code; phys_taken, pct',
 1, 'Wave12MasteriesAndPassives.cs', 'Instant energy shield recovery on physical hit taken (ES mastery)'),

('wave12_chaos_skill_self_loss', 'resource', 'table',
 'trunc(max(0, pool) * clamp(pct, 0, 100) / 100)',
 'code; pool, pct',
 1, 'Wave12MasteriesAndPassives.cs', 'Self life/ES loss on using a chaos skill (Chaos mastery)'),

('wave12_freeze_permanent_damage_pct', 'percent', 'table',
 'clamp(max(0, per_sec) * max(0, seconds_frozen), 0, 2147483647)',
 'code; per_sec, seconds_frozen',
 1, 'Wave12MasteriesAndPassives.cs', 'Permanent increased damage taken accumulated per second frozen'),

('wave12_fortify_expire_life_recovery', 'life', 'table',
 'clamp(max(0, per_stack) * max(0, stacks_lost), 0, 2147483647)',
 'code; per_stack, stacks_lost',
 1, 'Wave12MasteriesAndPassives.cs', 'Life recovered when Fortification expires or stacks are lost'),

('wave12_mine_aura_damage_taken_pct', 'percent', 'table',
 'clamp(max(0, per_mine) * max(0, active_mines), 0, 10)',
 'code; per_mine, active_mines',
 1, 'Wave12MasteriesAndPassives.cs', 'Increased damage taken aura on enemies near active mines (capped at +10%)'),

('wave12_mine_aura_enemy_damage_pct', 'percent', 'table',
 'clamp(min(0, per_mine) * max(0, active_mines), -10, 0)',
 'code; per_mine, active_mines',
 1, 'Wave12MasteriesAndPassives.cs', 'Reduced damage dealt aura on enemies near active mines (capped at -10%)'),

('wave12_stun_adrenaline_seconds', 'seconds', 'table',
 'max(0, stun_ms) / 100 * max(0, ms_per_100) / 1000',
 'code; stun_ms, ms_per_100',
 1, 'Wave12MasteriesAndPassives.cs', 'Adrenaline duration granted per 100ms of stun duration'),

('wave12_warcry_rage_from_power', 'rage', 'table',
 'trunc(max(0, power) / 5) * max(0, per_5)',
 'code; power, per_5',
 1, 'Wave12MasteriesAndPassives.cs', 'Rage gained per 5 warcry power (Warcry mastery)'),

('ice_nova_ring_seconds', 'seconds', 'table',
 'art_variation == 3 ? 0.25 : 0.2',
 'code; art_variation',
 1, 'IceNovaRing.cs', 'Ice Nova expanding ring duration by skill_art_variation'),

('ice_nova_ring_reach', 'seconds', 'table',
 '(art_variation == 3 ? 0.25 : 0.2) * clamp(distance / max(1, radius), 0, 1)',
 'code; distance, radius, art_variation',
 1, 'IceNovaRing.cs', 'Seconds after release when Ice Nova ring reaches target at distance'),

('bladefall_volley_frequency_ms', 'ms', 'table',
 'base_ms <= 0 ? 0 : clamp(trunc(base_ms * 100 / max(1, 100 + inc_per_100 * max(0, trunc(max_mana / 100)))), 1, 2147483647)',
 'code; base_ms, inc_per_100, max_mana',
 1, 'BladefallVolleys.cs', 'Bladefall of Trarthus volley frequency in ms from base and max mana'),

('bladefall_mana_per_minute', 'mana/min', 'table',
 '(pct_per_min <= 0 || max_mana <= 0) ? 0 : min(2147483647, trunc(max_mana * pct_per_min / 100))',
 'code; pct_per_min, max_mana',
 1, 'BladefallVolleys.cs', 'Bladefall of Trarthus mana spent per minute'),

('grand_spectrum_total_bonus', 'stat', 'table',
 'clamp(existing + coeff * count, -2147483648, 2147483647)',
 'code; existing, coeff, count',
 1, 'GrandSpectrum.cs', 'Grand Spectrum cumulative stat bonus across socketed unique jewels'),

('impale_reflected_amount', 'damage', 'table',
 'consume_all != 0 ? stored * hits_left : stored',
 'code; stored, hits_left, consume_all',
 1, 'Impale.cs', 'Impale reflected damage for single-hit trigger or full consumption'),

('impale_remaining_hits', 'hits', 'table',
 'max(0, hits_left - 1)',
 'code; hits_left',
 1, 'Impale.cs', 'Remaining impale hits on stack after triggering'),

('poison_chance_clamped', 'percent', 'table',
 'clamp(raw_chance, 0, 100)',
 'code; raw_chance',
 1, 'MonsterPoisons.cs', 'Clamped chance to poison on hit (0..100%)'),

('poison_projectile_chance_clamped', 'percent', 'table',
 'clamp(raw_chance, 0, 100)',
 'code; raw_chance',
 1, 'MonsterPoisons.cs', 'Clamped projectile attack poison chance on hit (0..100%)'),

('poison_effective_until', 'seconds', 'table',
 'now + seconds / expiry_rate',
 'code; now, seconds, expiry_rate',
 1, 'MonsterPoisons.cs', 'Poison stack expiry deadline adjusted by recipient expiry rate'),

('poison_segment_mitigated', 'dps', 'table',
 'sum_dps * max(0, factor)',
 'code; sum_dps, factor',
 1, 'MonsterPoisons.cs', 'Mitigated chaos DoT rate across active poison stacks'),

('poison_remaining_damage', 'damage', 'table',
 'dps * (until - at) * expiry_rate',
 'code; dps, until, at, expiry_rate',
 1, 'MonsterPoisons.cs', 'Total remaining poison damage on an active stack at time at'),

('player_ailment_cold_threshold', 'pool', 'table',
 'es_pct > 0 ? max(1, max_es * es_pct / 100) : max_life',
 'code; max_life, max_es, es_pct',
 1, 'PlayerElementalAilments.cs', 'Cold ailment threshold on player (Life or Auxium ES share)'),

('player_ailment_ignite_dps', 'dps', 'table',
 'fire * 0.9 * (critical != 0 ? 1.3 : 1) * max(0, 1 + dmg_final_pct / 100) * max(0, 1 + burn_pct / 100)',
 'code; fire, critical, dmg_final_pct, burn_pct',
 1, 'PlayerElementalAilments.cs', 'Incoming monster ignite base damage per second'),

('player_ailment_chill_mod', 'factor', 'table',
 'max(0, 1 + self_pct / 100) * max(0, 1 + final_pct / 100)',
 'code; self_pct, final_pct',
 1, 'PlayerElementalAilments.cs', 'Incoming chill effect modifier on player'),

('player_ailment_shock_mod', 'factor', 'table',
 'max(0, 1 + self_pct / 100) * max(0, 1 + skill_final_pct / 100)',
 'code; self_pct, skill_final_pct',
 1, 'PlayerElementalAilments.cs', 'Incoming shock effect modifier on player'),

('player_ailment_self_duration_factor', 'factor', 'table',
 'use_ignite != 0 ? max(0, 1 - reduction / 100) * max(0, 1 + abberath_pct / 100) : max(0, 1 - reduction / 100)',
 'code; use_ignite, reduction, abberath_pct',
 1, 'PlayerElementalAilments.cs', 'Self elemental ailment duration factor including Abberath ignite factor'),

('player_ailment_solipsism_reduction', 'percent', 'table',
 'trunc(max(0, intel) / 15) * 2',
 'code; intel',
 1, 'PlayerElementalAilments.cs', 'Solipsism elemental ailment duration reduction per 15 Intelligence'),

('player_ailment_reflected_magnitude', 'percent', 'table',
 'min(cap, floor(magnitude * max(0, 1 + self_pct / 100)))',
 'code; magnitude, cap, self_pct',
 1, 'PlayerElementalAilments.cs', 'Reflected chill/shock magnitude scaled by self ailment effect and capped'),

('es_resized_current', 'es', 'table',
 '(previous > 0 && maximum > 0 && maximum != previous) ? min(maximum, round_even(current * maximum / previous)) : min(current, maximum)',
 'code; current, maximum, previous',
 1, 'EnergyShield.cs', 'Current Energy Shield preserved proportionally when maximum ES changes'),

('es_recovered_clamped', 'es', 'table',
 'min(maximum, current + amount)',
 'code; current, amount, maximum',
 1, 'EnergyShield.cs', 'Instant Energy Shield recovery clamped to maximum'),

('es_gain_cap', 'es', 'table',
 'min(maximum, max(current, ceiling))',
 'code; current, ceiling, maximum',
 1, 'EnergyShield.cs', 'Energy Shield gain ceiling clamped to maximum without dropping current ES'),

('char_percent_floored', 'stat', 'table',
 'percent == 0 ? value : floor(value * (100 + percent) / 100)',
 'code; value, percent',
 1, 'CharacterStats.cs', 'Floored percentage scaling helper on character stats'),

('char_strength_life_grant', 'life', 'table',
 'suppressed != 0 ? 0 : trunc(strength / 2)',
 'code; strength, suppressed',
 1, 'CharacterStats.cs', 'Inherent flat maximum life from Strength (+1 per 2 Str unless suppressed)'),

('char_intelligence_mana_grant', 'mana', 'table',
 'suppressed != 0 ? 0 : trunc(intel / 2)',
 'code; intel, suppressed',
 1, 'CharacterStats.cs', 'Inherent flat maximum mana from Intelligence (+1 per 2 Int unless suppressed)'),

('char_life_more_factor', 'factor', 'table',
 'max(0, 100 + more_pct) / 100',
 'code; more_pct',
 1, 'CharacterStats.cs', 'Maximum life final more multiplier factor'),

('char_evasion_int_pct', 'percent', 'table',
 'per_10_int * trunc(intel / 10)',
 'code; per_10_int, intel',
 1, 'CharacterStats.cs', 'Increased evasion rating per 10 Intelligence'),

('char_es_str_pct', 'percent', 'table',
 'per_10_str * trunc(str / 10)',
 'code; per_10_str, str',
 1, 'CharacterStats.cs', 'Increased energy shield per 10 Strength'),

('char_ward_term', 'ward', 'table',
 'basis <= 0 ? 0 : basis * max(0, 100 + ward_inc + added_inc) / 100',
 'code; basis, ward_inc, added_inc',
 1, 'CharacterStats.cs', 'Per-slot Ward scaling term with global and slot increases'),

('char_rating_rounded', 'rating', 'table',
 'clamp(round(value), 0, 2147483647)',
 'code; value',
 1, 'CharacterStats.cs', 'Final rounded non-negative defence rating clamped to Int32.MaxValue'),

('life_res_required_total', 'life', 'table',
 'min(2147483647, item_reserved + skill_required)',
 'code; item_reserved, skill_required',
 1, 'LifeReservation.cs', 'Total unclamped Life reservation demanded by items and skills'),

('life_res_clamped_life', 'life', 'table',
 'current == 0 ? 0 : min(current, max(0, unreserved))',
 'code; current, unreserved',
 1, 'LifeReservation.cs', 'Current Life clamped against unreserved Life cap'),

('life_res_skill_total', 'life', 'table',
 'clamp(aura_life + additional, 0, 2147483647)',
 'code; aura_life, additional',
 1, 'LifeReservation.cs', 'Total skill Life reservation from auras plus additional sources'),

('incoming_ailment_bleed_until', 'seconds', 'table',
 'now + seconds',
 'code; now, seconds',
 1, 'IncomingDamagingAilments.cs', 'Expiry timestamp for incoming bleed or poison stack'),

('incoming_ailment_effective_seconds', 'seconds', 'table',
 'reflected != 0 ? seconds * self_dur : seconds * self_dur * dur_factor',
 'code; seconds, self_dur, dur_factor, reflected',
 1, 'IncomingDamagingAilments.cs', 'Effective duration of incoming bleed or poison accounting for reflection'),

('incoming_ailment_protected_until', 'seconds', 'table',
 'max(current_until, now + seconds)',
 'code; current_until, now, seconds',
 1, 'IncomingDamagingAilments.cs', 'Extended flask bleed/poison immunity protection deadline'),

('spell_cast_adjusted_ms', 'ms', 'table',
 'base_ms * 100 / (100 + cast_speed)',
 'code; base_ms, cast_speed',
 1, 'SpellCastTiming.cs', 'Exact decimal adjusted spell cast time in milliseconds'),

('spell_cast_duration_ms', 'ms', 'table',
 'max(1, round_even(adjusted))',
 'code; adjusted',
 1, 'SpellCastTiming.cs', 'Rounded integer spell cast duration in milliseconds (at least 1ms)'),

('spell_cast_hundred_cps', '0.01/s', 'table',
 'round_even(100000 / duration_ms)',
 'code; duration_ms',
 1, 'SpellCastTiming.cs', 'Displayed casts per second scaled by 100 from integer cast duration'),

('mana_cost_more_scaled', 'mana', 'table',
 'clamp(round_even(scaled * more), 0, 2147483647)',
 'code; scaled, more',
 1, 'ManaRecovery.cs', 'Mana cost scaled by support/skill more multiplier'),

('mana_cost_inspiration_scaled', 'mana', 'table',
 'round(scaled * max(0, 1 + inspiration / 100))',
 'code; scaled, inspiration',
 1, 'ManaRecovery.cs', 'Mana cost scaled by Inspiration Support final multiplier'),

('mana_cost_focused_scaled', 'mana', 'table',
 'focused_pct == 100 ? scaled : floor(scaled * focused_pct / 100)',
 'code; scaled, focused_pct',
 1, 'ManaRecovery.cs', 'Mana cost scaled by Focused Channelling percentage'),

('mana_recoup_total', 'mana', 'table',
 'damage * percent / 100 * recovery_rate',
 'code; damage, percent, recovery_rate',
 1, 'ManaRecovery.cs', 'Total mana recouped from a hit after recovery rate'),

('mana_recoup_rate_per_sec', 'mana/s', 'table',
 'total / seconds',
 'code; total, seconds',
 1, 'ManaRecovery.cs', 'Mana recoup rate per second over the recoup window'),

('skill_area_base_mod', 'factor', 'table',
 'max(0, 1 + increased / 100)',
 'code; increased',
 1, 'SkillArea.cs', 'Base skill area modifier from total increased area of effect'),

('skill_area_charge_more', 'factor', 'table',
 'max(0, 1 + per_charge * removable_charges / 100)',
 'code; per_charge, removable_charges',
 1, 'SkillArea.cs', 'Discharge more area modifier per removable charge spent');
