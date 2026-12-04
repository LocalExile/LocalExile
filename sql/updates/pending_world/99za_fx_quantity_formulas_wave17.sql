-- Formulas into tables, wave 17 (80 live-wired compiled table formulas).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('wave17_monster_armour_pdr', 'percent', 'table',
 '(armour <= 0 || raw_phys <= 0) ? 0 : (100 * armour / (armour + 5 * raw_phys))',
 'code; armour, raw_phys',
 1, 'HitMitigation.cs', 'Monster 3.16+ armour physical damage reduction percentage'),

('wave17_armour_share_rating', 'armour', 'table',
 'trunc(armour * share_pct / 100)',
 'code; armour, share_pct',
 1, 'PlayerHitMitigation.cs', 'Portion of player armour applied to non-physical hits'),

('wave17_player_armour_pdr', 'percent', 'table',
 '(armour <= 0 || raw_dmg <= 0) ? 0 : clamp(trunc(100 * armour / (armour + 5 * raw_dmg)), 0, 90)',
 'code; armour, raw_dmg',
 1, 'PlayerHitMitigation.cs', 'Player armour physical damage reduction capped at 90%'),

('wave17_evasion_hit_chance', 'percent', 'table',
 'accuracy <= 0 ? 5 : clamp(round(125 * accuracy / (accuracy + pow(max(0, evasion) * 0.2, 0.9))), 5, 100)',
 'code; accuracy, evasion',
 1, 'Combat.cs', 'PoE 3.16+ attacker hit chance against evasion (5%..100%)'),

('wave17_suppression_prevent_pct', 'percent', 'table',
 'clamp(50 + bonus_pct, 0, 100)',
 'code; bonus_pct',
 1, 'PlayerHitMitigation.cs', 'Spell suppression damage prevented percentage'),

('wave17_suppressed_damage', 'damage', 'table',
 'damage <= 0 ? 0 : trunc(damage * clamp(100 - prevent_pct, 0, 100) / 100)',
 'code; damage, prevent_pct',
 1, 'PlayerHitMitigation.cs', 'Damage remaining after spell suppression'),

('wave17_block_effective_chance', 'percent', 'table',
 'clamp(glancing != 0 ? raw_block * 2 : raw_block, 0, clamp(max_block, 0, 90))',
 'code; raw_block, max_block, glancing',
 1, 'PlayerHitMitigation.cs', 'Effective block chance with Glancing Blows and cap'),

('wave17_glancing_block_taken', 'damage', 'table',
 'damage <= 0 ? 0 : trunc(damage * clamp(taken_pct, 0, 100) / 100)',
 'code; damage, taken_pct',
 1, 'PlayerHitMitigation.cs', 'Damage taken from blocked hit under Glancing Blows (65% default)'),

('wave17_ward_restore_sec', 'seconds', 'table',
 'max(0.1, base_sec / max(0.1, (100 + faster_pct) / 100))',
 'code; base_sec, faster_pct',
 1, 'Combat.cs', 'Ward restoration delay with faster restoration'),

('wave17_ward_absorb', 'damage', 'table',
 'min(max(0, damage), max(0, ward))',
 'code; damage, ward',
 1, 'Combat.cs', 'Hit damage absorbed by active Ward'),

('wave17_overcap_resistance', 'percent', 'table',
 'max(0, uncapped - min(90, max_res))',
 'code; uncapped, max_res',
 1, 'ResistanceOvercap.cs', 'Overcapped resistance above capped maximum'),

('wave17_recoup_total', 'life', 'table',
 'max(0, hit_taken) * max(0, recoup_pct) / 100 * max(0, 100 + recovery_rate_pct) / 100',
 'code; hit_taken, recoup_pct, recovery_rate_pct',
 1, 'Combat.cs', 'Total life/mana/ES recouped over duration from a hit'),

('wave17_recoup_per_sec', 'life/s', 'table',
 'duration_sec <= 0 ? 0 : max(0, total_recoup) / duration_sec',
 'code; total_recoup, duration_sec',
 1, 'Combat.cs', 'Per-second recoup recovery rate (4s default, 3s with mastery)'),

