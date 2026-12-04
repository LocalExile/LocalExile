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
