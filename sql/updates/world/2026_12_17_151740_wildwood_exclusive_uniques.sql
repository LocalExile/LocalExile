-- PoE 3.25-3.29 core parity: The Trickster's Smile, The Flawed Refuge, and Nametaker
-- drop exclusively from native Viridian Wildwood monsters rather than the global unique pool.

UPDATE unique_items SET encounter_only = 1 WHERE name IN (
    'Nametaker',
    'The Flawed Refuge',
    'The Trickster''s Smile'
);
