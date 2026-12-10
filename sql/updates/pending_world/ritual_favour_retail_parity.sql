-- Update Ritual Favour offer counts, reveal fraction, and currency cost floor to match retail captures
-- (39..46 offers, ~40% tier-1 revealed at 0/4 with 100% at 3/4, minimum tribute cost 29).

UPDATE loot_constants
SET value = 39, source = 'retail capture', confidence = 'verified',
    notes = 'RitualFavours.cs offer count min (retail observed 39..46 offers per page)'
WHERE key = 'ritual.favour.reward_count_min';

UPDATE loot_constants
SET value = 47, source = 'retail capture', confidence = 'verified',
    notes = 'RitualFavours.cs offer count max exclusive (retail observed 39..46 offers per page)'
WHERE key = 'ritual.favour.reward_count_max';

UPDATE loot_constants
SET value = 64, source = 'retail capture', confidence = 'verified',
    notes = 'RitualFavours.cs offer count clamp max (accommodates 39..46 base + Abundance scaling)'
WHERE key = 'ritual.favour.reward_count_clamp_max';

UPDATE loot_constants
SET value = 0.40, source = 'retail capture', confidence = 'verified',
    notes = 'RitualFavours.cs tier-1 revealed fraction at 0/4 altars (retail observed 16-17 of 39-46)'
WHERE key = 'ritual.favour.revealed_after_first_altar_fraction';

UPDATE loot_constants
SET value = 29, source = 'retail capture', confidence = 'verified',
    notes = 'RitualFavours.cs currency min tribute price (retail observed minCost = 29)'
WHERE key = 'ritual.favour.currency_min_price';
