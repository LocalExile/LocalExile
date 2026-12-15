-- Independent rolls, consumed by Game.RollBossAspect after encounter and level checks.
-- Pre-3.30 sources: https://www.poewiki.net/wiki/Item_piece
-- Observations: https://docs.google.com/spreadsheets/d/11R83C1Fe88CVMWLRjlfX_IyNcPLSrhkx9HAo6pO2EXU
-- Count only runs since 3.23 (the rework). Older "Frags" were a different reward.
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, confidence, source, notes) VALUES
    ('Metadata/Monsters/Atziri/Atziri2', 'vaal_aspect', 'Beauty', 'unique', 13.0 / 109,
     'estimated', 'UberAtziri, 3.23-3.25', 'The Alluring Abyss only'),
    ('Metadata/Monsters/LeagueDelve/VaalCityBoss', 'vaal_aspect', 'Curiosity', 'unique', 40.0 / 100,
     'estimated', 'PoE Wiki: Ahuatotli, the Blind, 3.25', 'Azurite Mine level 80+, also 4/10 in Delve, 3.24'),
    ('Metadata/Monsters/LeagueIncursion/VaalSaucerBoss', 'vaal_aspect', 'Ambition', 'unique', 33.0 / 315,
     'estimated', 'Roomba, 3.29', 'Temple of Atzoatl level 80+, independent of Vials'),
    ('Metadata/Monsters/DemonBosses/DemonBoss3/DemonBoss3Map', 'vaal_aspect', 'Cooperation', 'unique', 68.0 / 451,
     'estimated', 'Stuff, Vaal Temple, 3.23-3.26', 'K''aj A''alai only. Runs include Kirac missions')
ON CONFLICT (boss_id, pool_group, item_id) DO NOTHING;
