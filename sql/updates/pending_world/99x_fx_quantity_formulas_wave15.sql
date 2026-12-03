-- Formulas into tables, fifteenth set (Wave 15 — 70 new compiled table formulas: 26 Wave 13 Character Passive & Atlas
-- Keystone formulas + 44 Core Combat, Ailment, Conversion, Leech, Proxy, Minion, Warcry, Aura & Charge formulas: 420 -> 490).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('wave13_link_mana_cost', 'mana', 'table',
 'base_cost <= 0 ? 0 : clamp(trunc(base_cost * 100 / max(1, 100 + efficiency_pct)), 0, 2147483647)',
 'code; base_cost, efficiency_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Effective mana cost of Link skills with mana cost efficiency'),

('wave13_corpse_spawn_life', 'life', 'table',
 'base_life <= 0 ? 0 : clamp(trunc(base_life * max(0, 100 + inc_pct) / 100), 1, 2147483647)',
 'code; base_life, inc_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Maximum life of spawned corpses with increased corpse life'),

('wave13_vaal_soul_req', 'souls', 'table',
 'base_souls <= 0 ? 0 : clamp(trunc(base_souls * max(1, 100 + more_pct) / 100), 1, 2147483647)',
 'code; base_souls, more_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Vaal skill soul requirement with final modifier (Priest of Yaomac)'),

('wave13_vaal_stored_uses', 'uses', 'table',
 'max(1, base_uses + bonus_uses)',
 'code; base_uses, bonus_uses',
 1, 'Wave13PassiveAndAtlas.cs', 'Maximum stored uses for Vaal skills (Priest of Kopec)'),

('wave13_vaal_damage_per_soul', 'percent', 'table',
 'clamp(max(0, souls_required) * max(0, per_soul_pct), 0, 2147483647)',
 'code; souls_required, per_soul_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Vaal skill more damage percent per soul required (Priest of Kopec)'),

('wave13_vaal_aura_effect', 'percent', 'table',
 'max(0, base_effect + bonus_pct)',
 'code; base_effect, bonus_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Effective aura multiplier for Vaal aura skills (Priest of Kamasa)'),

('wave13_vaal_souls_per_sec', 'souls/s', 'table',
 'max(0, per_minute) / 60',
 'code; per_minute',
 1, 'Wave13PassiveAndAtlas.cs', 'Passive Vaal souls gained per second from per-minute stat'),

('wave13_scarab_effect_empty_slots', 'percent', 'table',
 'max(0, per_empty_slot) * clamp(empty_slots, 0, 5)',
 'code; per_empty_slot, empty_slots',
 1, 'Wave13PassiveAndAtlas.cs', 'Increased scarab effect per empty map device slot (Eye of the Djinn)'),

('wave13_uber_boss_damage_taken', 'damage', 'table',
 'max(0, damage) * max(0, 100 + taken_final_pct) / 100',
 'code; damage, taken_final_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Uber Pinnacle Boss keystone effective damage taken multiplier'),

('wave13_growing_hordes_pack_size', 'percent', 'table',
 'clamp(scarab_count, 0, 5) * max(0, pack_per_scarab)',
 'code; scarab_count, pack_per_scarab',
 1, 'Wave13PassiveAndAtlas.cs', 'Pack size bonus per scarab from Growing Hordes keystone'),

('wave13_invitation_mod_effect', 'percent', 'table',
 'max(0, base_effect + bonus_pct)',
 'code; base_effect, bonus_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Eldritch/Pinnacle invitation modifier effect (Height of Hubris)'),

('wave13_invitation_quantity', 'percent', 'table',
 'max(0, base_qty + bonus_pct)',
 'code; base_qty, bonus_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Maven invitation item quantity bonus (Captivated Interest)'),

('wave13_sulphite_vein_max_res', 'percent', 'table',
 'max(0, per_vein) * clamp(veins, 0, 3)',
 'code; per_vein, veins',
 1, 'Wave13PassiveAndAtlas.cs', 'Max elemental resistance bonus per sulphite vein mined (Packed with Energy)'),

('wave13_sulphite_vein_damage', 'percent', 'table',
 'max(0, per_vein) * clamp(veins, 0, 3)',
 'code; per_vein, veins',
 1, 'Wave13PassiveAndAtlas.cs', 'Increased damage bonus per sulphite vein mined (Packed with Energy)'),

