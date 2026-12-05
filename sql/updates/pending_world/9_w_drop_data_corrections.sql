-- Corrections to the loot parity data of files 5 and 6 (those files were already applied on developer databases, so the fixes are here).
--
-- Which drop_currency_sources rows the drop engine reads today: only source_kind 'core' + source_id 'GlobalRare' (ItemDrops.cs, per-kill rare drops).
-- Every other row (league, boss, atlas, vendor) is a catalogue that nothing rolls yet; it is only loaded and validated.
-- Several of those catalogue rows duplicate an entry of a drop_reward_pools pool, and the pool is what the code reads or will read
-- (ritual_favour_currency is rolled by RitualFavours.cs; blight_oils, expedition_artifacts, maven_and_eldritch_invitations are pools in the same table).
-- For those the pool value (weight, min_level) is copied here so that both tables agree.
--
-- poewiki does not publish relative weights for any of these rows, so none of them may carry confidence 'verified' or a wiki source
-- for the weight: the 129 rows that file 5 labelled 'poewiki-3.29' become 'estimated' with the source
-- 'server estimate (no retail source)', and the 308 rows of file 3 labelled 'poewiki 3.29' (which source drops the item, and its
-- drop level, come from poewiki; the weight does not) say so.

-- 1. Copy the pool value where the row duplicates a pool entry.
UPDATE drop_currency_sources
SET weight = (SELECT p.weight FROM drop_reward_pools p WHERE p.pool_id = 'blight_oils' AND p.entry_id = drop_currency_sources.currency_id),
    drop_level = (SELECT p.min_level FROM drop_reward_pools p WHERE p.pool_id = 'blight_oils' AND p.entry_id = drop_currency_sources.currency_id)
WHERE source_kind = 'league' AND source_id = 'Blight'
  AND currency_id IN (SELECT entry_id FROM drop_reward_pools WHERE pool_id = 'blight_oils');

UPDATE drop_currency_sources
SET weight = (SELECT p.weight FROM drop_reward_pools p WHERE p.pool_id = 'expedition_artifacts' AND p.entry_id = drop_currency_sources.currency_id),
    drop_level = (SELECT p.min_level FROM drop_reward_pools p WHERE p.pool_id = 'expedition_artifacts' AND p.entry_id = drop_currency_sources.currency_id)
WHERE source_kind = 'league' AND source_id = 'Expedition'
  AND currency_id IN (SELECT entry_id FROM drop_reward_pools WHERE pool_id = 'expedition_artifacts');

UPDATE drop_currency_sources
SET weight = (SELECT p.weight FROM drop_reward_pools p WHERE p.pool_id = 'maven_and_eldritch_invitations' AND p.entry_id = drop_currency_sources.currency_id),
    drop_level = (SELECT p.min_level FROM drop_reward_pools p WHERE p.pool_id = 'maven_and_eldritch_invitations' AND p.entry_id = drop_currency_sources.currency_id)
WHERE source_kind = 'atlas' AND source_id = 'EndgameInvitation'
  AND currency_id IN (SELECT entry_id FROM drop_reward_pools WHERE pool_id = 'maven_and_eldritch_invitations');

UPDATE drop_currency_sources
SET weight = (SELECT p.weight FROM drop_reward_pools p WHERE p.pool_id = 'ritual_favour_currency' AND p.entry_id = drop_currency_sources.currency_id),
    drop_level = (SELECT p.min_level FROM drop_reward_pools p WHERE p.pool_id = 'ritual_favour_currency' AND p.entry_id = drop_currency_sources.currency_id)
WHERE source_kind = 'league' AND source_id = 'Ritual'
  AND currency_id IN (SELECT entry_id FROM drop_reward_pools WHERE pool_id = 'ritual_favour_currency');

-- 2. No public source for these weights: label them honestly.
UPDATE drop_currency_sources
SET confidence = 'estimated', source = 'server estimate (no retail source)'
WHERE source = 'poewiki-3.29';
UPDATE drop_currency_sources
SET source = 'poewiki 3.29 (drop source and level); weight: server estimate (no retail source)'
WHERE source = 'poewiki 3.29';

-- 3. File 5 tried to retire the Atlas Scouting Reports with a pattern that missed the real ids (they sit under ScoutingReports/).
UPDATE drop_currency_sources SET enabled = 0 WHERE currency_id LIKE 'Metadata/Items/Currency/ScoutingReports/AtlasScoutingReport%';

-- 4. File 6 replaced the card weights but left patch '3.27.0' on the replaced rows.
UPDATE drop_item_weights SET patch = '3.29.3', confidence = 'estimated' WHERE category = 'card' AND source LIKE 'marshmellion LocalExile-Mods#83%';
