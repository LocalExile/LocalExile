UPDATE unique_items
SET encounter_only = 1
WHERE name IN ('Azadi Crest', 'Hand of Heresy', 'Howlcrack', 'Scornflux', 'The Ghastly Theatre');

DELETE FROM divination_reward_members
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheEncroachingDarkness'
  AND member_kind = 'map'
  AND member_id = 'Untainted Paradise';
