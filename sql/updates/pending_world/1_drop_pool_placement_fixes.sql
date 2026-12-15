-- Drop-pool placement corrections for world.db:
-- 1) Mark the 19 drop-restricted uniques encounter-only so they leave the global unique pool.
-- 2) Add missing divination card sources (bosses and areas).
-- 3) Retire the 8 Delirium Orbs that are not obtainable in 3.29.
-- 4) Keep the 15 legacy Charged/Enriched/Pure breachstones obtainable through a Breach Hive pool.
-- 5) Record the legacy breachstone chance and Deepwater miniboss unique chance as loot constants.

-- 1. Drop-restricted uniques leave the global drop pool.
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN (
    'Bitter Instinct',
    'Chains of Emancipation',
    'Doryani''s Catalyst',
    'Haunting Memories',
    'Refuge in Isolation',
    'Soul Ascension',
    'Sudden Dawn',
    'Unholy Accomplice',
    'Steelworm',
    'The Scales of Justice',
    'Unyielding Flame',
    'The Crimson Storm',
    'The Living Blade',
    'Rotmother''s Mutiny',
    'Seablister',
    'The Crustacean''s Call',
    'Stormblood',
    'Dread Captain''s Cutlass',
    'The Draugur''s Lantern'
);

-- 2. Divination card sources: bosses and areas.
INSERT INTO drop_card_sources (card_id, source_kind, source_id, min_map_tier, drop_level, confidence, source, notes, enabled) VALUES
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'boss', 'Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss', NULL, 0, 'estimated', 'poewiki/poedb Incarnation of Neglect', 'Incarnation of Neglect', 1),
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'boss', 'Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBossUBER', NULL, 0, 'estimated', 'poewiki/poedb Incarnation of Neglect', 'Uber Incarnation of Neglect', 1),
    ('Metadata/Items/DivinationCards/DivinationCardNooksCrown', 'boss', 'Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1', NULL, 0, 'estimated', 'poewiki Catarina, Master of Undeath', 'Catarina, Master of Undeath', 1),
    ('Metadata/Items/DivinationCards/DivinationCardNooksCrown', 'boss', 'Metadata/Monsters/LeagueBetrayal/BetrayalCatarina2', NULL, 0, 'estimated', 'poewiki Catarina, Master of Undeath', 'Catarina, Master of Undeath', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'boss', 'Metadata/Monsters/AtlasBosses/ChimeraBoss', NULL, 0, 'estimated', 'poewiki Shaper Guardians', 'Guardian of the Chimera', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'boss', 'Metadata/Monsters/AtlasBosses/HydraBoss', NULL, 0, 'estimated', 'poewiki Shaper Guardians', 'Guardian of the Hydra', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'boss', 'Metadata/Monsters/AtlasBosses/MinotaurBoss', NULL, 0, 'estimated', 'poewiki Shaper Guardians', 'Guardian of the Minotaur', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'boss', 'Metadata/Monsters/AtlasBosses/PhoenixBoss', NULL, 0, 'estimated', 'poewiki Shaper Guardians', 'Guardian of the Phoenix', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheStrategist', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile4', NULL, 0, 'estimated', 'poewiki Drox, the Warlord', 'Drox, the Warlord', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheStrategist', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile4Apparition', NULL, 0, 'estimated', 'poewiki Drox, the Warlord', 'Drox apparition', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheStrategist', 'boss', 'Metadata/Monsters/AtlasExiles/AtlasExile4ApparitionUber', NULL, 0, 'estimated', 'poewiki Drox, the Warlord', 'Uber Drox apparition', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTriskaidekaphobia', 'boss', 'Metadata/Monsters/Atziri/Atziri', NULL, 0, 'estimated', 'poewiki Triskaidekaphobia', 'Atziri, Queen of the Vaal', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTriskaidekaphobia', 'boss', 'Metadata/Monsters/Atziri/Atziri2', NULL, 0, 'estimated', 'poewiki Triskaidekaphobia', 'Uber Atziri', 1),
    ('Metadata/Items/DivinationCards/DivinationCardJustifiedAmbition', 'area', 'Chambers of Impurity', 1, 0, 'estimated', 'poewiki 3.29 Justified Ambition', 'Chambers of Impurity map', 1),
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'area', 'Cortex', 1, 0, 'estimated', 'poedb Monochrome', 'Cortex map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'area', 'Altered Distant Memory', 1, 0, 'estimated', 'poedb Monochrome', 'Altered Distant Memory map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'area', 'Augmented Distant Memory', 1, 0, 'estimated', 'poedb Monochrome', 'Augmented Distant Memory map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'area', 'Twisted Distant Memory', 1, 0, 'estimated', 'poedb Monochrome', 'Twisted Distant Memory map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardMonochrome', 'area', 'Rewritten Distant Memory', 1, 0, 'estimated', 'poedb Monochrome', 'Rewritten Distant Memory map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardNooksCrown', 'area', 'Ziggurat', 1, 0, 'estimated', 'poedb Nook''s Crown', 'Ziggurat map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'area', 'Lair of the Hydra', 1, 0, 'estimated', 'poedb Perfection', 'Lair of the Hydra map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'area', 'Maze of the Minotaur', 1, 0, 'estimated', 'poedb Perfection', 'Maze of the Minotaur map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'area', 'Forge of the Phoenix', 1, 0, 'estimated', 'poedb Perfection', 'Forge of the Phoenix map card', 1),
    ('Metadata/Items/DivinationCards/DivinationCardPerfection', 'area', 'Pit of the Chimera', 1, 0, 'estimated', 'poedb/poewiki Perfection', 'Pit of the Chimera map card', 1);

