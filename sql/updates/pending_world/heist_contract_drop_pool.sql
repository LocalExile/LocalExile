-- The contract reader uses these as keys for HeistAreas and supplies job and
-- objective data. The generic item pool cannot serialize an empty contract.
UPDATE drop_reward_pools
SET entry_kind = 'opaque'
WHERE pool_id = 'heist_contracts' AND entry_kind = 'item' AND entry_id IN (
    'Metadata/Items/Heist/HeistContractControlBlocks',
    'Metadata/Items/Heist/HeistContractCourts',
    'Metadata/Items/Heist/HeistContractDungeon',
    'Metadata/Items/Heist/HeistContractLibrary',
    'Metadata/Items/Heist/HeistContractMansion',
    'Metadata/Items/Heist/HeistContractMines',
    'Metadata/Items/Heist/HeistContractReliquary',
    'Metadata/Items/Heist/HeistContractRobotTunnels',
    'Metadata/Items/Heist/HeistContractSewers'
);