('wave13_sulphite_vein_move_speed', 'percent', 'table',
 'max(0, per_vein) * clamp(veins, 0, 3)',
 'code; per_vein, veins',
 1, 'Wave13PassiveAndAtlas.cs', 'Increased movement speed bonus per sulphite vein mined (Packed with Energy)'),

('wave13_sulphite_boss_grant', 'sulphite', 'table',
 'tier >= 11 ? max(0, red_val) : (tier >= 6 ? max(0, yellow_val) : max(0, white_val))',
 'code; tier, white_val, yellow_val, red_val',
 1, 'Wave13PassiveAndAtlas.cs', 'Sulphite granted on defeating map boss by map tier (Sulphite Infusion)'),

('wave13_scarab_drop_weight', 'weight', 'table',
 'max(0, base_weight) * max(0, 100 + more_likely_pct) / 100',
 'code; base_weight, more_likely_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Scarab category drop weight adjusted by Atlas more-likely percentage'),

('wave13_permillage_chance', 'chance', 'table',
 'clamp(permillage, 0, 1000) / 1000',
 'code; permillage',
 1, 'Wave13PassiveAndAtlas.cs', 'Convert permillage (1/1000) Atlas drop stat to 0..1 probability'),

('wave13_permyriad_chance', 'chance', 'table',
 'clamp(permyriad, 0, 10000) / 10000',
 'code; permyriad',
 1, 'Wave13PassiveAndAtlas.cs', 'Convert permyriad (1/10000) Atlas drop stat to 0..1 probability'),

('wave13_percent_chance_clamped', 'percent', 'table',
 'clamp(raw_pct, 0, 100)',
 'code; raw_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Clamped percentage chance 0..100%'),

('wave13_encounter_spawn_chance', 'percent', 'table',
 'blocked != 0 ? 0 : clamp(base_chance + extra_chance, 0, 100)',
 'code; base_chance, extra_chance, blocked',
 1, 'Wave13PassiveAndAtlas.cs', 'Effective extra content spawn chance respecting Atlas content blocks'),

('wave13_abyss_chance_from_pack_size', 'percent', 'table',
 'trunc(max(0, pack_size) / 2) * max(0, per_2_pack)',
 'code; pack_size, per_2_pack',
 1, 'Wave13PassiveAndAtlas.cs', 'Additional Abyss spawn chance per 2% pack size (Underground Kingdom)'),

('wave13_ultimatum_round_radius', 'units', 'table',
 'max(0, base_radius) * max(0.1, (100 + per_round_pct * max(0, round_index)) / 100)',
 'code; base_radius, per_round_pct, round_index',
 1, 'Wave13PassiveAndAtlas.cs', 'Ultimatum arena radius scaling per round (Stand Your Ground)'),

('wave13_ultimatum_ruin_damage', 'damage', 'table',
 'max(0, damage) * max(0, 100 + more_pct) / 100',
 'code; damage, more_pct',
 1, 'Wave13PassiveAndAtlas.cs', 'Ultimatum monster damage multiplier (Ruinous Wager)'),

('wave13_all_gateways_allocated', 'flag', 'table',
 'gateways_allocated >= max(1, required_gateways) ? 1 : 0',
 'code; gateways_allocated, required_gateways',
 1, 'Wave13PassiveAndAtlas.cs', 'Whether all Atlas Gateways are allocated (The Seventh Gate / Bold Undertakings)'),

('wave13_azmeri_boss_dust_active', 'flag', 'table',
 'threshold > 0 && remaining_monsters < threshold ? 1 : 0',
 'code; remaining_monsters, threshold',
 1, 'Wave13PassiveAndAtlas.cs', 'Whether Thorough Exploration boss empowerment threshold is met'),

('wave15_conversion_portion', 'damage', 'table',
 'max(0, damage) * clamp(pct, 0, 100) / 100',
 'code; damage, pct',
 1, 'Wave15QuantityFormulas.cs', 'Converted damage portion for a clamped 0..100% conversion share'),

('wave15_added_as_extra', 'damage', 'table',
 'max(0, base_dmg) * max(0, extra_pct) / 100',
 'code; base_dmg, extra_pct',
 1, 'Wave15QuantityFormulas.cs', 'Damage gained as extra elemental or chaos percentage'),

('wave15_penetrated_resistance', 'percent', 'table',
 'min(res, max_res) - max(0, pen)',
 'code; res, max_res, pen',
 1, 'Wave15QuantityFormulas.cs', 'Effective enemy resistance after clamping to max cap and subtracting penetration'),

