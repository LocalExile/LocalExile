UPDATE drop_currency_sources SET enabled = 0
WHERE currency_id = 'Metadata/Items/Currency/ReflectiveMist'
  AND source_kind = 'core' AND source_id = 'GlobalRare';
