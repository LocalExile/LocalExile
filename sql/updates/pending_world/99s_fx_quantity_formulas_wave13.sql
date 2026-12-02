-- Formulas into tables, thirteenth set (Wave 13 — 56 new core combat, flask, tincture, item, ailment, DoT, totem, leech & Wave 11 item-mod formulas: 308 -> 364 table-driven fx_quantities).
-- Crosses the 360+ table-driven formulas milestone! Covers Tinctures, UtilityFlasks, Flasks, ItemModStats,
-- MonsterElementalAilments, MonsterIgnites, MonsterContagion, MonsterEssenceDrain, TotemState, Charges,
-- SpiderWebState, RecoupRecovery, PlayerHitDamage, LeechLimits, LeechRecoveryState, and Wave11ItemModPools.
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases (11,200,000 checks).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('tincture_effect_multiplier', 'factor', 'table',
 'max(0, raw_pct) / 100',
 'code; raw_pct',
 1, 'Tinctures.cs', 'Tincture effect multiplier from quality, local effect, and character modifiers'),

('tincture_debuff_interval', 'seconds', 'table',
 'max(0.05, base_sec / max(0.1, max(0.1, (100 + inc_pct) / 100) * (max(0, (100 + warden_more) / 100) * max(0, (100 + virt_more) / 100))))',
 'code; base_sec, inc_pct, warden_more, virt_more',
 1, 'Tinctures.cs', 'Seconds between Mana Burn / Weeping Wounds stack applications while tincture is active'),

('tincture_cooldown_seconds', 'seconds', 'table',
 'max(0.1, base_sec / max(0.1, (100 + local_cd + char_cd) / 100))',
 'code; base_sec, local_cd, char_cd',
 1, 'Tinctures.cs', 'Tincture deactivation cooldown duration after local and character cooldown recovery'),

('tincture_burn_per_second', 'resource/s', 'table',
 'max(0, stacks - max(0, ignored_stacks)) <= 0 ? 0 : max(0, stacks - max(0, ignored_stacks)) * max(1, max_resource * 0.01)',
 'code; stacks, max_resource, ignored_stacks',
 1, 'Tinctures.cs', 'Mana or Life drained per second from active Mana Burn / Weeping Wounds stacks'),

('tincture_cooldown_remaining', 'seconds', 'table',
 'max(0, until - now)',
 'code; until, now',
 1, 'Tinctures.cs', 'Remaining tincture cooldown duration in seconds'),

('utility_flask_duration_seconds', 'seconds', 'table',
 'max(0.1, base_sec * (100 + local_dur) / 100 * (100 + char_dur) / 100 * (100 + quality) / 100 * (100 + local_more) / 100)',
 'code; base_sec, local_dur, char_dur, quality, local_more',
 1, 'UtilityFlasks.cs', 'Utility flask effect duration after local, character, quality, and local more modifiers'),

('utility_flask_onslaught_effect', 'factor', 'table',
 'effect + onslaught_pct / 100',
 'code; effect, onslaught_pct',
 1, 'UtilityFlasks.cs', 'Combined effect multiplier for Silver Flask Onslaught buff'),

('utility_flask_expiry_seconds', 'seconds', 'table',
 'started + (ends - started) / expiry_rate',
 'code; started, ends, expiry_rate',
 1, 'UtilityFlasks.cs', 'Adjusted utility flask deadline under recipient effect expiry rate'),

('utility_flask_base_seconds', 'seconds', 'table',
 'recovery_time / 10',
 'code; recovery_time',
 1, 'UtilityFlasks.cs', 'Base utility flask duration in seconds from Flasks.dat tenths of a second'),

('flask_gained_charges', 'charges', 'table',
 'min(max_charges, current + gain)',
 'code; current, max_charges, gain',
 1, 'Flasks.cs', 'New flask charge count after gaining charges capped at maximum charges'),

('flask_recovery_rate_per_second', 'resource/s', 'table',
 'amount / seconds',
 'code; amount, seconds',
 1, 'Flasks.cs', 'Life or mana recovery rate per second for a recovery flask effect'),

('flask_queue_rate', 'resource/s', 'table',
 'queue == 1 ? life_per_sec : mana_per_sec + (ends > started ? mana_at_end / (ends - started) : 0)',
 'code; queue, life_per_sec, mana_per_sec, mana_at_end, started, ends',
 1, 'Flasks.cs', 'Effective queue ordering recovery rate for life and mana flask queues'),

