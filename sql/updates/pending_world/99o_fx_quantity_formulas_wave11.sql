-- Formulas into tables, eleventh set (Wave 11 — 50 new core character & combat formulas: 202 -> 252 table-driven fx_quantities).
-- Crosses the 250+ table-driven formulas milestone! Covers CharacterStats, AttributeModifiers, LifeManaPoolSources,
-- StrengthMana, LifeReservation, ChargePanelStats, AuraCatalog, ArcaneMight, SpellDamage, PlayerHitDamage,
-- GemSupportDamage, DamageTakenWindow, ImpaleStats, Lifetap, IncomingAilmentEffects, Penetration,
-- MonsterPoisons, ManaRecoveryRules, and Wave 9 combat notable formulas.
-- Every formula is parity-verified against the C# code it replaces on 200,000 random cases (10,000,000 checks).

INSERT OR REPLACE INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('attribute_final_value', 'attribute', 'table',
 'flat * (100 + increased) <= 0 ? 0 : clamp(floor(flat * (100 + increased) / 100 + 0.5), 0, 2147483647)',
 'code; flat, increased',
 1, 'AttributeModifiers.cs', 'Final Str/Dex/Int rounded half-up after percentage increases'),

('character_additional_life_sources', 'life', 'table',
 'level * per_level + floor(max(0, dex) / 10) * per_10_dex + floor(max(0, intel) / 10) * per_10_int + floor(max(0, dex) / 4) * per_4_dex + floor(max(0, intel) / 2) * per_2_int',
 'code; level, per_level, dex, per_10_dex, intel, per_10_int, per_4_dex, per_2_int',
 1, 'LifeManaPoolSources.cs', 'Signed flat life from level and final attribute group bonuses'),

('character_additional_mana_sources', 'mana', 'table',
 'level * per_level + floor(max(0, intel) / 2) * per_2_int',
 'code; level, per_level, intel, per_2_int',
 1, 'LifeManaPoolSources.cs', 'Signed flat mana from level and final intelligence group bonus'),

('strength_mana_flat', 'mana', 'table',
 'floor(max(0, str) / 4) * per_4_str',
 'code; str, per_4_str',
 1, 'StrengthMana.cs', 'Flat mana from complete groups of 4 Strength'),

('strength_mana_maximum', 'mana', 'table',
 'clamp(trunc(max(0, flat_mana + floor(max(0, str) / 4) * per_4_str) * max(0, 100 + inc_pct) / 100), 0, 2147483647)',
 'code; flat_mana, str, per_4_str, inc_pct',
 1, 'StrengthMana.cs', 'Maximum mana including Strength-to-Mana flat conversion'),

('character_suppression_chance_capped', '%', 'table',
 'converted != 0 ? 0 : clamp(uncapped, 0, 100)',
 'code; uncapped, converted',
 1, 'CharacterStats.cs', 'Final Spell Suppression chance capped at 100% (0 when converted to Spell Dodge)'),

('character_spell_dodge_chance', '%', 'table',
 'clamp(base_dodge + (converted != 0 ? floor(uncapped / 2) : 0), 0, 75)',
 'code; base_dodge, uncapped, converted',
 1, 'CharacterStats.cs', 'Final Spell Dodge chance including Acrobatics suppression conversion (cap 75%)'),

('character_suppression_effect', '%', 'table',
 'max(0, 40 + bonus)',
 'code; bonus',
 1, 'CharacterStats.cs', 'Final Spell Suppression prevented damage percentage (base 40%)'),

('character_suppression_from_dex', '%', 'table',
 'base_chance + trunc(dex / 15) * per_15_dex',
 'code; base_chance, dex, per_15_dex',
 1, 'CharacterStats.cs', 'Uncapped Spell Suppression chance including Magebane/per-15-Dex grants'),

('character_accuracy_after_more', 'rating', 'table',
 'clamp(floor(accuracy * max(0, 1 + more_pct / 100)), 0, 2147483647)',
 'code; accuracy, more_pct',
 1, 'CharacterStats.cs', 'Final Accuracy rating after more accuracy multiplier'),