('wave17_reflected_damage', 'damage', 'table',
 'max(0, hit_dmg) * max(0, reflect_pct) / 100 * max(0, 100 + reduced_taken_pct) / 100',
 'code; hit_dmg, reflect_pct, reduced_taken_pct',
 1, 'ReflectAndThorns.cs', 'Effective reflected damage after reduced reflected damage taken'),

('wave17_damage_shift_portion', 'damage', 'table',
 'max(0, raw_dmg) * clamp(shift_pct, 0, 100) / 100',
 'code; raw_dmg, shift_pct',
 1, 'PlayerDamageTaken.cs', 'Portion of incoming damage shifted to another damage type'),

('wave17_petrified_prevented', 'damage', 'table',
 'life_loss <= 0 ? 0 : trunc(life_loss * clamp(prevent_pct, 0, 80) / 100)',
 'code; life_loss, prevent_pct',
 1, 'PetrifiedBlood.cs', 'Hit life loss prevented and deferred into Petrified Blood DoT'),

('wave17_petrified_dot_dps', 'damage/s', 'table',
 'duration_sec <= 0 ? 0 : max(0, prevented) * max(0, loss_pct) / 100 / duration_sec',
 'code; prevented, loss_pct, duration_sec',
 1, 'PetrifiedBlood.cs', 'Petrified Blood deferred life loss per second'),

('wave17_mind_over_matter_split', 'damage', 'table',
 'min(max(0, avail_mana), trunc(max(0, damage) * clamp(mom_pct, 0, 100) / 100))',
 'code; damage, mom_pct, avail_mana',
 1, 'PlayerDamageTaken.cs', 'Damage taken from Mana before Life under Mind over Matter'),

('wave17_es_recharge_rate', 'es/s', 'table',
 'max(0, max_es) * max(0, base_pct) / 100 * max(0, 100 + inc_rate_pct) / 100',
 'code; max_es, base_pct, inc_rate_pct',
 1, 'Combat.cs', 'Energy shield recharge per second (base 33% / s)'),

('wave17_es_recharge_delay', 'seconds', 'table',
 'max(0.2, base_sec / max(0.1, (100 + faster_start_pct) / 100))',
 'code; base_sec, faster_start_pct',
 1, 'Combat.cs', 'Delay before Energy Shield recharge begins (base 2.0s)'),

('wave17_crit_chance_bp', 'bp', 'table',
 'clamp(trunc((max(0, base_bp) + flat_bp) * max(0, 100 + inc_pct) / 100), 0, 10000)',
 'code; base_bp, flat_bp, inc_pct',
 1, 'Combat.cs', 'Effective critical strike chance in basis points (0..10000)'),

('wave17_crit_multi_factor', 'factor', 'table',
 '1 + max(0, (50 + bonus_multi) * clamp(100 - enemy_crit_red_pct, 0, 100) / 100) / 100',
 'code; bonus_multi, enemy_crit_red_pct',
 1, 'Combat.cs', 'Effective critical strike damage multiplier against target crit reduction'),

('wave17_impale_stored_hit', 'damage', 'table',
 'max(0, phys_hit) * 0.1 * max(0, 100 + impale_effect_pct) / 100',
 'code; phys_hit, impale_effect_pct',
 1, 'Combat.cs', 'Reflected physical damage stored per Impale stack (10% base)'),

('wave17_impale_max_hits', 'hits', 'table',
 'max(1, 5 + extra_hits)',
 'code; extra_hits',
 1, 'Combat.cs', 'Number of hits an Impale stack lasts (5 base + Master of Metal / Watcher''s Eye)'),

('wave17_cull_life_threshold', 'life', 'table',
 '(max_life <= 0 || cull_pct <= 0) ? 0 : trunc(max_life * clamp(cull_pct, 0, 100) / 100)',
 'code; max_life, cull_pct',
 1, 'CullingStrike.cs', 'Life threshold at or below which Culling Strike executes target'),

('wave17_knockback_cells', 'cells', 'table',
 'max(1, base_cells * max(0.1, (100 + dist_inc_pct) / 100))',
 'code; base_cells, dist_inc_pct',
 1, 'Knockback.cs', 'Knockback distance in cells with knockback_distance_+%'),

