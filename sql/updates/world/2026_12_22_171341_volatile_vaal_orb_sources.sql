-- Volatile Vaal Orb is not a general Beyond drop: it is a Sanctum deferred reward from the third floor on and
-- otherwise only drops from Beyond bosses spawned in a Mirage (MapBeyond.Drops).
UPDATE drop_currency_sources
SET enabled = 0,
    notes = 'Sanctum deferred reward (third floor+) or Beyond bosses spawned in a Mirage only, not ordinary Beyond'
WHERE currency_id = 'Metadata/Items/Currency/CurrencyHellscapeModValues'
  AND source_kind = 'league'
  AND source_id = 'Beyond';

UPDATE drop_reward_pools
SET notes = 'Volatile Vaal Orb: Beyond bosses spawned in a Mirage only, filtered elsewhere in MapBeyond.Drops and AtlasCourtOfChaos'
WHERE pool_id = 'beyond_tainted_currency'
  AND entry_id = 'Metadata/Items/Currency/CurrencyHellscapeModValues';
