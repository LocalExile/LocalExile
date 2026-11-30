-- Formulas into tables, the second set (each measured against the code it replaces: H82).
-- Ailments: the base durations and the share of the hit's damage dealt per second, in one place for every site
-- (the hit on a monster, a monster's hit on the player, golems, the panel).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('ignite_duration_seconds', 's', 'table', '4', 'code', 1, 'DamagePacket.cs (Ailments)', 'Ignite''s base duration.'),
('bleed_duration_seconds', 's', 'table', '5', 'code', 1, 'DamagePacket.cs (Ailments)', 'Bleeding''s base duration.'),
('poison_duration_seconds', 's', 'table', '2', 'code', 1, 'DamagePacket.cs (Ailments)', 'Poison''s base duration.'),
('ignite_damage_per_second_%', '%', 'table', '90', 'code', 1, 'DamagePacket.cs (Ailments)', 'Ignite deals this % of the hit''s base fire damage per second.'),
('bleed_damage_per_second_%', '%', 'table', '70', 'code', 1, 'DamagePacket.cs (Ailments), PlayerAilments.cs', 'Bleeding deals this % of the hit''s base physical damage per second.'),
('poison_damage_per_second_%', '%', 'table', '30', 'code', 1, 'DamagePacket.cs (Ailments), PlayerAilments.cs, GolemDots.cs', 'Poison deals this % of the hit''s base physical and chaos damage per second.');

-- Regeneration (per minute; the client divides by 60).
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('life_regeneration_per_minute', 'life', 'table', '(flat + maximum * percent / 100) * max(0, 1 + regeneration_increased / 100) * factor * max(0, 1 + recovery_increased / 100) * map_multiplier',
 'code; flat (life per minute), maximum (maximum life), percent (% of maximum life per minute), regeneration_increased, recovery_increased, factor (the regeneration factor of the caller), map_multiplier', 1, 'PanelStats.cs', 'Life regenerated per minute (not under Zealot''s Oath, which has its own).'),
('mana_regeneration_per_minute', 'mana', 'table', '(maximum * (105 + percent) / 100 + flat) * max(0, 1 + regeneration_increased / 100) * max(0, 1 + recovery_increased / 100)',
 'code; maximum (maximum mana), percent (% of maximum mana per minute added to the base 105), flat (mana per minute), regeneration_increased, recovery_increased', 1, 'PanelStats.cs', 'Mana regenerated per minute: 105% of maximum mana per minute (1.75% per second) and its additions.');

-- Defences: each part of a rating raised by its increases (the body armour, the shield, a slot ...), and life converted
-- to energy shield.
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('defence_scaled', '', 'table', 'basis * max(0, 100 + increased) / 100', 'code; basis (one part of the armour, evasion or energy shield), increased (its increases, %)', 1, 'CharacterStats.cs', 'One part of a defence rating after its increases, before "more".'),
('life_to_energy_shield', '', 'table', 'conversion == 0 ? 0 : chaos_inoculation ? 1 : max(0, flat_life) * conversion / 100 * max(0, 100 + life_increased + energy_shield_increased) / 100 * (max(0, 100 + life_more) / 100)',
 'code; flat_life (life before increases), conversion (% of life converted), life_increased, energy_shield_increased, life_more, chaos_inoculation (1 or 0)', 1, 'CharacterStats.cs', 'Energy shield from life converted to it: keeps life''s increases and gains energy shield''s.');

-- Monster life.
INSERT INTO fx_quantities (id, unit, formula, expression, takes, built, origin, note) VALUES
('monster_base_life', 'life', 'table', 'max(1, trunc(column * multiplier / 100))', 'code; column (DefaultMonsterStats life for the level and type), multiplier (the variety''s LifeMultiplier, %), level', 1, 'MonsterCatalog.cs', 'A monster''s maximum life before mods.'),
('monster_life_+%_from_rarity', '%', 'table', 'rarity == 1 ? 148 : rarity == 2 ? 390 : rarity == 3 ? 698 : 0', 'code; rarity (0 normal, 1 magic, 2 rare, 3 unique)', 1, 'MonsterCatalog.cs', 'More life of a magic, rare or unique monster (the rarity''s own monster mod).'),
('party_monster_life_+%', '%', 'table', 'max(0, players - 1) * (rarity == 1 ? 60 : rarity == 2 ? 80 : rarity == 3 ? 100 : 50)', 'code; players (in the party), rarity (0 normal, 1 magic, 2 rare, 3 unique)', 1, 'PartyBonus.cs', 'Increased monster life per player beyond the first.');
