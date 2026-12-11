-- Party loot allocation (Short / Permanent): the numbers behind Game.AllocateDrop. See the loot research notes R11 and RE1.
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('party.allocation.range_cells',        220,    'unknown-source (wiki: nearby)',          'unknown',   'How near a party member must be to the drop to be chosen; reuses the party loot proximity of Game.PartyBonus (cells)'),
    ('party.allocation.short.base_ms',      2600,   'GGG 0.10.3c patch notes',                'estimated', 'Short allocation: base time in ms (1.6 s raised to 2.6 s)'),
    ('party.allocation.short.run_factor',   1.1,    'GGG 0.10.3c patch notes (run time +10%)', 'estimated', 'Short allocation: times the owner''s run time to the item (distance / movement speed) added to the base'),
    ('party.allocation.permanent.max_ms',   300000, 'GGG 2013 forum (Item Allocation Specifics)', 'estimated', 'Permanent allocation: longest hold in ms; it also ends when the owner leaves the area');
