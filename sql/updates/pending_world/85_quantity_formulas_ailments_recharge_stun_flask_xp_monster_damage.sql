-- Formulas into tables, third set: non-damaging ailments (chill/shock strength and freeze duration), energy shield
-- recharge and regeneration, stun threshold/chance/duration, flask recovery, experience by level, and monster damage
-- by level and rarity. Each formula is verified equal to the code it replaces across random cases.

-- Non-damaging elemental ailments (MonsterElementalAilments.cs, PlayerElementalAilments.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('chill_duration_seconds', 's', 'table', '2', 'code', 1, 'MonsterElementalAilments.cs, PlayerElementalAilments.cs', 'Chill''s base duration.'),
('shock_duration_seconds', 's', 'table', '2', 'code', 1, 'MonsterElementalAilments.cs, PlayerElementalAilments.cs', 'Shock''s base duration.'),
('chill_shock_effect', '%', 'table',
 'damage <= 0 || threshold <= 0 ? 0 : (min(cap, floor(max(50 * pow(damage / threshold, 0.4), minimum) * modifiers)) >= 5 ? min(cap, floor(max(50 * pow(damage / threshold, 0.4), minimum) * modifiers)) : 0)',
 'code; damage (damage of the hit that counts for the ailment), threshold (target ailment threshold), modifiers (effect multiplier), cap (maximum chill or shock %), minimum (guaranteed minimum base effect %)',
 1, 'MonsterElementalAilments.cs, PlayerElementalAilments.cs', 'Chill and shock magnitude from hit damage against the ailment threshold; discarded below 5%.'),
('freeze_duration_seconds', 's', 'table',
 'damage <= 0 || threshold <= 0 ? 0 : min(3, 6 * damage / threshold)',
 'code; damage (freezing damage of the hit), threshold (target ailment threshold)',
 1, 'MonsterElementalAilments.cs, PlayerElementalAilments.cs', 'Base freeze duration: 0.06 s per 1% of ailment threshold, capped at 3 s before duration modifiers.');

-- Energy shield recharge and regeneration (EnergyShield.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('energy_shield_recharge_delay_seconds', 's', 'table',
 '2 / max(0.01, 1 + faster_start / 100)',
 'code; faster_start (energy_shield_delay_-%, %)',
 1, 'EnergyShield.cs', 'Seconds after damage before Energy Shield recharge begins (2 s base).'),
('energy_shield_recharge_base_per_minute', 'energy shield', 'table',
 'maximum * 20 * max(0, 1 + rate_increased / 100) * more_factor * (wicked_ward ? 0.6 : 1) * (eldritch_battery ? 0.5 : 1)',
 'code; maximum (maximum energy shield), rate_increased (energy_shield_recharge_rate_+%), more_factor (final recharge multipliers), wicked_ward (1 or 0), eldritch_battery (1 or 0)',
 1, 'EnergyShield.cs', 'Base Energy Shield recharge per minute (2000% of maximum per minute = 33.33%/s) before recovery rate.'),
('energy_shield_recharge_per_minute', 'energy shield', 'table',
 'blocked ? 0 : base_rate * max(0, 1 + recovery_increased / 100) * map_multiplier',
 'code; base_rate (base recharge per minute), recovery_increased (energy_shield_recovery_rate_+%), map_multiplier (map recovery multiplier), blocked (1 when recharge is prevented)',
 1, 'EnergyShield.cs', 'Final Energy Shield recharge per minute.'),
('energy_shield_regeneration_per_minute', 'energy shield', 'table',
 'max(0, flat_per_minute + 60 * flat_per_second + maximum * percent_per_minute / 100) * multiplier',
 'code; maximum (maximum energy shield), flat_per_minute, flat_per_second, percent_per_minute (% of maximum ES per minute), multiplier (combined ES regeneration multiplier)',
 1, 'EnergyShield.cs', 'Energy Shield regenerated per minute.');

-- Stun threshold, chance and duration (HitReaction.cs, PlayerHitRecovery.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('stun_effective_damage', '', 'table',
 'damage * (physical_share * (melee ? 1.25 : 1) + (1 - physical_share) * ((melee ? 1.25 : 1) - 0.25)) * (melee ? 1 : 0.75)',
 'code; damage (hit damage), physical_share (0..1 fraction of damage that is physical), melee (1 or 0)',
 1, 'HitReaction.cs, PlayerHitRecovery.cs', 'Effective stun damage: melee +25%, non-physical -25%, non-melee 25% less.'),
('stun_chance', '%', 'table',
 'damage <= 0 ? 0 : guaranteed ? 100 : (200 * damage / (threshold * (1 - (reduction > 75 ? 75 + 25 * (reduction - 75) / (reduction - 50) : reduction) / 100)) <= 20 ? 0 : min(100, 200 * damage / (threshold * (1 - (reduction > 75 ? 75 + 25 * (reduction - 75) / (reduction - 50) : reduction) / 100))))',
 'code; damage (stunning damage), threshold (target stun threshold), reduction (stun threshold reduction %, diminishing above 75%), guaranteed (1 or 0)',
 1, 'HitReaction.cs', 'Stun chance against a monster: 200 * damage / reduced threshold; ignored at 20% or below, capped at 100%.'),
('monster_stun_duration_seconds', 's', 'table',
 '(base_seconds > 0 ? base_seconds : 0.35) * max(0, 1 + duration_increased / 100) * max(0, 1 + final_duration_pct / 100) * (melee ? 1.5 : 1) / max(0.01, 1 + target_recovery / 100)',
 'code; base_seconds (0 for default 0.35 s), duration_increased (%), final_duration_pct (%), melee (1 or 0), target_recovery (monster base_stun_recovery_+%)',
 1, 'HitReaction.cs', 'Monster stun duration in seconds (350 ms base, 50% more for melee).'),
('player_stun_duration_seconds', 's', 'table',
 '1 + recovery_increased / 100 <= 0 || 1 + duration_increased / 100 <= 0 || action_speed <= 0 ? 0 : (ceil(0.35 * (melee ? 1.2 : 1) * (1 + duration_increased / 100) / (1 + recovery_increased / 100) / action_speed / 0.033) * 0.033 > 60 ? 0 : ceil(0.35 * (melee ? 1.2 : 1) * (1 + duration_increased / 100) / (1 + recovery_increased / 100) / action_speed / 0.033) * 0.033)',
 'code; duration_increased (stun_duration_on_self_+%), recovery_increased (stun_recovery_+%), action_speed, melee (1 or 0)',
 1, 'PlayerHitRecovery.cs', 'Player stun recovery duration in seconds (350 ms base, 20% more for melee, rounded up to 33 ms ticks, max 60 s).'),
('player_block_recovery_seconds', 's', 'table',
 '1 + recovery_increased / 100 <= 0 || action_speed <= 0 ? 0 : (ceil(0.35 / (1 + recovery_increased / 100) / action_speed / 0.033) * 0.033 > 60 ? 0 : ceil(0.35 / (1 + recovery_increased / 100) / action_speed / 0.033) * 0.033)',
 'code; recovery_increased (virtual_block_recovery_+%), action_speed',
 1, 'PlayerHitRecovery.cs', 'Player block recovery duration in seconds (350 ms base, rounded up to 33 ms ticks, max 60 s).');

-- Flask recovery (FlaskRecovery.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('flask_recovery_amount', '', 'table',
 'base_amount * (1 + quality / 100) * (100 + local_increased) / 100 * (100 + character_increased) / 100 * (effect + low_life_more - 1)',
 'code; base_amount (Flasks.dat life or mana per use), quality (%), local_increased (%), character_increased (%), effect (flask effect multiplier), low_life_more (low-life more multiplier)',
 1, 'FlaskRecovery.cs', 'Base life or mana recovered by a flask use before duration lengthening.'),
('flask_recovery_seconds', 's', 'table',
 'instant >= 100 ? 0 : base_seconds * (100 + local_duration) / 100 * (100 + character_duration) / 100 / max(0.01, common_rate * (100 + typed_rate) / 100)',
 'code; base_seconds (Flasks.dat duration), local_duration (%), character_duration (%), common_rate (combined generic recovery speed multiplier), typed_rate (life or mana flask recovery rate +%), instant (instant recovery %)',
 1, 'FlaskRecovery.cs', 'Duration of a life or mana flask''s recovery over time.');

-- Experience by level and rarity (Progression.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('experience_effective_monster_level', 'level', 'table',
 'monster_level > 70 ? -0.03 * monster_level * monster_level + 5.17 * monster_level - 144.9 : monster_level',
 'code; monster_level',
 1, 'Progression.cs', 'Effective monster level used by the experience level penalty above level 70.'),
('experience_level_penalty', '', 'table',
 'max(0.01, pow((player_level + 5) / (player_level + 5 + pow(max(abs(player_level - effective_monster_level) - (3 + trunc(player_level / 16)), 0), 2.5)), 1.5) / (player_level >= 95 ? 1 + 0.1 * (player_level - 94) : 1))',
 'code; player_level, effective_monster_level',
 1, 'Progression.cs', 'Experience multiplier from the level difference and post-95 penalty, at least 0.01.'),
('monster_experience_from_rarity', '', 'table',
 'rarity == 1 ? 3.5 : rarity == 2 ? 8.5 : rarity == 3 ? 5.5 : 1',
 'code; rarity (0 normal, 1 magic, 2 rare, 3 unique)',
 1, 'Progression.cs', 'Experience multiplier of a magic, rare or unique monster.');

-- Monster damage by level and rarity (MonsterCatalog.cs).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('monster_base_damage', '', 'table',
 'column * multiplier / 100 * (ignores_attack_speed ? 1 : attack_ms / 1000)',
 'code; column (DefaultMonsterStats damage for the level and type), multiplier (variety DamageMultiplier, %), attack_ms, ignores_attack_speed (1 or 0), level',
 1, 'MonsterCatalog.cs', 'A monster''s average hit damage before spread and mods.'),
('monster_damage_+%_from_rarity', '%', 'table',
 'rarity == 1 ? 30 : rarity == 2 ? 50 : rarity == 3 ? 70 : 0',
 'code; rarity (0 normal, 1 magic, 2 rare, 3 unique)',
 1, 'MonsterCatalog.cs', 'More damage of a magic, rare or unique monster (MonsterMagic5/Rare5/Unique5).'),
('monster_attack_speed_+%_from_rarity', '%', 'table',
 'rarity == 1 ? 20 : rarity == 2 ? 33 : rarity == 3 ? 33 : 0',
 'code; rarity (0 normal, 1 magic, 2 rare, 3 unique)',
 1, 'MonsterCatalog.cs', 'More attack/cast speed (and corresponding per-hit damage reduction) of a magic, rare or unique monster.');