('wave15_inverted_resistance', 'percent', 'table',
 'invert_flag != 0 ? -effective_res : effective_res',
 'code; effective_res, invert_flag',
 1, 'Wave15QuantityFormulas.cs', 'Resistance after optional resistance inversion mastery/effect'),

('wave15_scorch_effect', 'percent', 'table',
 'threshold <= 0 || damage <= 0 ? 0 : clamp(trunc(50 * pow(damage / threshold, 0.4) * max(0, 100 + effect_pct) / 100), 0, 30)',
 'code; damage, threshold, effect_pct',
 1, 'Wave15QuantityFormulas.cs', 'Scorch elemental resistance reduction magnitude (0..30%)'),

('wave15_brittle_effect', 'permyriad', 'table',
 'threshold <= 0 || damage <= 0 ? 0 : clamp(trunc(1000 * pow(damage / threshold, 0.4) * max(0, 100 + effect_pct) / 100), 0, 600)',
 'code; damage, threshold, effect_pct',
 1, 'Wave15QuantityFormulas.cs', 'Brittle base critical strike chance addition in permyriad (0..6.00%)'),

('wave15_sap_effect', 'percent', 'table',
 'threshold <= 0 || damage <= 0 ? 0 : clamp(trunc(33 * pow(damage / threshold, 0.4) * max(0, 100 + effect_pct) / 100), 0, 20)',
 'code; damage, threshold, effect_pct',
 1, 'Wave15QuantityFormulas.cs', 'Sap less damage dealt magnitude (0..20%)'),

('wave15_bleed_base_dps', 'dps', 'table',
 'max(0, phys_hit) * ((moving != 0 || aggravated != 0) ? 2.1 : 0.7)',
 'code; phys_hit, moving, aggravated',
 1, 'Wave15QuantityFormulas.cs', 'Base bleeding DPS (70% stationary, 210% moving or aggravated)'),

('wave15_bleed_duration_sec', 'seconds', 'table',
 '5 * max(0.05, (100 + inc_pct) / 100) / max(0.1, (100 + faster_pct) / 100)',
 'code; inc_pct, faster_pct',
 1, 'Wave15QuantityFormulas.cs', 'Effective bleeding duration with increased duration and faster bleed rate'),

('wave15_ignite_base_dps', 'dps', 'table',
 'max(0, base_hit) * 0.9 * max(0, 100 + inc_pct) / 100 * max(0, 100 + dot_multi) / 100',
 'code; base_hit, inc_pct, dot_multi',
 1, 'Wave15QuantityFormulas.cs', 'Ignite base DPS (90% of base damage) scaled by increased damage and fire DoT multi'),

('wave15_poison_base_dps', 'dps', 'table',
 'max(0, phys_chaos_hit) * 0.3 * max(0, 100 + inc_pct) / 100 * max(0, 100 + dot_multi) / 100',
 'code; phys_chaos_hit, inc_pct, dot_multi',
 1, 'Wave15QuantityFormulas.cs', 'Poison stack base DPS (30% of phys+chaos hit) scaled by increased and chaos DoT multi'),

('wave15_dot_multi_factor', 'factor', 'table',
 'max(0, 100 + dot_multi) / 100',
 'code; dot_multi',
 1, 'Wave15QuantityFormulas.cs', 'Damage over time multiplier factor from summed +DoT multi'),

('wave15_leech_instance_rate', 'per_sec', 'table',
 'max(0, max_pool) * max(0, rate_pct) / 100 * max(0, 100 + inc_per_inst_pct) / 100',
 'code; max_pool, rate_pct, inc_per_inst_pct',
 1, 'Wave15QuantityFormulas.cs', 'Single leech instance recovery rate per second (default 2% of max pool)'),

('wave15_leech_total_cap', 'per_sec', 'table',
 'max(0, max_pool) * max(0, base_cap_pct) / 100 * max(0, 100 + max_recovery_inc_pct) / 100',
 'code; max_pool, base_cap_pct, max_recovery_inc_pct',
 1, 'Wave15QuantityFormulas.cs', 'Total leech recovery cap per second (20% life / 10% ES base)'),

('wave15_leech_instance_duration', 'seconds', 'table',
 'inst_rate <= 0 ? 0 : min(5, max(0, hit_dmg) * max(0, leech_pct) / 100 / inst_rate)',
 'code; hit_dmg, leech_pct, inst_rate',
 1, 'Wave15QuantityFormulas.cs', 'Leech instance duration capped at 5 seconds'),

