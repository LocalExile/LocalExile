-- Add Metadata/Terrain/Leagues/Bestiary/Objects/ArenaGate from arenagate.ot (extends "nothing"):
-- common-pass deserialized components (read = 5): Positioned, BaseEvents, Animated, Transitionable, TriggerableBlockage;
-- client-only: Render.
INSERT INTO "object_types" (
    "_row", "type", "chain", "missing", "abstract", "components", "read",
    "positioned_object_size", "positioned_blocking", "animated_object",
    "shared_timers", "basic_actions", "client_targetable",
    "transitionable_num_states", "transitionable_no_serialise",
    "positioned_static",
    "client_transitionable_create_untransitioned",
    "client_transitionable_create_transitioned",
    "client_transitionable_on_transition"
)
SELECT
    (SELECT COALESCE(MAX("_row"), -1) + 1 FROM "object_types"),
    'Metadata/Terrain/Leagues/Bestiary/Objects/ArenaGate',
    '["Metadata/Terrain/Leagues/Bestiary/Objects/ArenaGate"]',
    '[]',
    0,
    '["Positioned","BaseEvents","Animated","Transitionable","TriggerableBlockage","Render"]',
    5,
    '4',
    'false',
    'Metadata/Terrain/Mountain/Arena/Pit/Walls/spawnergate.ao',
    '[]',
    '[]',
    NULL,
    1,
    0,
    NULL,
    'PlayAnimationByIndex(0); PauseAnimation();',
    'PlayAnimationByIndex(0); GoToAnimationEnd();',
    'PlayAnimation( close );'
WHERE NOT EXISTS (SELECT 1 FROM "object_types" WHERE "type" = 'Metadata/Terrain/Leagues/Bestiary/Objects/ArenaGate');

-- Add Metadata/Terrain/Leagues/Bestiary/Objects/ArenaSpawnerGate from arenaspawnergate.ot (extends "nothing"):
-- common-pass deserialized components (read = 5): Positioned, BaseEvents, Animated, TriggerableBlockage, Transitionable;
-- client-only: Render.
INSERT INTO "object_types" (
    "_row", "type", "chain", "missing", "abstract", "components", "read",
    "positioned_object_size", "positioned_blocking", "animated_object",
    "shared_timers", "basic_actions", "client_targetable",
    "transitionable_num_states", "transitionable_no_serialise",
    "positioned_static",
    "client_transitionable_create_untransitioned",
    "client_transitionable_create_transitioned",
    "client_transitionable_on_transition"
)
SELECT
    (SELECT COALESCE(MAX("_row"), -1) + 1 FROM "object_types"),
    'Metadata/Terrain/Leagues/Bestiary/Objects/ArenaSpawnerGate',
    '["Metadata/Terrain/Leagues/Bestiary/Objects/ArenaSpawnerGate"]',
    '[]',
    0,
    '["Positioned","BaseEvents","Animated","TriggerableBlockage","Transitionable","Render"]',
    5,
    '4',
    'false',
    'Metadata/Terrain/Mountain/Arena/Pit/Walls/gate.ao',
    '[]',
    '[]',
    NULL,
    1,
    0,
    NULL,
    'PlayAnimation( close ); GoToAnimationEnd();',
    'PlayAnimation( open ); GoToAnimationEnd();',
    'PlayAnimation( open );'
WHERE NOT EXISTS (SELECT 1 FROM "object_types" WHERE "type" = 'Metadata/Terrain/Leagues/Bestiary/Objects/ArenaSpawnerGate');
