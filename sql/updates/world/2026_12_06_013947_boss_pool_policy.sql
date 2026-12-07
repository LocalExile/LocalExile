-- Boss pool policy: every drop_bosses row says how its kill loot is decided, so falling back to the global pool is a
-- visible decision and not an accident (Agents/docs/game/boss-drops.md section 1).
--   per_boss    the boss has its own enabled rows in drop_boss_pools / drop_boss_items
--   pinnacle    a pinnacle or uber endgame boss with its own rows (Shapers/Elders and their guardians, Conquerors, Sirus,
--               Maven, Exarch, Eater, Black Star, Infinite Hunger, Incarnations, Catarina, Atziri)
--   campaign    an act or quest boss with no pool; the kill rolls the global pool plus the first-kill bonus
--   unique_map  a unique-map boss with no pool; rolls the global pool (the unique-map rewards are a separate work item)
--   global      a map boss with no pool; rolls the global pool scaled by its own variety rarity/quantity mods
-- A pinnacle-family boss without rows of its own follows its category. Policy is decided here, once; the load check in
-- DropDataValidation fails when per_boss/pinnacle has no enabled rows.

ALTER TABLE drop_bosses ADD COLUMN pool_policy TEXT NOT NULL DEFAULT 'global'
    CHECK (pool_policy IN ('per_boss', 'global', 'campaign', 'unique_map', 'pinnacle'));

-- Orphans: drop_boss_pools / drop_boss_items rows whose boss id was missing from drop_bosses. All 24 ids are real
-- client MonsterVarieties (League "Standalone"/Menagerie/Wild variants, the Kosis/Omniphobia Affliction bosses, Medved,
-- Vorana, Lycia, the King in the Mists base variety), not typos of an existing boss, so they are added, not renamed.
INSERT OR IGNORE INTO drop_bosses (boss_id, boss_name, area_id, category, enabled, source, confidence, pool_policy) VALUES
    ('Metadata/Monsters/BreachBosses/BreachBossChaosMapStandalone', 'Chayula, Who Dreamt', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/BreachBosses/BreachBossColdMapStandalone', 'Tul, Creeping Avalanche', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/BreachBosses/BreachBossFireMapStandalone', 'Xoph, Dark Embers', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/BreachBosses/BreachBossLightningMapStandalone', 'Esh, Forked Thought', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/BreachBosses/BreachBossPhysicalMapStandalone', 'Uul-Netol, Unburdened Flesh', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueAffliction/AfflictionDemonBossFinal', 'Kosis, The Revelation', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueAffliction/AfflictionDemonBossFinalWild', 'Kosis, The Revelation', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueAffliction/AfflictionDemonBossPhysical', 'Omniphobia, Fear Manifest', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueAffliction/AfflictionDemonBossPhysicalWild', 'Omniphobia, Fear Manifest', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueAzmeri/VoodooKingBoss/VoodooKingBoss', 'The King in the Mists', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBossMenagerie', 'Saqawal, First of the Sky', NULL, 'map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBossMenagerie', 'Craiceann, First of the Deep', NULL, 'map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMenagerie', 'Fenumus, First of the Night', NULL, 'map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBossMenagerie', 'Farrul, First of the Plains', NULL, 'map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueExpedition/Medved/MedvedBoss', 'Medved, Feller of Heroes', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueExpedition/ReaperBoss/ReaperBoss_', 'Vorana, Last to Fall', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueHeist/Boss/UnbreakableMk1MapStandalone', 'Nightmare of the Unbreakable', NULL, 'map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss', 'Lycia, Herald of the Scourge', NULL, 'map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerGuardian1Standalone', 'Altered Synthete', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerGuardian2Standalone', 'Augmented Synthete', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerGuardian3Standalone', 'Twisted Synthete', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisSoulstealerGuardian4__Standalone', 'Rewritten Synthete', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'Venarius', NULL, 'other', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss'),
    ('Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBossStandalone', 'The Trialmaster', NULL, 'unique-map', 1, 'client MonsterVarieties; drop rows already referenced this id', 'estimated', 'per_boss');
UPDATE drop_bosses SET pool_policy = CASE
    WHEN (EXISTS (SELECT 1 FROM drop_boss_pools p WHERE p.boss_id = drop_bosses.boss_id AND p.enabled = 1)
          OR EXISTS (SELECT 1 FROM drop_boss_items i WHERE i.boss_id = drop_bosses.boss_id AND i.enabled = 1))
         AND (boss_id LIKE 'Metadata/Monsters/AtlasBosses/%' OR boss_id LIKE 'Metadata/Monsters/AtlasExiles/%'
              OR boss_id LIKE 'Metadata/Monsters/MavenBoss/%' OR boss_id LIKE 'Metadata/Monsters/AtlasInvaders/%'
              OR boss_id LIKE 'Metadata/Monsters/AtlasMemory/%Boss%' OR boss_id IN ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2')
              OR boss_id LIKE 'Metadata/Monsters/Atziri/%' OR boss_id LIKE 'Metadata/Monsters/IncaShadowBoss/%')
         THEN 'pinnacle'
    WHEN EXISTS (SELECT 1 FROM drop_boss_pools p WHERE p.boss_id = drop_bosses.boss_id AND p.enabled = 1)
         OR EXISTS (SELECT 1 FROM drop_boss_items i WHERE i.boss_id = drop_bosses.boss_id AND i.enabled = 1) THEN 'per_boss'
    WHEN category = 'campaign' THEN 'campaign'
    WHEN category = 'unique-map' THEN 'unique_map'
    ELSE 'global'
END;
