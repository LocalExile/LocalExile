-- Guaranteed unique pools of the Delve, Abyss and Synthesis bosses from the wiki's drop samples, replacing the
-- 'poewiki-3.29' estimates of 2026_12_06_013941_complete_329_parity_and_future_pools.sql, which put the Precursor rings on
-- the wrong bosses and left Ahkeli's Mountain, Uzaza's Mountain, Tecrod's Gaze and The Apostate with no source at all
-- (Agents/docs/game/loot-parity-checklist.md, E4.3). Weights are the samples' percentages (the pool picks one by weight).
-- Rows that leave a pool stay, enabled = 0.

-- A row that moves to another boss or out of a pool.
UPDATE drop_boss_pools
   SET enabled = 0,
       notes = COALESCE(notes || ' ', '') || 'Retired 2026-12: not in this boss''s wiki drop sample.'
 WHERE enabled = 1 AND pool_group = 'guaranteed_unique'
   AND ((boss_id = 'Metadata/Monsters/LeagueDelve/VaalCityBoss' AND item_id IN ('Ahkeli''s Meadow', 'Putembo''s Meadow'))
     OR (boss_id = 'Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss' AND item_id IN ('Ahkeli''s Valley', 'Putembo''s Valley'))
     OR (boss_id = 'Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3' AND item_id IN ('Kurgal''s Gaze', 'Putembo''s Mountain'))
     OR (boss_id = 'Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2' AND item_id = 'Darkness Enthroned'));
UPDATE drop_boss_pools
   SET enabled = 0,
       notes = COALESCE(notes || ' ', '') || 'Retired 2026-12: not in this Venarius fight''s wiki drop sample.'
 WHERE enabled = 1
   AND boss_id IN ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss',
                   'Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone')
   AND ((pool_group = 'guaranteed_unique' AND item_id = 'Nebulis') OR (pool_group = 'uber_unique' AND item_id = 'Bottled Faith'));

