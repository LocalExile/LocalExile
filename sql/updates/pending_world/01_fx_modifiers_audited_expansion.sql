-- Audited expansion of fx_modifiers across enemies_area, players_area, per-charge, and conditional self stats.
-- Every row has zero C# overlap on upstream/main, non-local source stats, verified consumers, and modelled conditions.

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
    ('cast_speed_+%_while_holding_bow', 0, 'base_cast_speed_+%', 'increased', 1, '[{"if":"state","key":"_while_holding_bow"}]', 'self', 1, 1, 'Map cast_speed_+%_while_holding_bow to base_cast_speed_+% input', 'base_cast_speed_+%', NULL),
    ('damage_taken_+%_on_full_life', 0, 'base_damage_taken_+%', 'increased', 1, '[{"if":"state","key":"_while_on_full_life"}]', 'self', 1, 1, '#% increased Damage taken while on Full Life', 'base_damage_taken_+%', NULL),
    ('evasion_rating_+%_per_endurance_charge', 0, 'evasion_rating_+%', 'increased', 1, '[]', 'self', 1, 1, '#% increased Evasion Rating per Endurance Charge', 'evasion_rating_+%', '{"of":"endurance_charge"}'),
    ('gain_onslaught_if_you_have_swapped_stance_recently', 0, 'base_should_have_onslaught_from_stat', 'flag', 1, '[{"if":"state","key":"_if_changed_stance_recently"}]', 'self', 1, 1, 'You have Onslaught if you changed Stance Recently', 'base_should_have_onslaught_from_stat', NULL),
    ('map_monsters_%_physical_damage_to_convert_to_cold', 0, 'base_physical_damage_%_to_convert_to_cold', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters convert #% of Physical Damage to Cold', NULL, NULL),
    ('map_monsters_%_physical_damage_to_convert_to_fire', 0, 'base_physical_damage_%_to_convert_to_fire', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters convert #% of Physical Damage to Fire', NULL, NULL),
    ('map_monsters_%_physical_damage_to_convert_to_lightning', 0, 'base_physical_damage_%_to_convert_to_lightning', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters convert #% of Physical Damage to Lightning', NULL, NULL),
    ('map_monsters_accuracy_rating_+%_hidden', 0, 'accuracy_rating_+%', 'increased', 1, '[]', 'enemies_area', 1, 1, 'Hidden monster Accuracy Rating bonus', NULL, NULL),
    ('map_monsters_additional_maximum_all_elemental_resistances_%', 0, 'additional_maximum_all_elemental_resistances_%', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters gain +#% to all maximum Elemental Resistances', NULL, NULL),
    ('map_monsters_all_damage_can_chill', 0, 'all_damage_can_chill', 'flag', 1, '[]', 'enemies_area', 1, 1, 'All Damage from Monsters Hits inflicts Chill', NULL, NULL),
    ('map_monsters_all_damage_can_freeze', 0, 'all_damage_can_freeze', 'flag', 1, '[]', 'enemies_area', 1, 1, 'All Damage from Monsters Hits can Freeze', NULL, NULL),
    ('map_monsters_all_damage_can_ignite', 0, 'all_damage_can_ignite', 'flag', 1, '[]', 'enemies_area', 1, 1, 'All Damage from Monsters Hits can Ignite', NULL, NULL),
    ('map_monsters_base_chance_to_freeze_%', 0, 'base_chance_to_freeze_%', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters Hits have #% chance to Freeze', NULL, NULL),
    ('map_monsters_base_chance_to_ignite_%', 0, 'base_chance_to_ignite_%', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters Hits have #% chance to Ignite', NULL, NULL),
    ('map_monsters_base_chance_to_shock_%', 0, 'base_chance_to_shock_%', 'flat', 1, '[]', 'enemies_area', 1, 1, 'Monsters Hits have #% chance to Shock', NULL, NULL),
    ('map_monsters_convert_all_physical_damage_to_fire', 0, 'base_physical_damage_%_to_convert_to_fire', 'flat', 100, '[]', 'enemies_area', 1, 1, 'Monsters convert all Physical Damage to Fire (mod value 1 -> 100%)', NULL, NULL),
    ('map_monsters_damage_taken_+%', 0, 'base_damage_taken_+%', 'increased', 1, '[]', 'enemies_area', 1, 1, 'Monsters take #% increased/reduced Damage', NULL, NULL),
    ('map_monsters_freeze_duration_+%', 0, 'freeze_duration_+%', 'increased', 1, '[]', 'enemies_area', 1, 1, 'Monsters have #% increased Freeze Duration', NULL, NULL),
    ('map_monsters_ignite_duration_+%', 0, 'ignite_duration_+%', 'increased', 1, '[]', 'enemies_area', 1, 1, 'Monsters have #% increased Ignite Duration', NULL, NULL),
    ('map_monsters_shock_effect_+%', 0, 'shock_effect_+%', 'increased', 1, '[]', 'enemies_area', 1, 1, 'Monsters have #% increased Effect of Shock', NULL, NULL),
    ('map_player_onslaught_on_kill_%', 0, 'chance_to_gain_onslaught_on_kill_%', 'flat', 1, '[]', 'players_area', 1, 1, 'Players have #% chance to gain Onslaught for 4 seconds on Kill', NULL, NULL),
    ('map_players_convert_all_physical_damage_to_fire', 0, 'base_physical_damage_%_to_convert_to_fire', 'flat', 100, '[]', 'players_area', 1, 1, 'Players convert all Physical Damage to Fire (mod value 1 -> 100%)', NULL, NULL),
    ('physical_damage_reduction_rating_+%_per_frenzy_charge', 0, 'physical_damage_reduction_rating_+%', 'increased', 1, '[]', 'self', 1, 1, '#% increased Armour per Frenzy Charge', 'physical_damage_reduction_rating_+%', '{"of":"frenzy_charge"}');
