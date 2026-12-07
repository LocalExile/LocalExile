-- Pinnacle boss drop pools, aligned with the R10 research (poewiki boss pages plus poedb "Dropped by", 3.29 only).
-- GGG publishes no boss drop chances: every row below is community data, `confidence` 'estimated', `source` the page.
-- A poewiki percent is used as the weight/chance. Where no rate is published the row uses the existing convention for an
-- unknown rate (a small independent chance) and its notes say 'rate unknown-source'. On a poedb vs poewiki conflict the
-- poedb "Dropped by" field wins and the notes record the conflict. Wrong rows are retired (enabled = 0), never deleted.
-- Rows of the same key are upserted, so a disabled row (the old Atziri Mortal fragment chances) is re-enabled corrected.
--
--   Shaper Guardian fragments: the Hydra and Minotaur pool rows were swapped
--   Atziri Mortal fragments: wrong names on the ids; a ~35% chance drop, not always dropped
--   Uber reliquary keys: Uber Neglect held Fear's Traumatic key, Uber Fear none
--   The Maven gets an uber pool; Atziri2 (the Alluring Abyss monster) gets the uber rows and pool_policy 'pinnacle'
--   uber pools lose the normal-only uniques; cards of areas or other bosses leave the boss rows
--   Orb of Conflict only from the Maven; Black Star / Infinite Hunger uniques are chance drops; missing drops added
--   Sirus: his rows are now read (Modules/Core/Game/Monster/Sirus.Native.cs no longer hard-codes the rewards)

-- ===== drop_boss_pools: corrected and added rows =====

