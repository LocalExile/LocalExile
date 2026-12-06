-- League loot review corrections. Legion map reward chance factor now read by code (1000 is the value the code used);
-- unsourced values changed by the loot parity work are labelled as server estimates; floors and vault pile numbers that were
-- literals next to converted ones move to loot_constants. Every new value equals the old literal.

UPDATE loot_constants SET value = 1000, source = 'server estimate (no retail source)',
    notes = 'Maps reward roll chance factor (GUESS), LegionRewards; 1000 is the value the code used, 20 was never read'
    WHERE key = 'legion.reward.map_chance_factor';

UPDATE loot_constants SET source = 'server estimate (no retail source), changed from the pre-loot-parity code value',
    notes = 'Changed in the 3.29 loot parity PR (main had 4/12/22/30/35/40 for shrieking..other); the numbers are a server estimate, LegionRewards.Weight'
    WHERE key IN ('legion.essence.weight.shrieking', 'legion.essence.weight.screaming', 'legion.essence.weight.wailing',
        'legion.essence.weight.weeping', 'legion.essence.weight.muttering', 'legion.essence.weight.other');

UPDATE loot_constants SET source = 'server estimate (no retail source), changed from the pre-loot-parity code value',
    notes = 'Changed in the 3.29 loot parity PR (main had 15 for the shard and 6 for the orb); the four Engineer and Horizon orb and shard entries were also removed from the Legion harbinger pool; a server estimate, LegionRewards.Weight'
    WHERE key IN ('legion.harbinger.weight.upgrademaptiershard', 'legion.harbinger.weight.upgrademaptier');

UPDATE loot_constants SET source = 'server estimate (no retail source), changed from the pre-loot-parity code value',
    notes = 'Changed in the 3.29 loot parity PR (main had 20); the numbers are a server estimate, BlightChests.cs'
    WHERE key = 'blight.chest.map_chance_factor';

INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('vault.pile.map_min_level', 58, 'server estimate (no retail source)', 'unknown', 'Area level from which a vault treasure pile rolls a map, MapVaultMechanism (literal moved to data)'),
    ('vault.pile.gold_multiplier', 1.2, 'server estimate (no retail source)', 'unknown', 'Gold multiplier of a vault treasure pile, MapVaultMechanism (literal moved to data)'),
    ('breach.chest.item_drop_multiplier_floor', 0.2, 'server estimate (no retail source)', 'unknown', 'Lowest league item-drop multiplier of a Breach chest item count, BreachTables (literal moved to data)'),
    ('settlers.map_ore.shipment.item_drop_multiplier_floor', 0.2, 'server estimate (no retail source)', 'unknown', 'Lowest league item-drop multiplier of a Map Ore shipment currency count, MapOreEncounter (literal moved to data)');
