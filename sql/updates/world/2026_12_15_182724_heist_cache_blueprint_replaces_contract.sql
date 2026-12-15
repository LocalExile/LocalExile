-- A Smuggler's Cache blueprint takes a contract's place (the user's retail observation) instead of dropping beside
-- it, so the chance is per contract and the "no contracts" case is gone.
DELETE FROM loot_constants WHERE key = 'heist.cache.blueprint_chance_pct.no_contracts';
UPDATE loot_constants
SET notes = 'Percent chance that a contract a cache drops is a Blueprint instead (area level 50+), HeistCacheEncounter.PlaceLoot'
WHERE key = 'heist.cache.blueprint_chance_pct.with_contracts';
