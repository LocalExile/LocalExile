-- Goal Part A: Map Mods & Atlas Keystones Pass
--   1. Newly wired map modifiers:
--      - Map Enfeeble hex + Unaffected by Enfeeble checks (MapPlayerHexes.cs)
--      - Map items drop corrupted chance (KillRewards.cs)
--      - Map monsters accuracy rating + Map boss AoE (MapModApply.cs)
--      - Map monsters gain Frenzy/Power/Endurance charges every 20s (MonsterCharges.cs)
--      - Map ground patches: Burning, Desecrated, Chilled, Shocked, Consecrated Ground + radius/density + Unaffected by Desecrated Ground (HostileGrounds.cs, Player.cs)
--   2. Audit-verified map & Atlas keystone modifiers already wired in C# (marking accurately in fx_stats).

-- Newly wired map hexes
UPDATE fx_stats SET handled = 'code', ref = 'MapPlayerHexes.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_player_has_level_X_enfeeble',
    'unaffected_by_enfeeble_while_affected_by_grace',
    'virtual_unaffected_by_enfeeble'
);

-- Newly wired corrupted drop chance
UPDATE fx_stats SET handled = 'code', ref = 'KillRewards.cs', why = NULL, fit = NULL
WHERE stat = 'map_items_drop_corrupted_%';

-- Newly wired monster accuracy & boss AoE
UPDATE fx_stats SET handled = 'code', ref = 'MapModApply.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_monsters_accuracy_rating_+%',
    'map_monsters_accuracy_rating_+%_hidden',
    'map_boss_area_of_effect_+%'
);

-- Newly wired periodic map monster charges (every 20 seconds)
UPDATE fx_stats SET handled = 'code', ref = 'MonsterCharges.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_monsters_gain_x_frenzy_charges_every_20_seconds',
    'map_monsters_gain_x_power_charges_every_20_seconds',
    'map_monsters_gain_x_endurance_charges_every_20_seconds'
);

-- Newly wired map ground patches & desecrated ground immunity
UPDATE fx_stats SET handled = 'code', ref = 'HostileGrounds.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_base_ground_desecration_damage_to_deal_per_minute',
    'map_base_ground_fire_damage_to_deal_per_10_seconds',
    'map_base_ground_fire_damage_to_deal_per_minute',
    'map_ground_ice_base_magnitude',
    'map_ground_ice',
    'map_ground_lightning_base_magnitude',
    'map_ground_lightning',
    'map_ground_consecrated_life_regeneration_rate_per_minute_%',
    'map_ground_consecrated',
    'map_ground_effect_radius',
    'map_ground_effect_patches_per_100_tiles',
    'unaffected_by_desecrated_ground'
);

-- Audit-verified already wired in C#
UPDATE fx_stats SET handled = 'code', ref = 'MapModApply.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_monsters_additional_number_of_projecitles',
    'map_monster_life_+%_final_from_vital_atlas',
    'map_monster_damage_+%_final_from_vital_atlas',
    'map_monster_damage_+%_final_from_deadly_atlas',
    'map_monster_life_+%_final_from_deadly_atlas'
);

UPDATE fx_stats SET handled = 'code', ref = 'MapPlayerHexes.cs', why = NULL, fit = NULL
WHERE stat IN (
    'map_player_has_level_X_temporal_chains',
    'map_player_has_level_X_vulnerability',
    'map_player_has_level_X_elemental_weakness'
);

UPDATE fx_stats SET handled = 'code', ref = 'TriggersAndTimers.cs', why = NULL, fit = NULL
WHERE stat = 'map_monsters_avoid_elemental_ailments_%';
