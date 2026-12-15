-- Scrying Orb is not a global rare drop: it drops only from the final map boss
-- on completion of a Tier 14+ normal map while the Altered Prophecy Atlas
-- notable is allocated (AtlasModule.DropScryingOrbOnCompletion, 4%; none in
-- Ruthless). Retire the per-kill GlobalRare row.
UPDATE drop_currency_sources
SET enabled = 0,
    source = 'poewiki 3.29',
    notes = 'Scrying Orb (Atlas divination scrying); retired from GlobalRare: drops only on Tier 14+ map boss completion with Altered Prophecy'
WHERE currency_id = 'Metadata/Items/Currency/CurrencyScryingOrb'
  AND source_kind = 'core'
  AND source_id = 'GlobalRare';
