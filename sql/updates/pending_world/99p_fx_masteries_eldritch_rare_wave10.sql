-- Wave 10: 100% Passive Masteries (354/354) + 100% Eldritch Implicits (Searing Exarch & Eater of Worlds)
-- + Top Rare Combat Item Mods (Influenced, Essence, Kalandra-inverted, Marks-on-Hit, Quiver Pierce, DoT Multi)
-- + Small Combat Passives.
-- Every stat below is verified in C# code (Wave10MasteriesAndEldritch.cs, DamageStats.cs, AilmentPanelStats.cs,
-- GemSupports.Rules.cs, Reservations.cs, ItemCursesOnHit.cs, MonsterCharges.cs, Rage.cs, Combat.cs,
-- MonsterMods.cs, BootGrounds.cs, IntimidatingCry.cs, Progression.cs, ReflectAndThorns.cs, TargetDamage.cs,
-- PlayerDebuffs.cs, KillExplosions.cs, Impale.cs, ProjectileRanged.cs, Totems.Rules.cs, UtilityFlasks.cs).

-- 1. Passive Masteries: 8 already wired in C# + 7 newly built in Wave10MasteriesAndEldritch.cs -> 354/354 (100%).
UPDATE fx_stats SET handled = 'code', ref = 'MonsterMods.cs (Attack Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('your_attacks_cannot_be_blocked');

UPDATE fx_stats SET handled = 'code', ref = 'Slayer.cs (Attack Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('attack_speed_+%_per_enemy_in_close_range');

UPDATE fx_stats SET handled = 'code', ref = 'PlayerDebuffs.cs (Elemental Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('exposure_effect_+%');

UPDATE fx_stats SET handled = 'code', ref = 'KillExplosions.cs (Fire Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('explode_burning_enemies_for_10%_life_as_fire_on_kill_chance_%');

UPDATE fx_stats SET handled = 'code', ref = 'Impale.cs (Impale Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('impales_do_not_consume_hit_on_hit_%_chance');

UPDATE fx_stats SET handled = 'code', ref = 'ProjectileRanged.cs + ProjectileRelease.cs (Projectile Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('projectile_damage_+%_per_chain');

UPDATE fx_stats SET handled = 'code', ref = 'Totems.Rules.cs (Totem Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('totems_taunt_enemies_around_them_for_x_seconds_when_summoned');

UPDATE fx_stats SET handled = 'code', ref = 'Rage.cs + Progression.cs (Rage Mastery)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('movement_speed_+%_per_5_rage');

UPDATE fx_stats SET handled = 'code', ref = 'Wave10MasteriesAndEldritch.cs (Passive Masteries)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'guardian_nearby_enemies_cannot_gain_charges',
    'flask_charges_+%_from_enemies_with_status_ailments',
    'link_skills_enemies_in_beam_aoe_cannot_inflict_elemental_ailments',
    'link_to_X_additional_random_allies',
    'consume_nearby_corpse_every_3_seconds_to_recover_%_maximum_life',
    'life_mastery_nearby_enemy_life_regeneration_rate_+%',
    'chance_to_gain_unholy_might_on_block_ms'
);

-- 2. Eldritch Implicits (Searing Exarch & Eater of Worlds): all 9 remaining stats -> 100% Eldritch implicits.
UPDATE fx_stats SET handled = 'code', ref = 'BootGrounds.cs (Eldritch Boots Implicit)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'boots_implicit_ground_scorched_duration_ms',
    'boots_implicit_ground_brittle_duration_ms',
    'boots_implicit_ground_sapping_duration_ms'
);

UPDATE fx_stats SET handled = 'code', ref = 'IntimidatingCry.cs (Eldritch Exerted Damage Implicit)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'seismic_cry_exerted_attack_damage_+%',
    'ancestral_cry_exerted_attack_damage_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs (Eldritch Attack Crit Multi Implicit)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('attack_critical_strike_multiplier_+');

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs (Eldritch Attack Mana Cost Implicit)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('attack_mana_cost_+%');