-- AtlasBosses/TheShaperBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'guaranteed_unique', 'Shaper''s Touch', 'unique', 56.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 56% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'guaranteed_unique', 'Voidwalker', 'unique', 30.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'guaranteed_unique', 'Solstice Vigil', 'unique', 11.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 11% used as the weight/chance; poedb lists no drop restriction for Solstice Vigil (conflict, poewiki kept)'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'guaranteed_unique', 'Dying Sun', 'unique', 3.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 3% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Echoes of Creation', 'unique', 32.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 32% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Entropic Devastation', 'unique', 31.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 31% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'The Unblinking Eye', 'unique', 19.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 19% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'The Tides of Time', 'unique', 16.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 16% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Starforge', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_independent', 'Sublime Vision', 'unique', 0.02, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki ~2%, encounter-only; poedb limits it to Uber The Shaper (poewiki also lists Uber Uber Elder: conflict, poedb followed)'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'independent', 'Metadata/Items/Gems/SupportGemVoidstorm', 'gem', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'independent', 'Metadata/Items/Currency/CurrencyAddModToRareShaper', 'currency', 0.13, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 13% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'independent', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod', 'currency', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki 3% used as the weight/chance; was 0.15'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_independent', 'Metadata/Items/MapFragments/UberShaperVaultKey', 'other', 0.01, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Shaper ; https://poedb.tw/us/The_Shaper', 'poewiki Cosmic Reliquary Key ~1%; was 0.02')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/TheElder/TheElder
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'guaranteed_unique', 'Cyclopean Coil', 'unique', 30.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'guaranteed_unique', 'Blasphemer''s Grasp', 'unique', 26.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 26% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'guaranteed_unique', 'Hopeshredder', 'unique', 8.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'guaranteed_unique', 'Nebuloch', 'unique', 8.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'guaranteed_unique', 'Shimmeron', 'unique', 8.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Watcher''s Eye', 'unique', 0.4, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 40% used as the weight/chance; 2-mod eye, was 0.25'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Metadata/Items/Currency/CurrencyAddModToRareElder', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 12% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Metadata/Items/Gems/SupportGemEldritchBlasphemy', 'gem', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 10% used as the weight/chance (~10%)'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod', 'currency', 0.02, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 2% used as the weight/chance (~2%)'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Metadata/Items/DivinationCards/DivinationCardVoidOfTheElements', 'card', 0.005, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder ; https://poedb.tw/us/The_Elder', 'poewiki 0.5% used as the weight/chance (<=0.5%)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/TheElder/TheElderUber
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Mark of the Shaper', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 35% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Mark of the Elder', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 35% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Voidfletcher', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 20% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Indigon', 'unique', 8.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Disintegrator', 'unique', 2.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'The Eternity Shroud', 'unique', 5.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 5% used as the weight/chance; poewiki places it in Uber Uber Elder, poedb limit says Uber The Elder (conflict, poedb followed)'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Call of the Void', 'unique', 46.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 46% used as the weight/chance; Uber Uber Elder'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'The Devourer of Minds', 'unique', 28.5, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 28.5% used as the weight/chance; Uber Uber Elder'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Impresence', 'unique', 10.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 10% used as the weight/chance; Uber Uber Elder; full-power 2-curse variant'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Soul Ascension', 'unique', 9.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 9% used as the weight/chance; Uber Uber Elder'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Voidforge', 'unique', 1.5, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 1.5% used as the weight/chance; Uber Uber Elder'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_independent', 'Curio of Decay', 'unique', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 5% used as the weight/chance; Uber Uber Elder encounter drop'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_independent', 'Metadata/Items/MapFragments/UberUberElderVaultKey', 'other', 0.015, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki Decaying Reliquary Key ~1.5%; was 0.02'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'independent', 'Metadata/Items/Gems/SupportGemVoidShockwave', 'gem', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'independent', 'Metadata/Items/Currency/CurrencyAddModToRareShaper', 'currency', 0.13, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 13% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'independent', 'Metadata/Items/Currency/CurrencyAddModToRareElder', 'currency', 0.13, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 13% used as the weight/chance'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'independent', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod', 'currency', 0.06, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 6% used as the weight/chance; was 0.25'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardVoidOfTheElements', 'card', 0.01, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 1% used as the weight/chance (<=1%)'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAuspiciousAmbitions', 'card', 0.005, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Elder_(The_Shaper%27s_Realm) ; https://poedb.tw/us/The_Elder', 'poewiki 0.5% used as the weight/chance (<0.5%)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile5
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'guaranteed_unique', 'Hands of the High Templar', 'unique', 43.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 43% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'guaranteed_unique', 'Crown of the Inward Eye', 'unique', 32.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 32% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'guaranteed_unique', 'The Burden of Truth', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 20% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'guaranteed_unique', 'Thread of Hope', 'unique', 5.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 5% used as the weight/chance; Small to Very Large variants'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'Thread of Hope', 'unique', 44.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 44% used as the weight/chance; Massive variant'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'The Tempest Rising', 'unique', 28.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 28% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'Zana''s Ingenuity', 'unique', 18.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 18% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'Oriath''s End', 'unique', 9.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 9% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'The Saviour', 'unique', 1.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 1% used as the weight/chance; poewiki <=1%'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'independent', 'Metadata/Items/Gems/SupportGemAnnihilation', 'gem', 0.07, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 7% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'independent', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod', 'currency', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 5% used as the weight/chance; was 0.15'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'independent', 'Metadata/Items/AtlasExiles/ApplyInfluence', 'currency', 0.2, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 20% used as the weight/chance (Awakener''s Orb)'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.04, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki 4% used as the weight/chance'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_independent', 'Metadata/Items/MapFragments/UberSirusVaultKey', 'other', 0.015, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Sirus,_Awakener_of_Worlds ; https://poedb.tw/us/Sirus%2C_Awakener_of_Worlds', 'poewiki Oubliette Reliquary Key ~1.5%; was 0.02')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- MavenBoss/MavenBrainBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Legacy of Fury', 'unique', 41.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 41% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Graven''s Secret', 'unique', 17.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 17% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Arn''s Anguish', 'unique', 17.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 17% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Olesya''s Delight', 'unique', 17.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 17% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Doppelgänger Guise', 'unique', 7.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 7% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_unique', 'Viridi''s Veil', 'unique', 52.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 52% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_unique', 'Impossible Escape', 'unique', 31.5, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 31.5% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_unique', 'Grace of the Goddess', 'unique', 14.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 14% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_unique', 'Progenesis', 'unique', 2.5, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 2.5% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_unique', 'Echoforge', 'unique', 1.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 1% used as the weight/chance; poedb limit Uber The Maven, poewiki lists the normal Maven (conflict, poedb followed)'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'independent', 'Metadata/Items/Gems/SupportGemInvertTheRules', 'gem', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'independent', 'Metadata/Items/Currency/CurrencyConflictOrb', 'currency', 0.32, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 32% used as the weight/chance; was 0.45'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAuspiciousAmbitions', 'card', 0.0005, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 0.05% used as the weight/chance (<0.05%)'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Metadata/Items/Gems/SupportGemEmpowerPlus', 'gem', 0.0067, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki ~2% total for the three Awakened gems; ~0.67% each'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Metadata/Items/Gems/SupportGemEnhancePlus', 'gem', 0.0067, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki ~2% total for the three Awakened gems; ~0.67% each'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Metadata/Items/Gems/SupportGemEnlightenPlus', 'gem', 0.0067, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki ~2% total for the three Awakened gems; ~0.67% each'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Metadata/Items/Gems/SupportGemEclipse', 'gem', 0.02, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Curio of Potential', 'unique', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki 5% used as the weight/chance; uber encounter drop'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Metadata/Items/MapFragments/UberMavenVaultKey', 'other', 0.007, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Maven ; https://poedb.tw/us/The_Maven', 'poewiki Shiny Reliquary Key ~0.7%; was 0.02')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/CleansingMonsters/CleansingBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'guaranteed_unique', 'Dawnbreaker', 'unique', 63.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 63% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'guaranteed_unique', 'Dawnstrider', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 35% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'guaranteed_unique', 'Dissolution of the Flesh', 'unique', 2.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'The Annihilating Light', 'unique', 45.5, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 45.5% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'Annihilation''s Approach', 'unique', 29.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 29% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'Crystallised Omniscience', 'unique', 24.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 24% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'The Celestial Brace', 'unique', 1.5, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 1.5% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_independent', 'Forbidden Flame', 'unique', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 5% used as the weight/chance; hidden-ascendancy variant; regular Exarch kept off per poedb'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'independent', 'Metadata/Items/Gems/SupportGemOverheat', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki lists it, no rate published; rate unknown-source'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'independent', 'Metadata/Items/Currency/CurrencyEldritchEmber4', 'currency', 0.15, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 15% used as the weight/chance; Exceptional Eldritch Ember, was 0.3'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAuspiciousAmbitions', 'card', 0.01, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 1% used as the weight/chance (<1%)'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_independent', 'Curio of Absorption', 'unique', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 5% used as the weight/chance; uber encounter drop'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_independent', 'Metadata/Items/MapFragments/UberSearingExarchVaultKey', 'other', 0.015, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki Archive Reliquary Key 1.5%; was 0.02')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/ConsumeMonsters/ConsumeBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'guaranteed_unique', 'Inextricable Fate', 'unique', 55.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 55% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'guaranteed_unique', 'The Gluttonous Tide', 'unique', 43.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 43% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'guaranteed_unique', 'Melding of the Flesh', 'unique', 2.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_unique', 'Ravenous Passion', 'unique', 68.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 68% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_unique', 'Ashes of the Stars', 'unique', 30.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_unique', 'Nimis', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 2% used as the weight/chance (~2%)'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_independent', 'Forbidden Flesh', 'unique', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 5% used as the weight/chance; hidden-ascendancy variant; regular Eater kept off per poedb'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'independent', 'Metadata/Items/Gems/SupportGemGluttony', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki lists it, no rate published; rate unknown-source'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'independent', 'Metadata/Items/Currency/CurrencyEldritchIchor4', 'currency', 0.15, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 15% used as the weight/chance; Exceptional Eldritch Ichor, was 0.3'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAuspiciousAmbitions', 'card', 0.01, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki lists it, no rate published; rate unknown-source'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_independent', 'Curio of Consumption', 'unique', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 5% used as the weight/chance; uber encounter drop'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_independent', 'Metadata/Items/MapFragments/UberEaterOfWorldsVaultKey', 'other', 0.01, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki Visceral Reliquary Key 1%; was 0.02')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/BlackStarMonsters/BlackStarBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'independent', 'Polaric Devastation', 'unique', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 3-5% chance drop, the base (low) value used; the high value is for rare/corrupted invitations'),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'independent', 'Sudden Dawn', 'unique', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 3-5% chance drop, the base (low) value used; the high value is for rare/corrupted invitations'),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'independent', 'The Eternal Struggle', 'unique', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 5-10% chance drop, the base (low) value used; the high value is for rare/corrupted invitations; poedb limits The Eternal Struggle to the Black Star')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/DoomMonsters/DoomBoss_
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'independent', 'Ceaseless Feast', 'unique', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 3-5% chance drop, the base (low) value used'),
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'independent', 'Black Zenith', 'unique', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 3-5% chance drop, the base (low) value used'),
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardChokingGuilt', 'card', 0.01, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 1% used as the weight/chance (~1%); was 0.08')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasMemory/AngerBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_unique', 'Servant of Decay', 'unique', 50.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 50% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_unique', 'The Unseen Hue', 'unique', 37.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 37% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_unique', 'Enmity''s Embrace', 'unique', 11.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 11% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_unique', 'Starcaller', 'unique', 2.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'independent', 'Bound By Destiny', 'unique', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'independent', 'Metadata/Items/Gems/SupportGemGreaterDevour', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 5% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'independent', 'Metadata/Items/Currency/CurrencyMoreZanaInfluencedItems', 'currency', 0.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 50% used as the weight/chance (Orb of Intention)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeGeneric', 'currency', 33.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: one guaranteed Astrolabe, 33% Templar (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeHarvest', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeAbyss', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBreach', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeRitual', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBlight', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeUltimatum', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeDelirium', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeLegion', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeExpedition', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeSettlers', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasMemory/AngerBossUBER
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'The Caged Mammoth', 'unique', 60.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 60% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'Coiling Whisper', 'unique', 36.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 36% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'Wing of the Wyvern', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 2% used as the weight/chance; poedb shows no drop restriction for it (conflict, poewiki kept)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'Woespike', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_independent', 'Metadata/Items/MapFragments/UberIgnoranceVaultKey', 'other', 0.01, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki Traumatic Reliquary Key ~1% (the client name of UberIgnoranceVaultKey; the old data gave it to Neglect)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'independent', 'Bound By Destiny', 'unique', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'independent', 'Metadata/Items/Gems/SupportGemGreaterDevour', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 5% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'independent', 'Metadata/Items/Currency/CurrencyMoreZanaInfluencedItems', 'currency', 0.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki 50% used as the weight/chance (Orb of Intention)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeGeneric', 'currency', 33.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: one guaranteed Astrolabe, 33% Templar (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeHarvest', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeAbyss', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBreach', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeRitual', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBlight', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeUltimatum', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeDelirium', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeLegion', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeExpedition', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeSettlers', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Fear ; https://poedb.tw/us/Incarnation_of_Fear', 'poewiki: 7.5% each other Astrolabe type (weight = percent)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasMemory/IgnoranceBoss/IgnoranceBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_unique', 'Betrayal''s Sting', 'unique', 50.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 50% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_unique', 'The Arkhon''s Tools', 'unique', 38.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 38% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_unique', 'Venarius'' Astrolabe', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_unique', 'Legacy of the Rose', 'unique', 2.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'independent', 'Bound By Destiny', 'unique', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'independent', 'Metadata/Items/Gems/SupportGemFrostmage', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 5% used as the weight/chance (~5%)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'independent', 'Metadata/Items/Currency/CurrencyAddZanaInfluence', 'currency', 0.33, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 33% used as the weight/chance (Orb of Remembrance)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardMonochrome', 'card', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 3% used as the weight/chance (~3%)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeGeneric', 'currency', 33.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: one guaranteed Astrolabe, 33% Templar (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeHarvest', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeAbyss', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBreach', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeRitual', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBlight', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeUltimatum', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeDelirium', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeLegion', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeExpedition', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeSettlers', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasMemory/IgnoranceBoss/IgnoranceBossUBER
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Refuge in Isolation', 'unique', 55.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 55% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Bitter Instinct', 'unique', 30.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Haunting Memories', 'unique', 13.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 13% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Festering Resentment', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_independent', 'Metadata/Items/MapFragments/UberNeglectVaultKey', 'other', 0.01, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki Lonely Reliquary Key ~1%'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'independent', 'Bound By Destiny', 'unique', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'independent', 'Metadata/Items/Gems/SupportGemFrostmage', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 5% used as the weight/chance (~5%)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'independent', 'Metadata/Items/Currency/CurrencyAddZanaInfluence', 'currency', 0.33, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 33% used as the weight/chance (Orb of Remembrance)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'independent', 'Metadata/Items/DivinationCards/DivinationCardMonochrome', 'card', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki 3% used as the weight/chance (~3%)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeGeneric', 'currency', 33.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: one guaranteed Astrolabe, 33% Templar (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeHarvest', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeAbyss', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBreach', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeRitual', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBlight', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeUltimatum', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeDelirium', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeLegion', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeExpedition', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeSettlers', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Neglect ; https://poedb.tw/us/Incarnation_of_Neglect', 'poewiki: 7.5% each other Astrolabe type (weight = percent)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasMemory/BenevolenceBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_unique', 'Bonemeld', 'unique', 55.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 55% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_unique', 'The Dark Monarch', 'unique', 35.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 35% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_unique', 'Seven Teachings', 'unique', 8.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_unique', 'Wine of the Prophet', 'unique', 2.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'independent', 'Bound By Destiny', 'unique', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'independent', 'Metadata/Items/Gems/SupportGemCongregation', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki lists it, no rate published; rate unknown-source'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'independent', 'Metadata/Items/Currency/CurrencyRemoveZanaInfluence', 'currency', 0.33, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 33% used as the weight/chance (Orb of Unravelling)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeGeneric', 'currency', 33.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: one guaranteed Astrolabe, 33% Templar (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeHarvest', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeAbyss', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBreach', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeRitual', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBlight', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeUltimatum', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeDelirium', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeLegion', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeExpedition', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeSettlers', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasMemory/BenevolenceBossUBER
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'The Hallowed Monarch', 'unique', 54.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 54% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'Whispers of Infinity', 'unique', 30.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'Wellwater Phylactery', 'unique', 14.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 14% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'The Golden Charlatan', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_independent', 'Metadata/Items/MapFragments/UberBenevolenceVaultKey', 'other', 0.01, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki Reverent Reliquary Key ~1%; was 0.02'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'independent', 'Bound By Destiny', 'unique', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'independent', 'Metadata/Items/Gems/SupportGemCongregation', 'gem', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki lists it, no rate published; rate unknown-source'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'independent', 'Metadata/Items/Currency/CurrencyRemoveZanaInfluence', 'currency', 0.33, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki 33% used as the weight/chance (Orb of Unravelling)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeGeneric', 'currency', 33.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: one guaranteed Astrolabe, 33% Templar (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeHarvest', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeAbyss', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBreach', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeRitual', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeBlight', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeUltimatum', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeDelirium', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeLegion', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeExpedition', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'guaranteed_fragment', 'Metadata/Items/Currency/AstrolabeSettlers', 'currency', 7.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Incarnation_of_Dread ; https://poedb.tw/us/Incarnation_of_Dread', 'poewiki: 7.5% each other Astrolabe type (weight = percent)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile1
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardSuccorOfTheSinless', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareCrusader', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile1Apparition
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardSuccorOfTheSinless', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1Apparition', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareCrusader', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile1ApparitionUber
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardSuccorOfTheSinless', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'poewiki Cargo item drops of Baran; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareCrusader', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Baran,_the_Crusader', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile2_
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2_', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareRedeemer', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile2Apparition
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareRedeemer', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile2ApparitionUber
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'poewiki Cargo item drops of Veritania; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareRedeemer', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Veritania,_the_Redeemer', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile3
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardCouncilOfCats', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareHunter', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile3Apparition
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardCouncilOfCats', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3Apparition', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareHunter', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile3ApparitionUber
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardCouncilOfCats', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'poewiki Cargo item drops of Al-Hezmin; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareHunter', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Al-Hezmin,_the_Hunter', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile4
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheStrategist', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareWarlord', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile4Apparition
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheStrategist', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareWarlord', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasExiles/AtlasExile4ApparitionUber
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardDementophobia', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEternalWar', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfPrescience', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFateWorseThanDeath', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheStrategist', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'poewiki Cargo item drops of Drox; rate unknown-source'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'independent', 'Metadata/Items/AtlasExiles/AddModToRareWarlord', 'currency', 0.12, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Drox,_the_Warlord', 'own Conqueror''s Exalted Orb, rate unpublished, kept the existing 12%; also on the Apparition ids because poewiki Cargo ties the drops to ApparitionUber')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/HydraBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/HydraBoss', 'guaranteed_currency', 'Metadata/Items/MapFragments/CurrencyShaperFragment4', 'other', 1.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Hydra', 'Fragment of the Hydra (the old pool row held the Minotaur fragment)'),
    ('Metadata/Monsters/AtlasBosses/HydraBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardPerfection', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Hydra', 'poewiki lists the card for all four Shaper Guardians; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/MinotaurBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/MinotaurBoss', 'guaranteed_currency', 'Metadata/Items/MapFragments/CurrencyShaperFragment2', 'other', 1.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Minotaur', 'Fragment of the Minotaur (the old pool row held the Hydra fragment)'),
    ('Metadata/Monsters/AtlasBosses/MinotaurBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardPerfection', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Minotaur', 'poewiki lists the card for all four Shaper Guardians; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/ChimeraBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/ChimeraBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardPerfection', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Chimera', 'poewiki lists the card for all four Shaper Guardians; rate unknown-source'),
    ('Metadata/Monsters/AtlasBosses/ChimeraBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardAFamiliarCall', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Chimera', 'poewiki lists the card for the Chimera only; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/PhoenixBoss
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/PhoenixBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardPerfection', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/Guardian_of_the_Phoenix', 'poewiki lists the card for all four Shaper Guardians; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/TheElder/ElderGuardian1
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Enslaver', 'poewiki Cargo item drops; rate unknown-source'),
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheHaleHeart', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Enslaver', 'poewiki Cargo item drops; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/TheElder/ElderGuardian2
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eradicator', 'poewiki Cargo item drops; rate unknown-source'),
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheHaleHeart', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eradicator', 'poewiki Cargo item drops; rate unknown-source'),
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2', 'independent', 'Metadata/Items/DivinationCards/DivinationCardRecklessAmbition', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eradicator', 'poewiki Cargo item drops; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/TheElder/ElderGuardian3
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Constrictor', 'poewiki Cargo item drops; rate unknown-source'),
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian3', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheHaleHeart', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Constrictor', 'poewiki Cargo item drops; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasBosses/TheElder/ElderGuardian4_
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Purifier', 'poewiki Cargo item drops; rate unknown-source'),
    ('Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheHaleHeart', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Purifier', 'poewiki Cargo item drops; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- LeagueBetrayal/BetrayalCatarina1
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'guaranteed_unique', 'Cinderswallow Urn', 'unique', 30.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'guaranteed_unique', 'Spinehail', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 20% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'guaranteed_unique', 'The Devouring Diadem', 'unique', 16.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 16% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'guaranteed_unique', 'Bitterbind Point', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'guaranteed_unique', 'The Queen''s Hunger', 'unique', 6.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 6% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'guaranteed_unique', 'Cane of Kulemak', 'unique', 18.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 18% used as the weight/chance; 17% (3 veiled mods) + 1% (4 veiled mods)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/Gems/SupportGemMinionPact', 'gem', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 10% used as the weight/chance (Communion Support)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/Currency/CurrencyRerollRareVeiled', 'currency', 0.25, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 25% used as the weight/chance (Veiled Exalted Orb), was 0.3'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/MapFragments/BetrayalAllflamePack', 'other', 0.6, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 60% used as the weight/chance (Allflame Ember of Kulemak)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/MapFragments/AbyssPinnacleKeyGhastly', 'other', 0.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 50% used as the weight/chance (Zorath''s Eye of the Endless), preliminary'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardNooksCrown', 'card', 0.005, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 0.5% used as the weight/chance (<0.5%)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/DivinationCards/DivinationCardKeepersCorruption', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki lists it, no rate published; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- LeagueBetrayal/BetrayalCatarina2
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'guaranteed_unique', 'Cinderswallow Urn', 'unique', 30.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 30% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'guaranteed_unique', 'Spinehail', 'unique', 20.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 20% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'guaranteed_unique', 'The Devouring Diadem', 'unique', 16.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 16% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'guaranteed_unique', 'Bitterbind Point', 'unique', 10.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 10% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'guaranteed_unique', 'The Queen''s Hunger', 'unique', 6.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 6% used as the weight/chance'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'guaranteed_unique', 'Cane of Kulemak', 'unique', 18.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 18% used as the weight/chance; 17% (3 veiled mods) + 1% (4 veiled mods)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/Gems/SupportGemMinionPact', 'gem', 0.1, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 10% used as the weight/chance (Communion Support)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/Currency/CurrencyRerollRareVeiled', 'currency', 0.25, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 25% used as the weight/chance (Veiled Exalted Orb), was 0.3'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/MapFragments/BetrayalAllflamePack', 'other', 0.6, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 60% used as the weight/chance (Allflame Ember of Kulemak)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/MapFragments/AbyssPinnacleKeyGhastly', 'other', 0.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 50% used as the weight/chance (Zorath''s Eye of the Endless), preliminary'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/DivinationCards/DivinationCardNooksCrown', 'card', 0.005, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki 0.5% used as the weight/chance (<0.5%)'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/DivinationCards/DivinationCardKeepersCorruption', 'card', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Catarina,_Master_of_Undeath&oldid=1697828 ; https://poedb.tw/us/Catarina%2C_Master_of_Undeath', 'poewiki lists it, no rate published; rate unknown-source')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- Atziri/Atziri
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_unique', 'Atziri''s Promise', 'unique', 48.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 48% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_unique', 'Triumvirate Authority', 'unique', 18.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 18% used as the weight/chance; 3-mod variant'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_unique', 'Atziri''s Step', 'unique', 15.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 15% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_unique', 'Doryani''s Invitation', 'unique', 15.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 15% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_unique', 'Doryani''s Catalyst', 'unique', 3.0, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 3% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_unique', 'Pledge of Hands', 'unique', 0.5, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 0.5% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_4', 'other', 0.18, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'Mortal Grief (client name of CurrencyVaalFragment2_4); poewiki 18% used as the chance (35% in total)'),
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_2', 'other', 0.06, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'Mortal Hope (client name of CurrencyVaalFragment2_2); poewiki 6% used as the chance (35% in total)'),
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_1', 'other', 0.08, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'Mortal Rage (client name of CurrencyVaalFragment2_1); poewiki 8% used as the chance (35% in total)'),
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_3', 'other', 0.03, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'Mortal Ignorance (client name of CurrencyVaalFragment2_3); poewiki 3% used as the chance (35% in total)'),
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/Armours/BodyArmours/BodyStrDexInt1', 'other', 0.05, 1, 1, 0, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'Sacrificial Garb base item; poewiki lists it as a chance drop, no rate published; rate unknown-source'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Atziri''s Splendour', 'unique', 42.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 42% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'The Vertex', 'unique', 40.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 40% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Atziri''s Acuity', 'unique', 6.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 6% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Triumvirate Authority', 'unique', 5.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 5% used as the weight/chance; 4-mod variant'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Atziri''s Reflection', 'unique', 4.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 4% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Atziri''s Disfavour', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Atziri''s Rule', 'unique', 1.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 1% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_independent', 'Metadata/Items/Armours/BodyArmours/BodyStrDexInt1', 'other', 0.15, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 15% used as the weight/chance (Sacrificial Garb base item)'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_independent', 'Metadata/Items/Gems/SupportGemVaalSacrifice', 'gem', 0.08, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_independent', 'Metadata/Items/Gems/SupportGemGreaterSpellEcho', 'gem', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 5% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardTriskaidekaphobia', 'card', 0.2, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 20% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfDevotion', 'card', 0.001, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 0.1% used as the weight/chance (<0.1%)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- Atziri/Atziri2
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes) VALUES
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'Atziri''s Splendour', 'unique', 42.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 42% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'The Vertex', 'unique', 40.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 40% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'Atziri''s Acuity', 'unique', 6.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 6% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'Triumvirate Authority', 'unique', 5.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 5% used as the weight/chance; 4-mod variant'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'Atziri''s Reflection', 'unique', 4.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 4% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'Atziri''s Disfavour', 'unique', 2.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 2% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_unique', 'Atziri''s Rule', 'unique', 1.0, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 1% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_independent', 'Metadata/Items/Armours/BodyArmours/BodyStrDexInt1', 'other', 0.15, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 15% used as the weight/chance (Sacrificial Garb base item)'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_independent', 'Metadata/Items/Gems/SupportGemVaalSacrifice', 'gem', 0.08, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 8% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_independent', 'Metadata/Items/Gems/SupportGemGreaterSpellEcho', 'gem', 0.05, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 5% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardTriskaidekaphobia', 'card', 0.2, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 20% used as the weight/chance'),
    ('Metadata/Monsters/Atziri/Atziri2', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardThePriceOfDevotion', 'card', 0.001, 1, 1, 1, 1, 'estimated', 'R10 research: https://www.poewiki.net/index.php?title=Atziri,_Queen_of_the_Vaal&oldid=1636185 ; https://poedb.tw/us/Atziri%2C_Queen_of_the_Vaal', 'poewiki 0.1% used as the weight/chance (<0.1%)')
ON CONFLICT (boss_id, pool_group, item_id) DO UPDATE SET item_kind = excluded.item_kind, weight_or_chance = excluded.weight_or_chance,
    min_count = excluded.min_count, max_count = excluded.max_count, uber_only = excluded.uber_only, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- ===== drop_boss_pools: retired rows (enabled = 0) =====

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): uber-only in poewiki and poedb'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'guaranteed_unique', 'Starforge'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique, uber pools are disjoint since 3.24'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Dying Sun'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Shaper''s Touch'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Solstice Vigil'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Voidwalker'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): an encounter drop, not a pool member (now an uber_independent row)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_unique', 'Sublime Vision'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Colosseum/Pit/Racecourse), not a boss drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheSwordKingsSalute'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source, not a Shaper drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardDesecratedVirtue'),
    ('Metadata/Monsters/AtlasBosses/TheShaperBoss', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardDyingLight'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Uber Uber Elder unique (poewiki and poedb)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'guaranteed_unique', 'The Devourer of Minds'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb Dropped-by lists only Uber Uber The Elder (poewiki also lists the Elder: conflict, poedb followed)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Impresence'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Elder Guardians / Hellscape flesh boss), not an Elder drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElder', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheWorldEater'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Uber Uber Elder only (poewiki and poedb)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Impresence'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'guaranteed_unique', 'Voidforge'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Uber Elder item, not an Uber Uber Elder drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Disintegrator'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Indigon'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Mark of the Elder'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Mark of the Shaper'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Voidfletcher'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): encounter drop of Uber The Shaper only (poedb)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'Sublime Vision'),
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_independent', 'Sublime Vision'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb limit: Uber The Elder only (poewiki says Uber Uber; conflict, poedb followed)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_unique', 'The Eternity Shroud'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb limit: Uber The Elder only; it is a guaranteed_unique member there'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_independent', 'The Eternity Shroud'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Veritania card, not an Uber Elder drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/TheElder/TheElderUber', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardLoveThroughIce'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique, uber pools are disjoint since 3.24'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'Crown of the Inward Eye'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'Hands of the High Templar'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_unique', 'The Burden of Truth'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): now a uber_unique pool member'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_independent', 'Oriath''s End'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_independent', 'The Tempest Rising'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Vaal Flesh Merchant / area card), not a Sirus drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'independent', 'Metadata/Items/DivinationCards/DivinationCardFatefulMeeting'),
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheAwakened'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of Maven''s Invitation: The Feared, not a Sirus drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile5', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardTheGreatestIntentions'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): uber-only unique in poewiki and poedb'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Viridi''s Veil'),
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Grace of the Goddess'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb limit: Uber The Maven (poewiki lists it under the normal Maven at 1%: conflict, poedb followed)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'guaranteed_unique', 'Echoforge'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): now a uber_unique pool member'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'uber_independent', 'Progenesis'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): neither poewiki nor poedb lists Orb of Dominance for the Maven (drop_currency_sources Maven row untouched)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'independent', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Atoll/Channel), not a boss drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/MavenBoss/MavenBrainBoss', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheDestination'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique, uber pools are disjoint since 3.24'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'Dawnbreaker'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'Dawnstrider'),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_unique', 'Dissolution of the Flesh'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): now a uber_unique pool member'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'uber_independent', 'Crystallised Omniscience'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb limits it to the Uber version (poewiki also lists the regular Exarch: conflict, poedb followed)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'independent', 'Forbidden Flame'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Grand Eldritch Ember is listed only for the Black Star'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'independent', 'Metadata/Items/Currency/CurrencyEldritchEmber3'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique, uber pools are disjoint since 3.24'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_unique', 'Inextricable Fate'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_unique', 'Melding of the Flesh'),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_unique', 'The Gluttonous Tide'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): now a uber_unique pool member'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'uber_independent', 'Ashes of the Stars'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb limits it to the Uber version (poewiki also lists the regular Eater: conflict, poedb followed)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'independent', 'Forbidden Flesh'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Grand Eldritch Ichor is listed only for the Infinite Hunger'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'independent', 'Metadata/Items/Currency/CurrencyEldritchIchor3'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): sources list chance drops, not one guaranteed unique (Black Zenith is an Infinite Hunger unique)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'guaranteed_unique', 'Black Zenith'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): sources list chance drops, not one guaranteed unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'guaranteed_unique', 'Polaric Devastation'),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'guaranteed_unique', 'The Eternal Struggle'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): sources list chance drops, not one guaranteed unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'guaranteed_unique', 'Ceaseless Feast'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): poedb limit: Black Star only (poewiki also lists the Infinite Hunger: conflict, poedb followed)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'guaranteed_unique', 'The Eternal Struggle'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): uber-only unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'guaranteed_unique', 'Coiling Whisper'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only or Incarnation of Dread unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'Enmity''s Embrace'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'Starcaller'),
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'uber_unique', 'Whispers of Infinity'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Betrayal''s Sting'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Legacy of the Rose'),
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_unique', 'Venarius'' Astrolabe'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): that key is the Traumatic Reliquary Key, which Incarnation of Fear drops'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'uber_independent', 'Metadata/Items/MapFragments/UberIgnoranceVaultKey'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): uber-only unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_unique', 'The Hallowed Monarch'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): a 10% extra drop in poewiki, not a pool member (now an independent row)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'guaranteed_unique', 'Bound By Destiny'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'Bonemeld'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'The Dark Monarch'),
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'Wine of the Prophet'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): a 10% extra drop in poewiki, not a pool member (now an independent row)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'uber_unique', 'Bound By Destiny'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): swapped: this is Fragment of the Minotaur'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/HydraBoss', 'guaranteed_currency', 'Metadata/Items/MapFragments/CurrencyShaperFragment2'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): swapped: this is Fragment of the Hydra'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasBosses/MinotaurBoss', 'guaranteed_currency', 'Metadata/Items/MapFragments/CurrencyShaperFragment4'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Veiled Chaos Orb is not listed for Catarina (drop_currency_sources Catarina row untouched)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', 'independent', 'Metadata/Items/Currency/CurrencyRerollRareVeiledChaos'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Veiled Chaos Orb is not listed for Catarina (drop_currency_sources Catarina row untouched)'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', 'independent', 'Metadata/Items/Currency/CurrencyRerollRareVeiledChaos'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): the fragments are a ~35% chance drop, not one guaranteed fragment'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_fragment', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_1'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_fragment', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_2'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_fragment', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_3'),
    ('Metadata/Monsters/Atziri/Atziri', 'guaranteed_fragment', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_4'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Vaal Pyramid area / Incursion), not an Atziri drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheAdmirer'),
    ('Metadata/Monsters/Atziri/Atziri', 'independent', 'Metadata/Items/DivinationCards/DivinationCardTheSacrifice'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Abomination/Malformation), not an Atziri drop'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/Atziri/Atziri', 'uber_independent', 'Metadata/Items/DivinationCards/DivinationCardTheInsatiable'));

