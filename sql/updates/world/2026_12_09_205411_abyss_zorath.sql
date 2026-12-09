-- Zorath, Vile Assembled (The Lightless Hollow, AbyssLeagueBoss3) and Zorath's Eyes (3.29, poewiki Zorath,_Vile_Assembled
-- and the four Zorath's Eye pages; poedb Abyss). The four Eyes drop from the bosses that guard them, not from the league
-- in general, so the generic league and reward-pool catalogue rows for them are retired (rows stay, enabled = 0).
-- Except the Eye of the Inevitable, whose boss, Kurgal, spawns in no area yet: its league row stays enabled, but no code rolls
-- the league rows of drop_currency_sources (ItemDrops reads only core/GlobalRare), so the Eye has no drop source until he does.
UPDATE drop_currency_sources SET enabled = 0
 WHERE source_kind = 'league' AND source_id = 'Abyss' AND currency_id LIKE 'Metadata/Items/MapFragments/AbyssPinnacleKey%'
   AND currency_id <> 'Metadata/Items/MapFragments/AbyssPinnacleKeyHypnotic';
UPDATE drop_reward_pools SET enabled = 0 WHERE pool_id = 'abyss_pinnacle_keys';

-- Eye of Authority (AbyssPinnacleKeySearching): Ulaman ~20%. Eye of Malevolence (AbyssPinnacleKeyMurderous): Amanamu ~20%.
-- Eye of the Inevitable (AbyssPinnacleKeyHypnotic): Kurgal ~50%, a preliminary figure on the wiki. Eye of the Endless
-- (AbyssPinnacleKeyGhastly): Catarina 50%, already in drop_boss_pools for both of her fights, so nothing is added here.
INSERT OR IGNORE INTO drop_boss_pools
    (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
VALUES
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1', 'independent', 'Metadata/Items/MapFragments/AbyssPinnacleKeySearching', 'other', 0.20, 1, 1, 0, 1, 'estimated', 'poewiki Ulaman, Sovereign of the Well / Zorath''s Eye of Authority', 'Ulaman: Zorath''s Eye of Authority ~20%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2', 'independent', 'Metadata/Items/MapFragments/AbyssPinnacleKeyMurderous', 'other', 0.20, 1, 1, 0, 1, 'estimated', 'poewiki Amanamu, Liege of the Lightless / Zorath''s Eye of Malevolence', 'Amanamu: Zorath''s Eye of Malevolence ~20%'),
    ('Metadata/Monsters/ReligiousTemplar/AbyssLichBoss3', 'independent', 'Metadata/Items/MapFragments/AbyssPinnacleKeyHypnotic', 'other', 0.50, 1, 1, 0, 1, 'estimated', 'poewiki Kurgal, the Blackblooded / Zorath''s Eye of the Inevitable (chance marked preliminary)', 'Kurgal: Zorath''s Eye of the Inevitable ~50%, PRELIMINARY on the wiki');

-- Zorath's own drop: one guaranteed unique rolled by these weights (the wiki chances; the six uniques add up to 100).
-- Crystalfall Support is a separate ~10% extra drop, independent of that roll.
UPDATE drop_bosses SET pool_policy = 'pinnacle'
 WHERE boss_id = 'Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss';
INSERT OR IGNORE INTO drop_boss_pools
    (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
VALUES
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'guaranteed_unique', 'Subsume the Source', 'unique', 40.0, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Zorath helmet ~40%'),
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'guaranteed_unique', 'Spinesnatch', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Zorath two-handed axe ~20%'),
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'guaranteed_unique', 'Festering Vengeance', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Historic Abyss jewel ~10%'),
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'guaranteed_unique', 'Extinguishing Grasp', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Historic Abyss jewel ~10%'),
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'guaranteed_unique', 'Baleful Dominion', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Historic Abyss jewel ~10%'),
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'guaranteed_unique', 'Destructive Aspiration', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Historic Abyss jewel ~10%'),
    ('Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss', 'independent', 'Metadata/Items/Gems/SupportGemCrystalfall', 'gem', 0.10, 1, 1, 0, 1, 'estimated', 'poewiki Zorath, Vile Assembled', 'Crystalfall Support ~10%');