('wave15_life_gain_on_hit_total', 'life', 'table',
 'trunc(max(0, lgoh) * max(0, hits) * max(0, 100 + recovery_rate_pct) / 100)',
 'code; lgoh, hits, recovery_rate_pct',
 1, 'Wave15QuantityFormulas.cs', 'Instant life gained on hit across hits adjusted by recovery rate'),

('wave15_totem_max_count', 'count', 'table',
 'max(1, base_cap + extra_totems + (ancestral_bond != 0 ? 1 : 0))',
 'code; base_cap, extra_totems, ancestral_bond',
 1, 'Wave15QuantityFormulas.cs', 'Maximum simultaneous totems including Ancestral Bond bonus'),

('wave15_totem_placement_sec', 'seconds', 'table',
 'max(0.05, base_sec / max(0.1, (100 + speed_inc_pct) / 100))',
 'code; base_sec, speed_inc_pct',
 1, 'Wave15QuantityFormulas.cs', 'Totem placement time in seconds'),

('wave15_trap_max_count', 'count', 'table',
 'max(1, base_cap + extra_traps)',
 'code; base_cap, extra_traps',
 1, 'Wave15QuantityFormulas.cs', 'Maximum simultaneous active traps (base 15 + bonuses)'),

('wave15_trap_throw_sec', 'seconds', 'table',
 'max(0.05, base_sec / max(0.1, (100 + throw_speed_pct) / 100))',
 'code; base_sec, throw_speed_pct',
 1, 'Wave15QuantityFormulas.cs', 'Trap throwing time in seconds'),

('wave15_mine_max_count', 'count', 'table',
 'max(1, base_cap + extra_mines)',
 'code; base_cap, extra_mines',
 1, 'Wave15QuantityFormulas.cs', 'Maximum simultaneous active mines (base 15 + bonuses)'),

('wave15_mine_detonation_speed', 'seconds', 'table',
 'max(0.03, base_sec / max(0.1, (100 + det_speed_pct) / 100))',
 'code; base_sec, det_speed_pct',
 1, 'Wave15QuantityFormulas.cs', 'Mine detonation sequence interval in seconds'),

('wave15_brand_max_count', 'count', 'table',
 'max(1, base_cap + extra_brands)',
 'code; base_cap, extra_brands',
 1, 'Wave15QuantityFormulas.cs', 'Maximum active brands (base 3 + Runebinder/bonuses)'),

('wave15_brand_activation_sec', 'seconds', 'table',
 'max(0.05, base_sec / max(0.1, (100 + freq_inc_pct) / 100))',
 'code; base_sec, freq_inc_pct',
 1, 'Wave15QuantityFormulas.cs', 'Brand activation frequency interval in seconds'),

('wave15_minion_effective_life', 'life', 'table',
 'base_life <= 0 ? 1 : clamp(trunc(trunc(base_life * max(1, 100 + inc_pct) / 100) * max(1, 100 + more_pct) / 100), 1, 2147483647)',
 'code; base_life, inc_pct, more_pct',
 1, 'Wave15QuantityFormulas.cs', 'Minion maximum life with increased and more life modifiers'),

('wave15_minion_effective_damage', 'damage', 'table',
 'max(0, base_dmg) * max(0, 100 + inc_pct) / 100 * max(0, 100 + more_pct) / 100',
 'code; base_dmg, inc_pct, more_pct',
 1, 'Wave15QuantityFormulas.cs', 'Minion damage scaled by increased and more minion damage'),

('wave15_minion_effective_res', 'percent', 'table',
 'clamp(base_res + bonus_res, -200, clamp(max_res, 0, 90))',
 'code; base_res, bonus_res, max_res',
 1, 'Wave15QuantityFormulas.cs', 'Minion resistance clamped to maximum resistance cap (up to 90%)'),

('wave15_warcry_effective_power', 'power', 'table',
 'max(max(0, raw_power), max(0, min_power))',
 'code; raw_power, min_power',
 1, 'Wave15QuantityFormulas.cs', 'Warcry power honoring minimum power mastery/ascendancy floor'),

('wave15_warcry_buff_effect', 'factor', 'table',
 'trunc(max(0, power) / 5) * max(0, per_5_pct) * max(0, 100 + buff_eff_inc) / 100',
 'code; power, per_5_pct, buff_eff_inc',
 1, 'Wave15QuantityFormulas.cs', 'Warcry buff strength from power steps and increased warcry buff effect'),

