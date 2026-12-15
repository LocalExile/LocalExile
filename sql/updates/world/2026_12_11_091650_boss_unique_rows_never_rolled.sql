-- Boss unique rows that never rolled (Agents/docs/game/loot-parity-checklist.md, E4.3).
-- ItemDrops.BossDrops rolls a drop_boss_items unique with no chance only for a boss without drop_boss_pools uniques, so on
-- a boss that has a pool these rows were dead. The wiki's tables for these fights do not list them either: they are the
-- Uber fights' drops, another boss's, or a Grand Heist curio (Replica Eternity Shroud). The rows stay, enabled = 0.
--   The Elder: https://www.poewiki.net/wiki/The_Elder (regular: Cyclopean Coil, Blasphemer's Grasp, Impresence,
--     Hopeshredder, Nebuloch, Shimmeron) and https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) (Uber Elder).
--   The Shaper: https://www.poewiki.net/wiki/The_Shaper. Sublime Vision: drop_boss_pools keeps it on Uber Shaper only
--     (boss-drops.md 2b, poedb followed). Incarnation of Neglect: https://www.poewiki.net/wiki/Incarnation_of_Neglect
--     (Betrayal's Sting, Venarius' Astrolabe and Legacy of the Rose are the regular fight's, already in its pool).
-- Impresence on the regular Elder (~20%, single-curse variants) is left out: unique_item_variants has no Impresence
-- variants, so the row would drop the Uber fight's version.
UPDATE drop_boss_items
   SET enabled = 0,
       notes = COALESCE(notes || ' ', '') || 'Retired 2026-12: never rolled (the boss has a drop_boss_pools unique pool), not in this fight''s wiki table.'
 WHERE enabled = 1 AND chance IS NULL AND item_kind = 'unique'
   AND ((boss_id = 'Metadata/Monsters/AtlasBosses/TheElder/TheElder' AND item_id IN
            ('Call of the Void', 'Disintegrator', 'Impresence', 'Indigon', 'Mark of the Elder', 'Mark of the Shaper',
             'Replica Eternity Shroud', 'The Devourer of Minds', 'The Eternity Shroud', 'Venarius'' Astrolabe',
             'Voidfletcher', 'Voidforge'))
     OR (boss_id = 'Metadata/Monsters/AtlasBosses/TheShaperBoss' AND item_id IN
            ('Call of the Void', 'Disintegrator', 'Impresence', 'Indigon', 'Mark of the Shaper', 'Replica Eternity Shroud',
             'The Eternity Shroud', 'Venarius'' Astrolabe', 'Voidfletcher', 'Voidforge'))
     OR (boss_id = 'Metadata/Monsters/AtlasBosses/TheElder/TheElderUber' AND item_id = 'Sublime Vision')
     OR (boss_id = 'Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER' AND item_id IN
            ('Betrayal''s Sting', 'Venarius'' Astrolabe', 'Legacy of the Rose')));

-- Lycia, Herald of the Scourge (Sanctum). The Sanctum module drops her loot when the run completes
-- (SanctumEncounter.CompleteSanctumRun): the Unique Relic from the wiki's pool, then the unique that relic unlocks
-- (SanctumTables.LyciaRelicUniqueDrops: Balance of Terror, Sandstorm Visage, Eternal Damnation, Winds of Fate,
-- Original Sin). Her kill also went through KillRewards, so these rows added a second, unconditional unique to every
-- kill. https://www.poewiki.net/wiki/Lycia: those uniques are "guaranteed conditional" drops, never without their relic.
-- The pool goes, and with no rows left her policy is global (per_boss needs rows: DropDataValidation).
-- The Nightmare of Lycia (Lycia2BossMap) keeps her own rows.
UPDATE drop_boss_pools
   SET enabled = 0,
       notes = COALESCE(notes || ' ', '') || 'Retired 2026-12: the Sanctum module drops Lycia''s relics and conditional uniques.'
 WHERE boss_id = 'Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss' AND enabled = 1;
UPDATE drop_boss_items
   SET enabled = 0,
       notes = COALESCE(notes || ' ', '') || 'Retired 2026-12: the Sanctum module drops Lycia''s relics and conditional uniques.'
 WHERE boss_id = 'Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss' AND enabled = 1;
UPDATE drop_bosses SET pool_policy = 'global'
 WHERE boss_id = 'Metadata/Monsters/LeagueSanctum/Boss/Lycia2Boss';
