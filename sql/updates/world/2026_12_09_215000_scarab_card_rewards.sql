-- Cameria's Cut ("{Scarab}") and More is Never Enough ("{4x Scarab}") listed all 130 scarabs as reward members, and
-- The Deal ("{Cartography Scarab}") all five Cartography scarabs, including the 15 that scarab_drop_pool.sql takes out
-- of the 3.29 drop pool as no longer obtainable. Their card text names only the scarab kind, so they now give the
-- scarabs that still drop: 115 for the first two, four Cartography scarabs (not Singularity) for The Deal.
DELETE FROM divination_reward_members
WHERE card_id IN (
    'Metadata/Items/DivinationCards/DivinationCardCameriasCut',
    'Metadata/Items/DivinationCards/DivinationCardMoreIsNeverEnough',
    'Metadata/Items/DivinationCards/DivinationCardTheDeal'
) AND member_kind = 'base' AND member_id IN (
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