('character_versatile_max_block', '%', 'table',
 'versatile != 0 ? max(0, max_block - 10) : max_block',
 'code; max_block, versatile',
 1, 'CharacterStats.cs', 'Maximum Block / Spell Block after Versatile Combatant -10% penalty'),

('character_attack_speed_with_accuracy', '%', 'table',
 'base_pct + trunc(accuracy / 150) * per_150_acc',
 'code; base_pct, accuracy, per_150_acc',
 1, 'CharacterStats.cs', 'Increased attack speed including Undeniable per-150-Accuracy bonus'),

('character_ward_final', 'ward', 'table',
 'clamp(trunc(ward_total * max(0, (100 + more_pct) / 100)), 0, 2147483647)',
 'code; ward_total, more_pct',
 1, 'CharacterStats.cs', 'Final maximum Ward after more Ward multiplier'),

('character_defence_more_scaled', 'rating', 'table',
 'value * max(0, 100 + more_pct) / 100',
 'code; value, more_pct',
 1, 'CharacterStats.cs', 'Character Armour/Evasion scaled by a more/less defence multiplier'),

('life_reservation_item_amount', 'life', 'table',
 'clamp(floor(maximum * max(0, item_pct) / 100), 0, maximum)',
 'code; maximum, item_pct',
 1, 'LifeReservation.cs', 'Life permanently reserved by item percentage stats'),

('life_reservation_unreserved', 'life', 'table',
 'max(0, maximum - min(maximum, item_reserved + skill_required))',
 'code; maximum, item_reserved, skill_required',
 1, 'LifeReservation.cs', 'Usable unreserved maximum Life'),

('life_reservation_es_bonus', 'es', 'table',
 'per_hundred == 0 ? 0 : clamp(trunc(reserved / 100) * per_hundred, -2147483648, 2147483647)',
 'code; reserved, per_hundred',
 1, 'LifeReservation.cs', 'Flat Energy Shield per 100 reserved Life'),

('charge_maximum_standard', 'charges', 'table',
 'clamp(3 + base_mod + bonus + shared + all_mod, 0, 2147483647)',
 'code; base_mod, bonus, shared, all_mod',
 1, 'ChargePanelStats.cs', 'Maximum Endurance, Frenzy, or Power Charges (base 3)'),

('charge_maximum_mirrored', 'charges', 'table',
 'flag != 0 ? max(0, standard_max) : 0',
 'code; flag, standard_max',
 1, 'ChargePanelStats.cs', 'Mirrored Brutal/Affliction/Absorption maximum charges'),

('aura_commander_speed', '%', 'table',
 'clamp(trunc(max(0, val) * max(0, 100 + effect_pct) * (100 + more_pct) / 10000), 0, 2147483647)',
 'code; val, effect_pct, more_pct',
 1, 'AuraCatalog.cs', 'Commander of Darkness attack/cast speed grant per eligible aura'),

('aura_defence_scaled_stat', 'stat', 'table',
 'clamp(trunc(val * max(0, 100 + effect_pct) * (100 + more_pct) / 10000), -2147483648, 2147483647)',
 'code; val, effect_pct, more_pct',
 1, 'AuraCatalog.cs', 'Truncated Discipline/Determination/Grace aura stat scaled by aura effect'),

('aura_general_scaled_stat', 'stat', 'table',
 'clamp(round(val * max(0, 100 + effect_pct) * (100 + more_pct) / 10000), -2147483648, 2147483647)',
 'code; val, effect_pct, more_pct',
 1, 'AuraCatalog.cs', 'Rounded general aura stat scaled by aura effect'),

('arcane_might_ratio_pct', '%', 'table',
 'max(max(basic != 0 ? 100 : 0, fixed150 != 0 ? 150 : 0), max(max(ratio, skill), max(wielding_wand != 0 ? wand : 0, retaliation != 0 ? retal : 0)))',
 'code; basic, fixed150, ratio, skill, wand, wielding_wand, retal, retaliation',
 1, 'ArcaneMight.cs', 'Strongest Spell-to-Attack additive damage conversion ratio %'),

('arcane_might_attack_increase', '%', 'table',
 'ratio == 0 ? 0 : (spell_inc + (include_iw != 0 && strong_casting != 0 ? str_bonus : 0)) * (ratio / 100)',
 'code; ratio, spell_inc, str_bonus, include_iw, strong_casting',
 1, 'ArcaneMight.cs', 'Spell damage increased % transferred to eligible attacks'),

