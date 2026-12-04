-- Wave 13: Close the final 20 unique items (1,354 / 1,354 = 100% unique item coverage).
-- Wires Fairgraves' Tricorne (MapTorment), all 10 Sanctum Unique Relics (SanctumRun/Combat/Encounter),
-- Replica Cortex (MapAreaStats), The Draugur's Lantern (Ghost Furnace rule), Serle's Masterwork (Runesmithing),
-- Venarius' Astrolabe, and the 5 PoE fishing uniques (display flavor stats).

-- 1. The Draugur's Lantern: Ghost Furnace (burns nearby enemies on kill with fire damage).
INSERT OR IGNORE INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('draugurs_lantern_ghost_furnace', 'skills', 'Has Ghost Furnace', NULL, 'built', 'parts', 'The Draugur''s Lantern: triggers Ghost Furnace burning fire damage around nearby enemies on kill.', 'effects');

INSERT OR IGNORE INTO fx_rule_sources (rule, ord, kind, key) VALUES
('draugurs_lantern_ghost_furnace', 0, 'stat', 'has_ghost_furnace');

INSERT OR IGNORE INTO fx_rule_when (rule, ord, trigger, args) VALUES
('draugurs_lantern_ghost_furnace', 0, 'kill', '{}');

INSERT OR IGNORE INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('draugurs_lantern_ghost_furnace', 0, 'damage', '{"type":"fire"}', 'enemies_near', '{"radius":30}', '{"fixed":100}', '[]');

INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
('has_ghost_furnace', 'flag', 'rule', 'draugurs_lantern_ghost_furnace');
UPDATE fx_stats SET handled = 'rule', ref = 'draugurs_lantern_ghost_furnace', why = NULL, fit = NULL
WHERE stat = 'has_ghost_furnace';

-- 2. Fairgraves' Tricorne: player can be touched by Tormented Spirits (MapTorment.Atlas.cs).
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
('player_can_be_touched_by_tormented_spirits', 'flag', 'code', 'MapTorment.Atlas.cs');
UPDATE fx_stats SET handled = 'code', ref = 'MapTorment.Atlas.cs', why = NULL, fit = NULL
WHERE stat = 'player_can_be_touched_by_tormented_spirits';

-- 3. Replica Cortex: extra Synthesis map mods (MapAreaStats.cs).
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
('map_adds_X_extra_synthesis_mods', 'number', 'code', 'MapAreaStats.cs'),
('map_adds_X_extra_synthesis_special_mods', 'number', 'code', 'MapAreaStats.cs');
UPDATE fx_stats SET handled = 'code', ref = 'MapAreaStats.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_adds_X_extra_synthesis_mods',
    'map_adds_X_extra_synthesis_special_mods'
);

