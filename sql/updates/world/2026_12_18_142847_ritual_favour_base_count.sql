-- Ritual Favour base page count is 18..24 offers: the direct 0x0166 capture has 20 rows at level 77 with
-- 3 altars, and the 39..46 observations were one Ritual Scarab of Abundance (+100% Favours) on that base
-- (36..48 offers). Two Abundance scarabs (+200% additive) produce 54..72 offers before packing, so the
-- target clamp keeps headroom to let the 12x10 grid drop the lowest-cost overflow tail.

UPDATE loot_constants
SET value = 18, source = 'retail 0x0166 capture + Abundance scaling', confidence = 'estimated',
    notes = 'RitualFavours.cs base offer count min (20 rows in the level-77 3-altar capture; 39..46 was one Abundance +100%)'
WHERE key = 'ritual.favour.reward_count_min';

UPDATE loot_constants
SET value = 25, source = 'retail 0x0166 capture + Abundance scaling', confidence = 'estimated',
    notes = 'RitualFavours.cs base offer count max exclusive (18..24 base; 1x Abundance gives 36..48, 2x gives 54..72)'
WHERE key = 'ritual.favour.reward_count_max';

UPDATE loot_constants
SET value = 96, source = 'server estimate (2x Abundance ceiling is 72 offers)', confidence = 'estimated',
    notes = 'RitualFavours.cs offer count clamp max (headroom past the 72 offers of 2x Abundance; the 12x10 grid drops overflow)'
WHERE key = 'ritual.favour.reward_count_clamp_max';