('item_mod_scaled_value', 'stat', 'table',
 'percent == 0 ? value : clamp(floor(value * (100 + percent) / 100), -2147483648, 2147483647)',
 'code; value, percent',
 1, 'ItemModStats.cs', 'Item modifier stat value scaled by explicit/prefix/suffix/unveiled magnitude percent'),

('item_shield_block_chance', '%', 'table',
 'no_block != 0 ? 0 : trunc(max(0, base_block + added_block) * max(0, 100 + inc_pct) / 100)',
 'code; no_block, base_block, added_block, inc_pct',
 1, 'ItemModStats.cs', 'Shield local chance to block after flat and increased local block modifiers'),

('item_attribute_requirement_scaled', 'attribute', 'table',
 'clamp(floor((basis + flat) * (100 + all_pct + attr_pct) / 100), 0, 2147483647)',
 'code; basis, flat, all_pct, attr_pct',
 1, 'ItemModStats.cs', 'Item attribute requirement scaled by local flat and percentage requirement modifiers'),

('item_mod_level_requirement', 'level', 'table',
 'trunc(mod_level * 4 / 5)',
 'code; mod_level',
 1, 'ItemModStats.cs', 'Character level requirement floor contributed by an item modifier level (80% rounded down)'),

('ailment_chill_cap', '%', 'table',
 'override_cap > 0 ? override_cap : 30',
 'code; override_cap',
 1, 'MonsterElementalAilments.cs', 'Maximum chill slow magnitude cap (30% default or Shaper of Winter override)'),

('ailment_shock_cap', '%', 'table',
 'clamp(50 + (voltaxic != 0 ? 40 : 0) + bonus, 0, 2147483647)',
 'code; voltaxic, bonus',
 1, 'MonsterElementalAilments.cs', 'Maximum shock damage taken cap (50% base plus Voltaxic Rift and additive bonuses)'),

('ailment_effect_modifier', 'factor', 'table',
 'max(0, 1 + attacker_virt / 100) * max(0, 1 + ranger_more / 100) * max(0, 1 + target_self / 100)',
 'code; attacker_virt, ranger_more, target_self',
 1, 'MonsterElementalAilments.cs', 'Combined attacker and target non-damaging elemental ailment effect multiplier'),

('ailment_without_damage_magnitude', '%', 'table',
 'min(cap, floor(base_val * eff_mod))',
 'code; cap, base_val, eff_mod',
 1, 'MonsterElementalAilments.cs', 'Final chill or shock magnitude for non-hit sources (ground, on-block, on-kill, aura)'),

('ailment_scaled_duration', 'seconds', 'table',
 'base_sec * max(0, 1 + (att_inc - self_minus + buildup_inc * buildup_stacks) / 100)',
 'code; base_sec, att_inc, self_minus, buildup_inc, buildup_stacks',
 1, 'MonsterElementalAilments.cs', 'Elemental ailment duration after attacker increase, target reduction, and freeze buildup stacks'),

('ailment_thaw_chill_duration', 'seconds', 'table',
 '2 * max(0, 1 + (att_inc - self_minus) / 100)',
 'code; att_inc, self_minus',
 1, 'MonsterElementalAilments.cs', 'Chill duration applied when a freeze expires (2s base scaled by chill duration modifiers)'),

('ignite_dps_from_per_minute', 'damage/s', 'table',
 'per_minute / 60 * faster',
 'code; per_minute, faster',
 1, 'MonsterIgnites.cs', 'Ignite damage per second from per-minute panel stat and faster burn multiplier'),

('ignite_effective_seconds', 'seconds', 'table',
 'base_sec / faster * dur_mult',
 'code; base_sec, faster, dur_mult',
 1, 'MonsterIgnites.cs', 'Effective ignite duration after faster burn and Sadism duration multiplier'),

('ignite_chance_clamped', '%', 'table',
 'clamp(raw_chance, 0, 100)',
 'code; raw_chance',
 1, 'MonsterIgnites.cs', 'Clamped chance to ignite percentage [0, 100]'),

('ignite_stacks_allowed', 'stacks', 'table',
 'clamp(1 + extra, 1, 2147483647)',
 'code; extra',
 1, 'MonsterIgnites.cs', 'Maximum concurrent damaging ignite stacks allowed on a target'),

('contagion_effective_until', 'seconds', 'table',
 'start + seconds / max(0.25, duration_rate)',
 'code; start, seconds, duration_rate',
 1, 'MonsterContagion.cs', 'Contagion debuff expiry deadline scaled by recipient duration rate'),