-- The pools. A row already there takes the sample's weight; a missing one is added.
INSERT INTO drop_boss_pools
    (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
VALUES
    -- Ahuatotli, the Blind: https://www.poewiki.net/wiki/Ahuatotli,_the_Blind (3.25.0, n=100). Doryani's Machinarium (16%)
    -- is a map, not modelled here, so the uniques share the rest.
    ('Metadata/Monsters/LeagueDelve/VaalCityBoss', 'guaranteed_unique', 'Cerberus Limb', 'unique', 60, 1, 1, 0, 1, 'estimated', 'poewiki Ahuatotli, the Blind (3.25.0, n=100)', 'Cerberus Limb 60%'),
    ('Metadata/Monsters/LeagueDelve/VaalCityBoss', 'guaranteed_unique', 'Ahkeli''s Mountain', 'unique', 8, 1, 1, 0, 1, 'estimated', 'poewiki Ahuatotli, the Blind (3.25.0, n=100)', 'Precursor ring 8%'),
    ('Metadata/Monsters/LeagueDelve/VaalCityBoss', 'guaranteed_unique', 'Uzaza''s Meadow', 'unique', 8, 1, 1, 0, 1, 'estimated', 'poewiki Ahuatotli, the Blind (3.25.0, n=100)', 'Precursor ring 8%'),
    ('Metadata/Monsters/LeagueDelve/VaalCityBoss', 'guaranteed_unique', 'Putembo''s Valley', 'unique', 8, 1, 1, 0, 1, 'estimated', 'poewiki Ahuatotli, the Blind (3.25.0, n=100)', 'Precursor ring 8%'),
    -- Aul, the Crystal King: https://www.poewiki.net/wiki/Aul,_the_Crystal_King (3.25.0, n=100).
    ('Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss', 'guaranteed_unique', 'Aul''s Uprising', 'unique', 61, 1, 1, 0, 1, 'estimated', 'poewiki Aul, the Crystal King (3.25.0, n=100)', 'Aul''s Uprising 61%'),
    ('Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss', 'guaranteed_unique', 'Crown of the Tyrant', 'unique', 15, 1, 1, 0, 1, 'estimated', 'poewiki Aul, the Crystal King (3.25.0, n=100)', 'Crown of the Tyrant 15%'),
    ('Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss', 'guaranteed_unique', 'Ahkeli''s Meadow', 'unique', 8, 1, 1, 0, 1, 'estimated', 'poewiki Aul, the Crystal King (3.25.0, n=100)', 'Precursor ring 8%'),
    ('Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss', 'guaranteed_unique', 'Uzaza''s Valley', 'unique', 8, 1, 1, 0, 1, 'estimated', 'poewiki Aul, the Crystal King (3.25.0, n=100)', 'Precursor ring 8%'),
    ('Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss', 'guaranteed_unique', 'Putembo''s Mountain', 'unique', 8, 1, 1, 0, 1, 'estimated', 'poewiki Aul, the Crystal King (3.25.0, n=100)', 'Precursor ring 8%'),
    -- Kurgal, the Blackblooded: https://www.poewiki.net/wiki/Kurgal,_the_Blackblooded (3.25.0, n=100); both socket
    -- variants of a unique are one row. Kurgal spawns in no area yet (Agents/status/monsters.md), so this is data only.
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3', 'guaranteed_unique', 'Hale Negator', 'unique', 50, 1, 1, 0, 1, 'estimated', 'poewiki Kurgal, the Blackblooded (3.25.0, n=100)', 'Hale Negator 40% + 10% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3', 'guaranteed_unique', 'Command of the Pit', 'unique', 20, 1, 1, 0, 1, 'estimated', 'poewiki Kurgal, the Blackblooded (3.25.0, n=100)', 'Command of the Pit 15% + 5% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3', 'guaranteed_unique', 'Ahkeli''s Valley', 'unique', 10, 1, 1, 0, 1, 'estimated', 'poewiki Kurgal, the Blackblooded (3.25.0, n=100)', 'Precursor ring 10%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3', 'guaranteed_unique', 'Uzaza''s Mountain', 'unique', 10, 1, 1, 0, 1, 'estimated', 'poewiki Kurgal, the Blackblooded (3.25.0, n=100)', 'Precursor ring 10%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3', 'guaranteed_unique', 'Putembo''s Meadow', 'unique', 10, 1, 1, 0, 1, 'estimated', 'poewiki Kurgal, the Blackblooded (3.25.0, n=100)', 'Precursor ring 10%'),
    -- Ulaman and Amanamu share one table: https://www.poewiki.net/wiki/Ulaman,_Sovereign_of_the_Well and
    -- https://www.poewiki.net/wiki/Amanamu,_Liege_of_the_Lightless (3.21.0-3.29.0, n=574). Darkness Enthroned (50%) and
    -- the Stygian Vise base (100%, not 5%) are additional drops on both, not pool entries.
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Lightpoacher', 'unique', 31, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Lightpoacher 30% + ~1% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Tombfist', 'unique', 28, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Tombfist 27% + ~1% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Bubonic Trail', 'unique', 28, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Bubonic Trail 27% + ~1% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Shroud of the Lightless', 'unique', 3.2, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Shroud of the Lightless ~3% + ~0.2% (3 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Amanamu''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Kurgal''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Tecrod''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'guaranteed_unique', 'Ulaman''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'independent', 'Darkness Enthroned', 'unique', 0.5, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'additional drop 50%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'independent', 'Metadata/Items/Belts/BeltAbyss', 'other', 1.0, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well (3.21.0-3.29.0, n=574)', 'Stygian Vise additional drop 100%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Lightpoacher', 'unique', 31, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Lightpoacher 30% + ~1% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Tombfist', 'unique', 28, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Tombfist 27% + ~1% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Bubonic Trail', 'unique', 28, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Bubonic Trail 27% + ~1% (2 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Shroud of the Lightless', 'unique', 3.2, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Shroud of the Lightless ~3% + ~0.2% (3 sockets)'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Amanamu''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Kurgal''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Tecrod''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'guaranteed_unique', 'Ulaman''s Gaze', 'unique', 2.5, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Gaze 2.5%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'independent', 'Darkness Enthroned', 'unique', 0.5, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'additional drop 50%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'independent', 'Metadata/Items/Belts/BeltAbyss', 'other', 1.0, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless (3.21.0-3.29.0, n=574)', 'Stygian Vise additional drop 100%'),
    -- Venarius: https://www.poewiki.net/wiki/Venarius. Regular: 3.25.0-3.27.0 (n=201). Uber: 3.28.0 (n=315), the sample
    -- nearest 3.29 (3.30.0's n=100 gives The Apostate 3%). The boss's level picks the pool (KillRewards.RollKillLoot: uber
    -- from level 85), for the Cortex fight and the standalone one alike.
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'guaranteed_unique', 'Offering to the Serpent', 'unique', 43, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Offering to the Serpent 43%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'guaranteed_unique', 'Perepiteia', 'unique', 43, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Perepiteia 43%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'guaranteed_unique', 'Garb of the Ephemeral', 'unique', 9, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Garb of the Ephemeral 9%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'guaranteed_unique', 'Bottled Faith', 'unique', 5, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Bottled Faith 5%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'uber_unique', 'Mask of the Tribunal', 'unique', 34, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Mask of the Tribunal 34%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'uber_unique', 'Nebulis', 'unique', 34, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Nebulis 34%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'uber_unique', 'Circle of Ambition', 'unique', 19, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Circle of Ambition 19%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'uber_unique', 'Rational Doctrine', 'unique', 5, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Rational Doctrine 5%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss', 'uber_unique', 'The Apostate', 'unique', 8, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'The Apostate 8%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'guaranteed_unique', 'Offering to the Serpent', 'unique', 43, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Offering to the Serpent 43%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'guaranteed_unique', 'Perepiteia', 'unique', 43, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Perepiteia 43%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'guaranteed_unique', 'Garb of the Ephemeral', 'unique', 9, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Garb of the Ephemeral 9%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'guaranteed_unique', 'Bottled Faith', 'unique', 5, 1, 1, 0, 1, 'estimated', 'poewiki Venarius (3.25.0-3.27.0, n=201)', 'Bottled Faith 5%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'uber_unique', 'Mask of the Tribunal', 'unique', 34, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Mask of the Tribunal 34%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'uber_unique', 'Nebulis', 'unique', 34, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Nebulis 34%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'uber_unique', 'Circle of Ambition', 'unique', 19, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Circle of Ambition 19%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'uber_unique', 'Rational Doctrine', 'unique', 5, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'Rational Doctrine 5%'),
    ('Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBossStandalone', 'uber_unique', 'The Apostate', 'unique', 8, 1, 1, 1, 1, 'estimated', 'poewiki Venarius (Uber, 3.28.0, n=315)', 'The Apostate 8%')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET
    weight_or_chance = excluded.weight_or_chance, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;