UPDATE drop_boss_pools SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): normal-only unique'
WHERE (boss_id, pool_group, item_id) IN (VALUES
    ('Metadata/Monsters/Atziri/Atziri', 'uber_unique', 'Pledge of Hands'));

-- ===== drop_boss_items: corrected and added rows =====

-- AtlasInvaders/CleansingMonsters/CleansingBoss
INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyEldritchAddModToRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 5% (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyEldritchRemoveMod', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 5% (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyEldritchRerollRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 5% (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyEldritchEmber4', 'currency', 0.15, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Searing_Exarch ; https://poedb.tw/us/The_Searing_Exarch', 'poewiki 15% (was 0.35)', 1)
ON CONFLICT (boss_id, item_id) DO UPDATE SET item_kind = excluded.item_kind, chance = excluded.chance, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/ConsumeMonsters/ConsumeBoss
INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyEldritchAddModToRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 5% (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyEldritchRemoveMod', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 5% (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyEldritchRerollRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 5% (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyEldritchIchor4', 'currency', 0.15, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Eater_of_Worlds ; https://poedb.tw/us/The_Eater_of_Worlds', 'poewiki 15% (was 0.35)', 1)
ON CONFLICT (boss_id, item_id) DO UPDATE SET item_kind = excluded.item_kind, chance = excluded.chance, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/BlackStarMonsters/BlackStarBoss
INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'Metadata/Items/Currency/CurrencyEldritchEmber3', 'currency', 0.12, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 12-20%, base value used (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'Metadata/Items/Currency/CurrencyEldritchEmber2', 'currency', 0.12, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 12-20%, base value used (was 0.5)', 1),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'Metadata/Items/Currency/CurrencyEldritchAddModToRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 5-10%, base value used (was 0.1)', 1),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'Metadata/Items/Currency/CurrencyEldritchRemoveMod', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 5-10%, base value used (was 0.1)', 1),
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'Metadata/Items/Currency/CurrencyEldritchRerollRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Black_Star ; https://poedb.tw/us/The_Black_Star', 'poewiki 5-10%, base value used (was 0.1)', 1)
ON CONFLICT (boss_id, item_id) DO UPDATE SET item_kind = excluded.item_kind, chance = excluded.chance, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- AtlasInvaders/DoomMonsters/DoomBoss_
INSERT INTO drop_boss_items (boss_id, item_id, item_kind, chance, confidence, source, notes, enabled) VALUES
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'Metadata/Items/Currency/CurrencyEldritchIchor3', 'currency', 0.12, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 12-20%, base value used (was 0.25)', 1),
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'Metadata/Items/Currency/CurrencyEldritchIchor2', 'currency', 0.12, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 12-20%, base value used (was 0.5)', 1),
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'Metadata/Items/Currency/CurrencyEldritchAddModToRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 5-10%, base value used (was 0.1)', 1),
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'Metadata/Items/Currency/CurrencyEldritchRemoveMod', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 5-10%, base value used (was 0.1)', 1),
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'Metadata/Items/Currency/CurrencyEldritchRerollRare', 'currency', 0.05, 'estimated', 'R10 research: https://www.poewiki.net/wiki/The_Infinite_Hunger ; https://poedb.tw/us/The_Infinite_Hunger', 'poewiki 5-10%, base value used (was 0.1)', 1)
ON CONFLICT (boss_id, item_id) DO UPDATE SET item_kind = excluded.item_kind, chance = excluded.chance, enabled = 1,
    confidence = excluded.confidence, source = excluded.source, notes = excluded.notes;

