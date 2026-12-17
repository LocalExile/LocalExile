-- The three senior Mutewind members can independently drop their warband ring.
INSERT INTO drop_boss_pools
    (boss_id, pool_group, item_id, item_kind, weight_or_chance, min_count, max_count, uber_only, enabled, confidence, source, notes)
SELECT boss_id, 'independent', 'Mutewind Seal', 'unique', 0.02, 1, 1, 0, 1,
    'estimated', 'PoE Wiki: Mutewind Seal (monster restrictions)', 'Drop chance is a server estimate'
FROM drop_bosses
WHERE boss_id IN (
    'Metadata/Monsters/Wb/WbColdLeader1',
    'Metadata/Monsters/Wb/WbColdLeader2',
    'Metadata/Monsters/Wb/WbColdLeader3'
);
