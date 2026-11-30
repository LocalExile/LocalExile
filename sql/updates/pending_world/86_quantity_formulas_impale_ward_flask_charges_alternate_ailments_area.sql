-- Formulas into tables, fourth set: Impale, Ward, Flask Charges & Effect Scaling, Alternate Elemental Ailments
-- (Scorch, Brittle, Sap), Accuracy Rating, and Skill Area radius scaling. Each formula is verified equal to the code
-- it replaces across random cases.

-- Impale (Impale.cs, ImpaleStats.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('impale_hits_per_stack', 'hits', 'table', '5', 'code', 1, 'Impale.cs', 'Base number of reflected hits per Impale stack.'),
('impale_duration_seconds', 's', 'table', '8', 'code', 1, 'Impale.cs', 'Base duration of an Impale stack.'),
('impale_stored_damage_%', '%', 'table', '10', 'code', 1, 'Impale.cs', 'Base percentage of physical hit damage stored by each Impale stack.'),
('impale_stored_damage', '', 'table',
 'physical_damage * stored_share * max(0, 1 + effect_percent / 100)',
 'code; physical_damage (rolled physical hit before mitigation), stored_share (0.10 base), effect_percent (impale_debuff_effect_+%)',
 1, 'Impale.cs', 'Physical damage stored by one Impale stack.');

-- Ward (WardState.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('ward_restoration_delay_seconds', 's', 'table',
 '(override_ms > 0 ? override_ms / 1000 : 2) / max(0.01, 1 + recovery_increased / 100)',
 'code; override_ms (base_ward_delay_override in ms, 0 for 2 s base), recovery_increased (ward_delay_recovery_+%)',
 1, 'WardState.cs', 'Seconds after Ward breaks before it restores in full.'),
('maximum_ward', 'ward', 'table',
 'clamp(trunc((max(0, flat + equipment_ward) * max(0, 100 + increased) + equipment_ward * (max(0, 100 + increased + equipment_increased) - max(0, 100 + increased))) / 100 * max(0, (100 + more) / 100)), 0, 2147483647)',
 'code; flat (non-equipment flat ward), increased (global ward +%), equipment_ward (ward from equipment), equipment_increased (global defence/equipment ward +%), more (more ward %)',
 1, 'WardState.cs', 'Character maximum Ward.'),
('ward_bypass_damage', '', 'table',
 'trunc(amount * clamp(bypass_pct, 0, 100) / 100)',
 'code; amount (incoming hit damage), bypass_pct (base_damage_bypass_ward_%)',
 1, 'WardState.cs', 'Damage that bypasses Ward on a hit.');

-- Flask charges and effect scaling (FlaskCharges.cs, FlaskEffectScaling.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('flask_charges_per_use', 'charges', 'table',
 'max(0, floor(floor(base_used * (100 + local_used) / 100) * (100 + character_used) / 100))',
 'code; base_used (Flasks.dat charges per use), local_used (local_charges_used_+%), character_used (flask_charges_used_+%)',
 1, 'FlaskCharges.cs', 'Flask charges consumed per use after local and character modifiers.'),
('flask_max_charges', 'charges', 'table',
 'max(1, base_max + local_extra)',
 'code; base_max (Flasks.dat max charges), local_extra (local_extra_max_charges)',
 1, 'FlaskCharges.cs', 'Maximum charges a flask can hold.'),
('flask_kill_charges', 'charges', 'table',
 'kill_base * (100 + rarity_increase) / 100 * max(0, 100 + granted_pct) / 100',
 'code; kill_base (1 charge base), rarity_increase (monster rarity % bonus: 0/250/500/1000), granted_pct (extra granted %)',
 1, 'FlaskCharges.cs', 'Base flask charges granted to each flask by a monster kill.'),
('flask_charge_gain_multiplier', '', 'table',
 'max(0, 100 + character_gained + area_increase) / 100 * max(0, 100 + local_added) / 100',
 'code; character_gained (flask_charges_gained_+%), area_increase (area modifier %), local_added (local_charges_added_+%)',
 1, 'FlaskCharges.cs', 'Multiplicative flask charge gain scaling.'),
('flask_effect_multiplier', '', 'table',
 'max(0, 100 + global_increase + local_increase + magic_increase + self_increase) / 100 * final_multiplier',
 'code; global_increase (character flask_effect_+% including per-level), local_increase, magic_increase, self_increase (flask_effect_on_self_+%), final_multiplier',
 1, 'FlaskEffectScaling.cs', 'Combined flask effect multiplier.');

-- Alternate elemental ailments: Scorch, Brittle, Sap (MonsterAlternateAilments.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('alternate_ailment_duration_seconds', 's', 'table', '4', 'code', 1, 'MonsterAlternateAilments.cs', 'Base duration of Scorch, Brittle and Sap.'),
('alternate_ailment_effect', '%', 'table',
 'damage <= 0 || threshold <= 0 ? 0 : min(cap, floor(base_value * pow(damage / threshold, 0.4) * max(0, modifiers)))',
 'code; base_value (50 Scorch, 1000 Brittle hundredths, 33.333... Sap), cap (30 / 600 / 20), damage, threshold, modifiers (effect multiplier)',
 1, 'MonsterAlternateAilments.cs', 'Scorch, Brittle and Sap magnitude from hit damage against ailment threshold.'),
('alternate_ailment_non_hit_effect', '%', 'table',
 'min(cap, floor(without_hit * modifiers))',
 'code; without_hit (10 Scorch, 200 Brittle hundredths, 6 Sap), cap (30 / 600 / 20), modifiers (effect multiplier)',
 1, 'MonsterAlternateAilments.cs', 'Scorch, Brittle and Sap magnitude from non-hit sources (e.g. on block).');

-- Accuracy Rating and Skill Area (AccuracyRating.cs, SkillArea.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('accuracy_rating_final', '', 'table',
 'min(2147483647, trunc(max(0, basis) * max(0, 100 + increased) / 100))',
 'code; basis (unrounded base accuracy), increased (total increased accuracy %)',
 1, 'AccuracyRating.cs', 'Final accuracy rating after increased accuracy, truncated to whole units.'),
('skill_area_radius_multiplier', '', 'table',
 'sqrt(max(0, 1 + more_area / 100))',
 'code; more_area (more area of effect %)',
 1, 'SkillArea.cs', 'Radius multiplier from a more area of effect percentage.'),
('skill_area_radius_percent', '%', 'table',
 'clamp(trunc(floor(100 * sqrt(area_modifier)) * max(0, 100 + radius_final) / 100) - 100, -100, 2147483647)',
 'code; area_modifier (total area multiplier), radius_final (active_skill_area_of_effect_radius_+%_final)',
 1, 'SkillArea.cs', 'Client precomputed radius percentage (0x1591) from area modifier and final radius modifier.');
