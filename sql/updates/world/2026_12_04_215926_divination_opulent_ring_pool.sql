-- The Opulent awards a rare item-level 100 ring from the ordinary equipment bases.
INSERT INTO divination_reward_members (card_id, member_kind, member_id, base_type, weight)
SELECT 'Metadata/Items/DivinationCards/DivinationCardTheOpulecent', member_kind, member_id, base_type, weight
FROM divination_reward_members
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardADustyMemory'
  AND member_kind = 'base'
  AND member_id LIKE 'Metadata/Items/Rings/%';
