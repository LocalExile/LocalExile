UPDATE drop_currency_sources SET enabled = 0
WHERE currency_id = 'Metadata/Items/Currency/ReflectiveMist'
  AND source_kind = 'core' AND source_id = 'GlobalRare';

UPDATE drop_boss_pools SET pool_group = 'optional_fragment'
WHERE boss_id = 'Metadata/Monsters/Atziri/Atziri' AND pool_group = 'independent'
  AND item_id IN ('Metadata/Items/MapFragments/CurrencyVaalFragment2_1', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_2',
                  'Metadata/Items/MapFragments/CurrencyVaalFragment2_3', 'Metadata/Items/MapFragments/CurrencyVaalFragment2_4');