('wave17_action_speed_factor', 'factor', 'table',
 'max(max(0, min_pct) / 100, (100 + inc_pct) / 100)',
 'code; inc_pct, min_pct',
 1, 'Combat.cs', 'Action speed multiplier respecting Unstoppable / Kaom''s Roots floor'),

('wave17_movement_speed_factor', 'factor', 'table',
 'max(max(0, min_pct) / 100, max(0, (100 + inc_pct) / 100) * max(0, (100 + more_pct) / 100))',
 'code; inc_pct, more_pct, min_pct',
 1, 'AreaMovement.cs', 'Movement speed multiplier respecting cannot-be-slowed-below-base'),

('wave17_rage_attack_more_pct', 'percent', 'table',
 'trunc(max(0, rage) * max(0, 100 + effect_inc_pct) / 100)',
 'code; rage, effect_inc_pct',
 1, 'Combat.cs', '3.25+ Rage grant: 1% more attack damage per Rage scaled by Rage effect'),

('wave17_rage_max', 'rage', 'table',
 'max(0, 30 + bonus_max)',
 'code; bonus_max',
 1, 'Combat.cs', 'Maximum Rage cap (30 base + bonus max rage)'),

('wave17_cooldown_seconds', 'seconds', 'table',
 'base_sec <= 0 ? 0 : max(0.033, base_sec / max(0.1, (100 + cdr_pct) / 100))',
 'code; base_sec, cdr_pct',
 1, 'Combat.cs', 'Skill cooldown time with cooldown recovery rate'),

('wave17_reservation_efficiency', 'percent', 'table',
 'base_pct <= 0 ? 0 : ceil(base_pct * 100 / max(1, 100 + eff_pct))',
 'code; base_pct, eff_pct',
 1, 'ReservationSkills.cs', 'Effective mana/life reservation percent with reservation efficiency'),

('wave17_flask_recovery_amount', 'life', 'table',
 'trunc(trunc(max(0, base_amt) * max(0, 100 + inc_pct) / 100) * max(0, 100 + more_pct) / 100)',
 'code; base_amt, inc_pct, more_pct',
 1, 'Flask', 'Flask total recovery amount with increased/more recovery'),

('wave17_flask_duration_sec', 'seconds', 'table',
 'max(0.5, base_sec * max(0.1, (100 + inc_pct) / 100))',
 'code; base_sec, inc_pct',
 1, 'Flask', 'Flask active duration with increased flask duration'),

('wave17_flask_charge_cost', 'charges', 'table',
 'max(1, trunc(max(1, base_cost) * max(1, 100 + reduced_pct) / 100))',
 'code; base_cost, reduced_pct',
 1, 'Flask', 'Flask charges consumed per use with reduced charges used'),

('wave17_flask_effect_scaled', 'stat', 'table',
 'trunc(base_val * max(0, 100 + effect_inc_pct) / 100)',
 'code; base_val, effect_inc_pct',
 1, 'Flask', 'Flask stat scaled by increased flask effect'),

('wave17_chill_effect_pct', 'percent', 'table',
 '(threshold <= 0 || damage <= 0) ? 0 : clamp(trunc(50 * pow(damage / threshold, 0.4) * max(0, 100 + effect_pct) / 100), 0, clamp(max_chill, 0, 40))',
 'code; damage, threshold, effect_pct, max_chill',
 1, 'Combat.cs', 'Chill slow percentage from hit damage vs ailment threshold'),

('wave17_shock_effect_pct', 'percent', 'table',
 '(threshold <= 0 || damage <= 0) ? 0 : clamp(trunc(50 * pow(damage / threshold, 0.4) * max(0, 100 + effect_pct) / 100), 0, clamp(max_shock, 0, 100))',
 'code; damage, threshold, effect_pct, max_shock',
 1, 'Combat.cs', 'Shock increased damage taken percentage from hit vs threshold'),

('wave17_freeze_duration_sec', 'seconds', 'table',
 '(threshold <= 0 || damage <= 0) ? 0 : min(3, 6 * (damage / threshold) * max(0, 100 + dur_inc_pct) / 100)',
 'code; damage, threshold, dur_inc_pct',
 1, 'Combat.cs', 'Freeze duration in seconds (0.06s per 1% ailment threshold, capped 3s)'),

