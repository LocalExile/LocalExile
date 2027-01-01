-- The Immortal's source named no world area: the client's areas are called "The Hall of Grandmasters".
UPDATE drop_card_sources SET source_id = 'The Hall of Grandmasters'
WHERE source_kind = 'area' AND source_id = 'Hall of Grandmasters';