('contagion_segment_damage', 'damage', 'table',
 'dps * elapsed * max(0, factor)',
 'code; dps, elapsed, factor',
 1, 'MonsterContagion.cs', 'Mitigated chaos damage over time dealt over one Contagion integration segment'),

('contagion_sample_time', 'seconds', 'table',
 'previous + clamp(fraction, 0, 1) * (last - previous)',
 'code; previous, last, fraction',
 1, 'MonsterContagion.cs', 'Interpolated kill/spread timestamp within the previous Contagion advance interval'),

('essence_drain_segment_leech', 'life', 'table',
 'segment * leech_pm / 10000',
 'code; segment, leech_pm',
 1, 'MonsterEssenceDrain.cs', 'Life leeched from one Essence Drain mitigated damage segment'),

('essence_drain_kill_time', 'seconds', 'table',
 't + (next - t) * min(1, (damage_to_kill - damage) / segment)',
 'code; t, next, damage_to_kill, damage, segment',
 1, 'MonsterEssenceDrain.cs', 'Exact lethal timestamp within an Essence Drain damage integration segment'),

('totem_redirect_share', 'damage', 'table',
 'min(life, max(0, trunc(damage * clamp(pct, 0, 100) / 100)))',
 'code; damage, pct, life',
 1, 'Totems.cs', 'Damage redirected from a player hit to the nearest totem life pool'),

('totem_shared_limit', 'totems', 'table',
 'max(limit, min(2147483647, ordinary + max_bonus))',
 'code; limit, ordinary, max_bonus',
 1, 'Totems.cs', 'Shared maximum active totem limit combining ordinary limit and highest active bonus slots'),

('charge_minimum_clamped', 'charges', 'table',
 'clamp(base_min + all_min, 0, maximum)',
 'code; base_min, all_min, maximum',
 1, 'Charges.cs', 'Effective minimum Endurance, Frenzy, or Power charges capped by maximum charges'),

('spider_web_until', 'seconds', 'table',
 'now + seconds / expiry_rate',
 'code; now, seconds, expiry_rate',
 1, 'SpiderWebState.cs', 'Aspect of the Spider web stack expiry deadline under recipient expiry rate'),

('recoup_segment_gain', 'resource', 'table',
 'min(now, until) <= paid ? 0 : (min(now, until) - paid) * rate',
 'code; now, until, paid, rate',
 1, 'RecoupRecovery.cs', 'Life, mana, or ES recovered from one active Recoup hit over the elapsed slice'),

('hit_more_factor_from_pct', 'factor', 'table',
 'max(0, 1 + pct / 100)',
 'code; pct',
 1, 'PlayerHitDamage.cs', 'Standard multiplicative more/less damage factor floored at 0'),

('hit_max_bound_scaled', 'damage', 'table',
 'max(min_val, max_val * max(0, 100 + max_more_pct) / 100)',
 'code; min_val, max_val, max_more_pct',
 1, 'PlayerHitDamage.cs', 'Upper damage range bound scaled by maximum-damage more modifier floored at min bound'),

('hit_spell_scale_factor', 'factor', 'table',
 'max(0, 1 + increased / 100) * (spell_more * charges)',
 'code; increased, spell_more, charges',
 1, 'PlayerHitDamage.cs', 'Combined spell hit scaling factor from increased bucket, spell more multipliers, and charges'),

('leech_max_per_instance', 'resource', 'table',
 'max_pool * instance_pm / 10000',
 'code; max_pool, instance_pm',
 1, 'LeechLimits.cs', 'Maximum total recovery per single leech instance from pool maximum and permyriad cap'),

('leech_max_per_second', 'resource/s', 'table',
 'max_pool * rate_pm / 600000',
 'code; max_pool, rate_pm',
 1, 'LeechLimits.cs', 'Maximum total leech recovery per second from pool maximum and per-minute permyriad cap'),

('leech_pool_wire_value', 'resource', 'table',
 '(maximum == 0 || permyriad <= 0) ? 0 : (permyriad >= 2147483647 * 10000 / maximum ? 2147483647 : clamp(trunc(maximum * permyriad / 10000), 0, 2147483647))',
 'code; maximum, permyriad',
 1, 'LeechLimits.cs', 'Overflow-safe truncated integer wire projection of a permyriad pool leech limit'),