('wave17_corrupted_blood_dps', 'damage/s', 'table',
 'max(0, per_stack_dps) * clamp(stacks, 0, clamp(max_stacks, 1, 20))',
 'code; per_stack_dps, stacks, max_stacks',
 1, 'CorruptedBlood.cs', 'Total Corrupted Blood physical DoT across stacks'),

('wave17_wither_taken_pct', 'percent', 'table',
 'trunc(clamp(stacks, 0, 15) * 6 * max(0, 100 + effect_inc_pct) / 100)',
 'code; stacks, effect_inc_pct',
 1, 'EnemyDebuffs.Rules.cs', 'Increased chaos damage taken from Wither stacks (6% per stack up to 15)'),

('wave17_kill_explosion_dmg', 'damage', 'table',
 'max(0, monster_max_life) * max(0, life_pct) / 100 * max(0, 100 + inc_pct) / 100',
 'code; monster_max_life, life_pct, inc_pct',
 1, 'KillExplosions.cs', 'On-kill corpse/monster explosion damage from % maximum life'),

('wave17_multistrike_repeat_mult', 'factor', 'table',
 '1 + max(0, repeat_idx) * max(0, per_repeat_more_pct) / 100',
 'code; repeat_idx, per_repeat_more_pct',
 1, 'SkillMultiStrike.cs', 'Multistrike/Ruthless escalating repeat damage multiplier'),

('wave17_melee_splash_radius', 'cells', 'table',
 'max(1, base_radius * sqrt(max(0.1, (100 + aoe_inc_pct) / 100)))',
 'code; base_radius, aoe_inc_pct',
 1, 'MeleeSplash.cs', 'Melee splash effective area radius'),

('wave17_rampage_damage_pct', 'percent', 'table',
 'trunc(clamp(stacks, 0, 1000) / 10) * 2',
 'code; stacks',
 1, 'RampageEffects.cs', 'Rampage increased damage (+2% per 10 stacks up to 1000)'),

('wave17_rampage_speed_pct', 'percent', 'table',
 'trunc(clamp(stacks, 0, 1000) / 10)',
 'code; stacks',
 1, 'RampageEffects.cs', 'Rampage increased movement speed (+1% per 10 stacks up to 1000)'),

('wave17_deaths_oath_dps', 'damage/s', 'table',
 'max(0, base_dps) * max(0, 100 + inc_pct) / 100 * max(0, 100 + more_pct) / 100',
 'code; base_dps, inc_pct, more_pct',
 1, 'DeathsOath.cs', 'Death Aura chaos DoT per second'),

('wave17_rf_burn_dps', 'damage/s', 'table',
 '(max(0, max_life) + max(0, max_es)) * max(0, pct) / 100 * max(0, 100 + inc_pct) / 100',
 'code; max_life, max_es, pct, inc_pct',
 1, 'DamageAuras.cs', 'Righteous Fire burn DPS from player life + ES pool'),

('wave17_volatility_roll', 'factor', 'table',
 'max(0, base_val * max(0, 100 + delta_pct) / 100)',
 'code; base_val, delta_pct',
 1, 'Volatility.cs', 'Volatility Support min/max damage bound adjustment'),

('wave17_alchemists_mark_ground', 'damage/s', 'table',
 'max(0, ailment_dps) * max(0, mark_pct) / 100 * max(0, 100 + mark_effect_pct) / 100',
 'code; ailment_dps, mark_pct, mark_effect_pct',
 1, 'AlchemistsMark.cs', 'Alchemist''s Mark burning/caustic ground DPS from strongest ailment'),

('wave17_slayer_overleech_cap', 'life/s', 'table',
 'max(0, max_life) * max(0, base_cap_pct) / 100 * max(0, 100 + max_inc_pct) / 100',
 'code; max_life, base_cap_pct, max_inc_pct',
 1, 'Slayer.cs', 'Slayer Brutal Fervour maximum total life leech rate'),

('wave17_hierophant_es_from_mana', 'es', 'table',
 'trunc(max(0, max_mana) * max(0, pct) / 100)',
 'code; max_mana, pct',
 1, 'Hierophant.cs', 'Sanctuary of Thought extra maximum ES from maximum Mana'),