-- ===== drop_boss_items: retired rows (enabled = 0) =====

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Grand Eldritch Ember is listed only for the Black Star'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyEldritchEmber3'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Grand Eldritch Ichor is listed only for the Infinite Hunger'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyEldritchIchor3'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Lesser Eldritch Ember is not a Black Star drop (poewiki lists Greater and Grand)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/BlackStarMonsters/BlackStarBoss', 'Metadata/Items/Currency/CurrencyEldritchEmber1'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Lesser Eldritch Ichor is not an Infinite Hunger drop (poewiki lists Greater and Grand)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasInvaders/DoomMonsters/DoomBoss_', 'Metadata/Items/Currency/CurrencyEldritchIchor1'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven (Fear drops Orb of Intention)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/AngerBoss', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven (Fear drops Orb of Intention)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/AngerBossUBER', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven (Neglect drops Orb of Remembrance)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven (Neglect drops Orb of Remembrance)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven (Dread drops Orb of Unravelling)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBoss', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): Orb of Conflict drops only from the Maven (Dread drops Orb of Unravelling)'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasMemory/BenevolenceBossUBER', 'Metadata/Items/Currency/CurrencyConflictOrb'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): neither poewiki nor poedb lists Orb of Dominance for the Conquerors'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile1ApparitionUber', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): neither poewiki nor poedb lists Orb of Dominance for the Conquerors'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): neither poewiki nor poedb lists Orb of Dominance for the Conquerors'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile3ApparitionUber', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod'));

