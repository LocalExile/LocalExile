-- Settlers, Mercenary and Expedition loot numbers that were literals in module code. Values are unchanged; each row
-- records where it lives and that it is a server estimate. Keys are `<league>.<thing>`; pools are drop_reward_pools.

-- Settlers: boss unique chances and runegraft rules (Modules/Core/Content/Settlers/Bosses/*Controller.cs).
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('settlers.boss.admiral.unique_chance',          0.25, 'server estimate (no retail source)', 'unknown', 'Admiral Valerius: chance of one unique from settlers_admiral_uniques (AdmiralValeriusController)'),
    ('settlers.boss.admiral.runegraft_min',          1,    'server estimate (no retail source)', 'unknown', 'Admiral Valerius: minimum Runegrafts dropped per kill'),
    ('settlers.boss.admiral.runegraft_max',          2,    'server estimate (no retail source)', 'unknown', 'Admiral Valerius: maximum Runegrafts dropped per kill'),
    ('settlers.boss.bandit_lord.unique_chance',      0.25, 'server estimate (no retail source)', 'unknown', 'Bandit Lord: chance of one unique from settlers_bandit_lord_uniques (BanditLordController)'),
    ('settlers.boss.bandit_lord.runegraft_chance',   0.50, 'server estimate (no retail source)', 'unknown', 'Bandit Lord: chance of dropping Runegrafts at all'),
    ('settlers.boss.bandit_lord.runegraft_count',    1,    'server estimate (no retail source)', 'unknown', 'Bandit Lord: Runegrafts dropped when the chance hits'),
    ('settlers.boss.black_knight.unique_chance',     0.15, 'server estimate (no retail source)', 'unknown', 'Black Knight: chance of Svalinn from settlers_black_knight_uniques (BlackKnightController)'),
    ('settlers.boss.black_knight.runegraft_chance',  0.35, 'server estimate (no retail source)', 'unknown', 'Black Knight: chance of dropping Runegrafts at all'),
    ('settlers.boss.black_knight.runegraft_count',   1,    'server estimate (no retail source)', 'unknown', 'Black Knight: Runegrafts dropped when the chance hits'),
    ('settlers.map_ore.shipment.runegraft_double_chance_pct', 35, 'server estimate (no retail source)', 'unknown', 'Lost Shipment: percent chance of 2 Runegrafts instead of 1 (MapOreEncounter)'),
    ('settlers.map_ore.shipment.currency_min',       2,    'server estimate (no retail source)', 'unknown', 'Lost Shipment: minimum currency drops before the league drop multiplier'),
    ('settlers.map_ore.shipment.currency_max',       4,    'server estimate (no retail source)', 'unknown', 'Lost Shipment: maximum currency drops (inclusive) before the league drop multiplier'),
    ('settlers.map_ore.shipment.gold_multiplier',    2.0,  'server estimate (no retail source)', 'unknown', 'Lost Shipment: gold pile multiplier of one unique-rarity gold drop');

-- Settlers boss unique lists (entry_id = unique name; the weights were the code's UniqueDropPool arrays).
INSERT INTO drop_reward_pools (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, confidence, notes) VALUES
    ('settlers_admiral_uniques',      'Admiral''s Arrogance',      100, 1, 1, 1, 1, 'server estimate (no retail source)', 'unknown', 'Admiral Valerius unique (AdmiralValeriusController.UniqueDropPool)'),
    ('settlers_bandit_lord_uniques',  'The Living Blade',           65, 1, 1, 1, 1, 'server estimate (no retail source)', 'unknown', 'Bandit Lord unique (BanditLordController.UniqueDropPool)'),
    ('settlers_bandit_lord_uniques',  'The Bandit Lord''s Band',    35, 1, 1, 1, 1, 'server estimate (no retail source)', 'unknown', 'Bandit Lord unique (BanditLordController.UniqueDropPool)'),
    ('settlers_black_knight_uniques', 'Svalinn',                   100, 1, 1, 1, 1, 'server estimate (no retail source)', 'unknown', 'Black Knight unique (BlackKnightController.UniqueDropPool)');

-- Expedition (Modules/Core/Content/Expedition/ExpeditionTables.cs, ExpeditionEncounter.cs, ExpeditionVendor.cs).
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('expedition.chest.mid_chance',    0.22,  'client capture, ExpeditionTables comment (27 chests, 6 Mid, none High)', 'estimated', 'Chance a dug chest is Mid tier (ExpeditionTables.ChestMidChance)'),
    ('expedition.chest.high_chance',   0.08,  'client capture, ExpeditionTables comment (High kept rare so LeagueFaction<N>High can appear)', 'estimated', 'Chance a dug chest is High tier (ExpeditionTables.ChestHighChance)'),
    ('expedition.monster.magic_chance', 0.076, 'client capture, ExpeditionTables comment (15 magic of 197 dug-up monsters)', 'estimated', 'Chance a dug-up monster is magic before map-mod scaling (ExpeditionTables.MagicChance)'),
    ('expedition.monster.rare_chance', 0.01,  'client capture, ExpeditionTables comment (2 rare of 197 dug-up monsters)', 'estimated', 'Chance a dug-up monster is rare before map-mod scaling (ExpeditionTables.RareChance)'),
    ('expedition.dirt.large_chance',   0.05,  'server estimate (no retail source)', 'unknown', 'Chance a dirt mound is large (ExpeditionTables.DirtLargeChance)'),
    ('expedition.dirt.medium_chance',  0.15,  'server estimate (no retail source)', 'unknown', 'Chance a dirt mound is medium (ExpeditionTables.DirtMediumChance)'),
    ('expedition.chest.low_min',       3,     'server estimate (no retail source)', 'unknown', 'Low chest base container drop count, minimum (ExpeditionTables.ChestItems)'),
    ('expedition.chest.low_max',       5,     'server estimate (no retail source)', 'unknown', 'Low chest base container drop count, maximum'),
    ('expedition.chest.mid_min',       5,     'server estimate (no retail source)', 'unknown', 'Mid chest base container drop count, minimum'),
    ('expedition.chest.mid_max',       8,     'server estimate (no retail source)', 'unknown', 'Mid chest base container drop count, maximum'),
    ('expedition.chest.high_min',      8,     'server estimate (no retail source)', 'unknown', 'High chest base container drop count, minimum'),
    ('expedition.chest.high_max',      12,    'server estimate (no retail source)', 'unknown', 'High chest base container drop count, maximum'),
    ('expedition.chest.quantity_floor', 0.1,  'server estimate (no retail source)', 'unknown', 'Lowest item-quantity multiplier of a chest (ExpeditionEncounter chest roll)'),
    ('expedition.chest.drop_multiplier_floor', 0.2, 'server estimate (no retail source)', 'unknown', 'Lowest league item-drop multiplier applied to a chest (ExpeditionEncounter chest roll)'),
    ('expedition.gamble.unique_chance_pct', 8, 'server estimate (no retail source)', 'unknown', 'Percent chance a Gwennen gamble yields a drop-eligible unique of the base (ExpeditionVendor.RollGambleOutcome)');

-- Mercenary (Modules/Core/Content/Mercenary/MercenaryEquipment.cs, MercenaryEncounter.cs).
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('mercenary.gear.unique_chance_pct', 3, 'server estimate (no retail source)', 'unknown', 'Percent chance (x100 permyriad scale with unique-chance mods) a non-body Mercenary gear slot rolls a unique (MercenaryEquipment.Roll)'),
    ('mercenary.gear.magic_chance_pct', 20, 'server estimate (no retail source)', 'unknown', 'Percent chance non-unique gear of a non-Infamous Mercenary is magic instead of rare'),
    ('mercenary.gear.exclusive_unique_weight', 10, 'server estimate (no retail source)', 'unknown', 'Weight of a Mercenary-exclusive unique among candidates of weight 1'),
    ('mercenary.rucksack.cell_fill_chance_pct', 50, 'server estimate (no retail source)', 'unknown', 'Percent chance each of the four Rucksack cells is filled (MercenaryEncounter.RollRucksack)'),
    ('mercenary.rucksack.gem_chance_pct', 5, 'server estimate (no retail source)', 'unknown', 'Percent chance a filled cell is the Trarthan gem for a normal Mercenary'),
    ('mercenary.rucksack.gem_chance_pct_infamous', 8, 'server estimate (no retail source)', 'unknown', 'Percent chance a filled cell is the Trarthan gem for an Infamous Mercenary');

-- Rucksack currency: entry_id is the Metadata/Items/Currency/Currency<entry_id> suffix. Common entries (UpgradeToMagic, AddModToMagic, Portal,
-- ArmourQuality, WeaponQuality, RerollMagic, RerollSocketColours) are left out for Infamous Mercenaries in code; AddModToRare needs level 68.
INSERT INTO drop_reward_pools (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, confidence, notes) VALUES
    ('mercenary_rucksack', 'UpgradeToMagic', 100, 1, 2, 8, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'AddModToMagic', 80, 1, 2, 6, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'Portal', 60, 1, 2, 5, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'ArmourQuality', 60, 1, 2, 6, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'WeaponQuality', 50, 1, 2, 5, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'RerollMagic', 70, 1, 2, 6, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'RerollSocketColours', 50, 1, 3, 8, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'RerollSocketNumbers', 40, 1, 2, 6, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'UpgradeRandomly', 30, 1, 1, 4, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'UpgradeToRare', 30, 1, 1, 3, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'RerollSocketLinks', 25, 1, 1, 4, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'ConvertToNormal', 20, 1, 1, 3, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'PassiveRefund', 15, 1, 1, 2, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'RerollImplicit', 12, 1, 1, 3, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'MapQuality', 15, 1, 1, 3, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'FlaskQuality', 15, 1, 1, 3, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'Corrupt', 10, 1, 1, 2, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'GemQuality', 6, 1, 1, 1, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'UpgradeMagicToRare', 8, 1, 1, 2, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'RerollRare', 15, 1, 1, 3, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)'),
    ('mercenary_rucksack', 'AddModToRare', 2, 68, 1, 1, 1, 'server estimate (no retail source)', 'unknown', 'Rucksack currency stack (MercenaryEncounter.RucksackCurrency)');