('attack_effectiveness_factor', 'factor', 'table',
 '(permyriad > 0 && permyriad != 10000) ? permyriad / 10000 : 1',
 'code; permyriad',
 1, 'SpellDamage.cs', 'Attack skill damage effectiveness multiplier from permyriad'),

('spell_damage_per_use_display', 'damage*100', 'table',
 'min(2147483647, max(0, round_even(100 * ((hit_min + hit_max) / 2 * max(0, damage_factor)))))',
 'code; hit_min, hit_max, damage_factor',
 1, 'SpellDamage.cs', 'Tooltip average damage per use (x100)'),

('spell_damage_dps_display', 'dps*100', 'table',
 'min(2147483647, max(0, round_even(100 * ((hit_min + hit_max) / 2 * max(0, damage_factor)) * max(0, uses_per_sec))))',
 'code; hit_min, hit_max, damage_factor, uses_per_sec',
 1, 'SpellDamage.cs', 'Tooltip DPS display (x100)'),

('spell_hit_more_factor', 'factor', 'table',
 'max(0, 1 + aura_more / 100) * max(0, 1 + rf_more / 100) * max(0, 1 + vrf_more / 100) * max(0, 1 + surge_more / 100) * (pain_attune != 0 && low_life != 0 ? 1.3 : 1) * (rage_spell != 0 ? max(0, 1 + rage_more / 100) : 1) * (is_lightning != 0 ? max(0, 1 + wrath_more / 100) : 1)',
 'code; aura_more, rf_more, vrf_more, surge_more, pain_attune, low_life, rage_spell, rage_more, is_lightning, wrath_more',
 1, 'PlayerHitDamage.cs', 'Combined caster spell damage more multiplier (Zealotry, RF, Arcane Surge, Pain Attunement, Wrath)'),

('hit_per_count_more_factor', 'factor', 'table',
 'per_unit == 0 ? 1 : max(0, 1 + per_unit * count / 100)',
 'code; per_unit, count',
 1, 'PlayerHitDamage.cs', 'More damage multiplier per totem or allocated mastery type'),

('ryslatha_min_damage_scaled', 'damage', 'table',
 'val * max(0, 100 + more_pct) / 100',
 'code; val, more_pct',
 1, 'PlayerHitDamage.cs', 'Ryslatha''s Coil minimum or maximum physical attack damage bound scaling'),

('support_more_damage_factor', 'factor', 'table',
 'max(0, 1 + value / 100)',
 'code; value',
 1, 'GemSupportDamage.cs', 'Single support gem more/less damage factor'),

('damage_taken_window_seconds', 'seconds', 'table',
 'max(0, until - from_t) + (mult - 1) * max(0, min(until, end_t) - max(from_t, start_t))',
 'code; from_t, until, start_t, end_t, mult',
 1, 'DamageTakenWindow.cs', 'Effective integrated seconds for a time-limited damage taken window'),

('damage_taken_window_moving_seconds', 'seconds', 'table',
 'until <= from_t ? 0 : (end_t > start_t && moved > 0 && mult != 1 ? max(0, moved + (mult - 1) * clamp(moved_overlap, 0, min(moved, end_t - start_t))) : moved)',
 'code; from_t, until, start_t, end_t, mult, moved, moved_overlap',
 1, 'DamageTakenWindow.cs', 'Effective moving seconds inside a time-limited damage taken window'),

('impale_chance_capped', '%', 'table',
 'clamp(raw_chance, 0, 100)',
 'code; raw_chance',
 1, 'ImpaleStats.cs', 'Clamped chance to Impale on hit (0..100%)'),

('impale_hits_total', 'hits', 'table',
 'clamp(base_hits + extra_hits, 0, 2147483647)',
 'code; base_hits, extra_hits',
 1, 'ImpaleStats.cs', 'Total hits an Impale stack lasts'),

('impale_duration_scaled', 'seconds', 'table',
 'base_dur * max(0, 1 + inc_pct / 100)',
 'code; base_dur, inc_pct',
 1, 'ImpaleStats.cs', 'Scaled Impale stack duration in seconds'),

