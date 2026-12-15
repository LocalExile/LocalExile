-- Schema and core lookup tables for the unified EffectRules engine:
-- widens fx_rule_sources to all engine source kinds (keeping fx_stats view intact),
-- and adds fx_reads_as, effect_skills, and effect_buffs.

DROP VIEW IF EXISTS fx_stats;

CREATE TABLE fx_rule_sources_wide (
    rule TEXT NOT NULL REFERENCES fx_rules(id) ON DELETE CASCADE,
    ord INTEGER NOT NULL DEFAULT 0,
    kind TEXT NOT NULL CHECK (kind IN ('stat', 'item', 'area', 'buff', 'skill', 'always', 'passive', 'monster')),
    key TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (rule, ord)
) STRICT;

INSERT INTO fx_rule_sources_wide (rule, ord, kind, key)
SELECT rule, ord, kind, key FROM fx_rule_sources;

DROP TABLE fx_rule_sources;

ALTER TABLE fx_rule_sources_wide RENAME TO fx_rule_sources;

CREATE INDEX fx_rule_sources_key ON fx_rule_sources (kind, key);

CREATE VIEW fx_stats (stat, handled, ref, note) AS
SELECT s.key, 'rule', min(s.rule), NULL
FROM fx_rule_sources s JOIN fx_rules r ON r.id = s.rule
WHERE r.enabled = 1 AND s.kind = 'stat'
GROUP BY s.key
UNION ALL
SELECT n.stat, n.handled, n.ref, n.note FROM fx_stat_notes n
WHERE n.stat NOT IN (SELECT s.key FROM fx_rule_sources s JOIN fx_rules r ON r.id = s.rule WHERE r.enabled = 1 AND s.kind = 'stat');

CREATE TABLE fx_reads_as (
    actor TEXT NOT NULL CHECK (actor IN ('monster', 'player')),
    stat TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    reads TEXT NOT NULL,
    scale REAL NOT NULL DEFAULT 1,
    note TEXT,
    PRIMARY KEY (actor, stat, ord)
) STRICT;

CREATE TABLE effect_skills (
    effect TEXT NOT NULL PRIMARY KEY,
    how TEXT NOT NULL,
    art TEXT,
    scale REAL NOT NULL DEFAULT 1,
    seconds REAL NOT NULL DEFAULT 2,
    radius INTEGER,
    hits INTEGER NOT NULL DEFAULT 1 CHECK (hits >= 1),
    every REAL NOT NULL DEFAULT 0 CHECK (every >= 0),
    spread INTEGER NOT NULL DEFAULT 0 CHECK (spread >= 0),
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    note TEXT
) STRICT;

CREATE TABLE effect_buffs (
    effect TEXT NOT NULL PRIMARY KEY,
    buff TEXT,
    routine TEXT,
    seconds REAL CHECK (seconds IS NULL OR seconds > 0),
    stats TEXT NOT NULL DEFAULT '{}',
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    note TEXT,
    CHECK (buff IS NOT NULL OR routine IS NOT NULL)
) STRICT;

INSERT INTO fx_reads_as (actor, stat, ord, reads, scale, note) VALUES
    ('monster', 'elemental_damage_taken_+%', 0, 'fire_damage_taken_+%', 1.0, 'Monsters take each element''s own.'),
    ('monster', 'elemental_damage_taken_+%', 1, 'cold_damage_taken_+%', 1.0, NULL),
    ('monster', 'elemental_damage_taken_+%', 2, 'lightning_damage_taken_+%', 1.0, NULL),
    ('monster', 'keystone_unwavering_stance', 0, 'base_cannot_be_stunned', 1.0, 'The part of Unwavering Stance a monster has code for; "cannot evade" has none yet.'),
    ('monster', 'resist_all_%', 0, 'base_resist_all_elements_%', 1.0, '"to all Resistances": the three elements and chaos.'),
    ('monster', 'resist_all_%', 1, 'base_chaos_damage_resistance_%', 1.0, NULL);

