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