-- 3. Retire the 8 Delirium Orbs that are not obtainable in 3.29.
UPDATE drop_item_weights SET enabled = 0, notes = COALESCE(notes || '; ', '') || 'retired 3.29: not obtainable (DeliriumOrbs.Obtainable)' WHERE category = 'delirium-orb' AND enabled = 1 AND item_id IN (
    'Metadata/Items/Currency/CurrencyAfflictionOrbAbyss',
    'Metadata/Items/Currency/CurrencyAfflictionOrbBreach',
    'Metadata/Items/Currency/CurrencyAfflictionOrbFossils',
    'Metadata/Items/Currency/CurrencyAfflictionOrbIncubators',
    'Metadata/Items/Currency/CurrencyAfflictionOrbLabyrinth',
    'Metadata/Items/Currency/CurrencyAfflictionOrbMetamorphosis',
    'Metadata/Items/Currency/CurrencyAfflictionOrbPerandus',
    'Metadata/Items/Currency/CurrencyAfflictionOrbTalismans'
);

-- 4. Legacy Charged/Enriched/Pure breachstones in the Breach Hive reward pool, using the weights
-- from their disabled drop_item_weights breachstone rows.
INSERT INTO drop_reward_pools (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, notes, confidence) VALUES
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentFire2', 15.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Xoph''s Charged Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentFire3', 15.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Xoph''s Enriched Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentFire4', 4.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Xoph''s Pure Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentCold2', 15.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Tul''s Charged Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentCold3', 15.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Tul''s Enriched Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentCold4', 4.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Tul''s Pure Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentLightning2', 15.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Esh''s Charged Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentLightning3', 15.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Esh''s Enriched Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentLightning4', 4.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Esh''s Pure Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentPhysical2', 6.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Uul-Netol''s Charged Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentPhysical3', 6.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Uul-Netol''s Enriched Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentPhysical4', 6.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Uul-Netol''s Pure Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentChaos2', 3.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Chayula''s Charged Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentChaos3', 3.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Chayula''s Enriched Breachstone', 'estimated'),
    ('breach_hive_legacy_breachstones', 'Metadata/Items/MapFragments/CurrencyBreachFragmentChaos4', 3.0, 1, 1, 1, 1, 'server policy: legacy breachstones obtainable from Breach Hive/Fortress/Colony; weights copied from drop_item_weights breachstone rows', 'Chayula''s Pure Breachstone', 'estimated');

-- 5. Loot constants for the legacy breachstone chance and the Deepwater miniboss unique chance.
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('breach.legacy_breachstone.chance', 0.25, 'server policy: 25% chance per member on successful Breach Hive, Hive Fortress and Hive Colony completion', 'estimated', 'Legacy breachstone drop chance, BreachTables'),
    ('deepwater.miniboss.unique_chance', 0.10, 'server estimate (no retail source)', 'unknown', 'Chance for Filthscrabble/Captainsbane to drop their unique, DeepwaterLoot.Drops');
