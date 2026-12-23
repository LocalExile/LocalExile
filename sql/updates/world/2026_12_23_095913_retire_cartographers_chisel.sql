-- Ordinary chisels stopped dropping in 3.28. Existing stacks still work.
UPDATE drop_currency_weights
SET enabled = 0, notes = 'Legacy currency since 3.28'
WHERE currency_id = 'Metadata/Items/Currency/CurrencyMapQuality';

UPDATE drop_reward_pools
SET enabled = 0
WHERE pool_id IN ('ruthless_currency_weights', 'ritual_favour_currency')
  AND entry_id = 'Metadata/Items/Currency/CurrencyMapQuality';

DELETE FROM divination_reward_members
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheMasterArtisan'
  AND member_kind = 'base'
  AND member_id = 'Metadata/Items/Currency/CurrencyMapQuality';
