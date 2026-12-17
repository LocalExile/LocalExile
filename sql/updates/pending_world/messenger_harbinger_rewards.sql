-- 3.28.0 Harbinger changes: https://poedb.tw/kr/Version_3.28.0
DELETE FROM divination_reward_members
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheMessenger';

INSERT INTO divination_reward_members (card_id, member_kind, member_id, base_type, weight) VALUES
    ('Metadata/Items/DivinationCards/DivinationCardTheMessenger', 'unique', 'The Immortal Will', 'Metadata/Items/Armours/Shields/ShieldStrInt13', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheMessenger', 'unique', 'The Shattered Divinity', 'Metadata/Items/Quivers/QuiverNew6', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheMessenger', 'unique', 'The Surging Thoughts', 'Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword19', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheMessenger', 'unique', 'The Tempest''s Liberation', 'Metadata/Items/Armours/Helmets/HelmetDexInt7', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheMessenger', 'unique', 'The Torrent''s Reclamation', 'Metadata/Items/Belts/Belt5', 1),
    ('Metadata/Items/DivinationCards/DivinationCardTheMessenger', 'unique', 'The Yielding Mortality', 'Metadata/Items/Weapons/TwoHandWeapons/Staves/Staff18', 1);
