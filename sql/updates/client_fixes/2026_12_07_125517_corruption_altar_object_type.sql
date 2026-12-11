-- Add Metadata/Terrain/Act2/Area11Level1/Objects/CorruptionDevice, The Vaal Ruins' Corruption Altar, from
-- metadata/terrain/act2/area11level1/objects/corruptiondevice.ot (extends "nothing"; placed by the room
-- corruption_altar_1.arm, which data/room-points.json does not keep): common-pass deserialized components (read = 5):
-- Positioned, BaseEvents, Animated, MinimapIcon, InteractionAction; client-only components: Render, Targetable. The values
-- are scripts/re/ot_components.py's for the type.
INSERT INTO "object_types" (
    "_row", "type", "chain", "missing", "abstract", "components", "read",
    "positioned_object_size", "positioned_blocking", "animated_object",
    "shared_timers", "basic_actions", "client_targetable",
    "transitionable_num_states", "transitionable_no_serialise",
    "positioned", "positioned_static"
)
SELECT
    (SELECT COALESCE(MAX("_row"), -1) + 1 FROM "object_types"),
    'Metadata/Terrain/Act2/Area11Level1/Objects/CorruptionDevice',
    '["Metadata/Terrain/Act2/Area11Level1/Objects/CorruptionDevice"]',
    '[]',
    0,
    '["Positioned","BaseEvents","Animated","MinimapIcon","InteractionAction","Render","Targetable"]',
    5,
    '5',
    'false',
    'Metadata/Terrain/Doodads/Act5/Theopolis/Reliquary/relic_stand_v01_04.ao',
    '[]',
    '[]',
    NULL,
    1,
    0,
    1,
    'true'
WHERE NOT EXISTS (SELECT 1 FROM "object_types" WHERE "type" = 'Metadata/Terrain/Act2/Area11Level1/Objects/CorruptionDevice');