('wave17_str_life_bonus', 'life', 'table',
 'trunc(max(0, strength) / 2)',
 'code; strength',
 1, 'CharacterStats', 'Inherent maximum life from Strength (+1 per 2 Str)'),

('wave17_str_melee_phys_pct', 'percent', 'table',
 'trunc(max(0, strength) / 5)',
 'code; strength',
 1, 'CharacterStats', 'Inherent melee physical damage from Strength (+1% per 5 Str)'),

('wave17_dex_accuracy_bonus', 'accuracy', 'table',
 'max(0, dexterity) * 2',
 'code; dexterity',
 1, 'CharacterStats', 'Inherent accuracy rating from Dexterity (+2 per 1 Dex)'),

('wave17_dex_evasion_pct', 'percent', 'table',
 'trunc(max(0, dexterity) / 5)',
 'code; dexterity',
 1, 'CharacterStats', 'Inherent increased evasion from Dexterity (+1% per 5 Dex)'),

('wave17_int_mana_bonus', 'mana', 'table',
 'trunc(max(0, intelligence) / 2)',
 'code; intelligence',
 1, 'CharacterStats', 'Inherent maximum mana from Intelligence (+1 per 2 Int)'),

('wave17_int_es_pct', 'percent', 'table',
 'trunc(max(0, intelligence) / 5)',
 'code; intelligence',
 1, 'CharacterStats', 'Inherent increased Energy Shield from Intelligence (+1% per 5 Int)'),

('wave17_pool_final_value', 'pool', 'table',
 'max(1, trunc(trunc(max(0, flat) * max(1, 100 + inc_pct) / 100) * max(1, 100 + more_pct) / 100))',
 'code; flat, inc_pct, more_pct',
 1, 'CharacterStats', 'Generic flat * (1 + inc%) * (1 + more%) character pool calculation'),

('wave17_xp_level_penalty', 'factor', 'table',
 'abs(player_lvl - area_lvl) <= (3 + trunc(player_lvl / 16)) ? 1 : max(0.01, pow((player_lvl + 5) / (player_lvl + 5 + pow(abs(player_lvl - area_lvl) - (3 + trunc(player_lvl / 16)), 2.5)), 1.5))',
 'code; player_lvl, area_lvl',
 1, 'KillRewards.cs', 'PoE experience level difference penalty multiplier'),

('wave17_monster_pack_xp', 'xp', 'table',
 'max(0, trunc(max(0, base_xp) * max(0, 100 + inc_pct) / 100))',
 'code; base_xp, inc_pct',
 1, 'KillRewards.cs', 'Monster experience scaled by increased experience gained'),

('wave17_party_iiq_bonus', 'percent', 'table',
 'max(0, extra_members) * max(0, per_member_pct)',
 'code; extra_members, per_member_pct',
 1, 'KillRewards.cs', 'Party bonus item quantity per additional nearby member'),

('wave17_party_monster_life', 'percent', 'table',
 'max(0, extra_members) * max(0, per_member_pct)',
 'code; extra_members, per_member_pct',
 1, 'Monster', 'Party bonus monster maximum life per additional member'),

('wave17_blind_accuracy_mult', 'accuracy', 'table',
 'max(0, trunc(max(0, accuracy) * max(0, 100 - trunc(20 * max(0, 100 + blind_effect_pct) / 100)) / 100))',
 'code; accuracy, blind_effect_pct',
 1, 'Blind.cs', 'Blinded entity effective accuracy (20% less scaled by blind effect)'),

('wave17_blind_evasion_mult', 'evasion', 'table',
 'max(0, trunc(max(0, evasion) * max(0, 100 - trunc(20 * max(0, 100 + blind_effect_pct) / 100)) / 100))',
 'code; evasion, blind_effect_pct',
 1, 'Blind.cs', 'Blinded entity effective evasion (20% less scaled by blind effect)'),

('wave17_weapon_local_phys', 'damage', 'table',
 'trunc((max(0, base_dmg) + max(0, flat_add)) * max(100, 100 + inc_pct + max(0, quality)) / 100)',
 'code; base_dmg, flat_add, inc_pct, quality',
 1, 'Item', 'Local weapon physical damage with local increased % and quality'),