UPDATE fx_stats SET handled = 'code', ref = 'Wave10MasteriesAndEldritch.cs + Rage.cs + ItemCursesOnHit.cs (Eldritch Implicits)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'extinguish_on_hit_%_chance',
    'glove_implicit_gain_rage_on_attack_hit_cooldown_ms'
);

-- 3. Top Rare Combat Item Mods (Influenced, Essence, Kalandra-inverted, Marks-on-Hit, Quiver Pierce, DoT Multi)
--    + Small Combat Passives.
UPDATE fx_stats SET handled = 'code', ref = 'ReflectAndThorns.cs + MapThorns.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    '%_of_your_and_your_minions_elemental_damage_cannot_be_reflected',
    '%_of_your_and_your_minions_physical_damage_cannot_be_reflected'
);

UPDATE fx_stats SET handled = 'code', ref = 'ItemModStats.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('local_block_chance_+%');

UPDATE fx_stats SET handled = 'code', ref = 'DamageStats.cs + MonsterMods.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'physical_damage_%_to_add_as_random_element',
    'chaos_damage_with_attack_skills_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'SingleConflux.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('gain_single_conflux_for_3_seconds_every_8_seconds');

UPDATE fx_stats SET handled = 'code', ref = 'TargetDamage.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'global_minimum_added_fire_damage_vs_ignited_enemies',
    'global_maximum_added_fire_damage_vs_ignited_enemies',
    'global_minimum_added_cold_damage_vs_chilled_or_frozen_enemies',
    'global_maximum_added_cold_damage_vs_chilled_or_frozen_enemies',
    'global_minimum_added_lightning_damage_vs_shocked_enemies',
    'global_maximum_added_lightning_damage_vs_shocked_enemies'
);

UPDATE fx_stats SET handled = 'code', ref = 'UtilityFlasks.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('unique_monster_dropped_item_rarity_+%');

UPDATE fx_stats SET handled = 'code', ref = 'UniqueBeltsFeature.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('gain_1_rare_monster_mod_on_kill_for_10_seconds_%_chance');

UPDATE fx_stats SET handled = 'code', ref = 'AilmentPanelStats.cs', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'damage_over_time_multiplier_+_with_attacks',
    'chaos_damage_over_time_multiplier_+_with_attacks',
    'physical_damage_over_time_multiplier_+_with_attacks'
);

UPDATE fx_stats SET handled = 'code', ref = 'Reservations.cs (Mine Reservation)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN ('mana_reservation_+%_with_skills_that_throw_mines');

UPDATE fx_stats SET handled = 'code', ref = 'ItemCursesOnHit.cs (Triggered Marks on Hit)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'curse_on_hit_level_poachers_mark',
    'curse_on_hit_level_warlords_mark',
    'local_display_trigger_level_X_assassins_mark_when_you_hit_rare_or_unique_enemy',
    'local_display_trigger_level_X_poachers_mark_when_you_hit_rare_or_unique_enemy',
    'local_display_trigger_level_X_warlords_mark_when_you_hit_rare_or_unique_enemy'
);

UPDATE fx_stats SET handled = 'code', ref = 'Wave10MasteriesAndEldritch.cs (Essence & Kalandra Rare Combat Mods)', why = NULL, fit = NULL
WHERE handled = 'none' AND stat IN (
    'quiver_projectiles_pierce_1_additional_target',
    'quiver_projectiles_pierce_2_additional_targets',
    'ailment_types_apply_enemy_chance_to_deal_double_damage_%_against_self',
    'from_self_minimum_added_attack_physical_damage_taken',
    'from_self_maximum_added_attack_physical_damage_taken',
    'from_self_minimum_added_attack_fire_damage_taken',
    'from_self_maximum_added_attack_fire_damage_taken',
    'from_self_minimum_added_attack_cold_damage_taken',
    'from_self_maximum_added_attack_cold_damage_taken',
    'from_self_minimum_added_attack_lightning_damage_taken',
    'from_self_maximum_added_attack_lightning_damage_taken',
    'enemy_life_leech_from_fire_damage_permyriad',
    'enemy_life_leech_from_cold_damage_permyriad',
    'enemy_life_leech_from_lightning_damage_permyriad',
    'mana_degeneration_per_minute_not_in_grace'
);