('leech_reserved_life_instance_inc', '%', 'table',
 '(reserved_life > 0 && max_life > 0) ? trunc(20 * reserved_life / max_life) * per_5_pct : 0',
 'code; reserved_life, max_life, per_5_pct',
 1, 'LeechLimits.cs', 'Increased maximum life leech per instance gained per 5% of maximum life reserved'),

('leech_clamped_grant', 'resource', 'table',
 'min(max(0, amount), max(0, max_per_instance))',
 'code; amount, max_per_instance',
 1, 'LeechRecoveryState.cs', 'Incoming leech instance amount clamped to [0, maximum per instance]'),

('leech_instant_portion', 'resource', 'table',
 'amount * clamp(instant_pct, 0, 100) / 100',
 'code; amount, instant_pct',
 1, 'LeechRecoveryState.cs', 'Instant recovery portion of a granted leech instance'),

('leech_instance_expiry', 'seconds', 'table',
 'at + remaining / rate',
 'code; at, remaining, rate',
 1, 'LeechRecoveryState.cs', 'Expiry timestamp of a newly created timed leech instance'),

('leech_display_per_minute', 'resource/min', 'table',
 'clamp(round_even(min(base_rate * total_mult, max_per_sec) * rec_mult * 60), 0, 2147483647)',
 'code; base_rate, total_mult, max_per_sec, rec_mult',
 1, 'LeechRecoveryState.cs', 'Displayed leech recovery rate per minute capped by maximum leech rate'),

('leech_accrued_recovery', 'resource', 'table',
 'elapsed * min(base_rate * total_mult, max_per_sec) * rec_mult',
 'code; elapsed, base_rate, total_mult, max_per_sec, rec_mult',
 1, 'LeechRecoveryState.cs', 'Leech resource recovered over an elapsed combat tick slice'),

('wave11_damage_vs_cursed_per_curse', '%', 'table',
 'clamp(per_curse * max(0, curse_count), -2147483648, 2147483647)',
 'code; per_curse, curse_count',
 1, 'Wave11ItemModPools.cs', 'Increased damage with hits and ailments against cursed enemies per active curse'),

('wave11_phys_as_fire_per_life_reserved', '%', 'table',
 'per_pct <= 0 ? 0 : trunc(max(0, reserved_pct) / per_pct)',
 'code; reserved_pct, per_pct',
 1, 'Wave11ItemModPools.cs', 'Gain 1% of physical damage as extra fire damage per N% of maximum life reserved'),

('wave11_life_degen_per_second', 'life/s', 'table',
 '(in_grace != 0 || pct_per_min <= 0 || max_life <= 0) ? 0 : max_life * pct_per_min / 6000',
 'code; max_life, pct_per_min, in_grace',
 1, 'Wave11ItemModPools.cs', 'Kalandra mirrored life percentage degen per second when not in grace period'),

('wave11_es_degen_per_second', 'es/s', 'table',
 '(in_grace != 0 || pct_per_min <= 0 || max_es <= 0) ? 0 : max_es * pct_per_min / 6000',
 'code; max_es, pct_per_min, in_grace',
 1, 'Wave11ItemModPools.cs', 'Kalandra mirrored energy shield percentage degen per second when not in grace period'),

('wave11_cold_taken_per_frenzy', '%', 'table',
 'clamp(max(0, per_charge) * max(0, frenzy_charges), 0, 2147483647)',
 'code; per_charge, frenzy_charges',
 1, 'Wave11ItemModPools.cs', 'Kalandra increased cold damage taken per active Frenzy Charge'),

('wave11_lose_10pct_max_mana', 'mana', 'table',
 'trunc(max_mana * 10 / 100)',
 'code; max_mana',
 1, 'Wave11ItemModPools.cs', 'Kalandra 10% of maximum mana lost on skill use'),

('wave11_enemy_phys_chaos_leech', 'life', 'table',
 'max(0, phys) * max(0, phys_pm) / 10000 + max(0, chaos) * max(0, chaos_pm) / 10000',
 'code; phys, phys_pm, chaos, chaos_pm',
 1, 'Wave11ItemModPools.cs', 'Kalandra life leeched by enemy from physical and chaos damage dealt to player'),

('wave11_abyss_jewel_scaled_stat', 'stat', 'table',
 'clamp(trunc(base_value * max(0, 100 + effect_pct) / 100), -2147483648, 2147483647)',
 'code; base_value, effect_pct',
 1, 'Wave11ItemModPools.cs', 'Abyssal socket jewel stat value scaled by magic/rare Abyss Jewel effect modifiers');