('wave17_weapon_local_aps', 'aps', 'table',
 'max(0.1, base_aps * max(0.1, (100 + local_as_pct) / 100))',
 'code; base_aps, local_as_pct',
 1, 'Item', 'Local weapon attacks per second with local attack speed'),

('wave17_armour_local_defence', 'defence', 'table',
 'trunc(trunc((max(0, base_def) + max(0, flat_add)) * max(100, 100 + inc_pct) / 100) * (100 + max(0, quality)) / 100)',
 'code; base_def, flat_add, inc_pct, quality',
 1, 'Item', '3.25+ local armour/evasion/ES with multiplicative quality'),

('wave17_gem_effective_level', 'level', 'table',
 'clamp(base_lvl + bonus_lvl, 1, 40)',
 'code; base_lvl, bonus_lvl',
 1, 'Skill', 'Effective gem level including +levels from gear and passives'),

('wave17_gem_effective_quality', 'quality', 'table',
 'clamp(base_qual + bonus_qual, 0, 100)',
 'code; base_qual, bonus_qual',
 1, 'Skill', 'Effective gem quality including Ashes/Enhance/Dialla bonuses'),

('wave17_cwdt_threshold', 'damage', 'table',
 'max(1, trunc(max(1, base_threshold) * max(10, 100 - reduced_pct) / 100))',
 'code; base_threshold, reduced_pct',
 1, 'Skill', 'Cast when Damage Taken damage threshold'),

('wave17_mana_regen_per_sec', 'mana/s', 'table',
 '(max(0, max_mana) * 0.0175 + max(0, flat_regen)) * max(0, 100 + inc_regen_pct) / 100 * max(0, 100 + rec_rate_pct) / 100',
 'code; max_mana, flat_regen, inc_regen_pct, rec_rate_pct',
 1, 'CharacterStats', 'Player mana regeneration per second (1.75% base + flat)'),

('wave17_life_regen_per_sec', 'life/s', 'table',
 '(max(0, max_life) * max(0, pct_regen) / 100 + max(0, flat_regen)) * max(0, 100 + rec_rate_pct) / 100',
 'code; max_life, pct_regen, flat_regen, rec_rate_pct',
 1, 'CharacterStats', 'Player life regeneration per second scaled by recovery rate'),

('wave17_stun_threshold', 'life', 'table',
 'max(1, max_life * max(0.25, (100 - red_threshold_pct) / 100))',
 'code; max_life, red_threshold_pct',
 1, 'HitReaction.cs', 'Effective stun threshold with reduced enemy stun threshold'),

('wave17_channel_stage_more', 'percent', 'table',
 'max(0, stages) * max(0, per_stage_pct)',
 'code; stages, per_stage_pct',
 1, 'Combat.cs', 'More damage percent accumulated per channeling stage'),

('wave17_banner_aura_effect', 'percent', 'table',
 'trunc(max(0, valour) * max(0, per_valour_pct) * max(0, 100 + inc_eff_pct) / 100)',
 'code; valour, per_valour_pct, inc_eff_pct',
 1, 'Combat.cs', '3.25+ placed Banner aura effect scaled by Valour'),

('wave17_mark_effective_bonus', 'stat', 'table',
 'trunc(base_val * max(0, 100 + mark_eff_pct) / 100)',
 'code; base_val, mark_eff_pct',
 1, 'Curses.cs', 'Mark stat scaled by increased effect of your Marks'),

('wave17_herald_scaled_stat', 'stat', 'table',
 'trunc(base_val * max(0, 100 + buff_eff_pct) / 100)',
 'code; base_val, buff_eff_pct',
 1, 'HeraldAuras.cs', 'Herald buff stat scaled by increased effect of Herald buffs'),

('wave17_link_max_range', 'cells', 'table',
 'max(10, base_range * max(0.25, (100 + inc_pct) / 100))',
 'code; base_range, inc_pct',
 1, 'Combat.cs', 'Maximum break distance of Link skills'),

('wave17_corpse_life_scaled', 'life', 'table',
 'max(1, trunc(trunc(max(1, base_life) * max(1, 100 + inc_pct) / 100) * max(1, 100 + more_pct) / 100))',
 'code; base_life, inc_pct, more_pct',
 1, 'Combat.cs', 'Detonate Dead / Volatile Dead corpse life scaling');
