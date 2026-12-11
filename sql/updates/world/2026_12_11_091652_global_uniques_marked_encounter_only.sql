-- Uniques that drop anywhere in 3.29 but were marked encounter_only (Agents/docs/game/loot-parity-checklist.md, E4.3).
-- encounter_only keeps a unique out of the global pool, Orb of Chance, Ritual, Ultimatum and Deepwater rolls. Each of these
-- is "can drop anywhere. It can be chanced." on its wiki page with no drop restriction, and the patch notes moved the
-- ones that once had a restricted source back to the core pool:
--   3.28.0 core drop pool: The Immortal Will, The Shattered Divinity, The Surging Thoughts, The Tempest's Liberation,
--     The Yielding Mortality (https://www.poewiki.net/wiki/The_Immortal_Will, version history). The Unshattered Will and
--     The Enmity Divine stay encounter_only: since 3.28.0 they come only from combining pieces.
--   3.24.0 core drop pool: Storm's Gift (https://www.poewiki.net/wiki/Storm%27s_Gift).
--   3.23.0 back in the core drop pool, vendor recipe removed: Dead Reckoning (https://www.poewiki.net/wiki/Dead_Reckoning).
--   Always global: Unending Hunger (https://www.poewiki.net/wiki/Unending_Hunger) and Doryani's Catalyst
--     (https://www.poewiki.net/wiki/Doryani%27s_Catalyst; Atziri's pool keeps it as well).
-- (Craghead and Crown of Eyes are on the same list, but only their legacy-base rows are encounter_only; the current
-- bases already drop.)
UPDATE unique_items
   SET encounter_only = 0
 WHERE encounter_only = 1
   AND name IN ('The Immortal Will', 'The Shattered Divinity', 'The Surging Thoughts', 'The Tempest''s Liberation',
                'The Yielding Mortality', 'Storm''s Gift', 'Dead Reckoning', 'Unending Hunger', 'Doryani''s Catalyst');

-- Tier and weight as for every other drop-anywhere unique (2026_11_24_023137_unique_weights_from_counted_drops.sql): the
-- weight is the tier's. The tiers are the wiki's (https://www.poewiki.net/wiki/Guide:Analysis_of_unique_item_tiers):
-- The Immortal Will and The Tempest's Liberation tier 2; The Surging Thoughts, The Shattered Divinity and The Yielding
-- Mortality tier 3 (3.29 Ultimatum data and the 3.30 list; their disenchant value says 2, which the guide calls
-- inconsistent for uniques that were drop-restricted); Storm's Gift tier 3. Doryani's Catalyst is not in the guide: its
-- 3.29 disenchant value, 1.03^(drop level - 1) x the tier's coefficient, gives 1.25, tier 4. Dead Reckoning and
-- Unending Hunger already have their tier 2 rows. Ruthless takes the tier's Ruthless weight, as in
-- 2026_12_06_013940_ruthless_scarabs_cards_and_future_weights.sql. The tier label is also Ritual's unique price; drop
-- levels stay.
UPDATE unique_drop_levels SET tier = 'T2', source = source || ', tier from the poewiki tier guide (global since 3.28.0)'
 WHERE tier = 'boss' AND name IN ('The Immortal Will', 'The Tempest''s Liberation');
UPDATE unique_drop_levels SET tier = 'T3', source = source || ', tier from the poewiki tier guide (global since 3.28.0)'
 WHERE tier = 'boss' AND name IN ('The Shattered Divinity', 'The Surging Thoughts', 'The Yielding Mortality');
UPDATE unique_drop_levels SET tier = 'T3', source = source || ', tier from the poewiki tier guide (global since 3.24.0)'
 WHERE tier = 'boss' AND name = 'Storm''s Gift';
UPDATE unique_drop_levels SET tier = 'T4', source = source || ', tier from the disenchant value (global drop)'
 WHERE tier = 'boss' AND name = 'Doryani''s Catalyst';

INSERT INTO unique_weight_overrides (name, weight, ruthless_weight, source, confidence) VALUES
    ('The Immortal Will', 0.0109, 0.00763, 'tier 2 weight (poewiki tier guide)', 'estimated'),
    ('The Tempest''s Liberation', 0.0109, 0.00763, 'tier 2 weight (poewiki tier guide)', 'estimated'),
    ('The Shattered Divinity', 0.0605, 0.0484, 'tier 3 weight (poewiki tier guide)', 'estimated'),
    ('The Surging Thoughts', 0.0605, 0.0484, 'tier 3 weight (poewiki tier guide)', 'estimated'),
    ('The Yielding Mortality', 0.0605, 0.0484, 'tier 3 weight (poewiki tier guide)', 'estimated'),
    ('Storm''s Gift', 0.0605, 0.0484, 'tier 3 weight (poewiki tier guide)', 'estimated'),
    ('Doryani''s Catalyst', 0.315, 0.2835, 'tier 4 weight (disenchant value)', 'estimated')
ON CONFLICT (name) DO NOTHING;
