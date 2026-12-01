-- Formulas into tables, fifth set: Projectile distance ramps (Far Shot, Point Blank, Deadeye Far Shot, Longshot /
-- Adjacent Animosity), Skill Effect Duration, Poison duration & faster multiplier, Skill Cost Efficiency, Aura
-- distance falloff, and Pride physical ramp. Each formula is parity-verified against the code it replaces.

-- Projectile distance ramps (WardBreakEffects.cs, Projectiles.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('projectile_far_shot_multiplier', '', 'table',
 'distance <= 10 ? 0.8 : (distance < 25 ? 0.8 + (distance - 10) * 0.2 / 15 : (distance < 70 ? 1 + (distance - 25) * 0.6 / 45 : 1.6))',
 'code; distance (cumulative projectile travel in cells)',
 1, 'WardBreakEffects.cs', 'Far Shot attack-projectile distance multiplier.'),
('projectile_point_blank_multiplier', '', 'table',
 'distance <= 10 ? 1.3 : (distance < 35 ? 1.3 - (distance - 10) * 0.3 / 25 : (distance < 120 ? 1 - (distance - 35) * 0.3 / 85 : 0.7))',
 'code; distance (cumulative projectile travel in cells)',
 1, 'WardBreakEffects.cs', 'Point Blank keystone attack-projectile distance multiplier.'),
('projectile_distance_damage_factor', '', 'table',
 'max_close_pct == 0 && max_far_pct == 0 ? 1 : max(0, 1 + (max_close_pct * (1 - clamp(distance / 70, 0, 1)) + max_far_pct * clamp(distance / 70, 0, 1)) / 100)',
 'code; distance (cells), max_close_pct (projectile_damage_+%_max_before_distance_increase), max_far_pct (projectile_damage_+%_max_as_distance_travelled_increases)',
 1, 'Projectiles.cs', 'Longshot / Adjacent Animosity linear distance multiplier across 0..70 cells.'),
('deadeye_far_shot_multiplier', '', 'table',
 'max_pct == 0 ? 1 : max(0, 1 + max_pct * clamp(distance / 70, 0, 1) / 100)',
 'code; distance (cells), max_pct (deadeye_projectile_damage_+%_final_max_as_distance_travelled_increases)',
 1, 'Projectiles.cs', 'Deadeye Far Shot linear more-damage ramp across 0..70 cells.');

-- Skill effect duration (SkillDurationModifiers.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('skill_effect_duration_seconds', 's', 'table',
 'min(86400, max(0, base_ms) / 1000 * max(0, 1 + increased / 100) * more_product)',
 'code; base_ms (base duration in ms), increased (total increased duration %), more_product (product of more/less duration multipliers)',
 1, 'SkillDurationModifiers.cs', 'Final skill effect duration in seconds, capped at 86400 s.');

-- Poison duration & faster multiplier (MonsterPoisons.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('poison_base_duration_seconds', 's', 'table',
 'base_seconds * max(0, 1 + increased / 100)',
 'code; base_seconds (Ailments.PoisonDurationSeconds), increased (total increased poison + ailment duration %)',
 1, 'MonsterPoisons.cs', 'Poison base duration in seconds before faster-poison scaling.'),
('poison_faster_multiplier', '', 'table',
 'max(0, 1 + faster / 100)',
 'code; faster (faster_poison_% + damaging_ailments_deal_damage_+%_faster)',
 1, 'MonsterPoisons.cs', 'Poison damage-rate / inverse-duration multiplier.');

-- Skill cost efficiency (ManaRecovery.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('cost_after_efficiency', '', 'table',
 'efficiency == 0 ? scaled : (100 + efficiency <= 0 ? (scaled <= 0 ? 0 : 2147483647) : round(scaled * 100 / (100 + efficiency)))',
 'code; scaled (scaled resource cost before efficiency), efficiency (total cost efficiency %)',
 1, 'ManaRecovery.cs', 'Skill resource cost after cost efficiency scaling.');

-- Aura distance falloff & Pride physical ramp (AuraCatalog.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('aura_distance_effect', '', 'table',
 'radius > 0 ? clamp(1 - distance / radius, 0, 1) : 0',
 'code; distance (cells from aura source), radius (aura radius in cells)',
 1, 'AuraCatalog.cs', 'Linear distance falloff (1 at centre to 0 at edge) for distance-scaled auras.'),
('pride_physical_more', '%', 'table',
 'min_more + max(0, max_more - min_more) * clamp(seconds / 4, 0, 1)',
 'code; min_more (initial more physical taken %), max_more (maximum more physical taken %), seconds (time inside Pride aura)',
 1, 'AuraCatalog.cs', 'Pride aura more Physical Damage taken ramp over 4 seconds.');