('wave15_warcry_cooldown_sec', 'seconds', 'table',
 'max(0.25, base_sec / max(0.1, (100 + cdr_pct) / 100))',
 'code; base_sec, cdr_pct',
 1, 'Wave15QuantityFormulas.cs', 'Warcry cooldown in seconds with warcry cooldown recovery rate'),

('wave15_aura_effective_radius', 'units', 'table',
 'max(1, base_radius * sqrt(max(0.1, (100 + aoe_inc_pct) / 100)))',
 'code; base_radius, aoe_inc_pct',
 1, 'Wave15QuantityFormulas.cs', 'Aura radius scaled by square root of area of effect multiplier'),

('wave15_aura_scaled_stat', 'stat', 'table',
 'trunc(base_val * max(0, 100 + effect_inc_pct) / 100)',
 'code; base_val, effect_inc_pct',
 1, 'Wave15QuantityFormulas.cs', 'Aura granted stat scaled by increased effect of non-curse auras'),

('wave15_curse_scaled_stat', 'stat', 'table',
 'trunc(trunc(base_val * max(0, 100 + effect_inc_pct) / 100) * clamp(100 - boss_less_pct, 0, 100) / 100)',
 'code; base_val, effect_inc_pct, boss_less_pct',
 1, 'Wave15QuantityFormulas.cs', 'Curse stat scaled by curse effect and boss curse resistance'),

('wave15_curse_limit', 'count', 'table',
 'max(1, 1 + extra_curses)',
 'code; extra_curses',
 1, 'Wave15QuantityFormulas.cs', 'Maximum simultaneous curses on an enemy'),

('wave15_projectile_count', 'count', 'table',
 'max(1, base_proj + extra_proj)',
 'code; base_proj, extra_proj',
 1, 'Wave15QuantityFormulas.cs', 'Total projectiles fired by a skill'),

('wave15_projectile_speed', 'units/s', 'table',
 'max(1, base_speed * max(0.1, (100 + inc_pct) / 100) * max(0.1, (100 + more_pct) / 100))',
 'code; base_speed, inc_pct, more_pct',
 1, 'Wave15QuantityFormulas.cs', 'Effective projectile speed in units/sec'),

('wave15_chain_remaining', 'count', 'table',
 'max(0, base_chains + extra_chains)',
 'code; base_chains, extra_chains',
 1, 'Wave15QuantityFormulas.cs', 'Total chains for chaining projectiles or skills'),

('wave15_pierce_targets', 'count', 'table',
 'max(0, base_pierce + extra_pierce)',
 'code; base_pierce, extra_pierce',
 1, 'Wave15QuantityFormulas.cs', 'Total pierce targets for projectile skills'),

('wave15_skill_mana_cost', 'mana', 'table',
 'max(0, trunc(trunc(max(0, base_cost) * max(0, cost_mult_pct) / 100) * max(0, 100 + inc_pct) / 100) + flat_delta)',
 'code; base_cost, cost_mult_pct, inc_pct, flat_delta',
 1, 'Wave15QuantityFormulas.cs', 'Effective skill mana cost after support multipliers, increased cost, and flat -mana cost'),

('wave15_elusive_effect_at_age', 'percent', 'table',
 'max(0, trunc(max(0, initial_eff) - max(0, age_sec) * max(1, decay_per_sec)))',
 'code; initial_eff, age_sec, decay_per_sec',
 1, 'Wave15QuantityFormulas.cs', 'Decaying Elusive buff effect percentage over time'),

('wave15_fortify_mitigation_pct', 'percent', 'table',
 'clamp(stacks, 0, clamp(max_stacks, 0, 100))',
 'code; stacks, max_stacks',
 1, 'Wave15QuantityFormulas.cs', 'Fortification hit damage reduction percentage (1% per stack up to max stacks)'),

('wave15_endurance_pdr_pct', 'percent', 'table',
 'clamp(max(0, charges) * max(0, per_charge), 0, 90)',
 'code; charges, per_charge',
 1, 'Wave15QuantityFormulas.cs', 'Additional physical damage reduction from Endurance Charges'),

('wave15_frenzy_speed_pct', 'percent', 'table',
 'max(0, charges) * max(0, per_charge)',
 'code; charges, per_charge',
 1, 'Wave15QuantityFormulas.cs', 'Attack and cast speed bonus from Frenzy Charges'),

('wave15_power_crit_pct', 'percent', 'table',
 'max(0, charges) * max(0, per_charge)',
 'code; charges, per_charge',
 1, 'Wave15QuantityFormulas.cs', 'Increased critical strike chance bonus from Power Charges');
