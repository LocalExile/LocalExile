-- Scarabs that are no longer in the 3.29 drop pool. Their weights came from the filled-in estimates in
-- 2026_12_06_013940, not from a sample, and none of them is among the 22,591 scarabs of the 3.28 poedata.dev samples:
-- - poewiki "Version 3.25.0": "The following Scarabs can no longer be obtained" (each page: drop_enabled false):
--   Bestiary Scarab of the Shadowed Crow, Beyond Scarab of Corruption, Blight Scarab of Bounty, Breach Scarab of the
--   Dreamer, Cartography Scarab of Singularity, Legion Scarab of The Sekhema, Sulphite Scarab of Greed, Torment Scarab
--   of Release. (The other scarabs of that list were renamed in 3.28 and drop again under their new names.)
-- - poewiki "Harbinger Scarab", 3.28.0: Harbinger Scarab and Harbinger Scarab of Obelisks, of Regency and of
--   Warhoards "can no longer drop".
-- - Scarab of Hunted Traitors (poewiki: drop_enabled false; in the 3.27 sample, not in 3.28's), Scarab of the
--   Commander and Scarab of Evolution (no poewiki page, and the only two of the 130 Scarabs.dat scarabs without a
--   slot in the client's FragmentStashTabLayout).
-- Disabled rows leave every scarab pick (monster, map and vendor-recipe drops).
UPDATE drop_item_weights SET weight = 0, enabled = 0,
    notes = COALESCE(notes, '') || ' - not in the 3.29 drop pool (poewiki: no longer obtainable, absent from the 3.28 poedata.dev samples)'
WHERE category = 'scarab' AND item_id IN (
    'Metadata/Items/Scarabs/ScarabBeastsNew4',
    'Metadata/Items/Scarabs/ScarabBeyond2',
    'Metadata/Items/Scarabs/ScarabBlightNew2',
    'Metadata/Items/Scarabs/ScarabBreachNew2',
    'Metadata/Items/Scarabs/ScarabHarbingerNew1',
    'Metadata/Items/Scarabs/ScarabHarbingerNew2',
    'Metadata/Items/Scarabs/ScarabHarbingerNew3',
    'Metadata/Items/Scarabs/ScarabHarbingerNew4',
    'Metadata/Items/Scarabs/ScarabLegionNew4',
    'Metadata/Items/Scarabs/ScarabMapsNew3',
    'Metadata/Items/Scarabs/ScarabMisc4',
    'Metadata/Items/Scarabs/ScarabMisc6',
    'Metadata/Items/Scarabs/ScarabMisc7',
    'Metadata/Items/Scarabs/ScarabSulphiteNew2',
    'Metadata/Items/Scarabs/ScarabTormentNew3'
);