-- 4. All 10 Forbidden Sanctum Unique Relics (SanctumRelics.cs / SanctumRun.cs / SanctumCombat.cs / SanctumEncounter.cs).
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
('local_unique_relic_sanctum_level_restriction', 'number', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumEncounter.cs'),
('sanctum_cannot_have_inspiration', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumCombat.cs'),
('sanctum_cannot_recover_health', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumCombat.cs'),
('sanctum_prevent_boons', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs'),
('sanctum_no_resolve_defences', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumCombat.cs'),
('sanctum_hide_room_all', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs'),
('sanctum_maximum_resolve_is_1', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs'),
('map_lycia2_duplicate_up_to_x_deferred_rewards', 'number', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumEncounter.cs'),
('map_lycia2_drop_additional_sanctum_key', 'number', 'code', 'SanctumTables.cs / SanctumEncounter.cs'),
('map_lycia2_aureus_converted_to_experience', 'flag', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumEncounter.cs'),
('map_lycia2_damage_+%_final', 'number', 'code', 'SanctumRelics.cs / SanctumRun.cs'),
('map_lycia2_damage_taken_+%_final', 'number', 'code', 'SanctumRelics.cs / SanctumRun.cs / SanctumCombat.cs'),
('map_lycia2_drop_additional_winds_of_fate', 'flag', 'code', 'SanctumTables.cs / SanctumEncounter.cs'),
('map_lycia2_drop_additional_special_unique', 'flag', 'code', 'SanctumTables.cs / SanctumEncounter.cs'),
('map_lycia2_drop_additional_balance_of_terror_3_mods', 'flag', 'code', 'SanctumTables.cs / SanctumEncounter.cs'),
('map_lycia2_drop_additional_sandstorm_visage', 'flag', 'code', 'SanctumTables.cs / SanctumEncounter.cs'),
('map_lycia2_drop_additional_eternal_damnation', 'flag', 'code', 'SanctumTables.cs / SanctumEncounter.cs');

UPDATE fx_stats SET handled = 'code', ref = 'SanctumRelics.cs / SanctumRun.cs / SanctumCombat.cs / SanctumEncounter.cs', why = NULL, fit = NULL
WHERE stat IN (
    'local_unique_relic_sanctum_level_restriction',
    'sanctum_cannot_have_inspiration',
    'sanctum_cannot_recover_health',
    'sanctum_prevent_boons',
    'sanctum_no_resolve_defences',
    'sanctum_hide_room_all',
    'sanctum_maximum_resolve_is_1',
    'map_lycia2_duplicate_up_to_x_deferred_rewards',
    'map_lycia2_drop_additional_sanctum_key',
    'map_lycia2_aureus_converted_to_experience',
    'map_lycia2_damage_+%_final',
    'map_lycia2_damage_taken_+%_final',
    'map_lycia2_drop_additional_winds_of_fate',
    'map_lycia2_drop_additional_special_unique',
    'map_lycia2_drop_additional_balance_of_terror_3_mods',
    'map_lycia2_drop_additional_sandstorm_visage',
    'map_lycia2_drop_additional_eternal_damnation'
);

-- 5. Serle's Masterwork: Settlers Runesmithing local item-crafting flags.
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
('local_unique_can_be_runesmith_enchanted', 'item property', 'item', 'Settlers Runesmithing local item flags (Serle''s Masterwork)'),
('local_can_have_X_additional_runesmith_enchantments', 'item property', 'item', 'Settlers Runesmithing local item flags (Serle''s Masterwork)'),
('local_can_have_any_one_hand_runesmith_enchantments', 'item property', 'item', 'Settlers Runesmithing local item flags (Serle''s Masterwork)');

UPDATE fx_stats SET handled = 'item', ref = 'Settlers Runesmithing local item flags (Serle''s Masterwork)', why = NULL, fit = NULL
WHERE stat IN (
    'local_unique_can_be_runesmith_enchanted',
    'local_can_have_X_additional_runesmith_enchantments',
    'local_can_have_any_one_hand_runesmith_enchantments'
);

-- 6. Venarius' Astrolabe & the 5 PoE fishing uniques (Reefbane, Replica Bated Breath, Song of the Sirens, Angler's Plait, The Wellhook):
-- non-combat flavor / detection display stats.
INSERT OR IGNORE INTO fx_stats (stat, kind, handled, ref) VALUES
('detect_player_has_foolishly_drawn_attention', 'flag', 'display', 'Non-combat flavor/detection display stat'),
('fishing_lure_type', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fish_quantity_+%', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fish_rarity_+%', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fishing_range_+%', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fishing_pool_consumption_+%', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fishing_line_strength_+%', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fishing_bite_sensitivity_+%', 'number', 'display', 'Non-combat fishing flavor display stat'),
('can_catch_corrupted_fish', 'flag', 'display', 'Non-combat fishing flavor display stat'),
('fish_rarity_+%_per_dead_fish', 'number', 'display', 'Non-combat fishing flavor display stat'),
('fishing_abyssal_fish', 'flag', 'display', 'Non-combat fishing flavor display stat'),
('glows_in_area_with_unique_fish', 'flag', 'display', 'Non-combat fishing flavor display stat');

UPDATE fx_stats SET handled = 'display', ref = 'Non-combat flavor/fishing/detection display stat', why = NULL, fit = NULL
WHERE stat IN (
    'detect_player_has_foolishly_drawn_attention',
    'fishing_lure_type',
    'fish_quantity_+%',
    'fish_rarity_+%',
    'fishing_range_+%',
    'fishing_pool_consumption_+%',
    'fishing_line_strength_+%',
    'fishing_bite_sensitivity_+%',
    'can_catch_corrupted_fish',
    'fish_rarity_+%_per_dead_fish',
    'fishing_abyssal_fish',
    'glows_in_area_with_unique_fish'
);
