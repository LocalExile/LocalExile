-- Restore Metadata/NPC/Act3/ScionCage and Metadata/Terrain/Act2/Area11Level1/Objects/CorruptionDevice
-- dropped when sql/updates/client/2026_12_22_140746_object_types.sql recreated object_types after
-- the earlier client_fixes inserts (2026_11_24_053034 and 2026_12_07_125517).
INSERT INTO "object_types" (
    "_row", "type", "chain", "missing", "abstract", "components", "read",
    "positioned_object_size", "positioned_blocking", "animated_object",
    "shared_timers", "basic_actions", "client_targetable",
    "transitionable_num_states", "transitionable_no_serialise",
    "positioned", "positioned_static",
    "client_transitionable_create_untransitioned",
    "client_transitionable_create_transitioned",
    "client_transitionable_on_transition"
)
SELECT
    (SELECT COALESCE(MAX("_row"), -1) + 1 FROM "object_types"),
    'Metadata/NPC/Act3/ScionCage',
    '["Metadata/NPC/Act3/ScionCage"]',
    '[]',
    0,
    '["Positioned","BaseEvents","Animated","InteractionAction","Transitionable","Render","Targetable"]',
    5,
    '7',
    'false',
    'Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/birdcage.ao',
    NULL,
    '[]',
    NULL,
    2,
    0,
    1,
    'true',
    'PlayAnimationByIndex(0); PauseAnimation();',
    'PlayAnimationByIndex(0); GoToAnimationEnd(); DisableTargetable(); DisableHighlighting();',
    'PlayAnimationByIndex(0); DisableTargetable();'
WHERE NOT EXISTS (SELECT 1 FROM "object_types" WHERE "type" = 'Metadata/NPC/Act3/ScionCage');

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
