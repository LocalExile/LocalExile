-- Uber Sirus drops only the Massive ring of Thread of Hope (poewiki "Thread of Hope (Massive Ring)", 3.24+). The plain
-- name never rolls it (the Massive variant has weight 0), so the uber pool row names the variant. An Uber kill rolls
-- his uber_unique group, not guaranteed_unique; the rows there that keep the plain name are the normal fight's.
UPDATE drop_boss_pools SET item_id = 'Thread of Hope (Massive)'
WHERE boss_id = 'Metadata/Monsters/AtlasExiles/AtlasExile5' AND pool_group = 'uber_unique'
    AND item_id = 'Thread of Hope';
