-- PoE Wiki, Ultimatum (Rewards): the boots and wand are round rewards. The ring is the boss drop.
UPDATE unique_items SET encounter_only = 1 WHERE name IN ('Ixchel''s Temptation', 'Gamblesprint');
UPDATE unique_drop_levels SET tier = 'boss', source = 'PoE Wiki: Ultimatum, The Trialmaster'
 WHERE name = 'Ixchel''s Temptation';
UPDATE unique_drop_levels SET tier = 'league', source = 'PoE Wiki: Ultimatum, Rewards'
 WHERE name IN ('Temptation Step', 'Gamblesprint', 'Relic of the Pact');

-- MonsterVarieties 9055 is used both in a trial and in the Tower. Keep the independent Tainted Catalysts.
-- Primary weights use the 203 kills tagged 3.25/3.26 in the public Trialmaster log
-- (spreadsheet 11R83C1Fe88CVMWLRjlfX_IyNcPLSrhkx9HAo6pO2EXU, gid 934055292), estimates for 3.29.
DELETE FROM drop_boss_pools
 WHERE boss_id = 'Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBoss'
 AND pool_group = 'guaranteed_unique' AND item_id = 'Temptation Step';
WITH choices(name, weight) AS (VALUES
    ('Ixchel''s Temptation', 91), ('Glimpse of Chaos', 83), ('Yaomac''s Accord', 15),
    ('Mahuxotl''s Machination', 13), ('Hateforge', 1)
)
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, confidence, source, notes)
SELECT 'Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBoss', 'guaranteed_unique', name, 'unique',
       weight, 'estimated', 'PoE Wiki: Ultimatum; Trialmaster log 3.25-3.26', 'One primary unique, 203 recorded kills'
FROM choices WHERE true
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET weight_or_chance = excluded.weight_or_chance,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- Glimpse of Chaos has a special implicit, not a fixed explicit quantity roll. Preserve
-- "Can be modified while Corrupted" as an explicit. PoEDB: Glimpse of Chaos, Mods,
-- excluding item quantity (removed from corruption outcomes in 3.25).
DELETE FROM unique_item_mods WHERE name = 'Glimpse of Chaos' AND mod = 'CorruptUntilFiveImplicits';
UPDATE unique_item_mods SET mod = 'CorruptUntilFiveImplicits'
 WHERE name = 'Glimpse of Chaos' AND mod = 'UniqueSpecialCorruptionItemQuantity_';
INSERT INTO unique_item_roll_groups (name, base_type, grp, count, section)
VALUES ('Glimpse of Chaos', 'Metadata/Items/Armours/Helmets/HelmetDexInt10', 0, 1, 4);
WITH choices(ord, mod, weight) AS (VALUES
    (0, 'UniqueSpecialCorruptionAreaOfEffect_', 1000),
    (1, 'UniqueSpecialCorruptionSkillEffectDuration', 1000),
    (2, 'UniqueSpecialCorruptionSocketedGemsManaMultiplier_', 1000),
    (3, 'UniqueSpecialCorruptionCooldownRecoverySpeed__', 500),
    (4, 'UniqueSpecialCorruptionAdditionalProjectile', 200),
    (5, 'UniqueSpecialCorruptionAuraEffect', 1000),
    (6, 'UniqueSpecialCorruptionCurseEffect___', 1000),
    (7, 'UniqueSpecialCorruptionSocketedGemLevel', 500),
    (8, 'UniqueSpecialCorruptionAllMinCharges', 500),
    (9, 'UniqueSpecialCorruptionNearbyEnemiesBlinded', 500),
    (10, 'UniqueSpecialCorruptionNearbyEnemiesMalediction', 200),
    (11, 'UniqueSpecialCorruptionNearbyEnemiesCrushed', 500)
)
INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod, weight)
SELECT 'Glimpse of Chaos', 'Metadata/Items/Armours/Helmets/HelmetDexInt10', 0, ord, mod, weight FROM choices;
