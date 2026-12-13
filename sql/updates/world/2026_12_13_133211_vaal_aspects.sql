-- Words.Text2 1415–1418 and BaseItemTypes 3651–3654. No UniqueStashLayout entries.
INSERT INTO unique_items (name, base_type, encounter_only) VALUES
    ('Beauty',      'Metadata/Items/UniqueFragments/FragmentUniqueMap26_1', 1),
    ('Curiosity',   'Metadata/Items/UniqueFragments/FragmentUniqueMap26_2', 1),
    ('Ambition',    'Metadata/Items/UniqueFragments/FragmentUniqueMap26_3', 1),
    ('Cooperation', 'Metadata/Items/UniqueFragments/FragmentUniqueMap26_4', 1)
ON CONFLICT (name, base_type) DO NOTHING;

INSERT INTO unique_item_identities (name, base_type, visual_identity) VALUES
    ('Beauty',      'Metadata/Items/UniqueFragments/FragmentUniqueMap26_1', 'UniqueMap26Shard_1'),
    ('Curiosity',   'Metadata/Items/UniqueFragments/FragmentUniqueMap26_2', 'UniqueMap26Shard_2'),
    ('Ambition',    'Metadata/Items/UniqueFragments/FragmentUniqueMap26_3', 'UniqueMap26Shard_3'),
    ('Cooperation', 'Metadata/Items/UniqueFragments/FragmentUniqueMap26_4', 'UniqueMap26Shard_4')
ON CONFLICT (name, base_type) DO NOTHING;

-- Keep The Mad King's existing weighting. Its old base-only members lacked their unique names.
UPDATE divination_reward_members
SET member_kind = 'unique', base_type = member_id, member_id = u.name
FROM unique_items AS u
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheMadKing'
    AND member_kind = 'base' AND member_id = u.base_type
    AND member_id GLOB 'Metadata/Items/UniqueFragments/FragmentUniqueMap26_[1-4]'
    AND u.name IN ('Beauty', 'Curiosity', 'Ambition', 'Cooperation');
