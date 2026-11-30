UPDATE drop_currency_weights
SET enabled = 0
WHERE currency_id = 'Metadata/Items/Currency/CurrencyMapQuality'
  AND source = 'core';
