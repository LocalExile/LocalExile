-- Each source and destination share a slot in ActiveSkills.Input_StatKeys and Output_StatKeys.
INSERT INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('burning_and_explosive_arrow_shatter_on_killing_blow', 0, 'burning_arrow', 'shatter_on_killing_blow', 1, 1, 1, NULL),
    ('decoy_rejuvenation_devouring_totem_totem_%_maximum_life_inflicted_as_aoe_fire_damage_when_hit', 0, 'decoy_totem', 'totem_%_maximum_life_inflicted_as_aoe_fire_damage_when_hit', 1, 1, 1, NULL),
    ('defiance_banner_aura_effect_+%', 0, 'defiance_banner', 'aura_effect_+%', 1, 1, 1, NULL),
    ('earthquake_and_earthshatter_shatter_on_killing_blow', 0, 'earthquake', 'shatter_on_killing_blow', 1, 1, 1, NULL),
    ('fireball_and_rolling_magma_modifiers_to_projectile_count_do_not_apply', 0, 'fireball', 'modifiers_to_projectile_count_do_not_apply', 1, 1, 1, NULL),
    ('lightning_conduit_and_galvanic_field_shatter_on_killing_blow', 0, 'lightning_conduit', 'shatter_on_killing_blow', 1, 1, 1, NULL),
    ('manabond_and_stormbind_freeze_as_though_dealt_damage_+%', 0, 'stormbind', 'freeze_as_though_dealt_damage_+%', 1, 1, 1, NULL),
    ('manabond_lightning_penetration_%_while_on_low_mana', 0, 'manabond', 'lightning_penetration_%_while_on_low_mana', 1, 1, 1, NULL),
    ('melee_ancestor_totem_elemental_resistance_%', 0, 'ancestral_protector', 'totem_elemental_resistance_%', 1, 1, 1, NULL),
    ('rejuvenation_totem_aura_effect_+%', 0, 'rejuvenation_totem', 'aura_effect_+%', 1, 1, 1, NULL),
    ('shield_crush_and_spectral_shield_throw_cannot_add_physical_damage_per_armour_and_evasion_rating', 0, 'spectral_shield_throw', 'cannot_add_physical_damage_per_armour_and_evasion_rating', 1, 1, 1, NULL),
    ('shield_crush_and_spectral_shield_throw_off_hand_maximum_added_lightning_damage_per_15_energy_shield_on_shield', 0, 'spectral_shield_throw', 'off_hand_maximum_added_lightning_damage_per_15_energy_shield_on_shield', 1, 1, 1, NULL),
    ('shield_crush_and_spectral_shield_throw_off_hand_minimum_added_lightning_damage_per_15_energy_shield_on_shield', 0, 'spectral_shield_throw', 'off_hand_minimum_added_lightning_damage_per_15_energy_shield_on_shield', 1, 1, 1, NULL),
    ('tectonic_slam_and_infernal_blow_attack_damage_+%_per_450_physical_damage_reduction_rating', 0, 'tectonic_slam', 'attack_damage_+%_per_450_physical_damage_reduction_rating', 1, 1, 1, NULL),
    ('tectonic_slam_and_infernal_blow_attack_damage_+%_per_700_physical_damage_reduction_rating', 0, 'tectonic_slam', 'attack_damage_+%_per_700_physical_damage_reduction_rating', 1, 1, 1, NULL),
    ('volatile_dead_and_cremation_penetrate_%_fire_resistance_per_100_dexterity', 0, 'volatile_dead', 'penetrate_%_fire_resistance_per_100_dexterity', 1, 1, 1, NULL);
