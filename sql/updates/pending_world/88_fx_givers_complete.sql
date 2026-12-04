-- Complete all rule givers (Priority #4):
--   stat, item (worn items + utility & recovery flasks with flask-effect scaling), skill,
--   area (maps, scarabs, fragments, Atlas passives — both standing AreaGrants and event/conditional rules),
--   passive (allocated tree, ascendancy, descendancy, anointed, and cluster notable passives),
--   buff (timed buffs, core buffs, and active AreaBuffs),
--   currency (item_use rules matched by currency name or metadata path),
--   always (rules always live with no source stat required),
--   monster (monster mods & varieties on active, hit, when_hit, and death triggers).

-- 1. Widen fx_rule_sources.kind to include 'passive' and 'monster' (keeping all existing rows and foreign keys).
CREATE TABLE fx_rule_sources_v2 (
    rule TEXT NOT NULL REFERENCES fx_rules(id) ON DELETE CASCADE,
    ord INTEGER NOT NULL DEFAULT 0,
    kind TEXT NOT NULL CHECK (kind IN ('stat', 'item', 'currency', 'area', 'buff', 'skill', 'always', 'passive', 'monster')),
    key TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (rule, ord)
) STRICT;

INSERT INTO fx_rule_sources_v2 (rule, ord, kind, key)
SELECT rule, ord, kind, key FROM fx_rule_sources;

DROP TABLE fx_rule_sources;
ALTER TABLE fx_rule_sources_v2 RENAME TO fx_rule_sources;
CREATE INDEX fx_rule_sources_key ON fx_rule_sources (kind, key);

-- 2. Track all giver kinds in fx_givers (same shape as fx_targets / fx_triggers / fx_actions).
CREATE TABLE fx_givers (
    id TEXT PRIMARY KEY,
    key_is TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT NOT NULL DEFAULT '',
    note TEXT
) STRICT;

INSERT INTO fx_givers (id, key_is, built, origin, note) VALUES
('stat', 'Stats.Id (global actor stat)', 1, 'gear, passives, buffs', 'The actor''s summed global stats from equipment, passives, ascendancies, buffs, and area modifiers.'),
('item', 'Stats.Id (local item/flask stat)', 1, 'worn items, utility and recovery flasks', 'Local stats on worn items and on flasks in the flask bar. Standing ("active") flask rules hold while either a utility flask or a recovery (life/mana/hybrid) flask is active, scaled by flask effect.'),
('skill', 'Stats.Id on granted skill', 1, 'item-granted skills', 'Stats on an item-granted skill carrier (cooldown, uses, level exposed as source data).'),
('area', 'Stats.Id on map/area/scarab/atlas', 1, 'map mods, scarabs, fragments, atlas passives', 'Area-level stats from MapMods and KeptAreaStats: unconditional active grants go through AreaGrants, and event or conditional rules run through the area carrier.'),
('passive', 'PassiveSkills.Id or PassiveSkillGraphId', 1, 'passive tree, ascendancies, anoints, cluster jewels', 'Allocated passive nodes across the main tree, ascendancy, descendancy, anoints, and cluster jewel notables.'),
('buff', 'BuffDefinitions.Id (or onslaught/phasing/arcane_surge/fortify)', 1, 'active player buffs', 'Active timed buffs, core player buffs, and AreaBuffs currently on the actor.'),
('currency', 'BaseItemTypes.Name or Metadata path', 1, 'crafting currencies', 'Currency items used on a target item via the item_use trigger.'),
('always', 'empty', 1, 'always-on actor rules', 'Always live for the actor without needing a source stat, gated by its conditions and needs.'),
('monster', 'Stats.Id, variety:<prefix>, or always', 1, 'monster mods, map monster mods', 'Monster-owned rules compiled into MonsterRules and executed on active, hit, when_hit, and death.');

-- 3. Mark death (monster deaths) and item_use (currency/item use) triggers built.
UPDATE fx_triggers SET
    built = 1,
    takes = 'whose: monster (default for monster rules)',
    note = 'A monster died. Fires monster death rules (charge, recover, grant, ground) once per death.'
WHERE id = 'death';

UPDATE fx_triggers SET
    built = 1,
    takes = '',
    note = 'An item or currency was used on a target item (ItemUseEvent). Pairs with source kind "currency" and target "item_target".'
WHERE id = 'item_use';

-- 4. Real game rules powered by the new area and monster givers (engine = 'effects').
INSERT INTO fx_modifiers (stat, ord, quantity, how, scale, target, note) VALUES
('map_monster_malediction_on_hit', 0, 'map_monster_malediction_on_hit', 'flat', 1, 'enemies_area', 'Hands the map modifier to the area''s monsters so the monster_malediction_on_hit rule fires.')
ON CONFLICT(stat, ord) DO NOTHING;

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('area_player_onslaught_on_kill', 'area', 'Players have a #% chance to gain Onslaught on Kill for 4 seconds', NULL, 'built', 'parts', 'Area/map/scarab event rule: runs through the area carrier.', 'effects'),
('monster_malediction_on_hit', 'monsters', 'Monsters inflict Malediction on hit', NULL, 'built', 'parts', 'Monster hit rule: inflicts 4s Malediction (-10% damage dealt, +10% damage taken) on the hit player.', 'effects'),
('monster_frenzy_charges_to_allies_on_death', 'monsters', 'Monster grants Frenzy Charges to nearby allies on death', NULL, 'built', 'parts', 'Monster death rule: grants a Frenzy Charge to nearby allied monsters within the stat''s radius.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('area_player_onslaught_on_kill', 0, 'area', 'map_player_onslaught_on_kill_%'),
('monster_malediction_on_hit', 0, 'monster', 'map_monster_malediction_on_hit'),
('monster_frenzy_charges_to_allies_on_death', 0, 'monster', 'monster_grants_frenzy_charges_to_allies_within_distance_on_death');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('area_player_onslaught_on_kill', 0, 'kill', '{}'),
('monster_malediction_on_hit', 0, 'hit', '{}'),
('monster_frenzy_charges_to_allies_on_death', 0, 'death', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('area_player_onslaught_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('area_player_onslaught_on_kill', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('monster_malediction_on_hit', 0, 'grant', '{"bundle":{"name":"malediction","shows":"malediction","stats":{"damage_+%":-10,"base_damage_taken_+%":10}}}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":4}]'),
('monster_frenzy_charges_to_allies_on_death', 0, 'charge', '{"type":"frenzy"}', 'allies_near', '{"radius":{"from":"roll"},"exclude_self":true}', '1', '[]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'map_player_onslaught_on_kill_%' THEN 'area_player_onslaught_on_kill'
    WHEN 'map_monster_malediction_on_hit' THEN 'monster_malediction_on_hit'
    WHEN 'monster_grants_frenzy_charges_to_allies_within_distance_on_death' THEN 'monster_frenzy_charges_to_allies_on_death'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'map_player_onslaught_on_kill_%',
    'map_monster_malediction_on_hit',
    'monster_grants_frenzy_charges_to_allies_within_distance_on_death'
);