UPDATE drop_boss_items SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): neither poewiki nor poedb lists Orb of Dominance for the Conquerors'
WHERE (boss_id, item_id) IN (VALUES
    ('Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', 'Metadata/Items/Currency/CurrencyUpgradeInfluenceMod'));

-- ===== drop_card_sources: retired boss rows, and the true source of the cards that are another boss's drop =====

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Vaal Temple/Vaults of Atziri in drop_card_areas), not a boss drop'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheAdmirer', 'boss', 'Metadata/Monsters/Atziri/Atziri'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Abomination/Malformation in drop_card_areas), not a boss drop'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheInsatiable', 'boss', 'Metadata/Monsters/Atziri/Atziri'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Gardens/Haunted Mansion in drop_card_areas), not a boss drop'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheAwakened', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile5'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Atoll/Channel in drop_card_areas), not a boss drop'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheDestination', 'boss', 'Metadata/Monsters/MavenBoss/MavenBrainBoss'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): area card (Pit in drop_card_areas), not a boss drop'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheSwordKingsSalute', 'boss', 'Metadata/Monsters/AtlasBosses/TheShaperBoss'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Elder Guardian card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'boss', 'Metadata/Monsters/AtlasBosses/TheElder/TheElder'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Hellscape flesh boss card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheWorldEater', 'boss', 'TheElder'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Vaal Flesh Merchant card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardFatefulMeeting', 'boss', 'Sirus'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Maven''s Invitation: The Feared card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheGreatestIntentions', 'boss', 'Sirus'),
    ('Metadata/Items/DivinationCards/DivinationCardDyingLight', 'boss', 'Metadata/Monsters/AtlasBosses/TheShaperBoss'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Veritania card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'boss', 'Metadata/Monsters/AtlasBosses/TheElder/TheElderUber'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Incursion temple card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheSacrifice', 'boss', 'Atziri'));

UPDATE drop_card_sources SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired (R10): card of another source (Delve boss card), not a drop of this boss; it stays drop-restricted through the new source row'
WHERE (card_id, source_kind, source_id) IN (VALUES
    ('Metadata/Items/DivinationCards/DivinationCardDesecratedVirtue', 'boss', 'Metadata/Monsters/AtlasBosses/TheShaperBoss'));

INSERT INTO drop_card_sources (card_id, source_kind, source_id, min_map_tier, drop_level, confidence, source, notes, enabled) VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheAdmirer', 'league', 'AreaCard: Vaal Temple, Vaults of Atziri', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: area card, kept drop-restricted (the areas are in drop_card_areas)', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheInsatiable', 'league', 'AreaCard: Abomination, Malformation', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: area card, kept drop-restricted (the areas are in drop_card_areas)', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheAwakened', 'league', 'AreaCard: Gardens, Haunted Mansion', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: area card, kept drop-restricted (the areas are in drop_card_areas)', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheDestination', 'league', 'AreaCard: Atoll, Channel', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: area card, kept drop-restricted (the areas are in drop_card_areas)', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheSwordKingsSalute', 'league', 'AreaCard: Pit', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: area card, kept drop-restricted (the areas are in drop_card_areas)', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'boss', 'Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Elder Guardian card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'boss', 'Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Elder Guardian card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'boss', 'Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian3', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Elder Guardian card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheEldritchDecay', 'boss', 'Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Elder Guardian card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheWorldEater', 'boss', 'HellscapeFleshBoss', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Hellscape flesh boss card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardFatefulMeeting', 'boss', 'Vaal Flesh Merchant', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Vaal Flesh Merchant card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheGreatestIntentions', 'league', 'MavenInvitationTheFeared', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Maven''s Invitation: The Feared card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardDyingLight', 'league', 'MavenInvitationTheFeared', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Maven''s Invitation: The Feared card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile2_', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Veritania card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile2Apparition', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Veritania card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardLoveThroughIce', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile2ApparitionUber', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Veritania card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheSacrifice', 'league', 'Incursion_Temple10', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Incursion temple card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardDesecratedVirtue', 'boss', 'Metadata/Monsters/LeagueDelve/ProtoVaalCityBoss', NULL, 0, 'estimated', 'R10 research: poewiki Cargo drop_monsters / drop_areas, poedb card page', 'R10: Delve boss card', 1)
ON CONFLICT (card_id, source_kind, source_id) DO UPDATE SET enabled = 1, notes = excluded.notes;

-- ===== Atziri2 is the Alluring Abyss Atziri (AtlasModule maps it to MapAtziri2) and now has uber rows =====

UPDATE drop_bosses SET pool_policy = 'pinnacle' WHERE boss_id = 'Metadata/Monsters/Atziri/Atziri2';