INSERT INTO effect_skills (effect, how, art, scale, seconds, radius, hits, every, spread, enabled, checked, note) VALUES
    ('BitingBraidNova', 'area', 'BitingBraidNova', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Caustic Retribution (Biting Braid). Art: the client''s own. Damage per character level, a guess'),
    ('BlindingAura', 'worn', NULL, 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Blinding Aura: its rule gives virtual_nearby_enemies_are_blinded, which blinds within 35 cells; light radius does not grow it yet'),
    ('BoneNova', 'area', 'BoneSegmentExplode', 1.0, 2.0, 18, 1, 0.0, 0, 1, 0, 'Bone Nova on hitting a bleeding enemy: the real one is a nova of 9 bone projectiles; here one hit around the target. Art and radius are guesses'),
    ('DeathAura', 'aura', 'unique_deaths_oath_aura,unique_deaths_oath_aura,AncestralTotemChaosDegen', 1.0, 2.0, 30, 1, 0.0, 0, 1, 0, 'Death Aura (Death''s Oath): its chaos damage per minute to enemies within 30 cells, a guess (the stat set has no radius). art: the buff on the enemies inside, the buff the wearer states as the aura''s source, the circle drawn at the radius (a guess). The character''s damage-over-time modifiers are not applied'),
    ('FieryImpactHeistMaceImplicit', 'area', 'InfernalCryOnHitExplodeEffect', 1.0, 2.0, 15, 1, 0.0, 0, 1, 0, 'Fiery Impact (the heist maces'' implicit): an attack with the weapon around the target. Art: Infernal Cry''s on-hit explosion (the skill''s action is that one); radius a guess'),
    ('FireBurstOnHit', 'area', 'PrismaticBurstFire', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Essence of Hysteria. Art: a guess'),
    ('GoreShockwave', 'area', 'ShockwaveSlamPulseBlood', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Gore Shockwave on melee hit with 150 Strength: an attack with the weapon, radius from the skill. Art: a guess'),
    ('IcicleBurst', 'area', 'FrostBombExplosion', 1.0, 2.0, 18, 1, 0.0, 0, 1, 0, 'Icicle Burst on hitting a frozen enemy: the real one is a nova of 9 icicles; here one hit around the target. Art and radius are guesses'),
    ('IgnitionBlast', 'area', 'IgnitionBlastExplode', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Art: the client''s own for the skill; size unchecked. Its "% of the monster''s maximum life as fire" part is not dealt yet'),
    ('LightningBolt', 'area', 'HeraldOfThunderStrike', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Choir of the Storm, Voice of the Storm. Art: a guess (the tables name none for the skill)'),
    ('LightningBoltOnHit', 'area', 'HeraldOfThunderStrike', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'The mutated Mjolner''s Lightning Bolt. Art: a guess, as Lightning Bolt''s'),
    ('RainOfArrowsTriggered', 'area', 'RainOfArrows', 1.0, 2.0, 14, 1, 0.0, 0, 1, 0, 'Rain of Arrows when you attack with a bow (Lioneye''s Paws): one attack hit around the aim instead of a volley. Art: the gem''s own; radius a guess'),
    ('RepeatingShockwave', 'pulse', 'FireNovaEnchantment', 0.42, 2.0, 18, 1, 0.5, 0, 1, 0, 'Abberath''s Fury (Abberath''s Hooves): a burst around the character every half second while moving. Art, radius 18 and the period are guesses; scale 0.42 measured from a recording so the ring ends about where the hit does'),
    ('ShieldShatter', 'area', 'ShieldShatterExplosion', 1.0, 2.0, 20, 1, 0.0, 0, 1, 0, 'Shield Shatter on block. Art: the client''s own; radius 20 a guess (the stat set has none). Its 4 second added spell damage buff is not given yet'),
    ('SolartwineBlindingNova', 'area', 'SolartwineNova', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Blazing Glare (Solartwine). Art: the client''s own. Damage: its added fire damage per level taken as per character level, a guess'),
    ('StalkingPustule', 'area', 'VolatileDeadExplode', 1.0, 2.0, 15, 1, 0.0, 0, 1, 0, 'An approximation: the real orb seeks an enemy before it bursts; here it bursts where the kill was. Art: Volatile Dead''s burst, a guess'),
    ('StormCascadeTriggered', 'area', 'StormCallImpact', 1.0, 2.0, 8, 6, 0.08, 8, 1, 0, 'Storm Cascade on attack: the real one is 6 spikes in a line toward the aim; here 6 hits around the aim. Art and sizes are guesses'),
    ('TentacleSmash', 'area', 'ElderTentacleSlamImpact', 1.0, 2.0, 14, 1, 0.0, 0, 1, 0, 'Tentacle Whip on kill: an attack with the weapon where the enemy died. Art and radius are guesses'),
    ('ToxicRainTriggered', 'area', 'ToxicRainProjectile', 1.0, 2.0, 12, 1, 0.0, 0, 1, 0, 'Toxic Rain when you attack with a bow (Replica Lioneye''s Paws): one attack hit around the aim; the pods and their damage over time are not made. Art and radius are guesses'),
    ('TriggeredConsecrate', 'ground', 'ConsecratedGround', 1.0, 5.0, 14, 1, 0.0, 0, 1, 1, 'Consecrate on critical strike (Gifts from Above): consecrated ground where the strike landed, for the skill''s 5 seconds. Radius a guess'),
    ('TriggeredExplosion', 'area', 'FireNovaEnchantment', 1.0, 2.0, NULL, 1, 0.0, 0, 1, 0, 'Fire Burst on Kill. Art: a guess'),
    ('TriggeredMoltenStrike', 'area', 'MoltenStrikeProjectileImpact', 1.0, 2.0, 6, 4, 0.1, 12, 1, 0, 'Molten Burst on melee hit: 4 molten balls landing around the target. Art: Molten Strike''s; sizes guessed'),
    ('TriggeredShockedGround', 'ground', 'ShockedGround', 1.0, 5.0, 14, 1, 0.0, 0, 1, 1, 'Shock Ground when hit (Ylfeban''s Trickery): shocked ground under the character; enemies on it are Shocked at 15%. Radius a guess'),
    ('TriggeredStarfall', 'area', 'StarfellImpact', 1.0, 2.0, 5, 22, 0.05, 16, 1, 0, 'Starfall on melee critical hit: 22 arrows (its projectile count) falling around the target. Art: the client''s own impact; sizes guessed'),
    ('UniqueEnchantmentOfInfernoOnCrit', 'area', 'EnchantmentMeteorImpact', 1.0, 2.0, 10, 20, 0.1, 22, 1, 0, 'Commandment of Inferno on crit: a storm around the character, a meteor every fire_storm_fireball_delay_ms (100) for its 2 seconds. The meteor''s radius and the storm''s width are guesses (the old Firestorm''s 10 and about 25); art: the enchantment''s meteor impact, the falling meteor is not shown'),
    ('VoidShot', 'area', NULL, 1.0, 2.0, 12, 1, 0.0, 0, 1, 1, 'Void Shot (Voidfletcher): one attack hit around the aim instead of a projectile that bursts. No art; radius a guess');

INSERT INTO effect_buffs (effect, buff, routine, seconds, stats, enabled, checked, note) VALUES
    ('JunTriggeredBloodRage', NULL, 'BloodRage', NULL, '{}', 1, 0, 'Blood Rage on kill (a veiled weapon mod): the gem''s own routine with the item skill''s numbers'),
    ('ShadeForm', 'shade_form', NULL, NULL, '{"physical_immunity":1,"stealth_+%":"stealth_+%"}', 1, 0, 'Shade Form (Shadowstitch). Its cooldown should not recover while the buff lasts: not modelled'),
    ('ShadeFormWhenHit', 'shade_form', NULL, NULL, '{"physical_immunity":1,"stealth_+%":"stealth_+%"}', 1, 0, 'Shade Form when hit. Its cooldown should not recover while the buff lasts: not modelled');