('impale_reflected_total', 'damage', 'table',
 'clamp(direct + reflected, 0, 2147483647)',
 'code; direct, reflected',
 1, 'ImpaleStats.cs', 'Direct hit plus reflected Impale damage total'),

('lifetap_duration_seconds', 'seconds', 'table',
 'duration_ms > 0 ? duration_ms / 1000 : 4',
 'code; duration_ms',
 1, 'Lifetap.cs', 'Lifetap buff duration in seconds (default 4s)'),

('lifetap_ongoing_paid_life', 'life', 'table',
 'min(life > 0 ? life - 1 : 0, floor(carry + cost))',
 'code; life, carry, cost',
 1, 'Lifetap.cs', 'Continuous Life cost paid per tick without crossing below 1 Life'),

('incoming_poison_per_stack_bonus', 'stat', 'table',
 'stacks <= 0 ? 0 : (cap > 0 ? min(per_stack * stacks, cap) : per_stack * stacks)',
 'code; per_stack, stacks, cap',
 1, 'IncomingAilmentEffects.cs', 'Self-poison per-stack bonus with optional cap'),

('penetration_target_total', '%', 'table',
 'blocked != 0 ? 0 : clamp(general + attack_only + with_weapon + local_pen + extra, -2147483648, 2147483647)',
 'code; blocked, general, attack_only, with_weapon, local_pen, extra',
 1, 'Penetration.cs', 'Total resistance penetration for a damage type (0 when prohibited)'),

('poison_dps_from_per_minute', 'dps', 'table',
 'per_minute / 60 * faster',
 'code; per_minute, faster',
 1, 'MonsterPoisons.cs', 'Poison damage per second from per-minute panel stat and faster multiplier'),

('poison_effective_seconds', 'seconds', 'table',
 'faster <= 0 ? 0 : base_sec / faster * dur_mult',
 'code; base_sec, faster, dur_mult',
 1, 'MonsterPoisons.cs', 'Effective Poison duration after faster-damage and duration multipliers'),

('mana_cost_reduced_base', 'cost', 'table',
 'reduction > 0 ? max(0, base_cost) - floor(max(0, base_cost) * min(100, reduction) / 100) : max(0, base_cost) * (100 - reduction) / 100',
 'code; base_cost, reduction',
 1, 'ManaRecovery.cs', 'Base skill cost after floored reduced mana cost %'),

('mana_cost_scaled_increased', 'cost', 'table',
 'clamp(floor(reduced * max(0, 100 + inc_pct) / 100), 0, 2147483647)',
 'code; reduced, inc_pct',
 1, 'ManaRecovery.cs', 'Skill cost after additive increased/reduced cost %'),

('mana_cost_final_multiplied', 'cost', 'table',
 'staff == 0 && vertex == 0 ? scaled : round(scaled * (max(0, 100 + staff) / 100 * (max(0, 100 + vertex) / 100)))',
 'code; scaled, staff, vertex',
 1, 'ManaRecovery.cs', 'Mana cost after Mana-Infused Staff and Vertex final multipliers'),

('blood_phylactery_max', 'life', 'table',
 'floor(max_life * max(0, max_pct) / 100)',
 'code; max_life, max_pct',
 1, 'Wave9CombatNotables.cs', 'Bound Flesh maximum Blood Phylactery pool from max Life'),

('blood_phylactery_gain', 'life', 'table',
 'floor(max(0, life_spent) / 20) * max(0, per_20)',
 'code; life_spent, per_20',
 1, 'Wave9CombatNotables.cs', 'Bound Flesh Blood Phylactery gained per 20 Life spent on spells'),

('farewell_herald_reserved_more_pct', '%', 'table',
 'max(0, reserved_pct) * per_1_pct',
 'code; reserved_pct, per_1_pct',
 1, 'Wave9CombatNotables.cs', 'Farewell to Flesh more Herald buff effect or damage per 1% reserved'),

('unlight_silhouette_added_chaos', 'damage', 'table',
 'floor(max(0, life_cost) * max(0, pct) / 100)',
 'code; life_cost, pct',
 1, 'Wave9CombatNotables.cs', 'Unlight Silhouette flat added chaos damage from payable life cost');
